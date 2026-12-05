using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Clockwork.Core;
using Clockwork.I18n;
using CheckBox = System.Windows.Controls.CheckBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Views;

public partial class ActionProgramWindow
{
    internal static readonly DependencyProperty AdvancedParametersProperty = DependencyProperty.Register(
        nameof(AdvancedParameters), typeof(bool), typeof(ActionProgramWindow), new PropertyMetadata(false, (owner, _) =>
        {
            var editor = (ActionProgramWindow)owner;
            if (editor._variables != null) editor.ShowParameters();
        }));
    public bool AdvancedParameters
    {
        get => (bool)GetValue(AdvancedParametersProperty);
        set => SetValue(AdvancedParametersProperty, value);
    }
    private readonly HashSet<(string StepId, string PortKey)> _expandedPorts = [];
    private readonly HashSet<string> _expandedOutputs = [];
    private bool IsAdvanced => AdvancedParameters;
    private bool IsFieldAdvanced(ActionProgramStep step, string portKey) => IsAdvanced || _expandedPorts.Contains((step.Id, portKey));

    private static bool UsesAdvancedBinding(ActionPort port, ActionParameter binding)
        => port.RequireVariable || !port.LiteralOnly && (binding.Variable.Length > 0
            || binding.Value.StartsWith("$=", StringComparison.Ordinal) || binding.Value.StartsWith("$$", StringComparison.Ordinal));

    private void AddFieldExpandNotice(ActionProgramStep step, ActionPort port)
    {
        ParameterPanel.Children.Add(new TextBlock { Text = Strings.Get("Builder_AdvancedValue"),
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 4, 0, 8) });
        var edit = new System.Windows.Controls.Button { Content = Strings.Get("Builder_BindField"), HorizontalAlignment = System.Windows.HorizontalAlignment.Left };
        edit.Click += (_, _) => { _expandedPorts.Add((step.Id, port.Key)); ShowParameters(); };
        ParameterPanel.Children.Add(edit);
    }

    private ToggleButton CreateBindingToggle(ActionProgramStep step, ActionPort port)
    {
        bool fieldAdvanced = IsFieldAdvanced(step, port.Key);
        var toggle = new ToggleButton
        {
            Content = "{x}",
            Tag = "bind:" + port.Key,
            IsChecked = fieldAdvanced,
            IsEnabled = !IsAdvanced,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 0, 0),
        };
        toggle.SetResourceReference(StyleProperty, "BindingToggle");
        SetHelp(toggle, Strings.Get("Flow_BindingHint"));
        System.Windows.Automation.AutomationProperties.SetName(toggle, port.DisplayLabel + " · " + Strings.Get("Builder_BindField"));
        toggle.Click += (_, _) =>
        {
            var key = (step.Id, port.Key);
            if (!_expandedPorts.Remove(key)) _expandedPorts.Add(key);
            ShowParameters();
        };
        return toggle;
    }

    private void PresentSimpleParameter(ActionProgramStep step, ActionPort port, ActionParameter binding,
        TextBlock label, TextBox raw, bool usesChoice, string? help)
    {
        if (IsFieldAdvanced(step, port.Key)) return;
        if (UsesAdvancedBinding(port, binding))
        {
            raw.Visibility = Visibility.Collapsed;
            var preview = new TextBlock {
                Text = binding.Variable.Length > 0 ? "{" + binding.Variable + "}" : binding.Value,
                TextWrapping = TextWrapping.Wrap, Tag = "preview:" + port.Key,
                Margin = new Thickness(8), FlowDirection = System.Windows.FlowDirection.LeftToRight,
            };
            preview.SetResourceReference(TextBlock.FontFamilyProperty, "FontMono");
            var scroller = new ScrollViewer { Content = preview, MaxHeight = 100, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            ParameterPanel.Children.Add(scroller);
            AddFieldExpandNotice(step, port);
            return;
        }
        if (port.IsVariable) raw.IsEnabled = true;
        if (port.Type == ActionValueType.Boolean)
        {
            raw.Visibility = label.Visibility = Visibility.Collapsed;
            bool valid = bool.TryParse(binding.Value, out bool flag);
            if (!valid && binding.Value.Length > 0)
            {
                label.Visibility = Visibility.Visible;
                AddFieldExpandNotice(step, port);
                return;
            }
            // An empty optional Boolean can have module-specific default semantics. Viewing it must not normalize it.
            var toggle = new CheckBox { Content = port.DisplayLabel + (valid ? "" : " · " + Strings.Get("Ed_AskDefault")),
                Tag = "literal:" + port.Key, IsChecked = valid ? flag : null, IsThreeState = !valid,
                ToolTip = valid ? null : Strings.Get("Ed_AskDefault"), Margin = new Thickness(0, 2, 0, 4) };
            if (help != null)
                SetHelp(toggle, help, toggle.ToolTip as string);
            System.Windows.Automation.AutomationProperties.SetName(toggle, port.DisplayLabel);
            toggle.Click += (_, _) =>
            {
                toggle.Content = port.DisplayLabel + (toggle.IsChecked.HasValue ? "" : " · " + Strings.Get("Ed_AskDefault"));
                raw.Text = toggle.IsChecked is { } enabled ? enabled ? "true" : "false" : "";
                if (ActionModules.IsControl(step.Module, port.Key)) RefreshTree(step);
            };
            if (label.Parent is DockPanel headerRow)
            {
                headerRow.Margin = new Thickness(0, 8, 0, 0);
                headerRow.Children.Remove(label);
                headerRow.Children.Add(toggle);
            }
            else ParameterPanel.Children.Add(toggle);
        }
        else if (usesChoice) raw.Visibility = Visibility.Collapsed;
    }

    private static string? ParameterHelp(string label) => label switch
    {
        "Col_Process" or "Ed_Process" => Strings.Get("Help_ProcessName"),
        "Flow_ProcessQuery" or "Flow_InfoProcessFilter" =>
            Strings.Get("Help_ProcessName") + " " + Strings.Get("Help_ProcessId"),
        "Flow_WindowHandle" => Strings.Get("Help_WindowHandle"),
        "Flow_JsonPath" => Strings.Get("Help_JsonExtract"),
        "Flow_Dictionary" or "Flow_DictKey" => Strings.Get("Help_Dictionary"),
        "Ed_RegexPattern" or "Flow_UseRegex" or "Flow_InfoRegex" or "Flow_InputPattern" => Strings.Get("Help_Regex"),
        "Flow_InputScriptData" => Strings.Get("Help_InputScript"),
        _ => null
    };

    private static void SetHelp(FrameworkElement field, string help, string? shortcuts = null)
    {
        field.ToolTip = new TextBlock { Text = shortcuts == null ? help : help + "\n\n" + shortcuts,
            TextWrapping = TextWrapping.Wrap, MaxWidth = 360 };
        System.Windows.Automation.AutomationProperties.SetHelpText(field, help);
    }

    private static string ModuleIconKind(string key) => key switch
    {
        "sys:openUrl" => "url",
        "sys:delay" => "delay",
        "sys:if" or "sys:repeat" or ActionEach.Key => "each",
        "sys:break" or "sys:continue" or "sys:stop" => "skip",
        "sys:subprogram" or "sys:runAction" or ActionStepGroup.Key => "group",
        ActionRun.Key or ActionLaunch.ProgramKey => "app",
        ActionKeyInput.Key or ActionKeyOperation.Key or ActionKeyboardWait.Key or ActionSendKeys.Key => "keys",
        ActionMouse.Key => "mouse",
        ActionInputScript.Key => "script",
        ActionAudio.Key or ActionSound.Key => "volume",
        ActionWindowOperations.Key or ActionWindowWait.Key or ActionWaitWindow.Key or ActionWindowKeys.Key or ActionAppWindow.Key => "window",
        ActionWindowInformation.Key or ActionMonitor.Key or ActionProcessInformation.CheckKey => "system",
        ActionBrowserUrl.Key => "browserUrl",
        ActionSiteMap.Key => "siteMap",
        "sys:strReplace" => "replace",
        "sys:regex" => "regex",
        "sys:splitString" => "splitLines",
        "sys:joinList" => "join",
        ActionCompute.Key => "math",
        ActionDataModules.DictionaryKey or ActionStateStorage.Key or ActionJsonExtract.Key or ActionAssignment.Key => "list",
        ActionSelectedText.Key or ActionClipboardText.Key or ActionClipboardWrite.Key or ActionClipboardImage.Key => "copySelection",
        ActionClipboardWait.Key => "waitClipboard",
        ActionUserInput.Key => "prompt",
        ActionSelect.Key or ActionTextSelect.Key => "choice",
        ActionMessageBox.Key or ActionNotification.Key => "message",
        ActionSmartOpen.Key or ActionLaunch.FileKey => "openFile",
        ActionLaunch.FolderKey => "openFolder",
        _ when ActionAppointment.IsModule(key) => "schedule",
        _ when ActionTextModules.IsModule(key) => "text",
        _ => "group",
    };

    private static bool InModuleCategory(string key, string category) => category switch
    {
        "all" => true,
        "common" => key is "sys:openUrl" or ActionRun.Key or ActionLaunch.ProgramKey or "sys:delay" or ActionMessageBox.Key
            or ActionLaunch.FileKey or ActionLaunch.FolderKey or ActionNotification.Key or ActionOutputText.Key or ActionKeyInput.Key or ActionStepGroup.Key,
        _ => ModuleCategory(key) == category,
    };

    private static string ModuleCategory(string key)
    {
        if (ActionTextModules.IsModule(key)) return "text";
        if (key is ActionSelectedText.Key or ActionClipboardText.Key or ActionClipboardImage.Key or ActionClipboardWrite.Key
            or ActionClipboardWait.Key or ActionMessageBox.Key or ActionNotification.Key or ActionUserInput.Key
            or ActionSelect.Key or ActionTextSelect.Key or ActionOutputText.Key or ActionSendKeys.Key or ActionKeyInput.Key
            or ActionKeyOperation.Key or ActionMouse.Key or ActionInputScript.Key or ActionKeyboardWait.Key or ActionWaitWindow.Key)
            return "interact";
        if (ActionDataModules.IsModule(key) || key is ActionCompute.Key or ActionStateStorage.Key or ActionStepGroup.Key
            or ActionEach.Key or "sys:if" or "sys:repeat" or "sys:break" or "sys:continue" or "sys:delay" or "sys:subprogram"
            or "sys:runAction" or "sys:stop" || ActionAppointment.IsModule(key)) return "logic";
        return "system";
    }
}
