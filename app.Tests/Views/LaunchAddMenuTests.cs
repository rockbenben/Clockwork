using System;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Views;
using Xunit;
using MenuItem = System.Windows.Controls.MenuItem;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class LaunchAddMenuTests
{
    private readonly WpfHost _host;

    public LaunchAddMenuTests(WpfHost host) => _host = host;

    private static string AppSource(string rel)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "app", "Resources"))) d = d.Parent;
        Assert.NotNull(d);
        return File.ReadAllText(Path.Combine(d!.FullName, "app", rel));
    }

    [Fact]
    public void Launch_add_menu_wires_all_action_and_wizard_paths()
    {
        var src = AppSource("MainWindow.xaml.cs");
        Assert.Contains("BuildLaunchAddMenu()", src);
        Assert.Contains("OpenStartupActions", src);
        Assert.Contains("directAction: action", src);
        Assert.DoesNotContain("OpenTemplateForLaunch", src);
    }

    [Fact]
    public void Startup_add_menu_only_offers_existing_actions_when_the_catalog_has_actions()
    {
        _host.Invoke(() => {
            var document = new ActionLibraryDocument();
            var window = new MainWindow(new(), () => { }, startupCatalog: () => document) { AllowClose = true };
            try {
                object[] Labels() => window.BuildLaunchAddMenu().Items.OfType<MenuItem>().Select(item => item.Header).ToArray();
                Assert.Equal(new[] { Strings.Get("Builtin_Invoke"), Strings.Get("Tpl_Use"), Strings.Get("Startup_Direct"), Strings.Get("Menu_FromStartMenu") }, Labels());
                document.Actions.Add(new() { Name = "Website", Content = new UrlOperation { Url = "https://example.com" } });
                window.RefreshStartupActions();
                Assert.Equal(new[] { Strings.Get("Builtin_Invoke"), Strings.Get("Tpl_Use"), Strings.Get("Startup_Direct"), Strings.Get("Startup_Add"), Strings.Get("Menu_FromStartMenu") }, Labels());
                Assert.Equal(System.Windows.Visibility.Visible, ((System.Windows.FrameworkElement)window.FindName("StartupEmptyAdd")).Visibility);
            } finally { window.Close(); }
        });
    }
}
