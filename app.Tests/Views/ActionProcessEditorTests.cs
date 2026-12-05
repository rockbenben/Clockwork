using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionProcessEditorTests(WpfHost host)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(uint ex, string name, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [Fact]
    public void Query_expression_survives_modal_edit_library_save_reload_and_the_same_runtime() => host.Invoke(() => {
        var original = ActionProcessInformationTests.Body(); var editor = new ActionProgramWindow(original) { ShowActivated = false, Left = -10000, Top = -10000, FlowDirection = System.Windows.FlowDirection.RightToLeft };
        Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() => {
            try {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                var text = ((StackPanel)editor.FindName("ParameterPanel")).Children.OfType<TextBox>().Single(box => Equals(box.Tag, "process"));
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, text.FlowDirection); text.Text = "$= \"sample\"";
                var result = ActionFlowRunner.Run(editor.Program, ActionProcessInformationTests.Host(new())); Assert.True(result.Completed, result.Failure?.Error);
                Assert.Equal("sample", original.Steps[0].Inputs["process"].Value);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            } catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
        string temporary = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(temporary, "cw-process-editor-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(directory); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "process", Content = editor.Program }; library.Save(new() { Actions = [action] });
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
            var result = new ActionRuntime().Run(document.Resolve(action.Id), ActionProcessInformationTests.Host(new()), document);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(42L, result.Variables["pid"]); Assert.Equal(ActionProcessInformationTests.Started, result.Variables["startTime"]);
        } finally {
            string full = Path.GetFullPath(directory); if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-process-editor-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    });
    [Fact]
    public void An_owned_nonactivating_window_can_supply_a_pinned_process_and_its_main_caption() => host.Invoke(() => {
        nint foreground = Win32.GetForegroundWindow();
        const string title = "Clockwork owned process ✓";
        nint window = CreateWindowEx(0x08000080, "STATIC", title, 0x90000000, -10000, -10000, 180, 80, 0, 0, 0, 0); Assert.NotEqual(0, window);
        nint helper = CreateWindowEx(0x08000080, "STATIC", "owned helper", 0x90000000, -10000, -10000, 40, 40, window, 0, 0, 0);
        try {
            Assert.NotEqual(0, helper); using var process = ActionProcessNative.CaptureWindow(window.ToInt64(), () => false);
            Assert.NotNull(process); Assert.Equal(Environment.ProcessId, process.Id); var main = process.ReadMainWindow();
            Assert.Equal(window.ToInt64(), main.Handle); Assert.Equal(title, main.Title);
            bool armed = false; int checks = 0;
            using var cancelled = ActionProcessNative.Open(Environment.ProcessId, "", () => armed && ++checks >= 2); armed = true;
            Assert.Throws<OperationCanceledException>(() => cancelled.ReadMainWindow()); Assert.Equal(2, checks);
            DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow()); DestroyWindow(helper); helper = 0; DestroyWindow(window); window = 0;
            Assert.Equal(Environment.ProcessPath, process.ReadPath(), ignoreCase: true);
            Assert.Null(ActionProcessNative.CaptureWindow(0, () => false));
        } finally { if (helper != 0) DestroyWindow(helper); if (window != 0) DestroyWindow(window); }
    });
}
