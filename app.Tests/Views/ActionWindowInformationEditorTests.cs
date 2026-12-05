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
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionWindowInformationEditorTests(WpfHost host)
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint CreateWindowEx(int ex, string className, string title, int style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint data);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll")] private static extern bool EnableWindow(nint window, bool enable);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SetProp(nint window, string name, nint value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint RemoveProp(nint window, string name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
    [Fact]
    public void Editor_switches_modes_clears_inactive_outputs_and_saves_a_reloaded_child_query()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-info-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var editor = new ActionProgramWindow(ActionWindowInformationTests.Program()) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual }; Exception? error = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionWindowInformation.Key); Invoke(editor, "AddStep");
                        StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel"); ComboBox Pick(string key) => Panel().Children.OfType<ComboBox>().Last(c => Equals(c.Tag, key));
                        Pick("output").SelectedValue = "v_output"; Pick("handle").SelectedValue = "v_handle";
                        Pick("select:which").SelectedValue = "child_windows";
                        Assert.Equal(2, editor.Program.Steps[0].Outputs.Count); Assert.DoesNotContain(Panel().Children.OfType<TextBox>(), t => Equals(t.Tag, "procIdOrName"));
                        Pick("allChildWindows").SelectedValue = "v_allChildWindows"; Pick("childWindowDetails").SelectedValue = "v_childWindowDetails"; Pick("isSuccess").SelectedValue = "v_isSuccess";
                        Invoke(editor, "SaveProgram");
                    }
                    catch (Exception ex) { error = ex; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); if (error != null) throw error;
                var action = new ActionDefinition { Name = "window info", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); store.Save(new() { Actions = [action] });
                var doc = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(doc.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("pure test"), CreateWindowInformation = () => new ActionWindowInformationTests.Source() }, doc);
                Assert.True(result.Completed); Assert.Equal(2, Assert.IsType<Dictionary<string, object>>(result.Variables["v_childWindowDetails"]).Count);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void Owned_native_child_tree_metadata_bounds_and_managed_color_are_read_without_foreign_queries()
    {
        host.Invoke(() =>
        {
            var window = new Window { Title = "Owned info window", Left = -10000, Top = -10000, Width = 300, Height = 180, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            nint child = 0, grand = 0;
            try
            {
                window.Show(); nint parent = new WindowInteropHelper(window).Handle; var native = new WindowInformationNative();
                child = CreateWindowEx(0, "STATIC", "Child", 0x50000000, 10, 10, 80, 50, parent, 0, 0, 0); Assert.NotEqual(0, child);
                grand = CreateWindowEx(0, "STATIC", "Grand", 0x50000000, 2, 2, 35, 20, child, 0, 0, 0); Assert.NotEqual(0, grand);
                var info = native.Read(child.ToInt64()); Assert.NotNull(info); Assert.Equal("Child", info.Title); Assert.Equal("Static", info.ClassName, ignoreCase: true); Assert.Equal(parent.ToInt64(), info.Parent); Assert.NotEmpty(info.Path);
                Assert.Equal(grand.ToInt64(), native.FindChildCandidate(child.ToInt64(), 0, "STATIC"));
                var direct = ActionWindowInformation.Execute(ActionWindowInformationTests.Request("findChildWindow") with { Handle = parent.ToInt64(), WindowName = "Grand" }, () => native, null, null, true, () => false);
                Assert.False(direct.Success);
                var descendants = native.Children(parent.ToInt64(), () => false); Assert.Contains(child.ToInt64(), descendants); Assert.Contains(grand.ToInt64(), descendants);
                Assert.Empty(native.Children(grand.ToInt64(), () => false)); Assert.Equal(parent.ToInt64(), native.Ancestor(grand.ToInt64()));
                var appearance = native.Appearance(grand.ToInt64(), true); Assert.Equal(35L, appearance.Rect.Width); Assert.Equal(20L, appearance.Rect.Height); Assert.Equal((byte)255, appearance.Alpha);
                Assert.Equal("", appearance.BorderColor); Assert.True(SetProp(grand, WindowInformationNative.BorderColorProperty, 0x112234));
                Assert.Equal("#112233", native.Appearance(grand.ToInt64(), true).BorderColor); RemoveProp(grand, WindowInformationNative.BorderColorProperty);
            }
            finally { if (grand != 0) { RemoveProp(grand, WindowInformationNative.BorderColorProperty); DestroyWindow(grand); } if (child != 0) DestroyWindow(child); window.Close(); }
        });
    }
    [Fact]
    public void Picker_modal_selection_and_cancel_are_tested_with_synthetic_points_without_installing_input_hooks()
    {
        host.Invoke(() =>
        {
            var picker = new ActionWindowPicker(() => false, select: (x, y, excluded) => { Assert.Equal(10, x); Assert.Equal(20, y); Assert.NotEqual(0, excluded); return 42; })
                { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            picker.Dispatcher.BeginInvoke(() => picker.SelectPoint(10, 20), DispatcherPriority.ApplicationIdle);
            Assert.True(picker.Choose()); Assert.Equal(42L, picker.SelectedHandle);
            bool cancel = false; picker = new ActionWindowPicker(() => cancel) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            picker.Loaded += (_, _) => cancel = true; Assert.False(picker.Choose());
        });
    }
    [Fact]
    public void Production_native_and_picker_factories_are_guarded_in_the_test_host()
    {
        Assert.Throws<InvalidOperationException>(() => WindowInformationNative.Create());
        host.Invoke(() => Assert.Throws<InvalidOperationException>(() => ActionWindowPicker.Pick(() => false)));
    }
    [Fact]
    public void A_selection_interrupted_by_native_modal_disabling_waits_for_reenable_before_closing()
    {
        host.Invoke(() =>
        {
            int selected = 0;
            var picker = new ActionWindowPicker(() => false, select: (_, _, _) => { selected++; return 42; }) { Left = -10000, Top = -10000, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual };
            void Pump(int duration, Func<bool>? stop = null)
            {
                var frame = new DispatcherFrame(); long deadline = Environment.TickCount64 + duration;
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) }; timer.Tick += (_, _) => { if (stop?.Invoke() == true || Environment.TickCount64 >= deadline) frame.Continue = false; };
                timer.Start(); try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
            }
            try
            {
                picker.Show(); nint handle = new WindowInteropHelper(picker).Handle; EnableWindow(handle, false); Assert.True(picker.IsEnabled);
                picker.SelectPoint(10, 20); Pump(100); Assert.True(picker.IsVisible); Assert.Equal(0, selected);
                EnableWindow(handle, true); Pump(1000, () => !picker.IsVisible); Assert.False(picker.IsVisible); Assert.Equal(0L, picker.SelectedHandle);
            }
            finally { if (picker.IsVisible) EnableWindow(new WindowInteropHelper(picker).Handle, true); picker.Close(); }
        });
    }
}
