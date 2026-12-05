using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

public partial class ActionProgramWindow
{
    private ActionStepParametersWindow? _stepDialog;
    private Window ParameterOwner => _stepDialog ?? (Window)this;

    private void EditSelectedStep(object sender, RoutedEventArgs e)
    {
        if (_debugRunning || Selected?.Step == null || _stepDialog != null) return;
        CreateStepParameterEditor().ShowDialog();
    }
    private void ReportDesignerError(Exception error)
    {
        BrandDialog.Warn(this, Title, error.Message);
        if (ActionProgramValidator.Diagnostic(error) is not { } expression) return;
        SelectDiagnostic(expression);
        if (expression.VariableName != null || !_isSubprogram && expression.SubprogramId != null
            || Selected?.Step is not { } step || step.Id != expression.StepId || _stepDialog != null) return;
        if (InspectorColumn.ActualWidth >= 80) return;
        var dialog = CreateStepParameterEditor();
        dialog.Loaded += (_, _) => SelectDiagnostic(expression);
        dialog.ShowDialog();
    }
    private void StepKeys(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (Keyboard.Modifiers == ModifierKeys.None && e.Key is Key.Enter or Key.F2 && Selected?.Step != null && !_debugRunning)
        { e.Handled = true; EditSelectedStep(sender, e); }
    }
    private void EditStepByDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != System.Windows.Input.MouseButton.Left) return;
        var source = e.OriginalSource as DependencyObject;
        while (source != null && source is not TreeViewItem)
        {
            if (source is ToggleButton || source is System.Windows.Controls.Button) return;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }
        if (source is not TreeViewItem { Tag: Node { Step: not null } } item) return;
        item.IsSelected = true; e.Handled = true;
        EditSelectedStep(sender, e);
    }

    internal ActionStepParametersWindow CreateStepParameterEditor()
    {
        if (_debugRunning || Selected?.Step is not { } step || _stepDialog != null)
            throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
        var before = ConfigStore.DeepClone(step);
        var existingVariables = _variables.ToHashSet();
        bool wasEdited = _editedControls.Contains(step);
        InlineParameterHost.Content = null;
        var dialog = new ActionStepParametersWindow(ParameterContent, this)
        {
            Title = Strings.Get(ActionModules.Get(step.Module).Label) + " · " + Strings.Get("Builder_Parameters"),
            FlowDirection = FlowDirection,
        };
        if (IsLoaded) dialog.Owner = this;
        _stepDialog = dialog;
        dialog.Loaded += (_, _) =>
        {
            if (dialog.ShowActivated)
                ParameterPanel.Children.OfType<System.Windows.Controls.TextBox>()
                    .FirstOrDefault(field => field.IsEnabled && field.IsVisible)?.Focus();
        };
        dialog.Closed += (_, _) =>
        {
            dialog.ReleaseBody(); InlineParameterHost.Content = ParameterContent; _stepDialog = null;
            if (dialog.DialogResult != true)
            {
                step.Enabled = before.Enabled; step.Inputs = before.Inputs; step.Outputs = before.Outputs;
                step.SubprogramId = before.SubprogramId; step.SubprogramScope = before.SubprogramScope; step.Timing = before.Timing;
                // A receiver created from the output picker belongs to this step edit until accepted.
                foreach (var receiver in _variables.Where(v => !existingVariables.Contains(v)).ToArray()) _variables.Remove(receiver);
                if (!wasEdited) _editedControls.Remove(step);
            }
            if (_hostClosing) return;
            RefreshTree(step);
            if (IsLoaded && IsVisible && PresentationSource.FromVisual(this) is { IsDisposed: false })
                InlineParameterHost.UpdateLayout();
        };
        return dialog;
    }

    private bool _hostClosing;

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (PresentationSource.FromVisual(this) is System.Windows.Interop.HwndSource source)
            source.AddHook(TrackDestroyHook);
    }

    private IntPtr TrackDestroyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0002) // WM_DESTROY: block layout re-entry while owned dialogs tear down.
            _hostClosing = true;
        return IntPtr.Zero;
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel) _hostClosing = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _hostClosing = true;
        base.OnClosed(e);
    }

    private ActionDefinition? DesignerAction => _isSubprogram ? null : LibraryDraft.Actions.FirstOrDefault(a => a.Id == _actionId);
    private void LoadDesignerActionSettings()
    {
        if (DesignerAction is not { } action)
        {
            ActionSettingsTab.Visibility = Visibility.Collapsed;
            ActionSettingsEditor.Visibility = Visibility.Collapsed;
            return;
        }
        ActionSettingsTab.Visibility = Visibility.Visible;
        ActionSettingsEditor.Visibility = Visibility.Visible;
        ActionNameBox.Text = action.Name; ActionDescriptionBox.Text = action.Description; ActionIconBox.Text = action.Icon;
        ActionSingleInstanceBox.IsChecked = action.RunOptions.SingleInstance;
        ActionIgnoreStopBox.IsChecked = action.RunOptions.IgnoreGlobalStop; ActionMenuBox.Text = action.MenuDefinition;
        RefreshDesignerActionIcon();
    }
    private void RefreshDesignerActionIcon()
    {
        if (ActionIconPreviewBtn == null) return;
        var brush = (TryFindResource("BrushPaper") as System.Windows.Media.Brush) ?? System.Windows.Media.Brushes.Gray;
        var spec = string.IsNullOrWhiteSpace(ActionIconBox.Text)
            ? PanelIcon.Resolve(null, "composite")
            : PanelIcon.Resolve(ActionIconBox.Text.Trim(), "composite");
        ActionIconPreviewBtn.Content = IconVisual.Make(spec, 22, brush);
    }
    private void ActionIconBox_TextChanged(object sender, TextChangedEventArgs e) => RefreshDesignerActionIcon();
    private void CaptureDesignerActionSettings()
    {
        if (DesignerAction is not { } action) return;
        action.Name = ActionNameBox.Text.Trim(); action.Description = ActionDescriptionBox.Text; action.Icon = ActionIconBox.Text.Trim();
        action.RunOptions.SingleInstance = ActionSingleInstanceBox.IsChecked == true;
        action.RunOptions.IgnoreGlobalStop = ActionIgnoreStopBox.IsChecked == true; action.MenuDefinition = ActionMenuBox.Text;
        ActionDefinitions.ValidateMetadata(action);
    }
    public void CopyActionSettingsTo(ActionDefinition target)
    {
        if (DesignerAction is not { } action) return;
        target.Name = action.Name; target.Description = action.Description; target.Icon = action.Icon;
        target.RunOptions = ConfigStore.DeepClone(action.RunOptions); target.MenuDefinition = action.MenuDefinition;
    }
    private void PickDesignerActionIcon(object sender, RoutedEventArgs e)
    { if (IconPickerWindow.Pick(this, ActionIconBox.Text) is { } icon) ActionIconBox.Text = icon; }
}
