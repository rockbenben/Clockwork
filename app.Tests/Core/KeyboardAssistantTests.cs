using System.IO;
using System.Text;
using System.Text.Json;
using Clockwork.Core;
using Clockwork.Native;
using Keys = System.Windows.Forms.Keys;

namespace Clockwork.Tests.Core;

public class KeyboardAssistantTests
{
    private sealed class Keyboard(KeyboardAssistantSettings settings, FunctionKeyShortcuts? shortcuts = null)
    {
        internal readonly KeyboardAssistantState State = new(settings, shortcuts ?? new());
        internal KeyboardAssistantBindings.Keys? Bindings;
        internal nint Target = 1;
        internal bool Reader;
        internal Func<uint, Keys, bool> Reserved = (_, _) => false;
        internal AssistantDecision Key(Keys key, bool down = true, long time = 0, int scan = 0, bool injected = false)
            => State.Receive(new((int)key, down, injected, time), scan, Target, () => Reader, Reserved, Bindings);
        internal AssistantDecision Tap(Keys key, long time = 0)
        {
            var decision = Key(key, time: time);
            Key(key, false, time);
            return decision;
        }
    }

    [Fact]
    public void Omitted_and_first_run_settings_leave_all_keys_available()
    {
        Assert.Null(RootConfig.Default().Settings.KeyboardAssistant);
        Assert.Null(JsonSerializer.Deserialize<AppSettings>("{}", ConfigStore.JsonOptions)!.KeyboardAssistant);
        var settings = new KeyboardAssistantSettings();
        Assert.False(settings.Active);
        var keyboard = new Keyboard(settings);
        foreach (Keys key in new[] { Keys.CapsLock, Keys.F1, Keys.F5, Keys.Escape, Keys.Enter })
            Assert.Equal(default, keyboard.Tap(key));
        var configured = settings with { ReaderTitle = "Tiny Tiny RSS", Abbreviation = "news1", Expansion = "one\ntwo" };
        Assert.Equal(configured, ConfigStore.DeepClone(configured));
        Assert.Throws<InvalidDataException>(() => (configured with { Expansion = "" }).Validate());
        Assert.Throws<InvalidDataException>(() => (configured with { Abbreviation = "词" }).Validate());
        Assert.Throws<InvalidDataException>(() => (configured with { ShortcutFolder = "relative" }).Validate());
    }

    [Theory]
    [InlineData(Keys.E, Keys.Up)][InlineData(Keys.D, Keys.Down)][InlineData(Keys.A, Keys.Control | Keys.Left)]
    [InlineData(Keys.H, Keys.Control | Keys.Shift | Keys.Left)][InlineData(Keys.O, Keys.Shift | Keys.End)]
    [InlineData(Keys.R, Keys.Control | Keys.Delete)][InlineData(Keys.Space, Keys.Enter)]
    public void Caps_taps_replay_once_and_held_navigation_repeats_until_the_prefix_is_released(Keys key, Keys expected)
    {
        var k = new Keyboard(new() { CapsLayer = true });
        Assert.True(k.Key(Keys.CapsLock).Suppress);
        Assert.Null(k.Key(Keys.CapsLock).Command);
        Assert.Equal(Keys.CapsLock, k.Key(Keys.CapsLock, false).Command?.First);
        k.Key(Keys.CapsLock);
        Assert.Equal(expected, k.Key(key).Command?.First);
        Assert.Equal(expected, k.Key(key).Command?.First);
        Assert.Null(k.Key(Keys.CapsLock, false).Command);
        Assert.Null(k.Key(key).Command);
        Assert.True(k.Key(key, false).Suppress);
        Assert.False(k.Key(key).Suppress);
    }

    [Fact]
    public void Layer_selection_deletion_and_external_commands_are_distinct()
    {
        var k = new Keyboard(new() { CapsLayer = true });
        k.Key(Keys.CapsLock);
        Assert.Equal(Keys.Delete, k.Tap(Keys.Back).Command?.Third);
        k.Key(Keys.LMenu);
        Assert.Equal(AssistantCommand.Stroke(Keys.Control | Keys.A, Keys.Delete), k.Tap(Keys.Back).Command);
        Assert.Equal(AssistantCommand.Stroke(Keys.Home, Keys.Shift | Keys.End), k.Tap(Keys.Oemcomma).Command);
        k.Key(Keys.Back);
        k.Key(Keys.LMenu, false);
        Assert.Null(k.Key(Keys.Back).Command);
        k.Key(Keys.Back, false);
        Assert.Equal("{}", k.Tap(Keys.OemOpenBrackets).Command?.Text);
        Assert.Equal(AssistantOperation.Translate, k.Tap(Keys.F3).Command?.Kind);
        Assert.Equal(AssistantOperation.Opacity, k.Tap(Keys.F4).Command?.Kind);
        Assert.Equal(AssistantOperation.Topmost, k.Tap(Keys.F6).Command?.Kind);
        Assert.Equal(AssistantOperation.Listary, k.Tap(Keys.Q).Command?.Kind);
    }

    [Fact]
    public void Modified_keys_injected_events_focus_changes_and_reserved_chords_do_not_trigger_replacements()
    {
        var k = new Keyboard(new() { CapsLayer = true, Symbols = true, DesktopShortcut = true });
        k.State.Seed([(int)Keys.LControlKey]);
        Assert.Equal(default, k.Tap(Keys.CapsLock));
        k.Reserved = (mods, key) => mods == 2 && key == Keys.Oemtilde;
        Assert.False(k.Key(Keys.Oemtilde, scan: 0x29).Suppress);
        k.Key(Keys.Oemtilde, false);
        k.Reserved = (_, _) => false;
        Assert.Equal(new string((char)96, 3), k.Key(Keys.Oemtilde, scan: 0x29).Command?.Text);
        k.Key(Keys.Oemtilde, false);
        k.Key(Keys.LMenu);
        Assert.Equal(AssistantOperation.Desktop, k.Tap(Keys.D).Command?.Kind);
        k.Key(Keys.LControlKey, false); k.Key(Keys.LMenu, false);
        Assert.False(k.Key(Keys.CapsLock, injected: true).Suppress);
        k.Key(Keys.CapsLock); k.Target = 2;
        Assert.False(k.Tap(Keys.E).Suppress);
        k.Target = 1;
        Assert.False(k.Tap(Keys.E).Suppress);
        Assert.Null(k.Key(Keys.CapsLock, false).Command);
        k.Key(Keys.LShiftKey);
        Assert.Equal("()", k.Tap(Keys.D9).Command?.Text);
    }

    [Theory]
    [InlineData("F2+1", Keys.F2, Keys.D1)]
    [InlineData("F5+W", Keys.F5, Keys.W)]
    [InlineData("CapsLock+J", Keys.CapsLock, Keys.J)]
    public void Only_configured_prefixes_claim_keys_and_dispatch_the_bound_action_once(string hotkey, Keys prefix, Keys suffix)
    {
        var document = ActionHotkeyTests.Sample();
        foreach (var rule in document.HotkeyTriggers) rule.Hotkey = hotkey;
        document.HotkeyTriggers[1].Enabled = false;
        var routes = new KeyboardAssistantBindings(document);
        var k = new Keyboard(new()) { Bindings = routes.For("notepad") };
        Assert.False(k.Tap(prefix).Suppress);
        k.Bindings = routes.For("other");
        Assert.True(k.Key(prefix).Suppress);
        Assert.Equal(prefix, k.Key(prefix, false).Command?.First);
        k.Key(prefix);
        Assert.False(k.Tap(Keys.E).Suppress); // Do not enable the old CapsLock editing table.
        var command = k.Key(suffix).Command;
        Assert.Equal(AssistantOperation.RunAction, command?.Kind);
        Assert.Equal(ActionHotkeyChord.Parse(hotkey), command?.Chord);
        Assert.Null(k.Key(suffix).Command);
        Assert.True(k.Key(suffix, false).Suppress); Assert.Null(k.Key(prefix, false).Command);
        k.Key(prefix); k.Target = 2; Assert.False(k.Tap(suffix).Suppress); Assert.Null(k.Key(prefix, false).Command);
        k.Bindings = KeyboardAssistantBindings.Empty.For("other"); Assert.False(k.Tap(prefix).Suppress);
    }

    [Theory]
    [InlineData("CapsLock+J", Keys.CapsLock, Keys.J)]
    [InlineData("F5+W", Keys.F5, Keys.W)]
    public void A_disabled_scene_binding_never_falls_through_to_the_legacy_profile(string combo, Keys prefix, Keys suffix)
    {
        var document = ActionHotkeyTests.Sample();
        foreach (var rule in document.HotkeyTriggers) rule.Hotkey = combo;
        document.HotkeyTriggers[1].Enabled = false;
        var index = new KeyboardAssistantBindings(document);
        var keyboard = new Keyboard(new() { CapsLayer = true, WeChatShortcut = true }) { Bindings = index.For("notepad") };
        keyboard.Key(prefix);
        Assert.Equal(default, keyboard.Tap(suffix));
        Assert.Null(keyboard.Key(prefix, false).Command);
        keyboard.Bindings = index.For("other");
        keyboard.Key(prefix);
        Assert.Equal(AssistantOperation.RunAction, keyboard.Tap(suffix).Command?.Kind);
    }

    [Theory]
    [InlineData("Ctrl+Alt+D", Keys.D, "Desktop")]
    [InlineData("Shift+9", Keys.D9, "Text")]
    public void A_disabled_modifier_shortcut_in_one_app_masks_the_legacy_command_only_there(
        string combo, Keys key, string legacyCommand)
    {
        var document = ActionHotkeyTests.Sample();
        document.HotkeyTriggers.RemoveAt(0);
        document.HotkeyTriggers[0].Hotkey = combo;
        document.HotkeyTriggers[0].Enabled = false;
        var index = new KeyboardAssistantBindings(document);
        Assert.False(index.HasActivePrefixes);
        var keyboard = new Keyboard(new() { DesktopShortcut = true, Symbols = true }) { Bindings = index.For("notepad") };
        if (key == Keys.D) { keyboard.Key(Keys.LControlKey); keyboard.Key(Keys.LMenu); }
        else keyboard.Key(Keys.LShiftKey);
        Assert.Equal(default, keyboard.Tap(key));
        keyboard.Bindings = index.For("other");
        Assert.Equal(legacyCommand, keyboard.Tap(key).Command?.Kind.ToString());
    }

    [Fact]
    public void A_rule_saved_while_a_legacy_edit_key_is_held_stops_its_repeat()
    {
        var keyboard = new Keyboard(new() { CapsLayer = true });
        keyboard.Key(Keys.CapsLock);
        Assert.Equal(Keys.Shift | Keys.Left, keyboard.Key(Keys.J).Command?.First);
        var document = ActionHotkeyTests.Sample();
        foreach (var rule in document.HotkeyTriggers) rule.Hotkey = "CapsLock+J";
        document.HotkeyTriggers[1].Enabled = false;
        keyboard.Bindings = new KeyboardAssistantBindings(document).For("notepad");
        Assert.Equal(new AssistantDecision(true), keyboard.Key(Keys.J));
        Assert.True(keyboard.Key(Keys.J, false).Suppress);
    }

    [Fact]
    public void Expansion_matches_digits_from_either_keyboard_and_repeated_letters()
    {
        var keyboard = new Keyboard(new() { Replacements = [new("ll2", "expanded")] });
        foreach (var digit in new[] { Keys.D2, Keys.NumPad2 }) {
            keyboard.Key(Keys.L); keyboard.Key(Keys.L); keyboard.Key(Keys.L, false);
            keyboard.Tap(digit);
            Assert.Equal("expanded", keyboard.Tap(Keys.Space).Command?.Replacement?.Text);
        }
    }

    [Fact]
    public void Expansion_rules_support_shared_prefixes_and_reject_duplicate_words()
    {
        var settings = new KeyboardAssistantSettings { Replacements = [new("go", "short"), new("go2", "long")] };
        settings.Validate();
        var k = new Keyboard(settings);
        k.Tap(Keys.G); k.Tap(Keys.O);
        Assert.Equal("short", k.Tap(Keys.Space).Command?.Replacement?.Text);
        k.Tap(Keys.G); k.Tap(Keys.O); k.Tap(Keys.D2);
        Assert.Equal("long", k.Tap(Keys.Space).Command?.Replacement?.Text);
        Assert.Throws<InvalidDataException>(() => (settings with { Replacements = [new("go", "one"), new("GO", "two")] }).Validate());
    }

    [Fact]
    public void Function_key_index_finds_real_shortcuts_and_preserves_single_taps()
    {
        string root = Directory.CreateTempSubdirectory("cw-fkeys-").FullName;
        try {
            string folder = Directory.CreateDirectory(Path.Combine(root, "F1")).FullName;
            Directory.CreateDirectory(Path.Combine(root, "F5"));
            foreach (string file in new[] { "9.url", "9.lnk", "a.url", "b.txt", "long.lnk" }) File.WriteAllText(Path.Combine(folder, file), "");
            var shortcuts = FunctionKeyShortcuts.Read(root);
            Assert.False(shortcuts.HasPrefix(Keys.F2)); Assert.False(shortcuts.HasPrefix(Keys.F5));
            var k = new Keyboard(new() { WeChatShortcut = true }, shortcuts);
            k.Key(Keys.F1); Assert.Equal(Keys.F1, k.Key(Keys.F1, false).Command?.First);
            k.Key(Keys.F1);
            Assert.Equal(Path.Combine(folder, "9.lnk"), k.Tap(Keys.D9).Command?.Text);
            Assert.Equal(Path.Combine(folder, "a.url"), k.Tap(Keys.A).Command?.Text);
            Assert.Equal(folder, k.Tap(Keys.Enter).Command?.Text);
            Assert.False(k.Tap(Keys.B).Suppress); Assert.Null(k.Key(Keys.F1, false).Command);
            k.Key(Keys.F5); Assert.Equal(Keys.F5, k.Key(Keys.F5, false).Command?.First);
            k.Key(Keys.F5); Assert.Equal(AssistantOperation.WeChat, k.Tap(Keys.W).Command?.Kind);
            Assert.Null(k.Key(Keys.F5, false).Command);
        } finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Escape_is_delivered_twice_and_repeat_or_a_different_key_cannot_release_modifiers()
    {
        var k = new Keyboard(new() { DoubleEscape = true });
        k.State.Seed([(int)Keys.LMenu]);
        Assert.Equal(default, k.Key(Keys.Escape, time: 0)); Assert.Equal(default, k.Key(Keys.Escape, time: 10));
        k.Key(Keys.Escape, false); k.Tap(Keys.A); Assert.Equal(default, k.Tap(Keys.Escape, 100));
        var release = k.Tap(Keys.Escape, 499); Assert.False(release.Suppress);
        Assert.Equal(AssistantOperation.Release, release.Command?.Kind); Assert.Empty(k.State.HeldModifiers());
        k.Tap(Keys.Escape, 1000); Assert.Null(k.Tap(Keys.Escape, 1400).Command);
    }

    [Fact]
    public void Abbreviation_requires_a_separate_word_and_reader_enter_requires_a_matching_title()
    {
        var k = new Keyboard(new() { Abbreviation = "go2", Expansion = "hello", ReaderTitle = "reader" });
        k.Tap(Keys.X); k.Tap(Keys.G); k.Tap(Keys.O); k.Tap(Keys.D2); Assert.Null(k.Tap(Keys.Space).Command);
        k.Tap(Keys.G); k.Tap(Keys.O); k.Target = 2; k.Tap(Keys.D2); Assert.Null(k.Tap(Keys.Space).Command);
        k.Tap(Keys.G); k.Tap(Keys.O); k.Tap(Keys.D2);
        var expand = k.Tap(Keys.Space); Assert.False(expand.Suppress); Assert.Equal(AssistantOperation.Expand, expand.Command?.Kind);
        Assert.False(k.Tap(Keys.Enter).Suppress); k.Reader = true; Assert.Equal(Keys.N, k.Tap(Keys.Enter).Command?.First);
    }

    [Fact]
    public void Native_symbol_batch_temporarily_releases_shift_and_inserts_multiline_text_as_literal_characters()
    {
        var events = Win32.BuildAssistantBatch("A\r\n中", [Keys.Left], [Keys.LShiftKey], 2, false)
            .Select(i => i.U.ki).ToArray();
        Assert.Equal((ushort)Keys.LShiftKey, events[0].wVk); Assert.NotEqual(0u, events[0].dwFlags & 2);
        Assert.Equal((ushort)Keys.LShiftKey, events[^1].wVk); Assert.Equal(0u, events[^1].dwFlags & 2);
        Assert.Equal(4, events.Count(e => e.wVk == (ushort)Keys.Back));
        Assert.DoesNotContain(events, e => e.wVk == (ushort)Keys.Enter);
        Assert.Equal("A\r中", new string(events.Where(e => (e.dwFlags & 6) == 4).Select(e => (char)e.wScan).ToArray()));
        Assert.Equal(2, events.Count(e => e.wVk == (ushort)Keys.Left && (e.dwFlags & 1) != 0));
    }

    [Fact]
    public void Desktop_creation_requires_a_known_last_desktop()
    {
        var a = Guid.NewGuid().ToByteArray(); var b = Guid.NewGuid().ToByteArray(); byte[] ids = [..a, ..b];
        Assert.True(KeyboardAssistantActions.AtLastDesktop(ids, b)); Assert.False(KeyboardAssistantActions.AtLastDesktop(ids, a));
        Assert.False(KeyboardAssistantActions.AtLastDesktop(null, b)); Assert.False(KeyboardAssistantActions.AtLastDesktop(ids, []));
        Assert.False(KeyboardAssistantActions.AtLastDesktop(new byte[16], new byte[16]));
    }

    [Theory]
    [InlineData("123456", "12345", true)][InlineData("123456", "", true)][InlineData("12&x", "", false)][InlineData("123456", "a", false)]
    public void Qq_template_passes_only_valid_group_and_account_numbers_to_the_protocol_handler(string group, string account, bool valid)
    {
        var action = ActionTemplates.BuiltIn("qqGroup");
        var program = (ActionProgram)action.Content;
        program.Variables.Single(v => v.Name == "groupId").DefaultValue = group;
        program.Variables.Single(v => v.Name == "account").DefaultValue = account;
        var urls = new List<string>();
        var result = new ActionRuntime().Run(action, new() { OpenUrl = urls.Add });
        Assert.Equal(valid, result.Completed);
        if (!valid) { Assert.Empty(urls); return; }
        string url = Assert.Single(urls);
        Assert.StartsWith("tencent://groupwpa/?subcmd=all&param=", url);
        string hex = url.Split("param=")[1].Split('&')[0];
        using var json = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromHexString(hex)));
        Assert.Equal(123456, json.RootElement.GetProperty("groupUin").GetInt32());
        Assert.Equal(account.Length > 0, url.EndsWith("&fuin=" + account));
    }
}
