using System.IO;
using System.Windows;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class AutostartSettingsTests(WpfHost host)
{
    [Theory]
    [InlineData(StartupOutcome.Failed)]
    [InlineData(StartupOutcome.Uncertain)]
    public async Task Unconfirmed_change_preserves_mode_until_a_refresh_allows_retry(StartupOutcome outcome)
    {
        var timeout = TimeSpan.FromSeconds(10);
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var operations = new List<StartupOperation>();
        bool mayRead = true;
        var window = host.Dispatcher.Invoke(() => new MainWindow(RootConfig.Default(), () => { })
        {
            AllowClose = true, ShowActivated = false, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000
        });
        try
        {
            host.Invoke(() =>
            {
                window.Show();
                window.AutostartRefreshBtn.IsEnabledChanged += (_, _) =>
                {
                    if (window.AutostartRefreshBtn.IsEnabled) completed.TrySetResult();
                };
                window.EnableAutostartSettings(
                    () => mayRead ? new StartupState(StartupMode.Plain, NeedsRepair: false, HasAdministratorTask: false) : null,
                    operation =>
                    {
                        operations.Add(operation);
                        mayRead = false;
                        return Task.FromResult(new StartupResult(outcome));
                    });
                window.Tabs.SelectedItem = window.TabSettings;
            });
            await completed.Task.WaitAsync(timeout);
            host.Invoke(() =>
            {
                completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                window.AutostartModeCombo.SelectedIndex = (int)StartupMode.Administrator;
                window.AutostartApplyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });
            await completed.Task.WaitAsync(timeout);
            host.Invoke(() =>
            {
                Assert.Equal(StartupOperation.Install, Assert.Single(operations));
                Assert.Equal((int)StartupMode.Administrator, window.AutostartModeCombo.SelectedIndex);
                Assert.False(window.AutostartApplyBtn.IsEnabled);
                window.AutostartApplyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Single(operations);

                completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                mayRead = true;
                window.AutostartRefreshBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });
            await completed.Task.WaitAsync(timeout);
            host.Invoke(() =>
            {
                Assert.Equal((int)StartupMode.Administrator, window.AutostartModeCombo.SelectedIndex);
                Assert.Equal(Strings.Get("Autostart_Apply"), window.AutostartApplyBtn.Content);
                Assert.True(window.AutostartApplyBtn.IsEnabled);
                Assert.Single(operations);
            });
        }
        finally { host.Invoke(window.Close); }
    }

    [Theory]
    [InlineData(false, StartupOperation.Plain)]
    [InlineData(true, StartupOperation.Repair)]
    public async Task Pending_logon_query_allows_saving_and_restores_repair_for_the_confirmed_mode(
        bool elevated, StartupOperation expectedOperation)
    {
        var timeout = TimeSpan.FromSeconds(10);
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var refreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unknownRefreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var draftRefreshed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var repaired = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var applied = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        var directory = Directory.CreateTempSubdirectory("clockwork-logon-settings-");
        var path = Path.Combine(directory.FullName, "config.json");
        var config = RootConfig.Default();
        config.Settings.CheckUpdates = true;
        ConfigStore.Write(config, path);
        StartupMode mode = elevated ? StartupMode.Administrator : StartupMode.Plain;
        StartupMode otherMode = elevated ? StartupMode.Plain : StartupMode.Administrator;
        StartupMode observedMode = mode;
        bool readUnavailable = false;
        var startupChanges = new List<StartupOperation>();
        MainWindow? window = null;
        try
        {
            host.Invoke(() =>
            {
                window = new MainWindow(config, () => ConfigStore.Write(config, path))
                {
                    AllowClose = true, ShowActivated = false, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000, Top = -32000
                };
                window.Show();
                window.AutostartApplyBtn.IsEnabledChanged += (_, _) =>
                {
                    if (window.AutostartApplyBtn.IsEnabled) refreshed.TrySetResult();
                };
                window.AutostartRefreshBtn.IsEnabledChanged += (_, _) =>
                {
                    if (!window.AutostartRefreshBtn.IsEnabled) return;
                    switch (startupChanges.Count)
                    {
                        case 0 when readUnavailable: unknownRefreshed.TrySetResult(); break;
                        case 0 when refreshed.Task.IsCompleted: draftRefreshed.TrySetResult(); break;
                        case 1: repaired.TrySetResult(); break;
                        case 2: applied.TrySetResult(); break;
                    }
                };
                window.EnableAutostartSettings(() =>
                {
                    entered.TrySetResult(host.Dispatcher.CheckAccess());
                    if (!release.Wait(timeout)) throw new TimeoutException("Startup query was never released");
                    if (readUnavailable) return null;
                    return new StartupState(observedMode, NeedsRepair: startupChanges.Count == 0,
                        HasAdministratorTask: observedMode == StartupMode.Administrator);
                }, operation =>
                {
                    startupChanges.Add(operation);
                    if (startupChanges.Count == 2) observedMode = otherMode;
                    return Task.FromResult(new StartupResult(StartupOutcome.Unchanged));
                });
                window.Tabs.SelectedItem = window.TabSettings;
                window.UpdateLayout();
            });

            Assert.False(await entered.Task.WaitAsync(timeout));
            host.Invoke(() =>
            {
                Assert.False(window!.AutostartApplyBtn.IsEnabled);
                window.AutostartApplyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var toggle = window.CheckUpdatesChk;
                Assert.True(toggle.IsVisible);
                Assert.True(toggle.IsEnabled);
                Assert.True(toggle.IsChecked);
                toggle.IsChecked = false;
                toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });
            Assert.True(File.Exists(path));
            Assert.False(ConfigStore.Read(path, out _, out var unreadable).Settings.CheckUpdates);
            Assert.False(unreadable);
            Assert.False(refreshed.Task.IsCompleted);
            Assert.Empty(startupChanges);

            release.Set();
            await refreshed.Task.WaitAsync(timeout);
            // IsEnabledChanged fires inside the refresh. Check the result on the next dispatcher turn.
            host.Invoke(() =>
            {
                Assert.Equal((int)mode, window!.AutostartModeCombo.SelectedIndex);
                Assert.Equal(Strings.Get("Autostart_Repair"), window.AutostartApplyBtn.Content);
                Assert.Empty(startupChanges);
                window.AutostartModeCombo.SelectedIndex = (int)otherMode;
                Assert.Equal(Strings.Get("Autostart_Apply"), window.AutostartApplyBtn.Content);
                Assert.Empty(startupChanges);
                readUnavailable = true;
                window.AutostartRefreshBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });
            await unknownRefreshed.Task.WaitAsync(timeout);
            host.Invoke(() =>
            {
                Assert.Equal((int)otherMode, window!.AutostartModeCombo.SelectedIndex);
                Assert.False(window.AutostartModeCombo.IsEnabled);
                Assert.False(window.AutostartApplyBtn.IsEnabled);
                window.AutostartApplyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Empty(startupChanges);
                readUnavailable = false;
                window.AutostartRefreshBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });
            await draftRefreshed.Task.WaitAsync(timeout);
            host.Invoke(() =>
            {
                Assert.Equal((int)otherMode, window!.AutostartModeCombo.SelectedIndex);
                Assert.Equal(Strings.Get("Autostart_Apply"), window.AutostartApplyBtn.Content);
                Assert.True(window.AutostartApplyBtn.IsEnabled);
                Assert.Empty(startupChanges);
                window.AutostartModeCombo.SelectedIndex = (int)mode;
                Assert.Equal(Strings.Get("Autostart_Repair"), window.AutostartApplyBtn.Content);
                window.AutostartApplyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });
            await repaired.Task.WaitAsync(timeout);
            host.Invoke(() =>
            {
                Assert.Equal(expectedOperation, Assert.Single(startupChanges));
                Assert.False(window!.AutostartApplyBtn.IsEnabled);
                window.AutostartModeCombo.SelectedIndex = (int)otherMode;
                Assert.Equal(Strings.Get("Autostart_Apply"), window.AutostartApplyBtn.Content);
                Assert.Single(startupChanges);
                window.AutostartApplyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            });
            await applied.Task.WaitAsync(timeout);
            host.Invoke(() =>
            {
                Assert.Equal(new[] { expectedOperation, elevated ? StartupOperation.Plain : StartupOperation.Install }, startupChanges);
                Assert.Equal((int)otherMode, window!.AutostartModeCombo.SelectedIndex);
                Assert.False(window.AutostartApplyBtn.IsEnabled);
            });
        }
        finally
        {
            release.Set();
            host.Invoke(() => window?.Close());
            directory.Delete(recursive: true);
        }
    }
}
