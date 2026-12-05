using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionSystemTests
{
    internal sealed class Source : IActionSystemOperations
    {
        public long Items = 1;
        public readonly List<string> Calls = [];
        public Exception? ReadError, ExecuteError, DisposeError;
        public Action? AfterExecute;
        public int Reads, Disposals;
        public long RecycleItems() { Reads++; if (ReadError != null) throw ReadError; return Items; }
        public void Execute(string operation) { Calls.Add(operation); if (ExecuteError != null) throw ExecuteError; AfterExecute?.Invoke(); }
        public void Dispose() { Disposals++; if (DisposeError != null) throw DisposeError; }
    }
    internal static ActionProgram Body(string operation = "lockScreen")
    {
        var step = ActionModules.Create(ActionSystem.Key); step.Inputs["operation"].Value = operation;
        step.Outputs = ActionSystem.Module.Outputs.ToDictionary(port => port.Key, port => port.Key);
        return new() { Steps = [step], Variables = ActionSystem.Module.Outputs.Select(port => new ActionVariable {
            Name = port.Key, Type = port.Type, DefaultValue = port.Key switch { "isSuccess" => "true", "errMessage" => "previous", _ => "false" },
        }).ToList() };
    }
    internal static ActionFlowHost Host(Source source) => new() { OpenUrl = _ => { }, CreateSystemOperations = _ => source };
    [Fact]
    public void Local_contract_has_explicit_defaults_and_does_not_claim_a_target_catalog_key()
    {
        Assert.Equal("cw:system", ActionSystem.Module.Key);
        Assert.Equal(new[] { "operation", "allowUnattended", "stopIfFail" }, ActionSystem.Module.Inputs.Select(port => port.Key));
        Assert.Equal(new[] { "showDesktop", "false", "true" }, ActionSystem.Module.Inputs.Select(port => port.DefaultValue));
        Assert.Equal(new[] { ActionValueType.Boolean, ActionValueType.Boolean, ActionValueType.Text }, ActionSystem.Module.Outputs.Select(port => port.Type));
        Assert.Equal(new[] { "showDesktop", "lockScreen", "monitorOff", "sleep", "hibernate", "signOut", "restart", "shutdown", "emptyRecycleBin", "notificationsOn", "notificationsOff" }, ActionSystem.Operations);
        var step = Body().Steps[0]; Assert.False(ActionModules.UsesInput(step, "allowUnattended"));
        step.Inputs["operation"].Value = "shutdown"; Assert.True(ActionModules.UsesInput(step, "allowUnattended"));
        step.Inputs["operation"].Value = "$= \"lockScreen\""; Assert.True(ActionModules.UsesInput(step, "allowUnattended"));
    }
    [Theory] [InlineData("signOut")] [InlineData("restart")] [InlineData("shutdown")]
    public void Unattended_session_ending_requires_explicit_permission_before_backend_creation(string operation)
    {
        bool created = false; var body = Body(operation);
        var result = ActionFlowRunner.Run(body, Host(new()) with { Invocation = new(Interactive: false), CreateSystemOperations = _ => { created = true; return new Source(); } });
        Assert.False(result.Completed); Assert.False(created); Assert.Equal(false, result.Variables["isSuccess"]); Assert.Equal(false, result.Variables["attempted"]); Assert.NotEmpty((string)result.Variables["errMessage"]);
        body.Steps[0].Inputs["allowUnattended"].Value = "$= true"; var source = new Source();
        result = ActionFlowRunner.Run(body, Host(source) with { Invocation = new(Interactive: false), ConfirmSystemOperation = (_, _) => throw new Exception("must not prompt") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { operation }, source.Calls); Assert.Equal(true, result.Variables["attempted"]);
    }
    [Theory] [InlineData("signOut")] [InlineData("restart")] [InlineData("shutdown")] [InlineData("emptyRecycleBin")]
    public void Manual_destructive_operations_confirm_even_when_unattended_permission_is_true(string operation)
    {
        var source = new Source(); var body = Body(operation); body.Steps[0].Inputs["allowUnattended"].Value = "true"; string? prompted = null;
        var result = ActionFlowRunner.Run(body, Host(source) with { ConfirmSystemOperation = (value, _) => { prompted = value; return false; } });
        Assert.False(result.Completed); Assert.Equal(operation, prompted); Assert.Empty(source.Calls); Assert.Equal(false, result.Variables["attempted"]); Assert.Equal(1, source.Disposals);
        Assert.NotEqual("previous", result.Variables["errMessage"]);
    }
    [Fact]
    public void Confirmation_is_required_when_the_host_cannot_present_it()
    {
        var source = new Source(); var result = ActionFlowRunner.Run(Body("restart"), Host(source));
        Assert.False(result.Completed); Assert.Empty(source.Calls); Assert.Equal(false, result.Variables["attempted"]); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void Empty_recycle_bin_is_a_successful_noop_and_an_unattended_nonempty_bin_keeps_the_existing_business_rule()
    {
        var source = new Source { Items = 0 }; var result = ActionFlowRunner.Run(Body("emptyRecycleBin"), Host(source) with { ConfirmSystemOperation = (_, _) => throw new Exception("must not prompt") });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(false, result.Variables["attempted"]); Assert.Equal("", result.Variables["errMessage"]); Assert.Empty(source.Calls); Assert.Equal(1, source.Reads);
        source = new(); result = ActionFlowRunner.Run(Body("emptyRecycleBin"), Host(source) with { Invocation = new(Interactive: false) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "emptyRecycleBin" }, source.Calls); Assert.Equal(true, result.Variables["attempted"]);
    }
    [Fact]
    public void Recycle_query_failure_never_proceeds_to_confirmation_or_deletion()
    {
        var source = new Source { ReadError = new IOException("cannot inspect") };
        var result = ActionFlowRunner.Run(Body("emptyRecycleBin"), Host(source) with { ConfirmSystemOperation = (_, _) => throw new Exception("must not prompt") });
        Assert.False(result.Completed); Assert.Empty(source.Calls); Assert.Equal(false, result.Variables["attempted"]); Assert.Equal("cannot inspect", result.Variables["errMessage"]); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void A_failed_attempt_commits_all_receipts_before_resolved_stop_and_can_drive_If_else()
    {
        var source = new Source { ExecuteError = new IOException("denied") }; var body = Body();
        body.Variables.Add(new() { Name = "stop", Type = ActionValueType.Boolean, DefaultValue = "false" });
        body.Steps[0].Inputs["stopIfFail"] = new() { Variable = "stop" }; body.Steps[0].Outputs["isSuccess"] = "stop";
        var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"] = new() { Variable = "stop" };
        branch.Then = [ActionStepGroupTests.Open("ok")]; branch.Else = [ActionStepGroupTests.Open("failed")]; body.Steps.Add(branch);
        var urls = new List<string>(); var result = ActionFlowRunner.Run(body, Host(source) with { OpenUrl = urls.Add });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "https://example.com/failed" }, urls); Assert.Equal(true, result.Variables["attempted"]); Assert.Equal("denied", result.Variables["errMessage"]);
        source = new() { ExecuteError = new IOException("denied") }; body.Variables.Single(value => value.Name == "stop").DefaultValue = "true"; urls.Clear();
        result = ActionFlowRunner.Run(body, Host(source) with { OpenUrl = urls.Add }); Assert.False(result.Completed); Assert.Empty(urls); Assert.Equal(false, result.Variables["stop"]);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cooperative_stop_during_confirmation_or_after_the_attempt_skips_output_commits(bool afterAttempt)
    {
        bool cancelled = false; var source = new Source(); if (afterAttempt) source.AfterExecute = () => cancelled = true;
        var result = ActionFlowRunner.Run(Body("shutdown"), Host(source) with {
            IsCancelled = () => cancelled, ConfirmSystemOperation = (_, _) => { cancelled = !afterAttempt; return true; },
        });
        Assert.True(result.Cancelled); Assert.Equal(afterAttempt ? 1 : 0, source.Calls.Count); Assert.Equal(true, result.Variables["isSuccess"]); Assert.Equal(false, result.Variables["attempted"]); Assert.Equal("previous", result.Variables["errMessage"]); Assert.Equal(1, source.Disposals);
    }
    [Fact]
    public void Expression_errors_identify_the_field_without_creating_a_backend_and_irrelevant_permissions_are_not_evaluated()
    {
        bool created = false; var body = Body(); body.Steps[0].Inputs["operation"].Value = "$= \"unexpected\"";
        var result = ActionFlowRunner.Run(body, Host(new()) with { CreateSystemOperations = _ => { created = true; return new Source(); } });
        Assert.False(result.Completed); Assert.False(created); Assert.Equal("operation", result.Failure!.ExpressionError!.Field);
        body = Body(); body.Steps[0].Inputs["operation"].Value = "$= \"lockScreen\""; body.Steps[0].Inputs["allowUnattended"].Value = "$= System.Convert.ToBoolean(\"unused\")";
        var source = new Source(); result = ActionFlowRunner.Run(body, Host(source)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "lockScreen" }, source.Calls);
    }
    [Fact]
    public void Disposal_failure_is_reported_after_the_attempt_and_pre_entry_cancellation_has_no_effects()
    {
        var source = new Source { DisposeError = new IOException("cleanup failed") }; var result = ActionFlowRunner.Run(Body(), Host(source));
        Assert.False(result.Completed); Assert.Equal(true, result.Variables["attempted"]); Assert.Equal("cleanup failed", result.Variables["errMessage"]);
        bool created = false; Assert.Throws<OperationCanceledException>(() => ActionSystem.Execute(new("shutdown"), () => { created = true; return new Source(); }, _ => true, () => true)); Assert.False(created);
    }
}
