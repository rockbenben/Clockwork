using Clockwork.I18n;

namespace Clockwork.Core;

internal static class ActionAppWindow
{
    internal const string Key = "cw:findAppWindow";
    internal static readonly ActionModule Module = new(Key, "Flow_FindAppWindow",
        [new("processName", ActionValueType.Text, "Col_Process"), new("titleContains", ActionValueType.Text, "Flow_WindowTitleContains")],
        [new("hWnd", ActionValueType.Integer, "Flow_WindowHandle"), new("isForeground", ActionValueType.Boolean, "Flow_WindowForeground")]);

    internal static ActionWindowInfo? Find(string process, string title, ActionFlowHost host)
    {
        process = ActionWindowWait.ProcessFilter(process);
        title = title.Trim();
        if (process.Length == 0 && title.Length == 0)
            throw new InvalidOperationException(Strings.Get("Flow_WindowFilterRequired"));

        var request = new ActionWindowRequest("appeared", "query", 0, title, process, "", true, 0) { ForKeyboardInput = true };
        using var probe = (host.CreateWindowProbe ?? throw new InvalidOperationException(Strings.Get("Flow_WindowUnavailable")))(request);
        // One scan separates a missing window from a failed query. Only a missing window should trigger a launch.
        return probe.Check(host.IsCancelled).Windows.Where(window => ActionWindowWait.Matches(request, window))
            .OrderByDescending(window => window.Foreground).ThenByDescending(window => window.Visible).FirstOrDefault();
    }
}
