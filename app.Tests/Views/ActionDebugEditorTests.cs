using System.Reflection;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.Views;
using Button = System.Windows.Controls.Button;
using CheckBox = System.Windows.Controls.CheckBox;
using DataGrid = System.Windows.Controls.DataGrid;
using TabControl = System.Windows.Controls.TabControl;
using TreeView = System.Windows.Controls.TreeView;
using FlowDirection = System.Windows.FlowDirection;

namespace Clockwork.Tests.Views;

[Collection("WPF")]
public class ActionDebugEditorTests(WpfHost host)
{
    private sealed class UiCulture : IDisposable
    {
        private readonly CultureInfo _saved = CultureInfo.CurrentUICulture;
        internal UiCulture(string code) => CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(code);
        public void Dispose() => CultureInfo.CurrentUICulture = _saved;
    }
    private static void Pump(Func<bool> ready)
    {
        if (ready()) return;
        Exception? failure = null; var frame = new DispatcherFrame(); var deadline = DateTime.UtcNow.AddSeconds(15);
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => { try { if (ready()) frame.Continue = false; else if (DateTime.UtcNow >= deadline) throw new TimeoutException("Debug UI did not reach the expected state."); } catch (Exception ex) { failure = ex; frame.Continue = false; } };
        timer.Start(); try { Dispatcher.PushFrame(frame); } finally { timer.Stop(); } if (failure != null) throw failure;
    }
    private static T Field<T>(ActionProgramWindow window, string name) => (T)window.FindName(name);
    private static void Refresh(ActionProgramWindow window) => typeof(ActionProgramWindow).GetMethod("RefreshDebug", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
    private static ActionProgramStep Open(string text) => Core.ActionStepGroupTests.Open(text);

    [Fact]
    public void Breakpoints_survive_rebuilds_within_the_window_and_never_enter_saved_action_content()
    {
        host.Invoke(() => {
            var step = Open("safe"); var body = new ActionProgram { Steps = [step] }; var points = new ActionBreakpointSet();
            var window = new ActionProgramWindow(body, new(Breakpoints: points)) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            Exception? failure = null;
            window.Dispatcher.BeginInvoke(() => { try {
                var item = (TreeViewItem)Field<TreeView>(window, "StepTree").Items[0]; var toggle = (CheckBox)((StackPanel)item.Header).Children[0];
                toggle.IsChecked = true; toggle.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Assert.True(points.Contains((ActionBreakpoint)toggle.Tag));
                typeof(ActionProgramWindow).GetMethod("RefreshTree", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [null]);
                var refreshed = (TreeViewItem)Field<TreeView>(window, "StepTree").Items[0]; Assert.True(((CheckBox)((StackPanel)refreshed.Header).Children[0]).IsChecked);
                typeof(ActionProgramWindow).GetMethod("SaveProgram", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, [window, new RoutedEventArgs()]);
            } catch (Exception ex) { failure = ex; window.Close(); } }, DispatcherPriority.ApplicationIdle);
            Assert.True(window.ShowDialog()); Assert.Null(failure);
            var json = System.Text.Json.JsonSerializer.Serialize(window.Program, ConfigStore.JsonOptions); Assert.DoesNotContain("breakpoint", json, StringComparison.OrdinalIgnoreCase);
            var reopened = new ActionProgramWindow(window.Program); var row = (TreeViewItem)Field<TreeView>(reopened, "StepTree").Items[0];
            Assert.False(((CheckBox)((StackPanel)row.Header).Children[0]).IsChecked); reopened.Close();
        });
    }

    [Fact]
    public void Actual_debug_runner_pauses_steps_with_WPF_gestures_and_locks_editing_and_save_until_completion()
    {
        host.Invoke(() => {
            var conditional = ActionModules.Create("sys:if"); conditional.Inputs["condition"].Value = "true"; var first = Open("first"); var second = Open("second"); conditional.Then.AddRange([first, second]); var after = Open("after");
            var action = new ActionDefinition { Name = "debug draft", Content = new ActionProgram { Variables = [new() { Name = "value", DefaultValue = "snapshot" }], Steps = [conditional, after] } };
            ActionDebugSession? session = null; Task<ActionFlowResult>? running = null; var calls = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var runtime = new ActionRuntime();
            Task<ActionFlowResult> Runner(ActionDefinition definition, ActionLibraryDocument document, ActionDebugSession debug, ActionTraceSession trace)
            { session = debug; return running = runtime.RunAsync(definition, new() { OpenUrl = calls.Enqueue, Debug = debug, Trace = trace }, document); }
            var window = new ActionProgramWindow((ActionProgram)action.Content, new(new() { Actions = [action] }, action.Id, DebugRunner: Runner)) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
            void WaitPause(string id) { Pump(() => session?.State.Pause?.Context.StepId == id); Refresh(window); }
            void Gesture(Key key, ModifierKeys modifiers)
            {
                var binding = window.InputBindings.OfType<KeyBinding>().Single(b => b.Key == key && b.Modifiers == modifiers);
                var command = Assert.IsType<RoutedCommand>(binding.Command); Assert.True(command.CanExecute(null, window)); command.Execute(null, window);
            }
            try {
                window.Show(); Field<TabControl>(window, "ProgramTabs").SelectedItem = window.FindName("DebugTab");
                Field<Button>(window, "DebugStartButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitPause(conditional.Id); Assert.Empty(calls);
                Assert.False(Field<WrapPanel>(window, "StepToolbar").IsEnabled); Assert.False(Field<DataGrid>(window, "VariablesGrid").IsEnabled); Assert.False(Field<Button>(window, "SaveProgramButton").IsEnabled);
                Assert.Equal(2, Field<DataGrid>(window, "DebugVariables").Items.Count);
                ApplicationCommands.Save.Execute(null, window); Assert.True(window.IsLoaded);
                Gesture(Key.F11, ModifierKeys.None); WaitPause(first.Id); Assert.Empty(calls);
                Gesture(Key.F11, ModifierKeys.Shift); WaitPause(after.Id); Assert.Equal(2, calls.Count);
                Gesture(Key.F10, ModifierKeys.None); Pump(() => running?.IsCompleted == true && Field<Button>(window, "DebugStartButton").IsEnabled);
                Assert.True(running!.Result.Completed); Assert.Equal(3, calls.Count); Assert.True(Field<Button>(window, "SaveProgramButton").IsEnabled); Assert.True(Field<DataGrid>(window, "VariablesGrid").IsEnabled);
                Assert.True(Field<Button>(window, "DebugReportButton").IsEnabled);
                Field<Button>(window, "DebugStartButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); WaitPause(conditional.Id); window.Close(); Pump(() => running!.IsCompleted); Assert.True(running!.Result.Cancelled); Assert.False(runtime.IsRunning);
            } finally { session?.Stop(); window.Close(); }
        });
    }

    [Theory] [InlineData("de")] [InlineData("ar")]
    public void Small_debug_view_keeps_variable_rows_and_stop_controls_visible_with_the_parallel_warning(string language)
    {
        host.Invoke(() => {
            using var culture = new UiCulture(language);
            var group = ActionModules.Create(ActionStepGroup.Key); group.Inputs["useMultiThread"].Value = "true"; group.Then.Add(Open("parallel")); var after = Open("after");
            var body = new ActionProgram { Variables = [new() { Name = "one" }, new() { Name = "two" }, new() { Name = "three" }], Steps = [group, after] };
            ActionDebugSession? session = null; Task<ActionFlowResult>? running = null;
            Task<ActionFlowResult> Runner(ActionDefinition action, ActionLibraryDocument document, ActionDebugSession debug, ActionTraceSession trace)
            { session = debug; return running = new ActionRuntime().RunAsync(action, new() { Debug = debug, Trace = trace, OpenUrl = _ => { } }, document); }
            var window = new ActionProgramWindow(body, new(DebugRunner: Runner)) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000,
                FlowDirection = CultureInfo.CurrentUICulture.TextInfo.IsRightToLeft ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
            try {
                window.Show(); Field<TabControl>(window, "ProgramTabs").SelectedItem = window.FindName("DebugTab"); Field<Button>(window, "DebugStartButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Pump(() => session?.State.Pause?.Context.StepId == group.Id); Assert.True(session!.Resume(ActionDebugCommand.Into));
                Pump(() => session.State.Pause?.Context.StepId == after.Id); Refresh(window);
                window.Height = window.MaxHeight = 464; window.Width = 820; window.UpdateLayout();
                Assert.Equal(Visibility.Visible, ((TextBlock)window.FindName("DebugDegraded")).Visibility);
                Assert.True(Field<DataGrid>(window, "DebugVariables").ActualHeight >= 80);
                var stop = Field<Button>(window, "DebugStopButton"); var bounds = stop.TransformToAncestor(window).TransformBounds(new System.Windows.Rect(stop.RenderSize));
                Assert.True(bounds.Bottom <= window.ActualHeight); Assert.True(bounds.Top >= 0); Assert.True(stop.IsEnabled);
            } finally { session?.Stop(); window.Close(); Pump(() => running?.IsCompleted != false); }
        });
    }
}
