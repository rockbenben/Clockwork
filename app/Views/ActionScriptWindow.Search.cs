using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.I18n;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;

namespace Clockwork.Views;

public partial class ActionScriptWindow
{
    private int[] _searchMatches = [];
    private static readonly RoutedCommand NextMatchCommand = new(nameof(NextMatchCommand), typeof(ActionScriptWindow));
    private static readonly RoutedCommand PreviousMatchCommand = new(nameof(PreviousMatchCommand), typeof(ActionScriptWindow));
    private void InitializeSearch()
    {
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Find, (_, _) => OpenSearch(false)));
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Replace, (_, _) => OpenSearch(true)));
        CommandBindings.Add(new CommandBinding(NextMatchCommand, (_, _) => SelectMatch(false)));
        CommandBindings.Add(new CommandBinding(PreviousMatchCommand, (_, _) => SelectMatch(true)));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Find, Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Replace, Key.H, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(NextMatchCommand, Key.F3, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(PreviousMatchCommand, Key.F3, ModifierKeys.Shift));
        FindBox.TextChanged += (_, _) => RefreshSearch(); SourceBox.TextChanged += (_, _) => RefreshSearch();
        SourceBox.TextArea.SelectionChanged += (_, _) => UpdateSearchStatus();
        MatchCaseBox.Checked += (_, _) => RefreshSearch(); MatchCaseBox.Unchecked += (_, _) => RefreshSearch();
        FindBox.PreviewKeyDown += SearchKeyDown; ReplacementBox.PreviewKeyDown += SearchKeyDown;
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && SearchScroll.IsVisible) { CloseSearch(this, e); e.Handled = true; } };
        CodePane.SizeChanged += (_, _) => UpdateSearchHeight(); SearchToolbar.SizeChanged += (_, _) => UpdateSearchHeight();
        RefreshSearch();
    }
    private void UpdateSearchHeight()
    {
        double editorHeight = CodePane.ActualHeight - SearchToolbar.ActualHeight - SearchToolbar.Margin.Bottom;
        // Use spare width before giving up source lines in a short window.
        bool besideSource = SearchScroll.Visibility == Visibility.Visible && editorHeight < 200 && CodePane.ActualWidth >= 600;
        SearchColumn.Width = new GridLength(besideSource ? 300 : 0);
        Grid.SetColumn(SearchScroll, besideSource ? 1 : 0);
        Grid.SetRowSpan(SearchScroll, besideSource ? 3 : 1);
        SearchScroll.Margin = besideSource ? new Thickness(8, 0, 0, 0) : new Thickness(0, 0, 0, 6);

        double cap = Math.Clamp(editorHeight * 0.5, 20, 150);
        if (!besideSource && SearchScroll.Visibility == Visibility.Visible && AssistancePanel.Visibility == Visibility.Visible) cap *= 0.5;
        SearchScroll.MaxHeight = besideSource ? double.PositiveInfinity : cap;
        AssistancePanel.MaxHeight = cap;
    }
    private void OpenSearch(bool replace)
    {
        CloseAssistance();
        string selected = SourceBox.SelectedText;
        if (selected.Length > 0 && !selected.Contains('\r') && !selected.Contains('\n')) FindBox.Text = selected;
        Tabs.SelectedIndex = 0; SearchScroll.Visibility = Visibility.Visible; ReplacePanel.Visibility = replace ? Visibility.Visible : Visibility.Collapsed;
        RefreshSearch(); FindBox.Focus(); FindBox.SelectAll();
    }
    private void RefreshSearch()
    {
        _searchMatches = ActionSourceSearch.Matches(SourceBox.Text, FindBox.Text, MatchCaseBox.IsChecked == true);
        UpdateSearchStatus();
    }
    private void UpdateSearchStatus()
    {
        bool matches = _searchMatches.Length > 0;
        PreviousMatchButton.IsEnabled = NextMatchButton.IsEnabled = matches;
        ReplaceMatchButton.IsEnabled = ReplaceAllMatchesButton.IsEnabled = matches && !SourceBox.IsReadOnly && !_running;
        int index = SourceBox.SelectionLength == FindBox.Text.Length ? Array.BinarySearch(_searchMatches, SourceBox.SelectionStart) : -1;
        SearchStatus.FlowDirection = matches ? System.Windows.FlowDirection.LeftToRight : FlowDirection;
        SearchStatus.Text = FindBox.Text.Length == 0 ? "" : !matches ? Strings.Get("Picker_NoMatch")
            : Math.Max(0, index + 1).ToString(CultureInfo.CurrentCulture) + " / " + _searchMatches.Length.ToString(CultureInfo.CurrentCulture);
    }
    private bool SelectMatch(bool previous, bool focusSource = true)
    {
        if (FindBox.Text.Length == 0) { OpenSearch(false); return false; }
        Tabs.SelectedIndex = 0; SearchScroll.Visibility = Visibility.Visible;
        int index = ActionSourceSearch.Next(_searchMatches, SourceBox.SelectionStart, SourceBox.SelectionLength, FindBox.Text.Length, previous);
        if (index < 0) return false;
        RevealSource(index, FindBox.Text.Length);
        SourceBox.ScrollToLine(SourceBox.Document.GetLineByOffset(index).LineNumber);
        if (focusSource) SourceBox.Focus(); return true;
    }
    private void SearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) { CloseSearch(sender, e); e.Handled = true; }
        else if (e.Key == Key.Enter)
        {
            if (ReferenceEquals(sender, ReplacementBox) && Keyboard.Modifiers == ModifierKeys.None) ReplaceCurrentMatch(false);
            else SelectMatch((Keyboard.Modifiers & ModifierKeys.Shift) != 0, false);
            e.Handled = true;
        }
    }
    private void ShowFind(object sender, RoutedEventArgs e) => OpenSearch(false);
    private void ShowReplace(object sender, RoutedEventArgs e) => OpenSearch(true);
    private void FindNext(object sender, RoutedEventArgs e) => SelectMatch(false);
    private void FindPrevious(object sender, RoutedEventArgs e) => SelectMatch(true);
    private void CloseSearch(object sender, RoutedEventArgs e) { SearchScroll.Visibility = Visibility.Collapsed; SourceBox.Focus(); }
    private void ReplaceMatch(object sender, RoutedEventArgs e) => ReplaceCurrentMatch(true);
    private void ReplaceCurrentMatch(bool focusSource)
    {
        if (SourceBox.IsReadOnly || _running || FindBox.Text.Length == 0) return;
        int selected = SourceBox.SelectionLength == FindBox.Text.Length ? Array.BinarySearch(_searchMatches, SourceBox.SelectionStart) : -1;
        if (selected < 0 && !SelectMatch(false, focusSource)) return;
        int start = SourceBox.SelectionStart;
        SourceBox.Document.BeginUpdate();
        try { SourceBox.Document.Replace(SourceBox.SelectionStart, SourceBox.SelectionLength, ReplacementBox.Text); }
        finally { SourceBox.Document.EndUpdate(); }
        SourceBox.Select(start + ReplacementBox.Text.Length, 0); SelectMatch(false, focusSource);
    }
    private void ReplaceAllMatches(object sender, RoutedEventArgs e)
    {
        if (SourceBox.IsReadOnly || _running) return;
        var result = ActionSourceSearch.ReplaceAll(SourceBox.Text, FindBox.Text, ReplacementBox.Text, MatchCaseBox.IsChecked == true);
        if (result.Count == 0 || result.Text == SourceBox.Text) return;
        int start = SourceBox.SelectionStart;
        SourceBox.Document.BeginUpdate();
        try { SourceBox.Document.Replace(0, SourceBox.Document.TextLength, result.Text); }
        finally { SourceBox.Document.EndUpdate(); }
        SourceBox.Select(Math.Min(start, SourceBox.Text.Length), 0); SourceBox.Focus();
    }
}
