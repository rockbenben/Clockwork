using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
// UseWindowsForms 的全局 using 让 Brush 撞名，显式钉到 WPF（同 TemplateManagerWindow 的惯例）。
using Brush = System.Windows.Media.Brush;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

// 场景模板的选择界面（见 Core/ScenarioTemplates 那段说明：模板给的是「做什么」，
// 而定时自动化要的是「什么时候做」+「做什么」两样一起）。
//
// 这一扇窗**只做决定**：选中的场景交回宿主，由宿主接受动作副本与提醒。
// 理由与模板管理器一样——配置读写只有一处，而这一扇窗连「建」都不建：
// 它给出的那份场景仍是模板，真正落地时才分配独立身份。
public partial class ScenarioWindow : Window
{
    private readonly ObservableCollection<Row> _rows = new();
    private readonly Func<ActionLibraryDocument>? _catalog;

    /// <summary>用户挑中的那个场景（还没落地，落地是宿主的事）。</summary>
    public ScenarioTemplates.Scenario? Selected { get; private set; }

    /// <summary>开一次选择。返回 null 表示用户只是关掉了。</summary>
    public static ScenarioTemplates.Scenario? Show(Window? owner, Func<ActionLibraryDocument>? catalog = null)
    {
        var dlg = new ScenarioWindow(catalog) { Owner = owner, ShowActivated = owner?.ShowActivated ?? true };
        DialogForeground.Arm(dlg);
        // owner 为空时自己找位置、自己保证看得见（理由见 EditorUi.ShowModal）。
        return EditorUi.ShowModal(dlg, owner) == true ? dlg.Selected : null;
    }

    public ScenarioWindow() : this(null) { }

    internal ScenarioWindow(Func<ActionLibraryDocument>? catalog)
    {
        _catalog = catalog;
        InitializeComponent();
        FocusManager.SetFocusedElement(this, SearchBox);
        PickLibraryButton.Visibility = catalog == null ? Visibility.Collapsed : Visibility.Visible;
        Native.DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true);

        var scenarios = ScenarioTemplates.All();
        var power = scenarios.Where(sc => ScenarioTemplates.PowerOptions.Any(option => option.Key == sc.Key)).ToArray();
        _rows.Add(new Row(power[0], power));
        foreach (var sc in scenarios.Except(power)) _rows.Add(new Row(sc));
        RefreshRows();
    }

    private Row? SelectedRow => List.SelectedItem as Row;

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        if (List != null && OkBtn != null) RefreshRows();
    }

    private void RefreshRows()
    {
        var previousPower = PowerChoice.SelectedItem as ScenarioTemplates.Scenario;
        var selected = SelectedRow;
        var candidates = _rows.SelectMany(row => (row.Options ?? [row.Scenario]).Select(sc => (Row: row, Scenario: sc)));
        var libraryLabel = _catalog == null ? "" : Strings.Get("Startup_Add");
        var rows = ActionSearch.Rank(candidates, SearchBox.Text, hit => hit.Scenario.Name,
            hit => string.Join(" ", hit.Row.Name, hit.Scenario.Desc, hit.Row.Options == null ? "" : libraryLabel))
            .Select(hit => hit.Row).Distinct().ToList();
        List.ItemsSource = rows;
        if (selected != null && rows.Contains(selected)) List.SelectedItem = selected;
        else List.SelectedIndex = rows.Count > 0 ? 0 : -1;
        SelectMatchingPowerOption(previousPower);
        UpdateOkButton();
        EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void List_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var options = SelectedRow?.Options;
        PowerPanel.Visibility = options == null ? Visibility.Collapsed : Visibility.Visible;
        PowerChoice.ItemsSource = options;
        SelectMatchingPowerOption(null);
        UpdateOkButton();
    }

    private void SelectMatchingPowerOption(ScenarioTemplates.Scenario? previous)
    {
        if (SelectedRow?.Options is not { } options) return;
        var matches = ActionSearch.Rank(options, SearchBox.Text, sc => sc.Name, sc => sc.Desc);
        if (matches.Count == 1) PowerChoice.SelectedItem = matches[0];
        else PowerChoice.SelectedItem = previous != null && (matches.Count == 0 || matches.Contains(previous)) ? previous : null;
    }

    private void PowerChoice_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateOkButton();

    private void UpdateOkButton() => OkBtn.IsEnabled = SelectedRow is { } row
        && (row.Options == null || PowerChoice.SelectedItem != null);

    private void PickLibraryAction(object sender, RoutedEventArgs e)
    {
        if (_catalog == null || SelectedRow?.Options == null) return;
        try
        {
            var catalog = _catalog();
            var id = ActionTextToolPicker.PickAction(this, "SelectActionId", ActionTextTools.ActionItems(catalog),
                () => false, manageForeground: ShowActivated);
            if (id == null) return;
            var action = catalog.Resolve(id);
            Selected = new("library", action.Name, action.Description, action, SelectedRow.Scenario.Time, "once", UseLibraryAction: true);
        }
        catch (Exception error) { BrandDialog.Warn(this, Title, error.Message); return; }
        DialogResult = true;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        var row = SelectedRow;
        if (row == null) return;
        Selected = row.Options == null ? row.Scenario : PowerChoice.SelectedItem as ScenarioTemplates.Scenario;
        if (Selected == null) return;
        DialogResult = true;
    }

    private void List_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(List, source) is ListBoxItem)
        {
            if (SelectedRow?.Options != null && PowerChoice.SelectedItem == null)
            {
                PowerChoice.Focus();
                PowerChoice.IsDropDownOpen = true;
            }
            else Ok_Click(sender, e);
        }
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private sealed class Row
    {
        public Row(ScenarioTemplates.Scenario sc, ScenarioTemplates.Scenario[]? options = null)
        {
            Scenario = sc; Options = options;
            // 与面板上那一格、模板管理器那一行同一个画法（IconVisual → PanelIcon），
            // 不是各画一遍再指望它们一致。
            var brush = (Brush)System.Windows.Application.Current.TryFindResource("BrushAccentText");
            Icon = IconVisual.Make(PanelIcon.Resolve(sc.Action), 17, brush);
            // 角标 = 这个场景的**默认时刻**。用提醒那一套摘要（ReminderDisplay），
            // 而不是自己拼一句「每天 09:00」——那一句在各语言里的写法就在那一份里。
            var seed = ScenarioTemplates.Instantiate(sc).Reminder;
            Badge = ReminderDisplay.ScheduleSummary(seed);
        }

        public ScenarioTemplates.Scenario Scenario { get; }
        public ScenarioTemplates.Scenario[]? Options { get; }
        public string Name => Options == null ? Scenario.Name : Strings.Get("Tab_Reminder");
        public string Desc => Options == null ? Scenario.Desc : string.Join(" · ", Options.Select(sc => sc.Name));

        /// <summary>图标元素（不是码位文本）。存的是码位，画出来才是它长得什么样。</summary>
        public FrameworkElement Icon { get; }

        public string Badge { get; }
    }
}
