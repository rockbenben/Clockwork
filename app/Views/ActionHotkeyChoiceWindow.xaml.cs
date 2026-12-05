using System.Windows;
using Clockwork.Core;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionHotkeyChoiceWindow : Window
{
    private sealed record Row(ActionHotkeySelection Selection, string Label) {
        public override string ToString() => Label;
    }
    public string? SelectedRuleId { get; private set; }
    public ActionHotkeyChoiceWindow(IReadOnlyList<ActionHotkeySelection> selections)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this);
        var labels = ActionDefinitions.ShortcutLabels(selections.Select(s => s.Action).DistinctBy(action => action.Id));
        Choices.ItemsSource = selections.Select(s => new Row(s, labels[s.Action.Id] +
            (s.Trigger.InputParameter.Length == 0 ? "" : " · " + s.Trigger.InputParameter))).ToArray();
        Choices.SelectedIndex = 0;
    }
    private void Accept(object sender, RoutedEventArgs e)
    {
        if (Choices.SelectedItem is not Row row) return;
        SelectedRuleId = row.Selection.Trigger.Id; DialogResult = true;
    }
}
