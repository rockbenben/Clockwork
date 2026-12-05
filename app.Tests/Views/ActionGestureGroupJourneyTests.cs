using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using TabControl = System.Windows.Controls.TabControl;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionGestureGroupJourneyTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
        .Invoke(window, [window, new RoutedEventArgs()]);
    private static ActionLibraryDocument Sample() => new() { Actions = [
        new() { Name = "First", Content = new UrlOperation { Url = "https://example.com/first" } },
        new() { Name = "Chosen", Content = new UrlOperation { Url = "https://example.com/chosen" } },
    ] };

    [Fact]
    public void Each_new_rule_starts_unassigned_and_reports_a_conflicting_action() => host.Invoke(() =>
    {
        var source = Sample(); var editor = new ActionGesturesWindow(source, actionId: source.Actions[1].Id);
        try
        {
            Assert.True(Field<Button>(editor, "AddRuleButton").IsEnabled);
            Assert.False(Field<Button>(editor, "DeleteRuleButton").IsEnabled);
            Invoke(editor, "AddRule");
            Assert.Equal(0, Field<TabControl>(editor, "Tabs").SelectedIndex);
            Assert.Empty(editor.Document.GestureShapes);
            Assert.False(Field<Button>(editor, "ChooseActionButton").IsEnabled);
            editor.BeginRuleStroke(new(12, 12)); editor.EndStroke(new(130, 12));
            Assert.Single(editor.Document.GestureShapes);
            Assert.Equal(source.Actions[1].Name, Field<Button>(editor, "ChooseActionButton").Content);
            Assert.True(Field<Button>(editor, "ChooseActionButton").IsEnabled);
            Invoke(editor, "AddShape");
            Field<TextBox>(editor, "SearchBox").Text = "no matching rule";
            Invoke(editor, "AddRule");
            Assert.Empty(Field<TextBox>(editor, "SearchBox").Text);
            Assert.Null(Field<ComboBox>(editor, "ShapePicker").SelectedItem);
            editor.BeginRuleStroke(new(12, 12)); editor.EndStroke(new(130, 12));
            Assert.Contains(source.Actions[1].Name, Field<System.Windows.Controls.TextBlock>(editor, "RuleFeedback").Text);
            Assert.False(Field<Button>(editor, "ChooseActionButton").IsEnabled);
            editor.BeginRuleStroke(new(12, 12)); editor.EndStroke(new(12, 130));
            Assert.Equal("↓", Field<System.Windows.Controls.TextBlock>(editor, "RuleArrows").Text);
            Assert.Equal(2, Field<ListBox>(editor, "RuleList").Items.Count);
            Assert.Empty(source.GestureShapes); Assert.Empty(source.GestureRules);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Shared_scene_gesture_and_panel_group_survive_the_complete_library_save_journey() => host.Invoke(() =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-gesture-group-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        ActionLibraryWindow? window = null;
        try
        {
            string path = Path.Combine(directory, ActionLibrary.FileName);
            var library = new ActionLibrary(path); var source = Sample(); library.Save(source);
            byte[] before = File.ReadAllBytes(path); string chosen = source.Actions[1].Id, sceneId = "", groupId = "";
            window = new ActionLibraryWindow(library, _ => Assert.Fail("editing must not execute actions"), _ => null, actionId: chosen)
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            Exception? failure = null;
            void Configure<T>(string method, Action<T> script, string save) where T : Window
            {
                Exception? childFailure = null;
                window.Dispatcher.BeginInvoke(() =>
                {
                    var child = System.Windows.Application.Current.Windows.OfType<T>().Single(w => w.Owner == window);
                    try { script(child); Assert.True(Field<System.Windows.Controls.TextBlock>(child, "DraftHint").IsVisible); Invoke(child, save); }
                    catch (Exception error) { childFailure = error; child.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Invoke(window, method); Assert.Null(childFailure); Assert.Equal(before, File.ReadAllBytes(path));
            }
            window.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    Configure<ActionGesturesWindow>("ManageGestures", editor =>
                    {
                        Invoke(editor, "AddRule");
                        editor.BeginRuleStroke(new(12, 12)); editor.EndStroke(new(12, 130));
                        Assert.Equal("D", Field<TextBox>(editor, "PathBox").Text);
                        Invoke(editor, "AddScene");
                        Field<TextBox>(editor, "SceneNameBox").Text = "Writing";
                        Field<TextBox>(editor, "ProcessBox").Text = "NOTEPAD.EXE";
                        sceneId = Assert.Single(editor.Document.Scenes).Id;
                        Field<TabControl>(editor, "Tabs").SelectedIndex = 0;
                        Field<ComboBox>(editor, "ScenePicker").SelectedValue = sceneId;
                        Field<ComboBox>(editor, "ScenePicker").RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));
                        Assert.Contains("Writing", Field<ListBox>(editor, "RuleList").SelectedItem.ToString());
                        Field<TextBox>(editor, "ParameterBox").Text = "gesture input";
                    }, "SaveGestures");
                    Configure<ActionPanelWindow>("ManagePanel", editor =>
                    {
                        Assert.Equal(sceneId, Assert.Single(editor.Document.Scenes).Id);
                        Invoke(editor, "AddGroup");
                        Field<TextBox>(editor, "GroupNameBox").Text = "Writing tools";
                        Field<ComboBox>(editor, "ScenePicker").SelectedValue = sceneId;
                        groupId = Assert.Single(editor.Document.PanelGroups).Id;
                        Invoke(editor, "AddLocation");
                        Field<ComboBox>(editor, "GroupPicker").SelectedValue = groupId;
                    }, "SavePanel");
                    Invoke(window, "SaveAction");
                }
                catch (Exception error) { failure = error; window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure);
            var saved = new ActionLibrary(path).Document;
            Assert.Equal("notepad", Assert.Single(saved.Scenes).Process, ignoreCase: true);
            Assert.Equal(sceneId, Assert.Single(saved.PanelGroups).SceneId);
            Assert.Equal(groupId, Assert.Single(saved.PanelLocations).GroupId);
            Assert.Equal(chosen, saved.PanelLocations[0].ActionId);
            var match = new ActionGestureRouter(saved).Resolve("D", "notepad");
            Assert.Equal(chosen, match!.Action!.Id); Assert.Equal("gesture input", match.Rule.InputParameter);
            Assert.Empty(source.Scenes); Assert.Empty(source.PanelGroups); Assert.Empty(source.GestureRules);
        }
        finally { window?.Close(); Directory.Delete(directory, true); }
    });

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("de")]
    [InlineData("ar")]
    public void Short_windows_keep_all_categories_and_the_gesture_canvas_reachable(string language) => host.Invoke(() =>
    {
        string original = System.Globalization.CultureInfo.CurrentUICulture.Name; Strings.ApplyCulture(language);
        try
        {
            var document = Sample();
            var gestures = new ActionGesturesWindow(document, new(new(), () => { }, () => GestureWatchState.Off, () => { }));
            var panel = new ActionPanelWindow(document);
            foreach (var editor in new Window[] { gestures, panel })
            {
                try
                {
                    editor.ShowActivated = false; editor.WindowStartupLocation = WindowStartupLocation.Manual;
                    editor.Left = editor.Top = -10000;
                    editor.FlowDirection = language == "ar" ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight;
                    editor.Show(); editor.Width = 820; editor.Height = editor.MaxHeight = 464;
                    Field<System.Windows.Controls.TextBlock>(editor, "DraftHint").Visibility = Visibility.Visible;
                    foreach (string method in editor == gestures ? new[] { "AddShape", "AddScene", "AddRule" } : new[] { "AddGroup", "AddScene" })
                    {
                        Invoke(editor, method); editor.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle); editor.UpdateLayout();
                        Assert.All(Field<TabControl>(editor, "Tabs").Items.Cast<System.Windows.Controls.TabItem>(), tab => Assert.True(tab.IsVisible));
                        foreach (string name in new[] { "SaveButton", "DraftHint" })
                        {
                            var element = Field<FrameworkElement>(editor, name);
                            var bounds = element.TransformToAncestor(editor).TransformBounds(new System.Windows.Rect(element.RenderSize));
                            Assert.True(element.IsVisible && bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= editor.ActualWidth && bounds.Bottom <= editor.ActualHeight,
                                $"{language}/{editor.GetType().Name}/{method}/{name}: {bounds} outside {editor.RenderSize}");
                        }
                        if (method == "AddShape")
                        {
                            var canvas = Field<FrameworkElement>(editor, "GestureCanvas");
                            var scroll = Field<System.Windows.Controls.ScrollViewer>(editor, "ShapeScroll");
                            Assert.True(canvas.ActualHeight >= 40);
                            Assert.True(canvas.TranslatePoint(new(0, canvas.ActualHeight), scroll).Y <= scroll.ActualHeight + 1);
                        }
                    }
                }
                finally { editor.Close(); }
            }
        }
        finally { Strings.ApplyCulture(original); }
    });
}
