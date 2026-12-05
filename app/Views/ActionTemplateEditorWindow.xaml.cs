using System.Windows;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

public partial class ActionTemplateEditorWindow : Window
{
    private readonly ActionLibraryDocument _catalog;
    private readonly Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? _debugRunner;
    private readonly Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? _traceRunner;
    private readonly ActionEditorTrial _trial;
    private readonly string _previewId = Guid.NewGuid().ToString();
    public ActionDefinition Definition { get; }
    internal Func<Window, ActionDefinition, bool>? CheckSettings { get; init; }
    public ActionTemplateEditorWindow(ActionDefinition definition, ActionLibraryDocument catalog,
        Func<ActionDefinition, ActionLibraryDocument, ActionDebugSession, ActionTraceSession, Task<ActionFlowResult>>? debugRunner = null,
        Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? traceRunner = null)
    {
        InitializeComponent(); Native.DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this, fitWidth: true);
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); };
        Definition = ConfigStore.DeepClone(definition); _catalog = ConfigStore.DeepClone(catalog);
        _debugRunner = debugRunner;
        _traceRunner = traceRunner;
        _trial = new(this, TrialStatus, TraceLastButton);
        CommandBindings.Add(new System.Windows.Input.CommandBinding(System.Windows.Input.ApplicationCommands.Save,
            (_, _) => SaveTemplate(this, new RoutedEventArgs())));
        InputBindings.Add(new System.Windows.Input.KeyBinding(System.Windows.Input.ApplicationCommands.Save,
            System.Windows.Input.Key.S, System.Windows.Input.ModifierKeys.Control));
        RunButton.Visibility = traceRunner == null ? Visibility.Collapsed : Visibility.Visible;
        NameBox.Text = Definition.Name; IconBox.Text = Definition.Icon;
        DescriptionBox.Text = Definition.Description; SingleInstanceBox.IsChecked = Definition.RunOptions.SingleInstance;
        IgnoreGlobalStopBox.IsChecked = Definition.RunOptions.IgnoreGlobalStop;
        WorkflowSettings.ShowSettings(Definition.Content as ActionProgram);
        BuiltinSettings.Show(Definition.Content, _catalog);
        BasicEditor.SetOperation(Definition.Content as BasicOperation);
        BodyButton.Visibility = Definition.Content is ActionProgram ? Visibility.Visible : Visibility.Collapsed;
    }
    private void PickIcon(object sender, RoutedEventArgs e)
    {
        if (IconPickerWindow.Pick(this, IconBox.Text) is { } icon) IconBox.Text = icon;
    }
    private (ActionLibraryDocument Document, ActionDefinition Action) CreatePreview()
    {
        var document = ConfigStore.DeepClone(_catalog);
        // Template references keep resolving to their shared source while the trial runs independently.
        var action = ActionTemplateCall.ResolvePreset(ConfigStore.DeepClone(Definition), document);
        action.Id = _previewId;
        document.Actions.Add(action);
        return (document, action);
    }
    private async void RunTemplate(object sender, RoutedEventArgs e)
    {
        if (_traceRunner == null) return;
        try
        {
            CaptureMetadata();
            ActionTemplates.ValidateDefinition(Definition, _catalog.PublicSubprograms);
            var (document, action) = CreatePreview();
            await _trial.RunAsync(action, document, null, _traceRunner);
        }
        catch (Exception error) { BrandDialog.Warn(this, Title, error.Message); }
    }
    private void ShowTrace(object sender, RoutedEventArgs e) => _trial.ShowReport();

    private void EditBody(object sender, RoutedEventArgs e)
    {
        CaptureMetadata();
        var (document, trial) = CreatePreview();
        var editor = new ActionProgramWindow((ActionProgram)trial.Content,
            new(document, trial.Id, CanEditPublicSubprograms: false, DebugRunner: _debugRunner, TraceRunner: _traceRunner)) { Owner = this, ShowActivated = ShowActivated };
        if (editor.ShowDialog() == true)
        {
            WorkflowSettings.ShowSettings(editor.Program);
            Definition.Content = editor.Program; editor.CopyActionSettingsTo(Definition);
            NameBox.Text = Definition.Name; DescriptionBox.Text = Definition.Description; IconBox.Text = Definition.Icon;
            SingleInstanceBox.IsChecked = Definition.RunOptions.SingleInstance;
            IgnoreGlobalStopBox.IsChecked = Definition.RunOptions.IgnoreGlobalStop;
        }
    }
    private void CaptureMetadata()
    {
        Definition.Name = NameBox.Text.Trim(); Definition.Icon = IconBox.Text.Trim();
        Definition.Description = DescriptionBox.Text; Definition.RunOptions.SingleInstance = SingleInstanceBox.IsChecked == true;
        Definition.RunOptions.IgnoreGlobalStop = IgnoreGlobalStopBox.IsChecked == true;
        BasicEditor.Capture();
        BuiltinSettings.Capture();
    }
    private void SaveTemplate(object sender, RoutedEventArgs e)
    {
        CaptureMetadata();
        try
        {
            ActionTemplates.ValidateDefinition(Definition, _catalog.PublicSubprograms);
            if (CheckSettings?.Invoke(this, Definition) == false) return;
        }
        catch (Exception error)
        {
            BrandDialog.Warn(this, Title, error.Message);
            if (string.IsNullOrWhiteSpace(Definition.Name)) { NameBox.BringIntoView(); NameBox.Focus(); NameBox.SelectAll(); }
            return;
        }
        DialogResult = true;
    }
}
