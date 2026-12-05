using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Clockwork.Views;

public partial class ActionProgramWindow
{
    private ActionBreakpointSet _breakpoints = new();
    private Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? _debugRunner;
    private ActionDebugSession? _debugSession;
    private ActionTraceSession? _debugTrace;
    private DispatcherTimer? _debugTimer;
    private bool _debugRunning, _debugResuming, _debugClosing;
    private Guid? _shownPause;
    private string? _debugOutcome;
    private WindowState _debugOriginalState;
    private WindowState? _debugOwnerState;
    private static readonly RoutedCommand DebugOverCommand = new(nameof(DebugOverCommand), typeof(ActionProgramWindow));
    private static readonly RoutedCommand DebugIntoCommand = new(nameof(DebugIntoCommand), typeof(ActionProgramWindow));
    private static readonly RoutedCommand DebugOutCommand = new(nameof(DebugOutCommand), typeof(ActionProgramWindow));
    private sealed record DebugVariableRow(string Name, string Type, string Preview);

    private void InitializeDebug(ActionProgramEditorContext? context)
    {
        _breakpoints = context?.Breakpoints ?? new(); _debugRunner = context?.DebugRunner;
        _debugTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _debugTimer.Tick += (_, _) => RefreshDebug();
        Loaded += (_, _) => _debugTimer.Start();
        Closed += (_, _) => { _debugClosing = true; _debugTimer.Stop(); _debugSession?.Stop(); RestoreDebugWindows(); };
        void Bind(RoutedCommand command, Key key, ModifierKeys modifiers, ActionDebugCommand mode)
        {
            CommandBindings.Add(new CommandBinding(command, (_, _) => ResumeDebug(mode), (_, e) => e.CanExecute = _debugRunning && !_debugResuming && _debugSession?.State.Status == ActionDebugStatus.Paused));
            InputBindings.Add(new KeyBinding(command, key, modifiers));
        }
        Bind(DebugOverCommand, Key.F10, ModifierKeys.None, ActionDebugCommand.Over);
        Bind(DebugIntoCommand, Key.F11, ModifierKeys.None, ActionDebugCommand.Into);
        Bind(DebugOutCommand, Key.F11, ModifierKeys.Shift, ActionDebugCommand.Out);
        RefreshDebug();
    }
    private ActionBreakpoint Breakpoint(ActionProgramStep step) => new(_editingScope == ActionSubprogramScope.Public ? null : _actionId, step.Id, _subprogramId, _editingScope);
    private FrameworkElement DebugHeader(ActionProgramStep step, TextBlock label)
    {
        var point = Breakpoint(step);
        var toggle = new CheckBox { IsChecked = _breakpoints.Contains(point), Margin = new Thickness(0,0,6,0), VerticalAlignment = VerticalAlignment.Center,
            Style = (Style)FindResource("BreakpointToggle"),
            ToolTip = Strings.Get("Debug_Breakpoint"), Tag = point };
        toggle.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(AdvancedToolsToggle.IsChecked))
        {
            Source = AdvancedToolsToggle, Converter = (System.Windows.Data.IValueConverter)FindResource("ShowTool"),
        });
        System.Windows.Automation.AutomationProperties.SetName(toggle, Strings.Get("Debug_Breakpoint"));
        // Breakpoints are debugging controls, not the enabled state of a step.
        toggle.Click += (_, e) => { _breakpoints.Set(point, toggle.IsChecked == true); e.Handled = true; };
        var grip = new System.Windows.Shapes.Path { Width = 8, Height = 12, Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.SizeAll,
            Data = Geometry.Parse("M 1,1 L 1,11 M 6,1 L 6,11"), StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 1, 1.5 }, ToolTip = Strings.Get("Builder_DragStepHint") };
        grip.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "BrushMuted");
        var iconHost = new Border
        {
            Child = MakeModuleIcon(step.Module),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var panel = new StackPanel { Orientation = System.Windows.Controls.Orientation.Horizontal };
        panel.Children.Add(toggle); panel.Children.Add(grip); panel.Children.Add(iconHost); panel.Children.Add(label); return panel;
    }
    private async void StartDebug(object sender, RoutedEventArgs e)
    {
        if (_debugRunning || _isSubprogram || _debugRunner == null) return;
        if (!VariablesGrid.CommitEdit(DataGridEditingUnit.Cell, true) || !VariablesGrid.CommitEdit(DataGridEditingUnit.Row, true)) return;
        ActionLibraryDocument preview;
        try { preview = PrepareDraft(preview: true); }
        catch (Exception ex) { ReportDesignerError(ex); return; }
        _debugSession = new(_breakpoints); _debugTrace = new(true); _debugOutcome = null; _shownPause = null;
        _debugOriginalState = WindowState; _debugOwnerState = Owner?.WindowState; _debugRunning = true; SetDebugEditing(false); RefreshDebug();
        try
        {
            MinimizeDebugWindows();
            var result = await _debugRunner(preview.Resolve(_actionId!), preview, _debugSession, _debugTrace);
            if (result.BackgroundCompletion is { } pending) result = await pending;
            _debugOutcome = result.Cancelled ? Strings.Get("Trace_Cancelled") : result.ShouldReportFailure
                ? result.Failure?.Error ?? Strings.Get("Trace_Failed") : Strings.Get("Trace_Completed");
            if (!string.IsNullOrEmpty(result.Message)) _debugOutcome += " · " + result.Message;
        }
        catch (Exception ex) { _debugOutcome = ex.Message; }
        finally
        {
            _debugSession.Complete(); _debugRunning = false;
            if (!_debugClosing) { RestoreDebugWindows(); SetDebugEditing(true); RefreshDebug(); }
        }
    }
    private void SetDebugEditing(bool enabled)
    {
        ModulePalette.IsEnabled = StepToolbar.IsEnabled = ParameterPanel.IsEnabled = SaveProgramButton.IsEnabled = enabled;
        RunProgramButton.IsEnabled = ProgramTraceButton.IsEnabled = enabled;
        ActionSettingsEditor.IsEnabled = enabled;
        AdvancedToolsToggle.IsEnabled = enabled;
        VariablesGrid.IsReadOnly = !enabled; VariablesGrid.IsEnabled = enabled;
        TableSettingsButton.IsEnabled = enabled && VariablesGrid.SelectedItem is ActionVariable { Type: ActionValueType.Table };
        CSharpTypeButton.IsEnabled = enabled && VariablesGrid.SelectedItem is ActionVariable { Type: ActionValueType.Specified or ActionValueType.Any };
        SubprogramsTab.IsEnabled = PublicSubprogramsTab.IsEnabled = enabled;
        UpdateStepCommands();
        RefreshSidebarVariableCommands();
    }
    private void MinimizeDebugWindows()
    { if (Owner?.IsLoaded == true) Owner.WindowState = WindowState.Minimized; WindowState = WindowState.Minimized; }
    private void RestoreDebugWindows()
    {
        if (_debugOwnerState is { } state && Owner?.IsLoaded == true) Owner.WindowState = state;
        if (!_debugClosing && IsLoaded && WindowState == WindowState.Minimized) WindowState = _debugOriginalState;
    }
    private async void ResumeDebug(ActionDebugCommand command)
    {
        var session = _debugSession;
        if (_debugResuming || session?.State.Status != ActionDebugStatus.Paused) return;
        _debugResuming = true; RefreshDebug();
        try
        {
            MinimizeDebugWindows();
            await Task.Delay(200);
            if (!_debugClosing) session.Resume(command);
        }
        finally { _debugResuming = false; if (!_debugClosing) RefreshDebug(); }
    }
    private void ContinueDebug(object sender, RoutedEventArgs e) => ResumeDebug(ActionDebugCommand.Continue);
    private void OverDebug(object sender, RoutedEventArgs e) => ResumeDebug(ActionDebugCommand.Over);
    private void IntoDebug(object sender, RoutedEventArgs e) => ResumeDebug(ActionDebugCommand.Into);
    private void OutDebug(object sender, RoutedEventArgs e) => ResumeDebug(ActionDebugCommand.Out);
    private void PauseDebug(object sender, RoutedEventArgs e) => _debugSession?.Pause();
    private void StopDebug(object sender, RoutedEventArgs e) { _debugSession?.Stop(); RefreshDebug(); }
    private void DebugReport(object sender, RoutedEventArgs e)
    { if (_debugTrace != null) new ActionTraceWindow(Title, _debugTrace) { Owner = this }.ShowDialog(); }
    internal void RefreshDebug()
    {
        if (DebugStartButton == null) return;
        var state = _debugSession?.State;
        bool paused = state?.Status == ActionDebugStatus.Paused;
        DebugStartButton.IsEnabled = !_debugRunning && !_isSubprogram && _debugRunner != null;
        DebugContinueButton.IsEnabled = DebugOverButton.IsEnabled = DebugIntoButton.IsEnabled = DebugOutButton.IsEnabled = paused && !_debugResuming;
        DebugPauseButton.IsEnabled = _debugRunning && state?.Status == ActionDebugStatus.Running;
        DebugStopButton.IsEnabled = _debugRunning && state?.Status != ActionDebugStatus.Stopping;
        DebugReportButton.IsEnabled = _debugTrace != null;
        DebugDegraded.Visibility = state?.HasExcludedRegions == true ? Visibility.Visible : Visibility.Collapsed;
        DebugStatus.Text = _debugOutcome ?? Strings.Get(state?.Status switch {
            ActionDebugStatus.Paused => "Debug_Paused", ActionDebugStatus.Stopping => "Debug_Stopping",
            ActionDebugStatus.Running => "Trace_Running", ActionDebugStatus.Completed => "Trace_Completed", _ => "Debug_Ready",
        });
        if (state?.Pause is not { } pause) { DebugVariables.ItemsSource = null; _shownPause = null; return; }
        var actionName = LibraryDraft.Actions.FirstOrDefault(a => a.Id == pause.ActionId)?.Name ?? pause.ActionId;
        DebugStatus.Text += " · " + actionName + " · " + Strings.Get(ActionModules.Get(pause.Context.Module).Label) + " · " + pause.Context.StepId;
        if (_shownPause == pause.FrameId || _debugResuming) return;
        _shownPause = pause.FrameId; RestoreDebugWindows();
        if (pause.ActionId == _actionId && pause.Context.SubprogramId == null)
        {
            void Mark(ItemsControl parent)
            {
                foreach (TreeViewItem item in parent.Items)
                { if ((item.Tag as Node)?.Step?.Id == pause.Context.StepId) item.IsSelected = true; Mark(item); }
            }
            Mark(StepTree);
        }
        DebugVariables.ItemsSource = pause.Variables.Select(v => new DebugVariableRow(v.Name, Strings.Get(v.Value.Type switch {
            ActionValueType.Text => "Flow_Text", ActionValueType.Boolean => "Flow_Boolean", ActionValueType.Number => "Flow_Number",
            ActionValueType.Integer => "Flow_Integer", ActionValueType.DateTime => "Flow_DateTime", ActionValueType.List => "Flow_List",
            ActionValueType.Dictionary => "Flow_Dictionary", ActionValueType.Image => "Flow_Image", ActionValueType.Table => "Flow_Table",
            ActionValueType.Specified => "Flow_SpecifiedType", _ => "Flow_Any",
        }), v.Value.Preview ?? (v.Value.IsNull ? "null" : v.Value.Count?.ToString(CultureInfo.CurrentCulture) ?? ""))).ToArray();
    }
}
