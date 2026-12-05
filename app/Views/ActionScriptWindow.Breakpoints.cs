using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using ICSharpCode.AvalonEdit.Document;

namespace Clockwork.Views;

public partial class ActionScriptWindow
{
    private readonly Dictionary<TextAnchor, ActionScriptBreakpoint> _sourceBreakpointOptions = [];
    internal ActionScriptBreakpoint SourceBreakpointOptions(int line) => _sourceBreakpoints
        .Where(anchor => !anchor.IsDeleted && anchor.Line == line)
        .Select(anchor => _sourceBreakpointOptions.GetValueOrDefault(anchor)).FirstOrDefault(options => options != null) ?? new();
    internal void SetSourceBreakpointOptions(int line, ActionScriptBreakpoint options)
    {
        options = options.Checked();
        if (!_sourceBreakpoints.Any(anchor => !anchor.IsDeleted && anchor.Line == line)) ToggleBreakpoint(line);
        foreach (var anchor in _sourceBreakpoints.Where(anchor => !anchor.IsDeleted && anchor.Line == line)) _sourceBreakpointOptions[anchor] = options;
        _sourceDebug?.ConfigureBreakpoint(line, options); _debugMargin.InvalidateVisual();
    }
    private ContextMenu SourceBreakpointMenu(int line)
    {
        var menu = new ContextMenu();
        var toggle = new MenuItem { Header = Strings.Get("Debug_Breakpoint"), IsCheckable = true, IsChecked = BreakpointLines.Contains(line) };
        toggle.Click += (_, _) => ToggleBreakpoint(line); menu.Items.Add(toggle);
        var condition = new MenuItem { Header = Strings.Get("Script_BreakpointCondition"), IsEnabled = !_running };
        condition.Click += (_, _) => EditSourceBreakpoint(line, false); menu.Items.Add(condition);
        var log = new MenuItem { Header = Strings.Get("Script_BreakpointLog"), IsEnabled = !_running };
        log.Click += (_, _) => EditSourceBreakpoint(line, true); menu.Items.Add(log);
        return menu;
    }
    private void EditSourceBreakpoint(int line, bool log)
    {
        if (_running) return;
        var options = SourceBreakpointOptions(line);
        string? text = BrandDialog.Ask(this, Strings.Get(log ? "Script_BreakpointLog" : "Script_BreakpointCondition"),
            Strings.Get(log ? "Script_BreakpointLogHint" : "Script_BreakpointConditionHint"), log ? options.LogMessage : options.Condition,
            log ? null : System.Windows.FlowDirection.LeftToRight);
        if (text == null) return;
        try { SetSourceBreakpointOptions(line, log ? options with { LogMessage = text } : options with { Condition = text }); }
        catch (Exception error) { ShowError(error); }
    }
}
