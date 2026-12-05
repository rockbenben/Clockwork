using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Panel = System.Windows.Controls.Panel;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionOutputTextEditorTests(WpfHost host)
{
    [Fact]
    public void Method_selection_hides_inactive_parameters_and_saves_bound_text_through_the_real_editor()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-output-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            var step = ActionOutputTextTests.Step(); step.Inputs["delayBeforePaste"].Value = "$= invalid +";
            var program = ActionOutputTextTests.Program(step); program.Variables.Add(new() { Name = "text", DefaultValue = "中文🙂" });
            var window = new ActionProgramWindow(program); Exception? error = null; window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
            Panel Panel() => (Panel)window.FindName("ParameterPanel");
            ComboBox Pick(string tag) => Panel().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
            void Invoke(string method) => typeof(ActionProgramWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
            window.Dispatcher.BeginInvoke(() => { try {
                Pick("select:method").SelectedValue = "input";
                Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), box => Equals(box.Tag, "delayBeforePaste")); Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), box => Equals(box.Tag, "hideInHistory"));
                Pick("content").SelectedValue = "text"; var delay = Panel().Children.OfType<TextBox>().Single(box => Equals(box.Tag, "delayBetweenChar")); delay.Text = "$= 2L";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, delay.FlowDirection); Pick("isSuccess").SelectedValue = "ok"; Invoke("SaveProgram");
            } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(error);
            var library = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "output", Content = window.Program }; library.Save(new() { Actions = [action] });
            var saved = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)).Document; var calls = new List<string>();
            var result = new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = _ => { }, CreateTextOutput = _ => new ActionOutputTextTests.Session(calls), Wait = _ => true }, saved);
            Assert.True(result.Completed); Assert.Contains("text:中", calls); Assert.Contains("text:🙂", calls); Assert.Equal(true, result.Variables["ok"]);
        }); } finally { Directory.Delete(folder, true); }
    }
}
