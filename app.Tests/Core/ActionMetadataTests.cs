using System.IO;
using System.Text.Json.Nodes;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionMetadataTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cw-action-metadata-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_folder, ActionLibrary.FileName);
    public ActionMetadataTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);
    internal const string Description = "  $= throw new Exception(\"literal\")\r\n<b>{notes}</b>  ";

    [Fact]
    public void Shared_metadata_roundtrips_for_all_body_types_and_fresh_copies_are_independent()
    {
        ActionContent[] contents = [new UrlOperation { Url = "https://example.com" }, new StartProgramOperation { Target = "app.exe" },
            new OpenFileOperation { Target = @"C:\file.txt" }, new OpenFolderOperation { Target = @"C:\folder" }, new ActionProgram(),
            new ScriptOperation { Source = "string Main() => \"ok\";" }];
        var actions = contents.Select((body, i) => new ActionDefinition { Name = "body " + i, Description = Description,
            RunOptions = new() { SingleInstance = true, IgnoreGlobalStop = true }, Content = body }).ToList();
        var doc = new ActionLibraryDocument { Actions = actions, PanelLocations = [new() { ActionId = actions[0].Id }],
            HotkeyTriggers = [new() { ActionId = actions[0].Id, Hotkey = "Ctrl+Alt+U" }] };
        new ActionLibrary(FilePath).Save(doc); var saved = new ActionLibrary(FilePath).Document;
        Assert.All(saved.Actions, a => { Assert.Equal(Description, a.Description); Assert.True(a.RunOptions.SingleInstance); Assert.True(a.RunOptions.IgnoreGlobalStop); });
        Assert.Equal(Description, saved.Resolve(saved.PanelLocations[0].ActionId).Description);
        Assert.Equal(Description, saved.Resolve(saved.HotkeyTriggers[0].ActionId).Description);
        var fresh = ActionDefinitions.Fresh(saved.Actions[0]); Assert.NotEqual(saved.Actions[0].Id, fresh.Id);
        Assert.Equal(Description, fresh.Description); fresh.RunOptions.SingleInstance = false; fresh.RunOptions.IgnoreGlobalStop = false; Assert.True(saved.Actions[0].RunOptions.SingleInstance); Assert.True(saved.Actions[0].RunOptions.IgnoreGlobalStop);
    }
    [Fact]
    public void Missing_metadata_keeps_empty_notes_and_the_existing_concurrent_behavior()
    {
        var action = new ActionDefinition { Name = "default", Content = new UrlOperation { Url = "https://example.com" } };
        Assert.Equal("", action.Description); Assert.False(action.RunOptions.SingleInstance); Assert.False(action.RunOptions.IgnoreGlobalStop);
        new ActionLibrary(FilePath).Save(new() { Actions = [action] }); var json = JsonNode.Parse(File.ReadAllText(FilePath))!;
        var stored = json["actions"]![0]!.AsObject();
        Assert.False(stored.ContainsKey("description"));
        Assert.False(stored.ContainsKey("runOptions"));
        var loaded = new ActionLibrary(FilePath).Document.Actions[0]; Assert.Equal("", loaded.Description); Assert.False(loaded.RunOptions.SingleInstance); Assert.False(loaded.RunOptions.IgnoreGlobalStop);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Invalid_metadata_is_rejected_consistently_in_libraries_templates_and_private_reminders(bool options)
    {
        var action = new ActionDefinition { Name = "invalid", Content = new ActionProgram() };
        if (options) action.RunOptions = null!; else action.Description = null!;
        Assert.Throws<InvalidDataException>(() => new ActionLibraryDocument { Actions = [action] }.Validate(validateContent: false));
        Assert.Throws<InvalidDataException>(() => ActionTemplates.ValidateDefinition(action, []));
        Assert.Throws<InvalidDataException>(() => new ActionReminderReference { Snapshot = action }.Validate());
    }
    [Fact]
    public void Template_and_private_body_clones_keep_metadata_without_changing_the_source()
    {
        var template = ActionTemplates.BuiltIn("search"); template.Description = Description; template.RunOptions.SingleInstance = true; template.RunOptions.IgnoreGlobalStop = true;
        var doc = new ActionLibraryDocument { Templates = [new() { Key = "search", Definition = template }] };
        new ActionLibrary(FilePath).Save(doc); var saved = new ActionLibrary(FilePath).Document;
        var seed = ActionTemplates.Resolve(saved).Single(t => t.Key == "search").Definition;
        Assert.NotEqual(template.Id, seed.Id); Assert.Equal(Description, seed.Description); Assert.True(seed.RunOptions.SingleInstance); Assert.True(seed.RunOptions.IgnoreGlobalStop);
        var reminder = ConfigStore.DeepClone(new ActionReminderReference { Snapshot = seed }); reminder.Validate();
        reminder.Snapshot!.RunOptions.SingleInstance = false; reminder.Snapshot.RunOptions.IgnoreGlobalStop = false; Assert.True(seed.RunOptions.SingleInstance); Assert.True(seed.RunOptions.IgnoreGlobalStop); Assert.Equal(Description, reminder.Snapshot.Description);
    }
}
