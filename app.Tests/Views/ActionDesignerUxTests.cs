using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using FlowDirection = System.Windows.FlowDirection;
using Rect = System.Windows.Rect;
using KeyEventArgs = System.Windows.Input.KeyEventArgs;
using TabControl = System.Windows.Controls.TabControl;
using DataGrid = System.Windows.Controls.DataGrid;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionDesignerUxTests(WpfHost host)
{
    [Fact]
    public void Advanced_tools_are_opt_in_and_step_rows_and_branches_stay_usable() => host.Invoke(() =>
    {
        var block = ActionModules.Create("sys:if");
        block.Then.Add(ActionModules.Create("sys:delay"));
        var editor = new ActionProgramWindow(new() { Steps = [block, ActionModules.Create("sys:openUrl")] });
        try
        {
            Park(editor); Layout(editor);
            var tabs = Field<TabControl>(editor, "ProgramTabs");
            var tools = Field<CheckBox>(editor, "AdvancedToolsToggle");
            var variables = Field<TabItem>(editor, "VariablesTab");
            Assert.False(editor.AdvancedParameters);
            var bindToggle = Field<StackPanel>(editor, "ParameterPanel").Children.OfType<DockPanel>()
                .SelectMany(panel => panel.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>())
                .Single(toggle => Equals(toggle.Tag, "bind:condition"));
            Assert.False(Field<StackPanel>(editor, "ParameterPanel").Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "condition")).IsVisible);
            bindToggle.IsChecked = true;
            bindToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Layout(editor);
            Assert.False(editor.AdvancedParameters);
            Assert.True(Field<StackPanel>(editor, "ParameterPanel").Children.OfType<ComboBox>().Single(box => Equals(box.Tag, "condition")).IsVisible);
            bindToggle = Field<StackPanel>(editor, "ParameterPanel").Children.OfType<DockPanel>()
                .SelectMany(panel => panel.Children.OfType<System.Windows.Controls.Primitives.ToggleButton>())
                .Single(toggle => Equals(toggle.Tag, "bind:condition"));
            bindToggle.IsChecked = false;
            bindToggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Layout(editor);
            Assert.False(((TabItem)tabs.Items[0]).IsVisible);
            Assert.True(Field<TreeView>(editor, "StepTree").IsVisible);
            Assert.False(variables.IsVisible);
            Assert.False(Field<TabItem>(editor, "SubprogramsTab").IsVisible);
            Assert.False(Field<TabItem>(editor, "PublicSubprogramsTab").IsVisible);
            Assert.False(Field<TabItem>(editor, "DebugTab").IsVisible);
            Assert.False(Field<ListBox>(editor, "SidebarVariables").IsVisible);
            tools.IsChecked = true; Layout(editor);
            Assert.True(((TabItem)tabs.Items[0]).IsVisible);
            Assert.True(Field<ListBox>(editor, "SidebarVariables").IsVisible);
            Assert.Equal(72, Field<Grid>(editor, "Inspector").RowDefinitions[0].ActualHeight);
            editor.AdvancedParameters = false; Layout(editor);
            Assert.True(((TabItem)tabs.Items[0]).IsVisible);
            Assert.True(Field<TabItem>(editor, "VariablesTab").IsVisible);
            var tree = Field<TreeView>(editor, "StepTree");
            var row = (TreeViewItem)tree.Items[0];
            var surface = (FrameworkElement)row.Template.FindName("RowSurface", row);
            Assert.True(surface.ActualWidth > tree.ActualWidth * 0.9);
            var point = surface.TranslatePoint(new System.Windows.Point(surface.ActualWidth - 8, surface.ActualHeight / 2), tree);
            var hit = tree.InputHitTest(point) as DependencyObject;
            while (hit is not null && hit is not TreeViewItem) hit = System.Windows.Media.VisualTreeHelper.GetParent(hit);
            Assert.Same(row, hit);
            var branch = (TreeViewItem)row.Items[0];
            var toggle = (System.Windows.Controls.Primitives.ToggleButton)row.Template.FindName("Expander", row);
            toggle.IsChecked = false; Layout(editor);
            Assert.False(branch.IsVisible);
            toggle.IsChecked = true; Layout(editor);
            Assert.True(branch.IsVisible);
            editor.AdvancedParameters = true; Layout(editor);
            Assert.True(((TabItem)tabs.Items[0]).IsVisible);
            tabs.SelectedItem = variables; Layout(editor);
            Assert.True(Field<DataGrid>(editor, "VariablesGrid").IsVisible);
            tools.IsChecked = false; Layout(editor);
            Assert.Same(tabs.Items[0], tabs.SelectedItem);
            Assert.False(((TabItem)tabs.Items[0]).IsVisible);
            Assert.False(variables.IsVisible);
            Assert.True(editor.AdvancedParameters);
            tabs.SelectedItem = variables; Layout(editor);
            Assert.True(tools.IsChecked);
            Assert.True(Field<DataGrid>(editor, "VariablesGrid").IsVisible);
            tools.IsChecked = false; Layout(editor);
            editor.AdvancedParameters = false; Layout(editor);
            Assert.False(((TabItem)tabs.Items[0]).IsVisible);
            Assert.True(tree.IsVisible);
        }
        finally { editor.Close(); }
    });

    private sealed class UiCulture : IDisposable
    {
        private readonly string _original = System.Globalization.CultureInfo.CurrentUICulture.Name;
        public UiCulture(string language) => Strings.ApplyCulture(language);
        public void Dispose() => Strings.ApplyCulture(_original);
    }

    [Fact]
    public void Incremental_search_selects_the_exact_module_instead_of_a_previous_substring_match() => host.Invoke(() =>
    {
        using var culture = new UiCulture("zh-CN");
        var editor = new ActionProgramWindow(new());
        try
        {
            var search = Field<TextBox>(editor, "ModuleSearch");
            search.Text = "sys:runA";
            search.Text = "sys:run";
            Assert.Equal(2, Field<ListBox>(editor, "ModulePicker").Items.Count);
            Invoke(editor, "AddStep");
            Assert.Equal("sys:run", Assert.Single(editor.Program.Steps).Module);
            search.Text = Strings.Get("Kind_url");
            Invoke(editor, "AddStep");
            Assert.Equal("sys:openUrl", editor.Program.Steps[1].Module);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Step_search_finds_localized_options_and_respects_the_current_category() => host.Invoke(() =>
    {
        using var culture = new UiCulture("zh-CN");
        var editor = new ActionProgramWindow(new());
        try
        {
            var search = Field<TextBox>(editor, "ModuleSearch");
            var picker = Field<ListBox>(editor, "ModulePicker");
            var categories = Field<ComboBox>(editor, "ModuleCategories");
            search.Text = Strings.Get("Sys_lockScreen");
            Assert.Equal(Strings.Get("Kind_system"), Assert.Single(picker.Items.Cast<object>()).ToString());
            categories.SelectedValue = "text";
            Assert.Empty(picker.Items);
            categories.SelectedValue = "all";
            Invoke(editor, "AddStep");
            Assert.Equal(ActionSystem.Key, Assert.Single(editor.Program.Steps).Module);
            Assert.Equal(ActionModules.Create(ActionSystem.Key).Inputs["operation"].Value,
                editor.Program.Steps[0].Inputs["operation"].Value);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Cancelling_new_workflow_discards_the_single_action_editor() => host.Invoke(() =>
    {
        string path = Path.Combine(Path.GetTempPath(), "cw-editor-cancel-" + Guid.NewGuid().ToString("N") + ".json");
        var library = new ActionLibrary(path);
        var window = new ActionLibraryWindow(library, _ => Assert.Fail("editing must not execute"), _ => null,
            seed: new() { Name = "New", Content = new ActionProgram() })
        { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        window.Dispatcher.BeginInvoke(() =>
        {
            var editor = System.Windows.Application.Current.Windows.OfType<ActionProgramWindow>().Single(w => w.Owner == window);
            editor.DialogResult = false;
        }, DispatcherPriority.ApplicationIdle);
        Assert.NotEqual(true, window.ShowDialog());
        Assert.Empty(library.ObserverSnapshot.Actions);
        Assert.False(File.Exists(path));
    });
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
        .Invoke(window, [window, new RoutedEventArgs()]);
    private static void Park(Window window)
    {
        window.ShowActivated = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = window.Top = -10000;
        window.Show();
    }
    private static void Layout(Window window)
    {
        window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
        window.UpdateLayout();
    }

    [Theory]
    [InlineData("zh-CN")]
    [InlineData("de")]
    [InlineData("ar")]
    public void Compact_designer_keeps_the_module_list_flow_and_parameter_body_usable(string language) => host.Invoke(() =>
    {
        using var culture = new UiCulture(language);
        var editor = new ActionProgramWindow(new() { Steps = [ActionModules.Create("sys:openUrl")] })
        {
            FlowDirection = language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
        };
        try
        {
            Park(editor);
            editor.Width = 820; editor.Height = editor.MaxHeight = 464;
            foreach (bool advanced in new[] { false, true })
            {
                Field<CheckBox>(editor, "AdvancedToolsToggle").IsChecked = advanced;
                Layout(editor);
                Assert.True(Field<ComboBox>(editor, "ModuleCategories").IsVisible);
                Assert.Equal(advanced, Field<ListBox>(editor, "SidebarVariables").IsVisible);
                var modules = Field<ListBox>(editor, "ModulePicker");
                var inspectorTabs = Field<TabControl>(editor, "InspectorTabs");
                var stepTab = Field<TabItem>(editor, "StepParametersTab");
                var settingsTab = Field<TabItem>(editor, "ActionSettingsTab");
                var settings = Field<FrameworkElement>(editor, "ActionSettingsEditor");
                inspectorTabs.SelectedItem = stepTab;
                Layout(editor);
                Assert.True(modules.ActualHeight >= 48, $"{language}/{advanced}: module list {modules.ActualHeight}");
                Assert.True(Field<StackPanel>(editor, "ParameterPanel").IsVisible);
                inspectorTabs.SelectedItem = settingsTab;
                Layout(editor);
                Assert.True(settings.ActualHeight >= 80);
                Assert.True(settings.ActualWidth >= 220);
                DependencyObject? ancestor = Field<TextBox>(editor, "ActionNameBox");
                do { ancestor = System.Windows.Media.VisualTreeHelper.GetParent(ancestor); }
                while (ancestor != null && ancestor is not ScrollViewer);
                Assert.True(ancestor is ScrollViewer { ViewportHeight: >= 28 }, $"{language}/{advanced}: action name needs a full input-height viewport");
                foreach (var name in new[] { "ModulePicker", "StepTree", "ActionSettingsEditor", "AddStepButton", "SaveProgramButton", "AdvancedToolsToggle" })
                {
                    var element = Field<FrameworkElement>(editor, name);
                    var bounds = element.TransformToAncestor(editor).TransformBounds(new Rect(element.RenderSize));
                    Assert.True(bounds.Left >= 0 && bounds.Top >= 0 && bounds.Right <= editor.ActualWidth && bounds.Bottom <= editor.ActualHeight,
                        $"{language}/{advanced}/{name}: {bounds} outside {editor.RenderSize}");
                }
            }
            editor.Width = 1400; Layout(editor);
            Assert.True(Field<ComboBox>(editor, "ModuleCategories").IsVisible);
            Assert.True(Field<ListBox>(editor, "SidebarVariables").IsVisible);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Keyboard_add_respects_the_selected_body_and_breakpoints_do_not_masquerade_as_enabled_state() => host.Invoke(() =>
    {
        var loop = ActionModules.Create("sys:repeat");
        var original = new ActionProgram { Steps = [loop, ActionModules.Create("sys:delay")] };
        var editor = new ActionProgramWindow(original);
        try
        {
            editor.AdvancedParameters = false;
            Park(editor); Layout(editor);
            var tree = Field<TreeView>(editor, "StepTree");
            var first = (TreeViewItem)tree.Items[0];
            Assert.False(((CheckBox)((StackPanel)first.Header).Children[0]).IsVisible);
            Assert.False(Field<Button>(editor, "MoveUpButton").IsEnabled);
            Assert.True(Field<Button>(editor, "MoveDownButton").IsEnabled);
            ((TreeViewItem)first.Items[0]).IsSelected = true;
            Assert.False(Field<Button>(editor, "DeleteStepButton").IsEnabled);
            var search = Field<TextBox>(editor, "ModuleSearch"); search.Text = "sys:openUrl";
            var enter = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(search), 0, Key.Enter)
                { RoutedEvent = UIElement.PreviewKeyDownEvent };
            search.RaiseEvent(enter);
            Assert.True(enter.Handled);
            Assert.Single(editor.Program.Steps[0].Then);
            Assert.Empty(original.Steps[0].Then);
            Assert.False(Field<Button>(editor, "MoveDownButton").IsEnabled);
            var enabled = Field<StackPanel>(editor, "ParameterPanel").Children.OfType<CheckBox>()
                .Single(c => Equals(c.Content, Strings.Get("Col_Enabled")));
            enabled.IsChecked = false; enabled.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(editor.Program.Steps[0].Then[0].Enabled);
            var selected = (TreeViewItem)tree.SelectedItem;
            Assert.NotEmpty(((StackPanel)selected.Header).Children.OfType<TextBlock>().Single().TextDecorations);
            Field<CheckBox>(editor, "AdvancedToolsToggle").IsChecked = true; Layout(editor);
            Assert.True(((CheckBox)((StackPanel)selected.Header).Children[0]).IsVisible);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Right_sidebar_uses_the_same_transactional_variable_editor_and_preserves_cancelled_drafts() => host.Invoke(() =>
    {
        var step = ActionModules.Create("sys:openUrl"); step.Inputs["url"].Variable = "url";
        var original = new ActionProgram { Variables = [new() { Name = "url", DefaultValue = "https://example.com" }], Steps = [step] };
        var editor = new ActionProgramWindow(original);
        var rehearse = ActionVariableWindow.Rehearse;
        try
        {
            Park(editor); Layout(editor);
            Field<CheckBox>(editor, "AdvancedToolsToggle").IsChecked = true; Layout(editor);
            var list = Field<ListBox>(editor, "SidebarVariables");
            Assert.True(list.IsVisible);
            Assert.False(editor.AdvancedParameters);
            list.SelectedIndex = 0;
            Assert.True(Field<Button>(editor, "EditSidebarVariableButton").IsEnabled);
            ActionVariableWindow.Rehearse = dialog => {
                Field<TextBox>(dialog, "NameBox").Text = "targetUrl"; Invoke(dialog, "SaveVariable");
            };
            Invoke(editor, "EditSidebarVariable");
            Assert.Equal("targetUrl", editor.Program.Variables[0].Name);
            Assert.Equal("targetUrl", editor.Program.Steps[0].Inputs["url"].Variable);
            Assert.Equal("url", original.Variables[0].Name);
            ActionVariableWindow.Rehearse = dialog => { Field<TextBox>(dialog, "NameBox").Text = "cancelled"; dialog.Close(); };
            Invoke(editor, "AddSidebarVariable"); Assert.Single(editor.Program.Variables);
            ActionVariableWindow.Rehearse = dialog => {
                Field<TextBox>(dialog, "NameBox").Text = "unused"; Invoke(dialog, "SaveVariable");
            };
            Invoke(editor, "AddSidebarVariable");
            Assert.Equal(2, list.Items.Count); Assert.Equal("unused", Assert.IsType<ActionVariable>(list.SelectedItem).Name);
            Invoke(editor, "DeleteSidebarVariable");
            Assert.Single(editor.Program.Variables); Assert.Single(list.Items.Cast<object>());
            Assert.Single(original.Variables);
        }
        finally { ActionVariableWindow.Rehearse = rehearse; editor.Close(); }
    });

    [Fact]
    public void Subprograms_keep_their_interface_variables_reachable_without_an_empty_settings_sidebar() => host.Invoke(() =>
    {
        var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "input", IsInput = true }] },
            new(Scope: ActionSubprogramScope.Local));
        try
        {
            Park(editor); Layout(editor);
            Assert.True(Field<ListBox>(editor, "SidebarVariables").IsVisible);
            Assert.False(Field<FrameworkElement>(editor, "ActionSettingsEditor").IsVisible);
            Assert.True(Field<ListBox>(editor, "SidebarVariables").ActualHeight > 100);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Flow_rows_distinguish_stored_targets_without_evaluating_expressions_and_reorder_their_numbers() => host.Invoke(() =>
    {
        var first = ActionModules.Create("sys:openUrl"); first.Inputs["url"].Value = "https://example.com/first";
        var second = ActionModules.Create("sys:openUrl"); second.Inputs["url"].Value = "$= throw new Exception()";
        var editor = new ActionProgramWindow(new() { Steps = [first, second] });
        try
        {
            Park(editor); Layout(editor);
            var tree = Field<TreeView>(editor, "StepTree");
            string Label(int index)
            {
                var text = ((StackPanel)((TreeViewItem)tree.Items[index]).Header).Children.OfType<TextBlock>().Single();
                return new System.Windows.Documents.TextRange(text.ContentStart, text.ContentEnd).Text;
            }
            Assert.StartsWith("01  ", Label(0)); Assert.Contains("https://example.com/first", Label(0));
            Assert.StartsWith("02  ", Label(1)); Assert.Contains("$= throw new Exception()", Label(1));
            Invoke(editor, "MoveDown");
            Assert.StartsWith("01  ", Label(0)); Assert.Contains("$= throw new Exception()", Label(0));
            Assert.Contains("https://example.com/first", Label(1));
            Assert.Equal("https://example.com/first", first.Inputs["url"].Value);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Editor_opens_the_requested_action_without_its_own_list() => host.Invoke(() =>
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-action-editor-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, ActionLibrary.FileName);
        try
        {
            var library = new ActionLibrary(path);
            library.Save(new() { Actions = [
                new() { Id = "first", Name = "Same name", Content = new UrlOperation { Url = "https://example.com/first" } },
                new() { Id = "second", Name = "Same name", Content = new UrlOperation { Url = "https://example.com/second" } },
            ] });
            byte[] original = File.ReadAllBytes(path);
            var window = new ActionLibraryWindow(library, _ => Assert.Fail("editing must not execute"), _ => null, "second");
            try
            {
                Assert.Null(window.FindName("ActionList"));
                Assert.Null(window.FindName("ActionSearch"));
                Assert.Equal("https://example.com/second", Field<TextBox>(window, "UrlBox").Text);
                Assert.False(Field<Expander>(window, "ActionAdvancedOptions").IsExpanded);
                Field<TextBox>(window, "NameBox").Text = "Unsaved";
            }
            finally { window.Close(); }
            Assert.Equal(original, File.ReadAllBytes(path));
        }
        finally { Directory.Delete(directory, true); }
    });
}
