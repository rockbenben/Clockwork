using System.Windows;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using CheckBox = System.Windows.Controls.CheckBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionPanelSettingsTests(WpfHost host)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Copy_tile_preserves_configuration_and_gives_private_actions_distinct_identities(bool builtin) => host.Invoke(() =>
    {
        var tile = new ActionPanelLocation { Label = "Morning", InputParameter = "sample" };
        if (builtin)
        {
            tile.Template = new BuiltinActionCall { Key = "keys", Parameters = new() { ["chord"] = "Alt+F8" } };
            tile.TemplateActionId = "previous-private-id";
        }
        else tile.DirectLaunch = new() { Name = "Notepad", Operation = new() { Target = "notepad.exe" }, AfterDelayMs = 50 };
        var document = new ActionLibraryDocument { PanelLocations = [tile] };
        var editor = new ActionPanelWindow(document, locationId: tile.Id);
        try
        {
            editor.TileMenuDuplicate.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
            editor.Document.Validate();
            Assert.Equal(2, editor.Document.PanelLocations.Count);
            var copy = editor.Document.PanelLocations[1];
            Assert.NotEqual(tile.Resolve(document).Id, copy.Resolve(editor.Document).Id);
            Assert.Equal(tile.Label, copy.Label);
            Assert.Equal(tile.InputParameter, copy.InputParameter);
            if (builtin) Assert.Equal("Alt+F8", Assert.IsType<BuiltinActionCall>(copy.Template).Parameters["chord"]);
            else Assert.Equal(50, copy.DirectLaunch!.AfterDelayMs);
        }
        finally { editor.Close(); }
    });

    [Fact]
    public void Appearance_edits_save_and_reload_and_screen_rows_limit_the_upper_band() => host.Invoke(() =>
    {
        var persisted = PanelLook.FromSettings(RootConfig.Default().Settings);
        int saves = 0;
        var window = new ActionPanelWindow(new(), look: persisted, onLookChanged: look =>
        {
            persisted = look;
            saves++;
        });
        try
        {
            ComboBox Box(string name) => (ComboBox)window.FindName(name);
            Box("LookColumnsCombo").SelectedValue = 6;
            Box("LookRowsCombo").SelectedValue = 6;
            Box("LookTopRowsCombo").SelectedValue = 5;
            Box("LookRowsCombo").SelectedValue = 2;
            Assert.Equal(2, Box("LookTopRowsCombo").SelectedValue);
            Assert.Equal(2, persisted.TopRows); Assert.Equal(0, persisted.BottomRows);
            Assert.Equal(2, Box("LookTopRowsCombo").Items.Count);
            Box("LookTileSizeCombo").SelectedValue = "compact";
            var icons = (CheckBox)window.FindName("LookIconOnlyChk"); icons.IsChecked = true;
            icons.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(persisted.IconOnly); Assert.Equal(6, persisted.Columns); Assert.True(saves > 0);
        }
        finally { window.Close(); }
        var reopened = new ActionPanelWindow(new(), look: persisted,
            onLookChanged: _ => Assert.Fail("initialization must not save"));
        try
        {
            Assert.Equal("compact", ((ComboBox)reopened.FindName("LookTileSizeCombo")).SelectedValue);
            Assert.True(((CheckBox)reopened.FindName("LookIconOnlyChk")).IsChecked);
            Assert.Equal(6, ((ComboBox)reopened.FindName("LookColumnsCombo")).SelectedValue);
        }
        finally { reopened.Close(); }
    });
}
