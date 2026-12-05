using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ICSharpCode.AvalonEdit;
using Button = System.Windows.Controls.Button;
using DataGrid = System.Windows.Controls.DataGrid;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;
using FlowDirection = System.Windows.FlowDirection;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptDebugEditorTests(WpfHost host)
{
    private const string Calls = "int Main()\n{\n int value = 3;\n int returned = Add(value);\n return returned;\n}\nint Add(int value)\n{\n int result = value + 1;\n return result;\n}";
    private sealed class Desktop : IActionScriptDebugDesktop
    {
        internal bool Allow = true, FailPauseCapture; internal int Captures, Restores, Shows; internal string ActiveTarget = "captured";
        public void CaptureTarget() { Captures++; if (FailPauseCapture && Captures > 1) throw new InvalidOperationException("capture denied"); }
        public bool RestoreTarget(bool required) { Interlocked.Increment(ref Restores); if (Allow) ActiveTarget = "captured"; return Allow; }
        public void ShowEditor(Window window) => Shows++;
        public void Dispose() { }
    }
    private static T Field<T>(ActionScriptWindow window, string name) => (T)window.FindName(name);
    private static T? Private<T>(ActionScriptWindow window, string name) => (T?)typeof(ActionScriptWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window);
    private static void Invoke(ActionScriptWindow window, string name) => typeof(ActionScriptWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static void F5(ActionScriptWindow window) => ((RoutedCommand)window.InputBindings.OfType<KeyBinding>().Single(binding => binding.Key == Key.F5).Command).Execute(null, window);
    private static async Task Wait(Func<bool> ready)
    { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12)); while (!ready()) await Task.Delay(10, timeout.Token); }
    private void Exercise(string source, Func<ActionScriptWindow, Desktop, Task> check, ActionScriptRunner? runner = null, string? language = null)
    {
        host.Invoke(() =>
        {
            var previous = System.Globalization.CultureInfo.CurrentUICulture;
            if (language != null) System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            try
            {
            var action = ActionScriptTests.Script(source); var desktop = new Desktop();
            var window = new ActionScriptWindow(action, new() { Actions = [action] }, runner, desktop) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000,
                FlowDirection = Strings.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try { await check(window, desktop); }
                catch (Exception error) { failure = error; }
                finally
                {
                    Invoke(window, "StopSource");
                    if (window.RunningTask is { } task) try { await task.WaitAsync(TimeSpan.FromSeconds(12)); } catch (Exception error) { failure ??= error; }
                    if (window.IsVisible) Invoke(window, "DiscardSource");
                }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
            }
            finally { System.Globalization.CultureInfo.CurrentUICulture = previous; }
        });
    }
    [Fact]
    public void F5_breakpoint_into_out_and_guarded_continue_use_the_actual_draft_and_snapshot()
        => Exercise(Calls, async (window, desktop) =>
        {
            var editor = Field<TextEditor>(window, "SourceBox"); editor.TextArea.Caret.Line = 4; Invoke(window, "ToggleSourceBreakpoint");
            F5(window); await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
            var session = Private<ActionScriptDebugSession>(window, "_sourceDebug")!; var pause = session.State.Pause!;
            await Wait(() => Field<DataGrid>(window, "DebugVariables").Items.Count > 0);
            Assert.Equal(4, pause.Point.Line); Assert.True(editor.IsReadOnly); Assert.True(Field<DataGrid>(window, "DebugVariables").IsReadOnly);
            Assert.Equal("3", Assert.Single(pause.Variables, variable => variable.Name == "value").Value?.Preview);
            Assert.False(Field<Button>(window, "StepOutButton").IsEnabled); Assert.True(Field<Button>(window, "RunButton").IsEnabled);
            Invoke(window, "StepIntoSource"); await Wait(() => session.State.Pause is { } next && next.Id != pause.Id);
            Assert.Equal(9, session.State.Pause!.Point.Line); Assert.Equal(2, session.State.Pause.Stack.Count);
            await Wait(() => Field<ListBox>(window, "DebugStack").Items.Count == 2); Assert.True(Field<Button>(window, "StepOutButton").IsEnabled);
            var inside = session.State.Pause.Id; Invoke(window, "StepOutSource"); await Wait(() => session.State.Pause is { } next && next.Id != inside);
            Assert.Equal(5, session.State.Pause!.Point.Line); var held = session.State.Pause.Id;
            desktop.Allow = false; F5(window); await Wait(() => !Private<bool>(window, "_debugTransition"));
            Assert.Equal(held, session.State.Pause?.Id); Assert.Equal(Strings.Get("Script_ForegroundBlocked"), Field<TextBlock>(window, "StatusText").Text);
            desktop.Allow = true; F5(window); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12));
            Assert.Equal("4", Field<TextBox>(window, "ResultBox").Text); Assert.False(editor.IsReadOnly); Assert.Null(Private<ActionScriptDebugSession>(window, "_sourceDebug"));
            Assert.Empty(Field<DataGrid>(window, "DebugVariables").Items.Cast<object>()); Assert.True(desktop.Captures >= 2); Assert.True(desktop.Shows >= 3);
        });
    [Theory] [InlineData(false, "de")] [InlineData(true, "ar")]
    public void A_step_into_selection_waits_for_target_retry_or_stop_without_reading_the_wrong_window(bool stop, string language)
    {
        int reads = 0;
        ActionScriptRunner runner = (action, document, options) => new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, IsCancelled = options.IsCancelled,
            ScriptDebug = options.Debug, BeforeScriptForeground = options.BeforeForeground, ReadScriptSelectionText = (_, _, _, _) => { reads++; return "selected"; } }, document);
        Exercise("string Main()\n{\n return qk.Selection.GetText();\n}", async (window, desktop) =>
        {
            window.Width = 820; window.Height = 392; window.MaxHeight = 392;
            Invoke(window, "DebugSource"); await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
            desktop.Allow = false; Invoke(window, "StepIntoSource"); await Wait(() => Private<ActionScriptForegroundGate>(window, "_foregroundGate")?.Blocked == true);
            await Wait(() => Field<Button>(window, "RetryForegroundButton").Visibility == Visibility.Visible);
            Assert.Equal(0, reads); Assert.Null(Private<ActionScriptDebugSession>(window, "_sourceDebug")!.State.Pause);
            Assert.False(Field<Button>(window, "StepIntoButton").IsEnabled);
            await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
            window.UpdateLayout(); var view = Field<TextEditor>(window, "SourceBox").TextArea.TextView;
            Assert.True(view.ActualHeight >= 40, $"code height={view.ActualHeight}");
            var line = Assert.Single(view.VisualLines, item => item.FirstDocumentLine.LineNumber <= 3 && item.LastDocumentLine.LineNumber >= 3);
            Assert.InRange(line.VisualTop - view.VerticalOffset, 0, view.ActualHeight - line.Height);
            if (stop) Invoke(window, "StopSource"); else { desktop.Allow = true; F5(window); }
            await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12)); Assert.Equal(stop ? 0 : 1, reads);
            Assert.Equal(stop ? Strings.Get("Trace_Cancelled") : Strings.Get("Trace_Completed"), Field<TextBlock>(window, "StatusText").Text);
            if (!stop) Assert.Equal("selected", Field<TextBox>(window, "ResultBox").Text);
        }, runner, language);
    }
    [Fact]
    public void Breakpoints_follow_insertions_are_removed_with_whole_lines_and_do_not_modify_the_definition()
        => Exercise(Calls, (window, _) =>
        {
            var editor = Field<TextEditor>(window, "SourceBox"); editor.TextArea.Caret.Line = 4; Invoke(window, "ToggleSourceBreakpoint");
            editor.Document.Insert(0, "// draft\n"); var anchors = Private<List<ICSharpCode.AvalonEdit.Document.TextAnchor>>(window, "_sourceBreakpoints")!;
            Assert.Equal(5, Assert.Single(anchors).Line); var line = editor.Document.GetLineByNumber(5); editor.Document.Remove(line.Offset, line.TotalLength); Assert.Empty(anchors);
            Assert.Equal(Calls, ((ScriptOperation)window.Definition.Content).Source); return Task.CompletedTask;
        });
    [Fact]
    public void Unbound_lines_remain_hollow_and_run_to_cursor_requires_a_bound_source_point()
        => Exercise(Calls, async (window, _) =>
        {
            var editor = Field<TextEditor>(window, "SourceBox"); editor.TextArea.Caret.Line = 2; Invoke(window, "ToggleSourceBreakpoint");
            editor.TextArea.Caret.Line = 4; Invoke(window, "ToggleSourceBreakpoint"); Invoke(window, "DebugSource");
            await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
            var session = Private<ActionScriptDebugSession>(window, "_sourceDebug")!;
            Assert.DoesNotContain(2, session.BoundBreakpoints);
            editor.TextArea.Caret.Line = 2; Assert.False(Field<Button>(window, "RunToButton").IsEnabled);
            var pause = session.State.Pause!.Id; editor.TextArea.Caret.Line = 5; Assert.True(Field<Button>(window, "RunToButton").IsEnabled);
            Invoke(window, "RunToSource"); await Wait(() => session.State.Pause is { } next && next.Id != pause); Assert.Equal(5, session.State.Pause!.Point.Line);
            Invoke(window, "StopSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12));
        });
    [Fact]
    public void Step_over_keeps_the_editor_visible_and_skips_the_helper_frame()
        => Exercise(Calls, async (window, desktop) =>
        {
            var editor = Field<TextEditor>(window, "SourceBox"); editor.TextArea.Caret.Line = 4; Invoke(window, "ToggleSourceBreakpoint"); Invoke(window, "DebugSource");
            await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
            var session = Private<ActionScriptDebugSession>(window, "_sourceDebug")!; var pause = session.State.Pause!.Id;
            await Wait(() => window.WindowState != WindowState.Minimized); int restores = desktop.Restores;
            Invoke(window, "StepOverSource"); await Wait(() => session.State.Pause is { } next && next.Id != pause);
            Assert.Equal(5, session.State.Pause!.Point.Line); Assert.Single(session.State.Pause.Stack); Assert.Equal(restores, desktop.Restores);
        });
    [Fact]
    public void Closing_a_paused_editor_stops_the_worker_before_the_window_closes()
        => Exercise(Calls, async (window, _) =>
        {
            Invoke(window, "DebugSource"); await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
            window.Close(); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12)); Assert.False(window.IsVisible); Assert.Null(Private<ActionScriptDebugSession>(window, "_sourceDebug"));
        });
    [Fact]
    public void A_target_capture_failure_is_visible_while_the_source_pause_remains_held()
        => Exercise(Calls, async (window, desktop) =>
        {
            desktop.FailPauseCapture = true; Invoke(window, "DebugSource");
            await Wait(() => Field<TextBlock>(window, "StatusText").Text == "capture denied");
            var session = Private<ActionScriptDebugSession>(window, "_sourceDebug")!; Assert.NotNull(session.State.Pause);
            Assert.True(Field<Button>(window, "StopButton").IsEnabled); Assert.False(window.RunningTask!.IsCompleted);
        });
    [Fact]
    public void Continue_restores_once_and_does_not_override_subsequent_script_target_changes()
    {
        int reads = 0; Desktop? simulated = null;
        ActionScriptRunner runner = (action, document, options) => new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, IsCancelled = options.IsCancelled,
            ScriptDebug = options.Debug, BeforeScriptForeground = options.BeforeForeground, ReadScriptSelectionText = (_, _, _, _) =>
            {
                if (++reads == 1) simulated!.ActiveTarget = "script-window"; else Assert.Equal("script-window", simulated!.ActiveTarget);
                return reads.ToString();
            } }, document);
        Exercise("string Main()\n{\n var first = qk.Selection.GetText();\n return qk.Selection.GetText();\n}", async (window, desktop) =>
        {
            Invoke(window, "DebugSource"); await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
            await Wait(() => Field<Button>(window, "RunButton").IsEnabled);
            simulated = desktop; F5(window); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12));
            Assert.Equal(2, reads); Assert.Equal(1, desktop.Restores); Assert.Equal("2", Field<TextBox>(window, "ResultBox").Text);
        }, runner);
    }
    [Theory] [InlineData("de")] [InlineData("ar")]
    public void A_paused_small_window_keeps_the_code_and_footer_inside_the_client_area(string language)
    {
        host.Invoke(() =>
        {
        var previous = System.Globalization.CultureInfo.CurrentUICulture;
        try
        {
            System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            Exercise(Calls, async (window, _) =>
            {
                Invoke(window, "DebugSource"); await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
                window.Width = 820; window.Height = 392; window.MinHeight = 0; window.MaxHeight = 392; window.UpdateLayout();
                var editor = Field<TextEditor>(window, "SourceBox"); Assert.True(editor.ActualHeight >= 40, $"code height={editor.ActualHeight}");
                foreach (string name in new[] { "RunButton", "StopButton", "SaveButton" })
                {
                    var button = Field<Button>(window, name); var bounds = button.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(button.RenderSize));
                    Assert.True(bounds.Top >= 0 && bounds.Bottom <= window.ActualHeight, $"{name}: {bounds}, window={window.ActualHeight}");
                }
            });
        }
        finally { System.Globalization.CultureInfo.CurrentUICulture = previous; }
        });
    }
    [Theory] [InlineData(true, "3")] [InlineData(false, "5")]
    public void An_embedded_branch_breakpoint_and_step_over_use_the_actual_editor_source(bool choose, string expected)
    {
        string source = "int Main(bool choose = " + (choose ? "true" : "false") + ")\n{\n int value = 1;\n if (choose)\n  value += 2;\n else\n  value += 4;\n return value;\n}";
        Exercise(source, async (window, _) =>
        {
            Field<TextEditor>(window, "SourceBox").TextArea.Caret.Line = 5; Invoke(window, "ToggleSourceBreakpoint"); F5(window);
            if (choose)
            {
                await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
                var session = Private<ActionScriptDebugSession>(window, "_sourceDebug")!; var pause = session.State.Pause!;
                Assert.Equal(5, pause.Point.Line); Assert.Equal("1", Assert.Single(pause.Variables, item => item.Name == "value").Value?.Preview);
                await Wait(() => Field<DataGrid>(window, "DebugVariables").Items.Count > 0); Assert.Contains(5, session.BoundBreakpoints);
                Invoke(window, "StepOverSource"); await Wait(() => session.State.Pause is { } next && next.Id != pause.Id);
                Assert.Equal(8, session.State.Pause!.Point.Line); Assert.Equal("3", Assert.Single(session.State.Pause.Variables, item => item.Name == "value").Value?.Preview);
                await Wait(() => Field<Button>(window, "RunButton").IsEnabled); F5(window);
            }
            await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12)); Assert.Equal(expected, Field<TextBox>(window, "ResultBox").Text);
            Assert.Equal(source, ((ScriptOperation)window.Definition.Content).Source);
        });
    }
    [Theory] [InlineData("while")] [InlineData("for")] [InlineData("do")]
    public void Loop_conditions_step_into_the_body_and_back_to_the_next_test_in_the_editor(string kind)
    {
        string source = kind switch
        {
            "while" => "int Main()\n{\n int value=0;\n while(value<2)\n {\n  value++;\n }\n return value;\n}",
            "for" => "int Main()\n{\n int value=0;\n for(;value<2;)\n {\n  value++;\n }\n return value;\n}",
            _ => "int Main()\n{\n int value=0;\n do\n {\n  value++;\n } while(value<2);\n return value;\n}",
        };
        int header = kind == "do" ? 7 : 4;
        Exercise(source, async (window, _) =>
        {
            Field<TextEditor>(window, "SourceBox").TextArea.Caret.Line = header; Invoke(window, "ToggleSourceBreakpoint"); F5(window);
            await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null);
            var session = Private<ActionScriptDebugSession>(window, "_sourceDebug")!; var first = session.State.Pause!;
            Assert.Equal(header, first.Point.Line); Assert.EndsWith(":condition", first.Point.Id); Assert.Equal(kind == "do" ? "1" : "0", first.Variables.Single(value => value.Name == "value").Value?.Preview);
            await Wait(() => Field<Button>(window, "StepOverButton").IsEnabled); Invoke(window, "StepOverSource");
            await Wait(() => session.State.Pause is { } next && next.Id != first.Id); var body = session.State.Pause!; Assert.Equal(6, body.Point.Line);
            await Wait(() => Field<Button>(window, "StepOverButton").IsEnabled); Invoke(window, "StepOverSource");
            await Wait(() => session.State.Pause is { } next && next.Id != body.Id); Assert.Equal(header, session.State.Pause!.Point.Line);
            Field<TextEditor>(window, "SourceBox").TextArea.Caret.Line = header; Invoke(window, "ToggleSourceBreakpoint"); await Wait(() => Field<Button>(window, "RunButton").IsEnabled); F5(window);
            await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12)); Assert.Equal("2", Field<TextBox>(window, "ResultBox").Text); Assert.Equal(source, ((ScriptOperation)window.Definition.Content).Source);
        });
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void A_for_iterator_steps_back_to_the_condition_with_the_updated_value(bool infinite)
    {
        string source = "int Main()\n{\n int value=0;\n for(int index=0;" + (infinite ? "true" : "index<2") + ";\n     index++)\n {\n  value++;\n  if(index==1) break;\n }\n return value;\n}";
        Exercise(source, async (window, _) =>
        {
            Field<TextEditor>(window, "SourceBox").TextArea.Caret.Line = 5; Invoke(window, "ToggleSourceBreakpoint"); F5(window);
            await Wait(() => Private<ActionScriptDebugSession>(window, "_sourceDebug")?.State.Pause != null); var session = Private<ActionScriptDebugSession>(window, "_sourceDebug")!; var iterator = session.State.Pause!;
            Assert.Equal(5, iterator.Point.Line); Assert.EndsWith(":iterator", iterator.Point.Id); Assert.Equal("0", iterator.Variables.Single(value => value.Name == "index").Value?.Preview);
            await Wait(() => Field<Button>(window, "StepOverButton").IsEnabled); Invoke(window, "StepOverSource"); await Wait(() => session.State.Pause is { } next && next.Id != iterator.Id);
            Assert.Equal(4, session.State.Pause!.Point.Line); Assert.EndsWith(":condition", session.State.Pause.Point.Id); Assert.Equal("1", session.State.Pause.Variables.Single(value => value.Name == "index").Value?.Preview);
            Field<TextEditor>(window, "SourceBox").TextArea.Caret.Line = 5; Invoke(window, "ToggleSourceBreakpoint"); await Wait(() => Field<Button>(window, "RunButton").IsEnabled); F5(window);
            await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12)); Assert.Equal("2", Field<TextBox>(window, "ResultBox").Text);
        });
    }
}
