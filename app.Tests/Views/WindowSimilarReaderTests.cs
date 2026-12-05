using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class WindowSimilarReaderTests(WpfHost host)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(int ex, string name, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    private static nint Create() { nint window = CreateWindowEx(0, "STATIC", "owned application identity", 0x00cf0000, -10000, -10000, 220, 160, 0, 0, 0, 0); Assert.NotEqual(0, window); return window; }
    private static void SetApplication(nint window, string? application)
    {
        Guid id = typeof(WindowApplicationId.IPropertyStore).GUID;
        Marshal.ThrowExceptionForHR(WindowApplicationId.SHGetPropertyStoreForWindow(window, ref id, out var store));
        var value = new WindowApplicationId.Variant { Type = application == null ? (ushort)0 : (ushort)31, Text = application == null ? 0 : Marshal.StringToCoTaskMemUni(application) };
        try { var key = WindowApplicationId.Key; Marshal.ThrowExceptionForHR(store.SetValue(ref key, ref value)); }
        finally { Marshal.ThrowExceptionForHR(WindowApplicationId.PropVariantClear(ref value)); Marshal.ReleaseComObject(store); }
    }
    [Fact]
    public void Native_snapshot_reads_owned_process_image_class_and_windows_placement_layout_without_showing_the_window()
    {
        host.Invoke(() => {
            nint window = Create();
            try {
                Assert.Equal(44, Marshal.SizeOf<WindowSimilarReader.Placement>());
                var state = WindowSimilarReader.Read(window.ToInt64()); Assert.NotNull(state); Assert.Equal(window.ToInt64(), state.Handle); Assert.Equal((uint)Environment.ProcessId, state.Process);
                Assert.NotEqual(0u, state.Thread); Assert.True(Path.IsPathRooted(state.Image)); Assert.True(File.Exists(state.Image)); Assert.Equal("Static", state.Class, ignoreCase: true); Assert.False(state.Visible); Assert.False(state.Minimized);
                Assert.Equal(44u, WindowSimilarReader.ReadPlacement(window.ToInt64()).Length); Assert.Empty(WindowApplicationId.Read(window.ToInt64()));
            } finally { Assert.True(DestroyWindow(window)); }
        });
    }
    [Fact]
    public void Explicit_app_ids_are_read_from_owned_windows_and_a_live_change_invalidates_a_captured_candidate()
    {
        host.Invoke(() => {
            nint first = Create(), second = Create();
            try {
                SetApplication(first, "Clockwork.Owned.Identity.One"); SetApplication(second, "Clockwork.Owned.Identity.One");
                Assert.Equal("Clockwork.Owned.Identity.One", WindowApplicationId.Read(first.ToInt64()));
                var source = new WindowSimilarSource(new WindowWaitNative(), h => WindowSimilarReader.Read(h)! with { Visible = true }, visit => { visit(first.ToInt64()); visit(second.ToInt64()); });
                using var reference = source.Acquire(first.ToInt64()); var captured = source.Capture(reference, () => false);
                try {
                    Assert.Equal(2, captured.Count); Assert.All(captured, target => Assert.NotNull(target.Current()));
                    SetApplication(second, "Clockwork.Owned.Identity.Two"); Assert.Null(captured.Single(t => t.Snapshot.Handle == second.ToInt64()).Current());
                    Assert.NotNull(captured.Single(t => t.Snapshot.Handle == first.ToInt64()).Current());
                } finally { foreach (var target in captured) target.Dispose(); }
                SetApplication(second, "Clockwork.Owned.Identity.Two"); var separate = source.Capture(reference, () => false);
                try { Assert.Equal(first.ToInt64(), Assert.Single(separate).Snapshot.Handle); } finally { foreach (var target in separate) target.Dispose(); }
            }
            finally { SetApplication(first, null); SetApplication(second, null); Assert.True(DestroyWindow(second)); Assert.True(DestroyWindow(first)); }
        });
    }
    [Fact]
    public void Test_host_guards_unknown_handles_before_application_or_process_queries()
    {
        Assert.Throws<InvalidOperationException>(() => WindowSimilarReader.Read(0));
        Assert.Throws<InvalidOperationException>(() => WindowApplicationId.Read(0));
    }
}
