using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Clockwork.I18n;

namespace Clockwork.Core;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ActionRunRequest
{
    [JsonRequired] public int FormatVersion { get; init; } = 2;
    public string Identifier { get; init; } = "";
    public string? InputParameter { get; init; }
    public long TargetWindow { get; init; }
    [JsonRequired] public ActionMousePoint? MouseOrigin { get; init; }
    public bool Debug { get; init; }

    public void Validate()
    {
        if (FormatVersion != 2 || string.IsNullOrWhiteSpace(Identifier)
            || Identifier.IndexOfAny(['\r', '\n']) >= 0 || InputParameter?.IndexOfAny(['\r', '\n']) >= 0)
            throw new InvalidDataException(Strings.Get("Input_Invalid"));
    }
}

// The event is a wake-up, not an execution receipt. A private atomic slot carries the whole request.
public static class RunRequest
{
    public const string EventName = @"Local\rockbenben.clockwork.action";
    public const string Arg = "--run-action";
    public const string DebugArg = "--debug-action";
    public const string ParameterArg = "--action-param";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static string FormatCommand(string executable, string actionId)
    {
        new ActionRunRequest { Identifier = actionId }.Validate();
        if (string.IsNullOrWhiteSpace(executable) || executable.IndexOfAny(['\0', '\r', '\n']) >= 0 || actionId.Contains('\0'))
            throw Invalid(Arg);
        return QuoteArgument(executable) + " " + QuoteArgument(Arg + "=" + actionId);
    }

    // Windows doubles backslashes before a closing quote and escapes quotes within an argument.
    private static string QuoteArgument(string value) => "\"" + Regex.Replace(value, """(\\*)("|\z)""", match =>
        new string('\\', 2 * match.Groups[1].Length + match.Groups[2].Length) + match.Groups[2].Value) + "\"";

    public static ActionRunRequest? ParseActionArgs(string[]? args)
    {
        if (args == null) return null;
        string? identifier = null, parameter = null;
        bool targetSeen = false, parameterSeen = false, debug = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--run-", StringComparison.OrdinalIgnoreCase)
                && !args[i].Equals(Arg, StringComparison.OrdinalIgnoreCase)
                && !args[i].StartsWith(Arg + "=", StringComparison.OrdinalIgnoreCase)) throw Invalid(Arg);
            if (args[i].StartsWith("--debug-", StringComparison.OrdinalIgnoreCase)
                && !args[i].Equals(DebugArg, StringComparison.OrdinalIgnoreCase)
                && !args[i].StartsWith(DebugArg + "=", StringComparison.OrdinalIgnoreCase)) throw Invalid(DebugArg);
            foreach (var option in new[] { Arg, DebugArg, ParameterArg })
            {
                string value;
                if (args[i].StartsWith(option + "=", StringComparison.OrdinalIgnoreCase))
                    value = args[i][(option.Length + 1)..];
                else if (args[i].Equals(option, StringComparison.OrdinalIgnoreCase))
                {
                    if (i + 1 >= args.Length || args[i + 1].StartsWith("--", StringComparison.Ordinal)) throw Invalid(option);
                    value = args[++i];
                }
                else continue;
                if (option != ParameterArg)
                {
                    if (targetSeen) throw Invalid(option);
                    targetSeen = true; identifier = value; debug = option == DebugArg;
                }
                else
                {
                    if (parameterSeen) throw Invalid(option);
                    parameterSeen = true; parameter = value;
                }
                break;
            }
        }
        if (!targetSeen)
        {
            if (parameterSeen) throw Invalid(Arg);
            return null;
        }
        var request = new ActionRunRequest { Identifier = identifier!, InputParameter = parameter, Debug = debug };
        request.Validate();
        return request;
    }

    private static InvalidDataException Invalid(string option) => new(Strings.Get("Input_Invalid") + " " + option);

    public static string Path_()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clockwork");
        Directory.CreateDirectory(dir);
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return Path.Combine(dir, $"clockwork.action-request.{process.SessionId}.json");
    }

    public static bool Write(ActionRunRequest request)
    {
        try
        {
            return Write(request, Path_(), () =>
            {
                using var signal = EventWaitHandle.OpenExisting(EventName);
                signal.Set();
            }, TimeSpan.FromSeconds(5));
        }
        catch { return false; }
    }

    internal static bool Write(ActionRunRequest request, string path, Action signal, TimeSpan timeout)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        var timer = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            request.Validate();
            File.WriteAllText(temporary, JsonSerializer.Serialize(request, JsonOptions));
            while (true)
            {
                try { File.Move(temporary, path); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    signal();
                    if (timer.Elapsed >= timeout) return false;
                    Thread.Sleep(20);
                    continue;
                }
                signal();
                return true;
            }
        }
        catch { return false; }
        finally { try { File.Delete(temporary); } catch { } }
    }

    public static ActionRunRequest? Take() => Take(Path_());

    internal static ActionRunRequest? Take(string path)
    {
        string payload;
        try
        {
            // Deny a second reader until deletion succeeds. An unclaimable slot must not execute.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
            using var reader = new StreamReader(stream);
            payload = reader.ReadToEnd();
            File.Delete(path);
        }
        catch (IOException) { return null; }
        catch (UnauthorizedAccessException) { return null; }
        try
        {
            var request = JsonSerializer.Deserialize<ActionRunRequest>(payload, JsonOptions) ?? throw Invalid(Arg);
            request.Validate();
            return request;
        }
        catch (JsonException ex) { throw new InvalidDataException(Strings.Get("Input_Invalid"), ex); }
    }
}
