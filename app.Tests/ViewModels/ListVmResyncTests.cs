using System.Linq;
using Clockwork.Core;
using Clockwork.ViewModels;
using Xunit;

// Reminder rows must resync after the shared model list changes outside this VM.
public class ListVmResyncTests
{
    private static (RootConfig Cfg, ReminderListVm Vm) Make(params string[] names)
    {
        var c = new RootConfig();
        c.Reminders.Clear();
        foreach (var n in names) c.Reminders.Add(new Reminder { Id = n, Message = n });
        return (c, new ReminderListVm(c, () => { }));
    }

    [Fact]
    public void Reordering_the_models_behind_the_vm_desyncs_until_resync()
    {
        var (cfg, vm) = Make("a", "b", "c");
        var moved = cfg.Reminders[0];
        cfg.Reminders.RemoveAt(0);
        cfg.Reminders.Insert(2, moved);

        vm.Resync();
        Assert.Equal(cfg.Reminders.Select(g => g.Message), vm.Rows.Select(r => r.Reminder.Message));
    }

    [Fact]
    public void Appending_behind_the_vm_is_picked_up()
    {
        var (cfg, vm) = Make("a", "b");
        cfg.Reminders.Add(new Reminder { Id = "c", Message = "c" });
        vm.Resync();
        Assert.Equal(3, vm.Rows.Count);
        Assert.Equal("c", vm.Rows[2].Reminder.Message);
    }

    [Theory]
    [InlineData(3, "d")]
    [InlineData(2, "d")]
    [InlineData(0, "b")]
    [InlineData(-1, null)]
    public void Automatic_removal_preserves_the_selected_task_or_selects_its_neighbor(int selected, string? expected)
    {
        var (_, vm) = Make("a", "b", "c", "d", "e");
        vm.SelectedIndex = selected;
        vm.Rows.CollectionChanged += (_, _) => vm.SelectedIndex = -1;
        vm.RemoveWhere(task => task.Id is "a" or "c");
        Assert.Equal(expected, vm.SelectedReminder?.Id);
    }

    // 这一条是整个 bug 的落点：重排之后删除必须删掉**你选中的那个**。
    [Fact]
    public void After_a_reorder_delete_still_removes_the_selected_reminder()
    {
        var (cfg, vm) = Make("a", "b", "c");
        var moved = cfg.Reminders[0];
        cfg.Reminders.RemoveAt(0);
        cfg.Reminders.Insert(2, moved);   // 现在是 b, c, a
        vm.Resync();

        vm.SelectedIndex = vm.Rows.ToList().FindIndex(r => r.Reminder.Message == "c");
        vm.DeleteSelected();

        Assert.DoesNotContain(cfg.Reminders, g => g.Message == "c");
        Assert.Equal(new[] { "b", "a" }, cfg.Reminders.Select(g => g.Message));
        Assert.Equal(cfg.Reminders.Select(g => g.Message), vm.Rows.Select(r => r.Reminder.Message));
    }

    // 选中项按引用找回来：重排之后同一个下标已经是别的东西了。
    [Fact]
    public void Resync_keeps_the_selection_on_the_same_reminder()
    {
        var (cfg, vm) = Make("a", "b", "c");
        vm.SelectedIndex = 0;                // 选中 a
        var moved = cfg.Reminders[0];
        cfg.Reminders.RemoveAt(0);
        cfg.Reminders.Insert(2, moved);   // a 挪到了末尾
        vm.Resync();
        Assert.Equal("a", vm.Rows[vm.SelectedIndex].Reminder.Message);
    }
}
