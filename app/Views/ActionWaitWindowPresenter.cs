using System.Windows.Threading;
using Clockwork.Core;

namespace Clockwork.Views;

public sealed class ActionWaitWindowPresenter(Dispatcher dispatcher, Func<bool> cancelled, Action stop) : IActionWaitWindow
{
    private ActionWaitWindowView? _window;
    private (int X, int Y)? _lastPosition;
    private volatile bool _closed = true;
    private string _selected = "";
    public bool IsClosed => _closed;
    public string SelectedOperation => Volatile.Read(ref _selected);
    public void Show(ActionWaitOptions options) => dispatcher.Invoke(() =>
    {
        Close();
        var window = new ActionWaitWindowView(options, cancelled, stop);
        _window = window; _closed = false; Volatile.Write(ref _selected, "");
        window.LastPosition = _lastPosition;
        window.Closed += (_, _) =>
        {
            if (_window != window) return;
            _lastPosition = window.PhysicalPosition;
            Volatile.Write(ref _selected, window.SelectedOperation); _closed = true;
        };
        try { window.Show(); }
        catch { _closed = true; window.Dismiss(); throw; }
    });
    public void Update(ActionWaitAppearance appearance) => dispatcher.Invoke(() => { if (!_closed) _window?.Apply(appearance); });
    public void Close() => dispatcher.Invoke(() =>
    {
        if (_window == null || _closed) return;
        Volatile.Write(ref _selected, _window.SelectedOperation); _closed = true;
        _window.Dismiss(); _lastPosition = _window.PhysicalPosition;
    });
    public void Dispose() => Close();
}
