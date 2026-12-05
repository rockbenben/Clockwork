using System.Windows;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.Native;

namespace Clockwork.Views;

public partial class HotkeyStepsWindow : Window
{
    private readonly ActionProgram _program;
    private readonly string _initialName;
    internal ActionDefinition Definition { get; }

    internal HotkeyStepsWindow(ActionDefinition definition)
    {
        InitializeComponent();
        DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true);
        Definition = ConfigStore.DeepClone(definition);
        _program = Definition.Content as ActionProgram ?? new() {
            Steps = [new TaskLaunchStep(Guid.NewGuid().ToString(), Definition.Content).Build()]
        };
        _initialName = SuggestedName(_program.Steps.Select(step => TaskStepDraft.FromStep(step)!).ToList());
        StepsEditor.PreserveShortcut = true;
        StepsEditor.Open(_program, keepEmptyDraft: true);
        Loaded += (_, _) => { if (_program.Steps.Count > 0) StepsEditor.FocusStep(0); };
    }

    internal static bool CanEdit(ActionContent content) => content is LaunchOperation or UrlOperation
        || content is ActionProgram { Variables.Count: 0, Subprograms.Count: 0 } program
            && program.Steps.All(step => TaskLaunchStepsEditor.EditableStep(step) != null);

    private static string SuggestedName(IReadOnlyList<TaskStepDraft> steps)
    {
        if (steps is [TaskLaunchStep only]) return HotkeyShortcutTargets.Name(only.Operation);
        var labels = steps.Take(2).Select(step => step is TaskLaunchStep launch
            ? HotkeyShortcutTargets.Name(launch.Operation) : I18n.Strings.Get(step.LabelKey));
        return string.Join(I18n.Strings.IsRightToLeft ? " ← " : " → ", steps.Count > 2 ? labels.Append("…") : labels);
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        void Warn(string message) => BrandDialog.Warn(this, Title, message);
        try
        {
            if (!StepsEditor.Capture(Warn) || !StepsEditor.ValidateTargets(Warn)) return;
            var steps = new List<TaskStepDraft>();
            foreach (var step in _program.Steps)
            {
                var draft = TaskStepDraft.FromStep(step)!;
                if (draft is TaskLaunchStep launch)
                    draft = launch with { Operation = HotkeyShortcutTargets.Resolve(launch.Operation) };
                steps.Add(draft);
            }
            _program.Steps = steps.Select(step => step.Build()).ToList();
            string oldName = Definition.Name;
            bool autoName = string.IsNullOrWhiteSpace(oldName) || oldName == _initialName;
            Definition.Content = Definition.Content is not ActionProgram && steps is [TaskLaunchStep only] ? only.Operation : _program;
            if (autoName) Definition.Name = SuggestedName(steps);
            DialogResult = true;
        }
        catch (Exception error) { Warn(error.Message); }
    }
}
