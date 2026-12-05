using System.IO;
using System.Text;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionOverlayStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-overlay-store-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_directory, ActionButtonStates.FileName);
    private ActionButtonStates Load() { Directory.CreateDirectory(_directory); var states = new ActionButtonStates(); states.LoadPersistentState(FilePath); return states; }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Theory]
    [InlineData("{\"formatVersion\":3,\"menus\":{},\"overlays\":{}}")]
    [InlineData("{}")]
    [InlineData("{\"formatVersion\":2,\"menus\":{},\"overlays\":null}")]
    [InlineData("{\"formatVersion\":2,\"menus\":{},\"overlays\":{},\"future\":true}")]
    [InlineData("{\"formatVersion\":2,\"menus\":{},\"overlays\":{},\"menus\":{},\"overlays\":{}}")]
    [InlineData("{\"formatVersion\":2,\"menus\":{},\"overlays\":{\"id\":{\"icon\":\"fa:Solid_Circle\"},\"id\":{\"icon\":\"fa:Regular_Circle\"}}}")]
    [InlineData("{\"formatVersion\":2,\"menus\":{},\"overlays\":{\"id\":{\"icon\":\"fa:Solid_Circle\",\"future\":true}}}")]
    [InlineData("{\"formatVersion\":2,\"menus\":{},\"overlays\":{\"id\":null}}")]
    [InlineData("{\"formatVersion\":2,\"menus\":{},\"overlays\":{\"id\":{\"icon\":\"http://example.com\"}}}")]
    public void Invalid_or_future_state_is_not_overwritten_and_does_not_enable_the_overlay_host(string json)
    {
        Directory.CreateDirectory(_directory); File.WriteAllText(FilePath, json); var bytes = File.ReadAllBytes(FilePath);
        var states = new ActionButtonStates(); states.For("id").SetBadge(new("badge", null, null));
        Assert.NotNull(Record.Exception(() => states.LoadPersistentState(FilePath))); Assert.False(states.PersistentStorageAvailable);
        Assert.Equal("badge", states.For("id").Badge!.Text); Assert.Null(states.For("id").Overlay); Assert.Equal(bytes, File.ReadAllBytes(FilePath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void External_replacement_or_deletion_is_rejected_without_publishing_a_new_value(bool delete)
    {
        var states = Load(); var old = ActionOverlay.Parse("fa:Solid_Circle", "old"); states.SetOverlay("id", old);
        if (delete) File.Delete(FilePath); else File.WriteAllText(FilePath, "{\"future\":true}");
        var bytes = File.Exists(FilePath) ? File.ReadAllBytes(FilePath) : null;
        Assert.Throws<InvalidOperationException>(() => states.SetOverlay("id", ActionOverlay.Parse("fa:Solid_Circle", "new")));
        Assert.Same(old, states.For("id").Overlay); Assert.Equal(bytes, File.Exists(FilePath) ? File.ReadAllBytes(FilePath) : null);
    }

    [Fact]
    public void A_locked_destination_preserves_the_file_and_live_state()
    {
        var states = Load(); var old = ActionOverlay.Parse("fa:Solid_Circle", "old"); states.SetOverlay("id", old); var bytes = File.ReadAllBytes(FilePath);
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => states.SetOverlay("id", ActionOverlay.Parse("fa:Solid_Circle", "new")));
        Assert.Same(old, states.For("id").Overlay); Assert.Equal(bytes, File.ReadAllBytes(FilePath)); Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public async Task Concurrent_writers_retain_both_actions_and_publish_the_last_committed_file_values()
    {
        var states = Load(); var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Write(string id)
        {
            await start.Task;
            for (int i = 0; i < 8; i++) states.SetOverlay(id, ActionOverlay.Parse("fa:Solid_Circle", i.ToString()));
        }
        var one = Task.Run(() => Write("one")); var two = Task.Run(() => Write("two")); start.SetResult();
        await Task.WhenAll(one, two).WaitAsync(TimeSpan.FromSeconds(15)); var loaded = Load();
        Assert.Equal("7", loaded.For("one").Overlay!.Tooltip); Assert.Equal("7", loaded.For("two").Overlay!.Tooltip);
        Assert.Equal(loaded.For("one").Overlay, states.For("one").Overlay); Assert.Equal(loaded.For("two").Overlay, states.For("two").Overlay);
    }

    [Fact]
    public void Loading_into_existing_nodes_notifies_them_and_utf8_bom_is_supported()
    {
        Directory.CreateDirectory(_directory); File.WriteAllText(FilePath, "{\"formatVersion\":2,\"menus\":{},\"overlays\":{\"id\":{\"icon\":\"fa:Solid_Circle\",\"tooltip\":\"restored\"}}}", new UTF8Encoding(true));
        var states = new ActionButtonStates(); var node = states.For("id"); int changes = 0; node.Changed += () => changes++;
        states.LoadPersistentState(FilePath); Assert.Same(node, states.For("id")); Assert.Equal("restored", node.Overlay!.Tooltip); Assert.Equal(1, changes);
    }
}
