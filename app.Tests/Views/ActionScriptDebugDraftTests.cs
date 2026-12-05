using System.IO;
using System.Reflection;
using Clockwork.Core;
using Clockwork.Views;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionScriptDebugDraftTests(WpfHost host)
{
    [Theory] [InlineData(false)] [InlineData(true)]
    public async Task Existing_editor_and_library_draft_runners_forward_the_actual_source_debug_session(bool library)
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-debug-draft-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        const string source = "int Main()\n{\n int value = 2;\n return value + 1;\n}";
        var action = new ActionDefinition { Id = "draft-debug", Name = "draft debug", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } }; var document = new ActionLibraryDocument { Actions = [action] };
        System.Windows.Window? window = null; ActionScriptRunner? runner = null; using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(4, true); int pauses = 0; ActionScriptDebugPause? observed = null;
        session.Changed += () => { if (session.State.Pause is { } pause) { observed = pause; pauses++; session.Resume(ActionDebugCommand.Continue); } };
        Task<ActionFlowResult>? running = null;
        try
        {
            host.Invoke(() =>
            {
                if (library)
                {
                    var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); store.Save(document);
                    window = new ActionLibraryWindow(store, _ => { }, _ => null);
                    runner = (ActionScriptRunner)typeof(ActionLibraryWindow).GetField("_runScript", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                }
                else
                {
                    window = new ActionScriptWindow(action, document);
                    runner = (ActionScriptRunner)typeof(ActionScriptWindow).GetField("_runner", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
                }
                window.ShowActivated = false; window.WindowStartupLocation = System.Windows.WindowStartupLocation.Manual; window.Left = -32000;
                running = runner(action, document, new(() => false, Debug: session));
            });
            var result = await running!.WaitAsync(TimeSpan.FromSeconds(12)); Assert.True(result.Completed, result.Failure?.Error); Assert.Equal(3, result.ReturnValue); Assert.Equal(1, pauses); Assert.NotNull(observed); Assert.Equal("2", Assert.Single(observed.Variables, item => item.Name == "value").Value?.Preview); Assert.Equal(ActionDebugStatus.Completed, session.State.Status);
        }
        finally
        {
            session.Stop(); if (running != null) await running.WaitAsync(TimeSpan.FromSeconds(12));
            host.Invoke(() => window?.Close()); foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory);
        }
    }
}
