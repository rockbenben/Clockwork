namespace Clockwork.Core;

internal enum ActionFlowControl { Next, HandledFailure, Break, Continue, Stop, Failed, Cancelled }

internal sealed record ActionForcedReturn(bool IsError, object? Value, string? Message, ActionFlowEvent Receipt);

internal sealed class ActionForceStop
{
    private ActionForcedReturn? _value;
    public ActionForcedReturn? Value => Volatile.Read(ref _value);
    public void Request(bool isError, object? value, string? message, ActionFlowEvent receipt)
        => Interlocked.CompareExchange(ref _value, new(isError, value, message, receipt), null);
}

internal sealed class ActionBranchCancellation
{
    private int _cancelled;
    public bool IsCancelled => Volatile.Read(ref _cancelled) != 0;
    public void Cancel() => Interlocked.Exchange(ref _cancelled, 1);
}
