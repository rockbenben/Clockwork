using System.IO;
using System.Text.Json;
using Clockwork.Core;
using FontAwesome.Sharp;

namespace Clockwork.Tests.Core;

public class ActionScriptOverlayTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-overlay-api-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_directory, ActionButtonStates.FileName);
    private ActionButtonStates States() { Directory.CreateDirectory(_directory); var state = new ActionButtonStates(); state.LoadPersistentState(FilePath); return state; }
    private static ActionDefinition Script(string statement) => ActionScriptTests.Script("void Main()\n{\n " + statement + "\n}");
    private static ActionFlowHost Host(ActionDefinition action, ActionButtonStates states) => new() { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { action.Id }, SetActionOverlay = states.SetOverlay };
    private ActionButtonStates Reload() { var value = new ActionButtonStates(); value.LoadPersistentState(FilePath); return value; }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Theory]
    [InlineData("fa:Solid_Circle:#FF0000", IconFont.Solid)]
    [InlineData("fa:Regular_Circle:#abc", IconFont.Regular)]
    [InlineData("fa:Brands_Github:#80abcdef", IconFont.Brands)]
    [InlineData("fa:Circle", IconFont.Auto)]
    public void Documented_free_icons_and_hex_colors_are_persisted_without_changing_the_badge(string icon, IconFont font)
    {
        var action = Script("qk.Actions.SetOverlay(" + JsonSerializer.Serialize(icon) + ",\"$= literal\\nsecond line\");"); var states = States(); states.For(action.Id).SetBadge(new("badge", null, null));
        var result = new ActionRuntime().Run(action, Host(action, states));
        Assert.True(result.Completed, result.Failure?.Error); var overlay = states.For(action.Id).Overlay!;
        Assert.Equal(icon, overlay.Icon); Assert.Equal(font, overlay.Font); Assert.Equal("$= literal\nsecond line", overlay.Tooltip);
        Assert.Equal(overlay, Reload().For(action.Id).Overlay); Assert.Equal("badge", states.For(action.Id).Badge!.Text);
        using var json = JsonDocument.Parse(File.ReadAllText(FilePath)); var entry = json.RootElement.GetProperty("overlays").GetProperty(action.Id);
        Assert.Equal(2, entry.EnumerateObject().Count()); Assert.False(entry.TryGetProperty("glyph", out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("E700")]
    [InlineData("brand:github")]
    [InlineData("https://example.com/icon.png")]
    [InlineData("fa:")]
    [InlineData("fa:None")]
    [InlineData("fa:123")]
    [InlineData("fa:Solid_UnknownGlyph")]
    [InlineData("fa:Light_Circle")]
    [InlineData("fa:Solid_Circle:#1234")]
    [InlineData("fa:Solid_Circle:red")]
    [InlineData("fa:Solid_Circle:#ggg")]
    [InlineData("fa:1_Circle")]
    public void Unsupported_or_invalid_icons_fail_before_mutating_memory_or_disk(string icon)
    {
        var action = Script("qk.Actions.SetOverlay(" + JsonSerializer.Serialize(icon) + ");"); var states = States();
        states.SetOverlay(action.Id, ActionOverlay.Parse("fa:Solid_Circle", "old")); var previous = states.For(action.Id).Overlay; var bytes = File.ReadAllBytes(FilePath);
        var result = new ActionRuntime().Run(action, Host(action, states));
        Assert.False(result.Completed); Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code);
        Assert.Equal("Actions.SetOverlay", result.Failure.ScriptError.OperationId); Assert.Equal(3, result.Failure.ScriptError.Line);
        Assert.Same(previous, states.For(action.Id).Overlay); Assert.Equal(bytes, File.ReadAllBytes(FilePath));
    }

    [Theory]
    [InlineData(500, false)]
    [InlineData(501, false)]
    [InlineData(250, true)]
    [InlineData(251, true)]
    public void Tooltip_limits_use_utf16_units_and_do_not_truncate_data(int count, bool emoji)
    {
        string tip = string.Concat(Enumerable.Repeat(emoji ? "😀" : "字", count));
        var action = Script("qk.Actions.SetOverlay(\"fa:Solid_Circle\"," + JsonSerializer.Serialize(tip) + ");"); var states = States();
        var result = new ActionRuntime().Run(action, Host(action, states)); Assert.Equal(tip.Length <= 500, result.Completed);
        if (result.Completed) Assert.Equal(tip, Reload().For(action.Id).Overlay!.Tooltip);
        else { Assert.Equal("LIMIT_EXCEEDED", result.Failure!.ScriptError!.Code); Assert.Null(states.For(action.Id).Overlay); Assert.False(File.Exists(FilePath)); }
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("", false)]
    [InlineData("fa:Solid_Circle", false)]
    public void Stopped_finally_can_only_clear_with_null_and_the_clear_is_durable(string? icon, bool allowed)
    {
        var action = ActionScriptTests.Script("void Main(){try{qk.Actions.SetOverlay(\"fa:Solid_Circle\",\"old\");qk.Wait(100);}finally{qk.Actions.SetOverlay(" + JsonSerializer.Serialize(icon) + ");}}");
        var states = States(); var result = new ActionRuntime().Run(action, Host(action, states) with { Wait = _ => false });
        Assert.True(result.Cancelled); Assert.Equal(allowed, Reload().For(action.Id).Overlay == null);
        if (allowed) Assert.DoesNotContain(result.Events, item => item.CleanupFailed);
        else { Assert.Contains(result.Events, item => item.CleanupFailed); Assert.Equal("CAPABILITY_DENIED", result.Failure!.ScriptError!.Code); }
    }

    [Fact]
    public void Null_clearing_ignores_unused_tooltips_and_survives_reload()
    {
        var action = Script("qk.Actions.SetOverlay(null,new string('x',501));"); var states = States(); states.SetOverlay(action.Id, ActionOverlay.Parse("fa:Solid_Circle", "old"));
        var result = new ActionRuntime().Run(action, Host(action, states)); Assert.True(result.Completed, result.Failure?.Error); Assert.Null(Reload().For(action.Id).Overlay);
    }

    [Fact]
    public void Unsaved_and_missing_services_have_distinct_errors()
    {
        var action = Script("qk.Actions.SetOverlay(\"fa:Solid_Circle\");"); var states = States();
        var result = new ActionRuntime().Run(action, Host(action, states) with { SavedActionIds = null }, new() { Actions = [action] });
        Assert.Equal("INVALID_ARGUMENT", result.Failure!.ScriptError!.Code); Assert.False(File.Exists(FilePath));
        result = new ActionRuntime().Run(action, Host(action, states) with { SetActionOverlay = null }); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
        result = ActionFlowRunner.Run(action.Content, Host(action, states)); Assert.Equal("HOST_UNAVAILABLE", result.Failure!.ScriptError!.Code);
    }

    [Fact]
    public void A_failed_host_keeps_its_original_cause_and_call_site()
    {
        var action = Script("qk.Actions.SetOverlay(\"fa:Solid_Circle\");"); var original = new IOException("overlay write failure");
        var result = new ActionRuntime().Run(action, Host(action, States()) with { SetActionOverlay = (_, _) => throw original });
        var error = result.Failure!.ScriptError!; Assert.Equal("HOST_FAILED", error.Code); Assert.Equal("Actions.SetOverlay", error.OperationId); Assert.Equal(3, error.Line);
        Assert.Same(original, Assert.IsType<ActionApiException>(error.InnerException).InnerException);
    }

    [Fact]
    public void A_nested_action_changes_only_its_own_overlay_and_both_outputs_survive_reload()
    {
        var child = Script("qk.Actions.SetOverlay(\"fa:Solid_Circle:#f00\",\"child\");"); child.Name = "child";
        var parent = Script("qk.Actions.SetOverlay(\"fa:Solid_Circle:#0f0\",\"parent\");qk.Actions.Call(\"child\");"); var states = States();
        var result = new ActionRuntime().Run(parent, Host(parent, states) with { SavedActionIds = new HashSet<string> { parent.Id, child.Id } }, new() { Actions = [parent, child] });
        Assert.True(result.Completed, result.Failure?.Error); var loaded = Reload();
        Assert.Equal("parent", loaded.For(parent.Id).Overlay!.Tooltip); Assert.Equal("child", loaded.For(child.Id).Overlay!.Tooltip);
    }
}
