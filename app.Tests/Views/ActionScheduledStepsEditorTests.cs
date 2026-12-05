using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Services;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScheduledStepsEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static void Drive(Window window, Action script, bool expected = true)
    {
        Exception? error = null; window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
        window.Dispatcher.BeginInvoke(() => { try { script(); } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(expected, window.ShowDialog()); Assert.Null(error);
    }
    private static Reminder Task()
    {
        var (action, block) = ActionScheduledStepsTests.Sample(); var program = (ActionProgram)action.Content;
        var request = ActionAppointment.Steps(program, [], block, new Dictionary<string, object> { ["query"] = "saved" }, ["query"], "raw", DateTime.Now.AddHours(1));
        return ActionAppointment.Prepare(request, new(), DateTime.Now);
    }

    [Fact]
    public void The_block_editor_adds_real_children_and_roundtrips_capture_names_and_timing()
    {
        host.Invoke(() =>
        {
            var (action, _) = ActionScheduledStepsTests.Sample(); var original = (ActionProgram)action.Content;
            var editor = new ActionProgramWindow(original);
            Drive(editor, () =>
            {
                var tree = Field<TreeView>(editor, "StepTree"); var block = (TreeViewItem)tree.Items[1];
                Assert.Equal(Clockwork.I18n.Strings.Get("Flow_Steps"), ((TextBlock)((TreeViewItem)block.Items[0]).Header).Text);
                ((TreeViewItem)block.Items[0]).IsSelected = true;
                Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == "sys:delay");
                Invoke(editor, "AddStep");
                ((TreeViewItem)tree.Items[1]).IsSelected = true;
                var panel = Field<StackPanel>(editor, "ParameterPanel");
                Assert.DoesNotContain(panel.Children.OfType<ComboBox>(), box => Equals(box.Tag, "select:actionId"));
                panel.Children.OfType<TextBox>().Single(box => Equals(box.Tag, "capture")).Text = "[\"query\",\"receipt\"]";
                panel.Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "select:mode")).SelectedValue = "at";
                panel = Field<StackPanel>(editor, "ParameterPanel");
                Assert.DoesNotContain(panel.Children.OfType<TextBox>(), box => Equals(box.Tag, "afterMinutes"));
                var at = panel.Children.OfType<TextBox>().Single(box => Equals(box.Tag, "at"));
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, at.FlowDirection); at.Text = "2026-12-12 10:00:01";
                Invoke(editor, "SaveProgram");
            });
            Assert.Single(original.Steps[1].Then); var saved = editor.Program.Steps[1]; Assert.Equal(2, saved.Then.Count);
            Assert.Equal("sys:delay", saved.Then[1].Module); Assert.Equal("at", saved.Inputs["mode"].Value);
            Assert.Equal("[\"query\",\"receipt\"]", saved.Inputs["capture"].Value);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Task_editing_retains_captured_inputs_or_explicitly_clears_them_without_mutating_the_source(bool clear)
    {
        host.Invoke(() =>
        {
            var task = Task(); var editor = new ReminderEditorWindow(task, actions: new());
            Drive(editor, () =>
            {
                Assert.Equal(Visibility.Visible, Field<StackPanel>(editor, "CapturedInputsRow").Visibility);
                Assert.Contains("query", Field<TextBlock>(editor, "CapturedInputsText").Text);
                if (clear) { Invoke(editor, "ClearCaptured"); Assert.Equal(Visibility.Collapsed, Field<StackPanel>(editor, "CapturedInputsRow").Visibility); }
                Field<TextBox>(editor, "LibraryParameterBox").Text = "new raw"; Invoke(editor, "Ok_Click");
            });
            Assert.Single(task.LibraryAction!.CapturedVariables); Assert.Equal("raw", task.LibraryAction.InputParameter);
            Assert.Equal(clear ? 0 : 1, editor.Result!.LibraryAction!.CapturedVariables.Count);
            var plan = new ActionReminderPlan(editor.Result, new()); var opened = new List<string>();
            Assert.True(new ActionRuntime().Run(plan.Action, new() { OpenUrl = opened.Add, InitialVariables = plan.InitialVariables }, plan.Document, plan.Reference.InputParameter).Completed);
            Assert.Equal(clear ? "https://example.com/default/new raw" : "https://example.com/saved/new raw", Assert.Single(opened));
        });
    }

    [Fact]
    public void Cancelling_a_capture_clear_keeps_the_original_task_and_switching_targets_discards_private_inputs()
    {
        host.Invoke(() =>
        {
            var task = Task(); var cancel = new ReminderEditorWindow(task, actions: new());
            Drive(cancel, () => { Invoke(cancel, "ClearCaptured"); cancel.DialogResult = false; }, false);
            Assert.Single(task.LibraryAction!.CapturedVariables);
            var target = new ActionDefinition { Name = "Live", Content = new UrlOperation { Url = "https://example.com" } };
            var editor = new ReminderEditorWindow(task, actions: new() { Actions = [target] });
            Drive(editor, () => { Field<ComboBox>(editor, "LibraryActionPicker").SelectedValue = target.Id; Invoke(editor, "Ok_Click"); });
            Assert.Equal(target.Id, editor.Result!.LibraryAction!.ActionId); Assert.Null(editor.Result.LibraryAction.Snapshot); Assert.Empty(editor.Result.LibraryAction.CapturedVariables);
        });
    }

    [Fact]
    public async System.Threading.Tasks.Task The_actual_host_saves_then_reloads_and_dispatches_the_frozen_body_and_data()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-inline-host-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var (action, block) = ActionScheduledStepsTests.Sample(); var catalog = new ActionLibraryDocument { Actions = [action] }; var config = new RootConfig();
            var path = Path.Combine(directory, "settings.json"); var diagnostics = new AppDiagnostics(() => directory);
            var runner = new RunOrchestrator(() => config, () => directory, diagnostics) { ActionCatalog = () => catalog };
            var scheduler = new ReminderScheduler(() => config, () => directory, () => Assert.Fail("no second save"), diagnostics, runner);
            int writes = 0; scheduler.WriteAppointmentConfig = candidate => { Assert.Empty(config.Reminders); ConfigStore.Write(candidate, path); writes++; };
            scheduler.RebuildReminderRows = () => Assert.Single(config.Reminders); runner.ScheduleLibraryAction = scheduler.CreateLibraryAppointment;
            var result = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => Assert.Fail("not due"), ReadSelectedText = (_, _) => new(true, "host-value") }, document: catalog);
            Assert.True(result.Completed); Assert.Equal(1, writes); Assert.False(runner.IsRunning);
            var task = ConfigStore.Read(path).Reminders.Single(); catalog.Actions.Clear(); block.Then.Clear();
            var opened = new List<string>(); runner.CreateLibraryHost = (invocation, target) =>
            { Assert.Equal(0, target); Assert.Equal(ActionEntrySource.Schedule, invocation.Source); return new() { OpenUrl = opened.Add, Invocation = invocation }; };
            var due = await scheduler.RunReminderActionAsync(new(task, catalog), 0, false);
            Assert.True(due.Completed); Assert.Equal("https://example.com/host-value/raw", Assert.Single(opened)); Assert.False(runner.IsRunning);
        }
        finally { StopSignal.Clear(); Directory.Delete(directory, true); }
    }
}
