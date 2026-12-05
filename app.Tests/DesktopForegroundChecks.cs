using Clockwork.Native;

namespace Clockwork.Tests;

internal static class DesktopForegroundChecks
{
    internal static bool Enabled => Environment.GetEnvironmentVariable("CW_SELFTEST_NATIVE") == "1";

    internal static void RequireIsolated()
    {
        if (!Enabled) Assert.Skip("Requires an isolated desktop and CW_SELFTEST_NATIVE=1; global foreground behavior is unverified.");
        if (Win32.GetForegroundWindow() == 0) Assert.Skip("No foreground window is available; global foreground behavior is unverified.");
    }

    internal static void AssertUnchanged(nint expected, nint actual)
    {
        // Dedicated opt-in rows retain this desktop-wide assertion while ordinary rows still exercise their behavior.
        if (Enabled) Assert.Equal(expected, actual);
    }
}
