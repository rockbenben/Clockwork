using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Views;

internal sealed class ActionEditorTrial(Window editor, TextBlock status, Button report)
{
    private ActionTraceSession? _trace;
    private string _name = "";
    private int _runNumber;

    public async Task RunAsync(ActionDefinition action, ActionLibraryDocument document,
        Func<ActionDefinition, ActionLibraryDocument, Task<ActionFlowResult>>? run,
        Func<ActionDefinition, ActionLibraryDocument, ActionTraceSession, Task<ActionFlowResult>>? runWithTrace,
        bool recordParameters = false)
    {
        if (!editor.IsEnabled || (run == null && runWithTrace == null)) return;
        int runNumber = ++_runNumber;
        var owner = editor.Owner;
        var ownerState = owner?.WindowState;
        var state = editor.WindowState;
        bool minimize = action.Content is ActionProgram;
        var trace = runWithTrace == null ? null : new ActionTraceSession(captureValues: recordParameters);
        bool showReport = recordParameters;
        _name = action.Name;
        _trace = null;
        report.Visibility = Visibility.Collapsed;
        status.Text = ActionTraceWindow.State(ActionTraceOutcome.Running);
        status.Visibility = Visibility.Visible;
        status.ToolTip = null;
        editor.IsEnabled = false;
        string? error = null;
        string? message = null;
        try
        {
            if (minimize)
            {
                if (owner != null) owner.WindowState = WindowState.Minimized;
                editor.WindowState = WindowState.Minimized;
            }
            var result = runWithTrace != null ? await runWithTrace(action, document, trace!) : await run!(action, document);
            _trace = result.Trace ?? trace;
            if (result.BackgroundCompletion is { } pending)
                _ = ObserveCompletionAsync(pending, new(this), runNumber);
            else SetStatus(ActionTraceSession.Outcome(result), result.Failure?.Error ?? result.Message);
            if (result.ShouldReportFailure && !(showReport && _trace != null))
                error = result.Failure?.Error ?? Strings.Get("Flow_SelectionFailed");
            else if (!result.ShouldReportFailure) message = result.Message;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            _trace ??= trace;
            SetStatus(ActionTraceOutcome.Failed, error);
            showReport = false;
        }
        finally
        {
            if (minimize && owner?.IsLoaded == true && ownerState.HasValue) owner.WindowState = ownerState.Value;
            if (minimize && editor.IsLoaded) editor.WindowState = state;
            editor.IsEnabled = true;
            report.IsEnabled = _trace != null;
            report.Visibility = _trace != null ? Visibility.Visible : Visibility.Collapsed;
        }
        if (!editor.IsLoaded) return;
        if (error != null) BrandDialog.Warn(editor, editor.Title, error);
        else if (!string.IsNullOrEmpty(message)) BrandDialog.Info(editor, editor.Title, message);
        if (showReport && _trace != null && editor.IsLoaded) ShowReport();
    }

    private static async Task ObserveCompletionAsync(Task<ActionFlowResult> pending, WeakReference<ActionEditorTrial> recipient, int runNumber)
    {
        // A background branch can outlive the editor or a newer trial.
        ActionTraceOutcome outcome;
        string? detail;
        try
        {
            var result = await pending;
            outcome = ActionTraceSession.Outcome(result);
            detail = result.Failure?.Error ?? result.Message;
        }
        catch (Exception ex) { outcome = ActionTraceOutcome.Failed; detail = ex.Message; }
        if (recipient.TryGetTarget(out var trial) && trial._runNumber == runNumber)
            trial.SetStatus(outcome, detail);
    }

    private void SetStatus(ActionTraceOutcome outcome, string? detail)
    {
        status.Text = Strings.Lf("Builder_LastTrial", ActionTraceWindow.State(outcome));
        status.ToolTip = string.IsNullOrWhiteSpace(detail) ? null : detail;
    }

    public void ShowReport()
    {
        if (_trace != null) new ActionTraceWindow(_name, _trace) { Owner = editor, ShowActivated = editor.ShowActivated }.ShowDialog();
    }
}
