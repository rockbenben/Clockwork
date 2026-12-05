using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Engine;

internal sealed class ActionSmartOpenHost(Func<ActionRunProcessRequest, Func<bool>, Task<ActionModuleResult>> run, Action<string, Func<bool>> registry)
{
    public static Action<ActionSmartOpenRequest, Func<bool>> Create()
    {
        if (Win32.InTestHost) throw new InvalidOperationException("smart open requires an explicit test replacement");
        return new ActionSmartOpenHost(ActionProcessRunner.Create(), RegJump.Jump).Open;
    }
    internal void Open(ActionSmartOpenRequest request, Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException(); ActionSmartOpen.Validate(request.Target);
        if (request.Target.Kind == QuickOpenKind.Registry) {
            if (!request.Interactive) throw new InvalidOperationException(Strings.Get("Flow_SmartRegistryInteractive"));
            registry(request.Target.Target, cancelled);
        } else {
            var result = run(new(request.Target.Target, WorkingDirectory: "0") { Interactive = request.Interactive }, cancelled).GetAwaiter().GetResult();
            if (cancelled()) throw new OperationCanceledException();
            if (!result.Success) throw new InvalidOperationException(result.Error ?? Strings.Get("Flow_OpUnavailable"));
        }
        if (cancelled()) throw new OperationCanceledException();
    }
}
