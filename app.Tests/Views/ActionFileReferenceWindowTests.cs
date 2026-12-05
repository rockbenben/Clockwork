using System.Globalization;
using System.Reflection;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionFileReferenceWindowTests(WpfHost host)
{
    [Fact]
    public void Main_file_protection_reads_the_current_catalog_and_private_reminders_without_saving() => host.Invoke(() => {
        const string path = @"C:\Clockwork-Test\Startup.lnk";
        var config = new RootConfig(); config.Settings.Language = Languages.Normalize(CultureInfo.CurrentUICulture.Name);
        config.Reminders.Add(new() { Enabled = false, LibraryAction = new() { Snapshot = new() { Name = "private", Content = new OpenFileOperation { Target = path } } } });
        var catalog = new ActionLibraryDocument(); int saves = 0;
        var window = new MainWindow(config, () => saves++, startupCatalog: () => catalog) { AllowClose = true };
        try
        {
            int initialSaves = saves;
            bool Refers() => (bool)typeof(MainWindow).GetMethod("ActionRefersToFile", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [path])!;
            Assert.True(Refers()); config.Reminders.Clear(); Assert.False(Refers());
            catalog = new() { Actions = [new() { Name = "shared", Content = new StartProgramOperation { Target = path } }] };
            Assert.True(Refers()); catalog.Actions.Clear(); Assert.False(Refers());
            Assert.Equal(initialSaves, saves);
        }
        finally { window.Close(); }
    });
}
