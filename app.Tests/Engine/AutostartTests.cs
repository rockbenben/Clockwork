using System.ComponentModel;
using System.IO;
using System.Security.Principal;
using System.Xml.Linq;
using Clockwork.Core;
using Clockwork.Engine;

public class AutostartTests
{
    private const string Sid = "S-1-5-21-123-456-789-1001";
    private const string Exe = @"C:\便携工具\A & B\Clockwork.exe";
    private static StartupTarget Target(string path = Exe, string sid = Sid) =>
        ElevatedStartup.Target(ElevatedStartup.Options, path, sid);

    [Fact]
    public void Task_uses_the_current_accounts_interactive_login_and_portable_working_directory()
    {
        var target = Target();
        Assert.Equal($"Clockwork.Startup.{Sid}", target.TaskName);
        string xml = ElevatedStartup.TaskXml(target);
        Assert.True(ElevatedStartup.Matches(xml, target));
        Assert.False(ElevatedStartup.Matches(xml, Target(@"D:\移过位置\Clockwork.exe")));
        Assert.False(ElevatedStartup.Matches(xml, Target(sid: Sid + "0")));
        var root = XElement.Parse(xml);
        var ns = root.Name.Namespace;
        Assert.Equal("4", root.Descendants(ns + "Priority").Single().Value);
        Assert.Equal("PT3S", root.Descendants(ns + "Delay").Single().Value);
        Assert.Equal(Path.GetDirectoryName(Exe), root.Descendants(ns + "WorkingDirectory").Single().Value);
    }

    [Fact]
    public void Readback_accepts_account_names_and_omitted_defaults_but_rejects_disabled_tasks()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var target = Target(sid: identity.User!.Value);
        var root = XElement.Parse(ElevatedStartup.TaskXml(target));
        var ns = root.Name.Namespace;
        foreach (var user in root.Descendants(ns + "UserId")) user.Value = identity.Name;
        foreach (string field in new[] { "Enabled", "RunOnlyIfIdle", "RunOnlyIfNetworkAvailable" })
            root.Descendants(ns + field).Remove();
        Assert.True(ElevatedStartup.Matches(root.ToString(), target));
        root.Element(ns + "Settings")!.Add(new XElement(ns + "Enabled", false));
        Assert.False(ElevatedStartup.Matches(root.ToString(), target));
    }

    [Fact]
    public void Mutually_exclusive_modes_migrate_old_tasks_and_keep_other_users_tasks()
    {
        var target = Target();
        var store = new MemoryStore();
        store.Tasks[ElevatedStartup.LegacyTaskName] = LegacyXml(target);
        Assert.Equal(new StartupState(StartupMode.Administrator, true, true), ElevatedStartup.ReadState(target, store));
        ElevatedStartup.Apply(StartupOperation.Repair, target, store);
        Assert.Equal(target.TaskName, Assert.Single(store.Tasks).Key);
        Assert.Equal(new StartupState(StartupMode.Administrator, false, true), ElevatedStartup.ReadState(target, store));

        var other = LegacyXml(Target(sid: Sid + "0"));
        store.Tasks[ElevatedStartup.LegacyTaskName] = other;
        ElevatedStartup.Apply(StartupOperation.Plain, target, store);
        Assert.Equal(other, Assert.Single(store.Tasks).Value);
        Assert.Equal(ElevatedStartup.PlainShortcut(target), store.Shortcut);
        Assert.Equal(new StartupState(StartupMode.Plain, false, false), ElevatedStartup.ReadState(target, store));

        ElevatedStartup.Apply(StartupOperation.Uninstall, target, store);
        Assert.Equal(other, Assert.Single(store.Tasks).Value);
        Assert.Null(store.Shortcut);
        Assert.Equal(StartupOutcome.Unchanged, ElevatedStartup.Apply(StartupOperation.Uninstall, target, store).Outcome);
    }

    [Fact]
    public void Repair_retargets_moved_shortcut_and_restores_its_enabled_state()
    {
        var target = Target();
        var store = new MemoryStore
        {
            Shortcut = ElevatedStartup.PlainShortcut(Target(@"D:\旧位置\Clockwork.exe")),
            Approval = Convert.ToBase64String(StartupApproved.ApprovedBlob(false))
        };
        Assert.Equal(new StartupState(StartupMode.Plain, true, false), ElevatedStartup.ReadState(target, store));
        ElevatedStartup.Apply(StartupOperation.Plain, target, store);
        Assert.Equal(ElevatedStartup.PlainShortcut(target), store.Shortcut);
        Assert.Null(store.Approval);
        Assert.Equal(new StartupState(StartupMode.Plain, false, false), ElevatedStartup.ReadState(target, store));
    }

    [Fact]
    public void Partial_failure_restores_legacy_task_permissions_and_original_shortcut()
    {
        var target = Target();
        var store = new MemoryStore
        {
            Shortcut = ElevatedStartup.PlainShortcut(Target(@"D:\旧位置\Clockwork.exe")) with { FileContentsBase64 = "AQID" },
            Approval = Convert.ToBase64String(StartupApproved.ApprovedBlob(false)),
            FailAfterApprovalWrite = true
        };
        string legacy = LegacyXml(target);
        store.Tasks[ElevatedStartup.LegacyTaskName] = legacy;
        store.Permissions[ElevatedStartup.LegacyTaskName] = "original DACL";
        var originalShortcut = store.Shortcut;
        var originalApproval = store.Approval;

        var failure = Assert.Throws<IOException>(() => ElevatedStartup.Apply(StartupOperation.Plain, target, store));
        Assert.Contains("previous startup restored", failure.Message);
        Assert.Equal(legacy, Assert.Single(store.Tasks).Value);
        Assert.Equal("original DACL", Assert.Single(store.Permissions).Value);
        Assert.Equal(originalShortcut, store.Shortcut);
        Assert.Equal(originalApproval, store.Approval);
    }

    [Fact]
    public void Other_app_shortcut_and_inaccessible_task_are_not_overwritten()
    {
        var target = Target();
        var store = new MemoryStore { Shortcut = new(@"C:\Other.exe", "", @"C:\") };
        var original = store.Shortcut;
        Assert.Equal(StartupFailure.OwnershipConflict, ElevatedStartup.Classify(
            Assert.Throws<IOException>(() => ElevatedStartup.Apply(StartupOperation.Install, target, store))));
        Assert.Equal(original, store.Shortcut);
        Assert.Empty(store.Tasks);

        store.DenyTaskRead = true;
        Assert.Equal(StartupFailure.AccessDenied, ElevatedStartup.Classify(
            Assert.Throws<IOException>(() => ElevatedStartup.Apply(StartupOperation.Plain, target, store))));
        Assert.Equal(original, store.Shortcut);
    }

    [Fact]
    public void Uac_cancellation_and_timeout_do_not_replay_or_report_success()
    {
        var store = new MemoryStore();
        var target = Target();
        int attempts = 0;
        Assert.Equal(StartupOutcome.Cancelled, ElevatedStartup.Request(StartupOperation.Install, target,
            _ => throw new Win32Exception(1223), store).Outcome);
        Assert.Equal(StartupOutcome.Uncertain, ElevatedStartup.Request(StartupOperation.Install, target,
            _ => { attempts++; return null; }, store).Outcome);
        Assert.Equal(1, attempts);
        Assert.Empty(store.Tasks);
        Assert.Throws<UnauthorizedAccessException>(() =>
            ElevatedStartup.ParseHelper([ElevatedStartup.HelperSwitch, "install", Sid + "0"], Sid));
    }

    [Fact]
    public void Native_shortcut_round_trips_in_a_temporary_directory()
    {
        var temp = Directory.CreateTempSubdirectory("Clockwork-startup-test-");
        try
        {
            var path = Path.Combine(temp.FullName, "便携 A & B", "Clockwork.exe");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, []);
            var adapter = new StartupShortcutStore(temp.FullName);
            var link = ElevatedStartup.PlainShortcut(Target(path));
            adapter.Write("Clockwork", link);
            var snapshot = Assert.IsType<StartupShortcut>(adapter.Read("Clockwork"));
            Assert.Equal(link, snapshot with { FileContentsBase64 = null });
            File.Move(path, path + ".moved");
            Assert.Equal(snapshot, adapter.Read("Clockwork"));
            adapter.Write("Clockwork", null);
            Assert.Null(adapter.Read("Clockwork"));
            adapter.Write("Clockwork", snapshot);
            Assert.Equal(snapshot, adapter.Read("Clockwork"));
        }
        finally { temp.Delete(recursive: true); }
    }

    [Fact]
    public void Installed_uninstall_preserves_startup_owned_by_another_copy()
    {
        var installed = Target();
        var portable = Target(@"D:\portable\Clockwork.exe");
        var store = new MemoryStore { Shortcut = ElevatedStartup.PlainShortcut(portable) };
        Assert.Equal(StartupOutcome.Unchanged,
            ElevatedStartup.Apply(StartupOperation.UninstallInstalled, installed, store).Outcome);
        Assert.Equal(ElevatedStartup.PlainShortcut(portable), store.Shortcut);

        string task = ElevatedStartup.TaskXml(installed);
        store.Tasks[installed.TaskName] = task;
        var conflict = Assert.Throws<IOException>(() =>
            ElevatedStartup.Apply(StartupOperation.UninstallInstalled, installed, store));
        Assert.Equal(StartupFailure.OwnershipConflict, ElevatedStartup.Classify(conflict));
        Assert.Equal(task, store.Tasks[installed.TaskName]);

        store.Shortcut = null;
        Assert.Equal(StartupOutcome.Applied,
            ElevatedStartup.Apply(StartupOperation.UninstallInstalled, installed, store).Outcome);
        Assert.Empty(store.Tasks);
    }

    [Fact]
    public void Installed_uninstall_requests_elevation_only_for_its_own_legacy_task()
    {
        var installed = Target();
        var portable = Target(@"D:\portable\Clockwork.exe");
        var store = new MemoryStore();
        store.Tasks[ElevatedStartup.LegacyTaskName] = LegacyXml(portable);
        Assert.False(ElevatedStartup.ReadInstalledCopy(installed, store, out _));
        store.Tasks[ElevatedStartup.LegacyTaskName] = LegacyXml(installed);
        Assert.True(ElevatedStartup.ReadInstalledCopy(installed, store, out var hasTask));
        Assert.True(hasTask);
    }

    private static string LegacyXml(StartupTarget target)
    {
        var root = XElement.Parse(ElevatedStartup.TaskXml(target));
        var ns = root.Name.Namespace;
        root.Element(ns + "RegistrationInfo")!.ReplaceNodes(new XElement(ns + "Description", "Clockwork 登录自启"));
        root.Descendants(ns + "Delay").Remove();
        root.Descendants(ns + "WorkingDirectory").Remove();
        return root.ToString();
    }

    private sealed class MemoryStore : IStartupStore
    {
        public Dictionary<string, string> Tasks { get; } = new();
        public Dictionary<string, string> Permissions { get; } = new();
        public StartupShortcut? Shortcut { get; set; }
        public string? Approval { get; set; }
        public bool FailAfterApprovalWrite { get; set; }
        public bool DenyTaskRead { get; set; }
        private string? _run;

        public string? ReadTask(string name) =>
            DenyTaskRead ? throw new UnauthorizedAccessException() : Tasks.GetValueOrDefault(name);
        public void WriteTask(string name, string xml, string userSid) => RestoreTask(name, xml, userSid, null);
        public void DeleteTask(string name) { Tasks.Remove(name); Permissions.Remove(name); }
        public string? ReadTaskDacl(string name) => Permissions.GetValueOrDefault(name);
        public void RestoreTask(string name, string xml, string userSid, string? dacl)
        {
            Tasks[name] = xml;
            if (dacl is not null) Permissions[name] = dacl;
        }
        public string? ReadRun(string valueName) => _run;
        public void WriteRun(string valueName, string? command) => _run = command;
        public StartupShortcut? ReadShortcut(string name) => Shortcut;
        public void WriteShortcut(string name, StartupShortcut? shortcut) => Shortcut = shortcut;
        public string? ReadShortcutApproval(string name) => Approval;
        public void WriteShortcutApproval(string name, string? approval)
        {
            Approval = approval;
            if (!FailAfterApprovalWrite) return;
            FailAfterApprovalWrite = false;
            throw new IOException("Injected failure after writing approval.");
        }
    }
}
