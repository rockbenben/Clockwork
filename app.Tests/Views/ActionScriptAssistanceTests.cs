using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ICSharpCode.AvalonEdit;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptAssistanceTests(WpfHost host)
{
    private const string Source = "void Main(){qk.Cl;}";
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string name) => typeof(ActionScriptWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static void Command(Window window, ModifierKeys modifiers) => ((RoutedCommand)window.InputBindings.OfType<KeyBinding>().Single(binding => binding.Key == Key.Space && binding.Modifiers == modifiers).Command).Execute(null, window);
    private static ActionScriptWindow Quiet(ActionScriptWindow window) { window.ShowActivated = false; window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; return window; }
    private void Edit(Action<ActionScriptWindow, TextEditor> work)
    {
        host.Invoke(() =>
        {
            var window = Quiet(new(ActionScriptTests.Script(Source), new())); window.Show(); window.UpdateLayout(); var source = Field<TextEditor>(window, "SourceBox"); source.CaretOffset = Source.IndexOf("Cl;", StringComparison.Ordinal) + 2;
            try { work(window, source); }
            finally { Invoke(window, "DiscardSource"); }
        });
    }

    [Fact]
    public void Control_space_offers_real_members_and_enter_replaces_once_with_undo()
    {
        Edit((window, source) =>
        {
            Command(window, ModifierKeys.Control); var list = Field<ListBox>(window, "CompletionList");
            Assert.Equal(Visibility.Visible, list.Visibility); var item = Assert.Single(list.Items.OfType<ActionScriptLanguage.Item>(), item => item.Name == "Clipboard"); list.SelectedItem = item; Assert.Equal(Source, source.Text);
            var enter = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Enter) { RoutedEvent = UIElement.PreviewKeyDownEvent }; source.RaiseEvent(enter);
            Assert.True(enter.Handled); Assert.Equal(Source.Replace(".Cl;", ".Clipboard;", StringComparison.Ordinal), source.Text); Assert.Equal(Visibility.Collapsed, list.Visibility);
            source.Undo(); Assert.Equal(Source, source.Text); window.Close(); Assert.False(window.IsVisible);
        });
    }

    [Fact]
    public void Editing_or_moving_the_caret_invalidates_the_old_replacement_span()
    {
        Edit((window, source) =>
        {
            Command(window, ModifierKeys.Control); source.Document.Insert(0, "// edit\n"); string edited = source.Text;
            typeof(ActionScriptWindow).GetMethod("AcceptCompletion", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null); Assert.Equal(edited, source.Text); Assert.Equal(Visibility.Collapsed, Field<ListBox>(window, "CompletionList").Visibility);
            source.CaretOffset = source.Text.IndexOf("Cl;", StringComparison.Ordinal) + 2; Command(window, ModifierKeys.Control); source.CaretOffset = 0;
            Assert.Equal(Visibility.Collapsed, Field<ListBox>(window, "CompletionList").Visibility); Assert.Equal(edited, source.Text);
        });
    }

    [Fact]
    public void Escape_and_opening_find_close_candidates_without_changing_source()
    {
        Edit((window, source) =>
        {
            Command(window, ModifierKeys.Control); var escape = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent }; source.RaiseEvent(escape);
            Assert.True(escape.Handled); Assert.Equal(Visibility.Collapsed, Field<ListBox>(window, "CompletionList").Visibility);
            Command(window, ModifierKeys.Control); ApplicationCommands.Find.Execute(null, window); Assert.Equal(Visibility.Collapsed, Field<ListBox>(window, "CompletionList").Visibility); Assert.Equal(Source, source.Text);
        });
    }

    [Fact]
    public void The_edit_lock_blocks_both_offer_and_accept_handlers()
    {
        Edit((window, source) =>
        {
            Command(window, ModifierKeys.Control); typeof(ActionScriptWindow).GetMethod("SetEditing", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [false]);
            Invoke(window, "CompleteSource"); Assert.Equal(Visibility.Collapsed, Field<ListBox>(window, "CompletionList").Visibility); Assert.False(Field<Button>(window, "CompleteButton").IsEnabled); Assert.Equal(Source, source.Text);
        });
    }

    [Fact]
    public void Signature_command_shows_actual_parameters_without_running_or_editing()
    {
        Edit((window, source) =>
        {
            source.Text = "void Main(){qk.Log(\"text\");}"; source.CaretOffset = source.Text.IndexOf('(' , source.Text.IndexOf("Log", StringComparison.Ordinal)) + 1;
            Command(window, ModifierKeys.Control | ModifierKeys.Shift); Assert.Contains("string level = \"info\"", Field<TextBlock>(window, "SignatureText").Text); Assert.Null(window.RunningTask);
            Assert.Equal(Visibility.Visible, Field<System.Windows.Controls.ScrollViewer>(window, "SignatureScroll").Visibility);
        });
    }

    [Fact]
    public void Candidates_opened_on_load_survive_layout_and_idle_processing()
    {
        host.Invoke(() =>
        {
            const string draft = "void Main()\n{\n    qk.\n}";
            int offset = draft.IndexOf("qk.", StringComparison.Ordinal) + 3;
            var window = Quiet(new(ActionScriptTests.Script(draft), new()));
            window.Loaded += (_, _) => { Field<TextEditor>(window, "SourceBox").CaretOffset = offset; Command(window, ModifierKeys.Control); };
            try
            {
                window.Show(); window.Width = 820; window.Height = window.MaxHeight = 464; window.UpdateLayout();
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(Visibility.Visible, Field<ListBox>(window, "CompletionList").Visibility);
                Assert.Equal(offset, Field<TextEditor>(window, "SourceBox").CaretOffset);
            }
            finally { Invoke(window, "DiscardSource"); }
        });
    }

    [Theory] [InlineData("en")] [InlineData("de")] [InlineData("ar")]
    public void Candidate_list_leaves_source_and_footer_visible_in_short_windows(string language)
    {
        host.Invoke(() =>
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language); var window = Quiet(new(ActionScriptTests.Script(Source), new())); window.FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
                try
                {
                    window.Show(); window.Height = window.MaxHeight = 464; window.Width = 820; var source = Field<TextEditor>(window, "SourceBox"); source.CaretOffset = Source.IndexOf("Cl;", StringComparison.Ordinal) + 2;
                    Command(window, ModifierKeys.Control); window.UpdateLayout(); var save = Field<Button>(window, "SaveButton"); var at = save.TranslatePoint(new System.Windows.Point(), window);
                    Assert.InRange(at.Y, 0, window.ActualHeight - save.ActualHeight); Assert.True(source.ActualHeight > 20); Assert.True(Field<ListBox>(window, "CompletionList").ActualHeight > 0);
                }
                finally { Invoke(window, "DiscardSource"); }
            }
            finally { CultureInfo.CurrentUICulture = before; }
        });
    }

    [Fact]
    public void Hover_presentation_uses_symbol_metadata_and_closes_with_the_editor()
    {
        Edit((window, source) =>
        {
            source.Text = "void Main(){qk.Wait(1);}";
            typeof(ActionScriptWindow).GetMethod("ShowSourceTip", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [source.Text.IndexOf("Wait", StringComparison.Ordinal)]);
            var tip = (System.Windows.Controls.ToolTip)typeof(ActionScriptWindow).GetField("_sourceTip", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            Assert.True(tip.IsOpen); Assert.Contains("int durationMs", Assert.IsType<TextBlock>(tip.Content).Text);
            Invoke(window, "DiscardSource"); Assert.False(tip.IsOpen);
        });
    }

    [Fact]
    public void Completed_draft_runs_and_is_accepted_without_mutating_the_catalog()
    {
        host.Invoke(() =>
        {
            const string original = "int Main(){return Math.Ab(-1);}"; var action = ActionScriptTests.Script(original); var window = Quiet(new(action, new() { Actions = [action] })); Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var source = Field<TextEditor>(window, "SourceBox"); source.CaretOffset = original.IndexOf("Ab(", StringComparison.Ordinal) + 2; Command(window, ModifierKeys.Control);
                    Field<ListBox>(window, "CompletionList").SelectedItem = Assert.Single(Field<ListBox>(window, "CompletionList").Items.OfType<ActionScriptLanguage.Item>(), item => item.Name == "Abs");
                    typeof(ActionScriptWindow).GetMethod("AcceptCompletion", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
                    Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal("1", Field<TextBox>(window, "ResultBox").Text); Invoke(window, "SaveSource");
                }
                catch (Exception error) { failure = error; Invoke(window, "DiscardSource"); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Contains("Math.Abs(-1)", ((ScriptOperation)window.Definition.Content).Source); Assert.Equal(original, ((ScriptOperation)action.Content).Source);
        });
    }
}
