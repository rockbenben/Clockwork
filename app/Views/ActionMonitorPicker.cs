using System.Windows;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

internal static class ActionMonitorPicker
{
    internal static string? Prompt(Window owner)
    {
        using var source = ActionMonitorNative.Create(() => false);
        var devices = ActionMonitor.Select(source, new("listMonitors", "all", "", 0, 5, false));
        if (devices.Count == 0) throw new InvalidOperationException(Strings.Get("Flow_MonitorMissing"));
        var items = devices.Select((device, index) => new ActionSelectItem(index, device.Name + " · " + device.LogicalName, device.Id, device.Id)).ToArray();
        var request = new ActionSelectRequest("single", Strings.Get("Flow_MonitorPick"), "", items, [], "CenterScreen", "", "0", 0,
            false, false, "auto", "", "NO_CONTROL", true, false, true, false, [], 12, "", 16, "") { Owner = owner };
        var selected = ActionSelectWindow.Prompt(request, () => false, owner);
        return selected.Accepted && selected.Indices.Count == 1 ? devices[selected.Indices[0]].Id : null;
    }
}
