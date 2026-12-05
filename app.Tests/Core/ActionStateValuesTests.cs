using System.IO;
using System.Text;
using System.Reflection;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionStateValuesTests
{
    private sealed class Scope : IDisposable
    {
        internal string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "cw-state-values-" + Guid.NewGuid().ToString("N"));
        internal string PathName => Path.Combine(DirectoryPath, ActionStateValues.FileName);
        internal ActionStateValues Store { get; } = new();
        internal Scope() { Directory.CreateDirectory(DirectoryPath); Store.Load(PathName); }
        public void Dispose() { Store.Retire(); foreach (string file in Directory.GetFiles(DirectoryPath)) File.Delete(file); Directory.Delete(DirectoryPath); }
    }
    [Fact]
    public void Raw_values_use_two_namespaces_and_flush_reload_exact_text()
    {
        using var scope = new Scope(); var store = scope.Store;
        store.Set("action", "same", "中文\n\"raw\""); store.Set(null, "same", "global"); store.Set("other", "same", "other");
        Assert.False(File.Exists(scope.PathName)); Assert.Equal("中文\n\"raw\"", store.Get("action", "same")); store.Flush();
        var loaded = new ActionStateValues(); loaded.Load(scope.PathName);
        try { Assert.Equal("global", loaded.Get(null, "same")); Assert.Equal("other", loaded.Get("other", "same")); Assert.Equal(store.Get("action", "same"), loaded.Get("action", "same")); }
        finally { loaded.Retire(); }
    }
    [Fact]
    public void External_file_changes_are_preserved_and_pending_values_remain_cached()
    {
        using var scope = new Scope(); scope.Store.Set("action", "key", "first"); scope.Store.Flush();
        byte[] external = [.. File.ReadAllBytes(scope.PathName), (byte)' ']; File.WriteAllBytes(scope.PathName, external);
        scope.Store.Set("action", "key", "pending"); Assert.Throws<InvalidOperationException>(() => scope.Store.Flush());
        Assert.Equal(external, File.ReadAllBytes(scope.PathName)); Assert.Equal("pending", scope.Store.Get("action", "key"));
    }
    [Fact]
    public void Write_failure_preserves_cache_and_can_flush_after_the_lock_is_released()
    {
        using var scope = new Scope(); scope.Store.Set(null, "key", "first"); scope.Store.Flush();
        scope.Store.Set(null, "key", "next");
        using (var held = new FileStream(scope.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) Assert.Throws<IOException>(() => scope.Store.Flush());
        Assert.Equal("next", scope.Store.Get(null, "key")); scope.Store.Flush(); var loaded = new ActionStateValues(); loaded.Load(scope.PathName);
        try { Assert.Equal("next", loaded.Get(null, "key")); } finally { loaded.Retire(); }
    }
    [Fact]
    public async Task Debounced_failures_are_reported_even_if_another_observer_throws()
    {
        using var scope = new Scope(); scope.Store.Set(null, "key", "first"); scope.Store.Flush();
        var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        scope.Store.PersistenceFailed += _ => throw new InvalidOperationException("observer"); scope.Store.PersistenceFailed += error => failure.TrySetResult(error);
        using (var held = new FileStream(scope.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            scope.Store.Set(null, "key", "pending"); var error = await failure.Task.WaitAsync(TimeSpan.FromSeconds(10)); Assert.IsType<IOException>(error); Assert.Same(error, scope.Store.LastFailure);
        }
        scope.Store.Flush(); Assert.Null(scope.Store.LastFailure);
    }
    [Fact]
    public void Retirement_flushes_latest_values_and_rejects_late_writes()
    {
        using var scope = new Scope(); scope.Store.Set("action", "key", "last"); Assert.Null(scope.Store.Retire());
        Assert.Throws<ActionStateRetiredException>(() => scope.Store.Set("action", "key", "late"));
        var loaded = new ActionStateValues(); loaded.Load(scope.PathName);
        try { Assert.Equal("last", loaded.Get("action", "key")); } finally { loaded.Retire(); }
    }
    [Fact]
    public void A_previously_queued_callback_cannot_flush_a_recent_write_early()
    {
        using var scope = new Scope(); scope.Store.Set(null, "key", "latest");
        typeof(ActionStateValues).GetMethod("BackgroundFlush", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(scope.Store, null);
        Assert.False(File.Exists(scope.PathName));
    }
    [Fact]
    public void A_failed_retirement_cannot_later_flush_from_a_queued_callback_or_repeated_close()
    {
        using var scope = new Scope(); scope.Store.Set(null, "key", "original"); scope.Store.Flush(); byte[] original = File.ReadAllBytes(scope.PathName);
        scope.Store.Set(null, "key", "pending"); Exception? error;
        using (var held = new FileStream(scope.PathName, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) error = scope.Store.Retire();
        Assert.IsType<IOException>(error);
        typeof(ActionStateValues).GetMethod("BackgroundFlush", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(scope.Store, null);
        Assert.Same(error, scope.Store.Retire()); Assert.Equal(original, File.ReadAllBytes(scope.PathName));
    }
    [Theory]
    [InlineData("{\"formatVersion\":2,\"actions\":{},\"global\":{}}")]
    [InlineData("{\"formatVersion\":1,\"actions\":{},\"global\":{},\"unknown\":true}")]
    [InlineData("{\"formatVersion\":1,\"actions\":{},\"global\":{\"k\":null}}")]
    [InlineData("{\"formatVersion\":1,\"actions\":{},\"global\":{\"k\":\"*NULL*\"}}")]
    public void Invalid_documents_disable_the_store_without_changing_source_bytes(string json)
    {
        using var scope = new Scope(); byte[] bytes = [0xef, 0xbb, 0xbf, .. Encoding.UTF8.GetBytes(json)]; File.WriteAllBytes(scope.PathName, bytes);
        var store = new ActionStateValues(); Assert.ThrowsAny<Exception>(() => store.Load(scope.PathName)); Assert.False(store.Available); Assert.NotNull(store.LastFailure); store.Retire();
        Assert.Equal(bytes, File.ReadAllBytes(scope.PathName));
    }
}
