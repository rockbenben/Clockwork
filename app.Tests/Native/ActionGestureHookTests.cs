using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;
using Clockwork.Services;
using Clockwork.Tests.Core;

namespace Clockwork.Tests.Native;

public class ActionGestureHookTests
{
    private const int Down = 0x0204, Up = 0x0205, Move = 0x0200;
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData { public int X, Y; public uint Data, Flags, Time; public nint Extra; }
    private static void Send(MouseHook hook, int message, int x, int y)
    {
        var pointer = Marshal.AllocHGlobal(Marshal.SizeOf<MouseData>());
        try
        {
            Marshal.StructureToPtr(new MouseData { X = x, Y = y }, pointer, false);
            typeof(MouseHook).GetMethod("Callback", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(hook, [0, new nint(message), pointer]);
        }
        finally { Marshal.FreeHGlobal(pointer); }
    }
    private static void Stroke(MouseHook hook, int x = 100, int y = 100) { for (int i = 1; i <= 12; i++) Send(hook, Move, x + i * 10, y); Send(hook, Up, x + 120, y); }

    [Fact]
    public void Origin_process_body_parameter_and_queued_match_are_captured_without_running_inside_the_hook()
    {
        var document = ActionGestureTests.Sample();
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {quicker_in_param}";
        document.Actions[1].Content = new ActionProgram { Steps = [stop] };
        var coordinator = new GestureCoordinator(() => new(), () => { }, new AppDiagnostics(() => Path.GetTempPath())) { ActionCatalog = () => document };
        var outcomes = new List<(nint Origin, ActionMousePoint Point, object? Value)>();
        coordinator.RunLibraryGesture = (selection, origin) =>
        {
            var result = new ActionRuntime().Run(selection.Action!, new() { OpenUrl = _ => Assert.Fail("wrong scene") }, selection.Document, selection.Rule.InputParameter);
            Assert.True(result.Completed); outcomes.Add((origin.Window, origin.Position, result.ReturnValue));
        };
        coordinator.RefreshRoutes();
        var gate = new GestureGate(coordinator.CaptureRoutes, 40); var posted = new List<Action>();
        nint window = 1001; int originReads = 0; var pids = new List<uint>();
        using var hook = new MouseHook(0, () => { }, posted.Add, gate, modifierHeld: () => false, canInject: () => false, mayEngage: _ => true,
            windowAtPoint: (_, _) => { originReads++; return window; }, windowPid: w => w == 1001 ? 101u : 202u,
            procNameForPid: pid => { pids.Add(pid); return pid == 101 ? "notepad" : "chrome"; });
        Send(hook, Down, 100, 100);
        Assert.Equal("notepad", gate.ContextProcess);
        window = 2002; document.Scenes[0].Process = "chrome"; document.GestureRules[1].InputParameter = "next"; coordinator.RefreshRoutes();
        Stroke(hook);
        Assert.Empty(outcomes); Assert.Equal(1, originReads); Assert.Contains(101u, pids);
        Send(hook, Down, 400, 300); Stroke(hook, 400, 300); Assert.Empty(outcomes);
        foreach (var action in posted) action();
        Assert.Equal(new[] { (new nint(1001), new ActionMousePoint(100, 100), (object?)"  $= {raw}  "), (new nint(2002), new ActionMousePoint(400, 300), (object?)"next") }, outcomes);
        Assert.Equal(2, originReads); Assert.Contains(202u, pids); Assert.False(gate.Pending);
    }

    [Fact]
    public void Hook_uses_the_release_point_even_inside_the_sampling_interval()
    {
        var gate = new GestureGate(path => path == "RD", 40);
        using var hook = new MouseHook(0, () => { }, _ => { }, gate, modifierHeld: () => false, canInject: () => false,
            mayEngage: _ => true, windowAtPoint: (_, _) => 42, windowPid: _ => 101, procNameForPid: _ => "notepad");
        Send(hook, Down, 100, 100);
        Send(hook, Move, 220, 100);
        Send(hook, Move, 220, 138);
        Send(hook, Up, 220, 142);
        Assert.Equal("RD", gate.Path);
    }

    [Fact]
    public void The_starting_program_blacklist_still_prevents_capture_and_dispatch()
    {
        var gate = new GestureGate((_, _) => new GestureMatch("must not fire", _ => Assert.Fail("blacklisted program")), 40);
        var posted = new List<Action>();
        using var hook = new MouseHook(0, () => { }, posted.Add, gate, modifierHeld: () => false, canInject: () => false,
            mayEngage: _ => true, windowAtPoint: (_, _) => 42, windowPid: _ => 101,
            procNameForPid: _ => "notepad", ignoredApp: process => process == "notepad");
        Send(hook, Down, 100, 100); Assert.False(gate.Pending);
        Stroke(hook); foreach (var action in posted) action(); Assert.False(gate.Pending);
    }
}
