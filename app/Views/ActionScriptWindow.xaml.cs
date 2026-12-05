using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionScriptWindow : Window
{
    public const string InitialSource = "string Main(string quicker_in_param = \"\")\n{\n    return quicker_in_param;\n}";
    private readonly ActionScriptRunner _runner;
    private readonly ActionLibraryDocument _document;
    private readonly string _initialName, _initialSource, _initialTimeout, _initialDescription;
    private readonly bool _initialSingleInstance, _initialIgnoreGlobalStop;
    private bool _running, _closed, _accepted, _discard, _closeRequested;
    private volatile bool _stop;
    private ActionFlowResult? _last;
    private sealed record EntryChoice(string? Method, string Label)
    {
        public override string ToString() => Label;
    }
    public ActionDefinition Definition { get; private set; }
    public Task? RunningTask { get; private set; }
    private static readonly RoutedCommand RunCommand = new(nameof(RunCommand), typeof(ActionScriptWindow));
    private static readonly RoutedCommand SaveCommand = new(nameof(SaveCommand), typeof(ActionScriptWindow));

    public ActionScriptWindow(ActionDefinition action, ActionLibraryDocument document, ActionScriptRunner? runner = null, IActionScriptDebugDesktop? debugDesktop = null)
    {
        InitializeComponent(); DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true, initialSizeOnly: true);
        Definition = ConfigStore.DeepClone(action); _document = ConfigStore.DeepClone(document);
        var script = (ScriptOperation)Definition.Content;
        NameBox.Text = action.Name; SourceBox.Text = script.Source; TimeoutBox.Text = script.TimeoutSeconds.ToString(CultureInfo.InvariantCulture);
        DescriptionBox.Text = action.Description; SingleInstanceBox.IsChecked = action.RunOptions.SingleInstance;
        IgnoreGlobalStopBox.IsChecked = action.RunOptions.IgnoreGlobalStop;
        _initialDescription = DescriptionBox.Text; _initialSingleInstance = SingleInstanceBox.IsChecked == true; _initialIgnoreGlobalStop = IgnoreGlobalStopBox.IsChecked == true;
        _initialName = NameBox.Text; _initialSource = SourceBox.Text; _initialTimeout = TimeoutBox.Text;
        EntryPicker.ItemsSource = new[] { new EntryChoice(null, "Main") }; EntryPicker.SelectedIndex = 0;
        try { RefreshEntries(); } catch (ActionScriptException) { /* Unfinished drafts remain editable. */ }
        _runner = runner ?? ((definition, draft, options) => new ActionRuntime().RunAsync(definition, new() {
            OpenUrl = _ => throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")),
            Invocation = new(ActionEntrySource.Preview, definition.Id), IsCancelled = options.IsCancelled,
            PromptScriptParameters = options.PromptParameters, ScriptLog = options.Log, PreviewScriptMenuMethod = options.EntryMethod, ScriptDebug = options.Debug, BeforeScriptForeground = options.BeforeForeground,
            ReadScriptParameters = (request, cancelled) => Dispatcher.Invoke(() => ActionScriptParametersWindow.Prompt(request, cancelled, this)),
        }, draft));
        CommandBindings.Add(new CommandBinding(RunCommand, (_, _) => RunOrContinue(), (_, e) => e.CanExecute = CanRunOrContinue && ClosePrompt.Visibility != Visibility.Visible));
        CommandBindings.Add(new CommandBinding(SaveCommand, SaveSource, (_, e) => e.CanExecute = !_running));
        InputBindings.Add(new KeyBinding(RunCommand, Key.F5, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(SaveCommand, Key.S, ModifierKeys.Control));
        InitializeFolding(); InitializeSearch(); InitializeAssistance(); InitializeDebugging(debugDesktop);
        Closing += OnClosing; Closed += (_, _) => { _closed = true; _stop = true; DisposeDebugging(); };
    }

    private ActionDefinition Capture()
    {
        if (string.IsNullOrWhiteSpace(NameBox.Text) || !int.TryParse(TimeoutBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int timeout))
            throw new InvalidOperationException(Strings.Get("Input_Invalid"));
        var value = ConfigStore.DeepClone(Definition); value.Name = NameBox.Text.Trim();
        value.Description = DescriptionBox.Text; value.RunOptions.SingleInstance = SingleInstanceBox.IsChecked == true;
        value.RunOptions.IgnoreGlobalStop = IgnoreGlobalStopBox.IsChecked == true;
        value.Content = new ScriptOperation { Source = SourceBox.Text, TimeoutSeconds = timeout };
        ActionLibraryDocument.ValidateContent(value.Content); return value;
    }
    private void ShowError(Exception error)
    {
        StatusText.Text = error is ActionScriptException script ? Strings.Lf("Script_Error", script.Line, script.Column, script.Code, script.Message) : error.Message;
        if (error is ActionScriptException diagnostic) SelectDiagnostic(diagnostic);
    }
    private void SelectDiagnostic(ActionScriptException error)
    {
        Tabs.SelectedIndex = 0;
        int line = 0, start = 0;
        while (line < error.Line - 1 && SourceBox.Text.IndexOf('\n', start) is var next && next >= 0) { start = next + 1; line++; }
        int offset = Math.Clamp(start + Math.Max(0, error.Column - 1), 0, SourceBox.Text.Length);
        RevealSource(offset, offset < SourceBox.Text.Length ? 1 : 0);
        SourceBox.ScrollToLine(Math.Min(line + 1, SourceBox.Document.LineCount)); SourceBox.Focus();
    }
    private void CheckSource(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        try
        {
            var value = Capture(); var parameters = ActionScriptCompiler.Analyze(((ScriptOperation)value.Content).Source); RefreshEntries();
            StatusText.Text = parameters.Any(p => p.Name != ActionModules.InputParameterName) && parameters.All(p => p.HasDefault && !p.Ask)
                ? Strings.Get("Script_DefaultHint") : Strings.Get("Script_Checked");
        }
        catch (Exception error) { ShowError(error); }
    }
    private void RefreshEntries()
    {
        string? selected = (EntryPicker.SelectedItem as EntryChoice)?.Method;
        var entries = new[] { new EntryChoice(null, "Main") }.Concat(ActionScriptCompiler.AnalyzeMenus(SourceBox.Text).Select(menu => new EntryChoice(menu.Method, menu.Title + " — " + menu.Method))).ToArray();
        EntryPicker.ItemsSource = entries; EntryPicker.SelectedItem = entries.FirstOrDefault(entry => entry.Method == selected) ?? entries[0];
    }
    private void OpenEntries(object? sender, EventArgs e)
    {
        if (_running) return;
        try { RefreshEntries(); } catch (Exception error) { EntryPicker.IsDropDownOpen = false; ShowError(error); }
    }
    private void RunSource(object sender, RoutedEventArgs e) => RunOrContinue();
    private void StartRun(bool debug = false) { if (!_running) RunningTask = Execute(debug || BreakpointLines.Count > 0); }
    private async Task Execute(bool debug = false)
    {
        ActionDefinition value;
        try { value = Capture(); } catch (Exception error) { ShowError(error); return; }
        string? entryMethod = (EntryPicker.SelectedItem as EntryChoice)?.Method;
        _running = true; _stop = false; SetEditing(false); LogList.Items.Clear(); ResultBox.Clear(); StatusText.Text = Strings.Get("Script_Running");
        try
        {
            if (debug) await BeginSourceDebug(value);
            var result = await _runner(value, _document, new(() => _stop, entryMethod == null && PromptBox.IsChecked == true, entry => Dispatcher.BeginInvoke(() => {
                if (!_closed) LogList.Items.Add(entry.Level + ": " + entry.Message);
            }), entryMethod, _sourceDebug, _foregroundGate is { } gate ? gate.BeforeInput : null));
            if (result.BackgroundCompletion is { } pending) result = await pending;
            if (_closed) return;
            _last = result; TraceButton.IsEnabled = result.Trace != null;
            LogList.Items.Clear(); foreach (var entry in result.ScriptLogs) LogList.Items.Add(entry.Level + ": " + entry.Message);
            if (result.Completed)
            {
                ResultBox.Text = (entryMethod != null || ActionScriptCompiler.Get(((ScriptOperation)value.Content).Source).ReturnsVoid) && !result.ForceStopped ? Strings.Get("Script_NoReturn")
                    : result.ReturnValue == null ? "null" : ActionScriptInputs.Format(result.ReturnValue);
                StatusText.Text = Strings.Get("Trace_Completed"); Tabs.SelectedIndex = 1;
            }
            else if (result.Cancelled) StatusText.Text = Strings.Get("Trace_Cancelled");
            else if (result.Failure?.ScriptError is { } diagnostic) ShowError(diagnostic);
            else StatusText.Text = result.Failure?.Error ?? Strings.Get("Input_Invalid");
        }
        catch (Exception error) { if (!_closed) ShowError(error); }
        finally
        {
            _running = false;
            try { FinishSourceDebug(); } catch (Exception error) { if (!_closed) ShowError(error); }
            if (!_closed) { SetEditing(true); if (_closeRequested) Close(); }
        }
    }
    private void SetEditing(bool enabled)
    {
        SourceBox.IsReadOnly = NameBox.IsReadOnly = TimeoutBox.IsReadOnly = DescriptionBox.IsReadOnly = !enabled;
        SingleInstanceBox.IsEnabled = IgnoreGlobalStopBox.IsEnabled = EntryPicker.IsEnabled = enabled;
        CheckButton.IsEnabled = RunButton.IsEnabled = SaveButton.IsEnabled = PromptBox.IsEnabled = enabled;
        TraceButton.IsEnabled = enabled && _last?.Trace != null;
        StopButton.IsEnabled = !enabled;
        UpdateSearchStatus();
        CompleteButton.IsEnabled = enabled; CloseAssistance(); UpdateDebugControls();
    }
    private void StopSource(object sender, RoutedEventArgs e) { StopDebugging(); StatusText.Text = Strings.Get("Debug_Stopping"); }
    private void ShowTrace(object sender, RoutedEventArgs e) { if (_last?.Trace != null) new ActionTraceWindow(Definition.Name, _last.Trace) { Owner = this }.ShowDialog(); }
    private void SaveSource(object sender, RoutedEventArgs e)
    {
        if (_running) return;
        try { Definition = Capture(); _accepted = true; DialogResult = true; }
        catch (Exception error) { ShowError(error); }
    }
    private bool Dirty => NameBox.Text != _initialName || SourceBox.Text != _initialSource || TimeoutBox.Text != _initialTimeout
        || DescriptionBox.Text != _initialDescription || (SingleInstanceBox.IsChecked == true) != _initialSingleInstance
        || (IgnoreGlobalStopBox.IsChecked == true) != _initialIgnoreGlobalStop;
    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_accepted || _discard) return;
        if (_running) { StopDebugging(); _closeRequested = true; StatusText.Text = Strings.Get("Debug_Stopping"); e.Cancel = true; return; }
        if (!Dirty) return;
        e.Cancel = true; ClosePrompt.Visibility = Visibility.Visible; Commands.Visibility = Visibility.Collapsed;
    }
    private void CloseSource(object sender, RoutedEventArgs e) => Close();
    private void DiscardSource(object sender, RoutedEventArgs e) { _discard = true; Close(); }
    private void CancelClose(object sender, RoutedEventArgs e) { _closeRequested = false; ClosePrompt.Visibility = Visibility.Collapsed; Commands.Visibility = Visibility.Visible; }
}
