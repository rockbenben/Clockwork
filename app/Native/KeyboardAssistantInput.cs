using System.Runtime.InteropServices;
using Clockwork.Core;
using Clockwork.I18n;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Native;

public static partial class Win32
{
    // Each replacement, including temporary release and restoration of held modifiers, is one ordered batch.
    internal static void SendAssistantInput(string text, IReadOnlyList<Keys> strokes, IReadOnlyList<Keys> held, int backspaces = 0,
        bool windowsKey = false, Func<bool>? current = null)
    {
        if (RefuseInjectionInTestHost()) throw new InvalidOperationException(Strings.Get("Flow_OpUnavailable"));
        if (!InjectionLock.TryEnter()) throw new InvalidOperationException(Strings.Get("Flow_OutputBusy"));
        try {
            var batch = BuildAssistantBatch(text, strokes, held, backspaces, windowsKey);
            if (current?.Invoke() == false) throw new OperationCanceledException();
            if (batch.Length != 0) SendAssistantBatch(batch);
        }
        finally { InjectionLock.Exit(true); }
    }

    internal static INPUT[] BuildAssistantBatch(string text, IReadOnlyList<Keys> strokes, IReadOnlyList<Keys> held, int backspaces, bool windowsKey)
    {
        var inputs = new List<INPUT>();
        void Key(Keys key, bool up) => inputs.Add(MakeKey((ushort)key, up));
        void Tap(Keys key) { Key(key, false); Key(key, true); }
        bool maskMenu = held.Any(key => key is Keys.LWin or Keys.RWin or Keys.LMenu or Keys.RMenu);
        if (maskMenu) Tap((Keys)0xE8);
        foreach (var key in held) Key(key, true);
        for (int i = 0; i < backspaces; i++) Tap(Keys.Back);
        foreach (char ch in text.ReplaceLineEndings("\r")) { inputs.Add(MakeUnicode(ch, false)); inputs.Add(MakeUnicode(ch, true)); }
        foreach (var stroke in strokes)
        {
            if (stroke == Keys.None) continue;
            bool ctrl = stroke.HasFlag(Keys.Control), shift = stroke.HasFlag(Keys.Shift), alt = stroke.HasFlag(Keys.Alt);
            if (ctrl) Key(Keys.LControlKey, false);
            if (shift) Key(Keys.LShiftKey, false);
            if (alt) Key(Keys.LMenu, false);
            if (windowsKey) Key(Keys.LWin, false);
            Tap(stroke & Keys.KeyCode);
            if (windowsKey) Key(Keys.LWin, true);
            if (alt) Key(Keys.LMenu, true);
            if (shift) Key(Keys.LShiftKey, true);
            if (ctrl) Key(Keys.LControlKey, true);
        }
        foreach (var key in held) Key(key, false);
        if (maskMenu) Tap((Keys)0xE8);
        return inputs.ToArray();
    }

    private static void SendAssistantBatch(INPUT[] batch)
    {
        uint sent = SendInput((uint)batch.Length, batch, Marshal.SizeOf<INPUT>());
        if (sent == batch.Length) return;
        if (sent > 0)
        {
            var down = new HashSet<ushort>();
            foreach (var item in batch.Take((int)sent)) {
                if ((item.U.ki.dwFlags & KEYEVENTF_UNICODE) != 0) continue;
                if ((item.U.ki.dwFlags & KEYEVENTF_KEYUP) != 0) down.Remove(item.U.ki.wVk); else down.Add(item.U.ki.wVk);
            }
            // Repair accepted synthetic downs. Do not create a new held key after a partial send.
            ReleaseKeys(down.ToArray());
        }
        throw new InvalidOperationException(Strings.Get("Flow_OpFailed"));
    }
}
