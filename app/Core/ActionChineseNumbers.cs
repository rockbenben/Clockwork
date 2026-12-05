using System.Globalization;
using System.Numerics;
using System.Text;

namespace Clockwork.Core;

internal static class ActionChineseNumbers
{
    private const string Digits = "零一二三四五六七八九";
    private const string MoneyDigits = "零壹贰叁肆伍陆柒捌玖";
    private static readonly string[] Sections = ["", "万", "亿", "兆", "京", "垓", "秭", "穰"];
    private static readonly Dictionary<char, char> Aliases = new()
    {
        ['〇'] = '零', ['壹'] = '一', ['贰'] = '二', ['貳'] = '二', ['两'] = '二', ['兩'] = '二', ['叁'] = '三', ['參'] = '三',
        ['肆'] = '四', ['伍'] = '五', ['陆'] = '六', ['陸'] = '六', ['柒'] = '七', ['捌'] = '八', ['玖'] = '九',
        ['拾'] = '十', ['佰'] = '百', ['仟'] = '千', ['萬'] = '万', ['億'] = '亿', ['點'] = '点', ['負'] = '负',
    };

    private static decimal Number(string text)
    {
        text = text.Trim();
        // NumberStyles alone accepts misplaced grouping separators; reject ambiguous input rather than silently changing its value.
        var parts = text.TrimStart('+', '-').Split('.');
        if (parts.Length > 2 || parts[0].Length == 0 || parts.Any(p => p.Length == 0)) throw new FormatException("data");
        var groups = parts[0].Split(',');
        if (groups.Length > 1 && (groups[0].Length is < 1 or > 3 || groups.Skip(1).Any(g => g.Length != 3))) throw new FormatException("data");
        if (parts[0].Any(c => !char.IsAsciiDigit(c) && c != ',') || parts.Length == 2 && parts[1].Any(c => !char.IsAsciiDigit(c))) throw new FormatException("data");
        return decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);
    }

    public static string FromNumber(string text)
    {
        decimal value = Number(text);
        string normalized = Math.Abs(value).ToString("0.############################", CultureInfo.InvariantCulture);
        var parts = normalized.Split('.');
        string result = Integer(BigInteger.Parse(parts[0], CultureInfo.InvariantCulture), false);
        if (parts.Length == 2) result += "点" + string.Concat(parts[1].Select(c => Digits[c - '0']));
        return (value < 0 ? "负" : "") + result;
    }

    public static string Money(string text)
    {
        decimal number = Number(text);
        decimal value = Math.Round(Math.Abs(number), 2, MidpointRounding.AwayFromZero);
        var integer = new BigInteger(decimal.Truncate(value));
        int fraction = (int)((value - decimal.Truncate(value)) * 100);
        string result = Integer(integer, true) + "元";
        int jiao = fraction / 10, fen = fraction % 10;
        if (jiao > 0) result += MoneyDigits[jiao] + "角";
        if (fen > 0) result += (jiao == 0 && integer > 0 ? "零" : "") + MoneyDigits[fen] + "分";
        return (number < 0 && value != 0 ? "负" : "") + result;
    }

    private static string Integer(BigInteger number, bool money)
    {
        string digits = money ? MoneyDigits : Digits;
        string[] small = money ? ["", "拾", "佰", "仟"] : ["", "十", "百", "千"];
        if (number.IsZero) return digits[..1];
        var groups = new List<int>();
        while (number > 0) { groups.Add((int)(number % 10000)); number /= 10000; }
        if (groups.Count > Sections.Length) throw new OverflowException("data");
        var result = new StringBuilder(); bool zero = false;
        for (int g = groups.Count - 1; g >= 0; g--)
        {
            int value = groups[g];
            if (value == 0) { zero = result.Length > 0; continue; }
            if (result.Length > 0 && (zero || value < 1000)) result.Append(digits[0]);
            bool innerZero = false, started = false;
            for (int position = 3, divisor = 1000; position >= 0; position--, divisor /= 10)
            {
                int digit = value / divisor % 10;
                if (digit == 0) { if (value % divisor > 0 && started) innerZero = true; continue; }
                if (innerZero) result.Append(digits[0]);
                result.Append(digits[digit]).Append(small[position]); innerZero = false; started = true;
            }
            result.Append(Sections[g]); zero = false;
        }
        string text = result.ToString();
        return !money && text.StartsWith("一十", StringComparison.Ordinal) ? text[1..] : text;
    }

    public static string ToNumber(string text)
    {
        text = string.Concat(text.Trim().Select(c => Aliases.GetValueOrDefault(c, c)));
        bool negative = text.StartsWith('负'); if (negative) text = text[1..];
        var parts = text.Split('点');
        if (parts.Length > 2 || parts.Any(p => p.Length == 0)) throw new FormatException("data");
        string result = ParseInteger(parts[0], 0).ToString(CultureInfo.InvariantCulture);
        if (parts.Length == 2)
        {
            if (parts[1].Any(c => !Digits.Contains(c))) throw new FormatException("data");
            result += "." + string.Concat(parts[1].Select(c => Digits.IndexOf(c).ToString(CultureInfo.InvariantCulture)));
        }
        if (negative) result = "-" + result;
        _ = decimal.Parse(result, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture);
        return result;
    }

    private static BigInteger ParseInteger(string text, int depth)
    {
        if (depth > 16 || text.Length == 0) throw new FormatException("data");
        if (text.All(Digits.Contains)) return BigInteger.Parse(string.Concat(text.Select(c => Digits.IndexOf(c).ToString(CultureInfo.InvariantCulture))), CultureInfo.InvariantCulture);
        for (int i = Sections.Length - 1; i > 0; i--)
        {
            int index = text.LastIndexOf(Sections[i], StringComparison.Ordinal);
            if (index < 0) continue;
            var unit = BigInteger.Pow(10000, i);
            var left = index == 0 ? BigInteger.One : ParseInteger(text[..index], depth + 1);
            var right = index + 1 == text.Length ? BigInteger.Zero : ParseInteger(text[(index + 1)..], depth + 1);
            if (right >= unit) throw new FormatException("data");
            return left * unit + right;
        }
        int total = 0, digit = -1, previousUnit = 10000;
        foreach (char c in text)
        {
            int next = Digits.IndexOf(c);
            if (next >= 0)
            {
                if (digit > 0 && next > 0) throw new FormatException("data");
                digit = next; continue;
            }
            int unit = c switch { '十' => 10, '百' => 100, '千' => 1000, _ => 0 };
            if (unit == 0 || unit >= previousUnit) throw new FormatException("data");
            total += (digit < 0 ? 1 : digit) * unit; digit = -1; previousUnit = unit;
        }
        return total + Math.Max(0, digit);
    }
}
