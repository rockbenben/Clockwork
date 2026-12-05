using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Clockwork.Services;
using Brush = System.Windows.Media.Brush;
using Button = System.Windows.Controls.Button;
using DragEventArgs = System.Windows.DragEventArgs;
using DragDropEffects = System.Windows.DragDropEffects;
using MouseEventArgs = System.Windows.Input.MouseEventArgs;
using Point = System.Windows.Point;

namespace Clockwork.Views;

public partial class ActionPanelWindow : Window
{
    private sealed record ScopeOption(string? Id, string Label, string Detail)
    {
        public string Display => Label + " · " + Detail;
    }
    private sealed record Option(string Id, string Label) { public override string ToString() => Label; }
    private sealed class GroupRow(ActionPanelGroup? group, ActionLibraryDocument document,
        int columns, double cellWidth, double cellHeight, double viewportHeight,
        string? heading = null, string? scopeId = "", bool pinnedBand = false) : INotifyPropertyChanged
    {
        public string Id => group?.Id ?? "";
        public string Label => heading ?? group?.Name ?? Strings.Get("Flow_DefaultPanelGroup");
        public string DisplayLabel => PanelLayout.SingleLineLabel(Label);
        public string? ScopeId => pinnedBand || group?.IsGlobal == true ? null : group?.SceneId ?? scopeId;
        public string Scope => ActionPanelLayout.PanelScopeLabel(document, group);
        public string Display => heading ?? Label + " · " + Scope;
        public int Columns => columns;
        public double PreferredCellWidth { get; } = cellWidth;
        public double CellWidth { get; private set; } = cellWidth;
        public double CellHeight => cellHeight;
        public double GridWidth => Columns * CellWidth;
        public double CardContentWidth => GridWidth + SystemParameters.VerticalScrollBarWidth;
        public double HeightLimit { get; } = viewportHeight;
        public double ViewportHeight { get; private set; } = viewportHeight;
        public bool IsPinnedBand => pinnedBand;
        public Visibility OptionsVisibility => pinnedBand ? ActiveGroup?.OptionsVisibility ?? Visibility.Collapsed
            : group != null ? Visibility.Visible : Visibility.Collapsed;
        public Visibility HeadingVisibility => pinnedBand || Choices.Length <= 1 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PickerVisibility => Choices.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility EmptyVisibility => heading != null && !pinnedBand ? Visibility.Visible : Visibility.Collapsed;
        public GroupRow[] Choices { get; set; } = [];
        public GroupRow? ActiveGroup { get; set; }
        public List<(GroupRow Group, int Start)> Starts { get; } = [];
        public Row[] Tiles { get; set; } = [];
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new(null));
        public void SetViewportHeight(double height)
        {
            if (ViewportHeight == height) return;
            ViewportHeight = height;
            PropertyChanged?.Invoke(this, new(nameof(ViewportHeight)));
        }
        public void FitWidth(double width)
        {
            double cell = Math.Min(PreferredCellWidth, Math.Max(1, width / Columns));
            if (CellWidth == cell) return;
            CellWidth = cell;
            PropertyChanged?.Invoke(this, new(nameof(CellWidth)));
            PropertyChanged?.Invoke(this, new(nameof(GridWidth)));
            PropertyChanged?.Invoke(this, new(nameof(CardContentWidth)));
        }
    }
    private sealed class Row(ActionPanelLocation location, ActionLibraryDocument document, PanelTileMetrics metrics, Brush foreground, int slot) : INotifyPropertyChanged
    {
        public ActionPanelLocation Location { get; } = location;
        public int Slot { get; } = slot;
        public int DisplaySlot { get; set; } = slot;
        private ActionDefinition? Action => Location.Template != null ? Location.Resolve(document) : document.Actions.FirstOrDefault(action => action.Id == Location.ActionId);
        public string Title => string.IsNullOrWhiteSpace(Location.Label) ? Location.DirectLaunch?.Name ?? Action?.Name ?? "" : Location.Label;
        public StackPanel TileContent => IconVisual.MakePanelTileContent(
            ActionPanelBuilder.IconFor(Location, Action), Title, metrics, foreground).Content;
        public Thickness Spacing => new(PanelMetrics.TileGap);
        public double Height => metrics.Height;
        public bool IsTileEnabled => Location.Enabled;
        public bool IsSelected { get; set; }
        public override string ToString() => Title;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this, new(null));
    }
    private readonly IReadOnlyDictionary<string, PanelUsageStore.TileUsage> _usage;
    private readonly Action? _resetUsage;
    private readonly string? _initialAction;
    private PanelLook _look;
    private readonly Brush _tileForeground;
    private const string TileDragFormat = "Clockwork.PanelLocationId";
    private ActionPanelLocation? _pressedTile, _draggingTile;
    private PanelSlotGrid? _dropGrid;
    private Point _dragOrigin;
    private string? _groupId;
    private string? _scopeId;
    private string _contextScopeId = "";
    private string? _contextGroupId;
    private string? _pinnedGroupId;
    private List<GroupRow> _groups = [];
    private GroupRow? _globalBand, _contextBand;
    private ActionPanelLocation? _location;
    private Row? _tileRow;
    private ActionPanelGroup? _group;
    private ActionScene? _scene;
    private bool? _inspectorPreference;
    private System.Windows.Size _workspaceSize;
    private bool _stackedLayout;
    private GridLength _stackedBandsHeight = new(3, GridUnitType.Star);
    private GridLength _stackedDetailsHeight = new(2, GridUnitType.Star);
    private const double InspectorMinWidth = 232;
    private const double StackedPaneMinHeight = 96;
    private bool _refreshing = true;
    private bool _embedded;
    private bool _scenesOnly;
    private bool _saving;
    private Window? _hostWindow;
    private Window DialogOwner => _hostWindow ?? this;
    public ActionLibraryDocument Document { get; private set; }
    private Action<ActionLibraryDocument>? _save;
    private readonly Action<PanelLook>? _onLookChanged;
    private readonly AppSettings? _panelSettings;
    private readonly Action? _savePanelSettings;
    public ActionPanelWindow(ActionLibraryDocument document, IReadOnlyDictionary<string, PanelUsageStore.TileUsage>? usage = null,
        Action? resetUsage = null, string? groupId = null, string? actionId = null, Action<ActionLibraryDocument>? save = null,
        string? locationId = null, PanelLook? look = null, Action<PanelLook>? onLookChanged = null,
        AppSettings? panelSettings = null, Action? savePanelSettings = null)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, fitWidth: true);
        Document = ConfigStore.DeepClone(document); _usage = usage ?? new Dictionary<string, PanelUsageStore.TileUsage>();
        _resetUsage = resetUsage; _initialAction = actionId; _save = save;
        _onLookChanged = onLookChanged;
        _panelSettings = panelSettings;
        _savePanelSettings = savePanelSettings;
        _look = look ?? new();
        _tileForeground = (Brush)FindResource("BrushPaper");
        LookColumnsCombo.ItemsSource = NumberOptions(PanelMetrics.MinColumns, PanelMetrics.MaxColumns);
        LookRowsCombo.ItemsSource = NumberOptions(1, PanelMetrics.MaxScreenRows);
        int screenRows = Math.Clamp(_look.TopRows + _look.BottomRows, 1, PanelMetrics.MaxScreenRows);
        LookRowsCombo.SelectedValue = screenRows;
        LookTopRowsCombo.ItemsSource = NumberOptions(1, screenRows);
        LookTopRowsCombo.SelectedValue = Math.Clamp(_look.TopRows, 1, screenRows);
        LookTileSizeCombo.ItemsSource = PanelMetrics.Sizes
            .Select(size => new ComboBoxItem { Content = Strings.Get("Size_" + size), Tag = size }).ToArray();
        LookColumnsCombo.SelectedValue = PanelMetrics.ClampColumns(_look.Columns);
        LookTileSizeCombo.SelectedValue = PanelMetrics.NormalizeSize(_look.TileSize);
        LookIconOnlyChk.IsChecked = _look.IconOnly;
        LookShowOpsChk.IsChecked = _look.ShowOps;
        LookLeftTabsChk.IsChecked = _look.LeftTabs;
        LookTopTabsChk.IsChecked = _look.TopTabs;
        if (panelSettings != null && savePanelSettings != null)
        {
            ActivationCard.Visibility = Visibility.Visible;
            PanelOnChk.IsChecked = panelSettings.PanelEnabled;
            MiddleLongPressChk.IsChecked = panelSettings.PanelMiddleLongPress;
            LongPressMsBox.Text = panelSettings.PanelLongPressMs.ToString(CultureInfo.InvariantCulture);
            ActivationOptions.Visibility = panelSettings.PanelEnabled ? Visibility.Visible : Visibility.Collapsed;
            KeyCaptureBox.Attach(PanelHotkeyBox, HotkeyCapture.KeyCaptureMode.Hotkey, null,
                () => panelSettings.PanelHotkey,
                combo => { panelSettings.PanelHotkey = combo; savePanelSettings(); });
        }
        DirectLaunchEditor.TargetBox.LostFocus += RefreshLabels;
        ResetUsageButton.Visibility = resetUsage == null ? Visibility.Collapsed : Visibility.Visible;
        var saveBinding = new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Save,
            (_, _) => SavePanel(this, new RoutedEventArgs()));
        var saveKey = new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Save,
            System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control);
        RootContent.CommandBindings.Add(saveBinding);
        RootContent.InputBindings.Add(saveKey);
        CommandBindings.Add(saveBinding);
        InputBindings.Add(saveKey);
        var initial = groupId == null && actionId == null && locationId == null ? null
            : Document.PanelLocations.FirstOrDefault(p => (groupId == null || p.GroupId == groupId)
            && (actionId == null || p.ActionId == actionId) && (locationId == null || p.Id == locationId));
        _scopeId = "";
        RefreshAll(initial, groupId);
        if (initial != null && (actionId != null || locationId != null)) OpenInspector();
        Loaded += (_, _) =>
        {
            ActionReferencesWindow.SetDraftHint(this, DraftHint);
            if (initial != null) ScrollToSelectedTile();
        };
    }

    internal UIElement DetachForMainHost(Window hostWindow, Action<ActionLibraryDocument> save)
    {
        _embedded = true;
        _hostWindow = hostWindow;
        _save = save;
        Content = null;
        RootContent.Margin = new Thickness(2, 6, 2, 2);
        CancelButton.Visibility = Visibility.Collapsed;
        SaveButton.Content = Strings.Get("Autostart_Apply");
        SaveButton.Margin = new Thickness(0);
        DraftHint.Visibility = Visibility.Collapsed;
        return RootContent;
    }

    internal bool HasDraftChanges(ActionLibraryDocument original)
    {
        Capture();
        return !ActionLibrary.DraftMatches(Document, original);
    }

    internal void ReloadDocument(ActionLibraryDocument fresh) => UseDocument(ConfigStore.DeepClone(fresh));

    private void UseDocument(ActionLibraryDocument draft)
    {
        Document = draft;
        if (_contextScopeId.Length > 0 && !Document.Scenes.Any(scene => scene.Id == _contextScopeId))
        {
            if (_scopeId == _contextScopeId) _scopeId = "";
            _contextScopeId = "";
            _contextGroupId = null;
        }
        RefreshAll(location: _location != null ? Document.PanelLocations.FirstOrDefault(p => p.Id == _location.Id) : null,
            groupId: _groupId, scene: Document.Scenes.FirstOrDefault(scene => scene.Id == _scene?.Id));
    }

    internal bool ApplySavedTileOrder(ActionPanelMove move)
    {
        Capture();
        // An open shared-action editor still uses the previous document as its merge base.
        var reordered = ConfigStore.DeepClone(Document);
        if (!ActionPanelLayout.MoveLocation(reordered, move)) return false;
        UseDocument(reordered);
        return true;
    }

    internal void FocusLocation(string? groupId, string? locationId)
    {
        var initial = groupId == null && locationId == null ? null
            : Document.PanelLocations.FirstOrDefault(p => (groupId == null || p.GroupId == groupId)
            && (locationId == null || p.Id == locationId));
        if (initial != null || groupId != null)
        {
            Capture();
            RefreshAll(initial, groupId);
            if (initial != null && locationId != null) OpenInspector();
            if (initial != null) ScrollToSelectedTile();
        }
    }

    private void Capture()
    {
        // Closing can move focus after validation; do not overwrite normalized values with form text.
        if (DialogResult == true || _saving) return;
        if (_location != null)
        {
            _location.Enabled = EnabledBox.IsChecked == true;
            if (GroupPicker.SelectedValue is string groupId && groupId != _location.GroupId) MoveTile(_location, groupId);
            int afterDelay = int.TryParse(AfterDelayBox.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int after) ? after : -1;
            if (_location.DirectLaunch is { } launch)
            {
                DirectLaunchEditor.Capture();
                launch.AfterDelayMs = afterDelay;
            }
            else
            {
                if (_location.Template != null) TemplateSettings.Capture();
                else _location.ActionId = ActionPicker.SelectedValue as string ?? _location.ActionId;
                _location.AfterDelayMs = afterDelay;
            }
            _location.Label = TitleBox.Text.Trim();
            _location.InputParameter = ParameterBox.Text;
        }
        if (_group != null) _group.Name = GroupNameBox.Text;
        if (_scene != null) { _scene.Name = SceneNameBox.Text; _scene.Process = ProcessBox.Text; }
    }
    private void RefreshAll(ActionPanelLocation? location = null, string? groupId = null, ActionScene? scene = null)
    {
        var target = location?.GroupId ?? groupId;
        location ??= _location; scene ??= _scene; _refreshing = true;
        var scopes = new[] { new ScopeOption(null, Strings.Get("Panel_Global"), Strings.Get("Panel_GlobalImpact")),
                new ScopeOption("", Strings.Get("Panel_Common"), Strings.Get("Panel_CommonImpact")) }
            .Concat(Document.Scenes.Select(item => new ScopeOption(item.Id, item.Name, item.Process))).ToArray();
        var metrics = PanelMetrics.For(_look.TileSize, _look.IconOnly);
        int columns = PanelMetrics.ClampColumns(_look.Columns);
        double cellWidth = metrics.Width + PanelMetrics.TileGap * 2;
        double rowHeight = PanelMetrics.RowHeight(_look.TileSize, _look.IconOnly);
        double pinnedHeight = Math.Max(1, PanelMetrics.ClampRows(_look.TopRows)) * rowHeight;
        double contextHeight = Math.Max(1, PanelMetrics.ClampRows(_look.BottomRows)) * rowHeight;
        _groups = Document.PanelGroups.Select(group => new GroupRow(group, Document, columns, cellWidth, rowHeight,
            group.IsGlobal ? pinnedHeight : contextHeight)).ToList();
        if (target == "" || Document.PanelLocations.Any(tile => tile.GroupId.Length == 0)
            || !_groups.Any(group => group.ScopeId == ""))
            _groups.Add(new(null, Document, columns, cellWidth, rowHeight, contextHeight));
        if (target != null && _groups.FirstOrDefault(group => group.Id == target) is { } targetGroup)
        {
            _groupId = target;
            _scopeId = targetGroup.ScopeId;
        }
        if (_scopeId != null && _contextScopeId != _scopeId)
        {
            _contextScopeId = _scopeId;
            _contextGroupId = null;
        }
        if (_scopeId != null && _groupId != null) _contextGroupId = _groupId;
        if (_scopeId == null && _groupId != null) _pinnedGroupId = _groupId;

        var locationsByPage = Document.PanelLocations.ToLookup(p => p.GroupId);
        var panelText = (Brush)FindResource("BrushPanelText");
        foreach (var page in _groups)
            page.Tiles = ActionPanelLayout.Cells(locationsByPage[page.Id])
                .Select(pair => new Row(pair.Value, Document, metrics, panelText, pair.Key)).ToArray();

        var pinned = _groups.Where(group => group.ScopeId == null).ToArray();
        _globalBand = new(null, Document, columns, cellWidth, rowHeight, pinnedHeight,
            Strings.Get("Panel_Global"), pinnedBand: true)
        {
            Choices = pinned,
            ActiveGroup = pinned.FirstOrDefault(group => group.Id == _pinnedGroupId) ?? pinned.FirstOrDefault(),
        };
        var pinnedTiles = new List<Row>();
        int start = 0;
        foreach (var group in pinned.Where(group => group.Tiles.Length > 0))
        {
            _globalBand.Starts.Add((group, start));
            foreach (var tile in group.Tiles)
            {
                tile.DisplaySlot = start + tile.Slot;
                pinnedTiles.Add(tile);
            }
            start += group.Tiles[^1].Slot + 1;
        }
        _globalBand.Tiles = pinnedTiles.ToArray();

        var context = _groups.Where(group => group.ScopeId == _contextScopeId).ToArray();
        _contextBand = context.FirstOrDefault(group => group.Id == _contextGroupId) ?? context.FirstOrDefault();
        if (_contextBand != null)
        {
            _contextGroupId = _contextBand.Id;
            _contextBand.Choices = context;
            _contextBand.ActiveGroup = _contextBand;
        }
        else
        {
            var scope = scopes.FirstOrDefault(item => item.Id == _contextScopeId) ?? scopes[1];
            _contextBand = new(null, Document, columns, cellWidth, rowHeight, contextHeight, scope.Label, scope.Id);
        }

        var selectedBand = _scopeId == null ? _globalBand : _contextBand;
        var selectedPage = selectedBand.ActiveGroup;
        _groupId = selectedPage?.Id;
        ScopeSelector.ItemsSource = scopes;
        UpdateSelectedScope();
        GroupList.ItemsSource = new[] { _globalBand, _contextBand };
        FitBandViewports();
        SceneList.ItemsSource = Document.Scenes.ToList();
        GroupPicker.ItemsSource = _groups;
        ScenePicker.ItemsSource = scopes;
        GroupList.SelectedItem = selectedBand;
        SceneList.SelectedItem = Document.Scenes.Contains(scene!) ? scene : Document.Scenes.FirstOrDefault();
        SetTileRow(selectedPage?.Tiles.FirstOrDefault(row => row.Location == location) ?? selectedPage?.Tiles.FirstOrDefault());
        ShowLocation(); ShowGroup(); ShowScene();
        _refreshing = false;
    }
    private bool GroupExists(string id) => id.Length == 0 || Document.PanelGroups.Any(group => group.Id == id);

    private void GroupList_SizeChanged(object sender, SizeChangedEventArgs e) => FitBandViewports();

    private void FitBandViewports()
    {
        if (_globalBand is not { } upper || _contextBand is not { } lower || GroupList.ActualHeight <= 0) return;
        // Account for the two headers, card borders and spacing.
        const double chrome = 112;
        double row = upper.CellHeight;
        int available = Math.Max(2, (int)Math.Floor((GroupList.ActualHeight - chrome) / row));
        double top = Math.Min(upper.HeightLimit, (available - 1) * row);
        upper.SetViewportHeight(top);
        lower.SetViewportHeight(Math.Min(lower.HeightLimit, available * row - top));
    }

    private bool _updatingActions;

    private static ComboBoxItem[] NumberOptions(int first, int last)
        => Enumerable.Range(first, last - first + 1)
            .Select(number => new ComboBoxItem { Content = number.ToString(CultureInfo.InvariantCulture), Tag = number }).ToArray();

    private void Activation_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing || _panelSettings is not { } settings || _savePanelSettings == null) return;
        bool enabled = PanelOnChk.IsChecked == true;
        bool middle = MiddleLongPressChk.IsChecked == true;
        int threshold = int.TryParse(LongPressMsBox.Text.Trim(), out int ms)
            ? StepHelpers.ClampLongPressMs(ms) : settings.PanelLongPressMs;
        LongPressMsBox.Text = threshold.ToString(CultureInfo.InvariantCulture);
        if (settings.PanelEnabled == enabled && settings.PanelMiddleLongPress == middle && settings.PanelLongPressMs == threshold) return;
        settings.PanelEnabled = enabled;
        settings.PanelMiddleLongPress = middle;
        settings.PanelLongPressMs = threshold;
        ActivationOptions.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        _savePanelSettings();
    }

    private void LookSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_refreshing) return;
        Capture();
        if (LookColumnsCombo.SelectedValue is not int columns
            || LookTileSizeCombo.SelectedValue is not string tileSize
            || LookRowsCombo.SelectedValue is not int rows) return;
        int top = Math.Min((int?)LookTopRowsCombo.SelectedValue ?? 1, rows);
        if (sender == LookRowsCombo)
        {
            _refreshing = true;
            LookTopRowsCombo.ItemsSource = NumberOptions(1, rows);
            LookTopRowsCombo.SelectedValue = top;
            _refreshing = false;
        }
        var (upper, lower) = PanelMetrics.BandsOf(rows, top);
        _look = _look with { Columns = columns, TileSize = tileSize, IconOnly = LookIconOnlyChk.IsChecked == true,
            ShowOps = LookShowOpsChk.IsChecked == true, TopRows = upper, BottomRows = lower,
            LeftTabs = LookLeftTabsChk.IsChecked == true, TopTabs = LookTopTabsChk.IsChecked == true };
        _onLookChanged?.Invoke(_look);
        RefreshAll();
    }

    private void PopulateActionPicker()
    {
        _updatingActions = true;
        try
        {
            string query = ActionFilterBox?.Text.Trim() ?? "";
            string? selectedId = _location?.ActionId;
            var filtered = Document.Actions.Where(a => query.Length == 0
                || a.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || a.Description.Contains(query, StringComparison.OrdinalIgnoreCase)
                || a.Id == selectedId).ToList();
            ActionPicker.ItemsSource = filtered;
            ActionPicker.SelectedValue = selectedId;
        }
        finally { _updatingActions = false; }
    }

    private ActionDefinition? SelectedTileAction() => _location == null ? null
        : _location.Template != null ? _location.Resolve(Document) : Document.Actions.FirstOrDefault(action => action.Id == _location.ActionId);

    private void RefreshTilePreview()
    {
        TileIconButton.Content = _location == null ? null
            : IconVisual.Make(ActionPanelBuilder.IconFor(_location, SelectedTileAction()), 22, _tileForeground);
        TileIconButton.IsEnabled = _location != null;
    }

    private void PickTileIcon(object sender, RoutedEventArgs e)
    {
        if (_location is not { } location) return;
        var launch = location.DirectLaunch;
        if (IconPickerWindow.Pick(DialogOwner, launch?.Icon ?? location.Icon) is not { } icon) return;
        if (launch != null) launch.Icon = icon;
        else location.Icon = icon;
        RefreshTilePreview();
        _tileRow?.Refresh();
    }

    private void ActionFilter_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_refreshing) return;
        PopulateActionPicker();
    }

    private void ActionPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _updatingActions || DialogResult == true) return;
        RefreshLabels(sender, new RoutedEventArgs());
    }

    private void ShowLocation()
    {
        var previous = _location;
        _location = _tileRow?.Location; LocationEditor.IsEnabled = _location != null;
        if (previous != _location) LocationScroll.ScrollToTop();
        LocationEditor.Visibility = _location == null ? Visibility.Collapsed : Visibility.Visible;
        EditorUi.Vis(TileDetails, _location != null);
        if (_location != null) TileDetails.Header = Strings.Get("Btn_Edit") + " · " + _tileRow!.Title;
        UpdateGroupLayout();
        EnabledBox.IsChecked = _location?.Enabled ?? false; GroupPicker.SelectedValue = _location?.GroupId ?? "";
        PopulateActionPicker();
        TitleBox.Text = _location?.Label ?? ""; ParameterBox.Text = _location?.InputParameter ?? "";
        ParameterExpander.IsExpanded = !string.IsNullOrEmpty(_location?.InputParameter);
        var launch = _location?.DirectLaunch;
        TemplateSettings.Show(_location?.Template, Document, () => { Capture(); return _location!.Resolve(Document); }, call =>
        {
            _location!.Template = call;
            RefreshTileLabels();
        });
        SharedTarget.Visibility = launch == null && _location?.Template == null ? Visibility.Visible : Visibility.Collapsed;
        DirectTarget.Visibility = launch == null ? Visibility.Collapsed : Visibility.Visible;
        EditSharedActionButton.Visibility = launch == null ? Visibility.Visible : Visibility.Collapsed;
        EditSharedActionButton.IsEnabled = launch == null && !string.IsNullOrEmpty(_location?.ActionId);
        DirectLaunchEditor.SetOperation(launch?.Operation);
        AfterDelayBox.Text = (launch?.AfterDelayMs ?? _location?.AfterDelayMs ?? 0).ToString(CultureInfo.InvariantCulture);
        RefreshTilePreview();
        var usage = _location == null ? null : _usage.GetValueOrDefault(ActionPanelLayout.UsageKey(_location.Id));
        UsageText.Text = Strings.Lf("Panel_UsageCount", usage?.Clicks ?? 0);
        if (usage?.LastUsedUnixMs > 0)
            try { UsageText.Text += " · " + Strings.Lf("Flow_PositionLastUsed", DateTimeOffset.FromUnixTimeMilliseconds(usage.LastUsedUnixMs).ToLocalTime().ToString("g", CultureInfo.CurrentCulture)); }
            catch (ArgumentOutOfRangeException) { }
    }
    private void ShowGroup()
    {
        _group = Document.PanelGroups.FirstOrDefault(group => group.Id == _groupId);
        GroupReferencesButton.IsEnabled = DeleteGroupButton.IsEnabled = _group != null;
        var groups = ScopeGroups();
        int index = Array.FindIndex(groups, item => item.Id == _groupId);
        GroupUpButton.IsEnabled = _group != null && index > 0;
        GroupDownButton.IsEnabled = _group != null && index >= 0 && index + 1 < groups.Length
            && groups[index + 1].Id.Length > 0;
        ScenePicker.SelectedItem = ScenePicker.Items.OfType<ScopeOption>().FirstOrDefault(scope => scope.Id == _scopeId);
        GroupNameBox.Text = _group?.Name ?? "";
    }
    private void TileDetails_Changed(object sender, RoutedEventArgs e)
    {
        // State changes made by the layout already agree with the policy, so only record explicit overrides.
        if (!ReferenceEquals(e.OriginalSource, TileDetails) || _location == null
            || TileDetails.IsExpanded == ShouldExpandInspector) return;
        _inspectorPreference = TileDetails.IsExpanded;
        UpdateGroupLayout();
    }

    private void PanelWorkspace_LayoutUpdated(object? sender, EventArgs e)
    {
        if (!PanelWorkspace.IsVisible) return;
        // Fixed columns can keep the grid wider than its allocated slot after the host shrinks.
        var size = LayoutInformation.GetLayoutSlot(PanelWorkspace).Size;
        if (size.Width <= 0 || size == _workspaceSize) return;
        _workspaceSize = size;
        UpdateGroupLayout();
    }

    // Include the card frame, gutter and both vertical scrollbars in the preferred width.
    private static double BandsChrome => 20 + 2 * SystemParameters.VerticalScrollBarWidth;
    private double BandsWidth => _globalBand is { } upper
        ? upper.Columns * upper.PreferredCellWidth + BandsChrome : double.PositiveInfinity;

    private bool CanFitInspector => _workspaceSize.Width >= BandsWidth + InspectorMinWidth;
    private bool ShouldExpandInspector => _location != null && (_inspectorPreference ?? CanFitInspector);

    private void UpdateGroupLayout()
    {
        double width = _workspaceSize.Width;
        if (TileDetails == null || width <= 0 || _globalBand is not { } upper || _contextBand is not { } lower) return;
        bool hasTile = _location != null;
        bool editing = ShouldExpandInspector;
        // An open inspector stays open when resizing moves it below the grids.
        if (editing) _inspectorPreference = true;
        TileDetails.IsExpanded = editing;
        bool stacked = editing && !CanFitInspector;
        double collapsedWidth = hasTile ? Math.Min(44, width) : 0;
        double bands = stacked ? width : Math.Min(BandsWidth, width - collapsedWidth);
        double details = stacked ? 0 : editing ? width - bands : collapsedWidth;
        BandsColumn.Width = new GridLength(bands);
        DetailsColumn.Width = new GridLength(details);
        UpdateStackedLayout(stacked);
        TileDetails.VerticalAlignment = editing ? VerticalAlignment.Stretch : VerticalAlignment.Top;
        upper.FitWidth(bands - BandsChrome);
        lower.FitWidth(bands - BandsChrome);
    }

    private void UpdateStackedLayout(bool stacked)
    {
        // Keep both panes usable on short displays without exceeding the available height.
        double min = stacked
            ? Math.Clamp((_workspaceSize.Height - PanelHeightSplitter.Height) / 3, 0, StackedPaneMinHeight)
            : 0;
        BandsRow.MinHeight = DetailsRow.MinHeight = min;
        if (stacked == _stackedLayout) return;

        // GridSplitter updates the star weights during a drag. Keep them when leaving stacked mode.
        if (!stacked)
        {
            _stackedBandsHeight = BandsRow.Height;
            _stackedDetailsHeight = DetailsRow.Height;
        }
        _stackedLayout = stacked;
        BandsRow.Height = stacked ? _stackedBandsHeight : new GridLength(1, GridUnitType.Star);
        DetailsRow.Height = stacked ? _stackedDetailsHeight : new GridLength(0);
        PanelHeightSplitter.Visibility = stacked ? Visibility.Visible : Visibility.Collapsed;
        Grid.SetRow(TileDetails, stacked ? 2 : 0);
        Grid.SetColumn(TileDetails, stacked ? 0 : 1);
        TileDetails.Margin = stacked ? new Thickness(0) : new Thickness(8, 0, 0, 0);
    }

    private void OpenInspector()
    {
        if (_location == null) return;
        _inspectorPreference = true;
        UpdateGroupLayout();
    }

    private void ShowScene()
    {
        _scene = SceneList.SelectedItem as ActionScene; SceneEditor.IsEnabled = _scene != null;
        SceneEditor.Visibility = _scene == null ? Visibility.Collapsed : Visibility.Visible;
        SceneEmptyHint.Visibility = _scene == null ? Visibility.Visible : Visibility.Collapsed;
        SceneReferencesButton.IsEnabled = DeleteSceneButton.IsEnabled = _scene != null;
        SceneNameBox.Text = _scene?.Name ?? ""; ProcessBox.Text = _scene?.Process ?? "";
    }
    private void SetTileRow(Row? row)
    {
        if (_tileRow != null) { _tileRow.IsSelected = false; _tileRow.Refresh(); }
        _tileRow = row;
        if (row != null) { row.IsSelected = true; row.Refresh(); }
    }

    private void SelectScope(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || ScopeSelector.SelectedItem is not ScopeOption scope) return;
        Capture();
        _scopeId = scope.Id;
        _groupId = null;
        RefreshAll();
    }
    private void UpdateSelectedScope()
    {
        ScopeSelector.SelectedItem = ScopeSelector.Items.OfType<ScopeOption>().FirstOrDefault(scope => scope.Id == _scopeId);
    }

    private void SelectGroup(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || !ReferenceEquals(e.OriginalSource, GroupList) || GroupList.SelectedItem is not GroupRow band) return;
        Capture();
        ShowPage(band, band.ActiveGroup, band.ActiveGroup?.Tiles.FirstOrDefault());
    }

    private void SelectBandGroup(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || sender is not System.Windows.Controls.ComboBox { DataContext: GroupRow band, SelectedItem: GroupRow group }
            || band.ActiveGroup == group) return;
        if (band.IsPinnedBand)
        {
            Capture();
            ShowPage(band, group, group.Tiles.FirstOrDefault());
        }
        else SelectContextGroup(group);
    }

    private void SelectContextGroup(GroupRow group)
    {
        Capture();
        RefreshAll(groupId: group.Id);
    }

    private void ShowPage(GroupRow band, GroupRow? page, Row? tile)
    {
        _refreshing = true;
        _groupId = page?.Id;
        _scopeId = band.ScopeId;
        if (page != null && band.IsPinnedBand)
        {
            _pinnedGroupId = page.Id;
            band.ActiveGroup = page;
            band.Refresh();
        }
        UpdateSelectedScope();
        GroupList.SelectedItem = band;
        SetTileRow(tile);
        ShowGroup();
        ShowLocation();
        _refreshing = false;
    }

    private GroupRow? SelectedPage => (GroupList.SelectedItem as GroupRow)?.ActiveGroup;
    private GroupRow[] ScopeGroups() => _groups.Where(group => group.ScopeId == _scopeId).ToArray();

    private void Tile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: Row tile }) return;
        EditTile(tile);
        TitleBox.Focus();
    }

    private void PageBoard_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != Key.Enter || TileAt(e.OriginalSource) is not { } tile) return;
        EditTile(tile);
        TitleBox.Focus();
        e.Handled = true;
    }

    private void EditTile(Row tile)
    {
        if (_groups.FirstOrDefault(page => page.Id == tile.Location.GroupId) is not { } page
            || (page.ScopeId == null ? _globalBand : _contextBand) is not { } band) return;
        Capture();
        ShowPage(band, page, tile);
        OpenInspector();
        ScrollToSelectedTile();
    }
    private void SelectScene(object sender, SelectionChangedEventArgs e) { if (!_refreshing) { Capture(); ShowScene(); } }
    private void SelectTab(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || !ReferenceEquals(e.OriginalSource, Tabs) || Tabs.SelectedIndex != 0) return;
        Capture();
        RefreshAll();
    }

    private void RefreshLabels(object sender, RoutedEventArgs e)
    {
        if (_refreshing || DialogResult == true || _saving) return;
        Capture();
        if (_location != null && _location.GroupId != _groupId) { RefreshAll(location: _location); return; }
        RefreshTileLabels();
        foreach (var row in _groups) row.Refresh();
    }

    private void RefreshTileLabels()
    {
        if (_tileRow is { } tile)
        {
            tile.Refresh();
            TileDetails.Header = Strings.Get("Btn_Edit") + " · " + tile.Title;
        }
        RefreshTilePreview();
    }
    private void RefreshScopeSelection(object sender, SelectionChangedEventArgs e)
    {
        if (_refreshing || _group == null || ScenePicker.SelectedItem is not ScopeOption scope || scope.Id == _scopeId) return;
        Capture();
        _group.IsGlobal = scope.Id == null;
        _group.SceneId = scope.Id ?? "";
        GroupOptions.IsOpen = false;
        RefreshAll(groupId: _group.Id);
    }

    private void RefreshGroupSelection(object? sender, EventArgs e) => RefreshLabels(GroupPicker, new RoutedEventArgs());
    private void AddLocation(object sender, RoutedEventArgs e)
    {
        Capture();
        var action = Document.Actions.FirstOrDefault(a => a.Id == _initialAction) ?? Document.Actions.FirstOrDefault();
        if (action == null) return;
        AppendLocation(new() { ActionId = action.Id });
    }

    private void AddDirectLocation(object sender, RoutedEventArgs e)
    {
        Capture();
        AppendLocation(new() { DirectLaunch = new() { Name = Strings.Get("Kind_app") } });
        DirectLaunchEditor.TargetBox.Focus();
    }

    private void OpenAddTileMenu(object sender, RoutedEventArgs e)
    {
        Capture();
        if (sender is FrameworkElement { DataContext: GroupRow band } && !ReferenceEquals(GroupList.SelectedItem, band))
        {
            ShowPage(band, band.ActiveGroup, band.ActiveGroup?.Tiles.FirstOrDefault());
        }
        var menu = new ContextMenu();
        var direct = ActionMenuView.Command(Strings.Get("Startup_Direct"), () => AddDirectLocation(sender, e));
        var shared = ActionMenuView.Command(Strings.Get("Startup_Add"), () => AddLocation(sender, e));
        shared.IsEnabled = Document.Actions.Count > 0;
        var create = new MenuItem { Header = Strings.Get("Panel_NewSharedAction") };
        ActionCreationMenu.Fill(create, NewSharedTile, Document, includeTemplates: false);
        ActionCreationMenu.AddCalls(menu, Document, seed => AppendLocation(new() { Template = (ActionTemplateCall)seed.Content }));
        menu.Items.Add(direct);
        menu.Items.Add(shared);
        menu.Items.Add(create);
        EditorUi.OpenMenuAt(sender as FrameworkElement ?? AddGroupButton, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private void NewSharedTile(ActionDefinition seed)
    {
        var editor = CreateSharedActionEditor(null, seed);
        editor.OpenNewProgramOnLoad();
        if (editor.ShowDialog() == true) AppendLocation(new() { ActionId = editor.ActionId });
    }

    private void EditSharedAction(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_location?.DirectLaunch != null || string.IsNullOrEmpty(_location?.ActionId)) return;
        CreateSharedActionEditor(_location.ActionId, null).ShowDialog();
    }

    private ActionLibraryWindow CreateSharedActionEditor(string? id, ActionDefinition? seed)
    {
        void Stage(ActionLibraryDocument updated, ActionLibraryDocument original) =>
            UseDocument(ReferenceEquals(original, Document) ? updated : ActionLibrary.MergeDraft(original, updated, Document));
        var editor = System.Windows.Application.Current is App app ? app.CreateStagedActionEditor(Document, id, seed, Stage)
            : new ActionLibraryWindow(Document, Stage, _ => { }, _ => null, id, seed: seed, staged: true);
        editor.Owner = DialogOwner;
        editor.ShowActivated = DialogOwner.ShowActivated;
        return editor;
    }

    private void TileContextMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (TileAt(e.OriginalSource) is not { } tile) { e.Handled = true; return; }
        EditTile(tile);
        if (_location == null) { e.Handled = true; return; }
        TileMenuEditAction.Visibility = _location.DirectLaunch == null && _location.Template == null ? Visibility.Visible : Visibility.Collapsed;
        TileMenuEditAction.IsEnabled = !string.IsNullOrEmpty(_location.ActionId);
        TileMenuToggle.IsChecked = _location.Enabled;
        if (SelectedPage is not { } page) return;
        int index = Array.IndexOf(page.Tiles, tile);
        TileMenuUp.IsEnabled = index > 0;
        TileMenuDown.IsEnabled = index >= 0 && index + 1 < page.Tiles.Length;
    }

    private void ToggleSelectedLocationEnabled(object sender, RoutedEventArgs e)
    {
        if (_location == null) return;
        EnabledBox.IsChecked = !_location.Enabled;
        RefreshLabels(EnabledBox, new RoutedEventArgs());
    }

    private void DuplicateSelectedLocation(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_location == null) return;
        var copy = ConfigStore.DeepClone(_location);
        copy.Id = Guid.NewGuid().ToString("N");
        // A duplicate owns its private action. Migrated template calls can have a
        // separate identity on the source tile; new calls use the new tile ID.
        copy.TemplateActionId = null;
        if (copy.DirectLaunch is { } launch) launch.Id = Guid.NewGuid().ToString();
        AppendLocation(copy);
    }

    private void AppendLocation(ActionPanelLocation location)
    {
        // Keep the implicit default page when adding the first tile in Common.
        location.GroupId = _groupId ?? (_scopeId == "" ? "" : CreateGroup(_scopeId).Id);
        location.Slot = null;
        Document.PanelLocations.Add(location);
        RefreshAll(location: location);
        Tabs.SelectedIndex = 0;
        OpenInspector();
        ScrollToSelectedTile();
    }
    private void DeleteLocation(object sender, RoutedEventArgs e)
    { Capture(); if (_location != null && _tileRow is { } selected && BrandDialog.ConfirmDelete(DialogOwner, selected.Title)) { Document.PanelLocations.Remove(_location); RefreshAll(); } }
    private void MoveLocation(int offset)
    {
        Capture(); if (_location == null || SelectedPage is not { } page) return;
        int shown = Array.IndexOf(page.Tiles, _tileRow) + offset;
        if (shown < 0 || shown >= page.Tiles.Length) return;
        if (!MoveTile(_location, page.Id, page.Tiles[shown].Location)) return;
        RefreshAll();
        ScrollToSelectedTile();
    }
    private void MoveUp(object sender, RoutedEventArgs e) => MoveLocation(-1);
    private void MoveDown(object sender, RoutedEventArgs e) => MoveLocation(1);

    internal bool MoveTile(ActionPanelLocation tile, string groupId, ActionPanelLocation? anchor = null)
        => GroupExists(groupId) && ActionPanelLayout.MoveLocation(Document.PanelLocations, tile, groupId, anchor);

    private static Row? TileAt(object source) => (source as FrameworkElement)?.DataContext as Row;

    private void TileMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressedTile = TileAt(e.OriginalSource)?.Location;
        _dragOrigin = e.GetPosition(GroupList);
    }

    private void GroupTileScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (sender is not ScrollViewer scroll || e.Delta == 0) return;
        if (e.Delta > 0 ? scroll.VerticalOffset > 0.5 : scroll.VerticalOffset < scroll.ScrollableHeight - 0.5) return;
        if (scroll.DataContext is GroupRow band && SwitchLowerGroup(band, e.Delta))
        {
            e.Handled = true;
            return;
        }
        if (DataGridReorder.FindParent<ScrollViewer>(VisualTreeHelper.GetParent(scroll)) is not { } board) return;
        e.Handled = true;
        board.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta) { RoutedEvent = MouseWheelEvent });
    }

    private void GroupHeader_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && DataGridReorder.FindParent<System.Windows.Controls.ComboBox>(source)?.IsDropDownOpen == true) return;
        if (sender is FrameworkElement { DataContext: GroupRow band }
            && SwitchLowerGroup(band, e.Delta)) e.Handled = true;
    }

    private bool SwitchLowerGroup(GroupRow band, int delta)
    {
        if (band != _contextBand || band.Choices.Length < 2 || delta == 0 || _draggingTile != null || GroupOptions.IsOpen)
            return false;
        int current = Array.IndexOf(band.Choices, band);
        int next = (current + (delta < 0 ? 1 : -1) + band.Choices.Length) % band.Choices.Length;
        SelectContextGroup(band.Choices[next]);
        return true;
    }

    private void ClearPressedTile(object sender, MouseEventArgs e) => _pressedTile = null;
    private void OpenTileDetails(object sender, RoutedEventArgs e)
    {
        OpenInspector();
    }
    private void TileMouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed) { _pressedTile = null; return; }
        if (_pressedTile == null) return;
        var distance = e.GetPosition(GroupList) - _dragOrigin;
        if (Math.Abs(distance.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(distance.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _draggingTile = _pressedTile;
        _pressedTile = null;
        e.Handled = true;
        if (Mouse.Captured is Button button && TileAt(button)?.Location == _draggingTile)
            button.ReleaseMouseCapture();
        try
        {
            System.Windows.DragDrop.DoDragDrop(GroupList, new System.Windows.DataObject(TileDragFormat, _draggingTile.Id), DragDropEffects.Move);
        }
        finally { _draggingTile = null; HighlightDrop(null, null); }
    }

    private (GroupRow Page, PanelSlotGrid Grid, int Slot)? TileDropTarget(Point position)
    {
        // The drag source can be a scroll viewer or a template element. Resolve the visible card at the pointer.
        if (GroupList.InputHitTest(position) is not DependencyObject hit
            || DataGridReorder.FindParent<ListBoxItem>(hit) is not { Content: GroupRow page } card
            || ItemsControl.ItemsControlFromItemContainer(card) != GroupList
            || DataGridReorder.FindParent<PanelSlotGrid>(hit) is not { } grid
            || grid.SlotAt(GroupList.TranslatePoint(position, grid)) is not int slot) return null;
        return (page, grid, slot);
    }

    internal bool DropTileAt(ActionPanelLocation tile, Point position)
    {
        if (TileDropTarget(position) is not { } target) return false;
        Capture();
        var (page, slot) = GetDropGroup(target.Page, target.Slot);
        if (slot > ActionPanelLayout.MaxSlot || !CanDrop(tile, target.Page, page)) return false;
        ActionPanelGroup? newGroup = page == null ? CreateGroup(null) : null;
        string id = page?.Id ?? newGroup!.Id;
        var anchor = page?.Tiles.FirstOrDefault(row => row.Slot == slot)?.Location;
        if (!ActionPanelLayout.MoveLocation(Document.PanelLocations, tile, id, anchor, slot))
        {
            if (newGroup != null) Document.PanelGroups.Remove(newGroup);
            return false;
        }
        RefreshAll(location: tile);
        ScrollToSelectedTile();
        return true;
    }

    private static (GroupRow? Group, int Slot) GetDropGroup(GroupRow band, int slot)
    {
        if (!band.IsPinnedBand) return (band.ActiveGroup, slot);
        var (group, start) = band.Starts.LastOrDefault(range => range.Start <= slot);
        return (group ?? band.Choices.FirstOrDefault(), slot - start);
    }

    private bool CanDrop(ActionPanelLocation tile, GroupRow band, GroupRow? page)
    {
        if (_groups.FirstOrDefault(group => group.Id == tile.GroupId) is not { } source) return false;
        if (source == page) return true;
        return band.IsPinnedBand ? source.ScopeId is null or "" : page?.ScopeId == "" && source.ScopeId == null;
    }

    private void PanelDragOver(object sender, DragEventArgs e)
    {
        var target = _draggingTile is { } tile && Equals(e.Data.GetData(TileDragFormat, false), tile.Id)
            ? TileDropTarget(e.GetPosition(GroupList)) : null;
        if (target is { } cell && _draggingTile is { } source)
        {
            var (group, slot) = GetDropGroup(cell.Page, cell.Slot);
            if (slot > ActionPanelLayout.MaxSlot || !CanDrop(source, cell.Page, group)) target = null;
        }
        HighlightDrop(target?.Grid, target?.Slot);
        e.Effects = target != null ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    private void PanelDragLeave(object sender, DragEventArgs e) => HighlightDrop(null, null);

    private void HighlightDrop(PanelSlotGrid? grid, int? slot)
    {
        if (_dropGrid != grid) _dropGrid?.Highlight(null);
        _dropGrid = grid;
        grid?.Highlight(slot);
    }

    private void PanelDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        e.Effects = _draggingTile is { } tile && Equals(e.Data.GetData(TileDragFormat, false), tile.Id)
            && DropTileAt(tile, e.GetPosition(GroupList)) ? DragDropEffects.Move : DragDropEffects.None;
    }

    private void AddGroup(object sender, RoutedEventArgs e)
    {
        Capture(); var group = CreateGroup(_scopeId);
        RefreshAll(groupId: group.Id);
        Tabs.SelectedIndex = 0;
        GroupList.ScrollIntoView(GroupList.SelectedItem);
        OpenGroupEditor(AddGroupButton);
    }
    private void OpenGroupOptions(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: GroupRow page } button) return;
        Capture();
        if (!ReferenceEquals(GroupList.SelectedItem, page))
        {
            ShowPage(page, page.ActiveGroup, page.ActiveGroup?.Tiles.FirstOrDefault());
        }
        OpenGroupEditor(button);
    }

    private void OpenGroupEditor(FrameworkElement placement)
    {
        GroupOptions.PlacementTarget = placement;
        GroupOptions.IsOpen = true;
        GroupNameBox.Focus(); GroupNameBox.SelectAll();
    }

    private void ScrollToSelectedTile()
    {
        if (GroupList.SelectedItem is not GroupRow page || _tileRow is not { } selected) return;
        GroupList.ScrollIntoView(page);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (_tileRow == selected && GroupList.ItemContainerGenerator.ContainerFromItem(page) is { } container)
                FindTileButton(container, selected)?.BringIntoView();
        });
    }

    private static System.Windows.Controls.Button? FindTileButton(DependencyObject parent, Row row)
    {
        if (parent is System.Windows.Controls.Button button && ReferenceEquals(button.DataContext, row)) return button;
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            if (FindTileButton(System.Windows.Media.VisualTreeHelper.GetChild(parent, i), row) is { } child) return child;
        return null;
    }
    private ActionPanelGroup CreateGroup(string? scopeId)
    {
        var names = Document.PanelGroups.Where(group => group.IsGlobal == (scopeId == null) && group.SceneId == (scopeId ?? ""))
            .Select(group => group.Name.Trim()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        int number = 1;
        string name;
        do { name = Strings.Lf("Panel_NewGroupName", number++); } while (names.Contains(name));
        var group = new ActionPanelGroup
        {
            SceneId = scopeId ?? "", IsGlobal = scopeId == null,
            Name = name
        };
        Document.PanelGroups.Add(group);
        return group;
    }
    private void AddProgram(object sender, RoutedEventArgs e)
    {
        Capture();
        var menu = new ContextMenu();
        var fromWindow = new MenuItem { Header = Strings.Get("Panel_PickProcess") };
        fromWindow.Click += (_, _) =>
        {
            if (Pickers.PickProcess(DialogOwner) is { } picked) SelectProgram(picked);
        };
        var manual = new MenuItem { Header = Strings.Get("Flow_GestureProcess") };
        manual.Click += (_, _) =>
        {
            var label = Strings.Get("Flow_GestureProcess");
            var input = BrandDialog.Ask(DialogOwner, Strings.Get("Col_Scope"), label, "", System.Windows.FlowDirection.LeftToRight);
            if (input != null) SelectProgram(input);
        };
        menu.Items.Add(fromWindow);
        menu.Items.Add(manual);
        EditorUi.OpenMenuAt(AddProgramButton, menu, System.Windows.Controls.Primitives.PlacementMode.Bottom);
    }

    private void SelectProgram(string input)
    {
        string process = StepHelpers.ToProcessName(input);
        if (process.Length == 0) { BrandDialog.Warn(DialogOwner, Title, Strings.Get("Flow_GestureProcess")); return; }
        var scene = Document.Scenes.FirstOrDefault(item => string.Equals(StepHelpers.ToProcessName(item.Process), process, StringComparison.OrdinalIgnoreCase));
        if (scene == null)
        {
            scene = new() { Name = process, Process = process };
            Document.Scenes.Add(scene);
        }
        _scopeId = scene.Id;
        _groupId = null;
        RefreshAll(scene: scene);
    }

    private void PickSceneProcess(object sender, RoutedEventArgs e)
    {
        if (_scene == null || Pickers.PickProcess(DialogOwner) is not { } picked) return;
        ProcessBox.Text = StepHelpers.ToProcessName(picked);
        if (string.IsNullOrWhiteSpace(SceneNameBox.Text)) SceneNameBox.Text = ProcessBox.Text;
    }
    private void MoveGroup(int offset)
    {
        Capture(); if (_group == null) return;
        var groups = ScopeGroups();
        int destination = Array.FindIndex(groups, item => item.Id == _groupId) + offset;
        if (destination < 0 || destination >= groups.Length || groups[destination].Id.Length == 0) return;
        var row = groups[destination];
        int index = Document.PanelGroups.IndexOf(_group);
        int next = Document.PanelGroups.FindIndex(group => group.Id == row.Id);
        (Document.PanelGroups[index], Document.PanelGroups[next]) = (Document.PanelGroups[next], Document.PanelGroups[index]);
        GroupOptions.IsOpen = false;
        RefreshAll();
        GroupList.ScrollIntoView(GroupList.SelectedItem);
    }
    private void GroupUp(object sender, RoutedEventArgs e) => MoveGroup(-1);
    private void GroupDown(object sender, RoutedEventArgs e) => MoveGroup(1);
    private void GroupReferences(object sender, RoutedEventArgs e)
    {
        Capture();
        GroupOptions.IsOpen = false;
        if (_group != null) new ActionReferencesWindow(_group.Name, new ActionReferenceIndex(Document).ForPanelGroup(_group.Id)) { Owner = DialogOwner }.ShowDialog();
    }
    private void DeleteGroup(object sender, RoutedEventArgs e)
    {
        Capture();
        GroupOptions.IsOpen = false;
        if (_group == null || !BrandDialog.Confirm(DialogOwner, Strings.Get("Confirm_Title"),
            Strings.Lf("Flow_DeletePanelGroup", _group.Name, Document.PanelLocations.Count(p => p.GroupId == _group.Id)))) return;
        Document.PanelLocations.RemoveAll(p => p.GroupId == _group.Id); Document.PanelGroups.Remove(_group); RefreshAll();
    }
    internal bool? EditScenes(string sceneId)
    {
        _scenesOnly = true;
        Title = Strings.Get("Flow_GestureScenes");
        Tabs.SelectedItem = ScenesTab;
        foreach (TabItem tab in Tabs.Items)
            if (tab != ScenesTab) tab.Visibility = Visibility.Collapsed;
        if (Document.Scenes.FirstOrDefault(scene => scene.Id == sceneId) is { } selected)
            SceneList.SelectedItem = selected;
        return ShowDialog();
    }

    private void AddScene(object sender, RoutedEventArgs e)
    {
        Capture(); var scene = new ActionScene { Name = Strings.Get("Flow_GestureScenes") + " " + (Document.Scenes.Count + 1) };
        Document.Scenes.Add(scene); _scopeId = scene.Id; _groupId = null;
        RefreshAll(scene: scene); Tabs.SelectedIndex = 1; SceneNameBox.Focus(); SceneNameBox.SelectAll();
    }
    private void SceneReferences(object sender, RoutedEventArgs e)
    { Capture(); if (_scene != null) new ActionReferencesWindow(_scene.Name, new ActionReferenceIndex(Document).ForScene(_scene.Id)) { Owner = DialogOwner }.ShowDialog(); }
    private void DeleteScene(object sender, RoutedEventArgs e)
    {
        Capture(); if (_scene == null || ActionReferencesWindow.BlockDeletion(DialogOwner, _scene.Name, new ActionReferenceIndex(Document).ForScene(_scene.Id), _ => false)) return;
        if (BrandDialog.ConfirmDelete(DialogOwner, _scene.Name)) { Document.Scenes.Remove(_scene); RefreshAll(); }
    }
    private void ResetUsage(object sender, RoutedEventArgs e)
    {
        Capture();
        if (_resetUsage == null || !BrandDialog.Confirm(DialogOwner, Strings.Get("Confirm_Title"), Strings.Get("Confirm_ResetUsage"), ToastLevel.Warn,
            Strings.Get("Btn_ResetUsage"), Strings.Get("Ed_Cancel"))) return;
        _resetUsage(); ShowLocation();
    }
    private void SavePanel(object sender, RoutedEventArgs e)
    {
        Capture();
        _saving = true;
        try
        {
            var processes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var scene in Document.Scenes)
            {
                var process = StepHelpers.ToProcessName(scene.Process);
                if (string.IsNullOrWhiteSpace(scene.Name) || process.Length == 0 || !processes.Add(process))
                { RefreshAll(scene: scene); Tabs.SelectedIndex = 1; throw new InvalidDataException(Strings.Get("Flow_GestureProcess")); }
                scene.Name = scene.Name.Trim(); scene.Process = process;
            }
            // A scene picker returns only the scenes. Its parent may still be recording a shortcut.
            if (_scenesOnly) { DialogResult = true; return; }
            foreach (var group in Document.PanelGroups)
            {
                if (string.IsNullOrWhiteSpace(group.Name))
                { RefreshAll(groupId: group.Id); Tabs.SelectedIndex = 0; GroupNameBox.Focus(); throw new InvalidDataException(Strings.Get("Flow_PanelGroups")); }
                group.Name = group.Name.Trim();
            }
            foreach (var location in Document.PanelLocations)
            {
                if ((location.DirectLaunch?.AfterDelayMs ?? location.AfterDelayMs) < 0)
                {
                    RefreshAll(location: location);
                    Tabs.SelectedIndex = 0;
                    OpenInspector();
                    AfterDelayBox.Focus();
                    throw new InvalidDataException(Strings.Get("Flow_StartupAfterDelay"));
                }
                if (location.InputParameter.IndexOfAny(['\r', '\n']) >= 0)
                { RefreshAll(location: location); Tabs.SelectedIndex = 0; OpenInspector(); throw new InvalidDataException(Strings.Get("Flow_PanelLocations")); }
                try
                {
                    if (location.Template != null) ActionLibraryDocument.ValidateContent(location.Template, Document.PublicSubprograms, Document);
                    location.DirectLaunch?.Validate(validateContent: true);
                }
                catch
                {
                    RefreshAll(location: location);
                    Tabs.SelectedIndex = 0;
                    OpenInspector();
                    if (location.Template != null) TemplateSettings.RevealSettings();
                    throw;
                }
            }
            Document.Validate(validateContent: false);
            _save?.Invoke(Document);
            if (_embedded) EditorUi.ShowSavedFeedback(SavedBadge);
            else DialogResult = true;
        }
        catch (Exception ex) { BrandDialog.Warn(DialogOwner, Title, ex is InvalidDataException ? Strings.Get("Input_Invalid") + "\n" + ex.Message : ex.Message); }
        finally { _saving = false; }
    }
}
