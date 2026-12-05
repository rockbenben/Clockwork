using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Services;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;
using ListBox = System.Windows.Controls.ListBox;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionStartupEditorTests(WpfHost host)
{
    [Fact]
    public void A_failed_enabled_save_keeps_the_bound_checkbox_at_the_persisted_value() => host.Invoke(() => {
        var action = Action("shared"); var document = new ActionLibraryDocument { Actions = [action], StartupTriggers = [new() { ActionId = action.Id, Enabled = true }] };
        var errors = new List<string>(); var model = new Clockwork.ViewModels.ActionStartupListVm(() => document, _ => throw new IOException("save denied"), errors.Add); model.Refresh();
        var checkbox = new System.Windows.Controls.CheckBox();
        checkbox.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, new System.Windows.Data.Binding("Enabled") {
            Source = model.Rows[0], Mode = System.Windows.Data.BindingMode.TwoWay, UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged,
        });
        Assert.True(checkbox.IsChecked); checkbox.IsChecked = false;
        var frame = new DispatcherFrame(); checkbox.Dispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.Background); Dispatcher.PushFrame(frame);
        Assert.True(document.StartupTriggers[0].Enabled); Assert.True(model.Rows[0].Enabled); Assert.True(checkbox.IsChecked); Assert.Equal(new[] { "save denied" }, errors);
    });
    private static void Invoke(object window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
        .Invoke(window, [window, new RoutedEventArgs()]);
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static ActionDefinition Action(string name) => new() { Name = name, Content = new UrlOperation { Url = "https://example.com/" + name } };

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_new_startup_composite_opens_the_designer_before_adding_a_private_entry(bool save) => host.Invoke(() =>
    {
        var original = new ActionLibraryDocument();
        var seed = new ActionDefinition { Name = "Workflow", Content = new ActionProgram() };
        ActionLibraryDocument? applied = null;
        var startup = new ActionStartupWindow(original, save: draft => applied = draft, directAction: seed);
        bool opened = false;
        var result = WpfHost.DriveModal(startup, queue =>
        {
            var designer = startup.OwnedWindows.OfType<ActionProgramWindow>().SingleOrDefault(window => window.IsVisible);
            if (designer == null) { startup.Close(); return; }
            opened = true;
            if (!save) { designer.Close(); return; }
            designer.Program.Steps.Add(ActionModules.Create("sys:delay"));
            queue(() =>
            {
                Assert.Null(applied);
                Field<TextBox>(startup, "DelayBox").Text = "500";
                Invoke(startup, "SaveStartup");
            });
            Field<Button>(designer, "SaveProgramButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }, TimeSpan.FromSeconds(10));

        Assert.True(opened);
        Assert.Equal(save, result == true);
        Assert.Empty(original.StartupTriggers);
        if (!save) { Assert.Null(applied); return; }
        Assert.Empty(applied!.Actions);
        var entry = Assert.Single(applied.StartupTriggers);
        Assert.Equal(500, entry.DelayMs);
        Assert.Equal("sys:delay", Assert.Single(Assert.IsType<ActionProgram>(entry.Snapshot!.Content).Steps).Module);
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_direct_program_can_be_edited_in_an_empty_library_and_is_saved_only_with_its_entry(bool accept) => host.Invoke(() =>
    {
        var document = new ActionLibraryDocument();
        var seed = new ActionDefinition { Name = "Program", Content = new StartProgramOperation() };
        ActionLibraryDocument? saved = null;
        var editor = new ActionStartupWindow(document, save: draft => saved = draft, directAction: seed)
            { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                Assert.True(Field<FrameworkElement>(editor, "DirectBody").IsVisible);
                Assert.False(Field<ComboBox>(editor, "ActionPicker").IsVisible);
                Field<TextBox>(editor, "DirectNameBox").Text = "Open tool";
                Field<ActionLaunchEditor>(editor, "DirectLaunchEditor").TargetBox.Text = @"C:\Apps\tool.exe";
                Field<TextBox>(editor, "DelayBox").Text = "30000";
                if (accept) Invoke(editor, "SaveStartup");
                else editor.DialogResult = false;
            }
            catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(accept, editor.ShowDialog());
        Assert.Null(failure);
        Assert.Empty(document.StartupTriggers);
        Assert.Equal("", Assert.IsType<StartProgramOperation>(seed.Content).Target);
        if (!accept) { Assert.Null(saved); return; }
        Assert.Empty(saved!.Actions);
        var entry = Assert.Single(saved.StartupTriggers);
        Assert.Equal("", entry.ActionId);
        Assert.Equal(30000, entry.DelayMs);
        Assert.Equal("Open tool", entry.Snapshot!.Name);
        Assert.Equal(@"C:\Apps\tool.exe", Assert.IsType<StartProgramOperation>(entry.Snapshot.Content).Target);
    });

    [Fact]
    public void Adding_from_the_startup_page_opens_a_draft_and_requires_a_choice_between_actions() => host.Invoke(() =>
    {
        var first = Action("first");
        var second = Action("second");
        var document = new ActionLibraryDocument { Actions = [first, second] };
        ActionLibraryDocument? saved = null;
        var editor = new ActionStartupWindow(document, save: draft => saved = draft, addEntry: true)
            { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                Assert.NotNull(Field<ListBox>(editor, "StartupList").SelectedItem);
                Assert.Equal(Clockwork.I18n.Strings.Get("Startup_Add"), Field<Button>(editor, "AddButton").Content);
                var picker = Field<ComboBox>(editor, "ActionPicker");
                Assert.Null(picker.SelectedItem);
                Assert.Null(saved);
                picker.SelectedValue = second.Id;
                Invoke(editor, "SaveStartup");
            }
            catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog());
        Assert.Null(failure);
        Assert.Empty(document.StartupTriggers);
        Assert.Equal(second.Id, Assert.Single(saved!.StartupTriggers).ActionId);
    });

    [Fact]
    public void The_editor_saves_reordered_independent_rules_without_publishing_its_parent_draft()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-startup-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var one = Action("one"); var two = Action("two"); var document = new ActionLibraryDocument { Actions = [one, two] };
                var editor = new ActionStartupWindow(document) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
                Exception? error = null;
                editor.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        Invoke(editor, "AddStartup");
                        Field<ComboBox>(editor, "ActionPicker").SelectedValue = two.Id;
                        Field<TextBox>(editor, "ParameterBox").Text = "  $= {raw}  ";
                        Field<TextBox>(editor, "DelayBox").Text = "123";
                        Invoke(editor, "AddStartup");
                        Field<ComboBox>(editor, "ActionPicker").SelectedValue = one.Id;
                        Field<CheckBox>(editor, "EnabledBox").IsChecked = false;
                        Invoke(editor, "MoveUp");
                        Invoke(editor, "SaveStartup");
                    }
                    catch (Exception ex) { error = ex; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(editor.ShowDialog()); Assert.Null(error); Assert.Empty(document.StartupTriggers);
                var rules = editor.Document.StartupTriggers;
                Assert.Equal(one.Id, rules[0].ActionId); Assert.False(rules[0].Enabled);
                Assert.Equal(two.Id, rules[1].ActionId); Assert.True(rules[1].Enabled);
                Assert.Equal(123, rules[1].DelayMs); Assert.Equal("  $= {raw}  ", rules[1].InputParameter);
                Assert.NotEqual(rules[0].Id, rules[1].Id);
                var path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(editor.Document);
                Assert.Equal(rules.Select(e => e.Id), new ActionLibrary(path).Document.StartupTriggers.Select(e => e.Id));
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Cancel_keeps_the_saved_rules_and_invalid_delay_stays_selected_for_correction()
    {
        host.Invoke(() =>
        {
            var action = Action("target"); var document = new ActionLibraryDocument { Actions = [action],
                StartupTriggers = [new() { ActionId = action.Id, Enabled = true }] };
            var editor = new ActionStartupWindow(document) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            int warnings = 0;
            BrandDialog.Rehearse = dialog => { warnings++; Field<Button>(dialog, "OkBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
            Exception? error = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    Field<TextBox>(editor, "DelayBox").Text = "-1";
                    Invoke(editor, "SaveStartup");
                    Assert.Equal(1, warnings); Assert.NotNull(Field<ListBox>(editor, "StartupList").SelectedItem);
                    Assert.Equal("-1", Field<TextBox>(editor, "DelayBox").Text);
                    Field<TextBox>(editor, "DelayBox").Text = "0";
                    Field<TextBox>(editor, "ParameterBox").Text = "bad\nparameter";
                    Invoke(editor, "SaveStartup"); Assert.Equal(2, warnings);
                    editor.DialogResult = false;
                }
                catch (Exception ex) { error = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            try { Assert.False(editor.ShowDialog()); Assert.Null(error); Assert.Equal(0, document.StartupTriggers[0].DelayMs); }
            finally { BrandDialog.Rehearse = null; editor.Close(); }
        });
    }

    [Fact]
    public void The_library_commits_nested_startup_edits_only_when_the_library_itself_is_saved()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-startup-library-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var action = Action("target"); var path = Path.Combine(directory, ActionLibrary.FileName);
                var library = new ActionLibrary(path); library.Save(new() { Actions = [action] });
                var window = new ActionLibraryWindow(library, _ => { }, _ => null)
                    { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
                Exception? failure = null;
                window.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        window.Dispatcher.BeginInvoke(() =>
                        {
                            var nested = System.Windows.Application.Current.Windows.OfType<ActionStartupWindow>().Single();
                            try { Invoke(nested, "AddStartup"); Field<TextBox>(nested, "ParameterBox").Text = "from editor"; Invoke(nested, "SaveStartup"); }
                            catch (Exception ex) { failure = ex; nested.Close(); }
                        }, DispatcherPriority.ApplicationIdle);
                        Invoke(window, "ManageStartup");
                        Assert.Null(failure); Assert.Empty(library.Document.StartupTriggers);
                        Invoke(window, "SaveAction");
                    }
                    catch (Exception ex) { failure = ex; window.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(window.ShowDialog()); Assert.Null(failure);
                var loaded = new ActionLibrary(path).Document;
                Assert.Equal(action.Id, Assert.Single(loaded.StartupTriggers).ActionId);
                Assert.Equal("from editor", loaded.StartupTriggers[0].InputParameter);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task Boot_runs_only_frozen_library_entries_and_does_not_execute_or_log_legacy_items()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-startup-host-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        try
        {
            var action = Action("original"); var document = new ActionLibraryDocument { Actions = [action],
                StartupTriggers = [new() { ActionId = action.Id, Enabled = true }, new() { ActionId = action.Id, Enabled = true }] };
            var config = new RootConfig { Settings = new() { StartupDelaySeconds = 0, StartupWaitForReady = false } };
            var runner = new RunOrchestrator(() => config, () => directory, new AppDiagnostics(() => directory));
            var complete = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var opened = new List<string>(); var origins = new List<ActionInvocation>();
            runner.ActionCatalog = () => document;
            runner.CreateLibraryHost = (invocation, target) =>
            {
                origins.Add(invocation); Assert.Equal(0, target);
                return new() { Invocation = invocation, OpenUrl = url =>
                {
                    opened.Add(url);
                    if (opened.Count == 1) { ready.TrySetResult(); Assert.True(release.Wait(TimeSpan.FromSeconds(10))); }
                } };
            };
            runner.OnBootSequenceDone = () => complete.SetResult();
            host.Invoke(() => runner.RunLaunchAsync(true));
            await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
            ((UrlOperation)action.Content).Url = "https://example.com/changed"; document.StartupTriggers.Clear(); release.Set();
            await complete.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var until = DateTime.UtcNow.AddSeconds(10); while (runner.IsRunning && DateTime.UtcNow < until) await Task.Delay(5);
            Assert.False(runner.IsRunning); Assert.Equal(new[] { "https://example.com/original", "https://example.com/original" }, opened);
            Assert.All(origins, origin => { Assert.Equal(ActionEntrySource.Startup, origin.Source); Assert.False(origin.Interactive); });
            var log = File.ReadAllText(Path.Combine(directory, "clockwork.run.log"));
            Assert.DoesNotContain("existing", log); Assert.Contains("original", log);
        }
        finally { release.Set(); StopSignal.Clear(); Directory.Delete(directory, true); }
    }

    [Fact]
    public void A_manual_list_with_only_new_rules_still_asks_and_cancel_releases_the_gate()
    {
        host.Invoke(() =>
        {
            var action = Action("Confirm this action"); var directory = Path.Combine(Path.GetTempPath(), "cw-startup-cancel-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory));
                runner.ActionCatalog = () => new() { Actions = [action], StartupTriggers = [new() { ActionId = action.Id, Enabled = true }] };
                runner.CreateLibraryHost = (_, _) => throw new Exception("cancelled confirmation must not run");
                int confirmations = 0;
                BrandDialog.Rehearse = dialog =>
                {
                    confirmations++;
                    Assert.Contains(action.Name, Field<System.Windows.Controls.TextBlock>(dialog, "MsgText").Text);
                    Field<Button>(dialog, "NoBtn").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                };
                runner.RunLaunchAsync(false); runner.RunLaunchAsync(false);
                Assert.Equal(2, confirmations); Assert.False(runner.IsRunning); Assert.Empty(Directory.EnumerateFiles(directory));
            }
            finally { BrandDialog.Rehearse = null; Directory.Delete(directory, true); }
        });
    }
}
