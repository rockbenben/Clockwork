using System.Text;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal static class ActionSelectionReader
{
    internal static SelectedTextResult Read(nint target, ActionSelectedTextRequest request, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native selected text requires an explicit test replacement");
        if (request.WithoutClipboard) return ActionSelectionUia.Read(target, cancelled);
        using var gate = ActionClipboardGate.Enter(cancelled);
        using var input = ActionSelectionText.CreateCopySession(target, cancelled);
        string format = request.Format switch { "UnicodeText" => "text", "Html" => "html", "Rtf" => "rtf", "CommaSeparatedValue" => "csv", _ => throw ActionModules.Invalid("format") };
        string? warning = null;
        var copied = ActionSelectionText.CopyResult(new(request.WaitMs, format), input, new SelectionTextClipboard(includeHtml: true), cancelled,
            cancelled, message => warning = message, () => Environment.TickCount64, ms => { Thread.Sleep(ms); return !cancelled(); }, restore: false);
        if (cancelled()) throw new OperationCanceledException();
        return Decode(request.Format, copied?.Buffer, warning);
    }
    internal static SelectedTextResult Decode(string format, ActionClipboardBuffer? buffer, string? error = null)
    {
        if (buffer == null) return new(false, "", error ?? Strings.Get("Flow_SelectionFailed"));
        string codec = format switch { "UnicodeText" => "utf-16", "Html" => "utf-8", _ => "default" };
        string text = ActionClipboardText.Decode(buffer.Data, ActionClipboardText.Decoder(codec, buffer.SystemCodePage));
        if (text.Length == 0) return new(false, "", Strings.Get("Flow_SelectionFailed"));
        string fragment = "", url = "";
        if (format == "Html")
        {
            var html = ActionClipboardHtml.Parse(text, buffer.Data); fragment = html.Fragment; url = html.SourceUrl;
        }
        else if (buffer.Html != null)
        {
            try { url = ActionClipboardHtml.ReadSourceUrl(ActionClipboardText.Decode(buffer.Html, ActionClipboardText.Decoder("utf-8", buffer.SystemCodePage))); }
            catch (Exception failure) when (failure is DecoderFallbackException or System.IO.InvalidDataException) { }
        }
        return new(true, text, CleanHtml: fragment, SourceUrl: url);
    }
}
