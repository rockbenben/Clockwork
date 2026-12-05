using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionLibraryConflictTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "cw-library-conflict-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_folder, ActionLibrary.FileName);
    public ActionLibraryConflictTests() => Directory.CreateDirectory(_folder);
    public void Dispose() => Directory.Delete(_folder, true);
    internal static ActionLibraryDocument Seed()
    {
        var action = new ActionDefinition { Name = "Shared", Content = new UrlOperation { Url = "https://example.com" } };
        return new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }], StartupTriggers = [new() { ActionId = action.Id }] };
    }
    [Theory] [InlineData("unknown-type")] [InlineData("unknown-field")] [InlineData("unknown-module")] [InlineData("truncated")]
    public void Unsupported_v2_data_is_rejected_as_a_whole_without_rewriting_any_bytes(string mode)
    {
        var library = new ActionLibrary(FilePath); library.Save(Seed()); var root = JsonNode.Parse(File.ReadAllText(FilePath))!;
        var body = root["actions"]![0]!["content"]!.AsObject();
        if (mode == "unknown-type") body["type"] = "futureOperation";
        if (mode == "unknown-field") body["futureSetting"] = new JsonObject { ["nested"] = "retain" };
        if (mode == "unknown-module") root["actions"]![0]!["content"] = JsonNode.Parse("""{"type":"composite","steps":[{"module":"future:module"}]}""");
        string json = mode == "truncated" ? "{\"formatVersion\":2," : root.ToJsonString();
        byte[] bytes = [0xEF, 0xBB, 0xBF, ..Encoding.UTF8.GetBytes(json)]; File.WriteAllBytes(FilePath, bytes);
        if (mode == "unknown-module") Assert.Throws<InvalidDataException>(() => new ActionLibrary(FilePath));
        else Assert.Throws<JsonException>(() => new ActionLibrary(FilePath));
        Assert.Equal(bytes, File.ReadAllBytes(FilePath));
        var old = library.Document; old.Actions[0].Name = "unsaved";
        Assert.Throws<InvalidOperationException>(() => library.Save(old)); Assert.Equal(bytes, File.ReadAllBytes(FilePath));
        Assert.Equal("Shared", library.Document.Actions[0].Name);
    }
    [Fact]
    public void A_stale_editor_cannot_overwrite_a_newer_same_instance_snapshot()
    {
        var library = new ActionLibrary(FilePath); library.Save(Seed()); var expected = library.ObserverSnapshot;
        var stale = library.Document; stale.Actions[0].Name = "old editor";
        var current = library.Document; current.PanelLocations[0].Label = "new label"; library.Save(current);
        byte[] saved = File.ReadAllBytes(FilePath); int changed = 0; library.Changed += () => changed++;
        Assert.Throws<InvalidOperationException>(() => library.Save(stale, expected));
        Assert.Equal(0, changed); Assert.Equal(saved, File.ReadAllBytes(FilePath)); Assert.Equal("old editor", stale.Actions[0].Name);
        var fresh = library.Document; fresh.Actions[0].Name = "reviewed"; library.Save(fresh, library.ObserverSnapshot);
        Assert.Equal("new label", new ActionLibrary(FilePath).Document.PanelLocations[0].Label); Assert.Equal(1, changed);
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Another_instance_or_external_deletion_is_detected_before_a_write(bool deleted)
    {
        var first = new ActionLibrary(FilePath); first.Save(Seed()); var stale = first.Document;
        var second = new ActionLibrary(FilePath); var update = second.Document; update.Actions[0].Name = "external";
        if (deleted) File.Delete(FilePath); else second.Save(update);
        byte[]? saved = deleted ? null : File.ReadAllBytes(FilePath);
        Assert.Throws<InvalidOperationException>(() => first.Save(stale));
        Assert.Equal(!deleted, File.Exists(FilePath)); if (!deleted) Assert.Equal(saved, File.ReadAllBytes(FilePath));
        Assert.Equal("Shared", first.Document.Actions[0].Name);
    }
    [Fact]
    public void A_new_library_does_not_overwrite_a_file_that_appeared_after_opening()
    {
        var old = new ActionLibrary(FilePath); new ActionLibrary(FilePath).Save(Seed()); byte[] saved = File.ReadAllBytes(FilePath);
        Assert.Throws<InvalidOperationException>(() => old.Save(new())); Assert.Equal(saved, File.ReadAllBytes(FilePath));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Loading_a_known_utf8_or_utf16_bom_file_and_intentionally_saving_it_remains_supported(bool utf16)
    {
        new ActionLibrary(FilePath).Save(Seed()); string json = File.ReadAllText(FilePath);
        File.WriteAllText(FilePath, json, utf16 ? Encoding.Unicode : new UTF8Encoding(true));
        var library = new ActionLibrary(FilePath); var draft = library.Document; draft.Actions[0].Name = "changed";
        library.Save(draft); Assert.Equal("changed", new ActionLibrary(FilePath).Document.Actions[0].Name);
    }
}
