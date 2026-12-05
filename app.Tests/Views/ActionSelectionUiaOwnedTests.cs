using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using Clockwork.Native;
using Clockwork.Views;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSelectionUiaOwnedTests(WpfHost host)
{
    [Theory] [InlineData(true)] [InlineData(false)]
    public async Task Real_owned_text_pattern_returns_only_the_selection_without_changing_focus_or_clipboard(bool selected)
    {
        Window? window = null; nint handle = 0;
        host.Invoke(() => {
            var text = new TextBox { Text = "first 选中 last", Width = 220, Height = 60 };
            AutomationProperties.SetAutomationId(text, "Clockwork.Selection.Owned");
            window = new Window { Content = text, Width = 260, Height = 120, Left = -10000, Top = -10000, ShowActivated = false,
                ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
            window.Show(); window.UpdateLayout(); text.Select(6, selected ? 2 : 0); handle = new WindowInteropHelper(window).Handle;
        });
        try
        {
            var result = await Task.Run(() => ActionSelectionUia.ReadElement(() => AutomationElement.FromHandle(handle).FindFirst(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "Clockwork.Selection.Owned")), () => true, () => false));
            Assert.Equal(selected, result.Success);
            Assert.Equal(selected ? "选中" : "", result.Text); Assert.Equal("", result.CleanHtml); Assert.Equal("", result.SourceUrl);
            if (selected) Assert.Null(result.Error);
        }
        finally { host.Invoke(() => window?.Close()); }
    }
}
