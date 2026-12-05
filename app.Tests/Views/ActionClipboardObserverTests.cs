using System.Windows;
using System.Windows.Interop;
using Clockwork.Engine;
using Clockwork.Native;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionClipboardObserverTests(WpfHost host)
{
    [Fact]
    public void Closing_the_observed_window_allows_repeated_cleanup_without_touching_clipboard_data()
    {
        host.Invoke(() =>
        {
            var window = new Window { Width = 100, Height = 100, Left = -10000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
            using var reader = new ActionClipboardReader(); reader.Observe(window);
            try { window.Show(); window.Close(); reader.Dispose(); }
            finally { reader.Dispose(); window.Close(); }
        });
    }

    [Fact]
    public void Listener_attaches_to_its_owned_window_and_disposal_removes_the_registration()
    {
        host.Invoke(() =>
        {
            var window = new Window { Width = 100, Height = 100, Left = -10000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
            using var reader = new ActionClipboardReader();
            try
            {
                reader.Observe(window); window.Show();
                var handle = new WindowInteropHelper(window).Handle; Assert.NotEqual(0, handle);
                // Register/remove only a notification listener; no clipboard payload is read or written.
                Assert.True(Win32.RemoveClipboardFormatListener(handle)); Assert.True(Win32.AddClipboardFormatListener(handle));
                reader.Dispose(); Assert.False(Win32.RemoveClipboardFormatListener(handle)); reader.Dispose();
            }
            finally { window.Close(); }
        });
    }
}
