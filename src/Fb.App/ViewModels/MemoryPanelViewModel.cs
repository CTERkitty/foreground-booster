using System.Collections.ObjectModel;
using Fb.App.Engine;
using Fb.App.Services;
using Fb.Core;
using Fb.Core.Mvvm;

namespace Fb.App.ViewModels;

/// <summary>
/// 内存清理面板。三件事是硬要求：
/// <list type="number">
/// <item>「立即清理」必须传 requireUserIdle:false —— 用户点了按钮就该动手，哪怕他正在用电脑。</item>
/// <item>「立即清理」走**激进档**（M6）：清全部待命页 + 不设候选上限，效果要看得见；
/// 力度、代价（之后要重新读盘）、以及"非管理员时哪一步没执行"都写在结果里。</item>
/// <item>文案绝不出现「已优化内存 / 系统更快」：主数字叫「已回收工作集」，并解释页是被换出而不是被释放。</item>
/// </list>
/// </summary>
public sealed class MemoryPanelViewModel : ObservableObject
{
    private readonly EngineHost _engine;
    private readonly UiSettingsStore _settings;
    private readonly bool _loading;

    private string _availText = "—";
    private string _usedText = "—";
    private string _percentText = "—";
    private double _loadPercent;
    private string _sampleNote = string.Empty;

    private bool _thresholdEnabled;
    private double _thresholdPercent;
    private bool _intervalEnabled;
    private double _intervalMinutes;
    private bool _purgeLowPriorityStandby;

    private bool _cleaning;

    /// <summary>
    /// T38：上一次深度清理的时间。冷却规则——按下去第一次是最深度清理，
    /// 之后 10 分钟内再重复按，执行低优先级的清理（不必再提示）。
    /// </summary>
    private DateTime _lastDeepCleanTime = DateTime.MinValue;
    private bool _cleanJustFinished;

    /// <summary>清理过程中按钮动画的最短展示时长（毫秒）：T42 形变动画总时长约 0.66s，留一点余量。</summary>
    private const int MinButtonAnimMs = 1500;
    /// <summary>结果标题。初值留空（用户要求删掉「还没有清理记录」提示）；
    /// 清理成功后写入「已释放 xxx MB」等真实结果。</summary>
    private string _resultHeadline = string.Empty;
    private string _resultDetail = string.Empty;
    private string _skipCountsText = string.Empty;
    private string _cooldownText = string.Empty;

    // ---- T13：频繁手动清理提醒 ----
    // 判据在 Core（ManualCleanReminder），这里只保留它的一份状态与"当前要不要显示"。
    private readonly ManualCleanReminder _frequentClean = new();
    private string _frequentCleanReminder = string.Empty;

    // ---- T9b：定时清理状态（空闲门禁判定） ----
    // 只缓存"上一轮快照的引用"，引用没变就不刷新属性 —— 否则每秒都会给 5 个 TextBlock 发一次 PropertyChanged。
    private MemoryGateStatus? _lastGateSnapshot;
    private string _gateCheckedText = $"上次检查：还没有检查过（引擎开启后每 {EngineHost.AutoCheckMinutes} 分钟检查一次）";
    private string _gateDecisionText = string.Empty;
    private string _gateReasonText = string.Empty;
    private string _gateDetailText = string.Empty;
    private string _gateNextText = string.Empty;

    public MemoryPanelViewModel(EngineHost engine, UiSettingsStore settings)
    {
        _engine = engine;
        _settings = settings;

        var current = settings.Current;
        _loading = true;
        _thresholdEnabled = current.ThresholdEnabled;
        _thresholdPercent = current.ThresholdPercent;
        _intervalEnabled = current.IntervalEnabled;
        _intervalMinutes = current.IntervalMinutes;
        _purgeLowPriorityStandby = current.PurgeLowPriorityStandby;
        _loading = false;

        CleanNowCommand = new RelayCommand(() => _ = CleanNowAsync(), () => !_cleaning);
        ReloadHistoryCommand = new RelayCommand(ReloadHistory);
        History = new ObservableCollection<MemCleanHistoryItem>();

        Tick();
        ReloadHistory();
    }

    public ObservableCollection<MemCleanHistoryItem> History { get; }

    public RelayCommand CleanNowCommand { get; }

    public RelayCommand ReloadHistoryCommand { get; }

    public bool IsAdmin => ShellServices.IsElevated;

    public string AdminHint => IsAdmin
        ? "当前以管理员身份运行：手动「立即清理」可以清掉全部待命页（效果最明显）。"
        : "当前非管理员：手动「立即清理」会照常清理，但「清全部待命页」这一步需要管理员权限，"
          + "本次不会执行（其余步骤照常）。以管理员身份重启后效果更彻底。";

    // ---------------- 实时内存 ----------------

    public string AvailText
    {
        get => _availText;
        private set => SetProperty(ref _availText, value);
    }

    public string UsedText
    {
        get => _usedText;
        private set => SetProperty(ref _usedText, value);
    }

    public string PercentText
    {
        get => _percentText;
        private set => SetProperty(ref _percentText, value);
    }

    public double LoadPercent
    {
        get => _loadPercent;
        private set
        {
            if (SetProperty(ref _loadPercent, value))
            {
                // T37：液体胶囊的水位高度跟着使用率走（见 LiquidFillHeight）。
                OnPropertyChanged(nameof(LiquidFillHeight));
            }
        }
    }

    /// <summary>液体胶囊的罐体内容高度（DIP）。与 MemoryPanelView 里那个胶囊一致。</summary>
    private const double LiquidTankHeight = 86.0;

    /// <summary>
    /// 液体进度胶囊的水位高度（DIP，T37）。XAML 用它当水位 Rectangle 的 Height ——
    /// WPF 没有"百分比高度"，直接给出像素值最省事（一个转换器都不用）。
    /// </summary>
    public double LiquidFillHeight => Math.Clamp(_loadPercent, 0, 100) / 100.0 * LiquidTankHeight;

    public string SampleNote
    {
        get => _sampleNote;
        private set => SetProperty(ref _sampleNote, value);
    }

    /// <summary>
    /// 内存面板当前是否可见，由 <see cref="Views.MemoryPanelView"/> 的 IsVisibleChanged 维护。
    /// <para>为什么需要它：本程序的窗口是分层窗口（<c>AllowsTransparency</c>），任何一次视觉变化
    /// 都会让整个窗口重新走一遍软件渲染。实测每秒刷新一次内存数字约占 1% 单核，而这一页
    /// 被切走后根本没人看，刷新纯属白烧 CPU。切回来时由视图立刻补一次 <see cref="Tick"/>。</para>
    /// </summary>
    public bool IsVisible { get; set; } = true;

    public void Tick()
    {
        if (!IsVisible)
        {
            return;
        }

        // T13：「不常驻」由这里落地 —— 长时间没有再手动清理，提醒自行消失。
        // 每秒只做一次时间比较；只有真的要从"有"变"空"时才动属性（别给 TextBlock 每秒发一次通知）。
        if (_frequentCleanReminder.Length != 0 && !_frequentClean.ShouldShow(DateTime.UtcNow))
        {
            FrequentCleanReminder = string.Empty;
        }

        var status = MemoryStatus.Sample();
        if (!status.Ok)
        {
            SampleNote = "读取系统内存失败（Win32Error=" + status.Win32Error + "），数字不可用。";
            RefreshGateStatus();
            return;
        }

        SampleNote = string.Empty;
        AvailText = MemoryStatus.FormatGb(status.AvailBytes);
        UsedText = MemoryStatus.FormatGb(status.UsedBytes);
        PercentText = status.LoadPercent + "%";
        LoadPercent = Math.Clamp(status.LoadPercent, 0, 100);
        RefreshGateStatus();
    }

    // ---------------- 自动清理设置 ----------------

    public bool ThresholdEnabled
    {
        get => _thresholdEnabled;
        set
        {
            if (!SetProperty(ref _thresholdEnabled, value) || _loading)
            {
                return;
            }

            Persist(s => s with { ThresholdEnabled = value });
            RaiseCooldown();
        }
    }

    public double ThresholdPercent
    {
        get => _thresholdPercent;
        set
        {
            var clamped = Math.Clamp(value, MemoryCleanOptions.MinThresholdPercent, MemoryCleanOptions.MaxThresholdPercent);
            if (!SetProperty(ref _thresholdPercent, clamped))
            {
                return;
            }

            OnPropertyChanged(nameof(ThresholdText));
            if (!_loading)
            {
                Persist(s => s with { ThresholdPercent = (int)Math.Round(clamped) });
            }
        }
    }

    public string ThresholdText => "达到 " + (int)Math.Round(_thresholdPercent) + "% 时自动清理（范围 "
                                   + MemoryCleanOptions.MinThresholdPercent + "–" + MemoryCleanOptions.MaxThresholdPercent + "%）";

    public bool IntervalEnabled
    {
        get => _intervalEnabled;
        set
        {
            if (!SetProperty(ref _intervalEnabled, value) || _loading)
            {
                return;
            }

            Persist(s => s with { IntervalEnabled = value });
            RaiseCooldown();
        }
    }

    public double IntervalMinutes
    {
        get => _intervalMinutes;
        set
        {
            var clamped = Math.Clamp(value, MemoryCleanOptions.MinIntervalMinutes, MemoryCleanOptions.MaxIntervalMinutes);
            if (!SetProperty(ref _intervalMinutes, clamped))
            {
                return;
            }

            OnPropertyChanged(nameof(IntervalText));
            if (!_loading)
            {
                Persist(s => s with { IntervalMinutes = (int)Math.Round(clamped) });
            }
        }
    }

    public string IntervalText => "每 " + (int)Math.Round(_intervalMinutes) + " 分钟（范围 "
                                  + MemoryCleanOptions.MinIntervalMinutes + "–" + MemoryCleanOptions.MaxIntervalMinutes + " 分钟）";

    public bool PurgeLowPriorityStandby
    {
        get => _purgeLowPriorityStandby;
        set
        {
            if (!value || !IsAdmin)
            {
                // 非管理员一律不打开；值也不写盘（不留下"看起来开了"的状态）。
                if (!value && SetProperty(ref _purgeLowPriorityStandby, false))
                {
                    Persist(s => s with { PurgeLowPriorityStandby = false });
                }

                return;
            }

            if (!SetProperty(ref _purgeLowPriorityStandby, true))
            {
                return;
            }

            Persist(s => s with { PurgeLowPriorityStandby = true });
        }
    }

    public string PurgeHint => IsAdmin
        ? UiText.AutoStandbyOnlyHint
        : "需管理员：自动清理的低优先缓存放行需要提权，已置灰。" + UiText.AutoStandbyOnlyHint;

    public string CooldownText
    {
        get => _cooldownText;
        private set => SetProperty(ref _cooldownText, value);
    }

    // ---------------- 定时清理状态（门禁判定，T9b） ----------------

    public string GateIntervalNote => $"自动清理每 {EngineHost.AutoCheckMinutes} 分钟检查一次：先判「CPU 是否空闲 / 键鼠是否空闲 / 前台是否全屏游戏」，全部通过才动手。这一块显示引擎真实判过的那一轮。";

    public string CooldownNote => $"被门禁或冷却挡下的轮次不消耗 {MemoryCleanScheduler.CooldownMinutes} 分钟冷却。手动清理不受门禁限制（点了就动手）。";

    public string GateCheckedText
    {
        get => _gateCheckedText;
        private set => SetProperty(ref _gateCheckedText, value);
    }

    public string GateDecisionText
    {
        get => _gateDecisionText;
        private set => SetProperty(ref _gateDecisionText, value);
    }

    public string GateReasonText
    {
        get => _gateReasonText;
        private set => SetProperty(ref _gateReasonText, value);
    }

    public string GateDetailText
    {
        get => _gateDetailText;
        private set => SetProperty(ref _gateDetailText, value);
    }

    public string GateNextText
    {
        get => _gateNextText;
        private set => SetProperty(ref _gateNextText, value);
    }

    /// <summary>
    /// 从引擎读"最近一轮定时清理检查"的结果。后台线程整体替换快照引用，这里只读，不跨线程碰控件
    /// （本方法由主 VM 的 DispatcherTimer 在 UI 线程上调用）。
    /// </summary>
    public void RefreshGateStatus()
    {
        var status = _engine.LastGateStatus;
        if (ReferenceEquals(status, _lastGateSnapshot))
        {
            return;
        }

        _lastGateSnapshot = status;
        if (status is null)
        {
            GateCheckedText = $"上次检查：还没有检查过（引擎开启且勾了自动清理后，每 {EngineHost.AutoCheckMinutes} 分钟检查一次）";
            GateDecisionText = "判定：—";
            GateReasonText = string.Empty;
            GateDetailText = string.Empty;
            GateNextText = ThresholdEnabled || IntervalEnabled
                ? "下次检查：等引擎开启后的第一轮。"
                : "下次检查：自动清理当前全关（上面两个勾都没打，引擎不会做检查）。";
            return;
        }

        GateCheckedText = "上次检查：" + status.CheckedAtUtc.ToLocalTime().ToString("MM-dd HH:mm:ss");
        GateDecisionText = status.Executed ? "判定：已执行清理" : "判定：已跳过";
        GateReasonText = "原因：" + UiText.HumanizeGateReason(status.SkipReason ?? status.Gate?.Reason);

        var gate = status.Gate;
        GateDetailText = gate is null
            ? string.Empty
            : "门禁实测：CPU 空闲 " + (gate.CpuOk ? gate.CpuIdlePercent.ToString("0.0") + "%" : "测不到")
              + "、" + (gate.InputOk ? "键鼠空闲 " + gate.InputIdleMinutes.ToString("0.0") + " 分钟" : "键鼠空闲测不到")
              + "、前台全屏 " + (gate.FullscreenKnown ? (gate.Fullscreen ? "是" : "否") : "未知");

        GateNextText = status.NextCheckUtc is { } next
            ? "下次检查：" + next.ToLocalTime().ToString("HH:mm:ss")
            : "下次检查：等内存用率达到 " + (int)Math.Round(_thresholdPercent) + "%（阈值模式不按钟点）。";
    }

    private void RaiseCooldown()
    {
        OnPropertyChanged(nameof(ThresholdText));
        OnPropertyChanged(nameof(IntervalText));
        RefreshAutoState();
    }

    public void RefreshAutoState()
    {
        var config = _engine.LoadMemoryConfig();
        var last = config.LastRunUtc;
        var suffix = last is null
            ? "上次清理：尚无记录"
            : "上次清理：" + last.Value.ToLocalTime().ToString("MM-dd HH:mm") + "（冷却 " + MemoryCleanScheduler.CooldownMinutes + " 分钟）";
        CooldownText = "两次清理至少间隔 " + MemoryCleanScheduler.CooldownMinutes + " 分钟（固定，不可调）；" + suffix
                       + (ThresholdEnabled || IntervalEnabled ? "。" : "；自动清理当前全关。");
    }

    // ---------------- 清理 ----------------

    /// <summary>
    /// 是否正在清理（T37）。T42 起清理按钮的形变改由 <see cref="CleanMorphActive"/> 驱动，
    /// 这个属性只供状态文字与命令门禁使用。
    /// </summary>
    public bool IsCleaning => _cleaning;

    /// <summary>
    /// 清理刚完成（T38）：按钮在这段时间保持"已清理"落定态，停约 1.8 秒后自动复位回待机
    /// （与设计模板的 1.8s 停留一致）。
    /// </summary>
    public bool CleanJustFinished
    {
        get => _cleanJustFinished;
        private set
        {
            if (SetProperty(ref _cleanJustFinished, value))
            {
                OnPropertyChanged(nameof(CleanMorphActive));
            }
        }
    }

    /// <summary>
    /// T42：变形清理按钮是否处于"已清理"激活态 —— 正在清理，或刚清理完还在停留窗口内。
    /// 按钮 ControlTemplate 用这一个条件同时驱动形变动画与复位动画：两个旧状态
    /// （IsCleaning / CleanJustFinished）交接时它保持为真，落定态不会被触发器退出
    /// 在半路拉回待机（旧版"第二次不播动画"的成因）。
    /// </summary>
    public bool CleanMorphActive => _cleaning || _cleanJustFinished;

    /// <summary>
    /// T42：系统是否关闭了动画（WPF 里对应 SystemParameters.ClientAreaAnimation，
    /// 即设计模板 prefers-reduced-motion 的等价物）。为真时清理按钮不播任何过渡，
    /// 直接定格在"已清理"落定态（用户要求：减少动效时定格在已复制态）。
    /// </summary>
    public bool ReducedMotion => !System.Windows.SystemParameters.ClientAreaAnimation;

    public string ResultHeadline
    {
        get => _resultHeadline;
        private set
        {
            if (SetProperty(ref _resultHeadline, value))
            {
                OnPropertyChanged(nameof(CleanStatusText));
            }
        }
    }

    /// <summary>
    /// 清理区那一行文字：清理成功后显示结果标题；清理期间与初值阶段都为空
    /// （用户要求删掉「正在清理…」与「还没有清理记录」两段提示，
    /// 清理状态改由清理按钮自身的形变「清理 → 清理中」表达）。
    /// </summary>
    public string CleanStatusText => _cleaning ? string.Empty : _resultHeadline;

    public string ResultDetail
    {
        get => _resultDetail;
        private set => SetProperty(ref _resultDetail, value);
    }

    public string SkipCountsText
    {
        get => _skipCountsText;
        private set => SetProperty(ref _skipCountsText, value);
    }

    /// <summary>
    /// 手动清理过于频繁时的一次性提醒（T13）。空字符串 = 不显示：视图侧用既有的
    /// <c>EmptyToCollapsed</c> 把它整块折叠掉，因此不满足条件时**不占版面、不常驻**
    /// （与恢复横幅 <c>RecoveryBanner</c> 同一套做法）。
    ///
    /// <para>文案逐字取自 <see cref="UiText.ManualCleanFrequentReminder"/>，本层不做任何包装或改写。</para>
    /// </summary>
    public string FrequentCleanReminder
    {
        get => _frequentCleanReminder;
        private set => SetProperty(ref _frequentCleanReminder, value);
    }

    public async Task CleanNowAsync()
    {
        if (_cleaning)
        {
            return;
        }

        _cleaning = true;
        var buttonWatch = System.Diagnostics.Stopwatch.StartNew();
        OnPropertyChanged(nameof(IsCleaning));
        OnPropertyChanged(nameof(CleanMorphActive));
        OnPropertyChanged(nameof(CleanStatusText));
        CleanNowCommand.RaiseCanExecuteChanged();
        try
        {
            // M6：手动清理恒走**激进档**（清全部待命页 + 不设候选上限），不再看下面那个
            // "低优先级放行"勾选框——那个开关只影响自动清理。代价（之后要重新读盘）由用户
            // 点按钮这一下自己承担；非管理员时清全部那一步会如实失败，结果里会给出提示。
            // T38：先完整播放完按钮动画，再执行真正的清理。
            await Task.Delay(MinButtonAnimMs);

            // T38：10 分钟内重复按 → 低优先级清理；否则深度清理
            var isDeepClean = _lastDeepCleanTime == DateTime.MinValue
                              || (DateTime.Now - _lastDeepCleanTime).TotalMinutes >= 10;
            var useProfile = isDeepClean ? MemoryCleanProfile.Aggressive : MemoryCleanProfile.StandbyOnly;
            var result = await Task.Run(() => _engine.CleanNow(useProfile));
            if (isDeepClean)
            {
                _lastDeepCleanTime = DateTime.Now;
            }
            ApplyResult(result, "手动");
            UpdateFrequentCleanReminder(result);
            ReloadHistory();
        }
        catch (Exception ex)
        {
            ResultHeadline = "清理失败：" + ex.Message;
            ResultDetail = "日志里有完整堆栈（诊断日志级别调到 Error 以上可查）。";
            SkipCountsText = string.Empty;
        }
        finally
        {
            // T38：给按钮动画一个最短展示窗口。清理很快时（内存已经干净，几十毫秒就结束）
            // IsCleaning 会立刻变回 false → DataTrigger 一退出，它的 Storyboard 就被移除 →
            // 收缩与进度环根本来不及播。用户看到的"点了不收缩、不走环"就是这么来的。
            var remainingMs = MinButtonAnimMs - buttonWatch.ElapsedMilliseconds;
            if (remainingMs > 0)
            {
                await Task.Delay((int)remainingMs);
            }

            _cleaning = false;
            OnPropertyChanged(nameof(IsCleaning));
            OnPropertyChanged(nameof(CleanStatusText));
            CleanNowCommand.RaiseCanExecuteChanged();
            RefreshAutoState();
            // T42：这里**不**单独通知 CleanMorphActive —— 紧接着 CleanJustFinished 置真时
            // 由它的 setter 统一通知，两个状态重叠、按钮不经过待机态，形变动画不会
            // 复位一次再重播（对应 ResetFinishedLaterAsync 里 2→1 不复位的既有决定）。
            // 成功后让按钮停在"已清理"落定态约 1.8 秒，然后自动复位回待机。
            CleanJustFinished = true;
            _ = ResetFinishedLaterAsync();
        }
    }

    /// <summary>清理结束后把成功态复位（T38）。等 1.8 秒是照模板的停留时长。</summary>
    private async Task ResetFinishedLaterAsync()
    {
        await Task.Delay(1800);
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            if (!_cleaning)
            {
                CleanJustFinished = false;
            }

            return;
        }

        await dispatcher.InvokeAsync(() =>
        {
            // 又开始了新一轮清理：不复位。让状态直接停在"完成态 → 清理中"（2→1），
            // 中间不经过待机态，按钮的弹回动画也就不会在半路把宽度拉回去（用户反馈的"第二次不播动画"）。
            if (_cleaning)
            {
                return;
            }

            CleanJustFinished = false;
        });
    }

    /// <summary>引擎事件回调（主 VM 已切到 UI 线程）。</summary>
    public void OnCleaned(MemoryCleanedEventArgs e)
    {
        // M5 追加 after-game 一支：事件驱动清理（退出游戏后）此前会落到默认支，
        // 被显示成"自动（定时）"——那是对用户的误导（定时路径没跑过）。
        ApplyResult(e.Result, e.Trigger switch
        {
            "manual" => "手动",
            "threshold" => "自动（阈值）",
            "after-game" => "自动（退出游戏后）",
            _ => "自动（定时）",
        });
        ReloadHistory();
        RefreshAutoState();
        RefreshGateStatus();
    }

    /// <summary>
    /// T13：把这一次**手动**清理喂给判据（<see cref="ManualCleanReminder"/>），并决定提醒是否出现。
    ///
    /// <para>
    /// <b>为什么喂入点在这里，而不是 <see cref="OnCleaned"/></b>：引擎在 <c>CleanNow</c> 内部同样会抛一次
    /// <c>MemoryCleaned</c>（<c>trigger="manual"</c>），那条事件与这里拿到的是**同一个结果对象**；
    /// 两边都喂就会把用户的一次点击算成两次，10 分钟 3 次的判据等于被腰斩。
    /// 「用户点了一次按钮」的唯一入口就是本方法的调用点。
    /// </para>
    ///
    /// <para>
    /// 自动清理（阈值 / 定时 / 退出游戏后）一概不参与计数：这条提醒针对的正是"用户自己在反复点"。
    /// </para>
    /// </summary>
    private void UpdateFrequentCleanReminder(MemoryCleanResult result)
    {
        var decision = _frequentClean.Observe(DateTime.UtcNow, result.TotalReleasedBytes);
        FrequentCleanReminder = decision.Show ? UiText.ManualCleanFrequentReminder : string.Empty;
    }

    private void ApplyResult(MemoryCleanResult result, string triggerLabel)
    {
        // M8b：这里显示的是**总释放量**（<see cref="MemoryCleanResult.TotalReleasedBytes"/>），
        // 而不是原来的逐进程 Σ。原因是迭代里发现的一个真实误导：激进档先跑全局 cmd=2 清空
        // 所有进程的工作集，之后逐进程循环里的 before 全是"清空后"的值，于是逐进程 Σ 只覆盖
        // "清空后又被修剪掉的一小块"——真机实测 0.62GB，而同期系统可用内存 +3.29GB，
        // 甚至比保守档（2.3GB）还小。用户点「立即清理」看到这样的数字，会直接得出
        // "手动还没自动管用"的结论，而这恰恰是他反馈的那件事。
        //
        // 保守档下两个字段恒等（那一档没有任何全局动作），所以自动路径的数字一个字都没变。
        var releasedMb = result.TotalReleasedBytes / (1024.0 * 1024.0);
        // T38：文案刻意短 —— 左栏只有约 260px 宽，长句会被挤成两行（用户反馈过）。
        // "（无可回收）"另起一行（用户要求），用换行符分开。
        ResultHeadline = "已释放 " + releasedMb.ToString("0") + " MB"
                         + (result.TotalReleasedBytes == 0 ? "\n（无可回收）" : string.Empty);

        var releasedBreakdown = DescribeReleasedBreakdown(result);

        ResultDetail = triggerLabel + " · 候选 " + result.CandidateCount + " 个，实际修剪 " + result.TrimmedCount
                       + " 个进程，跳过 " + result.SkippedCount + " 个，耗时 " + result.DurationMs.ToString("0") + " ms。"
                       // M6：用户要的是"看见内存占用明显下降"，所以**系统可用内存的前后变化**必须上前台
                       // （进程级 Σ 是主口径，但那是"我们剪了多少"，不是用户眼里的"内存降了多少"）。
                       + Environment.NewLine + DescribeProfile(result)
                       + Environment.NewLine + DescribeSystemAvail(result)
                       // M8b：总量由哪两段组成（只在激进档那一步真的跑过时出现）。
                       + (releasedBreakdown is null ? string.Empty : Environment.NewLine + releasedBreakdown)
                       + Environment.NewLine + UiText.WorkingSetCaption
                       + (result.TrimmedCount == 0 ? Environment.NewLine + UiText.MemoryBenefitCaption : string.Empty);

        if (result.TrimmedCount == 0 && result.LastBlockedSkipToken is { } blocked)
        {
            ResultDetail += Environment.NewLine + "主要跳过原因：" + UiText.HumanizeMemReason(blocked);
        }

        var parts = new List<string>();
        foreach (var pair in result.SkipCounts.OrderByDescending(p => p.Value))
        {
            parts.Add(UiText.HumanizeMemReason(pair.Key) + " " + pair.Value + " 个");
        }

        SkipCountsText = parts.Count == 0 ? string.Empty : "跳过统计：" + string.Join("；", parts);

        // 每一步的结局（M3 修复 I4）：用户至少要能看到"哪一步没成功、为什么"，
        // 以及"这一轮因为检测到游戏降级成了 1 步"——否则流水线改造在界面上等于不存在。
        // 只列**没成功**的步骤，不逐条罗列 5 步（那只会把真正有信息量的那行淹掉）。
        var problems = result.Steps
            .Where(step => step.State is MemoryStepState.PermissionDenied
                or MemoryStepState.Unsupported
                or MemoryStepState.Failed
                or MemoryStepState.Cancelled)
            .ToList();

        if (problems.Count > 0)
        {
            ResultDetail += Environment.NewLine
                            + "未完成的步骤：" + string.Join("；", problems.Select(MemoryStepText.Describe));
        }

        // 非管理员点了「立即清理」时最可能被问的问题就是"为什么没有明显下降"——
        // 这一行必须在结果里直接给出原因与出路（M6）。
        if (result.StandbyPermissionDenied)
        {
            ResultDetail += Environment.NewLine + UiText.FullPurgeNeedsAdminHint;
        }

        if (result.GameProtected)
        {
            ResultDetail += Environment.NewLine
                            + "检测到前台全屏（游戏）：本轮计划 " + result.PlannedSteps + " 步降级为 "
                            + result.ExpectedSteps + " 步，只回收本程序自己的内存。";
        }
    }

    /// <summary>
    /// 力度行：档位名 + 放开/保留了什么 + **生效**的限制值（不是配置里的值）。
    /// 生效值取自结果本身（<see cref="MemoryCleanResult.EffectiveThresholdMb"/> 等），
    /// 所以激进档下不会把配置里的 300MB / 30 显示出来——那正是"看着像做了什么其实没做"的来源。
    /// </summary>
    private static string DescribeProfile(MemoryCleanResult result)
    {
        var limits = "工作集下限 " + result.EffectiveThresholdMb + " MB、"
                     + (result.EffectiveMaxProcessesUnlimited
                         ? "进程数不设上限"
                         : "最多 " + result.EffectiveMaxProcesses + " 个进程")
                     + "；待命页命令 cmd=" + result.StandbyCommand + "。";

        return UiText.ProfileName(result.Profile) + "（" + UiText.ProfileDescription(result.Profile) + "）"
               + Environment.NewLine + "生效限制：" + limits;
    }

    /// <summary>
    /// 系统可用内存的前后变化。这是用户真正在看的那个数字，所以它在这里是**一行独立的文本**，
    /// 而不是留在日志里。采样不可用时如实说"读数不可用"，绝不编一个 0 出来。
    /// </summary>
    private static string DescribeSystemAvail(MemoryCleanResult result)
    {
        if (result.SamplingUnavailable || !result.Before.Ok || !result.After.Ok)
        {
            var why = result.SamplingDetail is { Length: > 0 } detail ? "（" + detail + "）" : string.Empty;
            return "系统可用内存：读数不可用" + why + "，本次不给出前后对比。";
        }

        var deltaMb = result.SystemDeltaBytes / (1024.0 * 1024.0);
        var sign = result.SystemDeltaBytes >= 0 ? "+" : "-";
        return "系统可用内存：" + MemoryStatus.FormatGb(result.Before.AvailBytes)
               + " → " + MemoryStatus.FormatGb(result.After.AvailBytes)
               + "（" + sign + Math.Abs(deltaMb).ToString("0.0") + " MB；整机口径，期间别的程序也在分配/释放）";
    }

    /// <summary>
    /// 释放量的构成说明（M8b）。只在**激进档那条全局命令真的跑过**时才有内容：
    /// <list type="bullet">
    ///   <item>测到了 → 把"全局清空工作集 X MB + 逐进程修剪 Y MB"两段都写出来，
    ///   否则用户看到一个远大于"修剪了 N 个进程"的数字会不知道多出来的是什么。</item>
    ///   <item>没测到（采样不可用 / 非管理员 / 结果不降反升）→ 如实说"这一部分没测到"，
    ///   绝不静默地让它读作 0。</item>
    /// </list>
    /// 保守档（没有全局动作）返回 null：界面与旧版完全一致，不多一行。
    /// </summary>
    private static string? DescribeReleasedBreakdown(MemoryCleanResult result)
    {
        if (result.GlobalWorkingSetReleasedBytes is { } globalReleased)
        {
            var globalMb = globalReleased / (1024.0 * 1024.0);
            var processMb = result.ProcessReleasedBytes / (1024.0 * 1024.0);
            return "其中：全局清空全部进程工作集 " + globalMb.ToString("0.0")
                   + " MB、逐进程修剪 " + processMb.ToString("0.0") + " MB。";
        }

        return result.Profile == MemoryCleanProfiles.AggressiveToken
            ? "全局清空工作集那一步的释放量本次未测到（不计入上面的数字）。"
            : null;
    }

    public void ReloadHistory()
    {
        var items = MemCleanHistory.Load(20);
        History.Clear();
        foreach (var item in items)
        {
            History.Add(item);
        }

        OnPropertyChanged(nameof(HistoryEmptyText));
    }

    public string HistoryEmptyText => History.Count == 0
        ? "还没有清理历史（每次清理都会写一行 jsonl，路径见主窗状态条）。"
        : string.Empty;

    private void Persist(Func<UiSettings, UiSettings> mutate)
    {
        if (!_settings.Update(mutate))
        {
            CooldownText = "设置未能写入 config.json（可能被占用），本次修改只在当前运行期生效。";
            return;
        }
    }
}
