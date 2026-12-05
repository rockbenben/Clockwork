using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Native;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Views;

public partial class ActionMessageBoxWindow : Window
{
    private readonly ActionMessageBoxRequest _request;
    private bool _answered, _stopping;
    public string Result { get; private set; }
    public ActionMessageBoxWindow(ActionMessageBoxRequest request)
    {
        InitializeComponent(); _request = request; Result = request.CloseResult; Title = request.Title;
        WindowSizing.FitToWorkArea(this); DarkWindow.Apply(this);
        MessageView.Document = request.Operation == "custom" && request.Message.StartsWith("MD:", StringComparison.Ordinal)
            ? ActionMessageContent.Markdown(request.Message[3..])
            : new FlowDocument(new Paragraph(new Run(request.Message)));
        MessageView.Document.PagePadding = new Thickness(0);
        MessageView.Document.FontFamily = FontFamily; MessageView.Document.FontSize = FontSize;
        MessageView.Document.Foreground = Foreground;
        MessageView.Document.SetBinding(FlowDocument.FlowDirectionProperty, new System.Windows.Data.Binding(nameof(FlowDirection)) { Source = this });
        MessageIcon.Content = ActionMessageContent.Icon(request.Icon, 32, Foreground);
        MessageIcon.Visibility = MessageIcon.Content == null ? Visibility.Collapsed : Visibility.Visible;
        bool assignedDefault = false;
        foreach (var definition in request.Buttons)
        {
            var content = new Grid();
            content.ColumnDefinitions.Add(new() { Width = GridLength.Auto });
            content.ColumnDefinitions.Add(new() { Width = new GridLength(1, GridUnitType.Star) });
            if (ActionMessageContent.Icon(definition.Icon, 16, Foreground) is { } icon)
            { icon.Margin = new Thickness(0, 0, 6, 0); content.Children.Add(icon); }
            var caption = new AccessText { Text = AccessTextFor(definition), TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(caption, 1);
            content.Children.Add(caption);
            bool primary = !assignedDefault && request.DefaultButton.Length > 0 && definition.Value == request.DefaultButton;
            assignedDefault |= primary;
            var button = new Button { Content = content, Tag = definition.Value, ToolTip = definition.Tooltip.Length > 0 ? definition.Tooltip : null,
                ContentTemplate = null, IsDefault = primary, MaxWidth = 440, Margin = new Thickness(3), Style = (Style)FindResource(primary ? "DialogPrimaryButton" : "DialogButton") };
            System.Windows.Automation.AutomationProperties.SetName(button, definition.Title);
            button.Click += (_, _) => { Result = definition.Value; _answered = true; Close(); };
            ButtonsPanel.Children.Add(button);
        }
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { e.Handled = true; Close(); } };
    }
    internal static string AccessTextFor(ActionMessageButton button)
        => button.Title.Replace("_", "__", StringComparison.Ordinal) + (button.AccessKey is { } key ? " (_" + key + ")" : "");
    protected override void OnClosing(CancelEventArgs e)
    {
        // Yes/No has no cancellation result. A stopped invocation still owns and closes its modal.
        if (!_answered && !_stopping && _request.Operation == "default" && _request.CloseResult.Length == 0) e.Cancel = true;
        base.OnClosing(e);
    }
    internal void Stop() { _stopping = true; Close(); }

    public static string Prompt(ActionMessageBoxRequest request, Func<bool> cancelled, Window? owner = null, bool manageForeground = true)
    {
        if (cancelled()) throw new OperationCanceledException();
        if (manageForeground && Win32.InTestHost) throw new InvalidOperationException("Message dialogs in tests require an explicit nonactivating presenter.");
        using var focus = manageForeground && request.RestoreFocus ? ActionDialogFocus.Capture() : null;
        var window = new ActionMessageBoxWindow(request);
        owner ??= System.Windows.Application.Current?.Windows.Cast<Window>().LastOrDefault(w => w != window && w.IsActive && w.IsEnabled && w.WindowState != WindowState.Minimized);
        if (owner?.IsVisible == true) { window.Owner = owner; window.ShowInTaskbar = false; window.ShowActivated = owner.ShowActivated; }
        else if (manageForeground) window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        if (manageForeground) DialogForeground.Arm(window, cancelled);
        if (!manageForeground) { window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; window.Top = -10000; }
        bool restore = false;
        window.Closing += (_, e) => { if (!e.Cancel) restore = manageForeground && Win32.GetForegroundWindow() == new WindowInteropHelper(window).Handle; };
        var timer = new DispatcherTimer(DispatcherPriority.Normal, window.Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        timer.Tick += (_, _) => { if (cancelled() && Win32.IsWindowEnabled(new WindowInteropHelper(window).Handle)) window.Stop(); };
        timer.Start();
        try { window.ShowDialog(); if (cancelled()) throw new OperationCanceledException(); return window.Result; }
        finally { timer.Stop(); if (restore) focus?.Restore(new WindowInteropHelper(window).Handle, owner == null ? 0 : new WindowInteropHelper(owner).Handle); }
    }
}
