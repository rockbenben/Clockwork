using Clockwork.Core;

namespace Clockwork.Engine;

internal static class ActionNotificationFiles
{
    internal const long ByteLimit = ActionInputFilesHost.ByteLimit;
    internal static ActionClipboardWriteRequest Prepare(ActionNotificationCommand command, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        if (command.Operation is not ("pastefile" or "pasteimage")) throw ActionModules.Invalid("clickAction");
        string path = ActionNotification.FilePath(command.Data);
        return ActionInputFilesHost.Prepare([path], command.Operation == "pasteimage", cancelled);
    }
}
