using System.IO;
using Clockwork.Core;

public class RunRequestDeliveryTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-action-delivery-" + Guid.NewGuid().ToString("N"));
    private string Slot => Path.Combine(_directory, "request.json");
    public RunRequestDeliveryTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, true);
    private static ActionRunRequest Request(string identifier) => new() { Identifier = identifier, InputParameter = "  $= {x}?中文  ", TargetWindow = 12345 };

    [Fact]
    public async Task Concurrent_senders_and_readers_preserve_whole_requests_without_duplicates()
    {
        var received = new System.Collections.Concurrent.ConcurrentBag<ActionRunRequest>();
        using var cancel = new CancellationTokenSource();
        async Task Reader()
        {
            while (!cancel.IsCancellationRequested)
            {
                if (RunRequest.Take(Slot) is { } request) received.Add(request);
                await Task.Delay(2);
            }
        }
        var readers = new[] { Task.Run(Reader), Task.Run(Reader) };
        var senders = Enumerable.Range(0, 12).Select(i => Task.Run(() =>
            RunRequest.Write(Request("action" + i), Slot, () => { }, TimeSpan.FromSeconds(10)))).ToArray();
        try
        {
            Assert.All(await Task.WhenAll(senders), Assert.True);
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (received.Count < 12 && DateTime.UtcNow < deadline) await Task.Delay(5);
        }
        finally { cancel.Cancel(); await Task.WhenAll(readers); }
        Assert.Equal(12, received.Count);
        Assert.Equal(12, received.Select(r => r.Identifier).Distinct().Count());
        Assert.All(received, request => { Assert.Equal(Request(request.Identifier), request); });
        Assert.Empty(Directory.EnumerateFiles(_directory));
    }

    [Fact]
    public void Occupied_slot_times_out_without_overwriting_and_an_unclaimable_request_is_not_replayed()
    {
        Assert.True(RunRequest.Write(Request("first"), Slot, () => { }, TimeSpan.Zero));
        var original = File.ReadAllText(Slot);
        Assert.False(RunRequest.Write(Request("second"), Slot, () => { }, TimeSpan.Zero));
        Assert.Equal(original, File.ReadAllText(Slot));
        File.SetAttributes(Slot, FileAttributes.ReadOnly);
        try { Assert.Null(RunRequest.Take(Slot)); }
        finally { File.SetAttributes(Slot, FileAttributes.Normal); }
        Assert.Equal(Request("first"), RunRequest.Take(Slot));
        Assert.Null(RunRequest.Take(Slot));
        Assert.Empty(Directory.EnumerateFiles(_directory));
    }

    [Fact]
    public void Publish_notifies_after_the_complete_payload_is_visible_and_rejects_invalid_input()
    {
        int notifications = 0;
        Assert.True(RunRequest.Write(Request("action"), Slot, () =>
        {
            notifications++;
            Assert.Equal(Request("action"), RunRequest.Take(Slot));
        }, TimeSpan.Zero));
        Assert.Equal(1, notifications);
        Assert.False(RunRequest.Write(new() { Identifier = "" }, Slot, () => Assert.Fail("invalid requests must not notify"), TimeSpan.Zero));
        Assert.Empty(Directory.EnumerateFiles(_directory));
    }

    [Theory]
    [InlineData("legacy action name")]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"formatVersion\":99,\"identifier\":\"x\"}")]
    [InlineData("{\"identifier\":\"x\",\"unknown\":true}")]
    [InlineData("{\"identifier\":\"x\",\"inputParameter\":\"a\\nb\"}")]
    public void Malformed_payloads_are_consumed_reported_and_cannot_block_the_next_sender(string json)
    {
        File.WriteAllText(Slot, json);
        Assert.Throws<InvalidDataException>(() => RunRequest.Take(Slot));
        Assert.Null(RunRequest.Take(Slot));
        Assert.True(RunRequest.Write(Request("next"), Slot, () => { }, TimeSpan.Zero));
        Assert.Equal(Request("next"), RunRequest.Take(Slot));
    }
}
