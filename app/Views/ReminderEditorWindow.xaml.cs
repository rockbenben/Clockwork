using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using Clockwork.Core;
using Clockwork.I18n;
using static Clockwork.Views.EditorUi;

namespace Clockwork.Views;

// 提醒编辑器。
public partial class ReminderEditorWindow : Window
{
    private readonly Reminder _original;   // 保留 UI 未暴露的字段（启用态）
    private ActionLibraryDocument _actionCatalog;
    private readonly Func<ActionLibraryDocument> _readCatalog;
    private ActionDefinition? _snapshot;
    private readonly Dictionary<string, string> _afterDelayDrafts = [];
    private readonly Func<IReadOnlyList<Reminder>> _referenceReminders;
    public Reminder? Result { get; private set; }

    private bool _timingReady;
    private bool _basicTask;
    private bool _useAutomaticName;
    private bool _settingName;
    private readonly bool _timingOnly;
    private readonly bool _allowRelativeTiming;

    public bool IsDeleted { get; private set; }

    public ReminderEditorWindow(Reminder? r, bool canDelete = false, bool relative = false,
                                ActionLibraryDocument? actions = null, Func<IReadOnlyList<Reminder>>? reminders = null,
                                bool timingOnly = false, bool allowRelativeTiming = true, Func<ActionLibraryDocument>? currentActions = null)
    {
        _basicTask = r == null && !timingOnly;
        r ??= NewReminderSeed();
        _timingOnly = timingOnly;
        _allowRelativeTiming = !timingOnly || allowRelativeTiming;
        _original = ConfigStore.DeepClone(r);
        _snapshot = _original.LibraryAction?.Snapshot;
        _referenceReminders = reminders ?? (() => (System.Windows.Application.Current as App)?.ActionReminderReferences ?? []);
        _readCatalog = currentActions ?? (() => actions ?? (System.Windows.Application.Current as App)?.SavedActionCatalog ?? new());
        _actionCatalog = ConfigStore.DeepClone(_readCatalog());
        InitializeComponent();
        Native.DarkWindow.Apply(this);
        WindowSizing.FitToWorkArea(this, fitWidth: true);
        if (canDelete && !string.IsNullOrEmpty(r.Id))
        {
            DeleteBtn.Visibility = Visibility.Visible;
        }

        // 触发下拉 = 时间 + 登录 + 十二个事件。事件项的标签键与 ReminderDisplay.EventLabel 用同一套
        // Ed_Trig_<Id 首字母大写>，别在两处各维护一张表。
        var trigItems = new[] { (Strings.Get("Ed_Trig_Time"), "time"), (Strings.Get("Ed_Trig_Startup"), "startup") }
            .Concat(ReminderEvent.All.Select(id => (Strings.Get("Ed_Trig_" + char.ToUpperInvariant(id[0]) + id.Substring(1)), id)))
            .ToArray();
        FillCombo(TrigCombo, trigItems, r.Trigger);
        FillCombo(SModeCombo, new[] { (Strings.Get("Ed_SMode_Any"), "any"), (Strings.Get("Ed_SMode_Before"), "before"), (Strings.Get("Ed_SMode_After"), "after") }, r.StartupHourMode);
        FillCombo(RecurCombo, new[] { (Strings.Get("Ed_Rec_Daily"), "daily"), (Strings.Get("Ed_Rec_EveryN"), "everyNDays"), (Strings.Get("Ed_Rec_Monthly"), "monthly"), (Strings.Get("Ed_Rec_Once"), "once") }, r.RecurType);

        FillCombo(OnYesTypeCombo, new[] { (Strings.Get("Ed_OnYes_None"), "none"), (Strings.Get("Flow_ReminderAction"), "library") },
            r.LibraryAction is { RequireConfirmation: true } ? "library" : "none");
        SetTaskTarget(_snapshot?.Id ?? r.LibraryAction?.ActionId ?? (_basicTask ? null : _actionCatalog.Actions.FirstOrDefault()?.Id));
        LibraryParameterBox.Text = r.LibraryAction?.InputParameter ?? "";
        ActionOptions.IsExpanded = LibraryParameterBox.Text.Length > 0 || r.LibraryAction?.AfterDelayMs > 0;
        SnapshotNameBox.Text = _snapshot?.Name ?? "";
        SnapshotUrlBox.Text = (_snapshot?.Content as UrlOperation)?.Url ?? "";
        SnapshotLaunchEditor.SetOperation(_snapshot?.Content as LaunchOperation);
        ShowTemplateSettings();
        SnapshotBasicEditor.SetOperation(_snapshot?.Content as BasicOperation);
        UpdatePrivateEditor();

        TimeBox.Text = r.Time;
        SHourBox.Text = r.StartupHour.ToString();
        SWithinBox.Text = r.StartupWithinMinutes.ToString();
        IntervalBox.Text = r.IntervalDays.ToString();
        AnchorBox.Text = r.AnchorDate;
        MonthlyBox.Text = r.MonthlyDay.ToString();
        if (r.LibraryAction is { RequireConfirmation: false }) TaskNameBox.Text = r.Message;
        else MsgBox.Text = r.Message;
        _useAutomaticName = r.UseAutomaticName || string.IsNullOrWhiteSpace(TaskNameBox.Text);
        TaskNameBox.TextChanged += (_, _) =>
        {
            if (!_settingName) _useAutomaticName = string.IsNullOrWhiteSpace(TaskNameBox.Text);
        };
        LaunchSteps.StepsChanged += AutoFillMessage;
        // 两个独立布尔 ↔ 四个具名状态。存的仍是 speak/sound 两个字段（配置格式不变，
        // 老配置的任意组合都能原样映射回来），只有编辑器把它们呈现成一个选择。
        FillCombo(SoundCombo, new[]
        {
            (Strings.Get("Snd_None"), "none"), (Strings.Get("Snd_Sound"), "sound"),
            (Strings.Get("Snd_Speak"), "speak"), (Strings.Get("Snd_Both"), "both"),
        }, r.Speak ? (r.Sound ? "both" : "speak") : (r.Sound ? "sound" : "none"));
        AutoBox.Text = r.PopupTimeoutSeconds.ToString();
        RepeatBox.Text = r.RepeatMinutes.ToString();
        RepeatUntilBox.Text = r.RepeatUntil;
        DelayBox.Text = r.DelaySeconds.ToString();
        RandomBox.Text = r.RandomDelaySeconds.ToString();
        TriggerDelayOptions.IsExpanded = r.DelaySeconds != 0 || r.RandomDelaySeconds != 0;
        GraceBox.Text = r.GraceMinutes.ToString();
        CatchUpChk.IsChecked = r.CatchUpIfMissed;
        LoadDays(r.Days, Day1, Day2, Day3, Day4, Day5, Day6, Day7);
        OnceDateBox.Text = r.OnceDate;
        // 到期：有日期=勾着。空串是「永不到期」，也就是这个字段存在之前所有配置的行为。
        UntilBox.Text = r.UntilDate;
        UntilChk.IsChecked = !string.IsNullOrWhiteSpace(r.UntilDate);
        IdleBox.Text = r.IdleMinutes.ToString();
        BusyBox.Text = r.BusyMinutes.ToString();
        BatteryBox.Text = r.BatteryPercent.ToString();
        LoopMinBox.Text = r.IntervalMinutes.ToString();
        LoopUntilBox.Text = r.IntervalUntil;
        if (r.LibraryAction is { RequireConfirmation: false }) ActLibrary.IsChecked = true;
        else ActPopup.IsChecked = true;
        AutoFillMessage();

        UpdateTrig(); UpdateSMode(); UpdateRecur(); UpdateLibraryFields(); UpdateAction(); UpdateUntil();

        // 「进阶」折叠条标题实时等于催促/循环的行为句（见 ReminderDisplay.AdvancedSummary 的理由）。
        // 配过任意一项进阶的自动展开——别把已有配置藏没；全默认的收起，新用户只看到一句「到点触发一次」。
        foreach (var tb in new[] { RepeatBox, RepeatUntilBox, LoopMinBox, LoopUntilBox })
            tb.TextChanged += (_, _) => UpdateAdvHeader();
        UpdateAdvHeader();
        AdvExp.IsExpanded = r.RepeatMinutes > 0 || r.IntervalMinutes > 0 || r.CatchUpIfMissed || r.PopupTimeoutSeconds > 0
            || r.GraceMinutes != 5;   // 5 是模型默认；改过宽限也算「配过进阶」
        UpdateCrossingHint();
        Vis(PanelTimingRow, _allowRelativeTiming && r.Trigger == "time");
        AfterRadio.IsChecked = relative;
        AtRadio.IsChecked = !relative;
        _timingReady = true;
        PanelTiming_Changed(this, new RoutedEventArgs());
        if (_basicTask)
        {
            Title = Strings.Get("Ed_NewTask");
            // Keep visual and keyboard order together for a blank task.
            FormBody.Children.Remove(ActionCard);
            FormBody.Children.Insert(0, ActionCard);
            ScheduleCard.Margin = ActionCard.Margin;
            ActionCard.Margin = new Thickness(0);
            Vis(TaskListHint, false);
            UpdateTaskOptions();
            System.Windows.Input.FocusManager.SetFocusedElement(this, MsgBox);
        }
        if (_timingOnly)
        {
            Title = Strings.Get("Flow_ScheduleRule");
            SaveButton.Content = Strings.Get("Ed_Ok");
            ActLibrary.IsChecked = true;
            Vis(ActionCard, false); Vis(ActionRow, false); Vis(MessageRow, false); UpdateAction();
            System.Windows.Input.FocusManager.SetFocusedElement(this, TimeBox);
        }
    }

    // 「仅一次」是否真的生效：事件与「登录时」都不看周期（编辑器里那块也是藏着的），残留在下拉里的
    // "once" 只是往返保真的历史值。凡按 once 分支的地方（清循环、日期校验、标题句）都必须用这个有效值——
    // 用原始下拉值曾造出「标题说触发一次、保存后每 30 分钟跑一轮」的口是心非（评审 #3）。
    // 判据走 UsesRecurrence 而非 !IsEvent：后者把「登录时」错划进受周期约束的一侧，于是登录时下
    // 那个明明可见的循环行填了值会在保存时被静默清零。
    private bool IsEffectiveOnce()
        => AfterRadio.IsChecked == true || ComboVal(RecurCombo) == "once" && ReminderEvent.UsesRecurrence(ComboVal(TrigCombo));

    // 行为句里的分钟数取「保存后真正生效」的值：静默任务的催促不生效（FireReminder 固定返回 ok）、
    // 「仅一次」保存时强制清循环——照抄这两条口径，标题才不会许一个保存后不存在的行为。
    private void UpdateAdvHeader()
    {
        int rm = ActLibrary.IsChecked == true ? 0 : ParseOr(RepeatBox.Text, 0, min: 0);
        int im = IsEffectiveOnce() ? 0 : ParseOr(LoopMinBox.Text, 0, min: 0);
        AdvExp.Header = Strings.Lf("Ed_AdvHeader",
            ReminderDisplay.AdvancedSummary(rm, RepeatUntilBox.Text.Trim(), im, LoopUntilBox.Text.Trim()));
    }

    // 交叉口指路：「登录时 + 静默动作」与启动清单是同一件事的两条路，指路牌只在真走到路口时出现。
    private void UpdateCrossingHint()
        => Vis(LoginSilentHint, !_timingOnly && ComboVal(TrigCombo) == "startup" && ActLibrary.IsChecked == true);

    // 换触发方式要同时重算两组显隐：UpdateTrig 管触发本身那几行，UpdateRecur 管周期那四行 + 循环行。
    // 只调其一会留下上一种触发的残行（换到「解锁时」还挂着「每月第几天」）。
    // 标题句也要跟着换：触发决定「仅一次」是否生效（IsEffectiveOnce），不刷会沿用上一种触发的口径。
    private void Trig_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_timingReady && ComboVal(TrigCombo) != "time") AtRadio.IsChecked = true;
        UpdateTrig(); UpdateRecur(); UpdateCrossingHint(); UpdateAdvHeader();
        if (_timingReady) Vis(PanelTimingRow, _allowRelativeTiming && ComboVal(TrigCombo) == "time");
    }
    private void SMode_Changed(object sender, SelectionChangedEventArgs e) => UpdateSMode();
    private void Recur_Changed(object sender, SelectionChangedEventArgs e) { UpdateRecur(); UpdateAdvHeader(); }   // 「仅一次」清循环 → 标题跟着变
    private void OnYesType_Changed(object sender, SelectionChangedEventArgs e) => UpdateLibraryFields();

    private void Action_Changed(object sender, RoutedEventArgs e) { UpdateAction(); UpdateAdvHeader(); UpdateCrossingHint(); AutoFillMessage(); }   // 静默下催促不生效 → 标题跟着变

    // 静默动作仍需要名字，但不显示声音、回答与催促等只适用于弹窗的字段。
    private void UpdateAction()
    {
        bool silent = _timingOnly || ActLibrary.IsChecked == true;
        string label = Strings.Get(silent ? "Col_Name" : "Ed_ReminderMessage");
        if (MessageLabel != null) MessageLabel.Text = label;
        Vis(MsgBox, !silent);
        Vis(TaskNameBox, silent);
        Vis(SoundRow, !silent && !_basicTask);
        Vis(OnYesRow, !silent && !_basicTask);
        Vis(AutoRow, !silent);
        Vis(NagRow, !silent);
        UpdateLibraryFields();
    }

    private void UpdateTaskOptions()
    {
        // In the short form the chosen action supplies an optional name. Match the tab order to that workflow.
        ActionFields.Children.Remove(MessageRow);
        ActionFields.Children.Insert(ActionFields.Children.IndexOf(_basicTask ? LibraryActionRow : LoginSilentHint) + 1, MessageRow);
        Vis(MoreTaskOptions, _basicTask);
        Vis(TriggerRow, !_basicTask);
        Vis(SnapshotDetails, !_basicTask);
        SnapshotLaunchEditor.CompactAdvanced = _basicTask;
        Vis(AdvExp, !_basicTask);
        UpdateAction();
        UpdateTaskTargets();
    }

    private void ShowTaskOptions(object sender, RoutedEventArgs e)
    {
        _basicTask = false;
        UpdateTaskOptions();
        TrigCombo.Focus();
    }

    private void UpdateTrig()
    {
        var t = ComboVal(TrigCombo);
        bool ev = ReminderEvent.IsEvent(t);
        // 周期整块只对「按时间」有意义：登录时与事件都不看 recurType，留着等于让人配一个不起作用的东西。
        // 判据走共享谓词而不是就地写 == "time"：这次的整个 bug 类就是「编辑器藏了、运行期照旧过滤」的口径分家。
        // 周期与时刻并成一行之后，这一行的显隐就是原来那两行的同一个条件（UsesRecurrence 的定义即 trigger=="time"）。
        Vis(ScheduleRow, ReminderEvent.UsesRecurrence(t));
        // 宽限与错过必补的适用范围**不一样宽**，各走运行期那一份判据（见 ReminderEvent 里那两个谓词）：
        // 宽限量的是「到点之后几分钟内还算不迟到」，只有按时间触发谈得上；
        // 错过必补还管「跨天的陈旧稍后补发一次」，那一条连「登录时」也算在内——
        // 以前两行都按 == "time" 藏，于是登录时身上那个看不见的勾选仍在决定要不要补响。
        Vis(GraceRow, ReminderEvent.HonoursGrace(t)); Vis(CatchUpRow, ReminderEvent.HonoursCatchUp(t));
        Vis(StartupRow, t == "startup");
        Vis(IdleRow, t == "idle");
        Vis(BusyRow, t == "busy");
        Vis(BatteryRow, t == "lowBattery");
        Vis(EventDaysRow, ev);
    }
    private void UpdateSMode()
    {
        bool show = ComboVal(SModeCombo) != "any";
        Vis(SHourBox, show); Vis(SHourLbl, show);
    }
    private void UpdateRecur()
    {
        // 登录时/事件触发下周期整块已被 UpdateTrig 隐藏；这里按 recurType 分的显隐对它们没有意义，
        // 四个 Row 直接收掉后返回，避免两处显隐逻辑打架（谁后跑谁说了算）。两个例外：
        //   · DaysRow —— 星期过滤对事件触发仍然有效（「工作日解锁时打卡」），故事件下保留、登录时收掉；
        //   · LoopRow —— 循环运行（每 N 分钟）不属于「周期」，两者下都依旧有效（见 TimeLabel 的循环后缀）。
        var t = ComboVal(TrigCombo);
        if (!ReminderEvent.UsesRecurrence(t))   // 同 UpdateTrig：周期判据只此一处，别就地写 == "time"
        {
            Vis(DaysRow, ReminderEvent.IsEvent(t));
            Vis(IntervalRow, false); Vis(MonthlyRow, false); Vis(OnceRow, false);
            Vis(LoopRow, true);
            Vis(UntilRow, true);   // 到期对事件与「登录时」同样成立（「这周五之前每次解锁打卡」）
            UpdateUntil();
            return;
        }
        var r = ComboVal(RecurCombo);
        Vis(DaysRow, r == "daily"); Vis(IntervalRow, r == "everyNDays"); Vis(MonthlyRow, r == "monthly");
        Vis(OnceRow, r == "once");
        Vis(LoopRow, r != "once");   // 仅一次与循环运行互斥：once 隐藏循环行，保存时强制 IntervalMinutes=0
        // 「仅一次」自己就带日期，且响完自动取消勾选——再摆一个到期框是让用户在两个日期之间猜哪个说了算。
        Vis(UntilRow, r != "once");
        UpdateUntil();
    }

    // 到期那一行内部：没勾就不出现日期框与选择按钮（填了不生效的控件不出现，见 UpdateAction）。
    private void UpdateUntil()
    {
        bool on = UntilChk.IsChecked == true;
        Vis(UntilBox, on); Vis(UntilPickBtn, on);
    }

    private void Until_Changed(object sender, RoutedEventArgs e) => UpdateUntil();
    private void UpdateLibraryFields()
    {
        if (LibraryActionRow != null)
            Vis(LibraryActionRow, !_timingOnly && (ActLibrary.IsChecked == true
                || ActPopup.IsChecked == true && ComboVal(OnYesTypeCombo) == "library"));
    }

    private void LibraryTargetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ActionAfterDelayBox == null) return;
        if (e.RemovedItems.OfType<ActionDefinition>().FirstOrDefault() is { } previous)
            _afterDelayDrafts[previous.Id] = ActionAfterDelayBox.Text;
        var selected = LibraryActionPicker.SelectedValue as string;
        ActionAfterDelayBox.Text = selected != null && _afterDelayDrafts.TryGetValue(selected, out var draft)
            ? draft : (OriginalTarget(selected)?.AfterDelayMs ?? 0).ToString(CultureInfo.CurrentCulture);
        UpdatePrivateEditor();
    }

    private void UpdatePrivateEditor()
    {
        if (SnapshotEditor == null) return;
        Vis(SnapshotEditor, _snapshot != null && LibraryActionPicker.SelectedValue as string == _snapshot.Id);
        Vis(SnapshotHint, _snapshot?.Content is not ActionTemplateCall);
        Vis(SnapshotUrlBox, _snapshot?.Content is UrlOperation);
        Vis(EditSnapshotButton, _snapshot?.Content is ActionProgram or ScriptOperation);
        Vis(AppendTaskStepRow, _snapshot?.Content is UrlOperation or LaunchOperation);
        ShowLaunchSteps(_snapshot?.Content as ActionProgram);
        UpdateCapturedInputs();
        UpdateTaskTargets();
        if (_timingReady) AutoFillMessage();
    }

    private void ShowLaunchSteps(ActionProgram? program, bool keepEmptyDraft = false)
    {
        bool simple = LaunchSteps.Open(program, keepEmptyDraft);
        Vis(LaunchSteps, simple);
        EditSnapshotButton.Content = Strings.Get(simple ? "Builder_Advanced" : "Flow_EditSnapshot");
    }

    private void UpdateTaskTargets()
    {
        var selected = LibraryActionPicker.SelectedItem as ActionDefinition;
        Vis(ActionOptions, selected != null);
        Vis(TargetDropdown, LibraryActionPicker.HasItems && (!_basicTask || selected != null && _actionCatalog.Actions.Count > 0));
        Vis(QuickTaskTargets, _basicTask && (selected == null || selected != _snapshot));
        bool hasLibrary = _actionCatalog.Actions.Count > 0;
        Vis(PickTaskActionsButton, hasLibrary || selected == null);
        PickTaskActionsButton.Content = hasLibrary ? Strings.Get("Task_PickActions") :
            Strings.Get("Kind_url") + (Strings.IsRightToLeft ? " ← " : " → ") + Strings.Get("Kind_app");
        TaskActionBtn.Content = Strings.Get(selected != null ? "Task_ReplaceAction" : _basicTask ? "Task_MoreActions" : "Menu_NewAction");
        var order = ActionDefinitions.SimpleCombinationTargets(selected, _actionCatalog);
        Vis(SequencePreviewRow, order.Length > 0);
        if (order.Length == 0) return;
        var names = _actionCatalog.Actions.ToDictionary(action => action.Id, action => action.Name);
        TaskSequencePreview.Text = Strings.Lf("Combine_Order", order.Length) + Environment.NewLine + string.Join(Environment.NewLine, order.Select((id, i) =>
            $"{i + 1}. {names.GetValueOrDefault(id) ?? Strings.Lf("Flow_ActionMissing", id)}"));
    }

    private void SetTaskTarget(string? selectedId)
    {
        var targets = _actionCatalog.Actions.ToList();
        if (_snapshot != null) targets.Insert(0, _snapshot);
        if (!string.IsNullOrEmpty(selectedId) && targets.All(action => action.Id != selectedId))
            targets.Add(new() { Id = selectedId, Name = Strings.Lf("Flow_ActionMissing", selectedId) });
        LibraryActionPicker.ItemsSource = targets;
        LibraryActionPicker.SelectedValue = selectedId;
    }

    private void PickTaskActions_Click(object sender, RoutedEventArgs e)
    {
        var catalog = ConfigStore.DeepClone(_readCatalog());
        if (catalog.Actions.Count == 0 && (_actionCatalog.Actions.Count == 0 || LibraryActionPicker.SelectedItem == null))
        {
            _actionCatalog = catalog;
            var firstSteps = new ActionProgram { Steps = [NewLaunchStep(new UrlOperation()), NewLaunchStep(new StartProgramOperation())] };
            InstallSnapshot(new() { Name = Strings.Get("Flow_Title"), Content = firstSteps });
            LaunchSteps.FocusStep(0);
            return;
        }
        var current = LibraryActionPicker.SelectedItem as ActionDefinition;
        var sequence = current == _snapshot ? ActionDefinitions.SimpleCombinationTargets(_snapshot, _actionCatalog) : [];
        string[] initial = sequence.Length > 0 ? sequence : current != null && current != _snapshot ? [current.Id] : [];
        var picker = ActionCombineWindow.ForTask(catalog, initial);
        picker.Owner = this;
        if (ShowModal(picker, this) != true) return;
        var ids = picker.OrderedIds;
        _actionCatalog = catalog;
        if (ids.Length == 1)
        {
            SetTaskTarget(ids[0]);
            return;
        }
        if (ids.SequenceEqual(initial)) { SetTaskTarget(current!.Id); return; }
        var combined = ActionDefinitions.Combine(_actionCatalog, ids, useSelectionOrder: true);
        string SequenceName(string[] orderedIds)
        {
            var labels = orderedIds.Take(2).Select(id => _actionCatalog.Actions.FirstOrDefault(a => a.Id == id)?.Name ?? id);
            return string.Join(Strings.IsRightToLeft ? " ← " : " → ", orderedIds.Length > 2 ? labels.Append("…") : labels);
        }
        combined.Name = SequenceName(ids);
        if (sequence.Length == 0)
        {
            InstallSnapshot(combined);
            return;
        }
        var program = (ActionProgram)_snapshot!.Content;
        var oldSteps = program.Steps.ToDictionary(step => step.Inputs["actionId"].Value);
        program.Steps = ((ActionProgram)combined.Content).Steps.Select(step => oldSteps.GetValueOrDefault(step.Inputs["actionId"].Value) ?? step).ToList();
        if (SnapshotNameBox.Text == Strings.Lf("Group_CombinedName", sequence.Length) || SnapshotNameBox.Text == SequenceName(sequence))
            SnapshotNameBox.Text = _snapshot.Name = combined.Name;
        AutoFillMessage();
        SetTaskTarget(_snapshot.Id);
        UpdateTaskTargets();
    }

    private void UpdateCapturedInputs()
    {
        var captured = OriginalTarget(LibraryActionPicker.SelectedValue as string)?.CapturedVariables;
        Vis(CapturedInputsRow, captured?.Count > 0);
        CapturedInputsText.Text = Strings.Lf("Flow_CapturedInputs", string.Join(", ", captured?.Keys.AsEnumerable() ?? []));
    }

    private string[] _affectedCaptures = [];
    private void ClearCaptured(object sender, RoutedEventArgs e)
    {
        if (_affectedCaptures.Length == 0) _original.LibraryAction?.CapturedVariables.Clear();
        else
        {
            foreach (var key in _affectedCaptures) _original.LibraryAction?.CapturedVariables.Remove(key);
            _affectedCaptures = [];
            ClearCapturedButton.Content = Strings.Get("Flow_ClearCaptured");
            ClearCapturedButton.ToolTip = Strings.Get("Flow_ClearCapturedTip");
        }
        UpdateCapturedInputs();
    }

    private ActionReminderReference? OriginalTarget(string? selectedId)
    {
        var original = _original.LibraryAction;
        return original != null && (original.Snapshot?.Id ?? original.ActionId) == selectedId ? original : null;
    }

    private bool EditDefinition(ActionDefinition definition)
    {
        var document = ConfigStore.DeepClone(_actionCatalog); document.Actions.RemoveAll(action => action.Id == definition.Id); document.Actions.Add(definition);
        if (definition.Content is ActionProgram program) {
            var editor = new ActionProgramWindow(program, new(document, definition.Id, Reminders: _referenceReminders, CanEditPublicSubprograms: false)) { Owner = this };
            if (editor.ShowDialog() != true) return false; definition.Content = editor.Program; editor.CopyActionSettingsTo(definition); return true;
        }
        if (definition.Content is ScriptOperation) {
            ActionScriptRunner? runner = System.Windows.Application.Current is App app ? app.RunLibraryScriptDraft : null;
            var editor = new ActionScriptWindow(definition, document, runner) { Owner = this };
            if (editor.ShowDialog() != true) return false;
            definition.Name = editor.Definition.Name; definition.Content = editor.Definition.Content; return true;
        }
        return true;
    }

    private void NewLaunch_Click(object sender, RoutedEventArgs e)
    {
        var button = (System.Windows.Controls.Button)sender;
        CreateInlineAction((string)button.Tag, (string)button.Content);
        if (_snapshot?.Content is UrlOperation) SnapshotUrlBox.Focus();
        else SnapshotLaunchEditor.TargetBox.Focus();
    }

    private static ActionProgramStep NewLaunchStep(ActionContent operation)
        => new TaskLaunchStep(Guid.NewGuid().ToString(), operation).Build();

    private void NewWait_Click(object sender, RoutedEventArgs e)
    {
        var steps = new ActionProgram { Steps = [TaskStepDraft.Create("delay").Build()] };
        InstallSnapshot(new() { Name = Strings.Get("Flow_Title"), Content = steps });
        LaunchSteps.FocusStep(0);
    }

    private void CaptureWebsite(UrlOperation url)
    {
        if (url.Url != SnapshotUrlBox.Text) url.Url = TaskLaunchStep.CompleteWebAddresses(SnapshotUrlBox.Text);
    }

    private void AppendTaskStep(object sender, RoutedEventArgs e)
    {
        if (_snapshot?.Content is not (UrlOperation or LaunchOperation)) return;
        if (_snapshot.Content is UrlOperation url) CaptureWebsite(url);
        else SnapshotLaunchEditor.Capture();
        var first = new TaskLaunchStep(Guid.NewGuid().ToString(), _snapshot.Content);
        var next = TaskStepDraft.Create((string)((FrameworkElement)sender).Tag);
        _snapshot.Content = new ActionProgram { Steps = [first.Build(), next.Build()] };
        if (SnapshotNameBox.Text == Strings.Get(first.LabelKey))
            SnapshotNameBox.Text = _snapshot.Name = Strings.Get("Flow_Title");
        SnapshotLaunchEditor.SetOperation(null);
        UpdatePrivateEditor();
        if (LaunchSteps.Visibility == Visibility.Visible) LaunchSteps.FocusStep(1);
        else EditSnapshotButton.Focus();
    }

    private void EditSnapshot(object sender, RoutedEventArgs e)
    {
        if (_snapshot == null) return;
        _snapshot.Name = SnapshotNameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(_snapshot.Name)) { Warn(Strings.Get("Input_Invalid")); return; }
        if (!LaunchSteps.Capture(Warn)) return;
        bool wasInline = LaunchSteps.Visibility == Visibility.Visible;
        if (EditDefinition(_snapshot))
        {
            SnapshotNameBox.Text = _snapshot.Name;
            ShowLaunchSteps(_snapshot.Content as ActionProgram, keepEmptyDraft: wasInline);
            UpdateTaskTargets();
            AutoFillMessage();
        }
    }

    // HH:mm 校验用引擎共享 pattern；先经 FormatTimeHHmm 规整，"9:00" 这类单位数小时输入不再被拒（保存时同样走规整）。
    private static readonly Regex HhmmRe = new(ReminderEngine.HhmmPattern);

    // 日期校验必须用真实解析而非「形状」正则：^\d{4}-\d{2}-\d{2}$ 会放行 2026-02-30 / 2026-13-45 这种
    // 日历上不存在的日期，而 IsRecurrenceDueToday 对解析不了的日期一律按「今天」兜底——
    // 于是「每 7 天」静默退化成每天、「仅一次」当场就弹。拦在输入处，别让打错一位变成天天弹。
    public static bool IsDate(string s) => DurationText.TryParseDate(s, out _);

    private void AutoFillMessage()
    {
        if (!_useAutomaticName || ActLibrary.IsChecked != true) return;
        var target = LibraryActionPicker.SelectedItem as ActionDefinition;
        string name = target?.Name ?? "";
        if (target != null && target == _snapshot && LaunchSteps.Visibility == Visibility.Visible)
        {
            string sequence = LaunchSteps.SuggestedName();
            if (sequence.Length > 0) name = sequence;
        }
        if (TaskNameBox.Text == name) return;
        _settingName = true;
        try { TaskNameBox.Text = name; }
        finally { _settingName = false; }
    }

    // —— 选择器：取消则不动原值 ——
    private void PickAnchor_Click(object sender, RoutedEventArgs e) { if (Pickers.PickDate(this, AnchorBox.Text) is string d) AnchorBox.Text = d; }
    private void PickOnce_Click(object sender, RoutedEventArgs e) { if (Pickers.PickDate(this, OnceDateBox.Text) is string d) OnceDateBox.Text = d; }
    private void PickUntil_Click(object sender, RoutedEventArgs e) { if (Pickers.PickDate(this, UntilBox.Text) is string d) UntilBox.Text = d; }

    private void CreateInlineAction(string kind, string name)
    {
        ActionContent content = (ActionContent?)BasicOperation.Create(kind) ?? (kind switch { "program" => new ActionProgram(), "script" => new ScriptOperation { Source = ActionScriptWindow.InitialSource },
            _ => TaskLaunchStep.CreateOperation(kind) });
        var definition = new ActionDefinition { Name = name, Content = content };
        if (!EditDefinition(definition)) return;
        InstallSnapshot(definition);
    }

    private void InstallSnapshot(ActionDefinition definition)
    {
        _snapshot = definition;
        SetTaskTarget(definition.Id);
        SnapshotNameBox.Text = definition.Name;
        SnapshotUrlBox.Text = (definition.Content as UrlOperation)?.Url ?? ""; SnapshotLaunchEditor.SetOperation(definition.Content as LaunchOperation);
        ShowTemplateSettings();
        SnapshotBasicEditor.SetOperation(definition.Content as BasicOperation);
        if (ActPopup.IsChecked != true) ActLibrary.IsChecked = true;
        UpdatePrivateEditor();
        UpdateAction();
    }
    private void ShowTemplateSettings()
    {
        if (System.Windows.Application.Current is App app && ReferenceEquals(_readCatalog(), app.SavedActionCatalog))
            TemplateSettings.Show(_snapshot?.Content, _actionCatalog, () => _snapshot!, call => _snapshot!.Content = call, app.SavePersonalTemplate);
        else TemplateSettings.Show(_snapshot?.Content, _actionCatalog);
    }

    internal ContextMenu BuildTaskActionMenu()
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        ActionCreationMenu.AddCalls(menu, _actionCatalog, definition =>
        {
            InstallSnapshot(definition);
            TemplateSettings.RevealSettings(focusFirst: true);
        });
        menu.Items.Add(new Separator());
        foreach (var (kind, label) in new[] { ("url", "Kind_url"), ("app", "Kind_app"), ("file", "Action_OpenFile"),
            ("folder", "Action_OpenFolder"), ("program", "Flow_Title"), ("script", "Script_New") }.Concat(BasicOperation.Types)) {
            if (QuickTaskTargets.Visibility == Visibility.Visible && LibraryActionPicker.SelectedItem == null
                && kind is "url" or "app" or "file" or "folder") continue;
            string selected = kind;
            string iconKind = kind switch { "program" => "composite", "file" => "openFile", "folder" => "openFolder", _ => kind };
            var icon = IconVisual.Make(PanelIcon.Resolve(null, iconKind), 18, (System.Windows.Media.Brush)FindResource("BrushPaper"));
            var item = new MenuItem { Header = Strings.Get(label), Tag = selected, Icon = icon };
            item.Click += (_, _) => CreateInlineAction(selected, Strings.Get(label)); menu.Items.Add(item);
        }
        return menu;
    }
    private void ChooseTaskAction_Click(object sender, RoutedEventArgs e) => EditorUi.OpenMenuAt(TaskActionBtn, BuildTaskActionMenu(), System.Windows.Controls.Primitives.PlacementMode.Bottom);

    private void PanelTiming_Changed(object sender, RoutedEventArgs e)
    {
        if (!_timingReady || AfterRow == null) return;
        bool after = AfterRadio.IsChecked == true;
        Vis(AfterRow, after);
        Vis(ScheduleRow, !after);
        if (after) { Vis(OnceRow, false); Vis(DaysRow, false); Vis(UntilRow, false); Vis(IntervalRow, false); Vis(MonthlyRow, false); Vis(LoopRow, false); }
        else { UpdateTrig(); UpdateRecur(); }
        UpdateAdvHeader();
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        bool after = AfterRadio.IsChecked == true;
        var trig = after ? "time" : ComboVal(TrigCombo);
        var recur = after ? "once" : ComboVal(RecurCombo);
        var time = DurationText.FormatTimeHHmm(TimeBox.Text);
        var onceDate = OnceDateBox.Text.Trim();
        DateTime? scheduledAt = null;
        if (after)
        {
            if (!int.TryParse(AfterMinutesBox.Text, out int minutes) || minutes is < 1 or > 10080)
            { WarnField("Delay_Invalid", AfterMinutesBox); return; }
            scheduledAt = DateTime.Now.AddMinutes(minutes);
            time = scheduledAt.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
            onceDate = ReminderEngine.DateKey(scheduledAt.Value);
        }
        else if (trig == "time")
        {
            if (!HhmmRe.IsMatch(time)) { WarnField("Val_TimeFormat", TimeBox); return; }
            if (recur == "once" && _original.ScheduledAt is DateTime originalDue)
            {
                var appointment = onceDate + " " + time;
                if (!DateTime.TryParseExact(appointment, "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due))
                { WarnField("Val_OnceDate", OnceDateBox); return; }
                // Preserve seconds when the user leaves the displayed minute unchanged.
                scheduledAt = originalDue.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) == appointment ? originalDue : due;
                if (scheduledAt <= DateTime.Now) { WarnField("Panel_Future", due.Date < DateTime.Today ? OnceDateBox : TimeBox); return; }
            }
        }
        // 弹窗必须有内容；静默动作的空名称从所选定义补齐。
        bool silent = _timingOnly || ActLibrary.IsChecked == true;
        if (silent) AutoFillMessage();
        if (!silent && string.IsNullOrWhiteSpace(MsgBox.Text)) { WarnField("Val_MsgRequired", MsgBox); return; }
        var repUntil = RepeatUntilBox.Text.Trim();
        if (NagRow.Visibility == Visibility.Visible && repUntil != "" && !HhmmRe.IsMatch(DurationText.FormatTimeHHmm(repUntil)))
        { AdvExp.IsExpanded = true; WarnField("Val_RepeatUntil", RepeatUntilBox); return; }
        var anchor = AnchorBox.Text.Trim();
        if (IntervalRow.Visibility == Visibility.Visible && anchor != "" && !IsDate(anchor)) { WarnField("Val_Anchor", AnchorBox); return; }

        // 事件触发下原样往返（曾经强改成 daily，评审 #4 指出那会静默改写用户数据：把月度提醒切去事件试了一下
        // 再切回来，周期就丢了）。「残留 once 会被误分支」的风险改由运行时守卫兜住：
        // Decide/ShouldDisableAfterOnce/编辑器口径全部按 IsEvent 忽略不适用的周期——保存永远保真，运行时各自把关。
        // 「仅一次」的日期校验只在它真生效时做：事件触发下 once 是隐藏的历史值，为它弹「日期已过」是无中生有。
        bool effOnce = IsEffectiveOnce();   // 与折叠条标题同一个判据，别在这儿再手写一遍
        if (effOnce && onceDate != "" && !IsDate(onceDate)) { WarnField("Val_OnceDate", OnceDateBox); return; }
        // 日期已过：提示但放行——不替用户做主（与项目校验风格一致，只拦真正会崩的）。
        if (!_timingOnly && effOnce && onceDate != ""
            && DateTime.TryParseExact(onceDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var od)
            && od.Date < DateTime.Today)
            Warn(Strings.Get("Val_OnceDatePast"));
        // 到期：勾了才认这个框，不勾=永不到期（也就是这个字段存在之前所有配置的行为）。
        // 到期日填成过去的只拦格式、不弹「已过」——那恰恰是「这条到此为止、帮我停掉」的合法写法，
        // 而运行期会照实把它取消勾选并说一句为什么，不需要在保存时替用户做主。
        var untilDate = UntilRow.Visibility == Visibility.Visible && UntilChk.IsChecked == true ? UntilBox.Text.Trim() : "";
        if (untilDate != "" && !IsDate(untilDate)) { WarnField("Val_UntilDate", UntilBox); return; }
        var loopUntil = LoopUntilBox.Text.Trim();
        // 专用文案：弹窗模式下催促行与循环行同时可见、各有一个 HH:mm 截止框，复用「重复直到」的提示
        // 会把用户指向另一个框去改（他改了也不会好）。
        if (LoopRow.Visibility == Visibility.Visible && loopUntil != "" && !HhmmRe.IsMatch(DurationText.FormatTimeHHmm(loopUntil)))
        { AdvExp.IsExpanded = true; WarnField("Val_LoopUntil", LoopUntilBox); return; }
        // 解析失败/越界回退默认。
        int iv = ParseOr(IntervalBox.Text, 1, min: 1);
        int md = ParseOr(MonthlyBox.Text, 1, min: 1);
        int sh = ParseOr(SHourBox.Text, 9, min: 0, max: 23);
        int sw = ParseOr(SWithinBox.Text, 10, min: 0);
        int au = ParseOr(AutoBox.Text, 0, min: 0);
        int rm = ParseOr(RepeatBox.Text, 0, min: 0);
        if (!ReadDelay(DelayBox, TriggerDelayOptions, out int ds)
            || !ReadDelay(RandomBox, TriggerDelayOptions, out int rd)) return;
        int gm = ParseOr(GraceBox.Text, 5, min: 0);

        // 只在周期真生效时补起算日：给「登录时」补一个起算日，等于把它钉成每 N 天才认一次登录，
        // 而那块 UI 对它是隐藏的，用户既看不见也改不掉。
        if (recur == "everyNDays" && anchor == "" && ReminderEvent.UsesRecurrence(trig))
            anchor = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        var days = CollectDays(Day1, Day2, Day3, Day4, Day5, Day6, Day7);

        var yType = ComboVal(OnYesTypeCombo);
        bool useLibrary = !_timingOnly && ActionRow.Visibility == Visibility.Visible && (ActLibrary.IsChecked == true
            || ActPopup.IsChecked == true && yType == "library");
        ActionReminderReference? libraryReference = null;
        if (useLibrary)
        {
            var selected = LibraryActionPicker.SelectedValue as string ?? "";
            if (selected.Length == 0)
            {
                var firstChoice = _actionCatalog.Actions.Count > 0 ? PickTaskActionsButton
                    : NewUrlButton.IsVisible ? NewUrlButton : TaskActionBtn;
                WarnAt(Strings.Get("Task_ChooseFirstAction"), firstChoice);
                return;
            }
            bool snapshot = _snapshot != null && selected == _snapshot.Id;
            if (snapshot && LaunchSteps.Visibility == Visibility.Visible)
            {
                if (!LaunchSteps.ValidateTargets(Warn) || !LaunchSteps.Capture(Warn)) return;
            }
            if (snapshot) _snapshot!.Name = SnapshotNameBox.Text.Trim();
            if (snapshot && _snapshot!.Content is UrlOperation url) CaptureWebsite(url);
            if (snapshot) { SnapshotLaunchEditor.Capture(); SnapshotBasicEditor.Capture(); TemplateSettings.Capture(); }
            if (!ReadDelay(ActionAfterDelayBox, ActionOptions, out int afterDelay)) return;
            var original = OriginalTarget(selected);
            libraryReference = new() { ActionId = snapshot ? "" : selected, Snapshot = snapshot ? ConfigStore.DeepClone(_snapshot) : null, InputParameter = LibraryParameterBox.Text,
                AfterDelayMs = afterDelay,
                CapturedVariables = snapshot && original != null ? ConfigStore.DeepClone(original.CapturedVariables) : new(),
                RequireConfirmation = ActPopup.IsChecked == true };
            FrameworkElement? targetField = snapshot && _snapshot!.Content is ActionTemplateCall ? TemplateSettings : null;
            try
            {
                libraryReference.Validate();
                var currentCatalog = _readCatalog();
                string[] targets = snapshot ? ActionDefinitions.SimpleCombinationTargets(_snapshot, _actionCatalog) : [selected];
                if (targets.Except(currentCatalog.Actions.Select(a => a.Id), StringComparer.Ordinal).FirstOrDefault() is { } missing)
                    throw new InvalidOperationException(Strings.Lf("Flow_ActionMissing", missing));
                if (libraryReference.Snapshot != null)
                {
                    var plan = new ActionReminderPlan(new() { LibraryAction = libraryReference }, currentCatalog);
                    targetField = plan.Action.Content switch
                    {
                        UrlOperation => SnapshotUrlBox,
                        LaunchOperation launch when string.IsNullOrWhiteSpace(launch.Target) => SnapshotLaunchEditor.TargetBox,
                        _ => targetField,
                    };
                    ActionLibraryDocument.ValidateContent(plan.Action.Content, plan.Document.PublicSubprograms, plan.Document);
                }
            }
            catch (Exception ex) { WarnAt(ex.Message, targetField); return; }
        }
        Result = new Reminder
        {
            LibraryAction = libraryReference,
            ScheduledAt = scheduledAt,
            Trigger = trig,
            Time = time,
            Days = days,
            RecurType = recur,
            IntervalDays = iv,
            MonthlyDay = md,
            StartupHourMode = ComboVal(SModeCombo),
            StartupHour = sh,
            StartupWithinMinutes = sw,
            Message = _timingOnly ? _original.Message : silent ? TaskNameBox.Text : MsgBox.Text,
            UseAutomaticName = libraryReference is { RequireConfirmation: false } && _useAutomaticName,
            Speak = ComboVal(SoundCombo) is "speak" or "both",
            Sound = ComboVal(SoundCombo) is "sound" or "both",
            // 编辑过就不再是「临时」——打开编辑器改一遍，等于把这个随手计时器收编成自己的提醒。
            // 反过来保留 Temporary 会招来一个无声删除：编辑器为往返保真会原样存回 onceDate，
            // 于是一条被改成「每天 07:00」的提醒身上还挂着昨天的 onceDate，启动时的过期临时项清理
            // 会把它连根删掉——用户既没得到提示，也不知道自己动过什么。
            // 代价是反向的：只打开看看就点确定，它从此不再自删、响完留一行。那一行看得见、删得掉，
            // 比静默消失一条你想要的提醒轻得多。
            Temporary = false,
            GraceMinutes = gm,
            CatchUpIfMissed = CatchUpChk.IsChecked == true,
            DelaySeconds = ds,
            RandomDelaySeconds = rd,
            RepeatMinutes = libraryReference is { RequireConfirmation: false } ? 0 : rm,
            RepeatUntil = DurationText.FormatTimeHHmm(RepeatUntilBox.Text),
            AnchorDate = anchor,
            PopupTimeoutSeconds = au,
            // effOnce 而非 recur=="once"：事件触发下 LoopRow 可见、once 只是隐藏的历史值，按原始值清会吞掉刚填的循环。
            IntervalMinutes = effOnce ? 0 : ParseOr(LoopMinBox.Text, 0, min: 0),
            IntervalUntil = DurationText.FormatTimeHHmm(LoopUntilBox.Text),
            OnceDate = onceDate,
            UntilDate = untilDate,
            IdleMinutes = ParseOr(IdleBox.Text, 10, min: 1),
            BusyMinutes = ParseOr(BusyBox.Text, 30, min: 1),
            BatteryPercent = ParseOr(BatteryBox.Text, 20, min: 1, max: 100),
            Enabled = _original.Enabled,   // 保留启用/禁用态：编辑提醒不应把用户关掉的提醒又打开
        };
        if (_timingOnly)
            try { ActionAppointmentTiming.FromReminder(Result).Validate(DateTime.Now); }
            catch (Exception ex) { BrandDialog.Warn(this, Title, ex.Message); Result = null; return; }
        DialogResult = true;
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        string summary = ReminderDisplay.ScheduleSummary(_original);
        string text = string.IsNullOrWhiteSpace(summary) ? Strings.Get("Tab_Reminder") : summary;
        if (!BrandDialog.Confirm(this, Strings.Get("Confirm_Title"),
                Strings.Lf("Confirm_DeleteItem", text),
                ToastLevel.Warn, Strings.Get("Btn_Delete"), Strings.Get("Confirm_Keep"))) return;

        IsDeleted = true;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void Warn(string message) => BrandDialog.Warn(this, Title, message);

    private bool ReadDelay(System.Windows.Controls.TextBox box, Expander options, out int value)
    {
        if (int.TryParse(box.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out value) && value >= 0) return true;
        options.IsExpanded = true;
        WarnField("Task_NonnegativeDelay", box);
        return false;
    }

    private void WarnField(string key, System.Windows.Controls.TextBox field)
        => WarnAt(Strings.Get(key), field);

    private void WarnAt(string message, FrameworkElement? field)
    {
        Warn(message);
        if (field == null) return;
        if (field is TemplateSettingsEditor settings) { settings.RevealSettings(focusFirst: true); return; }
        field.BringIntoView();
        field.Focus();
        if (field is System.Windows.Controls.TextBox text) text.SelectAll();
    }

    // 新建提醒的起手值：一小时后的“仅一次”，不是模型默认的“每天 09:00”。
    // 普通用户点“新增”通常是要一件马上/当天发生的事；静默落到每天会把一次性提醒
    // 变成长期打扰，而周期又只在下拉里一行字，保存前不容易发现。选“仅一次”后
    // 日期行会直接显示出来，想改成每天也只是下拉一次的事。
    public static Reminder NewReminderSeed(DateTime? now = null)
    {
        var due = (now ?? DateTime.Now).AddHours(1);
        return new Reminder
        {
            RecurType = "once",
            Time = due.ToString("HH:mm", CultureInfo.InvariantCulture),
            OnceDate = due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        };
    }

    public static (Reminder? Result, bool Deleted) EditWithDelete(
        Window? owner, Reminder? reminder, bool canDelete = false, bool relative = false, ActionLibraryDocument? actions = null,
        Func<ActionLibraryDocument>? currentActions = null, ActionReference? affected = null)
    {
        var dlg = new ReminderEditorWindow(reminder, canDelete, relative, actions: actions, currentActions: currentActions)
            { Owner = owner, ShowActivated = owner?.ShowActivated ?? true };
        if (affected != null)
        {
            dlg.Loaded += (_, _) => dlg.TemplateSettings.OfferParameterReset(affected.Parameters, dlg._actionCatalog);
            if (affected.Captures.Length > 0)
            {
                dlg._affectedCaptures = affected.Captures;
                dlg.ClearCapturedButton.Content = Strings.Get("Ref_ClearInputs");
                dlg.ClearCapturedButton.ToolTip = string.Join(", ", affected.Captures);
            }
        }
        DialogForeground.Arm(dlg);
        bool? ok = EditorUi.ShowModal(dlg, owner);
        if (ok == true && dlg.IsDeleted) return (null, true);
        return (ok == true ? dlg.Result : null, false);
    }

    public static Reminder? Edit(Window? owner, Reminder? reminder, bool relative = false, ActionLibraryDocument? actions = null,
        Func<ActionLibraryDocument>? currentActions = null)
    {
        var (result, _) = EditWithDelete(owner, reminder, relative: relative, actions: actions, currentActions: currentActions);
        return result;
    }
}
