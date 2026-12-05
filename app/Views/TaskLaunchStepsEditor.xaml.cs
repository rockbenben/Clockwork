using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.ViewModels;
using TextBox = System.Windows.Controls.TextBox;
using UserControl = System.Windows.Controls.UserControl;

namespace Clockwork.Views;

public partial class TaskLaunchStepsEditor : UserControl
{
    private readonly List<Row> _rows = [];
    private ActionProgram? _program;
    private bool _changed;
    internal event Action? StepsChanged;
    internal bool PreserveShortcut { get; set; }

    internal sealed class Row(TaskStepDraft step, Action changed) : ObservableObject
    {
        private string _target = step.Target;
        internal TaskStepDraft Step => step;
        internal ActionContent? Operation => (step as TaskLaunchStep)?.Operation;
        public int Index { get; set; }
        public bool CanMoveUp => Index > 0;
        public bool CanMoveDown { get; set; }
        public bool IsUrl => Operation is UrlOperation;
        public Visibility ProgramFields => Operation is StartProgramOperation ? Visibility.Visible : Visibility.Collapsed;
        public Visibility BrowseFields => Operation is LaunchOperation ? Visibility.Visible : Visibility.Collapsed;
        public Visibility WaitUnit => step is TaskWaitStep ? Visibility.Visible : Visibility.Collapsed;
        public bool ShowArguments { get; set; } = step is TaskLaunchStep { Operation: StartProgramOperation { Arguments.Length: > 0 } };
        public string Label => $"{Index + 1}. {Strings.Get(step.LabelKey)}";
        public string TargetLabel => Strings.Get(IsUrl ? "Ed_Url" : step is TaskWaitStep ? "Ed_Sec" : "Ed_Target");
        public string Target
        {
            get => _target;
            set
            {
                if (_target == value) return;
                _target = value;
                step.Target = IsUrl ? TaskLaunchStep.CompleteWebAddresses(value) : value;
                changed();
                OnPropertyChanged();
            }
        }
        public string Arguments
        {
            get => (Operation as StartProgramOperation)?.Arguments ?? "";
            set
            {
                if (Operation is not StartProgramOperation app || app.Arguments == value) return;
                app.Arguments = value;
                changed();
                OnPropertyChanged();
            }
        }
    }

    public TaskLaunchStepsEditor() => InitializeComponent();

    // Complex workflows keep their own editor. Opening a task never rewrites its steps.
    internal bool Open(ActionProgram? program, bool keepEmptyDraft = false)
    {
        if (program != null && ReferenceEquals(_program, program)) return true;
        Capture();
        _program = null;
        _rows.Clear();
        if (program is not { Variables.Count: 0, Subprograms.Count: 0 } || (program.Steps.Count == 0 && !keepEmptyDraft)) return false;
        foreach (var step in program.Steps)
        {
            if (EditableStep(step) is not { } draft)
            {
                _rows.Clear();
                return false;
            }
            _rows.Add(new(draft, MarkChanged));
        }
        _program = program;
        RefreshRows();
        return true;
    }

    // Multiline process arguments require the full workflow editor.
    internal static TaskStepDraft? EditableStep(ActionProgramStep step)
    {
        var draft = TaskStepDraft.FromStep(step);
        return draft is TaskLaunchStep { Operation: StartProgramOperation app }
            && app.Arguments.IndexOfAny(['\r', '\n']) >= 0 ? null : draft;
    }

    // Flush before changing targets or entering the full editor, also for incomplete drafts.
    internal bool Capture(Action<string>? warn = null)
    {
        if (_program != null && _changed)
        {
            var steps = new List<ActionProgramStep>();
            foreach (var row in _rows)
            {
                try { steps.Add(row.Step.Build()); }
                catch (System.IO.InvalidDataException ex)
                {
                    if (warn != null) { warn(row.Label + Environment.NewLine + ex.Message); FocusRow(row); }
                    return false;
                }
            }
            _program.Steps = steps;
        }
        _changed = false;
        return true;
    }

    private void MarkChanged()
    {
        _changed = true;
        StepsChanged?.Invoke();
    }

    internal bool ValidateTargets(Action<string> warn)
    {
        if (_program == null) return true;
        if (_rows.Count == 0)
        {
            warn(Strings.Get("Builder_AddStep"));
            AddUrl.Focus();
            return false;
        }
        foreach (var row in _rows)
            try { row.Step.Validate(); }
            catch (Exception ex)
            {
                warn(row.Label + Environment.NewLine + ex.Message);
                FocusRow(row);
                return false;
            }
        return true;
    }

    internal string SuggestedName()
    {
        var labels = _rows.Take(2).Select(row =>
        {
            string label;
            if (row.IsUrl)
            {
                var first = row.Step.Target.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                label = Uri.TryCreate(first, UriKind.Absolute, out var uri) ? uri.Host : "";
            }
            else if (row.Step is TaskWaitStep) label = Strings.Get(row.Step.LabelKey);
            else if (row.Operation is OpenFileOperation or OpenFolderOperation)
            {
                string path = LaunchTarget.NormalizeTarget(row.Target);
                label = System.IO.Path.GetFileName(System.IO.Path.TrimEndingDirectorySeparator(path));
                if (label.Length == 0) label = path;
            }
            else label = LaunchTarget.DisplayName(row.Target);
            return string.IsNullOrEmpty(label) ? Strings.Get(row.Step.LabelKey) : label;
        });
        return string.Join(Strings.IsRightToLeft ? " ← " : " → ", _rows.Count > 2 ? labels.Append("…") : labels);
    }

    private void RefreshRows()
    {
        for (int i = 0; i < _rows.Count; i++)
        {
            _rows[i].Index = i;
            _rows[i].CanMoveDown = i + 1 < _rows.Count;
        }
        Steps.ItemsSource = _rows;
        Steps.Items.Refresh();
    }

    private void FocusRow(Row row)
    {
        Steps.UpdateLayout();
        if (Steps.ItemContainerGenerator.ContainerFromItem(row) is ContentPresenter item &&
            item.ContentTemplate.FindName("TargetBox", item) is TextBox field)
        {
            field.BringIntoView();
            field.Focus();
        }
    }

    private void Add(object sender, RoutedEventArgs e)
    {
        var row = new Row(TaskStepDraft.Create((string)((FrameworkElement)sender).Tag), MarkChanged);
        _rows.Add(row);
        MarkChanged();
        RefreshRows();
        FocusRow(row);
    }

    private void MoveUp(object sender, RoutedEventArgs e) => Move(((FrameworkElement)sender).DataContext as Row, -1);
    private void MoveDown(object sender, RoutedEventArgs e) => Move(((FrameworkElement)sender).DataContext as Row, 1);
    private void Move(Row? row, int offset)
    {
        if (row == null) return;
        int next = row.Index + offset;
        if (next < 0 || next >= _rows.Count) return;
        _rows.RemoveAt(row.Index);
        _rows.Insert(next, row);
        MarkChanged();
        RefreshRows();
        FocusRow(row);
    }

    private void Remove(object sender, RoutedEventArgs e)
    {
        var row = (Row)((FrameworkElement)sender).DataContext;
        _rows.Remove(row);
        MarkChanged();
        RefreshRows();
        if (_rows.Count == 0) AddUrl.Focus();
        else FocusRow(_rows[Math.Min(row.Index, _rows.Count - 1)]);
    }

    internal void FocusStep(int index) => FocusRow(_rows[index]);

    private void ChooseCommonProgram(object sender, RoutedEventArgs e)
    {
        var button = (System.Windows.Controls.Button)sender;
        var row = (Row)button.DataContext;
        Pickers.ShowCommonPrograms(button, target => { row.Target = target; FocusRow(row); });
    }

    private void PickProgram(object sender, RoutedEventArgs e)
    {
        if (Pickers.PickInstalledProgram(Window.GetWindow(this)) is { } picked)
            ((Row)((FrameworkElement)sender).DataContext).Target = picked.Target;
    }

    private void BrowseTarget(object sender, RoutedEventArgs e)
    {
        var row = (Row)((FrameworkElement)sender).DataContext;
        var owner = Window.GetWindow(this);
        var path = row.Operation is OpenFolderOperation ? Pickers.BrowseFolder(owner) : Pickers.BrowseFile(owner, allFiles: row.Operation is OpenFileOperation, preserveShortcut: PreserveShortcut);
        if (path != null) row.Target = path;
    }
}
