using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal static class ActionFileSelection
{
    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)] private static extern int StrCmpLogicalW(string first, string second);
    internal static int NaturalCompare(string first, string second) => StrCmpLogicalW(first, second);
    internal static ActionSelectedFilesResult Select(nint target, ActionSelectedFilesRequest request, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native file selection requires an explicit test replacement");
        try
        {
            if (cancelled()) throw new OperationCanceledException();
            if (request.Operation == "setSelection")
            {
                nint window = request.WindowHandle == 0 ? target : checked((nint)request.WindowHandle);
                return new(true, [], ShellFileSelection.Set(window, request.PathList, request.WindowHandle == 0, cancelled));
            }
            ActionSelectedFiles.Operation(request.Operation); ActionSelectedFiles.SortType(request.SortType);
            return Read(request, () => ShellFileSelection.Read(target, cancelled), () => Copy(target, request.WaitMs, cancelled), Metadata, NaturalCompare, cancelled);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { return new(false, [], Error: error.Message, ErrorCode: error is ActionSelectionException selection ? selection.Code : "SELECTION_FAILED") { Cause = error }; }
    }
    internal static ActionSelectedFilesResult Read(ActionSelectedFilesRequest request, Func<IReadOnlyList<string>?> shell, Func<IReadOnlyList<string>> copy,
        Func<string, SelectedFileMetadata> metadata, Comparison<string> natural, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); IReadOnlyList<string>? selected;
        try { selected = shell(); }
        catch (OperationCanceledException) { throw; }
        catch { Check(); selected = null; }
        Check(); selected ??= copy(); Check();
        var paths = ActionSelectedFiles.CheckedPaths(selected, Check);
        paths = ActionSelectedFiles.Sort(paths, request.SortType, metadata, natural, Check);
        return new(paths.Length > 0, paths);
    }
    private static IReadOnlyList<string> Copy(nint target, int waitMs, Func<bool> cancelled)
    {
        using var gate = ActionClipboardGate.Enter(cancelled);
        using var input = ActionSelectionText.CreateCopySession(target, cancelled);
        var copied = ActionSelectionText.CopyResult(new(waitMs, "files"), input, new SelectionTextClipboard(), cancelled, cancelled, _ => { },
            () => Environment.TickCount64, ms => { Thread.Sleep(ms); return !cancelled(); }, restore: false);
        if (cancelled()) throw new OperationCanceledException();
        return copied?.Buffer == null ? [] : ActionClipboardFiles.Decode(copied.Buffer, () => { if (cancelled()) throw new OperationCanceledException(); });
    }
    private static SelectedFileMetadata Metadata(string path)
    {
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.Directory)) return new(true, 0, default, default, default);
        var file = new FileInfo(path);
        return new(false, file.Length, file.CreationTimeUtc, file.LastAccessTimeUtc, file.LastWriteTimeUtc);
    }
}
