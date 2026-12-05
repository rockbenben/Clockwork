using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Services;
using Clockwork.Tests.Core;
using Clockwork.ViewModels;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionAppointmentEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(object target, string method, params object[] args)
        => target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);
    private static void Drive(Window window, Action script)
    {
        Exception? failure = null;
        window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
        window.Dispatcher.BeginInvoke(() => { try { script(); } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        var result = window.ShowDialog(); Assert.Null(failure); Assert.True(result);
    }
    private static (ReminderScheduler Scheduler, RunOrchestrator Runner) Services(RootConfig config, ActionLibraryDocument document, string directory)
    {
        var diagnostics = new AppDiagnostics(() => directory);
        var runner = new RunOrchestrator(() => config, () => directory, diagnostics) { ActionCatalog = () => document };
        var scheduler = new ReminderScheduler(() => config, () => directory, () => { }, diagnostics, runner);
        runner.ScheduleLibraryAction = scheduler.CreateLibraryAppointment;
        return (scheduler, runner);
    }

    [Fact]
    public async Task The_real_run_pipeline_commits_once_before_publishing_and_reloads_as_a_new_due_invocation()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-appointment-run-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var (document, caller, _) = ActionAppointmentTests.Sample(); var config = new RootConfig();
            var (scheduler, runner) = Services(config, document, directory); var path = Path.Combine(directory, "settings.json");
            ReminderListVm? rows = null; int writes = 0;
            host.Invoke(() => rows = new ReminderListVm(config, () => Assert.Fail("resync must not perform a second save")));
            scheduler.WriteAppointmentConfig = snapshot =>
            {
                Assert.Empty(config.Reminders); Assert.Empty(rows!.Rows); ConfigStore.Write(snapshot, path); writes++;
            };
            scheduler.RebuildReminderRows = () => rows!.Resync();
            var result = await runner.RunLibraryAsync(caller, new() { OpenUrl = _ => Assert.Fail("not due") }, document: document);
            Assert.True(result.Completed); Assert.Equal(1, writes); Assert.False(runner.IsRunning);
            var task = Assert.Single(ConfigStore.Read(path).Reminders); Assert.Equal(task.Id, result.Variables["appointment"]);
            host.Invoke(() => Assert.Same(config.Reminders[0], Assert.Single(rows!.Rows).Reminder));
            var now = task.ScheduledAt!.Value; var state = new ReminderState();
            var decision = ReminderEngine.Decide(task, now, now.AddHours(-1), state); Assert.Equal("arm", decision.Action);
            state.PendingFireAt = decision.Base; state.PendingForDate = ReminderEngine.DateKey(now);
            Assert.Equal("fire", ReminderEngine.Decide(task, now.AddSeconds(1), now.AddHours(-1), state).Action);
            var reloaded = Services(new() { Reminders = [task] }, document, directory); var opened = new List<string>();
            reloaded.Runner.CreateLibraryHost = (source, target) =>
            {
                Assert.Equal(ActionEntrySource.Schedule, source.Source); Assert.False(source.Interactive); Assert.Equal(0, target);
                return new() { Invocation = source, OpenUrl = opened.Add };
            };
            var plan = new ActionReminderPlan(task, document);
            var dueResult = await reloaded.Scheduler.RunReminderActionAsync(plan, 0, false);
            Assert.True(dueResult.Completed); Assert.Equal("https://example.com/original", Assert.Single(opened));
        }
        finally { StopSignal.Clear(); Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task A_failed_atomic_write_leaves_both_live_models_and_rows_unchanged()
    {
        var (document, caller, _) = ActionAppointmentTests.Sample(); var config = new RootConfig();
        var (scheduler, runner) = Services(config, document, Path.GetTempPath()); int rebuilds = 0;
        scheduler.WriteAppointmentConfig = _ => throw new IOException("isolated write failed"); scheduler.RebuildReminderRows = () => rebuilds++;
        var result = await runner.RunLibraryAsync(caller, new() { OpenUrl = _ => { } }, document: document);
        Assert.False(result.Completed); Assert.False(result.Cancelled); Assert.Empty(config.Reminders); Assert.Equal(0, rebuilds);
        Assert.Equal(false, result.Variables["scheduled"]); Assert.Equal("", result.Variables["appointment"]);
        Assert.Contains(result.Events, e => e.Error == "isolated write failed"); Assert.False(runner.IsRunning);
    }

    [Fact]
    public void Cancellation_before_commit_and_a_missing_publisher_never_write_a_task()
    {
        host.Invoke(() =>
        {
            var (document, _, target) = ActionAppointmentTests.Sample(); var config = new RootConfig();
            var (scheduler, _) = Services(config, document, Path.GetTempPath()); int writes = 0;
            scheduler.WriteAppointmentConfig = _ => writes++;
            var request = new ActionAppointmentRequest(target, "", DateTime.Now.AddMinutes(1), false);
            Assert.Equal("", scheduler.CreateLibraryAppointment(request, () => true));
            Assert.Throws<InvalidOperationException>(() => scheduler.CreateLibraryAppointment(request, () => false));
            Assert.Equal(0, writes); Assert.Empty(config.Reminders);
        });
    }

    [Fact]
    public async Task A_stop_after_commit_keeps_the_durable_task_and_cancels_the_parent()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-appointment-commit-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var (document, caller, _) = ActionAppointmentTests.Sample(); var config = new RootConfig();
            var (scheduler, runner) = Services(config, document, directory); var path = Path.Combine(directory, "settings.json");
            scheduler.WriteAppointmentConfig = snapshot => { ConfigStore.Write(snapshot, path); runner.StopRunningActions(); };
            scheduler.RebuildReminderRows = () => { };
            var result = await runner.RunLibraryAsync(caller, new() { OpenUrl = _ => { } }, document: document);
            Assert.True(result.Cancelled); Assert.Single(config.Reminders); Assert.Single(ConfigStore.Read(path).Reminders); Assert.False(runner.IsRunning);
        }
        finally { StopSignal.Clear(); Directory.Delete(directory, true); }
    }

    [Fact]
    public void Snapshot_urls_can_be_edited_without_referencing_or_changing_the_source_action()
    {
        host.Invoke(() =>
        {
            var (document, _, target) = ActionAppointmentTests.Sample();
            var task = ActionAppointment.Prepare(new(target, "", DateTime.Now.AddHours(1), true), document, DateTime.Now);
            var editor = new ReminderEditorWindow(task, actions: document);
            Drive(editor, () =>
            {
                Assert.Equal(task.LibraryAction!.Snapshot!.Id, Field<ComboBox>(editor, "LibraryActionPicker").SelectedValue);
                Field<TextBox>(editor, "SnapshotUrlBox").Text = "https://example.com/edited";
                Invoke(editor, "Ok_Click", editor, new RoutedEventArgs());
            });
            var reference = editor.Result!.LibraryAction!; Assert.Equal("", reference.ActionId);
            Assert.Equal("https://example.com/edited", ((UrlOperation)reference.Snapshot!.Content).Url);
            Assert.Equal("https://example.com/original", ((UrlOperation)target.Content).Url);
            Assert.Equal("https://example.com/original", ((UrlOperation)task.LibraryAction!.Snapshot!.Content).Url);
        });
    }

    [Fact]
    public void Nested_snapshot_editing_saves_local_content_and_does_not_offer_shared_catalog_mutation()
    {
        host.Invoke(() =>
        {
            var (document, _, target) = ActionAppointmentTests.Sample(); target.Content = new ActionProgram();
            var task = ActionAppointment.Prepare(new(target, "", DateTime.Now.AddHours(1), true), document, DateTime.Now);
            var editor = new ReminderEditorWindow(task, actions: document);
            Drive(editor, () =>
            {
                Exception? failure = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    var nested = System.Windows.Application.Current.Windows.OfType<ActionProgramWindow>().Single();
                    try
                    {
                        Assert.Equal(Visibility.Collapsed, Field<Button>(nested, "ManagePublicButton").Visibility);
                        var delay = ActionModules.Create("sys:delay"); delay.Inputs["delayMs"].Value = "0"; nested.Program.Steps.Add(delay);
                        Invoke(nested, "SaveProgram", nested, new RoutedEventArgs());
                    }
                    catch (Exception ex) { failure = ex; nested.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Invoke(editor, "EditSnapshot", editor, new RoutedEventArgs()); Assert.Null(failure);
                Invoke(editor, "Ok_Click", editor, new RoutedEventArgs());
            });
            Assert.Single(((ActionProgram)editor.Result!.LibraryAction!.Snapshot!.Content).Steps);
            Assert.Empty(((ActionProgram)task.LibraryAction!.Snapshot!.Content).Steps); Assert.Empty(((ActionProgram)target.Content).Steps);
        });
    }

    [Fact]
    public void Duplicate_tasks_get_independent_private_snapshot_identities()
    {
        var (document, _, target) = ActionAppointmentTests.Sample();
        var task = ActionAppointment.Prepare(new(target, "", DateTime.Now.AddHours(1), true), document, DateTime.Now);
        var config = new RootConfig { Reminders = [task] }; var vm = new ReminderListVm(config, () => { }) { SelectedIndex = 0 };
        vm.DuplicateSelected(); var copy = config.Reminders[1];
        Assert.NotEqual(task.Id, copy.Id); Assert.NotEqual(task.LibraryAction!.Snapshot!.Id, copy.LibraryAction!.Snapshot!.Id);
        _ = new ActionReferenceIndex(document, config.Reminders);
    }

    [Fact]
    public void Schedule_parameter_selectors_and_mode_changes_roundtrip_through_the_editor()
    {
        host.Invoke(() =>
        {
            var (document, caller, target) = ActionAppointmentTests.Sample();
            var editor = new ActionProgramWindow((ActionProgram)caller.Content, new(document, caller.Id));
            Drive(editor, () =>
            {
                var panel = Field<StackPanel>(editor, "ParameterPanel");
                Assert.Contains(panel.Children.OfType<ComboBox>(), box => Equals(box.Tag, "select:actionId") && Equals(box.SelectedValue, target.Id));
                Assert.DoesNotContain(panel.Children.OfType<TextBox>(), box => Equals(box.Tag, "at"));
                panel.Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "select:mode")).SelectedValue = "at";
                panel = Field<StackPanel>(editor, "ParameterPanel");
                Assert.DoesNotContain(panel.Children.OfType<TextBox>(), box => Equals(box.Tag, "afterMinutes"));
                var at = panel.Children.OfType<TextBox>().Single(box => Equals(box.Tag, "at"));
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, at.FlowDirection);
                at.Text = "2026-11-30 10:00:01";
                Invoke(editor, "SaveProgram", editor, new RoutedEventArgs());
            });
            Assert.Equal("at", editor.Program.Steps[0].Inputs["mode"].Value); Assert.Equal("2026-11-30 10:00:01", editor.Program.Steps[0].Inputs["at"].Value);
        });
    }
}
