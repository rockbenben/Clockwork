using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;

public class RunRequestTests
{
    [Fact]
    public void Copied_windows_command_round_trips_the_path_and_exact_action_id()
    {
        const string exe = @"D:\Program Files\Clockwork 中文\Clockwork.exe";
        const string id = "  --exact \"name\" \\\\  path\\";
        var document = new ActionLibraryDocument { Actions = [new() { Id = id, Name = "Shared" }, new() { Name = "Shared" }] };
        nint argv = CommandLineToArgvW(RunRequest.FormatCommand(exe, id), out int count);
        Assert.NotEqual(nint.Zero, argv);
        try
        {
            Assert.Equal(2, count);
            Assert.Equal(exe, Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv)));
            var request = RunRequest.ParseActionArgs([Marshal.PtrToStringUni(Marshal.ReadIntPtr(argv, IntPtr.Size))!]);
            Assert.Same(document.Actions[0], ActionRuntime.Resolve(document, request!.Identifier));
        }
        finally { LocalFree(argv); }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CommandLineToArgvW(string commandLine, out int count);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);

    [Theory]
    [InlineData("--run-action", "End of day", "--action-param", "  中文?x=1&raw=$= {value}  ")]
    [InlineData("--RUN-ACTION", "End of day", "--ACTION-PARAM", "  中文?x=1&raw=$= {value}  ")]
    public void Space_form_preserves_exact_identifier_and_raw_parameter(string command, string name, string option, string parameter)
    {
        var request = RunRequest.ParseActionArgs([command, name, option, parameter]);
        Assert.NotNull(request);
        Assert.Equal(name, request.Identifier);
        Assert.Equal(parameter, request.InputParameter);
        Assert.Equal(0, request.TargetWindow);
    }

    [Fact]
    public void Equals_form_keeps_spaces_equals_and_switch_like_parameter_text()
    {
        var request = RunRequest.ParseActionArgs(["--action-param=--run-action=x=y", "--run-action=  专注  "]);
        Assert.Equal("  专注  ", request!.Identifier);
        Assert.Equal("--run-action=x=y", request.InputParameter);
        Assert.Equal("", RunRequest.ParseActionArgs(["--run-action=专注", "--action-param="])!.InputParameter);
    }

    [Fact]
    public void Missing_optional_parameter_is_absent_and_unrelated_switches_are_ignored()
    {
        Assert.Equal("Focus", RunRequest.ParseActionArgs(["--show", "--run-action", "Focus"])!.Identifier);
        Assert.Null(RunRequest.ParseActionArgs(["--run-action=Focus"])!.InputParameter);
        Assert.Null(RunRequest.ParseActionArgs(null));
        Assert.Null(RunRequest.ParseActionArgs([]));
        Assert.Null(RunRequest.ParseActionArgs(["--show"]));
    }

    [Fact]
    public void Incomplete_duplicate_or_orphaned_options_are_errors_instead_of_a_normal_launch()
    {
        string[][] invalid =
        [
            ["--run-action"], ["--run-action", "--show"], ["--run-action="], ["--run-action=   "],
            ["--action-param=value"], ["--run-action=x", "--action-param"],
            ["--run-action=x", "--run-action=x"], ["--run-action=x", "--action-param=a", "--action-param=b"],
            ["--run-action=x\nx"], ["--run-action=x", "--action-param=a\rb"],
            ["--run-group=Focus"], ["--run-unknown=x"],
        ];
        foreach (var args in invalid) Assert.Throws<InvalidDataException>(() => RunRequest.ParseActionArgs(args));
    }

    [Fact]
    public void Request_validation_rejects_unknown_versions_and_null_fields()
    {
        var valid = new ActionRunRequest { Identifier = "action" };
        valid.Validate();
        Assert.Throws<InvalidDataException>(() => (valid with { FormatVersion = 1 }).Validate());
        Assert.Throws<InvalidDataException>(() => (valid with { Identifier = null! }).Validate());
        (valid with { InputParameter = null }).Validate();
    }

    [Fact]
    public void Private_handoff_preserves_absence_separately_from_an_explicit_empty_string()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-script-input-" + Guid.NewGuid()); Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "request.json");
            foreach (var input in new string?[] { null, "", " raw | $= {literal} " })
            {
                var request = new ActionRunRequest { Identifier = "script", InputParameter = input, MouseOrigin = null };
                Assert.True(RunRequest.Write(request, path, () => { }, TimeSpan.FromSeconds(1)));
                var received = RunRequest.Take(path); Assert.NotNull(received); Assert.Equal(input, received.InputParameter);
            }
        }
        finally { Directory.Delete(directory, true); }
    }
}
