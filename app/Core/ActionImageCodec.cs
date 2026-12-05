using System.Buffers.Binary;
using System.IO;
using System.Numerics;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Clockwork.Core;

public static class ActionImageCodec
{
    private const BitmapCreateOptions Options = BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile;
    public static BitmapSource Decode(ActionClipboardImageData data, Func<bool> cancelled, Action<int, int>? dimensions = null)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        BitmapSource image;
        if (data.Format == "PNG") image = Png(data.Data, Check, dimensions);
        else if (data.Format is "DIB" or "DIBV5") image = Dib(data.Data, Check, dimensions);
        else throw ActionModules.Invalid("image format");
        Check(); image.Freeze(); return image;
    }
    private static BitmapSource Png(byte[] data, Action check, Action<int, int>? dimensions)
    {
        if (data.Length < 33 || !data.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 })
            || BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(8)) != 13 || !data.AsSpan(12, 4).SequenceEqual("IHDR"u8)) throw ActionModules.Invalid("PNG header");
        uint width = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(16)), height = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(20));
        if (width == 0 || height == 0 || width > int.MaxValue || height > int.MaxValue) throw ActionModules.Invalid("PNG dimensions");
        dimensions?.Invoke((int)width, (int)height);
        using var stream = new MemoryStream(data, writable: false);
        return Detach(new PngBitmapDecoder(stream, Options, BitmapCacheOption.OnDemand).Frames[0], check);
    }
    private static BitmapSource Dib(byte[] data, Action check, Action<int, int>? dimensions)
    {
        void Require(bool condition, string field) { if (!condition) throw ActionModules.Invalid("DIB " + field); }
        Require(data.Length >= 12, "header");
        int header = checked((int)U32(data, 0));
        Require(header is 12 or 40 or 52 or 56 or 108 or 124 && header <= data.Length, "header size");
        bool core = header == 12;
        int width = core ? U16(data, 4) : I32(data, 4), signedHeight = core ? U16(data, 6) : I32(data, 8);
        Require(width > 0 && signedHeight != 0 && signedHeight != int.MinValue, "dimensions");
        int height = Math.Abs(signedHeight), bits = U16(data, core ? 10 : 14), planes = U16(data, core ? 8 : 12);
        dimensions?.Invoke(width, height);
        uint compression = core ? 0 : U32(data, 16), size = core ? 0 : U32(data, 20), used = core ? 0 : U32(data, 32);
        Require(planes == 1 && compression <= 6, "encoding");
        Require(bits is 1 or 4 or 8 or 16 or 24 or 32 || bits == 0 && compression is 4 or 5, "bit count");
        Require(compression == 0 || compression == 1 && bits == 8 || compression == 2 && bits == 4
            || compression is 3 or 6 && bits is 16 or 32 || compression is 4 or 5 && bits == 0, "compression");
        Require(signedHeight > 0 || compression is 0 or 3 or 6, "orientation");
        long masks = header == 40 ? compression == 3 ? 12 : compression == 6 ? 16 : 0 : 0;
        Require(compression != 6 || header == 40 || header >= 56, "alpha mask");
        long colors = bits is > 0 and <= 8 ? used == 0 ? 1L << bits : used : used;
        Require(bits > 8 || bits == 0 || colors <= 1L << bits, "palette");
        long offset = checked(header + masks + colors * (core ? 3 : 4));
        Require(offset <= data.Length, "palette/masks");
        long row = checked(((long)width * bits + 31) / 32 * 4), pixelSize = compression is 0 or 3 or 6 ? checked(row * height) : size;
        long profile = 0, profileSize = 0;
        if (header == 124 && U32(data, 56) is 0x4c494e4b or 0x4d424544)
        {
            profile = U32(data, 112); profileSize = U32(data, 116);
            Require(profile >= offset && profileSize > 0 && profile + profileSize <= data.Length, "profile range");
            if (profile == offset) offset = checked((profile + profileSize + 3) & ~3L);
            else
            {
                if (pixelSize == 0 && compression is not (0 or 3 or 6)) pixelSize = profile - offset;
                Require(pixelSize > 0 && profile >= offset + pixelSize && (size == 0 || size <= profile - offset), "profile overlap");
            }
        }
        if (compression is 0 or 3 or 6)
            Require(pixelSize <= data.Length - offset && (size == 0 || size >= pixelSize && size <= data.Length - offset), "pixel range");
        else
        {
            if (pixelSize == 0) pixelSize = (profile > offset ? profile : data.Length) - offset;
            Require(pixelSize > 0 && pixelSize <= data.Length - offset, "compressed range");
        }
        check();
        double dpiX = !core && I32(data, 24) > 0 ? I32(data, 24) * .0254 : 96, dpiY = !core && I32(data, 28) > 0 ? I32(data, 28) * .0254 : 96;
        if (bits is 16 or 32 && (compression is 3 or 6 || header >= 56 && U32(data, 52) != 0))
        {
            uint red = compression == 0 ? bits == 16 ? 0x7c00u : 0x00ff0000 : U32(data, 40), green = compression == 0 ? bits == 16 ? 0x03e0u : 0x0000ff00 : U32(data, 44), blue = compression == 0 ? bits == 16 ? 0x001fu : 0x000000ff : U32(data, 48);
            uint alpha = header >= 56 || header == 40 && compression == 6 ? U32(data, 52) : 0;
            return Bitfields(data, checked((int)offset), width, height, signedHeight < 0, checked((int)row), bits, red, green, blue, alpha, dpiX, dpiY, check);
        }
        if (compression is 4 or 5)
        {
            using var stream = new MemoryStream(data, checked((int)offset), checked((int)pixelSize), writable: false);
            BitmapSource frame = compression == 4 ? new JpegBitmapDecoder(stream, Options, BitmapCacheOption.OnDemand).Frames[0]
                : new PngBitmapDecoder(stream, Options, BitmapCacheOption.OnDemand).Frames[0];
            Require(frame.PixelWidth == width && frame.PixelHeight == height, "compressed dimensions"); return Detach(frame, check);
        }
        int trim = header is 52 or 56 ? header - 40 : 0;
        byte[] bmp = new byte[checked(data.Length + 14 - trim)]; bmp[0] = (byte)'B'; bmp[1] = (byte)'M';
        BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(2), bmp.Length); BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), checked((int)offset + 14 - trim));
        data.AsSpan(0, header - trim).CopyTo(bmp.AsSpan(14)); data.AsSpan(header).CopyTo(bmp.AsSpan(14 + header - trim));
        if (trim > 0) BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 40);
        if (header == 124)
        {
            // Clipboard-linked profiles can name network files. Decode pixels without consulting any profile path.
            BinaryPrimitives.WriteUInt32LittleEndian(bmp.AsSpan(14 + 56), 0x73524742);
            bmp.AsSpan(14 + 112, 8).Clear();
        }
        using var bitmapStream = new MemoryStream(bmp, writable: false);
        return Detach(new BmpBitmapDecoder(bitmapStream, Options, BitmapCacheOption.OnDemand).Frames[0], check);
    }
    internal static BitmapSource Detach(BitmapSource frame, Action check)
    {
        int stride = checked((int)(((long)frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8));
        long length = checked((long)stride * frame.PixelHeight);
        if (stride == 0 || length <= 0 || length > Array.MaxLength) throw ActionModules.Invalid("decoded image size");
        check(); byte[] pixels = new byte[(int)length]; frame.CopyPixels(pixels, stride, 0); check();
        double x = double.IsFinite(frame.DpiX) && frame.DpiX > 0 ? frame.DpiX : 96, y = double.IsFinite(frame.DpiY) && frame.DpiY > 0 ? frame.DpiY : 96;
        var image = BitmapSource.Create(frame.PixelWidth, frame.PixelHeight, x, y, frame.Format, frame.Palette, pixels, stride); image.Freeze(); return image;
    }
    private static BitmapSource Bitfields(byte[] data, int offset, int width, int height, bool topDown, int row, int bits,
        uint red, uint green, uint blue, uint alpha, double dpiX, double dpiY, Action check)
    {
        var masks = new[] { blue, green, red, alpha }; uint combined = 0;
        foreach (uint mask in masks)
        {
            if (mask == 0) continue;
            uint shifted = mask >> BitOperations.TrailingZeroCount(mask);
            if ((combined & mask) != 0 || bits == 16 && mask > ushort.MaxValue || ((ulong)shifted + 1 & shifted) != 0) throw ActionModules.Invalid("DIB channel masks");
            combined |= mask;
        }
        if (red == 0 || green == 0 || blue == 0) throw ActionModules.Invalid("DIB channel masks");
        byte[] pixels = new byte[checked(width * height * 4)]; int stride = checked(width * 4);
        for (int y = 0; y < height; y++)
        {
            check(); int source = checked(offset + (topDown ? y : height - 1 - y) * row);
            for (int x = 0; x < width; x++)
            {
                uint pixel = bits == 16 ? U16(data, source + x * 2) : U32(data, source + x * 4);
                for (int component = 0; component < 4; component++)
                {
                    uint mask = masks[component];
                    if (mask == 0) pixels[y * stride + x * 4 + component] = 255;
                    else
                    {
                        int shift = BitOperations.TrailingZeroCount(mask); uint maximum = mask >> shift;
                        pixels[y * stride + x * 4 + component] = (byte)(((ulong)((pixel & mask) >> shift) * 255 + maximum / 2) / maximum);
                    }
                }
            }
        }
        var image = BitmapSource.Create(width, height, dpiX, dpiY, PixelFormats.Bgra32, null, pixels, stride); image.Freeze(); return image;
    }
    private static int I32(byte[] data, int at) => BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(at, 4));
    private static uint U32(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at, 4));
    private static ushort U16(byte[] data, int at) => BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at, 2));
}
