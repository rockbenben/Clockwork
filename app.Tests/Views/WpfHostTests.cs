using System.Windows;
using System.Windows.Threading;
using Clockwork.Views;
using Application = System.Windows.Application;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public sealed class WpfHostTests(WpfHost host)
{
    [Fact]
    public void Failed_modal_script_closes_its_unowned_dialog_and_cancels_queued_work() => host.Invoke(() =>
    {
        var existing = new Window();
        var before = Application.Current.Windows.Cast<Window>().ToArray();
        var root = new Window();
        bool staleWorkRan = false;
        try
        {
            var failure = Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => WpfHost.DriveModal(root, queue =>
            {
                var dialog = new Window
                {
                    ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -10000, Top = -10000, Width = 100, Height = 100,
                };
                queue(() => throw new InvalidOperationException("Modal script failed"));
                queue(() => staleWorkRan = true);
                dialog.ShowDialog();
            }, TimeSpan.FromSeconds(5)));

            Assert.Contains("Modal script failed", failure.Message);
            Assert.Equal(before, Application.Current.Windows.Cast<Window>());
            host.Dispatcher.Invoke(() => { }, DispatcherPriority.ContextIdle);
            Assert.False(staleWorkRan);
        }
        finally { existing.Close(); }
    });
}
