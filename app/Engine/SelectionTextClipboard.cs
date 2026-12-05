using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.Native;
using DataFormats = System.Windows.Forms.DataFormats;

namespace Clockwork.Engine;

internal sealed class SelectionTextClipboard(bool includeHtml = false) : ISelectionTextClipboard
{
    internal const int SnapshotBytes = 16 * 1024 * 1024;
    [DllImport("user32.dll")] private static extern nint GetClipboardOwner();
    [DllImport("user32.dll", SetLastError = true)] private static extern int CountClipboardFormats();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint EnumClipboardFormats(uint format);
    private static void NativeAccess() { if (Win32.InTestHost) throw new InvalidOperationException("native selection clipboard requires an explicit test replacement"); }
    private static void Check(Func<bool> cancelled) { if (cancelled()) throw new OperationCanceledException(); }
    public SelectionClipboardIdentity Current(Func<bool> cancelled)
    {
        NativeAccess();
        for (int attempt = 0; attempt < 3; attempt++)
        {
            Check(cancelled); uint before = Win32.GetClipboardSequenceNumber();
            nint owner = GetClipboardOwner(); uint process = Win32.WindowPid(owner);
            uint after = Win32.GetClipboardSequenceNumber();
            if (before != 0 && before == after) return new(after, owner, process);
        }
        throw new Win32Exception("clipboard identity unavailable");
    }
    private static T ReadOnly<T>(Func<T> read, Func<bool> cancelled)
    {
        NativeAccess();
        T result = default!; SystemCommands.RunSta(() => {
            Check(cancelled);
            if (!Win32.OpenClipboard(0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "OpenClipboard");
            try { Check(cancelled); result = read(); Check(cancelled); }
            finally { if (!Win32.CloseClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error(), "CloseClipboard"); }
        }, cancelled); return result;
    }
    public SelectionClipboardSnapshot Capture(Func<bool> cancelled) => ReadOnly(() => {
        Marshal.SetLastPInvokeError(0); int count = CountClipboardFormats();
        if (count == 0 && Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "CountClipboardFormats");
        var known = CommonFormats(name => (uint)DataFormats.GetFormat(name).Id).ToDictionary(f => f.Id);
        var ordered = new List<(uint Id, string Name)>(); uint previous = 0;
        while (true)
        {
            Check(cancelled); Marshal.SetLastPInvokeError(0); uint format = EnumClipboardFormats(previous);
            if (format == 0)
            {
                if (Marshal.GetLastPInvokeError() != 0) throw new Win32Exception(Marshal.GetLastPInvokeError(), "EnumClipboardFormats");
                break;
            }
            if (known.TryGetValue(format, out var item)) ordered.Add(item);
            previous = format;
        }
        return CaptureFormats(count, ordered, Win32.IsClipboardFormatAvailable,
            (id, maximum) => {
                nint memory = Win32.GetClipboardData(id);
                return memory == 0 ? throw new Win32Exception(Marshal.GetLastWin32Error(), "GetClipboardData") : ActionClipboardReader.CopyMemory(memory, maximum);
            }, () => Current(cancelled).Sequence, cancelled);
    }, cancelled);
    internal static IReadOnlyList<(uint Id, string Name)> CommonFormats(Func<string, uint> register)
    {
        var formats = new List<(uint Id, string Name)> { (13, ""), (1, ""), (7, ""), (16, ""), (17, ""), (8, ""), (15, "") };
        foreach (string name in new[] { DataFormats.Html, DataFormats.Rtf, DataFormats.CommaSeparatedValue, "PNG", "Preferred DropEffect", "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard", "ExcludeClipboardContentFromMonitorProcessing" })
            formats.Add((register(name), name));
        return formats;
    }
    internal static SelectionClipboardSnapshot CaptureFormats(int count, IReadOnlyList<(uint Id, string Name)> formats,
        Func<uint, bool> available, Func<uint, int, byte[]> copy, Func<uint> sequence, Func<bool> cancelled)
    {
        var payloads = new List<ClipboardPayload>(); int remaining = SnapshotBytes;
        foreach (var format in formats)
        {
            Check(cancelled); if (!available(format.Id)) continue;
            byte[] data = copy(format.Id, remaining);
            if (data.Length > remaining) throw new InvalidDataException("clipboard snapshot size");
            remaining -= data.Length;
            payloads.Add(new(format.Name.Length == 0 ? format.Id : 0, format.Name, data));
        }
        if (count > 0 && !payloads.Any(p => p.StandardFormat is 1 or 7 or 8 or 13 or 15 or 17 || p.Name is "HTML Format" or "Rich Text Format" or "Csv" or "PNG"))
            throw new InvalidDataException("no restorable clipboard formats");
        Check(cancelled); uint current = sequence(); if (current == 0) throw new Win32Exception("clipboard sequence unavailable");
        return new(current, payloads);
    }
    public SelectionClipboardRead Read(string format, Func<bool> cancelled) => ReadOnly(() => {
        var before = Current(cancelled);
        string name = format switch { "text" => DataFormats.UnicodeText, "html" => DataFormats.Html, "rtf" => DataFormats.Rtf,
            "csv" => DataFormats.CommaSeparatedValue, "files" => DataFormats.FileDrop, _ => throw new InvalidDataException("selection format") };
        uint id = (uint)DataFormats.GetFormat(name).Id; ActionClipboardBuffer? buffer = null;
        if (Win32.IsClipboardFormatAvailable(id))
        {
            nint memory = Win32.GetClipboardData(id); if (memory == 0) throw new Win32Exception(Marshal.GetLastWin32Error(), "GetClipboardData");
            buffer = new(ActionClipboardReader.CopyMemory(memory, SnapshotBytes), SystemCodePage: (int)Win32.GetACP());
        }
        if (buffer != null && includeHtml && format != "html")
        {
            try
            {
                uint html = (uint)DataFormats.GetFormat(DataFormats.Html).Id;
                if (Win32.IsClipboardFormatAvailable(html))
                {
                    nint memory = Win32.GetClipboardData(html);
                    if (memory != 0) buffer = buffer with { Html = ActionClipboardReader.CopyMemory(memory, SnapshotBytes) };
                }
            }
            // Optional source metadata must not invalidate the requested text format.
            catch (Exception error) when (error is Win32Exception or InvalidDataException or OverflowException) { }
        }
        var after = Current(cancelled);
        if (before.Owner != after.Owner || before.Process != after.Process) throw new Win32Exception("clipboard owner changed during read");
        return new SelectionClipboardRead(after, buffer);
    }, cancelled);
    public bool Restore(SelectionClipboardSnapshot snapshot, SelectionClipboardIdentity expected, Func<bool> cancelled)
    {
        NativeAccess();
        return ActionClipboardWriter.Commit(snapshot.Payloads, cancelled, new ClipboardWriteNative(),
            ms => { Thread.Sleep(ms); return !cancelled(); }, () => Current(cancelled) == expected);
    }
}
