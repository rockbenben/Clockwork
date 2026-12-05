using System.Reflection;
using System.Windows;
using System.Windows.Input;
using Control = System.Windows.Controls.Control;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionReminderCreationTests(WpfHost host)
{
    private static void Invoke(Window window, string name) => window.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static void Create(ReminderEditorWindow window, string kind)
    {
        var menu = (System.Windows.Controls.ContextMenu)typeof(ReminderEditorWindow).GetMethod("BuildTaskActionMenu", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [])!;
        var item = Assert.Single(menu.Items.OfType<System.Windows.Controls.MenuItem>(), entry => entry.Tag as string == kind);
        item.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
    }
    private static void Drive(Window window, Action<Action<Action>> script, bool expected)
        => Assert.Equal(expected, WpfHost.DriveModal(window, script, TimeSpan.FromSeconds(15)));
    private static Reminder Seed() => new() { Trigger = "time", RecurType = "daily", Time = "09:00", Message = "Task" };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Switching_task_type_preserves_each_text_draft(bool savePopup) => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(null, actions: MorningActions());
        TextBox VisibleText() => Assert.Single(editor.MessageRow.Children.OfType<TextBox>(), box => box.IsVisible);
        Drive(editor, _ =>
        {
            VisibleText().Text = "Please check the calendar";
            editor.ActLibrary.IsChecked = true;
            editor.LibraryActionPicker.SelectedValue = "calendar";
            Assert.Equal("Calendar", VisibleText().Text);
            VisibleText().Text = "Morning routine";
            editor.ActPopup.IsChecked = true;
            Assert.Equal("Please check the calendar", VisibleText().Text);
            editor.ActLibrary.IsChecked = true;
            Assert.Equal("Morning routine", VisibleText().Text);
            if (savePopup) editor.ActPopup.IsChecked = true;
            Click(editor.SaveButton);
        }, true);
        Assert.Equal(savePopup ? "Please check the calendar" : "Morning routine", editor.Result!.Message);
        Assert.Equal(savePopup, editor.Result.LibraryAction == null);
        Assert.False(editor.Result.UseAutomaticName);
    });

    [Fact]
    public void A_failed_relative_save_preserves_the_fixed_schedule() => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(Seed(), actions: new());
        int warnings = 0;
        Assert.True(WpfHost.DriveModal(editor, _ =>
        {
            editor.TimeBox.Text = "07:45";
            editor.LoopMinBox.Text = "30";
            editor.AfterRadio.IsChecked = true;
            editor.AfterMinutesBox.Text = "10";
            editor.ActLibrary.IsChecked = true;
            Click(editor.SaveButton);
            Assert.Null(editor.Result);
            Assert.Equal("07:45", editor.TimeBox.Text);
            Assert.Equal(Visibility.Collapsed, editor.LoopRow.Visibility);
            editor.AtRadio.IsChecked = true;
            editor.ActPopup.IsChecked = true;
            Click(editor.SaveButton);
        }, TimeSpan.FromSeconds(12), dialog => { warnings++; dialog.Close(); }));
        Assert.Equal(1, warnings);
        Assert.Equal("daily", editor.Result!.RecurType);
        Assert.Equal("07:45", editor.Result.Time);
        Assert.Equal(30, editor.Result.IntervalMinutes);
        Assert.Null(editor.Result.ScheduledAt);
    });

    [Fact]
    public void A_past_appointment_can_be_changed_to_an_event() => host.Invoke(() =>
    {
        var source = Seed();
        source.RecurType = "once";
        source.ScheduledAt = DateTime.Now.AddDays(-2);
        source.OnceDate = ReminderEngine.DateKey(source.ScheduledAt.Value);
        var editor = new ReminderEditorWindow(source, actions: new());
        Assert.True(WpfHost.DriveModal(editor, _ =>
        {
            editor.TrigCombo.SelectedItem = editor.TrigCombo.Items.OfType<ComboBoxItem>().Single(i => i.Tag as string == "unlock");
            Click(editor.SaveButton);
            if (editor.IsVisible) editor.Close();
        }, TimeSpan.FromSeconds(10), dialog => dialog.Close()));
        Assert.Equal("unlock", editor.Result!.Trigger);
        Assert.Null(editor.Result.ScheduledAt);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void First_task_validation_returns_to_the_action_or_target_that_needs_input(bool website) => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(null, actions: new());
        int warnings = 0;
        Assert.True(WpfHost.DriveModal(editor, _ =>
        {
            editor.ActLibrary.IsChecked = true;
            Click(editor.SaveButton);
            Assert.Same(editor.NewUrlButton, FocusManager.GetFocusedElement(editor));
            Click(website ? editor.NewUrlButton : editor.NewProgramButton);
            TextBox target = website ? editor.SnapshotUrlBox : editor.SnapshotLaunchEditor.TargetBox;
            editor.SaveButton.Focus();
            Click(editor.SaveButton);
            Assert.Same(target, FocusManager.GetFocusedElement(editor));
            target.Text = website ? "example.com" : "notepad.exe";
            Click(editor.SaveButton);
        }, TimeSpan.FromSeconds(12), dialog => { warnings++; dialog.Close(); }));
        Assert.Equal(2, warnings);
        Assert.NotNull(editor.Result!.LibraryAction!.Snapshot);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_action_delay_follows_the_original_choice_when_trying_a_replacement(bool returnToOriginal) => host.Invoke(() =>
    {
        var source = Seed();
        source.LibraryAction = new() { ActionId = "mail", AfterDelayMs = 300 };
        var editor = new ReminderEditorWindow(source, actions: MorningActions());
        Drive(editor, _ =>
        {
            Assert.Equal("300", editor.ActionAfterDelayBox.Text);
            editor.ActionAfterDelayBox.Text = "450";
            Create(editor, "url");
            editor.SnapshotUrlBox.Text = "example.org";
            Assert.Equal("0", editor.ActionAfterDelayBox.Text);
            editor.ActionAfterDelayBox.Text = "25";
            if (returnToOriginal) editor.LibraryActionPicker.SelectedValue = "mail";
            Click(editor.SaveButton);
        }, true);
        Assert.Equal(returnToOriginal ? 450 : 25, editor.Result!.LibraryAction!.AfterDelayMs);
        Assert.Equal(returnToOriginal ? "mail" : "", editor.Result.LibraryAction.ActionId);
        Assert.Equal(300, source.LibraryAction.AfterDelayMs);
    });

    private static void ToggleMatch(ActionCombineWindow picker, string name)
    {
        picker.SearchBox.Text = name;
        Assert.Single(picker.Library.Items);
        picker.Library.SelectedIndex = 0;
        var key = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(picker)!, 0, Key.Space)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        picker.Library.RaiseEvent(key);
        Assert.True(key.Handled);
    }

    private static ActionLibraryDocument MorningActions() => new() { Actions = [
        new() { Id = "mail", Name = "Mail", Content = new UrlOperation { Url = "https://example.com/mail" } },
        new() { Id = "calendar", Name = "Calendar", Content = new UrlOperation { Url = "https://example.com/calendar" } }] };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_new_task_can_select_one_or_order_several_saved_actions_from_the_main_window(bool multiple)
    {
        var catalog = MorningActions();
        var config = new RootConfig();
        host.Invoke(() =>
        {
            var main = new MainWindow(config, () => { }, startupCatalog: () => catalog,
                saveStartup: _ => Assert.Fail("Choosing task actions must not write the action library")) { AllowClose = true };
            Drive(main, queue =>
            {
                main.ShowReminderPage();
                queue(() =>
                {
                    var editor = Assert.Single(main.OwnedWindows.OfType<ReminderEditorWindow>());
                    editor.ActLibrary.IsChecked = true;
                    Assert.Null(editor.LibraryActionPicker.SelectedItem);
                    Assert.True(editor.PickTaskActionsButton.IsVisible);
                    if (!multiple) editor.TaskNameBox.Text = "Morning routine";
                    editor.AfterRadio.IsChecked = true;
                    editor.AfterMinutesBox.Text = "20";
                    queue(() =>
                    {
                        var picker = Assert.Single(editor.OwnedWindows.OfType<ActionCombineWindow>());
                        Assert.False(picker.OkBtn.IsEnabled);
                        ToggleMatch(picker, "Mail");
                        Assert.True(picker.OkBtn.IsEnabled);
                        if (multiple)
                        {
                            ToggleMatch(picker, "Calendar");
                            picker.MoveUp.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        }
                        picker.OkBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    });
                    editor.PickTaskActionsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    editor.UpdateLayout();
                    if (multiple)
                    {
                        Assert.True(editor.TaskSequencePreview.IsVisible);
                        Assert.Contains("1. Calendar", editor.TaskSequencePreview.Text);
                        Assert.Contains("2. Mail", editor.TaskSequencePreview.Text);
                    }
                    Assert.Equal("20", editor.AfterMinutesBox.Text);
                    editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                });
                main.RAdd.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                main.DialogResult = true;
            }, true);
        });
        var reminder = Assert.Single(config.Reminders);
        var sequenceName = Clockwork.I18n.Strings.IsRightToLeft ? "Calendar ← Mail" : "Calendar → Mail";
        Assert.Equal(multiple ? sequenceName : "Morning routine", reminder.Message);
        Assert.NotNull(reminder.ScheduledAt);
        var reference = Assert.IsType<ActionReminderReference>(reminder.LibraryAction);
        Assert.Equal(multiple ? "" : "mail", reference.ActionId);
        if (!multiple) Assert.Null(reference.Snapshot);
        Assert.Equal(2, catalog.Actions.Count);
        ((UrlOperation)catalog.Resolve("mail").Content).Url = "https://example.com/updated";
        var plan = new ActionReminderPlan(reminder, catalog);
        var opened = new List<string>();
        var run = await new ActionRuntime().RunAsync(plan.Action, new() { OpenUrl = opened.Add }, plan.Document).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(run.Completed, run.Failure?.Error);
        Assert.Equal(multiple ? new[] { "https://example.com/calendar", "https://example.com/updated" }
            : new[] { "https://example.com/updated" }, opened);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Reopening_a_confirmation_task_restores_the_order_and_stages_changes_until_both_dialogs_accept(bool acceptOrder, bool saveTask)
        => host.Invoke(() =>
    {
        var catalog = MorningActions();
        var source = Seed();
        var combined = ActionDefinitions.Combine(catalog, ["calendar", "mail"], useSelectionOrder: true);
        var initialSteps = ((ActionProgram)combined.Content).Steps.Select(step => step.Id).ToArray();
        source.LibraryAction = new() { Snapshot = combined, RequireConfirmation = true, AfterDelayMs = 250, InputParameter = "raw" };
        var editor = new ReminderEditorWindow(source, actions: catalog);
        Drive(editor, queue =>
        {
            queue(() =>
            {
                var picker = Assert.Single(editor.OwnedWindows.OfType<ActionCombineWindow>());
                Assert.Equal(["calendar", "mail"], picker.OrderedIds);
                picker.Order.SelectedIndex = 1;
                picker.MoveUp.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                if (acceptOrder) picker.OkBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                else picker.Close();
            });
            editor.PickTaskActionsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            if (saveTask) editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            else editor.Close();
        }, saveTask);
        Assert.Equal(["calendar", "mail"], ActionDefinitions.SimpleCombinationTargets(combined, catalog));
        if (!saveTask) { Assert.Null(editor.Result); return; }
        var saved = editor.Result!.LibraryAction!;
        Assert.True(saved.RequireConfirmation);
        Assert.Equal(250, saved.AfterDelayMs);
        Assert.Equal("raw", saved.InputParameter);
        Assert.Equal(combined.Id, saved.Snapshot!.Id);
        Assert.Equal(acceptOrder ? initialSteps.Reverse() : initialSteps, ((ActionProgram)saved.Snapshot.Content).Steps.Select(step => step.Id));
    });

    [Theory]
    [InlineData("actionId", "Calendar")]
    [InlineData("actionId", "mail")]
    [InlineData("wait", "false")]
    public void Existing_workflows_with_named_calls_repetitions_or_custom_options_keep_their_steps(string key, string value) => host.Invoke(() =>
    {
        var catalog = MorningActions();
        var combined = ActionDefinitions.Combine(catalog, ["calendar", "mail"], useSelectionOrder: true);
        var steps = ((ActionProgram)combined.Content).Steps;
        steps[0].Inputs[key].Value = value;
        var source = Seed();
        source.LibraryAction = new() { Snapshot = combined };
        var editor = new ReminderEditorWindow(source, actions: catalog);
        Drive(editor, queue =>
        {
            Assert.False(editor.SequencePreviewRow.IsVisible);
            Assert.True(editor.EditSnapshotButton.IsVisible);
            queue(() =>
            {
                var picker = Assert.Single(editor.OwnedWindows.OfType<ActionCombineWindow>());
                Assert.Empty(picker.OrderedIds);
                picker.Close();
            });
            editor.PickTaskActionsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }, true);
        var saved = Assert.IsType<ActionProgram>(editor.Result!.LibraryAction!.Snapshot!.Content);
        Assert.Equal(steps.Select(step => step.Id), saved.Steps.Select(step => step.Id));
        Assert.Equal(value, saved.Steps[0].Inputs[key].Value);
    });

    [Fact]
    public void A_target_removed_before_saving_stays_visible_until_the_user_removes_it() => host.Invoke(() =>
    {
        var catalog = MorningActions();
        var source = Seed();
        source.LibraryAction = new() { Snapshot = ActionDefinitions.Combine(catalog, ["calendar", "mail"], useSelectionOrder: true) };
        var editor = new ReminderEditorWindow(source, currentActions: () => catalog);
        int warnings = 0;
        Assert.True(WpfHost.DriveModal(editor, queue =>
        {
            catalog.Actions.Remove(catalog.Resolve("calendar"));
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.Null(editor.Result);
            queue(() =>
            {
                var picker = Assert.Single(editor.OwnedWindows.OfType<ActionCombineWindow>());
                Assert.Equal(["calendar", "mail"], picker.OrderedIds);
                Assert.False(picker.OkBtn.IsEnabled);
                picker.Order.SelectedIndex = 0;
                picker.Uncheck.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Assert.True(picker.OkBtn.IsEnabled);
                picker.OkBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            });
            editor.PickTaskActionsButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        }, TimeSpan.FromSeconds(10), dialog => { warnings++; dialog.Close(); }));
        Assert.Equal(1, warnings);
        Assert.Equal("mail", editor.Result!.LibraryAction!.ActionId);
        Assert.Null(editor.Result.LibraryAction.Snapshot);
    });

    private static T StepField<T>(TaskLaunchStepsEditor steps, int index, string name) where T : FrameworkElement
    {
        steps.UpdateLayout();
        var item = Assert.IsType<System.Windows.Controls.ContentPresenter>(steps.Steps.ItemContainerGenerator.ContainerFromIndex(index));
        return Assert.IsAssignableFrom<T>(item.ContentTemplate.FindName(name, item));
    }

    private static void Click(System.Windows.Controls.Button button) =>
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_first_run_task_opens_a_website_then_launches_a_program_without_library_entries(bool startWithWebsite)
    {
        var catalog = new ActionLibraryDocument();
        var config = new RootConfig();
        host.Invoke(() =>
        {
            var main = new MainWindow(config, () => { }, startupCatalog: () => catalog,
                saveStartup: _ => Assert.Fail("Saving a private sequence must not write the library")) { AllowClose = true };
            Drive(main, queue =>
            {
                main.ShowReminderPage();
                queue(() =>
                {
                    var editor = Assert.Single(main.OwnedWindows.OfType<ReminderEditorWindow>());
                    try
                    {
                        editor.ActLibrary.IsChecked = true;
                        if (startWithWebsite) editor.TaskNameBox.Text = "Morning";
                        editor.AfterRadio.IsChecked = true;
                        editor.AfterMinutesBox.Text = "20";
                        if (startWithWebsite)
                        {
                            Click(editor.NewUrlButton);
                            editor.SnapshotUrlBox.Text = "example.com/";
                            Assert.True(editor.AppendProgramStep.IsVisible);
                            Click(editor.AppendProgramStep);
                        }
                        else Click(editor.PickTaskActionsButton);
                        var steps = editor.LaunchSteps;
                        Assert.True(steps.IsVisible);
                        Assert.Equal(2, steps.Steps.Items.Count);
                        var url = StepField<TextBox>(steps, 0, "TargetBox");
                        if (startWithWebsite) Assert.Equal("https://example.com/", url.Text);
                        else
                        {
                            url.Text = "example.com/";
                            Assert.Equal("example.com/", url.Text);
                        }
                        var common = StepField<System.Windows.Controls.Button>(steps, 1, "CommonPrograms");
                        Assert.True(common.IsVisible);
                        Click(common);
                        var menu = Assert.IsType<System.Windows.Controls.ContextMenu>(common.ContextMenu);
                        var notepad = Assert.Single(menu.Items.OfType<System.Windows.Controls.MenuItem>(), item =>
                            Equals(item.Header, Clockwork.I18n.Strings.Get("App_Notepad") + " (notepad.exe)"));
                        notepad.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                        menu.IsOpen = false;
                        Assert.Equal("notepad.exe", StepField<TextBox>(steps, 1, "TargetBox").Text);
                        Click(editor.SaveButton);
                    }
                    finally { if (editor.IsVisible) editor.Close(); }
                });
                Click(main.RAdd);
                main.DialogResult = true;
            }, true);
        });
        var reminder = Assert.Single(config.Reminders);
        var suggested = Clockwork.I18n.Strings.IsRightToLeft ? "example.com ← notepad" : "example.com → notepad";
        Assert.Equal(startWithWebsite ? "Morning" : suggested, reminder.Message);
        Assert.NotNull(reminder.ScheduledAt);
        Assert.Empty(catalog.Actions);
        var plan = new ActionReminderPlan(ConfigStore.DeepClone(reminder), catalog);
        var ran = new List<string>();
        var result = await new ActionRuntime().RunAsync(plan.Action, new() { OpenUrl = ran.Add,
            Launch = (request, _) => ran.Add(request.Target)
        }, plan.Document).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(["https://example.com/", "notepad.exe"], ran);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_empty_library_task_can_open_a_file_and_folder_with_a_wait_between_them(bool fileFirst)
    {
        const string file = @"work\meeting notes.pdf", folder = @"work\agenda";
        var catalog = new ActionLibraryDocument();
        Reminder? saved = null;
        host.Invoke(() =>
        {
            var editor = new ReminderEditorWindow(null, actions: catalog);
            Drive(editor, _ =>
            {
                editor.ActLibrary.IsChecked = true;
                Click(fileFirst ? editor.NewFileButton : editor.NewFolderButton);
                editor.SnapshotLaunchEditor.TargetBox.Text = fileFirst ? file : folder;
                Click(fileFirst ? editor.AppendFolderStep : editor.AppendFileStep);
                var rows = editor.LaunchSteps;
                Assert.Equal(fileFirst ? file : folder, StepField<TextBox>(rows, 0, "TargetBox").Text);
                StepField<TextBox>(rows, 1, "TargetBox").Text = fileFirst ? folder : file;
                Click(rows.AddWait);
                StepField<TextBox>(rows, 2, "TargetBox").Text = 1.25m.ToString(System.Globalization.CultureInfo.CurrentCulture);
                Click(StepField<System.Windows.Controls.Button>(rows, 2, "Up"));
                Click(rows.AddUrl);
                StepField<TextBox>(rows, 3, "TargetBox").Text = "https://example.org/";
                Click(editor.SaveButton);
            }, true);
            var edit = new ReminderEditorWindow(ConfigStore.DeepClone(editor.Result!), actions: catalog);
            Drive(edit, _ =>
            {
                Assert.Equal(4, edit.LaunchSteps.Steps.Items.Count);
                Assert.Equal(1.25m.ToString(System.Globalization.CultureInfo.CurrentCulture), StepField<TextBox>(edit.LaunchSteps, 1, "TargetBox").Text);
                Click(edit.SaveButton);
            }, true);
            saved = edit.Result;
        });
        Assert.NotNull(saved);
        Assert.Contains(fileFirst ? "meeting notes.pdf" : "agenda", saved.Message);
        Assert.Empty(catalog.Actions);
        Assert.True(ActionFileReferences.Contains(catalog, file, [saved]));
        Assert.True(ActionFileReferences.Contains(catalog, folder, [saved]));
        var plan = new ActionReminderPlan(saved, catalog);
        var calls = new List<string>();
        var run = await new ActionRuntime().RunAsync(plan.Action, new() {
            OpenUrl = calls.Add, Launch = (request, _) => calls.Add($"{request.Kind}:{request.Target}"),
            Wait = ms => { calls.Add(ms.ToString()); return true; }
        }, plan.Document).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(run.Completed, run.Failure?.Error);
        Assert.Equal([fileFirst ? "File:" + file : "Folder:" + folder, "1250", fileFirst ? "Folder:" + folder : "File:" + file, "https://example.org/"], calls);
    }

    [Fact]
    public void Rescheduling_an_existing_website_preserves_its_stored_address_until_edited() => host.Invoke(() =>
    {
        const string stored = "localhost:8080/old";
        var source = Seed();
        source.LibraryAction = new() { Snapshot = new() { Name = "Dashboard", Content = new UrlOperation { Url = stored } } };
        var editor = new ReminderEditorWindow(source, actions: new());
        Drive(editor, _ =>
        {
            editor.TimeBox.Text = "11:15";
            Click(editor.SaveButton);
        }, true);
        Assert.Equal(stored, ((UrlOperation)editor.Result!.LibraryAction!.Snapshot!.Content).Url);
        Assert.Equal("11:15", editor.Result.Time);
    });

    [Fact]
    public void First_step_choices_can_start_with_a_wait_and_distinguish_adding_from_replacing() => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(null, actions: new());
        Drive(editor, _ =>
        {
            editor.ActLibrary.IsChecked = true;
            Assert.True(editor.NewWaitButton.IsVisible);
            Assert.True(editor.ActionFields.Children.IndexOf(editor.LibraryActionRow) < editor.ActionFields.Children.IndexOf(editor.MessageRow));
            Assert.Equal(Clockwork.I18n.Strings.Get("Trigger_LabelHint"), editor.TaskNameBox.PlaceholderText);
            var arrow = Clockwork.I18n.Strings.IsRightToLeft ? " ← " : " → ";
            Assert.Equal(editor.NewUrlButton.Content + arrow + editor.NewProgramButton.Content, editor.PickTaskActionsButton.Content);
            Assert.Equal(Clockwork.I18n.Strings.Get("Task_MoreActions"), editor.TaskActionBtn.Content);
            Assert.DoesNotContain(editor.BuildTaskActionMenu().Items.OfType<System.Windows.Controls.MenuItem>(), item => Equals(item.Tag, "url"));
            Click(editor.NewWaitButton);
            Assert.Equal(Clockwork.I18n.Strings.Get("Task_ReplaceAction"), editor.TaskActionBtn.Content);
            Assert.Contains(editor.BuildTaskActionMenu().Items.OfType<System.Windows.Controls.MenuItem>(), item => Equals(item.Tag, "url"));
            var seconds = StepField<TextBox>(editor.LaunchSteps, 0, "TargetBox");
            Assert.Same(seconds, FocusManager.GetFocusedElement(editor));
            seconds.Text = "2";
            Click(editor.LaunchSteps.AddUrl);
            StepField<TextBox>(editor.LaunchSteps, 1, "TargetBox").Text = "example.org/agenda";
            Click(editor.SaveButton);
        }, true);
        var steps = ((ActionProgram)editor.Result!.LibraryAction!.Snapshot!.Content).Steps;
        Assert.Equal(["sys:delay", "sys:openUrl"], steps.Select(s => s.Module));
        Assert.Equal("2000", steps[0].Inputs["delayMs"].Value);
        Assert.Equal("https://example.org/agenda", steps[1].Inputs["url"].Value);
    });

    [Fact]
    public void Invalid_waits_keep_the_draft_and_focus_the_seconds_field_before_save_or_advanced_editing() => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(null, actions: new());
        int warnings = 0;
        Assert.True(WpfHost.DriveModal(editor, _ =>
        {
            editor.ActLibrary.IsChecked = true;
            Click(editor.NewUrlButton);
            editor.SnapshotUrlBox.Text = "https://example.org/";
            Click(editor.AppendWaitStep);
            var seconds = StepField<TextBox>(editor.LaunchSteps, 1, "TargetBox");
            Assert.Equal("1", seconds.Text);
            seconds.Text = "-5";
            Click(editor.SaveButton);
            Assert.Null(editor.Result);
            seconds.Text = "abc";
            Click(editor.EditSnapshotButton);
            Assert.Equal("abc", seconds.Text);
            Assert.Same(seconds, FocusManager.GetFocusedElement(editor));
            seconds.Text = "0";
            Click(editor.SaveButton);
        }, TimeSpan.FromSeconds(12), dialog => { warnings++; dialog.Close(); }));
        Assert.Equal(2, warnings);
        var program = Assert.IsType<ActionProgram>(editor.Result!.LibraryAction!.Snapshot!.Content);
        Assert.Equal("0", program.Steps[1].Inputs["delayMs"].Value);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_private_sequence_reopens_for_reordering_repeated_steps_and_cancellation(bool save) => host.Invoke(() =>
    {
        var source = Seed();
        var website = new TaskLaunchStep("url", new UrlOperation { Url = "https://example.com/" });
        var application = new TaskLaunchStep("app", new StartProgramOperation { Target = "notepad.exe", Arguments = "notes.txt" }, ActionRun.Key);
        var original = new ActionProgram { Steps = [website.Build(), application.Build()] };
        source.LibraryAction = new() { Snapshot = new() { Name = "Morning", Content = original }, RequireConfirmation = true, AfterDelayMs = 80 };
        var editor = new ReminderEditorWindow(source, actions: new());
        Drive(editor, _ =>
        {
            var steps = editor.LaunchSteps;
            Click(StepField<System.Windows.Controls.Button>(steps, 1, "Up"));
            Click(steps.AddUrl);
            StepField<TextBox>(steps, 2, "TargetBox").Text = "https://example.org/";
            Click(StepField<System.Windows.Controls.Button>(steps, 1, "RemoveStep"));
            Assert.Equal("notepad.exe", StepField<TextBox>(steps, 0, "TargetBox").Text);
            if (save) Click(editor.SaveButton); else editor.Close();
        }, save);
        Assert.Equal(["url", "app"], original.Steps.Select(s => s.Id));
        if (!save) { Assert.Null(editor.Result); return; }
        var reference = editor.Result!.LibraryAction!;
        Assert.True(reference.RequireConfirmation);
        Assert.Equal(80, reference.AfterDelayMs);
        var saved = Assert.IsType<ActionProgram>(reference.Snapshot!.Content);
        Assert.Equal("app", saved.Steps[0].Id);
        Assert.Equal(ActionRun.Key, saved.Steps[0].Module);
        Assert.Equal("", saved.Steps[0].Inputs["setWorkingDir"].Value);
        Assert.Equal("notes.txt", saved.Steps[0].Inputs["arg"].Value);
        Assert.Equal("https://example.org/", saved.Steps[1].Inputs["url"].Value);
    });

    [Fact]
    public void The_full_editor_receives_the_current_inline_draft_and_can_add_other_step_types() => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(null, actions: new());
        Drive(editor, queue =>
        {
            editor.ActLibrary.IsChecked = true;
            Click(editor.PickTaskActionsButton);
            StepField<TextBox>(editor.LaunchSteps, 0, "TargetBox").Text = "https://example.com/";
            StepField<TextBox>(editor.LaunchSteps, 1, "TargetBox").Text = "notepad.exe";
            queue(() =>
            {
                var full = Assert.Single(editor.OwnedWindows.OfType<ActionProgramWindow>());
                Assert.Equal("notepad.exe", full.Program.Steps[1].Inputs["path"].Value);
                var wait = ActionModules.Create("sys:delay");
                wait.Inputs["monitorWaitWin"].Value = "true";
                full.Program.Steps.Insert(1, wait);
                Click(full.SaveProgramButton);
            });
            Click(editor.EditSnapshotButton);
            Assert.False(editor.LaunchSteps.IsVisible);
            Assert.True(editor.EditSnapshotButton.IsVisible);
            Click(editor.SaveButton);
        }, true);
        var saved = Assert.IsType<ActionProgram>(editor.Result!.LibraryAction!.Snapshot!.Content);
        Assert.Equal(["sys:openUrl", "sys:delay", ActionLaunch.ProgramKey], saved.Steps.Select(step => step.Module));
        Assert.Equal("true", saved.Steps[1].Inputs["monitorWaitWin"].Value);
    });

    [Fact]
    public void Automatic_sequence_names_follow_edits_across_saves_and_stop_after_manual_naming() => host.Invoke(() =>
    {
        string Order(string first, string second) => Clockwork.I18n.Strings.IsRightToLeft ? $"{first} ← {second}" : $"{first} → {second}";
        var create = new ReminderEditorWindow(null, actions: new());
        Drive(create, _ =>
        {
            create.ActLibrary.IsChecked = true;
            Click(create.PickTaskActionsButton);
            StepField<TextBox>(create.LaunchSteps, 0, "TargetBox").Text = "https://example.com/one";
            StepField<TextBox>(create.LaunchSteps, 1, "TargetBox").Text = "notepad.exe";
            Assert.Equal(Order("example.com", "notepad"), create.TaskNameBox.Text);
            Click(create.SaveButton);
        }, true);

        var edit = new ReminderEditorWindow(ConfigStore.DeepClone(create.Result!), actions: new());
        Drive(edit, _ =>
        {
            Click(StepField<System.Windows.Controls.Button>(edit.LaunchSteps, 1, "Up"));
            Assert.Equal(Order("notepad", "example.com"), edit.TaskNameBox.Text);
            Click(StepField<System.Windows.Controls.Button>(edit.LaunchSteps, 1, "RemoveStep"));
            Assert.Equal("notepad", edit.TaskNameBox.Text);
            edit.TaskNameBox.Text = "My task";
            edit.TaskNameBox.Text = "notepad";
            StepField<TextBox>(edit.LaunchSteps, 0, "TargetBox").Text = "calc.exe";
            Assert.Equal("notepad", edit.TaskNameBox.Text);
            Click(edit.SaveButton);
        }, true);
        Assert.Equal("notepad", edit.Result!.Message);
        var rename = new ReminderEditorWindow(ConfigStore.DeepClone(edit.Result), actions: new());
        Drive(rename, _ =>
        {
            Assert.Equal("notepad", rename.TaskNameBox.Text);
            rename.TaskNameBox.Clear();
            Click(rename.SaveButton);
        }, true);
        Assert.Equal("calc", rename.Result!.Message);
    });

    [Fact]
    public void An_empty_inline_sequence_stays_editable_after_returning_from_the_full_editor() => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(null, actions: new());
        int warnings = 0;
        Assert.True(WpfHost.DriveModal(editor, queue =>
        {
            editor.ActLibrary.IsChecked = true;
            Click(editor.PickTaskActionsButton);
            queue(() =>
            {
                var full = Assert.Single(editor.OwnedWindows.OfType<ActionProgramWindow>());
                full.Program.Steps.Clear();
                Click(full.SaveProgramButton);
            });
            Click(editor.EditSnapshotButton);
            Assert.True(editor.LaunchSteps.AddProgram.IsVisible);
            Assert.Empty(editor.LaunchSteps.Steps.Items);
            Click(editor.SaveButton);
            Assert.Null(editor.Result);
            Click(editor.LaunchSteps.AddProgram);
            StepField<TextBox>(editor.LaunchSteps, 0, "TargetBox").Text = "notepad.exe";
            Click(editor.SaveButton);
        }, TimeSpan.FromSeconds(15), dialog => { warnings++; dialog.Close(); }));
        Assert.Equal(1, warnings);
        Assert.Single(((ActionProgram)editor.Result!.LibraryAction!.Snapshot!.Content).Steps);
    });

    [Fact]
    public async Task Appending_to_a_program_keeps_arguments_visible_and_runs_the_edited_value()
    {
        Reminder? saved = null;
        host.Invoke(() =>
        {
            var editor = new ReminderEditorWindow(null, actions: new());
            Drive(editor, _ =>
            {
                editor.ActLibrary.IsChecked = true;
                Click(editor.NewProgramButton);
                editor.SnapshotLaunchEditor.TargetBox.Text = "notepad.exe";
                editor.SnapshotLaunchEditor.ArgumentsBox.Text = "old.txt";
                Click(editor.AppendUrlStep);
                var args = StepField<TextBox>(editor.LaunchSteps, 0, "ArgumentsBox");
                Assert.True(args.IsVisible);
                Assert.Equal("old.txt", args.Text);
                args.Text = "\"meeting notes.txt\"";
                StepField<TextBox>(editor.LaunchSteps, 1, "TargetBox").Text = "https://example.com/";
                Click(StepField<System.Windows.Controls.Button>(editor.LaunchSteps, 0, "Down"));
                Assert.Equal("\"meeting notes.txt\"", StepField<TextBox>(editor.LaunchSteps, 1, "ArgumentsBox").Text);
                Click(editor.SaveButton);
            }, true);
            saved = editor.Result;
        });
        var plan = new ActionReminderPlan(ConfigStore.DeepClone(saved!), new());
        var ran = new List<string>();
        var result = await new ActionRuntime().RunAsync(plan.Action, new() { OpenUrl = ran.Add,
            Launch = (request, _) => ran.Add(request.Arguments)
        }, plan.Document).WaitAsync(TimeSpan.FromSeconds(8));
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.Equal(["https://example.com/", "\"meeting notes.txt\""], ran);
    }

    [Fact]
    public void A_legacy_workflow_with_multiline_process_arguments_can_be_rescheduled_without_rewriting_it() => host.Invoke(() =>
    {
        var source = Seed();
        var step = ActionModules.Create(ActionRun.Key);
        step.Inputs["path"].Value = "notepad.exe";
        step.Inputs["arg"].Value = "first\nsecond";
        source.Message = "My existing title";
        source.LibraryAction = new() { Snapshot = new() { Name = "Process", Content = new ActionProgram { Steps = [step] } } };
        var editor = new ReminderEditorWindow(ConfigStore.DeepClone(source), actions: new());
        Drive(editor, _ =>
        {
            Assert.False(editor.LaunchSteps.IsVisible);
            Assert.True(editor.EditSnapshotButton.IsVisible);
            editor.TimeBox.Text = "11:15";
            Click(editor.SaveButton);
        }, true);
        Assert.Equal("My existing title", editor.Result!.Message);
        Assert.Equal("11:15", editor.Result.Time);
        var saved = Assert.Single(((ActionProgram)editor.Result.LibraryAction!.Snapshot!.Content).Steps);
        Assert.Equal(step.Id, saved.Id);
        Assert.Equal("first\nsecond", saved.Inputs["arg"].Value);
    });

    [Fact]
    public void An_incomplete_sequence_keeps_the_draft_open_and_focuses_the_missing_target() => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(null, actions: new());
        int warnings = 0;
        Assert.True(WpfHost.DriveModal(editor, _ =>
        {
            editor.ActLibrary.IsChecked = true;
            Click(editor.PickTaskActionsButton);
            var steps = editor.LaunchSteps;
            StepField<TextBox>(steps, 0, "TargetBox").Text = "https://example.com/";
            Click(editor.SaveButton);
            Assert.Null(editor.Result);
            var program = StepField<TextBox>(steps, 1, "TargetBox");
            Assert.Same(program, FocusManager.GetFocusedElement(editor));
            program.Text = "notepad.exe";
            Click(editor.SaveButton);
        }, TimeSpan.FromSeconds(10), dialog => { warnings++; dialog.Close(); }));
        Assert.Equal(1, warnings);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void New_task_from_the_main_window_keeps_the_message_and_time_when_more_options_open(bool expand) => host.Invoke(() =>
    {
        var config = new RootConfig();
        var main = new MainWindow(config, () => { }) { AllowClose = true };
        DateTime started = DateTime.Now;
        Drive(main, queue =>
        {
            main.ShowReminderPage();
            queue(() =>
            {
                var editor = Assert.Single(main.OwnedWindows.OfType<ReminderEditorWindow>());
                var message = (TextBox)editor.FindName("MsgBox");
                Assert.Same(message, FocusManager.GetFocusedElement(editor));
                Assert.False(editor.TriggerRow.IsVisible);
                Assert.False(editor.SoundRow.IsVisible);
                message.Text = "Collect parcel";
                editor.AfterRadio.IsChecked = true;
                editor.AfterMinutesBox.Text = "20";
                if (expand)
                {
                    editor.MoreTaskOptions.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Assert.True(editor.TriggerRow.IsVisible);
                    Assert.True(editor.SoundRow.IsVisible);
                    Assert.Equal("20", editor.AfterMinutesBox.Text);
                }
                editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            });
            main.RAdd.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            main.DialogResult = true;
        }, true);
        var reminder = Assert.Single(config.Reminders);
        Assert.Null(reminder.LibraryAction);
        Assert.Equal("Collect parcel", reminder.Message);
        Assert.Equal("once", reminder.RecurType);
        Assert.InRange(reminder.ScheduledAt!.Value, started.AddMinutes(20), DateTime.Now.AddMinutes(20));
    });

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void Blank_task_can_schedule_a_website_or_program_without_a_saved_library_action(bool website, bool save) => host.Invoke(() =>
    {
        var catalog = new ActionLibraryDocument();
        var editor = new ReminderEditorWindow(null, actions: catalog);
        Drive(editor, _ =>
        {
            editor.ActLibrary.IsChecked = true;
            var shortcut = website ? editor.NewUrlButton : editor.NewProgramButton;
            Assert.True(shortcut.IsVisible);
            shortcut.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            var target = website ? (TextBox)editor.SnapshotUrlBox : editor.SnapshotLaunchEditor.TargetBox;
            Assert.True(target.IsVisible);
            target.Text = website ? "example.com" : "notepad.exe";
            Assert.False(editor.TaskParameterRow.IsVisible);
            if (save) editor.SaveButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            else editor.Close();
        }, save);
        Assert.Empty(catalog.Actions);
        if (!save) { Assert.Null(editor.Result); return; }
        var saved = Assert.IsType<ActionReminderReference>(editor.Result!.LibraryAction);
        Assert.False(saved.RequireConfirmation);
        if (website) Assert.Equal("https://example.com", Assert.IsType<UrlOperation>(saved.Snapshot!.Content).Url);
        else Assert.Equal("notepad.exe", Assert.IsType<StartProgramOperation>(saved.Snapshot!.Content).Target);
    });

    [Theory]
    [InlineData("url", false)][InlineData("url", true)][InlineData("app", false)][InlineData("app", true)]
    [InlineData("file", false)][InlineData("file", true)][InlineData("folder", false)][InlineData("folder", true)]
    public void New_simple_content_is_a_private_action_for_either_silent_or_confirmed_execution(string kind, bool confirm) => host.Invoke(() =>
    {
        var source = Seed(); var document = new ActionLibraryDocument();
        var editor = new ReminderEditorWindow(source, actions: document);
        Drive(editor, _ => {
            Assert.Null(editor.FindName("ActSilent"));
            if (!confirm) ((RadioButton)editor.FindName("ActLibrary")).IsChecked = true;
            else ((ComboBox)editor.FindName("OnYesTypeCombo")).SelectedItem = ((ComboBox)editor.FindName("OnYesTypeCombo")).Items.OfType<ComboBoxItem>().Single(i => i.Tag as string == "library");
            Create(editor, kind); ((TextBox)editor.FindName("SnapshotNameBox")).Text = "Private";
            if (kind == "url") ((TextBox)editor.FindName("SnapshotUrlBox")).Text = "https://example.com";
            else { var fields = (ActionLaunchEditor)editor.FindName("SnapshotLaunchEditor"); fields.TargetBox.Text = @"C:\target"; if (kind == "app") fields.ArgumentsBox.Text = "--flag"; }
            ((TextBox)editor.FindName("LibraryParameterBox")).Text = "$= raw parameter"; Invoke(editor, "Ok_Click");
        }, true);
        var reference = editor.Result!.LibraryAction!; var action = reference.Snapshot!;
        Assert.Equal("Private", action.Name); Assert.Equal(confirm, reference.RequireConfirmation); Assert.Equal("", reference.ActionId);
        Assert.Equal("$= raw parameter", reference.InputParameter);
        Assert.Equal(kind, action.Content switch { UrlOperation => "url", StartProgramOperation => "app", OpenFileOperation => "file", OpenFolderOperation => "folder", _ => "unexpected" });
        Assert.Null(source.LibraryAction); Assert.Empty(document.Actions);
    });
    [Theory]
    [InlineData("volume")][InlineData("keys")][InlineData("window")][InlineData("system")]
    public void A_new_basic_action_can_be_saved_directly_in_a_scheduled_task(string kind) => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(Seed(), actions: new());
        Drive(editor, _ =>
        {
            ((RadioButton)editor.FindName("ActLibrary")).IsChecked = true;
            Create(editor, kind);
            if (kind == "keys")
            {
                var fields = (BasicOperationEditor)editor.FindName("SnapshotBasicEditor");
                var box = Assert.Single(fields.Children.OfType<TextBox>());
                box.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                    { RoutedEvent = Control.MouseDoubleClickEvent });
                box.Text = "Ctrl+C";
                box.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(editor)!, 0, Key.Enter)
                    { RoutedEvent = Keyboard.PreviewKeyDownEvent });
            }
            Invoke(editor, "Ok_Click");
        }, true);
        Assert.Equal("09:00", editor.Result!.Time);
        var operation = Assert.IsAssignableFrom<BasicOperation>(editor.Result.LibraryAction!.Snapshot!.Content);
        Assert.Equal(kind, operation.Kind);
        if (kind == "keys")
            Assert.Equal("Ctrl+C", Assert.IsType<KeysOperation>(operation).Combo);
    });

    [Theory]
    [InlineData("program")][InlineData("script")]
    public void Composite_or_script_content_uses_its_canonical_editor_and_can_be_saved_without_a_shared_definition(string kind) => host.Invoke(() =>
    {
        var editor = new ReminderEditorWindow(Seed(), actions: new());
        Drive(editor, queue => {
            ((RadioButton)editor.FindName("ActLibrary")).IsChecked = true;
            queue(() => {
                if (kind == "program") Invoke(Assert.Single(editor.OwnedWindows.OfType<ActionProgramWindow>()), "SaveProgram");
                else Invoke(Assert.Single(editor.OwnedWindows.OfType<ActionScriptWindow>()), "SaveSource");
            });
            Create(editor, kind); Invoke(editor, "Ok_Click");
        }, true);
        Assert.NotNull(editor.Result!.LibraryAction!.Snapshot);
        if (kind == "program") Assert.IsType<ActionProgram>(editor.Result.LibraryAction.Snapshot!.Content);
        else Assert.IsType<ScriptOperation>(editor.Result.LibraryAction.Snapshot!.Content);
    });
    [Fact]
    public void Cancelling_a_new_body_keeps_the_previous_private_action_and_cancelling_the_parent_changes_nothing() => host.Invoke(() =>
    {
        var source = Seed(); source.LibraryAction = new() { Snapshot = new() { Name = "Previous", Content = new UrlOperation { Url = "https://example.com/before" } } };
        var editor = new ReminderEditorWindow(source, actions: new());
        Drive(editor, queue => {
            queue(() => Assert.Single(editor.OwnedWindows.OfType<ActionProgramWindow>()).Close());
            Create(editor, "program"); Assert.Equal("Previous", ((TextBox)editor.FindName("SnapshotNameBox")).Text);
            Assert.Equal("https://example.com/before", ((TextBox)editor.FindName("SnapshotUrlBox")).Text); editor.DialogResult = false;
        }, false);
        Assert.Null(editor.Result); Assert.Equal("Previous", source.LibraryAction.Snapshot!.Name);
    });
}
