using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using ListBox = System.Windows.Controls.ListBox;
using Control = System.Windows.Controls.Control;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string name) => window.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static T Quiet<T>(T window) where T : Window { window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; return window; }

    [Fact]
    public void Check_does_not_execute_run_uses_the_draft_and_save_accepts_without_mutating_the_catalog()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script("string Main() => \"saved\";"); var document = new ActionLibraryDocument { Actions = [action] };
            var window = Quiet(new ActionScriptWindow(action, document)); Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text = "string Main() { qk.Log(\"draft log\"); return \"draft\"; }";
                    Invoke(window, "CheckSource"); Assert.Null(window.RunningTask); Assert.Empty(Field<ListBox>(window, "LogList").Items.Cast<object>());
                    Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Equal("draft", Field<TextBox>(window, "ResultBox").Text); Assert.Equal("info: draft log", Assert.Single(Field<ListBox>(window, "LogList").Items.Cast<object>()));
                    Assert.Equal("string Main() => \"saved\";", ((ScriptOperation)action.Content).Source);
                    Invoke(window, "SaveSource");
                }
                catch (Exception error) { failure = error; Invoke(window, "DiscardSource"); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Contains("draft", ((ScriptOperation)window.Definition.Content).Source);
            Assert.Equal("string Main() => \"saved\";", ((ScriptOperation)document.Actions[0].Content).Source);
        });
    }

    [Fact]
    public void The_actual_main_form_collects_values_and_the_editor_shows_the_result()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script("string Main([ActionParameter(\"Text\",MultiLine=true)] string text) => text.ToUpperInvariant();");
            var window = Quiet(new ActionScriptWindow(action, new() { Actions = [action] })); Exception? failure = null; int forms = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) =>
            {
                if (System.Windows.Application.Current.Windows.OfType<ActionScriptParametersWindow>().FirstOrDefault(w => w.IsVisible) is not { } form) return;
                try
                {
                    forms++; var fields = Field<StackPanel>(form, "Fields"); fields.Children.OfType<TextBox>().Single().Text = "form input";
                    Assert.Same(window, form.Owner); Field<Button>(form, "AcceptButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception error) { failure = error; form.DialogResult = false; }
            };
            window.Dispatcher.BeginInvoke(async () =>
            {
                try { Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal("FORM INPUT", Field<TextBox>(window, "ResultBox").Text); }
                catch (Exception error) { failure = error; }
                finally { window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            timer.Start(); try { window.ShowDialog(); } finally { timer.Stop(); }
            Assert.Null(failure); Assert.Equal(1, forms);
        });
    }

    [Fact]
    public void Live_logs_are_visible_before_completion_and_stop_keeps_the_editor_responsive()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script("void Main() { try { qk.Log(\"running\"); qk.Wait(10000); } finally { qk.Log(\"cleanup\"); } }");
            var window = Quiet(new ActionScriptWindow(action, new())); Exception? failure = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) }; bool stopped = false;
            timer.Tick += (_, _) =>
            {
                if (stopped || Field<ListBox>(window, "LogList").Items.Count == 0) return;
                stopped = true; Assert.True(Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").IsReadOnly); Invoke(window, "StopSource");
            };
            window.Dispatcher.BeginInvoke(async () =>
            {
                try { Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal(Strings.Get("Trace_Cancelled"), Field<TextBlock>(window, "StatusText").Text); Assert.False(Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").IsReadOnly); Assert.Equal(2, Field<ListBox>(window, "LogList").Items.Count); }
                catch (Exception error) { failure = error; }
                finally { window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            timer.Start(); try { window.ShowDialog(); } finally { timer.Stop(); }
            Assert.Null(failure); Assert.True(stopped);
        });
    }

    [Fact]
    public void Closing_dirty_source_offers_save_discard_or_cancel_without_losing_the_draft()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script("void Main() {}"); var window = Quiet(new ActionScriptWindow(action, new())); Exception? failure = null;
            window.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text = "void Main() { qk.Log(\"changed\"); }"; window.Close();
                    Assert.True(window.IsVisible); Assert.Equal(Visibility.Visible, Field<StackPanel>(window, "ClosePrompt").Visibility);
                    Invoke(window, "CancelClose"); Assert.Equal(Visibility.Collapsed, Field<StackPanel>(window, "ClosePrompt").Visibility);
                    Assert.Contains("changed", Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text); window.Close(); Invoke(window, "SaveSource");
                }
                catch (Exception error) { failure = error; Invoke(window, "DiscardSource"); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Contains("changed", ((ScriptOperation)window.Definition.Content).Source); Assert.Equal("void Main() {}", ((ScriptOperation)action.Content).Source);
        });
    }

    [Fact]
    public void The_parameter_window_returns_all_target_types_and_never_edits_the_raw_input_parameter()
    {
        host.Invoke(() =>
        {
            var parameters = ActionScriptCompiler.Analyze(ActionScriptInputsTests.AllTypes); var window = Quiet(new ActionScriptParametersWindow(new(parameters, "raw"))); Exception? failure = null;
            window.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var controls = Field<StackPanel>(window, "Fields").Children.OfType<Control>().ToDictionary(c => (string)c.Tag);
                    Assert.Equal(14, controls.Count); Assert.DoesNotContain(ActionModules.InputParameterName, controls.Keys);
                    ((TextBox)controls["text"]).Text = "entered"; ((TextBox)controls["ratio"]).Text = "1.25"; ((TextBox)controls["price"]).Text = "2.50";
                    ((TextBox)controls["names"]).Text = "[\"a\"]"; ((TextBox)controls["ids"]).Text = "[1]"; ((TextBox)controls["data"]).Text = "{\"x\":1}";
                    ((TextBox)controls["when"]).Text = "2026-11-12T12:34:56+08:00"; ((TextBox)controls["duration"]).Text = "00:01:30";
                    ((CheckBox)controls["maybe"]).IsChecked = null; Invoke(window, "Accept");
                }
                catch (Exception error) { failure = error; window.DialogResult = false; }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Equal(1.25d, window.Values!["ratio"]); Assert.Equal(2.5m, window.Values["price"]);
            Assert.IsType<DateTimeOffset>(window.Values["when"]); Assert.Null(window.Values["maybe"]);
        });
    }

    [Fact]
    public void Saving_source_through_the_library_updates_panel_and_hotkey_references_to_the_same_definition()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-script-editor-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = ActionScriptTests.Script("string Main() => \"before\";");
                library.Save(new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }], HotkeyTriggers = [new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" }] });
                var window = new ActionLibraryWindow(library, _ => { }, _ => null);
                Assert.True(WpfHost.DriveModal(window, queue =>
                {
                    queue(() =>
                    {
                        var script = Assert.Single(window.OwnedWindows.OfType<ActionScriptWindow>());
                        Field<ICSharpCode.AvalonEdit.TextEditor>(script, "SourceBox").Text = "string Main() => \"after\";";
                        Invoke(script, "SaveSource");
                    });
                    Invoke(window, "EditScript");
                    Assert.Equal("string Main() => \"before\";", ((ScriptOperation)library.Document.Actions[0].Content).Source);
                    Invoke(window, "SaveAction");
                }, TimeSpan.FromSeconds(15)));
                var reloaded = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                foreach (string id in new[] { reloaded.Document.PanelLocations.Single().ActionId, reloaded.Document.HotkeyTriggers.Single().ActionId })
                {
                    Assert.Equal(action.Id, id); var result = new ActionRuntime().Run(reloaded.Document.Resolve(id), new() { OpenUrl = _ => { } }, reloaded.Document);
                    Assert.True(result.Completed); Assert.Equal("after", result.ReturnValue);
                }
                var draft = reloaded.Draft(); draft.PanelLocations.Clear(); reloaded.Save(draft);
                Assert.Single(reloaded.Document.HotkeyTriggers); Assert.Single(reloaded.Document.Actions);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Parameter_validation_stays_inline_and_cancel_or_timeout_prevents_main(bool userCancels)
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script("void Main(int count) { qk.Log(\"must not run\"); }");
            var owner = Quiet(new Window { Width = 500, Height = 350 }); owner.Show(); long now = 0; Exception? failure = null; bool edited = false;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            timer.Tick += (_, _) =>
            {
                if (edited || System.Windows.Application.Current.Windows.OfType<ActionScriptParametersWindow>().FirstOrDefault(w => w.IsVisible) is not { } form) return;
                edited = true;
                try
                {
                    Field<StackPanel>(form, "Fields").Children.OfType<TextBox>().Single().Text = "bad"; Invoke(form, "Accept");
                    Assert.True(form.IsVisible); Assert.NotEmpty(Field<TextBlock>(form, "ErrorText").Text);
                }
                catch (Exception error) { failure = error; }
                if (userCancels) form.DialogResult = false; else Interlocked.Exchange(ref now, 31_000);
            };
            var task = new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Preview), MonotonicMilliseconds = () => Interlocked.Read(ref now),
                ReadScriptParameters = (request, cancelled) => owner.Dispatcher.Invoke(() => ActionScriptParametersWindow.Prompt(request, cancelled, owner)) });
            var frame = new DispatcherFrame();
            owner.Dispatcher.BeginInvoke(async () => { try { await task.WaitAsync(TimeSpan.FromSeconds(15)); } catch (Exception error) { failure = error; } finally { frame.Continue = false; } });
            timer.Start(); try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); owner.Close(); }
            Assert.Null(failure); Assert.True(edited); Assert.True(task.Result.Cancelled); Assert.Empty(task.Result.ScriptLogs);
        });
    }

    [Fact]
    public void Option_titles_select_their_declared_values_instead_of_becoming_the_argument()
    {
        host.Invoke(() =>
        {
            var parameters = ActionScriptCompiler.Analyze("string Main([ActionParameter(\"Mode\",Options=\"Upper|upper\\nLower|lower\")] string mode=\"upper\") => mode;");
            var window = Quiet(new ActionScriptParametersWindow(new(parameters, null))); Exception? failure = null;
            window.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    var options = Field<StackPanel>(window, "Fields").Children.OfType<System.Windows.Controls.ComboBox>().Single();
                    Assert.Equal("upper", options.SelectedValue); options.SelectedIndex = 1; window.UpdateLayout();
                    Assert.Contains(Descendants(options).OfType<TextBlock>(), text => text.Text == "Lower");
                    Assert.DoesNotContain(Descendants(options).OfType<TextBlock>(), text => text.Text.StartsWith("Option {", StringComparison.Ordinal));
                    Invoke(window, "Accept");
                }
                catch (Exception error) { failure = error; window.DialogResult = false; }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Equal("lower", window.Values!["mode"]);
        });
    }

    [Fact]
    public void Runtime_diagnostics_select_the_failing_source_line_in_the_editor()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script("object Main()\n{\n return (new int[0])[1];\n}"); var window = Quiet(new ActionScriptWindow(action, new())); Exception? failure = null;
            string original = Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15));
                    var source = Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox"); Assert.Equal(2, source.Document.GetLineByOffset(source.SelectionStart).LineNumber - 1);
                    Assert.Contains("RUNTIME_ERROR", Field<TextBlock>(window, "StatusText").Text);
                    Assert.Equal(original, source.Text);
                }
                catch (Exception error) { failure = error; }
                finally { Invoke(window, "DiscardSource"); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Small_work_area_keeps_source_and_form_actions_inside_the_window(bool rtl)
    {
        host.Invoke(() =>
        {
            Window[] windows = [Quiet(new ActionScriptWindow(ActionScriptTests.Script(ActionScriptWindow.InitialSource), new())),
                Quiet(new ActionScriptParametersWindow(new(ActionScriptCompiler.Analyze(ActionScriptInputsTests.AllTypes), null)))];
            foreach (var window in windows)
            {
                try
                {
                    window.FlowDirection = rtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
                    window.Show(); window.Height = window.MaxHeight = 464; window.Width = window is ActionScriptWindow ? 820 : 560; window.UpdateLayout();
                    var button = Field<Button>(window, window is ActionScriptWindow ? "SaveButton" : "AcceptButton");
                    var point = button.TranslatePoint(new System.Windows.Point(), window);
                    Assert.True(point.Y >= 0 && point.Y + button.ActualHeight <= window.ActualHeight);
                    if (window is ActionScriptWindow) Assert.True(Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").ActualHeight > 80);
                }
                finally { window.Close(); }
            }
        });
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        yield return root;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in Descendants(System.Windows.Media.VisualTreeHelper.GetChild(root, i))) yield return child;
    }
}
