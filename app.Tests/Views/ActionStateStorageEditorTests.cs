using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionStateStorageEditorTests(WpfHost host)
{
    private static StackPanel Fields(Window editor) => (StackPanel)editor.FindName("ParameterPanel");
    private static TextBox Text(Window editor, string key) => Fields(editor).Children.OfType<TextBox>().Single(value => Equals(value.Tag, key));
    private static ComboBox Pick(Window editor, string key) => Fields(editor).Children.OfType<ComboBox>().Single(value => Equals(value.Tag, key));
    private static void Select(Window editor) => ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
    private static void Save(Window editor) => typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [editor, new RoutedEventArgs()]);
    private static ActionProgramWindow Quiet(ActionProgramWindow editor) { editor.ShowActivated = false; editor.ShowInTaskbar = false; editor.WindowStartupLocation = WindowStartupLocation.Manual; editor.Left = -10000; return editor; }

    [Theory]
    [InlineData("saveActionState", "value")] [InlineData("saveGlobalState", "value")]
    [InlineData("UpdateActionBadge", "badgeText")] [InlineData("UpdateOverlyIcon", "overlayIcon")] [InlineData("UpdateContextMenu", "actionContextMenu")]
    public void Operation_selection_shows_only_its_inputs_and_hides_read_receivers(string operation, string expected) => host.Invoke(() =>
    {
        var editor = Quiet(new(ActionStateStorageTests.Program(ActionStateStorageTests.Step()))); editor.Show();
        try
        {
            Select(editor); Pick(editor, "select:type").SelectedValue = operation;
            Assert.Contains(Fields(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, expected));
            Assert.DoesNotContain(Fields(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, "defaultValue") || Equals(box.Tag, "inputIfEmpty") || Equals(box.Tag, "prompt"));
            Assert.DoesNotContain(Fields(editor).Children.OfType<ComboBox>(), box => Equals(box.Tag, "isSuccess") || Equals(box.Tag, "isEmpty"));
        }
        finally { editor.Close(); }
    });
    [Fact]
    public void Variable_binding_save_reload_and_execution_share_the_script_state_backend()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-state-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var original = ActionStateStorageTests.Program(ActionStateStorageTests.Step()); original.Variables.Add(new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "42" });
                var editor = Quiet(new(original)); Exception? failure = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try { Select(editor); Pick(editor, "select:type").SelectedValue = "saveActionState"; Text(editor, "key").Text = "counter"; Pick(editor, "value").SelectedValue = "n"; Assert.False(Text(editor, "value").IsEnabled); Save(editor); }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); Assert.Null(failure); Assert.Equal("readActionState", original.Steps[0].Inputs["type"].Value);
                string path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); var action = new ActionDefinition { Id = "state", Name = "state", Content = editor.Program }; library.Save(new() { Actions = [action] });
                var loaded = new ActionLibrary(path).Document; var runtime = new ActionRuntime(); var result = runtime.Run(loaded.Resolve("state"), new() { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { "state" } }, loaded);
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("42", runtime.StateValues.Get("state", "counter"));
            });
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    [Theory] [InlineData("de")] [InlineData("ar")]
    public void Read_fields_and_three_receivers_leave_the_footer_visible_in_a_short_window(string language) => host.Invoke(() =>
    {
        var previous = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language); var step = ActionStateStorageTests.Step("readGlobalState"); step.Inputs["inputIfEmpty"].Value = "true";
            var editor = Quiet(new(ActionStateStorageTests.Program(step))); editor.FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
            try
            {
                editor.Show(); editor.Width = 820; editor.Height = editor.MaxHeight = 464; Select(editor); editor.UpdateLayout();
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Text(editor, "key").FlowDirection); Assert.NotNull(Text(editor, "prompt"));
                foreach (string key in new[] { "isSuccess", "value", "isEmpty" }) Assert.NotNull(Pick(editor, key));
                var button = (Button)editor.FindName("SaveProgramButton"); var point = button.TranslatePoint(new System.Windows.Point(), editor); Assert.InRange(point.Y, 0, editor.ActualHeight - button.ActualHeight);
            }
            finally { editor.Close(); }
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    });
}
