using System.Runtime.InteropServices;
using System.Text;
using Clockwork.Engine;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Tests.Native;

public class ActionClipboardNativeTests
{
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalFree(nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint GlobalFlags(nint memory);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "DragQueryFileW")]
    private static extern uint DragQueryFile(nint drop, uint index, StringBuilder? path, uint length);

    [Fact]
    public void File_payload_is_accepted_by_Windows_without_installing_it_on_the_clipboard()
    {
        var paths = new[] { "C:\\fixture\\中文.txt", "D:\\folder" };
        var native = new ClipboardWriteNative();
        var memory = native.Allocate(ActionClipboardFiles.Encode(paths, () => { }));
        try
        {
            Assert.Equal(2u, DragQueryFile(memory, uint.MaxValue, null, 0));
            for (uint index = 0; index < paths.Length; index++)
            {
                uint length = DragQueryFile(memory, index, null, 0);
                var path = new StringBuilder((int)length + 1);
                Assert.Equal(length, DragQueryFile(memory, index, path, length + 1)); Assert.Equal(paths[index], path.ToString());
            }
        }
        finally { native.Free(memory); }
    }
    [Fact]
    public void Empty_binary_payload_has_a_valid_owned_handle_and_needs_no_lock()
    {
        var native = new ClipboardWriteNative(); var memory = native.Allocate([]);
        try { Assert.NotEqual(0, memory); Assert.Empty(ActionClipboardReader.CopyMemory(memory)); }
        finally { native.Free(memory); }
    }
    [Fact]
    public void Oversized_native_buffer_is_rejected_before_copying()
    {
        var native = new ClipboardWriteNative(); var memory = native.Allocate(new byte[24]);
        try { Assert.Throws<System.IO.InvalidDataException>(() => ActionClipboardReader.CopyMemory(memory, 16)); }
        finally { native.Free(memory); }
    }

    [Fact]
    public void Hglobal_read_copies_owned_memory_and_releases_the_lock_without_freeing_the_handle()
    {
        var bytes = Encoding.Unicode.GetBytes("owned fixture 中文🙂\0");
        var memory = GlobalAlloc(0x42, (nuint)bytes.Length); Assert.NotEqual(0, memory);
        try
        {
            var pointer = Win32.GlobalLock(memory); Assert.NotEqual(0, pointer);
            Marshal.Copy(bytes, 0, pointer, bytes.Length); Win32.GlobalUnlock(memory);
            var first = ActionClipboardReader.CopyMemory(memory); Assert.True(first.Length >= bytes.Length); Assert.Equal(bytes, first[..bytes.Length]);
            first[0] = 0; Assert.Equal(bytes, ActionClipboardReader.CopyMemory(memory)[..bytes.Length]);
            Assert.Equal(0u, GlobalFlags(memory) & 255u);
        }
        finally { Assert.Equal(0, GlobalFree(memory)); }
    }

    [Fact]
    public void Observation_age_is_unknown_before_a_matching_notification_and_after_disposal_reset()
    {
        var age = new ClipboardChangeAge(); Assert.Equal(-1, age.Elapsed(10, 100));
        age.Observe(10, 100); Assert.Equal(42, age.Elapsed(10, 142)); Assert.Equal(-1, age.Elapsed(11, 142));
        age.Observe(0, 200); Assert.Equal(100, age.Elapsed(10, 200)); Assert.Equal(-1, age.Elapsed(0, 200));
        age.Observe(11, 300); Assert.Equal(0, age.Elapsed(11, 200)); age.Reset(); Assert.Equal(-1, age.Elapsed(11, 400));
        age.Begin(20); age.Observe(20, 500); Assert.Equal(-1, age.Elapsed(20, 600));
        age.Observe(21, 700); age.Observe(21, 800); Assert.Equal(200, age.Elapsed(21, 900));
    }

    [Fact]
    public void Test_hosts_cannot_fall_through_to_real_clipboard_access()
    {
        using var reader = new ActionClipboardReader();
        Assert.Throws<InvalidOperationException>(() => reader.Read(new("UnicodeText"), () => false));
    }

    [Fact]
    public void Existing_sta_helper_retains_its_apartment_and_exception_behavior()
    {
        ApartmentState apartment = ApartmentState.Unknown;
        SystemCommands.RunSta(() => apartment = Thread.CurrentThread.GetApartmentState()); Assert.Equal(ApartmentState.STA, apartment);
        Assert.Throws<InvalidOperationException>(() => SystemCommands.RunSta(() => throw new InvalidOperationException("fixture error")));
        bool entered = false; Assert.Throws<OperationCanceledException>(() => SystemCommands.RunSta(() => entered = true, () => true)); Assert.False(entered);
    }

    [Fact]
    public async Task Cancellable_sta_wait_returns_before_the_background_read_finishes()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var exited = new ManualResetEventSlim(); int cancelled = 0;
        var running = Task.Run(() => Assert.Throws<OperationCanceledException>(() => SystemCommands.RunSta(() =>
        {
            entered.Set(); try { release.Wait(TimeSpan.FromSeconds(10)); } finally { exited.Set(); }
        }, () => Volatile.Read(ref cancelled) != 0)));
        try
        {
            Assert.True(entered.Wait(TimeSpan.FromSeconds(5))); Interlocked.Exchange(ref cancelled, 1);
            await running.WaitAsync(TimeSpan.FromSeconds(5)); Assert.False(exited.IsSet);
        }
        finally { release.Set(); Assert.True(exited.Wait(TimeSpan.FromSeconds(5))); }
    }
}
