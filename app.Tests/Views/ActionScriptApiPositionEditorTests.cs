using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptApiPositionEditorTests(WpfHost host)
{
    [Fact]
    public void Runtime_property_error_navigation_selects_the_original_access_after_a_receiver_helper()
    {
        host.Invoke(() =>
        {
            const string source = "object Main(){\n    return Context().Mouse;\n}\nCtx Context(){\n    qk.Log(\"receiver\");\n    return qk.Context;\n}";
            var window = new ActionScriptWindow(ActionScriptTests.Script(source), new()) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    typeof(ActionScriptWindow).GetMethod("RunSource", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
                    await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Contains("HOST_UNAVAILABLE", ((TextBlock)window.FindName("StatusText")).Text);
                    var text = (ICSharpCode.AvalonEdit.TextEditor)window.FindName("SourceBox"); Assert.Equal(source.IndexOf("Context().Mouse", StringComparison.Ordinal), text.SelectionStart); Assert.Equal(1, text.SelectionLength);
                }
                catch (Exception error) { failure = error; }
                finally { window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }

    [Fact]
    public void Runtime_error_navigation_selects_the_outer_api_point_after_helper_arguments()
    {
        host.Invoke(() =>
        {
            const string source = "void Main(){\n    qk.Clipboard.SetFiles(Paths());\n}\nstring[] Paths(){\n    qk.Log(\"argument\");\n    return Array.Empty<string>();\n}";
            var window = new ActionScriptWindow(ActionScriptTests.Script(source), new()) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    typeof(ActionScriptWindow).GetMethod("RunSource", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
                    await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Contains("CLIPBOARD_UNAVAILABLE", ((TextBlock)window.FindName("StatusText")).Text);
                    var text = (ICSharpCode.AvalonEdit.TextEditor)window.FindName("SourceBox"); Assert.Equal(source.IndexOf("qk.Clipboard", StringComparison.Ordinal), text.SelectionStart); Assert.Equal(1, text.SelectionLength);
                }
                catch (Exception error) { failure = error; }
                finally { window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }
}
