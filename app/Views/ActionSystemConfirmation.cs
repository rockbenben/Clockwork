using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Native;

namespace Clockwork.Views;

internal static class ActionSystemConfirmation
{
    internal static BrandDialog Create(string operation)
    {
        ActionSystem.Operation(operation);
        if (!ActionSystem.Destructive(operation)) throw ActionModules.Invalid("operation");
        string label = Strings.Get("Sys_" + operation);
        return new(Strings.Get("Confirm_Title"), Strings.Lf("Confirm_Destructive", label), true, ToastLevel.Warn, label, Strings.Get("Ed_Cancel"));
    }
    public static bool Prompt(string operation, Func<bool> cancelled, Window? owner = null, bool manageForeground = true)
    {
        if (cancelled()) throw new OperationCanceledException();
        if (manageForeground && Win32.InTestHost) throw new InvalidOperationException("system confirmation tests require an explicit nonactivating presenter");
        var window = Create(operation);
        owner ??= System.Windows.Application.Current?.Windows.Cast<Window>().LastOrDefault(w => w != window && w.IsActive && w.IsEnabled && w.WindowState != WindowState.Minimized);
        if (owner?.IsVisible == true) { window.Owner = owner; window.ShowInTaskbar = false; window.ShowActivated = owner.ShowActivated; }
        else if (manageForeground) { window.WindowStartupLocation = WindowStartupLocation.CenterScreen; window.Topmost = true; }
        if (manageForeground) DialogForeground.Arm(window, cancelled);
        if (!manageForeground) { window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; window.Top = -10000; }
        var timer = new DispatcherTimer(DispatcherPriority.Normal, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => { if (cancelled() && Win32.IsWindowEnabled(new WindowInteropHelper(window).Handle)) window.Close(); };
        timer.Start();
        try { window.ShowDialog(); if (cancelled()) throw new OperationCanceledException(); return window.Result; }
        finally { timer.Stop(); }
    }
}
