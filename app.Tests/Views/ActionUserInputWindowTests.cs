using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Tests.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using FlowDirection = System.Windows.FlowDirection;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionUserInputWindowTests(WpfHost host)
{
    private static ActionUserInputWindow Window(ActionUserInputRequest request, Func<bool>? cancelled = null)
        => new(request, cancelled ?? (() => false), placeWindow: false) { ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual };
    private static TextBox Value(ActionUserInputWindow window) => (TextBox)window.FindName("ValueBox");
    private static void Accept(ActionUserInputWindow window) => ((Button)window.FindName("AcceptButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [Theory] [InlineData("text", "answer")] [InlineData("multiline", "line1\nline2")] [InlineData("number", "12.5")] [InlineData("date_time", "2026-11-12 09:10:11")]
    public void Owned_modal_returns_input_without_changing_foreground(string type, string value) => host.Invoke(() =>
    {
        var owner = new System.Windows.Window { ShowActivated = false, Left = -10000, Top = -10000, Width = 200, Height = 200 };
        nint foreground = Win32.GetForegroundWindow(); owner.Show(); Exception? failure = null;
        var pending = owner.Dispatcher.BeginInvoke(() => {
            ActionUserInputWindow? window = null;
            try
            {
                window = System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>().Single(w => w.IsVisible && w.Owner == owner);
                Assert.Same(owner, window.Owner); Assert.False(window.ShowActivated); Assert.Equal(type == "multiline", Value(window).AcceptsReturn);
                Value(window).Text = value; Accept(window);
            }
            catch (Exception error) { failure = error; window?.Close(); }
        }, DispatcherPriority.ContextIdle);
        try
        {
            var reply = ActionUserInputWindow.Prompt(ActionUserInputTests.Request(type), () => false, owner, manageForeground: false);
            Assert.Null(failure); Assert.Equal(new(true, value), reply); DesktopForegroundChecks.AssertUnchanged(foreground, Win32.GetForegroundWindow());
        }
        finally { pending.Abort(); owner.Close(); }
    });
    [Theory] [InlineData("text")] [InlineData("number")] [InlineData("date_time")]
    public void Required_or_invalid_value_keeps_the_dialog_open_and_valid_edit_clears_the_error(string type) => host.Invoke(() =>
    {
        var window = Window(ActionUserInputTests.Request(type) with { Required = true });
        try
        {
            window.Show(); Accept(window); Assert.True(window.IsVisible); Assert.False(window.Reply.Accepted);
            Assert.NotEmpty(((TextBlock)window.FindName("ErrorText")).Text);
            Value(window).Text = type == "date_time" ? "2026-11-12" : type == "number" ? "12.5" : "valid";
            Assert.Empty(((TextBlock)window.FindName("ErrorText")).Text); Accept(window); Assert.True(window.Reply.Accepted); Assert.False(window.IsVisible);
        }
        finally { if (window.IsVisible) window.Close(); }
    });
    [Fact]
    public void Regex_validation_is_visible_and_optional_empty_can_be_confirmed() => host.Invoke(() =>
    {
        var window = Window(ActionUserInputTests.Request() with { Pattern = "^[0-9]+$", DefaultValue = "abc" });
        try
        {
            window.Show(); Accept(window); Assert.True(window.IsVisible); Assert.NotEmpty(((TextBlock)window.FindName("ErrorText")).Text);
            Value(window).Text = ""; Accept(window); Assert.Equal(new(true), window.Reply);
        }
        finally { if (window.IsVisible) window.Close(); }
    });
    [Fact]
    public void Calendar_updates_the_date_preserving_time_and_tracks_manual_text_or_clear() => host.Invoke(() =>
    {
        var window = Window(ActionUserInputTests.Request("date_time") with { DefaultValue = "2026-11-12 09:10:11" });
        try
        {
            window.Show(); var calendar = (DatePicker)window.FindName("Calendar"); Assert.Equal(new DateTime(2026,11,12), calendar.SelectedDate);
            calendar.SelectedDate = new DateTime(2027,1,2);
            Assert.True(ActionUserInput.TryDate(Value(window).Text, System.Globalization.CultureInfo.GetCultureInfo("en-US"), out var changed)); Assert.Equal(new DateTime(2027,1,2,9,10,11), changed);
            Value(window).Text = "2028-03-04 05:06:07"; Assert.Equal(new DateTime(2028,3,4), calendar.SelectedDate);
            calendar.SelectedDate = null; Assert.Equal("", Value(window).Text); Accept(window); Assert.Equal(new(true), window.Reply);
        }
        finally { if (window.IsVisible) window.Close(); }
    });
    [Fact]
    public void Calendar_changes_keep_subsecond_precision_and_UTC_kind_in_regional_UI() => host.Invoke(() =>
    {
        var initial = new DateTime(2026,11,12,9,10,11,DateTimeKind.Utc).AddTicks(1234567);
        var window = Window(ActionUserInputTests.Request("date_time", "ar-SA") with { DefaultValue = initial.ToString("O", System.Globalization.CultureInfo.InvariantCulture) });
        try
        {
            window.Show(); ((DatePicker)window.FindName("Calendar")).SelectedDate = new DateTime(2027,2,3);
            Assert.True(ActionUserInput.TryDate(Value(window).Text, System.Globalization.CultureInfo.GetCultureInfo("ar-SA"), out var changed));
            Assert.Equal(initial.TimeOfDay, changed.TimeOfDay); Assert.Equal(DateTimeKind.Utc, changed.Kind); Assert.Equal(new DateTime(2027,2,3), changed.Date);
            Accept(window); Assert.True(window.Reply.Accepted);
        }
        finally { if (window.IsVisible) window.Close(); }
    });
    [Fact]
    public void Font_and_IME_preferences_are_scoped_to_the_input_control() => host.Invoke(() =>
    {
        var window = Window(ActionUserInputTests.Request("multiline") with { FontSize = 22, FontFamily = "Consolas, Segoe UI", ImeState = "OFF" });
        try
        {
            window.Show(); window.UpdateLayout(); Assert.Equal(22d, Value(window).FontSize); Assert.Contains("Consolas", Value(window).FontFamily.Source);
            Assert.Equal(InputMethodState.Off, InputMethod.GetPreferredImeState(Value(window)));
            Assert.True(Value(window).ActualHeight > 32); Assert.False(window.Topmost);
        }
        finally { window.Close(); }
        var date = Window(ActionUserInputTests.Request("date_time") with { FontSize = 100, FontFamily = "Consolas" });
        try { Assert.NotEqual(100d, Value(date).FontSize); Assert.Equal(FlowDirection.LeftToRight, Value(date).FlowDirection); }
        finally { date.Close(); }
    });
    [Theory] [InlineData(false, false)] [InlineData(true, false)] [InlineData(true, true)]
    public void Multiline_return_policy_preserves_Shift_newline_and_IME_processed_keys(bool submit, bool shift)
    {
        var request = ActionUserInputTests.Request("multiline") with { SubmitWithReturn = submit };
        Assert.Equal(submit && !shift, ActionUserInputWindow.ShouldSubmit(request, Key.Return, shift ? ModifierKeys.Shift : ModifierKeys.None));
        Assert.False(ActionUserInputWindow.ShouldSubmit(request, Key.ImeProcessed, ModifierKeys.None));
        Assert.False(ActionUserInputWindow.ShouldSubmit(request with { Type = "text" }, Key.Return, ModifierKeys.None));
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Deactivation_cancels_only_when_requested_and_does_not_reenter_close(bool close) => host.Invoke(() =>
    {
        var window = Window(ActionUserInputTests.Request() with { CloseOnDeactivated = close });
        try { window.Show(); window.CloseIfDeactivated(); Assert.Equal(!close, window.IsVisible); Assert.False(window.Reply.Accepted); }
        finally { if (window.IsVisible) window.Close(); }
    });
    [Fact]
    public void Instance_stop_closes_its_modal_and_never_returns_the_unconfirmed_default() => host.Invoke(() =>
    {
        var owner = new System.Windows.Window { ShowActivated = false, Left = -10000, Top = -10000, Width = 200, Height = 200 }; owner.Show(); bool cancelled = false;
        owner.Dispatcher.BeginInvoke(() => cancelled = true, DispatcherPriority.ContextIdle);
        try { Assert.Throws<OperationCanceledException>(() => ActionUserInputWindow.Prompt(ActionUserInputTests.Request() with { DefaultValue = "secret" }, () => cancelled, owner, manageForeground: false)); }
        finally { owner.Close(); }
        Assert.Empty(System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>());
    });
    [Fact]
    public void Cancellation_waits_for_the_owned_help_modal_to_unwind() => host.Invoke(() =>
    {
        var owner = new System.Windows.Window { ShowActivated = false, Left = -10000, Top = -10000, Width = 200, Height = 200 }; owner.Show(); bool cancelled = false; Exception? failure = null;
        owner.Dispatcher.BeginInvoke(() => {
            try
            {
                var input = System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>().Single();
                owner.Dispatcher.BeginInvoke(() => {
                    try { Assert.False(Win32.IsWindowEnabled(new WindowInteropHelper(input).Handle)); cancelled = true; }
                    catch (Exception error) { failure = error; cancelled = true; }
                }, DispatcherPriority.ContextIdle);
                ((Button)input.FindName("HelpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            catch (Exception error) { failure = error; cancelled = true; }
        }, DispatcherPriority.ContextIdle);
        try { Assert.Throws<OperationCanceledException>(() => ActionUserInputWindow.Prompt(ActionUserInputTests.Request() with { Help = "# Help\n\n**Details**", CloseOnDeactivated = true }, () => cancelled, owner, manageForeground: false)); }
        finally { owner.Close(); }
        Assert.Null(failure); Assert.Empty(System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>()); Assert.Empty(System.Windows.Application.Current.Windows.OfType<ActionMessageBoxWindow>());
    });
    [Theory] [InlineData(FlowDirection.LeftToRight)] [InlineData(FlowDirection.RightToLeft)]
    public void Long_prompt_large_font_and_small_window_keep_the_footer_outside_the_scrolling_body(FlowDirection direction) => host.Invoke(() =>
    {
        var request = ActionUserInputTests.Request("multiline") with { Prompt = string.Join('\n', Enumerable.Repeat("A very long prompt / رسالة طويلة", 300)), FontSize = 48, DefaultValue = string.Join('\n', Enumerable.Repeat("Input", 200)) };
        var window = Window(request); window.FlowDirection = direction;
        try
        {
            window.Show(); window.MaxHeight = 432; window.Height = 260; window.Width = 320; window.UpdateLayout();
            var body = (ScrollViewer)window.FindName("BodyScroll"); var accept = (Button)window.FindName("AcceptButton");
            Assert.True(body.ActualHeight > 0); Assert.True(body.ViewportHeight < body.ExtentHeight);
            Assert.InRange(accept.TranslatePoint(new System.Windows.Point(0, accept.ActualHeight), window).Y, 0, window.ActualHeight);
            Assert.True(((Button)window.FindName("CancelButton")).ActualWidth > 0);
        }
        finally { window.Close(); }
    });
    [Fact]
    public void Editor_mode_switches_restore_bindings_and_save_only_active_ports() => host.Invoke(() =>
    {
        var editor = new ActionProgramWindow(ActionUserInputTests.Program("number")) { ShowActivated = false, Left = -10000, Top = -10000, WindowStartupLocation = WindowStartupLocation.Manual, FlowDirection = FlowDirection.RightToLeft };
        try
        {
            editor.Show(); editor.UpdateLayout();
            StackPanel Fields() => (StackPanel)editor.FindName("ParameterPanel");
            ComboBox Mode() => Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:type"));
            Assert.Equal("number", Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "numberValue")).SelectedValue);
            Assert.Equal(FlowDirection.LeftToRight, Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "defaultValue")).FlowDirection);
            Mode().SelectedValue = "date_time";
            Assert.DoesNotContain(Fields().Children.OfType<TextBox>(), t => Equals(t.Tag, "pattern") || Equals(t.Tag, "fontsize"));
            Assert.DoesNotContain(Fields().Children.OfType<ComboBox>(), c => Equals(c.Tag, "numberValue"));
            Assert.Equal("date", Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "datetimeValue")).SelectedValue);
            Assert.Equal(FlowDirection.LeftToRight, Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "defaultValue")).FlowDirection);
            Mode().SelectedValue = "text"; Assert.Equal(FlowDirection.RightToLeft, Fields().Children.OfType<TextBox>().Single(t => Equals(t.Tag, "defaultValue")).FlowDirection);
            Mode().SelectedValue = "number"; Assert.Equal("number", Fields().Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "numberValue")).SelectedValue);
            Mode().SelectedValue = "date_time";
            typeof(ActionProgramWindow).GetMethod("PrepareSave", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, null);
            Assert.False(editor.Program.Steps[0].Inputs.ContainsKey("fontsize")); Assert.False(editor.Program.Steps[0].Outputs.ContainsKey("numberValue")); Assert.True(editor.Program.Steps[0].Outputs.ContainsKey("datetimeValue"));
        }
        finally { editor.Close(); }
    });
    [Fact]
    public void Production_foreground_path_is_refused_in_the_test_host() => host.Invoke(() =>
    {
        Assert.Throws<InvalidOperationException>(() => ActionUserInputWindow.Prompt(ActionUserInputTests.Request(), () => false));
        Assert.Empty(System.Windows.Application.Current.Windows.OfType<ActionUserInputWindow>());
    });
}
