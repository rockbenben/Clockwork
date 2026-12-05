using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Clockwork.Core;

namespace Clockwork.Engine;

/// <summary>一次检查的结果。</summary>
public enum UpdateStatus
{
    /// <summary>没有更新的版本——没有可做的事。</summary>
    UpToDate,
    /// <summary>新版已经下载、核对、解压；<see cref="UpdateOutcome.ExePath"/> 是它在哪。</summary>
    Ready,
    SetupAvailable,
    SetupUnavailable,
    /// <summary>下载到的文件跟发布页公布的校验值对不上，已经丢弃，一个字节都没解压。</summary>
    VerifyFailed,
    /// <summary>检查本身没成：没网、超时、被限流，或者这次发布里没有我们要的文件。</summary>
    Failed,
}

/// <summary>检查更新失败的原因。**只有原因**：句子归词典，由 <see cref="ReasonKey"/> 挑键。
/// 中文句子要是从这里交出去，它会原样落进「检查更新失败：{0}」那个已经翻好的槽位里。</summary>
public enum UpdateFail { None, NoAsset, NoSums, SumsNoEntry, NoExe, Other }

/// <summary>检查更新的结果。</summary>
/// <param name="Status">发生了什么。</param>
/// <param name="Latest">查到的版本号（不带前导 v）。</param>
/// <param name="Current">正在跑的版本号。</param>
/// <param name="ExePath">解压出来的新程序，<paramref name="Status"/> 为
/// <see cref="UpdateStatus.Ready"/> 时有值。</param>
/// <param name="Url">发布页地址。</param>
/// <param name="Why">失败的原因，<see cref="UpdateStatus.Failed"/> 时才有意义。</param>
/// <param name="Detail">原因附带的那一段**机器数据**（异常原文、文件名），不是句子。</param>
public sealed record UpdateOutcome(UpdateStatus Status, string Latest, string Current,
                                   string? ExePath, string? Url,
                                   UpdateFail Why, string? Detail);

/// <summary>
/// Checks the latest stable GitHub release. Installed copies get Setup availability and a release page.
/// Portable copies download and verify the archive before staging the replacement executable.
/// </summary>
public static class UpdateChecker
{
    public const string RepoUrl = "https://github.com/rockbenben/Clockwork";
    public const string ReleasesUrl = "https://github.com/rockbenben/Clockwork/releases";
    private const string ApiUrl = "https://api.github.com/repos/rockbenben/Clockwork/releases/latest";
    private const string ChecksumsAsset = "SHA256SUMS.txt";

    /// <summary>新版本解压到哪儿：%LOCALAPPDATA%\Clockwork\Updates\&lt;架构&gt;\&lt;版本&gt;\。
    /// 每用户一份、且不在程序自己的目录里，所以程序被挪走或换掉都还在，
    /// 也不需要用户知道 exe 装在哪儿就能找到它。</summary>
    public static string UpdatesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clockwork", "Updates");

    // 单个共享实例：每次 new HttpClient 会另起 handler/socket、反复检查会在 TIME_WAIT 堆积。头信息固定、一次设好即可。
    // 元数据与校验值文件都很小，zip 不小——分成两个，免得慢网把小的请求也拖成长等。
    private static readonly HttpClient Http = CreateClient(TimeSpan.FromSeconds(12));
    private static readonly HttpClient Downloads = CreateClient(TimeSpan.FromMinutes(10));
    private static readonly SemaphoreSlim UpdateGate = new(1, 1);

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var h = new HttpClient { Timeout = timeout };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Clockwork-update-check");   // GitHub API 要求带 UA
        h.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return h;
    }

    /// <summary>
    /// Checks for an update using the running copy's distribution mode.
    /// </summary>
    public static Task<UpdateOutcome> RunAsync(string currentVersion, CancellationToken ct = default)
        // Cache hashing and ZIP extraction are synchronous disk work, even after the HTTP awaits.
        => Task.Run(() => RunAsync(currentVersion, Http, Downloads, UpdatesRoot, ct,
            installed: ConfigPath.IsInstalled(AppContext.BaseDirectory)));

    internal static async Task<UpdateOutcome> RunAsync(string currentVersion, HttpClient http, HttpClient downloads,
        string updatesRoot, CancellationToken ct = default, bool installed = false)
    {
        string url = ReleasesUrl;
        string tempDir = "";
        bool entered = false;
        try
        {
            await UpdateGate.WaitAsync(ct);
            entered = true;
            string json;
            try { json = await http.GetStringAsync(ApiUrl, ct); }
            catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            { return new(UpdateStatus.UpToDate, currentVersion, currentVersion, null, url, UpdateFail.None, null); }
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            // 草稿与预发布不是给正在跑正式版的人准备的。「latest」这个端点本来就不含草稿，
            // 这里仍写出来：我们要找的是「更新的正式版」，没做完的不算。
            if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True)
                return new(UpdateStatus.UpToDate, currentVersion, currentVersion, null, url, UpdateFail.None, null);
            if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True)
                return new(UpdateStatus.UpToDate, currentVersion, currentVersion, null, url, UpdateFail.None, null);

            string tag = root.TryGetProperty("tag_name", out var t) ? (t.GetString() ?? "") : "";
            url = root.TryGetProperty("html_url", out var h) ? (h.GetString() ?? ReleasesUrl) : ReleasesUrl;
            string latest = NormalizeVersion(tag);
            if (!System.Text.RegularExpressions.Regex.IsMatch(latest, @"^[0-9]+\.[0-9]+\.[0-9]+\z")
                || !Version.TryParse(latest, out _))
                throw new InvalidDataException("Invalid release version");
            if (CompareVersions(latest, NormalizeVersion(currentVersion)) <= 0)
                return new(UpdateStatus.UpToDate, latest, currentVersion, null, url, UpdateFail.None, null);

            var assets = ReadAssets(root);
            if (installed)
            {
                bool hasSetup = assets.Any(asset => string.Equals(asset.Name, $"Clockwork-v{latest}-setup.exe",
                    StringComparison.OrdinalIgnoreCase));
                var status = hasSetup ? UpdateStatus.SetupAvailable : UpdateStatus.SetupUnavailable;
                return new(status, latest, currentVersion, null, $"{ReleasesUrl}/tag/v{latest}", UpdateFail.None, null);
            }

            string? zipName = UpdateCheck.SelectSelfContainedAsset(assets.Select(a => a.Name));
            string? zipUrl = zipName is null ? null : assets.FirstOrDefault(a => a.Name == zipName).Url;
            string? sumsUrl = assets.FirstOrDefault(a => a.Name == ChecksumsAsset).Url;
            if (zipName != null && (zipName.Contains('/') || zipName.Contains('\\')))
                throw new InvalidDataException("Invalid asset file name");
            if (zipName is null || zipUrl is null)
                return new(UpdateStatus.Failed, latest, currentVersion, null, url, UpdateFail.NoAsset, null);
            if (sumsUrl is null)
                return new(UpdateStatus.Failed, latest, currentVersion, null, url, UpdateFail.NoSums, ChecksumsAsset);

            Directory.CreateDirectory(updatesRoot);
            string destDir = Path.Combine(updatesRoot, zipName.EndsWith("-win-arm64.zip", StringComparison.OrdinalIgnoreCase) ? "arm64" : "x64", latest);
            Directory.CreateDirectory(Path.GetDirectoryName(destDir)!);

            string? already = FindExecutable(destDir);
            string marker = Path.Combine(destDir, ".verified.sha256");
            if (already != null && File.Exists(marker)
                && UpdateCheck.MatchesChecksum(File.ReadAllText(marker).Trim(), UpdateCheck.ComputeSha256Hex(already)))
                return new(UpdateStatus.Ready, latest, currentVersion, already, url, UpdateFail.None, null);

            // 暂存目录与最终目录同卷，完整内容一次移动后才对外报告 Ready。
            tempDir = Path.Combine(updatesRoot, ".staging-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string zipPath = Path.Combine(tempDir, zipName);
            await DownloadFileAsync(downloads, zipUrl, zipPath, ct);

            string sums = await http.GetStringAsync(sumsUrl, ct);
            var checksums = UpdateCheck.ParseChecksums(sums);
            if (!checksums.TryGetValue(zipName, out var expected))
                return new(UpdateStatus.Failed, latest, currentVersion, null, url, UpdateFail.SumsNoEntry, zipName);
            if (!UpdateCheck.MatchesChecksum(expected, UpdateCheck.ComputeSha256Hex(zipPath)))
                return new(UpdateStatus.VerifyFailed, latest, currentVersion, null, url, UpdateFail.None, null);

            var extracted = Path.Combine(tempDir, "content");
            ZipFile.ExtractToDirectory(zipPath, extracted);
            string? exe = FindExecutable(extracted);
            if (exe is null)
                return new(UpdateStatus.Failed, latest, currentVersion, null, url, UpdateFail.NoExe, null);
            File.WriteAllText(Path.Combine(extracted, ".verified.sha256"), UpdateCheck.ComputeSha256Hex(exe));
            string previous = destDir + ".previous-" + Guid.NewGuid().ToString("N");
            bool moved = Directory.Exists(destDir);
            if (moved) Directory.Move(destDir, previous);
            try { Directory.Move(extracted, destDir); }
            catch
            {
                if (moved && !Directory.Exists(destDir)) Directory.Move(previous, destDir);
                throw;
            }
            // 旧缓存保留在旁边，便于用户恢复；它不再被识别成可用版本。
            return new(UpdateStatus.Ready, latest, currentVersion, Path.Combine(destDir, "Clockwork.exe"), url, UpdateFail.None, null);
        }
        catch (Exception ex)
        {
            // 无网络/超时/限流等：如实回错，UI 提示「检查失败」。
            return new(UpdateStatus.Failed, "", currentVersion, null, url, UpdateFail.Other, ex.Message);
        }
        finally
        {
            // 暂存副本不再参与缓存命中，无论成功或失败都尽力清理。
            if (entered) UpdateGate.Release();
            if (tempDir.Length > 0)
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }

    /// <summary>原因 → 词典键。没失败就是 null。</summary>
    // 不写 default：加一种原因忘了配句子，编译器报 CS8524（本仓库按 0 警告构建）。
    public static string? ReasonKey(UpdateFail why) => why switch
    {
        UpdateFail.None => null,
        UpdateFail.NoAsset => "Update_ErrNoAsset",
        UpdateFail.NoSums => "Update_ErrNoSums",
        UpdateFail.SumsNoEntry => "Update_ErrSumsNoEntry",
        UpdateFail.NoExe => "Update_ErrNoExe",
        // Other（异常原文当参数）与以后没配对的取值。
        _ => "Update_Failed",
    };

    private static List<(string Name, string Url)> ReadAssets(JsonElement root)
    {
        var assets = new List<(string, string)>();
        if (!root.TryGetProperty("assets", out var arr) || arr.ValueKind != JsonValueKind.Array) return assets;
        foreach (var a in arr.EnumerateArray())
        {
            string name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
            string url = a.TryGetProperty("browser_download_url", out var b) ? b.GetString() ?? "" : "";
            if (name.Length > 0 && url.Length > 0) assets.Add((name, url));
        }
        return assets;
    }

    private static async Task DownloadFileAsync(HttpClient client, string url, string path, CancellationToken ct)
    {
        // With streamed responses HttpClient.Timeout ends at the headers.
        using var transfer = CancellationTokenSource.CreateLinkedTokenSource(ct);
        transfer.CancelAfter(client.Timeout);
        using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, transfer.Token);
        resp.EnsureSuccessStatusCode();
        await using var src = await resp.Content.ReadAsStreamAsync(transfer.Token);
        await using var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        await src.CopyToAsync(dst, transfer.Token);
    }

    /// <summary>解压出来的新程序；没有就 null。</summary>
    private static string? FindExecutable(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        string executable = Path.Combine(dir, "Clockwork.exe");
        return File.Exists(executable) ? executable : null;
    }

    // 去掉前导 v/V。
    public static string NormalizeVersion(string? v)
    {
        v = (v ?? "").Trim();
        if (v.Length > 0 && (v[0] == 'v' || v[0] == 'V')) v = v.Substring(1);
        return v;
    }

    // 语义化比较：a>b 返回 >0、a<b 返回 <0、相等 0。按 . - + 分段，每段取前导数字，缺段按 0。
    public static int CompareVersions(string? a, string? b)
    {
        var pa = ParseParts(a); var pb = ParseParts(b);
        int n = Math.Max(pa.Length, pb.Length);
        for (int i = 0; i < n; i++)
        {
            int x = i < pa.Length ? pa[i] : 0;
            int y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    private static int[] ParseParts(string? v)
        => (v ?? "").Split('.', '-', '+')
            .Select(s => int.TryParse(new string(s.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0)
            .ToArray();
}
