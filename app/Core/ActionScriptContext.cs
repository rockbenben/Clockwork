using System.Windows.Media.Imaging;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionScriptWindowSnapshot(long Handle, string Title, string Process, Func<bool> IsAvailable);
public sealed record ActionScriptOrigin(ActionScriptWindowSnapshot? MouseWindow = null, ActionScriptWindowSnapshot? ActiveWindow = null,
    string? MouseProcess = null, int? MouseDpi = null, Func<BitmapSource?>? ReadImage = null);

public sealed class Win
{
    private readonly ActionScriptExecution _owner;
    internal ActionScriptWindowSnapshot Snapshot { get; }
    internal Win(ActionScriptExecution owner, ActionScriptWindowSnapshot snapshot) { _owner = owner; Snapshot = snapshot; }
    internal bool Available
    {
        get { try { return !_owner.IsFinished && Snapshot.IsAvailable(); } catch { return false; } }
    }
    private void Check()
    {
        if (_owner.IsFinished) throw _owner.Error("WINDOW_REF_INVALID", Strings.Get("Flow_WindowInvalid"));
        _owner.BeforeApi(true);
        if (!Available) throw _owner.Error("WINDOW_NOT_FOUND", Strings.Get("Flow_InfoNotFound"));
    }
    private string Read(string member, string value)
    {
        try { Check(); return value; }
        catch (ActionScriptException error)
        {
            // A retired reference reports its lifetime error without reentering the finished execution.
            if (error.Code != "WINDOW_REF_INVALID") _owner.BeforeApi(true);
            throw _owner.ApiError("Win." + member, error.Code, error.Message, error.Detail, error);
        }
    }
    public string Title => Read(nameof(Title), Snapshot.Title);
    public string Process => Read(nameof(Process), Snapshot.Process);
    internal long ExplorerHandle(ActionScriptExecution owner)
    {
        if (!ReferenceEquals(owner, _owner)) throw owner.Error("WINDOW_REF_INVALID", Strings.Get("Flow_WindowInvalid"));
        Check(); return Snapshot.Handle;
    }
}

public sealed class Ctx
{
    private readonly Func<Pt> _mouse;
    private readonly Win? _mouseWindow, _activeWindow;
    private readonly Lazy<Img?> _image;
    public string ActionId { get; }
    public Guid RunId { get; }
    public string ActionTitle { get; }
    public string Trigger { get; }
    public DateTimeOffset StartedAt { get; }
    public bool Debugging { get; }
    public string? Text { get; }
    public Pt Mouse => _mouse();
    public Win? MouseWindow => _mouseWindow?.Available == true ? _mouseWindow : null;
    public Win? ActiveWindow => _activeWindow?.Available == true ? _activeWindow : null;
    public string? MouseProcess { get; }
    public int? MouseDpi { get; }
    public Img? Image => _image.Value;
    public string? Input { get; }
    public Ctx(string ActionId, Guid RunId, string ActionTitle, string Trigger, DateTimeOffset StartedAt, bool Debugging, string? Text,
        Pt Mouse, Win? MouseWindow, Win? ActiveWindow, string? MouseProcess, int? MouseDpi, Img? Image = null, string? Input = null)
        : this(ActionId, RunId, ActionTitle, Trigger, StartedAt, Debugging, Text, () => Mouse, MouseWindow, ActiveWindow, MouseProcess, MouseDpi, () => Image, Input)
    { ArgumentNullException.ThrowIfNull(Mouse); }
    private Ctx(string actionId, Guid runId, string actionTitle, string trigger, DateTimeOffset startedAt, bool debugging, string? text,
        Func<Pt> mouse, Win? mouseWindow, Win? activeWindow, string? mouseProcess, int? mouseDpi, Func<Img?> image, string? input)
    {
        ActionId = actionId; RunId = runId; ActionTitle = actionTitle; Trigger = trigger; StartedAt = startedAt; Debugging = debugging; Text = text;
        _mouse = mouse; _mouseWindow = mouseWindow; _activeWindow = activeWindow; MouseProcess = mouseProcess; MouseDpi = mouseDpi;
        _image = new(image, LazyThreadSafetyMode.ExecutionAndPublication); Input = input;
    }
    internal static Ctx Create(ActionScriptExecution execution, ActionFlowHost host, string trigger)
    {
        var context = host.RunContext; var invocation = host.Invocation; var origin = invocation.ScriptOrigin;
        return new(context?.Action.Id ?? "", context?.InstanceId ?? host.TraceInvocationId, context?.Action.Name ?? "", trigger,
            context?.StartedAt ?? new DateTimeOffset(host.Now()), invocation.RecordParameters || host.Debug != null || host.ScriptDebug != null || host.Trace?.CaptureValues == true,
            invocation.Text, () => invocation.MouseOrigin is { } point ? new(point.X, point.Y) : throw execution.ApiError("Ctx.Mouse", "HOST_UNAVAILABLE", Strings.Get("Flow_MouseNoOrigin")),
            origin?.MouseWindow is { } mouse ? new Win(execution, mouse) : null,
            origin?.ActiveWindow is { } active ? new Win(execution, active) : null,
            origin?.MouseProcess, origin?.MouseDpi, () => {
                execution.BeforeApi(true);
                if (origin?.ReadImage == null) return null;
                try
                {
                    var source = origin.ReadImage();
                    return source == null ? null : execution.Images.Capture(source);
                }
                catch (Exception error) when (error is not ActionScriptStopped and not OperationCanceledException)
                {
                    execution.BeforeApi(true);
                    execution.Warn(Strings.Get("Script_ContextImageFailed"));
                    return null;
                }
            }, context?.InputParameter);
    }
}
