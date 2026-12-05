using Clockwork.Core;

namespace Clockwork.Native;

internal static class ActionOriginCapture
{
    internal static ActionMousePoint? CurrentPosition()
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native invocation position requires an explicit test replacement");
        return Win32.TryCursorPosition(out int x, out int y) ? new(x, y) : null;
    }
    internal static ActionInvocation ForHost(ActionInvocation invocation) => ForHost(invocation, CurrentPosition);
    internal static ActionInvocation ForHost(ActionInvocation invocation, nint active)
    {
        var sampled = ForHost(invocation);
        return sampled.ScriptOrigin != null ? sampled : sampled with { ScriptOrigin = ActionScriptContextNative.Capture(sampled, active) };
    }
    // These entries own an earlier sample; an unavailable sample must not become a later cursor position.
    internal static ActionInvocation ForHost(ActionInvocation invocation, Func<ActionMousePoint?> capture)
        => invocation.MouseOrigin.HasValue || invocation.ScriptOrigin != null || invocation.Source is ActionEntrySource.Panel or ActionEntrySource.Gesture or ActionEntrySource.CommandLine
            ? invocation : invocation with { MouseOrigin = capture() };
}
