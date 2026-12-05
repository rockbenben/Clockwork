using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;
using Panel = System.Windows.Controls.Panel;
using WrapPanel = System.Windows.Controls.WrapPanel;
using TextBlock = System.Windows.Controls.TextBlock;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionInputScriptWindowTests(WpfHost host)
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Notification_awaits_input_without_reentry_and_preserves_replacements(bool fail)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Task? pending = null; ActionNotificationCenter? center = null; ActionNotificationWindow? window = null; int calls = 0; var failures = new List<Exception>();
        host.Invoke(() => {
            center = new(placeWindows: false, workArea: () => new(0, 0, 1600, 1600), reportFailure: failures.Add);
            var request = ActionNotificationTests.Request(duplicate: "replace:input", click: "@button\nRun|operation=inputscript&data=input%3Ahello");
            window = center.ShowAsync(request, "TopLeft", 0, (_, command) => { calls++; Assert.NotNull(command.InputScript); return done.Task; })!;
            pending = window.ExecuteAsync(request.Click.Buttons.Select(b => b.Command).ToArray()); Assert.False(pending.IsCompleted);
            Assert.False(((WrapPanel)window.FindName("Buttons")).IsEnabled);
            window.Execute(request.Click.Buttons.Select(b => b.Command).ToArray()); Assert.Equal(1, calls);
            Assert.Same(window, center.ShowAsync(request with { Message = "replacement" }, "TopLeft", 0, (_, _) => Task.CompletedTask));
        });
        if (fail) done.SetException(new IOException("input failed")); else done.SetResult();
        await pending!.WaitAsync(TimeSpan.FromSeconds(5));
        host.Invoke(() => { try { Assert.True(window!.IsVisible); Assert.Equal("replacement", ((TextBlock)window.FindName("MessageText")).Text); Assert.Empty(((TextBlock)window.FindName("ErrorText")).Text); Assert.True(((WrapPanel)window.FindName("Buttons")).IsEnabled); Assert.Equal(fail ? 1 : 0, failures.Count); } finally { center!.Dispose(); } });
    }
    [Fact]
    public async Task Closing_a_card_does_not_discard_a_later_worker_failure()
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); Task? pending = null; ActionNotificationCenter? center = null; Exception? reported = null;
        host.Invoke(() => {
            center = new(placeWindows: false, workArea: () => new(0, 0, 1600, 1600), reportFailure: error => reported = error);
            var request = ActionNotificationTests.Request(click: "@button\nRun|operation=inputscript&data=input%3Ax");
            var window = center.ShowAsync(request, "TopLeft", 0, (_, command) => { Assert.NotNull(command.InputScript); return done.Task; })!;
            pending = window.ExecuteAsync(request.Click.Buttons.Select(button => button.Command).ToArray()); window.Close(); Assert.False(pending.IsCompleted);
        });
        var failure = new IOException("release failed"); done.SetException(failure); await pending!.WaitAsync(TimeSpan.FromSeconds(5));
        host.Invoke(() => { Assert.Same(failure, reported); center!.Dispose(); });
    }
    [Fact]
    public void Multiline_editor_saves_reloads_and_runs_the_input_module()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-input-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            var window = new ActionProgramWindow(ActionInputScriptModuleTests.Program(ActionInputScriptModuleTests.Step())); Exception? error = null;
            window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
            window.Dispatcher.BeginInvoke(() => { try {
                var panel = (Panel)window.FindName("ParameterPanel"); var data = panel.Children.OfType<TextBox>().Single(box => Equals(box.Tag, "data"));
                Assert.True(data.AcceptsReturn); Assert.Equal(System.Windows.FlowDirection.LeftToRight, data.FlowDirection); data.Text = "input:中文🙂\ndelay:20\ninput:done";
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(error);
            var library = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "input", Content = window.Program }; library.Save(new() { Actions = [action] });
            var saved = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)).Document; var session = new ActionInputScriptTests.Session();
            var result = new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = _ => { }, RunInputScript = (plan, cancel) => ActionInputScript.Execute(plan, () => session, cancel) }, saved);
            Assert.True(result.Completed); Assert.Equal(true, result.Variables["ok"]); Assert.Equal(3, session.Rows.Count); Assert.Equal("中文🙂", session.Rows[0].Text); Assert.Equal(1, session.Disposals);
        }); } finally { Directory.Delete(folder, true); }
    }
}
