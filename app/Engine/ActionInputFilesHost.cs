using System.IO;
using System.Windows.Media.Imaging;
using Clockwork.Core;

namespace Clockwork.Engine;

internal static class ActionInputFilesHost
{
    internal const long ByteLimit = 64L * 1024 * 1024;
    internal static ActionClipboardWriteRequest Prepare(IReadOnlyList<string> paths, bool image, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        if (paths.Count == 0 || paths.Count > ActionClipboardFiles.CountLimit || image && paths.Count != 1) throw ActionModules.Invalid("path");
        var files = new List<string>(); FileAttributes attributes = default;
        foreach (string path in paths) {
            Check(); ActionOutputText.Content(path);
            if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(['\r', '\n', '"']) >= 0) throw ActionModules.Invalid("path");
            string full = Path.GetFullPath(path); attributes = File.GetAttributes(full); files.Add(full); Check();
        }
        if (!image) return new("files", Files: files.AsReadOnly());
        if ((attributes & FileAttributes.Directory) != 0) throw ActionModules.Invalid("image");
        using var stream = new FileStream(files[0], FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.SequentialScan);
        if (stream.Length > ByteLimit) throw ActionModules.Invalid("image");
        Check();
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnDemand);
        Check(); var frame = decoder.Frames[0];
        if (frame.PixelWidth is <= 0 or > 32768 || frame.PixelHeight is <= 0 or > 32768 || (long)frame.PixelWidth * frame.PixelHeight > 40_000_000) throw ActionModules.Invalid("image");
        var bitmap = ActionImageCodec.Detach(frame, Check); Check(); return new("image", Image: bitmap);
    }
}
