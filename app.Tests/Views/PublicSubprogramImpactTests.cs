using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using Panel = System.Windows.Controls.Panel;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class PublicSubprogramImpactTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
        .Invoke(window, [window, new RoutedEventArgs()]);
    private static T Child<T>(Window owner) where T : Window => System.Windows.Application.Current.Windows.OfType<T>().Single(w => w.Owner == owner);

    [Theory] [InlineData(false)] [InlineData(true)]
    public void Editing_a_public_input_shows_its_callers_before_accepting_or_cancelling_the_manager(bool cancel)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-public-impact-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            var original = ActionPublicSubprogramChangesTests.Document();
            var manager = new PublicSubprogramsWindow(original) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            manager.Dispatcher.BeginInvoke(() => {
                try
                {
                    Assert.Equal(Visibility.Collapsed, ((FrameworkElement)manager.FindName("InterfaceImpactPanel")).Visibility);
                    manager.Dispatcher.BeginInvoke(() => {
                        var editor = Child<ActionProgramWindow>(manager);
                        try { editor.Program.Variables.Single(v => v.IsInput).DefaultValue = "9"; Invoke(editor, "SaveProgram"); }
                        catch (Exception error) { failure = error; editor.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(manager, "EditPublic"); Assert.Null(failure);
                    Assert.Equal(Visibility.Visible, ((FrameworkElement)manager.FindName("InterfaceImpactPanel")).Visibility);
                    Assert.Equal(2, Assert.Single(manager.InterfaceChanges).References.Count);
                    Assert.Equal("1", original.PublicSubprograms[0].Variables[0].DefaultValue);
                    manager.Dispatcher.BeginInvoke(() => {
                        var references = Child<ActionReferencesWindow>(manager);
                        try
                        {
                            string text = string.Join("\n", references.ReferenceList.Items.Cast<object>());
                            foreach (var caller in original.Actions)
                            { Assert.Contains(caller.Name, text); Assert.Contains(((ActionProgram)caller.Content).Steps[0].Id, text); }
                        }
                        catch (Exception error) { failure = error; }
                        finally { references.Close(); }
                    }, DispatcherPriority.ApplicationIdle);
                    Invoke(manager, "ReviewInterfaceChanges"); Assert.Null(failure);
                    if (cancel) manager.Close(); else Invoke(manager, "SavePublic");
                }
                catch (Exception error) { failure = error; manager.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.Equal(!cancel, manager.ShowDialog() == true); Assert.Null(failure);
            Assert.Equal("1", original.PublicSubprograms[0].Variables[0].DefaultValue);
            if (cancel) return;
            string path = Path.Combine(folder, ActionLibrary.FileName); new ActionLibrary(path).Save(manager.Document);
            var saved = new ActionLibrary(path).Document; Assert.Equal("9", saved.PublicSubprograms[0].Variables[0].DefaultValue);
            foreach (var action in saved.Actions)
            {
                Assert.Equal("4", ((ActionProgram)action.Content).Steps[0].Inputs["input:value"].Value);
                var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }, saved);
                Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(4d, result.Variables["result"]);
            }
        }); } finally { Directory.Delete(folder, true); }
    }
    private static void Click(System.Windows.Controls.Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

    [Theory] [InlineData(true)] [InlineData(false)]
    public void Shared_call_can_be_bound_repaired_and_run_through_the_enclosing_action(bool save)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-call-repair-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try { host.Invoke(() =>
        {
            var document = ActionPublicSubprogramChangesTests.Document();
            var sub = document.PublicSubprograms.Single();
            sub.Variables.Add(new() { Name = "unused", IsOutput = true });
            var first = (ActionProgram)document.Actions[0].Content;
            first.Steps.Clear();
            foreach (var action in document.Actions)
            {
                var program = (ActionProgram)action.Content;
                program.Variables.Add(new() { Name = "discard" });
                foreach (var call in program.Steps) call.Outputs["output:unused"] = "discard";
            }
            string path = Path.Combine(folder, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            library.Save(document);
            var results = new List<object>();
            var outer = new ActionLibraryWindow(library, _ => { }, _ => null, document.Actions[0].Id, (action, draft) => {
                var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }, draft);
                results.Add(result.Variables["result"]);
                return Task.FromResult(result);
            });
            var accepted = WpfHost.DriveModal(outer, queue =>
            {
                queue(() =>
                {
                    var designer = Child<ActionProgramWindow>(outer);
                    designer.AdvancedToolsToggle.IsChecked = true;
                    designer.ProgramTabs.SelectedItem = designer.PublicSubprogramsTab;
                    Click(designer.InsertPublicCallButton);
                    Assert.Same(designer.StepsTab, designer.ProgramTabs.SelectedItem);
                    var fields = designer.ParameterPanel.Children;
                    System.Windows.Controls.ComboBox Pick(string key) => fields.OfType<System.Windows.Controls.ComboBox>().Single(c => Equals(c.Tag, key));
                    var input = Pick("input:value");
                    designer.UpdateLayout();
                    Assert.True(input.IsVisible);
                    Assert.Equal("\0", input.SelectedValue);
                    Assert.Contains("1", input.SelectedItem.ToString());
                    Assert.False(designer.Program.Steps.Single().Inputs.ContainsKey("input:value"));
                    Assert.True(Pick("output:answer").IsVisible);
                    Pick("output:answer").SelectedValue = "result";
                    Pick("output:unused").SelectedValue = "discard";
                    Click(designer.RunProgramButton);
                    input.SelectedValue = "";
                    fields.OfType<TextBox>().Single(t => Equals(t.Tag, "input:value")).Text = "8";
                    Click(designer.RunProgramButton);

                    designer.ProgramTabs.SelectedItem = designer.PublicSubprogramsTab;
                    queue(() =>
                    {
                        var manager = Child<PublicSubprogramsWindow>(designer);
                        queue(() =>
                        {
                            var body = Child<ActionProgramWindow>(manager);
                            body.SidebarVariables.SelectedItem = body.Program.Variables.Single(v => v.Name == "value");
                            queue(() => {
                                var variable = Child<ActionVariableWindow>(body);
                                Assert.True(variable.InputCheck.IsChecked);
                                variable.NameBox.Text = "amount";
                                Click(variable.SaveVariableButton);
                            });
                            Click(body.EditSidebarVariableButton);
                            body.SidebarVariables.SelectedItem = body.Program.Variables.Single(v => v.Name == "unused");
                            Click(body.DeleteSidebarVariableButton);
                            Click(body.SaveProgramButton);
                        });
                        Invoke(manager, "EditPublic");
                        queue(() =>
                        {
                            var refs = Child<ActionReferencesWindow>(manager);
                            Assert.Equal(2, refs.ReferenceList.Items.Count);
                            foreach (var caller in document.Actions)
                            {
                                refs.ReferenceList.SelectedItem = refs.ReferenceList.Items.Cast<object>().Single(row => row.ToString()!.Contains(caller.Name));
                                Assert.True(refs.RepairScroll.IsVisible);
                                Assert.Contains("unused", refs.ReferenceList.SelectedItem.ToString());
                                var controls = WpfHost.Descendants(refs.RepairPanel);
                                var move = controls.OfType<System.Windows.Controls.ComboBox>().Single(c => Equals(c.Tag, "replace:input:value"));
                                move.SelectedItem = "amount";
                                Click(controls.OfType<System.Windows.Controls.Button>().Single(b => Equals(b.Tag, "remove:output:unused")));
                                Assert.False(refs.RepairScroll.IsVisible);
                            }
                            refs.Close();
                        });
                        Invoke(manager, "SavePublic");
                        Assert.True(manager.IsVisible);
                        Invoke(manager, "SavePublic");
                    });
                    Click(designer.ManagePublicButton);
                    designer.ProgramTabs.SelectedItem = designer.StepsTab;
                    Click(designer.RunProgramButton);
                    Click(designer.SaveProgramButton);
                });
                Click(outer.ProgramButton);
                if (!outer.IsVisible) return;
                if (save) Click(outer.SaveLibraryButton); else outer.Close();
            }, TimeSpan.FromSeconds(25));
            Assert.Equal(save, accepted == true);
            Assert.Equal(new object[] { 1d, 8d, 8d }, results);
            var saved = new ActionLibrary(path).Document;
            if (!save)
            {
                Assert.Empty(((ActionProgram)saved.Actions[0].Content).Steps);
                Assert.Equal("value", saved.PublicSubprograms[0].Variables[0].Name);
                Assert.Contains("output:unused", ((ActionProgram)saved.Actions[1].Content).Steps[0].Outputs.Keys);
                return;
            }
            foreach (var action in saved.Actions)
            {
                var step = ((ActionProgram)action.Content).Steps.Single();
                Assert.False(step.Inputs.ContainsKey("input:value"));
                Assert.False(step.Outputs.ContainsKey("output:unused"));
                var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }, saved);
                Assert.True(result.Completed, result.Failure?.Error);
                Assert.Equal(action.Id == saved.Actions[0].Id ? 8d : 4d, result.Variables["result"]);
            }
        }); } finally { Directory.Delete(folder, true); }
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void Step_editor_repairs_a_renamed_output_and_creates_a_receiver_in_the_same_draft(bool accept) => host.Invoke(() =>
    {
        var document = ActionPublicSubprogramChangesTests.Document();
        var sub = document.PublicSubprograms.Single();
        sub.Variables.Single(v => v.IsOutput).Name = "returned";
        sub.Steps[0].Outputs["output"] = "returned";
        var body = (ActionProgram)document.Actions[0].Content;
        var editor = new ActionProgramWindow(body, new(document, document.Actions[0].Id));
        WpfHost.DriveModal(editor, queue =>
        {
            queue(() =>
            {
                var dialog = Child<ActionStepParametersWindow>(editor);
                var replace = WpfHost.Descendants(editor.ParameterPanel).OfType<System.Windows.Controls.ComboBox>()
                    .Single(c => Equals(c.Tag, "replace:output:answer"));
                replace.SelectedItem = "returned";
                var output = editor.ParameterPanel.Children.OfType<System.Windows.Controls.ComboBox>().Single(c => Equals(c.Tag, "output:returned"));
                Assert.Equal("result", output.SelectedValue);
                queue(() => {
                    var variable = Child<ActionVariableWindow>(dialog);
                    Assert.Equal(ActionValueType.Number, variable.TypePicker.SelectedValue);
                    Assert.Equal("returned", variable.NameBox.Text);
                    Click(variable.SaveVariableButton);
                });
                output.SelectedIndex = output.Items.Count - 1;
                Assert.Equal("returned", editor.Program.Steps[0].Outputs["output:returned"]);
                dialog.UpdateLayout();
                var bottom = dialog.AcceptButton.TranslatePoint(new System.Windows.Point(0, dialog.AcceptButton.ActualHeight), dialog).Y;
                Assert.InRange(bottom, 1, Math.Min(dialog.ActualHeight, WindowSizing.WorkAreaHeight(dialog)));
                if (accept) Click(dialog.AcceptButton); else dialog.Close();
            });
            Click(editor.EditStepButton);
            if (!editor.IsVisible) return;
            if (accept) Click(editor.SaveProgramButton); else editor.Close();
        }, TimeSpan.FromSeconds(15));
        Assert.Equal(accept, editor.Program.Variables.Any(v => v.Name == "returned"));
        Assert.Equal(!accept, editor.Program.Steps[0].Outputs.ContainsKey("output:answer"));
        if (accept)
        {
            var result = new ActionRuntime().Run(editor.LibraryDraft.Actions[0], new() { OpenUrl = _ => { } }, editor.LibraryDraft);
            Assert.True(result.Completed, result.Failure?.Error);
            Assert.Equal(4d, result.Variables["returned"]);
        }
    });

    [Fact]
    public void Name_edit_and_revert_refresh_the_notice_without_an_extra_confirmation() => host.Invoke(() =>
    {
        var original = ActionPublicSubprogramChangesTests.Document(); var manager = new PublicSubprogramsWindow(original);
        try
        {
            var name = (TextBox)manager.FindName("NameBox"); name.Text = "New name";
            Assert.Single(manager.InterfaceChanges); Assert.Equal(Visibility.Visible, ((FrameworkElement)manager.FindName("InterfaceImpactPanel")).Visibility);
            name.Text = "Shared"; Assert.Empty(manager.InterfaceChanges);
            Assert.Equal(Visibility.Collapsed, ((FrameworkElement)manager.FindName("InterfaceImpactPanel")).Visibility);
            Assert.Equal("Shared", original.PublicSubprograms[0].Name);
        }
        finally { manager.Close(); }
    });
    [Fact]
    public void Filtering_does_not_hide_pending_changes_and_the_footer_stays_inside_a_small_layout() => host.Invoke(() =>
    {
        var manager = new PublicSubprogramsWindow(ActionPublicSubprogramChangesTests.Document()) { Width = 620, Height = 464,
            ShowActivated = false, FlowDirection = System.Windows.FlowDirection.RightToLeft, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try
        {
            manager.Document.PublicSubprograms[0].Variables[0].DefaultValue = "2"; manager.RefreshInterfaceChanges();
            ((TextBox)manager.FindName("FilterText")).Text = "no match"; manager.Show(); manager.UpdateLayout();
            Assert.Single(manager.InterfaceChanges); Assert.Equal(Visibility.Visible, ((FrameworkElement)manager.FindName("InterfaceImpactPanel")).Visibility);
            var grid = Assert.IsType<Grid>(manager.Content); var footer = grid.Children.OfType<Panel>().Single(p => Grid.GetRow(p) == 4);
            var bottom = footer.TranslatePoint(new(0, footer.ActualHeight), manager);
            Assert.True(footer.ActualWidth > 0 && footer.ActualHeight > 0); Assert.True(bottom.Y <= manager.ActualHeight);
            Assert.True(((FrameworkElement)manager.FindName("PublicList")).ActualHeight > 0);
        }
        finally { manager.Close(); }
    });
}
