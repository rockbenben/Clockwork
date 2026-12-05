using System.IO;
using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionClipboardWriteTests
{
    internal static BitmapSource Image() { var image = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 10, 20, 30, 128, 200, 150, 100, 255 }, 8); image.Freeze(); return image; }
    internal static ActionProgramStep Step(string type)
    {
        var step = ActionModules.Create(ActionClipboardWrite.Key); step.Inputs["type"].Value = type;
        step.Inputs["input"].Variable = "value"; step.Inputs["imageVar"].Variable = "image"; step.Outputs["isSuccess"] = "ok";
        step.Inputs["text"].Value = "中文🙂"; step.Inputs["html"].Value = "<b>中文🙂</b>"; step.Inputs["customFormat"].Value = "Example.Text"; return step;
    }
    internal static ActionProgram Program(params ActionProgramStep[] steps) => new() { Variables = [new() { Name = "image", Type = ActionValueType.Image },
        new() { Name = "value", DefaultValue = "automatic value" }, new() { Name = "ok", Type = ActionValueType.Boolean, DefaultValue = "true" }], Steps = steps.ToList() };
    private static ActionFlowHost Host(Action<ActionClipboardWriteRequest, Func<bool>> write) => new() { OpenUrl = _ => Assert.Fail("unexpected browser"), WriteClipboard = write };

    [Fact]
    public void All_nine_contract_modes_and_variable_requirements_match_the_target()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory != null && !File.Exists(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerClipboardWriteContract.json"))) directory = directory.Parent;
        Assert.NotNull(directory);
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory.FullName, "app.Tests", "Fixtures", "QuickerClipboardWriteContract.json")));
        var expected = catalog.RootElement; var module = ActionClipboardWrite.Module;
        foreach (var (name, ports) in new[] { ("inputs", module.Inputs), ("outputs", module.Outputs) })
        {
            Assert.Equal(expected.GetProperty(name).EnumerateArray().Select(p => p.GetProperty("key").GetString()), ports.Select(p => p.Key));
            foreach (var port in ports)
            {
                var declared = expected.GetProperty(name).EnumerateArray().Single(p => p.GetProperty("key").GetString() == port.Key);
                Assert.Equal(declared.GetProperty("type").GetString() == "Enum" ? ActionValueType.Text : Enum.Parse<ActionValueType>(declared.GetProperty("type").GetString()!), port.Type);
                if (name == "inputs")
                {
                    Assert.Equal(declared.GetProperty("defaultValue").GetString(), port.DefaultValue);
                    Assert.Equal(declared.GetProperty("variableMode").GetString() == "UseVar", port.RequireVariable);
                    foreach (var type in ActionClipboardWrite.Types)
                    {
                        bool active = !declared.TryGetProperty("validForList", out var valid) || valid.EnumerateArray().Any(p => p.GetString() == type);
                        Assert.Equal(active, ActionModules.UsesInput(Step(type), port.Key));
                    }
                }
            }
        }
        Assert.Equal(expected.GetProperty("selections").GetProperty("type").GetProperty("items").EnumerateArray().Select(p => p.GetProperty("value").GetString()), ActionModules.Choices(module.Key, "type").Select(p => p.Key));
    }
    [Theory]
    [InlineData("auto", "text")] [InlineData("html", "html")] [InlineData("text", "text")] [InlineData("rtf", "rtf")] [InlineData("csv", "csv")]
    [InlineData("custom", "custom")] [InlineData("clear", "clear")] [InlineData("clearHistory", "clearHistory")]
    public void Modes_resolve_only_their_active_inputs(string type, string writtenType)
    {
        var step = Step(type); step.Inputs["imageVar"].Variable = "missing";
        foreach (var binding in step.Inputs.Where(p => !ActionModules.UsesInput(step, p.Key)).Select(p => p.Value)) { binding.Variable = "undefined"; binding.Value = "$= missing()"; }
        ActionClipboardWriteRequest? written = null;
        var result = ActionFlowRunner.Run(Program(step), Host((request, _) => written = request));
        Assert.True(result.Completed); Assert.Equal(writtenType, written!.Type); Assert.Equal(true, result.Variables["ok"]);
        if (type == "auto") Assert.Equal("automatic value", written.Text);
    }
    [Fact]
    public void Image_variables_have_no_default_and_keep_frozen_images_across_the_runtime_snapshot()
    {
        var step = Step("image"); step.Inputs["fastMode"].Value = "$= true"; var image = Image(); ActionClipboardWriteRequest? written = null;
        var result = new ActionRuntime().Run(new() { Name = "image", Content = Program(step) }, Host((request, _) => written = request) with { InitialVariables = new Dictionary<string, object> { ["image"] = image } });
        Assert.True(result.Completed); Assert.Same(image, written!.Image); Assert.True(written.FastMode);
        Assert.Null(ActionParameters.InitialValue(new() { Name = "empty", Type = ActionValueType.Image }));
        Assert.Throws<InvalidDataException>(() => ActionProgramValidator.Validate(new() { Variables = [new() { Name = "invalid", Type = ActionValueType.Image, DefaultValue = "$= null" }] }));
        Assert.Throws<InvalidDataException>(() => ActionCapturedValues.Freeze(image, ActionValueType.Image));
    }
    [Fact]
    public void Assignment_creates_an_image_slot_and_typed_expressions_can_read_its_dimensions()
    {
        var assign = ActionModules.Create("sys:assign"); assign.Inputs["input"].Variable = "source"; assign.Outputs["output"] = "image";
        var step = Step("image"); step.Inputs["successMsg"].Value = "$= {image}.PixelWidth + \"x\" + {image}.PixelHeight";
        var program = Program(assign, step); program.Variables.Add(new() { Name = "source", Type = ActionValueType.Any }); var messages = new List<string>();
        var result = ActionFlowRunner.Run(program, Host((_, _) => { }) with { InitialVariables = new Dictionary<string, object> { ["source"] = Image() }, Notify = messages.Add });
        Assert.True(result.Completed); Assert.Equal("2x1", Assert.Single(messages));
    }
    [Fact]
    public void Mutable_images_are_snapshotted_and_drawing_images_are_copied_without_taking_ownership()
    {
        var mutable = new WriteableBitmap(Image()); var frozen = ActionImages.Convert(mutable)!;
        Assert.True(frozen.IsFrozen); Assert.NotSame(mutable, frozen);
        using var drawing = new System.Drawing.Bitmap(2, 3); var snapshot = ActionImages.Convert(drawing)!;
        Assert.True(snapshot.IsFrozen); Assert.Equal(2, drawing.Width); Assert.Equal(3, snapshot.PixelHeight);
    }
    [Fact]
    public void Auto_detects_images_and_converts_other_values_to_text()
    {
        var step = Step("auto"); step.Inputs["input"].Variable = "image"; ActionClipboardWriteRequest? written = null;
        var result = ActionFlowRunner.Run(Program(step), Host((request, _) => written = request) with { InitialVariables = new Dictionary<string, object> { ["image"] = Image() } });
        Assert.True(result.Completed); Assert.Equal("image", written!.Type); Assert.False(written.FastMode);
        step.Inputs["input"].Variable = "ok";
        Assert.True(ActionFlowRunner.Run(Program(step), Host((request, _) => written = request)).Completed); Assert.Equal("True", written.Text);
    }
    [Fact]
    public void Html_empty_plaintext_falls_back_to_the_original_html()
    {
        var step = Step("html"); step.Inputs["text"].Value = ""; ActionClipboardWriteRequest? written = null;
        Assert.True(ActionFlowRunner.Run(Program(step), Host((request, _) => written = request)).Completed); Assert.Equal(written!.Html, written.Text);
        step.Inputs["text"].Value = " "; Assert.True(ActionFlowRunner.Run(Program(step), Host((request, _) => written = request)).Completed); Assert.Equal(" ", written.Text);
    }
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Failures_write_false_before_obeying_the_pre_resolved_stop_policy(bool stop)
    {
        var step = Step("text"); step.Inputs["stopIfFail"].Variable = "ok";
        var program = Program(step); program.Variables[2].DefaultValue = stop ? "true" : "false";
        var result = ActionFlowRunner.Run(program, Host((_, _) => throw new IOException("busy")));
        Assert.Equal(!stop, result.Completed); Assert.Equal(false, result.Variables["ok"]); Assert.Contains("busy", Assert.Single(result.Events).Error);
    }
    [Fact]
    public void Notification_and_dynamic_input_errors_are_evaluated_before_native_commit()
    {
        var step = Step("text"); step.Inputs["successMsg"].Value = "$= 1 / ({ok} ? 0 : 1)"; step.Inputs["stopIfFail"].Value = "false";
        var result = ActionFlowRunner.Run(Program(step), Host((_, _) => Assert.Fail("must not commit")));
        Assert.False(result.Completed); Assert.Equal("successMsg", Assert.Single(result.Events).ExpressionError!.Field);
    }
    [Fact]
    public void Cancellation_after_commit_suppresses_outputs_notifications_and_later_steps()
    {
        bool cancelled = false; var step = Step("text"); step.Inputs["successMsg"].Value = "done";
        var program = Program(step); program.Variables[2].DefaultValue = "false";
        var result = ActionFlowRunner.Run(program, Host((_, _) => cancelled = true) with { IsCancelled = () => cancelled, Notify = _ => Assert.Fail("cancelled notice") });
        Assert.True(result.Cancelled); Assert.Equal(false, result.Variables["ok"]);
    }
    [Fact]
    public void Child_calls_inherit_write_and_notification_capabilities()
    {
        var step = Step("text"); step.Inputs["successMsg"].Value = "done";
        var child = new ActionDefinition { Name = "child", Content = Program(step) }; var call = ActionModules.Create("sys:runAction"); call.Inputs["actionId"].Value = child.Id;
        var parent = new ActionDefinition { Name = "parent", Content = Program(call) }; int writes = 0; var notices = new List<string>();
        var result = new ActionRuntime().Run(parent, Host((_, _) => writes++) with { Notify = notices.Add }, new() { Actions = [child, parent] });
        Assert.True(result.Completed); Assert.Equal(1, writes); Assert.Equal("done", Assert.Single(notices));
    }
}
