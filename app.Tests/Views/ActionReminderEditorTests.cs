using System.IO;
using System.Reflection;
using System.Windows;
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
public class ActionReminderEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static object? Invoke(object target, string name, params object[] args)
        => target.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(target, args);
    private static void Drive(Window window, Action script, bool expected = true)
    {
        Exception? failure = null;
        window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
        window.Dispatcher.BeginInvoke(() => { try { script(); } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        var result = window.ShowDialog(); Assert.Null(failure); Assert.Equal(expected, result);
    }

    [Fact]
    public void One_time_reminder_returns_to_invalid_time_and_can_save_without_a_hidden_expiry()
        => host.Invoke(() =>
        {
            var reminder = ReminderEditorWindow.NewReminderSeed();
            reminder.Message = "Take a break";
            reminder.UntilDate = "2000-01-01";
            reminder.AnchorDate = "old invalid date";
            reminder.IntervalUntil = "old invalid time";
            var editor = new ReminderEditorWindow(reminder);
            Window? warningOwner = null;
            BrandDialog.Rehearse = dialog =>
            {
                warningOwner = dialog.Owner;
                Field<Button>(dialog, "OkBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            try
            {
                Drive(editor, () =>
                {
                    var time = Field<TextBox>(editor, "TimeBox");
                    time.Text = "25:00";
                    Invoke(editor, "Ok_Click", editor, new RoutedEventArgs());
                    Assert.Same(editor, warningOwner);
                    Assert.Equal(time.Text, time.SelectedText);
                    Assert.Null(editor.Result);
                    time.Text = reminder.Time;
                    Invoke(editor, "Ok_Click", editor, new RoutedEventArgs());
                });
                Assert.Equal("", editor.Result!.UntilDate);
                Assert.Equal(0, editor.Result.IntervalMinutes);
            }
            finally { BrandDialog.Rehearse = null; }
        });

    [Fact]
    public void Switching_between_silent_and_popup_delivery_restores_fields_and_can_clear_the_action()
    {
        host.Invoke(() => {
            var (document, reminder) = ActionReminderTests.Sample(true);
            reminder.Message = "My reminder"; reminder.Sound = reminder.Speak = true;
            reminder.RepeatMinutes = 12; reminder.PopupTimeoutSeconds = 14;
            var editor = new ReminderEditorWindow(reminder, actions: document);
            void Pick(string name, string value) {
                var box = Field<ComboBox>(editor, name);
                box.SelectedItem = box.Items.OfType<System.Windows.Controls.ComboBoxItem>().Single(item => item.Tag as string == value);
            }
            Drive(editor, () => {
                Assert.Null(editor.FindName("ActSilent")); Assert.Null(editor.FindName("SilentCombo"));
                Field<RadioButton>(editor, "ActLibrary").IsChecked = true;
                foreach (var name in new[] { "SoundRow", "OnYesRow", "AutoRow", "NagRow" })
                    Assert.Equal(Visibility.Collapsed, Field<FrameworkElement>(editor, name).Visibility);
                Pick("TrigCombo", "startup");
                Assert.Equal(Visibility.Visible, Field<FrameworkElement>(editor, "LoginSilentHint").Visibility);
                Field<RadioButton>(editor, "ActPopup").IsChecked = true;
                Assert.Equal(Visibility.Collapsed, Field<FrameworkElement>(editor, "LoginSilentHint").Visibility);
                Pick("OnYesTypeCombo", "none");
                foreach (var name in new[] { "SoundRow", "OnYesRow", "AutoRow", "NagRow" })
                    Assert.Equal(Visibility.Visible, Field<FrameworkElement>(editor, name).Visibility);
                Assert.Equal("My reminder", Field<TextBox>(editor, "MsgBox").Text);
                Invoke(editor, "Ok_Click", editor, new RoutedEventArgs());
            });
            var saved = editor.Result!; Assert.Null(saved.LibraryAction);
            Assert.True(saved.Sound); Assert.True(saved.Speak); Assert.Equal(12, saved.RepeatMinutes); Assert.Equal(14, saved.PopupTimeoutSeconds);
            Assert.Equal("startup", saved.Trigger); Assert.Equal("My reminder", saved.Message);
            Assert.NotNull(reminder.LibraryAction); Assert.Equal("My reminder", reminder.Message);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Editor_saves_independent_silent_and_confirmed_references_without_touching_the_original(bool confirm)
    {
        host.Invoke(() =>
        {
            var (document, reminder) = ActionReminderTests.Sample(confirm); reminder.Enabled = false;
            var editor = new ReminderEditorWindow(reminder, actions: document);
            Drive(editor, () =>
            {
                Assert.Equal(confirm, Field<RadioButton>(editor, "ActPopup").IsChecked);
                Assert.Equal(!confirm, Field<RadioButton>(editor, "ActLibrary").IsChecked);
                Field<TextBox>(editor, "LibraryParameterBox").Text = "  new $= {raw}  ";
                Invoke(editor, "Ok_Click", editor, new RoutedEventArgs());
            });
            var result = editor.Result!; Assert.False(result.Enabled);
            Assert.Equal(document.Actions[0].Id, result.LibraryAction!.ActionId); Assert.Equal(confirm, result.LibraryAction.RequireConfirmation);
            Assert.Equal("  new $= {raw}  ", result.LibraryAction.InputParameter); Assert.Equal("  $= {raw}  ", reminder.LibraryAction!.InputParameter);
        });
    }

    [Fact]
    public void Switching_a_popup_to_a_library_reference_keeps_the_original_independent()
    {
        host.Invoke(() =>
        {
            var (document, reminder) = ActionReminderTests.Sample(); reminder.LibraryAction = null;
            var editor = new ReminderEditorWindow(reminder, actions: document);
            Drive(editor, () =>
            {
                Field<RadioButton>(editor, "ActLibrary").IsChecked = true;
                Invoke(editor, "Ok_Click", editor, new RoutedEventArgs());
            });
            Assert.NotNull(editor.Result!.LibraryAction);
            Assert.Null(reminder.LibraryAction);
        });
    }

    [Fact]
    public void A_missing_action_stays_visible_and_cannot_silently_change_to_another_definition()
    {
        host.Invoke(() =>
        {
            var (document, reminder) = ActionReminderTests.Sample(); reminder.LibraryAction!.ActionId = "deleted-action";
            var editor = new ReminderEditorWindow(reminder, actions: document); int warnings = 0;
            BrandDialog.Rehearse = dialog => { warnings++; Field<Button>(dialog, "OkBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            try
            {
                Drive(editor, () =>
                {
                    Assert.Equal("deleted-action", Field<ComboBox>(editor, "LibraryActionPicker").SelectedValue);
                    Invoke(editor, "Ok_Click", editor, new RoutedEventArgs()); Assert.Null(editor.Result); Assert.Equal(1, warnings);
                    editor.DialogResult = false;
                }, expected: false);
            }
            finally { BrandDialog.Rehearse = null; }
        });
    }

    [Fact]
    public void Disabled_external_reminder_references_block_deletion_in_the_main_action_list()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-reminder-delete-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var (document, reminder) = ActionReminderTests.Sample(); reminder.Enabled = false;
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(document);
                var config = new RootConfig { Reminders = [reminder] };
                config.Settings.Language = Clockwork.I18n.Languages.Normalize(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var main = new MainWindow(config, () => Assert.Fail("must not save reminder settings"),
                    startupCatalog: () => library.ObserverSnapshot, saveStartup: library.Save) { AllowClose = true };
                Drive(main, () =>
                {
                    Exception? failure = null;
                    var filters = Field<ComboBox>(main, "ActionEntries");
                    filters.SelectedItem = filters.Items.OfType<Clockwork.ViewModels.ActionEntryFilter>()
                        .Single(filter => filter.View == Clockwork.ViewModels.ActionListView.All);
                    Field<System.Windows.Controls.DataGrid>(main, "GridGroup").SelectedIndex = 0;
                    main.Dispatcher.BeginInvoke(() =>
                    {
                        var references = System.Windows.Application.Current.Windows.OfType<ActionReferencesWindow>().Single();
                        try { Assert.Contains(reminder.Id, string.Join("\n", references.ReferenceList.Items.Cast<object>())); }
                        catch (Exception ex) { failure = ex; }
                        finally { references.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(main, "GDel_Click", main, new RoutedEventArgs()); Assert.Null(failure);
                    Assert.Single(library.Document.Actions); main.DialogResult = false;
                }, expected: false);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    private static (ReminderScheduler Scheduler, RunOrchestrator Runner) Scheduler(RootConfig config, ActionLibraryDocument document, string directory, AppDiagnostics? diagnostics = null)
    {
        diagnostics ??= new AppDiagnostics(() => directory);
        var runner = new RunOrchestrator(() => config, () => directory, diagnostics) { ActionCatalog = () => document };
        return (new(() => config, () => directory, () => { }, diagnostics, runner), runner);
    }

    [Fact]
    public void Public_reference_queries_use_the_current_external_reminder_list()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-reminder-public-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var (document, reminder) = ActionReminderTests.Sample(); var sub = new ActionSubprogram { Name = "Shared" };
                document.PublicSubprograms.Add(sub);
                document.Actions[0].Content = new ActionProgram { Steps = [new() { Module = "sys:subprogram", SubprogramId = sub.Id, SubprogramScope = ActionSubprogramScope.Public }] };
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(document);
                var reminders = new List<Reminder>(); var manager = new PublicSubprogramsWindow(library.ObserverSnapshot, () => reminders);
                Drive(manager, () =>
                {
                    reminders.Add(reminder); Exception? failure = null;
                    manager.Dispatcher.BeginInvoke(() =>
                    {
                        var references = System.Windows.Application.Current.Windows.OfType<ActionReferencesWindow>().Single();
                        try { Assert.Contains(reminder.Id, string.Join("\n", references.ReferenceList.Items.Cast<object>())); }
                        catch (Exception ex) { failure = ex; }
                        finally { references.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(manager, "FindPublicReferences", manager, new RoutedEventArgs());
                    Assert.Null(failure); manager.DialogResult = false;
                }, expected: false);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Silent_dispatch_carries_context_and_reports_final_execution_instead_of_delivery_admission(bool preview)
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-reminder-dispatch-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var (document, reminder) = ActionReminderTests.Sample();
            var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {quicker_in_param}";
            document.Actions[0].Content = new ActionProgram { Steps = [stop] };
            var (scheduler, runner) = Scheduler(new() { Reminders = [reminder] }, document, directory);
            int captures = 0; scheduler.CaptureActionTarget = () => { captures++; return 42; };
            ActionInvocation? invocation = null; nint target = -1;
            runner.CreateLibraryHost = (source, window) => { invocation = source; target = window; return new() { Invocation = source, OpenUrl = _ => { } }; };
            ActionFlowResult? outcome = null;
            await host.Dispatcher.InvokeAsync(async () => outcome = await scheduler.RunReminderActionAsync(new(reminder, document), preview ? 42 : 0, preview)).Task.Unwrap();
            Assert.True(outcome!.Completed); Assert.Equal("  $= {raw}  ", outcome.ReturnValue);
            Assert.Equal(ActionEntrySource.Schedule, invocation!.Source); Assert.Equal(reminder.Id, invocation.SourceId); Assert.Equal(preview, invocation.Interactive);
            Assert.Equal(preview ? 42 : 0, target); Assert.Equal(0, captures); Assert.False(runner.IsRunning);
        }
        finally { StopSignal.Clear(); Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("no")]
    [InlineData("snooze")]
    [InlineData("autosnooze")]
    public async Task The_actual_confirmation_freezes_the_body_and_only_yes_dispatches(string answer)
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-reminder-confirm-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var (document, reminder) = ActionReminderTests.Sample(true); reminder.PopupTimeoutSeconds = answer == "autosnooze" ? 1 : 30;
            var (scheduler, runner) = Scheduler(new() { Reminders = [reminder] }, document, directory);
            var opened = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            int captures = 0; scheduler.CaptureActionTarget = () => { captures++; return 42; };
            runner.CreateLibraryHost = (source, target) =>
            {
                Assert.Equal(ActionEntrySource.ReminderConfirmation, source.Source); Assert.True(source.Interactive); Assert.Equal(42, target);
                return new() { Invocation = source, OpenUrl = url => opened.TrySetResult(url) };
            };
            scheduler.ShowReminderPopup = (message, confirm, timeout, autoSnooze) =>
            {
                // The real dialog still runs its timeout and handlers, with desktop input disabled.
                var popup = new ReminderPopupWindow(message, confirm, timeout, autoSnooze)
                {
                    Topmost = false, ShowActivated = false, IsEnabled = false,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000,
                };
                Exception? failure = null;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(700) };
                popup.Loaded += (_, _) =>
                {
                    ((UrlOperation)document.Actions[0].Content).Url = "https://example.com/changed";
                    reminder.LibraryAction!.InputParameter = "changed";
                    if (answer != "autosnooze") timer.Start();
                };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    try
                    {
                        string button = answer == "yes" ? "YesBtn" : answer == "no" ? "NoBtn" : "SnoozeBtn";
                        Field<Button>(popup, button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    catch (Exception ex) { failure = ex; popup.Close(); }
                };
                try { popup.ShowDialog(); Assert.Null(failure); return (popup.Action, popup.SnoozeMinutes); }
                finally { timer.Stop(); popup.Close(); }
            };
            (string Action, int? Snooze) response = default;
            host.Invoke(() => response = ((string, int?))Invoke(scheduler, "FireReminder", reminder, true)!);
            Assert.Equal(answer, response.Action); Assert.Equal(1, captures);
            if (answer == "yes") Assert.Equal("https://example.com/original", await opened.Task.WaitAsync(TimeSpan.FromSeconds(10)));
            else { Assert.False(opened.Task.IsCompleted); Assert.False(runner.IsRunning); }
            if (answer is "snooze" or "autosnooze") Assert.Equal(10, response.Snooze);
            var until = DateTime.UtcNow.AddSeconds(10); while (runner.IsRunning && DateTime.UtcNow < until) await Task.Delay(5);
            Assert.False(runner.IsRunning); Assert.Empty(Directory.EnumerateFiles(directory));
        }
        finally { StopSignal.Clear(); Directory.Delete(directory, true); }
    }

    private sealed class SystemSource : IActionSystemOperations
    {
        public int Executions;
        public long RecycleItems() => throw new InvalidOperationException("shutdown does not inspect recycling");
        public void Execute(string operation) { Assert.Equal("shutdown", operation); Executions++; }
        public void Dispose() { }
    }

    [Theory]
    [InlineData(true, false, true, false, false, 1, 0)]
    [InlineData(true, false, true, true, true, 1, 1)]
    [InlineData(false, false, true, false, true, 0, 1)]
    [InlineData(false, false, false, true, false, 0, 0)]
    [InlineData(false, true, false, false, false, 1, 0)]
    public async Task Scheduled_system_operations_keep_preview_confirmation_and_unattended_permission(
        bool preview, bool confirmed, bool allowUnattended, bool accepts, bool completes, int prompts, int executions)
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-reminder-system-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var (document, reminder) = ActionReminderTests.Sample(confirmed);
            var step = ActionModules.Create(ActionSystem.Key); step.Inputs["operation"].Value = "shutdown";
            step.Inputs["allowUnattended"].Value = allowUnattended ? "true" : "false";
            document.Actions[0].Content = new ActionProgram { Steps = [step] };
            var (scheduler, runner) = Scheduler(new(), document, directory); var source = new SystemSource(); int confirmations = 0;
            runner.CreateLibraryHost = (invocation, _) => new() {
                Invocation = invocation, OpenUrl = _ => Assert.Fail("system action must not open a URL"), CreateSystemOperations = _ => source,
                ConfirmSystemOperation = (operation, _) => { Assert.Equal("shutdown", operation); confirmations++; return accepts; }
            };
            ActionFlowResult? result = null;
            await host.Dispatcher.InvokeAsync(async () => result = await scheduler.RunReminderActionAsync(new(reminder, document), 0, preview)).Task.Unwrap();
            Assert.Equal(completes, result!.Completed); Assert.Equal(prompts, confirmations); Assert.Equal(executions, source.Executions);
            Assert.False(runner.IsRunning); Assert.Empty(Directory.EnumerateFiles(directory));
        }
        finally { StopSignal.Clear(); Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Stop_during_post_confirmation_preparation_cancels_without_running_the_action()
    {
        var (document, reminder) = ActionReminderTests.Sample(true);
        var (scheduler, runner) = Scheduler(new(), document, Path.GetTempPath());
        runner.CreateLibraryHost = (source, _) => new() { Invocation = source, OpenUrl = _ => Assert.Fail("stopped before execution") };
        Task<ActionFlowResult>? task = null;
        host.Invoke(() => { task = scheduler.RunReminderActionAsync(new(reminder, document), 0, false); Assert.True(runner.IsRunning); runner.StopRunningActions(); });
        try { Assert.True((await task!.WaitAsync(TimeSpan.FromSeconds(10))).Cancelled); Assert.False(runner.IsRunning); }
        finally { StopSignal.Clear(); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Due_delivery_advances_once_and_records_the_actual_backend_outcome_without_retrying(bool fail)
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-reminder-outcome-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var diagnostics = new AppDiagnostics(() => directory);
        try
        {
            var (document, reminder) = ActionReminderTests.Sample(); var now = DateTime.Now;
            reminder.RecurType = "once"; reminder.OnceDate = ReminderEngine.DateKey(now); reminder.ScheduledAt = now;
            var state = new ReminderState { LastFiredDate = ReminderEngine.DateKey(now) };
            var config = new RootConfig { Reminders = [reminder] }; var (scheduler, runner) = Scheduler(config, document, directory, diagnostics);
            int attempts = 0;
            scheduler.CaptureActionTarget = () => throw new Exception("unattended schedules must not capture an arbitrary foreground target");
            runner.CreateLibraryHost = (source, target) =>
            {
                Assert.False(source.Interactive); Assert.Equal(0, target);
                return new() { Invocation = source, OpenUrl = _ => { Interlocked.Increment(ref attempts); if (fail) throw new IOException("test backend failed"); } };
            };
            host.Invoke(() => Invoke(scheduler, "FireAndAdvance", reminder, state));
            Assert.False(reminder.Enabled); Assert.Equal("none", ReminderEngine.Decide(reminder, now.AddSeconds(30), now, state).Action);
            var path = Path.Combine(directory, "clockwork.error.log"); var until = DateTime.UtcNow.AddSeconds(10);
            string log = "";
            while (DateTime.UtcNow < until) {
                diagnostics.FlushErrorLog();
                if (File.Exists(path)) {
                    // A new batch may start after the flush. Reading must not exclude the writer.
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                    using var reader = new StreamReader(stream); log = reader.ReadToEnd();
                }
                if (log.Contains("completed=" + (!fail).ToString()) && (!fail || log.Contains("test backend failed"))) break;
                await Task.Delay(10);
            }
            Assert.Contains("completed=" + (!fail).ToString(), log); Assert.Equal(1, attempts);
            if (fail) Assert.Contains("test backend failed", log);
            Assert.DoesNotContain("$= {raw}", log);
            Assert.False(runner.IsRunning);
            host.Invoke(() => { foreach (var toast in System.Windows.Application.Current.Windows.OfType<NotificationToast>().ToArray()) toast.Close(); });
        }
        finally {
            StopSignal.Clear(); diagnostics.FlushErrorLog();
            string full = Path.GetFullPath(directory), root = Path.GetFullPath(Path.GetTempPath());
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-reminder-outcome-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            Directory.Delete(full, true);
        }
    }
}
