using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Clockwork.Core;
using Clockwork.I18n;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Views;

internal static class SubprogramBindingRepairPanel
{
    internal static void Add(StackPanel panel, ActionProgramStep step, ActionSubprogram target, Action changed)
    {
        var missing = MissingCallBinding.Find(step, target).ToArray();
        if (missing.Length == 0) return;
        panel.Children.Add(new TextBlock { Text = Strings.Get("Call_RepairHint"), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 8, 0, 4) });
        foreach (var binding in missing)
        {
            string title = Strings.Get(binding.Output ? "Flow_SubprogramOutput" : "Flow_SubprogramInput") + " · " + binding.Name;
            string value = binding.Output ? step.Outputs[binding.Key] : step.Inputs[binding.Key].Variable.Length > 0
                ? "{" + step.Inputs[binding.Key].Variable + "}" : step.Inputs[binding.Key].Value;
            var label = new TextBlock { Text = title + (binding.Output ? "  →  " : "  ←  ") + value, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = title + "\n" + value, Margin = new Thickness(0, 4, 0, 3) };
            panel.Children.Add(label);
            var controls = new DockPanel();
            var remove = new Button { Content = Strings.Get("Call_Disconnect"), Tag = "remove:" + binding.Key };
            AutomationProperties.SetName(remove, Strings.Get("Call_Disconnect") + " · " + title);
            remove.Click += (_, _) => { binding.Replace(step, target, null); changed(); };
            DockPanel.SetDock(remove, Dock.Right);
            controls.Children.Add(remove);
            var choices = binding.Replacements(step, target).ToArray();
            if (choices.Length > 0)
            {
                var move = new ComboBox { ItemsSource = choices.Prepend(Strings.Get("Call_Rebind")).ToArray(), SelectedIndex = 0, Tag = "replace:" + binding.Key,
                    Margin = new Thickness(0, 0, 6, 0), ToolTip = Strings.Get("Call_Rebind") };
                AutomationProperties.SetName(move, Strings.Get("Call_Rebind") + " · " + title);
                move.SelectionChanged += (_, _) => {
                    if (move.SelectedIndex > 0 && move.SelectedItem is string name) { binding.Replace(step, target, name); changed(); }
                };
                controls.Children.Add(move);
            }
            else controls.LastChildFill = false;
            panel.Children.Add(controls);
        }
    }
}
