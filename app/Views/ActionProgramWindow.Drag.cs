using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Clockwork.Core;
using DragDropEffects = System.Windows.DragDropEffects;
using Point = System.Windows.Point;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;

namespace Clockwork.Views;

public partial class ActionProgramWindow
{
    private sealed record StepDrag(ActionProgramWindow Owner, ActionProgramStep Step);
    private sealed record ModuleDrag(ActionProgramWindow Owner, string Key);
    private sealed record StepDrop(List<ActionProgramStep> Siblings, int Index, TreeViewItem? Item, bool Below);

    private void InitializeStepDrag()
    {
        StepTree.AllowDrop = true;
        ActionProgramStep? candidate = null;
        Point start = default;
        InsertionAdorner? indicator = null;
        AdornerLayer? indicatorLayer = null;
        void Clear()
        {
            if (indicator != null) indicatorLayer?.Remove(indicator);
            indicator = null; indicatorLayer = null;
        }
        TreeViewItem? ItemAt(DependencyObject? element)
        {
            while (element != null && element != StepTree)
            {
                if (element is TreeViewItem item) return item;
                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
            }
            return null;
        }
        StepDrop? Target(Point point)
        {
            var item = ItemAt(StepTree.InputHitTest(point) as DependencyObject);
            if (item?.Tag is Node node)
            {
                if (node.Step == null) return new(node.Siblings, node.Siblings.Count, item, true);
                var header = item.Header as FrameworkElement;
                bool below = header != null && StepTree.TranslatePoint(point, header).Y >= header.ActualHeight / 2;
                return new(node.Siblings, node.Siblings.IndexOf(node.Step) + (below ? 1 : 0), item, below);
            }
            // Whitespace below the flow appends to its root, not to the last nested branch.
            if (StepTree.Items.Count == 0) return new(Program.Steps, 0, null, true);
            var last = StepTree.Items.OfType<TreeViewItem>().LastOrDefault();
            if (last != null && point.Y >= last.TranslatePoint(new Point(0, last.ActualHeight), StepTree).Y)
                return new(Program.Steps, Program.Steps.Count, null, true);
            return null;
        }
        StepDrag? Payload(System.Windows.IDataObject data)
            => data.GetDataPresent(typeof(StepDrag)) && data.GetData(typeof(StepDrag)) is StepDrag drag
                && ReferenceEquals(drag.Owner, this) ? drag : null;
        ModuleDrag? ModulePayload(System.Windows.IDataObject data)
            => data.GetDataPresent(typeof(ModuleDrag)) && data.GetData(typeof(ModuleDrag)) is ModuleDrag drag
                && ReferenceEquals(drag.Owner, this) ? drag : null;

        string? moduleCandidate = null;
        Point moduleStart = default;
        ModulePicker.PreviewMouseLeftButtonDown += (_, e) =>
        {
            moduleCandidate = null;
            if (_debugRunning || _stepDialog != null || e.ClickCount > 1 || e.OriginalSource is not DependencyObject source) return;
            if (ItemsControl.ContainerFromElement(ModulePicker, source) is ListBoxItem { Content: Choice<string> choice })
                moduleCandidate = choice.Key;
            moduleStart = e.GetPosition(ModulePicker);
        };
        ModulePicker.PreviewMouseMove += (_, e) =>
        {
            if (moduleCandidate == null || e.LeftButton != MouseButtonState.Pressed || _debugRunning) return;
            var point = e.GetPosition(ModulePicker);
            if (Math.Abs(point.X - moduleStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - moduleStart.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            string key = moduleCandidate; moduleCandidate = null;
            try { System.Windows.DragDrop.DoDragDrop(ModulePicker, new System.Windows.DataObject(typeof(ModuleDrag), new ModuleDrag(this, key)), DragDropEffects.Copy); }
            finally { Clear(); }
        };

        StepTree.PreviewMouseLeftButtonDown += (_, e) =>
        {
            candidate = null;
            if (_debugRunning || _stepDialog != null || e.ClickCount > 1) return;
            var source = e.OriginalSource as DependencyObject;
            for (var element = source; element != null && element is not TreeViewItem;
                element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
                if (element is ButtonBase) return;
            candidate = (ItemAt(source)?.Tag as Node)?.Step;
            start = e.GetPosition(StepTree);
        };
        StepTree.PreviewMouseMove += (_, e) =>
        {
            if (candidate == null || e.LeftButton != MouseButtonState.Pressed || _debugRunning) return;
            var point = e.GetPosition(StepTree);
            if (Math.Abs(point.X - start.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - start.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var moving = candidate; candidate = null;
            try { System.Windows.DragDrop.DoDragDrop(StepTree, new System.Windows.DataObject(typeof(StepDrag), new StepDrag(this, moving)), DragDropEffects.Move); }
            finally { Clear(); }
        };
        StepTree.DragOver += (_, e) =>
        {
            Clear();
            var target = Target(e.GetPosition(StepTree));
            bool moving = Payload(e.Data) is { } drag && target != null
                && CanMoveStep(drag.Step, target.Siblings, target.Index);
            bool adding = ModulePayload(e.Data) is { } module && target != null
                && CanInsertModule(module.Key, target.Siblings, target.Index);
            bool valid = moving || adding;
            e.Handled = true; e.Effects = moving ? DragDropEffects.Move : adding ? DragDropEffects.Copy : DragDropEffects.None;
            if (!valid) return;
            var element = target!.Item?.Header as UIElement ?? StepTree;
            indicatorLayer = AdornerLayer.GetAdornerLayer(element);
            if (indicatorLayer != null) indicatorLayer.Add(indicator = new InsertionAdorner(element, target.Below));
            var scroll = DescendantScroll(StepTree);
            double y = e.GetPosition(StepTree).Y;
            if (y < 28) scroll?.LineUp();
            else if (y > StepTree.ActualHeight - 28) scroll?.LineDown();
        };
        StepTree.DragLeave += (_, _) => Clear();
        StepTree.Drop += (_, e) =>
        {
            Clear(); candidate = null;
            var target = Target(e.GetPosition(StepTree));
            bool moved = Payload(e.Data) is { } drag && target != null
                && TryMoveStep(drag.Step, target.Siblings, target.Index);
            bool added = !moved && ModulePayload(e.Data) is { } module && target != null
                && TryInsertModule(module.Key, target.Siblings, target.Index);
            e.Effects = moved ? DragDropEffects.Move : added ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
    }

    private static ScrollViewer? DescendantScroll(DependencyObject element)
    {
        if (element is ScrollViewer scroll) return scroll;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
            if (DescendantScroll(VisualTreeHelper.GetChild(element, i)) is { } child) return child;
        return null;
    }

    private IEnumerable<List<ActionProgramStep>> StepLists(List<ActionProgramStep> steps)
    {
        yield return steps;
        foreach (var step in steps)
            foreach (var list in StepLists(step.Then).Concat(StepLists(step.Else))) yield return list;
    }

    private bool CanMoveStep(ActionProgramStep moving, List<ActionProgramStep> destination, int index)
    {
        if (_debugRunning || _stepDialog != null || index < 0 || index > destination.Count) return false;
        var lists = StepLists(Program.Steps).ToArray();
        var source = lists.FirstOrDefault(list => list.Contains(moving));
        if (source == null || !lists.Contains(destination)) return false;
        // Moving a block into its own body would create a cycle and lose its enclosing flow.
        if (StepLists(moving.Then).Concat(StepLists(moving.Else)).Contains(destination)) return false;
        int from = source.IndexOf(moving);
        return !ReferenceEquals(source, destination) || index != from && index != from + 1;
    }

    internal bool TryMoveStep(ActionProgramStep moving, List<ActionProgramStep> destination, int index)
    {
        if (!CanMoveStep(moving, destination, index)) return false;
        var source = StepLists(Program.Steps).First(list => list.Contains(moving));
        int from = source.IndexOf(moving);
        if (ReferenceEquals(source, destination) && from < index) index--;
        source.RemoveAt(from); destination.Insert(index, moving);
        RefreshTree(moving);
        return true;
    }

    private bool CanInsertModule(string key, List<ActionProgramStep> destination, int index)
        => !_debugRunning && _stepDialog == null && index >= 0 && index <= destination.Count
            && ActionModules.All.Any(module => module.Key == key) && StepLists(Program.Steps).Contains(destination);

    internal bool TryInsertModule(string key, List<ActionProgramStep> destination, int index)
    {
        if (!CanInsertModule(key, destination, index)) return false;
        var step = ActionModules.Create(key);
        destination.Insert(index, step); RefreshTree(step);
        return true;
    }
}
