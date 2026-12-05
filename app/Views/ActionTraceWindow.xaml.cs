using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class ActionTraceWindow : Window
{
    private readonly ActionTraceSession _trace;
    private readonly ObservableCollection<Row> _rows = [];
    private readonly DispatcherTimer _timer;
    private readonly Guid? _invocation;
    private readonly HashSet<Guid> _included = [];
    private int _read;
    private int _scopeRecords;
    private sealed record Row(ActionTraceRecord Record, string Event, string Step, string State, string Detail)
    {
        public long Sequence => Record.Sequence;
        public long? Duration => Record.ElapsedMilliseconds;
    }
    public ActionTraceWindow(string action, ActionTraceSession trace, Guid? invocation = null)
    {
        _trace = trace; _invocation = invocation;
        InitializeComponent(); DarkWindow.Apply(this); WindowSizing.FitToWorkArea(this);
        Title = Strings.Get("Trace_Title") + " · " + action;
        Records.ItemsSource = _rows;
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += (_, _) => Refresh(); Loaded += (_, _) => { Refresh(); _timer.Start(); }; Closed += (_, _) => _timer.Stop();
    }
    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (Records == null) return;
        _rows.Clear(); _included.Clear(); _scopeRecords = _read = 0; Refresh();
    }
    private void Refresh()
    {
        var all = _trace.Snapshot(); var keyword = FilterBox.Text.Trim();
        foreach (var record in all.Skip(_read))
        {
            if (_invocation != null)
            {
                if (record.InvocationId != _invocation && !(record.ParentId is { } parent && _included.Contains(parent))) continue;
                _included.Add(record.ExecutionId);
            }
            _scopeRecords++;
            if (IncludeSuppressed.IsChecked != true && record.Context.SuppressDebug && record.Outcome is not (ActionTraceOutcome.Failed or ActionTraceOutcome.Cancelled)) continue;
            string module;
            try { module = Strings.Get(ActionModules.Get(record.Context.Module).Label); } catch { module = Strings.Get("Trace_Action"); }
            var value = record.Value;
            string detail = record.Context.Error ?? (value == null ? "" : value.Preview ?? (value.IsNull ? "null" : value.Type + (value.Count == null ? "" : " · " + value.Count.Value.ToString(CultureInfo.CurrentCulture))));
            var row = new Row(record, Kind(record.Kind), module + (record.Port == null ? "" : " · " + record.Port), State(record.Outcome), detail);
            if (keyword.Length == 0 || (row.Step + " " + row.State + " " + detail + " " + record.Context.StepId + " " + record.ActionId).Contains(keyword, StringComparison.CurrentCultureIgnoreCase)) _rows.Add(row);
        }
        _read = all.Length;
        StatusText.Text = Strings.Lf("Trace_Count", _scopeRecords, _trace.DroppedCount, _trace.RecordingFaults);
    }
    private void SelectRecord(object sender, SelectionChangedEventArgs e)
    {
        if (Details == null) return;
        if (Records.SelectedItem is not Row row) { Details.Clear(); return; }
        var record = row.Record;
        Details.Text = JsonSerializer.Serialize(new { record.InvocationId, record.ExecutionId, record.ParentId, record.ActionId, record.Context.StepId,
            record.Context.Module, Kind = record.Kind.ToString(), Outcome = record.Outcome.ToString(), record.ElapsedMilliseconds,
            record.Context.SubprogramId, record.Context.SubprogramScope, record.Context.GroupPath, record.Context.LoopPath,
            record.Context.Concurrent, record.Context.SuppressDebug, record.Context.Error, record.FailureStepId, record.Port, record.Source, record.Value,
            ExpressionField = record.Context.ExpressionError?.Field, ExpressionLine = record.Context.ExpressionError?.Line, ExpressionColumn = record.Context.ExpressionError?.Column,
            ScriptStage = record.Context.ScriptError?.Stage.ToString(), ScriptCode = record.Context.ScriptError?.Code,
            ScriptLine = record.Context.ScriptError?.Line, ScriptColumn = record.Context.ScriptError?.Column,
        }, new JsonSerializerOptions { WriteIndented = true });
    }
    private static string Kind(ActionTraceKind kind) => Strings.Get(kind switch {
        ActionTraceKind.ActionStarted or ActionTraceKind.StepStarted => "Trace_Start", ActionTraceKind.ActionLinearEnded => "Trace_LinearEnd",
        ActionTraceKind.ActionEnded or ActionTraceKind.StepEnded => "Trace_End", ActionTraceKind.Skipped => "Trace_Skipped",
        ActionTraceKind.Input => "Trace_Input", _ => "Trace_Output",
    });
    internal static string State(ActionTraceOutcome state) => Strings.Get(state switch {
        ActionTraceOutcome.Running => "Trace_Running", ActionTraceOutcome.Completed => "Trace_Completed", ActionTraceOutcome.HandledFailure => "Trace_Handled",
        ActionTraceOutcome.Cancelled => "Trace_Cancelled", ActionTraceOutcome.Stopped => "Trace_Stopped", ActionTraceOutcome.Break => "Flow_Break",
        ActionTraceOutcome.Continue => "Flow_Continue", ActionTraceOutcome.Skipped => "Trace_Skipped", _ => "Trace_Failed",
    });
}
