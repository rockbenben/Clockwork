using Clockwork.I18n;

namespace Clockwork.Core;

public sealed class ActionScriptFiles
{
    private readonly ActionScriptExecution _execution;
    internal ActionScriptFiles(ActionScriptExecution execution) => _execution = execution;
    private T Call<T>(string member, Func<T> call)
    {
        string operation = "Files." + member;
        try { return call(); }
        catch (ActionApiException error) when (error.OperationId == operation) { _execution.BeforeApi(true); throw; }
        catch (ActionScriptException error)
        { _execution.BeforeApi(true); throw _execution.ApiError(operation, error.Code, error.Message, error.Detail, error); }
        catch (Exception error) when (error is not ActionScriptStopped and not ActionScriptExit)
        { _execution.BeforeApi(true); throw _execution.ApiError(operation, "FILE_FAILED", error.Message, inner: error); }
    }
    public string? GetExplorerPath() => Call(nameof(GetExplorerPath), () =>
    {
        _execution.BeforeApi(false);
        var result = Execute(new("getPath", IncludeAll: false, IncludeDesktop: true), "Files.GetExplorerPath");
        return result.CurrentPath.Length == 0 ? null : result.CurrentPath;
    });
    public void SetExplorerPath(string directory, Win? window = null) => Call<object?>(nameof(SetExplorerPath), () =>
    {
        _execution.BeforeApi(false);
        long handle = window?.ExplorerHandle(_execution) ?? 0;
        string path;
        try { path = ActionExplorerPath.DirectoryPath(directory); }
        catch (Exception error) { throw _execution.Error("INVALID_ARGUMENT", error.Message, error); }
        Execute(new("setPath", path, handle, IncludeAll: false), "Files.SetExplorerPath"); return null;
    });
    private ActionExplorerPathResult Execute(ActionExplorerPathRequest request, string operation)
    {
        var execute = _execution.Host.ExplorerPath ?? throw _execution.Error("HOST_UNAVAILABLE", Strings.Get("Flow_OpUnavailable"));
        var result = execute(request, _execution.ApiCancelled); _execution.BeforeApi(false);
        if (!result.Success) throw _execution.ApiError(operation, result.ErrorCode ?? "FILE_FAILED", result.Error ?? Strings.Get("Flow_ExplorerFailed"), inner: result.Cause);
        return result;
    }
}
