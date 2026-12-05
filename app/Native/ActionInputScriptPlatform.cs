using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Native;

internal interface IInputScriptPlatform : IDisposable
{
    IDisposable Clipboard(Func<bool> cancelled);
    bool Enter(Func<bool> cancelled);
    void Exit();
    ITextOutputPlatform TextPlatform();
    ushort[] HeldModifiers();
    bool KeyDown(ushort key);
    uint Keys(ushort[] down, ushort[] up);
    uint UnicodeUp(string text);
    ActionMousePoint Position();
    ActionMousePoint PrimarySize();
    void Move(ActionMousePoint position);
    bool MouseDown(int button);
    uint Click(int button, int count);
    uint MouseButton(int button, bool down);
    uint Wheel(int delta, bool horizontal);
    void SendKeys(string text);
    void Wait(int milliseconds);
    void Write(ActionClipboardWriteRequest request, Func<bool> cancelled);
    ActionClipboardWriteRequest Files(IReadOnlyList<string> paths, bool image, Func<bool> cancelled);
}

internal sealed class InputScriptPlatform : IInputScriptPlatform
{
    private readonly IActionMousePlatform _mouse = new ActionMouseNative.Platform(() => false);
    private readonly ActionClipboardWriter _clipboard = new();
    public IDisposable Clipboard(Func<bool> cancelled) => ActionClipboardGate.Enter(cancelled);
    public bool Enter(Func<bool> cancelled) => InjectionLock.Enter(cancelled);
    public void Exit() => InjectionLock.Exit(true);
    public ITextOutputPlatform TextPlatform() => new ActionTextOutputNative.Platform();
    public ushort[] HeldModifiers() => ModifierGuard.Held();
    public bool KeyDown(ushort key) => ModifierGuard.IsDown(key);
    public uint Keys(ushort[] down, ushort[] up) => Win32.SendKeyBatch(down, up);
    public uint UnicodeUp(string text) => Win32.ReleaseUnicodeText(text);
    public ActionMousePoint Position() => _mouse.Current().Position;
    public ActionMousePoint PrimarySize() => _mouse.PrimarySize();
    public void Move(ActionMousePoint position) => _mouse.Move(position);
    public bool MouseDown(int button) => _mouse.IsDown(button < 3 ? button : button + 1);
    public uint Click(int button, int count) => _mouse.Click(button, count);
    public uint MouseButton(int button, bool down) => _mouse.Button(button, down);
    public uint Wheel(int delta, bool horizontal) => Win32.SendWheelDelta(delta, horizontal);
    public void SendKeys(string text) => ActionSendKeysNative.SendWait(text);
    public void Wait(int milliseconds) => Thread.Sleep(milliseconds);
    public void Write(ActionClipboardWriteRequest request, Func<bool> cancelled) => _clipboard.Write(request, cancelled);
    public ActionClipboardWriteRequest Files(IReadOnlyList<string> paths, bool image, Func<bool> cancelled) => ActionInputFilesHost.Prepare(paths, image, cancelled);
    public void Dispose() { }
}

internal static class ActionInputScriptRunner
{
    internal static Task<ActionModuleResult> RunAsync(ActionInputScriptPlan plan, Func<bool> cancelled, Func<bool> shutdown)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native input scripts require an explicit test replacement");
        return RunAsync(plan, cancelled, shutdown, () => new InputScriptPlatform());
    }
    internal static Task<ActionModuleResult> RunAsync(ActionInputScriptPlan plan, Func<bool> cancelled, Func<bool> shutdown, Func<IInputScriptPlatform> create)
    {
        var result = new TaskCompletionSource<ActionModuleResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() => {
            try { result.SetResult(ActionInputScript.Execute(plan, () => new ActionInputScriptNative(plan, create(), cancelled, shutdown), cancelled)); }
            catch (Exception error) { result.SetException(error); }
        }) { Name = "Clockwork input sequence", IsBackground = false };
        worker.SetApartmentState(ApartmentState.STA); worker.Start(); return result.Task;
    }
}
