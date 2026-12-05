using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Input;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using DataGrid = System.Windows.Controls.DataGrid;
using ListBox = System.Windows.Controls.ListBox;
using TabControl = System.Windows.Controls.TabControl;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class PublicSubprogramEditorTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType()
        .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static T Child<T>(Window owner) where T : Window
        => System.Windows.Application.Current.Windows.OfType<T>().Single(w => w.Owner == owner);

    [Fact]
    public void Editor_promotes_edits_and_copies_a_shared_definition_without_mutating_the_parent_draft()
    {
        host.Invoke(() =>
        {
            var repeat = ActionModules.Create("sys:repeat"); repeat.Inputs["startIndex"].Value = "$= {value} * 2";
            repeat.Inputs["repeatDelayMs"].Value = "0"; repeat.Outputs["count"] = "answer";
            var sub = new ActionSubprogram { Name = "Reusable", Variables = [new() { Name = "value", Type = ActionValueType.Number, DefaultValue = "3", IsInput = true },
                new() { Name = "answer", Type = ActionValueType.Number, IsOutput = true }], Steps = [repeat] };
            var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id;
            call.Inputs["input:value"] = new() { Value = "4" }; call.Outputs["output:answer"] = "answer";
            var original = new ActionProgram { Variables = [new() { Name = "answer", Type = ActionValueType.Number }], Subprograms = [sub], Steps = [call] };
            var action = new ActionDefinition { Name = "caller", Content = original };
            var document = new ActionLibraryDocument { Actions = [action] };
            var copiedParameters = new List<string>();
            var editor = new ActionProgramWindow(original, new(document, action.Id, CopyParameterText: copiedParameters.Add))
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            editor.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    ((ListBox)editor.FindName("SubprogramList")).SelectedItem = editor.Program.Subprograms.Single();
                    Invoke(editor, "PromoteSubprogram");
                    Assert.Empty(editor.Program.Subprograms); Assert.Single(editor.LibraryDraft.PublicSubprograms);
                    editor.Dispatcher.BeginInvoke(() =>
                    {
                        var manager = Child<PublicSubprogramsWindow>(editor);
                        try
                        {
                            manager.Dispatcher.BeginInvoke(() =>
                            {
                                var body = Child<ActionProgramWindow>(manager);
                                try
                                {
                                    var input = ((StackPanel)body.FindName("ParameterPanel")).Children.OfType<TextBox>().Single(t => Equals(t.Tag, "startIndex"));
                                    input.Text = "$= {value} * 3";
                                    var copy = input.InputBindings.OfType<KeyBinding>().Single(b => b.Key == Key.C && b.Modifiers == (ModifierKeys.Control | ModifierKeys.Shift));
                                    Assert.IsType<RoutedCommand>(copy.Command).Execute(null, input);
                                    Assert.Equal([input.Text], copiedParameters);
                                    Invoke(body, "SaveProgram");
                                }
                                catch (Exception ex) { failure = ex; body.Close(); }
                            }, DispatcherPriority.ApplicationIdle);
                            Invoke(manager, "EditPublic"); Assert.Null(failure); Invoke(manager, "SavePublic");
                        }
                        catch (Exception ex) { failure = ex; manager.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(editor, "ManagePublicSubprograms"); Assert.Null(failure);
                    Invoke(editor, "CopyPublicToLocal");
                    var copy = editor.Program.Subprograms.Single(); Assert.NotEqual(sub.Id, copy.Id);
                    ((TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 0;
                    var fields = ((StackPanel)editor.FindName("ParameterPanel")).Children;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "subprogram")).SelectedValue = "Local:" + copy.Id;
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "input:value")).SelectedValue = "";
                    fields.OfType<TextBox>().Single(t => Equals(t.Tag, "input:value")).Text = "4";
                    fields.OfType<ComboBox>().Single(c => Equals(c.Tag, "output:answer")).SelectedValue = "answer";
                    Invoke(editor, "SaveProgram");
                }
                catch (Exception ex) { failure = ex; editor.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var saved = editor.ShowDialog(); Assert.Null(failure); Assert.True(saved);
            Assert.Empty(document.PublicSubprograms); Assert.Single(original.Subprograms); Assert.Equal(ActionSubprogramScope.Local, call.SubprogramScope);
            action.Content = editor.Program;
            var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }, editor.LibraryDraft);
            Assert.True(result.Completed); Assert.Equal(12d, result.Variables["answer"]);
        });
    }

    [Fact]
    public void Manager_creates_and_edits_public_input_output_flags_through_the_modal_chain()
    {
        host.Invoke(() =>
        {
            var original = new ActionLibraryDocument();
            ActionLibraryDocument? persisted = null;
            var manager = new PublicSubprogramsWindow(original, save: draft => persisted = ConfigStore.DeepClone(draft))
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            manager.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    Invoke(manager, "AddPublic"); ((TextBox)manager.FindName("NameBox")).Text = "Shared";
                    manager.Dispatcher.BeginInvoke(() =>
                    {
                        var editor = Child<ActionProgramWindow>(manager);
                        try
                        {
                            Assert.Equal(Visibility.Collapsed, ((TabItem)editor.FindName("PublicSubprogramsTab")).Visibility);
                            var variables = (ObservableCollection<ActionVariable>)((DataGrid)editor.FindName("VariablesGrid")).ItemsSource;
                            variables.Add(new() { Name = "input", IsInput = true });
                            variables.Add(new() { Name = "output", DefaultValue = "shared value", IsOutput = true });
                            System.Windows.Input.ApplicationCommands.Save.Execute(null, editor);
                        }
                        catch (Exception ex) { failure = ex; editor.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(manager, "EditPublic"); Assert.Null(failure);
                    ((TextBox)manager.FindName("FilterText")).Text = "shared";
                    Assert.Single(((ListBox)manager.FindName("PublicList")).Items.Cast<object>());
                    Assert.Contains(manager.InputBindings.Cast<System.Windows.Input.InputBinding>(), b =>
                        b is System.Windows.Input.KeyBinding key && key.Key == System.Windows.Input.Key.S
                        && key.Modifiers == System.Windows.Input.ModifierKeys.Control);
                    Assert.Null(persisted);
                    System.Windows.Input.ApplicationCommands.Save.Execute(null, manager);
                }
                catch (Exception ex) { failure = ex; manager.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            var saved = manager.ShowDialog(); Assert.Null(failure); Assert.True(saved); Assert.Empty(original.PublicSubprograms);
            var sub = manager.Document.PublicSubprograms.Single(); Assert.True(sub.Variables[0].IsInput); Assert.True(sub.Variables[1].IsOutput);
            Assert.Equal(sub.Id, Assert.Single(Assert.IsType<ActionLibraryDocument>(persisted).PublicSubprograms).Id);
            var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.SubprogramScope = ActionSubprogramScope.Public;
            call.Outputs["output:output"] = "answer";
            var action = new ActionDefinition { Name = "caller", Content = new ActionProgram
                { Variables = [new() { Name = "answer" }], Steps = [call] } };
            Assert.Equal("shared value", new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }, manager.Document).Variables["answer"]);
        });
    }

    [Fact]
    public void Referenced_public_deletion_shows_the_actual_caller_and_preserves_the_definition()
    {
        host.Invoke(() =>
        {
            var sub = new ActionSubprogram { Name = "Referenced" };
            var call = ActionModules.Create("sys:subprogram"); call.SubprogramId = sub.Id; call.SubprogramScope = ActionSubprogramScope.Public;
            var actor = new ActionDefinition { Name = "Actual caller", Content = new ActionProgram { Steps = [call] } };
            var manager = new PublicSubprogramsWindow(new() { Actions = [actor], PublicSubprograms = [sub] })
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            manager.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    manager.Dispatcher.BeginInvoke(() =>
                    {
                        var references = Child<ActionReferencesWindow>(manager);
                        try
                        {
                            var text = string.Join("\n", references.ReferenceList.Items.Cast<object>());
                            Assert.Contains(actor.Name, text); Assert.Contains(call.Id, text);
                            Assert.Equal(Visibility.Visible, ((TextBlock)references.FindName("BlockedHint")).Visibility);
                        }
                        catch (Exception ex) { failure = ex; }
                        finally { references.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(manager, "DeletePublic"); Assert.Null(failure); Assert.Single(manager.Document.PublicSubprograms);
                }
                catch (Exception ex) { failure = ex; }
                finally { manager.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            manager.ShowDialog(); Assert.Null(failure);
        });
    }

    [Fact]
    public void Unused_recursive_public_definition_is_deleted_only_after_confirmation()
    {
        host.Invoke(() =>
        {
            var sub = new ActionSubprogram { Name = "Recursive" };
            var self = ActionModules.Create("sys:subprogram"); self.SubprogramId = sub.Id; self.SubprogramScope = ActionSubprogramScope.Public;
            sub.Steps.Add(self);
            var original = new ActionLibraryDocument { PublicSubprograms = [sub] };
            var manager = new PublicSubprogramsWindow(original)
                { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            var previous = BrandDialog.Rehearse; Exception? failure = null;
            manager.Dispatcher.BeginInvoke(() =>
            {
                try
                {
                    BrandDialog.Rehearse = dialog => dialog.Close();
                    Invoke(manager, "DeletePublic"); Assert.Single(manager.Document.PublicSubprograms);
                    BrandDialog.Rehearse = dialog =>
                    {
                        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(650) };
                        timer.Tick += (_, _) =>
                        {
                            timer.Stop();
                            ((System.Windows.Controls.Button)dialog.FindName("YesBtn")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                        };
                        timer.Start();
                    };
                    Invoke(manager, "DeletePublic"); Assert.Empty(manager.Document.PublicSubprograms); Invoke(manager, "SavePublic");
                }
                catch (Exception ex) { failure = ex; manager.Close(); }
                finally { BrandDialog.Rehearse = previous; }
            }, DispatcherPriority.ApplicationIdle);
            var saved = manager.ShowDialog(); Assert.Null(failure); Assert.True(saved); Assert.Single(original.PublicSubprograms);
        });
    }
}
