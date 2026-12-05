using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Clockwork.I18n;

namespace Clockwork.Core;

internal static class ActionSelectPositionState
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, AllowDuplicateProperties = false };
    internal static string Identity(string? subprogram, string step, ActionSubprogramScope? scope = null) => JsonSerializer.Serialize(new[] { scope?.ToString() ?? "", subprogram ?? "", step });
    internal static string Key(string identity) => "$select:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
    internal static ActionSelectPlacement Validate(ActionSelectPlacement value)
        => double.IsFinite(value.Width) && double.IsFinite(value.Height) && value.Width is > 0 and <= 40000 && value.Height is > 0 and <= 40000
            ? value : throw new InvalidDataException(Strings.Get("Input_Invalid"));
    internal static ActionSelectReply Read(ActionSelectRequest request, ActionProgramStep step, ActionFlowHost host, Func<ActionSelectRequest, ActionSelectReply> show)
    {
        if (!ActionSelect.Persistent(request.KeepPosition)) return show(request);
        T State<T>(Func<T> read)
        {
            try { return read(); }
            catch (Exception error) when (error is not OperationCanceledException)
            { throw new ActionExpressionException(ActionExpressionStage.Conversion, request.KeepPosition, 0, request.KeepPosition.Length, error.Message, error).AtStep(step, "keepLastPos"); }
        }
        var context = State(() => host.RunContext ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable")));
        string key = Key(request.MemoryKey);
        State(() => {
            context.Runtime.StateValues.VerifyAccess();
            string? text = ActionStateAccess.Read(context, key, false);
            if (request.Memory.Get(request.MemoryKey) == null && text != null)
                request.Memory.Set(request.MemoryKey, Validate(JsonSerializer.Deserialize<ActionSelectPlacement>(text, Options) ?? throw new InvalidDataException()));
            return true;
        });
        long before = request.Memory.Version(request.MemoryKey);
        var reply = show(request);
        // A stopped/failed presentation does not write persistent UI state or replace its primary error.
        if (!host.IsCancelled() && before != request.Memory.Version(request.MemoryKey) && request.Memory.Get(request.MemoryKey) is { } current)
            State(() => ActionStateAccess.Write(context, key, JsonSerializer.Serialize(Validate(current), Options), false));
        return reply;
    }
}
