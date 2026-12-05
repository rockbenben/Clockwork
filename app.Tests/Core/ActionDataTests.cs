using System.IO;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Services;

namespace Clockwork.Tests.Core;

public class ActionDataTests
{
    private sealed class Scope : IDisposable
    {
        internal string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "cw-action-data-test-" + Guid.NewGuid().ToString("N"));
        internal string PathName => Path.Combine(DirectoryPath, ActionStateValues.FileName);
        internal ActionStateValues Values { get; } = new();
        internal Scope() { Directory.CreateDirectory(DirectoryPath); Values.Load(PathName); }
        public void Dispose() { Values.Retire(); foreach (var path in Directory.GetFiles(DirectoryPath)) File.Delete(path); Directory.Delete(DirectoryPath); }
    }
    [Fact]
    public void Snapshot_is_detached_ordinal_and_action_scoped()
    {
        var values = new ActionStateValues(); values.Set("a", "x", "one"); values.Set("A", "x", "two"); values.Set(null, "global", "secret");
        var snapshot = values.Snapshot("a"); Assert.Equal("one", Assert.Single(snapshot).Value);
        Assert.IsType<Dictionary<string, string>>(snapshot)["x"] = "edited";
        Assert.Equal("one", values.Get("a", "x")); Assert.Empty(values.Snapshot("missing"));
    }
    [Fact]
    public void Deletion_persists_before_return_and_preserves_pending_other_and_global_values()
    {
        using var scope = new Scope(); scope.Values.Set("a", "$var:n", "6"); scope.Values.Set("a", "custom", "raw"); scope.Values.Set("A", "same", "keep"); scope.Values.Set(null, "same", "global");
        Assert.True(scope.Values.DeleteAction("a")); Assert.Empty(scope.Values.Snapshot("a")); Assert.False(scope.Values.DeleteAction("a"));
        var reload = new ActionStateValues(); reload.Load(scope.PathName);
        try { Assert.Empty(reload.Snapshot("a")); Assert.Equal("keep", reload.Get("A", "same")); Assert.Equal("global", reload.Get(null, "same")); }
        finally { reload.Retire(); }
    }
    [Fact]
    public void External_edit_prevents_deletion_and_preserves_original_cache_and_external_bytes()
    {
        using var scope = new Scope(); scope.Values.Set("a", "x", "one"); scope.Values.Flush(); var external = File.ReadAllBytes(scope.PathName).Concat(new byte[] { 32 }).ToArray(); File.WriteAllBytes(scope.PathName, external);
        Assert.Throws<InvalidOperationException>(() => scope.Values.DeleteAction("a")); Assert.Equal("one", scope.Values.Get("a", "x")); Assert.Equal(external, File.ReadAllBytes(scope.PathName)); Assert.NotNull(scope.Values.LastFailure);
    }
    [Fact]
    public void Locked_file_prevents_deletion_and_retry_removes_only_the_chosen_action()
    {
        using var scope = new Scope(); scope.Values.Set("a", "x", "one"); scope.Values.Flush(); var bytes = File.ReadAllBytes(scope.PathName);
        using (var locked = new FileStream(scope.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Throws<IOException>(() => scope.Values.DeleteAction("a"));
        Assert.Equal("one", scope.Values.Get("a", "x")); Assert.Equal(bytes, File.ReadAllBytes(scope.PathName));
        Assert.True(scope.Values.DeleteAction("a")); Assert.Null(scope.Values.LastFailure);
    }
    [Fact]
    public void Opening_the_shared_file_flushes_pending_values_without_removing_any_namespace()
    {
        using var scope = new Scope(); scope.Values.Set("a", "x", "one"); scope.Values.Set(null, "g", "two");
        Assert.Equal(scope.PathName, scope.Values.FileForEditing()); using var document = JsonDocument.Parse(File.ReadAllText(scope.PathName));
        Assert.Equal("one", document.RootElement.GetProperty("actions").GetProperty("a").GetProperty("x").GetString()); Assert.Equal("two", document.RootElement.GetProperty("global").GetProperty("g").GetString()); Assert.Equal("one", scope.Values.Get("a", "x"));
    }
    [Fact]
    public void Opening_failure_keeps_pending_values_and_never_returns_an_unflushed_path()
    {
        using var scope = new Scope(); scope.Values.Set("a", "x", "old"); scope.Values.Flush(); scope.Values.Set("a", "x", "pending");
        using (var locked = new FileStream(scope.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Throws<IOException>(() => scope.Values.FileForEditing());
        Assert.Equal("pending", scope.Values.Get("a", "x")); Assert.Equal(scope.PathName, scope.Values.FileForEditing());
    }
    [Fact]
    public void Retired_and_unavailable_stores_do_not_expose_or_delete_cached_data()
    {
        var retired = new ActionStateValues(); retired.Set("a", "x", "one"); retired.Retire();
        Assert.Throws<ActionStateRetiredException>(() => retired.Snapshot("a")); Assert.Throws<ActionStateRetiredException>(() => retired.DeleteAction("a")); Assert.Throws<ActionStateRetiredException>(() => retired.FileForEditing()); Assert.Equal("one", retired.Get("a", "x"));
        using var scope = new Scope(); File.WriteAllText(scope.PathName, "bad json"); var bad = new ActionStateValues(); Assert.ThrowsAny<Exception>(() => bad.Load(scope.PathName));
        Assert.Throws<InvalidOperationException>(() => bad.Snapshot("a")); Assert.Throws<InvalidOperationException>(() => bad.DeleteAction("a")); Assert.Throws<InvalidOperationException>(() => bad.FileForEditing()); Assert.Equal("bad json", File.ReadAllText(scope.PathName));
    }
    [Fact]
    public void Missing_action_delete_is_a_noop_and_missing_file_open_is_an_honest_failure()
    {
        using var scope = new Scope(); Assert.False(scope.Values.DeleteAction("absent")); Assert.False(File.Exists(scope.PathName)); Assert.Throws<FileNotFoundException>(() => scope.Values.FileForEditing());
        var memory = new ActionStateValues(); Assert.Throws<InvalidOperationException>(() => memory.FileForEditing());
    }
    [Fact]
    public void Panel_data_callbacks_follow_current_positions_without_running_or_recording_clicks()
    {
        var document = ActionPanelTests.Sample(); var opened = new List<string>();
        string positionId = ActionPanelLayout.Build(document, "notepad").First().Locations.First().Location.Id;
        var position = document.PanelLocations.Single(item => item.Id == positionId);
        var tiles = ActionPanelBuilder.Build(() => document, "notepad", 0, _ => throw new InvalidOperationException("record"), (_, _) => throw new InvalidOperationException("run"), _ => { }, _ => { }, _ => { }, new Dictionary<string, PanelUsageStore.TileUsage>(), showData: opened.Add).SelectMany(page => page.Tiles).ToArray();
        tiles[0].OnData!(); Assert.Equal(position.ActionId, Assert.Single(opened));
        var replacement = new ActionDefinition { Name = "replacement", Content = new UrlOperation { Url = "https://example.com" } }; document.Actions.Add(replacement); position.ActionId = replacement.Id;
        tiles[0].OnData!(); Assert.Equal(replacement.Id, opened[^1]); document.PanelLocations.Clear(); tiles[0].OnData!(); Assert.Equal(2, opened.Count);
    }
}
