using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using ComboBox = System.Windows.Controls.ComboBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionTextEditorTests(WpfHost host)
{
    private static T Field<T>(Window window, string name) => (T)window.FindName(name);
    private static void Invoke(Window window, string method) => window.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
    private static StackPanel Parameters(Window window) => Field<StackPanel>(window, "ParameterPanel");
    private static ComboBox Pick(Window window, string tag) => Parameters(window).Children.OfType<ComboBox>().Single(c => Equals(c.Tag, tag));
    private static TextBox Value(Window window, string tag) => Parameters(window).Children.OfType<TextBox>().Single(c => Equals(c.Tag, tag));
    private static void Drive(Window window, Action script)
    {
        Exception? error = null; window.ShowActivated = false; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = -10000;
        window.Dispatcher.BeginInvoke(() => { try { script(); } catch (Exception ex) { error = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
        var result = window.ShowDialog(); Assert.Null(error); Assert.True(result);
    }

    [Fact]
    public void Regex_mode_changes_filter_output_types_and_remove_incompatible_or_inactive_bindings()
    {
        host.Invoke(() =>
        {
            var regex = ActionModules.Create("sys:regexExtract"); regex.Inputs["data"].Value = "a1 b2"; regex.Inputs["pattern"].Value = "([a-z])(\\d)";
            regex.Outputs["match1"] = "text"; regex.Outputs["matchesCollection"] = "raw";
            var program = new ActionProgram { Variables = [new() { Name = "text" }, new() { Name = "items", Type = ActionValueType.List },
                new() { Name = "raw", Type = ActionValueType.Any }], Steps = [regex] };
            var editor = new ActionProgramWindow(program);
            Drive(editor, () =>
            {
                Assert.Contains("text", Pick(editor, "match1").Items.Cast<object>().Select(i => i.GetType().GetProperty("Key")!.GetValue(i)));
                Pick(editor, "select:getGroup").SelectedValue = "2";
                Assert.Equal("text", editor.Program.Steps[0].Outputs["match1"]);
                var choices = Pick(editor, "match1").Items.Cast<object>().Select(i => i.GetType().GetProperty("Key")!.GetValue(i)).ToList();
                Assert.Contains("items", choices); Assert.DoesNotContain("text", choices);
                Pick(editor, "match1").SelectedValue = "items";
                Pick(editor, "select:getGroup").SelectedValue = "1";
                Assert.Equal("items", editor.Program.Steps[0].Outputs["match1"]); Assert.True(editor.Program.Steps[0].Outputs.ContainsKey("matchesCollection"));
                Assert.DoesNotContain(Parameters(editor).Children.OfType<ComboBox>(), c => Equals(c.Tag, "matchesCollection"));
                Pick(editor, "match1").SelectedValue = "text"; Pick(editor, "matchObj").SelectedValue = "raw";
                Invoke(editor, "SaveProgram");
            });
            Assert.Equal("0", regex.Inputs["getGroup"].Value); Assert.Equal("raw", regex.Outputs["matchesCollection"]);
            Assert.False(editor.Program.Steps[0].Outputs.ContainsKey("matchesCollection"));
            var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => { } });
            Assert.True(result.Completed); Assert.Equal("a", result.Variables["text"]); Assert.IsType<Match>(result.Variables["raw"]);
        });
    }

    [Fact]
    public void Replacement_control_fields_keep_only_applicable_inputs_visible_and_save_batch_data_literally()
    {
        host.Invoke(() =>
        {
            var replace = ActionModules.Create("sys:strReplace"); replace.Inputs["input"].Value = "a b"; replace.Inputs["old"].Value = "a";
            replace.Outputs["output"] = "text";
            var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "text" }, new() { Name = "regex", Type = ActionValueType.Boolean }], Steps = [replace] });
            Drive(editor, () =>
            {
                Assert.Equal("false", Value(editor, "replaceEscapes").Text);
                Assert.DoesNotContain(Parameters(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, "batchReplaceData") || Equals(box.Tag, "ignoreCase"));
                Pick(editor, "useRegex").SelectedValue = "regex";
                Assert.Contains(Parameters(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, "ignoreCase"));
                Pick(editor, "useRegex").SelectedValue = "";
                Pick(editor, "select:type").SelectedValue = "batch";
                Assert.DoesNotContain(Parameters(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, "old") || Equals(box.Tag, "new"));
                Value(editor, "batchReplaceData").Text = "a|A\nb|||B|B";
                Invoke(editor, "SaveProgram");
            });
            var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => { } });
            Assert.True(result.Completed); Assert.Equal("A B|B", result.Variables["text"]); Assert.Equal("single", replace.Inputs["type"].Value);
        });
    }

    [Fact]
    public void New_split_and_join_steps_bind_real_list_values_and_survive_library_save_reload()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-text-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "items", Type = ActionValueType.List }, new() { Name = "text" }] });
                Drive(editor, () =>
                {
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == "sys:splitString"); Invoke(editor, "AddStep");
                    Value(editor, "data").Text = "a,b"; Pick(editor, "output").SelectedValue = "items";
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == "sys:joinList"); Invoke(editor, "AddStep");
                    Pick(editor, "list").SelectedValue = "items"; Value(editor, "separator").Text = ""; Pick(editor, "output").SelectedValue = "text";
                    Invoke(editor, "SaveProgram");
                });
                var action = new ActionDefinition { Name = "Split join", Content = editor.Program }; var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName));
                library.Save(new() { Actions = [action] }); var restored = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var result = new ActionRuntime().Run(restored.Resolve(action.Id), new() { OpenUrl = _ => { } }, restored);
                Assert.True(result.Completed); Assert.Equal("ab", result.Variables["text"]); Assert.Equal(new object[] { "a", "b" }, (IReadOnlyList<object>)result.Variables["items"]);
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void String_processing_choices_show_only_active_fields_and_save_an_isolated_draft()
    {
        host.Invoke(() =>
        {
            var step = ActionModules.Create(ActionStringProcess.Key); step.Inputs["method"].Value = "toUpper";
            step.Inputs["data"].Value = "abc"; step.Outputs["output"] = "text";
            var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "text" },
                new() { Name = "width", Type = ActionValueType.Number, DefaultValue = "5" }, new() { Name = "method", DefaultValue = "padLeft" }], Steps = [step] });
            editor.FlowDirection = System.Windows.FlowDirection.RightToLeft;
            Drive(editor, () =>
            {
                Assert.Equal(39, Pick(editor, "select:method").Items.Count);
                Assert.Equal(System.Windows.FlowDirection.RightToLeft, Value(editor, "data").FlowDirection);
                Value(editor, "data").Text = "$= \"abc\"";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value(editor, "data").FlowDirection);
                Value(editor, "data").Text = "abc";
                Assert.Equal(System.Windows.FlowDirection.RightToLeft, Value(editor, "data").FlowDirection);
                Assert.DoesNotContain(Parameters(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, "srcEncoding") || Equals(box.Tag, "start"));
                Pick(editor, "select:method").SelectedValue = "substring";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value(editor, "start").FlowDirection);
                Value(editor, "start").Text = "-2"; Value(editor, "length").Text = "0";
                Assert.DoesNotContain(Parameters(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, "totalWidth"));
                Pick(editor, "select:method").SelectedValue = "convertEncoding";
                Assert.Equal(System.Windows.FlowDirection.LeftToRight, Value(editor, "srcEncoding").FlowDirection);
                Assert.Equal("utf-8", Value(editor, "srcEncoding").Text); Assert.Equal("gbk", Value(editor, "dstEncoding").Text);
                Pick(editor, "method").SelectedValue = "method";
                Assert.Contains(Parameters(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, "start"));
                Assert.Contains(Parameters(editor).Children.OfType<TextBox>(), box => Equals(box.Tag, "paddingChar"));
                Pick(editor, "totalWidth").SelectedValue = "width"; Value(editor, "paddingChar").Text = "*";
                Invoke(editor, "SaveProgram");
            });
            Assert.Equal("toUpper", step.Inputs["method"].Value); Assert.Equal(" ", step.Inputs["paddingChar"].Value);
            var result = ActionFlowRunner.Run(editor.Program, new() { OpenUrl = _ => { } });
            Assert.True(result.Completed); Assert.Equal("**abc", result.Variables["text"]);
        });
    }

    [Fact]
    public void New_string_processing_step_saves_reloads_and_drives_real_flow_control()
    {
        var directory = Path.Combine(Path.GetTempPath(), "cw-process-editor-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var read = ActionModules.Create("sys:getSelectedText"); read.Outputs["output"] = "text";
                var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "text" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [read] });
                Drive(editor, () =>
                {
                    Field<System.Windows.Controls.ListBox>(editor, "ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All, m => m.Key == ActionStringProcess.Key); Invoke(editor, "AddStep");
                    Pick(editor, "select:method").SelectedValue = "urlDecode"; Pick(editor, "data").SelectedValue = "text";
                    Value(editor, "srcEncoding").Text = "gbk"; Pick(editor, "output").SelectedValue = "text"; Pick(editor, "isSuccess").SelectedValue = "ok";
                    Invoke(editor, "SaveProgram");
                });
                var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Variable = "ok";
                var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/search?q={text}"; branch.Then.Add(open); editor.Program.Steps.Add(branch);
                var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); var action = new ActionDefinition { Name = "Decode selection", Content = editor.Program };
                library.Save(new() { Actions = [action] }); var restored = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document;
                var opened = new List<string>(); var result = new ActionRuntime().Run(restored.Resolve(action.Id), new() { OpenUrl = opened.Add, ReadSelectedText = (_, _) => new(true, "%D6%D0%CE%C4+%2B") }, restored);
                Assert.True(result.Completed); Assert.Equal("中文 +", result.Variables["text"]); Assert.Equal("https://example.com/search?q=中文 +", Assert.Single(opened));
            });
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Integer_and_date_types_are_available_and_formatting_preserves_them_in_the_saved_draft()
    {
        host.Invoke(() =>
        {
            var original = new ActionProgram { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "7" },
                new() { Name = "date", Type = ActionValueType.DateTime, DefaultValue = "2031-02-03" }, new() { Name = "text" }] };
            var editor = new ActionProgramWindow(original);
            Drive(editor, () =>
            {
                var types = Field<DataGrid>(editor,"VariablesGrid").Columns.OfType<DataGridComboBoxColumn>().Single().ItemsSource.Cast<object>()
                    .Select(item => (ActionValueType)item.GetType().GetProperty("Key")!.GetValue(item)!).ToArray();
                Assert.Contains(ActionValueType.Integer, types); Assert.Contains(ActionValueType.DateTime, types);
                Field<System.Windows.Controls.ListBox>(editor,"ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All,m => m.Key == "sys:formatString"); Invoke(editor,"AddStep");
                Value(editor,"formatString").Text = "{0:D4} @ {1:yyyy-MM-dd}"; Pick(editor,"p0").SelectedValue = "n"; Pick(editor,"p1").SelectedValue = "date";
                Pick(editor,"output").SelectedValue = "text"; Invoke(editor,"SaveProgram");
            });
            Assert.Empty(original.Steps);
            var result = ActionFlowRunner.Run(editor.Program,new() { OpenUrl = _ => { } });
            Assert.True(result.Completed); Assert.Equal("0007 @ 2031-02-03",result.Variables["text"]);
        });
    }

    [Fact]
    public void Counter_shows_only_variable_sources_and_accepts_both_numeric_receiver_types()
    {
        host.Invoke(() =>
        {
            var step = ActionModules.Create("sys:textCounter");
            var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "text", DefaultValue = "中文" },
                new() { Name = "n", Type = ActionValueType.Integer }, new() { Name = "number", Type = ActionValueType.Number },
                new() { Name = "date", Type = ActionValueType.DateTime }], Steps = [step] });
            Drive(editor, () =>
            {
                var sources = Pick(editor,"content").Items.Cast<object>().Select(item => item.GetType().GetProperty("Key")!.GetValue(item)).ToArray();
                Assert.DoesNotContain("",sources); Assert.Contains("text",sources); Assert.Equal(Visibility.Collapsed,Value(editor,"content").Visibility);
                Pick(editor,"content").SelectedValue = "text";
                var targets = Pick(editor,"char").Items.Cast<object>().Select(item => item.GetType().GetProperty("Key")!.GetValue(item)).ToArray();
                Assert.Contains("n",targets); Assert.Contains("number",targets); Assert.DoesNotContain("date",targets);
                Pick(editor,"char").SelectedValue = "n"; Pick(editor,"cnChar").SelectedValue = "number"; Invoke(editor,"SaveProgram");
            });
            Assert.Equal("",step.Inputs["content"].Variable);
            var result = ActionFlowRunner.Run(editor.Program,new() { OpenUrl = _ => { } });
            Assert.True(result.Completed); Assert.Equal(2L,result.Variables["n"]); Assert.Equal(2d,result.Variables["number"]);
        });
    }

    [Fact]
    public void Selection_counts_formatting_and_integer_conditions_survive_library_save_reload()
    {
        var directory = Path.Combine(Path.GetTempPath(),"cw-typed-text-editor-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var read = ActionModules.Create("sys:getSelectedText"); read.Outputs["output"] = "input";
                var program = new ActionProgram { Variables = [new() { Name = "input" },new() { Name = "report" },
                    new() { Name = "date", Type = ActionValueType.DateTime, DefaultValue = "2031-02-03" }] , Steps = [read] };
                foreach (string name in new[] { "lines","chars","visible","han" }) program.Variables.Add(new() { Name = name,Type = ActionValueType.Integer });
                var editor = new ActionProgramWindow(program);
                Drive(editor, () =>
                {
                    Field<System.Windows.Controls.ListBox>(editor,"ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All,m => m.Key == "sys:textCounter"); Invoke(editor,"AddStep");
                    Pick(editor,"content").SelectedValue = "input";
                    foreach (var (port,variable) in new[] { ("line","lines"),("char","chars"),("visableChar","visible"),("cnChar","han") }) Pick(editor,port).SelectedValue = variable;
                    Field<System.Windows.Controls.ListBox>(editor,"ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All,m => m.Key == "sys:formatString"); Invoke(editor,"AddStep");
                    Value(editor,"formatString").Text = "{0:D}/{1:D}/{2:D}/{3:D}/{4:yyyy-MM-dd}";
                    var names = new[] { "lines","chars","visible","han","date" }; for (int i=0;i<names.Length;i++) Pick(editor,"p"+i).SelectedValue = names[i];
                    Pick(editor,"output").SelectedValue = "report"; Invoke(editor,"SaveProgram");
                });
                var branch = ActionModules.Create("sys:if"); branch.Inputs["condition"].Value = "$= {han} > 0";
                var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{report}"; branch.Then.Add(open); editor.Program.Steps.Add(branch);
                var library = new ActionLibrary(Path.Combine(directory,ActionLibrary.FileName)); var action = new ActionDefinition { Name = "Typed report",Content = editor.Program };
                library.Save(new() { Actions = [action] }); var restored = new ActionLibrary(Path.Combine(directory,ActionLibrary.FileName)).Document;
                var opened = new List<string>(); var result = new ActionRuntime().Run(restored.Resolve(action.Id),new() { OpenUrl = opened.Add,ReadSelectedText = (_, _) => new(true,"中文\nabc") },restored);
                Assert.True(result.Completed); Assert.Equal("https://example.com/2/6/5/2/2031-02-03",Assert.Single(opened));
            });
        }
        finally { Directory.Delete(directory,true); }
    }

    [Fact]
    public void Json_editor_preserves_date_text_five_paths_and_raw_root_with_readable_RTL_inputs()
    {
        host.Invoke(() =>
        {
            var step = ActionModules.Create(ActionJsonExtract.Key);
            var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "dateText" },new() { Name = "id",Type = ActionValueType.Integer },
                new() { Name = "root",Type = ActionValueType.Any }],Steps = [step] });
            editor.FlowDirection = System.Windows.FlowDirection.RightToLeft;
            Drive(editor, () =>
            {
                Assert.True(Value(editor,"data").AcceptsReturn); Assert.Equal(System.Windows.FlowDirection.LeftToRight,Value(editor,"data").FlowDirection);
                Value(editor,"data").Text = "{\n\"date\":\"2031-02-03T04:05:06Z\",\n\"obj\":{\"id\":7}\n}";
                Value(editor,"p0").Text = "date"; Value(editor,"p1").Text = "obj.id"; Value(editor,"dateAsString").Text = "true";
                for (int i=0;i<5;i++) { Assert.Equal(System.Windows.FlowDirection.LeftToRight,Value(editor,"p"+i).FlowDirection); Assert.NotNull(Pick(editor,"v"+i)); }
                Pick(editor,"v0").SelectedValue = "dateText"; Pick(editor,"v1").SelectedValue = "id"; Pick(editor,"rootToken").SelectedValue = "root";
                Invoke(editor,"SaveProgram");
            });
            Assert.Equal("",step.Inputs["data"].Value);
            var result = ActionFlowRunner.Run(editor.Program,new() { OpenUrl = _ => { } });
            Assert.True(result.Completed); Assert.Equal("2031-02-03T04:05:06Z",result.Variables["dateText"]); Assert.Equal(7L,result.Variables["id"]);
            Assert.IsType<Newtonsoft.Json.Linq.JObject>(result.Variables["root"]);
        });
    }

    [Fact]
    public void Saved_JSON_definition_reuses_raw_root_and_drives_list_items_after_reload()
    {
        var directory = Path.Combine(Path.GetTempPath(),"cw-json-editor-"+Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            host.Invoke(() =>
            {
                var read = ActionModules.Create("sys:getSelectedText"); read.Outputs["output"] = "json";
                var editor = new ActionProgramWindow(new() { Variables = [new() { Name = "json" },new() { Name = "root",Type = ActionValueType.Any },
                    new() { Name = "items",Type = ActionValueType.List },new() { Name = "item",Type = ActionValueType.Any }],Steps = [read] });
                Drive(editor, () =>
                {
                    Field<System.Windows.Controls.ListBox>(editor,"ModulePicker").SelectedIndex = Array.FindIndex(ActionModules.All,m => m.Key==ActionJsonExtract.Key); Invoke(editor,"AddStep");
                    Pick(editor,"data").SelectedValue = "json"; Pick(editor,"rootToken").SelectedValue = "root";
                    Invoke(editor,"AddStep"); Pick(editor,"data").SelectedValue = "root"; Value(editor,"p0").Text = "list:items[*]"; Pick(editor,"v0").SelectedValue = "items";
                    Invoke(editor,"SaveProgram");
                });
                var each = ActionModules.Create("sys:each"); each.Inputs["input"].Variable = "items"; each.Outputs["item"] = "item";
                var open = ActionModules.Create("sys:openUrl"); open.Inputs["url"].Value = "$$https://example.com/{item}"; each.Then.Add(open); editor.Program.Steps.Add(each);
                var library = new ActionLibrary(Path.Combine(directory,ActionLibrary.FileName)); var action = new ActionDefinition { Name = "Saved JSON",Content = editor.Program };
                library.Save(new() { Actions = [action] }); var restored = new ActionLibrary(Path.Combine(directory,ActionLibrary.FileName)).Document;
                var opened = new List<string>(); var result = new ActionRuntime().Run(restored.Resolve(action.Id),new() { OpenUrl = opened.Add,
                    ReadSelectedText = (_, _) => new(true,"{\"items\":[1,2]}") },restored);
                Assert.True(result.Completed,result.Events.LastOrDefault()?.Error); Assert.Equal(new[] { "https://example.com/1","https://example.com/2" },opened);
                Assert.IsType<Newtonsoft.Json.Linq.JObject>(result.Variables["root"]);
            });
        }
        finally { Directory.Delete(directory,true); }
    }
}
