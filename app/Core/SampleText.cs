using System.Globalization;
using Clockwork.I18n;

namespace Clockwork.Core;

// Only unchanged built-in reminder messages follow the UI language. Action definitions and
// private bodies are user data, so language changes must not rewrite them.
public static class SampleText
{
    internal static IEnumerable<string> BuiltInKeys()
        => ["Smp_RemWater", "Smp_RemWrapUp", "Smp_RemBills", "Smp_RemSleep"];

    // 「任一语言的出厂文本 → 键」。与当前界面语言无关，所以建一次就够。
    private static Dictionary<string, string>? _index;

    private static Dictionary<string, string> Index()
    {
        if (_index != null) return _index;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (_, code) in Languages.All)
        {
            CultureInfo ci;
            try { ci = CultureInfo.GetCultureInfo(code); } catch { continue; }
            foreach (var key in BuiltInKeys())
            {
                string? text;
                try { text = Strings.TryGet(key, ci); } catch { continue; }
                // 两门语言给了同一个键同一段字（中文源与 zh-CN 就是同一份），后写的覆盖先写的，
                // 键是一样的，覆盖无害。两**个不同的键**撞成同一段字也不会出事：
                // 换出来的是其中一段出厂字，而出厂字之间本来就该是同一个意思。
                if (!string.IsNullOrEmpty(text)) map[text!] = key;
            }
        }
        _index = map;
        return map;
    }

    /// <summary>把配置里「还一模一样的出厂文本」换成当前语言的那一份。返回是否改动了什么。</summary>
    ///
    /// 必须在界面语言定下来之后调用（当前文化 = 界面语言），否则换出来的是旧语言的那一份。
    public static bool Relocalize(RootConfig cfg)
    {
        var index = Index();
        bool changed = false;

        foreach (var r in cfg.Reminders ?? new List<Reminder>())
        {
            if (r == null) continue;
            if (Swap(r.Message, index, out var message)) { r.Message = message; changed = true; }
        }
        return changed;
    }

    // 认出出厂字就换成当前语言的那一份；认不出（用户自己写的、或者本来就是当前语言的）就不动。
    private static bool Swap(string? stored, Dictionary<string, string> index, out string next)
    {
        next = stored ?? "";
        if (string.IsNullOrEmpty(stored)) return false;
        if (!index.TryGetValue(stored, out var key)) return false;
        string? want;
        try { want = Strings.TryGet(key); } catch { return false; }
        // 这一门没有这条文案（翻译缺了）就别动 —— 换成键名本身是更糟的结果。
        if (string.IsNullOrEmpty(want) || want == stored) return false;
        next = want!;
        return true;
    }
}
