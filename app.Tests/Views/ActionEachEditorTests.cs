using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionEachEditorTests(WpfHost host)
{
    [Fact]
    public void Dynamic_mode_sources_local_context_and_saved_reload_execute_the_same_dataflow()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-each-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var each = ActionEachTests.Each(true, true, "unused"); var url = ActionStepGroupTests.Open("unused"); url.Inputs["url"].Value = "$$https://example.com/{item}"; each.Then.Add(url);
            var body = ActionEachTests.Program(each); body.Variables.AddRange([new() { Name = "list", Type = ActionValueType.List, DefaultValue = "[\"a\",\"b\"]" }, new() { Name = "mode", DefaultValue = "1" }, new() { Name = "local", Type = ActionValueType.Boolean, DefaultValue = "true" }]);
            var window = new ActionProgramWindow(body) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 }; Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => { try {
                Panel Fields() => (Panel)window.FindName("ParameterPanel");
                ComboBox Pick(string key) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, key));
                TextBox Value(string key) => Fields().Children.OfType<TextBox>().Single(c => Equals(c.Tag, key));
                Pick("input").SelectedValue = "list"; Pick("useMultiThread").SelectedValue = "mode"; Pick("useLocalContext").SelectedValue = "local";
                Value("threadDelay").Text = "$= 0"; Value("concurrentThreadNum").Text = "$= 2";
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Equal("[\"unused\"]", body.Steps[0].Inputs["input"].Value);
            string path = Path.Combine(directory, ActionLibrary.FileName); var action = new ActionDefinition { Name = "Each editor", Content = window.Program };
            new ActionLibrary(path).Save(new() { Actions = [action] }); var saved = new ActionLibrary(path).Document; var calls = new System.Collections.Concurrent.ConcurrentBag<string>();
            var result = new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = target => calls.Add(new Uri(target).AbsolutePath.TrimStart('/')) }, saved);
            Assert.True(result.Completed); Assert.Equal(new[] { "a", "b" }, calls.Order()); Assert.Equal(1L, result.Variables["index"]); Assert.All(result.Events.Where(e => e.StepId == url.Id), e => Assert.Single(e.LoopPath)); Assert.DoesNotContain("\"loopPath\"", File.ReadAllText(path));
        }); } finally { Directory.Delete(directory, true); }
    }
}
