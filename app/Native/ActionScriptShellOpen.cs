using System.Diagnostics;
using System.Runtime.InteropServices;
using Clockwork.I18n;

namespace Clockwork.Native;

internal static class ActionScriptShellOpen
{
    private static readonly Guid DispatchId = new("00020400-0000-0000-C000-000000000046");
    internal static void Open(ProcessStartInfo info)
    {
        using var desktop = ActionScriptProcessTokens.DesktopProcess.Acquire();
        ShellFileSelection.Run<object?>((check, begin) =>
        {
            void Current() { check(); desktop.Check(); }
            Current(); using var scope = new ShellComScope();
            var type = Type.GetTypeFromCLSID(new Guid("9BA05972-F6A8-11CF-A442-00A0C90A8F39")) ?? throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
            dynamic windows = scope.Own(Activator.CreateInstance(type)!);
            object? location = null, root = null; int handle;
            object dispatch = scope.Own((object)windows.FindWindowSW(ref location, ref root, 8, out handle, 1));
            var view = ShellFileSelection.ViewFromWindow(dispatch, scope, desktop.Window, Current, desktop: true, requireVisible: false)
                ?? throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
            Marshal.ThrowExceptionForHR(view.View.GetItemObject(0, DispatchId, out object background));
            dynamic folder = scope.Own(background); dynamic shell = scope.Own((object)folder.Application);
            Current(); begin(); Current();
            shell.ShellExecute(info.FileName, info.Arguments, info.WorkingDirectory, "open", (int)ActionScriptTokenLaunch.ShowWindow(info.WindowStyle));
            return null;
        }, () => false);
    }
}
