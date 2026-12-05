using System.Diagnostics;
using System.IO;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal static class ActionNotificationLaunch
{
    internal static ProcessStartInfo Prepare(string operation, string value, string executable, Func<string,bool> exists)
    {
        if (operation is not ("open" or "run") || string.IsNullOrWhiteSpace(value) || value.IndexOfAny(['\r','\n','\0']) >= 0)
            throw ActionModules.Invalid("clickAction");
        string text = Environment.ExpandEnvironmentVariables(value.Trim()), target = text, arguments = "";
        if (string.IsNullOrWhiteSpace(text)) throw ActionModules.Invalid("clickAction");
        if (operation == "run")
        {
            if (text[0] == '"')
            {
                int end = text.IndexOf('"', 1); if (end < 2) throw ActionModules.Invalid("clickAction");
                if (end + 1 < text.Length && !char.IsWhiteSpace(text[end + 1])) throw ActionModules.Invalid("clickAction");
                target = text[1..end]; arguments = text[(end+1)..].TrimStart();
            }
            else if (!exists(text))
            {
                int end = text.IndexOfAny([' ', '\t']);
                if (end > 0) { target = text[..end]; arguments = text[(end+1)..].TrimStart(); }
            }
        }
        if (target.Contains('"')) throw ActionModules.Invalid("clickAction");
        if (LaunchTarget.IsSelfTarget(target,[executable]) || string.Equals(target,Path.GetFileName(executable),StringComparison.OrdinalIgnoreCase)
            || string.Equals(target,Path.GetFileNameWithoutExtension(executable),StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException(Strings.Lf("Warn_SelfSkip",target));
        return new(target) { Arguments=arguments, UseShellExecute=true, WorkingDirectory=Path.GetDirectoryName(executable)! };
    }
    internal static void Execute(ActionNotificationCommand command)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("Notification commands require an explicit test replacement.");
        var info = Prepare(command.Operation, command.Data, Environment.ProcessPath!, p=>File.Exists(p)||Directory.Exists(p));
        using var process = Process.Start(info);
    }
}
