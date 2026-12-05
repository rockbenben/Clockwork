using System.IO;
using System.Windows.Media.Imaging;

namespace Clockwork.Core;

public static class ActionImages
{
    public static bool IsImage(object? value) => value is BitmapSource or System.Drawing.Image;

    public static BitmapSource? Convert(object? value)
    {
        if (value == null) return null;
        if (value is BitmapSource bitmap)
        {
            if (bitmap.IsFrozen) return bitmap;
            var copy = bitmap.CloneCurrentValue(); copy.Freeze(); return copy;
        }
        if (value is System.Drawing.Image drawing)
        {
            using var stream = new MemoryStream(); drawing.Save(stream, System.Drawing.Imaging.ImageFormat.Png); stream.Position = 0;
            var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad); frame.Freeze(); return frame;
        }
        throw ActionModules.Invalid("Image");
    }
}
