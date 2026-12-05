using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public sealed class NativeForegroundWindowTests(WpfHost host)
{
    [Theory]
    [InlineData("custom-text-tool")]
    [InlineData("message-default")]
    [InlineData("message-custom")]
    [InlineData("monitor-osd")]
    [InlineData("notification")]
    [InlineData("process-caption")]
    [InlineData("selection")]
    [InlineData("selection-button")]
    [InlineData("selection-menus")]
    [InlineData("selection-key")]
    [InlineData("action-picker")]
    [InlineData("text-editor")]
    [InlineData("input-text")]
    [InlineData("input-multiline")]
    [InlineData("input-number")]
    [InlineData("input-date")]
    [InlineData("explorer-navigation")]
    [InlineData("file-dialog-cancellation")]
    [InlineData("shell-selection")]
    [InlineData("dpi-context")]
    public async Task The_same_behavior_preserves_foreground_on_an_isolated_desktop(string scenario)
    {
        DesktopForegroundChecks.RequireIsolated();
        switch (scenario)
        {
            case "custom-text-tool": await new ActionCustomTextToolsWindowTests(host).Custom_tool_runs_off_dispatcher_and_returns_selection_to_the_owned_window(); break;
            case "message-default": new ActionMessageBoxWindowTests(host).Owned_modal_answer_returns_the_actual_value_without_changing_foreground("default"); break;
            case "message-custom": new ActionMessageBoxWindowTests(host).Owned_modal_answer_returns_the_actual_value_without_changing_foreground("custom"); break;
            case "monitor-osd": new ActionMonitorOsdWindowTests(host).Initial_render_does_not_write_and_unreadable_devices_are_disabled_without_stealing_foreground(); break;
            case "notification": new ActionNotificationWindowTests(host).Center_is_nonactivating_and_applies_defaults_without_reusing_legacy_toast_minimums(); break;
            case "process-caption": new ActionProcessEditorTests(host).An_owned_nonactivating_window_can_supply_a_pinned_process_and_its_main_caption(); break;
            case "selection": new ActionSelectWindowTests(host).Position_is_saved_before_HWND_destruction_and_no_focus_mode_is_nonactivating(); break;
            case "selection-button": new ActionSelectWindowTests(host).Mouse_only_global_button_is_not_focusable_and_returns_the_current_selection(false); break;
            case "selection-menus": new ActionSelectWindowTests(host).Mouse_only_popup_lifetime_is_nonactivating_and_closes_with_its_window(); break;
            case "selection-key": new ActionSelectWindowTests(host).Matching_identifier_replaces_only_the_live_selection_without_confirming_it(); break;
            case "action-picker": new ActionTextToolsWindowTests(host).Owned_action_picker_filters_duplicate_names_and_applies_or_cancels_the_actual_receipt("SelectActionId","ttmode:all",false); break;
            case "text-editor": new ActionTextToolsWindowTests(host).Owned_editor_accepts_empty_without_touching_foreground_or_configuration(); break;
            case "input-text": new ActionUserInputWindowTests(host).Owned_modal_returns_input_without_changing_foreground("text", "answer"); break;
            case "input-multiline": new ActionUserInputWindowTests(host).Owned_modal_returns_input_without_changing_foreground("multiline", "line1\nline2"); break;
            case "input-number": new ActionUserInputWindowTests(host).Owned_modal_returns_input_without_changing_foreground("number", "12.5"); break;
            case "input-date": new ActionUserInputWindowTests(host).Owned_modal_returns_input_without_changing_foreground("date_time", "2026-11-12 09:10:11"); break;
            case "explorer-navigation": new ExplorerPathOwnedTests(host).Native_same_browser_navigation_changes_only_the_owned_control_without_activating_it(); break;
            case "file-dialog-cancellation": new OwnedFileDialogCancellationTests(host).Cancellation_closes_only_the_new_dialog_owned_by_this_request(); break;
            case "shell-selection": new ShellFileSelectionOwnedTests(host).Owned_shell_view_reads_sets_and_clears_only_a_temporary_folder_without_activation(); break;
            case "dpi-context": new Native.ActionScriptContextNativeTests().Dpi_query_uses_the_points_monitor_and_restores_the_calling_thread_context(); break;
            default: throw new ArgumentOutOfRangeException(nameof(scenario));
        }
    }
}
