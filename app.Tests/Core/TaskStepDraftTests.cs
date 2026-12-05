using System.Globalization;
using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class TaskStepDraftTests
{
    [Fact]
    public void Website_fields_complete_each_bare_domain_and_leave_other_input_alone()
    {
        const string input = "example.org:8443/calendar?day=1#events\r\n\r\nhttps://example.org/path!\nhttp://localhost:3000\nmailto:me@example.org\nnotes.txt\nnot an address";
        Assert.Equal("https://" + input, TaskLaunchStep.CompleteWebAddresses(input));
        Assert.Equal("https://one.com\nhttps://two.net/docs", TaskLaunchStep.CompleteWebAddresses("one.com\ntwo.net/docs"));
    }

    [Fact]
    public void Waits_round_trip_local_seconds_and_reject_values_that_cannot_be_stored_as_milliseconds()
    {
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
            var step = ActionModules.Create("sys:delay");
            step.Inputs["delayMs"].Value = "1250";
            var draft = Assert.IsType<TaskWaitStep>(TaskStepDraft.FromStep(step));
            Assert.Equal("1,25", draft.Target);
            draft.Target = "0,001";
            Assert.Equal("1", draft.Build().Inputs["delayMs"].Value);
            Assert.Equal(step.Id, draft.Build().Id);
            foreach (var invalid in new[] { "", "-1", "0,0001", "1.250", "9223372036854775,808" })
            {
                draft.Target = invalid;
                Assert.Throws<InvalidDataException>(draft.Validate);
            }
            step.Inputs["delayMs"].Value = "$= 100 + 10";
            Assert.Null(TaskStepDraft.FromStep(step));
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Theory]
    [InlineData("file", ActionLaunchKind.File)]
    [InlineData("folder", ActionLaunchKind.Folder)]
    public void Literal_paths_keep_their_kind_and_stop_the_sequence_on_open_failure(string kind, ActionLaunchKind expected)
    {
        var draft = TaskStepDraft.Create(kind);
        draft.Target = "$$project materials";
        var body = new ActionProgram { Steps = [draft.Build(), new TaskLaunchStep("next", new UrlOperation { Url = "https://example.org/" }).Build()] };
        Assert.Equal(draft.Target, TaskStepDraft.FromStep(body.Steps[0])!.Target);
        var action = new ActionDefinition { Content = body };
        Assert.True(ActionFileReferences.Contains(new() { Actions = [action] }, draft.Target));
        ActionLaunchRequest? attempted = null;
        bool openedNext = false;
        var run = ActionFlowRunner.Run(body, new() { Launch = (request, _) => { attempted = request; throw new IOException("unavailable"); },
            OpenUrl = _ => openedNext = true });
        Assert.False(run.Completed);
        Assert.False(openedNext);
        Assert.Equal(draft.Id, run.Failure?.StepId);
        Assert.NotNull(attempted);
        Assert.Equal(expected, attempted.Kind);
        Assert.Equal(draft.Target, attempted.Target);
    }
}
