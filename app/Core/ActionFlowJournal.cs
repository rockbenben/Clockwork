namespace Clockwork.Core;

// Scope membership is captured when work is started. A branch can outlive its caller without
// tagging a sibling's records or losing the containing group/subprogram's diagnostics.
internal sealed class ActionFlowJournal
{
    private readonly AsyncLocal<Scope?> _current = new();
    private readonly object _gate = new();

    internal sealed class Scope(ActionFlowJournal owner, Scope? parent, Func<ActionFlowEvent, ActionFlowEvent>? decorate, bool ignoreBackgroundErrors) : IDisposable
    {
        internal Scope? Parent { get; } = parent;
        internal Func<ActionFlowEvent, ActionFlowEvent>? Decorate { get; } = decorate;
        internal bool IgnoreBackgroundErrors { get; } = ignoreBackgroundErrors;
        internal List<ActionFlowEvent> Items { get; } = [];
        public ActionFlowEvent[] Snapshot() { lock (owner._gate) return Items.ToArray(); }
        public void Dispose() => owner._current.Value = Parent;
    }

    public Scope Enter(Func<ActionFlowEvent, ActionFlowEvent>? decorate = null, bool ignoreBackgroundErrors = false)
    {
        var scope = new Scope(this, _current.Value, decorate, ignoreBackgroundErrors);
        _current.Value = scope;
        return scope;
    }

    public ActionFlowEvent Add(ActionFlowEvent item)
    {
        var current = _current.Value ?? throw new InvalidOperationException("A flow event requires an execution scope.");
        lock (_gate)
        {
            item = Context(item);
            for (var scope = current; scope != null; scope = scope.Parent) scope.Items.Add(item);
            return item;
        }
    }

    public ActionFlowEvent Context(ActionFlowEvent item)
    {
        for (var scope = _current.Value; scope != null; scope = scope.Parent)
            if (scope.Decorate != null) item = scope.Decorate(item);
        return item;
    }

    public void AddRange(IEnumerable<ActionFlowEvent> items) { foreach (var item in items) Add(item); }
    public ActionFlowEvent? LastFailure() => _current.Value?.Snapshot().LastOrDefault(item => !item.Success);
    public bool IgnoresBackgroundErrors
    {
        get
        {
            for (var scope = _current.Value; scope != null; scope = scope.Parent)
                if (scope.IgnoreBackgroundErrors) return true;
            return false;
        }
    }
}
