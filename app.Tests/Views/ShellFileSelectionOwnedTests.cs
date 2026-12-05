using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ShellFileSelectionOwnedTests(WpfHost host)
{
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITestShellItem
    {
        [PreserveSig] int BindToHandler(nint context, in Guid handler, in Guid iid, out IShellSelectionView view);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string name, nint context, in Guid iid, out ITestShellItem item);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint window, int command);
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Browser(nint handle) : IShellSelectionBrowser
    {
        public int GetWindow(out nint window) { window = handle; return 0; }
        public int ContextSensitiveHelp(bool enter) => unchecked((int)0x80004001);
        public int InsertMenus(nint menu, nint widths) => unchecked((int)0x80004001);
        public int SetMenu(nint menu, nint oleMenu, nint active) => 0;
        public int RemoveMenus(nint menu) => 0;
        public int SetStatusText(string text) => 0;
        public int EnableModeless(bool enable) => 0;
        public int TranslateAccelerator(nint message, ushort id) => 1;
        public int BrowseObject(nint pidl, uint flags) => unchecked((int)0x80004001);
        public int GetViewStateStream(uint mode, out nint stream) { stream = 0; return unchecked((int)0x80004001); }
        public int GetControlWindow(uint id, out nint window) { window = 0; return unchecked((int)0x80004001); }
        public int SendControlMsg(uint id, uint message, nuint wParam, nint lParam, out nint result) { result = 0; return unchecked((int)0x80004001); }
        public int QueryActiveShellView(out IShellSelectionView view) { view = null!; return unchecked((int)0x80004001); }
        public int OnViewWindowActive(IShellSelectionView view) => 0;
        public int SetToolbarItems(nint buttons, uint count, uint flags) => 0;
    }
    [Fact]
    public void Owned_shell_view_reads_sets_and_clears_only_a_temporary_folder_without_activation()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-owned-shell-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        string one = Path.Combine(directory, "one.txt"), two = Path.Combine(directory, "two.txt"), other = Path.Combine(directory, "other.bin");
        File.WriteAllText(one, "1"); File.WriteAllText(two, "22"); File.WriteAllText(other, "3");
        try
        {
            host.Invoke(() => {
                nint before = GetForegroundWindow();
                var window = new Window { Width = 420, Height = 260, Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
                using var scope = new ShellComScope(); IShellSelectionView? view = null; bool created = false;
                try
                {
                    window.Show(); window.UpdateLayout(); nint parent = new WindowInteropHelper(window).Handle;
                    Guid itemId = typeof(ITestShellItem).GUID, viewId = typeof(IShellSelectionView).GUID, handler = new("3981E226-F559-11D3-8E3A-00C04F6837D5");
                    Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(directory, 0, itemId, out var item)); scope.Own(item);
                    Marshal.ThrowExceptionForHR(item.BindToHandler(0, handler, viewId, out view)); scope.Own(view);
                    var browser = new Browser(parent); var rect = new ShellSelectionRect { Right = 400, Bottom = 200 };
                    Assert.Equal(8, Marshal.SizeOf<ShellSelectionFolderSettings>()); Assert.Equal(16, Marshal.SizeOf<ShellSelectionRect>());
                    Marshal.ThrowExceptionForHR(view.CreateViewWindow(null, new(4, 0), browser, rect, out nint child)); created = true;
                    ShowWindow(child, 4);
                    Marshal.ThrowExceptionForHR(view.UIActivate(1));
                    using var adapter = new ShellFileSelection.ShellFolderView(view, new ShellComScope(), () => { }, browser);
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    while (adapter.Paths(true).Count < 3 && timer.ElapsedMilliseconds < 3000)
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    Assert.Equal(new[] { one, two, other }.Order(), adapter.Paths(true).Order());
                    Assert.Equal(2, ShellFileSelection.Set(adapter, "regex:txt$", () => { }, () => { }));
                    Assert.Equal(new[] { one, two }.Order(), adapter.Paths(false).Order());
                    Assert.Equal(1, ShellFileSelection.Set(adapter, other, () => { }, () => { })); Assert.Equal(other, Assert.Single(adapter.Paths(false)));
                    Assert.Equal(0, ShellFileSelection.Set(adapter, "missing.txt", () => { }, () => { })); Assert.Empty(adapter.Paths(false));
                    GC.KeepAlive(browser); DesktopForegroundChecks.AssertUnchanged(before, GetForegroundWindow());
                }
                finally { if (created) Marshal.ThrowExceptionForHR(view!.DestroyViewWindow()); window.Close(); }
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
