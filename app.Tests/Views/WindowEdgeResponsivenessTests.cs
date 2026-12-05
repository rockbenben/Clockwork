using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class WindowEdgeResponsivenessTests(WpfHost host)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(int ex, string name, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern int GetMessage(out Message message, nint window, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref Message message);
    [DllImport("user32.dll")] private static extern nint DispatchMessage(ref Message message);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint region);
    [StructLayout(LayoutKind.Sequential)] private struct Message { internal nint Window; internal uint Id; internal nint WParam, LParam; internal uint Time; internal int X, Y; internal uint Private; }
    private sealed class Target : IDisposable
    {
        private readonly ManualResetEventSlim _ready = new(), _blocked = new(), _resume = new(true);
        private readonly Thread _thread;
        private uint _id;
        private Exception? _error;
        internal nint Handle { get; private set; }
        internal Target()
        {
            _thread = new Thread(() => {
                try {
                    _id = GetCurrentThreadId(); Handle = CreateWindowEx(0, "STATIC", "owned responsiveness target", 0, -10000, -10000, 100, 100, 0, 0, 0, 0);
                    if (Handle == 0) throw new InvalidOperationException("test window creation failed");
                    _ready.Set();
                    while (GetMessage(out var message, 0, 0, 0) > 0) {
                        if (message.Id == 0x8001) { _blocked.Set(); _resume.Wait(); }
                        else { TranslateMessage(ref message); DispatchMessage(ref message); }
                    }
                }
                catch (Exception ex) { _error = ex; }
                finally { if (Handle != 0) DestroyWindow(Handle); _ready.Set(); }
            }) { IsBackground = true };
            _thread.Start(); Assert.True(_ready.Wait(3000)); Assert.Null(_error); Assert.NotEqual(0, Handle);
        }
        internal void Block() { _resume.Reset(); Assert.True(PostThreadMessage(_id, 0x8001, 0, 0)); Assert.True(_blocked.Wait(3000)); }
        internal void Resume() => _resume.Set();
        public void Dispose()
        {
            Resume(); Assert.True(PostThreadMessage(_id, 0x12, 0, 0)); Assert.True(_thread.Join(3000)); Assert.Null(_error);
            _ready.Dispose(); _blocked.Dispose(); _resume.Dispose();
        }
    }
    private void Owned(Action<Target, WindowEdgeOwnership, WindowEdgeRegion, string> check)
    {
        host.Invoke(() => {
            using var target = new Target(); string folder = Path.Combine(Path.GetTempPath(), "cw-edge-responsive-" + Guid.NewGuid().ToString("N"));
            using var lease = WindowEdgeOwnership.Acquire(target.Handle, folder); lease.Initialize(WindowEdgeNative.Snapshot(target.Handle, null)!); var region = new WindowEdgeRegion(lease);
            try { check(target, lease, region, folder); }
            finally { target.Resume(); region.Restore(); lease.Clear(); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        });
    }
    private static void CustomRegion(Target target)
    {
        nint custom = CreateRectRgn(2, 3, 98, 99); Assert.NotEqual(0, custom);
        if (SetWindowRgn(target.Handle, custom, false) == 0) { DeleteObject(custom); Assert.Fail("test-owned custom region was rejected"); }
    }
    [Fact]
    public void An_unresponsive_target_fails_before_clipping_or_creating_recovery_data_and_can_be_retried()
    {
        Owned((target, lease, region, folder) => {
            CustomRegion(target); byte[]? original = WindowEdgeRegion.Read(target.Handle); target.Block(); var timer = Stopwatch.StartNew();
            Assert.Throws<InvalidOperationException>(() => region.Crop(new(0, 0, 100, 100), new(0, 0, 4, 100))); timer.Stop();
            Assert.True(timer.ElapsedMilliseconds < 1500, "an already stalled queue must not enter the synchronous region setter");
            Assert.False(region.Active); Assert.Equal(0, lease.Get("RegionId")); Assert.False(Directory.Exists(folder)); Assert.Equal(original, WindowEdgeRegion.Read(target.Handle));
            target.Resume(); region.Crop(new(0, 0, 100, 100), new(0, 0, 4, 100)); Assert.True(region.Active); Assert.True(region.Restore()); Assert.Equal(original, WindowEdgeRegion.Read(target.Handle));
        });
    }
    [Fact]
    public void Recovery_of_a_stalled_target_keeps_the_clip_record_until_the_target_responds_again()
    {
        Owned((target, lease, region, folder) => {
            CustomRegion(target);
            byte[]? original = WindowEdgeRegion.Read(target.Handle); region.Crop(new(0, 0, 100, 100), new(0, 0, 4, 100)); byte[]? clipped = WindowEdgeRegion.Read(target.Handle);
            target.Block(); var timer = Stopwatch.StartNew(); Assert.Throws<InvalidOperationException>(() => region.Restore()); timer.Stop();
            Assert.True(timer.ElapsedMilliseconds < 1500); Assert.True(region.Active); Assert.True(region.Expected); Assert.Equal(clipped, WindowEdgeRegion.Read(target.Handle)); Assert.Single(Directory.GetFiles(folder)); Assert.NotEqual(0, lease.Get("RegionId"));
            target.Resume(); Assert.True(region.Restore()); Assert.Equal(original, WindowEdgeRegion.Read(target.Handle)); Assert.False(region.Active); Assert.Empty(Directory.GetFiles(folder));
        });
    }
}
