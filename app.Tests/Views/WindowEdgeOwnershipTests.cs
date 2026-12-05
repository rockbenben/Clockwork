using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class WindowEdgeOwnershipTests(WpfHost host)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(int ex, string name, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string name, nint value);
    private delegate int PropCallback(nint window, nint name, nint value, nint data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int EnumPropsEx(nint window, PropCallback callback, nint data);
    private static nint Create() { nint h = CreateWindowEx(0, "STATIC", "owned edge metadata", 0x00cf0000, -10000, -10000, 220, 160, 0, 0, 0, 0); Assert.NotEqual(0, h); return h; }
    private static List<string> Properties(nint h)
    {
        var names = new List<string>(); EnumPropsEx(h, (_, name, value, data) => { if (name.ToInt64() > 0xffff && Marshal.PtrToStringUni(name) is { } text && text.StartsWith("Clockwork.Edge.", StringComparison.Ordinal)) names.Add(text); return 1; }, 0); return names;
    }
    [Fact]
    public void Owned_window_properties_preserve_signed_coordinates_and_remove_zero_valued_fields_on_clear()
    {
        host.Invoke(() => {
            nint h = Create();
            try {
                using var lease = WindowEdgeOwnership.Acquire(h.ToInt64()); var state = WindowEdgeNative.Snapshot(h.ToInt64(), null); Assert.NotNull(state); Assert.False(state.Supported);
                lease.Initialize(state); lease.SaveShown(new(-1900, -400, -1500, 200), true);
                Assert.Equal(new(-1900, -400, -1500, 200), lease.Shown); Assert.Equal(1, lease.Get("Hidden")); Assert.True(WindowEdgeOwnership.LiveOwner(h.ToInt64()));
                lease.SaveShown(lease.Shown, false); Assert.Contains("Clockwork.Edge.Hidden", Properties(h)); Assert.Contains("Clockwork.Edge.ColorChanged", Properties(h));
                lease.Clear(); Assert.Empty(Properties(h)); Assert.False(lease.Current);
            } finally { Assert.True(DestroyWindow(h)); }
        });
    }
    [Fact]
    public void A_released_incomplete_session_keeps_recoverable_data_but_does_not_claim_to_be_a_live_owner()
    {
        host.Invoke(() => {
            nint h = Create();
            try {
                using (var first = WindowEdgeOwnership.Acquire(h.ToInt64())) { first.Initialize(WindowEdgeNative.Snapshot(h.ToInt64(), null)!); first.SaveShown(new(10, 20, 210, 220), true); }
                Assert.True(WindowEdgeOwnership.HasData(h.ToInt64())); Assert.False(WindowEdgeOwnership.LiveOwner(h.ToInt64()));
                using var next = WindowEdgeOwnership.Acquire(h.ToInt64()); Assert.True(next.Stale); Assert.Equal(new(10, 20, 210, 220), next.Shown); next.Clear(); Assert.Empty(Properties(h));
            } finally { Assert.True(DestroyWindow(h)); }
        });
    }
    [Fact]
    public void A_lost_nonce_never_removes_another_owners_window_properties()
    {
        host.Invoke(() => {
            nint h = Create();
            try {
                var lease = WindowEdgeOwnership.Acquire(h.ToInt64()); lease.Initialize(WindowEdgeNative.Snapshot(h.ToInt64(), null)!);
                Assert.True(SetProp(h, "Clockwork.Edge.Nonce", 42)); Assert.False(lease.Current); lease.Dispose(); Assert.Contains("Clockwork.Edge.Nonce", Properties(h));
            } finally { Assert.True(DestroyWindow(h)); }
        });
    }
    [Fact]
    public void A_separate_process_cannot_acquire_the_windows_mutex_while_its_owner_is_alive()
    {
        host.Invoke(() => {
            nint h = Create();
            try {
                using var lease = WindowEdgeOwnership.Acquire(h.ToInt64()); lease.Initialize(WindowEdgeNative.Snapshot(h.ToInt64(), null)!);
                var start = new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe")) {
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden };
                start.Environment["CW_EDGE_TEST_MUTEX"] = "Local\\Clockwork.Edge.Window." + unchecked((ulong)h.ToInt64()).ToString(System.Globalization.CultureInfo.InvariantCulture);
                foreach (string argument in new[] { "-NoProfile", "-NonInteractive", "-Command", "$m=[Threading.Mutex]::OpenExisting($env:CW_EDGE_TEST_MUTEX); try { if($m.WaitOne(0)) { $m.ReleaseMutex(); exit 7 }; exit 0 } finally { $m.Dispose() }" }) start.ArgumentList.Add(argument);
                using var child = Process.Start(start); Assert.NotNull(child);
                if (!child.WaitForExit(10000)) { child.Kill(); Assert.Fail("owned mutex probe did not exit"); }
                Assert.Equal(0, child.ExitCode); Assert.True(lease.Current); lease.Clear();
            } finally { Assert.True(DestroyWindow(h)); }
        });
    }
    [Fact]
    public void Production_enable_rejects_the_applications_own_windows_before_taking_ownership()
    {
        host.Invoke(() => {
            nint h = Create();
            try { Assert.Throws<InvalidOperationException>(() => new WindowEdgeNative().Open(h.ToInt64())); Assert.Empty(Properties(h)); }
            finally { Assert.True(DestroyWindow(h)); }
        });
    }
}
