using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Clockwork.Native;

internal static class ShellViewLocation
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDListEx(nint pidl, StringBuilder path, uint capacity, uint flags);
    [DllImport("shell32.dll")] private static extern int SHGetNameFromIDList(nint pidl, uint type, out nint text);
    internal static nint AbsolutePidl(IShellSelectionView view)
    {
        using var scope = new ShellComScope();
        Marshal.ThrowExceptionForHR(((IShellSelectionFolderView)view).GetFolder(typeof(IShellSelectionFolder).GUID, out object folder)); scope.Own(folder);
        Marshal.ThrowExceptionForHR(((IShellSelectionFolder)folder).GetCurFolder(out nint pidl)); return pidl;
    }
    internal static string ParsingName(IShellSelectionView view)
    {
        nint pidl = AbsolutePidl(view);
        try { return ParsingName(pidl); } finally { Marshal.FreeCoTaskMem(pidl); }
    }
    internal static string ParsingName(nint pidl)
    {
        Marshal.ThrowExceptionForHR(SHGetNameFromIDList(pidl, 0x80028000, out nint text));
        try { return Marshal.PtrToStringUni(text) ?? ""; } finally { Marshal.FreeCoTaskMem(text); }
    }
    internal static string? FileSystemPath(nint pidl)
    {
        var text = new StringBuilder(32768);
        return SHGetPathFromIDListEx(pidl, text, (uint)text.Capacity, 0) && Path.IsPathFullyQualified(text.ToString()) ? text.ToString() : null;
    }
    internal static string? FileSystemPath(IShellSelectionView view)
    {
        nint pidl = AbsolutePidl(view);
        try { return FileSystemPath(pidl); } finally { Marshal.FreeCoTaskMem(pidl); }
    }
}
