using System.Windows;
using System.Windows.Interop;
using Clockwork.Core;
using Clockwork.Native;
using System.Windows.Automation;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using Point = System.Windows.Point;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class KeyboardAssistantWindowTests(WpfHost host)
{
    [Fact]
    public void Normal_window_opening_keeps_the_footer_in_the_monitor_work_area()
    {
        host.Invoke(() => {
            var owner = new Window { Width = 600, Height = 400, ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.CenterScreen };
            var dialog = new KeyboardAssistantWindow(new(), _ => true) { ShowActivated = false };
            try {
                owner.Show(); dialog.Owner = owner; dialog.Show(); dialog.UpdateLayout();
                var button = (Button)dialog.FindName("SaveButton");
                Assert.True(button.ActualHeight > 0);
                var area = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(dialog).Handle).WorkingArea;
                foreach (var point in new[] { new Point(), new Point(button.ActualWidth, button.ActualHeight) }) {
                    var corner = button.PointToScreen(point);
                    Assert.InRange(corner.X, area.Left, area.Right);
                    Assert.InRange(corner.Y, area.Top, area.Bottom);
                }
            } finally { dialog.Close(); owner.Close(); }
        });
    }

    [Theory]
    [InlineData("go2 ", true, false, true)]
    [InlineData("first GO2 ", true, false, true)]
    [InlineData("xgo2 ", true, false, false)]
    [InlineData("_go2 ", true, false, false)]
    [InlineData("go2 ", false, false, false)]
    [InlineData("go2 ", true, true, false)]
    public async Task Expansion_only_accepts_the_verified_word_at_an_editable_caret(string value, bool caret, bool readOnly, bool expected)
    {
        Window? window = null;
        nint handle = 0;
        host.Invoke(() => {
            var edit = new TextBox { Text = value, IsReadOnly = readOnly };
            System.Windows.Automation.AutomationProperties.SetAutomationId(edit, "abbreviation-test");
            window = new Window { Content = edit, Width = 250, Height = 120, Left = -10000, Top = -10000,
                ShowInTaskbar = false, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            window.Show(); window.UpdateLayout();
            edit.Select(caret ? value.Length : 0, caret ? 0 : value.Length);
            handle = new WindowInteropHelper(window).Handle;
        });
        try {
            bool found = await Task.Run(() => {
                var control = AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.AutomationIdProperty, "abbreviation-test"));
                return KeyboardAssistantActions.MatchesAbbreviation(control, (uint)Environment.ProcessId, "go2 ");
            });
            Assert.Equal(expected, found);
        } finally { host.Invoke(() => window?.Close()); }
    }

    [Theory]
    [InlineData(true)][InlineData(false)]
    public void Each_keyboard_editor_updates_only_its_own_settings(bool legacy) => host.Invoke(() => {
        var original = new KeyboardAssistantSettings { DoubleEscape = true, Abbreviation = "go", Expansion = "original" };
        var config = RootConfig.Default();
        config.Settings.KeyboardAssistant = original;
        var main = new MainWindow(config, () => { }) { AllowClose = true, ShowActivated = false };
        Assert.True(WpfHost.DriveModal(main, queue => {
            main.Tabs.SelectedItem = main.TabSettings;
            Assert.Equal(Visibility.Visible, main.LegacyBindingsButton.Visibility);
            queue(() => {
                var editor = Assert.Single(main.OwnedWindows.OfType<KeyboardAssistantWindow>());
                Assert.Equal(legacy, editor.Legacy.IsVisible);
                Assert.Equal(!legacy, editor.Expansions.IsVisible);
                if (legacy) editor.Release.IsChecked = false;
                else Assert.Single(editor.Entries).Text = "updated";
                editor.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            });
            var button = legacy ? main.LegacyBindingsButton : main.TextExpansionButton;
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var saved = Assert.IsType<KeyboardAssistantSettings>(config.Settings.KeyboardAssistant);
            Assert.Equal(!legacy, saved.DoubleEscape);
            Assert.Equal(legacy ? "original" : "updated", Assert.Single(saved.ExpansionRules).Text);
            Assert.Equal(legacy ? Visibility.Collapsed : Visibility.Visible, main.LegacyBindingsButton.Visibility);
            main.DialogResult = true;
        }, TimeSpan.FromSeconds(10)));
    });

    [Fact]
    public void Duplicate_abbreviation_marks_the_second_row_and_saves_the_correction() => host.Invoke(() => {
        KeyboardAssistantSettings? saved = null;
        var editor = new KeyboardAssistantWindow(new() { Replacements = [new("ab", "1"), new("cd", "2")] },
            value => { saved = value; return true; });
        Assert.True(WpfHost.DriveModal(editor, queue => {
            editor.AddButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var row = (FrameworkElement)editor.Rules.ItemContainerGenerator.ContainerFromIndex(2);
            var word = (TextBox)editor.Rules.ItemTemplate.FindName("WordBox", row);
            var replacement = (TextBox)editor.Rules.ItemTemplate.FindName("ReplacementBox", row);
            var message = (System.Windows.Controls.TextBlock)editor.Rules.ItemTemplate.FindName("RowError", row);
            word.Text = "AB"; replacement.Text = "3";
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Null(saved);
            Assert.Equal(Clockwork.I18n.Strings.Lf("Assist_DuplicateAbbreviation", "AB"), message.Text);
            Assert.True(word.IsKeyboardFocused);
            word.Text = "ef";
            Assert.Empty(message.Text);
            editor.SaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, TimeSpan.FromSeconds(8)));
        Assert.Equal(new[] { "ab", "cd", "ef" }, saved!.Replacements!.Select(item => item.Abbreviation));
    });

    [Theory]
    [InlineData(true)][InlineData(false)]
    public void Modal_editor_only_commits_on_save(bool save)
    {
        host.Invoke(() => {
            KeyboardAssistantSettings? saved = null;
            var window = new KeyboardAssistantWindow(new() { Abbreviation = "demo", Expansion = "A\r\nB" },
                value => { saved = value; return true; }) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.CenterScreen };
            bool? verdict = WpfHost.DriveModal(window, queue => queue(() => {
                var button = (Button)window.FindName("SaveButton");
                window.Height = 390; window.UpdateLayout();
                Assert.InRange(button.TranslatePoint(new Point(0, button.ActualHeight), window).Y, 1, window.ActualHeight);
                Assert.Equal("A\r\nB", Assert.Single(window.Entries).Text);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("Legacy")).Visibility);
                ((Button)window.FindName("AddButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var rules = (System.Windows.Controls.ItemsControl)window.FindName("Rules");
                rules.UpdateLayout();
                var row = (FrameworkElement)rules.ItemContainerGenerator.ContainerFromIndex(1);
                ((TextBox)rules.ItemTemplate.FindName("WordBox", row)).Text = "two";
                ((TextBox)rules.ItemTemplate.FindName("ReplacementBox", row)).Text = "second";
                if (save) button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                else window.DialogResult = false;
            }), TimeSpan.FromSeconds(5));
            Assert.Equal(save, verdict);
            if (save) {
                Assert.NotNull(saved); Assert.False(saved.CapsLayer); Assert.Empty(saved.Abbreviation);
                Assert.Equal(new[] { new KeyboardExpansion("demo", "A\r\nB"), new("two", "second") }, saved.Replacements);
            }
            else Assert.Null(saved);
        });
    }
}
