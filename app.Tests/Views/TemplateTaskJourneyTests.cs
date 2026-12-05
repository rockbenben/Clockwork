using System.Windows;
using Clockwork.Core;
using Clockwork.Views;
using ListBox = System.Windows.Controls.ListBox;
using ComboBox = System.Windows.Controls.ComboBox;
using RadioButton = System.Windows.Controls.RadioButton;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class TemplateTaskJourneyTests(WpfHost host)
{
    [Theory]
    [InlineData("zh-CN")]
    [InlineData("de")]
    [InlineData("ar")]
    public void Affected_entry_and_edit_commands_fit_a_short_window(string language) => host.Invoke(() =>
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture.Name;
        Clockwork.I18n.Strings.ApplyCulture(language);
        var doc = new ActionLibraryDocument { StartupTriggers = [new() { Id = "entry" }] };
        var reference = new ActionReference(ActionReferenceKind.Startup, ActionReferenceConfidence.Confirmed, "Project", "entry");
        var window = new ActionReferencesWindow("Project", () => [reference],
            new(() => doc, _ => { }, () => [], _ => null, staged: true), settings: true)
        { ShowActivated = false, ShowInTaskbar = false, Opacity = 0, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = Clockwork.I18n.Strings.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight };
        try
        {
            window.Show();
            window.Width = window.MinWidth;
            window.Height = Math.Min(400, window.ActualHeight);
            window.UpdateLayout();
            var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle).WorkingArea;
            foreach (var control in new FrameworkElement[] { window.SearchBox, window.ReferenceList, window.OpenButton, window.CloseButton })
            {
                Assert.True(control.IsVisible && control.ActualWidth > 0 && control.ActualHeight > 0);
                var rect = control.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(control.RenderSize));
                Assert.InRange(rect.Left, 0, window.ActualWidth);
                Assert.InRange(rect.Right, 0, window.ActualWidth);
                Assert.InRange(rect.Bottom, 0, window.ActualHeight);
                var edge = control.PointToScreen(new System.Windows.Point(control.ActualWidth, control.ActualHeight));
                Assert.InRange(edge.X, screen.Left, screen.Right);
                Assert.InRange(edge.Y, screen.Top, screen.Bottom);
            }
            Assert.True(window.OpenButton.IsEnabled && window.ReferenceList.ActualHeight >= 50);
        }
        finally { window.Close(); Clockwork.I18n.Strings.ApplyCulture(previous); }
    });

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("de")]
    [InlineData("ar")]
    public void Template_manager_commands_and_search_fit_its_minimum_window(string language) => host.Invoke(() =>
    {
        var previous = System.Globalization.CultureInfo.CurrentUICulture.Name;
        Clockwork.I18n.Strings.ApplyCulture(language);
        var window = new TemplateManagerWindow(new()) { ShowActivated = false, ShowInTaskbar = false,
            Opacity = 0, WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = Clockwork.I18n.Strings.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight };
        try
        {
            window.Show();
            var screen = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle).WorkingArea;
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            foreach (FrameworkElement control in new FrameworkElement[] { window.SearchBox, window.PersonalOnly, window.NewPresetButton,
                window.List, window.AddBtn, window.HotkeyBtn, window.EditBtn, window.ReferencesBtn, window.ResetBtn, window.SaveButton })
            {
                Assert.True(control.IsVisible && control.ActualWidth > 0 && control.ActualHeight > 0);
                var bounds = control.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(control.RenderSize));
                Assert.True(bounds.Left >= 0 && bounds.Right <= window.ActualWidth && bounds.Top >= 0 && bounds.Bottom <= window.ActualHeight);
                foreach (var point in new[] { new System.Windows.Point(), new System.Windows.Point(control.ActualWidth, control.ActualHeight) })
                {
                    var pixel = control.PointToScreen(point);
                    Assert.InRange(pixel.X, screen.Left, screen.Right);
                    Assert.InRange(pixel.Y, screen.Top, screen.Bottom);
                }
            }
            Assert.True(window.List.ActualHeight > 44);
        }
        finally { window.Close(); Clockwork.I18n.Strings.ApplyCulture(previous); }
    });

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("de")]
    [InlineData("ar")]
    public void Long_task_form_scrolls_with_save_visible_on_a_short_window(string language) => host.Invoke(() =>
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture.Name;
        Clockwork.I18n.Strings.ApplyCulture(language);
        var window = new ReminderEditorWindow(new Reminder { LibraryAction = new() { Snapshot = new() { Name = "Website", Content = new UrlOperation { Url = "https://example.com" } } } })
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try
        {
            window.Show(); window.Height = window.MaxHeight = 464; window.UpdateLayout();
            var save = (Button)window.FindName("SaveButton");
            var position = save.TransformToAncestor(window).Transform(new System.Windows.Point());
            Assert.True(position.Y >= 0 && position.Y + save.ActualHeight <= window.ActualHeight);
            var body = (System.Windows.Controls.ScrollViewer)window.FindName("BodyScroll");
            Assert.True(body.ScrollableHeight > 0);
            var bodyBottom = body.TranslatePoint(new System.Windows.Point(0, body.ActualHeight), window).Y;
            Assert.InRange(position.Y - bodyBottom, 0, 20);
        }
        finally { window.Close(); Clockwork.I18n.Strings.ApplyCulture(culture); }
    });

    [Fact]
    public void Filtering_templates_keeps_the_correct_definition_and_disables_empty_results() => host.Invoke(() =>
    {
        var window = new TemplateManagerWindow(new(), "focus")
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try
        {
            window.Show();
            var list = (ListBox)window.FindName("List");
            var search = (TextBox)window.FindName("SearchBox");
            search.Text = ActionTemplates.BuiltIn("focus").Name;
            var selected = list.SelectedItem!;
            var view = (ActionTemplates.Template)selected.GetType().GetProperty("View")!.GetValue(selected)!;
            Assert.Equal("focus", view.Key);
            search.Text = "no-such-template-6d3f283e";
            Assert.Empty(list.Items.Cast<object>());
            Assert.False(((Button)window.FindName("AddBtn")).IsEnabled);
            Assert.False(((Button)window.FindName("EditBtn")).IsEnabled);
            System.Windows.Input.ApplicationCommands.Find.Execute(null, search);
            Assert.Equal(search.Text, search.SelectedText);
            var escape = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window)!, 0, System.Windows.Input.Key.Escape)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            search.RaiseEvent(escape);
            Assert.True(escape.Handled);
            Assert.Empty(search.Text);
            Assert.True(window.IsVisible);
            Assert.Equal(ActionTemplates.Presets(new()).Count(), list.Items.Count);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Window_keys_template_edits_process_and_delay_and_records_a_shortcut() => host.Invoke(() =>
    {
        var template = ActionTemplates.BuiltIn("windowKeys");
        Assert.IsType<WindowOperation>(template.Content).ReadyDelaySeconds = 1;
        WindowOperation? trial = null;
        var window = new ActionTemplateEditorWindow(template, new(), traceRunner: (action, _, trace) =>
        {
            trial = Assert.IsType<WindowOperation>(action.Content);
            return Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []) { Trace = trace });
        })
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        try
        {
            window.Show();
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("BodyButton")).Visibility);
            var basic = (BasicOperationEditor)window.FindName("BasicEditor");
            var process = basic.Children.OfType<System.Windows.Controls.DockPanel>().Single().Children.OfType<TextBox>().Single();
            process.Text = "Weixin";
            var delay = basic.Children.OfType<TextBox>().Single(field =>
                System.Windows.Automation.AutomationProperties.GetName(field) == Clockwork.I18n.Strings.Get("Flow_BasicWindowReadyDelayMs"));
            Assert.Equal("1000", delay.Text);
            delay.Text = "275";
            var fields = basic.Children.OfType<System.Windows.Controls.StackPanel>().Single().Children.OfType<TextBox>();
            var title = fields.Single(field => System.Windows.Automation.AutomationProperties.GetName(field) == Clockwork.I18n.Strings.Get("Flow_WindowTitleContains"));
            title.Text = "Inbox";
            var keys = fields.Single(field => System.Windows.Automation.AutomationProperties.GetName(field) == Clockwork.I18n.Strings.Get("Flow_KeyInputKeys"));
            var press = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice,
                PresentationSource.FromVisual(window)!, 0, System.Windows.Input.Key.F5)
                { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
            keys.RaiseEvent(press);
            Assert.True(press.Handled);
            Assert.True(window.RunButton.IsVisible);
            window.RunButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var result = Assert.IsType<WindowOperation>(trial);
            Assert.NotSame(window.Definition.Content, result);
            Assert.Equal("Weixin", result.Process);
            Assert.Equal("Inbox", result.TitleContains);
            Assert.Equal("F5", result.KeyCombo);
            Assert.Equal(275L, result.ReadyDelayMs);
            Assert.Equal(0, result.ReadyDelaySeconds);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Automatic_task_name_tracks_target_changes_without_overwriting_custom_text() => host.Invoke(() =>
    {
        var a = new ActionDefinition { Name = "First", Content = new UrlOperation { Url = "https://example.com/a" } };
        var b = new ActionDefinition { Name = "Second", Content = new UrlOperation { Url = "https://example.com/b" } };
        var window = new ReminderEditorWindow(ReminderEditorWindow.NewReminderSeed(), actions: new() { Actions = [a, b] });
        try
        {
            var picker = (ComboBox)window.FindName("LibraryActionPicker");
            var message = (TextBox)window.FindName("TaskNameBox");
            ((RadioButton)window.FindName("ActLibrary")).IsChecked = true;
            Assert.Equal("First", message.Text);
            picker.SelectedValue = b.Id;
            Assert.Equal("Second", message.Text);
            message.Text = "My own task";
            picker.SelectedValue = a.Id;
            Assert.Equal("My own task", message.Text);
        }
        finally { window.Close(); }
    });
}

