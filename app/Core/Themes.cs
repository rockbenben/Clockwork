namespace Clockwork.Core;

// Each palette includes the matching WPF UI theme and the semantic colors for shared brushes.
public static class Themes
{
    /// <summary>合法取值。顺序即设置页下拉的顺序。</summary>
    public static readonly string[] All = { "dark", "light", "system" };

    public static string Normalize(string? theme)
        => Array.IndexOf(All, theme ?? "") >= 0 ? theme! : "dark";

    /// <summary>把设置解析成「现在到底该用深色还是浅色」。</summary>
    //
    // 「系统此刻偏好浅色吗」由调用方传进来，本方法不自己去问——那一问要读注册表，
    // 而 Core 是纯逻辑（见 CONTRIBUTING 的目录表）。答案在 Native.SystemTheme.PrefersLight()。
    //
    // 分开还有一个直接好处：这个判据变得**测得动**。如果由它自己读注册表，用例只能把
    // 「系统偏好」和 IsDark 的结果互相比较——把极性写反，等式两边一起翻，用例照旧绿，
    // 等于什么都没守。
    public static bool IsDark(string? theme, bool systemPrefersLight) => Normalize(theme) switch
    {
        "light" => false,
        "system" => !systemPrefersLight,
        _ => true,
    };
}
