using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionStartupConditionsTests
{
    [Theory] [InlineData(17, false)] [InlineData(18, true)]
    public void Date_weekday_process_path_and_variable_conditions_share_the_normal_If_pipeline(int hour, bool expected)
    {
        string temporary = Path.GetFullPath(Path.GetTempPath()), directory = Path.Combine(temporary, "cw-startup-condition-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            var probe = ActionModules.Create(ActionProcessInformation.CheckKey); probe.Inputs["process"].Value = "sample"; probe.Outputs["isExists"] = "running";
            var branch = ActionModules.Create("sys:if");
            branch.Inputs["condition"].Value = "$= {running} && {count} > 0 && ((int){now}.DayOfWeek + 6) % 7 + 1 == 3 && {now}.Hour >= 18 && (System.IO.File.Exists({path}) || System.IO.Directory.Exists({path}))";
            branch.Then = [ActionStepGroupTests.Open("match")]; branch.Else = [ActionStepGroupTests.Open("skip")];
            var body = new ActionProgram { Variables = [new() { Name = "running", Type = ActionValueType.Boolean }, new() { Name = "count", Type = ActionValueType.Integer, DefaultValue = "1" },
                new() { Name = "now", Type = ActionValueType.DateTime, DefaultValue = $"2026-11-11T{hour}:00:00" }, new() { Name = "path", DefaultValue = directory }], Steps = [probe, branch] };
            var urls = new List<string>(); var result = ActionFlowRunner.Run(body, ActionProcessInformationTests.Host(new()) with { OpenUrl = urls.Add });
            Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("https://example.com/" + (expected ? "match" : "skip"), Assert.Single(urls));
        } finally {
            string full = Path.GetFullPath(directory); if (!full.StartsWith(temporary, StringComparison.OrdinalIgnoreCase) || !Path.GetFileName(full).StartsWith("cw-startup-condition-", StringComparison.Ordinal)) throw new InvalidOperationException("unexpected test directory"); Directory.Delete(full, true);
        }
    }
    [Fact]
    public void The_existing_readonly_power_primitive_is_available_to_expressions_without_a_new_module()
        => Assert.IsType<bool>(ActionExpression.Evaluate("$= Clockwork.Native.PowerStatus.OnAc()", new Dictionary<string, object>()));
}
