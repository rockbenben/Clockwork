using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using Panel = System.Windows.Controls.Panel;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionTextSelectWindowTests(WpfHost host)
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public void File_request_without_a_parent_has_only_a_hidden_owned_handle_and_always_retires_it(bool fail) => host.Invoke(() =>
    {
        Window? temporary = null; nint handle = 0;
        string? Pick(Window? owner, ActionTextToolSelection selection, Func<bool> cancelled, Func<IReadOnlyList<ActionSelectItem>>? actions)
        {
            temporary = Assert.IsType<Window>(owner); handle = new WindowInteropHelper(temporary).Handle;
            Assert.NotEqual(0, handle); Assert.False(temporary.IsVisible); Assert.False(temporary.ShowInTaskbar); Assert.False(temporary.ShowActivated);
            Assert.Equal("SelectSingleFile", selection.Tool); Assert.Equal(@"C:\Example\file.txt", selection.Text);
            using var close = new OwnedFileDialogCancellation(temporary, cancelled);
            if (fail) throw new IOException("picker failed");
            return "picked";
        }
        var request = new ActionTextSelectRequest("SelectSingleFile", @"C:\Example\file.txt");
        if (fail) Assert.Throws<IOException>(() => ActionTextToolPicker.Read(request, () => false, host.Dispatcher, Pick));
        else Assert.Equal("picked", ActionTextToolPicker.Read(request, () => false, host.Dispatcher, Pick));
        Assert.NotNull(temporary); Assert.Null(HwndSource.FromHwnd(handle));
        Assert.DoesNotContain(temporary, System.Windows.Application.Current.Windows.Cast<Window>());
    });
    [Theory] [InlineData("SelectActionId", false)] [InlineData("SelectActionName", false)] [InlineData("SelectActionId", true)]
    public void Standalone_action_picker_uses_the_shared_chooser_without_an_input_window(string operation, bool cancel) => host.Invoke(() =>
    {
        var target = new ActionDefinition { Name = "Target | {literal}" };
        var items = ActionTextTools.ActionItems(new() { Actions = [target] });
        Exception? failure = null;
        var pending = host.Dispatcher.BeginInvoke(() => {
            try
            {
                var child = System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().Single(w => w.IsVisible);
                Assert.Null(child.Owner); Assert.Empty(System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>());
                if (cancel) child.Close(); else child.ChooseVisible(0);
            }
            catch (Exception error) { failure = error; foreach (var child in System.Windows.Application.Current.Windows.OfType<ActionSelectWindow>().ToArray()) child.Close(); }
        }, DispatcherPriority.ContextIdle);
        try
        {
            var request = new ActionTextSelectRequest(operation, "") { SelectableActions = () => items };
            string? picked = ActionTextToolPicker.Read(request, () => false, host.Dispatcher,
                (owner, selection, cancelled, actions) => ActionTextToolPicker.PickAction(owner, selection.Tool, actions!(), cancelled, manageForeground: false));
            Assert.Null(failure); Assert.Equal(cancel ? null : operation == "SelectActionId" ? target.Id : target.Name, picked);
        }
        finally { pending.Abort(); }
    });
    [Fact]
    public void Editor_switches_applicable_fields_and_saves_a_runnable_new_format_draft()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-text-select-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            var original = ActionTextSelectTests.Program(); original.Steps[0].Inputs["currValue"].Value = @"C:\seed.txt";
            var window = new ActionProgramWindow(original) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => {
                try
                {
                    Panel Fields() => (Panel)window.FindName("ParameterPanel");
                    ComboBox Selector() => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:operation"));
                    Selector().SelectedValue = "SelectActionId";
                    Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), t => Equals(t.Tag, "currValue"));
                    Selector().SelectedValue = "SelectSingleFile";
                    var current = Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "currValue"));
                    Assert.Equal(@"C:\seed.txt", current.Text); Assert.Equal(System.Windows.FlowDirection.LeftToRight, current.FlowDirection);
                    current.Text = "$= \"C:\\\\dynamic.txt\"";
                    typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
                }
                catch (Exception error) { failure = error; window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure);
            var action = new ActionDefinition { Name = "pick", Content = window.Program }; string path = Path.Combine(folder, ActionLibrary.FileName);
            new ActionLibrary(path).Save(new() { Actions = [action] }); var saved = new ActionLibrary(path).Document;
            var result = new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = _ => { }, PickText = (request, _) => {
                Assert.Equal(@"C:\dynamic.txt", request.CurrentValue); return "picked";
            } }, saved);
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("picked", result.Variables["text"]);
            Assert.Equal(@"C:\seed.txt", original.Steps[0].Inputs["currValue"].Value);
        }); } finally { Directory.Delete(folder, true); }
    }
    [Fact]
    public void Default_factory_and_pre_cancelled_requests_open_nothing() => host.Invoke(() =>
    {
        int before = System.Windows.Application.Current.Windows.Count;
        Assert.Throws<InvalidOperationException>(() => ActionTextToolPicker.Read(new("SelectSingleFile", ""), () => false, host.Dispatcher));
        Assert.Throws<OperationCanceledException>(() => ActionTextToolPicker.Read(new("SelectSingleFile", ""), () => true, host.Dispatcher,
            (_, _, _, _) => throw new Exception("must not run")));
        Assert.Equal(before, System.Windows.Application.Current.Windows.Count);
    });
    [Fact]
    public void Existing_owner_is_retained_and_instance_stop_discards_the_late_result() => host.Invoke(() =>
    {
        var owner = new Window(); bool cancelled = false;
        try
        {
            nint handle = new WindowInteropHelper(owner).EnsureHandle();
            Assert.Throws<OperationCanceledException>(() => ActionTextToolPicker.Read(new("SelectSavePath", "") { Owner = owner }, () => cancelled,
                host.Dispatcher, (actual, _, _, _) => { Assert.Same(owner, actual); cancelled = true; return "late"; }));
            Assert.NotNull(HwndSource.FromHwnd(handle));
        }
        finally { owner.Close(); }
    });
}
