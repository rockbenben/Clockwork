using System.Windows;
using System.Windows.Controls;
using Clockwork.Engine;
using Clockwork.I18n;

namespace Clockwork;

public partial class MainWindow
{
    private StartupState? _startupState;
    private bool _startupSettingsEnabled;
    private bool _readingOrChangingStartup;
    private bool _startupReadAttempted;

    private Func<StartupState?> _readStartup = ElevatedStartup.ReadState;
    private Func<StartupOperation, Task<StartupResult>> _changeStartup =
        operation => ElevatedStartup.ChangeAsync(operation, ElevatedStartup.Options);

    internal void EnableAutostartSettings(Func<StartupState?>? read = null,
        Func<StartupOperation, Task<StartupResult>>? change = null)
    {
        // Attach only to the resident shell. Smoke tests and editors constructing MainWindow
        // in isolation must not query or change the user's startup entries.
        if (read is not null) _readStartup = read;
        if (change is not null) _changeStartup = change;
        _startupSettingsEnabled = true;
        Tabs.SelectionChanged += async (_, e) =>
        {
            if (ReferenceEquals(e.Source, Tabs) && Tabs.SelectedItem == TabSettings && !_startupReadAttempted)
                await RefreshAutostartAsync();
        };
        if (Tabs.SelectedItem == TabSettings)
            _ = RefreshAutostartAsync();
    }

    private void UpdateAutostartControls()
    {
        AutostartModeCombo.IsEnabled = !_readingOrChangingStartup && _startupState is not null;
        AutostartRefreshBtn.IsEnabled = _startupSettingsEnabled && !_readingOrChangingStartup;
        bool repair = _startupState is { NeedsRepair: true } current && (int)current.Mode == AutostartModeCombo.SelectedIndex;
        AutostartApplyBtn.IsEnabled = AutostartModeCombo.IsEnabled && AutostartModeCombo.SelectedIndex >= 0 &&
            (repair || AutostartModeCombo.SelectedIndex != (int?)_startupState?.Mode);
        AutostartApplyBtn.Content = Strings.Get(repair ? "Autostart_Repair" : "Autostart_Apply");
    }

    private void AutostartMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (AutostartApplyBtn is not null)
            UpdateAutostartControls();
    }

    private async void AutostartRefresh_Click(object sender, RoutedEventArgs e) => await RefreshAutostartAsync();

    private async Task RefreshAutostartAsync()
    {
        if (!_startupSettingsEnabled || _readingOrChangingStartup) return;
        int selectedMode = AutostartModeCombo.SelectedIndex;
        int? draftMode = selectedMode >= 0 && selectedMode != (int?)_startupState?.Mode ? selectedMode : null;
        _startupReadAttempted = true;
        _readingOrChangingStartup = true;
        UpdateAutostartControls();
        AutostartStatus.Text = Strings.Get("Update_Checking");
        await ReadAutostartAsync(draftMode);
        _readingOrChangingStartup = false;
        UpdateAutostartControls();
    }

    private async Task ReadAutostartAsync(int? draftMode = null)
    {
        _startupState = null;
        string status = StartupUnconfirmed();
        try
        {
            if (!ElevatedStartup.IsHelperPending)
                _startupState = await Task.Run(_readStartup);
        }
        catch (Exception error)
        {
            LogStartupIssue(error, "read");
            status = ElevatedStartup.Classify(error) switch
            {
                StartupFailure.AccessDenied => StartupUnconfirmed("Autostart_AccessDenied"),
                StartupFailure.OwnershipConflict => StartupUnconfirmed("Autostart_Conflict"),
                _ => status
            };
        }
        AutostartModeCombo.SelectedIndex = draftMode ?? (int?)_startupState?.Mode ?? -1;
        AutostartStatus.Text = _startupState switch
        {
            null => status,
            { NeedsRepair: true } => Strings.Get("Autostart_NeedsRepair"),
            _ => ""
        };
    }

    private async void AutostartApply_Click(object sender, RoutedEventArgs e)
    {
        if (_readingOrChangingStartup || _startupState is not { } state || AutostartModeCombo.SelectedIndex < 0)
            return;
        var mode = (StartupMode)AutostartModeCombo.SelectedIndex;
        if (mode == state.Mode && !state.NeedsRepair) return;
        var operation = mode switch
        {
            StartupMode.Off => StartupOperation.Uninstall,
            StartupMode.Plain => StartupOperation.Plain,
            _ => mode == state.Mode ? StartupOperation.Repair : StartupOperation.Install
        };
        _readingOrChangingStartup = true;
        UpdateAutostartControls();
        AutostartStatus.Text = Strings.Get("Autostart_Applying");
        var result = await _changeStartup(operation);
        if (result.Outcome is StartupOutcome.Failed or StartupOutcome.Uncertain)
            LogStartupIssue(new InvalidOperationException(result.Detail), operation.ToString());
        if (result.Outcome == StartupOutcome.Uncertain || result.Failure == StartupFailure.RollbackIncomplete)
        {
            _startupState = null;
            AutostartStatus.Text = result.Failure == StartupFailure.RollbackIncomplete
                ? StartupUnconfirmed("Autostart_RollbackIncomplete") : StartupUnconfirmed();
        }
        else
        {
            await ReadAutostartAsync(result.Outcome == StartupOutcome.Cancelled ? null : (int)mode);
            if (result.Outcome == StartupOutcome.Failed && _startupState is not null)
            {
                AutostartStatus.Text = result.Failure switch
                {
                    StartupFailure.AccountMismatch => Strings.Get("Autostart_Account"),
                    StartupFailure.AccessDenied => StartupUnconfirmed("Autostart_AccessDenied"),
                    StartupFailure.OwnershipConflict => StartupUnconfirmed("Autostart_Conflict"),
                    _ => StartupUnconfirmed("Autostart_ChangeFailed")
                };
            }
        }
        _readingOrChangingStartup = false;
        UpdateAutostartControls();
    }

    private static string StartupUnconfirmed(string key = "Autostart_Unconfirmed") =>
        Strings.Lf(key, Program.StartupLogDirectory);

    private static void LogStartupIssue(Exception error, string stage)
    {
        if (AppInstance is not { } app) return;
        app.AppendErrorLog($"startup {stage}: {error}");
        _ = Task.Run(() =>
        {
            try { Program.LogStartupHelperError(new InvalidOperationException($"Startup {stage}", error)); }
            catch (Exception loggingError) { app.AppendErrorLog($"startup diagnostic log: {loggingError}"); }
        });
    }
}
