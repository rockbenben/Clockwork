using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ExplorerPathOwnedTests(WpfHost host)
{
    [ComImport, Guid("DFD3B6B5-C10C-4BE9-85F6-A66969F402F6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITestExplorerBrowser
    {
        [PreserveSig] int Initialize(nint parent, in ShellSelectionRect rect, in ShellSelectionFolderSettings settings);
        [PreserveSig] int Destroy();
        [PreserveSig] int SetRect(nint positions, ShellSelectionRect rect);
        [PreserveSig] int SetPropertyBag([MarshalAs(UnmanagedType.LPWStr)] string name);
        [PreserveSig] int SetEmptyText([MarshalAs(UnmanagedType.LPWStr)] string text);
        [PreserveSig] int SetFolderSettings(in ShellSelectionFolderSettings settings);
        [PreserveSig] int Advise(nint events, out uint cookie);
        [PreserveSig] int Unadvise(uint cookie);
        [PreserveSig] int SetOptions(uint options);
        [PreserveSig] int GetOptions(out uint options);
        [PreserveSig] int BrowseToIDList(nint pidl, uint flags);
        [PreserveSig] int BrowseToObject(nint value, uint flags);
        [PreserveSig] int FillFromObject(nint value, uint flags);
        [PreserveSig] int RemoveAll();
        [PreserveSig] int GetCurrentView(in Guid iid, out IShellSelectionView view);
    }
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHParseDisplayName(string path, nint context, out nint pidl, uint attributes, out uint actual);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [Fact]
    public void Native_same_browser_navigation_changes_only_the_owned_control_without_activating_it()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-explorer-path-" + Guid.NewGuid().ToString("N"));
        string first = Path.Combine(directory, "first"), second = Path.Combine(directory, "second"); Directory.CreateDirectory(first); Directory.CreateDirectory(second);
        try
        {
            host.Invoke(() => {
                nint foreground = GetForegroundWindow();
                var window = new Window { Width = 480, Height = 300, Left = -10000, Top = -10000, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
                using var scope = new ShellComScope(); ITestExplorerBrowser? explorer = null; bool initialized = false;
                try
                {
                    window.Show(); window.UpdateLayout(); nint parent = new WindowInteropHelper(window).Handle;
                    object instance = scope.Own(Activator.CreateInstance(Type.GetTypeFromCLSID(new("71F96385-DDD6-48D3-A0C1-AE06E8B055FB"), true)!)!);
                    explorer = (ITestExplorerBrowser)instance; Marshal.ThrowExceptionForHR(explorer.SetOptions(0x80 | 0x8 | 0x40));
                    Marshal.ThrowExceptionForHR(explorer.Initialize(parent, new() { Right = 460, Bottom = 240 }, new(4, 0))); initialized = true;
                    Marshal.ThrowExceptionForHR(SHParseDisplayName(first, 0, out nint pidl, 0, out _));
                    try { Marshal.ThrowExceptionForHR(explorer.BrowseToIDList(pidl, 0x00080001)); } finally { Marshal.FreeCoTaskMem(pidl); }
                    IShellSelectionView WaitForPath(string path)
                    {
                        var timer = System.Diagnostics.Stopwatch.StartNew();
                        while (timer.ElapsedMilliseconds < 5000)
                        {
                            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                            int hr = explorer.GetCurrentView(typeof(IShellSelectionView).GUID, out var view);
                            if (hr < 0 || view == null) continue;
                            if (ShellViewLocation.FileSystemPath(view) == path) return scope.Own(view);
                            Marshal.ReleaseComObject(view);
                        }
                        throw new TimeoutException("Owned Explorer navigation did not reach its test folder.");
                    }
                    var initialView = WaitForPath(first);
                    var services = (IShellSelectionServices)initialView;
                    Marshal.ThrowExceptionForHR(services.QueryService(new("4C96BE40-915C-11CF-99D3-00AA004AE837"), typeof(IShellSelectionBrowser).GUID, out object browserObject)); scope.Own(browserObject);
                    var browser = (IShellSelectionBrowser)browserObject; Marshal.ThrowExceptionForHR(browser.GetWindow(out nint browserWindow));
                    Assert.Equal(parent, GetAncestor(browserWindow, 2));
                    int admissions = 0; ShellExplorerPath.Navigate(browser, second, () => { }, () => admissions++);
                    var finalView = WaitForPath(second); Assert.Equal(second, ShellViewLocation.ParsingName(finalView));
                    Assert.Equal(1, admissions); DesktopForegroundChecks.AssertUnchanged(foreground, GetForegroundWindow());
                    var missing = Assert.Throws<ExplorerPathException>(() => ShellExplorerPath.Navigate(browser, Path.Combine(directory, "missing"), () => { }, () => admissions++));
                    Assert.Equal("FILE_NOT_FOUND", missing.Code); Assert.Equal(1, admissions);
                    Assert.Throws<OperationCanceledException>(() => ShellExplorerPath.Navigate(browser, first, () => throw new OperationCanceledException(), () => admissions++));
                    Assert.Equal(second, ShellViewLocation.FileSystemPath(finalView)); Assert.Equal(1, admissions); DesktopForegroundChecks.AssertUnchanged(foreground, GetForegroundWindow());
                }
                finally { if (initialized) Marshal.ThrowExceptionForHR(explorer!.Destroy()); window.Close(); }
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
