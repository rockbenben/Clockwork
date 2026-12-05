using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using MenuItem = System.Windows.Controls.MenuItem;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;
using FlowDirection = System.Windows.FlowDirection;
using Point = System.Windows.Point;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionDataWindowTests(WpfHost host)
{
    private sealed class Scope : IDisposable
    {
        internal string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "cw-action-data-ui-" + Guid.NewGuid().ToString("N"));
        internal string PathName => Path.Combine(DirectoryPath, ActionStateValues.FileName);
        internal ActionStateValues Values { get; } = new();
        internal Scope() { Directory.CreateDirectory(DirectoryPath); Values.Load(PathName); Values.Set("a", "$var:n", "6"); Values.Set("other", "secret", "other"); Values.Set(null, "secret", "global"); }
        public void Dispose() { Values.Retire(); foreach (string file in Directory.GetFiles(DirectoryPath)) File.Delete(file); Directory.Delete(DirectoryPath); }
    }
    private static ActionDataWindow Quiet(ActionDataWindow window) { window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; return window; }
    private static TextBox Data(ActionDataWindow window) => (TextBox)window.FindName("DataText");
    private static void Click(Window window, string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    private static void ConfirmLater(BrandDialog dialog)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal, dialog.Dispatcher) { Interval = TimeSpan.FromMilliseconds(750) };
        var guard = new DispatcherTimer(DispatcherPriority.Normal, dialog.Dispatcher) { Interval = TimeSpan.FromSeconds(8) };
        timer.Tick += (_, _) => { timer.Stop(); Click(dialog, "YesBtn"); };
        guard.Tick += (_, _) => { guard.Stop(); dialog.Close(); };
        dialog.Closed += (_, _) => { timer.Stop(); guard.Stop(); }; guard.Start(); timer.Start();
    }
    [Fact]
    public void View_is_readonly_action_scoped_and_refreshes_the_current_cache() => host.Invoke(() =>
    {
        using var scope = new Scope(); var window = Quiet(new("action", "a", scope.Values, _ => throw new InvalidOperationException(), () => false));
        try
        {
            window.Show(); Assert.Contains("[a]", ((TextBlock)window.FindName("ActionName")).Text); Assert.True(Data(window).IsReadOnly); Assert.Equal(FlowDirection.LeftToRight, Data(window).FlowDirection);
            using (var json = JsonDocument.Parse(Data(window).Text)) { Assert.Single(json.RootElement.EnumerateObject()); Assert.Equal("6", json.RootElement.GetProperty("$var:n").GetString()); }
            Assert.DoesNotContain("secret", Data(window).Text); scope.Values.Set("a", "message", "中文\n$=raw"); Click(window, "RefreshButton");
            using var changed = JsonDocument.Parse(Data(window).Text); Assert.Equal("中文\n$=raw", changed.RootElement.GetProperty("message").GetString());
        }
        finally { window.Close(); }
    });
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Delete_asks_for_confirmation_and_only_acceptance_clears_the_selected_action(bool accept) => host.Invoke(() =>
    {
        using var scope = new Scope(); var window = Quiet(new("action", "a", scope.Values, _ => { }, () => false)); var previous = BrandDialog.Rehearse; int dialogs = 0;
        BrandDialog.Rehearse = dialog => { dialogs++; if (accept) ConfirmLater(dialog); else Click(dialog, "NoBtn"); };
        try
        {
            window.Show(); Click(window, "DeleteDataButton"); Assert.Equal(1, dialogs);
            Assert.Equal(accept ? null : "6", scope.Values.Get("a", "$var:n")); Assert.Equal("other", scope.Values.Get("other", "secret")); Assert.Equal("global", scope.Values.Get(null, "secret"));
            if (accept) { Assert.Equal("{}", Data(window).Text); Assert.False(((Button)window.FindName("DeleteDataButton")).IsEnabled); var reload = new ActionStateValues(); reload.Load(scope.PathName); try { Assert.Empty(reload.Snapshot("a")); } finally { reload.Retire(); } }
        }
        finally { BrandDialog.Rehearse = previous; window.Close(); }
    });
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Held_shift_opens_the_flushed_file_without_deletion_or_confirmation_and_reports_open_failure(bool fail) => host.Invoke(() =>
    {
        using var scope = new Scope(); string? opened = null; var window = Quiet(new("action", "a", scope.Values, path => { opened = path; if (fail) throw new IOException("file association"); }, () => true)); var previous = BrandDialog.Rehearse; int dialogs = 0;
        BrandDialog.Rehearse = dialog => { dialogs++; Click(dialog, "NoBtn"); };
        try
        {
            window.Show(); Click(window, "DeleteDataButton"); Assert.Equal(0, dialogs); Assert.Equal(scope.PathName, opened); Assert.True(File.Exists(opened)); Assert.Equal("6", scope.Values.Get("a", "$var:n"));
            if (fail) Assert.Contains("file association", ((TextBlock)window.FindName("StatusText")).Text);
        }
        finally { BrandDialog.Rehearse = previous; window.Close(); }
    });
    [Fact]
    public void Failed_delete_preserves_the_view_cache_and_file_and_shows_the_error() => host.Invoke(() =>
    {
        using var scope = new Scope(); scope.Values.Flush(); var bytes = File.ReadAllBytes(scope.PathName); var window = Quiet(new("action", "a", scope.Values, _ => { }, () => false)); var previous = BrandDialog.Rehearse;
        BrandDialog.Rehearse = dialog => ConfirmLater(dialog);
        try
        {
            window.Show(); string old = Data(window).Text;
            using (var locked = new FileStream(scope.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Click(window, "DeleteDataButton");
            Assert.Equal(old, Data(window).Text); Assert.Equal("6", scope.Values.Get("a", "$var:n")); Assert.Equal(bytes, File.ReadAllBytes(scope.PathName)); Assert.NotEmpty(((TextBlock)window.FindName("StatusText")).Text);
        }
        finally { BrandDialog.Rehearse = previous; window.Close(); }
    });
    [Fact]
    public void Retirement_disables_refresh_access_and_keeps_a_late_delete_from_changing_state() => host.Invoke(() =>
    {
        using var scope = new Scope(); var window = Quiet(new("action", "a", scope.Values, _ => { }, () => false));
        try { window.Show(); scope.Values.Retire(); Click(window, "RefreshButton"); Assert.False(((Button)window.FindName("DeleteDataButton")).IsEnabled); Assert.Equal("6", scope.Values.Get("a", "$var:n")); Assert.NotEmpty(((TextBlock)window.FindName("StatusText")).Text); }
        finally { window.Close(); }
    });
    [Theory] [InlineData("de", 820)] [InlineData("ar", 820)] [InlineData("de", 520)] [InlineData("ar", 520)]
    public void Long_localized_hints_leave_a_visible_body_and_footer(string language, int width) => host.Invoke(() =>
    {
        var previous = CultureInfo.CurrentUICulture; CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
        try
        {
            using var scope = new Scope(); var window = Quiet(new(string.Join(" · ", Enumerable.Repeat("action data", 40)), "a", scope.Values, _ => { }, () => false)); window.FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
            try
            {
                window.Show(); window.Width = width; window.Height = window.MaxHeight = 464; window.UpdateLayout();
                foreach (string name in new[] { "RefreshButton", "DeleteDataButton", "CloseButton" }) { var button = (Button)window.FindName(name); var p = button.TranslatePoint(new Point(), window); Assert.InRange(p.Y + button.ActualHeight, 1, window.ActualHeight); Assert.InRange(p.X, 0, window.ActualWidth - button.ActualWidth); }
                Assert.True(Data(window).ActualHeight > 40, $"body={Data(window).ActualHeight}"); Assert.Equal(FlowDirection.LeftToRight, ((TextBox)window.FindName("FilePath")).FlowDirection);
            }
            finally { window.Close(); }
        }
        finally { CultureInfo.CurrentUICulture = previous; }
    });
    [Fact]
    public void Library_data_entry_uses_saved_identity_and_does_not_save_the_editor_draft() => host.Invoke(() =>
    {
        using var scope = new Scope(); var action = new ActionDefinition { Id = "a", Name = "saved", Content = new UrlOperation { Url = "https://example.com" } }; var library = new ActionLibrary(Path.Combine(scope.DirectoryPath, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
        var calls = new List<string>();
        void ShowData(string id, Window owner) { calls.Add(id); Assert.IsType<ActionLibraryWindow>(owner); }
        var editor = new ActionLibraryWindow(library, _ => { }, _ => null, action.Id, showActionData: ShowData) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try
        {
            editor.Show(); ((TextBox)editor.FindName("NameBox")).Text = "unsaved"; Click(editor, "ActionDataButton"); Assert.Equal("a", Assert.Single(calls)); Assert.Equal("saved", library.Document.Resolve("a").Name);
        }
        finally { editor.Close(); }
        var draft = new ActionLibraryWindow(library, _ => { }, _ => null,
            seed: new() { Name = "New", Content = new UrlOperation() }, showActionData: ShowData);
        try
        {
            Assert.False(((Button)draft.FindName("ActionDataButton")).IsEnabled);
            Click(draft, "ActionDataButton"); Assert.Single(calls);
        }
        finally { draft.Close(); }
    });
    [Fact]
    public void Panel_information_menu_routes_data_without_running_the_action() => host.Invoke(() =>
    {
        int opened = 0; var panel = new QuickPanelWindow([]); var tile = new PanelTile("action", "\uE774", () => throw new InvalidOperationException("run"), false) { OnData = () => opened++ };
        try
        {
            var menu = (System.Windows.Controls.ContextMenu)typeof(QuickPanelWindow).GetMethod("BuildTileMenu", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(panel, [tile])!;
            var info = Assert.IsType<MenuItem>(Assert.Single(menu.Items.Cast<object>())); Assert.Equal(Strings.Get("Action_Information"), info.Header); var data = Assert.IsType<MenuItem>(Assert.Single(info.Items.Cast<object>())); Assert.Equal(Strings.Get("Action_Data"), data.Header); data.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Assert.Equal(1, opened);
        }
        finally { panel.Close(); }
    });
}
