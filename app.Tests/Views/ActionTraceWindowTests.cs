using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TextBox = System.Windows.Controls.TextBox;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionTraceWindowTests(WpfHost host)
{
    [Fact]
    public void Script_diagnostics_are_visible_as_structured_stage_code_and_source_coordinates()
    {
        host.Invoke(() => {
            var action = Core.ActionScriptTests.Script("object Main()\n{\n return (new int[0])[1];\n}");
            var result = new ActionRuntime().Run(action, new() { OpenUrl = _ => { } }); Assert.False(result.Completed);
            var window = new ActionTraceWindow(action.Name, result.Trace!) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try
            {
                window.Show(); Refresh(window); var grid = (DataGrid)window.FindName("Records"); grid.SelectedIndex = grid.Items.Count - 1;
                using var json = System.Text.Json.JsonDocument.Parse(((TextBox)window.FindName("Details")).Text);
                Assert.Equal(3, json.RootElement.GetProperty("ScriptLine").GetInt32());
                Assert.Equal("Runtime", json.RootElement.GetProperty("ScriptStage").GetString());
                Assert.Equal("RUNTIME_ERROR", json.RootElement.GetProperty("ScriptCode").GetString());
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Called_action_report_follows_its_invocation_and_descendants_and_excludes_a_later_call_to_the_same_definition()
    {
        host.Invoke(() => {
            var grandOpen = Core.ActionStepGroupTests.Open("unused"); grandOpen.Inputs["url"].Value = "$$https://grandchild/{quicker_in_param}";
            var grand = new ActionDefinition { Name = "grand", Content = new ActionProgram { Steps = [grandOpen] } };
            var childOpen = Core.ActionStepGroupTests.Open("unused"); childOpen.Inputs["url"].Value = "$$https://child/{quicker_in_param}";
            var nested = Core.ActionCallDebugTests.Call(grand.Id); nested.Inputs["inputParam"] = new() { Variable = ActionModules.InputParameterName };
            var child = new ActionDefinition { Name = "child", Content = new ActionProgram { Steps = [childOpen, nested] } };
            var first = Core.ActionCallDebugTests.Call(child.Id, "true"); first.Inputs["inputParam"].Value = "first";
            var second = Core.ActionCallDebugTests.Call(child.Id); second.Inputs["inputParam"].Value = "second";
            var parent = new ActionDefinition { Name = "parent", Content = new ActionProgram { Steps = [first, second, Core.ActionStepGroupTests.Open("caller")] } };
            int calls = 0; ActionTraceReport? report = null;
            var result = new ActionRuntime().Run(parent, new() { OpenUrl = _ => calls++, ReportTrace = value => report = value }, new() { Actions = [child, grand] });
            Assert.True(result.Completed); Assert.NotNull(report); Assert.Equal(5, calls);
            var descendant = result.Trace!.Snapshot().First(r => r.Kind == ActionTraceKind.ActionStarted && r.ActionId == grand.Id).InvocationId;
            var window = new ActionTraceWindow(report.ActionName, report.Trace, report.InvocationId) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try {
                window.Show(); Refresh(window); var grid = (DataGrid)window.FindName("Records"); var rows = grid.Items.Cast<object>().ToArray();
                var records = rows.Select(row => (ActionTraceRecord)row.GetType().GetProperty("Record")!.GetValue(row)!).ToArray();
                Assert.NotEmpty(records); Assert.All(records, record => Assert.True(record.InvocationId == report.InvocationId || record.InvocationId == descendant));
                Assert.Contains(records, r => r.Value?.Preview == "https://child/first"); Assert.Contains(records, r => r.Value?.Preview == "https://grandchild/first");
                ((TextBox)window.FindName("FilterBox")).Text = "https://grandchild/first"; Assert.NotEmpty(grid.Items.Cast<object>());
                ((TextBox)window.FindName("FilterBox")).Clear(); Assert.Equal(rows.Length, grid.Items.Count);
            } finally { window.Close(); }
            Assert.Equal(5, calls);
        });
    }

    private static void Refresh(ActionTraceWindow window) => typeof(ActionTraceWindow).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, null);
    [Fact]
    public void Viewer_filters_suppressed_metadata_selects_sanitized_details_and_stops_polling_on_close()
    {
        host.Invoke(() => {
            var trace = new ActionTraceSession(true);
            using (var span = trace.Step("action", Guid.NewGuid(), new("hidden-step", "sys:openUrl", true, null) { SuppressDebug = true })) span.Finish(ActionTraceOutcome.Completed);
            var window = new ActionTraceWindow("sample", trace) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            try {
                window.Show(); Refresh(window); var grid = (DataGrid)window.FindName("Records"); Assert.Empty(grid.Items.Cast<object>());
                ((CheckBox)window.FindName("IncludeSuppressed")).IsChecked = true; Assert.Equal(2, grid.Items.Count);
                grid.SelectedIndex = 0; Assert.Contains("hidden-step", ((TextBox)window.FindName("Details")).Text);
                ((TextBox)window.FindName("FilterBox")).Text = "absent"; Assert.Empty(grid.Items.Cast<object>());
                ((TextBox)window.FindName("FilterBox")).Text = "hidden-step"; Assert.Equal(2, grid.Items.Count);
                using (var span = trace.Step("action", Guid.NewGuid(), new("hidden-step-2", "sys:openUrl", true, null))) span.Finish(ActionTraceOutcome.Completed);
                Refresh(window); Assert.Equal(4, grid.Items.Count);
            } finally { window.Close(); }
            var timer = (DispatcherTimer)typeof(ActionTraceWindow).GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!; Assert.False(timer.IsEnabled);
        });
    }

    [Fact]
    public void Parameter_trial_uses_the_real_runner_and_view_last_never_executes_again()
    {
        string path = Path.Combine(Path.GetTempPath(), "cw-trace-editor-" + Guid.NewGuid().ToString("N") + ".json");
        try { host.Invoke(() => {
            var library = new ActionLibrary(path); var action = new ActionDefinition { Name = "trace", Content = new ActionProgram { Steps = [Core.ActionStepGroupTests.Open("safe")] } }; library.Save(new() { Actions = [action] });
            int calls = 0, reports = 0; Exception? failure = null;
            var window = new ActionLibraryWindow(library, _ => calls++, _ => null) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            void WaitForReport(int expected)
            {
                var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddSeconds(15);
                var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(10) };
                timer.Tick += (_, _) => {
                    try {
                        if (window.OwnedWindows.OfType<ActionTraceWindow>().FirstOrDefault() is { } report)
                        {
                            Refresh(report); Assert.True(((DataGrid)report.FindName("Records")).Items.Count > 0); reports++; report.Close();
                        }
                        if (reports >= expected) frame.Continue = false;
                        if (DateTime.UtcNow > deadline) throw new TimeoutException("Trace report did not open.");
                    } catch (Exception ex) { failure = ex; foreach (Window owned in window.OwnedWindows) owned.Close(); frame.Continue = false; }
                };
                timer.Start(); try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); }
            }
            try {
                window.Show(); ((Button)window.FindName("TraceRunButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitForReport(1);
                Assert.Null(failure); Assert.Equal(1, calls); Assert.Equal(1, reports); Assert.True(((Button)window.FindName("TraceLastButton")).IsEnabled);
                window.Dispatcher.BeginInvoke(() => ((Button)window.FindName("TraceLastButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent))); WaitForReport(2);
                Assert.Null(failure); Assert.Equal(1, calls); Assert.Equal(2, reports);
            } finally { window.Close(); }
        }); } finally { File.Delete(path); }
    }
}
