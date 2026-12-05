using System.IO;
using System.Text.Json;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Clockwork.Core;
using Clockwork.I18n;
using Clockwork.Services;
using Clockwork.Views;
// UseWindowsForms 把 WinForms 也加进了隐式全局 using，这几个名字两边都有（同别处那几行）。
using Button = System.Windows.Controls.Button;
using ButtonBase = System.Windows.Controls.Primitives.ButtonBase;

namespace Clockwork;

// Portable-process checks complement the isolated WPF tests. Canonical input/selection outputs
// pass through variables and a later expression; clipboard writes have an explicit in-memory sink.
// Desktop integration remains opt-in. BrandDialog checks retain its common Ask/Pick semantics,
// including the 600 ms accidental-click guard and the manual whole-startup confirmation.
// The final check uses an isolated App configuration session and retires its runner before shutdown.
public partial class App
{
    private async void RunSelfTest()
    {
        string marker = Path.Combine(Path.GetTempPath(), "clockwork-selftest.txt");
        var fails = new List<string>();
        var skips = new List<string>();
        int checks = 0;
        void Check(string what, bool ok, string got)
        {
            checks++;
            if (!ok) fails.Add($"{what}：{got}");
        }
        // **验不成的那一条**：环境不具备（如抢不到前台，没法往别的程序上注入键）。
        // 它不是失败——失败会让 CI 变红，而它压根不是程序的毛病；
        // 但也不能当成通过（那等于没验却说验过了），所以单开一档，写在账上。
        void Skip(string what, string why)
        {
            checks++;
            skips.Add($"{what}：{why}");
        }

        try
        {
            // ① 打一句进去、点确定 → 拿到那一句。
            var a = Ask("q", d => { d.AnswerBox.Text = "猫"; Click(d.YesBtn); });
            Check("用户输入·正常", a == "猫", $"得到 {Show(a)}");

            // ② 点取消 → **null，不是空串**。整套编排靠这一点区分「这组别做了」和「这项留空」。
            var b = Ask("q", d => Click(d.NoBtn), waitGuard: false);
            Check("用户输入·取消", b == null, $"得到 {Show(b)}");

            var minutes = InputFlow("number", window => {
                ((System.Windows.Controls.TextBox)window.FindName("ValueBox")).Text = "15";
                Click((Button)window.FindName("AcceptButton"));
            });
            Check("数值输入·确认", minutes.Completed && Equals(minutes.ReturnValue, "15") && Equals(minutes.Variables["number"], 15d), FlowLog(minutes));
            var cancelledInput = InputFlow("number", window => {
                var button = (Button)window.FindName("CancelButton");
                var peer = new System.Windows.Automation.Peers.ButtonAutomationPeer(button);
                ((System.Windows.Automation.Provider.IInvokeProvider)peer.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)).Invoke();
            });
            Check("数值输入·取消", cancelledInput.Completed && cancelledInput.ForceStopped && !cancelledInput.ShouldReportFailure && Equals(cancelledInput.Variables["success"], false)
                && cancelledInput.ReturnValue is null, FlowLog(cancelledInput));

            bool rejected = false;
            var corrected = InputFlow("number", window => {
                var value = (System.Windows.Controls.TextBox)window.FindName("ValueBox");
                value.Text = "wrong"; Click((Button)window.FindName("AcceptButton"));
                rejected = window.IsVisible && !string.IsNullOrWhiteSpace(((TextBlock)window.FindName("ErrorText")).Text);
                value.Text = "35"; Click((Button)window.FindName("AcceptButton"));
            });
            Check("运行时数值·纠错后继续", rejected && corrected.Completed && Equals(corrected.Variables["number"], 35d)
                && Equals(corrected.ReturnValue, "35"), FlowLog(corrected));
            var chosen = ChoiceFlow();
            Check("运行时选项·稳定值", chosen.Completed && Equals(chosen.ReturnValue, "sleep"), FlowLog(chosen));
            var lines = InputFlow("multiline", window => {
                ((System.Windows.Controls.TextBox)window.FindName("ValueBox")).Text = "first\nsecond";
                Click((Button)window.FindName("AcceptButton"));
            });
            Check("运行时文本·多行", lines.Completed && Equals(lines.ReturnValue, "first\nsecond"), FlowLog(lines));

            // ③ 空着点确定 → 空串。它不是取消：用户就是想留空这一项。
            var c = Ask("q", d => { d.AnswerBox.Text = ""; Click(d.YesBtn); }, initial: "预填");
            Check("用户输入·空答案", c == "", $"得到 {Show(c)}");

            // ④ 误触保护还在：600ms 内那一下不算数（这张卡可能被热键/手势不请自来地弹出来，
            //    而焦点默认就在确定上——在途的一次回车不该替用户把话答了）。
            //    先点一下、确认还开着，再等过保护点第二下。
            bool stillOpen = false;
            bool guardWindow = false;
            var d4 = Ask("q", d =>
            {
                guardWindow = d.StillGuarded;                      // 首帧渲染若已慢过 600ms，这一项无法执行
                Click(d.YesBtn);                                   // 早于 600ms，应当被吞掉
                After(d, 800, () => { stillOpen = d.IsVisible; d.AnswerBox.Text = "晚"; Click(d.YesBtn); });
            }, waitGuard: false);
            // 慢机/冷启动时 ContentRendered 可能晚于 600ms 保护窗，那时第一下本来就该生效——
            // 这不是缺陷，也不能算通过：记为跳过，避免 CI 偶发红。
            if (!guardWindow) Skip("用户输入·误触保护", "首帧渲染超过 600ms 保护窗，无法在该机上执行该项");
            else Check("用户输入·误触保护", stillOpen && d4 == "晚", $"保护住={stillOpen} 得到 {Show(d4)}");

            // ⑤ 选一项 → 拿到那一项（不是下标、不是别的那一项）。
            var opts = new[] { "上班", "下班", "午休" };
            var e = Pick("q", opts, d => { d.AnswerList.SelectedIndex = 1; Click(d.YesBtn); });
            Check("用户选择·正常", e == "下班", $"得到 {Show(e)}");

            // ⑥ 一项都没选就点确定 → **不放行**。放行等于把「我没选」和「我选了个空的」
            //    混成一件事，而后面的步骤拿那个空串去拼地址只会得到一个打不开的页面。
            bool blocked = false;
            var f = Pick("q", opts, d =>
            {
                d.AnswerList.SelectedIndex = -1;
                Click(d.YesBtn);                                   // 应当什么都不发生
                After(d, 300, () => { blocked = d.IsVisible; Click(d.NoBtn); });
            });
            Check("用户选择·没选中不放行", blocked && f == null, $"挡住={blocked} 得到 {Show(f)}");

            // ⑦ 端到端：问一句 → 答案进变量 → 后面那一步真的用上了它。
            //    使用真实输入表单及新动作管道，剪贴板写入由显式替身接收。
            Check("端到端·答案流到下一步", EndToEnd(out var chain), chain);

            // ⑧ 手动重跑整份清单之前那道确认：它真的弹了吗？点「否」之后闸放回去了吗？
            //    闸卡在 1 的后果是「重跑清单」从此点不动——那种故障只有真跑一遍才看得见，
            //    与隔离 WPF 测试互补，验证便携进程中的真实装配。
            Check("重跑清单·确认与放行", RerunConfirm(out var relog), relog);

            // Desktop integration is opt-in: it may capture input or modify another program.
            if (Environment.GetEnvironmentVariable("CW_SELFTEST_NATIVE") == "1")
            {
                // ⑨ 面板的按键：回车、空格、方向键、翻页键、Esc——**每一个都真按一遍**。
                //    那类缺陷代码里看不出来（case 都在、单测也绿，按下去没反应而已），
                //    所以只能真的按：投递 Windows 键消息走 WPF 输入管线，按完看效果。
                Check("面板按键", PanelKeyChecks.Run(out var keylog), keylog);

                // ⑪ 面板之外的按键处理点：录键框 / 问句弹框 / 就地改名。
                Check("其它按键自查", KeySweep.Run(out var keysweep), keysweep);

                // ⑫ 面板的两条导航栏：顶栏点了另一个分类，左栏跟着换；两条栏各自写明
                //     自己装的是什么；管理器那颗「+」建出来的分类站得住。
                //     这一族缺陷单测罩不到（它们住在窗口的接线里，而单元测试进程里不能建
                //     WPF Application——见 DevCategoryNav 的文件头），所以在真进程里点一遍。
                Check("两条导航栏", CategoryNavChecks.Run(out var navlog), navlog);

                // ⑬ 发键：真的注入一次键，看**目标程序**收到的是不是用户写下的那个键。
                //     用户实报「发送 enter 还是无效」——修饰键还按着时，发出去的是
                //     Ctrl+Shift+Enter 而不是回车（机制与实测见 DevKeySend 的文件头）。
                //     这条只能在真进程里验：单测进程里不许往系统里注入（见 Win32.InTestHost），
                //     而「目标程序收到什么」本来就不是单测能问出来的问题。
                //     抢不到前台时它只能跳过（注入会打到用户正在用的程序上），不算失败。
                bool sendOk = KeySendChecks.Run(out var sendlog, out bool sendSkipped);
                if (sendSkipped) Skip("发键", sendlog);
                else Check("发键", sendOk, sendlog);
            }
            else Skip("桌面集成", "未启用 CW_SELFTEST_NATIVE=1；面板/录键/分类及真实发键未运行。");

            Check("脚本·动作信息与指定停止", ScriptActionInformationCheck(out var scriptActions), scriptActions);
            var overlayCheck = await ScriptOverlayCheck();
            Check("脚本·覆盖图标持久化与清除", overlayCheck.Ok, overlayCheck.Log);
            var menuCheck = await ScriptMenuCheck();
            Check("脚本·动态菜单与原始输入", menuCheck.Ok, menuCheck.Log);
            var declaredMenu = await ScriptDeclaredMenuCheck();
            Check("脚本·声明菜单与源码更新", declaredMenu.Ok, declaredMenu.Log);
            var showMenu = await ScriptShowContextMenuCheck();
            Check("脚本·弹出菜单派发与对话框限额", showMenu.Ok, showMenu.Log);
            var clipboardErrors = await ScriptClipboardErrorCheck();
            Check("脚本·剪贴板错误对象与停止清理", clipboardErrors.Ok, clipboardErrors.Log);
            var apiPosition = await ScriptApiPositionCheck();
            Check("脚本·参数回调后的API定位", apiPosition.Ok, apiPosition.Log);
            var selectionFiles = await ScriptSelectionFilesErrorCheck();
            Check("脚本·选区与文件错误边界", selectionFiles.Ok, selectionFiles.Log);
            var imageErrors = await ScriptImageErrorCheck();
            Check("脚本·图片错误与释放", imageErrors.Ok, imageErrors.Log);
            var rootErrors = await ScriptRootErrorCheck();
            Check("脚本·根成员错误与停止", rootErrors.Ok, rootErrors.Log);
            var stageErrors = await ScriptContextStageErrorCheck();
            Check("脚本·上下文与阶段诊断", stageErrors.Ok, stageErrors.Log);
            var finalization = await ScriptFinalizationCheck();
            Check("脚本·准备与单次收尾", finalization.Ok, finalization.Log);
            var propertyPosition = await ScriptPropertyPositionCheck();
            Check("脚本·属性访问定位与名称", propertyPosition.Ok, propertyPosition.Log);
            Check("脚本·静态引用与不确定目标", ScriptReferencesCheck(out var scriptReferences), scriptReferences);
            var sourceSearch = await ScriptSourceSearchCheck();
            Check("脚本·查找替换与草稿保存", sourceSearch.Ok, sourceSearch.Log);
            var languageHelp = await ScriptLanguageHelpCheck();
            Check("脚本·语义补全与签名", languageHelp.Ok, languageHelp.Log);
            var state = await ScriptStateCheck();
            Check("脚本·状态落盘与预览覆盖", state.Ok, state.Log);
            var stateModule = await StateModuleInteropCheck();
            Check("状态模块·脚本互通与输入", stateModule.Ok, stateModule.Log);
            var variableState = await VariableStateCheck();
            Check("变量状态·计数器保存重读", variableState.Ok, variableState.Log);
            var actionData = await ActionDataCheck();
            Check("动作数据·清理隔离与重置", actionData.Ok, actionData.Log);
            var specified = await SpecifiedVariableCheck();
            Check("指定类型·编辑保存与严格赋值", specified.Ok, specified.Log);
            var completion = await ExpressionCompletionCheck();
            Check("表达式·本地补全与动态类型提示", completion.Ok, completion.Log);
            var variableEditor = await StepVariableEditorCheck();
            Check("步骤变量·独立确认与只读查看", variableEditor.Ok, variableEditor.Log);
            var sourceDebug = await ScriptSourceDebugCheck();
            Check("源码调试·草稿管道与只读快照", sourceDebug.Ok, sourceDebug.Log);
            var sourceEditor = await ScriptDebugEditorCheck();
            Check("源码调试·编辑器单步与前台等待", sourceEditor.Ok, sourceEditor.Log);
            var embedded = await ScriptEmbeddedDebugCheck();
            Check("源码调试·嵌入正文与执行前快照", embedded.Ok, embedded.Log);
            var conditions = await ScriptLoopConditionCheck();
            Check("源码调试·循环条件重测与最终假值", conditions.Ok, conditions.Log);
            var iterators = await ScriptForIteratorCheck();
            Check("源码调试·迭代项顺序与执行前值", iterators.Ok, iterators.Log);
            var breakpointOptions = await ScriptBreakpointOptionsCheck();
            Check("源码调试·条件命中与日志断点", breakpointOptions.Ok, breakpointOptions.Log);
            var processQuery = await ScriptProcessQueryCheck();
            Check("脚本进程·会话查询与双次采样", processQuery.Ok, processQuery.Log);
            var processRun = await ScriptProcessRunCheck();
            Check("脚本进程·启动打开与运行返回", processRun.Ok, processRun.Log);
            var processContext = ScriptProcessContextCheck();
            Check("脚本进程·普通上下文与参数边界", processContext.Ok, processContext.Log);
            var processKill = await ScriptProcessKillCheck();
            Check("脚本进程·整组保护与部分成功", processKill.Ok, processKill.Log);
            var audioDefault = await AudioDefaultCheck();
            Check("默认音频·绑定设置与后续查询", audioDefault.Ok, audioDefault.Log);
            var selectPlacement = await SelectPlacementCheck();
            Check("用户选择·关闭捕获与跨运行位置", selectPlacement.Ok, selectPlacement.Log);
            var notificationInput = await NotificationInputCheck();
            Check("通知按钮·保存重放与输入分派", notificationInput.Ok, notificationInput.Log);
            var notificationFiles = await NotificationFilesCheck();
            Check("通知文件·延迟读取与格式粘贴", notificationFiles.Ok, notificationFiles.Log);
            var notificationAction = await NotificationActionCheck();
            Check("通知动作·原始参数与新调用", notificationAction.Ok, notificationAction.Log);
            var inputScriptKernel = InputScriptKernelCheck();
            Check("输入序列·全语法预检与生命周期", inputScriptKernel.Ok, inputScriptKernel.Log);
            var inputScriptNative = await InputScriptNativeCheck();
            Check("输入序列·原生会话替身与退出清理", inputScriptNative.Ok, inputScriptNative.Log);
            var inputScriptWiring = await InputScriptWiringCheck();
            Check("输入序列·保存执行与异步通知", inputScriptWiring.Ok, inputScriptWiring.Log);
            var configuration = await ConfigurationSessionCheck();
            Check("完整备份·宿主替换与冻结", configuration.Ok, configuration.Log);
        }
        catch (Exception ex) { fails.Add("自查自己抛了：" + ex); }
        finally { BrandDialog.Rehearse = null; }

        File.WriteAllText(marker, fails.Count == 0
            ? $"OK {checks} checks"
                + (skips.Count == 0 ? "" : "\r\n（跳过 " + skips.Count + " 条：\r\n" + string.Join("\r\n", skips) + "）")
            : $"FAIL {fails.Count}/{checks}\r\n" + string.Join("\r\n", fails));
        Shutdown(fails.Count == 0 ? 0 : 1);
    }

    // Exercise the actual App wiring before normal startup, using only this check's files and opener.
    private static bool ScriptActionInformationCheck(out string log)
    {
        var action = new ActionDefinition { Name = "portable script information", Description = "$= literal\nnotes", Content = new ScriptOperation {
            Source = """
                object Main() => new {
                    Info = qk.Actions.Info(qk.Context.ActionId), Count = qk.Actions.GetRunningCount(),
                    Stopped = qk.Actions.Stop(qk.Context.ActionId), Called = qk.Actions.Call("portable child", "$= literal\nraw"),
                    Public = qk.Actions.CallSubprogram("portable public", new Dictionary<string, object?> { ["input"] = "$= public\nraw" }),
                    Error = Missing(false), PublicError = Missing(true), Readonly = Readonly(), SavedStop = StopSiblings(), Badge = Badge()
                };
                bool StopSiblings() { qk.Actions.StopOthers(); return true; }
                bool Badge() { qk.Actions.SetBadge("portable", "#123", "#abcdef"); return true; }
                string Missing(bool sub) {
                    try { if (sub) qk.Actions.CallSubprogram("absent"); else qk.Actions.Call("absent"); return "bad"; }
                    catch(ActionApiException e) { return e.Code.Value + "|" + e.OperationId; }
                }
                bool Readonly() {
                    var result = qk.Actions.CallSubprogram("portable public", new Dictionary<string, object?> { ["input"] = "supplied" });
                    try { ((IDictionary<string, object?>)result).Add("bad", 0); return false; }
                    catch(NotSupportedException) { return true; }
                }
                """,
        } };
        var child = new ActionDefinition { Name = "portable child", Content = new ScriptOperation { Source = "string Main(string quicker_in_param = \"\") => quicker_in_param;" } };
        var sub = new ActionSubprogram { Name = "portable public", Variables = [
            new() { Name = "input", IsInput = true, DefaultValue = "$= int.Parse(\"bad\").ToString()" },
            new() { Name = "Answer_TEXT", IsOutput = true, DefaultValue = "$= {input}" },
            new() { Name = "Count", Type = ActionValueType.Number, IsOutput = true, DefaultValue = "7" },
        ] };
        var catalog = new ActionLibraryDocument { Actions = [action, child], PublicSubprograms = [sub] };
        var states = new ActionButtonStates();
        var host = new ActionFlowHost { OpenUrl = _ => { }, SavedActionIds = new HashSet<string>(StringComparer.Ordinal) { action.Id, child.Id },
            SetActionBadge = (id, badge) => states.For(id).SetBadge(badge) };
        var result = new ActionRuntime().Run(action, host, catalog);
        log = result.Failure?.Error ?? result.ReturnValue as string ?? "no script result";
        if (!result.Completed || result.ReturnValue is not string text) return false;
        using var json = JsonDocument.Parse(text); var value = json.RootElement; var info = value.GetProperty("info");
        var unsaved = new ActionRuntime().Run(action, host with { SavedActionIds = null }, catalog);
        bool badgeSet = states.For(action.Id).Badge == new ActionBadge("portable", "#123", "#abcdef");
        var cleanup = ConfigStore.DeepClone(action);
        cleanup.Content = new ScriptOperation { Source = "void Main(){try{qk.Actions.SetBadge(\"live\");qk.Wait(100);}finally{qk.Actions.SetBadge(null);}}" };
        var cleared = new ActionRuntime().Run(cleanup, host with { Wait = _ => false }, catalog);
        log += " | unsaved=" + unsaved.Failure?.ScriptError?.Code;
        return info.GetProperty("id").GetString() == action.Id && info.GetProperty("title").GetString() == action.Name
            && info.GetProperty("description").GetString() == action.Description && info.GetProperty("sharedId").ValueKind == JsonValueKind.Null
            && value.GetProperty("count").GetInt32() == 1 && value.GetProperty("stopped").GetInt32() == 0
            && value.GetProperty("called").GetString() == "$= literal\nraw" && value.GetProperty("error").GetString() == "INVALID_ARGUMENT|Actions.Call"
            && value.GetProperty("public").GetProperty("Answer_TEXT").GetString() == "$= public\nraw"
            && value.GetProperty("public").GetProperty("Count").GetInt32() == 7 && value.GetProperty("readonly").GetBoolean()
            && value.GetProperty("publicError").GetString() == "SUBPROGRAM_NOT_FOUND|Actions.CallSubprogram"
            && value.GetProperty("savedStop").GetBoolean() && unsaved.Failure?.ScriptError?.Code == "INVALID_ARGUMENT"
            && unsaved.Failure.ScriptError.OperationId == "Actions.StopOthers" && value.GetProperty("badge").GetBoolean()
            && badgeSet && cleared.Cancelled && !cleared.Events.Any(item => item.CleanupFailed) && states.For(action.Id).Badge == null;
    }

    private static async Task<(bool Ok, string Log)> ScriptOverlayCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-overlay-portable-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var action = new ActionDefinition { Name = "portable overlay", Content = new ScriptOperation { Source = "void Main(){qk.Actions.SetOverlay(\"fa:Solid_Circle:#0f0\",\"portable\");}" } };
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
            string path = Path.Combine(directory, ActionButtonStates.FileName); runner.ButtonStates.LoadPersistentState(path);
            var result = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => { } }, document: library.Document);
            var restored = new ActionButtonStates(); restored.LoadPersistentState(path);
            bool loaded = restored.For(action.Id).Overlay == ActionOverlay.Parse("fa:Solid_Circle:#0f0", "portable");
            var cleanup = ConfigStore.DeepClone(action); cleanup.Content = new ScriptOperation { Source = "void Main(){try{qk.Wait(100);}finally{qk.Actions.SetOverlay(null);}}" };
            var cleared = await runner.RunLibraryAsync(cleanup, new() { OpenUrl = _ => { }, Wait = _ => false }, document: library.Document);
            var empty = new ActionButtonStates(); empty.LoadPersistentState(path);
            return (result.Completed && loaded && cleared.Cancelled && !cleared.Events.Any(item => item.CleanupFailed) && empty.For(action.Id).Overlay == null,
                $"saved={result.Completed}, restored={loaded}, cancelled={cleared.Cancelled}, cleared={empty.For(action.Id).Overlay == null}, error={result.Failure?.Error ?? cleared.Failure?.Error}");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task<(bool Ok, string Log)> ScriptMenuCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-menu-portable-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var action = new ActionDefinition { Name = "portable menu", MenuDefinition = "Static|static", Content = new ScriptOperation { Source = """
                string Main(string quicker_in_param="") {
                    if(qk.Context.Trigger=="contextMenu") return qk.Context.Trigger+"|"+qk.Context.Input+"|"+quicker_in_param;
                    qk.Actions.SetContextMenu("[fa:Solid_Circle:#12abEF]Dynamic|$= literal\n[+]Recent\n[-]Item|  $= {raw}|tail  \n[+]Empty");
                    return "installed";
                }
                """ } };
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
            string path = Path.Combine(directory, ActionButtonStates.FileName); runner.ButtonStates.LoadPersistentState(path);
            var installed = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => { } }, document: library.Document);
            var restored = new ActionButtonStates(); restored.LoadPersistentState(path); var menu = restored.For(action.Id).ContextMenu;
            if (!installed.Completed || menu == null) return (false, installed.Failure?.Error ?? "no restored menu");
            var items = ActionMenu.Compose(action, menu); string input = menu.Items[1].Children[0].Parameter;
            var selected = await runner.RunLibraryAsync(action, new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.ContextMenu) }, document: library.Document, inputParameter: input);
            RenderScriptMenuPreview(items, "root"); RenderScriptMenuPreview(menu.Items[1].Children, "children");
            RenderScriptMenuPreview(items, "root-rtl", true); RenderScriptMenuPreview(menu.Items[1].Children, "children-rtl", true);
            runner.ButtonStates.SetContextMenu(action.Id, null); var cleared = new ActionButtonStates(); cleared.LoadPersistentState(path);
            bool ok = Equals(installed.ReturnValue, "installed") && items[0].Title == "Static" && items[1].Title == "Dynamic" && selected.Completed
                && Equals(selected.ReturnValue, "contextMenu|" + input + "|" + input) && cleared.For(action.Id).ContextMenu == null;
            return (ok, $"installed={installed.Completed}, selected={selected.ReturnValue}, cleared={cleared.For(action.Id).ContextMenu == null}, error={selected.Failure?.Error}");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task<(bool Ok, string Log)> ScriptDeclaredMenuCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-declared-menu-portable-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            const string source = """
                string Main(string required) => throw new Exception("Main must not run");
                [ActionMenu("Tools/Inspect", Description="Run only this method", Icon="fa:Solid_Circle")]
                void Inspect(){qk.Log(qk.Context.Trigger);qk.Log("before");}
                [ActionMenu("Reset", Icon="fa:Regular_Circle")] void Reset(){}
                """;
            var action = new ActionDefinition { Name = "portable declared menu", MenuDefinition = "Static|static", Content = new ScriptOperation { Source = source } };
            string path = Path.Combine(directory, ActionLibrary.FileName); var library = new ActionLibrary(path); library.Save(new() { Actions = [action] });
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
            ActionFlowHost Host() => new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.ContextMenu), PromptScriptParameters = true,
                ReadScriptParameters = (_, _) => throw new InvalidOperationException("menu requested Main form") };
            var items = ActionMenu.Compose(action, ActionScriptMenu.Parse("Dynamic|dynamic"), source); string input = items[0].Children[0].Parameter;
            var selected = await runner.RunLibraryAsync(action, Host(), document: library.Document, inputParameter: input);
            RenderScriptMenuPreview(items, "declared"); RenderScriptMenuPreview(items[0].Children, "declared-children");
            RenderScriptMenuPreview(items, "declared-rtl", true); RenderScriptMenuPreview(items[0].Children, "declared-children-rtl", true);
            var draft = library.Draft(); ((ScriptOperation)draft.Actions[0].Content).Source = source.Replace("before", "after"); library.Save(draft); library = new ActionLibrary(path);
            bool rejected = false;
            try { await runner.RunLibraryAsync(library.Document.Actions[0], Host(), document: library.Document, inputParameter: input); }
            catch (ActionScriptException error) { rejected = error.Code == "INVALID_ARGUMENT" && error.Message == Strings.Get("Script_MenuSourceChanged"); }
            action = library.Document.Actions[0]; var fresh = ActionMenu.Compose(action, null, ((ScriptOperation)action.Content).Source);
            var updated = await runner.RunLibraryAsync(action, Host(), document: library.Document, inputParameter: fresh[0].Children[0].Parameter);
            bool ok = items.Select(item => item.Title).SequenceEqual(["Tools", "Reset", "Static", "Dynamic"]) && selected.Completed
                && selected.ScriptLogs.Select(log => log.Message).SequenceEqual(["contextMenu", "before"]) && rejected && updated.Completed
                && updated.ScriptLogs.Select(log => log.Message).SequenceEqual(["contextMenu", "after"]);
            return (ok, $"selected={selected.Completed}, oldRejected={rejected}, updated={updated.Completed}, error={updated.Failure?.Error}");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static async Task<(bool Ok, string Log)> ScriptApiPositionCheck()
    {
        var runtime = new ActionRuntime(); var original = new IOException("injected positional failure");
        var action = new ActionDefinition { Name = "portable API position", Content = new ScriptOperation { Source = "public static void Main(){\n    qk.Clipboard.SetText(Text());\n}\nprivate static string Text(){\n    qk.Log(\"argument\");\n    return \"text\";\n}" } };
        var result = await runtime.RunAsync(action, new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => throw original });
        var error = result.Failure?.ScriptError;
        var lazy = new ActionDefinition { Name = "portable lazy argument position", Content = new ScriptOperation { Source = "void Main(){\n    qk.Clipboard.SetFiles(new[]{\"\"}.Select(path=>{\n        qk.Log(\"lazy\");\n        return path;\n    }));\n}" } };
        var evaluated = await runtime.RunAsync(lazy, new() { OpenUrl = _ => { }, WriteClipboard = (_, _) => throw new InvalidOperationException("unexpected write") });
        var span = new ActionDefinition { Name = "portable ref struct argument", Content = new ScriptOperation { Source = "void Main(){Span<byte> bytes=stackalloc byte[]{1,2,3};qk.Clipboard.Set(\"custom\",bytes.ToArray());}" } };
        byte[]? bytes = null; var forwarded = await runtime.RunAsync(span, new() { OpenUrl = _ => { }, WriteClipboard = (request, _) => bytes = request.Bytes });
        bool ok = error?.Line == 2 && error.Column == 5 && error.OperationId == "Clipboard.SetText" && error.InnerException is ActionApiException api && ReferenceEquals(api.InnerException, original)
            && evaluated.Failure?.ScriptError is { Line: 2, Column: 5, OperationId: "Clipboard.SetFiles", Code: "INVALID_ARGUMENT" }
            && forwarded.Completed && bytes?.SequenceEqual(new byte[] { 1, 2, 3 }) == true;
        return (ok, $"helper={error?.Line}:{error?.Column}, lazy={evaluated.Failure?.ScriptError?.Line}, span={forwarded.Completed}");
    }

    private Task<(bool Ok, string Log)> ScriptSourceSearchCheck()
    {
        const string original = "string Main()\n{\n return \"find find\";\n}";
        const string replaced = "string Main()\n{\n return \"replaced replaced\";\n}";
        var action = new ActionDefinition { Name = "portable source search", Content = new ScriptOperation { Source = original } };
        var window = new ActionScriptWindow(action, new() { Actions = [action] }) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        bool edited = false, undone = false; Exception? failure = null;
        window.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                System.Windows.Input.ApplicationCommands.Replace.Execute(null, window);
                ((System.Windows.Controls.TextBox)window.FindName("FindBox")).Text = "find";
                ((System.Windows.Controls.TextBox)window.FindName("ReplacementBox")).Text = "replaced";
                var source = (ICSharpCode.AvalonEdit.TextEditor)window.FindName("SourceBox");
                var fold = source.TextArea.LeftMargins.OfType<ICSharpCode.AvalonEdit.Folding.FoldingMargin>().Single().FoldingManager.AllFoldings.Single();
                fold.IsFolded = true; bool unchanged = source.Text == original;
                void Click(string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Click("NextMatchButton"); bool found = unchanged && !fold.IsFolded && source.SelectedText == "find";
                Click("ReplaceAllMatchesButton"); edited = found && source.Text == replaced;
                source.Undo(); undone = source.Text == original;
                Click("ReplaceAllMatchesButton"); Click("SaveButton");
            }
            catch (Exception error) { failure = error; }
            finally { if (window.IsVisible) { ((ICSharpCode.AvalonEdit.TextEditor)window.FindName("SourceBox")).Text = original; window.Close(); } }
        }, DispatcherPriority.ApplicationIdle);
        bool? accepted = window.ShowDialog();
        bool ok = failure == null && edited && undone && accepted == true && ((ScriptOperation)window.Definition.Content).Source == replaced && ((ScriptOperation)action.Content).Source == original;
        return Task.FromResult((ok, $"edited={edited}, undo={undone}, accepted={accepted}, error={failure?.Message}"));
    }

    private Task<(bool Ok, string Log)> ScriptLanguageHelpCheck()
    {
        const string original = "int Main(){return Math.Ab(-1);}";
        const string completed = "int Main(){return Math.Abs(-1);}";
        var action = new ActionDefinition { Name = "portable language help", Content = new ScriptOperation { Source = original } };
        var window = new ActionScriptWindow(action, new() { Actions = [action] }) { ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000 };
        bool edited = false, undone = false, signature = false; Exception? failure = null;
        window.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var source = (ICSharpCode.AvalonEdit.TextEditor)window.FindName("SourceBox");
                void Complete()
                {
                    source.CaretOffset = source.Text.IndexOf("Ab(", StringComparison.Ordinal) + 2;
                    ((Button)window.FindName("CompleteButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    var list = (System.Windows.Controls.ListBox)window.FindName("CompletionList"); list.SelectedItem = list.Items.OfType<ActionScriptLanguage.Item>().Single(item => item.Name == "Abs");
                    source.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, System.Windows.Input.Key.Enter) { RoutedEvent = UIElement.PreviewKeyDownEvent });
                }
                Complete(); edited = source.Text == completed; source.Undo(); undone = source.Text == original; Complete();
                source.CaretOffset = source.Text.IndexOf("Abs(", StringComparison.Ordinal) + 4;
                ((System.Windows.Input.RoutedCommand)window.InputBindings.OfType<System.Windows.Input.KeyBinding>().Single(binding => binding.Key == System.Windows.Input.Key.Space && binding.Modifiers == (System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift)).Command).Execute(null, window);
                signature = ((System.Windows.Controls.TextBlock)window.FindName("SignatureText")).Text.Contains("Math.Abs", StringComparison.Ordinal);
                ((Button)window.FindName("SaveButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            catch (Exception error) { failure = error; }
            finally { if (window.IsVisible) { ((ICSharpCode.AvalonEdit.TextEditor)window.FindName("SourceBox")).Text = original; window.Close(); } }
        }, DispatcherPriority.ApplicationIdle);
        bool? accepted = window.ShowDialog();
        bool ok = failure == null && edited && undone && signature && accepted == true && ((ScriptOperation)window.Definition.Content).Source == completed && ((ScriptOperation)action.Content).Source == original;
        return Task.FromResult((ok, $"edited={edited}, undo={undone}, signature={signature}, accepted={accepted}, error={failure?.Message}"));
    }

    private static async Task<(bool Ok, string Log)> ScriptStateCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-portable-values-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var runtime = new ActionRuntime(); var fresh = new ActionRuntime();
        ActionFlowHost Host() => new() { OpenUrl = _ => { }, SavedActionIds = new HashSet<string>(StringComparer.Ordinal) { "saved" } };
        ActionDefinition Script(string source, string id = "saved") => new() { Id = id, Name = "portable state", Content = new ScriptOperation { Source = source } };
        try
        {
            string path = Path.Combine(directory, ActionStateValues.FileName); runtime.StateValues.Load(path);
            var write = await runtime.RunAsync(Script("void Main(){qk.State.Set(\"count\",7);qk.State.SetGlobalText(\"global\",\"real\");}"), Host()); runtime.StateValues.Flush();
            fresh.StateValues.Load(path); var read = await fresh.RunAsync(Script("object Main()=>new{count=qk.State.Get<int>(\"count\"),global=qk.State.GetGlobalText(\"global\")};"), Host());
            var trial = await fresh.RunAsync(Script("object Main(){qk.State.RemoveGlobal(\"global\");qk.State.Set(\"draft\",9);return new{global=qk.State.GetGlobalText(\"global\"),draft=qk.State.Get<int>(\"draft\")};}", "trial"), Host());
            var stopped = await fresh.RunAsync(Script("void Main(){try{qk.Wait(1);}finally{qk.State.SetText(\"cleanup\",\"saved\");}}"), Host() with { Wait = _ => false });
            bool ok = write.Completed && read.Completed && Equals(read.ReturnValue, "{\"count\":7,\"global\":\"real\"}")
                && trial.Completed && Equals(trial.ReturnValue, "{\"global\":null,\"draft\":9}") && fresh.StateValues.Get(null, "global") == "real" && fresh.StateValues.Get("trial", "draft") == null
                && stopped.Cancelled && fresh.StateValues.Get("saved", "cleanup") == "saved";
            return (ok, $"write={write.Completed}, reload={read.Completed}, trial={trial.Completed}, stopped={stopped.Cancelled}");
        }
        finally
        {
            runtime.StateValues.Retire(); fresh.StateValues.Retire();
            foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory);
        }
    }

    private static async Task<(bool Ok, string Log)> StateModuleInteropCheck()
    {
        var runtime = new ActionRuntime(); var host = new ActionFlowHost { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { "state" }, ReadUserInput = (_, _) => new(true, "chosen") };
        ActionProgramStep Step(string type, string key, string value = "")
        {
            var step = ActionModules.Create(ActionStateStorage.Key); step.Inputs["type"].Value = type; step.Inputs["key"].Value = key; step.Inputs["value"].Value = value; return step;
        }
        var write = await runtime.RunAsync(new() { Id = "state", Name = "portable state module", Content = new ActionProgram { Steps = [Step("saveActionState", "count", "7")] } }, host);
        var script = await runtime.RunAsync(new() { Id = "state", Name = "portable state script", Content = new ScriptOperation { Source = "int Main(){var n=qk.State.Get<int>(\"count\");qk.State.Set(\"count\",n+1);return n;}" } }, host);
        var read = Step("readActionState", "count"); read.Outputs = new() { ["value"] = "value", ["isSuccess"] = "ok", ["isEmpty"] = "empty" };
        var prompt = Step("readActionState", "first"); prompt.Inputs["inputIfEmpty"].Value = "true";
        var result = await runtime.RunAsync(new() { Id = "state", Name = "portable state read", Content = new ActionProgram {
            Variables = [new() { Name = "value", Type = ActionValueType.Any }, new() { Name = "ok", Type = ActionValueType.Boolean }, new() { Name = "empty", Type = ActionValueType.Boolean }], Steps = [read, prompt] } }, host);
        bool ok = write.Completed && script.Completed && Equals(script.ReturnValue, 7) && result.Completed && Equals(result.Variables["value"], "8") && Equals(result.Variables["ok"], true) && runtime.StateValues.Get("state", "first") == "chosen";
        return (ok, $"write={write.Completed}, script={script.Completed}, read={result.Completed}, prompted={runtime.StateValues.Get("state", "first") == "chosen"}");
    }

    private static async Task<(bool Ok, string Log)> VariableStateCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-variable-state-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var first = new ActionRuntime(); var second = new ActionRuntime();
        try
        {
            string path = Path.Combine(directory, ActionStateValues.FileName); first.StateValues.Load(path);
            var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "$= {n} + 1"; assign.Outputs["output"] = "n";
            var action = new ActionDefinition { Id = "counter", Name = "counter", Content = new ActionProgram {
                Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "5", IsState = true }], Steps = [assign] } };
            var host = new ActionFlowHost { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { action.Id } };
            var a = await first.RunAsync(action, host); var failure = first.StateValues.Retire();
            second.StateValues.Load(path); var b = await second.RunAsync(action, host); var secondFailure = second.StateValues.Retire();
            bool ok = a.Completed && Equals(a.Variables["n"], 6L) && b.Completed && Equals(b.Variables["n"], 7L) && failure == null && secondFailure == null;
            return (ok, $"first={a.Completed}/{a.Variables.GetValueOrDefault("n")}, reload={b.Completed}/{b.Variables.GetValueOrDefault("n")}");
        }
        finally
        {
            first.StateValues.Retire(); second.StateValues.Retire();
            foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory);
        }
    }

    private static async Task<(bool Ok, string Log)> ActionDataCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-action-data-check-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var runtime = new ActionRuntime(); var loaded = new ActionStateValues();
        try
        {
            string path = Path.Combine(directory, ActionStateValues.FileName); runtime.StateValues.Load(path);
            runtime.StateValues.Set("counter", "$var:n", "9"); runtime.StateValues.Set("other", "same", "keep"); runtime.StateValues.Set(null, "same", "global");
            bool opened = false, deleted = false, cancelled = false;
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                bool held = false; string? openedPath = null; var previous = BrandDialog.Rehearse;
                var window = new ActionDataWindow("counter", "counter", runtime.StateValues, file => openedPath = file, () => held)
                    { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
                void Answer(bool accept) => BrandDialog.Rehearse = dialog => {
                    bool answered = false;
                    After(dialog, 700, () => { answered = true; Click(accept ? dialog.YesBtn : dialog.NoBtn); });
                    After(dialog, 8000, () => { if (!answered) dialog.Close(); });
                };
                try
                {
                    window.Show(); var button = (Button)window.FindName("DeleteDataButton");
                    Answer(false); Click(button); cancelled = runtime.StateValues.Get("counter", "$var:n") == "9";
                    held = true; Click(button); opened = openedPath == path && File.Exists(path);
                    held = false; Answer(true); Click(button); deleted = runtime.StateValues.Snapshot("counter").Count == 0 && !button.IsEnabled;
                }
                finally { BrandDialog.Rehearse = previous; window.Close(); }
            });
            loaded.Load(path);
            bool isolated = loaded.Snapshot("counter").Count == 0 && loaded.Get("other", "same") == "keep" && loaded.Get(null, "same") == "global";
            var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "$= {n} + 1"; assign.Outputs["output"] = "n";
            var action = new ActionDefinition { Id = "counter", Name = "counter", Content = new ActionProgram { Variables = [new() { Name = "n", Type = ActionValueType.Integer, DefaultValue = "5", IsState = true }], Steps = [assign] } };
            var result = await runtime.RunAsync(action, new() { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { action.Id } });
            bool reset = result.Completed && Equals(result.Variables["n"], 6L);
            return (cancelled && opened && deleted && isolated && reset, $"cancel={cancelled}, open={opened}, delete={deleted}, isolated={isolated}, reset={reset}");
        }
        finally { runtime.StateValues.Retire(); loaded.Retire(); foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }

    private static async Task<(bool Ok, string Log)> SpecifiedVariableCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-specified-check-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "$= {n} + 1"; assign.Outputs["output"] = "n";
            ActionProgram draft = new() { Variables = [new() { Name = "n", Type = ActionValueType.Specified, DefaultValue = "$= 5" }], Steps = [assign] };
            bool edited = false, direction = false;
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var editor = new ActionProgramWindow(draft) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
                var previous = BrandDialog.Rehearse; bool done = false; Exception? failure = null;
                BrandDialog.Rehearse = dialog => {
                    if (dialog.AnswerBox.Visibility == Visibility.Visible) { edited = true; direction = dialog.AnswerBox.FlowDirection == System.Windows.FlowDirection.LeftToRight; dialog.AnswerBox.Text = "int"; }
                    Click(dialog.OkBtn);
                };
                editor.Dispatcher.BeginInvoke(() => {
                    try
                    {
                        ((System.Windows.Controls.TabControl)editor.FindName("ProgramTabs")).SelectedIndex = 1;
                        ((System.Windows.Controls.DataGrid)editor.FindName("VariablesGrid")).SelectedIndex = 0;
                        editor.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                        Click((Button)editor.FindName("CSharpTypeButton")); Click((Button)editor.FindName("SaveProgramButton"));
                    }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                After(editor, 8000, () => { if (!done) editor.Close(); });
                try { if (editor.ShowDialog() != true || failure != null) throw failure ?? new InvalidOperationException("type editor did not accept"); draft = editor.Program; }
                finally { done = true; BrandDialog.Rehearse = previous; editor.Close(); }
            });
            var action = new ActionDefinition { Id = "typed", Name = "typed", Content = draft }; string path = Path.Combine(directory, ActionLibrary.FileName);
            new ActionLibrary(path).Save(new() { Actions = [action] }); var document = new ActionLibrary(path).Document; var loaded = document.Resolve(action.Id);
            var runtime = new ActionRuntime(); var host = new ActionFlowHost { OpenUrl = _ => { } }; var first = await runtime.RunAsync(loaded, host, document);
            var body = (ActionProgram)loaded.Content; body.Steps[0].Inputs["input"].Value = "$= 7L"; var wrong = await runtime.RunAsync(loaded, host, document);
            var captured = ActionCapturedValues.ReadVariable(body.Variables[0], ActionCapturedValues.FreezeVariable(body.Variables[0], 12));
            body.Variables[0].CSharpType = "Unavailable.Package.Widget"; ActionProgramValidator.Validate(body); var missing = await runtime.RunAsync(loaded, host, document);
            bool ok = edited && direction && first.Completed && first.Variables["n"] is int n && n == 6
                && !wrong.Completed && Equals(wrong.Variables["n"], 5) && wrong.Failure?.ExpressionError?.ReceiverVariable == "n"
                && captured is int c && c == 12 && !missing.Completed && missing.Failure?.ExpressionError?.VariableName == "n";
            return (ok, $"edit={edited}, ltr={direction}, exact={first.Completed}/{first.Variables.GetValueOrDefault("n")}, mismatch={!wrong.Completed}, capture={captured.GetType().Name}, missing={!missing.Completed}");
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }

    private static async Task<(bool Ok, string Log)> ExpressionCompletionCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-completion-check-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var assign = ActionModules.Create(ActionAssignment.Key); assign.Inputs["input"].Value = "$= {token}.Ty"; assign.Outputs["output"] = "n";
            ActionProgram draft = new() { Variables = [new() { Name = "token", Type = ActionValueType.Any, DefaultValue = "$= JObject.Parse(\"{\\\"name\\\":\\\"value\\\"}\")" }, new() { Name = "n", Type = ActionValueType.Any, DefaultValue = "pending" }], Steps = [assign] };
            bool offered = false, closed = false;
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var editor = new ActionProgramWindow(draft) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 };
                var previous = BrandDialog.Rehearse; bool done = false; Exception? failure = null;
                BrandDialog.Rehearse = dialog => { if (dialog.AnswerBox.Visibility == Visibility.Visible) dialog.AnswerBox.Text = "Newtonsoft.Json.Linq.JToken"; Click(dialog.OkBtn); };
                editor.Dispatcher.BeginInvoke(() => {
                    try
                    {
                        var tabs = (System.Windows.Controls.TabControl)editor.FindName("ProgramTabs"); tabs.SelectedIndex = 1;
                        ((System.Windows.Controls.DataGrid)editor.FindName("VariablesGrid")).SelectedIndex = 0; editor.Dispatcher.Invoke(() => { }, DispatcherPriority.DataBind);
                        Click((Button)editor.FindName("CSharpTypeButton")); tabs.SelectedIndex = 0; editor.UpdateLayout();
                        ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                        var previousStep = ActionStepParametersWindow.Rehearse;
                        ActionStepParametersWindow.Rehearse = dialog => {
                            editor.AdvancedParameters = true;
                            var field = ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<System.Windows.Controls.TextBox>().Single(item => Equals(item.Tag, "input")); field.Select(field.Text.Length, 0);
                            var assistance = ActionExpressionCompletion.Attach(field, () => editor.Program.Variables);
                            var command = (System.Windows.Input.RoutedCommand)field.InputBindings.OfType<System.Windows.Input.KeyBinding>().Single(binding => binding.Key == System.Windows.Input.Key.Space && binding.Modifiers == System.Windows.Input.ModifierKeys.Control).Command;
                            command.Execute(null, field); offered = assistance.Popup.IsOpen;
                            assistance.Items.SelectedItem = assistance.Items.Items.Cast<ActionScriptLanguage.Item>().Single(item => item.Name == "Type"); assistance.Accept(); closed = !assistance.Popup.IsOpen;
                            Click((Button)dialog.FindName("AcceptButton"));
                        };
                        try { editor.CreateStepParameterEditor().ShowDialog(); }
                        finally { ActionStepParametersWindow.Rehearse = previousStep; }
                        Click((Button)editor.FindName("SaveProgramButton"));
                    }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                After(editor, 8000, () => { if (!done) editor.Close(); });
                try { if (editor.ShowDialog() != true || failure != null) throw failure ?? new InvalidOperationException("completion editor did not accept"); draft = editor.Program; }
                finally { done = true; BrandDialog.Rehearse = previous; editor.Close(); }
            });
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [new() { Id = "hint", Name = "hint", Content = draft }] }); var document = new ActionLibrary(path).Document; var action = document.Resolve("hint");
            var runtime = new ActionRuntime(); var host = new ActionFlowHost { OpenUrl = _ => { } }; var first = await runtime.RunAsync(action, host, document);
            var body = (ActionProgram)action.Content; body.Steps[0].Inputs["input"].Value = "$= ((JToken){token}).Type"; var casted = await runtime.RunAsync(action, host, document);
            body.Variables[0].DefaultValue = "$= 12"; body.Steps[0].Inputs["input"].Value = "$= {token} + 1"; var changed = await runtime.RunAsync(action, host, document);
            // JObject's dynamic Type accesses a JSON field; a completion hint must not turn it into a CLR cast.
            bool ok = offered && closed && first.Completed && first.Variables["n"] == null
                && casted.Completed && Equals(casted.Variables["n"], Newtonsoft.Json.Linq.JTokenType.Object) && changed.Completed && Equals(changed.Variables["n"], 13);
            return (ok, $"offered={offered}, closed={closed}, member={first.Completed}/{first.Variables.GetValueOrDefault("n") ?? "null"}, cast={casted.Completed}/{casted.Variables.GetValueOrDefault("n")}, dynamic={changed.Completed}/{changed.Variables.GetValueOrDefault("n")}/{changed.Variables.GetValueOrDefault("n")?.GetType()}");
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }

    private static async Task<(bool Ok, string Log)> StepVariableEditorCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-step-variable-check-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            ActionProgram original = new() { Steps = [ActionModules.Create("sys:openUrl")] }; ActionProgram accepted = original;
            int edited = 0; bool readonlyView = false, readonlyWrite = false;
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                var previous = ActionVariableWindow.Rehearse; var editor = new ActionProgramWindow(original) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -32000 }; bool done = false; Exception? failure = null;
                ActionVariableWindow.Rehearse = dialog => {
                    edited++; ((System.Windows.Controls.TextBox)dialog.FindName("NameBox")).Text = edited == 1 ? "target" : "destination";
                    ((System.Windows.Controls.TextBox)dialog.FindName("DefaultBox")).Text = "https://example.invalid/step-variable"; Click((Button)dialog.FindName("SaveVariableButton"));
                };
                editor.Dispatcher.BeginInvoke(() => {
                    try
                    {
                        ((System.Windows.Controls.TreeViewItem)((System.Windows.Controls.TreeView)editor.FindName("StepTree")).Items[0]).IsSelected = true;
                        Click((Button)editor.FindName("AddSidebarVariableButton"));
                        var previousStep = ActionStepParametersWindow.Rehearse;
                        ActionStepParametersWindow.Rehearse = dialog => {
                            editor.AdvancedParameters = true;
                            ((System.Windows.Controls.StackPanel)editor.FindName("ParameterPanel")).Children.OfType<System.Windows.Controls.ComboBox>().Single(item => Equals(item.Tag, "url")).SelectedValue = "target";
                            Click((Button)dialog.FindName("AcceptButton"));
                        };
                        try { editor.CreateStepParameterEditor().ShowDialog(); }
                        finally { ActionStepParametersWindow.Rehearse = previousStep; }
                        ((System.Windows.Controls.ListBox)editor.FindName("SidebarVariables")).SelectedIndex = 0;
                        Click((Button)editor.FindName("EditSidebarVariableButton"));
                        Click((Button)editor.FindName("SaveProgramButton"));
                    }
                    catch (Exception error) { failure = error; editor.Close(); }
                }, DispatcherPriority.ApplicationIdle);
                After(editor, 8000, () => { if (!done) editor.Close(); });
                try { if (editor.ShowDialog() != true || failure != null) throw failure ?? new InvalidOperationException("variable editor did not accept"); accepted = editor.Program; }
                finally { done = true; ActionVariableWindow.Rehearse = previous; editor.Close(); }
                ActionVariableWindow.Rehearse = dialog => {
                    readonlyView = ((System.Windows.Controls.TextBox)dialog.FindName("NameBox")).IsReadOnly && ((Button)dialog.FindName("SaveVariableButton")).Visibility == Visibility.Collapsed;
                    ((System.Windows.Controls.TextBox)dialog.FindName("NameBox")).Text = "cannotSave"; Click((Button)dialog.FindName("SaveVariableButton")); dialog.Close();
                };
                var viewer = new ActionVariableWindow(accepted.Variables[0], readOnly: true, save: _ => readonlyWrite = true);
                try { viewer.ShowDialog(); }
                finally { ActionVariableWindow.Rehearse = previous; viewer.Close(); }
            });
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [new() { Id = "variables", Name = "variables", Content = accepted }] }); var document = new ActionLibrary(path).Document; var opened = new List<string>();
            var result = await new ActionRuntime().RunAsync(document.Resolve("variables"), new() { OpenUrl = opened.Add }, document);
            bool ok = edited == 2 && readonlyView && !readonlyWrite && original.Variables.Count == 0 && accepted.Variables.Single().Name == "destination"
                && accepted.Steps[0].Inputs["url"].Variable == "destination" && result.Completed && opened.SequenceEqual(new[] { "https://example.invalid/step-variable" });
            return (ok, $"edited={edited}, readonly={readonlyView}/{readonlyWrite}, bound={accepted.Steps[0].Inputs["url"].Variable}, run={result.Completed}");
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }

    private static async Task<(bool Ok, string Log)> ScriptForIteratorCheck()
    {
        const string source = "int Main()\n{\n int sum=0;\n for(int index=0,other=0;index<2;\n     index++,\n     other+=10)\n {\n  sum+=other;\n }\n return sum;\n}";
        var action = new ActionDefinition { Name = "for iterators", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } }; using var debug = new ActionScriptDebugSession(action.Id, source);
        debug.SetBreakpoint(5, true); debug.SetBreakpoint(6, true); var snapshots = new List<string>();
        debug.Changed += () =>
        {
            if (debug.State.Pause is not { } pause) return;
            snapshots.Add(pause.Variables.Single(value => value.Name == "index").Value?.Preview + "/" + pause.Variables.Single(value => value.Name == "other").Value?.Preview); debug.Resume(ActionDebugCommand.Continue);
        };
        var running = new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, ScriptDebug = debug });
        try { var result = await running.WaitAsync(TimeSpan.FromSeconds(12)); bool ok = result.Completed && Equals(result.ReturnValue, 10) && snapshots.SequenceEqual(new[] { "0/0", "1/0", "1/10", "2/10" }); return (ok, $"snapshots={string.Join(',', snapshots)}, return={result.ReturnValue}"); }
        finally { debug.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(12)); }
    }
    private static async Task<(bool Ok, string Log)> ScriptLoopConditionCheck()
    {
        const string source = "int Main()\n{\n int value=0;\n for(int index=0;index<3;index++)\n {\n  value++;\n }\n return value;\n}";
        var action = new ActionDefinition { Name = "loop condition", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } };
        using var debug = new ActionScriptDebugSession(action.Id, source); debug.SetBreakpoint(4, true); var values = new List<string?>(); int initializers = 0;
        debug.Changed += () =>
        {
            if (debug.State.Pause is not { } pause) return;
            if (!pause.Point.Id.EndsWith(":condition", StringComparison.Ordinal)) { if (pause.Point.Id.EndsWith(":statement", StringComparison.Ordinal)) initializers++; debug.Resume(ActionDebugCommand.Continue); return; }
            values.Add(pause.Variables.Single(value => value.Name == "index").Value?.Preview); debug.Resume(ActionDebugCommand.Continue);
        };
        var running = new ActionRuntime().RunAsync(action, new() { OpenUrl = _ => { }, ScriptDebug = debug });
        try
        {
            var result = await running.WaitAsync(TimeSpan.FromSeconds(12)); bool ok = result.Completed && Equals(result.ReturnValue, 3) && initializers == 1 && values.SequenceEqual(new[] { "0", "1", "2", "3" });
            return (ok, $"initializers={initializers}, values={string.Join(',', values)}, return={result.ReturnValue}");
        }
        finally { debug.Stop(); await running.WaitAsync(TimeSpan.FromSeconds(12)); }
    }
    private static async Task<(bool Ok, string Log)> ScriptEmbeddedDebugCheck()
    {
        const string source = "int Main()\n{\n int value = 1;\n if (value > 0)\n  value += 2;\n else\n  value += 4;\n return value;\n}";
        var action = new ActionDefinition { Name = "embedded source", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } };
        ActionScriptDebugSession? debug = null;
        Task<ActionFlowResult> Run(ActionDefinition value, ActionLibraryDocument document, ActionScriptRunOptions options)
        {
            debug = options.Debug;
            return new ActionRuntime().RunAsync(value, new() { OpenUrl = _ => { }, IsCancelled = options.IsCancelled, ScriptDebug = options.Debug, BeforeScriptForeground = options.BeforeForeground }, document);
        }
        var editor = new ActionScriptWindow(action, new() { Actions = [action] }, Run, new ProbeScriptDebugDesktop()) { ShowActivated = false };
        void Click(string name) => ((Button)editor.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Wait(Func<bool> ready)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
            while (!ready()) { if (editor.RunningTask?.IsCompleted == true) throw new InvalidOperationException("embedded source run ended before pause"); await Task.Delay(10, timeout.Token); }
        }
        try
        {
            var text = (ICSharpCode.AvalonEdit.TextEditor)editor.FindName("SourceBox"); text.TextArea.Caret.Line = 5; Click("BreakpointButton"); Click("RunButton");
            await Wait(() => debug?.State.Pause?.Point.Line == 5 && ((System.Windows.Controls.DataGrid)editor.FindName("DebugVariables")).Items.Count > 0);
            bool before = text.SelectedText.Trim() == "value += 2;" && debug!.State.Pause!.Variables.Any(value => value.Name == "value" && value.Value?.Preview == "1");
            var first = debug!.State.Pause!.Id; Click("StepOverButton");
            await Wait(() => debug.State.Pause is { } next && next.Id != first && next.Point.Line == 8 && text.SelectedText.Trim() == "return value;");
            bool after = debug.State.Pause!.Variables.Any(value => value.Name == "value" && value.Value?.Preview == "3");
            Click("RunButton"); await editor.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12)); bool returned = ((System.Windows.Controls.TextBox)editor.FindName("ResultBox")).Text == "3";
            return (before && after && returned, $"before={before}, after={after}, return={returned}");
        }
        finally { Click("StopButton"); if (editor.RunningTask is { } running) await running.WaitAsync(TimeSpan.FromSeconds(12)); editor.Close(); }
    }
    private sealed class SelfCheckScriptProcessExecutor(List<string> calls) : IActionScriptProcessExecutor
    {
        internal bool Disposed;
        public int Start(ActionScriptProcessLaunch request, Func<bool> cancelled) { calls.Add("start:" + string.Join("|", request.Arguments)); return 123; }
        public void Open(string target, Func<bool> cancelled) => calls.Add("open:" + target);
        public ProcResult Run(ActionScriptProcessRun request, Func<bool> cancelled, Action<string> warn) { calls.Add("run:" + request.TimeoutMs); return new(4, "portable output", "portable error"); }
        public void Dispose() => Disposed = true;
    }
    private static async Task<(bool Ok, string Log)> ScriptProcessRunCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-process-run-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            const string source = "object Main(){int pid=qk.Process.Start(\"owned.exe\",new[]{\"a b\",\"\"});qk.Process.Open(\"owned://target\");var value=qk.Process.Run(\"owned.exe\",timeoutMs:100);qk.State.Set(\"process-result\",value);return new{pid,result=value,saved=qk.State.Get<object>(\"process-result\")};}";
            var action = new ActionDefinition { Id = "portable-process-run", Name = "portable process run", Content = new ScriptOperation { Source = source } };
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [action] }); var document = new ActionLibrary(path).Document;
            var calls = new List<string>(); var executors = new List<SelfCheckScriptProcessExecutor>();
            var result = await new ActionRuntime().RunAsync(document.Actions.Single(), new() { OpenUrl = _ => { }, CreateScriptProcessExecutor = () => { var executor = new SelfCheckScriptProcessExecutor(calls); executors.Add(executor); return executor; } }, document);
            if (!result.Completed) return (false, result.Failure?.Error ?? "process run did not complete");
            using var data = System.Text.Json.JsonDocument.Parse((string)result.ReturnValue!); var value = data.RootElement;
            bool returned = value.GetProperty("pid").GetInt32() == 123 && value.GetProperty("result").GetProperty("exitCode").GetInt32() == 4
                && value.GetProperty("result").GetProperty("standardOutput").GetString() == "portable output" && value.GetProperty("result").GetProperty("standardError").GetString() == "portable error";
            bool state = value.GetProperty("saved").GetProperty("exitCode").GetInt32() == 4;
            bool lifecycle = calls.SequenceEqual(new[] { "start:a b|", "open:owned://target", "run:100" }) && executors.Count == 3 && executors.All(executor => executor.Disposed);
            return (returned && state && lifecycle, $"return={returned}, state={state}, lifecycle={lifecycle}");
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    private static (bool Ok, string Log) ScriptProcessContextCheck()
    {
        var identity = new Native.NormalProcessIdentity(7, "desktop", false, 0x2000);
        bool eligibility = Native.ActionScriptProcessTokens.Eligible(identity, 7, "desktop")
            && !Native.ActionScriptProcessTokens.Eligible(identity with { Elevated = true }, 7, "desktop")
            && !Native.ActionScriptProcessTokens.Eligible(identity, 7, "other");
        var handle = new Microsoft.Win32.SafeHandles.SafeAccessTokenHandle(0);
        var token = new Native.NormalProcessToken(handle, identity); bool selected = false;
        Native.ActionScriptLaunchNative.StartWithContext(new("owned.exe"), () => token, _ => throw new InvalidOperationException("wrong context"),
            (_, actual) => { selected = ReferenceEquals(actual, token) && !handle.IsClosed; return null; });
        bool quotes = Native.ActionScriptTokenLaunch.Quote("") == "\"\"" && Native.ActionScriptTokenLaunch.Quote("a b\\") == "\"a b\\\\\"";
        return (eligibility && selected && handle.IsClosed && quotes, $"eligibility={eligibility}, selected={selected}, released={handle.IsClosed}, quotes={quotes}");
    }
    private sealed class SelfCheckKillTarget(int pid, bool protectedTarget = false, bool denied = false) : IActionScriptProcessKillTarget
    {
        internal int Calls;
        public int Pid => pid;
        public int SessionId => 7;
        public string Name => "portable-owned";
        public bool HasExited => false;
        public bool IsProtected => protectedTarget;
        public bool Terminate() { Calls++; if (denied) throw new UnauthorizedAccessException("portable denied"); return true; }
    }
    private sealed class SelfCheckProcessKiller(params SelfCheckKillTarget[] targets) : IActionScriptProcessKiller
    {
        internal bool Disposed;
        public int SessionId => 7;
        public IReadOnlyList<IActionScriptProcessKillTarget> Find(int? pid, string? name) => targets;
        public void Dispose() => Disposed = true;
    }
    private static async Task<(bool Ok, string Log)> ScriptProcessKillCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-process-kill-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var action = new ActionDefinition { Id = "portable-process-kill", Name = "portable process kill", Content = new ScriptOperation { Source = "int Main()=>qk.Process.Kill(\"portable-owned.exe\");" } };
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [action] }); var document = new ActionLibrary(path).Document;
            var denied = new SelfCheckKillTarget(101, denied: true); var accepted = new SelfCheckKillTarget(102); var source = new SelfCheckProcessKiller(denied, accepted);
            var result = await new ActionRuntime().RunAsync(document.Actions.Single(), new() { OpenUrl = _ => { }, CreateScriptProcessKiller = _ => source }, document);
            bool partial = result.Completed && Equals(result.ReturnValue, 1) && denied.Calls == 1 && accepted.Calls == 1 && source.Disposed;
            var untouched = new SelfCheckKillTarget(103); var protectedTarget = new SelfCheckKillTarget(104, protectedTarget: true); var guarded = new SelfCheckProcessKiller(untouched, protectedTarget);
            var refused = await new ActionRuntime().RunAsync(document.Actions.Single(), new() { OpenUrl = _ => { }, CreateScriptProcessKiller = _ => guarded }, document);
            bool protection = refused.Failure?.ScriptError is { Code: "INVALID_ARGUMENT", OperationId: "Process.Kill" } && untouched.Calls == 0 && protectedTarget.Calls == 0 && guarded.Disposed;
            bool deniedCritical = Native.ActionScriptKillNative.DiscoveryError(5, "csrss") is ActionScriptProcessException { Code: "INVALID_ARGUMENT" };
            return (partial && protection && deniedCritical, $"partial={partial}, protection={protection}, deniedCritical={deniedCritical}");
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    private sealed class SelfCheckDefaultEndpoint(string id) : Native.IActionAudioEndpoint
    {
        internal bool Disposed;
        public string Id => id;
        public string Name => "portable endpoint";
        public string State => "Active";
        public string Icon => "";
        public bool Mute { get => throw new InvalidOperationException(); set => throw new InvalidOperationException(); }
        public double Volume { get => throw new InvalidOperationException(); set => throw new InvalidOperationException(); }
        public double Peak => throw new InvalidOperationException();
        public void Dispose() => Disposed = true;
    }
    private sealed class SelfCheckDefaultPolicy : Native.IActionAudioDefaultPolicy
    {
        internal string? Id;
        internal NAudio.CoreAudioApi.Role Role;
        internal bool Disposed;
        public void SetDefault(string id, NAudio.CoreAudioApi.Role role) { Id = id; Role = role; }
        public void Dispose() => Disposed = true;
    }
    private static async Task<(bool Ok, string Log)> AudioDefaultCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-audio-default-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var set = ActionModules.Create(ActionAudio.Key); set.Inputs["operation"].Value = "SetDefaultDeviceById"; set.Inputs["id"].Value = "$= {id}"; set.Outputs["isSuccess"] = "ok";
            var query = ActionModules.Create(ActionAudio.Key); query.Inputs["operation"].Value = "GetInputDefaultDevice"; query.Outputs["deviceId"] = "current";
            var body = new ActionProgram { Variables = [new() { Name = "id", DefaultValue = "portable-input" }, new() { Name = "current" }, new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [set, query] };
            var action = new ActionDefinition { Name = "portable default audio", Content = body }; string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [action] }); var document = new ActionLibrary(path).Document;
            var endpoint = new SelfCheckDefaultEndpoint("portable-input"); var policy = new SelfCheckDefaultPolicy(); int calls = 0;
            var result = await new ActionRuntime().RunAsync(document.Resolve(action.Id), new() { OpenUrl = _ => { }, AudioControl = (request, cancelled) => {
                calls++;
                if (request.Operation == "SetDefaultDeviceById") { Native.ActionAudioDefault.Apply(request.Id, _ => endpoint, () => policy, () => { if (cancelled()) throw new OperationCanceledException(); }); return new(true, []); }
                return new(true, [new(policy.Id!, "portable endpoint", "Active")]);
            } }, document);
            using var license = typeof(App).Assembly.GetManifestResourceStream("Clockwork.EarTrumpet.License.txt");
            bool licensed = license != null && new StreamReader(license).ReadToEnd().Contains("The MIT License");
            bool flow = result.Completed && Equals(result.Variables["ok"], true) && Equals(result.Variables["current"], "portable-input") && calls == 2;
            bool ownership = endpoint.Disposed && policy.Disposed && policy.Role == NAudio.CoreAudioApi.Role.Multimedia;
            return (flow && ownership && licensed, $"flow={flow}, ownership={ownership}, license={licensed}");
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    private async Task<(bool Ok, string Log)> SelectPlacementCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-select-placement-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var first = new ActionRuntime(); var second = new ActionRuntime();
        try
        {
            var step = ActionModules.Create(ActionSelect.Key); step.Inputs["items"].Value = "First|a\nSecond|b"; step.Inputs["winLocation"].Value = "Manual";
            step.Inputs["maxWinSize"].Value = "$= \"20,30,520,350\""; step.Inputs["keepLastPos"].Value = "6"; step.Inputs["topMost"].Value = "false"; step.Inputs["enableQuickConfirm"].Value = "false"; step.Outputs["textValue"] = "selected";
            var action = new ActionDefinition { Name = "portable position", Content = new ActionProgram { Variables = [new() { Name = "selected" }], Steps = [step] } };
            string library = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(library).Save(new() { Actions = [action] }); var document = new ActionLibrary(library).Document;
            string state = Path.Combine(directory, ActionStateValues.FileName); first.StateValues.Load(state); int calls = 0; bool restored = false;
            var host = new ActionFlowHost { OpenUrl = _ => { }, SavedActionIds = new HashSet<string> { action.Id }, ReadSelection = (request, cancelled) => Dispatcher.Invoke(() => {
                if (request.Location != "Manual" || request.MaxSize != "20,30,520,350") throw new InvalidOperationException("manual input pipeline");
                bool previous = request.Memory.Get(request.MemoryKey) is { Width: > 0, Height: > 0 };
                if (++calls == 1 && previous) throw new InvalidOperationException("unexpected initial position"); if (calls == 2) restored = previous;
                return DriveActionDialog<ActionSelectWindow, ActionSelectReply>(() => ActionSelectWindow.Prompt(request, cancelled, manageForeground: false), window => {
                    ((System.Windows.Controls.ListBox)window.FindName("ItemsList")).SelectedIndex = 1; Click((Button)window.FindName("AcceptButton"));
                });
            }) };
            var one = await first.RunAsync(document.Resolve(action.Id), host, document); first.StateValues.Flush(); second.StateValues.Load(state);
            var two = await second.RunAsync(document.Resolve(action.Id), host, document);
            var layout = ActionSelectLayout.Build(new("single", "", "", [], [], "Manual", "20,30,520,350", "0", 0, false, false, "0", "", "NO_CONTROL", false, false, false, false, [], 12, "", 16, ""), null, new(-1920, 0, 1920, 1080), 1.5, 1.5, 560, 420);
            bool geometry = layout.ManualPosition == new System.Drawing.Point(-1890, 45) && layout.Width == 500 && layout.Height == 320;
            bool flow = one.Completed && two.Completed && Equals(two.Variables["selected"], "b") && restored && calls == 2;
            return (flow && geometry, $"flow={flow}, geometry={geometry}, restored={restored}");
        }
        finally { first.StateValues.Retire(); second.StateValues.Retire(); foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    private sealed class SelfCheckNotificationText(List<string> calls) : IActionTextOutputSession
    {
        public IDisposable EnterPaste() => new MemoryStream();
        public void Prepare() => calls.Add("prepare");
        public void CheckTarget() { }
        public void ClipboardReady() { }
        public void Paste() => calls.Add("paste");
        public void Text(string scalar) => calls.Add("text:" + scalar);
        public void Return() => calls.Add("return");
        public void Dispose() => calls.Add("dispose");
    }
    private async Task<(bool Ok, string Log)> NotificationInputCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-notify-input-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var step = ActionModules.Create(ActionNotification.Key); step.Inputs["msg"].Value = "message"; step.Inputs["durationSeconds"].Value = "-1";
            step.Inputs["clickAction"].Variable = "buttons";
            var action = new ActionDefinition { Name = "notification input", Content = new ActionProgram { Variables = [new() { Name = "buttons", DefaultValue = "@buttons\nType|operation=inputtext&data=%5Es%F0%9F%99%82\nKeys|operation=sendkeys&data=%5Es" }], Steps = [step] } };
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [action] }); var document = new ActionLibrary(path).Document;
            ActionNotificationRequest? request = null;
            var result = await new ActionRuntime().RunAsync(document.Actions.Single(), new() { OpenUrl = _ => { }, ShowNotification = (value, _) => request = value }, document);
            if (!result.Completed || request == null) return (false, result.Failure?.Error ?? "notification missing");
            return Dispatcher.Invoke(() => {
                var calls = new List<string>(); using var center = new ActionNotificationCenter(false, () => new(0, 0, 1600, 1600));
                void Execute(ActionNotificationRequest _, ActionNotificationCommand command) => Engine.ActionNotificationInput.Execute(command, () => new SelfCheckNotificationText(calls),
                    (value, _) => calls.Add("write:" + value.Text), (value, _) => calls.Add("send:" + value), _ => true, () => false);
                var first = center.Show(request, "TopLeft", 0, Execute)!; var snapshot = first.Snapshot(); first.Close();
                var replay = center.Replay(snapshot, Execute); bool deferred = calls.Count == 0;
                Click((Button)((System.Windows.Controls.WrapPanel)replay.FindName("Buttons")).Children[0]);
                bool typed = calls.SequenceEqual(new[] { "prepare", "text:^", "text:s", "text:🙂", "dispose" }) && center.Windows.Count == 0;
                calls.Clear(); replay = center.Replay(snapshot, Execute); Click((Button)((System.Windows.Controls.WrapPanel)replay.FindName("Buttons")).Children[1]);
                bool keys = calls.SequenceEqual(new[] { "send:^s" }) && center.Windows.Count == 0;
                calls.Clear(); Engine.ActionNotificationInput.Execute(new("paste", "portable"), () => new SelfCheckNotificationText(calls),
                    (value, _) => calls.Add("write:" + value.Text), null, _ => true, () => false);
                bool paste = calls.SequenceEqual(new[] { "prepare", "write:portable", "paste", "dispose" });
                return (deferred && typed && keys && paste, $"deferred={deferred}, typed={typed}, keys={keys}, paste={paste}");
            });
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    private async Task<(bool Ok, string Log)> NotificationFilesCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-notify-files-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            string file = Path.Combine(directory, "owned &+.txt"), imagePath = Path.Combine(directory, "owned.png"); File.WriteAllText(file, "portable");
            var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[] { 30, 20, 10, 255 }, 4);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using (var stream = File.Create(imagePath)) encoder.Save(stream);
            var step = ActionModules.Create(ActionNotification.Key); step.Inputs["msg"].Value = "files"; step.Inputs["durationSeconds"].Value = "-1"; step.Inputs["clickAction"].Variable = "buttons";
            var action = new ActionDefinition { Name = "notification files", Content = new ActionProgram { Variables = [new() { Name = "buttons", DefaultValue = "@buttons\nFile|operation=pastefile&data=" + Uri.EscapeDataString(file) + "\nImage|operation=pasteimage&data=" + Uri.EscapeDataString(imagePath) }], Steps = [step] } };
            string library = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(library).Save(new() { Actions = [action] }); var document = new ActionLibrary(library).Document;
            ActionNotificationRequest? request = null;
            var result = await new ActionRuntime().RunAsync(document.Actions.Single(), new() { OpenUrl = _ => { }, ShowNotification = (value, _) => request = value }, document);
            if (!result.Completed || request == null) return (false, result.Failure?.Error ?? "file notification missing");
            return Dispatcher.Invoke(() => {
                var calls = new List<string>(); int loaded = 0; bool formats = true;
                using var center = new ActionNotificationCenter(false, () => new(0, 0, 1600, 1600));
                void Execute(ActionNotificationRequest _, ActionNotificationCommand command) => Engine.ActionNotificationInput.Execute(command, () => new SelfCheckNotificationText(calls),
                    (value, _) => {
                        var payloads = Engine.ActionClipboardWriteEncoding.Build(value, 65001, () => false);
                        formats &= value.Type == "files" ? payloads[0].StandardFormat == 15 && value.Files!.Single() == file
                            : value.Type == "image" && value.Image!.IsFrozen && value.Image.PixelWidth == 1 && payloads[0].Name == "PNG";
                        calls.Add("write:" + value.Type);
                    }, null, _ => true, () => false, (value, stopped) => { loaded++; return Engine.ActionNotificationFiles.Prepare(value, stopped); });
                var first = center.Show(request, "TopLeft", 0, Execute)!; var snapshot = first.Snapshot(); first.Close();
                var replay = center.Replay(snapshot, Execute); bool deferred = loaded == 0 && calls.Count == 0;
                Click((Button)((System.Windows.Controls.WrapPanel)replay.FindName("Buttons")).Children[0]);
                bool filePaste = calls.SequenceEqual(new[] { "prepare", "write:files", "paste", "dispose" }) && center.Windows.Count == 0;
                calls.Clear(); replay = center.Replay(snapshot, Execute); Click((Button)((System.Windows.Controls.WrapPanel)replay.FindName("Buttons")).Children[1]);
                bool imagePaste = calls.SequenceEqual(new[] { "prepare", "write:image", "paste", "dispose" }) && center.Windows.Count == 0 && loaded == 2;
                var reveal = Engine.ActionSiteMapHost.PrepareReveal(file); bool shell = reveal.FileName == "explorer.exe" && reveal.Arguments == "/select,\"" + file + "\"";
                return (deferred && filePaste && imagePaste && formats && shell, $"deferred={deferred}, file={filePaste}, image={imagePaste}, formats={formats}, reveal={shell}");
            });
        }
        finally { foreach (string path in Directory.GetFiles(directory)) File.Delete(path); Directory.Delete(directory); }
    }
    private async Task<(bool Ok, string Log)> NotificationActionCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-notify-action-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        var original = new ActionRuntime(); RunOrchestrator? runner = null; ActionNotificationCenter? center = null;
        try
        {
            const string raw = "  +%20&=\r\n$= literal 中文🙂  ";
            var target = new ActionDefinition { Id = "notify-target", Name = "notification target", Content = new ScriptOperation { Source = "string Main(string quicker_in_param=\"\",int count=7)=>qk.Context.Input+\"|\"+quicker_in_param+\"|\"+count+\"|\"+(qk.Context.Text??\"<null>\")+\"|\"+qk.Context.Trigger;" } };
            var step = ActionModules.Create(ActionNotification.Key); step.Inputs["msg"].Value = "action"; step.Inputs["durationSeconds"].Value = "-1"; step.Inputs["clickAction"].Variable = "buttons";
            var source = new ActionDefinition { Name = "notification source", Content = new ActionProgram { Variables = [new() { Name = "buttons", DefaultValue = "@button\nRun|operation=action&action=" + target.Id + "&data=" + Uri.EscapeDataString(raw) }], Steps = [step] } };
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [source, target] }); var document = new ActionLibrary(path).Document;
            ActionNotificationRequest? request = null; var sourceResult = await original.RunAsync(document.Resolve(source.Id), new() { OpenUrl = _ => { }, ShowNotification = (value, _) => request = value }, document);
            if (!sourceResult.Completed || request == null) return (false, sourceResult.Failure?.Error ?? "action notification missing"); original.StateValues.Retire();
            runner = new(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => document }; Task<ActionFlowResult>? pending = null;
            bool deferred = Dispatcher.Invoke(() => {
                center = new(false, () => new(0, 0, 1600, 1600));
                void Execute(ActionNotificationRequest current, ActionNotificationCommand command) => Engine.ActionNotificationAction.Execute(current, command, document,
                    (id, invocation, input) => pending = runner.RunLibraryAsync(document.Resolve(id), new() { OpenUrl = _ => throw new Exception("no browser"), Invocation = invocation,
                        PromptScriptParameters = true, ReadScriptParameters = (_, _) => throw new Exception("notification must not open Main form") }, document: document, inputParameter: input));
                var first = center.Show(request, "TopLeft", 0, Execute)!; var snapshot = first.Snapshot(); first.Close(); var replay = center.Replay(snapshot, Execute); bool notRun = pending == null;
                Click((Button)((System.Windows.Controls.WrapPanel)replay.FindName("Buttons")).Children[0]); return notRun && center.Windows.Count == 0;
            });
            if (pending == null) return (false, "button did not dispatch"); var result = await pending.WaitAsync(TimeSpan.FromSeconds(10));
            bool input = Equals(result.ReturnValue, raw + "|" + raw + "|7|<null>|other"), origin = result.Invocation?.Source == ActionEntrySource.Notification && result.Invocation.SourceId == source.Id;
            return (deferred && result.Completed && input && origin, $"deferred={deferred}, completed={result.Completed}, input={input}, origin={origin}, error={result.Failure?.Error}");
        }
        finally { if (center != null) Dispatcher.Invoke(center.Dispose); runner?.Retire(); original.StateValues.Retire(); foreach (string path in Directory.GetFiles(directory)) File.Delete(path); Directory.Delete(directory); }
    }
    private sealed class SelfCheckInputScriptSession : IActionInputScriptSession
    {
        internal readonly List<ActionInputScriptInstruction> Rows = [];
        internal bool Stopped, Disposed, Fail;
        public void Execute(ActionInputScriptInstruction row)
        {
            Rows.Add(row); Stopped = true;
            if (Fail && row.Kind == ActionInputScriptKind.Delay) throw new IOException("injected sequence failure");
        }
        public void Dispose() => Disposed = true;
    }
    private static (bool Ok, string Log) InputScriptKernelCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-input-script-core-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            string source = string.Join('\n', new[] { "input:hello 中文🙂", @"input2:a\tb\r\nc", "sendkeys:{LEFT 2}", "delay:200", "paste:literal",
                "keydown:Ctrl", "keypress:S", "keyup:Ctrl", "hotkey:Ctrl+Alt+D1", "moveto:50%,50%", "move:10,-10", "click:left", "dbclick:right",
                "down:x2", "up:x2", "wheel:1", "wheeldelta:-60", "hwheel:-1", "hwheeldelta:60", @"pastefile:C:\missing one;D:\missing two", @"pasteimage:C:\missing.png" });
            string path = Path.Combine(directory, "source.txt"); File.WriteAllText(path, source); var plan = ActionInputScript.Parse(File.ReadAllText(path));
            var session = new SelfCheckInputScriptSession(); var result = ActionInputScript.Execute(plan, () => session, () => session.Stopped);
            bool coverage = plan.Instructions.Select(i => i.Kind).Distinct().Order().SequenceEqual(Enum.GetValues<ActionInputScriptKind>().Order());
            bool full = result.Success && Equals(result.Outputs["isSuccess"], true) && session.Rows.Count == plan.Instructions.Count && session.Disposed && session.Stopped;
            bool text = plan.Instructions[1].Text == "a\tb\r\nc", located = false;
            try { ActionInputScript.Parse("input:x;;keydown:F1"); }
            catch (ActionInputScriptException error) { located = error.Line == 2 && error.Offset == "input:x;;".Length; }
            var failedSession = new SelfCheckInputScriptSession { Fail = true }; var failed = ActionInputScript.Execute(plan, () => failedSession, () => false);
            bool failure = !failed.Success && Equals(failed.Outputs["isSuccess"], false) && failedSession.Rows.Count == 4 && failedSession.Disposed && failed.Error!.Contains("data:4", StringComparison.Ordinal)
                && failed.ExpressionError is { Stage: ActionExpressionStage.Runtime, Fragment: "delay:200", InnerException: ActionInputScriptException { Line: 4 } };
            return (coverage && full && text && located && failure, $"coverage={coverage}, admitted={full}, text={text}, located={located}, cleanup={failure}");
        }
        finally { foreach (string path in Directory.GetFiles(directory)) File.Delete(path); Directory.Delete(directory); }
    }
    private sealed class SelfCheckInputNative : Native.IInputScriptPlatform
    {
        internal readonly HashSet<int> Buttons = [];
        internal readonly List<(int Delta, bool Horizontal)> Wheels = [];
        internal bool Stopped, Shutdown, Emergency, Disposed, Sta, Foreground;
        internal ActionMousePoint Point = new(100, 50);
        internal Native.IInputScriptPlatform Worker() { Sta = Thread.CurrentThread.GetApartmentState() == ApartmentState.STA; Foreground = !Thread.CurrentThread.IsBackground; return this; }
        public IDisposable Clipboard(Func<bool> cancelled) => Native.ActionClipboardGate.Enter(cancelled);
        public bool Enter(Func<bool> cancelled) => Native.InjectionLock.Enter(cancelled);
        public void Exit() => Native.InjectionLock.Exit(true);
        public Native.ITextOutputPlatform TextPlatform() => throw new InvalidOperationException("this portable fixture must not send keyboard input");
        public ushort[] HeldModifiers() => [];
        public bool KeyDown(ushort key) => false;
        public uint Keys(ushort[] down, ushort[] up) => throw new InvalidOperationException("unexpected keyboard cleanup");
        public uint UnicodeUp(string text) => throw new InvalidOperationException("unexpected Unicode cleanup");
        public ActionMousePoint Position() => Point;
        public ActionMousePoint PrimarySize() => new(1920, 1080);
        public void Move(ActionMousePoint position) => Point = position;
        public bool MouseDown(int button) => Buttons.Contains(button);
        public uint Click(int button, int count) => throw new InvalidOperationException("unexpected click");
        public uint MouseButton(int button, bool down) { if (down) Buttons.Add(button); else Buttons.Remove(button); return 1; }
        public uint Wheel(int delta, bool horizontal) { Wheels.Add((delta, horizontal)); return 1; }
        public void SendKeys(string text) => throw new InvalidOperationException("unexpected SendKeys");
        public void Wait(int ms) { Stopped = true; if (Emergency) Shutdown = true; }
        public void Write(ActionClipboardWriteRequest request, Func<bool> cancelled) => throw new InvalidOperationException("unexpected clipboard");
        public ActionClipboardWriteRequest Files(IReadOnlyList<string> paths, bool image, Func<bool> cancelled) => throw new InvalidOperationException("unexpected file access");
        public void Dispose() => Disposed = true;
    }
    private static async Task<(bool Ok, string Log)> InputScriptNativeCheck()
    {
        var platform = new SelfCheckInputNative();
        var plan = ActionInputScript.Parse("moveto:50%,25%\ndown:x2\ndelay:100\nup:x2\nwheel:2\nwheeldelta:-1\nhwheeldelta:60");
        var result = await Native.ActionInputScriptRunner.RunAsync(plan, () => platform.Stopped, () => platform.Shutdown, platform.Worker).WaitAsync(TimeSpan.FromSeconds(10));
        bool completed = result.Success && platform.Stopped && platform.Disposed && platform.Sta && platform.Foreground && platform.Buttons.Count == 0;
        bool units = platform.Point == new ActionMousePoint(960, 270) && platform.Wheels.SequenceEqual(new[] { (240, false), (-1, false), (60, true) });
        var emergency = new SelfCheckInputNative { Emergency = true }; bool aborted = false;
        try { await Native.ActionInputScriptRunner.RunAsync(ActionInputScript.Parse("down:left\ndelay:1000\nup:left"), () => false, () => emergency.Shutdown, emergency.Worker).WaitAsync(TimeSpan.FromSeconds(10)); }
        catch (OperationCanceledException) { aborted = emergency.Disposed && emergency.Buttons.Count == 0; }
        return (completed && units && aborted, $"worker={completed}, delta={units}, emergency={aborted}");
    }
    private static async Task<(bool Ok, string Log)> InputScriptWiringCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-input-wiring-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try {
            var step = ActionModules.Create(ActionInputScript.Key); step.Inputs["data"].Value = "move:2,3\nwheel:1"; step.Outputs["isSuccess"] = "ok";
            var action = new ActionDefinition { Name = "sequence", Content = new ActionProgram { Variables = [new() { Name = "ok", Type = ActionValueType.Boolean }], Steps = [step] } };
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [action] });
            var saved = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)).Document; var api = new SelfCheckInputNative();
            var work = new Native.ActionInputScriptWork((plan, cancelled, shutdown) => Native.ActionInputScriptRunner.RunAsync(plan, cancelled, shutdown, api.Worker));
            var result = await Task.Run(() => new ActionRuntime().Run(saved.Resolve(action.Id), new() { OpenUrl = _ => throw new InvalidOperationException(), RunInputScript = (plan, cancelled) => work.RunAsync(plan, cancelled, () => false).GetAwaiter().GetResult() }, saved));
            bool flow = result.Completed && Equals(result.Variables["ok"], true) && api.Disposed;
            var pending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var request = new ActionNotificationRequest("Info", "sequence", "", "BottomCenter", 0, 0, false, "", ActionNotification.Click("@button\nRun|operation=inputscript&data=input%3Ax", "sequence"), "source");
            using var center = new ActionNotificationCenter(placeWindows: false, workArea: () => new(0, 0, 1600, 1600));
            var window = center.ShowAsync(request, "TopLeft", 0, (_, command) => command.InputScript != null ? pending.Task : throw new InvalidOperationException())!;
            var click = window.ExecuteAsync(request.Click.Buttons.Select(button => button.Command).ToArray()); bool waiting = !click.IsCompleted && window.IsVisible;
            pending.SetResult(); await click; bool closed = center.Windows.Count == 0;
            return (flow && waiting && closed, $"saved-flow={flow}, async-click={waiting}, closed={closed}");
        } finally { Directory.Delete(directory, true); }
    }
    private sealed class SelfCheckScriptProcesses : IActionScriptProcessSource, IActionScriptProcessLease
    {
        internal bool Disposed; private int _samples;
        public int SessionId => 7;
        public int ProcessorCount => 2;
        public int Pid => 1;
        public string Name => "portable-process";
        public IReadOnlyList<IActionScriptProcessLease> Enumerate(string? name) => [this];
        public string ReadPath() => @"C:\owned\portable-process.exe";
        public DateTimeOffset? ReadStartedAt() => new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.FromHours(8));
        public ActionScriptProcessCounters ReadUsage() => new(++_samples * 1000000L, _samples * 1024L);
        public void Dispose() => Disposed = true;
    }
    private static async Task<(bool Ok, string Log)> ScriptProcessQueryCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-script-process-self-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            const string source = "object Main(){var list=qk.Process.List(\"portable-process.exe\");var usage=qk.Process.ListUsage(1,\"cpu\",\"portable-process\");qk.State.Set(\"process-query\",list);return new{pid=list[0].Pid,name=list[0].Name,cpu=usage[0].CpuPercent,memory=usage[0].MemoryBytes,saved=qk.State.Get<object>(\"process-query\")};}";
            var action = new ActionDefinition { Id = "portable-process-query", Name = "portable process query", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } };
            string path = Path.Combine(directory, ActionLibrary.FileName); new ActionLibrary(path).Save(new() { Actions = [action] }); var document = new ActionLibrary(path).Document;
            long clock = 0; var sources = new List<SelfCheckScriptProcesses>();
            var result = await new ActionRuntime().RunAsync(document.Actions.Single(), new() { OpenUrl = _ => { }, MonotonicMilliseconds = () => clock,
                Wait = milliseconds => { clock += milliseconds; return true; }, CreateScriptProcessSource = _ => { var process = new SelfCheckScriptProcesses(); sources.Add(process); return process; } }, document);
            if (!result.Completed) return (false, result.Failure?.Error ?? "process query did not complete");
            using var data = System.Text.Json.JsonDocument.Parse((string)result.ReturnValue!); var value = data.RootElement;
            bool info = value.GetProperty("pid").GetInt32() == 1 && value.GetProperty("name").GetString() == "portable-process";
            bool usage = value.GetProperty("cpu").GetDouble() == 10 && value.GetProperty("memory").GetInt64() == 2048 && clock == 500;
            bool saved = value.GetProperty("saved")[0].GetProperty("pid").GetInt32() == 1;
            bool disposed = sources.Count == 2 && sources.All(process => process.Disposed);
            return (info && usage && saved && disposed, $"info={info}, usage={usage}, state={saved}, disposed={disposed}");
        }
        finally { foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory); }
    }
    private static async Task<(bool Ok, string Log)> ScriptBreakpointOptionsCheck()
    {
        var editor = ScriptDebugSample(0, options: true);
        void Click(string name) => ((Button)editor.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        try
        {
            var variables = (System.Windows.Controls.DataGrid)editor.FindName("DebugVariables");
            bool paused = variables.Items.Count > 0;
            Click("RunButton"); await editor.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12));
            bool returned = ((System.Windows.Controls.TextBox)editor.FindName("ResultBox")).Text == "3";
            var logs = ((System.Windows.Controls.ListBox)editor.FindName("LogList")).Items.Cast<string>().ToArray();
            bool logged = logs.SequenceEqual(new[] { "info: helper" });
            return (paused && returned && logged, $"pause={paused}, return={returned}, log={logged}");
        }
        finally { Click("StopButton"); if (editor.RunningTask is { } task) await task.WaitAsync(TimeSpan.FromSeconds(12)); editor.Close(); }
    }
    private static async Task<(bool Ok, string Log)> ScriptDebugEditorCheck()
    {
        ActionScriptWindow? editor = null, blocked = null;
        void Click(ActionScriptWindow window, string name) => ((Button)window.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task Wait(Func<bool> ready)
        { using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12)); while (!ready()) await Task.Delay(10, timeout.Token); }
        try
        {
            editor = ScriptDebugSample(1);
            bool snapshot = ((System.Windows.Controls.DataGrid)editor.FindName("DebugVariables")).IsReadOnly
                && ((System.Windows.Controls.DataGrid)editor.FindName("DebugVariables")).Items.Count > 0;
            Click(editor, "StepIntoButton");
            await Wait(() => ((System.Windows.Controls.ListBox)editor.FindName("DebugStack")).Items.Count == 2);
            Click(editor, "RunButton"); await editor.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12));
            bool returned = ((System.Windows.Controls.TextBox)editor.FindName("ResultBox")).Text == "3";
            blocked = ScriptDebugSample(0, true);
            bool waiting = ((Button)blocked.FindName("RetryForegroundButton")).Visibility == Visibility.Visible
                && !((Button)blocked.FindName("StepIntoButton")).IsEnabled;
            Click(blocked, "StopButton"); await blocked.RunningTask!.WaitAsync(TimeSpan.FromSeconds(12));
            bool stopped = ((TextBlock)blocked.FindName("StatusText")).Text == Strings.Get("Trace_Cancelled");
            return (snapshot && returned && waiting && stopped, $"snapshot={snapshot}, return={returned}, blocked={waiting}, stopped={stopped}");
        }
        finally
        {
            foreach (var window in new[] { editor, blocked }.OfType<ActionScriptWindow>())
            {
                Click(window, "StopButton"); if (window.RunningTask is { } task) await task.WaitAsync(TimeSpan.FromSeconds(12)); window.Close();
            }
        }
    }
    private static async Task<(bool Ok, string Log)> ScriptSourceDebugCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-source-debug-check-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        const string source = "int Main()\n{\n int value = 2;\n return Add(value);\n}\nint Add(int value)\n{\n return value + 1;\n}";
        var action = new ActionDefinition { Id = "portable-source-debug", Name = "portable source debug", Content = new ScriptOperation { Source = source, TimeoutSeconds = 0 } }; var document = new ActionLibraryDocument { Actions = [action] };
        using var session = new ActionScriptDebugSession(action.Id, source); session.SetBreakpoint(4, true); int pauses = 0; bool caller = false, helper = false; ActionLibraryWindow? window = null;
        session.Changed += () => {
            if (session.State.Pause is not { } pause) return;
            pauses++;
            if (pauses == 1) { caller = pause.Point.Line == 4 && pause.Stack.Count == 1 && pause.Variables.Any(item => item.Name == "value" && item.Value?.Preview == "2"); session.Resume(ActionDebugCommand.Into); }
            else { helper = pause.Point.Line == 8 && pause.Stack.Select(item => item.Method).SequenceEqual(new[] { "Add", "Main" }); session.Resume(ActionDebugCommand.Continue); }
        };
        Task<ActionFlowResult>? running = null;
        try
        {
            System.Windows.Application.Current.Dispatcher.Invoke(() => {
                var store = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); store.Save(document); window = new ActionLibraryWindow(store, _ => { }, _ => null) { ShowActivated = false };
                var runner = (ActionScriptRunner)typeof(ActionLibraryWindow).GetField("_runScript", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
                running = runner(action, document, new(() => false, Debug: session));
            });
            var result = await running!.WaitAsync(TimeSpan.FromSeconds(12));
            bool ok = result.Completed && Equals(result.ReturnValue, 3) && caller && helper && pauses == 2 && session.State.Status == ActionDebugStatus.Completed;
            return (ok, $"caller={caller}, helper={helper}, pauses={pauses}, run={result.Completed}/{result.ReturnValue}");
        }
        finally
        {
            session.Stop(); if (running != null) await running.WaitAsync(TimeSpan.FromSeconds(12));
            System.Windows.Application.Current.Dispatcher.Invoke(() => window?.Close()); foreach (string file in Directory.GetFiles(directory)) File.Delete(file); Directory.Delete(directory);
        }
    }

    private static bool ScriptReferencesCheck(out string log)
    {
        string key = "cw-portable-reference-" + Guid.NewGuid().ToString("N");
        try
        {
            var sub = new ActionSubprogram { Id = "public", Name = "public target" };
            var step = ActionModules.Create("sys:subprogram"); step.SubprogramId = sub.Id; step.SubprogramScope = ActionSubprogramScope.Public;
            var target = new ActionDefinition { Id = "target-id", Name = "target", Content = new ActionProgram { Steps = [step] } };
            var source = new ActionDefinition { Id = "source", Name = "portable reference source", Content = new ScriptOperation { Source = "public static object Main(){\n    const string target=\"tar\"+\"get\";AppDomain.CurrentDomain.SetData(\"" + key + "\",\"executed\");var actions=qk.Actions;\n    return actions.Call(input:\"raw\",action:target);\n}" } };
            var direct = new ActionDefinition { Id = "direct", Name = "portable public source", Content = new ScriptOperation { Source = "object Main()=>qk.Actions.CallSubprogram(\"public\");" } };
            var document = new ActionLibraryDocument { Actions = [source, target, direct], PublicSubprograms = [sub] }; document.PanelLocations.Add(new() { ActionId = source.Id });
            var index = new ActionReferenceIndex(document); var actions = index.ForAction(target.Id); var shared = index.ForSubprogram(sub.Id, ActionSubprogramScope.Public);
            bool ok = actions.Any(reference => reference.SourceActionId == source.Id && reference.Confidence == ActionReferenceConfidence.Confirmed && reference.Location.EndsWith("Actions.Call 3:12", StringComparison.Ordinal))
                && actions.Any(reference => reference.SourceActionId == source.Id && reference.Confidence == ActionReferenceConfidence.Dynamic)
                && shared.Any(reference => reference.SourceActionId == direct.Id && !reference.Indirect && reference.Confidence == ActionReferenceConfidence.Confirmed)
                && shared.Any(reference => reference.SourceActionId == source.Id && reference.Indirect && reference.Confidence == ActionReferenceConfidence.Confirmed)
                && shared.Any(reference => reference.Kind == ActionReferenceKind.Panel && reference.Indirect && reference.Confidence == ActionReferenceConfidence.Confirmed)
                && AppDomain.CurrentDomain.GetData(key) == null;
            log = $"action={actions.Count}, public={shared.Count}, executed={AppDomain.CurrentDomain.GetData(key) != null}"; return ok;
        }
        finally { AppDomain.CurrentDomain.SetData(key, null); }
    }

    private static async Task<(bool Ok, string Log)> ScriptPropertyPositionCheck()
    {
        var frame = System.Windows.Media.Imaging.BitmapSource.Create(2, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[8], 8); frame.Freeze();
        ActionFlowHost Host() => new() { OpenUrl = _ => { }, Invocation = new() { ScriptOrigin = new(ReadImage: () => frame) } };
        ActionDefinition Script(string source) => new() { Name = "portable property positions", Content = new ScriptOperation { Source = source } };
        var runtime = new ActionRuntime();
        var image = await runtime.RunAsync(Script("object Main(){\n    return Receiver().Width;\n}\nImg Receiver(){var image=qk.Context.Image;image.Dispose();qk.Log(\"receiver\");return image;}"), Host());
        var mouse = await runtime.RunAsync(Script("object Main(){\n    return Receiver().Mouse;\n}\nCtx Receiver(){qk.Log(\"receiver\");return qk.Context;}"), Host());
        var projection = await runtime.RunAsync(Script("object Main(){using var image=qk.Context.Image;var tuple=(image.Width,image.Height);return new{image.Width,image.Height,W=tuple.Width,H=tuple.Height};}"), Host());
        var callerText = await runtime.RunAsync(Script("string Main(){using var image=qk.Context.Image;return Capture(image.Width);}\nstring Capture(int value,[System.Runtime.CompilerServices.CallerArgumentExpression(\"value\")]string expression=\"\")=>expression;"), Host());
        var execution = new ActionScriptExecution(new(), Host()); var retained = execution.Api.Context.Image!; execution.Finish(); bool invalid = false;
        try { _ = retained.Width; }
        catch (ActionApiException error) { invalid = error.Code == ActionErrorCode.ImageRefInvalid && error.OperationId == "Img.Width"; }
        bool ok = image.Failure?.ScriptError is { Code: "IMAGE_REF_DISPOSED", OperationId: "Img.Width", Line: 2, Column: 12 }
            && mouse.Failure?.ScriptError is { Code: "HOST_UNAVAILABLE", OperationId: "Ctx.Mouse", Line: 2, Column: 12 }
            && projection.Completed && Equals(projection.ReturnValue, "{\"width\":2,\"height\":1,\"w\":2,\"h\":1}")
            && callerText.Completed && Equals(callerText.ReturnValue, "image.Width") && invalid;
        return (ok, $"image={image.Failure?.ScriptError?.Line}:{image.Failure?.ScriptError?.Column}, mouse={mouse.Failure?.ScriptError?.Line}:{mouse.Failure?.ScriptError?.Column}, projections={projection.Completed}, caller={callerText.ReturnValue}, retired={invalid}");
    }

    private static async Task<(bool Ok, string Log)> ScriptFinalizationCheck()
    {
        ActionFlowHost Host() => new() { OpenUrl = _ => { } };
        var caller = new ActionDefinition { Name = "portable forced list", Content = new ScriptOperation { Source = "void Main(){qk.Actions.CallSubprogram(\"public\");}" } };
        var stop = ActionModules.Create("sys:stop"); stop.Inputs["method"].Value = "forcestop"; stop.Inputs["return"].Variable = "items";
        var sub = new ActionSubprogram { Id = "public", Name = "portable return", Variables = [new() { Name = "items", Type = ActionValueType.List, DefaultValue = "first\nsecond" }], Steps = [stop] };
        var runtime = new ActionRuntime(); var returned = await runtime.RunAsync(caller, Host(), new() { Actions = [caller], PublicSubprograms = [sub] });
        var clockCause = new IOException("injected initial clock failure");
        var clock = await runtime.RunAsync(caller, Host() with { Now = () => throw clockCause });
        var completionCause = new IOException("injected completion failure"); int completions = 0;
        var completed = ActionScriptExecution.Run(new() { Source = "void Main(){}" }, Host(), _ => { completions++; throw completionCause; });
        var force = new ActionForceStop(); var lifetime = new ActionBranchLifetime(new(null, () => false, null), force, () => false);
        var pending = new TaskCompletionSource<ActionFlowResult>(TaskCreationOptions.RunContinuationsAsynchronously); lifetime.Register(pending.Task);
        var linear = ActionScriptExecution.Run(new() { Source = "string Main()=>\"linear\";" }, Host() with { ForceStop = force }, lifetime.Complete);
        force.Request(false, new Dictionary<string, object> { ["value"] = 9 }, null, new("return", "stop", true, null));
        pending.SetResult(new(true, false, new Dictionary<string, object>(), [])); var final = await linear.BackgroundCompletion!;
        bool ok = returned.Completed && returned.ForceStopped && Equals(returned.ReturnValue, "[\"first\",\"second\"]") && !runtime.IsRunning
            && clock.Failure?.ScriptError is { Code: "HOST_FAILED", OperationId: "run" } clockError && ReferenceEquals(clockError.InnerException, clockCause)
            && completions == 1 && !completed.Completed && ReferenceEquals(completed.Failure?.Cause, completionCause)
            && linear.Completed && Equals(linear.ReturnValue, "linear") && final.Completed && final.ForceStopped && Equals(final.ReturnValue, "{\"value\":9}");
        return (ok, $"public={returned.ReturnValue}, clock={clock.Failure?.ScriptError?.OperationId}, completion={completions}, late={final.ReturnValue}");
    }

    private static async Task<(bool Ok, string Log)> ScriptContextStageErrorCheck()
    {
        ActionDefinition Script(string source) => new() { Name = "portable context/stage errors", Content = new ScriptOperation { Source = source } };
        var runtime = new ActionRuntime(); ActionFlowHost Host() => new() { OpenUrl = _ => { } };
        var missing = await runtime.RunAsync(Script("string Main(string required)=>required;"), Host() with { Invocation = new(ActionEntrySource.Hotkey) });
        var output = await runtime.RunAsync(Script("object Main(){\n    return new object();\n}"), Host());
        var compile = await runtime.RunAsync(Script("void Main(){MissingPortableType value;}"), Host());
        bool live = true;
        var window = await runtime.RunAsync(Script("string Main(){var window=qk.Context.ActiveWindow;qk.Log(\"close\");return window.Process;}"),
            Host() with { Invocation = new() { ScriptOrigin = new(ActiveWindow: new(123, "captured", "notepad", () => live)) }, ScriptLog = _ => live = false });
        var context = await runtime.RunAsync(Script("object Main(){\n    return qk.Context;\n}"), Host());
        var cause = new IOException("injected parameter failure");
        var input = await runtime.RunAsync(Script("void Main(string text){}"), Host() with { Invocation = new(ActionEntrySource.Preview), ReadScriptParameters = (_, _) => throw cause });
        bool ok = missing.Failure?.ScriptError is { Stage: ActionScriptStage.Parameters, Code: "INPUT_MISSING", OperationId: "input" }
            && output.Failure?.ScriptError is { Stage: ActionScriptStage.Output, Code: "CODEC_UNSUPPORTED", OperationId: "return", Line: 2 }
            && compile.Failure?.ScriptError is { Stage: ActionScriptStage.Compile, OperationId: "run" }
            && window.Failure?.ScriptError is { Code: "WINDOW_NOT_FOUND", OperationId: "Win.Process", InnerException: ActionApiException }
            && context.Failure?.ScriptError is { Stage: ActionScriptStage.Output, Code: "HOST_UNAVAILABLE", OperationId: "return", Line: 2, InnerException: ActionScriptException { InnerException: ActionApiException { OperationId: "Ctx.Mouse" } } }
            && input.Failure?.ScriptError is { Stage: ActionScriptStage.Parameters, Code: "HOST_FAILED", OperationId: "input" } inputError && ReferenceEquals(inputError.InnerException, cause);
        return (ok, $"missing={missing.Failure?.ScriptError?.OperationId}, output={output.Failure?.ScriptError?.OperationId}, compile={compile.Failure?.ScriptError?.OperationId}, window={window.Failure?.ScriptError?.OperationId}, context={context.Failure?.ScriptError?.OperationId}, input={input.Failure?.ScriptError?.OperationId}");
    }

    private static async Task<(bool Ok, string Log)> ScriptRootErrorCheck()
    {
        ActionDefinition Script(string source) => new() { Name = "portable root API errors", Content = new ScriptOperation { Source = source } };
        var runtime = new ActionRuntime(); var cause = new IOException("injected wait failure"); int waits = 0;
        var failed = await runtime.RunAsync(Script("void Main(){\n    qk.Wait(Duration());\n}\nint Duration(){qk.Log(\"argument\");return 1;}"),
            new() { OpenUrl = _ => { }, Wait = _ => { waits++; throw cause; } });
        var invalid = await runtime.RunAsync(Script("void Main(){\n    qk.Log(Message());\n}\nstring Message(){return null;}"), new() { OpenUrl = _ => { } });
        var quota = await runtime.RunAsync(Script("int Main(){for(int i=0;i<1024;i++)qk.Log(\"entry\");int rejected=0;for(int i=0;i<2;i++){try{qk.Log(\"excess\");}catch(ActionApiException e){if(e.Code!=ActionErrorCode.LimitExceeded||e.OperationId!=\"Log\")throw e;rejected++;}}return rejected;}"), new() { OpenUrl = _ => { } });
        var stopped = await runtime.RunAsync(Script("void Main(){try{qk.Wait(1);}catch(Exception){qk.Log(\"caught\");}finally{qk.Log(\"cleanup\");}}"), new() { OpenUrl = _ => { }, Wait = _ => false });
        var denied = await runtime.RunAsync(Script("void Main(){try{qk.Wait(1);}finally{qk.Wait(0);}}"), new() { OpenUrl = _ => { }, Wait = _ => false });
        bool ok = failed.Failure?.ScriptError is { Code: "HOST_FAILED", OperationId: "Wait", Line: 2, Column: 5, InnerException: ActionApiException waitError } && ReferenceEquals(waitError.InnerException, cause) && waits == 1
            && invalid.Failure?.ScriptError is { Code: "INVALID_ARGUMENT", OperationId: "Log", Line: 2, Column: 5 }
            && quota.Completed && Equals(quota.ReturnValue, 2) && quota.ScriptLogs.Count == 1024
            && stopped.Cancelled && stopped.ScriptLogs.Count == 1 && stopped.ScriptLogs[0].Message == "cleanup" && stopped.Events.All(item => !item.CleanupFailed)
            && denied.Cancelled && denied.Failure?.ScriptError is { Code: "CAPABILITY_DENIED", OperationId: "Wait" } && denied.Events.Any(item => item.CleanupFailed);
        return (ok, $"wait={failed.Failure?.ScriptError?.Line}/{waits}, log={invalid.Failure?.ScriptError?.Line}, quota={quota.ScriptLogs.Count}/{quota.ReturnValue}, cleanup={stopped.Cancelled}/{denied.Cancelled}");
    }

    private static async Task<(bool Ok, string Log)> ScriptImageErrorCheck()
    {
        var source = System.Windows.Media.Imaging.BitmapSource.Create(2, 1, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, new byte[8], 8); source.Freeze();
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(source));
        using var stream = new MemoryStream(); encoder.Save(stream); byte[] bytes = stream.ToArray();
        ActionFlowHost Host() => new() { OpenUrl = _ => { }, ReadClipboardImage = _ => new("PNG", bytes) };
        ActionDefinition Script(string text) => new() { Name = "portable image errors", Content = new ScriptOperation { Source = text } };
        var runtime = new ActionRuntime();
        var disposed = await runtime.RunAsync(Script("string Main(){using var image=qk.Clipboard.GetImage();bool uri=image.ToBase64(true).StartsWith(\"data:image/png;base64,\");image.Dispose();try{return image.Width.ToString();}catch(ActionApiException e){if(e.Code!=ActionErrorCode.ImageRefDisposed)throw e;return e.OperationId+\"|\"+uri;}}"), Host());
        var scale = await runtime.RunAsync(Script("void Main(){\n    using var image=qk.Clipboard.GetImage();\n    image.Scale(Factor());\n}\ndouble Factor(){qk.Log(\"argument\");return 0;}"), Host());
        var encoded = await runtime.RunAsync(Script("void Main(){\n    using var image=qk.Clipboard.GetImage();\n    image.ToBase64(format:Format());\n}\nstring Format(){qk.Log(\"argument\");return \"bad\";}"), Host());
        var stopped = await runtime.RunAsync(Script("void Main(){using var image=qk.Clipboard.GetImage();try{qk.Wait(1);}finally{image.Dispose();image.Dispose();}}"), Host() with { Wait = _ => false });
        bool ok = disposed.Completed && Equals(disposed.ReturnValue, "Img.Width|True")
            && scale.Failure?.ScriptError is { Code: "INVALID_ARGUMENT", OperationId: "Img.Scale", Line: 3, Column: 5 }
            && encoded.Failure?.ScriptError is { Code: "INVALID_ARGUMENT", OperationId: "Img.ToBase64", Line: 3, Column: 5 }
            && stopped.Cancelled && stopped.Events.All(item => !item.CleanupFailed) && stopped.Failure?.ScriptError == null;
        return (ok, $"disposed={disposed.ReturnValue}, scale={scale.Failure?.ScriptError?.Line}, base64={encoded.Failure?.ScriptError?.Line}, cleanup={stopped.Cancelled}");
    }

    private static async Task<(bool Ok, string Log)> ScriptSelectionFilesErrorCheck()
    {
        var runtime = new ActionRuntime(); var cause = new IOException("injected selection/file failure");
        ActionDefinition Script(string source) => new() { Name = "portable selection/file errors", Content = new ScriptOperation { Source = source } };
        var text = await runtime.RunAsync(Script("void Main(){\n    qk.Selection.GetText(format:Format());\n}\nstring Format(){qk.Log(\"argument\");return \"text\";}"),
            new() { OpenUrl = _ => { }, ReadScriptSelectionText = (_, _, _, _) => throw cause });
        var empty = await runtime.RunAsync(Script("int Main()=>qk.Selection.GetFiles().Length;"),
            new() { OpenUrl = _ => { }, SelectFiles = (_, _) => new(false, []) });
        var files = await runtime.RunAsync(Script("string Main(){try{qk.Selection.GetFiles();return \"bad\";}catch(ActionApiException e){return e.Code.Value+\"|\"+e.OperationId+\"|\"+(e.InnerException is IOException);}}"),
            new() { OpenUrl = _ => { }, SelectFiles = (_, _) => new(false, [], Error: "injected failure", ErrorCode: "SELECTION_FAILED") { Cause = cause } });
        var explorer = await runtime.RunAsync(Script("void Main(){\n    qk.Files.SetExplorerPath(Directory());\n}\nstring Directory(){qk.Log(\"argument\");return @\"C:\\folder\";}"),
            new() { OpenUrl = _ => { }, ExplorerPath = (_, _) => new(false, "", [], "", Error: "injected failure", ErrorCode: "EXPLORER_NOT_FOUND") { Cause = cause } });
        int reads = 0;
        var quota = await runtime.RunAsync(Script("int Main(){for(int i=0;i<8;i++){qk.Selection.GetText();qk.Selection.GetFiles();}try{qk.Selection.GetText();return 0;}catch(ActionApiException e){if(e.Code!=ActionErrorCode.LimitExceeded||e.OperationId!=\"Selection.GetText\")throw e;return 1;}}"),
            new() { OpenUrl = _ => { }, ReadScriptSelectionText = (_, _, _, _) => { reads++; return null; }, SelectFiles = (_, _) => { reads++; return new(false, []); } });
        bool ok = text.Failure?.ScriptError is { Code: "SELECTION_FAILED", OperationId: "Selection.GetText", Line: 2, Column: 5, InnerException: ActionApiException textError } && ReferenceEquals(textError.InnerException, cause)
            && empty.Completed && Equals(empty.ReturnValue, 0) && files.Completed && Equals(files.ReturnValue, "SELECTION_FAILED|Selection.GetFiles|True")
            && explorer.Failure?.ScriptError is { Code: "EXPLORER_NOT_FOUND", OperationId: "Files.SetExplorerPath", Line: 2, Column: 5, InnerException: ActionApiException explorerError } && ReferenceEquals(explorerError.InnerException, cause)
            && quota.Completed && Equals(quota.ReturnValue, 1) && reads == 16;
        return (ok, $"selection={text.Failure?.ScriptError?.Line}, empty={empty.ReturnValue}, files={files.ReturnValue}, explorer={explorer.Failure?.ScriptError?.Line}, quota={reads}/{quota.ReturnValue}");
    }

    private static async Task<(bool Ok, string Log)> ScriptClipboardErrorCheck()
    {
        var runtime = new ActionRuntime();
        var failed = new ActionDefinition { Name = "portable clipboard failure", Content = new ScriptOperation { Source = """
            string Main(){try{qk.Clipboard.GetText();return "bad";}catch(ActionApiException e){if(e.Code!=ActionErrorCode.ClipboardUnavailable)throw e;return e.OperationId+"|"+(e.InnerException is IOException);}}
            """ } };
        var result = await runtime.RunAsync(failed, new() { OpenUrl = _ => { }, ReadClipboard = (_, _) => throw new IOException("injected clipboard failure") });
        var quota = new ActionDefinition { Name = "portable clipboard quota", Content = new ScriptOperation { Source = """
            int Main(){for(int i=0;i<64;i++)qk.Clipboard.GetText();try{qk.Clipboard.GetFiles();return 0;}catch(ActionApiException e){if(e.Code!=ActionErrorCode.ClipboardLimitExceeded||e.OperationId!="Clipboard.GetFiles")throw e;return 1;}}
            """ } };
        int reads = 0; var limited = await runtime.RunAsync(quota, new() { OpenUrl = _ => { }, ReadClipboard = (_, _) => { reads++; return null; } });
        var cleanup = new ActionDefinition { Name = "portable clipboard cleanup", Content = new ScriptOperation { Source = "void Main(){try{qk.Wait(1);}finally{qk.Clipboard.SetText(\"cleanup\");}}" } };
        int writes = 0; var cleaned = await runtime.RunAsync(cleanup, new() { OpenUrl = _ => { }, Wait = _ => false,
            WriteClipboard = (request, cancelled) => { if (request.Type != "text" || request.Text != "cleanup" || cancelled()) throw new InvalidOperationException("invalid cleanup delivery"); writes++; } });
        bool ok = result.Completed && Equals(result.ReturnValue, "Clipboard.GetText|True") && limited.Completed && Equals(limited.ReturnValue, 1)
            && reads == 64 && cleaned.Cancelled && !cleaned.Events.Any(item => item.CleanupFailed) && writes == 1;
        return (ok, $"error={result.ReturnValue}, quota={reads}/{limited.ReturnValue}, cancelled={cleaned.Cancelled}, cleanupWrites={writes}");
    }

    private async Task<(bool Ok, string Log)> ScriptShowContextMenuCheck()
    {
        string directory = Path.Combine(Path.GetTempPath(), "cw-show-menu-portable-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        System.Windows.Controls.ContextMenu? menu = null;
        try
        {
            var target = new ActionDefinition { Id = "target", Name = "portable menu target", MenuDefinition = "Static|  $= {raw}|tail  ", Content = new ScriptOperation { Source = """
                string Main(string quicker_in_param="") => qk.Context.Trigger+"|"+qk.Context.Input+"|"+quicker_in_param;
                [ActionMenu("Inspect",Icon="fa:Solid_Circle")] void Inspect(){qk.Log("declared");}
                """ } };
            var controller = new ActionDefinition { Name = "portable menu caller", Content = new ScriptOperation { Source = "string Main(){qk.Actions.ShowContextMenu(\"target\",customOnly:false);return \"returned\";}" } };
            var library = new ActionLibrary(Path.Combine(directory, ActionLibrary.FileName)); library.Save(new() { Actions = [controller, target] });
            var runner = new RunOrchestrator(() => new(), () => directory, new AppDiagnostics(() => directory)) { ActionCatalog = () => library.Document };
            runner.ButtonStates.LoadPersistentState(Path.Combine(directory, ActionButtonStates.FileName)); runner.ButtonStates.SetContextMenu(target.Id, ActionScriptMenu.Parse("Dynamic|dynamic"));
            Task<ActionFlowResult>? selected = null; Func<bool>? menuCancelled = null; ActionMenuRequest? opened = null;
            var result = await runner.RunLibraryAsync(controller, new() { OpenUrl = _ => { }, ShowActionMenu = (request, cancel) => Dispatcher.Invoke(() => {
                opened = request; menuCancelled = cancel;
                menu = ActionMenuView.Create(request, (parameter, debug) => {
                    if (cancel()) return;
                    var current = library.Document;
                    selected = runner.RunLibraryAsync(current.Resolve(target.Id), new() { OpenUrl = _ => { }, Invocation = new(ActionEntrySource.ContextMenu) { RecordParameters = debug } }, document: current, inputParameter: parameter);
                }, () => { });
                return true;
            }) }, document: library.Document);
            bool returned = result.Completed && Equals(result.ReturnValue, "returned") && selected == null && menuCancelled?.Invoke() == false && menu?.IsOpen == false;
            if (menu == null || opened == null) return (false, result.Failure?.Error ?? "no menu");
            var command = menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => System.Windows.Automation.AutomationProperties.GetName(item) == "Static");
            command.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)); var clicked = await selected!;
            command = menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => System.Windows.Automation.AutomationProperties.GetName(item) == "Inspect");
            command.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)); var declared = await selected!;
            RenderScriptMenuPreview(menu, "show");
            var rtl = ActionMenuView.Create(opened, (_, _) => { }, () => { }); rtl.FlowDirection = System.Windows.FlowDirection.RightToLeft; RenderScriptMenuPreview(rtl, "show-rtl"); rtl.Items.Clear();
            var quota = new ActionDefinition { Name = "portable dialog quota", MenuDefinition = "Custom|v", Content = new ScriptOperation { Source = "int Main(){int blocked=0;for(int i=0;i<101;i++){try{qk.Actions.ShowContextMenu();}catch(ActionApiException e){if(e.Code!=ActionErrorCode.DialogLimitExceeded)throw e;blocked++;}}return blocked;}" } };
            int calls = 0; var limited = await new ActionRuntime().RunAsync(quota, new() { OpenUrl = _ => { }, ShowActionMenu = (_, _) => { calls++; return true; } });
            bool ok = returned && menu.Items.Count == 7 && clicked.Completed && Equals(clicked.ReturnValue, "contextMenu|  $= {raw}|tail  |  $= {raw}|tail  ")
                && declared.Completed && declared.ScriptLogs.Single().Message == "declared" && limited.Completed && Equals(limited.ReturnValue, 1) && calls == 100;
            return (ok, $"returned={returned}, selected={clicked.Completed}, declared={declared.Completed}, quota={calls}/{limited.ReturnValue}");
        }
        finally { menu?.Items.Clear(); Directory.Delete(directory, true); }
    }

    private static void RenderScriptMenuPreview(IReadOnlyList<ActionMenuItem> items, string name, bool rightToLeft = false)
    {
        var menu = new System.Windows.Controls.ContextMenu { Visibility = Visibility.Visible,
            FlowDirection = rightToLeft ? System.Windows.FlowDirection.RightToLeft : System.Windows.FlowDirection.LeftToRight };
        ActionMenuView.Append(menu, items, (_, _) => { }); RenderScriptMenuPreview(menu, name);
    }

    private static void RenderScriptMenuPreview(System.Windows.Controls.ContextMenu menu, string name)
    {
        menu.Visibility = Visibility.Visible; menu.ApplyTemplate();
        menu.Measure(new System.Windows.Size(600, 1000)); menu.Arrange(new System.Windows.Rect(menu.DesiredSize)); menu.UpdateLayout();
        if (menu.ActualWidth <= 0 || menu.ActualHeight <= 0) throw new InvalidOperationException("menu preview laid out to zero size");
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight), 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(menu); var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(Path.GetTempPath(), "clockwork-script-menu-" + name + ".png")); encoder.Save(file);
    }

    private async Task<(bool Ok, string Log)> ConfigurationSessionCheck()
    {
        if (!string.IsNullOrEmpty(_cfgPath)) throw new InvalidOperationException("configuration selftest requires an unstarted App");
        var directory = Path.Combine(Path.GetTempPath(), "cw-configuration-session-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var previous = (_config, _cfgPath, _actions, _configSuperseded, _configUnreadable);
        try
        {
            _cfgPath = Path.Combine(directory, ConfigPath.FileName);
            _config = new() { Reminders = [new() { Id = "reminder", Message = "exported", LibraryAction = new() { ActionId = "shared" } }] };
            _configSuperseded = _configUnreadable = false;
            _actions = new(ConfigurationTransfer.ActionsPath(_cfgPath));
            _actions.Save(new() { Actions = [new() { Id = "shared", Name = "shared", Content = new UrlOperation { Url = "https://example.com/exported" } }],
                PanelLocations = [new() { Id = "panel", ActionId = "shared" }],
                HotkeyTriggers = [new() { Id = "hotkey", ActionId = "shared", Hotkey = "Ctrl+Alt+U" }] });
            ConfigStore.Write(_config, _cfgPath);
            var backupPath = Path.Combine(directory, "export.json");
            ExportConfiguration(backupPath);

            _config.Reminders[0].Message = "stale memory";
            ConfigStore.Write(_config, _cfgPath);
            var stale = _actions.Draft();
            ((UrlOperation)stale.Actions[0].Content).Url = "https://example.com/stale";
            _actions.Save(stale);
            var opened = new List<string>();
            var host = new ActionFlowHost { OpenUrl = opened.Add };
            bool invalidRejected = false;
            try { ImportConfiguration("{}"); }
            catch (System.Text.Json.JsonException) { invalidRejected = !_configSuperseded && !_runner.IsRetired; }
            var before = await _runner.RunLibraryAsync(stale.Actions[0], host, document: stale).WaitAsync(TimeSpan.FromSeconds(10));
            ImportConfiguration(File.ReadAllText(backupPath));
            var importedConfig = File.ReadAllBytes(_cfgPath);
            var importedActions = File.ReadAllBytes(ConfigurationTransfer.ActionsPath(_cfgPath));
            bool rootFrozen = !TrySaveConfig();
            bool libraryFrozen = false;
            try { _actions.Save(stale); }
            catch (InvalidOperationException) { libraryFrozen = true; }
            var after = await _runner.RunLibraryAsync(stale.Actions[0], host, document: stale).WaitAsync(TimeSpan.FromSeconds(10));
            var reloaded = ConfigStore.Read(_cfgPath, out _, out var unreadable);
            var library = new ActionLibrary(ConfigurationTransfer.ActionsPath(_cfgPath)).Document;
            bool pair = !unreadable && reloaded.Reminders.Single().Message == "exported"
                && library.PanelLocations.Single().ActionId == library.HotkeyTriggers.Single().ActionId
                && ((UrlOperation)library.Resolve("shared").Content).Url == "https://example.com/exported";
            var next = new RunOrchestrator(() => reloaded, () => directory, new AppDiagnostics(() => directory));
            var nextResult = await next.RunLibraryAsync(library.Resolve("shared"), host, document: library).WaitAsync(TimeSpan.FromSeconds(10));
            var oldAgain = await _runner.RunLibraryAsync(stale.Actions[0], host, document: stale).WaitAsync(TimeSpan.FromSeconds(10));
            bool unchanged = importedConfig.SequenceEqual(File.ReadAllBytes(_cfgPath))
                && importedActions.SequenceEqual(File.ReadAllBytes(ConfigurationTransfer.ActionsPath(_cfgPath)));
            var log = $"reloaded={pair}, rootFrozen={rootFrozen}, libraryFrozen={libraryFrozen}, unchanged={unchanged}, invalidRejected={invalidRejected}, cancelled={after.Cancelled}, oldAgainCancelled={oldAgain.Cancelled}, next={nextResult.Completed}, opened={opened.Count}";
            return (pair && rootFrozen && libraryFrozen && unchanged && invalidRejected && before.Completed && after.Cancelled && oldAgain.Cancelled
                && nextResult.Completed && opened.SequenceEqual(new[] { "https://example.com/stale", "https://example.com/exported" }), log);
        }
        finally
        {
            (_config, _cfgPath, _actions, _configSuperseded, _configUnreadable) = previous;
            foreach (var file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
    }

    // Present the real module windows, then consume their output in a later expression step.
    private ActionFlowResult InputFlow(string type, Action<ActionUserInputWindow> script)
    {
        var step = ActionModules.Create(ActionUserInput.Key); step.Inputs["type"].Value = type;
        step.Inputs["topMost"].Value = "false"; step.Inputs["isRequired"].Value = "true";
        step.Outputs["textValue"] = "answer"; step.Outputs["isSuccess"] = "success";
        var body = ReplyFlow(step);
        if (type == "number") { body.Variables.Add(new() { Name = "number", Type = ActionValueType.Number }); step.Outputs["numberValue"] = "number"; }
        return ActionFlowRunner.Run(body, new ActionFlowHost {
            OpenUrl = _ => throw new InvalidOperationException("selftest must not launch a browser"),
            ReadUserInput = (request, cancelled) => DriveActionDialog<ActionUserInputWindow, ActionUserInputReply>(
                () => ActionUserInputWindow.Prompt(request, cancelled, manageForeground: false), script),
        });
    }

    private ActionFlowResult ChoiceFlow()
    {
        var step = ActionModules.Create(ActionSelect.Key);
        step.Inputs["items"].Value = "关机|shutdown\n睡眠|sleep\n重新启动|restart";
        step.Inputs["enableQuickConfirm"].Value = "false"; step.Inputs["topMost"].Value = "false";
        step.Outputs["textValue"] = "answer"; step.Outputs["isSuccess"] = "success";
        return ActionFlowRunner.Run(ReplyFlow(step), new ActionFlowHost {
            OpenUrl = _ => throw new InvalidOperationException("selftest must not launch a browser"),
            ReadSelection = (request, cancelled) => DriveActionDialog<ActionSelectWindow, ActionSelectReply>(
                () => ActionSelectWindow.Prompt(request, cancelled, manageForeground: false), window => {
                    ((System.Windows.Controls.ListBox)window.FindName("ItemsList")).SelectedIndex = 1;
                    Click((Button)window.FindName("AcceptButton"));
                }),
        });
    }

    private static string FlowLog(ActionFlowResult result)
        => result.Failure?.Error ?? Convert.ToString(result.ReturnValue, System.Globalization.CultureInfo.InvariantCulture) ?? "";

    private static ActionProgram ReplyFlow(ActionProgramStep step)
    {
        var finish = ActionModules.Create("sys:stop"); finish.Inputs["return"].Value = "$= {answer}";
        return new() { Variables = [new() { Name = "answer" }, new() { Name = "success", Type = ActionValueType.Boolean }], Steps = [step, finish] };
    }

    private TReply DriveActionDialog<TWindow, TReply>(Func<TReply> show, Action<TWindow> script) where TWindow : Window
    {
        Exception? failure = null; var existing = Windows.Cast<Window>().ToHashSet();
        void CloseNewWindows() { foreach (var window in Windows.Cast<Window>().Where(window => !existing.Contains(window)).ToArray()) window.Close(); }
        var pending = Dispatcher.BeginInvoke(() => {
            try { script(Windows.OfType<TWindow>().Single(window => window.IsVisible)); }
            catch (Exception error) { failure = error; CloseNewWindows(); }
        }, DispatcherPriority.ApplicationIdle);
        var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        timeout.Tick += (_, _) => { failure = new TimeoutException("selftest modal did not finish"); timeout.Stop(); CloseNewWindows(); };
        timeout.Start();
        try { var reply = show(); if (failure != null) throw new InvalidOperationException("selftest modal driver failed", failure); return reply; }
        finally { timeout.Stop(); pending.Abort(); CloseNewWindows(); }
    }

    // 问一句，按脚本操作那扇框。waitGuard：等过 600ms 误触保护再跑脚本（点「确定」的都要等）。
    private static string? Ask(string q, Action<BrandDialog> script, string initial = "", bool waitGuard = true)
        => Drive(script, waitGuard, () => BrandDialog.Ask(null, "自查", q, initial));

    private static string? Pick(string q, IReadOnlyList<string> options, Action<BrandDialog> script, bool waitGuard = true)
        => Drive(script, waitGuard, () => BrandDialog.Pick(null, "自查", q, options));

    private static string? Drive(Action<BrandDialog> script, bool waitGuard, Func<string?> show)
    {
        BrandDialog.Rehearse = d =>
        {
            if (waitGuard) After(d, 700, () => script(d));
            else script(d);
        };
        try { return show(); }
        finally { BrandDialog.Rehearse = null; }
    }

    // 过 ms 毫秒之后做一件事。**必须走 DispatcherTimer 而不是 Sleep**：
    // 这会儿正卡在 ShowDialog 的模态消息循环里，睡的是那个循环本身——按钮永远收不到那一下点击。
    private static void After(DispatcherObject on, int ms, Action act)
    {
        var t = new DispatcherTimer(DispatcherPriority.Normal, on.Dispatcher)
        { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); act(); };
        t.Start();
    }

    // 点一个按钮。发的是真的 Click 路由事件，不是直接调处理器——误触保护、
    // 「没选中不放行」这些都长在处理器里，绕过去就等于没测。
    private static void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    private static string Show(string? s) => s == null ? "取消(null)" : $"「{s}」";

    // 手动重跑整份清单之前那道确认：弹出来了吗？点「否」之后还能再弹第二次吗？
    //
    // 第二次能再弹 = 闸确实放回去了。闸（_launchRunning）卡在 1 时，第二次调用会立刻返回、
    // 框不再出现——而那正是「重跑清单」从此点不动的故障（见 RunOrchestrator 里那处注释）。
    //
    // **用一份隔离的配置**：万一确认没弹出来（这正是要抓的回归），跑起来的也是这份只有一条
    // 延时的清单，而**不是用户真正的清单**——那里面有真的关窗口与发按键。
    // 日志也写到临时目录，不碰用户那份 clockwork.run.log。
    private bool RerunConfirm(out string log)
    {
        var tmp = Path.Combine(Path.GetTempPath(), "clockwork-selftest-rerun");
        Directory.CreateDirectory(tmp);
        var cfg = new RootConfig();
        var action = new ActionDefinition { Name = "isolated startup", Content = new UrlOperation { Url = "https://example.com" } };
        var document = new ActionLibraryDocument { Actions = [action], StartupTriggers = [new() { ActionId = action.Id, Enabled = true }] };
        var runner = new RunOrchestrator(() => cfg, () => tmp, new AppDiagnostics(() => tmp)) {
            ActionCatalog = () => document, CreateLibraryHost = (origin, _) => new() { Invocation = origin, OpenUrl = _ => { } },
        };

        int shown = 0;
        BrandDialog.Rehearse = d => { shown++; After(d, 700, () => Click(d.NoBtn)); };
        try
        {
            runner.RunLaunchAsync(false);
            runner.RunLaunchAsync(false);
        }
        finally { BrandDialog.Rehearse = null; }
        log = $"确认框弹了 {shown} 次（应为 2：一次证明弹得出来，一次证明闸放回去了）";
        return shown == 2;
    }

    // The real input window and flow runtime own this chain; the sink is explicit and in-memory.
    private bool EndToEnd(out string log)
    {
        const string answer = "猫 狗";
        var ask = ActionModules.Create(ActionUserInput.Key); ask.Outputs["textValue"] = "answer"; ask.Inputs["topMost"].Value = "false";
        var write = ActionModules.Create(ActionClipboardWrite.Key); write.Inputs["type"].Value = "text"; write.Inputs["text"] = new() { Variable = "answer" };
        var body = new ActionProgram { Variables = [new() { Name = "answer" }], Steps = [ask, write] };
        string? received = null;
        var result = ActionFlowRunner.Run(body, new ActionFlowHost {
            OpenUrl = _ => throw new InvalidOperationException("selftest must not launch a browser"),
            ReadUserInput = (request, cancelled) => {
                return DriveActionDialog<ActionUserInputWindow, ActionUserInputReply>(
                    () => ActionUserInputWindow.Prompt(request, cancelled, manageForeground: false), window => {
                        ((System.Windows.Controls.TextBox)window.FindName("ValueBox")).Text = answer;
                        Click((Button)window.FindName("AcceptButton"));
                    });
            },
            WriteClipboard = (request, _) => received = request.Text,
        });
        log = $"completed={result.Completed}, output={Show(received)}";
        return result.Completed && result.Variables["answer"] is string value && value == answer && received == answer;
    }
}
