using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;
using Control = System.Windows.Controls.Control;

namespace Clockwork.Views;

public sealed record ActionProgramEditorContext(ActionLibraryDocument? Library = null, string? ActionId = null,
    string? SubprogramId = null, ActionSubprogramScope? Scope = null, IReadOnlyList<ActionSubprogram>? LocalDefinitions = null,
    Func<IReadOnlyList<Reminder>>? Reminders = null, bool CanEditPublicSubprograms = true,
    Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? DebugRunner = null,
    ActionBreakpointSet? Breakpoints = null, Action<Window>? EditSiteMap = null, Func<Window, string?>? PickMonitor = null,
    Action<string>? CopyParameterText = null,
    Func<ActionDefinition, ActionLibraryDocument, Task<ActionFlowResult>>? TrialRunner = null,
    Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? TraceRunner = null);

public partial class ActionProgramWindow : Window
{
    private sealed record Choice<T>(T Key, string Label, FrameworkElement? Icon = null, string? Detail = null, string? Help = null)
    {
        public override string ToString() => Label;
    }
    private sealed record Node(ActionProgramStep? Step, List<ActionProgramStep> Siblings);
    private sealed record ModuleCategoryItem(string Key, string Label)
    {
        public override string ToString() => Label;
    }
    private static readonly (string Key, string Label)[] ScheduleModes =
    [
        ("after", "Flow_ScheduleAfter"), ("at", "Flow_ScheduleAt"),
        ("rule", "Flow_ScheduleRule"), ("ask", "Flow_ScheduleAsk"),
    ];
    private readonly ObservableCollection<ActionVariable> _variables;
    private readonly HashSet<ActionProgramStep> _editedControls = [];
    private readonly Dictionary<string, ComboBox> _outputTargets = [];
    private readonly IReadOnlyList<ActionSubprogram> _subprograms;
    private readonly bool _isSubprogram;
    private readonly string? _subprogramId;
    private readonly ActionSubprogramScope? _editingScope;
    private readonly string? _actionId;
    private readonly Func<IReadOnlyList<Reminder>> _reminders;
    private readonly bool _canEditPublicSubprograms;
    private readonly Action<Window>? _editSiteMap;
    private readonly Func<Window, string?>? _pickMonitor;
    private readonly Action<string> _copyParameterText;
    private readonly Func<ActionDefinition, ActionLibraryDocument, Task<ActionFlowResult>>? _trialRunner;
    private readonly Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? _traceRunner;
    private readonly ActionEditorTrial _trial;
    private IReadOnlyList<ActionDefinition> _actions => LibraryDraft.Actions;
    private IReadOnlyList<ActionSubprogram> Definitions => _editingScope != ActionSubprogramScope.Local ? _subprograms : EditedDefinitions(_subprograms);
    private IReadOnlyList<ActionSubprogram> PublicDefinitions => _editingScope != ActionSubprogramScope.Public
        ? LibraryDraft.PublicSubprograms : EditedDefinitions(LibraryDraft.PublicSubprograms);
    private IReadOnlyList<ActionSubprogram> EditedDefinitions(IReadOnlyList<ActionSubprogram> source)
        => source.Select(s => s.Id != _subprogramId ? s : new ActionSubprogram
            { Id = s.Id, Name = s.Name, Variables = _variables.ToList(), Steps = Program.Steps }).ToList();
    public ActionProgram Program { get; }
    public ActionLibraryDocument LibraryDraft { get; }

    public ActionProgramWindow(ActionProgram program, ActionProgramEditorContext? context = null)
    {
        InitializeComponent();
        DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true, initialSizeOnly: true);
        // Native creation can shrink the requested height to the fallback before monitor sizing runs.
        SourceInitialized += (_, _) => Height = Math.Min(860, MaxHeight);
        Program = ConfigStore.DeepClone(program);
        LibraryDraft = ConfigStore.DeepClone(context?.Library ?? new());
        CallRepairs = new(LibraryDraft);
        _editingScope = context?.Scope;
        _isSubprogram = _editingScope != null;
        _subprogramId = context?.SubprogramId;
        _actionId = context?.ActionId;
        _reminders = context?.Reminders ?? (() => []);
        _canEditPublicSubprograms = context?.CanEditPublicSubprograms ?? true;
        _editSiteMap = context?.EditSiteMap;
        _pickMonitor = context?.PickMonitor;
        _copyParameterText = context?.CopyParameterText ?? (text => new Engine.ActionClipboardWriter().Write(new("text", Text: text), () => false));
        _trialRunner = context?.TrialRunner;
        _traceRunner = context?.TraceRunner;
        if (_pickMonitor == null && System.Windows.Application.Current is App) _pickMonitor = ActionMonitorPicker.Prompt;
        if (_editSiteMap == null && System.Windows.Application.Current is App app) _editSiteMap = app.EditSiteMap;
        ManagePublicButton.Visibility = _canEditPublicSubprograms ? Visibility.Visible : Visibility.Collapsed;
        _trial = new(this, TrialStatus, ProgramTraceButton);
        RunProgramButton.Visibility = (_trialRunner != null || _traceRunner != null) && !_isSubprogram ? Visibility.Visible : Visibility.Collapsed;
        _subprograms = _isSubprogram ? context?.LocalDefinitions ?? [] : Program.Subprograms;
        if (!_isSubprogram)
        {
            var action = LibraryDraft.Actions.FirstOrDefault(a => a.Id == _actionId);
            if (action == null) { action = new() { Name = Title }; LibraryDraft.Actions.Add(action); _actionId = action.Id; }
            action.Content = Program;
        }
        LoadDesignerActionSettings();
        _variables = new(Program.Variables);
        _variables.CollectionChanged += (_, _) => { Program.Variables = _variables.ToList(); UpdateVariableSidebar(); };
        VariablesGrid.ItemsSource = _variables;
        // The table's default view adds a new-row placeholder; the sidebar needs only actual declarations.
        SidebarVariables.ItemsSource = new ListCollectionView(_variables);
        VariableTypeColumn.ItemsSource = ActionVariableWindow.TypeItems;
        VariablesGrid.AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, new SelectionChangedEventHandler((_, _) =>
            Dispatcher.BeginInvoke(UpdateTableSettings, System.Windows.Threading.DispatcherPriority.DataBind)));
        VariablesGrid.CellEditEnding += CommitVariableEdit;
        VariablesGrid.PreparingCellForEdit += PrepareVariableDefault;
        ModuleCategories.ItemsSource = new[] {
            new ModuleCategoryItem("all", Strings.Get("Builder_All")),
            new("common", Strings.Get("Builder_Common")),
            new("system", Strings.Get("Sec_System")),
            new("interact", Strings.Get("Sec_Interact")),
            new("text", Strings.Get("Sec_Text")),
            new("logic", Strings.Get("Sec_Logic")),
        };
        ModuleCategories.SelectedValue = "all";
        SubprogramList.ItemsSource = Program.Subprograms;
        RefreshPublicSubprograms();
        VariablePortsHint.Visibility = SubprogramInputColumn.Visibility = SubprogramOutputColumn.Visibility = _isSubprogram ? Visibility.Visible : Visibility.Collapsed;
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Save,
            (_, _) => SaveProgram(this, new RoutedEventArgs())));
        InputBindings.Add(new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Save,
            System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control));
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Find,
            (_, _) => { ProgramTabs.SelectedIndex = 0; ModuleSearch.Focus(); ModuleSearch.SelectAll(); }));
        InputBindings.Add(new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Find,
            System.Windows.Input.Key.F, System.Windows.Input.ModifierKeys.Control));
        InitializeDebug(context);
        InitializeStepDrag();
        RefreshTree();
        AdvancedToolsToggle.IsChecked = _isSubprogram;
        UpdateAdvancedTools();
    }

    private void UpdateTableSettings()
    {
        TableSettingsButton.IsEnabled = !_debugRunning && VariablesGrid.SelectedItem is ActionVariable { Type: ActionValueType.Table };
        CSharpTypeButton.IsEnabled = !_debugRunning && VariablesGrid.SelectedItem is ActionVariable { Type: ActionValueType.Specified or ActionValueType.Any };
        CSharpTypeButton.ToolTip = VariablesGrid.SelectedItem is ActionVariable { Type: ActionValueType.Specified or ActionValueType.Any } variable && variable.CSharpType.Length > 0
            ? new TextBlock { Text = variable.CSharpType, FlowDirection = System.Windows.FlowDirection.LeftToRight }
            : Strings.Get(VariablesGrid.SelectedItem is ActionVariable { Type: ActionValueType.Any } ? "Flow_CSharpTypeHintPrompt" : "Flow_CSharpTypePrompt");
    }
    private void EditTableColumns(object sender, RoutedEventArgs e)
    {
        if (_debugRunning || !VariablesGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !VariablesGrid.CommitEdit(DataGridEditingUnit.Row, true)
            || VariablesGrid.SelectedItem is not ActionVariable { Type: ActionValueType.Table } variable) return;
        var window = new ActionTableColumnsWindow(variable.TableColumns) { Owner = this };
        if (window.ShowDialog() == true) variable.TableColumns = window.Columns;
    }
    private void RefreshTree(ActionProgramStep? selected = null)
    {
        selected ??= Program.Steps.FirstOrDefault();
        StepTree.Items.Clear();
        ParameterPanel.Children.Clear();
        _outputTargets.Clear();
        void Add(ItemsControl parent, List<ActionProgramStep> steps)
        {
            for (int index = 0; index < steps.Count; index++)
            {
                var step = steps[index];
                var label = TreeHeader(ActionModules.Get(step.Module).Label);
                if (!step.Enabled) label.TextDecorations = TextDecorations.Strikethrough;
                var available = step.SubprogramScope == ActionSubprogramScope.Public ? PublicDefinitions : Definitions;
                if (step.Module == "sys:subprogram" && available.FirstOrDefault(s => s.Id == step.SubprogramId) is { } target)
                    label.Text += " · " + target.Name;
                label.Text = $"{index + 1:00}  {label.Text}";
                label.FontWeight = FontWeights.SemiBold;
                label.Tag = label.Text;
                var item = new TreeViewItem { Header = DebugHeader(step, label), Tag = new Node(step, steps), IsExpanded = true };
                UpdateStepSummary(item, label, step);
                parent.Items.Add(item);
                if (ActionModules.HasBody(step.Module))
                {
                    var yes = new TreeViewItem { Header = TreeHeader(step.Module == "sys:if" ? "Flow_Then"
                        : step.Module is ActionAppointment.StepsModule or ActionStepGroup.Key ? "Flow_Steps" : "Flow_Body"),
                        Tag = new Node(null, step.Then), IsExpanded = true };
                    yes.SetResourceReference(StyleProperty, "FlowBranchItem");
                    item.Items.Add(yes);
                    Add(yes, step.Then);
                    if (step.Module == "sys:if")
                    {
                        var no = new TreeViewItem { Header = TreeHeader("Flow_Else"), Tag = new Node(null, step.Else), IsExpanded = true };
                        no.SetResourceReference(StyleProperty, "FlowBranchItem");
                        item.Items.Add(no);
                        Add(no, step.Else);
                    }
                }
                if (step == selected) item.IsSelected = true;
            }
        }
        Add(StepTree, Program.Steps);
        UpdateStepLabelWidths();
        StepsEmptyHint.Visibility = Program.Steps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStepCommands();
    }

    private FrameworkElement MakeModuleIcon(string key)
        => IconVisual.Make(PanelIcon.Resolve(null, ModuleIconKind(key)), 15,
            (TryFindResource("BrushMuted") as System.Windows.Media.Brush) ?? System.Windows.Media.Brushes.Gray);

    private static void UpdateStepSummary(TreeViewItem item, TextBlock label, ActionProgramStep step)
    {
        var caption = (string)label.Tag;
        var summary = ActionModules.SummarizeStep(step);
        var description = summary.Length > 0 ? caption + "\n" + summary : caption;
        if (Equals(item.ToolTip, description)) return;
        label.Text = caption;
        if (summary.Length > 0)
        {
            label.Inlines.Add(new System.Windows.Documents.LineBreak());
            var preview = new System.Windows.Documents.Run(summary) { FontSize = 12, FontWeight = FontWeights.Normal };
            preview.SetResourceReference(System.Windows.Documents.TextElement.ForegroundProperty, "BrushMuted");
            label.Inlines.Add(preview);
        }
        System.Windows.Automation.AutomationProperties.SetName(item, description);
        item.ToolTip = description;
    }

    private void UpdateSelectedSummary(ActionProgramStep step)
    {
        if (StepTree.SelectedItem is TreeViewItem { Header: StackPanel header } item && Selected?.Step == step)
            UpdateStepSummary(item, header.Children.OfType<TextBlock>().Single(), step);
    }

    private void ResizeStepTree(object sender, SizeChangedEventArgs e) => UpdateStepLabelWidths();

    private void UpdateStepLabelWidths()
    {
        void Fit(ItemsControl parent, int depth)
        {
            foreach (TreeViewItem item in parent.Items)
            {
                var label = item.Header as TextBlock
                    ?? (item.Header as System.Windows.Controls.Panel)?.Children.OfType<TextBlock>().FirstOrDefault();
                if (label != null)
                {
                    int reserved = item.Tag is Node { Step: null } ? 190 : 126;
                    label.MaxWidth = Math.Max(40, StepTree.ActualWidth - reserved - depth * 29);
                }
                Fit(item, depth + 1);
            }
        }
        Fit(StepTree, 0);
    }

    private void AddToBranch_Click(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_debugRunning || sender is not FrameworkElement { Tag: Node branch }) return;
        if (ModulePicker.SelectedItem is Choice<string> choice)
        {
            var step = ActionModules.Create(choice.Key);
            branch.Siblings.Add(step);
            RefreshTree(step);
        }
        else
        {
            ModuleSearch.Focus();
        }
    }

    private static TextBlock TreeHeader(string key)
    {
        var text = new TextBlock { Text = Strings.Get(key), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        text.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("Foreground")
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(TreeViewItem), 1),
        });
        return text;
    }

    private Node? Selected => (StepTree.SelectedItem as TreeViewItem)?.Tag as Node;

    private void CategoryChanged(object sender, SelectionChangedEventArgs e) => RefreshModules();
    private void ResizeWorkbench(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        // Keep the flow dominant; shrink supporting columns only when the window needs it.
        bool compact = Workbench.ActualWidth < 1000;
        PaletteColumn.Width = new GridLength(compact ? 210 : 250);
        InspectorColumn.Width = new GridLength(compact ? 260 : 320);
    }
    private Choice<string> ModuleChoice(ActionModule module, string? matchedOption)
    {
        string? hint = module.Key switch
        {
            ActionKeyInput.Key => "Flow_KeyInputExample",
            ActionSendKeys.Key => "Flow_SendKeysHint",
            _ => null
        };
        string? help = module.Key switch
        {
            ActionAssignment.Key => "Help_Assign",
            ActionDataModules.DictionaryKey => "Help_Dictionary",
            ActionJsonExtract.Key => "Help_JsonExtract",
            "sys:regexExtract" => "Help_Regex",
            ActionStateStorage.Key => "Help_StoreState",
            ActionInputScript.Key => "Help_InputScript",
            ActionKeyboardWait.Key => "Flow_KeyHint",
            ActionKeyOperation.Key => "Flow_KeyControlHint",
            ActionWindowInformation.Key => "Flow_InfoHint",
            ActionWindowOperations.Key => "Flow_OpHint",
            ActionWindowWait.Key => "Flow_WindowHint",
            ActionAppointment.StepsModule => "Flow_ScheduleStepsHint",
            ActionStepGroup.Key => "Flow_GroupHint",
            ActionEach.Key => "Flow_EachHint",
            _ => null
        };
        return new(module.Key, Strings.Get(module.Label), MakeModuleIcon(module.Key),
            matchedOption ?? (hint == null ? null : Strings.Get(hint)), help == null ? null : Strings.Get(help));
    }

    private static (int Rank, string? Option) MatchModule(ActionModule module, string query)
    {
        string label = Strings.Get(module.Label);
        if (label.Equals(query, StringComparison.CurrentCultureIgnoreCase)
            || module.Key.Equals(query, StringComparison.OrdinalIgnoreCase)) return (0, null);
        if (label.StartsWith(query, StringComparison.CurrentCultureIgnoreCase)
            || module.Key.StartsWith(query, StringComparison.OrdinalIgnoreCase)) return (1, null);
        if (label.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || module.Key.Contains(query, StringComparison.OrdinalIgnoreCase)) return (2, null);

        var options = module.Key == "sys:runAction" ? ActionModules.ActionOperations
            : ActionAppointment.IsModule(module.Key) ? ScheduleModes
            : module.Inputs.SelectMany(port => ActionModules.Choices(module.Key, port.Key));
        string? partial = null;
        foreach (var option in options)
        {
            string optionLabel = Strings.Get(option.Label);
            if (optionLabel.Equals(query, StringComparison.CurrentCultureIgnoreCase)) return (3, optionLabel);
            if (partial == null && optionLabel.Contains(query, StringComparison.CurrentCultureIgnoreCase))
                partial = optionLabel;
        }
        return (4, partial);
    }

    private void FilterModules(object sender, TextChangedEventArgs e) => RefreshModules(chooseBest: true);
    private void RefreshModules(bool chooseBest = false)
    {
        if (ModulePicker == null) return;
        var query = ModuleSearch.Text.Trim();
        var selectedKey = (ModulePicker.SelectedItem as Choice<string>)?.Key;
        var category = ModuleCategories.SelectedValue as string ?? "all";
        var choices = ActionModules.All
            .Where(module => InModuleCategory(module.Key, category))
            .Select(module => (Module: module, Match: MatchModule(module, query)))
            .Where(result => result.Match.Rank < 3 || result.Match.Option != null)
            .OrderBy(result => result.Match.Rank)
            .Select(result => ModuleChoice(result.Module, result.Match.Option)).ToList();
        ModulePicker.ItemsSource = choices;
        ModulePicker.SelectedItem = (chooseBest ? null : choices.FirstOrDefault(m => m.Key == selectedKey)) ?? choices.FirstOrDefault();
        ModuleEmptyHint.Visibility = choices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void AddModuleByDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(ModulePicker, source) is ListBoxItem)
            AddStep(sender, e);
    }

    private void ModuleKeys(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == System.Windows.Input.Key.Enter)
        {
            AddStep(sender, e);
            e.Handled = true;
        }
        else if (e.Key == System.Windows.Input.Key.Escape && ModuleSearch.Text.Length > 0)
        {
            ModuleSearch.Clear();
            e.Handled = true;
        }
    }

    private void UpdateStepCommands()
    {
        var node = Selected;
        int index = node?.Step is { } step ? node.Siblings.IndexOf(step) : -1;
        EditStepButton.IsEnabled = PopoutParametersButton.IsEnabled = DeleteStepButton.IsEnabled = !_debugRunning && index >= 0;
        MoveUpButton.IsEnabled = !_debugRunning && index > 0;
        MoveDownButton.IsEnabled = !_debugRunning && index >= 0 && index < node!.Siblings.Count - 1;
    }

    private void SelectStepOnRightClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;
        while (source != null && source is not TreeViewItem)
            source = source is System.Windows.Media.Visual ? System.Windows.Media.VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        if (source is TreeViewItem { Tag: Node { Step: not null } } item)
            item.IsSelected = true;
    }

    private void StepContextMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (_debugRunning || Selected?.Step is not { } step) { e.Handled = true; return; }
        int index = Selected.Siblings.IndexOf(step);
        StepMenuToggle.IsChecked = step.Enabled;
        StepMenuUp.IsEnabled = index > 0;
        StepMenuDown.IsEnabled = index >= 0 && index < Selected.Siblings.Count - 1;
    }

    private void ToggleSelectedStepEnabled(object sender, RoutedEventArgs e)
    {
        if (_debugRunning || Selected?.Step is not { } step) return;
        step.Enabled = !step.Enabled;
        RefreshTree(step);
    }

    private void DuplicateSelectedStep(object sender, RoutedEventArgs e)
    {
        if (_debugRunning || Selected is not { Step: { } step } node) return;
        var copy = ConfigStore.DeepClone(step);
        static void ReassignIds(ActionProgramStep current)
        {
            current.Id = Guid.NewGuid().ToString("N");
            foreach (var child in current.Then) ReassignIds(child);
            foreach (var child in current.Else) ReassignIds(child);
        }
        ReassignIds(copy);
        node.Siblings.Insert(node.Siblings.IndexOf(step) + 1, copy);
        RefreshTree(copy);
    }

    private void AddStep(object sender, RoutedEventArgs e)
    {
        if (_debugRunning) return;
        if (ModulePicker.SelectedItem is not Choice<string> choice) return;
        InsertStep(ActionModules.Create(choice.Key));
    }

    private void InsertStep(ActionProgramStep step)
    {
        var node = Selected;
        var steps = node?.Siblings ?? Program.Steps;
        steps.Insert(node?.Step is { } current ? steps.IndexOf(current) + 1 : steps.Count, step);
        RefreshTree(step);
    }

    private void DeleteStep(object sender, RoutedEventArgs e)
    {
        if (_debugRunning) return;
        if (Selected is not { Step: { } step } node) return;
        int CountNested(ActionProgramStep parent) => parent.Then.Concat(parent.Else).Sum(child => 1 + CountNested(child));
        int children = CountNested(step);
        var label = Strings.Get(ActionModules.Get(step.Module).Label);
        if (!BrandDialog.Confirm(this, Strings.Get("Confirm_Title"),
                children > 0 ? Strings.Lf("Confirm_DeleteBlockWithSteps", label, children)
                    : Strings.Lf("Confirm_DeleteItem", label))) return;
        node.Siblings.Remove(step);
        RefreshTree();
    }

    private void MoveUp(object sender, RoutedEventArgs e) => Move(-1);
    private void MoveDown(object sender, RoutedEventArgs e) => Move(1);
    private void Move(int direction)
    {
        if (_debugRunning) return;
        if (Selected is not { Step: { } step } node) return;
        int index = node.Siblings.IndexOf(step), next = index + direction;
        if (next < 0 || next >= node.Siblings.Count) return;
        node.Siblings.RemoveAt(index);
        node.Siblings.Insert(next, step);
        RefreshTree(step);
    }

    private void Label(string key)
        => ParameterPanel.Children.Add(new TextBlock { Text = Strings.Get(key), TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 12, 0, 4) });

    private void SelectStep(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        UpdateStepCommands();
        if (Selected?.Step != null && InspectorTabs != null)
        {
            InspectorTabs.SelectedItem = StepParametersTab;
            if (e.OldValue is TreeViewItem { Tag: Node old } && old.Step != Selected.Step)
                ParameterScroll.ScrollToTop();
        }
        ShowParameters();
    }

    private bool ShowingAdvancedTools => AdvancedToolsToggle.IsChecked == true;

    private void AdvancedTools_Changed(object sender, RoutedEventArgs e)
    {
        if (_variables == null) return;
        if (!ShowingAdvancedTools) ProgramTabs.SelectedItem = StepsTab;
        UpdateAdvancedTools();
    }

    private void UpdateAdvancedTools()
    {
        var visibility = ShowingAdvancedTools ? Visibility.Visible : Visibility.Collapsed;
        VariablesTab.Visibility = DebugTab.Visibility = visibility;
        SubprogramsTab.Visibility = PublicSubprogramsTab.Visibility = _isSubprogram ? Visibility.Collapsed : visibility;
        UpdateVariableSidebar();
    }

    private void UpdateVariableSidebar()
    {
        bool show = _isSubprogram || ShowingAdvancedTools;
        VariableSidebar.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        VariableSplitter.Visibility = show && !_isSubprogram ? Visibility.Visible : Visibility.Collapsed;
        var variableRow = Inspector.RowDefinitions[0];
        variableRow.MinHeight = show ? 72 : 0;
        variableRow.Height = !show ? new GridLength(0) : !_isSubprogram && _variables.Count == 0
            ? new GridLength(72) : new GridLength(1.1, GridUnitType.Star);
        Inspector.RowDefinitions[1].Height = new GridLength(show && !_isSubprogram ? 6 : 0);
    }

    private void ProgramTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource is not TabControl || _variables == null) return;
        // Validation and other direct navigation can open a tool from the steps view.
        if (ReferenceEquals(e.OriginalSource, ProgramTabs) && ProgramTabs.SelectedItem is TabItem tab && tab != StepsTab)
            AdvancedToolsToggle.IsChecked = true;
        ShowParameters();
    }

    private List<Choice<string>> ActionTargetChoices()
    {
        var byName = _actions.ToLookup(action => action.Name, StringComparer.Ordinal);
        return _actions.Select(action => new Choice<string>(action.Id, ActionDefinitions.CandidateLabel(action, byName))).ToList();
    }

    private void ShowParameters()
    {
        ParameterPanel.Children.Clear();
        _outputTargets.Clear();
        ParameterEmptyHint.Visibility = Selected?.Step == null ? Visibility.Visible : Visibility.Collapsed;
        InlineStepTitle.Text = Selected?.Step is { } selectedStep
            ? Strings.Get(ActionModules.Get(selectedStep.Module).Label)
            : Strings.Get("Builder_Parameters");
        if (Selected?.Step is not { } step) return;
        var module = ActionModules.Describe(step, ActionModules.Get(step.Module));
        ActionSubprogram? subprogram = null;
        if (step.Module == "sys:subprogram")
        {
            if (step.SubprogramId.Length == 0) Label("Call_Explain");
            Label("Flow_Subprogram");
            var targets = new[] { new Choice<string>("", Strings.Get("Sum_Unset")) }
                .Concat(Definitions.Select(s => new Choice<string>("Local:" + s.Id, s.Name + " · " + Strings.Get("Flow_Subprograms"))))
                .Concat(PublicDefinitions.Select(s => new Choice<string>("Public:" + s.Id, s.Name + " · " + Strings.Get("Flow_PublicSubprograms")))).ToList();
            var target = new ComboBox { ItemsSource = targets, DisplayMemberPath = "Label", SelectedValuePath = "Key",
                SelectedValue = step.SubprogramId.Length == 0 ? "" : step.SubprogramScope + ":" + step.SubprogramId, Tag = "subprogram" };
            target.SelectionChanged += (_, _) =>
            {
                string selected = target.SelectedValue as string ?? "";
                int separator = selected.IndexOf(':');
                step.SubprogramScope = selected.StartsWith("Public:", StringComparison.Ordinal) ? ActionSubprogramScope.Public : ActionSubprogramScope.Local;
                step.SubprogramId = separator < 0 ? "" : selected[(separator + 1)..];
                // An explicit reset clears the call. Switching targets keeps bindings available for review.
                if (step.SubprogramId.Length == 0)
                {
                    foreach (var key in step.Inputs.Keys.Where(k => k.StartsWith("input:", StringComparison.Ordinal)).ToArray()) step.Inputs.Remove(key);
                    foreach (var key in step.Outputs.Keys.Where(k => k.StartsWith("output:", StringComparison.Ordinal)).ToArray()) step.Outputs.Remove(key);
                }
                RefreshTree(step);
            };
            ParameterPanel.Children.Add(target);
            if (targets.Any(t => t.Key == (string?)target.SelectedValue) && step.SubprogramId.Length > 0)
            {
                subprogram = ActionModules.ResolveSubprogram(step, Definitions, PublicDefinitions);
                module = ActionModules.Get(step, Definitions, PublicDefinitions);
                SubprogramBindingRepairPanel.Add(ParameterPanel, step, subprogram, () => RefreshTree(step));
            }
        }
        var enabled = new CheckBox { Content = Strings.Get("Col_Enabled"), IsChecked = step.Enabled };
        enabled.Click += (_, _) => { step.Enabled = enabled.IsChecked == true; RefreshTree(step); };
        ParameterPanel.Children.Add(enabled);
        if (step.Module == ActionSiteMap.Key)
        {
            var sites = new System.Windows.Controls.Button { Content = Strings.Get("Site_Open"), Tag = "edit:sites", IsEnabled = _editSiteMap != null,
                ToolTip = Strings.Get("Site_SettingsTip"), Margin = new Thickness(0,8,0,0) };
            sites.Click += (_, _) => { try { _editSiteMap?.Invoke(ParameterOwner); } catch (Exception error) { BrandDialog.Warn(ParameterOwner, Title, error.Message); } };
            ParameterPanel.Children.Add(sites);
        }
        if (step.Module == ActionAppointment.StepsModule) Label("Flow_ScheduleStepsHint");
        if (step.Module == ActionStepGroup.Key) Label("Flow_GroupHint");
        if (step.Module == ActionEach.Key) Label("Flow_EachHint");
        if (ActionModules.FixedScheduleMode(step) is "rule" or "ask")
        {
            var timing = new System.Windows.Controls.Button { Content = Strings.Get("Flow_EditTiming"), Tag = "edit:timing" };
            timing.Click += (_, _) =>
            {
                var picked = ActionAppointmentTimingEditor.Edit(ParameterOwner, step.Timing ?? ActionAppointmentTiming.NewSeed(DateTime.Now));
                if (picked != null) { step.Timing = picked; ShowParameters(); }
            };
            ParameterPanel.Children.Add(timing);
            if (step.Timing != null) ParameterPanel.Children.Add(new TextBlock { Text = ReminderDisplay.ScheduleSummary(step.Timing.ToReminder()), TextWrapping = TextWrapping.Wrap });
        }
        foreach (var port in module.Inputs)
        {
            if (ActionModules.FixedActionOperation(step) is { } operation && !ActionModules.UsesActionInput(operation, port.Key)) continue;
            if (ActionModules.FixedScheduleMode(step) is { } scheduleMode && !ActionModules.UsesScheduleInput(scheduleMode, port.Key)) continue;
            if (!ActionModules.UsesInput(step, port.Key)) continue;
            bool callInput = subprogram != null && port.IsVariable;
            bool fieldAdvanced = callInput || IsFieldAdvanced(step, port.Key);
            string? help = ParameterHelp(port.Label);
            var inputLabel = new TextBlock { Text = callInput ? Strings.Get("Flow_SubprogramInput") + " · " + port.DisplayLabel : port.DisplayLabel, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            if (help != null) SetHelp(inputLabel, help);
            if (!port.LiteralOnly && !callInput)
            {
                var headerRow = new DockPanel { Margin = new Thickness(0, 12, 0, 4) };
                var bindToggle = CreateBindingToggle(step, port);
                DockPanel.SetDock(bindToggle, Dock.Right);
                headerRow.Children.Add(bindToggle);
                headerRow.Children.Add(inputLabel);
                ParameterPanel.Children.Add(headerRow);
            }
            else
            {
                inputLabel.Margin = new Thickness(0, 12, 0, 4);
                ParameterPanel.Children.Add(inputLabel);
            }
            bool supplied = step.Inputs.TryGetValue(port.Key, out var binding);
            binding ??= new() { Value = port.DefaultValue };
            // Selecting or opening a step must not materialize omitted defaults in its draft.
            if (step.Module == ActionKeyInput.Key && port.Key == "keys")
            {
                ParameterPanel.Children.Add(new ActionKeyChordEditor(binding.Value, value =>
                { binding.Value = value; step.Inputs[port.Key] = binding; })); continue;
            }
            var choices = new List<Choice<string>> { new("", Strings.Get("Input_Fixed")) };
            if (port.RequireVariable) choices.Clear();
            if (port.IsVariable)
            {
                string fallback = subprogram?.Variables.FirstOrDefault(v => v.Name == port.Label)?.DefaultValue ?? "";
                choices.Insert(0, new("\0", Strings.Get("Ed_AskDefault") + (fallback.Length == 0 ? "" : " · " + fallback)));
            }
            choices.AddRange(_variables.Where(v => (step.Module != "sys:if" || v.Type is ActionValueType.Boolean or ActionValueType.Specified) && ActionModules.CanBindInput(port, v.Type))
                .Select(v => new Choice<string>(v.Name, v.Name)));
            if (step.Module != "sys:if" && !port.RequireVariable) choices.Add(new(ActionModules.InputParameterName, ActionModules.InputParameterName));
            var source = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Label", SelectedValuePath = "Key",
                SelectedValue = port.IsVariable && !supplied ? "\0" : binding.Variable, Tag = port.Key, Margin = new Thickness(0, 0, 0, 4) };
            var value = new TextBox { Text = binding.Value, Tag = port.Key, IsEnabled = (string?)source.SelectedValue == "",
                TextWrapping = TextWrapping.Wrap, AcceptsReturn = port.Type is ActionValueType.Text or ActionValueType.Dictionary or ActionValueType.List
                    || step.Module == ActionJsonExtract.Key && port.Key == "data" || step.Module == ActionDataModules.DictionaryKey && port.Key == "value"
                    || step.Module == ActionAssignment.Key && port.Key == "input" };
            if (callInput)
            {
                System.Windows.Automation.AutomationProperties.SetName(source, Strings.Get("Flow_SubprogramInput") + " · " + port.DisplayLabel);
                value.Visibility = value.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
            }
            void SetValueDirection()
            {
                bool technical = step.Module == ActionInputScript.Key || step.Module == ActionStateStorage.Key && port.Key is "type" or "key" or "overlayIcon" or "badgeColor" or "badgeTextColor" || step.Module == ActionCompute.Key || step.Module == ActionMouse.Key || step.Module == ActionKeyOperation.Key || step.Module == ActionKeyInput.Key || step.Module == ActionSendKeys.Key || step.Module == ActionOutputText.Key && port.Key != "content" || step.Module == ActionWindowOperations.Key && port.Key is "type" or "hWnd" or "x" or "y" or "width" or "height" or "area" or "showCmd" or "alpha" or "borderColor" or "switchSimilarDirection" or "edgeAutoHideAction" or "edgeAutoHideEdge" or "edgeAutoHideRevealDip" or "edgeAutoHideDelayMs"
                    || step.Module == ActionWindowInformation.Key && port.Key is "which" or "hWnd" or "className" or "procIdOrName" or "onlyVisible"
                    || step.Module == ActionWindowWait.Key && port.Key is "waitFor" or "targetType" or "hWnd" or "processName" or "className"
                    || step.Module == ActionKeyboardWait.Key && port.Key is "operation" or "waitingKeys" or "modifierKeys" or "fontfamily" or "winLocation"
                    || step.Module == ActionClipboardWrite.Key && port.Key is "type" or "customFormat" or "html" || step.Module == ActionWaitWindow.Key && port.Key is "mode" or "winLocation" or "progress" or "activateMode" || ActionModules.IsNumeric(port.Type) || port.Type == ActionValueType.DateTime
                    || ActionAppointment.IsModule(step.Module) && port.Key == "at"
                    || step.Module == ActionJsonExtract.Key && port.Key is "data" or "p0" or "p1" or "p2" or "p3" or "p4"
                    || step.Module == ActionSelectedText.Key && port.Key == "format"
                    || step.Module == ActionSiteMap.Key && port.Key is "url" or "mode"
                    || step.Module == ActionAudio.Key && port.Key is "operation" or "id" or "mute"
                    || step.Module == ActionSound.Key && port.Key is "type" or "localSound" or "uri"
                    || step.Module == ActionMonitor.Key && port.Key is "operation" or "target" or "screenId"
                    || step.Module == ActionProcessInformation.CheckKey && port.Key == "process"
                    || step.Module == ActionSmartOpen.Key && port.Key == "text"
                    || step.Module is ActionLaunch.FileKey or ActionLaunch.FolderKey && port.Key == "path"
                    || step.Module is ActionRun.Key or ActionLaunch.ProgramKey && port.Key is "path" or "arg" or "setWorkingDir" or "alternativePath"
                    || step.Module == ActionRun.Key && port.Key is "activateWindowHotkey" or "username" or "outputEncoding" or "envVariables"
                    || step.Module == ActionTextSelect.Key && port.Key is "operation" or "currValue"
                    || step.Module == ActionUserInput.Key && port.Key is "type" or "texttools" or "extraSettings" or "pattern" or "winLocation" or "fontfamily" or "imeState"
                    || step.Module == ActionUserInput.Key && port.Key == "defaultValue" && step.Inputs.GetValueOrDefault("type") is { Variable.Length: 0, Value: "number" or "date_time" }
                    || step.Module == ActionSelect.Key && port.Key is "type" or "winLocation" or "maxWinSize" or "keepLastPos" or "showFilter" or "imeState" or "windowKey"
                    || step.Module == ActionNotification.Key && port.Key is "type" or "placement" or "duplicate" or "clickAction"
                    || step.Module == ActionMessageBox.Key && port.Key is "operation" or "icon" or "customIcon" or "buttons" or "customButtons" or "defaultButton"
                    || step.Module == ActionExplorerPath.Key && port.Key is "operation" or "path"
                    || step.Module == ActionSelectedFiles.Key && port.Key is "operation" or "sortType" or "pathList" or "winHandle"
                    || step.Module == ActionClipboardText.Key && port.Key is "format" or "customFormat" or "encoding"
                    || step.Module == ActionStringProcess.Key && port.Key is "method" or "srcEncoding" or "dstEncoding" or "start" or "length" or "totalWidth";
                if (technical || value.Text.StartsWith("$=", StringComparison.Ordinal) || value.Text.StartsWith("$$", StringComparison.Ordinal))
                    value.FlowDirection = System.Windows.FlowDirection.LeftToRight;
                else value.ClearValue(FlowDirectionProperty);
            }
            SetValueDirection();
            if (port.RequireVariable) value.Visibility = Visibility.Collapsed;
            source.SelectionChanged += (_, _) =>
            {
                string selection = source.SelectedValue as string ?? "";
                if (selection == "\0") step.Inputs.Remove(port.Key);
                else { binding.Variable = selection; step.Inputs[port.Key] = binding; }
                UpdateSelectedSummary(step);
                value.IsEnabled = selection == "";
                if (callInput) value.Visibility = value.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
                if (ActionModules.IsControl(step.Module, port.Key)) { _editedControls.Add(step); ShowParameters(); }
                else if (step.Module == "sys:runAction" || ActionAppointment.IsModule(step.Module)) ShowParameters();
            };
            value.TextChanged += (_, _) =>
            {
                if (binding.Value != value.Text && ActionModules.IsControl(step.Module, port.Key)) _editedControls.Add(step);
                binding.Value = value.Text; if (value.IsEnabled) step.Inputs[port.Key] = binding;
                SetValueDirection();
                UpdateSelectedSummary(step);
            };
            if (step.Module == "sys:runAction" && port.Key == "type" || ActionAppointment.IsModule(step.Module) && port.Key == "mode"
                || ActionModules.IsControl(step.Module, port.Key))
                value.LostKeyboardFocus += (_, _) => Dispatcher.BeginInvoke(() =>
                    { if (Selected?.Step == step) ShowParameters(); });
            if (!port.LiteralOnly) { source.Visibility = fieldAdvanced ? Visibility.Visible : Visibility.Collapsed; ParameterPanel.Children.Add(source); }
            bool usesChoice = false;
            if (binding.Variable.Length == 0 && (step.Module == "sys:runAction" && port.Key is "type" or "actionId"
                || ActionAppointment.IsModule(step.Module) && port.Key is "mode" or "actionId"))
            {
                var options = port.Key == "mode"
                    ? ScheduleModes.Select(mode => new Choice<string>(mode.Key, Strings.Get(mode.Label))).ToList()
                    : port.Key == "type"
                    ? ActionModules.ActionOperations.Select(o => new Choice<string>(o.Key, Strings.Get(o.Label))).ToList()
                    : ActionTargetChoices();
                var selector = new ComboBox { ItemsSource = options, DisplayMemberPath = "Label", SelectedValuePath = "Key",
                    SelectedValue = binding.Value, Tag = "select:" + port.Key, Margin = new Thickness(0, 0, 0, 4) };
                selector.SelectionChanged += (_, _) =>
                {
                    if (selector.SelectedValue is not string selected) return;
                    value.Text = selected;
                    if (port.Key is "type" or "mode") RefreshTree(step);
                };
                selector.Visibility = fieldAdvanced || !UsesAdvancedBinding(port, binding) ? Visibility.Visible : Visibility.Collapsed;
                usesChoice = selector.SelectedIndex >= 0;
                ParameterPanel.Children.Add(selector);
            }
            if (binding.Variable.Length == 0 && ActionModules.Choices(step.Module, port.Key) is { Length: > 0 } textOptions)
            {
                var selector = new ComboBox { ItemsSource = textOptions.Select(p => new Choice<string>(p.Key, Strings.Get(p.Label))).ToList(),
                    DisplayMemberPath = "Label", SelectedValuePath = "Key", SelectedValue = binding.Value, Tag = "select:" + port.Key, Margin = new Thickness(0, 0, 0, 4) };
                selector.SelectionChanged += (_, _) =>
                {
                    if (selector.SelectedValue is not string selected) return;
                    value.Text = selected; RefreshTree(step);
                };
                selector.Visibility = fieldAdvanced || !UsesAdvancedBinding(port, binding) ? Visibility.Visible : Visibility.Collapsed;
                usesChoice = selector.SelectedIndex >= 0;
                ParameterPanel.Children.Add(selector);
            }
            if (step.Module == ActionRun.Key && port.Key == "password")
            {
                var password = new PasswordBox { Password = value.Text, Tag = port.Key, IsEnabled = value.IsEnabled, MinHeight = 28,
                    FontSize = 13, Padding = new Thickness(6, 2, 6, 2), BorderThickness = new Thickness(1), VerticalContentAlignment = VerticalAlignment.Center };
                password.SetResourceReference(Control.BackgroundProperty, "BrushInk"); password.SetResourceReference(Control.ForegroundProperty, "BrushPaper");
                password.SetResourceReference(Control.BorderBrushProperty, "BrushLine"); password.SetResourceReference(Control.FontFamilyProperty, "FontBody");
                System.Windows.Automation.AutomationProperties.SetName(password, port.DisplayLabel);
                password.PasswordChanged += (_, _) => value.Text = password.Password;
                source.SelectionChanged += (_, _) => password.IsEnabled = value.IsEnabled;
                ParameterPanel.Children.Add(password);
                if (!fieldAdvanced && UsesAdvancedBinding(port, binding))
                {
                    password.Visibility = Visibility.Collapsed;
                    AddFieldExpandNotice(step, port);
                }
            }
            else
            {
                ActionParameterShortcuts.Attach(value, !port.LiteralOnly, _copyParameterText,
                    error => BrandDialog.Warn(ParameterOwner, Title, error.Message));
                if (!port.LiteralOnly) ActionExpressionCompletion.Attach(value, () => _variables);
                if (help != null) SetHelp(value, help, value.ToolTip as string);
                ParameterPanel.Children.Add(value);
                if (!callInput) PresentSimpleParameter(step, port, binding, inputLabel, value, usesChoice, help);
            }
        }
        if (step.Module == ActionMonitor.Key && ActionMonitor.UsesInput(step, "screenId"))
        {
            var pick = new System.Windows.Controls.Button { Content = Strings.Get("Flow_MonitorPick"), IsEnabled = _pickMonitor != null, Tag = "pick:monitor", Margin = new Thickness(0, 4, 0, 8) };
            pick.Click += (_, _) => {
                try { if (_pickMonitor?.Invoke(ParameterOwner) is { } id) { step.Inputs["screenId"] = new() { Value = ActionMonitor.Id(id) }; ShowParameters(); } }
                catch (Exception error) { BrandDialog.Warn(ParameterOwner, Title, error.Message); }
            };
            ParameterPanel.Children.Add(pick);
        }
        if (step.Module == ActionClipboardImage.Key) Label("Flow_ClipboardImageHint");
        if (step.Module == ActionMouse.Key) Label("Flow_MouseHint");
        if (step.Module == ActionKeyInput.Key) Label("Flow_KeyInputHint");
        if (step.Module == ActionSendKeys.Key) Label("Flow_SendKeysHint");
        if (step.Module == ActionKeyOperation.Key) Label("Flow_KeyControlHint");
        if (step.Module == ActionKeyboardWait.Key) Label("Flow_KeyHint");
        if (step.Module == ActionWindowWait.Key) Label("Flow_WindowHint");
        if (step.Module == ActionWindowInformation.Key) Label("Flow_InfoHint");
        if (step.Module == ActionWindowOperations.Key) Label("Flow_OpHint");

        var usedOutputs = module.Outputs
            .Where(port => !(ActionModules.FixedActionOperation(step) is { } operation && !ActionModules.UsesActionOutput(operation, port.Key)))
            .Where(port => ActionModules.UsesOutput(step, port.Key))
            .ToArray();
        if (usedOutputs.Length > 0)
        {
            bool hasBoundOutput = usedOutputs.Any(port => !string.IsNullOrEmpty(step.Outputs.GetValueOrDefault(port.Key)));
            bool showOutputs = subprogram != null || IsAdvanced || hasBoundOutput || _expandedOutputs.Contains(step.Id);
            var outputsVis = showOutputs ? Visibility.Visible : Visibility.Collapsed;
            var outputsToggle = new System.Windows.Controls.Primitives.ToggleButton
            {
                Content = Strings.Lf("Builder_OutputVars", usedOutputs.Length),
                IsChecked = showOutputs,
                HorizontalAlignment = System.Windows.HorizontalAlignment.Left,
                Margin = new Thickness(0, 14, 0, 4),
            };
            outputsToggle.Click += (_, _) =>
            {
                if (!_expandedOutputs.Remove(step.Id)) _expandedOutputs.Add(step.Id);
                ShowParameters();
            };
            if (subprogram == null && !IsAdvanced && !hasBoundOutput) ParameterPanel.Children.Add(outputsToggle);
            var outputHeading = new TextBlock { Text = Strings.Get(subprogram == null ? "Ed_OutputVar" : "Call_OutputHint"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 12, 0, 4), Visibility = outputsVis };
            ParameterPanel.Children.Add(outputHeading);
            foreach (var port in usedOutputs)
            {
                ParameterPanel.Children.Add(new TextBlock { Text = port.DisplayLabel, TextWrapping = TextWrapping.Wrap,
                    Visibility = outputsVis, Margin = new Thickness(0, 10, 0, 4) });
                var choices = new List<Choice<string>> { new("", Strings.Get("Sum_Unset")) };
                choices.AddRange(_variables.Where(v => ActionModules.CanReceive(port.Type, v.Type))
                    .Select(v => new Choice<string>(v.Name, v.Name)));
                const string newReceiver = "\0new";
                var declaration = subprogram?.Variables.FirstOrDefault(v => v.IsOutput && "output:" + v.Name == port.Key);
                if (declaration != null) choices.Add(new(newReceiver, Strings.Get("Flow_NewVariable")));
                var target = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Label", SelectedValuePath = "Key",
                    SelectedValue = step.Outputs.GetValueOrDefault(port.Key, ""), Tag = port.Key, Visibility = outputsVis };
                System.Windows.Automation.AutomationProperties.SetName(target, port.DisplayLabel);
                target.SelectionChanged += (_, _) =>
                {
                    if (target.SelectedValue as string == newReceiver && declaration != null)
                    {
                        string name = declaration.Name;
                        for (int suffix = 2; _variables.Any(v => v.Name == name); suffix++) name = declaration.Name + suffix;
                        if (EditStepVariable(null, new() { Name = name, Type = declaration.Type, CSharpType = declaration.CSharpType }) is { } receiver)
                            step.Outputs[port.Key] = receiver.Name;
                        RefreshTree(step);
                        return;
                    }
                    if (subprogram != null && string.IsNullOrEmpty(target.SelectedValue as string)) step.Outputs.Remove(port.Key);
                    else step.Outputs[port.Key] = target.SelectedValue as string ?? "";
                    UpdateSelectedSummary(step);
                };
                _outputTargets.Add(port.Key, target);
                ParameterPanel.Children.Add(target);
            }
        }
    }

    private void ReconcileEditedStep(ActionProgramStep step)
    {
        var module = ActionModules.Describe(step, ActionModules.Get(step.Module));
        foreach (var control in module.Inputs.Where(p => ActionModules.IsControl(step.Module, p.Key)))
        {
            var binding = step.Inputs.GetValueOrDefault(control.Key);
            string value = binding?.Value ?? control.DefaultValue;
            if (binding?.Variable.Length > 0 || value.StartsWith('$')) return;
            bool known = control.Type == ActionValueType.Boolean ? bool.TryParse(value, out _)
                : step.Module == "sys:runAction" ? ActionModules.FixedActionOperation(step) != null
                : ActionAppointment.IsModule(step.Module) ? ActionModules.FixedScheduleMode(step) != null
                : ActionModules.Choices(step.Module, control.Key).Any(c => c.Key == value);
            if (!known) return;
        }
        foreach (var port in module.Inputs)
            if (!ActionModules.UsesInput(step, port.Key)
                || ActionModules.FixedActionOperation(step) is { } operation && !ActionModules.UsesActionInput(operation, port.Key)
                || ActionModules.FixedScheduleMode(step) is { } mode && !ActionModules.UsesScheduleInput(mode, port.Key)) step.Inputs.Remove(port.Key);
        foreach (var (key, name) in step.Outputs.ToArray())
        {
            var port = module.Outputs.FirstOrDefault(p => p.Key == key); var target = _variables.FirstOrDefault(v => v.Name == name);
            if (port == null) continue;
            if (!ActionModules.UsesOutput(step, key)
                || ActionModules.FixedActionOperation(step) is { } operation && !ActionModules.UsesActionOutput(operation, key)
                || target == null
                || !ActionModules.CanReceive(port.Type, target.Type)) step.Outputs.Remove(key);
        }
    }

    private void PrepareSave() => PrepareDraft(preview: false);

    private ActionLibraryDocument PrepareDraft(bool preview)
    {
        CaptureDesignerActionSettings();
        Program.Variables = _variables.ToList();
        var originals = new List<(ActionProgramStep Step, Dictionary<string, ActionParameter> Inputs, Dictionary<string, string> Outputs)>();
        void Visit(List<ActionProgramStep> steps)
        {
            foreach (var step in steps)
            {
                if (_editedControls.Contains(step))
                {
                    originals.Add((step, step.Inputs, step.Outputs));
                    step.Inputs = new(step.Inputs); step.Outputs = new(step.Outputs);
                    ReconcileEditedStep(step);
                }
                Visit(step.Then); Visit(step.Else);
            }
        }
        bool keepBindings = false;
        try
        {
            Visit(Program.Steps);
            ActionProgramValidator.Validate(Program, _isSubprogram ? Definitions : null, PublicDefinitions);
            if (!_isSubprogram) ActionProgramValidator.ValidatePublicSubprograms(PublicDefinitions);
            if (preview) return ConfigStore.DeepClone(LibraryDraft);
            keepBindings = true;
            return LibraryDraft;
        }
        finally
        {
            // Only a successful save commits the removal of bindings hidden by a mode change.
            if (!keepBindings)
                foreach (var (step, inputs, outputs) in originals) { step.Inputs = inputs; step.Outputs = outputs; }
        }
    }

    private void SaveProgram(object sender, RoutedEventArgs e)
    {
        if (_debugRunning) return;
        if (!VariablesGrid.CommitEdit(DataGridEditingUnit.Cell, true)
            || !VariablesGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        try
        {
            PrepareSave();
            DialogResult = true;
        }
        catch (Exception ex) { ReportDesignerError(ex); }
    }

    internal void SelectDiagnostic(ActionExpressionException error)
    {
        if (!_isSubprogram && error.SubprogramId != null)
        {
            bool shared = error.SubprogramScope == ActionSubprogramScope.Public;
            ProgramTabs.SelectedItem = shared ? PublicSubprogramsTab : SubprogramsTab;
            var list = shared ? PublicSubprogramList : SubprogramList;
            list.SelectedItem = (shared ? PublicDefinitions : Definitions).FirstOrDefault(s => s.Id == error.SubprogramId);
            return;
        }
        if (error.VariableName != null)
        {
            ProgramTabs.SelectedItem = VariablesTab;
            VariablesGrid.SelectedItem = _variables.FirstOrDefault(v => v.Name == error.VariableName);
            if (VariablesGrid.SelectedItem != null) VariablesGrid.ScrollIntoView(VariablesGrid.SelectedItem);
            return;
        }
        ProgramTabs.SelectedIndex = 0;
        bool Select(ItemsControl parent)
        {
            foreach (TreeViewItem node in parent.Items)
            {
                if ((node.Tag as Node)?.Step?.Id == error.StepId) { node.IsSelected = true; node.BringIntoView(); return true; }
                if (Select(node)) return true;
            }
            return false;
        }
        if (!Select(StepTree)) return;
        InspectorTabs.SelectedItem = StepParametersTab;
        if (error.Field != null && Selected?.Step?.Module == "sys:subprogram")
        {
            var controls = ParameterPanel.Children.OfType<DockPanel>().SelectMany(panel => panel.Children.OfType<Control>());
            var repair = controls.FirstOrDefault(c => Equals(c.Tag, "replace:" + error.Field))
                ?? controls.FirstOrDefault(c => Equals(c.Tag, "remove:" + error.Field));
            if (repair != null) { repair.BringIntoView(); repair.Focus(); return; }
        }
        if (error.IsOutput && Selected?.Step is { } failing) _expandedOutputs.Add(failing.Id);
        AdvancedParameters = true;
        if (error.IsOutput)
        {
            if (error.Field != null && _outputTargets.TryGetValue(error.Field, out var output))
            {
                output.BringIntoView();
                output.Focus();
            }
            return;
        }
        var field = ParameterPanel.Children.OfType<TextBox>().FirstOrDefault(t => Equals(t.Tag, error.Field));
        if (field == null) return;
        if (!field.IsEnabled)
        {
            ParameterPanel.Children.Cast<UIElement>().TakeWhile(child => !ReferenceEquals(child, field))
                .OfType<ComboBox>().LastOrDefault(c => c.IsEnabled && Equals(c.Tag, error.Field))?.Focus();
            return;
        }
        field.Focus();
        // Generated formulas need whole-binding selection because their spans belong to the generated text.
        if (field.Text != error.Expression) field.SelectAll();
        else field.Select(Math.Min(error.Offset, field.Text.Length), Math.Min(error.Length, Math.Max(0, field.Text.Length - error.Offset)));
    }

    private async void RunProgram(object sender, RoutedEventArgs e)
    {
        if (_debugRunning || _isSubprogram || (_trialRunner == null && _traceRunner == null)) return;
        if (!VariablesGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !VariablesGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        ActionLibraryDocument preview;
        try { preview = PrepareDraft(preview: true); }
        catch (Exception ex) { ReportDesignerError(ex); return; }
        await _trial.RunAsync(preview.Resolve(_actionId!), preview, _trialRunner, _traceRunner);
    }

    private void ShowProgramTrace(object sender, RoutedEventArgs e) => _trial.ShowReport();
}
