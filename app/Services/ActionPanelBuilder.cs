using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;

namespace Clockwork.Services;

internal static class ActionPanelBuilder
{
    internal static PanelIconSpec IconFor(ActionPanelLocation location, ActionDefinition? action)
        => location.DirectLaunch is { } direct
            ? PanelIcon.Resolve(direct.Icon, "startProgram", direct.Operation.Target, direct.Operation.AlternativePath)
            : action == null ? PanelIcon.Resolve(location.Icon, "composite") : PanelIcon.ResolveWithOverride(action, location.Icon);

    public static IReadOnlyList<PanelTilePage> Build(Func<ActionLibraryDocument> catalog, string? process, nint target,
        Func<string, bool> recordClick, Action<ActionPanelSelection, nint> run,
        Action<string> edit, Action<string> remove, Action<string> add,
        IReadOnlyDictionary<string, PanelUsageStore.TileUsage> usage,
        Action<ActionPanelSelection, nint, string, bool>? runMenu = null,
        Action<ActionPanelSelection>? schedule = null, Func<string, ActionButtonState>? buttonState = null,
        Action<string>? showData = null, Action<string>? editDirectLocation = null)
        => ActionPanelLayout.Build(catalog(), process).Select(group => new PanelTilePage(group.Name,
            group.Locations.Select(selection =>
            {
                var location = selection.Location;
                var state = buttonState?.Invoke(selection.Action.Id);
                string title = ActionPanelLayout.Title(selection);
                string tip = title == selection.Action.Name ? title : title + Environment.NewLine + selection.Action.Name;
                if (usage.TryGetValue(ActionPanelLayout.UsageKey(location.Id), out var count)) tip += " · " + Strings.Lf("Panel_UsageCount", count.Clicks);
                tip += Environment.NewLine + group.ScopeDetail + " · " + group.Name;
                var direct = location.DirectLaunch;
                var icon = IconFor(location, selection.Action);
                return new PanelTile(title, icon, () =>
                {
                    // Resolve against one current catalog, keeping the panel's captured context and position identity.
                    var current = ActionPanelLayout.Resolve(catalog(), location.Id, process);
                    if (current != null && recordClick(ActionPanelLayout.UsageKey(location.Id))) run(current, target);
                }, location.Enabled, Search: string.Join(" ", selection.Action.Name, location.Label,
                    selection.Action.Description, group.Name, group.ScopeDetail,
                    direct?.Operation.Target ?? (selection.Action.Content switch { UrlOperation url => url.Url, LaunchOperation launch => launch.Target, _ => "" })),
                    OnSchedule: schedule == null ? null : () => {
                    var current = ActionPanelLayout.Resolve(catalog(), location.Id, process);
                    if (current != null) schedule(current);
                })
                {
                    Tip = tip,
                    Placement = (group.Id, location.Id),
                    Slot = selection.Slot,
                    ButtonState = state,
                    OnData = showData == null || direct != null || location.Template != null ? null : () => {
                        var current = catalog().PanelLocations.FirstOrDefault(position => position.Id == location.Id);
                        if (current is { DirectLaunch: null, Template: null }) showData(current.ActionId);
                    },
                    OnEdit = () => {
                        var current = catalog().PanelLocations.FirstOrDefault(position => position.Id == location.Id);
                        if (current is { DirectLaunch: not null } or { Template: not null }) editDirectLocation?.Invoke(current.Id);
                        else if (current != null) edit(current.ActionId);
                    },
                    OnDelete = () => {
                        if (catalog().PanelLocations.Any(position => position.Id == location.Id)) remove(location.Id);
                    },
                    ReadActionMenuItems = runMenu == null ? null : () => {
                        var document = catalog();
                        var position = document.PanelLocations.FirstOrDefault(item => item.Id == location.Id);
                        var action = position == null ? null : ActionTemplateCall.Expand(position.Resolve(document), document);
                        return action == null ? [] : ActionMenu.Compose(action, buttonState?.Invoke(action.Id)?.ContextMenu, (action.Content as ScriptOperation)?.Source);
                    },
                    OnDebugRun = runMenu == null ? null : () =>
                    {
                        var current = ActionPanelLayout.Resolve(catalog(), location.Id, process);
                        if (current != null && current.Location.Enabled && recordClick(ActionPanelLayout.UsageKey(location.Id)))
                            runMenu(current, target, current.Location.InputParameter, true);
                    },
                    OnActionMenuRun = runMenu == null ? null : (parameter, debug) =>
                    {
                        var current = ActionPanelLayout.Resolve(catalog(), location.Id, process);
                        if (current != null && current.Location.Enabled && recordClick(ActionPanelLayout.UsageKey(location.Id)))
                            runMenu(current, target, parameter, debug);
                    },
                };
            }).ToList(), () => add(group.Id), group.ScopeName, group.IsGlobal, group.ScopeId, group.ScopeDetail)
            { GroupId = group.Id }).ToList();
}
