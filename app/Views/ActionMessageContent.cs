using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using FontAwesome.Sharp;
using Brush = System.Windows.Media.Brush;
using ColorConverter = System.Windows.Media.ColorConverter;
using FontFamily = System.Windows.Media.FontFamily;
using FlowDirection = System.Windows.FlowDirection;
using Control = System.Windows.Controls.Control;

namespace Clockwork.Views;

internal static class ActionMessageContent
{
    internal static FlowDocument Markdown(string text)
    {
        // MdXaml otherwise downloads image URLs during parsing. Keep rendering offline, including reference images.
        string marker;
        do { marker = "CWBANG" + Guid.NewGuid().ToString("N") + "END"; } while (text.Contains(marker, StringComparison.Ordinal));
        var markdown = new MdXaml.Markdown { HyperlinkCommand = null, DisabledContextMenu = true };
        Style Heading(double size)
        {
            var style = new Style(typeof(Paragraph));
            style.Setters.Add(new Setter(TextElement.FontSizeProperty, size));
            style.Setters.Add(new Setter(TextElement.FontWeightProperty, FontWeights.Bold)); return style;
        }
        markdown.Heading1Style = Heading(24); markdown.Heading2Style = Heading(21); markdown.Heading3Style = Heading(18);
        markdown.Heading4Style = Heading(16); markdown.Heading5Style = Heading(14); markdown.Heading6Style = Heading(13);
        var document = markdown.Transform(text.Replace("!", marker, StringComparison.Ordinal));
        var pending = new Stack<DependencyObject>(); pending.Push(document);
        while (pending.TryPop(out var item))
        {
            if (item is Run run) run.Text = run.Text.Replace(marker, "!", StringComparison.Ordinal);
            else if (item is TextBlock block) block.Text = block.Text.Replace(marker, "!", StringComparison.Ordinal);
            else if (item is ICSharpCode.AvalonEdit.TextEditor code)
            {
                code.Text = code.Text.Replace(marker, "!", StringComparison.Ordinal);
                code.FlowDirection = FlowDirection.LeftToRight;
                // The upstream code palette assumes white; help must stay legible in either application theme.
                code.SyntaxHighlighting = null;
                code.SetResourceReference(Control.BackgroundProperty, "BrushSlate");
                code.SetResourceReference(Control.ForegroundProperty, "BrushPaper");
                code.SetResourceReference(Control.FontFamilyProperty, "FontMono");
            }
            foreach (object child in LogicalTreeHelper.GetChildren(item)) if (child is DependencyObject dependency) pending.Push(dependency);
        }
        return document;
    }
    internal static FrameworkElement? Icon(string definition, double size, Brush foreground)
    {
        if (definition is "" or "None") return null;
        string? stock = definition switch { "Information" => "CircleInfo", "Question" => "CircleQuestion", "Warning" => "TriangleExclamation", "Error" => "CircleXmark", _ => null };
        if (stock != null) return FontAwesome(stock, IconFont.Solid, size, foreground);
        if (definition.StartsWith("fa:", StringComparison.Ordinal))
        {
            var parts = definition[3..].Split(':');
            string name = parts[0]; int underscore = name.IndexOf('_');
            var font = name.StartsWith("Brands_", StringComparison.Ordinal) ? IconFont.Brands : IconFont.Solid;
            if (underscore >= 0) name = name[(underscore + 1)..];
            if (parts.Length > 1) foreground = Color(parts[1], foreground);
            return FontAwesome(name, font, size, foreground);
        }
        if (definition.StartsWith("text:", StringComparison.Ordinal))
        {
            var parts = definition[5..].Split(':', 3);
            return new TextBlock { Text = WebUtility.HtmlDecode(parts[0]), FontSize = size, MaxWidth = size * 2, TextTrimming = TextTrimming.CharacterEllipsis,
                Foreground = parts.Length > 1 ? Color(parts[1], foreground) : foreground,
                FontFamily = parts.Length > 2 && parts[2].Length > 0 ? new FontFamily(parts[2]) : new FontFamily("Segoe UI"), FlowDirection = FlowDirection.LeftToRight };
        }
        foreach (string prefix in new[] { "icon:", "url:", "previmg:" })
            if (definition.StartsWith(prefix, StringComparison.Ordinal))
            {
                string path = definition[prefix.Length..];
                if (path.StartsWith(@"\\", StringComparison.Ordinal) || Uri.TryCreate(path, UriKind.Absolute, out var uri) && (!uri.IsFile || uri.IsUnc)) break;
                if (path.Length == 0 || !Path.IsPathFullyQualified(path)) break;
                return IconVisual.Make(new(Core.PanelIconKind.Image, path, Core.PanelGlyph.Group), size, foreground);
            }
        return new TextBlock { Text = "?", FontSize = size, Foreground = foreground, ToolTip = definition };
    }
    private static FrameworkElement FontAwesome(string name, IconFont font, double size, Brush foreground)
    {
        name = name switch { "InfoCircle" => "CircleInfo", "Times" => "Xmark", "Undo" => "RotateLeft", _ => name };
        if (!Enum.TryParse<IconChar>(name, true, out var icon) || !Enum.IsDefined(icon)) icon = IconChar.CircleQuestion;
        return new IconBlock { Icon = icon, IconFont = font, FontSize = size, Foreground = foreground, FlowDirection = FlowDirection.LeftToRight };
    }
    private static Brush Color(string value, Brush fallback)
    {
        try { return value.Length == 7 && value[0] == '#' ? new SolidColorBrush((System.Windows.Media.Color)ColorConverter.ConvertFromString(value)!) : fallback; }
        catch (FormatException) { return fallback; }
    }
}
