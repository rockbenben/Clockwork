using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionDataEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static StackPanel Parameters(Window window) => Field<StackPanel>(window, "ParameterPanel");
    private static ComboBox Pick(Window window, string tag) => Parameters(window).Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
    private static TextBox Value(Window window, string tag) => Parameters(window).Children.OfType<TextBox>().Single(c => Equals(c.Tag, tag));
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static void Drive(Window window, Action script)
    {
        Exception? error = null; window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
        window.Dispatcher.BeginInvoke(() => { try { script(); } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        var result = window.ShowDialog(); Assert.Null(error); Assert.True(result);
    }

    [Fact]
    public void Method_controls_enforce_dictionary_variables_and_preserve_an_isolated_draft()
    {
        host.Invoke(() =>
        {
            var step = ActionModules.Create(ActionDataModules.DictionaryKey); step.Inputs["dict"].Variable = "dict";
            var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "dict", Type = ActionValueType.Dictionary }, new() { Name = "text" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] });
            editor.FlowDirection = System.Windows.FlowDirection.RightToLeft;
            Drive(editor, () =>
            {
                Assert.Equal(11, Pick(editor, "select:type").Items.Count);
                Assert.True(Value(editor, "value").AcceptsReturn);
                var sources = Pick(editor, "dict").Items.Cast<object>().Select(v => v.GetType().GetProperty("Key")!.GetValue(v)).ToList();
                Assert.Equal(new object?[] { "dict" }, sources); Assert.Equal(Visibility.Collapsed, Value(editor, "dict").Visibility);
                Assert.DoesNotContain(Parameters(editor).Children.OfType<ComboBox>(), c => Equals(c.Tag, "value") && Equals(c.SelectedValue, "text"));
                Pick(editor, "select:type").SelectedValue = "get"; Value(editor, "key").Text = "a"; Pick(editor, "value").SelectedValue = "text";
                Assert.Contains(Parameters(editor).Children.OfType<TextBox>(), b => Equals(b.Tag, "returnEmptyIfKeyNotExist"));
                Pick(editor, "select:type").SelectedValue = "queryStringToDict";
                Assert.DoesNotContain(Parameters(editor).Children.OfType<TextBox>(), b => Equals(b.Tag, "dict") || Equals(b.Tag, "key"));
                Value(editor, "queryString").Text = "$= \"a=b\""; Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value(editor, "queryString").FlowDirection);
                Pick(editor, "select:type").SelectedValue = "clear";
                Assert.DoesNotContain(Parameters(editor).Children.OfType<ComboBox>(), b => Equals(b.Tag, "value"));
                Assert.Equal("text", editor.Program.Steps[0].Outputs["value"]);
                Pick(editor, "select:type").SelectedValue = "setOriginValue"; Value(editor, "key").Text = "a"; Value(editor, "value").Text = "b";
                Invoke(editor, "SaveProgram");
            });
            Assert.Equal("", step.Inputs["key"].Value); Assert.Equal("b", editor.Program.Steps[0].Inputs["value"].Value);
        });
    }

    [Fact]
    public void New_steps_save_reload_and_execute_dictionary_data_flow()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-dict-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "dict", Type = ActionValueType.Dictionary }, new() { Name = "url" }] });
                Drive(editor, () =>
                {
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionDataModules.DictionaryKey); Invoke(editor, "AddStep");
                    Pick(editor, "select:type").SelectedValue = "queryStringToDict"; Value(editor, "queryString").Text = "url=https%3A%2F%2Fexample.com%2Fdata"; Pick(editor, "value").SelectedValue = "dict";
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionDataModules.DictionaryKey); Invoke(editor, "AddStep");
                    Pick(editor, "select:type").SelectedValue = "get"; Pick(editor, "dict").SelectedValue = "dict"; Value(editor, "key").Text = "url"; Pick(editor, "value").SelectedValue = "url";
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == "sys:openUrl"); Invoke(editor, "AddStep"); Pick(editor, "url").SelectedValue = "url";
                    Invoke(editor, "SaveProgram");
                });
                var action = new ActionDefinition { Name = "dictionary", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); store.Save(new() { Actions = [action] });
                var restored = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var opened = new List<string>();
                var result = new ActionRuntime().Run(restored.Resolve(action.Id), new() { OpenUrl = opened.Add }, restored);
                Assert.True(result.Completed); Assert.Equal("https://example.com/data", Assert.Single(opened)); Assert.IsType<Dictionary<string, object>>(result.Variables["dict"]);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Assignment_editor_supports_multiline_input_all_receivers_and_isolated_drafts()
    {
        host.Invoke(() =>
        {
            var step = ActionModules.Create(ActionAssignment.Key); step.Inputs["input"].Value = "original";
            var program = new ActionProgram { Variables = [new() { Name = "items", Type = ActionValueType.List }, new() { Name = "text" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] };
            var editor = new ActionProgramWindow(program); editor.FlowDirection = System.Windows.FlowDirection.RightToLeft;
            Drive(editor, () =>
            {
                Assert.True(Value(editor, "input").AcceptsReturn);
                var receivers = Pick(editor, "output").Items.Cast<object>().Select(v => v.GetType().GetProperty("Key")!.GetValue(v)).ToList();
                Assert.Contains("items", receivers); Assert.Contains("text", receivers); Assert.Contains("ok", receivers);
                Value(editor, "input").Text = "$= new[] { \"one\", \"two\" }"; Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value(editor, "input").FlowDirection);
                Value(editor, "input").Text = "one\ntwo"; Assert.Equal(System.Windows.FlowDirection.RightToLeft, Value(editor, "input").FlowDirection);
                Pick(editor, "output").SelectedValue = "items"; Pick(editor, "isSuccess").SelectedValue = "ok";
                Invoke(editor, "SaveProgram");
            });
            Assert.Equal("original", step.Inputs["input"].Value);
            var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => Assert.Fail("pure editor test") }); Assert.True(result.Completed);
            Assert.Equal(new object[] { "one", "two" }, (IReadOnlyList<object>)result.Variables["items"]); Assert.Equal(true, result.Variables["ok"]);
        });
    }

    [Fact]
    public void Multiline_defaults_edit_in_a_bounded_cell_and_each_accepts_fixed_multiline_lists()
    {
        host.Invoke(() =>
        {
            var each = ActionModules.Create("sys:each"); var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "items", Type = ActionValueType.List }], Steps = [each] });
            Drive(editor, () =>
            {
                Assert.True(Value(editor, "input").AcceptsReturn); Value(editor, "input").Text = "one\ntwo";
                Field<System.Windows.Controls.TabControl>(editor, "ProgramTabs").SelectedIndex = 1;
                var grid = Field<System.Windows.Controls.DataGrid>(editor, "VariablesGrid");
                var column = Field<DataGridTextColumn>(editor, "VariableDefaultColumn"); grid.UpdateLayout();
                grid.SelectedIndex = 0; grid.CurrentCell = new DataGridCellInfo(grid.Items[0], column); Assert.True(grid.BeginEdit()); grid.UpdateLayout();
                var input = Assert.IsType<TextBox>(column.GetCellContent(grid.Items[0])); Assert.True(input.AcceptsReturn); Assert.Equal(120, input.MaxHeight);
                input.Text = string.Join("\n", Enumerable.Repeat("line", 40)); grid.UpdateLayout(); Assert.True(input.ActualHeight > 40 && input.ActualHeight <= 120);
                var scroll = Assert.IsAssignableFrom<System.Windows.Controls.ScrollViewer>(input.Template.FindName("PART_ContentHost", input));
                Assert.True(scroll.ScrollableHeight > 0); scroll.ScrollToBottom(); grid.UpdateLayout(); Assert.True(scroll.VerticalOffset > 0);
                Invoke(editor, "SaveProgram");
            });
            Assert.Equal(40, ((IReadOnlyList<object>)ActionParameters.InitialValue(editor.Program.Variables[0])).Count);
            var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => Assert.Fail("pure editor test") }); Assert.True(result.Completed);
        });
    }

    [Fact]
    public void Assignment_copies_survive_editor_save_reload_before_later_mutations()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-assign-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "original", Type = ActionValueType.Dictionary, DefaultValue = "a:old" }, new() { Name = "copy", Type = ActionValueType.Dictionary }] });
                Drive(editor, () =>
                {
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionAssignment.Key); Invoke(editor, "AddStep");
                    Pick(editor, "input").SelectedValue = "original"; Pick(editor, "output").SelectedValue = "copy";
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionDataModules.DictionaryKey); Invoke(editor, "AddStep");
                    Pick(editor, "dict").SelectedValue = "copy"; Value(editor, "key").Text = "a"; Value(editor, "value").Text = "changed";
                    Invoke(editor, "SaveProgram");
                });
                var action = new ActionDefinition { Name = "assignment copy", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); store.Save(new() { Actions = [action] });
                var document = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(document.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("pure editor test") }, document);
                Assert.True(result.Completed); Assert.Equal("old", ((Dictionary<string, object>)result.Variables["original"])["a"]); Assert.Equal("changed", ((Dictionary<string, object>)result.Variables["copy"])["a"]);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Clipboard_format_switches_show_only_applicable_fields_and_remove_inactive_html_bindings()
    {
        host.Invoke(() =>
        {
            var step = ActionModules.Create(ActionClipboardText.Key); step.Inputs["format"].Value = "Html"; step.Outputs["cleanHtml"] = "fragment";
            var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "fragment" }, new() { Name = "format", DefaultValue = "Html" }, new() { Name = "age", Type = ActionValueType.Integer }], Steps = [step] });
            editor.FlowDirection = System.Windows.FlowDirection.RightToLeft;
            Drive(editor, () =>
            {
                Assert.Equal(5, Pick(editor, "select:format").Items.Count); Assert.Contains(Parameters(editor).Children.OfType<ComboBox>(), c => Equals(c.Tag, "cleanHtml"));
                Assert.DoesNotContain(Parameters(editor).Children.OfType<TextBox>(), t => Equals(t.Tag, "encoding"));
                Pick(editor, "select:format").SelectedValue = "Custom"; Assert.Equal("fragment", editor.Program.Steps[0].Outputs["cleanHtml"]);
                Assert.Equal(7, Pick(editor, "select:encoding").Items.Count); Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value(editor, "customFormat").FlowDirection);
                Value(editor, "customFormat").Text = "Example.Text"; Value(editor, "waitMs").Text = "0";
                Pick(editor, "format").SelectedValue = "format"; Assert.Contains(Parameters(editor).Children.OfType<ComboBox>(), c => Equals(c.Tag, "htmlDoc"));
                Assert.Contains(Parameters(editor).Children.OfType<TextBox>(), t => Equals(t.Tag, "customFormat"));
                Invoke(editor, "SaveProgram");
            });
            Assert.Equal("Html", step.Inputs["format"].Value); Assert.Equal("format", editor.Program.Steps[0].Inputs["format"].Variable);
        });
    }

    [Fact]
    public void Clipboard_step_add_save_reload_runs_through_the_real_runtime_with_an_isolated_reader()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-clipboard-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "text" }, new() { Name = "age", Type = ActionValueType.Integer }, new() { Name = "ok", Type = ActionValueType.Boolean }] });
                Drive(editor, () =>
                {
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionClipboardText.Key); Invoke(editor, "AddStep");
                    Value(editor, "waitMs").Text = "0"; Pick(editor, "output").SelectedValue = "text"; Pick(editor, "elapsedMs").SelectedValue = "age"; Pick(editor, "isSuccess").SelectedValue = "ok";
                    Invoke(editor, "SaveProgram");
                });
                var action = new ActionDefinition { Name = "clipboard read", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); store.Save(new() { Actions = [action] });
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(library.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("pure editor test"),
                    ReadClipboard = (request, _) => { Assert.Equal("UnicodeText", request.Format); return new(System.Text.Encoding.Unicode.GetBytes("saved\nreader"), 17); } }, library);
                Assert.True(result.Completed); Assert.Equal("saved\nreader", result.Variables["text"]); Assert.Equal(17L, result.Variables["age"]); Assert.Equal(true, result.Variables["ok"]);
            });
        }
        finally { Directory.Delete(directory, true); }
    }
    [Fact]
    public void Wait_modes_reconcile_outputs_and_keep_dynamic_parameters_in_the_saved_draft()
    {
        host.Invoke(() =>
        {
            var step = ActionModules.Create(ActionWaitWindow.Key);
            var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "mode", DefaultValue = "check" }, new() { Name = "closed", Type = ActionValueType.Boolean }, new() { Name = "selected" }], Steps = [step] });
            Drive(editor, () =>
            {
                Assert.Equal(6, Pick(editor, "select:mode").Items.Count);
                Assert.Equal(12, Pick(editor, "select:winLocation").Items.Count);
                Assert.Equal(3, Pick(editor, "select:activateMode").Items.Count);
                Assert.DoesNotContain(Parameters(editor).Children.OfType<ComboBox>(), c => Equals(c.Tag, "isClosed"));
                Pick(editor, "select:mode").SelectedValue = "check";
                Assert.DoesNotContain(Parameters(editor).Children.OfType<TextBox>(), t => Equals(t.Tag, "title"));
                Pick(editor, "isClosed").SelectedValue = "closed"; Pick(editor, "selectedOperation").SelectedValue = "selected";
                Pick(editor, "select:mode").SelectedValue = "show";
                Assert.Equal(2, editor.Program.Steps[0].Outputs.Count);
                Pick(editor, "mode").SelectedValue = "mode";
                Assert.Contains(Parameters(editor).Children.OfType<TextBox>(), t => Equals(t.Tag, "help"));
                Pick(editor, "isClosed").SelectedValue = "closed"; Pick(editor, "selectedOperation").SelectedValue = "selected";
                Invoke(editor, "SaveProgram");
            });
            var copy = ConfigStore.DeepClone(editor.Program);
            var result = ActionFlowRunner.Run(copy, new() { OpenUrl = _ => Assert.Fail("pure mode test") });
            Assert.True(result.Completed); Assert.Equal(true, result.Variables["closed"]); Assert.Equal("", result.Variables["selected"]);
            Assert.Equal("show", step.Inputs["mode"].Value);
        });
    }

    [Fact]
    public void Clipboard_write_modes_filter_variable_sources_and_survive_save_reload()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-write-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var step = ActionModules.Create(ActionClipboardWrite.Key); step.Inputs["type"].Value = "html";
                var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "image", Type = ActionValueType.Image }, new() { Name = "text", DefaultValue = "text" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] });
                Drive(editor, () =>
                {
                    Assert.Equal(9, Pick(editor, "select:type").Items.Count);
                    Value(editor, "html").Text = "<b>saved</b>"; Value(editor, "text").Text = "saved";
                    Pick(editor, "select:type").SelectedValue = "image";
                    Assert.DoesNotContain(Parameters(editor).Children.OfType<TextBox>(), t => Equals(t.Tag, "text"));
                    Assert.Single(Pick(editor, "imageVar").Items.Cast<object>()); Pick(editor, "imageVar").SelectedValue = "image";
                    Assert.Equal("image", Pick(editor, "imageVar").SelectedValue);
                    Pick(editor, "select:type").SelectedValue = "auto"; Assert.Equal(3, Pick(editor, "input").Items.Count); Pick(editor, "input").SelectedValue = "text";
                    Pick(editor, "select:type").SelectedValue = "html"; Pick(editor, "isSuccess").SelectedValue = "ok";
                    Invoke(editor, "SaveProgram");
                });
                var action = new ActionDefinition { Name = "write", Content = editor.Program }; var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                store.Save(new() { Actions = [action] }); var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                ActionClipboardWriteRequest? written = null;
                var result = new ActionRuntime().Run(library.Resolve(action.Id), new() { OpenUrl = _ => Assert.Fail("pure editor test"), WriteClipboard = (request, _) => written = request }, library);
                Assert.True(result.Completed); Assert.Equal("<b>saved</b>", written!.Html); Assert.Equal("saved", written.Text); Assert.Equal(true, result.Variables["ok"]);
                Assert.Equal("html", step.Inputs["type"].Value);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

}
