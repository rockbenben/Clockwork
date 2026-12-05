using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Clockwork.Native;

internal interface IActionSystemPlatform
{
    void ToggleDesktop();
    void Lock();
    void MonitorOff();
    void Suspend(bool hibernate);
    long RecycleItems();
    void EmptyRecycle();
    void SetNotifications(bool enabled);
}

internal sealed class ActionSystemNative(IActionSystemPlatform platform, Func<ActionRunProcessRequest, Func<bool>, Task<ActionModuleResult>> run, Func<bool> cancelled) : IActionSystemOperations
{
    private bool _disposed;
    public static IActionSystemOperations Create(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("system operations require an explicit test replacement");
        return new ActionSystemNative(new WindowsPlatform(), ActionProcessRunner.Create(), cancelled);
    }
    private void Check() { ObjectDisposedException.ThrowIf(_disposed, this); if (cancelled()) throw new OperationCanceledException(); }
    public long RecycleItems() { Check(); long count = platform.RecycleItems(); Check(); return count; }
    internal static ActionRunProcessRequest PowerRequest(string operation)
        => new(Path.Combine(Environment.SystemDirectory, "shutdown.exe"), operation switch {
            "signOut" => "/l", "restart" => "/r /t 0", "shutdown" => "/s /t 0", _ => throw ActionModules.Invalid("operation"),
        }, "0", "1") { Outputs = new HashSet<string>(["exitCode"], StringComparer.Ordinal), Interactive = false };
    public void Execute(string operation)
    {
        Check(); ActionSystem.Operation(operation);
        switch (operation) {
            case "showDesktop": platform.ToggleDesktop(); break;
            case "lockScreen": platform.Lock(); break;
            case "monitorOff": platform.MonitorOff(); break;
            case "sleep": platform.Suspend(false); break;
            case "hibernate": platform.Suspend(true); break;
            case "emptyRecycleBin": platform.EmptyRecycle(); break;
            case "notificationsOn": platform.SetNotifications(true); break;
            case "notificationsOff": platform.SetNotifications(false); break;
            default:
                var result = run(PowerRequest(operation), cancelled).GetAwaiter().GetResult(); Check();
                if (!result.Success) throw new InvalidOperationException(result.Error ?? Strings.Get("Flow_SystemFailed"));
                if (!result.Outputs.TryGetValue("exitCode", out var code) || code is not long exitCode) throw new InvalidOperationException(Strings.Get("Flow_SystemFailed"));
                if (exitCode != 0) throw new InvalidOperationException(Strings.Lf("Flow_SystemExitFailed", exitCode));
                break;
        }
        Check();
    }
    public void Dispose() => _disposed = true;
    internal static void HResult(int result) { if (result != 0) throw Marshal.GetExceptionForHR(result, new nint(-1)) ?? new InvalidOperationException(Strings.Get("Flow_SystemFailed")); }
    internal static void Win32Result(bool success, int error) { if (!success) throw error != 0 ? new Win32Exception(error) : new InvalidOperationException(Strings.Get("Flow_SystemFailed")); }

    private sealed class WindowsPlatform : IActionSystemPlatform
    {
        [StructLayout(LayoutKind.Sequential)] private struct RecycleInfo { public uint Size; public long Bytes, Items; }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHQueryRecycleBin(string? root, ref RecycleInfo info);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHEmptyRecycleBin(nint owner, string? root, uint flags);
        [DllImport("user32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool LockWorkStation();
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool PostMessage(nint window, uint message, nuint wParam, nint lParam);
        public void ToggleDesktop()
        {
            object? shell = null;
            try {
                var type = Type.GetTypeFromProgID("Shell.Application") ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
                shell = Activator.CreateInstance(type) ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
                ((dynamic)shell).ToggleDesktop();
            } finally { if (shell != null && Marshal.IsComObject(shell)) Marshal.FinalReleaseComObject(shell); }
        }
        public void Lock() { bool ok = LockWorkStation(); int error = Marshal.GetLastWin32Error(); Win32Result(ok, error); }
        public void MonitorOff() { bool ok = PostMessage(0xffff, 0x0112, 0xf170, 2); int error = Marshal.GetLastWin32Error(); Win32Result(ok, error); }
        public void Suspend(bool hibernate)
        {
            if (!Forms.Application.SetSuspendState(hibernate ? Forms.PowerState.Hibernate : Forms.PowerState.Suspend, false, false)) throw new InvalidOperationException(Strings.Get("Err_PowerStateUnavailable"));
        }
        public long RecycleItems() { var info = new RecycleInfo { Size = (uint)Marshal.SizeOf<RecycleInfo>() }; HResult(SHQueryRecycleBin(null, ref info)); return info.Items; }
        public void EmptyRecycle() => HResult(SHEmptyRecycleBin(0, null, 1 | 2 | 4));
        public void SetNotifications(bool enabled)
        {
            // Preserve the existing local preferences rather than inferring a new Windows contract;
            // verify each write and report partial failure; do not claim to control Focus Assist or policy.
            foreach (var (path, name) in new[] {
                (@"Software\Microsoft\Windows\CurrentVersion\PushNotifications", "ToastEnabled"),
                (@"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings", "NOC_GLOBAL_SETTING_TOASTS_ENABLED"),
            }) {
                using var key = Registry.CurrentUser.CreateSubKey(path) ?? throw new InvalidOperationException(Strings.Get("Flow_SystemFailed"));
                int value = enabled ? 1 : 0; key.SetValue(name, value, RegistryValueKind.DWord);
                if (key.GetValueKind(name) != RegistryValueKind.DWord || key.GetValue(name) is not int actual || actual != value) throw new InvalidOperationException(Strings.Get("Flow_SystemFailed"));
            }
        }
    }
}
