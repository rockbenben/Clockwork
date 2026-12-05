using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Tests.Native;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionWindowOperationsEditorTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(int ex, string name, string title, int style, int x, int y, int w, int h, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint GetProp(nint window, string name);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string name, nint value);
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(nint h, uint color, byte alpha, uint flags);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(nint h, out uint color, out byte alpha, out uint flags);
    [Fact]
    public void Editor_changes_mode_clears_inactive_result_and_saves_and_reloads_expression_binding()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-window-operation-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var editor = new ActionProgramWindow(ActionWindowOperationsTests.Program()) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual }; Exception? error = null;
            editor.Dispatcher.BeginInvoke(() => {
                try {
                    ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionWindowOperations.Key); Invoke(editor, "AddStep");
                    StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel");
                    ComboBox Pick(string key) => Panel().Children.OfType<ComboBox>().Last(c => Equals(c.Tag, key));
                    Pick("select:type").SelectedValue = "toggleTopMost"; Pick("isTopmost").SelectedValue = "top";
                    Pick("select:type").SelectedValue = "move_ex"; Assert.Contains("isTopmost", editor.Program.Steps[0].Outputs.Keys);
                    Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), c => Equals(c.Tag, "width"));
                    Panel().Children.OfType<TextBox>().Last(c => Equals(c.Tag, "area")).Text = "$= \"0,0,50%,100%\"";
                    Pick("isSuccess").SelectedValue = "ok"; Invoke(editor, "SaveProgram");
                } catch (Exception ex) { error = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(editor.ShowDialog()); if (error != null) throw error;
            var action = new ActionDefinition { Name = "window operation", Content = editor.Program }; var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var native = new ActionWindowOperationsTests.Host();
            var result = new ActionRuntime().Run(document.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("no real URL"), CreateWindowOperations = () => native }, document);
            Assert.True(result.Completed); Assert.True((bool)result.Variables["ok"]); var command = Assert.Single(native.Commands);
            Assert.Equal("move_ex", command.Type); Assert.Equal(new(0, 0, 500, 1000), ActionWindowOperations.AreaRect(command.Area, new(0, 0, 1000, 1000)));
        }); } finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void Editor_saves_switch_direction_and_keep_current_with_separate_mode_specific_counters()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-similar-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try { host.Invoke(() => {
            var program = WindowSimilarFlowTests.Program("closeSimilar"); program.Steps.Clear();
            var editor = new ActionProgramWindow(program) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual }; Exception? error = null;
            editor.Dispatcher.BeginInvoke(() => {
                try {
                    ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionWindowOperations.Key); Invoke(editor, "AddStep");
                    StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel"); ComboBox Pick(string key) => Panel().Children.OfType<ComboBox>().Last(c => Equals(c.Tag, key));
                    Pick("select:type").SelectedValue = "closeSimilar"; Pick("requestedCount").SelectedValue = "v_requestedCount";
                    Pick("select:type").SelectedValue = "switchSimilar"; Assert.Contains("requestedCount", editor.Program.Steps[0].Outputs.Keys);
                    Pick("select:switchSimilarDirection").SelectedValue = "previous"; Pick("hWnd").SelectedValue = "target"; Pick("matchedCount").SelectedValue = "v_matchedCount";
                    Invoke(editor, "AddStep"); Pick("select:type").SelectedValue = "closeSimilar"; Pick("hWnd").SelectedValue = "target";
                    Panel().Children.OfType<TextBox>().Last(t => Equals(t.Tag, "closeSimilarKeepCurrent")).Text = "$= true";
                    foreach (var port in ActionWindowOperations.Module.Outputs.Where(p => ActionWindowOperations.Uses("closeSimilar", p.Key, true))) Pick(port.Key).SelectedValue = "v_" + port.Key;
                    Invoke(editor, "SaveProgram");
                } catch (Exception ex) { error = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(editor.ShowDialog()); if (error != null) throw error;
            var action = new ActionDefinition { Name = "similar windows", Content = editor.Program }; var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
            var source = new WindowSimilarOperationsTests.Source(); var native = new WindowSimilarOperationsTests.Native();
            var result = new ActionRuntime().Run(document.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("no real URL"), CreateWindowOperations = () => new WindowOperationsNative(native, source) }, document);
            Assert.True(result.Completed); Assert.True((bool)result.Variables["v_isSuccess"]); Assert.Equal(2L, result.Variables["v_requestedCount"]); Assert.Equal(1L, result.Variables["v_skippedCount"]);
            Assert.Equal(new[] { (30L, "show:5"), (30L, "activate"), (20L, "close"), (30L, "close") }, native.Calls);
        }); } finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void Native_geometry_opacity_and_identity_use_only_an_owned_hidden_native_window()
    {
        host.Invoke(() => {
            nint window = CreateWindowEx(0, "STATIC", "owned operation target", 0x00cf0000, -10000, -10000, 220, 160, 0, 0, 0, 0); Assert.NotEqual(0, window);
            try {
                var api = new WindowOperationApi(); var backend = new WindowOperationsNative(api); var handle = window.ToInt64();
                var original = api.Bounds(handle); backend.Execute(new("move", handle) { X = -11000, Y = -12000, Width = -1, Height = -2 }, () => false);
                var moved = api.Bounds(handle); Assert.Equal(-11000, moved.Left); Assert.Equal(-12000, moved.Top); Assert.Equal(original.Width, moved.Width); Assert.Equal(original.Height, moved.Height);
                backend.Execute(new("set_trans", handle) { Alpha = ActionWindowOperations.ParseAlpha("180") }, () => false);
                Assert.Equal(180, api.Alpha(handle)); Assert.Equal((byte)180, new WindowInformationNative().Appearance(handle, true).Alpha);
                Assert.True(SetLayeredWindowAttributes(window, 0x112233, 180, 3));
                backend.Execute(new("set_trans", handle) { Alpha = ActionWindowOperations.ParseAlpha("-80") }, () => false); Assert.Equal(100, api.Alpha(handle));
                Assert.True(GetLayeredWindowAttributes(window, out uint key, out byte alpha, out uint flags)); Assert.Equal(0x112233u, key); Assert.Equal((byte)100, alpha); Assert.Equal(3u, flags);
                Assert.False(IsWindowVisible(window)); Assert.Throws<InvalidOperationException>(() => api.Top(handle, true)); Assert.Throws<InvalidOperationException>(() => api.Kill(handle, () => { }));
                Assert.Equal(0, GetProp(window, WindowInformationNative.BorderColorProperty));
            } finally { Assert.True(DestroyWindow(window)); }
        });
    }
    [Fact]
    public void Managed_border_round_trip_or_unsupported_failure_changes_only_an_owned_hidden_window()
    {
        host.Invoke(() => {
            nint window = CreateWindowEx(0, "STATIC", "owned border target", 0x00cf0000, -10000, -10000, 220, 160, 0, 0, 0, 0); Assert.NotEqual(0, window);
            try {
                var api = new WindowOperationApi(); var backend = new WindowOperationsNative(api); long handle = window.ToInt64();
                string previous = "";
                foreach (string input in new[] { "#80123456", "#000000", "none", "" }) {
                    var color = ActionWindowOperations.ParseBorder(input);
                    var result = ActionWindowOperations.Execute(new("setBorderColor", handle) { Border = color }, () => backend, () => false);
                    if (result.Success) previous = color.Text; else Assert.NotEmpty(result.Error!);
                    Assert.Equal(previous, new WindowInformationNative().Appearance(handle, true).BorderColor);
                }
                Assert.False(IsWindowVisible(window));
            } finally { Assert.True(DestroyWindow(window)); }
        });
    }
    [Fact]
    public void Dwm_rejection_restores_the_previous_managed_marker_instead_of_reading_an_unsupported_attribute()
    {
        host.Invoke(() => {
            nint window = CreateWindowEx(0, "STATIC", "owned border failure target", 0x00cf0000, -10000, -10000, 220, 160, 0, 0, 0, 0); Assert.NotEqual(0, window);
            try {
                string name = WindowInformationNative.BorderColorProperty; Assert.True(SetProp(window, name, -1)); int requests = 0;
                var api = new WindowOperationApi((handle, color) => {
                    requests++; Assert.Equal(window.ToInt64(), handle); Assert.Equal(0x563412u, color); Assert.Equal((nint)0x123457, GetProp(window, name));
                    return unchecked((int)0x80070057);
                });
                var result = ActionWindowOperations.Execute(new("setBorderColor", window.ToInt64()) { Border = ActionWindowOperations.ParseBorder("#123456") }, () => new WindowOperationsNative(api), () => false);
                Assert.False(result.Success); Assert.Single(result.Outputs); Assert.NotEmpty(result.Error!); Assert.Equal(1, requests);
                Assert.Equal((nint)(-1), GetProp(window, name)); Assert.Equal("none", new WindowInformationNative().Appearance(window.ToInt64(), true).BorderColor);
            } finally { Assert.True(DestroyWindow(window)); }
        });
    }
}
