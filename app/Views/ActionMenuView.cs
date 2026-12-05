using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

internal static class ActionMenuView
{
    internal static MenuItem Command(string title, Action run)
    {
        var item = new MenuItem { Header = title };
        item.Click += (_, e) => { e.Handled = true; run(); };
        return item;
    }

    internal static void Append(ItemsControl menu, IReadOnlyList<ActionMenuItem> items, Action<string, bool> run, bool enabled = true)
    {
        // Build iteratively: indentation depth is user data, not a CLR call-stack budget.
        var pending = new Stack<(ItemsControl Parent, IReadOnlyList<ActionMenuItem> Items)>();
        pending.Push((menu, items));
        while (pending.TryPop(out var group))
            foreach (var node in group.Items)
            {
                if (node.Separator) { group.Parent.Items.Add(new Separator()); continue; }
                var title = node.Title.Length > 0 ? node.Title : node.Tooltip.Length > 0 ? node.Tooltip : node.Icon;
                var header = new TextBlock();
                var item = new MenuItem { Header = header, IsEnabled = enabled && (!node.IsGroup || node.Children.Count > 0) };
                header.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(MenuItem.Foreground)) { Source = item });
                System.Windows.Automation.AutomationProperties.SetName(item, title);
                if (node.Tooltip.Length > 0) item.ToolTip = node.Tooltip;
                if (node.Icon.Length > 0)
                {
                    item.Icon = ActionMessageContent.Icon("fa:" + node.Icon + (node.Color == null ? "" : ":" + node.Color), 14, item.Foreground);
                    if (node.Color == null && item.Icon is TextBlock symbol)
                        symbol.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding(nameof(MenuItem.Foreground)) { Source = item });
                }
                header.Inlines.Add(new System.Windows.Documents.Run(title));
                if (node.Children.Count > 0) pending.Push((item, node.Children));
                else if (!node.IsGroup) item.Click += (_, e) => { e.Handled = true; run(node.Parameter, Keyboard.IsKeyDown(Key.RightShift)); };
                group.Parent.Items.Add(item);
            }
    }

    internal static ContextMenu Create(ActionMenuRequest request, Action<string, bool> run, Action? edit)
    {
        var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint,
            FlowDirection = Strings.IsRightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight };
        if (!request.OnlyCustom)
        {
            menu.Items.Add(Command(Strings.Get("Btn_Run"), () => run("", false)));
            menu.Items.Add(Command(Strings.Get("Trace_Run"), () => run("", true)));
            if (edit != null) menu.Items.Add(Command(Strings.Get("Btn_Edit"), edit));
            if (request.Items.Count > 0) menu.Items.Add(new Separator());
        }
        Append(menu, request.Items, run);
        return menu;
    }
}
