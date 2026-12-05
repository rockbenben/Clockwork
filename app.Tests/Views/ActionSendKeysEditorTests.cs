using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Tests.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;
using Panel = System.Windows.Controls.Panel;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionSendKeysEditorTests(WpfHost host)
{
    [Fact]
    public void Sequence_editor_keeps_technical_direction_and_saves_variable_binding_through_library_reload()
    {
        string folder = Path.Combine(Path.GetTempPath(), "cw-sendkeys-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(folder);
        try { host.Invoke(() => {
            var step = ActionSendKeysTests.Step("^c"); var program = new ActionProgram { Variables = [new() { Name = "sequence", DefaultValue = "^(kc){LEFT 2}" }], Steps = [step] };
            var window = new ActionProgramWindow(program) { FlowDirection = System.Windows.FlowDirection.RightToLeft, ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 }; Exception? error = null;
            window.Dispatcher.BeginInvoke(() => { try {
                var panel = (Panel)window.FindName("ParameterPanel"); var value = panel.Children.OfType<TextBox>().Single(b => Equals(b.Tag, "keys"));
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, value.FlowDirection); Assert.True(value.AcceptsReturn);
                panel.Children.OfType<ComboBox>().Single(b => Equals(b.Tag, "keys")).SelectedValue = "sequence";
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(error);
            var library = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "send keys", Content = window.Program }; library.Save(new() { Actions = [action] });
            var saved = new ActionLibrary(Path.Combine(folder, ActionLibrary.FileName)).Document; var calls = new List<string>();
            Assert.True(new ActionRuntime().Run(saved.Resolve(action.Id), ActionSendKeysTests.Host((keys, _) => calls.Add(keys)), saved).Completed);
            Assert.Equal(new[] { "^(kc){LEFT 2}" }, calls);
        }); } finally { Directory.Delete(folder, true); }
    }

    [Theory] [MemberData(nameof(ActionSendKeysTests.Valid), MemberType = typeof(ActionSendKeysTests))]
    public void Supported_syntax_also_parses_with_the_installed_NET_SendKeys_without_sending_events(string keys)
        => CompareParser(keys, true);
    public static IEnumerable<TheoryDataRow<string>> InvalidGrammar => ActionSendKeysTests.Invalid.Where(row => !row.Data.Contains('\0') && !row.Data.Any(char.IsSurrogate));
    [Theory] [MemberData(nameof(InvalidGrammar))]
    public void Invalid_grammar_also_fails_the_installed_NET_parser(string keys) => CompareParser(keys, false);
    private void CompareParser(string keys, bool valid) => host.Invoke(() => {
        // Only ParseKeys is invoked: it reads the keyboard layout and queues events, never sends them or installs a hook.
        var type = typeof(System.Windows.Forms.SendKeys); const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var parse = type.GetMethod("ParseKeys", flags)!; var queue = type.GetField("s_events", flags)!.GetValue(null)!;
        var clear = queue.GetType().GetMethod("Clear")!;
        try {
            clear.Invoke(queue, null); var target = Activator.CreateInstance(parse.GetParameters()[1].ParameterType);
            var error = Record.Exception(() => parse.Invoke(null, [keys, target]));
            if (valid) Assert.Null(error); else Assert.IsType<TargetInvocationException>(error);
        } finally { clear.Invoke(queue, null); }
    });
}
