using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Services;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public partial class ActionBindingJourneyTests(WpfHost host)
{
    private static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void Edit(Window window, Action edit) =>
        Assert.True(WpfHost.DriveModal(window, _ => edit(), TimeSpan.FromSeconds(10)));

    [Fact]
    public void Refresh_retries_a_busy_hotkey_and_rechecks_the_foreground_scene_and_function_keys() => host.Invoke(() =>
    {
        var document = Clockwork.Tests.Core.ActionHotkeyTests.Sample();
        document.HotkeyTriggers[1].Enabled = false;
        var chord = ActionHotkeyChord.Parse(document.HotkeyTriggers[0].Hotkey)!.Value;
        var config = new RootConfig();
        string process = "code";
        bool available = false;
        var bindings = new ActionHotkeyBindings((_, _) => available, _ => true);
        var manager = new HotkeyManager(() => config, () => 0, null!, null!, bindings)
        { ActionCatalog = () => document, ActionContext = () => (0, process) };
        var window = new Window();
        try
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
            typeof(HotkeyManager).GetField("_hotkeyHwnd", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(manager, handle);
            manager.RefreshActionHotkeys();
            Assert.True(manager.ActionHotkeyFailures[chord]);
            available = true;
            manager.RefreshActionHotkeys();
            Assert.Empty(manager.ActionHotkeyFailures);
            Assert.Equal(chord, Assert.Single(bindings.Registered).Value);
            process = "notepad";
            manager.RefreshActionHotkeys();
            Assert.Empty(bindings.Registered);
            process = "code";
            config.Settings.StopHotkey = document.HotkeyTriggers[0].Hotkey;
            manager.RefreshActionHotkeys();
            Assert.Empty(bindings.Registered);
            Assert.True(manager.ActionHotkeyFailures[chord]);
            config.Settings.StopHotkey = "";
            manager.RefreshActionHotkeys();
            Assert.Empty(manager.ActionHotkeyFailures);
            Assert.Equal(chord, Assert.Single(bindings.Registered).Value);
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData("hotkey")]
    [InlineData("gesture")]
    [InlineData("panel")]
    [InlineData("startup")]
    [InlineData("schedule")]
    public void Entry_controls_fit_the_monitor_after_normal_open_and_resize(string entry) => host.Invoke(() => {
        var owner = new Window { Width = 580, Height = 400, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
        Window window = entry switch
        {
            "hotkey" => new ActionHotkeysWindow(new(), _ => null),
            "gesture" => new ActionGesturesWindow(new()),
            "startup" => new ActionStartupWindow(new()),
            "schedule" => new ReminderEditorWindow(null, actions: new()),
            _ => new ActionPanelWindow(new())
        };
        window.ShowActivated = false;
        string[] buttons = entry switch
        {
            "hotkey" => ["BuiltinButton", "TemplateButton", "OtherButton", "SaveButton"],
            "gesture" => ["AddRuleButton", "SaveButton"],
            "startup" => ["BuiltinButton", "TemplateButton", "DirectButton", "SaveButton"],
            "schedule" => ["SaveButton"],
            _ => ["AddGroupButton", "SaveButton"]
        };
        try {
            owner.Show(); window.Owner = owner; window.Show(); window.UpdateLayout();
            var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle).WorkingArea;
            foreach (var size in new[] { window.ActualHeight, Math.Min(window.ActualHeight, 400) }) {
                window.Height = size;
                if (entry is "startup" or "schedule" && size <= 400) window.Width = window.MinWidth;
                window.UpdateLayout();
                foreach (string name in buttons) {
                    var button = (FrameworkElement)window.FindName(name);
                    Assert.True(button.ActualHeight > 0 && button.IsEnabled);
                    var edge = button.PointToScreen(new System.Windows.Point(button.ActualWidth, button.ActualHeight));
                    Assert.InRange(edge.X, screen.Left, screen.Right); Assert.InRange(edge.Y, screen.Top, screen.Bottom);
                    Assert.InRange(button.TranslatePoint(new System.Windows.Point(0, button.ActualHeight), window).Y, 1, window.ActualHeight);
                }
            }
        } finally { window.Close(); owner.Close(); }
    });

    private static void Configure(TemplateSettingsEditor editor, string directory, string entry)
    {
        var fields = editor.Children.OfType<WorkflowSettingsEditor>().Single().Children.OfType<TextBox>().ToList();
        TextBox Field(string key) => fields.Single(field => AutomationProperties.GetName(field) == Strings.Get(key));
        Field("Ed_Target").Text = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        Field("Ed_Args").Text = $"/d /c echo {entry}>>receipt.txt";
        Field("Ed_WorkDir").Text = directory;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Saved_menu_choices_execute_with_the_arguments_from_each_entry(bool personalTemplate) => host.Invoke(() =>
    {
        var directory = Directory.CreateTempSubdirectory("cw-binding-");
        try
        {
            var path = Path.Combine(directory.FullName, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            var group = new ActionPanelGroup { Name = "Work" };
            var preset = new ActionTemplateOverride { Key = "custom." + Guid.NewGuid().ToString("N"),
                Definition = new() { Name = "Run locally", Content = new BuiltinActionCall { Key = "launch", LiteralLaunchFields = true } } };
            library.Save(new() { Templates = [preset], PanelGroups = [group], GestureShapes = [new() { Id = "right", Path = "R" }] });
            string menu = Strings.Get(personalTemplate ? "Tpl_Use" : "Builtin_Invoke");
            string choice = personalTemplate ? preset.Definition.Name : BuiltinActions.Definition("launch").Name;

            var keys = new ActionHotkeysWindow(library.Document, _ => null, save: library.Save);
            Edit(keys, () =>
            {
                WpfHost.ChooseMenu(personalTemplate ? keys.TemplateButton : keys.BuiltinButton, choice);
                WpfHost.TypeKeyCombo(keys.HotkeyBox, "Ctrl+Alt+F9");
                Configure(keys.TemplateSettings, directory.FullName, "hotkey");
                Click(keys.SaveButton);
            });

            var gestures = new ActionGesturesWindow(library.Document, commit: library.Save);
            Edit(gestures, () =>
            {
                Click(gestures.AddRuleButton);
                gestures.ShapePicker.SelectedValue = "right";
                WpfHost.ChooseMenu(gestures.ChooseActionButton, menu, choice);
                Configure(gestures.TemplateSettings, directory.FullName, "gesture");
                gestures.ParameterBox.Text = "gesture input";
                gestures.DelayBox.Text = "15";
                gestures.BlockBox.IsChecked = true;
                gestures.SearchBox.Text = "no matching gesture";
                gestures.SearchBox.Clear();
                gestures.BlockBox.IsChecked = false;
                Assert.Equal("15", gestures.DelayBox.Text);
                Click(gestures.SaveButton);
            });

            var panel = new ActionPanelWindow(library.Document, groupId: group.Id, save: library.Save);
            Edit(panel, () =>
            {
                var add = WpfHost.Descendants(panel).OfType<Button>().Single(button => button.IsVisible &&
                    AutomationProperties.GetName(button) == Strings.Get("Panel_AddTile") && AutomationProperties.GetHelpText(button) == group.Name);
                WpfHost.ChooseMenu(add, menu, choice);
                Configure(panel.TemplateSettings, directory.FullName, "panel");
                panel.TitleBox.Text = "Run tile";
                Click(panel.SaveButton);
            });

            var saved = new ActionLibrary(path).Document;
            Assert.Empty(saved.Actions);
            Assert.Empty(((BuiltinActionCall)Assert.Single(saved.Templates).Definition.Content).Parameters);
            foreach (var content in new[] { saved.HotkeyTriggers.Single().Snapshot!.Content,
                saved.GestureRules.Single().Snapshot!.Content, saved.PanelLocations.Single().Template! })
            {
                var call = Assert.IsAssignableFrom<ActionTemplateCall>(content);
                Assert.Equal(!personalTemplate, call is BuiltinActionCall);
                Assert.Equal(personalTemplate ? preset.Key : "launch", call.Key);
            }

            TriggerSavedEntries(saved, directory.FullName);
            Assert.Equal(new[] { "hotkey", "gesture", "panel" }, File.ReadAllLines(Path.Combine(directory.FullName, "receipt.txt")));
        }
        finally { directory.Delete(true); }
    });

    [Theory]
    [InlineData("hotkey")]
    [InlineData("gesture")]
    [InlineData("panel")]
    public void Saving_reveals_an_invalid_setting_on_another_entry_and_allows_retry(string entry) => host.Invoke(() =>
    {
        ActionDefinition Keys() => new() { Name = "Keys", Content = new BuiltinActionCall { Key = "keys" } };
        var document = new ActionLibraryDocument
        {
            HotkeyTriggers = [new() { Snapshot = Keys(), Hotkey = "Alt+J" }, new() { Snapshot = Keys(), Hotkey = "Alt+K" }],
            GestureShapes = [new() { Id = "right", Path = "R" }, new() { Id = "down", Path = "D" }],
            GestureRules = [new() { Snapshot = Keys(), ShapeId = "right" }, new() { Snapshot = Keys(), ShapeId = "down" }],
            PanelLocations = [new() { Template = new BuiltinActionCall { Key = "keys" } }, new() { Template = new BuiltinActionCall { Key = "keys" } }]
        };
        ActionLibraryDocument? saved = null;
        Window editor = entry switch
        {
            "hotkey" => new ActionHotkeysWindow(document, _ => null, save: draft => saved = draft),
            "gesture" => new ActionGesturesWindow(document, commit: draft => saved = draft),
            _ => new ActionPanelWindow(document, locationId: document.PanelLocations[0].Id, save: draft => saved = draft)
        };
        var settings = (TemplateSettingsEditor)editor.FindName("TemplateSettings");
        TextBox Delay() => settings.Children.OfType<WorkflowSettingsEditor>().Single().Children.OfType<TextBox>()
            .Single(box => AutomationProperties.GetName(box) == Strings.Get("Flow_StartupAfterDelay"));
        var save = (Button)editor.FindName("SaveButton");
        int warnings = 0;
        Assert.True(WpfHost.DriveModal(editor, _ =>
        {
            Delay().Text = "invalid";
            if (editor is ActionPanelWindow panel) panel.FocusLocation(null, document.PanelLocations[1].Id);
            else ((System.Windows.Controls.ListBox)editor.FindName("RuleList")).SelectedIndex = 1;
            Assert.Equal("0", Delay().Text);
            Click(save);
            Assert.Null(saved);
            Assert.Equal(1, warnings);
            Assert.Equal("invalid", Delay().Text);
            Delay().Text = "10";
            Click(save);
        }, TimeSpan.FromSeconds(10), dialog => { warnings++; Click(dialog.OkBtn); }));
        Assert.NotNull(saved);
    });

    private static ActionFlowHost ReceiptHost(ActionInvocation invocation, string directory, string? expectedText = null)
    {
        var launcher = new ActionLauncher(Environment.ProcessPath!, info =>
        {
            Assert.Equal(Path.Combine(Environment.SystemDirectory, "cmd.exe"), info.FileName);
            Assert.Equal(directory, info.WorkingDirectory);
            Assert.Equal($"/d /c echo {expectedText ?? invocation.Source.ToString().ToLowerInvariant()}>>receipt.txt", info.Arguments);
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            using var process = Process.Start(info)!;
            Assert.True(process.WaitForExit(5000));
            Assert.Equal(0, process.ExitCode);
        });
        return new() { OpenUrl = _ => Assert.Fail("Unexpected URL"), Launch = launcher.Launch, Invocation = invocation };
    }

    private static void TriggerSavedEntries(ActionLibraryDocument saved, string directory)
    {
        void Run(ActionDefinition action, ActionLibraryDocument catalog, string argument, ActionInvocation invocation)
        {
            var result = new ActionRuntime().Run(action, ReceiptHost(invocation, directory), catalog, argument);
            Assert.True(result.Completed, result.Failure?.Error);
        }

        var config = new RootConfig();
        var diag = new AppDiagnostics(() => directory);
        var chord = ActionHotkeyChord.Parse("Ctrl+Alt+F9")!.Value;
        var bindings = new ActionHotkeyBindings((_, _) => true, _ => true);
        bindings.Update([chord]);
        var hotkeys = new HotkeyManager(() => config, () => 0, diag, new(() => config, () => directory, diag), bindings)
        {
            ActionCatalog = () => saved, ActionContext = () => (0, ""),
            RunActionHotkeys = (matches, _) =>
            {
                var selection = Assert.Single(matches);
                Run(selection.Action, selection.Document, selection.Trigger.InputParameter, new(ActionEntrySource.Hotkey, selection.Trigger.Id));
            }
        };
        var hook = typeof(HotkeyManager).GetMethod("HotkeyHook", BindingFlags.NonPublic | BindingFlags.Instance)!;
        hook.Invoke(hotkeys, [IntPtr.Zero, Clockwork.Native.HotKey.WM_HOTKEY, new IntPtr(bindings.Registered.Single().Key),
            new IntPtr((long)chord.Key << 16 | chord.Modifiers), false]);

        var coordinator = new GestureCoordinator(() => config, () => { }, diag)
        {
            ActionCatalog = () => saved,
            RunLibraryGesture = (selection, _) =>
            {
                Assert.Equal("gesture input", selection.Rule.InputParameter);
                Assert.Equal(15, selection.Rule.DelayMs);
                Run(selection.Action!, selection.Document, selection.Rule.InputParameter, new(ActionEntrySource.Gesture, selection.Rule.Id));
            }
        };
        coordinator.RefreshRoutes();
        var stroke = new GestureGate(coordinator.CaptureRoutes);
        stroke.OnRightDown(0, 0);
        stroke.OnMove(100, 0);
        Assert.Equal(PressVerdict.Fire, stroke.OnRightUp());
        stroke.FinalMatch!.Run!(default);

        ClickRuntimeTile(saved, "Run tile", selection =>
            Run(selection.Action, selection.Document, selection.Location.InputParameter, new(ActionEntrySource.Panel, selection.Location.Id)));
    }

    private static void ClickRuntimeTile(ActionLibraryDocument saved, string title, Action<ActionPanelSelection> run)
    {
        var pages = ActionPanelBuilder.Build(() => saved, "", 0, _ => true,
            (selection, _) => run(selection),
            _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>());
        var quick = new QuickPanelWindow(pages) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try
        {
            quick.Show();
            quick.UpdateLayout();
            Click(WpfHost.Descendants(quick).OfType<Button>().Single(button => AutomationProperties.GetName(button) == title));
        }
        finally { quick.Close(); }
    }
}
