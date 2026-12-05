using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionScriptShowMenuTests
{
    private static ActionDefinition Script(string source = "string Main(){qk.Actions.ShowContextMenu();return \"returned\";}")
    { var action = ActionScriptTests.Script(source); action.MenuDefinition = "Custom|  $= {raw}|tail  "; return action; }
    private static ActionFlowHost Host(Func<ActionMenuRequest, Func<bool>, bool>? show = null) => new() { OpenUrl = _ => Assert.Fail("show executed target"), ShowActionMenu = show ?? ((_, _) => true) };

    [Fact]
    public void Default_current_action_returns_before_selection_without_executing_the_target()
    {
        var action = Script(); ActionMenuRequest? request = null; Func<bool>? cancelled = null; var runtime = new ActionRuntime();
        var result = runtime.Run(action, Host((value, stop) => { request = value; cancelled = stop; return true; }), inputParameter: "caller input");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("returned", result.ReturnValue); Assert.False(runtime.IsRunning);
        Assert.True(request!.OnlyCustom); Assert.Equal(action.Id, request.Action.Id); Assert.Same(request.Action, request.Document.Resolve(action.Id));
        Assert.Equal("  $= {raw}|tail  ", Assert.Single(request.Items).Parameter); Assert.False(cancelled!());
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Exact_id_or_unique_title_selects_a_different_action_and_preserves_the_requested_menu_mode(bool byId)
    {
        var target = new ActionDefinition { Id = "target", Name = "target title", MenuDefinition = "Target|value", Content = new UrlOperation { Url = "https://example.com" } };
        var action = Script("void Main(){qk.Actions.ShowContextMenu(" + JsonSerializer.Serialize(byId ? target.Id : target.Name) + ", customOnly:false);}"); ActionMenuRequest? request = null;
        var result = new ActionRuntime().Run(action, Host((value, _) => { request = value; return true; }), new() { Actions = [action, target] });
        Assert.True(result.Completed, result.Failure?.Error); Assert.False(request!.OnlyCustom); Assert.Equal(target.Id, request.Action.Id); Assert.Equal("Target", Assert.Single(request.Items).Title);
    }

    [Fact]
    public void An_exact_id_takes_priority_over_another_actions_matching_title()
    {
        var target = Script(); target.Id = "target"; target.Name = "title"; var other = Script(); other.Name = target.Id;
        var action = Script("void Main()=>qk.Actions.ShowContextMenu(\"target\");"); string? selected = null;
        var result = new ActionRuntime().Run(action, Host((request, _) => { selected = request.Action.Id; return true; }), new() { Actions = [action, target, other] });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(target.Id, selected);
    }

    [Theory] [InlineData("")] [InlineData("missing")] [InlineData("ambiguous")]
    public void Missing_or_ambiguous_local_targets_have_typed_errors_at_the_call_site(string identifier)
    {
        var action = Script("void Main(){\nqk.Log(\"before\");\nqk.Actions.ShowContextMenu(" + JsonSerializer.Serialize(identifier) + ");\n}");
        var one = Script(); one.Name = "ambiguous"; var two = Script(); two.Name = "ambiguous"; int shown = 0;
        var result = new ActionRuntime().Run(action, Host((_, _) => { shown++; return true; }), new() { Actions = [action, one, two] });
        var error = result.Failure!.ScriptError!; Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal("Actions.ShowContextMenu", error.OperationId); Assert.Equal(3, error.Line); Assert.Equal(0, shown);
    }

    [Theory] [InlineData("")] [InlineData("----")] [InlineData("Group\n  ----")]
    public void Empty_custom_menus_are_rejected_before_the_host_is_called(string text)
    {
        var action = Script(); action.MenuDefinition = text; int shown = 0;
        var result = new ActionRuntime().Run(action, Host((_, _) => { shown++; return true; }));
        Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.Equal(Strings.Get("ActionMenu_Empty"), result.Failure.ScriptError.Message); Assert.Equal(0, shown);
    }

    [Fact]
    public void Full_management_mode_can_show_an_action_without_custom_commands()
    {
        var action = Script("void Main()=>qk.Actions.ShowContextMenu(customOnly:false);"); action.MenuDefinition = ""; int calls = 0;
        var result = new ActionRuntime().Run(action, Host((request, _) => { Assert.False(request.OnlyCustom); Assert.Empty(request.Items); calls++; return true; }));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(1, calls);
    }

    [Fact]
    public void Saved_declarations_precede_frozen_static_and_live_additional_items_without_using_draft_declarations()
    {
        const string saved = "void Main(){} [ActionMenu(\"Saved\")] void Menu(){}";
        var action = Script("void Main()=>qk.Actions.ShowContextMenu(); [ActionMenu(\"Draft\")] void Menu(){}");
        ActionMenuRequest? request = null;
        var result = new ActionRuntime().Run(action, Host((value, _) => { request = value; return true; }) with {
            ReadSavedScriptSource = _ => saved, ReadActionContextMenu = _ => ActionScriptMenu.Parse("Dynamic|dynamic"), Invocation = new(ActionEntrySource.Preview) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(new[] { "Saved", "Custom", "Dynamic" }, request!.Items.Select(item => item.Title));
        Assert.Contains(ActionScriptMenus.Hash(saved), request.Items[0].Parameter);
    }

    [Fact]
    public void Bad_static_menu_syntax_is_a_located_argument_error()
    {
        var action = Script("void Main(){\nqk.Actions.ShowContextMenu();\n}"); action.MenuDefinition = "[+]not static syntax";
        var result = new ActionRuntime().Run(action, Host()); var error = result.Failure!.ScriptError!;
        Assert.Equal("INVALID_ARGUMENT", error.Code); Assert.Equal(2, error.Line); Assert.Equal("Actions.ShowContextMenu", error.OperationId); Assert.IsType<InvalidDataException>(Assert.IsType<ActionApiException>(error.InnerException).InnerException);
    }

    [Fact]
    public void Missing_runtime_and_missing_menu_host_are_explicitly_unavailable()
    {
        var action = Script(); var result = ActionFlowRunner.Run(action.Content, Host());
        Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
        result = new ActionRuntime().Run(action, Host() with { ShowActionMenu = null }); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
    }

    [Fact]
    public void Host_refusal_is_not_reported_as_a_successful_popup()
    {
        var result = new ActionRuntime().Run(Script(), Host((_, _) => false));
        Assert.Equal("HOST_FAILED", result.Failure!.ScriptError!.Code); Assert.Equal("Actions.ShowContextMenu", result.Failure.ScriptError.OperationId);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Host_read_or_show_failure_preserves_the_original_exception_and_call_site(bool reading)
    {
        var cause = new IOException("menu host failure"); var action = Script("void Main(){\nqk.Actions.ShowContextMenu();\n}");
        var host = reading ? Host() with { ReadSavedScriptSource = _ => throw cause } : Host((_, _) => throw cause);
        var result = new ActionRuntime().Run(action, host); var error = result.Failure!.ScriptError!;
        Assert.Equal("HOST_FAILED", error.Code); Assert.Equal(2, error.Line); Assert.Equal("Actions.ShowContextMenu", error.OperationId);
        Assert.Same(cause, Assert.IsType<ActionApiException>(error.InnerException).InnerException);
    }

    [Fact]
    public void Script_code_can_use_the_error_object_instead_of_parsing_messages()
    {
        var action = Script("string Main(){try{qk.Actions.ShowContextMenu(\"missing\");return \"bad\";}catch(ActionApiException e){return e.Code.Value+\"|\"+e.OperationId;}}");
        var result = new ActionRuntime().Run(action, Host()); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("INVALID_ARGUMENT|Actions.ShowContextMenu", result.ReturnValue);
    }

    [Fact]
    public void One_hundred_dialog_attempts_are_shared_across_helpers_and_further_catches_cannot_reset_the_limit()
    {
        var action = Script("int Main(){Show(60);return Show(42);} int Show(int count){int blocked=0;for(int i=0;i<count;i++){try{qk.Actions.ShowContextMenu();}catch(ActionApiException e){if(e.Code!=ActionErrorCode.DialogLimitExceeded)throw e;blocked++;}}return blocked;}");
        int calls = 0; var result = new ActionRuntime().Run(action, Host((_, _) => { calls++; return true; }));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(2, result.ReturnValue); Assert.Equal(100, calls);
    }

    [Fact]
    public void Invalid_arguments_do_not_consume_dialog_attempts()
    {
        var action = Script("void Main(){for(int i=0;i<100;i++){try{qk.Actions.ShowContextMenu(\"missing\");}catch(ActionApiException){}}for(int i=0;i<100;i++)qk.Actions.ShowContextMenu();}");
        int calls = 0; var result = new ActionRuntime().Run(action, Host((_, _) => { calls++; return true; }));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(100, calls);
    }

    [Fact]
    public void An_unhandled_dialog_limit_reports_the_actual_script_call_site()
    {
        var action = Script("void Main(){\nfor(int i=0;i<101;i++)\nqk.Actions.ShowContextMenu();\n}"); int calls = 0;
        var result = new ActionRuntime().Run(action, Host((_, _) => { calls++; return true; }));
        var error = result.Failure!.ScriptError!; Assert.Equal("DIALOG_LIMIT_EXCEEDED", error.Code); Assert.Equal("Actions.ShowContextMenu", error.OperationId); Assert.Equal(3, error.Line);
        Assert.Equal(100, calls); Assert.Equal(Strings.Get("Script_LimitExceeded"), error.Message);
    }

    [Fact]
    public void Refused_host_attempts_consume_the_dialog_budget()
    {
        var action = Script("string Main(){string last=\"\";for(int i=0;i<101;i++){try{qk.Actions.ShowContextMenu();}catch(ActionApiException e){last=e.Code.Value;}}return last;}");
        int calls = 0; var result = new ActionRuntime().Run(action, Host((_, _) => { calls++; return false; }));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("DIALOG_LIMIT_EXCEEDED", result.ReturnValue); Assert.Equal(100, calls);
    }

    [Fact]
    public void Separate_runs_and_called_scripts_have_their_own_dialog_budget()
    {
        var child = Script("void Main(){for(int i=0;i<100;i++)qk.Actions.ShowContextMenu();}"); child.Id = "child";
        var action = Script("void Main(){qk.Actions.Call(\"child\");for(int i=0;i<100;i++)qk.Actions.ShowContextMenu();}");
        int calls = 0; var runtime = new ActionRuntime(); var host = Host((_, _) => { calls++; return true; }); var document = new ActionLibraryDocument { Actions = [action, child] };
        var first = runtime.Run(action, host, document); var second = runtime.Run(action, host, document);
        Assert.True(first.Completed, first.Failure?.Error); Assert.True(second.Completed, second.Failure?.Error); Assert.Equal(400, calls);
    }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Cancellation_during_show_bypasses_catch_and_closes_the_owned_menu_even_if_the_host_fails(bool throws)
    {
        bool stopped = false; Func<bool>? menuCancelled = null;
        var action = Script("void Main(){try{qk.Actions.ShowContextMenu();}catch(Exception){qk.Log(\"caught\");}finally{qk.Log(\"cleanup\");}}");
        var result = new ActionRuntime().Run(action, Host((_, cancel) => { menuCancelled = cancel; stopped = true; if (throws) throw new IOException(); return false; }) with { IsCancelled = () => stopped });
        Assert.True(result.Cancelled); Assert.Equal("cleanup", Assert.Single(result.ScriptLogs).Message); Assert.True(menuCancelled!());
    }

    [Fact]
    public void Cancellation_during_menu_reads_prevents_host_delivery()
    {
        bool stopped = false; int calls = 0;
        var result = new ActionRuntime().Run(Script(), Host((_, _) => { calls++; return true; }) with {
            IsCancelled = () => stopped, ReadActionContextMenu = _ => { stopped = true; return null; } });
        Assert.True(result.Cancelled); Assert.Equal(0, calls);
    }

    [Fact]
    public void Stopped_finally_cannot_open_a_new_menu()
    {
        int calls = 0;
        var action = Script("void Main(){try{qk.Wait(1);}finally{qk.Actions.ShowContextMenu();}}");
        var result = new ActionRuntime().Run(action, Host((_, _) => { calls++; return true; }) with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code); Assert.Equal("Actions.ShowContextMenu", result.Failure.ScriptError.OperationId); Assert.True(result.Events.Single().CleanupFailed); Assert.Equal(0, calls);
    }

    [Fact]
    public void Normal_return_disarms_the_old_deadline_but_keeps_external_owner_cancellation_live()
    {
        long now = 0; bool stopped = false; Func<bool>? menuCancelled = null;
        var result = new ActionRuntime().Run(Script(), Host((_, cancel) => { menuCancelled = cancel; return true; }) with { MonotonicMilliseconds = () => now, IsCancelled = () => stopped });
        Assert.True(result.Completed, result.Failure?.Error); now = 31_000; Assert.False(menuCancelled!()); stopped = true; Assert.True(menuCancelled());
    }

    [Fact]
    public async Task Explicit_instance_stop_cancels_a_menu_while_the_script_is_still_running()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var action = Script("void Main(){qk.Actions.ShowContextMenu();qk.Wait(10000);}"); var runtime = new ActionRuntime(); Func<bool>? cancelled = null;
        var task = runtime.RunAsync(action, Host((_, stop) => { cancelled = stop; return true; }) with { Wait = _ => { entered.TrySetResult(); return release.Task.GetAwaiter().GetResult(); } });
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal(1, runtime.RequestStop(action.Id)); Assert.True(cancelled!());
            release.SetResult(false); var result = await task.WaitAsync(TimeSpan.FromSeconds(15)); Assert.True(result.Cancelled); Assert.False(runtime.IsRunning);
        }
        finally { release.TrySetResult(false); }
    }

    [Fact]
    public async Task Retiring_the_production_orchestrator_invalidates_a_menu_after_its_script_returned()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-script-menu-retire-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        bool wasStopped = StopSignal.IsRequested;
        try
        {
            var action = Script(); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document }; Func<bool>? cancelled = null;
            var result = await runner.RunLibraryAsync(action, Host((_, stop) => { cancelled = stop; return true; }), document: library.Document).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.True(result.Completed, result.Failure?.Error); Assert.False(cancelled!()); Assert.False(runner.IsRunning);
            runner.Retire(); Assert.True(cancelled());
        }
        finally { if (wasStopped) StopSignal.Request(); else StopSignal.Clear(); Directory.Delete(directory, true); }
    }
}
