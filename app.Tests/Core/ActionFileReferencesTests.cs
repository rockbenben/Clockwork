using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionFileReferencesTests
{
    private const string Path = @"C:\Clockwork-Test\Startup.lnk";
    private static ActionProgramStep Run(string target)
    {
        var step = ActionModules.Create(ActionRun.Key); step.Inputs["path"].Value = target; return step;
    }

    [Fact]
    public void Shared_launches_are_protected_without_trigger_entries_and_use_the_launch_target_normalization()
    {
        var document = new ActionLibraryDocument { Actions = [new() { Content = new StartProgramOperation { Target = "  \"" + Path.ToUpperInvariant() + "\"  " } }] };
        Assert.True(ActionFileReferences.Contains(document, Path));
        document.Actions[0].Content = new OpenFileOperation { Target = Path };
        Assert.True(ActionFileReferences.Contains(document, Path));
        document.Actions[0].Content = new OpenFolderOperation { Target = "%TEMP%" };
        Assert.True(ActionFileReferences.Contains(document, Environment.GetEnvironmentVariable("TEMP")!));
        Assert.False(ActionFileReferences.Contains(document, ""));
    }

    [Fact]
    public void Nested_disabled_steps_local_and_public_subprograms_and_fallback_paths_are_inspected()
    {
        var step = Run("other.exe"); step.Enabled = false; step.Inputs["alternativePath"].Value = "C:\\other.exe\r\n \"" + Path + "\"\r\n";
        var group = ActionModules.Create("sys:if"); group.Else.Add(step);
        var program = new ActionProgram { Steps = [group] }; var document = new ActionLibraryDocument { Actions = [new() { Content = program }] };
        Assert.True(ActionFileReferences.Contains(document, Path));
        program.Steps.Clear(); program.Subprograms.Add(new() { Name = "local", Steps = [Run(Path)] });
        Assert.True(ActionFileReferences.Contains(document, Path));
        program.Subprograms.Clear(); document.PublicSubprograms.Add(new() { Name = "public", Steps = [Run(Path)] });
        Assert.True(ActionFileReferences.Contains(document, Path));
    }

    [Fact]
    public void Private_reminder_content_is_protected_even_when_the_reminder_is_disabled()
    {
        var reminder = new Reminder { Enabled = false, LibraryAction = new() { Snapshot = new() { Content = new OpenFileOperation { Target = Path } } } };
        Assert.True(ActionFileReferences.Contains(new(), Path, [reminder]));
        reminder.LibraryAction!.Snapshot!.Content = new ActionProgram { Steps = [Run(Path)] };
        Assert.True(ActionFileReferences.Contains(new(), Path, [reminder]));
        reminder.LibraryAction = null;
        Assert.False(ActionFileReferences.Contains(new(), Path, [reminder]));
    }

    [Fact]
    public void A_task_script_launch_keeps_its_literal_file_reference_after_becoming_a_workflow_step()
    {
        var app = new StartProgramOperation { Target = @"C:\My Apps\demo.ps1", AlternativePath = @"D:\Apps\demo.ps1",
            Arguments = "-Name \"Daily\"", WorkingDirectory = @"C:\My Apps", WindowStyle = "2" };
        var step = new TaskLaunchStep("first", app, ActionRun.Key).Build();
        var reopened = Assert.IsType<StartProgramOperation>(TaskLaunchStep.Read(step)!.Operation);
        Assert.Equal(app.Target, reopened.Target);
        Assert.Equal(app.Arguments, reopened.Arguments);
        Assert.Equal(app.WorkingDirectory, reopened.WorkingDirectory);
        Assert.Equal(app.WindowStyle, reopened.WindowStyle);
        var task = new Reminder { LibraryAction = new() { Snapshot = new() { Content = new ActionProgram { Steps = [step] } } } };
        Assert.True(ActionFileReferences.Contains(new(), app.Target, [task]));
        Assert.True(ActionFileReferences.Contains(new(), app.AlternativePath, [task]));
        step.Inputs["arg"].Value += " + custom";
        Assert.Null(TaskLaunchStep.Read(step));
        Assert.False(ActionFileReferences.Contains(new(), app.Target, [task]));
        var native = new TaskLaunchStep("first", app).Build();
        task.LibraryAction!.Snapshot!.Content = new ActionProgram { Steps = [native] };
        Assert.True(ActionFileReferences.Contains(new(), app.Target, [task]));
        Assert.True(ActionFileReferences.Contains(new(), app.AlternativePath, [task]));
    }

    [Fact]
    public void Dynamic_parameters_scripts_and_unrelated_ports_are_never_evaluated_or_treated_as_launch_targets()
    {
        var step = Run(Path); step.Inputs["path"].Variable = "dynamic";
        var program = new ActionProgram { Steps = [step] }; var action = new ActionDefinition { Content = program }; var document = new ActionLibraryDocument { Actions = [action] };
        Assert.False(ActionFileReferences.Contains(document, Path));
        step.Inputs["path"] = new() { Value = "$= throw new System.Exception()" };
        step.Inputs["arg"].Value = Path;
        Assert.False(ActionFileReferences.Contains(document, Path));
        step.Inputs["path"].Value = "$$" + Path;
        Assert.False(ActionFileReferences.Contains(document, Path));
        action.Content = new ScriptOperation { Source = Path };
        Assert.False(ActionFileReferences.Contains(document, Path));
    }
}
