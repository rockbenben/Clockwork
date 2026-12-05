using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal interface IKeyOperationPlatform
{
    short Logical(ushort key);
    short Actual(ushort key);
    void Press(ushort key, Func<bool> cancelled);
    bool Enter(Func<bool> cancelled);
    void Exit();
    uint Release(ushort key);
}

internal sealed class ActionKeyOperationNative(IKeyOperationPlatform api, Func<bool> cancelled) : IActionKeyOperations
{
    internal static IActionKeyOperations Create(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native key operations require an explicit test replacement");
        return new ActionKeyOperationNative(new Platform(cancelled), cancelled);
    }
    private void Check() { if (cancelled()) throw new OperationCanceledException(); }
    public ActionKeyState State(ushort key, bool actual)
    {
        Check(); short logical = api.Logical(key); Check(); short down = actual ? api.Actual(key) : logical; Check();
        return new((down & 0x8000) != 0, key is 0x14 or 0x15 or 0x90 or 0x91 && (logical & 1) != 0);
    }
    public void SetKey(ushort key, bool down)
    {
        Check();
        if (down) { api.Press(key, cancelled); return; }
        if (!api.Enter(cancelled)) throw new InvalidOperationException(Strings.Get("Flow_OutputBusy"));
        try { Check(); if (api.Release(key) != 1) throw new InvalidOperationException(Strings.Get("Flow_SendKeysFailed")); }
        finally { api.Exit(); }
    }
    public void SetVirtual(bool down, long keepMs) { Check(); throw new NotSupportedException(Strings.Get("Flow_KeyVirtualUnavailable")); }

    [DllImport("user32.dll")] private static extern short GetKeyState(int key);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    internal static short ReadThreadState(ushort key) => GetKeyState(key);
    internal static short DispatchLogical(Dispatcher dispatcher, Func<short> read, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        if (dispatcher.CheckAccess()) return read();
        var pending = dispatcher.InvokeAsync(() => { if (cancelled()) throw new OperationCanceledException(); return read(); });
        while (!pending.Task.IsCompleted) {
            if (cancelled()) { pending.Abort(); throw new OperationCanceledException(); }
            Thread.Sleep(20);
        }
        return pending.Task.GetAwaiter().GetResult();
    }
    private sealed class Platform(Func<bool> cancelled) : IKeyOperationPlatform
    {
        public short Logical(ushort key)
        {
            var dispatcher = System.Windows.Application.Current?.Dispatcher ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            return DispatchLogical(dispatcher, () => ReadThreadState(key), cancelled);
        }
        public short Actual(ushort key) => GetAsyncKeyState(key);
        public void Press(ushort key, Func<bool> cancelled) { using var target = (ActionTextOutputNative)ActionTextOutputNative.Create(cancelled); target.PressKey(key); }
        public bool Enter(Func<bool> cancelled) => InjectionLock.Enter(cancelled);
        public void Exit() => InjectionLock.Exit(true);
        public uint Release(ushort key) => Win32.SendKeyBatch([], [key]);
    }
}
