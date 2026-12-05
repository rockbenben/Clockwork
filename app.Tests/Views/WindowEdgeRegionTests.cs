using System.IO;
using System.Runtime.InteropServices;
using System.Reflection;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class WindowEdgeRegionTests(WpfHost host)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(int ex, string name, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string name, nint value);
    [DllImport("user32.dll")] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("gdi32.dll")] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint region);
    private static void Region(nint window, int left, int top, int right, int bottom)
    {
        nint r = CreateRectRgn(left, top, right, bottom); Assert.NotEqual(0, r);
        if (SetWindowRgn(window, r, false) == 0) { DeleteObject(r); Assert.Fail("test-owned region was rejected"); }
    }
    private void Owned(Action<nint, string> check, bool rtl = false)
    {
        host.Invoke(() => {
            string folder = Path.Combine(Path.GetTempPath(), "cw-edge-region-" + Guid.NewGuid().ToString("N"));
            nint window = CreateWindowEx(rtl ? 0x400000 : 0, "STATIC", "owned edge region", 0, -10000, -10000, 100, 100, 0, 0, 0, 0);
            Assert.NotEqual(0, window);
            try { check(window, folder); }
            finally { Assert.True(DestroyWindow(window)); if (Directory.Exists(folder)) Directory.Delete(folder, true); }
        });
    }
    private static WindowEdgeOwnership Lease(nint window, string folder)
    {
        var lease = WindowEdgeOwnership.Acquire(window.ToInt64(), folder); lease.Initialize(WindowEdgeNative.Snapshot(window.ToInt64(), null)!); return lease;
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void A_plain_window_keeps_only_the_requested_strip_and_restores_without_a_backup(bool rtl)
    {
        Owned((window, folder) => {
            using var lease = Lease(window, folder); var region = new WindowEdgeRegion(lease); Assert.Null(WindowEdgeRegion.Read(window));
            region.Crop(new(10, 20, 110, 120), new(10, 20, 14, 120)); Assert.True(region.Active); Assert.True(region.Expected);
            byte[] data = WindowEdgeRegion.Read(window)!; Assert.Equal(rtl ? 96 : 0, BitConverter.ToInt32(data, 16)); Assert.Equal(rtl ? 100 : 4, BitConverter.ToInt32(data, 24));
            Assert.False(Directory.Exists(folder)); Assert.True(region.Restore()); Assert.Null(WindowEdgeRegion.Read(window)); Assert.False(region.Active); lease.Clear();
        }, rtl);
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Custom_region_is_intersected_and_restored_byte_for_byte_including_RTL(bool rtl)
    {
        Owned((window, folder) => {
            Region(window, 2, 7, 98, 90); byte[] original = WindowEdgeRegion.Read(window)!;
            using var lease = Lease(window, folder); var region = new WindowEdgeRegion(lease);
            region.Crop(new(10, 20, 110, 120), new(10, 20, 14, 120)); Assert.True(region.Expected); Assert.Single(Directory.GetFiles(folder));
            byte[] cropped = WindowEdgeRegion.Read(window)!; Assert.Equal(rtl ? 96 : 2, BitConverter.ToInt32(cropped, 16)); Assert.Equal(rtl ? 98 : 4, BitConverter.ToInt32(cropped, 24));
            Assert.True(region.Restore()); Assert.Equal(original, WindowEdgeRegion.Read(window)); Assert.Empty(Directory.GetFiles(folder)); lease.Clear();
        }, rtl);
    }
    [Fact]
    public void A_new_owner_can_restore_a_released_incomplete_custom_region_from_its_durable_record()
    {
        Owned((window, folder) => {
            Region(window, 2, 7, 98, 90); byte[] original = WindowEdgeRegion.Read(window)!;
            using (var first = Lease(window, folder)) new WindowEdgeRegion(first).Crop(new(0, 0, 100, 100), new(0, 0, 4, 100));
            using var next = WindowEdgeOwnership.Acquire(window, folder); Assert.True(next.Stale);
            Assert.True(new WindowEdgeRegion(next).Restore()); Assert.Equal(original, WindowEdgeRegion.Read(window)); Assert.Empty(Directory.GetFiles(folder)); next.Clear();
        });
    }
    [Fact]
    public void A_region_changed_by_the_target_is_preserved_instead_of_overwritten()
    {
        Owned((window, folder) => {
            Region(window, 2, 7, 98, 90); using var lease = Lease(window, folder); var region = new WindowEdgeRegion(lease);
            region.Crop(new(0, 0, 100, 100), new(0, 0, 4, 100)); Region(window, 10, 15, 75, 80); byte[] changed = WindowEdgeRegion.Read(window)!;
            Assert.False(region.Expected); Assert.False(region.Restore()); Assert.Equal(changed, WindowEdgeRegion.Read(window)); Assert.Empty(Directory.GetFiles(folder)); Assert.False(region.Active); lease.Clear();
        });
    }
    [Theory]
    [InlineData(false)] [InlineData(true)]
    public void Missing_or_corrupt_backup_restores_visibility_and_reports_loss_of_the_custom_region(bool corrupt)
    {
        Owned((window, folder) => {
            Region(window, 2, 7, 98, 90); using var lease = Lease(window, folder); var region = new WindowEdgeRegion(lease);
            region.Crop(new(0, 0, 100, 100), new(0, 0, 4, 100)); string file = Directory.GetFiles(folder).Single();
            if (corrupt) { byte[] bytes = File.ReadAllBytes(file); bytes[^1] ^= 1; File.WriteAllBytes(file, bytes); } else File.Delete(file);
            Assert.Throws<InvalidOperationException>(() => region.Restore()); Assert.Null(WindowEdgeRegion.Read(window)); Assert.False(region.Active); Assert.Empty(Directory.GetFiles(folder)); lease.Clear();
        });
    }
    [Fact]
    public void Backup_creation_failure_does_not_change_the_window_region_or_leave_an_active_record()
    {
        Owned((window, folder) => {
            File.WriteAllText(folder, "not a directory");
            try {
                Region(window, 2, 7, 98, 90); byte[] original = WindowEdgeRegion.Read(window)!;
                using var lease = Lease(window, folder); var region = new WindowEdgeRegion(lease);
                Assert.Throws<IOException>(() => region.Crop(new(0, 0, 100, 100), new(0, 0, 4, 100))); Assert.Equal(original, WindowEdgeRegion.Read(window)); Assert.False(region.Active); lease.Clear();
            } finally { File.Delete(folder); }
        });
    }
    [Fact]
    public void A_target_region_change_while_reveal_is_pending_stops_the_native_session_without_overwriting_it()
    {
        Owned((window, folder) => {
            using var lease = Lease(window, folder);
            var type = typeof(WindowEdgeNative).GetNestedType("Session", BindingFlags.NonPublic)!;
            var session = (IWindowEdgeSession)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [lease], null)!;
            try {
                var state = session.Read(null)!; var bounds = state.Bounds;
                session.Move(bounds, state, new(bounds.Left, bounds.Top, bounds.Left + 4, bounds.Bottom));
                Region(window, 10, 15, 75, 80); byte[] changed = WindowEdgeRegion.Read(window)!;
                session.Move(bounds, state, null);
                Assert.Throws<InvalidOperationException>(() => session.Read(null)); Assert.Equal(changed, WindowEdgeRegion.Read(window));
            } finally { session.Release(true); }
        });
    }
    [Fact]
    public void Losing_a_nonce_on_the_same_target_keeps_the_recovery_file_for_the_next_owner()
    {
        Owned((window, folder) => {
            Region(window, 2, 7, 98, 90); using var lease = Lease(window, folder); var region = new WindowEdgeRegion(lease);
            region.Crop(new(0, 0, 100, 100), new(0, 0, 4, 100)); byte[] cropped = WindowEdgeRegion.Read(window)!;
            Assert.True(SetProp(window, "Clockwork.Edge.Nonce", 42)); Assert.False(lease.Current); Assert.True(lease.SameTarget);
            region.DeleteIfTargetLost(); Assert.Single(Directory.GetFiles(folder)); Assert.Equal(cropped, WindowEdgeRegion.Read(window));
        });
    }
    [Fact]
    public void Lost_identity_prevents_region_mutation()
    {
        Owned((window, folder) => {
            using var lease = Lease(window, folder); var region = new WindowEdgeRegion(lease); lease.Clear();
            Assert.Throws<InvalidOperationException>(() => region.Crop(new(0, 0, 100, 100), new(0, 0, 4, 100))); Assert.Null(WindowEdgeRegion.Read(window));
        });
    }
}
