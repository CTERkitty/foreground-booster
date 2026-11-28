using System.Collections.ObjectModel;
using Fb.App.Engine;
using Fb.App.Services;
using Fb.Core;
using Fb.Core.Mvvm;

namespace Fb.App.ViewModels;

/// <summary>
/// 内存清理面板。两件事是硬要求：
/// <list type="number">
/// <item>「立即清理」必须传 requireUserIdle:false —— 用户点了按钮就该动手，哪怕他正在用电脑。</item>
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
    private string _cleanButtonText = "立即清理";
    private string _resultHeadline = "还没有清理记录。点上面的按钮会立刻清理一次（不受「您正在使用电脑」限制）。";
    private string _resultDetail = string.Empty;
    private string _skipCountsText = string.Empty;
    private string _cooldownText = string.Empty;

    // ---- T9b：定时清理状态（空闲门禁判定） ----
    // 只缓存"上一轮快照的引用"，引用没变就不刷新属性 —— 否则每秒都会给 5 个 TextBlock 发一次 PropertyChanged。
    private MemoryGateStatus? _lastGateSnapshot;
    private string _gateCheckedText = "上次检查：还没有检查过（引擎开启后每 30 秒检查一次）";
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
        ? "当前以管理员身份运行：低优先级缓存放行可用。"
        : "当前非管理员：低优先级缓存清理需要管理员权限，已置灰。";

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
        private set => SetProperty(ref _loadPercent, value);
    }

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
        ? "仅清理低优先级的待命页（不会「清空全部缓存」，也不碰正在使用的数据）。"
        : "需管理员：低优先级缓存放行需要提权，已置灰。";

    public string CooldownText
    {
        get => _cooldownText;
        private set => SetProperty(ref _cooldownText, value);
    }

    // ---------------- 定时清理状态（门禁判定，T9b） ----------------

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
            GateCheckedText = "上次检查：还没有检查过（引擎开启且勾了自动清理后，每 30 秒检查一次）";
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

    public string CleanButtonText
    {
        get => _cleanButtonText;
        private set => SetProperty(ref _cleanButtonText, value);
    }

    public string ResultHeadline
    {
        get => _resultHeadline;
        private set => SetProperty(ref _resultHeadline, value);
    }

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

    public async Task CleanNowAsync()
    {
        if (_cleaning)
        {
            return;
        }

        _cleaning = true;
        CleanButtonText = "正在清理…";
        CleanNowCommand.RaiseCanExecuteChanged();
        try
        {
            var purge = IsAdmin && PurgeLowPriorityStandby;
            var result = await Task.Run(() => _engine.CleanNow(purge));
            ApplyResult(result, "手动");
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
            _cleaning = false;
            CleanButtonText = "立即清理";
            CleanNowCommand.RaiseCanExecuteChanged();
            RefreshAutoState();
        }
    }

    /// <summary>引擎事件回调（主 VM 已切到 UI 线程）。</summary>
    public void OnCleaned(MemoryCleanedEventArgs e)
    {
        ApplyResult(e.Result, e.Trigger == "manual" ? "手动" : (e.Trigger == "threshold" ? "自动（阈值）" : "自动（定时）"));
        ReloadHistory();
        RefreshAutoState();
        RefreshGateStatus();
    }

    private void ApplyResult(MemoryCleanResult result, string triggerLabel)
    {
        var releasedMb = result.ProcessReleasedBytes / (1024.0 * 1024.0);
        ResultHeadline = "已回收工作集：" + releasedMb.ToString("0.0") + " MB"
                         + (result.TrimmedCount == 0 ? "（这次没有可回收的）" : string.Empty);
        ResultDetail = triggerLabel + " · 候选 " + result.CandidateCount + " 个，实际修剪 " + result.TrimmedCount
                       + " 个进程，跳过 " + result.SkippedCount + " 个，耗时 " + result.DurationMs.ToString("0") + " ms。"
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
