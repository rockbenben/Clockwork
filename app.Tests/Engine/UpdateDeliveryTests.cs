using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Clockwork.Engine;
using Xunit;

public class UpdateDeliveryTests
{
    private static string ArchitectureFolder => RuntimeInformation.ProcessArchitecture == Architecture.Arm64 ? "arm64" : "x64";
    private static string ArchiveName => $"Clockwork-v9.0.0-win-{ArchitectureFolder}.zip";

    private sealed class Feed : HttpMessageHandler
    {
        public byte[] Archive = Zip();
        public string? Tag = "v9.0.0";
        public Stream? ArchiveStream;
        public HttpStatusCode MetadataStatus = HttpStatusCode.OK;
        public HttpStatusCode AssetStatus = HttpStatusCode.OK;
        public int Downloads;
        public int Requests;
        public string SetupName = "Clockwork-v8.0.0-setup.exe";
        public static byte[] Zip()
        {
            using var data = new MemoryStream();
            using (var zip = new ZipArchive(data, ZipArchiveMode.Create, true))
            using (var writer = new StreamWriter(zip.CreateEntry("Clockwork.exe").Open())) writer.Write("complete executable");
            return data.ToArray();
        }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/latest"))
                return Task.FromResult(new HttpResponseMessage(MetadataStatus) { Content = new StringContent(JsonSerializer.Serialize(new
                {
                    tag_name = Tag, assets = new[]
                    {
                        new { name = ArchiveName, browser_download_url = "https://fixture.invalid/archive" },
                        new { name = SetupName, browser_download_url = "https://fixture.invalid/setup" },
                        new { name = "SHA256SUMS.txt", browser_download_url = "https://fixture.invalid/sums" }
                    }
                })) });
            if (path == "/archive")
            {
                Downloads++;
                return Task.FromResult(new HttpResponseMessage(AssetStatus)
                {
                    Content = ArchiveStream is { } stream ? new StreamContent(stream) : new ByteArrayContent(Archive)
                });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"{Convert.ToHexString(SHA256.HashData(Archive))}  {ArchiveName}\n")
            });
        }
    }

    [Theory]
    [InlineData("Clockwork-v9.0.0-setup.exe", UpdateStatus.SetupAvailable)]
    [InlineData("Clockwork-v8.0.0-setup.exe", UpdateStatus.SetupUnavailable)]
    public async Task Installed_check_reports_setup_and_fetches_only_release_metadata(string name, UpdateStatus expected)
    {
        using var feed = new Feed { SetupName = name };
        using var client = new HttpClient(feed);
        var root = Path.Combine(Path.GetTempPath(), "cw-setup-" + Guid.NewGuid().ToString("N"));

        var result = await UpdateChecker.RunAsync("1.0.0", client, client, root, installed: true);

        Assert.Equal(expected, result.Status);
        Assert.Equal(UpdateChecker.ReleasesUrl + "/tag/v9.0.0", result.Url);
        Assert.Null(result.ExePath);
        Assert.Equal(1, feed.Requests);
        Assert.False(Directory.Exists(root));
    }

    private sealed class StalledArchive : MemoryStream
    {
        public bool ReadStarted { get; private set; }

        public override Task CopyToAsync(Stream destination, int bufferSize, CancellationToken cancellationToken)
        {
            ReadStarted = true;
            return Task.Delay(Timeout.Infinite, cancellationToken);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("unknown")]
    [InlineData("v9999999999.0.0")]
    public async Task Invalid_release_version_reports_failure(string? tag)
    {
        using var feed = new Feed { Tag = tag };
        using var client = new HttpClient(feed);
        var root = Path.Combine(Path.GetTempPath(), "cw-update-invalid-" + Guid.NewGuid().ToString("N"));

        var result = await UpdateChecker.RunAsync("1.0.0", client, client, root);

        Assert.Equal(UpdateStatus.Failed, result.Status);
        Assert.Equal(0, feed.Downloads);
        Assert.False(Directory.Exists(root));
    }

    [Fact]
    public async Task Download_timeout_covers_the_body_and_allows_a_retry()
    {
        var root = Directory.CreateTempSubdirectory("cw-update-timeout-");
        try
        {
            using var archive = new StalledArchive();
            using var feed = new Feed { ArchiveStream = archive };
            using var metadata = new HttpClient(feed, disposeHandler: false);
            using var downloads = new HttpClient(feed, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(1) };
            using var deadline = new CancellationTokenSource();
            var transfer = UpdateChecker.RunAsync("1.0.0", metadata, downloads, root.FullName, deadline.Token);
            UpdateOutcome result;
            try { result = await transfer.WaitAsync(TimeSpan.FromSeconds(10)); }
            finally
            {
                deadline.Cancel();
                await transfer;
            }

            Assert.True(archive.ReadStarted);
            Assert.Equal(UpdateStatus.Failed, result.Status);
            Assert.Empty(root.GetDirectories(".staging-*"));

            feed.ArchiveStream = null;
            Assert.Equal(UpdateStatus.Ready, (await UpdateChecker.RunAsync("1.0.0", metadata, metadata, root.FullName)).Status);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task Partial_legacy_cache_is_replaced_and_concurrent_checks_share_one_complete_download()
    {
        var root = Path.Combine(Path.GetTempPath(), "cw-update-test-" + Guid.NewGuid().ToString("N"));
        var cache = Path.Combine(root, ArchitectureFolder, "9.0.0");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "Clockwork.exe"), "partial");
        try
        {
            using var feed = new Feed();
            using var client = new HttpClient(feed);
            var results = await Task.WhenAll(UpdateChecker.RunAsync("1.0.0", client, client, root), UpdateChecker.RunAsync("1.0.0", client, client, root));
            Assert.All(results, r => Assert.Equal(UpdateStatus.Ready, r.Status));
            Assert.Equal(1, feed.Downloads);
            Assert.Equal("complete executable", File.ReadAllText(results[0].ExePath!));
            File.WriteAllText(results[0].ExePath!, "damaged");
            Assert.Equal(UpdateStatus.Ready, (await UpdateChecker.RunAsync("1.0.0", client, client, root)).Status);
            Assert.Equal(2, feed.Downloads);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task Failed_extraction_cannot_be_reused_as_a_ready_cache()
    {
        var root = Path.Combine(Path.GetTempPath(), "cw-update-bad-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var feed = new Feed { Archive = Encoding.UTF8.GetBytes("invalid ZIP") };
            using var client = new HttpClient(feed);
            Assert.Equal(UpdateStatus.Failed, (await UpdateChecker.RunAsync("1.0.0", client, client, root)).Status);
            Assert.False(Directory.Exists(Path.Combine(root, ArchitectureFolder, "9.0.0")));
            feed.Archive = Feed.Zip();
            Assert.Equal(UpdateStatus.Ready, (await UpdateChecker.RunAsync("1.0.0", client, client, root)).Status);
            Assert.Empty(Directory.GetDirectories(root, ".staging-*"));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true, UpdateStatus.UpToDate)]
    [InlineData(false, UpdateStatus.Failed)]
    public async Task Only_metadata_404_means_no_release(bool metadata, UpdateStatus expected)
    {
        var root = Path.Combine(Path.GetTempPath(), "cw-update-404-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var feed = new Feed { MetadataStatus = metadata ? HttpStatusCode.NotFound : HttpStatusCode.OK, AssetStatus = HttpStatusCode.NotFound };
            using var client = new HttpClient(feed);
            Assert.Equal(expected, (await UpdateChecker.RunAsync("1.0.0", client, client, root)).Status);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
