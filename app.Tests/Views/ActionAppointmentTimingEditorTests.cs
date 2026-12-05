using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Services;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionAppointmentTimingEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string name) => window.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static void Select(Window window, string field, string value)
    { var combo = Field<ComboBox>(window, field); combo.SelectedItem = combo.Items.OfType<ComboBoxItem>().Single(item => Equals(item.Tag, value)); }
    private static Window Owner() => new() { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Width = 100, Height = 100 };
    private static void Drive(Window window, Action script)
    {
        Exception? error = null; window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
        window.Dispatcher.BeginInvoke(() => { try { script(); } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        var result = window.ShowDialog(); Assert.Null(error); Assert.True(result);
    }

    [Fact]
    public void Timing_opens_with_the_time_field_as_the_keyboard_target() => host.Invoke(() =>
    {
        var window = ActionAppointmentTimingEditor.Create(ActionAppointmentTiming.NewSeed(DateTime.Now), allowRelative: true);
        try { Assert.Same(window.TimeBox, System.Windows.Input.FocusManager.GetFocusedElement(window)); }
        finally { window.Close(); }
    });

    [Fact]
    public void Preset_rule_editing_uses_an_isolated_timing_draft_and_roundtrips_through_the_parent_library()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-rule-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var (catalog, action, _) = ActionAppointmentTests.Sample(); var source = (ActionProgram)action.Content;
                source.Steps[0].Inputs["mode"].Value = "rule"; source.Steps[0].Timing = ActionAppointmentTiming.NewSeed(DateTime.Now);
                var editor = new ActionProgramWindow(source);
                Drive(editor, () =>
                {
                    Exception? failure = null;
                    editor.Dispatcher.BeginInvoke(() =>
                    {
                        var timing = System.Windows.Application.Current.Windows.OfType<ReminderEditorWindow>().Single();
                        try
                        {
                            Assert.Equal(Visibility.Collapsed, Field<StackPanel>(timing, "PanelTimingRow").Visibility);
                            Assert.Equal(Visibility.Collapsed, Field<FrameworkElement>(timing, "ActionRow").Visibility);
                            Select(timing, "RecurCombo", "monthly"); Field<TextBox>(timing, "MonthlyBox").Text = "31";
                            Field<TextBox>(timing, "TimeBox").Text = "10:30"; Field<TextBox>(timing, "LoopMinBox").Text = "20";
                            Invoke(timing, "Ok_Click");
                        }
                        catch (Exception ex) { failure = ex; timing.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Field<StackPanel>(editor, "ParameterPanel").Children.OfType<Button>().Single(button => Equals(button.Tag, "edit:timing")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Null(failure); Assert.Equal("once", source.Steps[0].Timing!.RecurType);
                    Invoke(editor, "SaveProgram");
                });
                action.Content = editor.Program; var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(catalog);
                var saved = ((ActionProgram)new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document.Resolve(action.Id).Content).Steps[0];
                Assert.Equal("rule", saved.Inputs["mode"].Value); Assert.Equal("monthly", saved.Timing!.RecurType);
                Assert.Equal(31, saved.Timing.MonthlyDay); Assert.Equal(20, saved.Timing.IntervalMinutes); Assert.Equal("10:30", saved.Timing.Time);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Timing_only_editing_hides_execution_and_notification_fields_and_returns_only_confirmed_timing(bool relative)
    {
        host.Invoke(() =>
        {
            var seed = ActionAppointmentTiming.NewSeed(DateTime.Now); var editor = ActionAppointmentTimingEditor.Create(seed, relative);
            Drive(editor, () =>
            {
                foreach (var field in new[] { "ActionRow", "MessageRow", "SoundRow", "OnYesRow", "AutoRow", "NagRow" })
                    Assert.Equal(Visibility.Collapsed, Field<FrameworkElement>(editor, field).Visibility);
                Select(editor, "TrigCombo", "startup");
                Assert.Equal(Visibility.Collapsed, Field<FrameworkElement>(editor, "LoginSilentHint").Visibility);
                Select(editor, "TrigCombo", "time");
                Assert.Equal(relative ? Visibility.Visible : Visibility.Collapsed, Field<StackPanel>(editor, "PanelTimingRow").Visibility);
                if (relative) { Field<RadioButton>(editor, "AfterRadio").IsChecked = true; Field<TextBox>(editor, "AfterMinutesBox").Text = "2"; }
                else { Select(editor, "TrigCombo", "busy"); Field<TextBox>(editor, "BusyBox").Text = "42"; }
                Invoke(editor, "Ok_Click");
            });
            var timing = ActionAppointmentTiming.FromReminder(editor.Result!); timing.Validate(DateTime.Now);
            if (relative) { Assert.Equal("once", timing.RecurType); Assert.InRange(timing.ScheduledAt!.Value, DateTime.Now.AddMinutes(1), DateTime.Now.AddMinutes(3)); }
            else { Assert.Equal("busy", timing.Trigger); Assert.Equal(42, timing.BusyMinutes); Assert.Null(timing.ScheduledAt); }
            Assert.Equal("once", seed.RecurType); Assert.Equal("time", seed.Trigger); Assert.Null(editor.Result!.LibraryAction);
        });
    }

    [Fact]
    public void Cancellation_closes_the_real_picker_and_its_owned_validation_dialog_without_orphans()
    {
        host.Invoke(() =>
        {
            Assert.Null(ActionAppointmentTimingEditor.Edit(null, ActionAppointmentTiming.NewSeed(DateTime.Now), () => true));
            var owner = Owner(); owner.Show(); bool cancelled = false, timedOut = false; Exception? failure = null;
            var guard = new DispatcherTimer(DispatcherPriority.Normal, owner.Dispatcher) { Interval = TimeSpan.FromSeconds(4) };
            guard.Tick += (_, _) =>
            {
                guard.Stop(); timedOut = true;
                foreach (var dialog in System.Windows.Application.Current.Windows.OfType<BrandDialog>().ToArray()) dialog.Close();
                foreach (var editor in System.Windows.Application.Current.Windows.OfType<ReminderEditorWindow>().ToArray()) editor.Close();
            };
            try
            {
                owner.Dispatcher.BeginInvoke(() =>
                {
                    var editor = System.Windows.Application.Current.Windows.OfType<ReminderEditorWindow>().Single();
                    try
                    {
                        Field<TextBox>(editor, "TimeBox").Text = "bad";
                        owner.Dispatcher.BeginInvoke(() =>
                        {
                            var warning = System.Windows.Application.Current.Windows.OfType<BrandDialog>().Single();
                            Assert.Same(editor, warning.Owner); cancelled = true;
                        }, DispatcherPriority.ApplicationIdle);
                        Invoke(editor, "Ok_Click");
                    }
                    catch (Exception ex) { failure = ex; cancelled = true; }
                }, DispatcherPriority.ApplicationIdle);
                guard.Start(); Assert.Null(ActionAppointmentTimingEditor.Edit(owner, ActionAppointmentTiming.NewSeed(DateTime.Now), () => cancelled, true));
                Assert.False(timedOut); Assert.Null(failure);
                Assert.DoesNotContain(System.Windows.Application.Current.Windows.OfType<BrandDialog>(), window => window.IsVisible);
                Assert.DoesNotContain(System.Windows.Application.Current.Windows.OfType<ReminderEditorWindow>(), window => window.IsVisible);
            }
            finally { guard.Stop(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_actual_host_commits_rule_fields_then_reloads_and_runs_with_a_new_due_frame(bool ask)
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-rule-host-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var (catalog, action, _) = ActionAppointmentTests.Sample(); var step = ((ActionProgram)action.Content).Steps[0];
            step.Inputs["mode"].Value = ask ? "ask" : "rule";
            var chosen = new ActionAppointmentTiming { RecurType = "monthly", MonthlyDay = 31, IntervalMinutes = 20, Time = "10:30", GraceMinutes = 9 };
            if (!ask) step.Timing = chosen;
            var config = new RootConfig(); var path = Path.Combine(directory, "settings.json"); var diagnostics = new AppDiagnostics(() => directory);
            var runner = new RunOrchestrator(() => config, () => directory, diagnostics) { ActionCatalog = () => catalog };
            var scheduler = new ReminderScheduler(() => config, () => directory, () => Assert.Fail("no second save"), diagnostics, runner);
            int writes = 0, picks = 0; runner.ScheduleLibraryAction = scheduler.CreateLibraryAppointment;
            runner.PickAppointmentTiming = (_, _) => { picks++; return chosen; };
            scheduler.WriteAppointmentConfig = candidate => { Assert.Empty(config.Reminders); ConfigStore.Write(candidate, path); writes++; };
            scheduler.RebuildReminderRows = () => Assert.Single(config.Reminders);
            var created = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => Assert.Fail("not due") }, document: catalog);
            Assert.True(created.Completed); Assert.Equal(1, writes); Assert.Equal(ask ? 1 : 0, picks);
            var task = ConfigStore.Read(path).Reminders.Single(); Assert.Equal("monthly", task.RecurType); Assert.Equal(31, task.MonthlyDay);
            Assert.Equal(20, task.IntervalMinutes); Assert.Equal(9, task.GraceMinutes); Assert.Null(task.ScheduledAt);
            var opened = new List<string>(); runner.CreateLibraryHost = (invocation, _) => new() { OpenUrl = opened.Add, Invocation = invocation };
            Assert.True((await scheduler.RunReminderActionAsync(new(task, catalog), 0, false)).Completed);
            Assert.Equal("https://example.com/original", Assert.Single(opened)); Assert.False(runner.IsRunning);
        }
        finally { StopSignal.Clear(); Directory.Delete(directory, true); }
    }

    [Fact]
    public void Cancelling_one_instance_waits_for_another_instances_modal_without_closing_it()
    {
        host.Invoke(() =>
        {
            var owner = Owner(); owner.Show(); bool cancelFirst = false, firstStayedOpen = false; Exception? failure = null;
            owner.Dispatcher.BeginInvoke(() =>
            {
                var first = System.Windows.Application.Current.Windows.OfType<ReminderEditorWindow>().Single();
                owner.Dispatcher.BeginInvoke(() =>
                {
                    var second = System.Windows.Application.Current.Windows.OfType<ReminderEditorWindow>().Single(window => window != first);
                    cancelFirst = true;
                    var timer = new DispatcherTimer(DispatcherPriority.Normal, owner.Dispatcher) { Interval = TimeSpan.FromMilliseconds(350) };
                    timer.Tick += (_, _) =>
                    {
                        timer.Stop();
                        try { firstStayedOpen = first.IsVisible; Assert.True(second.IsVisible); }
                        catch (Exception ex) { failure = ex; }
                        finally { second.DialogResult = false; }
                    };
                    timer.Start();
                }, DispatcherPriority.ApplicationIdle);
                try { Assert.Null(ActionAppointmentTimingEditor.Edit(owner, ActionAppointmentTiming.NewSeed(DateTime.Now), () => false, true)); }
                catch (Exception ex) { failure = ex; }
            }, DispatcherPriority.ApplicationIdle);
            try
            {
                Assert.Null(ActionAppointmentTimingEditor.Edit(owner, ActionAppointmentTiming.NewSeed(DateTime.Now), () => cancelFirst, true));
                Assert.True(firstStayedOpen); Assert.Null(failure);
                Assert.DoesNotContain(System.Windows.Application.Current.Windows.OfType<ReminderEditorWindow>(), window => window.IsVisible);
            }
            finally { owner.Close(); }
        });
    }
}
