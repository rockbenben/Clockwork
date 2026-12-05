using System.IO;
using System.Collections.ObjectModel;
using Clockwork.I18n;
using System.Windows;
using Clockwork.Core;

namespace Clockwork.Views;

public partial class KeyboardAssistantWindow : Window
{
    internal sealed class ExpansionRow
    {
        public string Abbreviation { get; set; } = "";
        public string Text { get; set; } = "";
    }
    internal ObservableCollection<ExpansionRow> Entries { get; } = [];
    private readonly Func<KeyboardAssistantSettings, bool> _save;
    private System.Windows.Controls.TextBlock? _rowError;
    private readonly KeyboardAssistantSettings _original;
    private readonly bool _legacy;
    internal KeyboardAssistantWindow(KeyboardAssistantSettings settings, Func<KeyboardAssistantSettings, bool> save, bool legacy = false)
    {
        InitializeComponent();
        Native.DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true);
        _save = save;
        _original = settings;
        _legacy = legacy;
        if (!legacy) {
            foreach (var rule in settings.ExpansionRules) Entries.Add(new() { Abbreviation = rule?.Abbreviation ?? "", Text = rule?.Text ?? "" });
            Rules.ItemsSource = Entries;
            return;
        }
        Title = Strings.Get("Assist_Legacy");
        Expansions.Visibility = Visibility.Collapsed;
        Legacy.Visibility = Visibility.Visible;
        Caps.IsChecked = settings.CapsLayer;
        Symbols.IsChecked = settings.Symbols;
        Release.IsChecked = settings.DoubleEscape;
        Desktop.IsChecked = settings.DesktopShortcut;
        WeChat.IsChecked = settings.WeChatShortcut;
        KeePass.Text = settings.KeePassTitle;
        Folder.Text = settings.ShortcutFolder;
        Reader.Text = settings.ReaderTitle;
        static void Existing(FrameworkElement field, bool enabled) =>
            field.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        Existing(Caps, settings.CapsLayer);
        Existing(Symbols, settings.Symbols);
        Existing(Release, settings.DoubleEscape);
        Existing(Desktop, settings.DesktopShortcut);
        Existing(WeChat, settings.WeChatShortcut);
        Existing(KeePassFields, settings.WeChatShortcut || !string.IsNullOrEmpty(settings.KeePassTitle));
        Existing(FolderFields, !string.IsNullOrEmpty(settings.ShortcutFolder));
        Existing(ReaderFields, !string.IsNullOrEmpty(settings.ReaderTitle));
    }

    private void AddExpansion(object sender, RoutedEventArgs e)
    {
        Entries.Add(new());
        Rules.UpdateLayout();
        if (Rules.ItemContainerGenerator.ContainerFromIndex(Entries.Count - 1) is System.Windows.Controls.ContentPresenter row) {
            row.BringIntoView();
            if (Rules.ItemTemplate.FindName("WordBox", row) is UIElement input) input.Focus();
        }
    }

    private void DeleteExpansion(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ExpansionRow row }) return;
        if ((row.Abbreviation.Length > 0 || row.Text.Length > 0)
            && !BrandDialog.Confirm(this, Title, Strings.Lf("Confirm_DeleteItem", row.Abbreviation))) return;
        Entries.Remove(row);
    }

    private void ClearExpansionError(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        if (_rowError == null || sender is not FrameworkElement input || input.DataContext != _rowError.DataContext) return;
        _rowError.Text = "";
        _rowError = null;
    }

    private void Browse(object sender, RoutedEventArgs e)
    {
        if (Pickers.BrowseFolder(this) is { } path) Folder.Text = path;
    }

    private void Save(object sender, RoutedEventArgs e)
    {
        var filled = Entries.Where(row => row.Abbreviation.Trim().Length > 0 || row.Text.Length > 0).ToList();
        var settings = _legacy ? _original with {
            CapsLayer = Caps.IsChecked == true, Symbols = Symbols.IsChecked == true,
            DoubleEscape = Release.IsChecked == true, DesktopShortcut = Desktop.IsChecked == true,
            WeChatShortcut = WeChat.IsChecked == true, KeePassTitle = KeePass.Text.Trim(),
            ShortcutFolder = Folder.Text.Trim(), ReaderTitle = Reader.Text.Trim()
        } : _original with {
            Abbreviation = "", Expansion = "",
            Replacements = filled
                .Select(row => new KeyboardExpansion(row.Abbreviation.Trim(), row.Text)).ToList()
        };
        try { settings.Validate(); }
        catch (InvalidDataException error) {
            if (!_legacy && settings.ExpansionIssue() is { } issue) {
                if (_rowError != null) _rowError.Text = "";
                Rules.UpdateLayout();
                if (Rules.ItemContainerGenerator.ContainerFromItem(filled[issue.Index]) is System.Windows.Controls.ContentPresenter row) {
                    _rowError = (System.Windows.Controls.TextBlock)Rules.ItemTemplate.FindName("RowError", row);
                    _rowError.Text = issue.Message;
                    var input = (System.Windows.Controls.TextBox)Rules.ItemTemplate.FindName(issue.Replacement ? "ReplacementBox" : "WordBox", row);
                    input.Focus();
                    input.SelectAll();
                    _rowError.BringIntoView();
                    return;
                }
            }
            BrandDialog.Warn(this, Title, error.Message);
            return;
        }
        if (_save(settings)) DialogResult = true;
    }
}
