using FontAwesome.Sharp;

namespace Clockwork.Core;

internal sealed record ActionOverlay(string Icon, string? Tooltip, IconChar Glyph, IconFont Font, string? Color)
{
    public static ActionOverlay? Parse(string? icon, string? tooltip)
    {
        if (icon == null) return null;
        if (tooltip?.Length > 500) throw new ArgumentOutOfRangeException(nameof(tooltip));
        if (!icon.StartsWith("fa:", StringComparison.Ordinal)) throw new ArgumentException(nameof(icon));
        var parts = icon[3..].Split(':');
        if (parts.Length is < 1 or > 2 || parts.Length == 2 && !ActionButtonColor.IsValid(parts[1])) throw new ArgumentException(nameof(icon));
        string name = parts[0]; var font = IconFont.Auto; int separator = name.IndexOf('_');
        if (separator > 0)
        {
            if (!name[..separator].Any(char.IsLetter) || !Enum.TryParse(name[..separator], true, out font) || !Enum.IsDefined(font)) throw new ArgumentException(nameof(icon));
            name = name[(separator + 1)..];
        }
        if (name.Length == 0 || !name.Any(char.IsLetter) || !Enum.TryParse<IconChar>(name, true, out var glyph) || !Enum.IsDefined(glyph) || glyph == IconChar.None)
            throw new ArgumentException(nameof(icon));
        return new(icon, tooltip, glyph, font, parts.Length == 2 ? parts[1] : null);
    }
}
