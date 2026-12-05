using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using Clockwork.Tests.Core;
using ComboBox = System.Windows.Controls.ComboBox;
using TreeView = System.Windows.Controls.TreeView;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSelectedTextEditorTests(WpfHost host)
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Small_work_area_keeps_format_fields_and_save_accessible(bool rtl)
    {
        host.Invoke(() => {
            var editor = new ActionProgramWindow(ActionSelectedTextTests.Program("Html")) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                FlowDirection = rtl ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight };
            try
            {
                editor.Show(); editor.Height = editor.MaxHeight = 464;
                ((TreeViewItem)((TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true; editor.UpdateLayout();
                var button = (System.Windows.Controls.Button)editor.FindName("SaveProgramButton"); var point = button.TranslatePoint(new System.Windows.Point(), editor);
                Assert.True(point.Y >= 0 && point.Y + button.ActualHeight <= editor.ActualHeight);
                var parameters = editor.CreateStepParameterEditor();
                parameters.ShowActivated = false; parameters.Show(); parameters.Height = parameters.MaxHeight = 464;
                parameters.UpdateLayout();
                var accept = (System.Windows.Controls.Button)parameters.FindName("AcceptButton");
                var acceptPoint = accept.TranslatePoint(new System.Windows.Point(), parameters);
                Assert.True(acceptPoint.Y >= 0 && acceptPoint.Y + accept.ActualHeight <= parameters.ActualHeight);
                var panel = (StackPanel)editor.FindName("ParameterPanel");
                Assert.True(panel.ActualWidth > 100); Assert.Equal(4, panel.Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:format")).Items.Count);
                Assert.Contains(panel.Children.OfType<ComboBox>(), c => Equals(c.Tag, "cleanHtml"));
            }
            finally { editor.Close(); }
        });
    }
    [Fact]
    public void Format_switch_preserves_hidden_binding_until_save_and_persists_all_five_outputs()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-selected-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() => {
                var editor = new ActionProgramWindow(ActionSelectedTextTests.Program("Html")) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                Exception? error = null;
                editor.Dispatcher.BeginInvoke(() => {
                    try
                    {
                        ((TreeViewItem)((TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                        StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel");
                        ComboBox Pick(string tag) => Panel().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                        Pick("select:format").SelectedValue = "UnicodeText";
                        Assert.DoesNotContain(Panel().Children.OfType<ComboBox>(), c => Equals(c.Tag, "cleanHtml"));
                        Assert.Equal("html", editor.Program.Steps[0].Outputs["cleanHtml"]);
                        Pick("select:format").SelectedValue = "Html";
                        Assert.Equal("html", Pick("cleanHtml").SelectedValue); Assert.Equal("url", Pick("url").SelectedValue);
                        editor.GetType().GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
                    }
                    catch (Exception ex) { error = ex; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); if (error != null) throw error;
                var action = new ActionDefinition { Name = "selected HTML", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                store.Save(new() { Actions = [action] }); var saved = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = _ => { }, ReadSelectedText = (request, _) => {
                    Assert.Equal("Html", request.Format); return new(true, "raw", CleanHtml: "fragment", SourceUrl: "https://source.test/");
                } }, saved);
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("fragment", result.Variables["html"]); Assert.Equal("https://source.test/", result.Variables["url"]);
                Assert.Equal(5, ((ActionProgram)saved.Resolve(action.Id).Content).Steps[0].Outputs.Count);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
