using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionWindowWaitEditorTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
    [Fact]
    public void Add_switch_target_bind_thirteen_outputs_save_reload_and_run()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-window-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var editor = new ActionProgramWindow(ActionWindowWaitTests.Program()) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
                Exception? error = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionWindowWait.Key); Invoke(editor, "AddStep");
                        StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel");
                        ComboBox Pick(string key) => Panel().Children.OfType<ComboBox>().Last(c => Equals(c.Tag, key));
                        foreach (var port in ActionWindowWait.Module.Outputs) Pick(port.Key).SelectedValue = "out_" + port.Key;
                        Pick("select:targetType").SelectedValue = "handle";
                        Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), b => Equals(b.Tag, "processName"));
                        Panel().Children.OfType<TextBox>().Single(b => Equals(b.Tag, "hWnd")).Text = "$= 42L";
                        Assert.Equal(13, editor.Program.Steps[0].Outputs.Count);
                        Invoke(editor, "SaveProgram");
                    }
                    catch (Exception ex) { error = ex; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); if (error != null) throw error;
                var action = new ActionDefinition { Name = "window wait", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                store.Save(new() { Actions = [action] }); var doc = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(doc.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("pure test"), CreateWindowProbe = _ => new ActionWindowWaitTests.Probe() }, doc);
                Assert.True(result.Completed); Assert.Equal("matched", result.Variables["out_outcome"]); Assert.Equal(42L, result.Variables["out_hWnd"]);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void Real_identity_property_is_scoped_to_an_owned_offscreen_window_and_removed_on_disposal()
    {
        host.Invoke(() =>
        {
            var window = new Window { Title = "Owned wait-window test", Left = -10000, Top = -10000, Width = 200, Height = 100, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            try
            {
                window.Show(); long handle = new WindowInteropHelper(window).Handle.ToInt64(); var native = new WindowWaitNative();
                using var identity = WindowWaitIdentity.Acquire(handle, native); Assert.Equal(ActionWindowTargetState.Present, identity.State);
                var info = native.Read(handle, 0, [], ActionWindowWaitTests.Request(target: "handle"));
                Assert.NotNull(info); Assert.Equal(window.Title, info.Title); Assert.NotEmpty(info.ClassName); Assert.NotEmpty(info.ProcessName);
                identity.Dispose(); Assert.True(native.Exists(handle)); Assert.Equal(ActionWindowTargetState.Reused, identity.State);
            }
            finally { window.Close(); }
        });
    }
    [Fact]
    public void Destruction_of_an_owned_window_invalidates_its_real_marker()
    {
        host.Invoke(() =>
        {
            var window = new Window { Left = -10000, Top = -10000, Width = 200, Height = 100, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            try
            {
                window.Show(); long handle = new WindowInteropHelper(window).Handle.ToInt64(); using var identity = WindowWaitIdentity.Acquire(handle, new WindowWaitNative());
                window.Close(); Assert.Equal(ActionWindowTargetState.Destroyed, identity.State);
            }
            finally { window.Close(); }
        });
    }
}
