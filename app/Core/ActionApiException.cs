namespace Clockwork.Core;

public readonly record struct ActionErrorCode(string Value)
{
    public static ActionErrorCode InvalidArgument { get; } = new("INVALID_ARGUMENT");
    public static ActionErrorCode HostUnavailable { get; } = new("HOST_UNAVAILABLE");
    public static ActionErrorCode HostFailed { get; } = new("HOST_FAILED");
    public static ActionErrorCode CapabilityDenied { get; } = new("CAPABILITY_DENIED");
    public static ActionErrorCode CallFailed { get; } = new("CALL_FAILED");
    public static ActionErrorCode CallDepthLimitExceeded { get; } = new("CALL_DEPTH_LIMIT_EXCEEDED");
    public static ActionErrorCode SubprogramNotFound { get; } = new("SUBPROGRAM_NOT_FOUND");
    public static ActionErrorCode LimitExceeded { get; } = new("LIMIT_EXCEEDED");
    public static ActionErrorCode CodecUnsupported { get; } = new("CODEC_UNSUPPORTED");
    public static ActionErrorCode CodecValueInvalid { get; } = new("CODEC_VALUE_INVALID");
    public static ActionErrorCode DialogLimitExceeded { get; } = new("DIALOG_LIMIT_EXCEEDED");
    public static ActionErrorCode ClipboardLimitExceeded { get; } = new("CLIPBOARD_LIMIT_EXCEEDED");
    public static ActionErrorCode ClipboardUnavailable { get; } = new("CLIPBOARD_UNAVAILABLE");
    public static ActionErrorCode FileNotFound { get; } = new("FILE_NOT_FOUND");
    public static ActionErrorCode ImageRefInvalid { get; } = new("IMAGE_REF_INVALID");
    public static ActionErrorCode ImageRefDisposed { get; } = new("IMAGE_REF_DISPOSED");
    public static ActionErrorCode ImageEncodeFailed { get; } = new("IMAGE_ENCODE_FAILED");
    public static ActionErrorCode SelectionFailed { get; } = new("SELECTION_FAILED");
    public static ActionErrorCode SelectionUnavailable { get; } = new("SELECTION_UNAVAILABLE");
    public static ActionErrorCode InputUnavailable { get; } = new("INPUT_UNAVAILABLE");
    public static ActionErrorCode InputMissing { get; } = new("INPUT_MISSING");
    public static ActionErrorCode FileFailed { get; } = new("FILE_FAILED");
    public static ActionErrorCode ExplorerNotFound { get; } = new("EXPLORER_NOT_FOUND");
    public static ActionErrorCode WindowRefInvalid { get; } = new("WINDOW_REF_INVALID");
    public static ActionErrorCode WindowNotFound { get; } = new("WINDOW_NOT_FOUND");
}

public sealed class ActionApiException : Exception
{
    public ActionErrorCode Code { get; }
    public string OperationId { get; }
    public string? Detail { get; }
    internal (int Line, int Column)? SourcePosition { get; set; }
    internal ActionApiException(string code, string operationId, string message, string? detail = null, Exception? inner = null)
        : base(message, inner) { Code = new(code); OperationId = operationId; Detail = detail; }
}
