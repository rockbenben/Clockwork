using System.IO;
using Clockwork.Engine;

namespace Clockwork;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // The helper must return before constructing WPF or taking the resident instance's mutex.
        if (ElevatedStartup.TryHandleHelper(args, ElevatedStartup.Options, LogStartupHelperError, out int code))
            return code;
        if (args is ["--prepare-uninstall"])
        {
            if (ElevatedStartup.Options.UseStartupShortcut) return 4;
            var result = ElevatedStartup.ChangeAsync(StartupOperation.UninstallInstalled, ElevatedStartup.Options)
                .GetAwaiter().GetResult();
            if (result.Outcome is StartupOutcome.Applied or StartupOutcome.Unchanged) return 0;
            if (result.Outcome != StartupOutcome.Cancelled)
                try { LogStartupHelperError(new IOException(result.Detail)); } catch { }
            return 4;
        }
        if (args.Contains("--register-autostart") || args.Contains("--unregister-autostart") ||
            args.Contains(ElevatedStartup.HelperSwitch))
            return 4;

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }

    internal static string StartupLogDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Clockwork", "Startup");

    internal static void LogStartupHelperError(Exception error)
    {
        if (!Path.IsPathFullyQualified(StartupLogDirectory)) return;
        Directory.CreateDirectory(StartupLogDirectory);
        // Create a new diagnostic file instead of opening an existing file from an elevated process.
        using var file = File.Open(Path.Combine(StartupLogDirectory, $"startup-{Guid.NewGuid():N}.log"),
            FileMode.CreateNew, FileAccess.Write);
        using var writer = new StreamWriter(file);
        writer.WriteLine(DateTimeOffset.Now.ToString("O"));
        writer.WriteLine(error);
    }
}
