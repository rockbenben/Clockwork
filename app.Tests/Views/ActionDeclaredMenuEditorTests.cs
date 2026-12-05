using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using ListBox = System.Windows.Controls.ListBox;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionDeclaredMenuEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string name) => window.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static T Quiet<T>(T window) where T : Window { window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; return window; }
    private static IEnumerable<string> RenderedText(DependencyObject value)
    {
        if (value is TextBlock block) yield return block.Text;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(value); i++)
            foreach (var text in RenderedText(VisualTreeHelper.GetChild(value, i))) yield return text;
    }

    [Fact]
    public void The_actual_entry_selector_runs_a_menu_draft_and_can_switch_back_to_main()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script("string Main()=>\"main result\";\n[ActionMenu(\"Tools/Inspect\")] void Inspect(){qk.Log(qk.Context.Trigger);}");
            var window = Quiet(new ActionScriptWindow(action, new())); Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var picker = Field<ComboBox>(window, "EntryPicker"); Assert.Equal(2, picker.Items.Count); picker.SelectedIndex = 1;
                    picker.UpdateLayout(); Assert.Contains("Tools/Inspect — Inspect", RenderedText(picker));
                    Field<CheckBox>(window, "PromptBox").IsChecked = true;
                    Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Equal(Strings.Get("Script_NoReturn"), Field<TextBox>(window, "ResultBox").Text);
                    Assert.Equal("info: editor", Assert.Single(Field<ListBox>(window, "LogList").Items.Cast<object>()));
                    picker.SelectedIndex = 0; Field<CheckBox>(window, "PromptBox").IsChecked = false;
                    Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Equal("main result", Field<TextBox>(window, "ResultBox").Text); Assert.Empty(Field<ListBox>(window, "LogList").Items.Cast<object>());
                    var reopened = new ActionScriptWindow(action, new()); Assert.Equal(0, Field<ComboBox>(reopened, "EntryPicker").SelectedIndex); reopened.Close();
                }
                catch (Exception error) { failure = error; }
                finally { window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }

    [Fact]
    public void Removing_a_selected_method_cannot_silently_run_main_and_check_refreshes_the_choices()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script("void Main(){qk.Log(\"wrong\");}\n[ActionMenu(\"Inspect\")] void Inspect(){}");
            var window = Quiet(new ActionScriptWindow(action, new())); Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var picker = Field<ComboBox>(window, "EntryPicker"); picker.SelectedIndex = 1;
                    Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text = "void Main(){qk.Log(\"wrong\");}";
                    Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Contains("INVALID_ARGUMENT", Field<TextBlock>(window, "StatusText").Text); Assert.Empty(Field<ListBox>(window, "LogList").Items.Cast<object>());
                    Invoke(window, "CheckSource"); Assert.Single(picker.Items.Cast<object>()); Assert.Equal(0, picker.SelectedIndex);
                    Invoke(window, "DiscardSource");
                }
                catch (Exception error) { failure = error; Invoke(window, "DiscardSource"); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }

    [Fact]
    public void Selected_entry_and_disabled_parameter_prompt_are_forwarded_and_locked_until_background_cleanup()
    {
        host.Invoke(() =>
        {
            var pending = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            ActionScriptRunOptions? options = null;
            var action = ActionScriptTests.Script(ActionDeclaredMenuTests.Source);
            var done = new ActionFlowResult(true, false, new Dictionary<string, object>(), []);
            var window = Quiet(new ActionScriptWindow(action, new(), (_, _, value) => { options = value; return Task.FromResult(done with { BackgroundCompletion = pending.Task }); })); Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var picker = Field<ComboBox>(window, "EntryPicker"); picker.SelectedIndex = 1; Field<CheckBox>(window, "PromptBox").IsChecked = true;
                    Invoke(window, "RunSource"); Assert.Equal("Inspect", options!.EntryMethod); Assert.False(options.PromptParameters); Assert.False(picker.IsEnabled);
                    Assert.False(window.RunningTask!.IsCompleted); pending.SetResult(done); await window.RunningTask.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.True(picker.IsEnabled); Assert.Equal(1, picker.SelectedIndex);
                }
                catch (Exception error) { failure = error; }
                finally { pending.TrySetResult(done); window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }
}
