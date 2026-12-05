using System.Diagnostics;
using System.IO;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal static class ActionSiteMapHost
{
    internal static ActionSiteMapReply Execute(ActionSiteMapRequest request, IReadOnlyList<SiteEntry> sites,
        Action<string, string, Func<bool>> open, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); var mapped = SiteMap.Resolve(sites, request.Url, cancelled); Check();
        if (!mapped.Ok) return new(false, mapped.Error == SiteMapError.NotFound ? mapped.Path : "", Error(mapped, request.Url));
        if (request.Mode != "none")
        {
            try { Check(); open(request.Mode, mapped.Path, cancelled); }
            catch (OperationCanceledException) when (cancelled()) { throw; }
            catch (Exception error) { Check(); return new(false, mapped.Path, Strings.Lf("Warn_SiteMapOpenFail", error.Message)); }
        }
        Check(); return new(true, mapped.Path);
    }
    internal static string Error(SiteMapResult result, string url) => result.Error switch {
        SiteMapError.NotAbsoluteUrl => string.IsNullOrWhiteSpace(url) ? Strings.Get("Warn_SiteMapNoUrl") : Strings.Lf("Warn_SiteMapBadUrl", StepHelpers.Ellipsis(url, 60)),
        SiteMapError.NoMatchingSite => Strings.Get("Warn_SiteMapNoMatch"),
        SiteMapError.BadSourceRoot => Strings.Lf("Warn_SiteMapBadRoot", result.SiteName),
        SiteMapError.InvalidRule => Strings.Lf("Warn_SiteMapRule", result.SiteName, result.RuleIndex),
        SiteMapError.InvalidPath => Strings.Get("Warn_SiteMapPath"),
        _ => Strings.Lf("Warn_SiteMapNotFound", StepHelpers.Ellipsis(result.Path, 80)),
    };
    internal static void Open(string mode, string path, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native source-file opening requires an explicit test replacement");
        if (cancelled()) throw new OperationCanceledException();
        if (mode == "reveal") {
            var info = PrepareReveal(path);
            if (cancelled()) throw new OperationCanceledException();
            using var process = Process.Start(info);
        } else if (mode == "open") {
            ActionLauncher.Create()(new(Directory.Exists(path) ? ActionLaunchKind.Folder : ActionLaunchKind.File, path), cancelled);
        } else throw ActionModules.Invalid("mode");
    }
    internal static ProcessStartInfo PrepareReveal(string path)
    {
        if (!Path.IsPathFullyQualified(path) || path.IndexOfAny(['\r', '\n', '\0', '"']) >= 0 || !File.Exists(path) && !Directory.Exists(path))
            throw new FileNotFoundException(Strings.Get("Input_Invalid"), path);
        return new("explorer.exe") { Arguments = "/select,\"" + Path.GetFullPath(path) + "\"", UseShellExecute = true };
    }
}
