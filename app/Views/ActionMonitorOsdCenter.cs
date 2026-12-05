using Clockwork.Core;

namespace Clockwork.Views;

internal sealed class ActionMonitorOsdCenter(bool placeWindows = true) : IDisposable
{
    private ActionMonitorOsdWindow? _window;
    private bool _disposed;
    internal ActionMonitorOsdWindow? Window => _window;
    internal void Show(ActionMonitorOsdRequest request, Func<string, double, Func<bool>, double> write, Action<string> lateError)
    {
        ObjectDisposedException.ThrowIf(_disposed, this); _window?.Close();
        var window = new ActionMonitorOsdWindow(request, write, placeWindow: placeWindows, lateError: lateError) { Left = -10000, Top = -10000 }; _window = window;
        window.Closed += (_, _) => { if (ReferenceEquals(_window, window)) _window = null; };
        try { window.SeedMonitor(); window.Show(); }
        catch { window.Close(); throw; }
    }
    public void Dispose() { if (_disposed) return; _disposed = true; _window?.Close(); _window = null; }
}
