using System.IO;
using Clockwork.Core;

namespace Clockwork.Tests.Core;

public class ActionHotkeyTests
{
    [Fact]
    public void Saved_rules_dispatch_raw_inputs_through_the_runtime_and_restore_global_inheritance_after_removal()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-hotkey-flow-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            var document = Sample(); var stop = ActionModules.Create("sys:stop"); stop.Inputs["return"].Value = "$= {quicker_in_param}";
            document.Actions[0].Content = new ActionProgram { Steps = [stop] }; document.HotkeyTriggers[1].InputParameter = "$= 40 + 2";
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(document);
            library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
            var config = new RootConfig(); var diagnostics = new Clockwork.Services.AppDiagnostics(() => directory);
            var runner = new Clockwork.Services.RunOrchestrator(() => config, () => directory, diagnostics);
            var bindings = new ActionHotkeyBindings((_, _) => true, _ => true); var chord = Chord(); bindings.Update([chord]);
            var manager = new Clockwork.Services.HotkeyManager(() => config, () => 0, diagnostics, runner, bindings) {
                ActionCatalog = () => library.ObserverSnapshot, ActionContext = () => (42, "notepad")
            };
            var returns = new List<string?>();
            manager.RunActionHotkeys = (selections, target) => {
                Assert.Equal(42, target); var selected = Assert.Single(selections);
                var result = new ActionRuntime().Run(selected.Action, new() { OpenUrl = _ => Assert.Fail("unexpected side effect"),
                    Invocation = new(ActionEntrySource.Hotkey, selected.Trigger.Id) }, selected.Document, selected.Trigger.InputParameter);
                Assert.True(result.Completed); returns.Add(Assert.IsType<string>(result.ReturnValue));
            };
            var hook = typeof(Clockwork.Services.HotkeyManager).GetMethod("HotkeyHook", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            void Press() => hook.Invoke(manager, [IntPtr.Zero, Clockwork.Native.HotKey.WM_HOTKEY, new IntPtr(Assert.Single(bindings.Registered).Key), Message(chord), false]);
            Press(); Assert.Equal("$= 40 + 2", Assert.Single(returns));
            var changed = library.Draft(); ((ActionProgram)changed.Actions[0].Content).Steps[0].Inputs["return"].Value = "$= {quicker_in_param} + \"!\"";
            changed.HotkeyTriggers[1].InputParameter = "  new "; library.Save(changed); Press(); Assert.Equal("  new !", returns[1]);
            changed = library.Draft(); changed.HotkeyTriggers[1].Enabled = false; library.Save(changed); Press(); Assert.Equal(2, returns.Count);
            changed = library.Draft(); changed.HotkeyTriggers.RemoveAt(1); library.Save(changed); Press(); Assert.Equal("global!", returns[2]);
            Assert.Equal(2, library.Document.PanelLocations.Count); Assert.Single(library.Document.Actions);
        } finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void A_captured_hotkey_context_does_not_resample_an_unavailable_mouse_origin_after_the_choice_window()
    {
        var origin = new ActionInvocation(ActionEntrySource.Hotkey) { ScriptOrigin = new() };
        Assert.Same(origin, Clockwork.Native.ActionOriginCapture.ForHost(origin, () => throw new InvalidOperationException("must retain the original sample")));
        Assert.Null(origin.MouseOrigin);
    }
    internal static ActionLibraryDocument Sample()
    {
        var document = ActionPanelTests.Sample(); document.HotkeyTriggers[0].InputParameter = "global";
        document.HotkeyTriggers.Add(new() { ActionId = document.Actions[0].Id, Hotkey = "Ctrl+Alt+F9", SceneId = document.Scenes[0].Id, InputParameter = "local" });
        return document;
    }
    private static ActionHotkeyChord Chord(string key = "Ctrl+Alt+F9") => ActionHotkeyChord.Parse(key)!.Value;
    private static nint Message(ActionHotkeyChord key) => new((long)key.Key << 16 | key.Modifiers);

    [Fact]
    public void A_program_owns_its_local_key_even_when_disabled_and_deletion_restores_inheritance()
    {
        var document = Sample(); var chord = Chord();
        Assert.Equal("local", Assert.Single(ActionHotkeyRouter.Resolve(document, @"C:\Windows\NOTEPAD.EXE")[chord]).Trigger.InputParameter);
        Assert.Equal("global", Assert.Single(ActionHotkeyRouter.Resolve(document, "code")[chord]).Trigger.InputParameter);
        document.HotkeyTriggers[1].Enabled = false;
        Assert.Empty(ActionHotkeyRouter.Resolve(document, "notepad"));
        Assert.Single(ActionHotkeyRouter.Resolve(document, "code"));
        document.HotkeyTriggers.RemoveAt(1);
        Assert.Equal("global", Assert.Single(ActionHotkeyRouter.Resolve(document, "notepad")[chord]).Trigger.InputParameter);
    }

    [Fact]
    public void Same_layer_choices_keep_order_parameter_identity_and_shared_definitions()
    {
        var document = Sample(); var first = document.HotkeyTriggers[1];
        document.HotkeyTriggers.Add(new() { ActionId = first.ActionId, SceneId = first.SceneId, Hotkey = first.Hotkey, InputParameter = "second" });
        var before = ActionHotkeyRouter.Resolve(document, "notepad")[Chord()];
        Assert.Equal(new[] { "local", "second" }, before.Select(s => s.Trigger.InputParameter));
        document.Actions[0].Name = "New"; document.HotkeyTriggers[1].InputParameter = "changed";
        Assert.All(before, s => Assert.Equal("Shared", s.Action.Name));
        var after = ActionHotkeyRouter.Resolve(document, "notepad")[Chord()];
        Assert.All(after, s => Assert.Equal("New", s.Action.Name));
        Assert.Equal("changed", after[0].Trigger.InputParameter); Assert.Equal(first.Id, after[0].Trigger.Id);
        document.HotkeyTriggers.Remove(first); document.Validate(); Assert.Single(ActionHotkeyRouter.Resolve(document, "notepad")[Chord()]);
        Assert.Equal(2, document.PanelLocations.Count);
    }

    [Fact]
    public void Invalid_rules_are_rejected_and_scene_references_are_protected()
    {
        Action<ActionLibraryDocument>[] invalid = [d => d.HotkeyTriggers[0].Id = "", d => d.HotkeyTriggers[0].ActionId = "missing",
            d => d.HotkeyTriggers[0].SceneId = "missing", d => d.HotkeyTriggers[0].SceneId = null!,
            d => d.HotkeyTriggers[0].InputParameter = null!, d => d.HotkeyTriggers[0].InputParameter = "line\nbreak",
            d => d.HotkeyTriggers[0].Hotkey = "", d => d.HotkeyTriggers[0].Hotkey = "Alt+F4", d => d.HotkeyTriggers.Add(d.HotkeyTriggers[0]),
            d => d.HotkeyTriggers[0].Hotkey = "F2+Alt+F4", d => d.HotkeyTriggers[0].Hotkey = "Ctrl+Shft+A", d => d.HotkeyTriggers[0].Hotkey = "Ctrl+ControlKey", d => d.HotkeyTriggers[0].Hotkey = "A"];
        foreach (var corrupt in invalid) { var document = Sample(); corrupt(document); Assert.Throws<InvalidDataException>(() => document.Validate()); }
        var valid = Sample(); Assert.Contains(new ActionReferenceIndex(valid).ForScene(valid.Scenes[0].Id), r => r.Kind == ActionReferenceKind.Hotkey);
    }

    [Fact]
    public void Held_prefixes_are_distinct_from_native_shortcuts_and_never_registered_as_bare_suffixes()
    {
        var layer = Chord("f2 + 1");
        Assert.Equal("F2+1", layer.ToString()); Assert.NotEqual(Chord("Ctrl+1"), layer);
        Assert.Equal("CapsLock+Alt+J", Chord("CAPSLOCK+alt+j").ToString());
        Assert.Null(ActionHotkeyChord.Parse("F2+F2")); Assert.Null(ActionHotkeyChord.Parse("F2+Shft+1"));
        Assert.Null(ActionHotkeyChord.Parse("F1,F2+1")); Assert.Null(ActionHotkeyChord.Parse("Q+1")); Assert.Null(ActionHotkeyChord.Parse("F2"));
        var native = new List<ActionHotkeyChord>();
        var bindings = new ActionHotkeyBindings((_, hotkey) => { native.Add(hotkey); return true; }, _ => true);
        bindings.Update([layer, Chord("Ctrl+1")]); Assert.Equal(Chord("Ctrl+1"), Assert.Single(native));
    }

    [Fact]
    public void Differential_registration_keeps_common_keys_and_registers_new_keys_before_releasing_old_ones()
    {
        var operations = new List<string>(); ActionHotkeyChord a = Chord(), b = Chord("Ctrl+Alt+F8"), c = Chord("Ctrl+Alt+F7");
        var bindings = new ActionHotkeyBindings((id, key) => { operations.Add("+" + key.Key); return true; }, id => { operations.Add("-" + id); return true; });
        bindings.Update([a, b]); int slot = bindings.Registered.Single(p => p.Value == b).Key, removed = bindings.Registered.Single(p => p.Value == a).Key;
        operations.Clear(); bindings.Update([b, c]);
        Assert.Equal(new[] { "+" + c.Key, "-" + removed }, operations); Assert.Equal(b, bindings.Resolve(slot, Message(b)));
        operations.Clear(); bindings.Update([b, c]); Assert.Empty(operations);
    }

    [Fact]
    public void Failed_registration_retries_without_losing_other_keys_and_failed_release_is_visible_but_cannot_dispatch()
    {
        bool allowRegister = false, allowRelease = false; var a = Chord();
        var bindings = new ActionHotkeyBindings((_, _) => allowRegister, _ => allowRelease);
        bindings.Update([a]); Assert.Empty(bindings.Registered); Assert.True(bindings.Failures[a]);
        allowRegister = true; bindings.ApplyRegistrations(); Assert.Empty(bindings.Failures); int slot = Assert.Single(bindings.Registered).Key;
        bindings.Update([]); Assert.False(bindings.Failures[a]); Assert.Single(bindings.Registered); Assert.Null(bindings.Resolve(slot, Message(a)));
        allowRelease = true; bindings.ApplyRegistrations(); Assert.Empty(bindings.Registered); Assert.Empty(bindings.Failures);
    }

    [Fact]
    public void Reused_slots_reject_a_queued_message_for_a_different_chord_and_many_edits_do_not_exhaust_slots()
    {
        var bindings = new ActionHotkeyBindings((_, _) => true, _ => true, first: 10, limit: 12);
        var old = Chord(); bindings.Update([old]); int slot = Assert.Single(bindings.Registered).Key;
        bindings.Update([]); var current = Chord("Ctrl+Alt+F8"); bindings.Update([current]);
        Assert.Equal(slot, Assert.Single(bindings.Registered).Key); Assert.Null(bindings.Resolve(slot, Message(old)));
        Assert.Equal(current, bindings.Resolve(slot, Message(current)));
        for (int i = 0; i < 5000; i++) { bindings.Update([]); bindings.Update([new(2, (uint)(65 + i % 20))]); Assert.Single(bindings.Registered); Assert.Empty(bindings.Failures); }
        bindings.ForgetWindow(); Assert.Empty(bindings.Registered);
    }
}
