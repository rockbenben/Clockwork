using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Xunit;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using WpfApplication = System.Windows.Application;

namespace Clockwork.Views;

[Collection("WPF")]
public class LiveThemeTests(WpfHost host)
{
    [Fact]
    public void Open_windows_and_controls_follow_both_theme_transitions() => host.Invoke(() =>
    {
        var application = WpfApplication.Current;
        var dark = (Color)application.FindResource("Ink");
        var button = new Button { Content = "Update" };
        var picker = new ComboBox { ItemsSource = new[] { "System" }, SelectedIndex = 0 };
        var panel = new System.Windows.Controls.StackPanel();
        panel.Children.Add(button);
        panel.Children.Add(picker);
        var window = new Window { ShowActivated = false, Left = -32000, Width = 300, Height = 200, Content = panel };
        window.Background = (Brush)application.FindResource("BrushInk");
        var background = window.Background;
        button.Foreground = (Brush)application.FindResource("BrushPaper");

        try
        {
            window.Show();
            void Verify(Color expected)
            {
                window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(expected, ((SolidColorBrush)window.Background).Color);
                Assert.Equal((Color)application.FindResource("Paper"), ((SolidColorBrush)button.Foreground).Color);
            }

            Verify(dark);
            var pickerDark = ((SolidColorBrush)picker.Foreground).Color;
            App.ApplyTheme("system", systemPrefersLight: true);
            var light = (Color)application.FindResource("Ink");
            Assert.NotEqual(dark, light);
            Verify(light);
            Assert.NotEqual(pickerDark, ((SolidColorBrush)picker.Foreground).Color);
            App.ApplyTheme("system", systemPrefersLight: false);
            Verify(dark);
            Assert.Equal(pickerDark, ((SolidColorBrush)picker.Foreground).Color);
            Assert.Same(background, window.Background);
        }
        finally
        {
            window.Close();
            App.ApplyTheme("dark");
        }
    });
}
