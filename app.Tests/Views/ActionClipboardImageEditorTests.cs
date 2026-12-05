using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using Clockwork.Tests.Core;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionClipboardImageEditorTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
    [Fact]
    public void Add_bind_save_reload_and_run_preserve_all_three_image_outputs()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-image-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var editor = new ActionProgramWindow(ActionClipboardImageTests.Program());
                editor.Left = -10000; editor.Top = -10000; editor.ShowActivated = false; editor.WindowStartupLocation = WindowStartupLocation.Manual;
                Exception? error = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        ((System.Windows.Controls.ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionClipboardImage.Key); Invoke(editor, "AddStep");
                        var panel = (StackPanel)editor.FindName("ParameterPanel");
                        ComboBox Pick(string key) => panel.Children.OfType<ComboBox>().Single(c => Equals(c.Tag, key));
                        Pick("output").SelectedValue = "image"; Pick("elapsedMs").SelectedValue = "age"; Pick("isSuccess").SelectedValue = "ok";
                        Assert.Equal("image", Pick("output").SelectedValue);
                        Invoke(editor, "SaveProgram");
                    }
                    catch (Exception ex) { error = ex; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); if (error != null) throw error;
                var action = new ActionDefinition { Name = "read image", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                store.Save(new() { Actions = [action] }); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(library.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("pure editor test"), ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png(), 17) }, library);
                Assert.True(result.Completed); Assert.True(((System.Windows.Media.Imaging.BitmapSource)result.Variables["image"]).IsFrozen);
                Assert.Equal(17L, result.Variables["age"]); Assert.Equal(true, result.Variables["ok"]);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void A_bound_failure_does_not_reopen_a_modal_error_after_a_library_trial()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-image-trial-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var step = ActionModules.Create(ActionClipboardImage.Key); step.Outputs["isSuccess"] = "ok";
                var action = new ActionDefinition { Name = "quiet failure", Content = ActionClipboardImageTests.Program(step) };
                var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); store.Save(new() { Actions = [action] });
                var window = new ActionLibraryWindow(store, _ => Assert.Fail("no browser"), _ => null, action.Id,
                    (definition, document) => Task.FromResult(new ActionRuntime().Run(definition, new() { OpenUrl = _ => Assert.Fail("no browser"), ReadClipboardImage = _ => null }, document)))
                    { Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
                int dialogs = 0; var previous = BrandDialog.Rehearse;
                BrandDialog.Rehearse = dialog => { dialogs++; dialog.Close(); };
                try
                {
                    window.Show(); Invoke(window, "TryAction"); Assert.True(window.IsEnabled); Assert.Equal(0, dialogs);
                }
                finally { BrandDialog.Rehearse = previous; window.Close(); }
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
