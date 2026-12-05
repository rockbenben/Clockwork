using System.IO;
using System.Text.Json;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptContextTests
{
    private static ActionFlowHost Host(ActionScriptOrigin? origin = null) => new() {
        OpenUrl = _ => { }, Invocation = new(ActionEntrySource.Panel) { MouseOrigin = new(-1920, 300), Text = "trigger text", ScriptOrigin = origin },
    };
    private static ActionFlowResult Run(string source, ActionFlowHost? host = null, string? input = null)
        => new ActionRuntime().Run(ActionScriptTests.Script(source), host ?? Host(), inputParameter: input);
    [Fact]
    public void Context_snapshot_carries_physical_mouse_dpi_process_and_original_input_separately()
    {
        var host = Host(new(MouseProcess: "notepad", MouseDpi: 144));
        var result = Run("object Main() => new {qk.Context.Mouse,qk.Context.MouseDpi,qk.Context.MouseProcess,qk.Context.Input,qk.Context.Text};", host, "");
        Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.ReturnValue!); var data = json.RootElement;
        Assert.Equal(-1920, data.GetProperty("mouse").GetProperty("x").GetInt32()); Assert.Equal(300, data.GetProperty("mouse").GetProperty("y").GetInt32());
        Assert.Equal(144, data.GetProperty("mouseDpi").GetInt32()); Assert.Equal("notepad", data.GetProperty("mouseProcess").GetString());
        Assert.Equal("", data.GetProperty("input").GetString()); Assert.Equal("trigger text", data.GetProperty("text").GetString());
    }
    [Fact]
    public void Missing_mouse_is_not_fabricated_and_unrelated_script_work_still_runs()
    {
        var host = Host() with { Invocation = new() };
        var result = Run("int Main() => 42;", host); Assert.True(result.Completed); Assert.Equal(42, result.ReturnValue);
        result = Run("object Main()\n{\n return qk.Context.Mouse;\n}", host);
        Assert.False(result.Completed); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code); Assert.Equal(3, result.Failure.ScriptError.Line);
    }
    [Fact]
    public void Window_properties_are_snapshots_and_closed_references_become_null_or_fail_when_already_retained()
    {
        bool live = true;
        var snapshot = new ActionScriptWindowSnapshot(123, "before panel", "notepad", () => live);
        var host = Host(new(snapshot, snapshot, "notepad", 144)) with { ScriptLog = _ => live = false };
        var result = Run("object Main() { var window=qk.Context.ActiveWindow; var title=window.Title; qk.Log(\"close\"); return new {title, Closed=qk.Context.ActiveWindow==null, MouseClosed=qk.Context.MouseWindow==null, qk.Context.MouseProcess}; }", host);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Contains("\"title\":\"before panel\"", (string)result.ReturnValue!);
        Assert.Contains("\"closed\":true", (string)result.ReturnValue!); Assert.Contains("\"mouseClosed\":true", (string)result.ReturnValue!);
        live = true;
        result = Run("string Main() { var window=qk.Context.ActiveWindow; qk.Log(\"close\"); return window.Title; }", host);
        Assert.False(result.Completed); Assert.Equal("WINDOW_NOT_FOUND", result.Failure!.ScriptError!.Code);
    }
    [Fact]
    public void Returning_context_encodes_handle_fields_as_null_without_copying_images_or_resolving_windows()
    {
        int reads = 0;
        var snapshot = new ActionScriptWindowSnapshot(123, "window", "notepad", () => throw new Exception("must not resolve during serialization"));
        var result = Run("object Main() => qk.Context;", Host(new(snapshot, snapshot, "notepad", 144, () => { reads++; return ActionClipboardWriteTests.Image(); })));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(0, reads);
        using var json = JsonDocument.Parse((string)result.ReturnValue!);
        foreach (string key in new[] { "mouseWindow", "activeWindow", "image", "input" }) Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty(key).ValueKind);
        Assert.Equal(-1920, json.RootElement.GetProperty("mouse").GetProperty("x").GetInt32());
    }
    [Fact]
    public void Direct_window_returns_are_rejected_and_finished_runs_invalidate_retained_windows()
    {
        var origin = new ActionScriptOrigin(ActiveWindow: new(123, "window", "notepad", () => true));
        var result = Run("object Main() => qk.Context.ActiveWindow;", Host(origin));
        Assert.False(result.Completed); Assert.Equal("CODEC_UNSUPPORTED", result.Failure!.ScriptError!.Code);
        var execution = new ActionScriptExecution(new(), Host(origin)); var window = execution.Api.Context.ActiveWindow!;
        Assert.Equal("notepad", window.Process); execution.Finish(); Assert.Null(execution.Api.Context.ActiveWindow);
        var retired = Assert.Throws<ActionApiException>(() => _ = window.Title);
        Assert.Equal(ActionErrorCode.WindowRefInvalid, retired.Code); Assert.Equal("Win.Title", retired.OperationId);
    }
    [Fact]
    public void Context_image_is_copied_once_on_first_read_and_released_at_the_end()
    {
        int reads = 0; var source = ActionClipboardWriteTests.Image();
        var host = Host(new(ReadImage: () => { reads++; return source; }));
        var result = Run("bool Main() => qk.Context.Image==qk.Context.Image;", host);
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.ReturnValue); Assert.Equal(1, reads);
        var execution = new ActionScriptExecution(new(), host); var image = execution.Api.Context.Image!;
        Assert.NotSame(source, image.Pixels); Assert.Equal(2, image.Width); execution.Finish(); Assert.Null(image.Pixels);
        Assert.Equal(2, source.PixelWidth);
    }
    [Fact]
    public void Failed_context_copy_returns_null_and_emits_one_warning_for_repeated_reads()
    {
        int reads = 0;
        var result = Run("bool Main() => qk.Context.Image==null && qk.Context.Image==null;", Host(new(ReadImage: () => { reads++; throw new IOException("fixture"); })));
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.ReturnValue); Assert.Equal(1, reads); Assert.Equal("warn", Assert.Single(result.ScriptLogs).Level);
    }
    [Fact]
    public void Context_copy_shares_the_live_image_budget_and_copy_failure_does_not_fail_the_script()
    {
        int reads = 0;
        var result = Run("bool Main() { var images=new List<Img>(); for(int i=0;i<32;i++) images.Add(qk.Clipboard.GetImage()); return qk.Context.Image==null; }",
            Host(new(ReadImage: () => { reads++; return ActionClipboardWriteTests.Image(); })) with { ReadClipboardImage = _ => new("PNG", ActionClipboardImageTests.Png()) });
        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(true, result.ReturnValue); Assert.Equal(1, reads); Assert.Equal("warn", Assert.Single(result.ScriptLogs).Level);
    }
    [Fact]
    public void Cancellation_during_lazy_copy_is_cancellation_instead_of_a_copy_warning()
    {
        bool stopped = false;
        var result = Run("object Main() => qk.Context.Image;", Host(new(ReadImage: () => { stopped = true; return ActionClipboardWriteTests.Image(); })) with { IsCancelled = () => stopped });
        Assert.True(result.Cancelled); Assert.Empty(result.ScriptLogs);
    }
    [Fact]
    public void Public_context_constructor_matches_target_order_and_does_not_use_legacy_eight_field_shape()
    {
        var result = Run("object Main() => new Ctx(\"a\", Guid.Empty, \"title\", \"editor\", DateTimeOffset.UnixEpoch, false, null, new Pt(-1,2), null, null, null, 120, Input: \"input\");");
        Assert.True(result.Completed, result.Failure?.Error); Assert.Contains("\"mouseDpi\":120", (string)result.ReturnValue!); Assert.Contains("\"input\":\"input\"", (string)result.ReturnValue!);
    }
    [Fact]
    public void Called_script_keeps_the_invocations_origin_and_uses_its_own_action_identity()
    {
        var child = ActionScriptTests.Script("object Main() => new {qk.Context.ActionId,qk.Context.Mouse,qk.Context.MouseDpi};");
        var call = ActionCallDebugTests.Call(child.Id); call.Outputs["output"] = "result";
        var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Variables = [new() { Name = "result" }], Steps = [call] } };
        var result = new ActionRuntime().Run(parent, Host(new(MouseDpi: 144)), new() { Actions = [parent, child] });
        Assert.True(result.Completed, result.Failure?.Error);
        using var json = JsonDocument.Parse((string)result.Variables["result"]);
        Assert.Equal(child.Id, json.RootElement.GetProperty("actionId").GetString()); Assert.Equal(144, json.RootElement.GetProperty("mouseDpi").GetInt32());
        Assert.Equal(-1920, json.RootElement.GetProperty("mouse").GetProperty("x").GetInt32());
    }
    [Fact]
    public void Invocation_serialization_excludes_ephemeral_native_references_and_image_factories()
    {
        var invocation = Host(new(ReadImage: () => throw new Exception("must not serialize"))).Invocation;
        string json = JsonSerializer.Serialize(invocation); Assert.DoesNotContain("ScriptOrigin", json); Assert.DoesNotContain("ReadImage", json);
        Assert.Equal(invocation.MouseOrigin, JsonSerializer.Deserialize<ActionInvocation>(json)!.MouseOrigin);
    }
}
