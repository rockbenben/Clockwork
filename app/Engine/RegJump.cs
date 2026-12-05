using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;
using Microsoft.Win32;

namespace Clockwork.Engine;

// 注册表一键定位：写好 LastKey 再拉起 regedit，让它打开时直接定位到目标键。
// Sysinternals RegJump 同款机制——regedit 启动时读
// HKCU\Software\Microsoft\Windows\CurrentVersion\Applets\RegEdit\LastKey 还原位置。
public static class RegJump
{
    private const string RegEditSubKey = @"Software\Microsoft\Windows\CurrentVersion\Applets\RegEdit";

    // normalizedKey：SmartOpen.NormalizeRegistryKey 产出的长名键（HKEY_LOCAL_MACHINE\…）。
    public static void Jump(string normalizedKey)
        => Jump(normalizedKey, () => false);
    public static void Jump(string normalizedKey, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("registry navigation requires an explicit test replacement");
        // regedit 是**单实例**。实测（Win11 26200，2026-09）：
        //   · 冷启动——LastKey 写裸 HKEY_ 形式，启动即定位，关闭时它把键回写成带「计算机\」前缀；
        //   · 已有实例——再启动只激活旧窗、**不会重新定位**；更糟的是旧实例退出时会用它自己的当前
        //     位置回写 LastKey，把我们写的值盖掉。
        // 所以顺序是承重的：先关旧实例并**等到真的退出**，再写值，再启动。先写后关等于没写。
        Navigate(normalizedKey, TryCloseExisting, key => {
            using var registry = Registry.CurrentUser.CreateSubKey(RegEditSubKey) ?? throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
            registry.SetValue("LastKey", key, RegistryValueKind.String);
            if (registry.GetValueKind("LastKey") != RegistryValueKind.String || registry.GetValue("LastKey") is not string actual || actual != key) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
        }, StartRegEdit, cancelled);
    }
    internal static void Navigate(string key, Func<Func<bool>, bool> close, Action<string> write, Action<Func<bool>> start, Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); ActionSmartOpen.Validate(new(QuickOpenKind.Registry, key));
        bool closed = close(cancelled); Check();
        // A busy editor must never receive a LastKey write that it would overwrite on exit.
        if (!closed) { start(cancelled); Check(); throw new InvalidOperationException(Strings.Get("Flow_SmartRegistryBusy")); }
        write(key); Check(); start(cancelled); Check();
    }

    // 温和关闭所有 regedit 实例（发 WM_CLOSE，不是杀进程）并等它们退出。
    // 没有实例（含关闭成功）返回 true；有实例但等了 2 秒还在返回 false。
    private static bool TryCloseExisting(Func<bool> cancelled)
    {
        void Check() { if (cancelled()) throw new OperationCanceledException(); }
        Check(); var procs = Process.GetProcessesByName("regedit");
        try
        {
            foreach (var p in procs)
            {
                Check(); _ = p.SafeHandle; if (p.HasExited) continue;
                using var identity = ActionProcessNative.Open(p.Id, "regedit", cancelled);
                string path = identity.ReadPath(), windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
                bool trusted = path.Equals(Path.Combine(windows, "regedit.exe"), StringComparison.OrdinalIgnoreCase)
                    || path.Equals(Path.Combine(windows, "SysWOW64", "regedit.exe"), StringComparison.OrdinalIgnoreCase);
                if (!trusted || p.StartTime != identity.ReadStartTime()) throw new InvalidOperationException(Strings.Get("Flow_ProcessUnavailable"));
                Check(); if (!p.HasExited) _ = p.CloseMainWindow();
            }
            for (int i = 0; i < 40; i++)
            {
                Check(); if (procs.All(p => p.HasExited)) return true;
                Thread.Sleep(50);
            }
            return false;
        }
        finally
        {
            foreach (var p in procs)
            {
                try { p.Dispose(); } catch { }
            }
        }
    }

    private static void StartRegEdit(Func<bool> cancelled)
    {
        var request = new ActionRunProcessRequest(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"), WorkingDirectory: "0");
        var result = ActionProcessRunner.Create()(request, cancelled).GetAwaiter().GetResult();
        if (cancelled()) throw new OperationCanceledException();
        if (!result.Success) throw new InvalidOperationException(result.Error ?? Strings.Get("Flow_OpUnavailable"));
    }
}
