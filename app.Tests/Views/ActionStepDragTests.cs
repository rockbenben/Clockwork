using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.Views;
using TreeView = System.Windows.Controls.TreeView;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionStepDragTests(WpfHost host)
{
    [Fact]
    public void Dropping_a_module_into_a_body_creates_independent_draft_steps_without_running_them() => host.Invoke(() =>
    {
        var original = new ActionProgram { Steps = [ActionModules.Create("sys:repeat")] };
        var editor = new ActionProgramWindow(original);
        try
        {
            var body = editor.Program.Steps[0].Then;
            Assert.True(editor.TryInsertModule("sys:openUrl", body, 0));
            Assert.True(editor.TryInsertModule("sys:openUrl", body, 1));
            Assert.NotEqual(body[0].Id, body[1].Id); Assert.Empty(original.Steps[0].Then);
            Assert.False(editor.TryInsertModule("unknown:module", body, 0));
            Assert.False(editor.TryInsertModule("sys:openUrl", new(), 0));
            Assert.Equal(2, body.Count);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void External_file_drops_are_declined_without_modifying_the_flow() => host.Invoke(() =>
    {
        var editor = new ActionProgramWindow(new() { Steps = [Url("unchanged")] });
        try
        {
            editor.ShowActivated = false; editor.WindowStartupLocation = WindowStartupLocation.Manual;
            editor.Left = editor.Top = -10000; editor.Show(); editor.UpdateLayout();
            string before = JsonSerializer.Serialize(editor.Program);
            var tree = (TreeView)editor.FindName("StepTree");
            var data = new System.Windows.DataObject(System.Windows.DataFormats.FileDrop, new[] { @"C:\example.txt" });
            var drop = (System.Windows.DragEventArgs)Activator.CreateInstance(typeof(System.Windows.DragEventArgs),
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
                [data, System.Windows.DragDropKeyStates.LeftMouseButton, System.Windows.DragDropEffects.Move,
                    tree, new System.Windows.Point(10, 10)], null)!;
            drop.RoutedEvent = System.Windows.DragDrop.DropEvent; drop.Effects = System.Windows.DragDropEffects.Move;
            tree.RaiseEvent(drop);
            Assert.True(drop.Handled); Assert.Equal(System.Windows.DragDropEffects.None, drop.Effects);
            Assert.Equal(before, JsonSerializer.Serialize(editor.Program));
        }
        finally { editor.Close(); }
    });

    private static ActionProgramStep Url(string name)
    {
        var step = ActionModules.Create("sys:openUrl"); step.Inputs["url"].Value = "https://example.com/" + name;
        return step;
    }

    [Fact]
    public void Moving_a_block_keeps_its_body_identity_and_changes_execution_order_only_in_the_draft() => host.Invoke(() =>
    {
        var loop = ActionModules.Create("sys:repeat"); loop.Inputs["count"].Value = "1"; loop.Then = [Url("inside")];
        var original = new ActionProgram { Steps = [loop, Url("after")] };
        string before = JsonSerializer.Serialize(original);
        var editor = new ActionProgramWindow(original);
        try
        {
            var moving = editor.Program.Steps[0]; var body = moving.Then[0];
            Assert.True(editor.TryMoveStep(moving, editor.Program.Steps, 2));
            Assert.Same(moving, editor.Program.Steps[1]); Assert.Same(body, moving.Then[0]);
            var calls = new List<string>();
            Assert.True(ActionFlowRunner.Run(editor.Program, new() { OpenUrl = calls.Add }).Completed);
            Assert.Equal(["https://example.com/after", "https://example.com/inside"], calls);
            Assert.Equal(before, JsonSerializer.Serialize(original));
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Steps_can_move_between_body_slots_but_blocks_cannot_become_their_own_descendants() => host.Invoke(() =>
    {
        var loop = ActionModules.Create("sys:repeat"); var branch = ActionModules.Create("sys:if");
        loop.Then.Add(branch);
        var editor = new ActionProgramWindow(new() { Steps = [loop, Url("move")] });
        try
        {
            loop = editor.Program.Steps[0]; branch = loop.Then[0]; var moving = editor.Program.Steps[1];
            Assert.True(editor.TryMoveStep(moving, branch.Else, 0));
            Assert.Single(editor.Program.Steps); Assert.Same(moving, Assert.Single(branch.Else));
            string before = JsonSerializer.Serialize(editor.Program);
            Assert.False(editor.TryMoveStep(loop, branch.Then, 0));
            Assert.False(editor.TryMoveStep(loop, loop.Then, 0));
            Assert.False(editor.TryMoveStep(moving, new(), 0));
            Assert.False(editor.TryMoveStep(moving, branch.Else, 5));
            Assert.Equal(before, JsonSerializer.Serialize(editor.Program));
            Assert.True(editor.TryMoveStep(moving, editor.Program.Steps, 0));
            Assert.Same(moving, editor.Program.Steps[0]); Assert.Empty(branch.Else);
        }
        finally { editor.Close(); }
    });
}
