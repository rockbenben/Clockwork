using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Clockwork.Core;
using Xunit;

namespace Clockwork.Tests.Core;

public sealed class ConfigurationBackupTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "cw-backup-" + Guid.NewGuid().ToString("N"));
    private string ConfigurationPath => Path.Combine(_directory, ConfigPath.FileName);
    private string ActionsPath => ConfigurationTransfer.ActionsPath(ConfigurationPath);
    private string RecoveryPath => ConfigurationTransfer.RecoveryPath(ConfigurationPath);

    public ConfigurationBackupTests() => Directory.CreateDirectory(_directory);
    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_directory)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_directory, true);
    }

    private static ConfigurationBackup Package()
    {
        var actions = new ActionLibraryDocument
        {
            Actions = [new() { Id = "shared", Name = "Open", Content = new UrlOperation { Url = "https://example.com" } }],
            PanelLocations = [new() { Id = "position", ActionId = "shared" }],
            HotkeyTriggers = [new() { Id = "hotkey", ActionId = "shared", Hotkey = "Ctrl+Alt+U" }],
            StartupTriggers = [new() { Id = "startup", ActionId = "shared", Enabled = true }],
            TrayActions = ["shared"],
        };
        var root = new RootConfig
        {
            Reminders = [new() { Id = "reference", LibraryAction = new() { ActionId = "shared" } },
                new() { Id = "private", LibraryAction = new()
                {
                    Snapshot = new() { Id = "snapshot", Name = "Private", Content = new ActionProgram
                    {
                        Variables = [new() { Name = "text", Type = ActionValueType.Text }],
                    } },
                    CapturedVariables = new() { ["text"] = JsonSerializer.SerializeToElement("captured") },
                } }],
            Sites = [new() { Name = "Local", Hosts = ["example.com"], SourceRoot = @"D:\project" }],
        };
        return ConfigurationBackup.Capture(root, actions);
    }

    private void Originals()
    {
        // Import must preserve bytes even when the old files are unreadable or carry a BOM.
        File.WriteAllBytes(ConfigurationPath, [0xEF, 0xBB, 0xBF, 0x7B, 0x00, 0x01]);
        File.WriteAllBytes(ActionsPath, [0x7B, 0x02, 0xFE]);
    }

    private Dictionary<string, byte[]> Recovery()
    {
        using var archive = ZipFile.OpenRead(RecoveryPath);
        return archive.Entries.ToDictionary(entry => entry.FullName, entry =>
        {
            using var source = entry.Open();
            using var memory = new MemoryStream();
            source.CopyTo(memory);
            return memory.ToArray();
        });
    }

    [Fact]
    public void Export_and_import_preserve_shared_entries_private_inputs_and_current_data()
    {
        Originals();
        var oldConfig = File.ReadAllBytes(ConfigurationPath);
        var oldActions = File.ReadAllBytes(ActionsPath);
        var path = Path.Combine(_directory, "backup.json");
        ConfigurationTransfer.Export(Package(), path, ConfigurationPath);
        Assert.Equal(oldConfig, File.ReadAllBytes(ConfigurationPath));
        Assert.Equal(oldActions, File.ReadAllBytes(ActionsPath));

        ConfigurationTransfer.Import(ConfigurationBackup.Parse(File.ReadAllText(path)), ConfigurationPath);
        var stored = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(ActionsPath))!;
        Assert.False(stored["actions"]![0]!.AsObject().ContainsKey("runOptions"));
        var config = ConfigStore.Read(ConfigurationPath, out _, out var unreadable);
        Assert.False(unreadable);
        var library = new ActionLibrary(ActionsPath);
        var draft = library.Document;
        Assert.Equal("shared", Assert.Single(draft.PanelLocations).ActionId);
        Assert.Equal("shared", Assert.Single(draft.HotkeyTriggers).ActionId);
        Assert.Equal("shared", Assert.Single(draft.StartupTriggers).ActionId);
        Assert.Equal("shared", Assert.Single(draft.TrayActions));
        Assert.Equal("Local", Assert.Single(config.Sites).Name);
        Assert.Equal("shared", config.Reminders[0].LibraryAction!.ActionId);
        var plan = new ActionReminderPlan(config.Reminders[1], draft);
        Assert.Equal("captured", plan.InitialVariables["text"]);
        Assert.Equal("snapshot", plan.Action.Id);

        ((UrlOperation)draft.Resolve("shared").Content).Url = "https://example.org/changed";
        library.Save(draft);
        var opened = new List<string>();
        library.Run(draft.PanelLocations[0].ActionId, opened.Add);
        library.Run(draft.HotkeyTriggers[0].ActionId, opened.Add);
        Assert.Equal(new[] { "https://example.org/changed", "https://example.org/changed" }, opened);
        draft.PanelLocations.Clear();
        library.Save(draft);
        library.Run(library.Document.HotkeyTriggers[0].ActionId, opened.Add);
        Assert.Equal(3, opened.Count);

        var recovery = Recovery();
        Assert.Equal(oldConfig, recovery[ConfigPath.FileName]);
        Assert.Equal(oldActions, recovery[ActionLibrary.FileName]);
        Assert.Equal(2, recovery.Count);
    }

    [Fact]
    public void Capture_normalizes_a_detached_copy_without_changing_live_models()
    {
        var root = new RootConfig { Settings = new() { GestureSensitivity = "invalid" } };
        var actions = Package().Actions;
        var backup = ConfigurationBackup.Capture(root, actions);
        Assert.Equal("invalid", root.Settings.GestureSensitivity);
        Assert.Equal("normal", backup.Configuration.Settings.GestureSensitivity);
        backup.Actions.Actions[0].Name = "Changed copy";
        Assert.Equal("Open", actions.Actions[0].Name);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"reminders\":[],\"settings\":{},\"sites\":[]}")]
    [InlineData("{\"launchSteps\":[]}")]
    [InlineData("null")]
    public void Old_or_incomplete_single_files_are_rejected_before_backup_or_writes(string json)
    {
        Originals();
        var before = File.ReadAllBytes(ConfigurationPath);
        Assert.ThrowsAny<Exception>(() => ConfigurationTransfer.Import(ConfigurationBackup.Parse(json), ConfigurationPath));
        Assert.Equal(before, File.ReadAllBytes(ConfigurationPath));
        Assert.False(File.Exists(RecoveryPath));
    }

    [Theory]
    [InlineData("version")]
    [InlineData("extra")]
    [InlineData("reminder")]
    [InlineData("position")]
    [InlineData("private-input")]
    [InlineData("private-body")]
    [InlineData("private-identity")]
    public void Invalid_packages_do_not_replace_originals_or_a_previous_recovery_copy(string fault)
    {
        Originals();
        File.WriteAllText(RecoveryPath, "previous recovery");
        var backup = Package();
        if (fault == "reminder") backup.Configuration.Reminders[0].LibraryAction!.ActionId = "missing";
        if (fault == "position") backup.Actions.PanelLocations[0].ActionId = "missing";
        if (fault == "private-input") backup.Configuration.Reminders[1].LibraryAction!.CapturedVariables["missing"] = JsonSerializer.SerializeToElement("x");
        if (fault == "private-body") ((ActionProgram)backup.Configuration.Reminders[1].LibraryAction!.Snapshot!.Content).Steps.Add(new() { Module = "sys:missing" });
        if (fault == "private-identity") backup.Configuration.Reminders[1].LibraryAction!.Snapshot!.Id = "shared";
        var json = JsonSerializer.Serialize(backup, ConfigStore.JsonOptions);
        var node = JsonNode.Parse(json)!;
        if (fault == "version") node["formatVersion"] = 99;
        if (fault == "extra") node["unexpected"] = true;
        var before = File.ReadAllBytes(ConfigurationPath);
        Assert.ThrowsAny<Exception>(() => ConfigurationTransfer.Import(ConfigurationBackup.Parse(node.ToJsonString()), ConfigurationPath));
        Assert.Equal(before, File.ReadAllBytes(ConfigurationPath));
        Assert.Equal("previous recovery", File.ReadAllText(RecoveryPath));
    }

    [Theory]
    [InlineData(ConfigPath.FileName)]
    [InlineData(ActionLibrary.FileName)]
    [InlineData(ConfigurationTransfer.RecoveryFileName)]
    [InlineData("clockwork.settings.json.bad")]
    [InlineData("clockwork.actions.json.tmp")]
    [InlineData("CLOCKWORK.SETTINGS.JSON")]
    public void Export_refuses_live_storage_and_recovery_paths(string name)
    {
        var destination = Path.Combine(_directory, name);
        File.WriteAllText(destination, "keep");
        Assert.Throws<InvalidOperationException>(() => ConfigurationTransfer.Export(Package(), destination, ConfigurationPath));
        Assert.Equal("keep", File.ReadAllText(destination));
    }

    [Fact]
    public void Unwritable_recovery_aborts_before_either_original_changes()
    {
        Originals();
        var config = File.ReadAllBytes(ConfigurationPath);
        var actions = File.ReadAllBytes(ActionsPath);
        File.WriteAllText(RecoveryPath, "keep recovery");
        File.SetAttributes(RecoveryPath, FileAttributes.ReadOnly);
        var error = Assert.ThrowsAny<Exception>(() => ConfigurationTransfer.Import(Package(), ConfigurationPath));
        Assert.True(error is IOException or UnauthorizedAccessException, error.ToString());
        Assert.Equal(config, File.ReadAllBytes(ConfigurationPath));
        Assert.Equal(actions, File.ReadAllBytes(ActionsPath));
        Assert.Equal("keep recovery", File.ReadAllText(RecoveryPath));
        Assert.False(File.Exists(RecoveryPath + ".tmp"));
    }

    [Fact]
    public void Unwritable_export_keeps_the_previous_backup_file()
    {
        var destination = Path.Combine(_directory, "export.json");
        File.WriteAllText(destination, "previous backup");
        File.SetAttributes(destination, FileAttributes.ReadOnly);
        var error = Assert.ThrowsAny<Exception>(() => ConfigurationTransfer.Export(Package(), destination, ConfigurationPath));
        Assert.True(error is IOException or UnauthorizedAccessException, error.ToString());
        Assert.Equal("previous backup", File.ReadAllText(destination));
        Assert.False(File.Exists(destination + ".tmp"));
    }

    [Fact]
    public void First_file_failure_leaves_both_originals_unchanged_and_keeps_recovery()
    {
        Originals();
        var config = File.ReadAllBytes(ConfigurationPath);
        var actions = File.ReadAllBytes(ActionsPath);
        File.SetAttributes(ConfigurationPath, FileAttributes.ReadOnly);
        var error = Assert.Throws<ConfigurationImportException>(() => ConfigurationTransfer.Import(Package(), ConfigurationPath));
        Assert.False(error.RollbackFailed);
        Assert.Equal(config, File.ReadAllBytes(ConfigurationPath));
        Assert.Equal(actions, File.ReadAllBytes(ActionsPath));
        Assert.Equal(config, Recovery()[ConfigPath.FileName]);
    }

    [Fact]
    public void Second_file_failure_restores_the_first_file_byte_for_byte()
    {
        Originals();
        var config = File.ReadAllBytes(ConfigurationPath);
        var actions = File.ReadAllBytes(ActionsPath);
        File.SetAttributes(ActionsPath, FileAttributes.ReadOnly);
        var error = Assert.Throws<ConfigurationImportException>(() => ConfigurationTransfer.Import(Package(), ConfigurationPath));
        Assert.False(error.RollbackFailed);
        Assert.Equal(config, File.ReadAllBytes(ConfigurationPath));
        Assert.Equal(actions, File.ReadAllBytes(ActionsPath));
        Assert.Equal(config, Recovery()[ConfigPath.FileName]);
    }

    [Fact]
    public void Rollback_restores_absence_instead_of_leaving_a_new_root_file()
    {
        File.WriteAllText(ActionsPath, "original library");
        File.SetAttributes(ActionsPath, FileAttributes.ReadOnly);
        Assert.Throws<ConfigurationImportException>(() => ConfigurationTransfer.Import(Package(), ConfigurationPath));
        Assert.False(File.Exists(ConfigurationPath));
        Assert.False(Recovery().ContainsKey(ConfigPath.FileName));
        Assert.Equal("original library", Encoding.UTF8.GetString(Recovery()[ActionLibrary.FileName]));
    }

    [Fact]
    public void Failed_rollback_is_distinct_and_retains_the_recovery_archive()
    {
        Originals();
        var before = File.ReadAllBytes(ConfigurationPath);
        int rootWrites = 0;
        var error = Assert.Throws<ConfigurationImportException>(() => ConfigurationTransfer.Import(Package(), ConfigurationPath, (path, bytes) =>
        {
            if (path == ActionsPath) throw new IOException("library locked");
            if (path == ConfigurationPath && ++rootWrites == 2) throw new IOException("restore blocked");
            ConfigStore.WriteBytes(path, bytes);
        }));
        Assert.True(error.RollbackFailed);
        Assert.Contains("library locked", error.Message);
        Assert.Contains("restore blocked", error.Message);
        Assert.Contains(ConfigurationTransfer.RecoveryFileName, error.Message);
        Assert.Equal(before, Recovery()[ConfigPath.FileName]);
    }

    [Fact]
    public void Fresh_import_records_both_absent_files_and_creates_a_readable_pair()
    {
        ConfigurationTransfer.Import(Package(), ConfigurationPath);
        Assert.Empty(Recovery());
        Assert.Equal(2, ConfigStore.Read(ConfigurationPath).Reminders.Count);
        Assert.Single(new ActionLibrary(ActionsPath).Document.Actions);
    }

    [Fact]
    public void Superseded_library_rejects_late_editor_saves_without_notifying_observers()
    {
        var library = new ActionLibrary(ActionsPath);
        library.Save(Package().Actions);
        var staleDraft = library.Draft();
        library.MarkSuperseded();
        int changes = 0;
        library.Changed += () => changes++;
        File.WriteAllText(ActionsPath, "imported file");
        Assert.Throws<InvalidOperationException>(() => library.Save(staleDraft));
        Assert.Equal("imported file", File.ReadAllText(ActionsPath));
        Assert.Equal(0, changes);
    }
}
