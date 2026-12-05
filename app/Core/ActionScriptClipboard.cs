using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed class ActionScriptClipboard
{
    private readonly ActionScriptExecution _execution;
    private readonly object _quota = new();
    private int _operations, _writes;
    private const int TextLimit = 1024 * 1024;
    internal ActionScriptClipboard(ActionScriptExecution execution) => _execution = execution;
    private static string Unavailable(string member) => Strings.Get(member is nameof(SetText) or nameof(SetHtml) or nameof(SetFiles)
        or nameof(SetImage) or nameof(Set) or nameof(Clear) ? "Flow_ClipboardWriteUnavailable" : "Flow_ClipboardUnavailable");
    private T Call<T>(string member, Func<T> call)
    {
        string operation = "Clipboard." + member;
        try { return call(); }
        catch (ActionScriptException error)
        {
            // Check bounded cleanup without repeating a capability denial such as WaitForChange.
            _execution.BeforeApi(true);
            bool unreadableImage = member == nameof(GetImage) && error.Code == "INVALID_ARGUMENT";
            throw _execution.ApiError(operation, unreadableImage ? "CLIPBOARD_UNAVAILABLE" : error.Code,
                unreadableImage ? Unavailable(member) : error.Message, error.Detail, error);
        }
        catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit)
        {
            _execution.BeforeApi(true);
            var missing = member == nameof(SetFiles) ? error as FileNotFoundException : null;
            throw _execution.ApiError(operation, missing != null ? "FILE_NOT_FOUND" : "CLIPBOARD_UNAVAILABLE",
                missing != null ? error.Message : Unavailable(member), missing?.FileName, error);
        }
    }
    private void Call(string member, Action call) => Call<object?>(member, () => { call(); return null; });
    private ActionScriptException Limit() => _execution.Error("CLIPBOARD_LIMIT_EXCEEDED", Strings.Get("Script_LimitExceeded"));
    private void Admit(bool write = false, bool cleanup = true)
    {
        _execution.BeforeApi(cleanup);
        lock (_quota)
        {
            if (_operations >= 64) throw Limit();
            _operations++;
            if (write) { if (_writes >= 32) throw Limit(); _writes++; }
        }
    }
    private void Text(string value)
    {
        if (value == null || value.Contains('\0')) throw _execution.Error("INVALID_ARGUMENT", "");
        if (Encoding.UTF8.GetByteCount(value) > TextLimit) throw Limit();
    }
    private void Format(string format)
    {
        if (string.IsNullOrWhiteSpace(format) || format.Length > 255 || format.Contains('\0')) throw _execution.Error("INVALID_ARGUMENT", "");
    }
    private T Retry<T>(Func<T> call)
    {
        long start = _execution.Host.MonotonicMilliseconds();
        while (true)
        {
            _execution.BeforeApi(true);
            try { return call(); }
            catch (Exception error) when (error is Win32Exception or ExternalException)
            {
                if (_execution.Host.MonotonicMilliseconds() - start >= 400) throw;
                // Clipboard APIs remain permitted in bounded stopped cleanup; ordinary Wait does not.
                _execution.ApiPause(10);
            }
        }
    }
    private string? Read(ActionClipboardRequest request)
    {
        var buffer = Retry(() => _execution.Host.ReadClipboard(request, _execution.ApiCancelled));
        _execution.BeforeApi(true); if (buffer == null) return null;
        string codec = request.Format switch { "UnicodeText" => "utf-16", "Html" or "Custom" => "utf-8", _ => "default" };
        string value = ActionClipboardText.Decode(buffer.Data, ActionClipboardText.Decoder(codec, buffer.SystemCodePage));
        if (request.Format == "Html") value = ActionClipboardHtml.Parse(value, buffer.Data).Fragment;
        Text(value); return value;
    }
    private void Write(ActionClipboardWriteRequest request)
    {
        // The existing writer retries before EmptyClipboard and owns the commit; never replay a partial write.
        _execution.Host.WriteClipboard(request, _execution.ApiCancelled);
        _execution.BeforeApi(true);
    }
    public string? GetText() => Call(nameof(GetText), () => { Admit(); return Read(new("UnicodeText")); });
    public string? GetHtml() => Call(nameof(GetHtml), () => { Admit(); return Read(new("Html")); });
    public Img? GetImage() => Call(nameof(GetImage), () =>
    {
        Admit();
        var data = Retry(() => _execution.Host.ReadClipboardImage(_execution.ApiCancelled));
        _execution.BeforeApi(true);
        return data == null ? null : _execution.Images.Decode(data);
    });
    public void SetImage(Img image) => Call(nameof(SetImage), () =>
    {
        Admit(true);
        if (image == null) throw _execution.Error("INVALID_ARGUMENT", "");
        Write(new("image", Image: _execution.Images.Source(image, cleanup: true)));
    });
    public string[] GetFiles() => Call(nameof(GetFiles), () =>
    {
        Admit();
        var buffer = Retry(() => _execution.Host.ReadClipboard(new("FileDrop"), _execution.ApiCancelled));
        _execution.BeforeApi(true);
        return buffer == null ? [] : ActionClipboardFiles.Decode(buffer, () => _execution.BeforeApi(true));
    });
    public string? Get(string format) => Call(nameof(Get), () =>
    {
        Admit(); Format(format);
        return Read(format switch { "rtf" => new("Rtf"), "csv" => new("CommaSeparatedValue"), _ => new("Custom", format) });
    });
    public void SetText(string text, bool noHistory = false) => Call(nameof(SetText), () =>
    {
        Admit(true); Text(text);
        Write(new(text.Length == 0 ? "clear" : "text", Text: text, HideInHistory: text.Length > 0 && noHistory));
    });
    public void SetHtml(string html, string? text = null) => Call(nameof(SetHtml), () =>
    {
        Admit(true); Text(html); if (text != null) Text(text);
        string fallback = text ?? ActionStringProcess.HtmlText(html); Text(fallback);
        Write(new("html", Text: fallback, Html: html));
    });
    public void SetFiles(IEnumerable<string> paths, bool cut = false) => Call(nameof(SetFiles), () =>
    {
        Admit(true);
        if (paths == null) throw _execution.Error("INVALID_ARGUMENT", "");
        var files = new List<string>(); long bytes = 24;
        foreach (string path in paths)
        {
            _execution.BeforeApi(true);
            if (files.Count >= ActionClipboardFiles.CountLimit) throw Limit();
            if (string.IsNullOrWhiteSpace(path) || path.Contains('\0')) throw _execution.Error("INVALID_ARGUMENT", "");
            string full;
            try { full = Path.GetFullPath(path, AppContext.BaseDirectory); }
            catch (ArgumentException error) { throw _execution.Error("INVALID_ARGUMENT", "", error); }
            if (!File.Exists(full) && !Directory.Exists(full)) throw new FileNotFoundException(null, full);
            bytes += (long)full.Length * 2 + 2;
            if (bytes > ActionClipboardFiles.ByteLimit) throw Limit();
            files.Add(full);
        }
        _execution.BeforeApi(true);
        Write(new("files", Files: files.ToArray(), Cut: cut));
    });
    public void Set(string format, object data) => Call(nameof(Set), () =>
    {
        Admit(true); Format(format);
        if (data is string text)
        {
            Text(text);
            var request = format switch {
                "text" => new ActionClipboardWriteRequest(text.Length == 0 ? "clear" : "text", Text: text),
                "html" => new("html", Text: ActionStringProcess.HtmlText(text), Html: text),
                "rtf" or "csv" => new(format, Text: text), _ => new("custom", Text: text, CustomFormat: format),
            };
            Write(request); return;
        }
        if (data is byte[] bytes && format is not "text" and not "html" and not "rtf" and not "csv")
        {
            // The target text limit is separate from this native-allocation guard for raw custom bytes.
            if (bytes.Length > 16 * TextLimit) throw Limit();
            Write(new("custom", CustomFormat: format, Bytes: bytes.ToArray())); return;
        }
        throw _execution.Error("INVALID_ARGUMENT", "");
    });
    public void Clear(bool history = false) => Call(nameof(Clear), () =>
    {
        Admit(true); Write(new("clear")); if (history) Write(new("clearHistory"));
    });
    public bool WaitForChange(int timeoutMs = 5000) => Call(nameof(WaitForChange), () =>
    {
        Admit(cleanup: false);
        if (timeoutMs is < 0 or > 3_600_000) throw _execution.Error("INVALID_ARGUMENT", "");
        long start = _execution.Host.MonotonicMilliseconds();
        uint initial = _execution.Host.ClipboardSnapshot().Sequence;
        if (initial == 0) throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable"));
        while (true)
        {
            _execution.BeforeApi(false);
            long elapsed = Math.Max(0, _execution.Host.MonotonicMilliseconds() - start);
            if (elapsed >= timeoutMs) return false;
            _execution.Wait((int)Math.Min(10, timeoutMs - elapsed));
            uint current = _execution.Host.ClipboardSnapshot().Sequence;
            if (current == 0) throw new InvalidOperationException(Strings.Get("Flow_ClipboardUnavailable"));
            if (current != initial) return true;
        }
    });
}
