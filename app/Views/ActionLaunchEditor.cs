using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using TextBox = System.Windows.Controls.TextBox;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Clockwork.Views;

public sealed class ActionLaunchEditor : StackPanel
{
    public TextBox TargetBox { get; } = new() { FlowDirection = System.Windows.FlowDirection.LeftToRight };
    internal Button CommonTargetsButton { get; } = new() { Content = Strings.Get("Launch_CommonTargets"), Margin = new(0, 0, 6, 4) };
    public TextBox ArgumentsBox { get; } = new() { FlowDirection = System.Windows.FlowDirection.LeftToRight };
    public TextBox DirectoryBox { get; } = new() { FlowDirection = System.Windows.FlowDirection.LeftToRight };
    public CheckBox RunAsBox { get; } = new() { Content = Strings.Get("Ed_Elevated"), Margin = new(0, 12, 0, 0) };
    public CheckBox ActivateBox { get; } = new() { Content = Strings.Get("Ed_ActivateIfRunning"), Margin = new(0, 8, 0, 0) };
    public ComboBox WindowStyleBox { get; } = new() { DisplayMemberPath = "Value", SelectedValuePath = "Key" };
    public TextBox AlternativesBox { get; } = new() { AcceptsReturn = true, MaxHeight = 96, FlowDirection = System.Windows.FlowDirection.LeftToRight };
    private readonly StackPanel _program = new();
    private readonly StackPanel _advancedPanel = new();
    private readonly ContentControl _advancedHost = new();
    private readonly Expander _advancedExpander = new() { Header = Strings.Get("Panel_AdvancedLaunch"), Margin = new(0, 12, 0, 0) };
    private readonly WrapPanel _programPickers = new() { Margin = new(0, 6, 0, 0) };
    private bool _compactAdvanced;
    internal bool PreserveShortcut { get; set; }
    public LaunchOperation? Operation { get; private set; }
    public bool CompactAdvanced
    {
        get => _compactAdvanced;
        set
        {
            if (_compactAdvanced == value) return;
            _compactAdvanced = value;
            ApplyCompactLayout();
        }
    }
    public ActionLaunchEditor()
    {
        var pickProgram = new Button { Content = Strings.Get("Panel_PickProgram"), Margin = new(0, 0, 0, 4) };
        pickProgram.Click += (_, _) => {
            if (Pickers.PickInstalledProgram(Window.GetWindow(this)) is { } picked) SelectTarget(picked.Target);
        };
        CommonTargetsButton.Click += (_, _) => Pickers.ShowCommonPrograms(CommonTargetsButton, SelectTarget);
        _programPickers.Children.Add(CommonTargetsButton);
        _programPickers.Children.Add(pickProgram);
        AddField(this, "Ed_Target", TargetBox, () => Operation is OpenFolderOperation ? Pickers.BrowseFolder(Window.GetWindow(this))
            : Pickers.BrowseFile(Window.GetWindow(this), allFiles: Operation is OpenFileOperation, preserveShortcut: PreserveShortcut));
        Children.Add(_programPickers);
        AddField(_program, "Ed_Args", ArgumentsBox);
        AddField(_advancedPanel, "Ed_WorkDir", DirectoryBox, () => Pickers.BrowseFolder(Window.GetWindow(this)));
        _advancedPanel.Children.Add(RunAsBox); _advancedPanel.Children.Add(ActivateBox);
        _advancedPanel.Children.Add(new TextBlock { Text = Strings.Get("Ed_WindowStyle"), TextWrapping = TextWrapping.Wrap, Margin = new(0, 12, 0, 4) });
        WindowStyleBox.ItemsSource = ActionRun.Choices("windowStyle").Select(p => new KeyValuePair<string, string>(p.Key, Strings.Get(p.Label))).ToList();
        _advancedPanel.Children.Add(WindowStyleBox);
        AddField(_advancedPanel, "Ed_AltTargets", AlternativesBox);
        _program.Children.Add(_advancedHost);
        ApplyCompactLayout();
        Children.Add(_program); SetOperation(null);
    }
    private void SelectTarget(string target)
    {
        TargetBox.Text = target;
        TargetBox.Focus();
        TargetBox.RaiseEvent(new RoutedEventArgs(LostFocusEvent));
    }
    private void ApplyCompactLayout()
    {
        _advancedExpander.Content = null;
        _advancedHost.Content = null;
        if (_compactAdvanced)
        {
            _advancedExpander.Content = _advancedPanel;
            _advancedHost.Content = _advancedExpander;
            SyncAdvancedExpanded();
        }
        else
            _advancedHost.Content = _advancedPanel;
    }
    private void SyncAdvancedExpanded()
    {
        if (!_compactAdvanced) return;
        _advancedExpander.IsExpanded = Operation is StartProgramOperation program && (
            !string.IsNullOrWhiteSpace(program.WorkingDirectory)
            || program.RunAs
            || program.ActivateIfRunning
            || program.WindowStyle != "0"
            || !string.IsNullOrWhiteSpace(program.AlternativePath));
    }
    private static void AddField(StackPanel parent, string key, TextBox box, Func<string?>? browse = null)
    {
        parent.Children.Add(new TextBlock { Text = Strings.Get(key), Margin = new(0, 14, 0, 4), TextWrapping = TextWrapping.Wrap });
        var row = new DockPanel();
        if (browse != null) {
            var button = new Button { Content = Strings.Get("Btn_Browse"), Margin = new(6, 0, 0, 0) };
            button.Click += (_, _) => { if (browse() is { } path) box.Text = path; };
            DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
        }
        row.Children.Add(box); parent.Children.Add(row);
    }
    public void SetOperation(LaunchOperation? operation)
    {
        Operation = operation; Visibility = operation == null ? Visibility.Collapsed : Visibility.Visible;
        _programPickers.Visibility = operation is StartProgramOperation ? Visibility.Visible : Visibility.Collapsed;
        TargetBox.Text = operation?.Target ?? "";
        ArgumentsBox.Text = (operation as StartProgramOperation)?.Arguments ?? "";
        DirectoryBox.Text = (operation as StartProgramOperation)?.WorkingDirectory ?? "";
        RunAsBox.IsChecked = (operation as StartProgramOperation)?.RunAs ?? false;
        ActivateBox.IsChecked = (operation as StartProgramOperation)?.ActivateIfRunning ?? false;
        WindowStyleBox.SelectedValue = (operation as StartProgramOperation)?.WindowStyle ?? "0";
        AlternativesBox.Text = (operation as StartProgramOperation)?.AlternativePath ?? "";
        _program.Visibility = operation is StartProgramOperation ? Visibility.Visible : Visibility.Collapsed;
        SyncAdvancedExpanded();
    }
    public void Capture()
    {
        if (Operation == null) return;
        Operation.Target = TargetBox.Text.Trim();
        if (Operation is StartProgramOperation program) {
            program.Arguments = ArgumentsBox.Text; program.WorkingDirectory = DirectoryBox.Text.Trim();
            program.RunAs = RunAsBox.IsChecked == true; program.ActivateIfRunning = ActivateBox.IsChecked == true;
            program.WindowStyle = WindowStyleBox.SelectedValue as string ?? "0"; program.AlternativePath = AlternativesBox.Text;
        }
    }
}
