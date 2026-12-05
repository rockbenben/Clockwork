using System.ComponentModel;
using System.IO;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed record WindowSimilarSnapshot(long Handle, uint Process, uint Thread, string Image, string Class,
    string ApplicationId, string ContentIdentity, bool Visible, bool Minimized, bool RestoreMaximized)
{
    private sealed record Group(string Image, string Class, string Application, string Content, long Scope);
    private Group ApplicationGroup()
    {
        string image = Image.ToUpperInvariant(), name = Path.GetFileNameWithoutExtension(Image).ToLowerInvariant(), windowClass = Class.ToUpperInvariant();
        if (name == "explorer" && windowClass is "CABINETWCLASS" or "EXPLOREWCLASS") windowClass = "EXPLORER_BROWSER";
        long scope = 0;
        if (ApplicationId.Length == 0 && ContentIdentity.Length == 0) {
            if (name is "applicationframehost" or "wwahost" or "dllhost" or "rundll32" or "svchost") scope = Handle;
            else if (name is "dotnet" or "java" or "javaw" or "node" or "wscript" or "cscript" or "mshta" || name.StartsWith("python", StringComparison.Ordinal)) scope = Process;
        }
        return new(image, windowClass, ApplicationId, ContentIdentity, scope);
    }
    internal bool Similar(WindowSimilarSnapshot other) => ApplicationGroup() == other.ApplicationGroup();
    internal bool SameIdentity(WindowSimilarSnapshot other) => Handle == other.Handle && Process == other.Process && Thread == other.Thread
        && Image.Equals(other.Image, StringComparison.OrdinalIgnoreCase) && Class.Equals(other.Class, StringComparison.OrdinalIgnoreCase)
        && ApplicationId == other.ApplicationId && ContentIdentity == other.ContentIdentity;
}

internal sealed class WindowSimilarTarget(WindowSimilarSnapshot snapshot, Func<WindowSimilarSnapshot?> read, Action? dispose = null, Exception? failure = null) : IDisposable
{
    private int _disposed;
    internal WindowSimilarSnapshot Snapshot { get; } = snapshot;
    internal WindowSimilarSnapshot? Current()
    {
        if (Volatile.Read(ref _disposed) != 0) return null;
        if (failure != null) throw failure;
        var current = read(); return current != null && Snapshot.SameIdentity(current) ? current : null;
    }
    public void Dispose() { if (Interlocked.Exchange(ref _disposed, 1) == 0) dispose?.Invoke(); }
}
internal interface IWindowSimilarSource
{
    WindowSimilarTarget Acquire(long handle);
    IReadOnlyList<WindowSimilarTarget> Capture(WindowSimilarTarget reference, Func<bool> cancelled);
}

internal static class WindowSimilarOperations
{
    internal static ActionModuleResult Execute(ActionWindowOperationCommand command, IWindowSimilarSource source, IWindowOperationNative native, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); var reference = source.Acquire(command.Handle);
        IReadOnlyList<WindowSimilarTarget> captured = [];
        var values = new Dictionary<string, object>(); var errors = new List<string>();
        long skipped = 0, requested = 0, failed = 0, denied = 0, affected = 0;
        bool close = command.Type == "closeSimilar", switching = command.Type == "switchSimilar";
        ActionModuleResult? result = null; Exception? fatal = null; var cleanup = new List<Exception>();
        try {
            if (switching) ActionWindowOperations.Direction(command.Direction);
            var basis = reference.Current() ?? throw new InvalidOperationException(Strings.Get("Flow_OpLost"));
            captured = source.Capture(reference, cancelled); Check();
            var matches = captured.Where(t => t.Snapshot.Visible && basis.Similar(t.Snapshot)).GroupBy(t => t.Snapshot.Handle).Select(g => g.First())
                .OrderBy(t => unchecked((ulong)t.Snapshot.Handle)).ToArray();
            values["matchedCount"] = (long)matches.Length;
            IEnumerable<WindowSimilarTarget> ordered = matches;
            if (switching) {
                // HWND order is stable across activation and requires no process-global ring registry.
                ulong anchor = unchecked((ulong)basis.Handle);
                ordered = command.Direction == "next" ? matches.Where(t => unchecked((ulong)t.Snapshot.Handle) > anchor).Concat(matches.Where(t => unchecked((ulong)t.Snapshot.Handle) <= anchor))
                    : matches.Where(t => unchecked((ulong)t.Snapshot.Handle) < anchor).Reverse().Concat(matches.Where(t => unchecked((ulong)t.Snapshot.Handle) >= anchor).Reverse());
                skipped = matches.LongCount(t => t.Snapshot.Handle == basis.Handle);
            }
            foreach (var target in ordered) {
                Check(); long handle = target.Snapshot.Handle;
                if (handle == basis.Handle && (switching || close && command.KeepCurrent)) { if (!switching) skipped++; continue; }
                try {
                    var current = target.Current(); Check();
                    if (current == null || !current.Visible || !basis.Similar(current)) { skipped++; continue; }
                    if (command.Type == "minimizeSimilar" && current.Minimized || command.Type == "restoreSimilar" && !current.Minimized) { skipped++; continue; }
                    bool Current() { var state = target.Current(); return !cancelled() && state is { Visible: true } && basis.Similar(state); }
                    // Current() above re-reads the complete application identity, including mutable app IDs.
                    if (switching) {
                        native.Show(handle, current.Minimized ? current.RestoreMaximized ? 3 : 9 : 5); Check();
                        if (!Current()) { skipped++; continue; }
                        if (!native.Activate(handle, Current)) throw new InvalidOperationException(Strings.Get("Flow_OpFailed"));
                        break;
                    }
                    if (close) { native.Close(handle); requested++; }
                    else { native.Show(handle, command.Type == "minimizeSimilar" ? 6 : current.RestoreMaximized ? 3 : 9); affected++; }
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) {
                    failed++; if (IsDenied(ex)) denied++; errors.Add(handle.ToString(System.Globalization.CultureInfo.InvariantCulture) + ": " + ex.Message);
                    if (switching) break;
                }
            }
            values["skippedCount"] = skipped;
            if (close) { values["requestedCount"] = requested; values["requestFailedCount"] = failed; values["permissionDeniedCount"] = denied; }
            if (!close && !switching) { values["affectedCount"] = affected; values["failedCount"] = failed; }
            Check(); result = new(failed == 0, values, errors.Count == 0 ? null : Strings.Get("Flow_OpFailed") + " " + errors[0]);
        }
        catch (Exception ex) { fatal = ex; }
        finally {
            // A cleanup failure must not prevent releasing the other windows' private markers.
            foreach (var target in captured) { try { target.Dispose(); } catch (Exception ex) { cleanup.Add(ex); } }
            try { reference.Dispose(); } catch (Exception ex) { cleanup.Add(ex); }
        }
        if (fatal != null) {
            if (cleanup.Count > 0) throw new AggregateException(new[] { fatal }.Concat(cleanup));
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(fatal).Throw();
        }
        return cleanup.Count == 0 ? result! : result! with { Success = false, Error = string.Join(" ", new[] { result!.Error }.Concat(cleanup.Select(e => e.Message))) };
    }
    private static bool IsDenied(Exception ex) => ex is UnauthorizedAccessException || ex is Win32Exception { NativeErrorCode: 5 }
        || ex.HResult == unchecked((int)0x80070005) || ex is AggregateException aggregate && aggregate.InnerExceptions.Any(IsDenied) || ex.InnerException != null && IsDenied(ex.InnerException);
}
