using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionScriptMenuStoreTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-menu-store-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_directory, ActionButtonStates.FileName);
    private ActionButtonStates Load() { Directory.CreateDirectory(_directory); var states = new ActionButtonStates(); states.LoadPersistentState(FilePath); return states; }
    public void Dispose() { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }

    [Theory]
    [InlineData("{\"formatVersion\":1,\"overlays\":{}}")]
    [InlineData("{\"formatVersion\":2,\"overlays\":{}}")]
    [InlineData("{\"formatVersion\":2,\"overlays\":{},\"menus\":null}")]
    [InlineData("{\"formatVersion\":2,\"overlays\":{},\"menus\":{\"id\":null}}")]
    [InlineData("{\"formatVersion\":2,\"overlays\":{},\"menus\":{\"id\":\"One|1\",\"id\":\"Two|2\"}}")]
    [InlineData("{\"formatVersion\":2,\"overlays\":{\"valid\":{\"icon\":\"fa:Solid_Circle\"}},\"menus\":{\"id\":\"One|qk-script-menu:reserved\"}}")]
    public void Old_missing_duplicate_or_invalid_menu_data_is_preserved_without_partial_overlay_publication(string json)
    {
        Directory.CreateDirectory(_directory); File.WriteAllText(FilePath, json); var bytes = File.ReadAllBytes(FilePath); var states = new ActionButtonStates();
        Assert.NotNull(Record.Exception(() => states.LoadPersistentState(FilePath))); Assert.False(states.PersistentStorageAvailable);
        Assert.Null(states.For("valid").Overlay); Assert.Null(states.For("id").ContextMenu); Assert.Equal(bytes, File.ReadAllBytes(FilePath));
    }

    [Fact]
    public async Task Concurrent_overlay_and_menu_writes_preserve_both_domains_and_reload_the_same_last_values()
    {
        var states = Load(); var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var overlays = Task.Run(async () => { await start.Task; for (int i = 0; i < 8; i++) states.SetOverlay("id", ActionOverlay.Parse("fa:Solid_Circle", i.ToString())); });
        var menus = Task.Run(async () => { await start.Task; for (int i = 0; i < 8; i++) states.SetContextMenu("id", ActionScriptMenu.Parse("Item|" + i)); });
        start.SetResult(); await Task.WhenAll(overlays, menus).WaitAsync(TimeSpan.FromSeconds(15)); var restored = Load();
        Assert.Equal("7", restored.For("id").Overlay!.Tooltip); Assert.Equal("Item|7", restored.For("id").ContextMenu!.Definition);
        states.SetContextMenu("id", null); restored = Load(); Assert.Null(restored.For("id").ContextMenu); Assert.Equal("7", restored.For("id").Overlay!.Tooltip);
    }

    [Fact]
    public void A_locked_state_file_does_not_publish_or_discard_the_previous_menu()
    {
        var states = Load(); states.SetContextMenu("id", ActionScriptMenu.Parse("Old|old")); var old = states.For("id").ContextMenu; var bytes = File.ReadAllBytes(FilePath);
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.ThrowsAny<IOException>(() => states.SetContextMenu("id", ActionScriptMenu.Parse("New|new")));
        Assert.Same(old, states.For("id").ContextMenu); Assert.Equal(bytes, File.ReadAllBytes(FilePath));
    }
}
