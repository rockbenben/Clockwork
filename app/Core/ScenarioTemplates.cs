using Clockwork.I18n;

namespace Clockwork.Core;

// Private content keeps scenario cancellation atomic with the reminder.
public static class ScenarioTemplates
{
    public sealed record Scenario(string Key, string Name, string Desc, ActionDefinition Action,
        string Time, string RecurType, bool ConfigureProgram = false, bool UseLibraryAction = false);

    public static (ActionDefinition Action, Reminder Reminder) Instantiate(Scenario scenario, DateTime? now = null)
    {
        var action = scenario.UseLibraryAction ? ConfigStore.DeepClone(scenario.Action) : ActionDefinitions.Fresh(scenario.Action);
        var reference = scenario.UseLibraryAction ? new ActionReminderReference { ActionId = action.Id }
            : new ActionReminderReference { Snapshot = action };
        var reminder = new Reminder { Trigger = "time", Time = scenario.Time, RecurType = scenario.RecurType,
            Message = action.Name, LibraryAction = reference };
        if (scenario.RecurType == "once") {
            var current = now ?? DateTime.Now;
            var due = current.Date + TimeSpan.ParseExact(scenario.Time, @"hh\:mm", System.Globalization.CultureInfo.InvariantCulture);
            reminder.OnceDate = ReminderEngine.DateKey(due > current ? due : due.AddDays(1));
        }
        return (action, reminder);
    }

    private static ActionProgramStep Step(string module, params (string Key, string Value)[] parameters)
    {
        var step = ActionModules.Create(module);
        foreach (var (key, value) in parameters) step.Inputs[key].Value = value;
        return step;
    }
    private static ActionProgram Body(params ActionProgramStep[] steps) => new() { Steps = steps.ToList() };
    private static ActionProgramStep SystemStep(string operation) => Step(ActionSystem.Key, ("operation", operation),
        ("allowUnattended", ActionSystem.RequiresUnattendedPermission(operation) ? "true" : "false"));
    private static ActionProgramStep Mute(bool mute) => Step(ActionAudio.Key, ("operation", "SetDeviceMute"), ("mute", mute ? "true" : "false"));

    internal static readonly (string Key, string Name, string Icon, string Description)[] PowerOptions = [
        ("shutdown", "Scn_Shutdown", "E7E8", "Scn_Power_Desc"), ("restart", "Scn_Restart", "E777", "Scn_Power_Desc"),
        ("sleep", "Scn_Sleep", "E708", "Scn_OneOff_Desc"), ("hibernate", "Scn_Hibernate", "E708", "Scn_Hibernate_Desc"),
        ("lockScreen", "Scn_LockScreen", "E72E", "Scn_OneOff_Desc"), ("monitorOff", "Scn_MonitorOff", "E7F4", "Scn_MonitorOff_Desc")
    ];

    public static List<Scenario> All()
    {
        var list = new List<Scenario>();
        void Add(string key, string name, string description, string icon, ActionContent content, string time, string recurrence, bool configure = false)
            => list.Add(new(key, Strings.Get(name), Strings.Get(description), new() { Name = Strings.Get(name), Icon = icon, Content = content }, time, recurrence, configure));
        foreach (var (key, name, icon, description) in PowerOptions)
            Add(key, name, description, icon, Body(SystemStep(key)), "23:00", "once");
        Add("mute", "Scn_Mute", "Scn_Mute_Desc", "E74F", Body(Mute(true)), "23:00", "once");
        Add("unmute", "Scn_Unmute", "Scn_Unmute_Desc", "E767", Body(Mute(false)), "09:00", "once");
        Add("openProgram", "Scn_OpenProgram", "Scn_OpenProgram_Desc", "E8A7", new StartProgramOperation(), "09:00", "once");
        Add("openSite", "Scn_OpenSite", "Scn_OpenSite_Desc", "E774", new UrlOperation(), "09:00", "daily");
        string command = "/c " + Strings.Get("Scn_CmdPlaceholder");
        Add("runCommand", "Scn_RunCommand", "Scn_RunCommand_Desc", "E756", new StartProgramOperation { Target = "cmd.exe", Arguments = command }, "09:00", "daily");
        Add("openThenRun", "Scn_OpenThenRun", "Scn_OpenThenRun_Desc", "E943", Body(
            Step(ActionRun.Key, ("path", Strings.Get("Scn_ProgPlaceholder")), ("activateWindowIfRunning", "true")),
            Step(ActionRun.Key, ("path", "cmd.exe"), ("arg", command))), "09:00", "daily", true);
        Add("closeProgram", "Scn_CloseProgram", "Scn_CloseProgram_Desc", "E8BB", CloseProgram(), "23:00", "once", true);
        Add("meetingMode", "Scn_MeetingMode", "Scn_MeetingMode_Desc", "E716", new ActionTemplateCall { Key = "meeting" }, "09:00", "daily");
        return list;
    }

    internal static ActionProgram MeetingProgram()
    {
        var microphone = Step(ActionAudio.Key, ("operation", "GetInputDefaultDevice")); microphone.Outputs["deviceId"] = "microphone";
        var muteMicrophone = Mute(true); muteMicrophone.Inputs["id"].Variable = "microphone";
        var meeting = Body(microphone, muteMicrophone, SystemStep("notificationsOff"), SystemStep("showDesktop"), Mute(false),
            Step(ActionAudio.Key, ("operation", "SetDeviceVolume"), ("volume", "0.7")));
        meeting.Variables.Add(new() { Name = "microphone", Type = ActionValueType.Text });
        return meeting;
    }

    private static ActionProgram CloseProgram()
    {
        // An unconfigured process must never become an unfiltered close-all request.
        var guard = Step("sys:if", ("condition", "$= !string.IsNullOrWhiteSpace({process})"));
        var missing = Step("sys:stop", ("isError", "true"), ("return", Strings.Get("Val_TargetRequired"))); guard.Else.Add(missing);
        var windows = Step(ActionWindowInformation.Key, ("which", "top_windows"), ("onlyVisible", "1"), ("requireTitle", "false"));
        windows.Inputs["procIdOrName"].Variable = "process"; windows.Outputs["topLevelWindows"] = "windows";
        var each = Step(ActionEach.Key, ("input", "$= {windows}.Keys.ToList()")); each.Outputs["item"] = "window";
        var close = Step(ActionWindowOperations.Key, ("type", "close")); close.Inputs["hWnd"].Variable = "window"; each.Then.Add(close);
        guard.Then.AddRange([windows, each]);
        return new() { Variables = [new() { Name = "process", Type = ActionValueType.Text },
            new() { Name = "windows", Type = ActionValueType.Dictionary, DefaultValue = "{}" }, new() { Name = "window", Type = ActionValueType.Any }], Steps = [guard] };
    }
}
