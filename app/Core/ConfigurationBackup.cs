using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed class ConfigurationBackup
{
    public required int FormatVersion { get; init; }
    public required RootConfig Configuration { get; init; }
    public required ActionLibraryDocument Actions { get; init; }

    public static ConfigurationBackup Capture(RootConfig configuration, ActionLibraryDocument actions)
        => Parse(JsonSerializer.Serialize(new ConfigurationBackup
        {
            FormatVersion = 1, Configuration = configuration, Actions = actions,
        }, ConfigStore.JsonOptions));

    public static ConfigurationBackup Parse(string json)
    {
        var backup = JsonSerializer.Deserialize<ConfigurationBackup>(json, ConfigStore.JsonOptions)
            ?? throw new InvalidDataException(Strings.Get("Err_JsonNull"));
        if (backup is not { FormatVersion: 1, Configuration: not null, Actions: not null })
            throw new InvalidDataException(Strings.Get("Input_Invalid"));
        ConfigStore.Normalize(backup.Configuration);
        backup.Actions.Validate();
        foreach (var reminder in backup.Configuration.Reminders.Where(r => r.LibraryAction != null))
        {
            var plan = new ActionReminderPlan(reminder, backup.Actions);
            // Private bodies have the same validation context as their saved public dependencies.
            if (plan.Reference.Snapshot != null) plan.Document.Validate();
        }
        return backup;
    }

    internal ConfigurationBackup Snapshot()
        => Parse(JsonSerializer.Serialize(this, ConfigStore.JsonOptions));
}

public sealed class ConfigurationImportException : IOException
{
    public bool RollbackFailed { get; }

    internal ConfigurationImportException(Exception failure, IReadOnlyList<Exception> rollbackErrors)
        : base(rollbackErrors.Count == 0 ? failure.Message
            : Strings.Get("Config_ImportRecovery") + Environment.NewLine
                + new AggregateException(new[] { failure }.Concat(rollbackErrors)).Message,
            rollbackErrors.Count == 0 ? failure : new AggregateException(new[] { failure }.Concat(rollbackErrors)))
        => RollbackFailed = rollbackErrors.Count != 0;
}

public static class ConfigurationTransfer
{
    public const string RecoveryFileName = "clockwork.before-import.zip";

    public static string ActionsPath(string configurationPath)
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configurationPath))!, ActionLibrary.FileName);

    public static string RecoveryPath(string configurationPath)
        => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configurationPath))!, RecoveryFileName);

    public static void Export(ConfigurationBackup backup, string destination, string configurationPath)
    {
        var protectedPaths = new[] { configurationPath, ActionsPath(configurationPath), RecoveryPath(configurationPath) }
            .SelectMany(path => new[] { path, path + ".tmp", path + ".bak", path + ".bad" });
        if (protectedPaths.Any(path => string.Equals(Path.GetFullPath(path), Path.GetFullPath(destination), StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(Strings.Get("Config_ExportSamePath"));
        var snapshot = backup.Snapshot();
        ConfigStore.WriteText(destination, JsonSerializer.Serialize(snapshot, ConfigStore.JsonOptions));
    }

    public static void Import(ConfigurationBackup backup, string configurationPath)
        => Import(backup, configurationPath, ConfigStore.WriteBytes);

    internal static void Import(ConfigurationBackup backup, string configurationPath, Action<string, byte[]> replace)
    {
        var snapshot = backup.Snapshot();
        var paths = new[] { Path.GetFullPath(configurationPath), ActionsPath(configurationPath) };
        var original = paths.Select(path => File.Exists(path) ? File.ReadAllBytes(path) : null).ToArray();
        var incoming = new[]
        {
            JsonSerializer.SerializeToUtf8Bytes(snapshot.Configuration, ConfigStore.JsonOptions),
            ActionLibrary.SerializeForStorage(snapshot.Actions),
        };

        // One atomically replaced ZIP preserves a coherent pair, including unreadable original bytes.
        // An absent entry records an absent file; no data from the incoming package is extracted here.
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, leaveOpen: true))
            for (int i = 0; i < paths.Length; i++)
                if (original[i] is { } bytes)
                {
                    using var stream = archive.CreateEntry(Path.GetFileName(paths[i]), CompressionLevel.Optimal).Open();
                    stream.Write(bytes);
                }
        replace(RecoveryPath(configurationPath), memory.ToArray());

        int committed = 0;
        try
        {
            for (; committed < paths.Length; committed++) replace(paths[committed], incoming[committed]);
        }
        catch (Exception failure)
        {
            var rollbackErrors = new List<Exception>();
            for (int i = committed - 1; i >= 0; i--)
                try
                {
                    if (original[i] is { } bytes) replace(paths[i], bytes);
                    else File.Delete(paths[i]);
                }
                catch (Exception error) { rollbackErrors.Add(error); }
            throw new ConfigurationImportException(failure, rollbackErrors);
        }
    }
}
