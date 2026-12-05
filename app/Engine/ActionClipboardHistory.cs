using System.Runtime.InteropServices;
using System.Runtime.ExceptionServices;

namespace Clockwork.Engine;

internal static class ActionClipboardHistory
{
    [DllImport("combase.dll")] private static extern int RoInitialize(uint apartment);
    [DllImport("combase.dll")] private static extern void RoUninitialize();
    [DllImport("combase.dll", CharSet = CharSet.Unicode)] private static extern int WindowsCreateString(string value, int length, out nint result);
    [DllImport("combase.dll")] private static extern int WindowsDeleteString(nint value);
    [DllImport("combase.dll")] private static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
    internal static readonly Guid InterfaceId = new("D2AC1B6A-D29F-554B-B303-F0452345FE02");

    internal static unsafe bool Invoke(nint factory)
    {
        var table = *(nint**)factory; byte result = 0;
        int hr = ((delegate* unmanaged[Stdcall]<nint, byte*, int>)table[7])(factory, &result);
        Marshal.ThrowExceptionForHR(hr); return result != 0;
    }
    public static bool Clear(Func<bool> cancelled)
    {
        if (Native.Win32.InTestHost) throw new InvalidOperationException("native history clearing requires an explicit test replacement");
        if (cancelled()) throw new OperationCanceledException();
        return WithFactory(factory => { if (cancelled()) throw new OperationCanceledException(); return Invoke(factory); });
    }
    internal static unsafe bool WithFactory(Func<nint, bool> operation)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA)
        {
            bool result = false; Exception? error = null;
            var worker = new Thread(() => { try { result = WithFactory(operation); } catch (Exception ex) { error = ex; } }) { IsBackground = true };
            worker.SetApartmentState(ApartmentState.STA); worker.Start();
            // History clearing is a write: never abandon a worker that could commit after cancellation was reported.
            worker.Join();
            if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
            return result;
        }
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)) throw new PlatformNotSupportedException("Clipboard.ClearHistory requires Windows 10 1809");
        Marshal.ThrowExceptionForHR(RoInitialize(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA ? 0u : 1u));
        nint name = 0, factory = 0;
        try
        {
            const string runtimeClass = "Windows.ApplicationModel.DataTransfer.Clipboard";
            Marshal.ThrowExceptionForHR(WindowsCreateString(runtimeClass, runtimeClass.Length, out name));
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, InterfaceId, out factory));
            return operation(factory);
        }
        finally
        {
            if (factory != 0) { var table = *(nint**)factory; ((delegate* unmanaged[Stdcall]<nint, uint>)table[2])(factory); }
            if (name != 0) WindowsDeleteString(name);
            RoUninitialize();
        }
    }
}
