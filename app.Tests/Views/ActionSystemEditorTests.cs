using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSystemEditorTests(WpfHost host)
{
    [Fact]
    public void Operation_picker_conditional_permission_and_output_bindings_survive_modal_save_and_reload() => host.Invoke(() => {
        var original = ActionSystemTests.Body(); var editor = new ActionProgramWindow(original) { ShowActivated = false, Left = -10000, Top = -10000 }; Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() => {
            try {
                ((TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                StackPanel Panel() => (StackPanel)editor.FindName("ParameterPanel");
                Assert.DoesNotContain(Panel().Children.OfType<ComboBox>(), box => Equals(box.Tag, "allowUnattended"));
                Panel().Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "select:operation")).SelectedValue = "shutdown";
                Assert.Contains(Panel().Children.OfType<ComboBox>(), box => Equals(box.Tag, "allowUnattended"));
                Panel().Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "select:operation")).SelectedValue = "emptyRecycleBin";
                Assert.DoesNotContain(Panel().Children.OfType<ComboBox>(), box => Equals(box.Tag, "allowUnattended"));
                Assert.Equal("lockScreen", original.Steps[0].Inputs["operation"].Value);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            } catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); if (failure != null) throw failure;
        string root = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(root, "cw-system-editor-" + Guid.NewGuid().ToString("N"));
        try {
            Directory.CreateDirectory(directory); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "system", Content = editor.Program }; library.Save(new() { Actions = [action] });
            var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var source = new ActionSystemTests.Source { Items = 0 };
            var result = new ActionRuntime().Run(document.Resolve(action.Id), ActionSystemTests.Host(source), document);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(false, result.Variables["attempted"]); Assert.Equal(1, source.Reads); Assert.Empty(source.Calls);
        } finally {
            string full = Path.GetFullPath(directory); if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-system-editor-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory");
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    });
    [Fact]
    public void Declining_the_owned_confirmation_returns_receipts_without_calling_the_backend() => host.Invoke(() => {
        var source = new ActionSystemTests.Source();
        System.Windows.Application.Current.Dispatcher.BeginInvoke(() => {
            var dialog = System.Windows.Application.Current.Windows.OfType<BrandDialog>().Single(); Assert.False(dialog.ShowActivated); Assert.False(dialog.Topmost);
            ((Button)dialog.FindName("NoBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, DispatcherPriority.ApplicationIdle);
        var result = ActionFlowRunner.Run(ActionSystemTests.Body("shutdown"), ActionSystemTests.Host(source) with {
            ConfirmSystemOperation = (operation, cancelled) => ActionSystemConfirmation.Prompt(operation, cancelled, manageForeground: false),
        });
        Assert.False(result.Completed); Assert.Empty(source.Calls); Assert.Equal(false, result.Variables["attempted"]); Assert.Equal(1, source.Disposals);
    });
    [Fact]
    public void Stop_closes_only_the_owned_modal_and_skips_receipt_commits() => host.Invoke(() => {
        bool cancelled = false; var source = new ActionSystemTests.Source();
        var timer = new DispatcherTimer(DispatcherPriority.Normal, System.Windows.Application.Current.Dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
        timer.Tick += (_, _) => { cancelled = true; timer.Stop(); }; timer.Start();
        try {
            var result = ActionFlowRunner.Run(ActionSystemTests.Body("shutdown"), ActionSystemTests.Host(source) with {
                IsCancelled = () => cancelled, ConfirmSystemOperation = (operation, stop) => ActionSystemConfirmation.Prompt(operation, stop, manageForeground: false),
            });
            Assert.True(result.Cancelled); Assert.Empty(source.Calls); Assert.Equal(true, result.Variables["isSuccess"]); Assert.Equal("previous", result.Variables["errMessage"]);
            Assert.Empty(System.Windows.Application.Current.Windows.OfType<BrandDialog>());
        } finally { timer.Stop(); }
    });
    [Fact]
    public void Passive_confirmation_preserves_foreground_on_an_isolated_desktop()
    {
        DesktopForegroundChecks.RequireIsolated();
        host.Invoke(() => {
            foreach (bool stop in new[] { false, true })
            {
                bool cancelled = false; nint foreground = Win32.GetForegroundWindow(); var source = new ActionSystemTests.Source();
                var timer = new DispatcherTimer(DispatcherPriority.Normal, System.Windows.Application.Current.Dispatcher) { Interval = TimeSpan.FromMilliseconds(150) };
                timer.Tick += (_, _) => {
                    timer.Stop();
                    if (stop) cancelled = true;
                    else ((Button)System.Windows.Application.Current.Windows.OfType<BrandDialog>().Single().FindName("NoBtn")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                timer.Start();
                try
                {
                    var result = ActionFlowRunner.Run(ActionSystemTests.Body("shutdown"), ActionSystemTests.Host(source) with {
                        IsCancelled = () => cancelled, ConfirmSystemOperation = (operation, token) => ActionSystemConfirmation.Prompt(operation, token, manageForeground: false),
                    });
                    Assert.Equal(stop, result.Cancelled); Assert.Empty(source.Calls);
                    DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());
                }
                finally { timer.Stop(); }
            }
        });
    }

    [Fact]
    public void Native_confirmation_requires_explicit_test_presentation_and_invalid_operations_are_not_confirmable() => host.Invoke(() => {
        Assert.Throws<InvalidOperationException>(() => ActionSystemConfirmation.Prompt("shutdown", () => false));
        Assert.Throws<OperationCanceledException>(() => ActionSystemConfirmation.Prompt("shutdown", () => true));
        Assert.Throws<InvalidDataException>(() => ActionSystemConfirmation.Create("lockScreen"));
    });
}
