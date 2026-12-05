using System.Diagnostics;
using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Core;

public class ActionLauncherTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cw-launcher-" + Guid.NewGuid().ToString("N"));
    public ActionLauncherTests() { Directory.CreateDirectory(_folder); File.WriteAllText(Path.Combine(_folder, "tool with spaces.exe"), "fixture"); Directory.CreateDirectory(Path.Combine(_folder, "work")); }
    public void Dispose() => Directory.Delete(_folder, true);
    private ActionLauncher Launcher(Action<ProcessStartInfo>? start = null) => new(Path.Combine(_folder, "Clockwork.exe"), start ?? (_ => Assert.Fail("unexpected launch")));
    [Fact]
    public void Arguments_are_not_appended_to_the_path_and_relative_paths_use_the_portable_directory()
    {
        var info = Launcher().Prepare(new(ActionLaunchKind.Program, "\".\\tool with spaces.exe\"", "\"a b\" --option", "work"));
        Assert.Equal(Path.Combine(_folder, "tool with spaces.exe"), info.FileName); Assert.Equal("\"a b\" --option", info.Arguments); Assert.Equal(Path.Combine(_folder, "work"), info.WorkingDirectory); Assert.True(info.UseShellExecute); Assert.Equal("", info.Verb);
        Assert.Equal(_folder, Launcher().Prepare(new(ActionLaunchKind.Program, "notepad.exe")).WorkingDirectory);
    }
    [Theory]
    [InlineData("tool.exe")]
    [InlineData(@"work\tool.exe")]
    [InlineData(@"work\report.ps1")]
    public void Adding_a_second_task_step_keeps_the_first_programs_default_working_directory(string target)
    {
        File.WriteAllText(Path.Combine(_folder, target), "");
        var program = new StartProgramOperation { Target = target, Arguments = "notes.txt" };
        var direct = Launcher().Prepare(ActionLaunch.Request(program));
        var step = new TaskLaunchStep("first", program).Build();
        var reopened = Assert.IsType<TaskLaunchStep>(TaskLaunchStep.Read(step));
        var prepared = new ActionProcessRunner(Path.Combine(_folder, "Clockwork.exe"), _ => throw new InvalidOperationException("unexpected launch"));
        ProcessStartInfo? launch = null;
        var next = new TaskLaunchStep("second", new UrlOperation { Url = "https://example.com/" });
        var result = ActionFlowRunner.Run(new ActionProgram { Steps = [reopened.Build(), next.Build()] }, new() { OpenUrl = _ => { },
            Launch = (request, _) => launch = Launcher().Prepare(request),
            RunProcess = (request, _) =>
            {
                launch = prepared.Prepare(request);
                return Task.FromResult(new ActionModuleResult(true, new()));
            } });
        Assert.True(result.Completed, result.Failure?.Error);
        Assert.NotNull(launch);
        Assert.Equal(direct.FileName, launch.FileName);
        Assert.Equal(direct.Arguments, launch.Arguments);
        Assert.Equal(direct.WorkingDirectory, launch.WorkingDirectory);
    }

    [Fact]
    public void Advanced_editor_rejects_multiline_program_arguments_and_preserves_multiline_process_arguments()
    {
        var operation = new StartProgramOperation { Target = "tool.exe", Arguments = "first\nsecond" };
        var program = new ActionProgram { Steps = [new TaskLaunchStep("first", operation).Build()] };
        var error = Assert.Throws<ActionExpressionException>(() => ActionProgramValidator.Validate(program));
        Assert.Equal("arg", error.Field);
        program.Steps = [new TaskLaunchStep("first", operation, ActionRun.Key).Build()];
        ActionProgramValidator.Validate(program);
    }

    [Theory]
    [InlineData(ActionLaunchKind.File)] [InlineData(ActionLaunchKind.Folder)]
    public void Local_open_checks_the_correct_target_kind_and_keeps_shell_association(ActionLaunchKind kind)
    {
        var target = kind == ActionLaunchKind.File ? "tool with spaces.exe" : "work"; var info = Launcher().Prepare(new(kind, target));
        Assert.Equal(Path.Combine(_folder, target), info.FileName); Assert.Equal("", info.Arguments); Assert.True(info.UseShellExecute);
        Assert.ThrowsAny<IOException>(() => Launcher().Prepare(new(kind, "missing")));
        Assert.ThrowsAny<IOException>(() => Launcher().Prepare(new(kind, kind == ActionLaunchKind.File ? "work" : "tool with spaces.exe")));
    }
    [Theory]
    [InlineData("Clockwork")] [InlineData("Clockwork.exe")] [InlineData(".\\Clockwork.exe")]
    public void Self_targets_are_rejected_before_start(string target) => Assert.Throws<InvalidOperationException>(() => Launcher().Launch(new(ActionLaunchKind.Program, target), () => false));
    [Theory]
    [InlineData("https://example.com")] [InlineData("ms-settings:")] [InlineData("file:///C:/test")]
    public void A_uri_is_not_accepted_as_a_program_or_local_file(string target) => Assert.Throws<InvalidDataException>(() => Launcher().Prepare(new(ActionLaunchKind.Program, target)));
    [Fact]
    public void A_named_folder_is_checked_against_the_portable_directory_instead_of_the_process_working_directory()
        => Assert.Throws<FileNotFoundException>(() => Launcher().Prepare(new(ActionLaunchKind.Program, "work")));
    [Fact]
    public void A_drive_root_is_a_valid_folder_and_does_not_need_a_parent_directory()
    {
        string root = Path.GetPathRoot(_folder)!; var info = Launcher().Prepare(new(ActionLaunchKind.Folder, root)); Assert.Equal(root, info.FileName); Assert.Equal(root, info.WorkingDirectory);
    }
    [Fact]
    public void Environment_paths_expand_at_execution_and_arguments_stay_raw()
    {
        const string key = "CW_LAUNCH_TEST_PATH"; string? previous = Environment.GetEnvironmentVariable(key);
        try { Environment.SetEnvironmentVariable(key, _folder); var info = Launcher().Prepare(new(ActionLaunchKind.Program, "%CW_LAUNCH_TEST_PATH%\\tool with spaces.exe", "%CW_LAUNCH_TEST_PATH%")); Assert.Equal(Path.Combine(_folder, "tool with spaces.exe"), info.FileName); Assert.Equal("%CW_LAUNCH_TEST_PATH%", info.Arguments); }
        finally { Environment.SetEnvironmentVariable(key, previous); }
    }
    [Fact]
    public void Cancellation_after_validation_is_checked_before_the_external_start()
    {
        int reads = 0; Assert.Throws<OperationCanceledException>(() => Launcher().Launch(new(ActionLaunchKind.Program, "notepad.exe"), () => ++reads > 1));
    }
    [Fact]
    public void Native_factory_is_not_available_to_the_test_host() => Assert.Throws<InvalidOperationException>(() => ActionLauncher.Create());
}
