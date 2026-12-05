using System.IO;
using System.Windows;
using System.Windows.Automation;
using Clockwork.Core;
using Clockwork.Engine;
using Clockwork.I18n;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using Application = System.Windows.Application;

namespace Clockwork.Tests.Views;

public partial class ActionBindingJourneyTests
{
    [Fact]
    public void Library_preset_edits_reach_inherited_entries_and_resetting_a_tile_restores_inheritance() => host.Invoke(() =>
    {
        var directory = Directory.CreateTempSubdirectory("cw-template-journey-");
        try
        {
            var path = Path.Combine(directory.FullName, ActionLibrary.FileName);
            var library = new ActionLibrary(path);
            var group = new ActionPanelGroup { Name = "Projects" };
            library.Save(new() { PanelGroups = [group] });
            ActionLibraryDocument Reload() => new ActionLibrary(path).Document;
            var runtime = new ActionRuntime();
            ActionFlowResult Run(ActionDefinition action, ActionLibraryDocument catalog, ActionEntrySource entry, string expected)
            {
                var runner = ReceiptHost(new(entry, action.Id), directory.FullName, expected);
                var result = runtime.Run(action, runner, catalog);
                Assert.True(result.Completed, result.Failure?.Error);
                return result;
            }

            const string presetName = "Project notes";
            ActionDefinition? seed = null;
            var main = new MainWindow(new(), () => { }, startupCatalog: Reload, editAction: (_, choice) => seed = choice)
                { AllowClose = true, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                main.Show();
                main.Tabs.SelectedItem = main.TabActions;
                main.UpdateLayout();
                WpfHost.ChooseMenu(main.GMore, Strings.Get("Builtin_Invoke"), BuiltinActions.Definition("launch").Name);
            }
            finally { main.Close(); }

            var editor = new ActionLibraryWindow(library, _ => { }, _ => null, seed: Assert.IsType<ActionDefinition>(seed),
                runWithTrace: (action, catalog, _) =>
                {
                    Assert.True(action.RunOptions.SingleInstance);
                    return Task.FromResult(Run(action, catalog, ActionEntrySource.Preview, "initial"));
                });
            Assert.True(WpfHost.DriveModal(editor, queue =>
            {
                var focused = Assert.IsAssignableFrom<System.Windows.Controls.Control>(System.Windows.Input.FocusManager.GetFocusedElement(editor));
                Assert.Equal(Strings.Get("Ed_Target"), AutomationProperties.GetName(focused));
                editor.NameBox.Text = "Library runner";
                Configure(editor.TemplateSettings, directory.FullName, "initial");
                queue(() =>
                {
                    var preset = Application.Current.Windows.OfType<ActionTemplateEditorWindow>().Single();
                    preset.NameBox.Text = presetName;
                    preset.SingleInstanceBox.IsChecked = true;
                    Assert.True(preset.RunButton.IsVisible);
                    Click(preset.RunButton);
                    Click(preset.SaveButton);
                });
                Click(editor.TemplateSettings.SettingsButton);
                Assert.Empty(Reload().Templates);
                Assert.True(editor.SingleInstanceBox.IsChecked);
                Assert.False(editor.SingleInstanceBox.IsEnabled);
                Click(editor.SaveLibraryButton);
            }, TimeSpan.FromSeconds(10)));
            var original = Reload();
            var key = Assert.Single(original.Templates).Key;
            Assert.Equal(key, Assert.IsType<ActionTemplateCall>(Assert.Single(original.Actions).Content).Key);

            var startup = new ActionStartupWindow(original, save: library.Save);
            Edit(startup, () =>
            {
                WpfHost.ChooseMenu(startup.TemplateButton, presetName);
                Click(startup.SaveButton);
            });

            var panel = new ActionPanelWindow(Reload(), groupId: group.Id, save: library.Save);
            Edit(panel, () =>
            {
                var add = WpfHost.Descendants(panel).OfType<Button>().Single(button => button.IsVisible &&
                    AutomationProperties.GetName(button) == Strings.Get("Panel_AddTile") && AutomationProperties.GetHelpText(button) == group.Name);
                WpfHost.ChooseMenu(add, Strings.Get("Tpl_Use"), presetName);
                var reset = panel.TemplateSettings.SettingsButton;
                Assert.False(reset.IsEnabled);
                Configure(panel.TemplateSettings, directory.FullName, "local");
                Assert.True(reset.IsEnabled);
                panel.TitleBox.Text = "Project tile";
                Click(panel.SaveButton);
            });

            var manager = new TemplateManagerWindow(Reload(), save: library.Save);
            Assert.True(WpfHost.DriveModal(manager, queue =>
            {
                manager.PersonalOnly.IsChecked = true;
                manager.SearchBox.Text = BuiltinActions.Definition("launch").Name;
                Assert.Single(manager.List.Items);
                queue(() =>
                {
                    var preset = Application.Current.Windows.OfType<ActionTemplateEditorWindow>().Single();
                    Assert.Equal(presetName, preset.NameBox.Text);
                    Configure(preset.BuiltinSettings, directory.FullName, "updated");
                    Click(preset.SaveButton);
                });
                Click(manager.EditBtn);
                Assert.True(manager.SaveButton.IsDefault);
                Assert.Contains("initial", ((BuiltinActionCall)Assert.Single(Reload().Templates).Definition.Content).Parameters["arguments"]);
                Click(manager.SaveButton);
            }, TimeSpan.FromSeconds(10)));

            var saved = Reload();
            Assert.Equal("arguments", Assert.Single(saved.PanelLocations.Single().Template!.Parameters).Key);
            Run(Assert.Single(saved.Actions), saved, ActionEntrySource.Direct, "updated");
            var startupResult = new ActionStartupPlan(saved).RunAsync(
                (_, action, doc, _) => Task.FromResult(Run(action, doc, ActionEntrySource.Startup, "updated")),
                _ => Task.FromResult(true), () => false).GetAwaiter().GetResult();
            Assert.Equal(1, startupResult.Summary.Total);
            Assert.Equal(0, startupResult.Summary.Fail);
            ClickRuntimeTile(saved, "Project tile", s => Run(s.Action, s.Document, ActionEntrySource.Panel, "local"));

            var editTile = new ActionPanelWindow(saved, locationId: saved.PanelLocations.Single().Id, save: library.Save);
            Edit(editTile, () =>
            {
                var reset = editTile.TemplateSettings.SettingsButton;
                Assert.True(reset.IsEnabled);
                Click(reset);
                Assert.False(reset.IsEnabled);
                Click(editTile.SaveButton);
            });
            saved = Reload();
            Assert.Empty(Assert.Single(saved.PanelLocations).Template!.Parameters);
            ClickRuntimeTile(saved, "Project tile", s => Run(s.Action, s.Document, ActionEntrySource.Panel, "updated"));
            Assert.Equal(new[] { "initial", "updated", "updated", "local", "updated" },
                File.ReadAllLines(Path.Combine(directory.FullName, "receipt.txt")));
        }
        finally { directory.Delete(true); }
    });
}
