using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using Fb.App.Engine;
using Fb.App.Services;
using Fb.Core;
using Fb.Core.Mvvm;

namespace Fb.App.ViewModels;

/// <summary>
/// 主窗的视图模型。所有引擎事件在后台线程到达，这里统一 Dispatcher 回写，
/// 保证 XAML 绑定的集合只在 UI 线程被改。
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly EngineHost _engine;
    private readonly UiSettingsStore _settings;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, AppliedRow> _rowIndex = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _uiTimer;
    private readonly IReadOnlySet<int>? _onlyPids;
    private readonly ICollectionView _rowsView;

    /// <summary>
    /// 内存数字（可用 / 已用 / 百分比 / 进度条）的采样降频系数：每 N 个 tick 采一次。
    /// <para>为什么不每 tick 采：<c>GlobalMemoryStatusEx</c> 本身只有微秒级，但数值一变就会
    /// 触发整页绑定更新与布局重算，实测每秒刷一次约占 0.5% 单核；内存数字慢 2 秒刷新
    /// 对观感没有影响，而"立即清理"完成后是由 <c>MemoryCleaned</c> 事件立刻刷新的。</para>
    /// </summary>
    private const int MemoryTickDivisor = 2;

    private int _memTickCount;
    private bool _isBusy;
    private string _busyText = string.Empty;
    private string _statusText = "引擎未启动。开启后只调整新进入前台的程序与后台进程的优先级类。";
    private string _foregroundName = "(等待前台窗口)";
    private string _foregroundPath = string.Empty;
    private string _foregroundActions = "尚未观察到前台切换。";
    private string _foregroundNote = string.Empty;
    private string _capabilityText = "正在探测本机能力…";
    private bool _capabilityAllSupported = true;
    private int _selectedTier = (int)PolicyTier.Standard;
    private string _recoveryBanner = string.Empty;
    private bool _recoveryHasResidual;
    private string _hotKeyText = "热键 Ctrl+Alt+Shift+R：注册中…";
    private int _rowFilterMode;
    private int _startupSecondsLeft = EngineHost.StartupCooldownRemainingSeconds;

    /// <summary>上一次「开启成功」的时刻，用于防误触。</summary>
    private DateTime _lastStartUtc = DateTime.MinValue;

    /// <summary>开启成功后多少秒内忽略「关闭」方向的点击。实测有人 1~2 秒后再点一下，
    /// 那是「以为没点中」而不是「想关掉」，取 3 秒覆盖这段犹豫期。</summary>
    private const int ToggleGuardSeconds = 3;

    /// <summary>临时状态的版本号：每显示一次就加一，旧的一次性清除任务看到版本号变了就自行放弃，
    /// 避免「新提示显示 1 秒后被上一条提示的定时清掉」。</summary>
    private int _transientToken;

    public MainViewModel(EngineHost engine, UiSettingsStore settings, IReadOnlySet<int>? onlyPids)
    {
        _engine = engine;
        _settings = settings;
        _onlyPids = onlyPids;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        // 恢复上次使用的档位（「记忆运行总开关」的一部分：档位也一起记住）。
        _selectedTier = ParseTier(settings.Current.EngineTier);

        Rows = new ObservableCollection<AppliedRow>();
        _rowsView = CollectionViewSource.GetDefaultView(Rows);
        _rowsView.Filter = RowFilter;
        Memory = new MemoryPanelViewModel(engine, settings);
        Cpu = new CpuPanelViewModel(engine);
        Settings = new SettingsViewModel(engine, settings);

        // T34：启动冷却期内按钮不再禁用——点下去排队等冷却结束（见 ToggleAsync），
        // 期间按钮显示流光过场动画。EngineHost 内部那道 startup-cooldown 安全校验保持原样。
        ToggleCommand = new RelayCommand(() => _ = ToggleAsync(!IsEngineOn, "main"), () => !_isBusy);
        RestoreAllCommand = new RelayCommand(() => _ = RestoreAllAsync(), () => !_isBusy && IsEngineOn);
        Pause30Command = new RelayCommand(Pause30, () => IsEngineOn && !IsPaused);
        ResumeCommand = new RelayCommand(Resume, () => IsPaused);
        RefreshRowsCommand = new RelayCommand(RefreshRows);

        _engine.StatusChanged += (_, e) => Post(() =>
        {
            _statusText = e.Message;
            OnPropertyChanged(nameof(StatusText));
            RefreshState();
        });
        _engine.Applied += (_, e) => Post(() => UpsertRows(e.Rows));
        _engine.ForegroundObserved += (_, e) => Post(() => ApplyForeground(e));
        _engine.RecoveryCompleted += (_, e) => Post(() => ApplyRecovery(e));
        _engine.Notice += (_, e) => Post(() =>
        {
            _statusText = e.Message;
            OnPropertyChanged(nameof(StatusText));
        });
        _engine.MemoryCleaned += (_, e) => Post(() => Memory.OnCleaned(e));

        _uiTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
        _uiTimer.Tick += (_, _) =>
        {
            _engine.ResumeIfExpired();

            // 内存数字降频到每 MemoryTickDivisor 秒一次（理由见该常量注释）。
            if (++_memTickCount % MemoryTickDivisor == 0)
            {
                Memory.Tick();
            }

            // 启动冷却期倒计时：主按钮从「准备中 · N 秒」变回可点，并说清为什么刚才点不动。
            // 初始化提示走独立的 InitializingText，不去抢 StatusText —— 启动阶段白名单同步等会写 StatusText。
            if (_startupSecondsLeft > 0)
            {
                _startupSecondsLeft = EngineHost.StartupCooldownRemainingSeconds;
                OnPropertyChanged(nameof(PowerButtonText));
                OnPropertyChanged(nameof(InitializingText));
                if (_startupSecondsLeft == 0)
                {
                    OnPropertyChanged(nameof(IsInitializing));
                    // 倒计时结束后不再留一行"可以了…"：按钮已经可点，文字只是噪声。
                    _statusText = string.Empty;
                    OnPropertyChanged(nameof(StatusText));
                    RefreshCommands();
                }
            }
        };
        _uiTimer.Start();

        // 降频后第一个 tick 可能落在奇数位，先主动采一次，避免启动后第一秒数字仍是"—"。
        Memory.Tick();

        // T34：启动冷却期不再显示任何"还要等几秒"的提示。按钮保持可点，
        // 点下去走排队（ToggleAsync 里等冷却结束再执行），期间显示流光过场动画。

        if (_onlyPids is { Count: > 0 })
        {
            if (_onlyPids.Contains(-1))
            {
                // 兜底作用域：环境变量设了但解析不出 pid。宁可什么都不处理。
                ScopeText = "验收作用域无效：FB_UI_ONLY_PIDS 没有解析出任何 pid，本次不处理任何进程";
            }
            else
            {
                ScopeText = "验收作用域：只对 pid " + string.Join(", ", _onlyPids) + " 生效（FB_UI_ONLY_PIDS）";
            }
        }
        else
        {
            ScopeText = "生效范围：按策略作用于当前会话内所有可调整进程";
        }

        _ = Task.Run(() =>
        {
            try
            {
                var report = CapabilityProbe.Probe();
                Post(() =>
                {
                    _capabilityText = DescribeCapability(report);
                    _capabilityAllSupported = report.AllSupported;
                    OnPropertyChanged(nameof(CapabilityText));
                    OnPropertyChanged(nameof(CapabilityWarning));
                });
            }
            catch (Exception ex)
            {
                Post(() =>
                {
                    _capabilityText = "能力探测失败：" + ex.Message;
                    OnPropertyChanged(nameof(CapabilityText));
                });
            }
        });

        Settings.WhitelistChanged += OnWhitelistChanged;
    }

    /// <summary>
    /// T31：主窗口可见性变化时调整 UI 主时钟节拍（由 <c>MainWindow.StateChanged</c> 调用）。
    /// true = 窗口最小化/隐藏到托盘，降到 5 秒一拍；false = 还原，恢复 1 秒。
    /// <para>
    /// **定时器本身不停**：<c>ResumeIfExpired</c> 与启动冷却倒计时的语义都依赖周期性 tick，
    /// 停掉会改变行为；降频已经把不可见期的唤醒省掉 80%。必须在 UI 线程调用。
    /// </para>
    /// </summary>
    public void SetUiTickSlow(bool slow)
    {
        var target = TimeSpan.FromSeconds(slow ? 5 : 1);
        if (_uiTimer.Interval == target)
        {
            return;
        }

        _uiTimer.Interval = target;
    }

    public MemoryPanelViewModel Memory { get; }

    public CpuPanelViewModel Cpu { get; }

    public SettingsViewModel Settings { get; }

    public ObservableCollection<AppliedRow> Rows { get; }

    /// <summary>表格实际绑定的是这个视图：默认滤掉"跳过"行。</summary>
    public ICollectionView RowsView => _rowsView;

    /// <summary>
    /// 表格的状态筛选（T36，复刻设计模板 data-table 的顶部胶囊）：0=全部、1=已调整、2=跳过。
    /// 取代原先那个「显示跳过的项」复选框 —— 胶囊带数量，一眼能看出各类有多少条。
    /// </summary>
    public int RowFilterMode
    {
        get => _rowFilterMode;
        set
        {
            if (!SetProperty(ref _rowFilterMode, value))
            {
                return;
            }

            OnPropertyChanged(nameof(IsRowFilterAll));
            OnPropertyChanged(nameof(IsRowFilterApplied));
            OnPropertyChanged(nameof(IsRowFilterSkipped));
            _rowsView.Refresh();
            RaiseRowCounts();
        }
    }

    public bool IsRowFilterAll => _rowFilterMode == 0;
    public bool IsRowFilterApplied => _rowFilterMode == 1;
    public bool IsRowFilterSkipped => _rowFilterMode == 2;

    /// <summary>全部行数（不受筛选影响，供胶囊上的数字用）。</summary>
    public int RowCountAll => Rows.Count;

    /// <summary>真正动过手的行数。</summary>
    public int RowCountApplied => Rows.Count(r => r.IsApplied);

    /// <summary>被跳过的行数。</summary>
    public int RowCountSkipped => Rows.Count(r => r.IsSkipped);

    /// <summary>
    /// 右侧汇总（模板的 tb-sum）：默认「共 N 项」，有勾选时变成「共 N 项 · 已选 M 项」。
    /// 「共」是**当前筛选下可见**的行数，与胶囊语义一致。
    /// </summary>
    public string RowSummaryText
    {
        get
        {
            var visible = 0;
            foreach (var _ in _rowsView)
            {
                visible++;
            }

            var selected = Rows.Count(r => r.IsSelected);
            return selected > 0
                ? "共 " + visible + " 项 · 已选 " + selected + " 项"
                : "共 " + visible + " 项";
        }
    }

    /// <summary>勾选变化后由视图通知重算汇总（行上的 IsSelected 不发通知，见 AppliedRow 注释）。</summary>
    public void OnRowSelectionChanged()
    {
        OnPropertyChanged(nameof(RowSummaryText));
    }

    /// <summary>行集合变化后刷新计数与汇总（新增/清空时调用）。</summary>
    private void RaiseRowCounts()
    {
        OnPropertyChanged(nameof(RowCountAll));
        OnPropertyChanged(nameof(RowCountApplied));
        OnPropertyChanged(nameof(RowCountSkipped));
        OnPropertyChanged(nameof(RowChipAllText));
        OnPropertyChanged(nameof(RowChipAppliedText));
        OnPropertyChanged(nameof(RowChipSkippedText));
        OnPropertyChanged(nameof(RowSummaryText));
    }

    // 筛选胶囊上的文字（含计数，T36）。拼成字符串而不是用 MultiBinding：胶囊内容就是一整行文本，
    // 少一层转换器、也少一次绑定求值。
    public string RowChipAllText => "全部 " + RowCountAll;
    public string RowChipAppliedText => "已调整 " + RowCountApplied;
    public string RowChipSkippedText => "跳过 " + RowCountSkipped;

    private bool RowFilter(object item)
    {
        return item is not AppliedRow row || _rowFilterMode switch
        {
            1 => row.IsApplied,
            2 => row.IsSkipped,
            _ => true,
        };
    }

    public RelayCommand ToggleCommand { get; }
    public RelayCommand RestoreAllCommand { get; }
    public RelayCommand Pause30Command { get; }
    public RelayCommand ResumeCommand { get; }
    public RelayCommand RefreshRowsCommand { get; }

    // ------------------------------------------------------------------
    // 开关与状态
    // ------------------------------------------------------------------

    public bool IsEngineOn => _engine.IsRunning || _engine.IsPaused;

    public bool IsPaused => _engine.IsPaused;

    public bool IsBusy => _isBusy;

    /// <summary>
    /// 主控胶囊的流光层是否绘制（T34）。**引擎关着就不画**——用户明确要求"已经关闭的时候不播放动画"，
    /// 所以关闭态是干净的（只剩 2px 描边），流光只在真正运行或正在开启时才动。
    /// <list type="bullet">
    /// <item>已开启：<c>true</c>（持续流动，表示引擎在跑）</item>
    /// <item>正在开启：<c>true</c>（过场动画，点下去就有反馈）</item>
    /// <item>已关闭（待机）：<c>false</c>（静止，整层零绘制）</item>
    /// <item>正在关闭/恢复：<c>false</c>（用户要求关闭过程也不要流光）</item>
    /// </list>
    /// </summary>
    public bool IsShimmerActive => IsEngineOn || (_isBusy && !_isClosing);

    private bool _isClosing;

    // ------------------------------------------------------------------
    // 供 App / 托盘调用的小接口
    // ------------------------------------------------------------------

    public string HotKeyText
    {
        get => _hotKeyText;
        private set => SetProperty(ref _hotKeyText, value);
    }

    public void SetHotKeyStatus(string message, bool ok)
    {
        _hotKeyText = (ok ? "热键 " + "Ctrl+Alt+Shift+R" + " 已就绪" : "热键不可用") + "：" + message;
        OnPropertyChanged(nameof(HotKeyText));
    }

    public void ToggleFromTray(bool turnOn)
    {
        if (turnOn != IsEngineOn)
        {
            _ = ToggleAsync(turnOn, "tray");
        }
    }

    public void PauseFromTray() => Pause30();

    public void PostStatus(string message)
    {
        StatusText = message;
    }

    public string BusyText
    {
        get => _busyText;
        private set
        {
            if (SetProperty(ref _busyText, value))
            {
                // T34：按钮文字跟着忙碌态走（见 ButtonLabel）。
                OnPropertyChanged(nameof(ButtonLabel));
            }
        }
    }

    /// <summary>
    /// 按钮上实际显示的文字（T34 新增）：忙碌时显示 <see cref="BusyText"/>（"正在开启…"/"正在恢复…"），
    /// 其余时间显示 <see cref="PowerButtonText"/>。
    /// <para>
    /// 为什么需要它：<c>BusyText</c> 此前**只被赋值、从未被任何 XAML 绑定**，所以"正在开启…"这类
    /// 过程反馈用户一直看不到——按钮在忙碌期间文字纹丝不动，看起来像"点了没反应"。
    /// </para>
    /// </summary>
    public string ButtonLabel => _isBusy && !string.IsNullOrEmpty(_busyText) ? _busyText : PowerButtonText;

    /// <summary>开关按钮上的文字。档位直接并进来，和主文案同一行同一字号，不再单起副标题。</summary>
    /// <remarks>
    /// T34：启动冷却期**不再显示「准备中 · N 秒」**——那段期间按钮保持可点，点下去走排队 +
    /// 流光过场动画（见 <see cref="ToggleAsync"/>），文案始终是真实状态，不会出现"点了没反应"的错觉。
    /// </remarks>
    public string PowerButtonText =>
        IsEngineOn ? "已开启 · " + TierShortText + " · 点击关闭并恢复" : "已关闭 · 点击开启";

    /// <summary>刚启动的那几秒为 true：界面据此把开关置灰并说明原因。</summary>
    /// <remarks>T34 起**不再用于置灰或显示说明文字**，只保留给需要区分"是否还在准备期"的视觉（如流光加速）。</remarks>
    public bool IsInitializing => _startupSecondsLeft > 0;

    /// <summary>启动冷却期的说明文案；只在开关还点不动时显示。</summary>
    public string InitializingText =>
        "程序刚启动，正在准备（约 " + _startupSecondsLeft + " 秒），开关暂时点不动。";

    public string StateText => _engine.State switch
    {
        EngineState.Running => "运行中",
        EngineState.Paused => "已暂停" + RemainingText(),
        _ => "已停止",
    };

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    /// <summary>
    /// 显示一条「一次性」状态：几秒后自动清空。
    /// 用在「刚开启 / 刚关闭」这种只需要确认一次的场合 —— 既不常驻（用户明确讨厌重复的常驻文字），
    /// 也不会和页面最下方那条黄色横幅说同一件事。
    /// </summary>
    private void ShowTransientStatus(string text, int seconds = 6)
    {
        var token = ++_transientToken;
        StatusText = text;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(seconds)).ConfigureAwait(false);
            if (Volatile.Read(ref _transientToken) != token)
            {
                return;
            }

            await _dispatcher.InvokeAsync(() =>
            {
                if (Volatile.Read(ref _transientToken) == token)
                {
                    StatusText = string.Empty;
                }
            });
        });
    }

    public string SessionText => string.IsNullOrWhiteSpace(_engine.SessionId)
        ? "会话：尚未开始"
        : "会话 ID：" + _engine.SessionId;

    public string JournalText => string.IsNullOrWhiteSpace(_engine.JournalPath)
        ? "快照：本次未创建"
        : "快照：" + _engine.JournalPath;

    public string TierText => "档位：" + UiText.TierName(_engine.Tier);

    public string ScopeText { get; }

    public string CapabilityText
    {
        get => _capabilityText;
        private set => SetProperty(ref _capabilityText, value);
    }

    public string CapabilityWarning => _capabilityAllSupported
        ? string.Empty
        : "注意：本机部分进程字段不支持写入，相关行会显示「本机不支持」而不是假装成功。";

    public string RecoveryBanner
    {
        get => _recoveryBanner;
        private set => SetProperty(ref _recoveryBanner, value);
    }

    public bool RecoveryHasResidual
    {
        get => _recoveryHasResidual;
        private set => SetProperty(ref _recoveryHasResidual, value);
    }

    public string ForegroundName
    {
        get => _foregroundName;
        private set => SetProperty(ref _foregroundName, value);
    }

    public string ForegroundPath
    {
        get => _foregroundPath;
        private set => SetProperty(ref _foregroundPath, value);
    }

    public string ForegroundActions
    {
        get => _foregroundActions;
        private set => SetProperty(ref _foregroundActions, value);
    }

    public string ForegroundNote
    {
        get => _foregroundNote;
        private set => SetProperty(ref _foregroundNote, value);
    }

    // 档位（自定义档在 v1 不可用：Core 的 PolicyProfile 构造是 private，只有三档）
    public bool IsTierLight
    {
        get => _selectedTier == (int)PolicyTier.Light;
        set { if (value) SetTier((int)PolicyTier.Light); }
    }

    public bool IsTierStandard
    {
        get => _selectedTier == (int)PolicyTier.Standard;
        set { if (value) SetTier((int)PolicyTier.Standard); }
    }

    public bool IsTierHeavy
    {
        get => _selectedTier == (int)PolicyTier.Extreme;
        set { if (value) SetTier((int)PolicyTier.Extreme); }
    }

    /// <summary>胶囊按钮里的档位副文字（档位提示放在按钮内部，省掉下方重复的状态行）。</summary>
    public string TierShortText => UiText.TierName(TierFromSelection()) + "档";

    /// <summary>
    /// 只在「运行中改了档位、但还没关闭并恢复」时才提示怎么让它生效；其余情况返回空串，
    /// 界面用 EmptyToCollapsed 把整行收起来（原来这句是常驻的，纯噪音）。
    /// </summary>
    public string TierHint
    {
        get
        {
            if (!IsEngineOn || TierFromSelection() == _engine.Tier)
            {
                return string.Empty;
            }

            return "档位已改成「" + UiText.TierName(TierFromSelection()) + "」，但当前运行的还是「"
                   + UiText.TierName(_engine.Tier) + "」档：先点开关「关闭并恢复」，再开一次，新档位才会生效。";
        }
    }

    // ------------------------------------------------------------------
    // 行为
    // ------------------------------------------------------------------

    private void SetTier(int tier)
    {
        if (_selectedTier == tier)
        {
            return;
        }

        _selectedTier = tier;
        OnPropertyChanged(nameof(IsTierLight));
        OnPropertyChanged(nameof(IsTierStandard));
        OnPropertyChanged(nameof(IsTierHeavy));
        OnPropertyChanged(nameof(TierShortText));
        OnPropertyChanged(nameof(TierHint));

        // 档位一改就记住，下次启动按这个档位自动恢复。
        var tierName = TierFromSelection().ToString();
        _settings.Update(s => s with { EngineTier = tierName });
    }

    private static int ParseTier(string? name)
        => Enum.TryParse<PolicyTier>(name, ignoreCase: true, out var parsed) ? (int)parsed : (int)PolicyTier.Standard;

    private PolicyTier TierFromSelection() => (PolicyTier)Math.Clamp(_selectedTier, 0, 2);

    /// <param name="source">开启来源（main = 主窗口开关，tray = 托盘菜单）。
    /// 只用于把「这次是谁开的」写进会话首行与日志，方便事后追责；不影响策略。</param>
    private async Task ToggleAsync(bool turnOn, string source = "unknown")
    {
        if (_isBusy)
        {
            return;
        }

        // 防误触：刚开启成功后的 3 秒内，再点一下不算「用户要关」。
        // 原因：主控制页除了按钮文字变化没有别的即时反馈，有人会以为没点中而连点第二下，
        // 第二下正好把刚开的引擎关掉（日志里表现为「开 → 1~2 秒 → 关」的成对记录）。
        if (!turnOn && (DateTime.UtcNow - _lastStartUtc).TotalSeconds < ToggleGuardSeconds)
        {
            return;
        }

        if (turnOn)
        {
            BusyText = "正在开启…";
            _isBusy = true;
            RefreshCommands();
            try
            {
                // T34：启动冷却期内的点击改为**排队**——用户刚开程序就点也"按得下去"，
                // 按钮在这段时间显示流光过场动画（BusyText + 流光常驻），不会点了没反应。
                // 冷却本身不动：EngineHost.Start 里那道 startup-cooldown 是防自动化注入的设计，
                // 这里只是把用户的意图等到冷却结束再兑现，不是绕过它。
                var cooldownLeft = EngineHost.StartupCooldownRemainingSeconds;
                if (cooldownLeft > 0)
                {
                    // 多等 200ms 让冷却真的过期（RemainingSeconds 是整秒向上取整的近似）。
                    await Task.Delay(TimeSpan.FromSeconds(cooldownLeft) + TimeSpan.FromMilliseconds(200));
                }

                var tier = TierFromSelection();
                var ok = await Task.Run(() => _engine.Start(tier, _onlyPids, "user-click:" + source));
                if (ok)
                {
                    _lastStartUtc = DateTime.UtcNow;
                    // 记住「用户要开着」：下次启动（含开机自启）自动恢复到这个档位。
                    var tierName = tier.ToString();
                    _settings.Update(s => s with { EngineEnabled = true, EngineTier = tierName });
                    // 必须显式刷新：v1.2.10 把开启成功的那条 RaiseStatus 删掉之后，引擎唯一的
                    // 刷新信号没了，按钮文字停在「已关闭 · 点击开启」——用户以为没点中又点一下，
                    // 反而把刚开起来的引擎关掉（真机上表现为「点不启动」）。
                    RefreshState();
                    // 一次性确认，几秒后自动消失：不常驻、也不与页面最下方的横幅重复，
                    // 但能让用户立刻看出「刚才那一下确实生效了」。
                    ShowTransientStatus("已开启：" + UiText.TierName(tier) + "档 · 已压制 "
                        + Rows.Count + " 项后台进程（明细见下方表格）");
                }
                else
                {
                    StatusText = _engine.LastStatusMessage ?? "开启失败，详见日志";
                }
            }
            finally
            {
                _isBusy = false;
                BusyText = string.Empty;
                RefreshCommands();
            }

            return;
        }

        await RestoreAllAsync("已关闭并恢复");
        ShowTransientStatus("已关闭：所有改动已恢复到原状");

        // 用户明确点「关闭并恢复」= 我不要了：把记忆里的开关也置 false，
        // 下次启动（含开机自启）不再自动开起来。
        // 注意：托盘「退出并恢复」不算这个意图，那条路保持 EngineEnabled 不变。
        _settings.Update(s => s with { EngineEnabled = false });
    }

    /// <summary>
    /// 按上次记忆的意图自动开启（开机自启 / 重启后打开程序时用）。
    /// 与用户手点的区别只有 trigger 名字不同：<c>auto-resume:lastrun</c> vs <c>user-click:main</c>，
    /// 日志和会话首行都能区分，事后不会被误当成「程序自己动的手」。
    /// </summary>
    public async Task<bool> ResumeFromMemoryAsync()
    {
        if (_isBusy)
        {
            return false;
        }

        if (IsEngineOn)
        {
            return true;
        }

        var tier = TierFromSelection();
        _isBusy = true;
        BusyText = "正在按上次状态自动开启…";
        RefreshCommands();
        try
        {
            var ok = await Task.Run(() => _engine.Start(tier, _onlyPids, "auto-resume:lastrun"));
            if (ok)
            {
                // 程序自己开起来的时候也必须让用户看见，并且同样进入 2 秒防误触窗口 ——
                // 否则「程序替我开了，我以为是没开、去点一下」正好把它关掉，看起来就像「点不启动」。
                _lastStartUtc = DateTime.UtcNow;
                RefreshState();
                ShowTransientStatus("已按上次状态自动开启：" + UiText.TierName(tier) + "档 · 已压制 "
                    + Rows.Count + " 项后台进程（点开关可关闭并恢复）");
            }
            else
            {
                StatusText = "按上次状态自动开启失败，详见下方与日志";
            }

            return ok;
        }
        finally
        {
            _isBusy = false;
            BusyText = string.Empty;
            RefreshCommands();
        }
    }

    /// <summary>「立即恢复全部」与主开关关闭走同一条路径：先停引擎，再把 journal 里记录的字段写回。</summary>
    public async Task<RecoverySummaryEventArgs?> RestoreAllAsync(string reason = "user-restore-all")
    {
        if (_isBusy)
        {
            return null;
        }

        _isBusy = true;
        _isClosing = true;
        BusyText = "正在恢复所有改动…";
        RefreshCommands();
        try
        {
            var summary = await Task.Run(() => _engine.StopAndRestore(reason));
            if (summary is not null)
            {
                ApplyRecovery(summary);
            }
            else
            {
                StatusText = "当前没有需要恢复的改动。";
            }

            return summary;
        }
        catch (Exception ex)
        {
            StatusText = "恢复失败：" + ex.Message;
            return null;
        }
        finally
        {
            _isBusy = false;
            _isClosing = false;
            BusyText = string.Empty;
            RefreshCommands();
        }
    }

    public async Task<RecoverySummaryEventArgs?> ExitAndRestoreAsync()
    {
        var summary = await RestoreAllAsync("app-exit");
        Settings.FlushSettings();
        return summary;
    }

    private void Pause30()
    {
        _engine.Pause(TimeSpan.FromMinutes(30));
        RefreshState();
    }

    private void Resume()
    {
        _engine.Resume();
        RefreshState();
    }

    private void RefreshRows()
    {
        OnPropertyChanged(nameof(IsEngineOn));
        RefreshState();
    }

    private void RefreshState()
    {
        OnPropertyChanged(nameof(IsEngineOn));
        OnPropertyChanged(nameof(IsPaused));
        OnPropertyChanged(nameof(PowerButtonText));
        OnPropertyChanged(nameof(ButtonLabel));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(SessionText));
        OnPropertyChanged(nameof(JournalText));
        OnPropertyChanged(nameof(TierText));
        OnPropertyChanged(nameof(TierShortText));
        OnPropertyChanged(nameof(TierHint));
        RefreshCommands();
        Memory.RefreshAutoState();
        Cpu.OnEngineStateChanged(IsEngineOn);
    }

    private void RefreshCommands()
    {
        OnPropertyChanged(nameof(IsBusy));
        // T34：流光是否绘制跟着引擎状态走（见 IsShimmerActive）。所有会改变
        // IsEngineOn / IsBusy / _isClosing 的路径最后都会调到这里，所以放在这里统一通知。
        OnPropertyChanged(nameof(IsShimmerActive));
        ToggleCommand.RaiseCanExecuteChanged();
        RestoreAllCommand.RaiseCanExecuteChanged();
        Pause30Command.RaiseCanExecuteChanged();
        ResumeCommand.RaiseCanExecuteChanged();
    }

    private string RemainingText()
    {
        var remaining = _engine.PausedRemaining;
        return remaining is null ? string.Empty : "（剩余 " + (int)Math.Ceiling(remaining.Value.TotalMinutes) + " 分钟）";
    }

    // ------------------------------------------------------------------
    // 事件回写（UI 线程）
    // ------------------------------------------------------------------

    private void Post(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(action, DispatcherPriority.Background);
        }
    }

    private void UpsertRows(IReadOnlyList<AppliedRow> rows)
    {
        foreach (var row in rows)
        {
            var key = row.Pid + "|" + row.Field;
            if (_rowIndex.TryGetValue(key, out var existing))
            {
                var index = Rows.IndexOf(existing);
                if (index >= 0)
                {
                    Rows[index] = row;
                }
                else
                {
                    Rows.Insert(0, row);
                }
            }
            else
            {
                Rows.Insert(0, row);
            }

            _rowIndex[key] = row;
        }

        // 上限 500 行：老行滚出，索引同步清理。
        while (Rows.Count > 500)
        {
            var last = Rows[^1];
            Rows.RemoveAt(Rows.Count - 1);
            _rowIndex.Remove(last.Pid + "|" + last.Field);
        }

        // T36：行集合变了，胶囊上的计数与右侧汇总都要跟着变。
        RaiseRowCounts();
    }

    private void ApplyForeground(ForegroundEventArgs e)
    {
        if (e.Info is null)
        {
            return;
        }

        var info = e.Info;
        ForegroundName = info.DisplayName + "  ·  pid " + info.Pid;
        ForegroundPath = string.IsNullOrWhiteSpace(info.Path) ? "(路径未知，可能已退出或权限不足)" : info.Path!;
        ForegroundActions = e.Rows.Count == 0
            ? "本次未施加改动。"
            : string.Join(Environment.NewLine,
                e.Rows.Select(r => "· " + r.Field + "：" + r.Before + " → " + r.After + "  [" + r.Status + "]"));
        ForegroundNote = e.Note ?? string.Empty;
        Cpu.OnForeground(info.Pid, info.Name);
    }

    private void ApplyRecovery(RecoverySummaryEventArgs summary)
    {
        if (summary.Rows.Count > 0)
        {
            UpsertRows(summary.Rows);
        }

        var prefix = summary.FromStartupRecovery ? "上次异常退出后的自动恢复：" : "恢复结果：";
        RecoveryBanner = prefix + summary.Summary
                         + (summary.HasResidual ? "  ⚠ 有 " + (summary.Residual + summary.Failed) + " 项未恢复，见表格。" : "  ✓");
        RecoveryHasResidual = summary.HasResidual;
        // 不在档位下面再重复一遍同样的字：恢复明细看页面最下面的黄色横幅与表格，
        // 这行状态文字只留给「真的需要你处理」的提示。
        StatusText = string.Empty;
    }

    private void OnWhitelistChanged(object? sender, IReadOnlyList<string> names)
    {
        _engine.SyncWhitelist(names);
        _settings.Update(s => s with { UserWhitelist = names });
    }

    private static string DescribeCapability(CapabilityReport report)
    {
        string Token(CapabilityItem item) => item.Status switch
        {
            CapabilityStatus.Supported => item.Name + "：支持",
            CapabilityStatus.Unsupported => item.Name + "：本机不支持",
            CapabilityStatus.PermissionRequired => item.Name + "：需要管理员",
            _ => item.Name + "：未知",
        };

        var parts = new[]
        {
            Token(report.PriorityClass),
            Token(report.PowerThrottling),
            Token(report.MemoryPriority),
            Token(report.IoPriority),
            Token(report.WorkingSetTrim),
        };

        return string.Join("　", parts) + "　（OS " + report.OsVersion + " build " + report.OsBuild + "）";
    }
}
