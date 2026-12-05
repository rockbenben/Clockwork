using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Services;
using Clockwork.Tests.Core;
using Clockwork.Views;
using MenuItem = System.Windows.Controls.MenuItem;
using ContextMenu = System.Windows.Controls.ContextMenu;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptShowMenuViewTests(WpfHost host)
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public void A_returned_script_menu_dispatches_actual_commands_and_management_controls_without_opening_a_native_popup(bool customOnly)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-script-show-view-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var target = ActionScriptTests.Script("string Main(string quicker_in_param=\"\")=>qk.Context.Trigger+\"|\"+qk.Context.Input+\"|\"+quicker_in_param;\n[ActionMenu(\"Declared\",Icon=\"fa:Solid_Circle\")] void Menu(){qk.Log(\"declared\");}");
                target.Id = "target"; target.MenuDefinition = "Static|  $= {raw}|tail  ";
                var controller = ActionScriptTests.Script("string Main(){qk.Actions.ShowContextMenu(\"target\",customOnly:" + (customOnly ? "true" : "false") + ");return \"returned\";}");
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [controller, target] });
                var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
                runner.ButtonStates.LoadPersistentState(Path.Combine(directory, ActionButtonStates.FileName)); runner.ButtonStates.SetContextMenu(target.Id, ActionScriptMenu.Parse("Dynamic|dynamic"));
                var window = new Window { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Width = 100, Height = 100 };
                ContextMenu? menu = null; Func<bool>? menuCancelled = null; Task<ActionFlowResult>? selection = null; Exception? failure = null; int edits = 0;
                ActionFlowHost ClickHost(bool debug) => new() { OpenUrl = _ => Assert.Fail("native URL delivery"), Invocation = new(ActionEntrySource.ContextMenu) { RecordParameters = debug },
                    ReadScriptParameters = (_, _) => throw new InvalidOperationException("unexpected form") };
                window.Dispatcher.BeginInvoke(async () =>
                {
                    try
                    {
                        var result = await runner.RunLibraryAsync(controller, new() { OpenUrl = _ => Assert.Fail("unexpected URL"), ShowActionMenu = (request, cancel) => window.Dispatcher.Invoke(() => {
                            menuCancelled = cancel;
                            menu = ActionMenuView.Create(request, (parameter, debug) => {
                                if (cancel()) return;
                                var current = library.Document; selection = runner.RunLibraryAsync(current.Resolve(target.Id), ClickHost(debug), document: current, inputParameter: parameter);
                            }, () => edits++);
                            return true;
                        }) }, document: library.Document, inputParameter: "caller raw").WaitAsync(TimeSpan.FromSeconds(15));
                        Assert.True(result.Completed, result.Failure?.Error); Assert.Equal("returned", result.ReturnValue); Assert.Null(selection); Assert.False(menuCancelled!()); Assert.False(runner.IsRunning);
                        Assert.NotNull(menu); Assert.False(menu.IsOpen); Assert.Equal(PlacementMode.MousePoint, menu.Placement);
                        Assert.Equal(customOnly ? 3 : 7, menu.Items.Count);
                        var declared = menu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetName(item) == "Declared"); Assert.NotNull(declared.Icon);
                        declared.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                        var chosen = await selection!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.True(chosen.Completed, chosen.Failure?.Error); Assert.Equal("declared", Assert.Single(chosen.ScriptLogs).Message); Assert.Null(chosen.ReturnValue);
                        var staticItem = menu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetName(item) == "Static");
                        staticItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); chosen = await selection!.WaitAsync(TimeSpan.FromSeconds(15));
                        Assert.True(chosen.Completed, chosen.Failure?.Error); Assert.Equal("contextMenu|  $= {raw}|tail  |  $= {raw}|tail  ", chosen.ReturnValue);
                        var dynamicItem = menu.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetName(item) == "Dynamic");
                        dynamicItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); chosen = await selection!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal("contextMenu|dynamic|dynamic", chosen.ReturnValue);
                        if (!customOnly)
                        {
                            var commands = menu.Items.OfType<MenuItem>().Take(3).ToArray();
                            Assert.Equal(new[] { Strings.Get("Btn_Run"), Strings.Get("Trace_Run"), Strings.Get("Btn_Edit") }, commands.Select(item => item.Header));
                            commands[0].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); chosen = await selection!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal("contextMenu||", chosen.ReturnValue); Assert.False(chosen.Invocation!.RecordParameters);
                            commands[1].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); chosen = await selection!.WaitAsync(TimeSpan.FromSeconds(15)); Assert.Equal("contextMenu||", chosen.ReturnValue); Assert.True(chosen.Invocation!.RecordParameters);
                            commands[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Assert.Equal(1, edits);
                        }
                    }
                    catch (Exception error) { failure = error; }
                    finally { menu?.Items.Clear(); window.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                window.ShowDialog(); Assert.Null(failure);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
