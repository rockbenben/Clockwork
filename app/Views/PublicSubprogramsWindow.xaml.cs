using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class PublicSubprogramsWindow : Window
{
    private bool _ready;
    private readonly Func<IReadOnlyList<Reminder>> _reminders;
    private readonly Action<Window>? _editSiteMap;
    private readonly Func<Window, string?>? _pickMonitor;
    private readonly Action<string>? _copyParameterText;
    private readonly ActionLibraryDocument _original;
    internal PublicCallRepairs CallRepairs { get; }
    private readonly Action<ActionLibraryDocument>? _save;
    public ActionLibraryDocument Document { get; }
    internal IReadOnlyList<ActionPublicSubprogramChange> InterfaceChanges { get; private set; } = [];

    private readonly ActionBreakpointSet _breakpoints;
    private readonly string? _debugActionId;
    public PublicSubprogramsWindow(ActionLibraryDocument document, Func<IReadOnlyList<Reminder>>? reminders = null,
        ActionBreakpointSet? breakpoints = null, string? debugActionId = null, Action<Window>? editSiteMap = null, Func<Window, string?>? pickMonitor = null,
        Action<string>? copyParameterText = null, Action<ActionLibraryDocument>? save = null)
    {
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, fitWidth: true);
        _original = ConfigStore.DeepClone(document);
        _save = save;
        Document = ConfigStore.DeepClone(_original);
        CallRepairs = new(Document);
        _breakpoints = breakpoints ?? new(); _debugActionId = debugActionId;
        _reminders = reminders ?? (() => []);
        _editSiteMap = editSiteMap;
        _pickMonitor = pickMonitor;
        _copyParameterText = copyParameterText;
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Save,
            (_, _) => SavePublic(this, new RoutedEventArgs())));
        InputBindings.Add(new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Save,
            System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control));
        _ready = true; RefreshList();
    }

    private void RefreshList(ActionSubprogram? selected = null)
    {
        selected ??= PublicList.SelectedItem as ActionSubprogram;
        PublicList.ItemsSource = Document.PublicSubprograms.Where(s => s.Name.Contains(FilterText.Text, StringComparison.CurrentCultureIgnoreCase)).ToList();
        PublicList.SelectedItem = PublicList.Items.Contains(selected) ? selected : PublicList.Items.Cast<ActionSubprogram>().FirstOrDefault();
    }

    private void FilterChanged(object sender, TextChangedEventArgs e) { if (_ready) RefreshList(); }
    private void RefreshNames(object sender, RoutedEventArgs e)
    {
        if (PublicList.SelectedItem is not ActionSubprogram sub) return;
        // An edit or reference click after renaming must still act on this definition.
        if (!sub.Name.Contains(FilterText.Text, StringComparison.CurrentCultureIgnoreCase)) FilterText.Clear();
        RefreshList(sub);
    }
    private void SelectPublic(object sender, SelectionChangedEventArgs e)
    {
        if (NameBox == null) return;
        NameBox.IsEnabled = PublicList.SelectedItem is ActionSubprogram;
        NameBox.Text = (PublicList.SelectedItem as ActionSubprogram)?.Name ?? "";
    }
    private void NameChanged(object sender, TextChangedEventArgs e)
    {
        if (PublicList?.SelectedItem is not ActionSubprogram sub) return;
        if (sub.Name == NameBox.Text) return;
        sub.Name = NameBox.Text;
        if (_ready) RefreshInterfaceChanges();
    }

    private void AddPublic(object sender, RoutedEventArgs e)
    {
        int suffix = 1;
        string name;
        do { name = Strings.Get("Flow_PublicSubprograms") + " " + suffix++; } while (Document.PublicSubprograms.Any(s => s.Name == name));
        var sub = new ActionSubprogram { Name = name };
        Document.PublicSubprograms.Add(sub); FilterText.Text = ""; RefreshList(sub);
        NameBox.Focus(); NameBox.SelectAll();
    }

    private void OpenListItem(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.ChangedButton == System.Windows.Input.MouseButton.Left && e.OriginalSource is DependencyObject hit
            && ItemsControl.ContainerFromElement(PublicList, hit) is ListBoxItem) EditPublic(sender, e);
    }

    private void ListKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; EditPublic(sender, e); }
    }

    private void EditPublic(object sender, RoutedEventArgs e)
    {
        if (PublicList.SelectedItem is not ActionSubprogram sub) return;
        var editor = new ActionProgramWindow(new() { Variables = sub.Variables, Steps = sub.Steps },
            new(Document, _debugActionId, SubprogramId: sub.Id, Scope: ActionSubprogramScope.Public, Reminders: _reminders, Breakpoints: _breakpoints, EditSiteMap: _editSiteMap, PickMonitor: _pickMonitor, CopyParameterText: _copyParameterText))
            { Owner = this, Title = Strings.Get("Flow_PublicSubprograms") + " · " + sub.Name };
        if (editor.ShowDialog() != true) return;
        sub.Variables = editor.Program.Variables; sub.Steps = editor.Program.Steps;
        RefreshInterfaceChanges();
    }

    internal void RefreshInterfaceChanges()
    {
        InterfaceChanges = ActionPublicSubprogramChanges.Find(_original, Document, _reminders());
        InterfaceImpactPanel.Visibility = InterfaceChanges.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        InterfaceImpactText.Text = InterfaceChanges.Count == 0 ? "" : Strings.Lf("Flow_PublicInterfaceImpact",
            InterfaceChanges.Count, InterfaceChanges.Sum(c => c.References.Count));
    }

    private void ReviewInterfaceChanges(object sender, RoutedEventArgs e)
    {
        RefreshInterfaceChanges();
        ShowInterfaceChanges();
    }

    private void ShowInterfaceChanges()
    {
        if (InterfaceChanges.Count == 0) return;
        var references = InterfaceChanges.SelectMany(c => c.References.Select(r => r with { SourceName = c.Name + " · " + r.SourceName })).ToArray();
        new ActionReferencesWindow(Strings.Get("Flow_PublicSubprograms"), () => references, null, callRepairs: CallRepairs) { Owner = this }.ShowDialog();
    }

    private void FindPublicReferences(object sender, RoutedEventArgs e)
    {
        if (PublicList.SelectedItem is not ActionSubprogram sub) return;
        var references = new ActionReferenceIndex(Document, _reminders()).ForSubprogram(sub.Id, ActionSubprogramScope.Public);
        new ActionReferencesWindow(sub.Name, () => references, null, callRepairs: CallRepairs) { Owner = this }.ShowDialog();
    }

    private void DeletePublic(object sender, RoutedEventArgs e)
    {
        if (PublicList.SelectedItem is not ActionSubprogram sub) return;
        var references = new ActionReferenceIndex(Document, _reminders()).ForSubprogram(sub.Id, ActionSubprogramScope.Public);
        if (ActionReferencesWindow.BlockDeletion(this, sub.Name, references,
            r => r.SourceScope == ActionSubprogramScope.Public && r.SourceSubprogramId == sub.Id)) return;
        if (!BrandDialog.Confirm(this, Strings.Get("Confirm_Title"), ActionReferencesWindow.DeletePrompt(sub.Name, references))) return;
        Document.PublicSubprograms.Remove(sub); RefreshList(); RefreshInterfaceChanges();
    }

    private void SavePublic(object sender, RoutedEventArgs e)
    {
        try
        {
            RefreshInterfaceChanges();
            bool NeedsRepair(ActionReference reference) => CallRepairs.Resolve(reference) is { } call
                && MissingCallBinding.Find(call.Step, call.Target).Any();
            if (InterfaceChanges.SelectMany(c => c.References).Any(NeedsRepair))
            {
                ShowInterfaceChanges();
                return;
            }
            ActionProgramValidator.ValidatePublicSubprograms(Document.PublicSubprograms);
            _save?.Invoke(Document);
            DialogResult = true;
        }
        catch (Exception ex)
        {
            if (ActionProgramValidator.Diagnostic(ex) is { } expression)
            {
                FilterText.Text = "";
                PublicList.SelectedItem = Document.PublicSubprograms.FirstOrDefault(s => s.Id == expression.SubprogramId);
            }
            BrandDialog.Warn(this, Title, ex.Message);
        }
    }
}
