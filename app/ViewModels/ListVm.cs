using System.Collections.ObjectModel;
using Clockwork.Core;

namespace Clockwork.ViewModels;

// 列表行的公共契约：编辑后刷新显示。
// Model：这一行包的是哪个模型对象。Resync 靠它把选中项按**引用**找回来——
// 清单在外面被重排过之后，原来那个下标已经指向别的东西了。
public interface IRowVm { void Refresh(); object Model { get; } }

// 三个列表页 VM 的非泛型基：仅暴露与类型无关的选中索引，便于 MainWindow 用一个 helper 统一
// "变更后把选中回推到 DataGrid"，取代此前 launch 用 helper、reminder/group 各内联的不一致写法。
public abstract class ListVmBase
{
    public int SelectedIndex { get; set; } = -1;
}

// 三个列表页(启动清单 / 提醒 / 动作组)的公共增删改逻辑。此前三份 ViewModel 的
// Add/DeleteSelected/RefreshSelected/ReplaceSelected/SelectedIndex/Rows 几乎逐字相同——统一到此。
// 子类只提供：底层模型集合、行工厂，以及可选的「替换时 id 处理」(OnReplacing)。
public abstract class ListVm<TModel, TRow> : ListVmBase where TModel : class where TRow : IRowVm
{
    protected readonly RootConfig Config;
    protected readonly Action Save;
    protected readonly IList<TModel> Models;   // = config 里对应的那份 List，增删即改配置
    private readonly Func<TModel, TRow> _makeRow;

    public ObservableCollection<TRow> Rows { get; } = new();

    protected ListVm(RootConfig config, IList<TModel> models, Func<TModel, TRow> makeRow, Action save)
    {
        Config = config; Models = models; Save = save; _makeRow = makeRow;
        foreach (var m in models) Rows.Add(makeRow(m));
    }

    // 在选中项之后插入（无选中/越界→追加）。返回落点。
    public int Add(TModel m)
    {
        int pos = StepHelpers.InsertPosition(SelectedIndex, Rows.Count);
        Models.Insert(pos, m);
        Rows.Insert(pos, _makeRow(m));
        SelectedIndex = pos;
        Save();
        return pos;
    }

    public void DeleteSelected()
    {
        int i = SelectedIndex;
        if (i < 0 || i >= Rows.Count) return;
        Models.RemoveAt(i);
        Rows.RemoveAt(i);
        SelectedIndex = Math.Min(i, Rows.Count - 1);
        Save();
    }

    /// <summary>模型清单在**外面**被改过之后，把行重建成与它同序同长。</summary>
    //
    // Models 就是 config 里那份 List，Rows 是平行的另一份，而删除走的是**下标**同删
    //（Models.RemoveAt(i); Rows.RemoveAt(i)）。所以只要有谁绕过本 VM 去动那份 List，
    // 两边就此错位——之后在界面上按「删除」删掉的是**另一条**。
    // 面板管理器正是这样的调用方：拖页眉会重排动作组、加动作页会追加一个组，
    // 而它拿到的是 RootConfig 本身。Refresh() 只重画既有行，救不了顺序和条数。
    //
    // 选中项按**引用**找回来而不是按下标：重排之后同一个下标已经是别的东西了。
    public void Resync()
    {
        // 选中项要从**行**上取，不能从 Models[SelectedIndex] 取：走到这儿时那份清单
        // 已经被外面改过了，同一个下标早就是别的东西——那正是这个方法要收拾的局面。
        int oldIndex = SelectedIndex;
        object? keep = oldIndex >= 0 && oldIndex < Rows.Count ? Rows[oldIndex].Model : null;
        // 清空行会同步触发 DataGrid.SelectionChanged，先保留回退位置。
        Rows.Clear();
        int at = -1;
        for (int i = 0; i < Models.Count; i++)
        {
            Rows.Add(_makeRow(Models[i]));
            if (keep != null && ReferenceEquals(Models[i], keep)) at = i;
        }
        SelectedIndex = at >= 0 ? at : Math.Min(oldIndex, Rows.Count - 1);
    }

    // 编辑后刷新选中行显示并存盘。
    public void RefreshSelected()
    {
        int i = SelectedIndex;
        if (i < 0 || i >= Rows.Count) return;
        Rows[i].Refresh();
        Save();
    }

    // 按条件批量移除（模型与行同序同删），只用基类状态故放在此。
    // save:false 供与其他改动合并存盘的调用方（如删除动作组的联动清理，随后 DeleteSelected 会整体落盘），
    // 避免一次操作写两次盘；默认 true 与本类其他改动方法同契约。
    public void RemoveWhere(Func<TModel, bool> pred, bool save = true)
    {
        // CollectionChanged can synchronously move or clear the grid's selection.
        int index = SelectedIndex;
        int count = Models.Count;
        for (int i = count - 1; i >= 0; i--)
        {
            if (!pred(Models[i])) continue;
            if (i < index) index--;
            Models.RemoveAt(i);
            Rows.RemoveAt(i);
        }
        if (Models.Count == count) return;
        SelectedIndex = Math.Min(index, Rows.Count - 1);
        if (save) Save();
    }

    // 用编辑器返回的新模型替换选中项。id 处理交子类。
    public void ReplaceSelected(TModel m)
    {
        int i = SelectedIndex;
        if (i < 0 || i >= Rows.Count) return;
        OnReplacing(m, Models[i]);
        Models[i] = m;
        Rows[i] = _makeRow(m);
        // Replacing the selected row synchronously clears the DataGrid selection.
        SelectedIndex = i;
        Save();
    }

    // 替换前的 id 处理钩子：Reminder 换新 id（重置运行态）、Group 保留旧 id（被引用）、Launch 无 id。
    protected virtual void OnReplacing(TModel newModel, TModel oldModel) { }

    // 复制选中项：深克隆插到选中之后。与 Reminder/Group 各写一份的旧写法统一到此（同 OnReplacing 的钩子模式）。
    public void DuplicateSelected()
    {
        var sel = Selected;
        if (sel == null) return;
        var clone = ConfigStore.DeepClone(sel);
        OnDuplicating(clone);
        Add(clone);
    }

    // 克隆后的调整钩子：Reminder/Group 均须换新 id，Group 另加名称后缀并清热键。
    protected virtual void OnDuplicating(TModel clone) { }

    // 上/下移：三个列表页共用。相邻交换是 MoveTo 的特例，统一走它，避免两套重排逻辑漂移。
    public void MoveUp() => MoveTo(SelectedIndex, SelectedIndex - 1);
    public void MoveDown() => MoveTo(SelectedIndex, SelectedIndex + 1);

    // 把第 from 项移到第 to 位（拖拽排序与上/下移共用）。越界或原地不动都是 noop，且不存盘——
    // 拖拽会在「按下又放回原处」时高频触发，每次都写盘等于把配置文件当草稿纸。
    // 用移除+插入而非交换：跨多位拖动时交换会打乱中间项的相对顺序（拖 0→2 应得 b,c,a，交换会得 c,b,a）。
    public void MoveTo(int from, int to)
    {
        if (from < 0 || from >= Rows.Count || to < 0 || to >= Rows.Count || from == to) return;
        var m = Models[from];
        Models.RemoveAt(from);
        Models.Insert(to, m);
        Rows.Move(from, to);
        SelectedIndex = to;
        Save();
    }

    protected TModel? Selected => SelectedIndex >= 0 && SelectedIndex < Rows.Count ? Models[SelectedIndex] : null;
}
