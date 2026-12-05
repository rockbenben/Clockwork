using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ICSharpCode.AvalonEdit;
using ICSharpCode.AvalonEdit.Folding;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptFoldingTests(WpfHost host)
{
    private const string Source = "string Main()\n{\n return \"hidden\";\n}";
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static FoldingManager Manager(TextEditor source) => source.TextArea.LeftMargins.OfType<FoldingMargin>().Single().FoldingManager;
    private static void Invoke(Window window, string name) => typeof(ActionScriptWindow).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static ActionScriptWindow Quiet(ActionScriptWindow window) { window.ShowActivated = false; window.ShowInTaskbar = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; return window; }
    private void Edit(Action<ActionScriptWindow, TextEditor> work)
    {
        host.Invoke(() =>
        {
            var window = Quiet(new(ActionScriptTests.Script(Source), new())); window.Show(); window.UpdateLayout();
            try { work(window, Field<TextEditor>(window, "SourceBox")); }
            finally { Invoke(window, "DiscardSource"); }
        });
    }

    [Fact]
    public void Folding_changes_visual_lines_without_text_undo_or_dirty_changes()
    {
        Edit((window, source) =>
        {
            var fold = Assert.Single(Manager(source).AllFoldings); fold.IsFolded = true; window.UpdateLayout(); source.TextArea.TextView.EnsureVisualLines();
            Assert.Contains(source.TextArea.TextView.VisualLines, line => line.LastDocumentLine.LineNumber > line.FirstDocumentLine.LineNumber);
            Assert.Equal(Source, source.Text); Assert.Equal(4, source.Document.LineCount); Assert.False(source.Document.UndoStack.CanUndo);
            fold.IsFolded = false; window.UpdateLayout(); source.TextArea.TextView.EnsureVisualLines();
            Assert.All(source.TextArea.TextView.VisualLines, line => Assert.Equal(line.FirstDocumentLine.LineNumber, line.LastDocumentLine.LineNumber));
            window.Close(); Assert.False(window.IsVisible);
        });
    }

    [Fact]
    public void Editing_before_a_fold_preserves_the_hidden_body_and_supports_undo()
    {
        Edit((window, source) =>
        {
            var fold = Assert.Single(Manager(source).AllFoldings); fold.IsFolded = true;
            source.Document.Insert(0, "// visible edit\n"); Assert.Equal("// visible edit\n" + Source, source.Text);
            Assert.True(Assert.Single(Manager(source).AllFoldings).IsFolded); source.Undo(); Assert.Equal(Source, source.Text);
            source.Document.Remove(source.Text.LastIndexOf('}'), 1); Assert.Empty(Manager(source).AllFoldings);
            source.Undo(); Assert.Single(Manager(source).AllFoldings);
        });
    }

    [Fact]
    public void Finding_hidden_text_expands_its_block_and_replacement_keeps_one_undo()
    {
        Edit((window, source) =>
        {
            Assert.Single(Manager(source).AllFoldings).IsFolded = true;
            ApplicationCommands.Replace.Execute(null, window); Field<TextBox>(window, "FindBox").Text = "hidden"; Field<TextBox>(window, "ReplacementBox").Text = "changed";
            Invoke(window, "FindNext"); Assert.Equal("hidden", source.SelectedText); Assert.False(Assert.Single(Manager(source).AllFoldings).IsFolded);
            Invoke(window, "ReplaceMatch"); Assert.Contains("changed", source.Text); source.Undo(); Assert.Equal(Source, source.Text);
        });
    }

    [Fact]
    public void A_compile_diagnostic_expands_the_original_source_range()
    {
        Edit((window, source) =>
        {
            source.Text = "string Main()\n{\n return MissingName;\n}"; var fold = Assert.Single(Manager(source).AllFoldings); fold.IsFolded = true;
            Invoke(window, "CheckSource"); Assert.False(fold.IsFolded); Assert.Equal(source.Text.IndexOf("MissingName", StringComparison.Ordinal), source.SelectionStart);
            Assert.Equal(1, source.SelectionLength);
        });
    }

    [Theory] [InlineData("ReplaceMatch")] [InlineData("ReplaceAllMatches")]
    public void Replacing_in_a_folded_document_preserves_mixed_original_newlines(string command)
    {
        Edit((window, source) =>
        {
            const string mixed = "string Main()\r\n{\n return \"hidden\";\r\n}";
            source.Text = mixed; Assert.Single(Manager(source).AllFoldings).IsFolded = true;
            ApplicationCommands.Replace.Execute(null, window); Field<TextBox>(window, "FindBox").Text = "hidden"; Field<TextBox>(window, "ReplacementBox").Text = "changed";
            Invoke(window, command); Assert.Equal(mixed.Replace("hidden", "changed", StringComparison.Ordinal), source.Text);
            source.Undo(); Assert.Equal(mixed, source.Text);
        });
    }

    [Fact]
    public void Readonly_source_can_fold_without_enabling_replacement()
    {
        Edit((window, source) =>
        {
            typeof(ActionScriptWindow).GetMethod("SetEditing", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [false]);
            var fold = Assert.Single(Manager(source).AllFoldings); fold.IsFolded = true; Assert.True(source.IsReadOnly);
            ApplicationCommands.Replace.Execute(null, window); Field<TextBox>(window, "FindBox").Text = "hidden"; Field<TextBox>(window, "ReplacementBox").Text = "changed";
            Invoke(window, "ReplaceAllMatches"); Assert.Equal(Source, source.Text); Assert.True(fold.IsFolded);
        });
    }

    [Fact]
    public void Running_and_accepting_a_folded_draft_uses_the_complete_source()
    {
        host.Invoke(() =>
        {
            var action = ActionScriptTests.Script(Source); var window = Quiet(new(action, new() { Actions = [action] })); Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    var source = Field<TextEditor>(window, "SourceBox"); Assert.Single(Manager(source).AllFoldings).IsFolded = true;
                    ((RoutedCommand)window.InputBindings.OfType<KeyBinding>().Single(binding => binding.Key == Key.F5).Command).Execute(null, window);
                    await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal("hidden", Field<TextBox>(window, "ResultBox").Text); Assert.Equal(Source, source.Text);
                    Invoke(window, "SaveSource");
                }
                catch (Exception error) { failure = error; Invoke(window, "DiscardSource"); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Equal(Source, ((ScriptOperation)window.Definition.Content).Source); Assert.Equal(Source, ((ScriptOperation)action.Content).Source);
        });
    }
}
