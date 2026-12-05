using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptReferenceWindowTests(WpfHost host)
{
    [Fact]
    public void A_confirmed_script_call_blocks_public_subprogram_deletion_and_shows_the_source_point()
    {
        host.Invoke(() =>
        {
            var sub = new ActionSubprogram { Id = "public", Name = "public target" };
            var source = ActionScriptTests.Script("void Main(){\n    qk.Actions.CallSubprogram(\"public\");\n}");
            var manager = new PublicSubprogramsWindow(new() { Actions = [source], PublicSubprograms = [sub] }) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null; bool inspected = false;
            manager.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    ((ListBox)manager.FindName("PublicList")).SelectedItem = manager.Document.PublicSubprograms.Single();
                    manager.Dispatcher.BeginInvoke(() =>
                    {
                        var references = System.Windows.Application.Current.Windows.OfType<ActionReferencesWindow>().Single(window => window.Owner == manager);
                        try
                        {
                            Assert.Equal(Visibility.Visible, ((FrameworkElement)references.FindName("BlockedHint")).Visibility);
                            Assert.Equal(Visibility.Visible, ((FrameworkElement)references.FindName("UncertainHint")).Visibility);
                            Assert.Contains("Actions.CallSubprogram 2:5", string.Join("\n", references.ReferenceList.Items.Cast<object>())); inspected = true;
                        }
                        catch (Exception error) { failure = error; }
                        finally { references.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    typeof(PublicSubprogramsWindow).GetMethod("DeletePublic", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(manager, [manager, new RoutedEventArgs()]);
                    Assert.Single(manager.Document.PublicSubprograms);
                }
                catch (Exception error) { failure = error; }
                finally { manager.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            manager.ShowDialog(); Assert.Null(failure); Assert.True(inspected);
        });
    }
}
