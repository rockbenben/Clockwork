using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Services;

internal sealed class KeyboardAssistantService(Dispatcher dispatcher, Func<uint, Keys, bool> reserved, Action<string, bool> notify,
    IKeyboardWaitNative? keyboard = null, Action<ActionHotkeyChord, nint>? runAction = null,
    Func<uint, Keys, bool>? functionKey = null)
{
    private KeyboardAssistantSettings? _settings;
    private ActionLibraryDocument? _catalog;
    private volatile KeyboardAssistantBindings _bindings = KeyboardAssistantBindings.Empty;
    private CancellationTokenSource? _session;
    private ActionKeyboardSource? _hook;
    private readonly record struct Work(AssistantCommand Command, nint Target, uint Process, long Epoch);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(nint window, StringBuilder buffer, int size);

    internal void Stop()
    {
        _settings = null;
        _catalog = null;
        _bindings = KeyboardAssistantBindings.Empty;
        _session?.Cancel();
        _session?.Dispose();
        _session = null;
        try { _hook?.Dispose(); }
        catch (Exception error) { notify(error.Message, true); }
        _hook = null;
    }

    // Called on the UI thread. Saving the assistant makes a new settings snapshot and reloads its folder.
    internal async Task ConfigureAsync(KeyboardAssistantSettings? settings, ActionLibraryDocument? catalog = null)
    {
        var bindings = ReferenceEquals(catalog, _catalog) ? _bindings : new KeyboardAssistantBindings(catalog);
        if (ReferenceEquals(_settings, settings) && _bindings.HasActivePrefixes == bindings.HasActivePrefixes
            && (_catalog?.ImportedFunctionKeys ?? []).SequenceEqual(catalog?.ImportedFunctionKeys ?? [], StringComparer.OrdinalIgnoreCase)) {
            _catalog = catalog;
            _bindings = bindings;
            return;
        }
        Stop();
        _catalog = catalog;
        _bindings = bindings;
        _settings = settings;
        settings ??= new();
        var session = new CancellationTokenSource();
        _session = session;
        var token = session.Token;
        void Report(string message, bool warning = true)
        {
            if (!token.IsCancellationRequested && !dispatcher.HasShutdownStarted)
                dispatcher.BeginInvoke(() => { if (!token.IsCancellationRequested) notify(message, warning); });
        }
        try
        {
            try { settings.Validate(); }
            catch (System.IO.InvalidDataException error) { Report(error.Message); settings = new(); }
            if (!settings.Active && !bindings.HasActivePrefixes) return;
            FunctionKeyShortcuts shortcuts;
            try { shortcuts = await Task.Run(() => FunctionKeyShortcuts.Read(settings.ShortcutFolder, token, warning => Report(warning), catalog?.ImportedFunctionKeys), token); }
            catch (Exception error) when (error is System.IO.IOException or UnauthorizedAccessException or ArgumentException)
            { Report(error.Message); shortcuts = new(); }
            if (token.IsCancellationRequested || !settings.HasKeyBindings && !shortcuts.Any && !_bindings.HasActivePrefixes) return;

            var state = new KeyboardAssistantState(settings, shortcuts);
            long epoch = 0;
            ChannelWriter<Work> StartQueue(Action<Work> execute)
            {
                var queue = Channel.CreateBounded<Work>(new BoundedChannelOptions(64) { SingleReader = true, SingleWriter = true });
                _ = Task.Run(async () => {
                    try {
                        await foreach (var job in queue.Reader.ReadAllAsync(token)) {
                            if (token.IsCancellationRequested) return;
                            try { execute(job); }
                            catch (OperationCanceledException) { }
                            catch (Exception error) { Report(error.Message); }
                        }
                    } catch (OperationCanceledException) { }
                });
                return queue.Writer;
            }
            // A shell launch or clipboard wait must never stall navigation or hold the system's keyboard hook.
            var strokes = StartQueue(job => {
                bool Current() => !token.IsCancellationRequested && Win32.GetForegroundWindow() == job.Target && Win32.WindowPid(job.Target) == job.Process;
                if (!Current()) return;
                if (job.Command.Kind == AssistantOperation.Release) {
                    var keys = KeyboardAssistantActions.ModifierKeys.Select(key => (ushort)key).ToArray();
                    if (Win32.SendKeyBatch([], keys) == keys.Length) Report(Strings.Get("Assist_Released"), false);
                    else Report(Strings.Get("Flow_OpFailed"));
                    return;
                }
                var command = job.Command;
                // Read current modifier state at delivery; a physical key may already have been released.
                var held = KeyboardAssistantActions.ModifierKeys.Where(key => ModifierGuard.IsDown((ushort)key)).ToArray();
                Win32.SendAssistantInput(command.Text, [command.First, command.Second, command.Third], held, current: Current);
            });
            var actions = StartQueue(job => KeyboardAssistantActions.Execute(job.Command, settings, job.Target, job.Process,
                message => Report(message), () => token.IsCancellationRequested, () => Volatile.Read(ref epoch) != job.Epoch));
            uint lastPid = 0;
            bool permitted = false;
            string process = "";
            _hook = new ActionKeyboardSource(false, keyboard ?? new KeyboardWaitNative());
            _hook.Start(state.Seed, (input, scan) => {
                if (input.Injected || token.IsCancellationRequested) return false;
                long serial = input.Down && !state.IsHeld((Keys)input.Key) ? Interlocked.Increment(ref epoch) : Volatile.Read(ref epoch);
                var target = Win32.ForegroundWindowOfOthers();
                uint pid = target == 0 ? 0 : Win32.WindowPid(target);
                if (pid != lastPid) {
                    lastPid = pid;
                    permitted = pid != 0 && Win32.SameOrLowerIntegrity(pid);
                    process = permitted ? Win32.ProcessNameForPid(pid) : "";
                }
                bool ReaderMatches()
                {
                    var title = new StringBuilder(1024);
                    return GetWindowText(target, title, title.Capacity) > 0
                        && title.ToString().Contains(settings.ReaderTitle, StringComparison.OrdinalIgnoreCase);
                }
                var routes = _bindings;
                var decision = state.Receive(input, scan, permitted ? target : 0, ReaderMatches, reserved, routes.For(process), functionKey);
                if (decision.Command is not { } command || target == 0 || Win32.GetForegroundWindow() != target) return decision.Suppress;
                if (command.Kind == AssistantOperation.RunAction) {
                    dispatcher.BeginInvoke(() => {
                        if (!token.IsCancellationRequested && ReferenceEquals(routes, _bindings) && Win32.WindowPid(target) == pid)
                            runAction?.Invoke(command.Chord, target);
                    });
                    return decision.Suppress;
                }
                var writer = command.Kind is AssistantOperation.Stroke or AssistantOperation.Text or AssistantOperation.Release ? strokes : actions;
                if (!writer.TryWrite(new(command, target, pid, serial))) Report(Strings.Get("Flow_OpFailed"));
                return decision.Suppress;
            }, _ => {
                // The failed source owns its error. Stop cancels queued work, joins the hook and reports the failure.
                if (!dispatcher.HasShutdownStarted)
                    dispatcher.BeginInvoke(() => { if (!token.IsCancellationRequested) Stop(); });
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) {
            if (_hook?.Error == null) Report(error.Message);
        }
    }
}
