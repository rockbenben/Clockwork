using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionMetadataEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
        .Invoke(window, [window, new RoutedEventArgs()]);
    private static T Quiet<T>(T window) where T : Window { window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000; return window; }

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Library_trials_receive_metadata_from_the_draft_and_only_acceptance_publishes_it(bool cancel)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-metadata-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            string path = Path.Combine(folder, ActionLibrary.FileName); var library = new ActionLibrary(path);
            var action = new ActionDefinition { Name = "shared", Content = new UrlOperation { Url = "https://example.com" } };
            library.Save(new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }],
                HotkeyTriggers = [new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+U" }] });
            int trials = 0; ActionDefinition? trial = null;
            var editor = Quiet(new ActionLibraryWindow(library, _ => throw new Exception("must use trial host"), _ => null,
                runDefinition: (definition, _) => {
                    trial = ConfigStore.DeepClone(definition); trials++;
                    return Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []));
                }));
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() => {
                try
                {
                    Field<TextBox>(editor, "DescriptionBox").Text = ActionMetadataTests.Description;
                    Field<CheckBox>(editor, "SingleInstanceBox").IsChecked = true; Field<CheckBox>(editor, "IgnoreGlobalStopBox").IsChecked = true;
                    Invoke(editor, "TryAction"); Assert.Equal(1, trials); Assert.NotNull(trial);
                    Assert.Equal(ActionMetadataTests.Description, trial.Description); Assert.True(trial.RunOptions.SingleInstance); Assert.True(trial.RunOptions.IgnoreGlobalStop);
                    Assert.Equal("", library.Document.Actions[0].Description);
                    if (cancel) editor.Close(); else Invoke(editor, "SaveAction");
                }
                catch (Exception error) { failure = error; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(!cancel, editor.ShowDialog() == true); Assert.Null(failure);
            var saved = new ActionLibrary(path).Document;
            Assert.Equal(cancel ? "" : ActionMetadataTests.Description, saved.Actions[0].Description);
            Assert.Equal(!cancel, saved.Actions[0].RunOptions.SingleInstance); Assert.Equal(!cancel, saved.Actions[0].RunOptions.IgnoreGlobalStop);
            Assert.Equal(saved.Actions[0].Description, saved.Resolve(saved.PanelLocations[0].ActionId).Description);
            Assert.Equal(saved.Actions[0].RunOptions.SingleInstance, saved.Resolve(saved.HotkeyTriggers[0].ActionId).RunOptions.SingleInstance);
        }); } finally { Directory.Delete(folder, true); }
    }
    [Fact]
    public void Script_trial_freezes_the_metadata_controls_and_save_keeps_literal_notes() => host.Invoke(() =>
    {
        var action = ActionScriptTests.Script("string Main() => \"ok\";"); var release = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var editor = Quiet(new ActionScriptWindow(action, new() { Actions = [action] }, (definition, _, _) => {
            Assert.Equal(ActionMetadataTests.Description, definition.Description); Assert.True(definition.RunOptions.SingleInstance); Assert.True(definition.RunOptions.IgnoreGlobalStop); return release.Task;
        })); Exception? failure = null;
        editor.Dispatcher.BeginInvoke(async () => {
            try
            {
                var notes = Field<TextBox>(editor, "DescriptionBox"); var single = Field<CheckBox>(editor, "SingleInstanceBox");
                notes.Text = ActionMetadataTests.Description; single.IsChecked = true; var ignore = Field<CheckBox>(editor, "IgnoreGlobalStopBox"); ignore.IsChecked = true; Invoke(editor, "RunSource");
                Assert.True(notes.IsReadOnly); Assert.False(single.IsEnabled); Assert.False(ignore.IsEnabled);
                release.SetResult(new(true, false, new Dictionary<string, object>(), [], ReturnValue: "ok"));
                await editor.RunningTask!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.False(notes.IsReadOnly); Assert.True(single.IsEnabled); Assert.True(ignore.IsEnabled);
                Invoke(editor, "SaveSource");
            }
            catch (Exception error) { failure = error; release.TrySetResult(new(false, true, new Dictionary<string, object>(), [])); Invoke(editor, "DiscardSource"); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.True(editor.ShowDialog()); Assert.Null(failure); Assert.Equal(ActionMetadataTests.Description, editor.Definition.Description);
        Assert.True(editor.Definition.RunOptions.SingleInstance); Assert.True(editor.Definition.RunOptions.IgnoreGlobalStop); Assert.Equal("", action.Description); Assert.False(action.RunOptions.SingleInstance);
    });
    [Theory] [InlineData(0)] [InlineData(1)] [InlineData(2)]
    public void Editing_only_notes_or_the_run_option_still_uses_the_unsaved_close_prompt(int option) => host.Invoke(() =>
    {
        var action = ActionScriptTests.Script("void Main() {}"); var editor = Quiet(new ActionScriptWindow(action, new() { Actions = [action] })); Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() => {
            try
            {
                if (option > 0) Field<CheckBox>(editor, option == 1 ? "SingleInstanceBox" : "IgnoreGlobalStopBox").IsChecked = true;
                else Field<TextBox>(editor, "DescriptionBox").Text = "unsaved notes";
                Invoke(editor, "CloseSource"); Assert.True(editor.IsVisible); Assert.Equal(Visibility.Visible, Field<FrameworkElement>(editor, "ClosePrompt").Visibility);
                Invoke(editor, "CancelClose"); Assert.True(editor.IsVisible); Assert.Equal(Visibility.Collapsed, Field<FrameworkElement>(editor, "ClosePrompt").Visibility);
            }
            catch (Exception error) { failure = error; }
            finally { Invoke(editor, "DiscardSource"); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.NotEqual(true, editor.ShowDialog()); Assert.Null(failure); Assert.Equal("", action.Description); Assert.False(action.RunOptions.SingleInstance);
    });
    [Fact]
    public void The_script_child_returns_metadata_to_the_library_fields_before_final_save()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-metadata-script-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            string path = Path.Combine(folder, ActionLibrary.FileName); var library = new ActionLibrary(path);
            library.Save(new() { Actions = [ActionScriptTests.Script("void Main() {}")] });
            var root = Quiet(new ActionLibraryWindow(library, _ => { }, _ => null)); Exception? failure = null;
            root.Dispatcher.BeginInvoke(() => {
                try
                {
                    Field<TextBox>(root, "DescriptionBox").Text = "outer"; Field<CheckBox>(root, "SingleInstanceBox").IsChecked = true; Field<CheckBox>(root, "IgnoreGlobalStopBox").IsChecked = true;
                    root.Dispatcher.BeginInvoke(() => {
                        var child = System.Windows.Application.Current.Windows.OfType<ActionScriptWindow>().Single(w => w.Owner == root);
                        try
                        {
                            Assert.Equal("outer", Field<TextBox>(child, "DescriptionBox").Text); Assert.True(Field<CheckBox>(child, "SingleInstanceBox").IsChecked); Assert.True(Field<CheckBox>(child, "IgnoreGlobalStopBox").IsChecked);
                            Field<TextBox>(child, "DescriptionBox").Text = "inner"; Field<CheckBox>(child, "SingleInstanceBox").IsChecked = false; Field<CheckBox>(child, "IgnoreGlobalStopBox").IsChecked = false; Invoke(child, "SaveSource");
                        }
                        catch (Exception error) { failure = error; Invoke(child, "DiscardSource"); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(root, "EditScript"); Assert.Null(failure); Assert.Equal("inner", Field<TextBox>(root, "DescriptionBox").Text);
                    Assert.False(Field<CheckBox>(root, "SingleInstanceBox").IsChecked); Assert.False(Field<CheckBox>(root, "IgnoreGlobalStopBox").IsChecked); Invoke(root, "SaveAction");
                }
                catch (Exception error) { failure = error; root.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(root.ShowDialog()); Assert.Null(failure); var saved = new ActionLibrary(path).Document.Actions[0];
            Assert.Equal("inner", saved.Description); Assert.False(saved.RunOptions.SingleInstance); Assert.False(saved.RunOptions.IgnoreGlobalStop);
        }); } finally { Directory.Delete(folder, true); }
    }
    [Theory] [InlineData(false)] [InlineData(true)]
    public void Template_body_editing_sees_current_metadata_and_cancel_keeps_the_source(bool cancel) => host.Invoke(() =>
    {
        var original = ActionTemplates.BuiltIn("search"); var editor = Quiet(new ActionTemplateEditorWindow(original, new())); Exception? failure = null;
        editor.Dispatcher.BeginInvoke(() => {
            try
            {
                Field<TextBox>(editor, "DescriptionBox").Text = ActionMetadataTests.Description; Field<CheckBox>(editor, "SingleInstanceBox").IsChecked = true; Field<CheckBox>(editor, "IgnoreGlobalStopBox").IsChecked = true;
                editor.Dispatcher.BeginInvoke(() => {
                    var child = System.Windows.Application.Current.Windows.OfType<ActionProgramWindow>().Single(w => w.Owner == editor);
                    try { var definition = Assert.Single(child.LibraryDraft.Actions);
                        Assert.NotEqual(editor.Definition.Id, definition.Id);
                        Assert.Equal(ActionMetadataTests.Description, definition.Description);
                        Assert.True(definition.RunOptions.SingleInstance); Assert.True(definition.RunOptions.IgnoreGlobalStop); Invoke(child, "SaveProgram"); }
                    catch (Exception error) { failure = error; child.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Invoke(editor, "EditBody"); Assert.Null(failure); if (cancel) editor.Close(); else Invoke(editor, "SaveTemplate");
            }
            catch (Exception error) { failure = error; editor.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        Assert.Equal(!cancel, editor.ShowDialog() == true); Assert.Null(failure); Assert.Equal("", original.Description); Assert.False(original.RunOptions.SingleInstance);
        if (!cancel) { Assert.Equal(ActionMetadataTests.Description, editor.Definition.Description); Assert.True(editor.Definition.RunOptions.SingleInstance); Assert.True(editor.Definition.RunOptions.IgnoreGlobalStop); }
    });
}
