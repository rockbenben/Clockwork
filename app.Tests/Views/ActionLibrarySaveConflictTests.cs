using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionLibrarySaveConflictTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!
        .Invoke(window, [window, new RoutedEventArgs()]);
    private void DismissWarning(Window owner, Action inspect)
    {
        Exception? failure = null;
        host.Dispatcher.BeginInvoke(() => {
            var warning = System.Windows.Application.Current.Windows.OfType<BrandDialog>().Single(w => w.Owner == owner);
            try { inspect(); }
            catch (Exception error) { failure = error; }
            finally { warning.Close(); }
        }, DispatcherPriority.ApplicationIdle);
        // The caller enters the warning's modal loop immediately after scheduling this callback.
        _warningFailure = () => { if (failure != null) throw failure; };
    }
    private Action _warningFailure = () => { };

    [Theory] [InlineData("library")] [InlineData("panel")] [InlineData("startup")] [InlineData("public")]
    public void Newer_saved_changes_are_not_overwritten_and_the_open_editor_keeps_its_input(string kind)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-editor-conflict-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            string path = Path.Combine(folder, ActionLibrary.FileName); var library = new ActionLibrary(path); library.Save(ActionLibraryConflictTests.Seed());
            var expected = library.ObserverSnapshot;
            Window window = kind switch {
                "library" => new ActionLibraryWindow(library, _ => { }, _ => null),
                "panel" => new ActionPanelWindow(expected, save: d => library.Save(d, expected)),
                "public" => new PublicSubprogramsWindow(expected, save: d => library.Save(d, expected)),
                _ => new ActionStartupWindow(expected, save: d => library.Save(d, expected))
            };
            window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
            string field = kind is "library" or "public" ? "NameBox" : "ParameterBox";
            string save = kind switch { "library" => "SaveAction", "panel" => "SavePanel", "public" => "SavePublic", _ => "SaveStartup" };
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => {
                try
                {
                    if (kind == "public") Invoke(window, "AddPublic");
                    ((TextBox)window.FindName(field)).Text = "keep my draft";
                    var update = library.Document; update.Actions[0].Name = "new saved name"; library.Save(update);
                    byte[] bytes = File.ReadAllBytes(path);
                    DismissWarning(window, () => {
                        Assert.True(window.IsVisible); Assert.Equal("keep my draft", ((TextBox)window.FindName(field)).Text);
                        Assert.Equal(bytes, File.ReadAllBytes(path)); Assert.Equal("new saved name", library.Document.Actions[0].Name);
                    });
                    Invoke(window, save); _warningFailure();
                    Assert.True(window.IsVisible); Assert.NotEqual(true, window.DialogResult); Assert.Equal(bytes, File.ReadAllBytes(path));
                }
                catch (Exception error) { failure = error; }
                finally { window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            window.ShowDialog(); Assert.Null(failure);
        }); } finally { Directory.Delete(folder, true); }
    }
    [Theory] [InlineData("panel")] [InlineData("startup")]
    public void A_failed_persistence_callback_preserves_the_form_and_a_retry_saves_the_same_draft(string kind)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-editor-retry-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            string path = Path.Combine(folder, ActionLibrary.FileName); var library = new ActionLibrary(path); library.Save(ActionLibraryConflictTests.Seed());
            var expected = library.ObserverSnapshot; byte[] before = File.ReadAllBytes(path); int attempts = 0;
            void Save(ActionLibraryDocument draft) { if (++attempts == 1) throw new IOException("save denied"); library.Save(draft, expected); }
            Window window = kind == "panel" ? new ActionPanelWindow(expected, save: Save) : new ActionStartupWindow(expected, save: Save);
            window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => {
                try
                {
                    var input = (TextBox)window.FindName("ParameterBox"); input.Text = "retained input";
                    DismissWarning(window, () => { Assert.True(window.IsVisible); Assert.Equal("retained input", input.Text); Assert.Equal(before, File.ReadAllBytes(path)); });
                    Invoke(window, kind == "panel" ? "SavePanel" : "SaveStartup"); _warningFailure();
                    Assert.True(window.IsVisible); Assert.Equal("retained input", input.Text);
                    Invoke(window, kind == "panel" ? "SavePanel" : "SaveStartup");
                }
                catch (Exception error) { failure = error; window.Close(); }
            }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure); Assert.Equal(2, attempts);
            var saved = new ActionLibrary(path).Document;
            Assert.Equal("retained input", kind == "panel" ? saved.PanelLocations[0].InputParameter : saved.StartupTriggers[0].InputParameter);
        }); } finally { Directory.Delete(folder, true); }
    }
}
