using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Xunit;

// Update failures retain reason keys so diagnostics render in the selected language.
public class LocalizedReasonTests
{
    private static readonly Regex Han = new(@"[\u3400-\u4DBF\u4E00-\u9FFF\uF900-\uFAFF]", RegexOptions.Compiled);

    // 中性 resx 就是简体中文；zh-TW 与 ja 的译文里本来就该有汉字。
    private static readonly string[] HanLocales = { "zh-CN", "zh-TW", "ja" };

    private static string Render(string locale, string key, params object[] args)
    {
        var saved = CultureInfo.CurrentUICulture;
        try
        {
            Strings.ApplyCulture(locale);
            return args.Length == 0 ? Strings.Get(key) : Strings.Lf(key, args);
        }
        finally { Strings.ApplyCulture(saved.Name.Length == 0 ? "zh-CN" : saved.Name); }
    }

    private static IEnumerable<string> Locales() => Languages.All.Select(l => l.Code);

    // ---- 算术 ----

    public static IEnumerable<object[]> UpdateFailures()
        => Enum.GetValues<UpdateFail>().Where(f => f != UpdateFail.None).Select(f => new object[] { f });

    [Theory]
    [MemberData(nameof(UpdateFailures))]
    public void Every_update_failure_has_its_own_key(UpdateFail why)
    {
        var key = UpdateChecker.ReasonKey(why);
        Assert.NotNull(key);
        var others = Enum.GetValues<UpdateFail>().Where(o => o != why && o != UpdateFail.None)
            .Select(UpdateChecker.ReasonKey);
        Assert.DoesNotContain(key, others);
    }

    [Theory]
    [MemberData(nameof(UpdateFailures))]
    public void An_update_failure_says_itself_in_every_language(UpdateFail why)
    {
        var key = UpdateChecker.ReasonKey(why)!;
        foreach (var locale in Locales().Where(c => !HanLocales.Contains(c)))
        {
            var text = Render(locale, key, "SHA256SUMS.txt");
            Assert.False(string.IsNullOrWhiteSpace(text), $"{locale} 下 {key} 是空的");
            Assert.False(Han.IsMatch(text), $"{locale} 下 {key} 里混进了汉字：{text}");
            Assert.NotEqual(key, text);
        }
    }

    [Fact]
    public void A_result_that_did_not_fail_has_no_reason_to_translate()
        => Assert.Null(UpdateChecker.ReasonKey(UpdateFail.None));

    // ---- 生产者侧的形状 ----

    // 这两个文件只出**原因**：句子住在词典里。注释剥掉再扫，否则解释这件事的注释自己就会红。
    [Theory]
    [InlineData("app/Engine/UpdateChecker.cs")]
    public void The_producers_never_write_a_sentence_in_code(string relative)
    {
        var path = Path.Combine(Root(), relative);
        var code = string.Join("\n", File.ReadAllLines(path).Where(l =>
        {
            var t = l.TrimStart();
            return !t.StartsWith("//") && !t.StartsWith("*") && !t.StartsWith("/*");
        }));
        // 只问字符串字面量：标识符与数字里不会有汉字。
        foreach (Match m in Regex.Matches(code, "\"(?:[^\"\\\\]|\\\\.)*\""))
            Assert.False(Han.IsMatch(m.Value), $"{relative} 里写死了中文句子：{m.Value}");
    }

    private static string Root()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);
        return d!.FullName;
    }
}
