using System.Runtime.InteropServices;

namespace Clockwork.Native;

// Vtable order and pointer widths follow the Windows SDK's ShObjIdl_core.h.
[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellSelectionServices
{
    [PreserveSig] int QueryService(in Guid service, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out object value);
}
[ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellSelectionBrowser
{
    [PreserveSig] int GetWindow(out nint window);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
    [PreserveSig] int InsertMenus(nint menu, nint widths);
    [PreserveSig] int SetMenu(nint menu, nint oleMenu, nint active);
    [PreserveSig] int RemoveMenus(nint menu);
    [PreserveSig] int SetStatusText([MarshalAs(UnmanagedType.LPWStr)] string text);
    [PreserveSig] int EnableModeless([MarshalAs(UnmanagedType.Bool)] bool enable);
    [PreserveSig] int TranslateAccelerator(nint message, ushort id);
    [PreserveSig] int BrowseObject(nint pidl, uint flags);
    [PreserveSig] int GetViewStateStream(uint mode, out nint stream);
    [PreserveSig] int GetControlWindow(uint id, out nint window);
    [PreserveSig] int SendControlMsg(uint id, uint message, nuint wParam, nint lParam, out nint result);
    [PreserveSig] int QueryActiveShellView(out IShellSelectionView view);
    [PreserveSig] int OnViewWindowActive(IShellSelectionView view);
    [PreserveSig] int SetToolbarItems(nint buttons, uint count, uint flags);
}
[ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellSelectionView
{
    [PreserveSig] int GetWindow(out nint window);
    [PreserveSig] int ContextSensitiveHelp([MarshalAs(UnmanagedType.Bool)] bool enter);
    [PreserveSig] int TranslateAccelerator(nint message);
    [PreserveSig] int EnableModeless([MarshalAs(UnmanagedType.Bool)] bool enable);
    [PreserveSig] int UIActivate(uint state);
    [PreserveSig] int Refresh();
    [PreserveSig] int CreateViewWindow(IShellSelectionView? previous, in ShellSelectionFolderSettings settings, IShellSelectionBrowser browser, in ShellSelectionRect rect, out nint window);
    [PreserveSig] int DestroyViewWindow();
    [PreserveSig] int GetCurrentInfo(out ShellSelectionFolderSettings settings);
    [PreserveSig] int AddPropertySheetPages(uint reserved, nint callback, nint parameter);
    [PreserveSig] int SaveViewState();
    [PreserveSig] int SelectItem(nint pidl, uint flags);
    [PreserveSig] int GetItemObject(uint item, in Guid iid, [MarshalAs(UnmanagedType.Interface)] out object value);
}
[StructLayout(LayoutKind.Sequential)] internal readonly record struct ShellSelectionFolderSettings(uint ViewMode, uint Flags);
[StructLayout(LayoutKind.Sequential)] internal struct ShellSelectionRect { internal int Left, Top, Right, Bottom; }

internal sealed class ShellComScope : IDisposable
{
    private readonly List<object> _objects = [];
    internal T Own<T>(T value) where T : class { _objects.Add(value); return value; }
    public void Dispose()
    {
        for (int i = _objects.Count - 1; i >= 0; i--)
            if (Marshal.IsComObject(_objects[i])) Marshal.ReleaseComObject(_objects[i]);
        _objects.Clear();
    }
}
[ComImport, Guid("CDE725B0-CCC9-4519-917E-325D72FAB4CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellSelectionFolderView
{
    [PreserveSig] int GetCurrentViewMode(out uint mode);
    [PreserveSig] int SetCurrentViewMode(uint mode);
    [PreserveSig] int GetFolder(in Guid iid, [MarshalAs(UnmanagedType.Interface)] out object folder);
    [PreserveSig] int Item(int index, out nint pidl);
    [PreserveSig] int ItemCount(uint flags, out int count);
    [PreserveSig] int Items(uint flags, in Guid iid, out IShellSelectionEnum items);
}
[ComImport, Guid("000214F2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellSelectionEnum
{
    [PreserveSig] int Next(uint count, out nint pidl, out uint fetched);
}
[ComImport, Guid("1AC3D9F0-175C-11D1-95BE-00609797EA4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IShellSelectionFolder
{
    [PreserveSig] int GetClassId(out Guid id);
    [PreserveSig] int Initialize(nint pidl);
    [PreserveSig] int GetCurFolder(out nint pidl);
}
