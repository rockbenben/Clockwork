using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionLibraryEditorTests(WpfHost host)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_late_background_result_only_updates_its_own_trial(bool runAgain) => host.Invoke(() =>
    {
        var completed = new ActionFlowResult(true, false, new Dictionary<string, object>(), []);
        var finish = new TaskCompletionSource<ActionFlowResult>();
        var original = new ActionDefinition { Name = "Preview", Content = new UrlOperation { Url = "https://example.test/first" } };
        ActionDefinition? first = null;
        var window = new ActionLibraryWindow(new ActionLibraryDocument { Actions = [original] }, (_, _) => { }, _ => { }, _ => null,
            runDefinition: (action, _) =>
            {
                if (first != null) return Task.FromResult(completed);
                first = action;
                return Task.FromResult(completed with { BackgroundCompletion = finish.Task });
            }) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        try
        {
            window.Show();
            window.RunButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            Assert.True(window.IsEnabled);
            Assert.Equal(Clockwork.I18n.Strings.Get("Trace_Running"), window.TrialStatus.Text);
            window.UrlBox.Text = "https://example.test/second";
            if (runAgain) window.RunButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            finish.SetResult(completed with { Completed = false, Cancelled = true });
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            Assert.Equal("https://example.test/first", Assert.IsType<UrlOperation>(first!.Content).Url);
            Assert.Equal(Clockwork.I18n.Strings.Lf("Builder_LastTrial", Clockwork.I18n.Strings.Get(runAgain ? "Trace_Completed" : "Trace_Cancelled")), window.TrialStatus.Text);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Url_trials_use_the_supplied_runtime_and_current_library_draft()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-library-trial-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                int dispatched = 0;
                var window = new ActionLibraryWindow(library, _ => Assert.Fail("trial bypassed the runtime"), _ => null,
                    seed: new() { Name = "Website", Content = new UrlOperation() },
                    runDefinition: (action, draft) =>
                    {
                        dispatched++;
                        Assert.Equal(action.Id, Assert.Single(draft.Actions).Id);
                        Assert.Equal("https://example.com/draft", ((UrlOperation)action.Content).Url);
                        return Task.FromResult(new ActionFlowResult(true, false, new Dictionary<string, object>(), []));
                    });
                try
                {
                    void Invoke(string name) => typeof(ActionLibraryWindow).GetMethod(name,
                        BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
                    ((TextBox)window.FindName("UrlBox")).Text = "https://example.com/draft";
                    Invoke("TryAction");
                    Assert.Equal(1, dispatched); Assert.Empty(library.Document.Actions);
                }
                finally { window.Close(); }
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Editor_tests_the_draft_and_saves_the_definition_and_independent_references()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-action-editor-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                var opened = new List<string>();
                var window = new ActionLibraryWindow(library, opened.Add, _ => null,
                    seed: new() { Name = "Website", Content = new UrlOperation() });
                void Invoke(string method) => typeof(ActionLibraryWindow).GetMethod(method,
                    BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
                Exception? error = null;
                window.ShowActivated = false;
                window.Left = -10000;
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Dispatcher.BeginInvoke(() =>
                {
                    try
                    {
                        ((TextBox)window.FindName("NameBox")).Text = "Shared";
                        ((TextBox)window.FindName("IconBox")).Text = " E8A9 ";
                        ((TextBox)window.FindName("MenuDefinitionBox")).Text = "Search|raw-menu-parameter";
                        ((TextBox)window.FindName("UrlBox")).Text = "https://example.com/draft";
                        window.Dispatcher.BeginInvoke(() =>
                        {
                            var panel = System.Windows.Application.Current.Windows.OfType<ActionPanelWindow>().Single();
                            foreach (var method in new[] { "AddLocation", "SavePanel" })
                                typeof(ActionPanelWindow).GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(panel, [panel, new RoutedEventArgs()]);
                        }, DispatcherPriority.ApplicationIdle);
                        Invoke("ManagePanel");
                        window.Dispatcher.BeginInvoke(() => {
                            var hotkeys = System.Windows.Application.Current.Windows.OfType<ActionHotkeysWindow>().Single();
                            typeof(ActionHotkeysWindow).GetMethod("AddRule", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(hotkeys, [hotkeys, new RoutedEventArgs()]);
                            WpfHost.TypeKeyCombo((TextBox)hotkeys.FindName("HotkeyBox"), "Ctrl+Alt+F9");
                            typeof(ActionHotkeysWindow).GetMethod("SaveRules", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(hotkeys, [hotkeys, new RoutedEventArgs()]);
                        }, DispatcherPriority.ApplicationIdle);
                        Invoke("ManageHotkeys");
                        Invoke("TryAction");
                        Assert.Empty(library.Document.Actions);
                        Assert.Equal("https://example.com/draft", opened.Single());
                        Invoke("SaveAction");
                    }
                    catch (Exception ex) { error = ex; window.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                Assert.True(window.ShowDialog());
                Assert.Null(error);
                Assert.Equal("Shared", library.Document.Actions.Single().Name);
                Assert.Equal("E8A9", new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document.Actions.Single().Icon);
                Assert.Equal("Search|raw-menu-parameter", new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document.Actions.Single().MenuDefinition);
                Assert.Equal(library.Document.Actions.Single().Id, library.Document.PanelLocations.Single().ActionId);
                Assert.Equal(library.Document.Actions.Single().Id, library.Document.HotkeyTriggers.Single().ActionId);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
}
