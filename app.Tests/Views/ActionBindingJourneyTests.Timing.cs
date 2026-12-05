using System.IO;
using System.Reflection;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Services;
using Clockwork.Views;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBoxItem = System.Windows.Controls.ComboBoxItem;

namespace Clockwork.Tests.Views;

public partial class ActionBindingJourneyTests
{
    private static ActionLibrary TimingLibrary(string directory, bool personalTemplate, out string choice)
    {
        var template = new ActionTemplateOverride { Key = "custom." + Guid.NewGuid().ToString("N"),
            Definition = new() { Name = "Local launch", Content = new BuiltinActionCall { Key = "launch", LiteralLaunchFields = true } } };
        var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
        library.Save(new() { Templates = [template] });
        choice = personalTemplate ? template.Definition.Name : BuiltinActions.Definition("launch").Name;
        return library;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saved_startup_choice_runs_only_on_the_selected_weekday_and_time(bool personalTemplate)
    {
        var directory = Directory.CreateTempSubdirectory("cw-startup-choice-");
        try
        {
            var library = TimingLibrary(directory.FullName, personalTemplate, out var choice);
            host.Invoke(() =>
            {
                var editor = new ActionStartupWindow(library.Document, save: library.Save);
                int warnings = 0;
                Assert.True(WpfHost.DriveModal(editor, _ =>
                {
                    WpfHost.ChooseMenu(personalTemplate ? editor.TemplateButton : editor.BuiltinButton, choice);
                    var focused = Assert.IsAssignableFrom<System.Windows.Controls.Control>(System.Windows.Input.FocusManager.GetFocusedElement(editor));
                    Assert.Equal(Strings.Get("Ed_Target"), System.Windows.Automation.AutomationProperties.GetName(focused));
                    Configure(editor.TemplateSettings, directory.FullName, "startup");
                    editor.CommandParameter.IsExpanded = true;
                    editor.ParameterBox.Text = "startup input";
                    editor.DelayBox.Text = "12";
                    editor.AfterDelayBox.Text = "24";
                    editor.Conditions.IsExpanded = true;
                    editor.Weekdays.Children.OfType<CheckBox>().First().IsChecked = true;
                    editor.AfterBox.Text = "09:00";
                    editor.BeforeBox.Text = "08:00";
                    Click(editor.SaveButton);
                    Assert.Empty(library.Document.StartupTriggers);
                    Assert.True(editor.Conditions.IsExpanded);
                    editor.BeforeBox.Text = "10:00";
                    Click(editor.SaveButton);
                }, TimeSpan.FromSeconds(10), dialog => { warnings++; Click(dialog.OkBtn); }));
                Assert.Equal(1, warnings);
            });
            var saved = new ActionLibrary(Path.Combine(directory.FullName, ActionLibrary.FileName)).Document;
            var entry = Assert.Single(saved.StartupTriggers);
            Assert.Equal("startup input", entry.InputParameter);
            Assert.Empty(Assert.IsType<BuiltinActionCall>(Assert.Single(saved.Templates).Definition.Content).Parameters);
            var plan = new ActionStartupPlan(saved);
            var waits = new List<int>();
            Task<ActionStartupResult> At(DateTime time) => plan.RunAsync(
                (trigger, action, document, budget) => new ActionRuntime().RunAsync(action,
                    ReceiptHost(new(ActionEntrySource.Startup, trigger.Id), directory.FullName), document, trigger.InputParameter, budget: budget),
                async ms => { waits.Add(ms); await Task.Delay(ms); return true; },
                () => false, () => time, new(0, false));
            var start = new DateTime(2026, 12, 7, 9, 0, 0); // Monday
            foreach (var excluded in new[] { start.AddMinutes(-1), start.AddHours(1), start.AddDays(1) })
                Assert.Equal(0, (await At(excluded)).Summary.Total);
            Assert.Empty(waits);
            string receipt = Path.Combine(directory.FullName, "receipt.txt");
            Assert.False(File.Exists(receipt));
            var result = await At(start);
            Assert.Equal(1, result.Summary.Total);
            Assert.Equal(0, result.Summary.Fail);
            Assert.Equal(new[] { 12, 24 }, waits);
            Assert.Equal(new[] { "startup" }, File.ReadAllLines(receipt));
        }
        finally { directory.Delete(true); }
    }

    private static void Tick(ReminderScheduler scheduler) =>
        typeof(ReminderScheduler).GetMethod("ReminderTick", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(scheduler, null);

    [Fact]
    public void An_exact_appointment_with_elapsed_delay_offers_confirmation_on_the_first_poll()
    {
        var directory = Directory.CreateTempSubdirectory("cw-due-choice-");
        try
        {
            host.Invoke(() =>
            {
                var now = DateTime.Now;
                var recent = now.AddSeconds(-5);
                var due = recent.Date == now.Date ? recent : now.Date;
                var task = new Reminder { Trigger = "time", RecurType = "once", OnceDate = ReminderEngine.DateKey(due),
                    ScheduledAt = due, GraceMinutes = 0, DelaySeconds = recent.Date == now.Date ? 1 : 0,
                    Temporary = true, LibraryAction = new() { ActionId = "action", RequireConfirmation = true } };
                var config = new RootConfig { Reminders = [task] };
                var diagnostics = new AppDiagnostics(() => directory.FullName);
                var runner = new RunOrchestrator(() => config, () => directory.FullName, diagnostics)
                {
                    ActionCatalog = () => new() { Actions = [new() { Id = "action", Name = "Website", Content = new UrlOperation { Url = "https://example.org" } }] }
                };
                var scheduler = new ReminderScheduler(() => config, () => directory.FullName, () => { }, diagnostics, runner);
                int offers = 0;
                scheduler.CaptureActionTarget = () => 0;
                scheduler.ShowReminderPopup = (_, _, _, _) => { offers++; return ("no", null); };
                scheduler.RemoveReminderRow = r => config.Reminders.Remove(r);
                scheduler.LoadState();
                Tick(scheduler);
                Assert.Equal(1, offers);
                Tick(scheduler);
                Assert.Equal(1, offers);
            });
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saved_task_choice_waits_for_its_event_and_delay_then_runs_once(bool personalTemplate)
    {
        var directory = Directory.CreateTempSubdirectory("cw-task-choice-");
        try
        {
            var library = TimingLibrary(directory.FullName, personalTemplate, out var choice);
            var configPath = Path.Combine(directory.FullName, "settings.json");
            host.Invoke(() =>
            {
                var editor = new ReminderEditorWindow(null, actions: library.Document);
                int warnings = 0;
                Assert.True(WpfHost.DriveModal(editor, _ =>
                {
                    editor.ActLibrary.IsChecked = true;
                    WpfHost.ChooseMenu(editor.TaskActionBtn, Strings.Get(personalTemplate ? "Tpl_Use" : "Builtin_Invoke"), choice);
                    var focused = Assert.IsAssignableFrom<System.Windows.Controls.Control>(System.Windows.Input.FocusManager.GetFocusedElement(editor));
                    Assert.Equal(Strings.Get("Ed_Target"), System.Windows.Automation.AutomationProperties.GetName(focused));
                    Configure(editor.TemplateSettings, directory.FullName, "schedule");
                    Click(editor.MoreTaskOptions);
                    editor.TrigCombo.SelectedItem = editor.TrigCombo.Items.OfType<ComboBoxItem>().Single(i => i.Tag as string == "usb");
                    editor.TriggerDelayOptions.IsExpanded = true;
                    editor.DelayBox.Text = "bad";
                    editor.RandomBox.Text = "1";
                    editor.ActionOptions.IsExpanded = true;
                    editor.LibraryParameterBox.Text = "schedule input";
                    editor.ActionAfterDelayBox.Text = "-1";
                    editor.TriggerDelayOptions.IsExpanded = editor.ActionOptions.IsExpanded = false;
                    Click(editor.SaveButton);
                    Assert.Null(editor.Result);
                    Assert.True(editor.TriggerDelayOptions.IsExpanded);
                    Assert.Same(editor.DelayBox, System.Windows.Input.FocusManager.GetFocusedElement(editor));
                    editor.DelayBox.Text = "1";
                    Click(editor.SaveButton);
                    Assert.Null(editor.Result);
                    Assert.True(editor.ActionOptions.IsExpanded);
                    Assert.Same(editor.ActionAfterDelayBox, System.Windows.Input.FocusManager.GetFocusedElement(editor));
                    editor.ActionAfterDelayBox.Text = "30";
                    Click(editor.SaveButton);
                }, TimeSpan.FromSeconds(10), dialog => { warnings++; Click(dialog.OkBtn); }));
                Assert.Equal(2, warnings);
                ConfigStore.Write(new() { Reminders = [editor.Result!] }, configPath);
            });
            var config = ConfigStore.Read(configPath);
            var task = Assert.Single(config.Reminders);
            Assert.Equal("schedule input", task.LibraryAction!.InputParameter);
            Assert.Equal(30, task.LibraryAction.AfterDelayMs);
            Assert.Equal(1, task.DelaySeconds);
            Assert.Equal(1, task.RandomDelaySeconds);
            var saved = new ActionLibrary(Path.Combine(directory.FullName, ActionLibrary.FileName)).Document;
            var diagnostics = new AppDiagnostics(() => directory.FullName);
            var runner = new RunOrchestrator(() => config, () => directory.FullName, diagnostics)
            {
                ActionCatalog = () => saved,
                CreateLibraryHost = (invocation, _) => ReceiptHost(invocation, directory.FullName)
            };
            var scheduler = new ReminderScheduler(() => config, () => directory.FullName, () => { }, diagnostics, runner);
            DateTime due = default;
            host.Invoke(() =>
            {
                scheduler.LoadState();
                scheduler.FireReminderEvent("unlock");
                Assert.Null(scheduler.PeekState(task)?.PendingFireAt);
                var start = DateTime.Now;
                scheduler.FireReminderEvent("usb");
                due = Assert.IsType<DateTime>(scheduler.PeekState(task)?.PendingFireAt);
                Assert.InRange(due, start.AddSeconds(1), DateTime.Now.AddSeconds(2));
            });
            string receipt = Path.Combine(directory.FullName, "receipt.txt");
            Assert.False(File.Exists(receipt));
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Max(0, (due - DateTime.Now).TotalMilliseconds) + 15));
            host.Invoke(() => { Tick(scheduler); Tick(scheduler); });
            var log = Path.Combine(directory.FullName, "clockwork.error.log");
            var deadline = System.Diagnostics.Stopwatch.StartNew();
            while (deadline.Elapsed < TimeSpan.FromSeconds(5))
            {
                diagnostics.FlushErrorLog();
                if (File.Exists(log) && File.ReadAllText(log).Contains($"scheduled action {task.Id}: completed=True")) break;
                await Task.Delay(30);
            }
            Assert.Contains($"scheduled action {task.Id}: completed=True", File.ReadAllText(log));
            Assert.Equal(new[] { "schedule" }, File.ReadAllLines(receipt));
        }
        finally { directory.Delete(true); }
    }
}
