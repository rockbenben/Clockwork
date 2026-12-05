using Clockwork.Core;

namespace Clockwork.Native;

internal static class ActionSendKeysNative
{
    internal static void Send(string keys, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native SendKeys requires an explicit test replacement");
        ActionSendKeys.Validate(keys);
        if (keys.Length == 0) { if (cancelled()) throw new OperationCanceledException(); return; }
        using var session = (ActionTextOutputNative)ActionTextOutputNative.Create(cancelled);
        Send(keys, session, SendWait);
    }
    internal static void Send(string keys, ActionTextOutputNative session, Action<string> send)
    {
        ActionSendKeys.Validate(keys); session.Prepare(); session.Guarded(() => send(keys));
    }
    internal static void SendWait(string keys)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native SendKeys requires an explicit test replacement");
        ActionSendKeys.Validate(keys);
        System.Windows.Forms.SendKeys.SendWait(keys);
    }
}
