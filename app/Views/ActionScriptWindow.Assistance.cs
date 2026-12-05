using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using ToolTip = System.Windows.Controls.ToolTip;

namespace Clockwork.Views;

public partial class ActionScriptWindow
{
    private static readonly RoutedCommand CompleteCommand = new(nameof(CompleteCommand), typeof(ActionScriptWindow));
    private static readonly RoutedCommand SignatureCommand = new(nameof(SignatureCommand), typeof(ActionScriptWindow));
    private ActionScriptLanguage? _language;
    private ActionScriptLanguage.Completion? _completion;
    private bool _hintQueued;
    private bool _refreshCompletion;
    private readonly ToolTip _sourceTip = new() { MaxWidth = 600, MaxHeight = 240, FlowDirection = System.Windows.FlowDirection.LeftToRight };
    private ActionScriptLanguage LanguageModel => _language ??= new(SourceBox.Text);

    private void InitializeAssistance()
    {
        CommandBindings.Add(new CommandBinding(CompleteCommand, (_, _) => ShowCompletions(), (_, e) => e.CanExecute = !_running && !SourceBox.IsReadOnly));
        CommandBindings.Add(new CommandBinding(SignatureCommand, (_, _) => ShowSignatures()));
        InputBindings.Add(new KeyBinding(CompleteCommand, Key.Space, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(SignatureCommand, Key.Space, ModifierKeys.Control | ModifierKeys.Shift));
        SourceBox.TextChanged += (_, _) => { _language = null; CloseAssistance(); };
        SourceBox.TextArea.TextEntering += (_, _) => _refreshCompletion = CompletionList.Visibility == Visibility.Visible;
        SourceBox.TextArea.TextEntered += (_, e) => {
            bool refresh = _refreshCompletion; _refreshCompletion = false;
            if (e.Text == "." || refresh) ShowCompletions();
        };
        SourceBox.TextArea.Caret.PositionChanged += (_, _) => { if (_completion != null) CloseAssistance(); QueueSignature(); };
        SourceBox.PreviewKeyDown += AssistanceKeyDown;
        CompletionList.PreviewKeyDown += AssistanceKeyDown;
        SourceBox.MouseHover += (_, e) => {
            var point = SourceBox.GetPositionFromPoint(e.GetPosition(SourceBox));
            if (point == null) return;
            ShowSourceTip(SourceBox.Document.GetOffset(point.Value.Location));
        };
        SourceBox.MouseHoverStopped += (_, _) => _sourceTip.IsOpen = false;
        SourceBox.TextArea.LostKeyboardFocus += (_, _) => _sourceTip.IsOpen = false;
        AssistancePanel.IsVisibleChanged += (_, _) => UpdateSearchHeight();
        SearchScroll.IsVisibleChanged += (_, _) => UpdateSearchHeight();
        Closed += (_, _) => { _sourceTip.IsOpen = false; _language = null; };
    }
    private void CompleteSource(object sender, RoutedEventArgs e) => ShowCompletions();
    private void ShowCompletions()
    {
        if (_closed || _running || SourceBox.IsReadOnly) return;
        _completion = LanguageModel.Complete(SourceBox.CaretOffset);
        if (_completion.Items.Length == 0) { CloseAssistance(); return; }
        Tabs.SelectedIndex = 0; SearchScroll.Visibility = Visibility.Collapsed;
        CompletionList.ItemsSource = _completion.Items; CompletionList.SelectedIndex = 0;
        SignatureScroll.Visibility = Visibility.Collapsed; CompletionList.Visibility = AssistancePanel.Visibility = Visibility.Visible;
        SourceBox.Focus(); UpdateSearchHeight();
    }
    private void AcceptCompletionClick(object sender, MouseButtonEventArgs e) { AcceptCompletion(); e.Handled = true; }
    private void AcceptCompletion()
    {
        if (_running || SourceBox.IsReadOnly || _completion == null || CompletionList.SelectedItem is not ActionScriptLanguage.Item item) return;
        var span = _completion; CloseAssistance();
        SourceBox.Document.BeginUpdate();
        try { SourceBox.Document.Replace(span.Start, span.Length, item.Text); }
        finally { SourceBox.Document.EndUpdate(); }
        SourceBox.Select(span.Start + item.Text.Length, 0); SourceBox.Focus();
    }
    private void AssistanceKeyDown(object sender, KeyEventArgs e)
    {
        if (CompletionList.Visibility == Visibility.Visible)
        {
            if (e.Key is Key.Enter or Key.Tab) { AcceptCompletion(); e.Handled = true; }
            else if (e.Key is Key.Up or Key.Down)
            {
                CompletionList.SelectedIndex = Math.Clamp(CompletionList.SelectedIndex + (e.Key == Key.Up ? -1 : 1), 0, CompletionList.Items.Count - 1);
                CompletionList.ScrollIntoView(CompletionList.SelectedItem); e.Handled = true;
            }
        }
        if (e.Key == Key.Escape && AssistancePanel.Visibility == Visibility.Visible) { CloseAssistance(); SourceBox.Focus(); e.Handled = true; }
    }
    private void QueueSignature()
    {
        if (_hintQueued || _closed) return;
        _hintQueued = true;
        Dispatcher.BeginInvoke(() => {
            _hintQueued = false;
            if (!_closed && CompletionList.Visibility != Visibility.Visible && SourceBox.IsKeyboardFocusWithin) ShowSignatures();
        }, DispatcherPriority.Background);
    }
    private void ShowSignatures()
    {
        if (_closed) return;
        string[] signatures = LanguageModel.Signatures(SourceBox.CaretOffset);
        if (signatures.Length == 0) { CloseAssistance(); return; }
        _completion = null; CompletionList.Visibility = Visibility.Collapsed; CompletionList.ItemsSource = null;
        SignatureText.Text = string.Join("\n", signatures); SignatureScroll.Visibility = AssistancePanel.Visibility = Visibility.Visible; UpdateSearchHeight();
    }
    private void ShowSourceTip(int offset)
    {
        var descriptions = LanguageModel.Describe(offset); _sourceTip.IsOpen = false;
        if (descriptions.Length == 0) return;
        _sourceTip.Content = new TextBlock { Text = string.Join("\n", descriptions), TextWrapping = TextWrapping.Wrap, FontFamily = SourceBox.FontFamily };
        _sourceTip.PlacementTarget = SourceBox; _sourceTip.IsOpen = true;
    }
    private void CloseAssistance()
    {
        _completion = null; CompletionList.ItemsSource = null;
        AssistancePanel.Visibility = CompletionList.Visibility = SignatureScroll.Visibility = Visibility.Collapsed;
        _sourceTip.IsOpen = false; UpdateSearchHeight();
    }
}
