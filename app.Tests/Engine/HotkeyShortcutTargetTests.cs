using System.IO;
using Clockwork.Core;
using Clockwork.Engine;

namespace Clockwork.Tests.Engine;

public class HotkeyShortcutTargetTests
{
    [Fact]
    public void Cyclic_file_URLs_fail_without_rewriting_the_binding()
    {
        var root = Directory.CreateTempSubdirectory("cw-circular-link-");
        try
        {
            string path = Path.Combine(root.FullName, "loop.url");
            File.WriteAllText(path, "[InternetShortcut]\nURL=" + new Uri(path).AbsoluteUri);
            var body = new ActionDefinition { Name = "Loop", Content = new UrlOperation { Url = new Uri(path).AbsoluteUri } };
            Assert.Throws<InvalidDataException>(() => HotkeyShortcutTargets.Normalize(body));
            Assert.Equal(new Uri(path).AbsoluteUri, Assert.IsType<UrlOperation>(body.Content).Url);
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public void Import_keeps_final_targets_arguments_and_existing_global_overrides_after_reopening()
    {
        var root = Directory.CreateTempSubdirectory("cw-function-keys-");
        try
        {
            var folder = root.CreateSubdirectory("F2");
            var store = new StartupShortcutStore(folder.FullName);
            string exe = Path.Combine(root.FullName, "test.exe");
            File.WriteAllText(exe, "");
            store.Write("1", new(exe, "--profile work", root.FullName));
            void Url(string name, string address) => File.WriteAllText(Path.Combine(folder.FullName, name + ".url"),
                "[InternetShortcut]\r\nURL=" + address);
            Url("1", "https://ignored.example/");
            Url("W", "https://example.org/work?q=a%20b");
            Url("X", "https://ignored.example/");
            Url("B", "invalid");
            store.Write("A", new(Path.Combine(folder.FullName, "W.url"), "", ""));
            var shared = new ActionDefinition { Name = "existing", Content = new OpenFileOperation { Target = Path.Combine(folder.FullName, "W.url") } };
            var draft = new ActionLibraryDocument { Actions = [shared], HotkeyTriggers = [new() { Hotkey = "F2+X", ActionId = shared.Id }] };
            var errors = new List<string>();
            HotkeyShortcutTargets.Import(draft, root.FullName, errors.Add);
            Assert.Single(errors);
            draft.Validate();
            var bindings = draft.HotkeyTriggers.ToDictionary(rule => rule.Hotkey);
            Assert.Equal(5, bindings.Count);
            var app = Assert.IsType<StartProgramOperation>(bindings["F2+1"].Snapshot?.Content);
            Assert.Equal(exe, app.Target);
            Assert.Equal("--profile work", app.Arguments);
            Assert.Equal(root.FullName, app.WorkingDirectory);
            foreach (string chord in new[] { "F2+W", "F2+A", "F2+X" })
                Assert.Equal("https://example.org/work?q=a%20b", Assert.IsType<UrlOperation>(bindings[chord].Resolve(draft).Content).Url);
            Assert.Null(bindings["F2+X"].Snapshot);
            Assert.Equal(folder.FullName, Assert.IsType<OpenFolderOperation>(bindings["F2+Enter"].Snapshot?.Content).Target);
            draft.HotkeyTriggers.Remove(bindings["F2+1"]);
            bindings["F2+W"].Hotkey = "F3+W";
            var library = new ActionLibrary(Path.Combine(root.FullName, ActionLibrary.FileName));
            library.Save(draft);
            var reopened = library.Document;
            Url("B", "https://fixed.example/");
            HotkeyShortcutTargets.Import(reopened, root.FullName, message => Assert.Fail(message));
            Assert.DoesNotContain(reopened.HotkeyTriggers, rule => rule.Hotkey is "F2+1" or "F2+W");
            Assert.Contains(reopened.HotkeyTriggers, rule => rule.Hotkey == "F2+B");
            Assert.False(FunctionKeyShortcuts.Read(root.FullName, imported: reopened.ImportedFunctionKeys).Any);
        }
        finally { root.Delete(true); }
    }
}
