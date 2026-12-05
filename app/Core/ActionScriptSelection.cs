using System.IO;
using System.Text.Json;
using Clockwork.I18n;

namespace Clockwork.Core;

public sealed record ActionSelectionTextRequest(int TimeoutMs, string Format);
public delegate string? ActionSelectionTextReader(ActionSelectionTextRequest request, Func<bool> cancelled, Func<bool> cleanupCancelled, Action<string> warn);
public sealed class ActionSelectionException(string code, string message, Exception? inner = null) : InvalidOperationException(message, inner)
{
    public string Code { get; } = code;
}
public sealed class ActionScriptSelection
{
    private readonly ActionScriptExecution _execution;
    private int _reads;
    private readonly object _quota = new();
    internal ActionScriptSelection(ActionScriptExecution execution) => _execution = execution;
    private T Call<T>(string member, Func<T> call)
    {
        string operation = "Selection." + member;
        try { return call(); }
        catch (ActionApiException error) when (error.OperationId == operation) { _execution.BeforeApi(true); throw; }
        catch (ActionScriptException error)
        { _execution.BeforeApi(true); throw _execution.ApiError(operation, error.Code, error.Message, error.Detail, error); }
        catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit)
        {
            _execution.BeforeApi(true);
            throw _execution.ApiError(operation, error is ActionSelectionException selection ? selection.Code : "SELECTION_FAILED", error.Message, inner: error);
        }
    }
    private void Admit()
    {
        _execution.BeforeApi(false);
        lock (_quota) { if (_reads >= 16) throw _execution.Error("LIMIT_EXCEEDED", ""); _reads++; }
    }
    public string? GetText(int timeoutMs = 500, string format = "text") => Call(nameof(GetText), () =>
    {
        Admit();
        if (timeoutMs is < 0 or > 2000 || format is not "text" and not "html" and not "rtf" and not "csv") throw _execution.Error("INVALID_ARGUMENT", "");
        var read = _execution.Host.ReadScriptSelectionText ?? throw _execution.Error("HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
        string? text = read(new(timeoutMs, format), _execution.ApiCancelled, _execution.CleanupCancelled, _execution.Warn);
        _execution.BeforeApi(false); return text;
    });
    public string[] GetFiles() => Call(nameof(GetFiles), () =>
    {
        Admit();
        try
        {
            string? raw = _execution.Host.RunContext?.InputParameter;
            if (!string.IsNullOrWhiteSpace(raw))
            {
                string[] paths;
                try { paths = raw.TrimStart().StartsWith('[')
                    ? JsonSerializer.Deserialize<string[]>(raw) ?? []
                    : [raw.Trim().Trim('"')]; }
                catch (JsonException) { paths = []; }
                if (paths.Length > 0 && paths.All(path => !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) && (File.Exists(path) || Directory.Exists(path))))
                {
                    _execution.BeforeApi(false); return paths.Take(256).ToArray();
                }
            }
            var select = _execution.Host.SelectFiles ?? throw _execution.Error("HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
            var result = select(new("getSelection", 200, "Default", "", 0), _execution.ApiCancelled);
            _execution.BeforeApi(false);
            if (!result.Success && result.ErrorCode != "INPUT_UNAVAILABLE" && (result.ErrorCode != null || result.Error != null))
                throw _execution.ApiError("Selection.GetFiles", result.ErrorCode ?? "SELECTION_FAILED", result.Error ?? Strings.Get("Flow_FileSelectionFailed"), inner: result.Cause);
            return result.Success ? ActionSelectedFiles.CheckedPaths(result.Files.Take(256), () => _execution.BeforeApi(false)) : [];
        }
        catch (ActionSelectionException error) when (error.Code == "INPUT_UNAVAILABLE") { _execution.BeforeApi(false); return []; }
    });
}
