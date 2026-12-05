namespace Clockwork.Native;

internal static class ActionClipboardGate
{
    private static readonly object Gate = new();
    internal static IDisposable Enter(Func<bool> cancelled)
    {
        while (true) {
            if (cancelled()) throw new OperationCanceledException();
            if (Monitor.TryEnter(Gate, 20)) return new Lease();
        }
    }
    private sealed class Lease : IDisposable
    {
        private bool _disposed;
        public void Dispose() { if (!_disposed) { Monitor.Exit(Gate); _disposed = true; } }
    }
}
