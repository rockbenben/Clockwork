using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;
using TabControl = System.Windows.Controls.TabControl;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptSearchTests(WpfHost host)
{
    private const string Source = "string Main()=>\"alpha ALPHA alpha\";";
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string name) => typeof(ActionScriptWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static ActionScriptWindow Quiet(ActionScriptWindow window) { window.ShowActivated = false; window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; return window; }
    private void Edit(Action<ActionScriptWindow> work)
    {
        host.Invoke(() =>
        {
            var window = Quiet(new(ActionScriptTests.Script(Source), new())); window.Show(); window.UpdateLayout();
            try { work(window); }
            finally { Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text = Source; window.Close(); }
        });
    }

    [Fact]
    public void Find_and_replace_commands_open_source_seed_selection_and_leave_only_query_state_dirty()
    {
        Edit(window =>
        {
            var text = Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox"); text.Select(Source.IndexOf("alpha", StringComparison.Ordinal), 5); Field<TabControl>(window, "Tabs").SelectedIndex = 1;
            ApplicationCommands.Find.Execute(null, window);
            Assert.Equal(0, Field<TabControl>(window, "Tabs").SelectedIndex); Assert.Equal("alpha", Field<TextBox>(window, "FindBox").Text);
            Assert.Equal(Visibility.Visible, Field<ScrollViewer>(window, "SearchScroll").Visibility); Assert.Equal(Visibility.Collapsed, Field<WrapPanel>(window, "ReplacePanel").Visibility);
            ApplicationCommands.Replace.Execute(null, window); Assert.Equal(Visibility.Visible, Field<WrapPanel>(window, "ReplacePanel").Visibility); Assert.Equal(Source, text.Text);
            Assert.Contains(window.InputBindings.OfType<KeyBinding>(), binding => binding.Command == ApplicationCommands.Find && binding.Key == Key.F && binding.Modifiers == ModifierKeys.Control);
            Assert.Contains(window.InputBindings.OfType<KeyBinding>(), binding => binding.Command == ApplicationCommands.Replace && binding.Key == Key.H && binding.Modifiers == ModifierKeys.Control);
            window.Close(); Assert.False(window.IsVisible);
        });
    }

    [Fact]
    public void Forward_previous_wrap_case_changes_and_nonmatch_status_follow_current_source()
    {
        Edit(window =>
        {
            ApplicationCommands.Find.Execute(null, window); var text = Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox"); Field<TextBox>(window, "FindBox").Text = "alpha";
            text.Select(0, 0); ((RoutedCommand)window.InputBindings.OfType<KeyBinding>().Single(binding => binding.Key == Key.F3 && binding.Modifiers == ModifierKeys.None).Command).Execute(null, window); int first = text.SelectionStart;
            Invoke(window, "FindNext"); int second = text.SelectionStart;
            Assert.True(second > first); Invoke(window, "FindNext"); Assert.Equal(first, text.SelectionStart); Invoke(window, "FindPrevious"); Assert.Equal(second, text.SelectionStart);
            Field<CheckBox>(window, "MatchCaseBox").IsChecked = false; text.Select(first, 5); Invoke(window, "FindNext"); Assert.Equal("ALPHA", text.SelectedText);
            text.Select(first + 1, 5); Assert.StartsWith("0 / ", Field<TextBlock>(window, "SearchStatus").Text);
            Field<TextBox>(window, "FindBox").Text = "not present"; Assert.False(Field<Button>(window, "NextMatchButton").IsEnabled); Assert.Equal(Source, text.Text);
        });
    }

    [Fact]
    public void Replace_one_and_all_change_only_the_draft_and_each_supports_one_undo()
    {
        Edit(window =>
        {
            ApplicationCommands.Replace.Execute(null, window); var text = Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox"); Field<TextBox>(window, "FindBox").Text = "alpha"; Field<TextBox>(window, "ReplacementBox").Text = "beta";
            text.Select(0, 0); Invoke(window, "ReplaceMatch"); Assert.Equal("string Main()=>\"beta ALPHA alpha\";", text.Text); text.Undo(); Assert.Equal(Source, text.Text);
            Field<TextBox>(window, "ReplacementBox").Text = "alphaalpha"; Invoke(window, "ReplaceAllMatches"); Assert.Equal(Source.Replace("alpha", "alphaalpha", StringComparison.Ordinal), text.Text);
            text.Undo(); Assert.Equal(Source, text.Text); Assert.Equal(Source, ((ScriptOperation)window.Definition.Content).Source);
        });
    }

    [Fact]
    public void Readonly_source_allows_navigation_but_rejects_replacement_handlers()
    {
        Edit(window =>
        {
            ApplicationCommands.Replace.Execute(null, window); Field<TextBox>(window, "FindBox").Text = "alpha"; Field<TextBox>(window, "ReplacementBox").Text = "changed";
            typeof(ActionScriptWindow).GetMethod("SetEditing", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [false]);
            Invoke(window, "FindNext"); Assert.Equal("alpha", Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").SelectedText);
            Assert.False(Field<Button>(window, "ReplaceMatchButton").IsEnabled); Assert.False(Field<Button>(window, "ReplaceAllMatchesButton").IsEnabled);
            Invoke(window, "ReplaceMatch"); Invoke(window, "ReplaceAllMatches"); Assert.Equal(Source, Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text);
            typeof(ActionScriptWindow).GetMethod("SetEditing", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [true]); Assert.True(Field<Button>(window, "ReplaceAllMatchesButton").IsEnabled);
        });
    }

    [Fact]
    public void Search_enter_preserves_the_query_focus_and_escape_only_hides_search()
    {
        Edit(window =>
        {
            ApplicationCommands.Find.Execute(null, window); var query = Field<TextBox>(window, "FindBox"); query.Text = "alpha";
            var enter = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Enter) { RoutedEvent = UIElement.PreviewKeyDownEvent }; query.RaiseEvent(enter);
            Assert.True(enter.Handled); Assert.Same(query, FocusManager.GetFocusedElement(window)); Assert.Equal(Source, Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text);
            Invoke(window, "FindNext"); var escape = new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, Key.Escape) { RoutedEvent = UIElement.PreviewKeyDownEvent }; Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").RaiseEvent(escape);
            Assert.True(escape.Handled); Assert.Equal(Visibility.Collapsed, Field<ScrollViewer>(window, "SearchScroll").Visibility); Assert.True(window.IsVisible);
        });
    }

    [Fact]
    public void Replacement_stays_blocked_until_background_completion_but_search_still_navigates()
    {
        host.Invoke(() =>
        {
            var tail = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var window = Quiet(new(ActionScriptTests.Script(Source), new(), (_, _, _) => Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []) { BackgroundCompletion = tail.Task }))); Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    ApplicationCommands.Replace.Execute(null, window); Field<TextBox>(window, "FindBox").Text = "alpha"; Field<TextBox>(window, "ReplacementBox").Text = "beta";
                    Invoke(window, "RunSource"); Assert.True(Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").IsReadOnly); Assert.False(window.RunningTask!.IsCompleted);
                    Invoke(window, "ReplaceAllMatches"); Assert.Equal(Source, Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text); Invoke(window, "FindNext"); Assert.Equal("alpha", Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").SelectedText);
                    tail.SetResult(new(true, false, new Dictionary<string, object>(), [])); await window.RunningTask.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.False(Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").IsReadOnly); Invoke(window, "ReplaceAllMatches"); Assert.Contains("beta ALPHA beta", Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").Text);
                }
                catch (Exception error) { failure = error; }
                finally
                {
                    tail.TrySetResult(new(true, false, new Dictionary<string, object>(), []));
                    if (window.RunningTask != null) try { await window.RunningTask.WaitAsync(TimeSpan.FromSeconds(15)); } catch (Exception error) { failure ??= error; }
                    Invoke(window, "DiscardSource");
                }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }

    [Fact]
    public void Replaced_source_is_accepted_to_the_editor_definition_before_the_catalog_is_saved()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script(Source); var document = new ActionLibraryDocument { Actions = [action] }; var window = Quiet(new(action, document)); Exception? failure = null;
            window.Dispatcher.BeginInvoke(() =>
            {
                try { ApplicationCommands.Replace.Execute(null, window); Field<TextBox>(window, "FindBox").Text = "alpha"; Field<TextBox>(window, "ReplacementBox").Text = "beta"; Invoke(window, "ReplaceAllMatches"); Invoke(window, "SaveSource"); }
                catch (Exception error) { failure = error; Invoke(window, "DiscardSource"); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Contains("beta ALPHA beta", ((ScriptOperation)window.Definition.Content).Source); Assert.Equal(Source, ((ScriptOperation)document.Actions.Single().Content).Source);
        });
    }

    [Theory] [InlineData("en")] [InlineData("de")] [InlineData("ar")] [InlineData("zh-TW")]
    public void Search_controls_scroll_and_keep_the_footer_inside_a_small_window(string language)
    {
        host.Invoke(() =>
        {
            var before = CultureInfo.CurrentUICulture;
            try
            {
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language); var window = Quiet(new(ActionScriptTests.Script(Source), new())); window.FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
                try
                {
                    window.Show();
                    window.Height = 420;
                    window.Width = 760;
                    ApplicationCommands.Replace.Execute(null, window);
                    Field<TextBox>(window, "FindBox").Text = "alpha";
                    var replacement = Field<TextBox>(window, "ReplacementBox");
                    replacement.Text = "beta";
                    window.UpdateLayout();

                    var save = Field<Button>(window, "SaveButton");
                    var point = save.TranslatePoint(new System.Windows.Point(), window);
                    Assert.InRange(point.Y, 0, window.ActualHeight - save.ActualHeight);
                    var source = Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox");
                    var view = source.TextArea.TextView;
                    Assert.True(view.ActualHeight >= 5 * view.DefaultLineHeight, $"{language}: source viewport {view.ActualHeight}, line height {view.DefaultLineHeight}");

                    var scroll = Field<ScrollViewer>(window, "SearchScroll");
                    var replaceAll = Field<Button>(window, "ReplaceAllMatchesButton");
                    replaceAll.BringIntoView();
                    window.UpdateLayout();
                    var content = (FrameworkElement)scroll.Content;
                    var buttonPosition = replaceAll.TranslatePoint(new System.Windows.Point(), content);
                    Assert.InRange(buttonPosition.Y, scroll.VerticalOffset - 0.5, scroll.VerticalOffset + scroll.ViewportHeight - replaceAll.ActualHeight + 0.5);
                    Assert.True(replaceAll.IsEnabled);

                    window.Height = 680;
                    window.UpdateLayout();
                    Assert.Equal(0, Grid.GetColumn(scroll));
                    Assert.Equal("beta", replacement.Text);
                }
                finally { window.Close(); }
            }
            finally { CultureInfo.CurrentUICulture = before; }
        });
    }
}
