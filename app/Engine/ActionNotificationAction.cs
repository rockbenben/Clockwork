using Clockwork.Core;
using Clockwork.I18n;
using System.IO;

namespace Clockwork.Engine;

internal static class ActionNotificationAction
{
    internal static void Execute(ActionNotificationRequest request, ActionNotificationCommand command, ActionLibraryDocument document,
        Action<string, ActionInvocation, string> run)
    {
        if (command.Operation != "action") throw ActionModules.Invalid("clickAction");
        var matches = command.FindTargets(document, request.SourceActionId);
        if (matches.Length != 1)
        {
            string identifier = command.TargetsSource ? request.SourceActionId : command.Action;
            throw new InvalidDataException(Strings.Lf(matches.Length == 0 ? "Flow_ActionMissing" : "Flow_ActionAmbiguous", identifier));
        }
        run(matches[0].Id, new(ActionEntrySource.Notification, request.SourceActionId), command.Data);
    }
}
