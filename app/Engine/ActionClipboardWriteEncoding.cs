using System.Buffers.Binary;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clockwork.Core;

namespace Clockwork.Engine;

internal sealed record ClipboardPayload(uint StandardFormat, string Name, byte[] Data);

internal static class ActionClipboardWriteEncoding
{
    public static IReadOnlyList<ClipboardPayload> Build(ActionClipboardWriteRequest request, int codePage, Func<bool> cancelled, uint locale = 0)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        byte[] Text(string text, string encoding)
        {
            if (text.Contains('\0')) throw ActionModules.Invalid("text: NUL");
            return ActionClipboardText.Decoder(encoding, codePage).GetBytes(text + '\0');
        }
        Check();
        switch (request.Type)
        {
            case "clear": return [];
            case "text": return [new(13, "", Text(request.Text, "utf-16"))];
            case "rtf": return [new(0, "Rich Text Format", Text(request.Text, "default"))];
            case "csv": return [new(0, "Csv", Text(request.Text, "default"))];
            case "custom":
                if (request.CustomFormat.Length == 0 || request.CustomFormat.Length > 255 || request.CustomFormat.Contains('\0')) throw ActionModules.Invalid("customFormat");
                if (request.Bytes != null) return [new(0, request.CustomFormat, request.Bytes.ToArray())];
                if (request.CustomFormat.Equals("UnicodeText", StringComparison.OrdinalIgnoreCase)) return [new(13, "", Text(request.Text, "utf-16"))];
                if (request.CustomFormat.Equals("Text", StringComparison.OrdinalIgnoreCase))
                {
                    // Explicit Unicode avoids a lossy implicit conversion when the input language differs from the ANSI code page.
                    var formats = new List<ClipboardPayload> { new(1, "", Text(request.Text, "default")), new(13, "", Text(request.Text, "utf-16")) };
                    if (locale != 0) { byte[] data = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(data, locale); formats.Add(new(16, "", data)); }
                    return formats;
                }
                return [new(0, request.CustomFormat, Text(request.Text, "utf-8"))];
            case "html": return [new(0, "HTML Format", Html(request.Html)), new(13, "", Text(request.Text, "utf-16"))];
            case "files":
            {
                var files = ActionClipboardFiles.Encode(request.Files ?? throw ActionModules.Invalid("files"), Check);
                byte[] effect = new byte[4]; BinaryPrimitives.WriteUInt32LittleEndian(effect, request.Cut ? 2u : 1u);
                return [new(15, "", files), new(0, "Preferred DropEffect", effect)];
            }
            case "image":
            {
                var image = request.Image ?? throw ActionModules.Invalid("imageVar");
                if (!image.IsFrozen) throw ActionModules.Invalid("imageVar: unfrozen");
                var source = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0); source.Freeze();
                int width = source.PixelWidth, height = source.PixelHeight, stride = checked(width * 4);
                byte[] pixels = new byte[checked(stride * height)]; source.CopyPixels(pixels, stride, 0); Check();
                var dib = Dib(width, height, image.DpiX, image.DpiY, pixels, request.FastMode, Check);
                if (request.FastMode) return [new(8, "", dib)];
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                using var stream = new MemoryStream(); encoder.Save(stream); Check();
                return [new(0, "PNG", stream.ToArray()), new(17, "", DibV5(width, height, image.DpiX, image.DpiY, pixels)), new(8, "", dib)];
            }
            default: throw ActionModules.Invalid("type");
        }
    }

    internal static byte[] Html(string fragment)
    {
        if (fragment.Contains('\0')) throw ActionModules.Invalid("html: NUL");
        const string before = "<html><body><!--StartFragment-->", after = "<!--EndFragment--></body></html>";
        string Header(int start, int end, int a, int b) => string.Create(CultureInfo.InvariantCulture,
            $"Version:1.0\r\nStartHTML:{start:D10}\r\nEndHTML:{end:D10}\r\nStartFragment:{a:D10}\r\nEndFragment:{b:D10}\r\n");
        var encoding = ActionClipboardText.Decoder("utf-8", 65001);
        int start = encoding.GetByteCount(Header(0, 0, 0, 0)), a = checked(start + encoding.GetByteCount(before)), b = checked(a + encoding.GetByteCount(fragment));
        return encoding.GetBytes(Header(start, checked(b + encoding.GetByteCount(after)), a, b) + before + fragment + after + '\0');
    }
    private static int Dpi(double dpi) => double.IsFinite(dpi) && dpi > 0 ? (int)Math.Clamp(Math.Round(dpi / .0254), 1, int.MaxValue) : 3780;
    private static void I32(byte[] data, int at, int value) => BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(at), value);
    private static void U32(byte[] data, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
    private static byte[] Header(int size, int width, int height, double x, double y, int bits, int pixelSize)
    {
        byte[] data = new byte[checked(size + pixelSize)]; I32(data, 0, size); I32(data, 4, width); I32(data, 8, -height);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 1); BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), (ushort)bits);
        I32(data, 20, pixelSize); I32(data, 24, Dpi(x)); I32(data, 28, Dpi(y)); return data;
    }
    private static byte[] DibV5(int width, int height, double x, double y, byte[] pixels)
    {
        var data = Header(124, width, height, x, y, 32, pixels.Length); I32(data, 16, 3);
        U32(data, 40, 0x00ff0000); U32(data, 44, 0x0000ff00); U32(data, 48, 0x000000ff); U32(data, 52, 0xff000000);
        U32(data, 56, 0x73524742); I32(data, 108, 4); pixels.CopyTo(data, 124); return data;
    }
    private static byte[] Dib(int width, int height, double x, double y, byte[] pixels, bool fast, Action check)
    {
        int stride = checked((checked(width * 3) + 3) & ~3); var data = Header(40, width, height, x, y, 24, checked(stride * height));
        for (int row = 0; row < height; row++)
        {
            check();
            for (int column = 0; column < width; column++)
            {
                int src = (row * width + column) * 4, dst = 40 + row * stride + column * 3, alpha = pixels[src + 3];
                for (int component = 0; component < 3; component++)
                    data[dst + component] = fast ? pixels[src + component] : (byte)((pixels[src + component] * alpha + 255 * (255 - alpha) + 127) / 255);
            }
        }
        return data;
    }
}
