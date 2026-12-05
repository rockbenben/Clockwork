using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Engine;

internal interface IClipboardWriteNative
{
    int CodePage { get; }
    uint SystemLocale { get; }
    uint Register(string name);
    nint Allocate(byte[] bytes);
    void Free(nint handle);
    nint CreateOwner();
    void DestroyOwner(nint owner);
    bool Open(nint owner);
    void Empty();
    void Set(uint format, nint memory);
    void Close();
    bool ClearHistory(Func<bool> cancelled);
}

public sealed class ActionClipboardWriter
{
    public void Write(ActionClipboardWriteRequest request, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native clipboard writes require an explicit test replacement");
        Execute(request, cancelled, new ClipboardWriteNative(), ms => { Thread.Sleep(ms); return !cancelled(); });
    }

    internal static void Execute(ActionClipboardWriteRequest request, Func<bool> cancelled, IClipboardWriteNative native, Func<int, bool> wait)
    {
        using var gate = ActionClipboardGate.Enter(cancelled);
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check();
        if (request.Type == "clearHistory")
        {
            if (!native.ClearHistory(cancelled)) throw new InvalidOperationException(I18n.Strings.Get("Flow_ClipboardHistoryFailed"));
            return;
        }
        var payloads = ActionClipboardWriteEncoding.Build(request, native.CodePage, cancelled, native.SystemLocale).ToList();
        if (request.HideInHistory) {
            if (request.Type != "text") throw ActionModules.Invalid("hideInHistory");
            payloads.Insert(0, new(0, "CanIncludeInClipboardHistory", new byte[4]));
        }
        Commit(payloads, cancelled, native, wait);
    }

    internal static bool Commit(IReadOnlyList<ClipboardPayload> payloads, Func<bool> cancelled, IClipboardWriteNative native,
        Func<int, bool> wait, Func<bool>? stillOwned = null)
    {
        using var gate = ActionClipboardGate.Enter(cancelled);
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        var memory = new List<(uint Format, nint Handle)>(); var errors = new List<Exception>();
        nint owner = 0; bool opened = false, committed = false;
        try
        {
            foreach (var payload in payloads)
            {
                Check(); uint format = payload.StandardFormat != 0 ? payload.StandardFormat : native.Register(payload.Name);
                if (format == 0 || payload.StandardFormat == 0 && format < 0xc000) throw ActionModules.Invalid("customFormat: " + payload.Name);
                var handle = native.Allocate(payload.Data); if (handle == 0) throw new OutOfMemoryException();
                memory.Add((format, handle));
            }
            Check(); owner = native.CreateOwner(); if (owner == 0) throw new Win32Exception("clipboard owner window");
            for (int attempt = 0; attempt < 5; attempt++)
            {
                Check(); if (native.Open(owner)) { opened = true; break; }
                if (attempt < 4 && !wait(20)) throw new OperationCanceledException();
            }
            if (!opened) throw new Win32Exception("OpenClipboard");
            Check();
            // Ownership is checked under OpenClipboard, before the sole destructive commit boundary.
            // Once admitted, finish without cancellation or replay after EmptyClipboard.
            if (stillOwned == null || stillOwned())
            {
                Check();
                native.Empty();
                for (int index = 0; index < memory.Count; index++)
                {
                    var item = memory[index]; native.Set(item.Format, item.Handle); memory[index] = (item.Format, 0);
                }
                committed = true;
            }
        }
        catch (Exception ex) { errors.Add(ex); }
        finally
        {
            if (opened) try { native.Close(); } catch (Exception ex) { errors.Add(ex); }
            foreach (var item in memory.Where(item => item.Handle != 0))
                try { native.Free(item.Handle); } catch (Exception ex) { errors.Add(ex); }
            if (owner != 0) try { native.DestroyOwner(owner); } catch (Exception ex) { errors.Add(ex); }
        }
        if (errors.Count == 1) ExceptionDispatchInfo.Capture(errors[0]).Throw();
        if (errors.Count > 1) throw new AggregateException(errors);
        return committed;
    }
}

internal sealed class ClipboardWriteNative : IClipboardWriteNative
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowEx(int extendedStyle, string className, string title,
        int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint GlobalFree(nint memory);
    [DllImport("kernel32.dll")] private static extern uint GetSystemDefaultLCID();
    public int CodePage => (int)Win32.GetACP();
    public uint SystemLocale => GetSystemDefaultLCID();
    public uint Register(string name) => (uint)System.Windows.Forms.DataFormats.GetFormat(name).Id;
    public nint Allocate(byte[] bytes)
    {
        var memory = GlobalAlloc(0x42, (nuint)bytes.Length); if (memory == 0) throw Error("GlobalAlloc");
        // A zero-byte movable allocation is a valid discarded handle and cannot be locked.
        if (bytes.Length == 0) return memory;
        try
        {
            var data = Win32.GlobalLock(memory); if (data == 0) throw Error("GlobalLock");
            try { Marshal.Copy(bytes, 0, data, bytes.Length); } finally { Win32.GlobalUnlock(memory); }
            return memory;
        }
        catch { GlobalFree(memory); throw; }
    }
    public void Free(nint handle) { if (GlobalFree(handle) != 0) throw Error("GlobalFree"); }
    public nint CreateOwner()
    {
        var window = CreateWindowEx(0, "STATIC", "", 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
        return window != 0 ? window : throw Error("CreateWindowEx");
    }
    public void DestroyOwner(nint owner) { if (!DestroyWindow(owner)) throw Error("DestroyWindow"); }
    public bool Open(nint owner) => Win32.OpenClipboard(owner);
    public void Empty() { if (!EmptyClipboard()) throw Error("EmptyClipboard"); }
    public void Set(uint format, nint memory) { if (SetClipboardData(format, memory) == 0) throw Error("SetClipboardData"); }
    public void Close() { if (!Win32.CloseClipboard()) throw Error("CloseClipboard"); }
    public bool ClearHistory(Func<bool> cancelled) => ActionClipboardHistory.Clear(cancelled);
    private static Win32Exception Error(string operation) => new(Marshal.GetLastWin32Error(), operation);
}
