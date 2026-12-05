using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Clockwork.Core;
using Clockwork.Native;
using DataFormats = System.Windows.Forms.DataFormats;

namespace Clockwork.Engine;

internal sealed class ClipboardChangeAge
{
    private readonly object _gate = new();
    private uint _sequence;
    private long _at;
    private bool _known;
    public void Begin(uint sequence) { lock (_gate) { _sequence = sequence; _known = false; } }
    public void Observe(uint sequence, long tick)
    {
        if (sequence == 0) return;
        lock (_gate)
        {
            if (_sequence == sequence) return;
            _sequence = sequence; _at = tick; _known = true;
        }
    }
    public long Elapsed(uint sequence, long tick)
    {
        lock (_gate) return _known && sequence != 0 && sequence == _sequence ? Math.Max(0, tick - _at) : -1;
    }
    public void Reset() { lock (_gate) { _sequence = 0; _known = false; } }
}

public sealed class ActionClipboardReader : IDisposable
{
    private readonly ClipboardChangeAge _age = new();
    private Window? _window;
    private HwndSource? _source;
    private nint _handle;

    public void Observe(Window window)
    {
        if (_window != null) throw new InvalidOperationException("clipboard observer already attached");
        _window = window; window.SourceInitialized += Attach; window.Closed += Closed;
        if (new WindowInteropHelper(window).Handle != 0) Attach(window, EventArgs.Empty);
    }
    private void Attach(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(_window!).Handle;
        if (_handle != 0 || handle == 0) return;
        _age.Begin(Win32.GetClipboardSequenceNumber());
        if (!Win32.AddClipboardFormatListener(handle)) return;
        _source = HwndSource.FromHwnd(handle);
        if (_source == null) { Win32.RemoveClipboardFormatListener(handle); return; }
        _handle = handle; _source.AddHook(Message);
    }
    private nint Message(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == 0x031D) _age.Observe(Win32.GetClipboardSequenceNumber(), Environment.TickCount64);
        return 0;
    }
    private void Closed(object? sender, EventArgs e) => Dispose();
    public void Dispose()
    {
        if (_window != null) { _window.SourceInitialized -= Attach; _window.Closed -= Closed; _window = null; }
        if (_handle != 0) Win32.RemoveClipboardFormatListener(_handle);
        _handle = 0;
        try { _source?.RemoveHook(Message); }
        catch (ObjectDisposedException) { }
        _source = null; _age.Reset();
    }

    public ActionClipboardSnapshot Snapshot()
    {
        uint sequence = Win32.GetClipboardSequenceNumber();
        return new(sequence, _age.Elapsed(sequence, Environment.TickCount64));
    }

    public ActionClipboardBuffer? Read(ActionClipboardRequest request, Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native clipboard reads require an explicit test replacement");
        ActionClipboardBuffer? result = null;
        SystemCommands.RunSta(() => result = ReadNative(request), cancelled);
        return result;
    }
    public ActionClipboardImageData? ReadImage(Func<bool> cancelled)
    {
        if (Win32.InTestHost) throw new InvalidOperationException("native clipboard image reads require an explicit test replacement");
        ActionClipboardImageData? result = null;
        SystemCommands.RunSta(() => result = ReadImageNative(cancelled), cancelled); return result;
    }
    private ActionClipboardImageData? ReadImageNative(Func<bool> cancelled)
    {
        if (cancelled()) throw new OperationCanceledException();
        if (!Win32.OpenClipboard(0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenClipboard");
        try
        {
            return CaptureImage((uint)DataFormats.GetFormat("PNG").Id, Win32.GetClipboardSequenceNumber,
                Win32.IsClipboardFormatAvailable, id => {
                    var memory = Win32.GetClipboardData(id);
                    return memory != 0 ? CopyMemory(memory) : throw new Win32Exception(Marshal.GetLastWin32Error(), "GetClipboardData");
                }, sequence => _age.Elapsed(sequence, Environment.TickCount64), cancelled);
        }
        finally { if (!Win32.CloseClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error(), "CloseClipboard"); }
    }
    internal static ActionClipboardImageData? CaptureImage(uint png, Func<uint> sequence, Func<uint, bool> available,
        Func<uint, byte[]> copy, Func<uint, long> age, Func<bool> cancelled)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (cancelled()) throw new OperationCanceledException();
            uint before = sequence(); if (before == 0) throw new Win32Exception("clipboard sequence is unavailable");
            ActionClipboardImageData? captured = null;
            foreach (var (format, name) in new[] { (png, "PNG"), (17u, "DIBV5"), (8u, "DIB") })
            {
                if (!available(format)) continue;
                captured = new(name, copy(format)); break;
            }
            if (cancelled()) throw new OperationCanceledException();
            // Delayed rendering can change the sequence while GetClipboardData is producing the first snapshot.
            if (sequence() != before) continue;
            return captured == null ? null : captured with { ElapsedMs = age(before) };
        }
        throw new InvalidOperationException("clipboard changed during image read");
    }

    private ActionClipboardBuffer? ReadNative(ActionClipboardRequest request)
    {
        if (!Win32.OpenClipboard(0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenClipboard");
        try
        {
            uint before = Win32.GetClipboardSequenceNumber();
            if (before == 0) throw new Win32Exception("clipboard sequence is unavailable");
            var format = request.Format switch { "UnicodeText" => DataFormats.UnicodeText, "Rtf" => DataFormats.Rtf,
                "Html" => DataFormats.Html, "CommaSeparatedValue" => DataFormats.CommaSeparatedValue, "Custom" => request.CustomFormat, "FileDrop" => DataFormats.FileDrop,
                _ => throw new InvalidOperationException(request.Format) };
            byte[]? Get(string name)
            {
                uint id = (uint)DataFormats.GetFormat(name).Id;
                if (!Win32.IsClipboardFormatAvailable(id)) return null;
                var memory = Win32.GetClipboardData(id);
                if (memory == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetClipboardData");
                return CopyMemory(memory, request.Format == "FileDrop" ? ActionClipboardFiles.ByteLimit : int.MaxValue);
            }
            var data = Get(format); if (data == null) return null;
            byte[]? html = request.Format == "Html" ? data : null;
            if (request.Format is not "Html" and not "FileDrop")
                try { html = Get(DataFormats.Html); }
                catch (Win32Exception) { }
            uint after = Win32.GetClipboardSequenceNumber();
            if (after != before) throw new InvalidOperationException("clipboard changed during read");
            return new(data, _age.Elapsed(after, Environment.TickCount64), (int)Win32.GetACP(), html);
        }
        finally { if (!Win32.CloseClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error(), "CloseClipboard"); }
    }

    internal static byte[] CopyMemory(nint memory, int maximumBytes = int.MaxValue)
    {
        Marshal.SetLastPInvokeError(0);
        int length = checked((int)Win32.GlobalSize(memory));
        if (length > maximumBytes) throw new System.IO.InvalidDataException("clipboard buffer size");
        if (length == 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != 0) throw new Win32Exception(error, "GlobalSize");
            return [];
        }
        nint pointer = Win32.GlobalLock(memory);
        if (pointer == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalLock");
        try { var data = new byte[length]; Marshal.Copy(pointer, data, 0, length); return data; }
        finally { Win32.GlobalUnlock(memory); }
    }
}
