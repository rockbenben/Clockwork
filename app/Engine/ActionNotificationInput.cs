using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Engine;

internal static class ActionNotificationInput
{
    internal static void Execute(ActionNotificationCommand command, Func<IActionTextOutputSession>? create,
        Action<ActionClipboardWriteRequest, Func<bool>> write, Action<string, Func<bool>>? send,
        Func<int, bool> wait, Func<bool> cancelled, Func<ActionNotificationCommand, Func<bool>, ActionClipboardWriteRequest>? prepareClipboard = null)
    {
        if (cancelled()) throw new OperationCanceledException();
        var result = command.Operation switch {
            "paste" or "inputtext" => ActionOutputText.Execute(new(command.Data,
                command.Operation == "paste" ? "paste" : "input", 50, 10, 0, false, false), create, write, wait, cancelled),
            "sendkeys" => ActionSendKeys.Execute(command.Data, send, cancelled),
            "pastefile" or "pasteimage" => ActionOutputText.ExecuteClipboardPaste(
                () => (prepareClipboard ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")))(command, cancelled), create, write, wait, cancelled),
            _ => throw ActionModules.Invalid("clickAction"),
        };
        if (!result.Success) throw new InvalidOperationException(result.Error);
    }
}
