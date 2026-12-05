using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionPanelGroup
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public string SceneId { get; set; } = "";
    public bool IsGlobal { get; set; }
    public override string ToString() => Name;
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ActionPanelLaunch
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Name { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Description { get; set; } = "";
    public StartProgramOperation Operation { get; set; } = new();
    public int AfterDelayMs { get; set; }

    internal void Validate(bool validateContent)
    {
        if (string.IsNullOrWhiteSpace(Id) || string.IsNullOrWhiteSpace(Name) || Operation == null || AfterDelayMs < 0
            || Icon == null || Icon.Length > 32767 || Icon.Any(char.IsControl) || Description == null)
            throw new InvalidDataException(Strings.Get("Input_Invalid"));
        if (validateContent) ActionLaunch.Request(Operation);
    }

    internal ActionDefinition BuildAction()
    {
        // Keep the existing run module's launch and failure behavior for a panel entry.
        var run = ActionLaunch.ProgramStep(Operation, Literal, ActionRun.Key);
        run.Id = Id + "-run";
        run.Inputs["stopIfFail"].Value = "false";
        var program = new ActionProgram { Steps = [run] };
        if (AfterDelayMs > 0)
        {
            var delay = ActionModules.Create("sys:delay");
            delay.Id = Id + "-delay";
            delay.Inputs["delayMs"].Value = AfterDelayMs.ToString(CultureInfo.InvariantCulture);
            program.Steps.Add(delay);
        }
        return new() { Id = Id, Name = Name, Icon = Icon, Description = Description, Content = program };
    }

    private static string Literal(string value) => "$= " + JsonSerializer.Serialize(value);
}

public sealed record ActionPanelSelection(ActionPanelLocation Location, ActionDefinition Action, ActionLibraryDocument Document)
{
    internal int Slot { get; init; }
}
public sealed record ActionPanelGroupView(string Id, string Name, string ScopeId, string ScopeName, string ScopeDetail,
    IReadOnlyList<ActionPanelSelection> Locations, bool IsGlobal = false);

internal readonly record struct ActionPanelMove(string SourceGroupId, string LocationId, string TargetGroupId, string? TargetId, int? Slot = null);

public static class ActionPanelLayout
{
    // Bound the viewport extent that one persisted position can introduce.
    internal const int MaxSlot = 16383;

    internal static SortedDictionary<int, ActionPanelLocation> Cells(IEnumerable<ActionPanelLocation> locations)
    {
        var cells = new SortedDictionary<int, ActionPanelLocation>();
        var implicitTiles = new List<ActionPanelLocation>();
        int next = 0;
        foreach (var tile in locations)
        {
            if (tile.Slot is int slot)
            {
                cells.Add(slot, tile);
                next = Math.Max(next, slot + 1);
            }
            else implicitTiles.Add(tile);
        }
        // Existing catalogs keep list order, and newly appended tiles leave saved gaps intact.
        foreach (var tile in implicitTiles) cells.Add(next++, tile);
        return cells;
    }

    internal static bool MoveLocation(ActionLibraryDocument document, ActionPanelMove move)
    {
        var locations = document.PanelLocations;
        var tile = locations.Find(location => location.Id == move.LocationId && location.GroupId == move.SourceGroupId);
        var target = move.TargetId == null ? null
            : locations.Find(location => location.Id == move.TargetId && location.GroupId == move.TargetGroupId);
        if (tile == null || (move.TargetId != null && target == null)) return false;
        if (move.SourceGroupId != move.TargetGroupId)
        {
            var sourceGroup = document.PanelGroups.Find(group => group.Id == move.SourceGroupId);
            var targetGroup = document.PanelGroups.Find(group => group.Id == move.TargetGroupId);
            if ((sourceGroup?.IsGlobal == true) == (targetGroup?.IsGlobal == true)
                || !IsCommonOrGlobal(move.SourceGroupId, sourceGroup)
                || !IsCommonOrGlobal(move.TargetGroupId, targetGroup)) return false;
        }
        return MoveLocation(locations, tile, move.TargetGroupId, target, move.Slot);

        static bool IsCommonOrGlobal(string id, ActionPanelGroup? group) => id.Length == 0 || group?.SceneId == "";
    }

    internal static bool MoveLocation(List<ActionPanelLocation> locations, ActionPanelLocation tile,
        string groupId, ActionPanelLocation? anchor = null, int? slot = null)
    {
        if (!locations.Contains(tile) || ReferenceEquals(tile, anchor)
            || anchor != null && (anchor.GroupId != groupId || !locations.Contains(anchor))) return false;

        string sourceId = tile.GroupId;
        bool sameGroup = sourceId == groupId;
        var source = Cells(locations.Where(item => item.GroupId == sourceId));
        var destination = sameGroup ? source : Cells(locations.Where(item => item.GroupId == groupId));
        int from = source.First(pair => pair.Value == tile).Key;
        int to = slot ?? (anchor == null ? destination.Keys.DefaultIfEmpty(-1).Last() + 1
            : destination.First(pair => pair.Value == anchor).Key);
        if (to < 0 || (to > MaxSlot && slot != null) || (slot != null && destination.GetValueOrDefault(to) != anchor)
            || (sameGroup && anchor == null && slot == null && from == to - 1)) return false;

        if (sameGroup && anchor != null)
        {
            // Reorder occupied cells without filling existing gaps.
            int[] occupied = source.Keys.ToArray();
            var ordered = source.Values.ToList();
            ordered.Remove(tile);
            ordered.Insert(Array.IndexOf(occupied, to), tile);
            for (int i = 0; i < occupied.Length; i++) source[occupied[i]] = ordered[i];
        }
        else
        {
            int free = to;
            while (destination.ContainsKey(free)) free++;
            if (free > MaxSlot && (slot != null || destination.Values.Any(item => item.Slot.HasValue))) return false;
            for (int cell = free; cell > to; cell--) destination[cell] = destination[cell - 1];
            source.Remove(from);
            destination[to] = tile;
            if (!sameGroup && slot == null && tile.Slot == null && source.Values.All(item => item.Slot == null))
                source = Cells(source.Values);
        }

        WriteGroup(sourceId, source);
        if (!sameGroup) WriteGroup(groupId, destination);
        return true;

        void WriteGroup(string id, SortedDictionary<int, ActionPanelLocation> cells)
        {
            int index = locations.FindIndex(item => item.GroupId == id);
            locations.RemoveAll(item => item.GroupId == id);
            bool dense = cells.Keys.DefaultIfEmpty(-1).Last() + 1 == cells.Count;
            foreach (var (cell, item) in cells)
            {
                item.GroupId = id;
                item.Slot = dense ? null : cell;
            }
            locations.InsertRange(index < 0 ? locations.Count : index, cells.Values);
        }
    }

    public static string UsageKey(string locationId) => "action-location:" + locationId;
    public static string Title(ActionPanelSelection selection)
        => string.IsNullOrWhiteSpace(selection.Location.Label) ? selection.Action.Name : selection.Location.Label;

    public static IReadOnlyList<ActionPanelGroupView> Build(ActionLibraryDocument document, string? process)
    {
        var snapshot = ConfigStore.DeepClone(document); snapshot.Validate(validateContent: false);
        var active = ActiveScene(snapshot, process);
        var groups = snapshot.PanelGroups.Where(g => active.Length > 0 && g.SceneId == active)
            .Concat(snapshot.PanelGroups.Where(g => g.SceneId.Length == 0));
        var locations = snapshot.PanelLocations.ToLookup(p => p.GroupId);
        var views = groups.Select(BuildGroup).ToList();
        // Pinned tiles need a Common destination even when only the built-in group is available.
        if (locations.Contains("") || (views.Any(group => group.IsGlobal) && !views.Any(group => !group.IsGlobal && group.ScopeId == "")))
            views.Add(BuildGroup(null));
        return views;

        ActionPanelGroupView BuildGroup(ActionPanelGroup? group)
        {
            string id = group?.Id ?? "";
            string sceneId = group?.SceneId ?? "";
            string detail = PanelScopeLabel(snapshot, group);
            string label = snapshot.Scenes.FirstOrDefault(scene => scene.Id == sceneId)?.Name ?? detail;
            // A custom scene can share the name of the built-in Common scope.
            if (sceneId.Length > 0 && PanelLayout.SameCategory(label, Strings.Get("Panel_Common"))) label = detail;
            return new(id, group?.Name ?? Strings.Get("Flow_DefaultPanelGroup"), sceneId, label, detail,
                Cells(locations[id]).Select(pair => Select(snapshot, pair.Value) with { Slot = pair.Key }).ToArray(),
                group?.IsGlobal == true);
        }
    }

    public static ActionPanelSelection? Resolve(ActionLibraryDocument document, string locationId, string? process)
    {
        var snapshot = ConfigStore.DeepClone(document); snapshot.Validate(validateContent: false);
        var location = snapshot.PanelLocations.FirstOrDefault(p => p.Id == locationId && p.Enabled);
        if (location == null) return null;
        var scene = snapshot.PanelGroups.FirstOrDefault(g => g.Id == location.GroupId)?.SceneId ?? "";
        return scene.Length == 0 || scene == ActiveScene(snapshot, process) ? Select(snapshot, location) : null;
    }

    private static ActionPanelSelection Select(ActionLibraryDocument document, ActionPanelLocation location)
        => new(location, location.Resolve(document), document);
    private static string ActiveScene(ActionLibraryDocument document, string? process)
        => document.Scenes.FirstOrDefault(s => string.Equals(StepHelpers.ToProcessName(s.Process),
            StepHelpers.ToProcessName(process ?? ""), StringComparison.OrdinalIgnoreCase))?.Id ?? "";
    public static string SceneLabel(ActionLibraryDocument document, string sceneId)
    {
        var scene = document.Scenes.FirstOrDefault(s => s.Id == sceneId);
        return scene == null ? Strings.Get("Flow_GestureGlobal") : scene.Name + " (" + scene.Process + ")";
    }

    internal static string PanelScopeLabel(ActionLibraryDocument document, ActionPanelGroup? group)
        => group?.IsGlobal == true ? Strings.Get("Panel_Global")
            : string.IsNullOrEmpty(group?.SceneId) ? Strings.Get("Panel_Common") : SceneLabel(document, group.SceneId);

    public static void Validate(ActionLibraryDocument document)
    {
        if (document.PanelGroups == null) throw Invalid();
        var ids = new HashSet<string>(StringComparer.Ordinal) { "" };
        var scenes = document.Scenes.Select(s => s.Id).Append("").ToHashSet(StringComparer.Ordinal);
        foreach (var group in document.PanelGroups)
            if (group == null || string.IsNullOrWhiteSpace(group.Id) || !ids.Add(group.Id) || string.IsNullOrWhiteSpace(group.Name)
                || !scenes.Contains(group.SceneId) || (group.IsGlobal && group.SceneId.Length != 0)) throw Invalid();
        var slots = new HashSet<(string GroupId, int Slot)>();
        foreach (var location in document.PanelLocations)
            if (!ids.Contains(location.GroupId) || location.Label == null || location.InputParameter == null
                || location.InputParameter.IndexOfAny(['\r', '\n']) >= 0
                || location.Icon == null || location.Icon.Length > 32767 || location.Icon.Any(char.IsControl) || location.AfterDelayMs < 0
                || (location.DirectLaunch != null && (location.Icon.Length != 0 || location.AfterDelayMs != 0))
                || (location.Slot is int slot && (slot < 0 || slot > MaxSlot || !slots.Add((location.GroupId, slot))))) throw Invalid();
    }
    private static InvalidDataException Invalid() => new(Strings.Get("Input_Invalid") + " " + Strings.Get("Flow_PanelLocations"));
}
