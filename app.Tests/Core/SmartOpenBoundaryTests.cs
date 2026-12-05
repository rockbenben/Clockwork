using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class SmartOpenBoundaryTests
{
    [Fact]
    public void File_uris_decode_once_and_preserve_unc_paths()
    {
        Assert.Equal(new QuickOpenTarget(QuickOpenKind.Path, @"C:\folder\literal%20name.txt"), SmartOpen.Classify("file:///C:/folder/literal%2520name.txt"));
        Assert.Equal(new QuickOpenTarget(QuickOpenKind.Path, @"\\server\share\file name.txt"), SmartOpen.Classify("file://server/share/file%20name.txt"));
    }
    [Fact]
    public void Existence_of_an_exact_colon_path_prevents_suffix_stripping_and_environment_is_injected()
    {
        string? probed = null; var target = SmartOpen.Classify(@"%ROOT%\file.txt:42", value => value.Replace("%ROOT%", @"C:\example", StringComparison.Ordinal), value => { probed = value; return true; });
        Assert.Equal(@"C:\example\file.txt:42", probed); Assert.Equal(probed, target!.Target);
        target = SmartOpen.Classify(@"C:\example\file.txt:42", value => value, _ => false); Assert.Equal(@"C:\example\file.txt", target!.Target);
    }
    [Fact]
    public void Large_nested_wrappers_and_domain_candidates_do_not_require_quadratic_substrings_or_backtracking()
    {
        string text = new string('(', 100000) + "example.com" + new string(')', 100000);
        Assert.Equal(new QuickOpenTarget(QuickOpenKind.Url, "https://example.com"), SmartOpen.Classify(text, value => value, _ => throw new Exception("not a path")));
        Assert.Null(SmartOpen.Classify(new string('a', 262145), _ => throw new Exception("must reject first"), _ => false));
        Assert.Null(SmartOpen.Classify(new string('a', 100000) + ".unknownsuffix", value => value, _ => false));
    }
    [Fact]
    public void Normal_local_and_unc_paths_do_not_probe_the_filesystem_during_classification()
    {
        foreach (string path in new[] { @"C:\example\file.txt", @"\\server\share\file.txt" })
            Assert.Equal(new QuickOpenTarget(QuickOpenKind.Path, path), SmartOpen.Classify(path, value => value, _ => throw new Exception("not a suffix candidate")));
    }
}
