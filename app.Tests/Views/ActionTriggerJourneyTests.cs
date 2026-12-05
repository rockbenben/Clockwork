using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionTriggerJourneyTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType()
        .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static IEnumerable<Button> ButtonsIn(DependencyObject element)
    {
        if (element is Button button) yield return button;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(element); i++)
            foreach (var child in ButtonsIn(System.Windows.Media.VisualTreeHelper.GetChild(element, i))) yield return child;
    }
    // The panel manager moved 「新增磁贴」 into each group header (there is no page-level
    // AddButton any more); the other two editors keep one page-level creation button.
    private static IEnumerable<Button> CreationButtons(Window window) => window is ActionPanelWindow
        ? ButtonsIn(Field<FrameworkElement>(window, "GroupList"))
            .Where(button => System.Windows.Automation.AutomationProperties.GetName(button) == Strings.Get("Panel_AddTile"))
        : [Field<Button>(window, "AddButton")];
    private static ActionLibraryDocument Sample() => new() { Actions = [
        new() { Name = "First", Content = new UrlOperation { Url = "https://example.com/first" } },
        new() { Name = "Chosen", Content = new UrlOperation { Url = "https://example.com/chosen" } },
    ] };

    [Fact]
    public void Contextual_managers_select_existing_references_and_new_entries_keep_the_chosen_action() => host.Invoke(() =>
    {
        var document = Sample(); string chosen = document.Actions[1].Id;
        document.Scenes.Add(new() { Name = "Editor", Process = "notepad" });
        document.HotkeyTriggers = [new() { ActionId = document.Actions[0].Id, Hotkey = "Ctrl+Alt+F8" },
            new() { ActionId = chosen, Hotkey = "Ctrl+Alt+F9", SceneId = document.Scenes[0].Id }];
        document.StartupTriggers = [new() { ActionId = document.Actions[0].Id }, new() { ActionId = chosen }];
        using var windows = new WindowScope();
        var hotkeys = windows.Add(new ActionHotkeysWindow(document, _ => null, actionId: chosen));
        Assert.Equal(chosen, Field<ComboBox>(hotkeys, "ActionPicker").SelectedValue);
        Assert.Equal(document.Scenes[0].Id, Field<ComboBox>(hotkeys, "SceneFilter").SelectedValue);
        Invoke(hotkeys, "AddRule");
        Assert.Equal(chosen, hotkeys.Document.HotkeyTriggers[^1].ActionId);
        Assert.Equal(document.Scenes[0].Id, hotkeys.Document.HotkeyTriggers[^1].SceneId);
        var startup = windows.Add(new ActionStartupWindow(document, actionId: chosen));
        Assert.Equal(chosen, Field<ComboBox>(startup, "ActionPicker").SelectedValue);
        Invoke(startup, "AddStartup");
        Assert.Equal(chosen, Field<ComboBox>(startup, "ActionPicker").SelectedValue);
        Assert.Equal("0", Field<TextBox>(startup, "DelayBox").Text);
        Assert.Equal(2, document.StartupTriggers.Count);
        Assert.Equal(2, document.HotkeyTriggers.Count);
    });

    private sealed class WindowScope : IDisposable
    {
        private readonly List<Window> _windows = [];
        public T Add<T>(T window) where T : Window { _windows.Add(window); return window; }
        public void Dispose() { foreach (var window in _windows) window.Close(); }
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("de")]
    [InlineData("ar")]
    public void Compact_trigger_editors_keep_creation_and_confirmation_reachable_in_both_empty_and_filled_states(string language) => host.Invoke(() =>
    {
        string originalCulture = System.Globalization.CultureInfo.CurrentUICulture.Name;
        Strings.ApplyCulture(language);
        try
        {
            var document = Sample(); string chosen = document.Actions[1].Id;
            // 空态提示只存在于「整页一个列表」的两个编辑器；面板管理器在 d33dbe3 之后
            // 把空态表现成每个分组各自空着的板，没有整页 EmptyHint。
            foreach (var (window, add, empty) in new (Window, string, string?)[] {
                (new ActionHotkeysWindow(document, _ => null, actionId: chosen), "AddRule", "EmptyHint"),
                (new ActionStartupWindow(document, actionId: chosen), "AddStartup", "EmptyHint"),
                (new ActionPanelWindow(document, actionId: chosen), "AddLocation", null),
            })
            {
                try
                {
                    window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual;
                    window.Left = window.Top = -10000;
                    window.FlowDirection = language == "ar" ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
                    window.Show(); window.Width = 820; window.Height = window.MaxHeight = 464;
                    Field<TextBlock>(window, "DraftHint").Visibility = Visibility.Visible;
                    for (int state = 0; state < 2; state++)
                    {
                        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); window.UpdateLayout();
                        if (empty != null) Assert.Equal(state == 0, Field<TextBlock>(window, empty).IsVisible);
                        var reachable = new List<FrameworkElement>(CreationButtons(window))
                        {
                            Field<FrameworkElement>(window, "SaveButton"),
                            Field<FrameworkElement>(window, "DraftHint"),
                        };
                        foreach (var element in reachable)
                        {
                            var bounds = element.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(element.RenderSize));
                            Assert.True(element.IsVisible && bounds.Left >= 0 && bounds.Top >= 0
                                && bounds.Right <= window.ActualWidth && bounds.Bottom <= window.ActualHeight,
                                $"{language}/{window.GetType().Name}/{state}/{element.Name}: {bounds} outside {window.RenderSize}");
                        }
                        if (state == 0) Invoke(window, add);
                    }
                    Assert.Equal(chosen, Field<ComboBox>(window, "ActionPicker").SelectedValue);
                }
                finally { window.Close(); }
            }
        }
        finally { Strings.ApplyCulture(originalCulture); }
    });

    [Fact]
    public void Library_shortcut_startup_and_panel_edits_remain_drafts_until_the_library_is_saved() => host.Invoke(() =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-trigger-journey-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        ActionLibraryWindow? libraryWindow = null;
        try
        {
            string path = Path.Combine(directory, ActionLibrary.FileName);
            var library = new ActionLibrary(path); var original = Sample(); library.Save(original);
            byte[] before = File.ReadAllBytes(path); string chosen = original.Actions[1].Id;
            libraryWindow = new ActionLibraryWindow(library, _ => Assert.Fail("configuration must not run actions"), _ => null, actionId: chosen)
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            Exception? failure = null;
            void Configure<T>(string open, Action<T> edit, string save) where T : Window
            {
                Exception? childFailure = null;
                libraryWindow.Dispatcher.BeginInvoke(() =>
                {
                    var child = System.Windows.Application.Current.Windows.OfType<T>().Single(w => w.Owner == libraryWindow);
                    try { edit(child); Assert.True(Field<TextBlock>(child, "DraftHint").IsVisible); Invoke(child, save); }
                    catch (Exception error) { childFailure = error; child.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Invoke(libraryWindow, open);
                Assert.Null(childFailure);
                Assert.Equal(before, File.ReadAllBytes(path));
            }
            libraryWindow.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    Configure<ActionHotkeysWindow>("ManageHotkeys", window =>
                    {
                        Invoke(window, "AddRule");
                        Assert.Equal(chosen, Field<ComboBox>(window, "ActionPicker").SelectedValue);
                        // Recording itself is covered by the key-capture tests and the native UI journey.
                        WpfHost.TypeKeyCombo((TextBox)window.FindName("HotkeyBox"), "Ctrl+Alt+F9");
                        Field<TextBox>(window, "ParameterBox").Text = "  shortcut input  ";
                    }, "SaveRules");
                    Configure<ActionStartupWindow>("ManageStartup", window =>
                    {
                        Invoke(window, "AddStartup"); Field<TextBox>(window, "DelayBox").Text = "1500";
                        Field<TextBox>(window, "AfterDelayBox").Text = "300";
                        Field<TextBox>(window, "ParameterBox").Text = "startup input";
                    }, "SaveStartup");
                    Configure<ActionPanelWindow>("ManagePanel", window =>
                    {
                        Invoke(window, "AddLocation"); Field<TextBox>(window, "TitleBox").Text = "My panel entry";
                        Field<TextBox>(window, "ParameterBox").Text = "panel input";
                    }, "SavePanel");
                    foreach (string name in new[] { "HotkeySummary", "StartupSummary", "PanelSummary" })
                        Assert.Contains("1", Field<TextBlock>(libraryWindow, name).Text);
                    Invoke(libraryWindow, "SaveAction");
                }
                catch (Exception error) { failure = error; libraryWindow.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(libraryWindow.ShowDialog()); Assert.Null(failure);
            var saved = new ActionLibrary(path).Document;
            Assert.Equal(chosen, Assert.Single(saved.HotkeyTriggers).ActionId);
            Assert.Equal("  shortcut input  ", saved.HotkeyTriggers[0].InputParameter);
            Assert.Equal(chosen, Assert.Single(saved.StartupTriggers).ActionId);
            Assert.Equal(1500, saved.StartupTriggers[0].DelayMs);
            Assert.Equal(300, saved.StartupTriggers[0].AfterDelayMs);
            Assert.Equal(chosen, Assert.Single(saved.PanelLocations).ActionId);
            Assert.Equal("My panel entry", saved.PanelLocations[0].Label);
            Assert.Empty(original.HotkeyTriggers); Assert.Empty(original.StartupTriggers); Assert.Empty(original.PanelLocations);
        }
        finally { libraryWindow?.Close(); Directory.Delete(directory, true); }
    });
}
