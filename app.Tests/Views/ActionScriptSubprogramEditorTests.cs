using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptSubprogramEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string name) => window.GetType().GetMethod(name, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static T Quiet<T>(T window) where T : Window { window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; return window; }
    private static ActionFlowResult Done(string text) => new(true, false, new Dictionary<string, object>(), []) { ReturnValue = text };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pending_public_work_keeps_editing_locked_and_stop_or_close_waits_for_cleanup(bool close)
    {
        host.Invoke(() =>
        {
            var pending = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            ActionScriptRunOptions? options = null;
            var action = ActionScriptTests.Script("string Main()=>\"linear\";");
            var window = Quiet(new ActionScriptWindow(action, new(), (_, _, value) =>
            {
                options = value; return Task.FromResult(Done("linear") with { BackgroundCompletion = pending.Task });
            }));
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    Invoke(window, "RunSource");
                    Assert.False(window.RunningTask!.IsCompleted);
                    Assert.True(Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").IsReadOnly);
                    Assert.True(Field<TextBox>(window, "DescriptionBox").IsReadOnly);
                    Assert.False(Field<Button>(window, "RunButton").IsEnabled);
                    Assert.False(Field<Button>(window, "SaveButton").IsEnabled);
                    Assert.Empty(Field<TextBox>(window, "ResultBox").Text);
                    Invoke(window, close ? "CloseSource" : "StopSource");
                    Assert.True(options!.IsCancelled()); Assert.True(window.IsVisible);
                    Assert.False(window.RunningTask.IsCompleted);
                    pending.SetResult(Done("final") with { Completed = false, Cancelled = true });
                    await window.RunningTask.WaitAsync(TimeSpan.FromSeconds(15));
                    if (close) Assert.False(window.IsVisible);
                    else
                    {
                        Assert.False(Field<ICSharpCode.AvalonEdit.TextEditor>(window, "SourceBox").IsReadOnly);
                        Assert.Equal(Strings.Get("Trace_Cancelled"), Field<System.Windows.Controls.TextBlock>(window, "StatusText").Text);
                    }
                }
                catch (Exception error) { failure = error; }
                finally { pending.TrySetResult(Done("cleanup")); window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }

    [Fact]
    public void A_void_script_displays_the_explicit_whole_action_return_from_a_public_subprogram()
    {
        host.Invoke(() =>
        {
            var stop = ActionStepGroupTests.Stop(force: true);
            var action = ActionScriptTests.Script("void Main(){qk.Actions.CallSubprogram(\"public\");}");
            var document = ActionScriptSubprogramTests.Doc(action, ActionScriptSubprogramTests.Sub(stop));
            var window = Quiet(new ActionScriptWindow(action, document)); Exception? failure = null;
            window.Dispatcher.BeginInvoke(async () =>
            {
                try
                {
                    Invoke(window, "RunSource"); await window.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15));
                    Assert.Equal("group-return", Field<TextBox>(window, "ResultBox").Text);
                    Assert.Equal(Strings.Get("Trace_Completed"), Field<System.Windows.Controls.TextBlock>(window, "StatusText").Text);
                }
                catch (Exception error) { failure = error; }
                finally { window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        });
    }
}
