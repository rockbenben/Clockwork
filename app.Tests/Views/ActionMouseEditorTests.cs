using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionMouseEditorTests(WpfHost host)
{
    [Fact]
    public void Explicit_private_window_bounds_are_read_in_physical_pixels_without_input_or_foreground_capture()
    {
        host.Invoke(() => {
            var window = new System.Windows.Window { Width = 320, Height = 180, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
            try {
                window.Show(); window.UpdateLayout();
                var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle.ToInt64();
                var rect = ActionMouseNative.ReadWindow(new WindowOperationApi(), handle, () => false);
                var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(window);
                Assert.InRange(rect.Width, (long)Math.Round(window.ActualWidth * dpi.DpiScaleX) - 1, (long)Math.Round(window.ActualWidth * dpi.DpiScaleX) + 1);
                Assert.InRange(rect.Height, (long)Math.Round(window.ActualHeight * dpi.DpiScaleY) - 1, (long)Math.Round(window.ActualHeight * dpi.DpiScaleY) + 1);
                Assert.True(rect.Left < 0); Assert.True(rect.Top < 0);
                Assert.Equal(new(rect.Left, rect.Top), ActionMouse.WindowPoint(new("toWinTL"), rect));
            } finally { window.Close(); }
        });
    }
    [Theory] [InlineData("toWinBR")] [InlineData("moveToWinXy")]
    public void Window_relative_fields_bind_save_reload_and_restore_the_pre_step_position(string mode)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-window-mouse-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var body = new ActionProgram { Variables = [new() { Name = "target", Type = ActionValueType.Integer, DefaultValue = "42" }, new() { Name = "coords", DefaultValue = "50%,25%" }], Steps = [ActionMouseTests.Step("getMouseCurrentPosition")] };
            var window = new ActionProgramWindow(body) { FlowDirection = System.Windows.FlowDirection.RightToLeft, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 }; Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => { try {
                Panel Fields() => (Panel)window.FindName("ParameterPanel"); ComboBox Pick(string tag) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                TextBox Value(string tag) => Fields().Children.OfType<TextBox>().Single(c => Equals(c.Tag, tag));
                Pick("select:type").SelectedValue = mode; Pick("hWnd").SelectedValue = "target";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value("hWnd").FlowDirection);
                if (mode == "moveToWinXy") { Pick("xyForWin").SelectedValue = "coords"; Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), c => Equals(c.Tag, "x") || Equals(c.Tag, "y")); }
                else { Value("x").Text = "$= -10L"; Value("y").Text = "-20"; Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), c => Equals(c.Tag, "xyForWin")); }
                Pick("select:extAction").SelectedValue = "left"; Value("restoreMousePos").Text = "true";
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure);
            var action = new ActionDefinition { Name = "window-relative", Content = window.Program }; var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
            var saved = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var api = new ActionMouseTests.Api();
            Assert.True(new ActionRuntime().Run(saved.Resolve(action.Id), ActionMouseTests.Host(api), saved).Completed);
            Assert.Equal(new[] { "read", "window:42", mode == "moveToWinXy" ? "move:-600,250" : "move:-210,680", "click:left:1", "move:300,400" }, api.Calls);
            Assert.Equal("getMouseCurrentPosition", body.Steps[0].Inputs["type"].Value);
        }); } finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void Switching_between_window_and_modifier_modes_retains_drafts_until_confirmation()
    {
        host.Invoke(() => {
            var body = new ActionProgram { Steps = [ActionMouseTests.Step("moveToWinXy")] }; body.Steps[0].Inputs["xyForWin"].Value = "50%,50%";
            var window = new ActionProgramWindow(body) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 }; Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => { try {
                Panel Fields() => (Panel)window.FindName("ParameterPanel"); ComboBox Pick(string tag) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                Pick("select:type").SelectedValue = "ctrlUp";
                Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), c => Equals(c.Tag, "hWnd") || Equals(c.Tag, "xyForWin"));
                Assert.Equal("50%,50%", window.Program.Steps[0].Inputs["xyForWin"].Value);
                Pick("select:type").SelectedValue = "moveToWinXy";
                Assert.Equal("50%,50%", Fields().Children.OfType<TextBox>().Single(c => Equals(c.Tag, "xyForWin")).Text);
                Pick("select:type").SelectedValue = "shiftUp";
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure);
            Assert.Equal(new[] { "stopIfFail", "type" }, window.Program.Steps[0].Inputs.Keys.Order().ToArray());
            var api = new ActionMouseTests.Api(); Assert.True(ActionFlowRunner.Run(ConfigStore.DeepClone(window.Program), ActionMouseTests.Host(api)).Completed);
            Assert.Equal(new[] { "modifier:16:False" }, api.Calls);
        });
    }
    [Theory] [InlineData("up")] [InlineData("scroll")]
    public void Independent_button_and_scroll_modes_confirm_their_active_bindings(string mode)
    {
        host.Invoke(() => {
            var body = new ActionProgram { Variables = [new() { Name = "button", DefaultValue = "x2" }], Steps = [ActionMouseTests.Step("getMouseCurrentPosition")] };
            var window = new ActionProgramWindow(body) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 }; Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => { try {
                Panel Fields() => (Panel)window.FindName("ParameterPanel"); ComboBox Pick(string tag) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                Pick("select:type").SelectedValue = mode;
                Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), c => Equals(c.Tag, "restoreMousePos") || Equals(c.Tag, "xy"));
                if (mode == "up") { Assert.Equal(5, Pick("select:btn").Items.Count); Pick("btn").SelectedValue = "button"; }
                else { Fields().Children.OfType<TextBox>().Single(c => Equals(c.Tag, "x")).Text = "-2"; Fields().Children.OfType<TextBox>().Single(c => Equals(c.Tag, "y")).Text = "$= 3L"; }
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); var saved = ConfigStore.DeepClone(window.Program); var api = new ActionMouseTests.Api();
            Assert.True(ActionFlowRunner.Run(saved, ActionMouseTests.Host(api)).Completed);
            Assert.Equal(mode == "up" ? "button:x2:False" : "scroll:-2:3", Assert.Single(api.Calls));
            Assert.False(saved.Steps[0].Inputs.ContainsKey("restoreMousePos"));
        });
    }
    [Fact]
    public void Dynamic_coordinates_and_move_options_save_reload_and_run_through_the_library()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-mouse-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var body = new ActionProgram { Variables = [new() { Name = "coords", DefaultValue = "50%,25%" }], Steps = [ActionMouseTests.Step("getMouseCurrentPosition")] };
            var window = new ActionProgramWindow(body)
                { FlowDirection = System.Windows.FlowDirection.RightToLeft, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => { try {
                Panel Fields() => (Panel)window.FindName("ParameterPanel");
                ComboBox Pick(string tag) => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
                Assert.Equal(ActionMouse.Modes.Length, Pick("select:type").Items.Count);
                Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), c => Equals(c.Tag, "xy"));
                Pick("select:type").SelectedValue = "moveToXy";
                Assert.DoesNotContain(Fields().Children.OfType<ComboBox>(), c => Equals(c.Tag, "mouseLocation"));
                Pick("xy").SelectedValue = "coords"; Pick("select:extAction").SelectedValue = "leftDbClick";
                Fields().Children.OfType<TextBox>().Single(c => Equals(c.Tag, "restoreMousePos")).Text = "$= true";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Fields().Children.OfType<TextBox>().Single(c => Equals(c.Tag, "xy")).FlowDirection);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure);
            var action = new ActionDefinition { Name = "mouse", Content = window.Program }; var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
            var saved = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var api = new ActionMouseTests.Api();
            Assert.True(new ActionRuntime().Run(saved.Resolve(action.Id), ActionMouseTests.Host(api), saved).Completed);
            Assert.Equal(new[] { "read", "move:960,270", "click:left:2", "move:300,400" }, api.Calls);
            Assert.Equal("getMouseCurrentPosition", body.Steps[0].Inputs["type"].Value);
        }); } finally { Directory.Delete(directory, true); }
    }
}
