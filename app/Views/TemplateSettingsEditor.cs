using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Views;

public sealed class TemplateSettingsEditor : StackPanel
{
    private readonly TextBlock _title = new() { TextWrapping = TextWrapping.Wrap };
    private readonly WorkflowSettingsEditor _variables = new();
    private readonly BasicOperationEditor _window = new();
    internal System.Windows.Controls.Button SettingsButton { get; } = new();
    private Action? _settingsCommand;
    private ActionTemplateCall? _call;
    private ActionDefinition? _source;
    private ActionContent? _edited;

    public TemplateSettingsEditor()
    {
        _title.SetResourceReference(StyleProperty, "SettingsSectionHeader");
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.Margin = new Thickness(0, 0, 12, 0);
        var header = new WrapPanel { Margin = new Thickness(0, 6, 0, 2) };
        header.Children.Add(_title);
        header.Children.Add(SettingsButton);
        Children.Add(header);
        Children.Add(_variables);
        Children.Add(_window);
        SettingsButton.Click += (_, _) => _settingsCommand?.Invoke();
        // A draft field can be edited before the owner captures the call.
        void EnableReset(object sender, RoutedEventArgs e)
        {
            if (_call is not null and not BuiltinActionCall) SettingsButton.IsEnabled = true;
        }
        AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent, new TextChangedEventHandler(EnableReset));
        AddHandler(System.Windows.Controls.Primitives.Selector.SelectionChangedEvent, new SelectionChangedEventHandler(EnableReset));
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.CheckedEvent, new RoutedEventHandler(EnableReset));
        AddHandler(System.Windows.Controls.Primitives.ToggleButton.UncheckedEvent, new RoutedEventHandler(EnableReset));
        Visibility = Visibility.Collapsed;
    }

    internal void Show(ActionContent? content, ActionLibraryDocument document, Func<ActionDefinition>? seed = null,
        Action<ActionTemplateCall>? bind = null, Action<ActionTemplateOverride>? persist = null,
        Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? traceRunner = null)
    {
        _call = content as ActionTemplateCall;
        _settingsCommand = null;
        SettingsButton.ToolTip = null;
        SettingsButton.Visibility = Visibility.Collapsed;
        Visibility = _call == null ? Visibility.Collapsed : Visibility.Visible;
        if (_call == null) return;
        _source = _call.Source(document);
        _edited = _call.Apply(_source);
        _title.Text = Strings.Get(_call is BuiltinActionCall ? "Builtin_Title" : "TplMgr_Title") + " · " + _source.Name;
        _variables.ShowSettings(_edited as ActionProgram, _source.BuiltinKey);
        _window.SetOperation(_edited as WindowOperation);
        if (_call is BuiltinActionCall)
        {
            if (seed != null && bind != null)
                _settingsCommand = () => SavePreset(document, seed, bind, persist, traceRunner);
            SettingsButton.Content = Strings.Get("Tpl_SaveAs");
        }
        else if (_variables.Children.Count > 0 || _edited is WindowOperation)
        {
            var reference = _call;
            SettingsButton.Content = Strings.Get("Tpl_UseDefaults");
            _settingsCommand = () =>
            {
                reference.Parameters.Clear();
                reference.WindowSettings = null;
                Show(reference, document);
                RevealSettings(focusFirst: true);
            };
        }
        SettingsButton.IsEnabled = _call is BuiltinActionCall || _call.Parameters.Count > 0 || _call.WindowSettings?.Count > 0;
        SettingsButton.Visibility = _settingsCommand == null ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void OfferParameterReset(IReadOnlyList<string> keys, ActionLibraryDocument document)
    {
        if (_call is not { } reference || reference is BuiltinActionCall || !keys.Any(reference.Parameters.ContainsKey)) return;
        SettingsButton.Content = Strings.Get("Ref_ResetParameters");
        SettingsButton.ToolTip = string.Join(", ", keys);
        _settingsCommand = () =>
        {
            Capture();
            foreach (var key in keys) reference.Parameters.Remove(key);
            Show(reference, document);
            RevealSettings(focusFirst: true);
        };
        SettingsButton.BringIntoView();
    }

    private void SavePreset(ActionLibraryDocument document, Func<ActionDefinition> seed,
        Action<ActionTemplateCall> bind, Action<ActionTemplateOverride>? persist,
        Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? traceRunner)
    {
        var owner = Window.GetWindow(this);
        try
        {
            Capture();
            if (EditPreset(owner, document, seed(), traceRunner) is not { } preset) return;
            persist?.Invoke(preset);
            document.Templates.Add(preset);
            var reference = new ActionTemplateCall { Key = preset.Key };
            bind(reference);
            Show(reference, document);
        }
        catch (Exception error) { BrandDialog.Warn(owner, Strings.Get("Tpl_SaveAs"), error.Message); }
    }

    internal static ActionTemplateOverride? EditPreset(Window owner, ActionLibraryDocument document, ActionDefinition seed,
        Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? traceRunner = null)
    {
        if (traceRunner == null && System.Windows.Application.Current is App app) traceRunner = app.RunLibraryWithTrace;
        var editor = new ActionTemplateEditorWindow(ActionTemplates.PresetSeed(seed), document, traceRunner: traceRunner) { Owner = owner, ShowActivated = owner.ShowActivated, Title = Strings.Get("Tpl_SaveAs") };
        return editor.ShowDialog() == true ? new() { Key = "custom." + Guid.NewGuid().ToString("N"), Definition = editor.Definition } : null;
    }

    internal void RevealSettings(bool focusFirst = false)
    {
        UpdateLayout();
        if (focusFirst)
        {
            var fields = _variables.IsVisible ? _variables.Children : _window.Children;
            var first = fields.OfType<System.Windows.Controls.Control>().FirstOrDefault(field => field.IsVisible && field.Focusable && field.IsEnabled);
            if (first != null)
            {
                first.Focus();
                first.BringIntoView();
                return;
            }
        }
        BringIntoView();
    }

    internal void Capture()
    {
        if (_call == null) return;
        _window.Capture();
        _call.Capture(_source!, _edited!);
    }
}
