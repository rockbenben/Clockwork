using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Clockwork.Core;
using Clockwork.I18n;

namespace Clockwork.Native;

internal sealed class WindowEdgeRegion
{
    private const int MaxBytes = 16 * 1024 * 1024;
    private readonly WindowEdgeOwnership _lease;
    private long _fileId;
    private bool _ownsFile;
    internal WindowEdgeRegion(WindowEdgeOwnership lease) { _lease = lease; _fileId = lease.Get("RegionId"); }
    internal bool Active => _lease.Get("RegionKind") != 0;
    internal bool Expected => !Active || Hash(Read(_lease.Handle)) == _lease.Get("RegionHash");
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern int CombineRgn(nint dest, nint a, nint b, int mode);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern uint GetRegionData(nint region, uint size, nint data);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern nint ExtCreateRegion(nint transform, uint size, byte[] data);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint handle);
    [DllImport("user32.dll", SetLastError = true)] private static extern int GetWindowRgn(nint window, nint region);
    [DllImport("user32.dll", SetLastError = true)] private static extern int SetWindowRgn(nint window, nint region, bool redraw);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint SendMessageTimeout(nint window, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nuint result);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)] private static extern int GetWindowLong(nint window, int index);
    private static void Require(bool ok) { if (!ok) { int code = Marshal.GetLastWin32Error(); throw code == 0 ? new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported")) : new Win32Exception(code); } }
    private static byte[] Data(nint region)
    {
        uint length = GetRegionData(region, 0, 0); Require(length > 0);
        if (length > MaxBytes) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
        nint memory = Marshal.AllocHGlobal((int)length);
        try { uint used = GetRegionData(region, length, memory); Require(used > 0 && used <= length); var bytes = new byte[used]; Marshal.Copy(memory, bytes, 0, bytes.Length); return bytes; }
        finally { Marshal.FreeHGlobal(memory); }
    }
    internal static byte[]? Read(long handle)
    {
        WindowSimilarReader.GuardTestTarget(handle); nint region = CreateRectRgn(0, 0, 0, 0); Require(region != 0);
        try {
            Marshal.SetLastPInvokeError(0); int kind = GetWindowRgn((nint)handle, region);
            if (kind == 0) { int error = Marshal.GetLastWin32Error(); if (error != 0) throw new Win32Exception(error); return null; }
            return Data(region);
        }
        finally { DeleteObject(region); }
    }
    private static long Hash(byte[]? data) => data == null ? 0 : Math.Max(1, BitConverter.ToInt64(SHA256.HashData(data)) & long.MaxValue);
    private string PathFor(long id)
    {
        if (id <= 0) throw new InvalidDataException(Strings.Get("Flow_EdgeRegionRecovery"));
        return Path.Combine(_lease.RegionDirectory, id.ToString("X16", System.Globalization.CultureInfo.InvariantCulture) + ".rgn");
    }
    private void Save(byte[] original)
    {
        _fileId = BitConverter.ToInt64(RandomNumberGenerator.GetBytes(8)) & long.MaxValue; if (_fileId == 0) _fileId = 1;
        Directory.CreateDirectory(_lease.RegionDirectory);
        using var stream = new FileStream(PathFor(_fileId), FileMode.CreateNew, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
        _ownsFile = true;
        using var writer = new BinaryWriter(stream);
        writer.Write(0x43575247); writer.Write(_lease.Handle); writer.Write(_lease.Identity.Process); writer.Write(_lease.Identity.Thread); writer.Write(_fileId);
        writer.Write(original.Length); writer.Write(SHA256.HashData(original)); writer.Write(original); writer.Flush(); stream.Flush(true);
    }
    private byte[] Load()
    {
        using var stream = File.OpenRead(PathFor(_fileId)); using var reader = new BinaryReader(stream);
        if (reader.ReadInt32() != 0x43575247 || reader.ReadInt64() != _lease.Handle || reader.ReadUInt32() != _lease.Identity.Process
            || reader.ReadUInt32() != _lease.Identity.Thread || reader.ReadInt64() != _fileId) throw new InvalidDataException();
        _ownsFile = true;
        int count = reader.ReadInt32(); if (count < 32 || count > MaxBytes || stream.Length - stream.Position != 32L + count) throw new InvalidDataException();
        var checksum = reader.ReadBytes(32); var data = reader.ReadBytes(count);
        if (!SHA256.HashData(data).SequenceEqual(checksum) || BitConverter.ToUInt32(data, 0) != 32 || BitConverter.ToUInt32(data, 4) != 1
            || 32L + BitConverter.ToUInt32(data, 8) * 16L != count || BitConverter.ToUInt32(data, 12) != count - 32) throw new InvalidDataException();
        return data;
    }
    private void Set(byte[]? data)
    {
        Responsive(); nint region = data == null ? 0 : ExtCreateRegion(0, (uint)data.Length, data); if (data != null) Require(region != 0);
        try { _lease.Check(); Require(SetWindowRgn((nint)_lease.Handle, region, true) != 0); region = 0; }
        finally { if (region != 0) DeleteObject(region); }
    }
    private void Responsive()
    {
        // SetWindowRgn sends synchronous window-position messages. Avoid entering it on an already stalled queue.
        _lease.Check(); Marshal.SetLastPInvokeError(0);
        nint response = SendMessageTimeout((nint)_lease.Handle, 0, 0, 0, 0x23, 100, out _);
        int error = Marshal.GetLastWin32Error(); _lease.Check();
        if (response == 0) throw new InvalidOperationException(Strings.Get("Flow_EdgePending"), error == 0 ? null : new Win32Exception(error));
    }
    internal void Crop(ActionWindowRect targetBounds, ActionWindowRect strip)
    {
        _lease.Check(); if (Active) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
        if (strip.Width <= 0 || strip.Height <= 0) throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported"));
        Responsive();
        byte[]? original = Read(_lease.Handle); _lease.Check();
        int left = checked(strip.Left - targetBounds.Left), top = checked(strip.Top - targetBounds.Top), right = checked(strip.Right - targetBounds.Left), bottom = checked(strip.Bottom - targetBounds.Top);
        left = Math.Clamp(left, 0, checked((int)targetBounds.Width)); right = Math.Clamp(right, 0, checked((int)targetBounds.Width));
        top = Math.Clamp(top, 0, checked((int)targetBounds.Height)); bottom = Math.Clamp(bottom, 0, checked((int)targetBounds.Height));
        bool rtl = (GetWindowLong((nint)_lease.Handle, -20) & 0x400000) != 0;
        if (rtl) (left, right) = (checked((int)targetBounds.Width - right), checked((int)targetBounds.Width - left));
        nint clip = CreateRectRgn(left, top, right, bottom), prior = 0; Require(clip != 0);
        try {
            if (original != null) { prior = ExtCreateRegion(0, (uint)original.Length, original); Require(prior != 0); Require(CombineRgn(clip, clip, prior, 1) != 0); Save(original); }
            var bytes = Data(clip); Responsive();
            _lease.Set("RegionId", original == null ? 0 : _fileId); _lease.Set("RegionHash", Hash(bytes)); _lease.Set("RegionKind", original == null ? 1 : 2);
            Require(SetWindowRgn((nint)_lease.Handle, clip, true) != 0); clip = 0; _lease.Check();
            if (!Expected) { Forget(); throw new InvalidOperationException(Strings.Get("Flow_EdgeUnsupported")); }
        }
        catch {
            if (_lease.Current) { if (Active) Restore(); else DeleteSnapshot(); }
            throw;
        }
        finally { if (clip != 0) DeleteObject(clip); if (prior != 0) DeleteObject(prior); }
    }
    internal bool Restore()
    {
        _lease.Check(); if (!Active) return true;
        if (!Expected) { Forget(); return false; }
        byte[]? original = null;
        if (_lease.Get("RegionKind") == 2) {
            try { original = Load(); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException) {
                // A missing backup must not leave an otherwise responsive application permanently clipped.
                Set(null); Forget(); throw new InvalidOperationException(Strings.Get("Flow_EdgeRegionRecovery"), ex);
            }
        }
        Set(original); Forget(); return true;
    }
    internal void Forget()
    {
        _lease.Check(); _lease.Set("RegionKind", 0); _lease.Set("RegionHash", 0); _lease.Set("RegionId", 0); DeleteSnapshot();
    }
    internal void DeleteSnapshot()
    {
        if (_fileId == 0) return; string path = PathFor(_fileId);
        if (!_ownsFile && File.Exists(path)) {
            using var stream = File.OpenRead(path); using var reader = new BinaryReader(stream);
            if (stream.Length >= 28 && reader.ReadInt32() == 0x43575247 && reader.ReadInt64() == _lease.Handle && reader.ReadUInt32() == _lease.Identity.Process
                && reader.ReadUInt32() == _lease.Identity.Thread && reader.ReadInt64() == _fileId) _ownsFile = true;
        }
        if (_ownsFile) File.Delete(path); _fileId = 0; _ownsFile = false;
    }
    internal void DeleteIfTargetLost() { if (!_lease.SameTarget) DeleteSnapshot(); }
}
