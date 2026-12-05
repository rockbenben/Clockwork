using System.Runtime.InteropServices;
using Clockwork.I18n;
using NAudio.CoreAudioApi;

namespace Clockwork.Native;

// The unused slots must remain in place to reach SetDefaultEndpoint in the OS vtable.
// Binding provenance and its MIT notice are in CONTRIBUTING.md and EarTrumpet.LICENSE.txt.
[ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IAudioDefaultPolicyConfig
{
    void Reserved0();
    void Reserved1();
    void Reserved2();
    void Reserved3();
    void Reserved4();
    void Reserved5();
    void Reserved6();
    void Reserved7();
    void Reserved8();
    void Reserved9();
    [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
}
internal static class ActionAudioDefaultPolicy
{
    private static readonly Guid ClassId = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    internal static IActionAudioDefaultPolicy Create()
    {
        if (Win32.InTestHost) throw new InvalidOperationException("default audio policy requires an explicit test replacement");
        return Open(() => Activator.CreateInstance(Type.GetTypeFromCLSID(ClassId, throwOnError: true)!)!,
            value => value is IAudioDefaultPolicyConfig policy ? policy.SetDefaultEndpoint : throw new InvalidCastException(),
            value => { if (Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); });
    }
    internal static IActionAudioDefaultPolicy Open(Func<object> create, Func<object, Func<string, Role, int>> bind, Action<object> release)
    {
        object? instance = null;
        try { instance = create(); return new Lease(instance, bind(instance), release); }
        catch (Exception error)
        {
            if (instance != null) release(instance);
            if (error is InvalidCastException or COMException { HResult: unchecked((int)0x80004002) or unchecked((int)0x80040154) })
                throw new NotSupportedException(Strings.Get("Flow_AudioDefaultUnavailable"), error);
            throw;
        }
    }
    internal static void Set(Func<string, Role, int> set, string id, Role role)
        => Marshal.ThrowExceptionForHR(set(id, role), new nint(-1));
    private sealed class Lease(object instance, Func<string, Role, int> set, Action<object> release) : IActionAudioDefaultPolicy
    {
        private bool _disposed;
        public void SetDefault(string id, Role role)
        { ObjectDisposedException.ThrowIf(_disposed, this); Set(set, id, role); }
        public void Dispose() { if (_disposed) return; _disposed = true; release(instance); }
    }
}
