using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Clockwork.Native;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Panel = System.Windows.Controls.Panel;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionKeyOperationEditorTests(WpfHost host)
{
    [Fact]
    public async Task Canceling_a_queued_logical_read_does_not_wait_for_the_UI_or_read_later()
    {
        using var entered = new ManualResetEventSlim(); using var release = new ManualResetEventSlim(); using var queued = new ManualResetEventSlim(); int cancelled = 0, reads = 0, checks = 0;
        var block = host.Dispatcher.InvokeAsync(() => { entered.Set(); release.Wait(); });
        try {
            Assert.True(entered.Wait(5000));
            var read = Task.Factory.StartNew(() => ActionKeyOperationNative.DispatchLogical(host.Dispatcher, () => { Interlocked.Increment(ref reads); return (short)0; }, () => { if (Interlocked.Increment(ref checks) > 1) queued.Set(); return Volatile.Read(ref cancelled) != 0; }), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            Assert.True(queued.Wait(5000)); Volatile.Write(ref cancelled, 1);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await read.WaitAsync(TimeSpan.FromSeconds(5)));
        } finally { release.Set(); await block.Task; }
        host.Invoke(() => { }); Assert.Equal(0, reads);
    }
    [Theory] [InlineData("key_down")] [InlineData("key_up")] [InlineData("key_keydown_v1")]
    public void Mode_switch_removes_inactive_outputs_and_saves_the_active_binding_through_reload(string mode)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-keyoperation-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            var body = ActionKeyOperationTests.Program(ActionKeyOperationTests.Step()); body.Variables.Add(new() { Name = "keyName", DefaultValue = "RControlKey" });
            var window = new ActionProgramWindow(body) { FlowDirection = System.Windows.FlowDirection.RightToLeft, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 }; Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => { try {
                window.AdvancedParameters = true;
                window.UpdateLayout();
                Panel Panel() => (Panel)window.FindName("ParameterPanel"); ComboBox Pick(string tag) => Panel().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                Assert.Contains(Panel().Children.OfType<ComboBox>(), c => Equals(c.Tag, "type")); Assert.Contains(Panel().Children.OfType<ComboBox>(), c => Equals(c.Tag, "getRealMouseState"));
                Pick("select:type").SelectedValue = mode;
                Assert.Equal(Visibility.Visible, Panel().Children.OfType<TextBox>().Single(c => Equals(c.Tag, "type")).Visibility);
                Assert.DoesNotContain(Panel().Children.OfType<ComboBox>(), c => Equals(c.Tag, "isDown") || Equals(c.Tag, "isToggled"));
                Assert.DoesNotContain(Panel().Children.OfType<TextBlock>(), c => c.Text == Clockwork.I18n.Strings.Get("Ed_OutputVar"));
                Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), c => Equals(c.Tag, "getRealMouseState"));
                if (mode == "key_keydown_v1") {
                    Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), c => Equals(c.Tag, "key")); var keep = Panel().Children.OfType<TextBox>().Single(c => Equals(c.Tag, "keepMs")); keep.Text = "$= 75L"; Assert.Equal(System.Windows.FlowDirection.LeftToRight, keep.FlowDirection);
                } else { Pick("key").SelectedValue = "keyName"; Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), c => Equals(c.Tag, "keepMs")); }
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Empty(window.Program.Steps[0].Outputs);
            var library = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "key operation", Content = window.Program }; library.Save(new() { Actions = [action] });
            var saved = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)).Document; var api = new ActionKeyOperationTests.Api();
            Assert.True(new ActionRuntime().Run(saved.Resolve(action.Id), ActionKeyOperationTests.Host(api), saved).Completed);
            Assert.Equal(mode == "key_keydown_v1" ? "v1:True:75" : "key:163:" + (mode == "key_down"), Assert.Single(api.Calls));
        }); } finally { Directory.Delete(folder, true); }
    }
}
