using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.ViewModels;

namespace Clockwork.Views;

public partial class ActionCombineWindow : Window
{
    private readonly List<Choice> _choices;
    private readonly ObservableCollection<Choice> _order = [];
    private readonly int _minimum;

    internal ActionCombineWindow(IEnumerable<ActionRow> rows, string? selectedId = null)
        : this(rows, selectedId == null ? [] : [selectedId], forTask: false) { }

    internal static ActionCombineWindow ForTask(ActionLibraryDocument catalog, IEnumerable<string> selectedIds)
        => new(catalog.Actions.Select(action => new ActionRow(action, false, _ => { })), selectedIds, forTask: true);

    private ActionCombineWindow(IEnumerable<ActionRow> rows, IEnumerable<string> selectedIds, bool forTask)
    {
        _minimum = forTask ? 1 : 2;
        _choices = rows.Select(row => new Choice(row, Toggle)).ToList();
        InitializeComponent();
        Native.DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true);
        if (forTask)
        {
            Title = Strings.Get("Task_PickActions").TrimEnd('…');
            PickHint.Text = Strings.Get("Task_PickActionsHint");
        }
        Order.ItemsSource = _order;
        var byId = _choices.ToDictionary(choice => choice.Row.Action.Id, StringComparer.Ordinal);
        foreach (string id in selectedIds.Distinct(StringComparer.Ordinal))
        {
            if (!byId.TryGetValue(id, out var selected))
            {
                if (!forTask) continue;
                // Keep missing entries visible in the order until the user explicitly removes them.
                var missing = new ActionDefinition { Id = id, Name = Strings.Lf("Flow_ActionMissing", id) };
                selected = new Choice(new ActionRow(missing, false, _ => { }), Toggle, available: false);
            }
            selected.IsChosen = true;
        }
        RefreshSearch();
        UpdateControls();
    }

    internal string[] OrderedIds => _order.Select(choice => choice.Row.Action.Id).ToArray();

    internal sealed class Choice(ActionRow row, Action<Choice> toggle, bool available = true) : ObservableObject
    {
        private bool _isChosen;
        public ActionRow Row { get; } = row;
        public bool Available { get; } = available;
        public string Detail { get; } = row.HasDescription ? row.Description : row.Summary == row.Name ? "" : row.Summary;
        public bool IsChosen
        {
            get => _isChosen;
            set { if (SetProperty(ref _isChosen, value)) toggle(this); }
        }
    }

    private void RefreshSearch()
    {
        var matches = ActionSearch.Rank(_choices, SearchBox.Text, choice => choice.Row.Name,
            choice => $"{choice.Row.Description} {choice.Row.KindLabel} {choice.Row.Summary}");
        Library.ItemsSource = matches;
        EmptyHint.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (EmptyHint != null) RefreshSearch();
    }

    private void Library_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Space || Library.SelectedItem is not Choice choice) return;
        if (!e.IsRepeat) choice.IsChosen = !choice.IsChosen;
        e.Handled = true;
    }

    private void Toggle(Choice choice)
    {
        if (choice.IsChosen)
        {
            _order.Add(choice);
            Order.SelectedItem = choice;
            Order.ScrollIntoView(choice);
        }
        else
        {
            int index = _order.IndexOf(choice);
            _order.RemoveAt(index);
            if (Order.SelectedIndex < 0) Order.SelectedIndex = Math.Min(index, _order.Count - 1);
        }
        UpdateControls();
    }

    private void UpdateControls()
    {
        int index = Order.SelectedIndex;
        OrderTitle.Text = Strings.Lf("Combine_Order", _order.Count);
        MoveUp.IsEnabled = index > 0;
        MoveDown.IsEnabled = index >= 0 && index < _order.Count - 1;
        Uncheck.IsEnabled = index >= 0;
        OkBtn.IsEnabled = _order.Count >= _minimum && _order.All(choice => choice.Available);
    }

    private void Order_Changed(object sender, SelectionChangedEventArgs e) => UpdateControls();

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        int index = Order.SelectedIndex;
        int next = index + (sender == MoveUp ? -1 : 1);
        if (index < 0 || next < 0 || next >= _order.Count) return;
        var choice = _order[index];
        _order.Move(index, next);
        Order.SelectedItem = choice;
        Order.ScrollIntoView(choice);
        UpdateControls();
    }

    private void Uncheck_Click(object sender, RoutedEventArgs e)
    {
        if (Order.SelectedItem is Choice choice) choice.IsChosen = false;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (OkBtn.IsEnabled) DialogResult = true;
    }
}
