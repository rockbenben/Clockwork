using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionReferencesWindow : Window
{
    private readonly Func<IReadOnlyList<ActionReference>> _query;
    private readonly ActionReferenceEditors? _editors;
    private readonly bool _settings;
    private readonly PublicCallRepairs? _callRepairs;
    private Row[] _rows = [];
    internal static void SetDraftHint(Window editor, TextBlock hint)
    {
        bool referencedDraft = editor.Owner is ActionReferencesWindow browser && browser._editors?.IsStaged == true;
        if (referencedDraft) hint.Text = Strings.Get("Ref_DraftSave");
        hint.Visibility = referencedDraft || editor.Owner is ActionLibraryWindow ? Visibility.Visible : Visibility.Collapsed;
    }

    public ActionReferencesWindow(string target, IReadOnlyList<ActionReference> references, bool blocked = false)
        : this(target, () => references, null, blocked) { }

    internal ActionReferencesWindow(string target, Func<IReadOnlyList<ActionReference>> query, ActionReferenceEditors? editors,
        bool blocked = false, bool settings = false, PublicCallRepairs? callRepairs = null)
    {
        _callRepairs = callRepairs;
        _query = query;
        _settings = settings;
        _editors = editors;
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, fitWidth: true);
        Title = Strings.Get("Flow_References") + " · " + target;
        if (settings) BlockedHint.Text = Strings.Get("Ref_SettingsInUse");
        BlockedHint.Visibility = blocked || settings ? Visibility.Visible : Visibility.Collapsed;
        OpenButton.Visibility = editors == null ? Visibility.Collapsed : Visibility.Visible;
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => { SearchBox.Focus(); SearchBox.SelectAll(); }));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Find, Key.F, ModifierKeys.Control));
        Reload();
        Loaded += (_, _) => SearchBox.Focus();
    }

    private void SearchKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; }
        else if (e.Key == Key.Down && ReferenceList.SelectedItem is { } selected)
        {
            ReferenceList.ScrollIntoView(selected);
            if (ReferenceList.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem item) item.Focus();
            e.Handled = true;
        }
    }

    private void Reload()
    {
        _rows = _query().Select(r => new Row(r, _callRepairs?.Resolve(r)))
            .OrderByDescending(row => row.Missing.Length > 0)
            .ThenBy(row => row.Reference.Confidence != ActionReferenceConfidence.Confirmed).ThenBy(row => row.Reference.Indirect).ToArray();
        if (_settings) BlockedHint.Visibility = _rows.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Filter();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e) { if (ReferenceList != null) Filter(); }

    private void Filter()
    {
        var previous = (ReferenceList.SelectedItem as Row)?.Reference;
        var rows = ActionSearch.Rank(_rows, SearchBox.Text, row => row.Label, row => row.ToString());
        ReferenceList.ItemsSource = rows;
        ReferenceList.SelectedItem = rows.FirstOrDefault(row => previous != null && row.Reference.Kind == previous.Kind
            && row.Reference.EntryId == previous.EntryId && row.Reference.SourceActionId == previous.SourceActionId
            && row.Reference.SourceSubprogramId == previous.SourceSubprogramId && row.Reference.PublicTargetId == previous.PublicTargetId) ?? rows.FirstOrDefault();
        EmptyHint.Text = Strings.Get(_rows.Length > 0 ? "Picker_NoMatch" : _settings ? "Ref_Resolved" : "Flow_NoReferences");
        EmptyHint.Visibility = rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UncertainHint.Visibility = rows.Any(r => r.Reference.Confidence != ActionReferenceConfidence.Confirmed) ? Visibility.Visible : Visibility.Collapsed;
        UpdateSelection();
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateSelection();
    private void UpdateSelection()
    {
        var row = ReferenceList.SelectedItems.Count == 1 ? ReferenceList.SelectedItem as Row : null;
        var kind = row == null ? null : _editors?.EditKind(this, row.Reference);
        RepairPanel.Children.Clear();
        bool repair = row?.Missing.Length > 0;
        RepairScroll.Visibility = repair ? Visibility.Visible : Visibility.Collapsed;
        if (repair && row!.Call is { } call)
            SubprogramBindingRepairPanel.Add(RepairPanel, call.Step, call.Target, () => {
                _callRepairs!.Edited.Add(call.Site);
                Reload();
            });
        OpenButton.IsEnabled = kind != null;
        if (kind != null && _editors!.IsStaged)
            SaveHint.Text = Strings.Get(kind == ActionReferenceKind.Reminder ? "Ref_ReminderSave" : "Ref_DraftSave");
        else if (repair) SaveHint.Text = Strings.Get("Call_DraftHint");
        else if (row?.Call is { } fixedCall && _callRepairs!.Edited.Contains(fixedCall.Site)) SaveHint.Text = Strings.Get("Call_Repaired");
        else if (row != null && _callRepairs != null && row.Call == null) SaveHint.Text = Strings.Get("Call_ReviewSource");
        else SaveHint.Text = "";
    }

    private void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (!OpenButton.IsEnabled || ReferenceList.SelectedItem is not Row row) return;
        try { _editors!.Open(this, row.Reference, _settings); Reload(); }
        catch (Exception error) { BrandDialog.Warn(this, Title, error.Message); }
    }

    private void ListDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == System.Windows.Input.MouseButton.Left && e.OriginalSource is DependencyObject hit
            && ItemsControl.ContainerFromElement(ReferenceList, hit) is ListBoxItem) OpenSelected(sender, e);
    }
    private void ListKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Enter && OpenButton.IsEnabled) { e.Handled = true; OpenSelected(sender, e); }
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control && ReferenceList.SelectedItems.Count > 0)
        {
            e.Handled = true;
            try { System.Windows.Clipboard.SetText(string.Join(Environment.NewLine + Environment.NewLine, ReferenceList.SelectedItems.Cast<Row>())); }
            catch (System.Runtime.InteropServices.ExternalException error) { BrandDialog.Warn(this, Title, error.Message); }
        }
    }

    private sealed class Row(ActionReference reference, (PublicCallSite Site, ActionProgramStep Step, ActionSubprogram Target)? call)
    {
        internal (PublicCallSite Site, ActionProgramStep Step, ActionSubprogram Target)? Call => call;
        internal string[] Missing { get; } = call is { } found
            ? MissingCallBinding.Find(found.Step, found.Target).Select(b => b.Name).Distinct().ToArray() : [];
        public ActionReference Reference => reference;
        public string Location => reference.Location;
        public string Label => string.IsNullOrWhiteSpace(reference.SourceName) ? Kind : reference.SourceName;
        public string Detail => Missing.Length > 0 ? reference.LocationLabel + " · " + Strings.Lf("Call_Missing", string.Join(", ", Missing))
            : reference.Settings.Length > 0 ? Strings.Get("Script_Parameters") + " · " + reference.Settings
            : reference.Indirect || reference.Kind is ActionReferenceKind.ActionCall or ActionReferenceKind.SubprogramCall ? reference.LocationLabel ?? Location : "";
        private string Kind => KindName(reference.Kind);
        public string Meta => Kind + " · " + Strings.Get(reference.Confidence switch
        {
            ActionReferenceConfidence.Dynamic => "Flow_ReferenceDynamic",
            ActionReferenceConfidence.Ambiguous => "Flow_ReferenceAmbiguous",
            _ => "Flow_ReferenceConfirmed"
        }) + (reference.Indirect ? " · " + Strings.Get("Flow_ReferenceIndirect") : "")
            + (reference.Enabled ? "" : " · " + Strings.Get("Trigger_Disabled"));
        public override string ToString() => string.Join("\n", new[] { Label, Meta, Detail, Location }.Where(s => s.Length > 0).Distinct());
    }

    private static string KindName(ActionReferenceKind kind) => kind switch
    {
        ActionReferenceKind.LibraryAction => Strings.Get("Tab_ActionLibrary"),
        ActionReferenceKind.Panel => Strings.Get("Settings_Panel"),
        ActionReferenceKind.PanelGroup => Strings.Get("Flow_PanelGroups"),
        ActionReferenceKind.Hotkey => Strings.Get("Flow_ActionHotkeys"),
        ActionReferenceKind.Startup => Strings.Get("Flow_StartupActions"),
        ActionReferenceKind.Tray => Strings.Get("Ed_GroupShowInTray"),
        ActionReferenceKind.Gesture => Strings.Get("Flow_GestureRules"),
        ActionReferenceKind.Reminder => Strings.Get("Tab_Reminder"),
        ActionReferenceKind.ActionCall => Strings.Get("Flow_RunAction"),
        _ => Strings.Get("Flow_Subprogram"),
    };

    internal static bool BlockDeletion(Window owner, string name, IReadOnlyList<ActionReference> references,
        Func<ActionReference, bool> belongsToDeletedItem)
    {
        if (!references.Any(r => r.Confidence == ActionReferenceConfidence.Confirmed && !r.Indirect && !belongsToDeletedItem(r))) return false;
        new ActionReferencesWindow(name, references, blocked: true) { Owner = owner }.ShowDialog();
        return true;
    }

    internal static string DeletePrompt(string name, IReadOnlyList<ActionReference> references)
        => Strings.Lf("Confirm_DeleteItem", name) + (references.Any(r => r.Confidence != ActionReferenceConfidence.Confirmed)
            ? "\n\n" + Strings.Get("Flow_DynamicReferences") : "");
}
