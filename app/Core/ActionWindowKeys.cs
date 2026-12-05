using Clockwork.I18n;

namespace Clockwork.Core;

public interface IActionWindowKeySession : IActionKeyInputSession
{
    void SendSequence(string keys);
}

internal static class ActionWindowKeys
{
    internal const string Key = "sys:windowKeys";
    internal const string LegacyDelay = "readyDelaySeconds";
    internal const string DelayMs = "readyDelayMs";
    internal static readonly ActionModule Module = new(Key, "Tpl_WindowKeys",
        [new("process", ActionValueType.Text, "Col_Process", "*"), new("titleContains", ActionValueType.Text, "Flow_WindowTitleContains"),
         new("timeoutSeconds", ActionValueType.Integer, "Flow_WaitSeconds", "8"),
         new(DelayMs, ActionValueType.Integer, "Flow_BasicWindowReadyDelayMs", "0"),
         new(LegacyDelay, ActionValueType.Integer, "Flow_BasicWindowReadyDelay", "0"),
         new("combo", ActionValueType.Text, "Flow_KeyInputKeys"),
         new("keys", ActionValueType.Text, "Flow_SendKeysSequence", "{ENTER}")], []);

    internal static string DelayInput(ActionProgramStep step) => step.Inputs.ContainsKey(LegacyDelay) && !step.Inputs.ContainsKey(DelayMs)
        ? LegacyDelay : DelayMs;

    internal static bool UsesInput(ActionProgramStep step, string key) => step.Module != Key
        || key is not (LegacyDelay or DelayMs) || key == DelayInput(step);

    internal static ActionModuleResult Execute(string process, string titleContains, long timeout, long delayMs, string combo, string keys,
        ActionFlowHost host, Func<int, bool> wait)
    {
        process = process.Trim(); titleContains = titleContains.Trim();
        if ((process.Length == 0 && titleContains.Length == 0) || timeout <= 0)
            throw ActionModules.Invalid("process / timeout");
        var chord = combo.Length > 0 ? KeysOperation.ParseCombo(combo)
            : keys.Equals("{ENTER}", StringComparison.OrdinalIgnoreCase) ? KeysOperation.ParseCombo("Enter") : null;
        if (chord == null) ActionSendKeys.Validate(keys);
        var cancelled = host.IsCancelled;
        void Check() { if (cancelled()) throw new OperationCanceledException(); }

        Check();
        long handle;
        if (process == "*")
        {
            var windows = host.CreateWindowInformation?.Invoke();
            handle = windows?.Foreground() ?? 0;
            if (handle == 0 || (titleContains.Length > 0 && windows?.Read(handle)?.Title.Contains(titleContains, StringComparison.OrdinalIgnoreCase) != true)) return new(false, [], Strings.Get("Flow_OutputTarget"));
        }
        else
        {
            var request = new ActionWindowRequest("appeared", "query", 0, titleContains, process, "", true, timeout)
                { ForKeyboardInput = true };
            var found = ActionWindowWait.Execute(request, host.CreateWindowProbe, cancelled,
                () => false, wait, host.MonotonicMilliseconds);
            if (Equals(found.Outputs["outcome"], "canceled")) throw new OperationCanceledException();
            if (!found.Success) return new(false, [], found.Error);
            handle = (long)found.Outputs["hWnd"];
        }

        var activated = ActionWindowOperations.Execute(new("SET_FOREGROUND", handle), host.CreateWindowOperations, cancelled);
        if (!activated.Success) return activated;
        if (chord == null && keys.Length == 0) return new(true, []);

        Check();
        using var input = (host.CreateWindowKeyInput ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(handle, cancelled);
        for (long remaining = delayMs; remaining > 0;)
        {
            Check();
            int slice = (int)Math.Min(remaining, 50);
            if (!wait(slice)) throw new OperationCanceledException();
            remaining -= slice;
        }
        Check();
        if (chord != null) input.Stroke(chord, 0, wait);
        else input.SendSequence(keys);
        Check();
        return new(true, []);
    }
}
