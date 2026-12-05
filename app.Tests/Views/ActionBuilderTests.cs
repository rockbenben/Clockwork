using System.IO;
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using ListBox = System.Windows.Controls.ListBox;
using TextBox = System.Windows.Controls.TextBox;
using TreeView = System.Windows.Controls.TreeView;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using ComboBox = System.Windows.Controls.ComboBox;
using Point = System.Windows.Point;
using Rect = System.Windows.Rect;
using FlowDirection = System.Windows.FlowDirection;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionBuilderTests(WpfHost host)
{
    private static CheckBox LiteralToggle(StackPanel panel, string key) =>
        panel.Children.OfType<CheckBox>().Concat(panel.Children.OfType<DockPanel>().SelectMany(row => row.Children.OfType<CheckBox>()))
            .Single(box => Equals(box.Tag, "literal:" + key));

    [Fact]
    public void Ordinary_parameters_use_checkboxes_and_choices_without_showing_raw_bindings()
    {
        host.Invoke(() =>
        {
            var original = new ActionProgram { Steps = [ActionModules.Create("sys:openUrl")] };
            var editor = new ActionProgramWindow(original) { ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                editor.Show(); editor.UpdateLayout();
                editor.AdvancedParameters = false;
                editor.CreateStepParameterEditor().Show();
                var panel = (StackPanel)editor.FindName("ParameterPanel");
                Assert.False(editor.AdvancedParameters);
                Assert.Equal(Visibility.Collapsed, ((TabItem)editor.FindName("VariablesTab")).Visibility);
                Assert.DoesNotContain(panel.Children.OfType<ComboBox>(), c => c.IsVisible);
                var raw = panel.Children.OfType<TextBox>().Single(c => Equals(c.Tag, "stopIfFail"));
                Assert.Equal(Visibility.Collapsed, raw.Visibility);
                var toggle = LiteralToggle(panel, "stopIfFail");
                Assert.True(toggle.IsVisible); Assert.True(toggle.IsChecked);
                toggle.IsChecked = false;
                toggle.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal("false", editor.Program.Steps[0].Inputs["stopIfFail"].Value);
                Assert.Equal("true", original.Steps[0].Inputs["stopIfFail"].Value);
                panel.Children.OfType<TextBox>().Single(c => Equals(c.Tag, "url")).Text = "https://example.com/";
                var opened = new List<string>();
                Assert.True(ActionFlowRunner.Run(editor.Program, new() { OpenUrl = opened.Add }).Completed);
                Assert.Equal("https://example.com/", Assert.Single(opened));
                ((ListBox)editor.FindName("ModulePicker")).SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionSelectedText.Key);
                Invoke(editor, "AddStep");
                var format = panel.Children.OfType<ComboBox>().Single(c => Equals(c.Tag, "select:format"));
                Assert.True(format.IsVisible);
                Assert.Equal(Visibility.Collapsed, panel.Children.OfType<TextBox>().Single(c => Equals(c.Tag, "format")).Visibility);
                var option = ActionModules.Choices(ActionSelectedText.Key, "format")[1].Key;
                format.SelectedValue = option;
                Assert.Equal(option, editor.Program.Steps[1].Inputs["format"].Value);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void Switching_parameter_modes_preserves_variables_expressions_and_empty_defaults()
    {
        host.Invoke(() =>
        {
            var step = ActionModules.Create("sys:openUrl");
            step.Inputs["url"].Value = "$= throw new Exception()";
            step.Inputs["stopIfFail"].Variable = "guard";
            var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "guard", Type = ActionValueType.Boolean }], Steps = [step] });
            try
            {
                var panel = (StackPanel)editor.FindName("ParameterPanel");
                editor.AdvancedParameters = false;
                Assert.All(panel.Children.OfType<TextBox>(), field => Assert.Equal(Visibility.Collapsed, field.Visibility));
                foreach (bool mode in new[] { true, false, true, false })
                {
                    editor.AdvancedParameters = mode;
                    var body = Assert.Single(editor.Program.Steps);
                    Assert.Equal("$= throw new Exception()", body.Inputs["url"].Value);
                    Assert.Equal("guard", body.Inputs["stopIfFail"].Variable);
                    Assert.Equal(mode ? Visibility.Visible : Visibility.Collapsed,
                        panel.Children.OfType<TextBox>().Single(c => Equals(c.Tag, "url")).Visibility);
                }
                var sound = ActionModules.Create(ActionSound.Key);
                sound.Inputs["wait"].Value = "";
                var defaults = new ActionProgramWindow(new() { Steps = [sound] });
                try
                {
                    defaults.AdvancedParameters = false;
                    var wait = LiteralToggle((StackPanel)defaults.FindName("ParameterPanel"), "wait");
                    Assert.Null(wait.IsChecked);
                    defaults.AdvancedParameters = true;
                    defaults.AdvancedParameters = false;
                    Assert.Equal("", defaults.Program.Steps[0].Inputs["wait"].Value);
                }
                finally { defaults.Close(); }
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void Category_and_search_filters_compose_and_keep_every_module_reachable()
    {
        host.Invoke(() =>
        {
            var editor = new ActionProgramWindow(new());
            try
            {
                var categories = (ComboBox)editor.FindName("ModuleCategories");
                var picker = (ListBox)editor.FindName("ModulePicker");
                var search = (TextBox)editor.FindName("ModuleSearch");
                categories.SelectedValue = "common";
                Assert.InRange(picker.Items.Count, 1, ActionModules.All.Length - 1);
                search.Text = "sys:openUrl";
                Assert.Single(picker.Items.Cast<object>());
                categories.SelectedValue = "text";
                Assert.Empty(picker.Items.Cast<object>());
                search.Clear();
                var labels = new HashSet<string>();
                foreach (var category in new[] { "system", "interact", "text", "logic" })
                {
                    categories.SelectedValue = category;
                    Assert.NotEmpty(picker.Items.Cast<object>());
                    foreach (var item in picker.Items) labels.Add(item.ToString()!);
                }
                categories.SelectedValue = "all";
                Assert.Equal(ActionModules.All.Length, picker.Items.Count);
                Assert.All(picker.Items.Cast<object>(), item => Assert.Contains(item.ToString()!, labels));
            }
            finally { editor.Close(); }
        });
    }

    [Theory]
    [InlineData(false, "zh-CN")]
    [InlineData(true, "zh-CN")]
    [InlineData(false, "de")]
    [InlineData(true, "de")]
    [InlineData(false, "ar")]
    [InlineData(true, "ar")]
    public void Save_and_add_controls_fit_the_monitor_and_a_small_work_area(bool library, string language)
    {
        host.Invoke(() =>
        {
            var previous = CultureInfo.CurrentUICulture;
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(language);
            Window? window = null;
            try
            {
                Task<ActionFlowResult> Run(ActionDefinition _, ActionLibraryDocument __) =>
                    Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []) { Trace = new(false) });
                window = library ? new ActionLibraryWindow(new ActionLibrary(Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json")), _ => { }, _ => null,
                        runDefinition: Run, seed: new() { Name = "Website", Content = new UrlOperation { Url = "https://example.test" } })
                    : new ActionProgramWindow(new(), new(TrialRunner: Run));
                window.ShowActivated = false;
                window.FlowDirection = language == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                window.Show(); window.UpdateLayout();
                var work = System.Windows.Forms.Screen.FromHandle(new System.Windows.Interop.WindowInteropHelper(window).Handle).WorkingArea;
                var save = (Button)window.FindName(library ? "SaveLibraryButton" : "SaveProgramButton");
                var topLeft = save.PointToScreen(new Point());
                var bottomRight = save.PointToScreen(new Point(save.ActualWidth, save.ActualHeight));
                Assert.InRange(topLeft.X, work.Left, work.Right);
                Assert.InRange(topLeft.Y, work.Top, work.Bottom);
                Assert.InRange(bottomRight.X, work.Left, work.Right);
                Assert.InRange(bottomRight.Y, work.Top, work.Bottom);
                window.MaxHeight = window.Height = 464;
                window.Width = library ? 600 : 820;
                var run = (Button)window.FindName(library ? "RunButton" : "RunProgramButton");
                run.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var status = (TextBlock)window.FindName("TrialStatus");
                status.Text = string.Join(" · ", Enumerable.Repeat(status.Text, 6));
                window.UpdateLayout();
                var controls = new List<FrameworkElement> { save, run, status,
                    (Button)window.FindName(library ? "TraceLastButton" : "ProgramTraceButton") };
                if (!library) controls.Add((Button)window.FindName("AddStepButton"));
                foreach (var button in controls)
                {
                    Assert.True(button.IsVisible);
                    var bounds = button.TransformToAncestor(window).TransformBounds(new Rect(0, 0, button.ActualWidth, button.ActualHeight));
                    Assert.True(button.ActualHeight > 0);
                    Assert.InRange(bounds.Top, 0, window.ActualHeight);
                    Assert.InRange(bounds.Bottom, 0, window.ActualHeight);
                    Assert.InRange(bounds.Left, 0, window.ActualWidth);
                    Assert.InRange(bounds.Right, 0, window.ActualWidth);
                }
            }
            finally { window?.Close(); CultureInfo.CurrentUICulture = previous; }
        });
    }

    [Fact]
    public void Search_adds_only_the_chosen_module_and_preserves_nested_insertion()
    {
        host.Invoke(() =>
        {
            var editor = new ActionProgramWindow(new()) { ShowActivated = false,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                editor.Show(); editor.UpdateLayout();
                var search = (TextBox)editor.FindName("ModuleSearch");
                var picker = (ListBox)editor.FindName("ModulePicker");
                Assert.Equal(Visibility.Visible, ((TextBlock)editor.FindName("StepsEmptyHint")).Visibility);
                search.Text = "sys:repeat";
                Assert.Single(picker.Items.Cast<object>());
                Invoke(editor, "AddStep");
                var loop = Assert.Single(editor.Program.Steps);
                Assert.Equal("sys:repeat", loop.Module);
                Assert.Equal(Visibility.Collapsed, ((TextBlock)editor.FindName("StepsEmptyHint")).Visibility);
                var tree = (TreeView)editor.FindName("StepTree");
                ((TreeViewItem)((TreeViewItem)tree.Items[0]).Items[0]).IsSelected = true;
                search.Text = "no-such-module";
                Assert.Empty(picker.Items.Cast<object>());
                Invoke(editor, "AddStep");
                Assert.Empty(loop.Then);
                Assert.Equal(Visibility.Visible, ((TextBlock)editor.FindName("ModuleEmptyHint")).Visibility);
                search.Text = "SYS:OPENURL";
                Invoke(editor, "AddStep");
                Assert.Equal("sys:openUrl", Assert.Single(loop.Then).Module);
                Assert.Single(editor.Program.Steps);
                search.Clear();
                Assert.Equal(ActionModules.All.Length, picker.Items.Count);
            }
            finally { editor.Close(); }
        });
    }

    [Fact]
    public void New_action_opens_an_empty_body_and_commits_only_with_the_library()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-builder-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                var editor = new ActionLibraryWindow(library, _ => Assert.Fail("creation must not run"), _ => null,
                    seed: new() { Name = "First", Content = new ActionProgram() })
                    { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
                Exception? failure = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        var body = System.Windows.Application.Current.Windows.OfType<ActionProgramWindow>().Single();
                        Assert.Empty(body.Program.Steps);
                        ((TextBox)body.FindName("ModuleSearch")).Text = "sys:openUrl";
                        Invoke(body, "AddStep");
                        ((StackPanel)body.FindName("ParameterPanel")).Children.OfType<TextBox>()
                            .Single(t => Equals(t.Tag, "url")).Text = "https://example.com/";
                        editor.Dispatcher.BeginInvoke(() =>
                        {
                            try
                            {
                                Assert.Empty(library.Document.Actions);
                                ((TextBox)editor.FindName("NameBox")).Text = "My first action";
                                Invoke(editor, "SaveAction");
                            }
                            catch (Exception ex) { failure = ex; editor.Close(); }
                        }, DispatcherPriority.ApplicationIdle);
                        Invoke(body, "SaveProgram");
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                        System.Windows.Application.Current.Windows.OfType<ActionProgramWindow>().SingleOrDefault()?.Close();
                        editor.Close();
                    }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog());
                Assert.Null(failure);
                var action = Assert.Single(new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document.Actions);
                Assert.Equal("My first action", action.Name);
                Assert.Equal("sys:openUrl", Assert.Single(Assert.IsType<ActionProgram>(action.Content).Steps).Module);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void Invoke(Window window, string method) => window.GetType()
        .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
}
