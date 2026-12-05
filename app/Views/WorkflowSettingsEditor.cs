using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using Clockwork.Core;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Views;

public sealed class WorkflowSettingsEditor : StackPanel
{
    internal void ShowSettings(ActionProgram? program, string? builtinKey = null)
    {
        Children.Clear();
        foreach (var variable in program?.Variables ?? [])
        {
            if (string.IsNullOrWhiteSpace(variable.SettingLabel)) continue;
            System.Windows.Controls.Control field;
            if (builtinKey == "keys" && variable.Name == "chord")
                field = BasicOperationEditor.KeyBox(variable.DefaultValue, value => variable.DefaultValue = value);
            else if (variable.SettingChoices is { Count: > 0 } choices && choices.ContainsKey(variable.DefaultValue))
            {
                var combo = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Value",
                    SelectedValuePath = "Key", SelectedValue = variable.DefaultValue };
                combo.SelectionChanged += (_, _) => { if (combo.SelectedValue is string key) variable.DefaultValue = key; };
                field = combo;
            }
            else if (variable.Type == ActionValueType.Boolean && bool.TryParse(variable.DefaultValue, out bool enabled))
            {
                var check = new System.Windows.Controls.CheckBox { IsChecked = enabled, Margin = new Thickness(0, 10, 0, 0),
                    Content = variable.SettingLabel };
                check.Checked += (_, _) => variable.DefaultValue = "true";
                check.Unchecked += (_, _) => variable.DefaultValue = "false";
                field = check;
            }
            else
            {
                var box = new TextBox { Text = variable.DefaultValue, AcceptsReturn = variable.Type == ActionValueType.List,
                    TextWrapping = variable.Type == ActionValueType.List ? TextWrapping.Wrap : TextWrapping.NoWrap,
                    MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                box.TextChanged += (_, _) => variable.DefaultValue = box.Text;
                field = box;
            }
            AutomationProperties.SetName(field, variable.SettingLabel);
            if (field is not System.Windows.Controls.CheckBox)
                Children.Add(new TextBlock { Text = variable.SettingLabel, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4) });
            Children.Add(field);
        }
        Visibility = Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }
}
