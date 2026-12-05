using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Media;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using Button = System.Windows.Controls.Button;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionLaunchEditorTests(WpfHost host)
{
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static void Drive(Window window, Action edit)
    {
        Exception? error = null; window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
        window.MaxHeight = 392; window.Height = 392;
        window.Dispatcher.BeginInvoke(() => { try {
            window.UpdateLayout();
            var save = window.FindName("SaveLibraryButton") as Button ?? window.FindName("SaveButton") as Button
                ?? Descendants(window).OfType<Button>().Single(b => Equals(b.Content, Strings.Get("Ed_Ok")));
            var position = save.TranslatePoint(new(), window); Assert.True(position.Y >= 0 && position.Y + save.ActualHeight <= window.ActualHeight);
            edit();
        } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        Assert.True(window.ShowDialog()); Assert.Null(error);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }
    [Theory]
    [InlineData("startProgram")] [InlineData("openFile")] [InlineData("openFolder")]
    public void Switching_a_shared_definition_trials_the_draft_and_saves_both_entries(string kind)
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-launch-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            var action = new ActionDefinition { Name = "shared", Content = new UrlOperation { Url = "https://example.com" } };
            var library = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)); library.Save(new() { Actions = [action], PanelLocations = [new() { ActionId = action.Id }, new() { ActionId = action.Id }], HotkeyTriggers = [new() { ActionId = action.Id, Hotkey = "Ctrl+Alt+F9" }] });
            ActionLaunchRequest? trial = null;
            var window = new ActionLibraryWindow(library, _ => Assert.Fail("wrong backend"), _ => null, runDefinition: (draft, document) => Task.FromResult(new ActionRuntime().Run(draft,
                new() { OpenUrl = _ => Assert.Fail("wrong backend"), Launch = (r, _) => trial = r }, document)));
            Drive(window, () => {
                var type = (ComboBox)window.FindName("OperationType"); type.SelectedValue = kind; window.UpdateLayout();
                string label = Strings.Get(kind == "startProgram" ? "Kind_app" : kind == "openFile" ? "Action_OpenFile" : "Action_OpenFolder");
                Assert.Contains(Descendants(type).OfType<System.Windows.Controls.TextBlock>(), text => text.IsVisible && text.Text == label);
                var fields = (ActionLaunchEditor)window.FindName("LaunchEditor"); Assert.Equal(Visibility.Visible, fields.Visibility);
                fields.TargetBox.Text = "edited target"; fields.ArgumentsBox.Text = "\"a b\""; fields.DirectoryBox.Text = "work";
                fields.RunAsBox.IsChecked = true; fields.ActivateBox.IsChecked = true; fields.WindowStyleBox.SelectedValue = "2";
                fields.AlternativesBox.Text = @"D:\Tools\fallback.exe";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, fields.TargetBox.FlowDirection);
                Invoke(window, "TryAction"); Assert.NotNull(trial); Assert.Equal("edited target", trial.Target); Assert.IsType<UrlOperation>(library.Document.Actions.Single().Content);
                if (kind == "startProgram") { Assert.True(trial.RunAs); Assert.True(trial.ActivateIfRunning); Assert.Equal("2", trial.WindowStyle); Assert.Equal(@"D:\Tools\fallback.exe", trial.AlternativePath); }
                Invoke(window, "SaveAction");
            });
            var saved = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)).Document; Assert.Equal(kind, ActionLaunch.Kind(saved.Resolve(action.Id).Content));
            Assert.Equal("edited target", ((LaunchOperation)saved.Resolve(action.Id).Content).Target); Assert.Equal(2, saved.PanelLocations.Count); Assert.All(saved.PanelLocations, p => Assert.Equal(action.Id, p.ActionId)); Assert.Equal(action.Id, saved.HotkeyTriggers.Single().ActionId);
        }); } finally { Directory.Delete(folder, true); }
    }
    [Theory]
    [InlineData("startProgram")] [InlineData("openFile")] [InlineData("openFolder")]
    public void Frozen_launch_fields_edit_independently_and_save_through_the_reminder_validator(string kind)
    {
        host.Invoke(() => {
            LaunchOperation body = kind switch { "startProgram" => new StartProgramOperation(), "openFile" => new OpenFileOperation(), _ => new OpenFolderOperation() }; body.Target = "source";
            var source = new ActionDefinition { Name = "source", Content = body }; var document = new ActionLibraryDocument { Actions = [source] };
            var reminder = ActionAppointment.Prepare(new(source, "", DateTime.Now.AddHours(1), true), document, DateTime.Now); var window = new ReminderEditorWindow(reminder, actions: document);
            Drive(window, () => { var fields = (ActionLaunchEditor)window.FindName("SnapshotLaunchEditor"); fields.TargetBox.Text = "private edit"; fields.ArgumentsBox.Text = "args"; Invoke(window, "Ok_Click"); });
            var snapshot = Assert.IsAssignableFrom<LaunchOperation>(window.Result!.LibraryAction!.Snapshot!.Content); Assert.Equal("private edit", snapshot.Target); Assert.Equal("source", body.Target); Assert.Equal("source", ((LaunchOperation)reminder.LibraryAction!.Snapshot!.Content).Target);
            if (snapshot is StartProgramOperation program) Assert.Equal("args", program.Arguments);
        });
    }
}
