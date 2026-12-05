using System.Buffers.Binary;
using System.IO;

namespace Clockwork.Core;

internal static class ActionClipboardFiles
{
    // Local allocation/enumeration guards; the target does not specify a clipboard file count.
    internal const int ByteLimit = 16 * 1024 * 1024, CountLimit = 10_000;
    internal static byte[] Encode(IReadOnlyList<string> paths, Action check)
    {
        if (paths.Count > CountLimit) throw new InvalidDataException("clipboard file count");
        var encoding = ActionClipboardText.Decoder("utf-16", 65001);
        int length = 22 + (paths.Count == 0 ? 2 : 0);
        foreach (string path in paths)
        {
            check();
            if (string.IsNullOrEmpty(path) || path.Contains('\0')) throw new InvalidDataException("clipboard path");
            length = checked(length + encoding.GetByteCount(path) + 2);
            if (length > ByteLimit) throw new InvalidDataException("clipboard file bytes");
        }
        var data = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(data, 20);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(16), 1);
        int position = 20;
        foreach (string path in paths)
        {
            check(); position += encoding.GetBytes(path.AsSpan(), data.AsSpan(position)); position += 2;
        }
        return data;
    }
    internal static string[] Decode(ActionClipboardBuffer buffer, Action check)
    {
        var data = buffer.Data;
        if (data.Length < 22 || data.Length > ByteLimit) throw new InvalidDataException("clipboard file bytes");
        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(data);
        bool wide = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(16)) != 0;
        int width = wide ? 2 : 1;
        if (offset < 20 || offset > data.Length - 2 * width || wide && (offset & 1) != 0) throw new InvalidDataException("clipboard file offset");
        var encoding = ActionClipboardText.Decoder(wide ? "utf-16" : "default", buffer.SystemCodePage);
        var paths = new List<string>(); int start = (int)offset, position = start;
        bool Zero(int index) => data[index] == 0 && (!wide || data[index + 1] == 0);
        while (position <= data.Length - width)
        {
            if ((position - start) % 4096 == 0) check();
            if (!Zero(position)) { position += width; continue; }
            if (position == start)
            {
                if (paths.Count != 0 || position <= data.Length - 2 * width && Zero(position + width)) return paths.ToArray();
                throw new InvalidDataException("clipboard file terminator");
            }
            if (paths.Count >= CountLimit) throw new InvalidDataException("clipboard file count");
            paths.Add(encoding.GetString(data, start, position - start));
            position += width; start = position;
        }
        throw new InvalidDataException("clipboard file terminator");
    }
}
