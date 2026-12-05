using System.Diagnostics;
using System.IO;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Microsoft.Win32;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Native;

internal static class KeyboardAssistantActions
{
    internal static readonly Keys[] ModifierKeys = [Keys.LControlKey, Keys.RControlKey, Keys.LShiftKey, Keys.RShiftKey,
        Keys.LMenu, Keys.RMenu, Keys.LWin, Keys.RWin];

    internal static void Execute(AssistantCommand command, KeyboardAssistantSettings settings, nint target, uint pid,
        Action<string> warn, Func<bool> cancelled, Func<bool> inputChanged)
    {
        bool Current() => !cancelled() && target != 0 && Win32.GetForegroundWindow() == target && Win32.WindowPid(target) == pid;
        void Check() { if (!Current()) throw new OperationCanceledException(); }
        bool SelectionCancelled() => !Current() || inputChanged();
        string Selected()
        {
            // Editors can copy the whole line on Ctrl+C at an empty caret. Prefer the actual selection when available.
            var selection = ActionSelectionUia.Read(target, SelectionCancelled, acceptEmptySelection: true);
            return selection.Success ? selection.Text : ActionSelectionText.Read(target, new(500, "text"), SelectionCancelled, cancelled, warn) ?? "";
        }
        void Send(string text, params Keys[] strokes)
        {
            Check();
            if (inputChanged()) throw new OperationCanceledException();
            Win32.SendAssistantInput(text, strokes, [], current: () => !SelectionCancelled());
        }
        Check();
        if (inputChanged()) return;
        switch (command.Kind)
        {
            case AssistantOperation.Shortcut:
                OpenShortcut(command.Text);
                break;
            case AssistantOperation.Translate: {
                string text = Selected();
                if (text.Length == 0) return;
                Check();
                OpenShortcut("https://translate.google.com/?sl=auto&tl=zh-CN&op=translate&text=" + Uri.EscapeDataString(text));
                break;
            }
            case AssistantOperation.Wrap: {
                string text = Selected();
                Send(command.Text[0] + text + command.Text[1], text.Length == 0 ? Keys.Left : Keys.None);
                break;
            }
            case AssistantOperation.Listary: {
                var processes = Process.GetProcessesByName("Listary");
                foreach (var process in processes) process.Dispose();
                if (processes.Length == 0) throw new InvalidOperationException(Strings.Get("Flow_InfoNotFound") + " (Listary)");
                string text = Selected();
                Send("", Keys.Alt | Keys.Space);
                if (text.Length == 0) return;
                long start = Environment.TickCount64;
                while (!cancelled() && !inputChanged() && Environment.TickCount64 - start < 800) {
                    nint front = Win32.ForegroundWindowOfOthers();
                    if (front != 0 && Win32.ProcessNameForWindow(front).Equals("Listary", StringComparison.OrdinalIgnoreCase)) {
                        Win32.SendAssistantInput("g " + text, [Keys.Home], [], current: () => !cancelled() && !inputChanged() && Win32.GetForegroundWindow() == front);
                        return;
                    }
                    Thread.Sleep(15);
                }
                break;
            }
            case AssistantOperation.Topmost:
                Window(new("toggleTopMost", target), () => !Current());
                break;
            case AssistantOperation.Opacity: {
                var info = WindowInformationNative.Create().Appearance(target, false);
                Window(new("set_trans", target) { Alpha = new(info.Alpha == 255 ? 210 : 255, false) }, () => !Current());
                break;
            }
            case AssistantOperation.Desktop: {
                bool create = IsLastDesktop();
                Check();
                if (inputChanged()) return;
                var held = ModifierKeys.Where(key => ModifierGuard.IsDown((ushort)key)).ToArray();
                Win32.SendAssistantInput("", [Keys.Control | (create ? Keys.D : Keys.Right)], held, windowsKey: true, current: () => !SelectionCancelled());
                break;
            }
            case AssistantOperation.WeChat: {
                var windows = Win32.WindowsForProcess("Weixin");
                if (windows.Length == 0) { Send("", Keys.Control | Keys.Alt | Keys.W, Keys.Control | Keys.Alt | Keys.U); break; }
                foreach (var window in windows.Take(2))
                    if (Win32.ProcessNameForWindow(window).Equals("Weixin", StringComparison.OrdinalIgnoreCase))
                        Window(new("close", window), cancelled);
                if (!string.IsNullOrWhiteSpace(settings.KeePassTitle))
                {
                    var request = new ActionWindowRequest("appeared", "query", 0, settings.KeePassTitle, "KeePass", "", false, 0);
                    using var probe = ActionWindowProbe.Create(request);
                    var match = probe.Check(cancelled).Windows.FirstOrDefault(w => ActionWindowWait.Matches(request, w));
                    if (match != null) Window(new("show", match.Handle) { ShowCommand = "6" }, cancelled);
                }
                break;
            }
            case AssistantOperation.Expand:
                Expand(command.Replacement!, target, pid, SelectionCancelled);
                break;
        }
    }

    private static void Window(ActionWindowOperationCommand operation, Func<bool> cancelled)
    {
        var result = ActionWindowOperations.Execute(operation, WindowOperationsNative.Create, cancelled);
        if (!result.Success) throw new InvalidOperationException(result.Error);
    }

    private static void OpenShortcut(string target)
    {
        if (!Uri.TryCreate(target, UriKind.Absolute, out var uri) || uri.IsFile)
        {
            if (!File.Exists(target) && !Directory.Exists(target)) throw new FileNotFoundException(target);
        }
        var info = new ProcessStartInfo(target) { UseShellExecute = true };
        if (ActionScriptProcessTokens.CurrentIsOrdinary()) Process.Start(info)?.Dispose();
        else ActionScriptShellOpen.Open(info);
    }

    internal static bool AtLastDesktop(byte[]? desktops, byte[]? current)
        => current is { Length: 16 } && new Guid(current) != Guid.Empty && desktops is { Length: >= 16 } && desktops.Length % 16 == 0
            && desktops.AsSpan(desktops.Length - 16).SequenceEqual(current);

    private static bool IsLastDesktop()
    {
        // Explorer's per-session data differs across Windows builds. Unknown state only requests a switch.
        try {
            const string root = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
            using var process = Process.GetCurrentProcess();
            using var shared = Registry.CurrentUser.OpenSubKey(root + @"\VirtualDesktops");
            using var session = Registry.CurrentUser.OpenSubKey(root + @"\SessionInfo\" + process.SessionId + @"\VirtualDesktops");
            var current = session?.GetValue("CurrentVirtualDesktop") as byte[] ?? shared?.GetValue("CurrentVirtualDesktop") as byte[];
            var ids = session?.GetValue("VirtualDesktopIDs") as byte[] ?? shared?.GetValue("VirtualDesktopIDs") as byte[];
            return AtLastDesktop(ids, current);
        } catch (Exception error) when (error is UnauthorizedAccessException or IOException or System.Security.SecurityException) { return false; }
    }

    internal static bool MatchesAbbreviation(AutomationElement? control, uint pid, string suffix)
    {
        if (control == null || control.Current.ProcessId != pid || control.Current.IsPassword
            || !control.TryGetCurrentPattern(TextPattern.Pattern, out var value) || value is not TextPattern pattern) return false;
        var ranges = pattern.GetSelection();
        if (ranges.Length != 1 || ranges[0].CompareEndpoints(TextPatternRangeEndpoint.Start, ranges[0], TextPatternRangeEndpoint.End) != 0) return false;
        if (!Equals(ranges[0].GetAttributeValue(TextPattern.IsReadOnlyAttribute), false)
            && (!control.TryGetCurrentPattern(ValuePattern.Pattern, out var editable) || editable is not ValuePattern edit || edit.Current.IsReadOnly)) return false;
        var before = ranges[0].Clone();
        before.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -suffix.Length - 1);
        string text = before.GetText(suffix.Length + 2);
        return text.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && (text.Length == suffix.Length
            || !char.IsLetterOrDigit(text[^(suffix.Length + 1)]) && text[^(suffix.Length + 1)] != '_');
    }

    private static void Expand(KeyboardExpansion rule, nint target, uint pid, Func<bool> cancelled)
    {
        string suffix = rule.Abbreviation + " ";
        // The physical space can reach the editor after its hook notification. Recheck the actual caret before replacing text.
        for (int attempt = 0; attempt < 3 && !cancelled(); attempt++) {
            var tick = IdleTime.LastInputTick();
            bool matches = false;
            SystemCommands.RunUia(() => matches = !cancelled() && MatchesAbbreviation(AutomationElement.FocusedElement, pid, suffix), cancelled);
            if (tick != null && matches && tick == IdleTime.LastInputTick() && !cancelled() && Win32.GetForegroundWindow() == target
                && Win32.WindowPid(target) == pid) {
                Win32.SendAssistantInput(rule.Text + " ", [], [], suffix.Length,
                    current: () => !cancelled() && tick == IdleTime.LastInputTick() && Win32.GetForegroundWindow() == target);
                return;
            }
            Thread.Sleep(15);
        }
    }
}
