using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using Clockwork.I18n;
using Microsoft.Win32.SafeHandles;

namespace Clockwork.Native;

internal sealed record NormalProcessIdentity(int Session, string User, bool Elevated, uint Integrity, uint Type = 1);
internal sealed class NormalProcessToken(SafeAccessTokenHandle handle, NormalProcessIdentity identity) : IDisposable
{
    internal SafeAccessTokenHandle Handle { get; } = handle;
    internal NormalProcessIdentity Identity { get; } = identity;
    public void Dispose() => Handle.Dispose();
}

internal static class ActionScriptProcessTokens
{
    private const TokenAccessLevels ProcessCreationAccess = TokenAccessLevels.AssignPrimary | TokenAccessLevels.Duplicate | TokenAccessLevels.Query;

    [DllImport("kernel32.dll")] private static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool OpenProcessToken(nint process, uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out uint value, uint length, out uint returned);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, out SafeAccessTokenHandle value, uint length, out uint returned);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, nint value, uint length, out uint returned);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthorityCount(nint sid);
    [DllImport("advapi32.dll")] private static extern nint GetSidSubAuthority(nint sid, uint index);
    [DllImport("advapi32.dll", SetLastError = true)] private static extern bool DuplicateTokenEx(SafeAccessTokenHandle source, TokenAccessLevels access, nint attributes, int level, int type, out SafeAccessTokenHandle result);
    private static void Require(bool ok) { if (!ok) throw new Win32Exception(Marshal.GetLastWin32Error()); }
    private static uint Read(SafeAccessTokenHandle token, int kind)
    { Require(GetTokenInformation(token, kind, out uint value, sizeof(uint), out _)); return value; }
    internal static NormalProcessIdentity Inspect(SafeAccessTokenHandle token)
    {
        using var user = new WindowsIdentity(token.DangerousGetHandle());
        string sid = user.User?.Value ?? throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
        GetTokenInformation(token, 25, 0, 0, out uint length);
        if (length is 0 or > 4096) throw new Win32Exception(Marshal.GetLastWin32Error());
        nint buffer = Marshal.AllocHGlobal(checked((int)length));
        try
        {
            Require(GetTokenInformation(token, 25, buffer, length, out _)); nint label = Marshal.ReadIntPtr(buffer);
            if (label == 0) throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
            byte count = Marshal.ReadByte(GetSidSubAuthorityCount(label));
            if (count == 0) throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
            uint integrity = unchecked((uint)Marshal.ReadInt32(GetSidSubAuthority(label, (uint)count - 1)));
            return new(checked((int)Read(token, 12)), sid, Read(token, 20) != 0, integrity, Read(token, 8));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }
    internal static bool Eligible(NormalProcessIdentity candidate, int session, string user)
        => session >= 0 && user.Length > 0 && candidate.Session == session && candidate.User == user
            && !candidate.Elevated && candidate.Integrity is > 0 and <= 0x2000 && candidate.Type == 1;
    private static SafeAccessTokenHandle CurrentHandle()
    { Require(OpenProcessToken(GetCurrentProcess(), 0xA, out var token)); return token; }
    internal static NormalProcessIdentity Current()
    { using var token = CurrentHandle(); return Inspect(token); }
    internal static bool CurrentIsOrdinary()
    {
        var info = Current(); using var process = Process.GetCurrentProcess();
        return Eligible(info, process.SessionId, info.User);
    }
    private static SafeAccessTokenHandle DuplicatePrimary(SafeAccessTokenHandle token, TokenAccessLevels access)
    {
        Require(DuplicateTokenEx(token, access, 0, 2, 1, out var copy));
        return copy;
    }

    // Secondary Logon needs both adjustment rights on the handle, even within the same session.
    internal static SafeAccessTokenHandle DuplicateForSecondaryLogon(SafeAccessTokenHandle token)
        => DuplicatePrimary(token, ProcessCreationAccess | TokenAccessLevels.AdjustDefault | TokenAccessLevels.AdjustSessionId);

    private static NormalProcessToken Duplicate(SafeAccessTokenHandle token, NormalProcessIdentity expected)
    {
        var copy = DuplicatePrimary(token, ProcessCreationAccess);
        try
        {
            var actual = Inspect(copy);
            if (!Eligible(actual, expected.Session, expected.User)) throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
            return new(copy, actual);
        }
        catch { copy.Dispose(); throw; }
    }
    internal static NormalProcessToken? Select()
    {
        using var current = CurrentHandle(); var caller = Inspect(current); using var process = Process.GetCurrentProcess();
        if (Eligible(caller, process.SessionId, caller.User)) return null;
        using var desktop = DesktopProcess.Acquire();
        // A linked administrator token must never substitute a different desktop user's identity.
        if (GetTokenInformation(current, 19, out SafeAccessTokenHandle linked, (uint)nint.Size, out _))
        {
            using (linked)
            {
                var info = Inspect(linked);
                if (Eligible(info, desktop.Identity.Session, desktop.Identity.User)) return Duplicate(linked, desktop.Identity);
            }
        }
        else linked?.Dispose();
        desktop.Check(); return Duplicate(desktop.Token, desktop.Identity);
    }
    internal sealed class DesktopProcess : IDisposable
    {
        private readonly SafeProcessHandle _process;
        private readonly uint _thread;
        internal nint Window { get; }
        internal uint Pid { get; }
        internal SafeAccessTokenHandle Token { get; }
        internal NormalProcessIdentity Identity { get; }
        private DesktopProcess(nint window, uint thread, uint pid, SafeProcessHandle process, SafeAccessTokenHandle token, NormalProcessIdentity identity)
        { Window = window; _thread = thread; Pid = pid; _process = process; Token = token; Identity = identity; }
        internal static DesktopProcess Acquire()
        {
            nint window = GetShellWindow(); uint thread = GetWindowThreadProcessId(window, out uint pid);
            if (window == 0 || thread == 0 || pid == 0) throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
            var process = OpenProcess(0x101000, false, pid);
            if (process.IsInvalid) { int error = Marshal.GetLastWin32Error(); process.Dispose(); throw new Win32Exception(error); }
            SafeAccessTokenHandle? token = null;
            try
            {
                Require(OpenProcessToken(process.DangerousGetHandle(), 0xA, out token)); var identity = Inspect(token);
                using var caller = Process.GetCurrentProcess();
                if (!Eligible(identity, caller.SessionId, identity.User)) throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
                var result = new DesktopProcess(window, thread, pid, process, token, identity); result.Check(); return result;
            }
            catch { token?.Dispose(); process.Dispose(); throw; }
        }
        internal void Check()
        {
            if (GetShellWindow() != Window || GetWindowThreadProcessId(Window, out uint pid) != _thread || pid != Pid
                || !Eligible(Inspect(Token), Identity.Session, Identity.User)) throw new InvalidOperationException(Strings.Get("Script_ProcessNormal"));
        }
        public void Dispose() { try { Token.Dispose(); } finally { _process.Dispose(); } }
    }
}
