using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using ICSharpCode.AvalonEdit;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using ContextMenu = System.Windows.Controls.ContextMenu;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;
using ListBox = System.Windows.Controls.ListBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptBreakpointEditorTests(WpfHost host)
{
    private const string Source = "int Main()\n{\n int value=2;\n value++;\n return value;\n}";
    private sealed class Desktop : IActionScriptDebugDesktop
    { public void CaptureTarget() { } public bool RestoreTarget(bool wait) => true; public void ShowEditor(Window window) { } public void Dispose() { } }
    private static T Field<T>(ActionScriptWindow window, string name) => (T)window.FindName(name);
    private static object? Call(ActionScriptWindow window, string method, params object[] args) => typeof(ActionScriptWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, args);
    private static void Click(ActionScriptWindow window, string name) => Field<Button>(window, name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static ContextMenu Menu(ActionScriptWindow window, int line) => (ContextMenu)Call(window, "SourceBreakpointMenu", line)!;
    private static void Choose(ContextMenu menu, int index) => ((MenuItem)menu.Items[index]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
    private static async Task Wait(Func<bool> ready) { using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(12)); while (!ready()) await Task.Delay(10, deadline.Token); }
    private void Exercise(Func<ActionScriptWindow, Task> check, string? language = null)
    {
        host.Invoke(() =>
        {
            var culture = System.Globalization.CultureInfo.CurrentUICulture; var previous = BrandDialog.Rehearse;
            if (language != null) System.Globalization.CultureInfo.CurrentUICulture = System.Globalization.CultureInfo.GetCultureInfo(language);
            var action = new ActionDefinition { Id = "editor-options", Name = "editor options", Content = new ScriptOperation { Source = Source, TimeoutSeconds = 0 } };
            var window = new ActionScriptWindow(action, new() { Actions = [action] }, debugDesktop: new Desktop()) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try { await check(window); }
                catch (Exception error) { failure = error; }
                finally
                {
                    Call(window, "StopSource", window, new RoutedEventArgs());
                    if (window.RunningTask is { } task) try { await task.WaitAsync(TimeSpan.FromSeconds(12)); } catch (Exception error) { failure ??= error; }
                    if (window.IsVisible) Call(window, "DiscardSource", window, new RoutedEventArgs());
                }
            }, DispatcherPriority.ApplicationIdle);
            try { window.ShowDialog(); Assert.Null(failure); }
            finally { BrandDialog.Rehearse = previous; System.Globalization.CultureInfo.CurrentUICulture = culture; }
        });
    }
    [Theory] [InlineData("de")] [InlineData("ar")]
    public void The_actual_menu_dialogs_configure_condition_and_literal_log_without_changing_source(string language) => Exercise(window =>
    {
        int prompts = 0;
        BrandDialog.Rehearse = dialog =>
        {
            var answer = (TextBox)dialog.FindName("AnswerBox");
            if (prompts == 0) { Assert.Equal(System.Windows.FlowDirection.LeftToRight, answer.FlowDirection); answer.Text = "$= {value} == 2"; }
            else answer.Text = "$= {value} literal";
            prompts++; ((Button)dialog.FindName("OkBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        var menu = Menu(window, 4); Assert.Equal(Strings.Get("Script_BreakpointCondition"), ((MenuItem)menu.Items[1]).Header); Choose(menu, 1); Choose(Menu(window, 4), 2);
        Assert.Equal(2, prompts); Assert.Equal(new("$= {value} == 2", "$= {value} literal"), window.SourceBreakpointOptions(4)); Assert.Equal(Source, Field<TextEditor>(window, "SourceBox").Text); Assert.Equal(Source, ((ScriptOperation)window.Definition.Content).Source);
        return Task.CompletedTask;
    }, language);
    [Fact]
    public void Cancel_and_invalid_input_keep_the_previous_rule() => Exercise(window =>
    {
        window.SetSourceBreakpointOptions(4, new("$= true", "old"));
        BrandDialog.Rehearse = dialog => dialog.Close(); Choose(Menu(window, 4), 1); Assert.Equal(new("$= true", "old"), window.SourceBreakpointOptions(4));
        BrandDialog.Rehearse = dialog => { ((TextBox)dialog.FindName("AnswerBox")).Text = "value == 2"; ((Button)dialog.FindName("OkBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
        Choose(Menu(window, 4), 1); Assert.Equal(new("$= true", "old"), window.SourceBreakpointOptions(4)); Assert.Equal(Strings.Get("Input_Invalid"), Field<TextBlock>(window, "StatusText").Text); return Task.CompletedTask;
    });
    [Fact]
    public void Options_follow_the_anchor_and_deleting_or_toggling_the_line_removes_them() => Exercise(window =>
    {
        window.SetSourceBreakpointOptions(4, new("$= true", "move")); var editor = Field<TextEditor>(window, "SourceBox"); editor.Document.Insert(0, "// inserted\n");
        Assert.Equal(new("$= true", "move"), window.SourceBreakpointOptions(5)); Assert.Equal(new(), window.SourceBreakpointOptions(4)); var line = editor.Document.GetLineByNumber(5); editor.Document.Remove(line.Offset, line.TotalLength);
        Assert.Equal(new(), window.SourceBreakpointOptions(5)); window.SetSourceBreakpointOptions(4, new(LogMessage: "remove")); Choose(Menu(window, 4), 0); Assert.Equal(new(), window.SourceBreakpointOptions(4)); return Task.CompletedTask;
    });
    [Fact]
    public void A_logpoint_uses_the_existing_editor_log_pipeline_and_finishes_without_a_pause() => Exercise(async window =>
    {
        window.SetSourceBreakpointOptions(4, new("$= {value} == 2", "$= literal")); Click(window, "RunButton"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12));
        Assert.Equal("3", Field<TextBox>(window, "ResultBox").Text); Assert.Equal("info: $= literal", Assert.Single(Field<ListBox>(window, "LogList").Items.Cast<string>())); Assert.Equal(Strings.Get("Trace_Completed"), Field<TextBlock>(window, "StatusText").Text);
    });
    [Fact]
    public void A_runtime_condition_error_selects_the_source_and_remains_visible() => Exercise(async window =>
    {
        window.SetSourceBreakpointOptions(4, new("$= int.Parse(\"bad\") > 0")); Click(window, "RunButton"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12));
        Assert.Contains("BREAKPOINT_CONDITION", Field<TextBlock>(window, "StatusText").Text); Assert.Equal(4, Field<TextEditor>(window, "SourceBox").TextArea.Caret.Line);
    });
    [Fact]
    public void Running_keeps_option_editing_disabled_but_the_breakpoint_can_be_removed() => Exercise(async window =>
    {
        window.SetSourceBreakpointOptions(4, new("$= true")); Click(window, "RunButton"); await Wait(() => Field<Button>(window, "StepOverButton").IsEnabled);
        var menu = Menu(window, 4); Assert.False(((MenuItem)menu.Items[1]).IsEnabled); Assert.False(((MenuItem)menu.Items[2]).IsEnabled); Choose(menu, 0); Click(window, "RunButton"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12)); Assert.Equal("3", Field<TextBox>(window, "ResultBox").Text);
    });
    [Fact]
    public void Accepting_and_reopening_a_definition_does_not_persist_session_breakpoint_options() => Exercise(window =>
    {
        window.SetSourceBreakpointOptions(4, new("$= true", "session")); Call(window, "SaveSource", window, new RoutedEventArgs());
        string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cw-breakpoint-save-" + Guid.NewGuid().ToString("N")); System.IO.Directory.CreateDirectory(directory);
        try
        {
            string path = System.IO.Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [window.Definition] });
            var loaded = new ActionLibrary(path).Document; var next = new ActionScriptWindow(loaded.Actions.Single(), loaded, debugDesktop: new Desktop());
            try { Assert.Equal(new(), next.SourceBreakpointOptions(4)); Assert.Equal(Source, ((ScriptOperation)next.Definition.Content).Source); }
            finally { next.Close(); }
        }
        finally { foreach (string file in System.IO.Directory.GetFiles(directory)) System.IO.File.Delete(file); System.IO.Directory.Delete(directory); }
        return Task.CompletedTask;
    });
}
