using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clockwork.I18n;

namespace Clockwork.Core;

internal sealed class ActionScriptImages(ActionScriptExecution execution)
{
    private readonly object _gate = new();
    private readonly List<Img> _images = [];
    private int _live, _created, _pending;
    private long _bytes;
    private bool _closed;
    internal ActionScriptExecution Execution => execution;
    internal Img Create(int width, int height, Func<BitmapSource> factory)
        => Create(reserve => { reserve(width, height); return factory(); });
    internal Img Decode(ActionClipboardImageData data) => Create(reserve => ActionImageCodec.Decode(data, execution.ApiCancelled, reserve), cleanup: true);
    internal Img Capture(BitmapSource source) => Create(reserve => {
        if (!source.IsFrozen) throw execution.Error("INVALID_ARGUMENT", "");
        reserve(source.PixelWidth, source.PixelHeight); return source;
    }, cleanup: true);
    private Img Create(Func<Action<int, int>, BitmapSource> factory, bool cleanup = false)
    {
        execution.BeforeApi(cleanup);
        int width = 0, height = 0; long bytes = 0; bool reserved = false, committed = false;
        void Reserve(int w, int h)
        {
            if (reserved || w <= 0 || h <= 0) throw execution.Error("INVALID_ARGUMENT", "");
            if (w > 32768 || h > 32768 || (long)w * h > 40_000_000) throw execution.Error("LIMIT_EXCEEDED", "");
            width = w; height = h; bytes = (long)w * h * 4;
            lock (_gate)
            {
                if (_closed) throw execution.Error("IMAGE_REF_INVALID", Strings.Get("Script_ImageInvalid"));
                if (_live >= 32 || _created + _pending >= 1024 || _bytes + bytes > 512L * 1024 * 1024) throw execution.Error("LIMIT_EXCEEDED", "");
                _live++; _pending++; _bytes += bytes; reserved = true;
            }
        }
        try
        {
            var source = factory(Reserve);
            if (!reserved || source.PixelWidth != width || source.PixelHeight != height) throw execution.Error("INVALID_ARGUMENT", "");
            execution.BeforeApi(cleanup);
            var converted = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            byte[] pixels = new byte[checked(width * height * 4)]; converted.CopyPixels(pixels, width * 4, 0);
            execution.BeforeApi(cleanup);
            double dpiX = double.IsFinite(source.DpiX) && source.DpiX > 0 ? source.DpiX : 96;
            double dpiY = double.IsFinite(source.DpiY) && source.DpiY > 0 ? source.DpiY : 96;
            var detached = BitmapSource.Create(width, height, dpiX, dpiY, PixelFormats.Bgra32, null, pixels, width * 4); detached.Freeze();
            lock (_gate)
            {
                if (_closed) throw execution.Error("IMAGE_REF_INVALID", Strings.Get("Script_ImageInvalid"));
                var image = new Img(this, detached); _images.Add(image); _created++; _pending--; committed = true; return image;
            }
        }
        finally
        {
            if (reserved && !committed) lock (_gate) { _live--; _pending--; _bytes -= bytes; }
        }
    }
    internal BitmapSource Source(Img image, bool cleanup = false)
    {
        lock (_gate)
        {
            if (_closed || image.Owner != this) throw execution.Error("IMAGE_REF_INVALID", Strings.Get("Script_ImageInvalid"));
            if (image.Pixels == null) throw execution.Error("IMAGE_REF_DISPOSED", Strings.Get("Script_ImageDisposed"));
            execution.BeforeApi(cleanup); return image.Pixels;
        }
    }
    internal void Dispose(Img image)
    {
        lock (_gate)
        {
            if (image.Pixels == null) return;
            // C# using also disposes outside an explicit script finally; keep that cleanup bounded.
            using var cleanup = execution.EnterCleanup();
            execution.BeforeApi(true);
            _bytes -= (long)image.Pixels.PixelWidth * image.Pixels.PixelHeight * 4; _live--; image.Pixels = null;
        }
    }
    internal void Finish()
    {
        lock (_gate)
        {
            _closed = true;
            foreach (var image in _images)
            {
                if (image.Pixels == null) continue;
                _bytes -= (long)image.Pixels.PixelWidth * image.Pixels.PixelHeight * 4; _live--; image.Pixels = null;
            }
            _images.Clear();
        }
    }
}

public sealed record Rect(int X, int Y, int Width, int Height);

public sealed class Img : IDisposable
{
    internal ActionScriptImages Owner { get; }
    internal BitmapSource? Pixels { get; set; }
    internal Img(ActionScriptImages owner, BitmapSource source) { Owner = owner; Pixels = source; }
    private T Call<T>(string member, Func<T> call)
    {
        try { return call(); }
        catch (ActionScriptException error)
        {
            // A closed image pool must report its reference error without reentering the finished owner.
            if (error.Code != "IMAGE_REF_INVALID") Owner.Execution.BeforeApi(true);
            throw Owner.Execution.ApiError("Img." + member, error.Code, error.Message, error.Detail, error);
        }
        catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit)
        {
            Owner.Execution.BeforeApi(true);
            bool encoding = member is nameof(ToBytes) or nameof(ToBase64);
            throw Owner.Execution.ApiError("Img." + member, encoding ? "IMAGE_ENCODE_FAILED" : "HOST_FAILED",
                encoding ? Strings.Get("Script_ImageEncodeFailed") : error.Message, inner: error);
        }
    }
    public int Width => Call(nameof(Width), () => Owner.Source(this).PixelWidth);
    public int Height => Call(nameof(Height), () => Owner.Source(this).PixelHeight);
    public void Dispose() => Call<object?>(nameof(Dispose), () => { Owner.Dispose(this); return null; });
    public Img Crop(Rect area) => Call(nameof(Crop), () =>
    {
        var source = Owner.Source(this);
        if (area == null || area.X < 0 || area.Y < 0 || area.Width <= 0 || area.Height <= 0
            || (long)area.X + area.Width > source.PixelWidth || (long)area.Y + area.Height > source.PixelHeight) throw Owner.Execution.Error("INVALID_ARGUMENT", "");
        return Owner.Create(area.Width, area.Height, () => new CroppedBitmap(source, new(area.X, area.Y, area.Width, area.Height)));
    });
    public Img Resize(int width, int height = 0) => Call(nameof(Resize), () => ResizeCore(width, height));
    private Img ResizeCore(int width, int height)
    {
        var source = Owner.Source(this);
        if (width <= 0 || height < 0) throw Owner.Execution.Error("INVALID_ARGUMENT", "");
        long h = height == 0 ? Math.Max(1, (long)Math.Round((double)source.PixelHeight * width / source.PixelWidth)) : height;
        if (h > 32768 || width > 32768) throw Owner.Execution.Error("LIMIT_EXCEEDED", "");
        return Owner.Create(width, (int)h, () => new TransformedBitmap(source, new ScaleTransform((double)width / source.PixelWidth, (double)h / source.PixelHeight)));
    }
    public Img Scale(double factor) => Call(nameof(Scale), () =>
    {
        var source = Owner.Source(this);
        if (!double.IsFinite(factor) || factor <= 0) throw Owner.Execution.Error("INVALID_ARGUMENT", "");
        double width = Math.Max(1, Math.Round(source.PixelWidth * factor)), height = Math.Max(1, Math.Round(source.PixelHeight * factor));
        if (width > 32768 || height > 32768) throw Owner.Execution.Error("LIMIT_EXCEEDED", "");
        return ResizeCore((int)width, (int)height);
    });
    public Img Rotate(int degrees) => Call(nameof(Rotate), () =>
    {
        var source = Owner.Source(this);
        if (degrees % 90 != 0) throw Owner.Execution.Error("INVALID_ARGUMENT", "");
        int angle = (degrees % 360 + 360) % 360; bool swap = angle is 90 or 270;
        return Owner.Create(swap ? source.PixelHeight : source.PixelWidth, swap ? source.PixelWidth : source.PixelHeight,
            () => new TransformedBitmap(source, new RotateTransform(angle)));
    });
    private Img Map(bool gray)
    {
        var source = Owner.Source(this);
        return Owner.Create(source.PixelWidth, source.PixelHeight, () => {
            int stride = source.PixelWidth * 4; byte[] pixels = new byte[stride * source.PixelHeight]; source.CopyPixels(pixels, stride, 0);
            for (int y = 0; y < source.PixelHeight; y++)
            {
                Owner.Execution.BeforeApi(false);
                for (int i = y * stride; i < (y + 1) * stride; i += 4)
                {
                    if (gray) pixels[i] = pixels[i + 1] = pixels[i + 2] = (byte)((299 * pixels[i + 2] + 587 * pixels[i + 1] + 114 * pixels[i] + 500) / 1000);
                    else for (int c = 0; c < 3; c++) pixels[i + c] = (byte)(255 - pixels[i + c]);
                }
            }
            return BitmapSource.Create(source.PixelWidth, source.PixelHeight, source.DpiX, source.DpiY, PixelFormats.Bgra32, null, pixels, stride);
        });
    }
    public Img Grayscale() => Call(nameof(Grayscale), () => Map(true));
    public Img Invert() => Call(nameof(Invert), () => Map(false));
    internal sealed class EncodedBuffer(ActionScriptExecution execution) : MemoryStream
    {
        private void Check(long end)
        {
            execution.BeforeApi(false);
            if (end > 256L * 1024 * 1024) throw execution.Error("LIMIT_EXCEEDED", "");
        }
        public override void Write(byte[] buffer, int offset, int count) { Check(Position + count); base.Write(buffer, offset, count); }
        public override void Write(ReadOnlySpan<byte> buffer) { Check(Position + buffer.Length); base.Write(buffer); }
        public override void WriteByte(byte value) { Check(Position + 1); base.WriteByte(value); }
        public override void SetLength(long value) { Check(value); base.SetLength(value); }
    }
    public byte[] ToBytes(string format = "png", int quality = 90) => Call(nameof(ToBytes), () => ToBytesCore(format, quality));
    private byte[] ToBytesCore(string format, int quality)
    {
        var source = Owner.Source(this);
        if (format is not "png" and not "jpg" and not "bmp" || format == "jpg" && quality is < 1 or > 100) throw Owner.Execution.Error("INVALID_ARGUMENT", "");
        BitmapEncoder encoder = format switch { "jpg" => new JpegBitmapEncoder { QualityLevel = quality }, "bmp" => new BmpBitmapEncoder(), _ => new PngBitmapEncoder() };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new EncodedBuffer(Owner.Execution); encoder.Save(stream); Owner.Execution.BeforeApi(false); return stream.ToArray();
    }
    public string ToBase64(bool dataUri = false, string format = "png", int quality = 90) => Call(nameof(ToBase64), () =>
    {
        var encoded = Convert.ToBase64String(ToBytesCore(format, quality)); Owner.Execution.BeforeApi(false);
        return dataUri ? "data:image/" + (format == "jpg" ? "jpeg" : format) + ";base64," + encoded : encoded;
    });
}
