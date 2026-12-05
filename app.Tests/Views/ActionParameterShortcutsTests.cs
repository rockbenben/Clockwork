using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using TreeView = System.Windows.Controls.TreeView;
using PasswordBox = System.Windows.Controls.PasswordBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public sealed class ActionParameterShortcutsTests(WpfHost host)
{
    private static RoutedCommand Command(TextBox field, Key key, ModifierKeys modifiers = ModifierKeys.None)
        => Assert.IsType<RoutedCommand>(field.InputBindings.OfType<KeyBinding>().Single(b => b.Key == key && b.Modifiers == modifiers).Command);
    private static void Cycle(TextBox field) => Command(field, Key.F1).Execute(null, field);
    private static RoutedCommand Copy(TextBox field) => Command(field, Key.C, ModifierKeys.Control | ModifierKeys.Shift);
    private static TextBox Value(Window editor, string key) => ((StackPanel)editor.FindName("ParameterPanel")).Children.OfType<TextBox>().Single(t => Equals(t.Tag, key));
    private static void Select(Window editor)
    {
        ((ActionProgramWindow)editor).AdvancedParameters = true;
        ((TreeViewItem)((TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
        editor.UpdateLayout();
    }
    private static void Invoke(Window editor, string method) => editor.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
    private static ActionProgram Program() => new() { Steps = [ActionModules.Create("sys:openUrl")] };

    [Theory]
    [InlineData("")]
    [InlineData("{n} + 1")]
    [InlineData("first\nsecond")]
    [InlineData("  $= prefix is not at the start")]
    public void F1_cycles_prefixes_without_changing_or_evaluating_the_body(string body)
    {
        host.Invoke(() =>
        {
            var field = new TextBox { Text = body, AcceptsReturn = true };
            ActionParameterShortcuts.Attach(field, true, _ => Assert.Fail("F1 must not copy"), _ => Assert.Fail("F1 must not report"));
            field.Select(body.Length, 0);
            Cycle(field); Assert.Equal("$$" + body, field.Text); Assert.Equal(body.Length + 2, field.SelectionStart);
            Cycle(field); Assert.Equal("$=" + body, field.Text);
            Cycle(field); Assert.Equal(body, field.Text); Assert.Equal(body.Length, field.SelectionStart);
        });
    }

    [Fact]
    public void Prefix_edits_preserve_the_body_selection_and_have_a_single_undo_unit()
    {
        host.Invoke(() =>
        {
            var field = new TextBox { Text = "hello {name}" };
            ActionParameterShortcuts.Attach(field, true, _ => { }, _ => Assert.Fail("no failure"));
            var window = new Window { Content = field, Width = 400, Height = 200, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                window.Show(); window.UpdateLayout(); field.Focus();
                field.Select(6, 6);
                Cycle(field);
                Assert.Equal("{name}", field.SelectedText);
                Assert.True(field.CanUndo);
                field.Undo(); Assert.Equal("hello {name}", field.Text);
                field.Redo(); Assert.Equal("$$hello {name}", field.Text);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData("$$first\n{missing}")]
    [InlineData("$= throw new Exception()")]
    [InlineData("raw text")]
    public void Copy_takes_the_whole_raw_binding_even_with_a_partial_selection(string text)
    {
        host.Invoke(() =>
        {
            var field = new TextBox { Text = text, AcceptsReturn = true };
            var copied = new List<string>();
            ActionParameterShortcuts.Attach(field, true, copied.Add, _ => Assert.Fail("no failure"));
            field.Select(2, 2);
            var command = Copy(field);
            Assert.True(command.CanExecute(null, field)); command.Execute(null, field);
            Assert.Equal([text], copied);
            Assert.Equal(text, field.Text); Assert.Equal(2, field.SelectionStart); Assert.Equal(2, field.SelectionLength);
        });
    }

    [Fact]
    public void Disabled_empty_readonly_and_literal_fields_respect_their_editing_boundaries()
    {
        host.Invoke(() =>
        {
            var copied = new List<string>(); var field = new TextBox { Text = "raw" };
            ActionParameterShortcuts.Attach(field, true, copied.Add, _ => Assert.Fail("no failure"));
            field.IsEnabled = false;
            Assert.False(Command(field, Key.F1).CanExecute(null, field)); Cycle(field);
            Assert.False(Copy(field).CanExecute(null, field)); Copy(field).Execute(null, field);
            Assert.Equal("raw", field.Text); Assert.Empty(copied);
            field.IsEnabled = true; field.IsReadOnly = true;
            Assert.False(Command(field, Key.F1).CanExecute(null, field)); Cycle(field); Assert.Equal("raw", field.Text);
            Copy(field).Execute(null, field); Assert.Equal(["raw"], copied);
            field.IsReadOnly = false; field.Text = "";
            Assert.False(Copy(field).CanExecute(null, field)); Copy(field).Execute(null, field); Assert.Single(copied);
            var literal = new TextBox { Text = "recorded" };
            ActionParameterShortcuts.Attach(literal, false, copied.Add, _ => Assert.Fail("no failure"));
            Assert.DoesNotContain(literal.InputBindings.OfType<KeyBinding>(), b => b.Key == Key.F1);
            Copy(literal).Execute(null, literal); Assert.Equal("recorded", copied.Last());
        });
    }

    [Fact]
    public void A_failed_copy_reports_the_failure_without_mutating_the_binding()
    {
        host.Invoke(() =>
        {
            var field = new TextBox { Text = "$= {missing}" };
            var expected = new IOException("clipboard busy"); Exception? reported = null;
            ActionParameterShortcuts.Attach(field, true, _ => throw expected, error => reported = error);
            Copy(field).Execute(null, field);
            Assert.Same(expected, reported); Assert.Equal("$= {missing}", field.Text);
        });
    }

    [Fact]
    public void Editor_shortcuts_save_reload_and_run_the_new_binding_without_changing_the_original()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-parameter-shortcuts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var original = Program(); var copied = new List<string>();
                var editor = new ActionProgramWindow(original, new(CopyParameterText: copied.Add))
                    { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
                Exception? failure = null;
                var rehearsal = ActionStepParametersWindow.Rehearse;
                ActionStepParametersWindow.Rehearse = dialog =>
                {
                    try
                    {
                        var field = Value(editor, "url");
                        field.Text = "\"https://example.invalid/shortcuts\"";
                        Cycle(field); Cycle(field);
                        Copy(field).Execute(null, field);
                        Assert.Equal("$=\"https://example.invalid/shortcuts\"", editor.Program.Steps[0].Inputs["url"].Value);
                        field.Undo(); Assert.StartsWith("$$", editor.Program.Steps[0].Inputs["url"].Value);
                        field.Redo(); Assert.Equal(copied.Single(), editor.Program.Steps[0].Inputs["url"].Value);
                        ((System.Windows.Controls.Button)dialog.FindName("AcceptButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    }
                    catch (Exception error) { failure = error; dialog.Close(); }
                };
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        Select(editor); editor.CreateStepParameterEditor().ShowDialog();
                        if (failure != null) { editor.Close(); return; }
                        Invoke(editor, "SaveProgram");
                    }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                bool? accepted;
                try { accepted = editor.ShowDialog(); }
                finally { ActionStepParametersWindow.Rehearse = rehearsal; editor.Close(); }
                Assert.Null(failure); Assert.True(accepted);
                Assert.Equal(original.Steps[0].Inputs["url"].Value, ActionModules.Create("sys:openUrl").Inputs["url"].Value);
                Assert.Equal([editor.Program.Steps[0].Inputs["url"].Value], copied);
                var definition = new ActionDefinition { Name = "shortcuts", Content = editor.Program };
                var path = Path.Combine(directory, ActionLibrary.FileName);
                new ActionLibrary(path).Save(new() { Actions = [definition] });
                var library = new ActionLibrary(path).Document; var opened = new List<string>();
                var result = new ActionRuntime().Run(library.Resolve(definition.Id), new() { OpenUrl = opened.Add }, library);
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(["https://example.invalid/shortcuts"], opened);
            });
        }
        finally
        {
            foreach (var file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    [Fact]
    public void Variable_sources_and_password_controls_do_not_expose_mode_or_copy_operations()
    {
        host.Invoke(() =>
        {
            var program = Program(); program.Variables.Add(new() { Name = "address", DefaultValue = "https://example.invalid" });
            program.Steps[0].Inputs["url"].Variable = "address";
            var editor = new ActionProgramWindow(program, new(CopyParameterText: _ => Assert.Fail("disabled source must not copy")))
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                editor.Show(); Select(editor); var field = Value(editor, "url");
                Assert.False(Command(field, Key.F1).CanExecute(null, field));
                Assert.False(Copy(field).CanExecute(null, field));
                Cycle(field); Copy(field).Execute(null, field);
                Assert.Equal("address", editor.Program.Steps[0].Inputs["url"].Variable);
                Assert.Equal(program.Steps[0].Inputs["url"].Value, field.Text);
            }
            finally { editor.Close(); }
            var run = ActionModules.Create(ActionRun.Key); run.Inputs["password"].Value = "secret";
            var passwordEditor = new ActionProgramWindow(new() { Steps = [run] })
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                passwordEditor.Show(); Select(passwordEditor);
                var password = ((StackPanel)passwordEditor.FindName("ParameterPanel")).Children.OfType<PasswordBox>().Single();
                Assert.Empty(password.InputBindings.Cast<InputBinding>());
            }
            finally { passwordEditor.Close(); }
        });
    }
}
