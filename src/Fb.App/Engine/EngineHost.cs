using Fb.Core;

namespace Fb.App.Engine;

/// <summary>
/// 把 T3（前台/策略/落地）、T7（内存清理）、T4（快照/恢复）、T8（日志）串成一个可启停的门面。
///
/// 线程模型：
/// <list type="bullet">
/// <item>所有事件都在"后台线程"触发，UI 订阅方自己 Dispatcher 回写（任务书要求：不在引擎线程碰控件）。</item>
/// <item>前台切换与批量落地用 <see cref="_applyGate"/> 串行化，避免两个线程同时写同一个进程。</item>
/// <item>自动清理用独立 <see cref="Timer"/>，每 10 分钟 tick 一次，判定在后台完成。</item>
/// </list>
/// </summary>
public sealed partial class EngineHost : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private readonly MemoryCleaner _cleaner = MemoryCleaner.Default;
    private readonly MemoryCleanConfigStore _memStore = new();
    private readonly UiSettingsStore _settings;
    private readonly HashSet<string> _userWhitelist = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 前台抖动源识别（v1.2.21）：有些常驻程序每隔几秒把自己顶成前台又退回去，
    /// 每顶一次引擎就要「压制新前台 + 降回旧前台」，一次切换 6 条 FlushFileBuffers 记录。
    /// 这类进程按行为认出来之后整体跳过，不再为它来回写属性。
    /// </summary>
    private readonly ForegroundJitterGuard _jitter = new();

    /// <summary>判定「用户自己在切换」的键鼠活动回看窗口（秒）。</summary>
    private const double JitterUserActiveSeconds = 3.0;

    private ForegroundTracker? _tracker;
    private FileSnapshotJournal? _journal;
    private ActionApplier? _applier;
    private PolicyEngine _policy = new(PolicyProfile.Standard);
    private EngineState _state = EngineState.Stopped;
    private IReadOnlySet<int>? _onlyPids;
    // 调试/验收用的 pid 作用域：Start() 没显式给的时候用它，Stop 之后也回落到它。
    // 关键：手动清理在没有引擎运行时也必须受限，否则 CleanNow 会修剪真实进程（踩过）。
    private readonly IReadOnlySet<int>? _pidScope;
    private Timer? _autoTimer;
    private DateTime? _lastAutoCleanUtc;
    private bool _disposed;

    // ---- T9b：空闲门禁接线（MemoryCleanGate）的状态 ----
    // 单飞标记：门禁一轮要 1 秒 CPU 双采样 + 最多 1.2 秒前台去抖，而 Timer 是 10 分钟一拍，
    // 万一机器卡顿让一轮超过 10 分钟，绝不能两轮叠在一起同时采样/同时修剪。
    private int _autoRoundRunning;
    // 门禁被挡下后的重试节流点：被挡的轮次很便宜（只是不干活），但门禁采样本身不便宜。
    private DateTime? _nextAutoCheckUtc;
    private MemoryGateStatus? _lastGateStatus;
    private CancellationTokenSource? _autoCts;

    public EngineHost(UiSettingsStore settings, IReadOnlySet<int>? pidScope = null)
    {
        _settings = settings;
        _pidScope = pidScope;
        _onlyPids = pidScope;
        SyncWhitelist(settings.Current.UserWhitelist, notify: false);

        // T14：自定义规则（白名单项 = {程序, 运行核心, 效率模式}）。
        // 读失败一律按空规则集处理 —— 空集时整条决策路径与引入本功能前逐字一致。
        _cpuRules = LoadCpuRules();
    }

    // ------------------------------------------------------------------
    // 事件（全部在后台线程触发）
    // ------------------------------------------------------------------

    public event EventHandler<EngineStatusEventArgs>? StatusChanged;
    public event EventHandler<AppliedBatchEventArgs>? Applied;
    public event EventHandler<ForegroundEventArgs>? ForegroundObserved;
    public event EventHandler<RecoverySummaryEventArgs>? RecoveryCompleted;
    public event EventHandler<MemoryCleanedEventArgs>? MemoryCleaned;
    public event EventHandler<NoticeEventArgs>? Notice;

    /// <summary>进程启动后多久之内拒绝开启引擎（见 Start 里的说明）。</summary>
    private const int StartupCooldownSeconds = 5;

    /// <summary>EngineHost 被构造的时刻，近似进程启动时间。</summary>
    private static readonly DateTime AppStartUtc = DateTime.UtcNow;

    /// <summary>
    /// 启动冷却期还剩几秒（0 = 已过）。UI 拿它做「准备中 · N 秒」的倒计时，
    /// 免得用户点了开关却看不出为什么没反应。
    /// </summary>
    public static int StartupCooldownRemainingSeconds
    {
        get
        {
            var elapsed = (DateTime.UtcNow - AppStartUtc).TotalSeconds;
            var left = StartupCooldownSeconds - elapsed;
            return left <= 0 ? 0 : (int)Math.Ceiling(left);
        }
    }

    /// <summary>最近一条面向用户的状态文案（失败原因也在这里，供调用方回显）。</summary>
    public string? LastStatusMessage { get; private set; }

    // ------------------------------------------------------------------
    // 只读状态
    // ------------------------------------------------------------------

    public EngineState State
    {
        get { lock (_gate) { return _state; } }
    }

    public bool IsRunning => State == EngineState.Running;

    public bool IsPaused => State == EngineState.Paused;

    public string? SessionId { get; private set; }

    public string? JournalPath { get; private set; }

    public PolicyTier Tier { get; private set; } = PolicyTier.Standard;

    public DateTime? PausedUntilUtc { get; private set; }

    public TimeSpan? PausedRemaining => _policy.IsPaused ? _policy.PausedRemaining : null;

    public IReadOnlyList<string> UserWhitelist
    {
        get { lock (_gate) { return _userWhitelist.ToArray(); } }
    }

    // ------------------------------------------------------------------
    // 启停
    // ------------------------------------------------------------------

    /// <summary>
    /// 开启。只在这一个地方创建会话 journal；失败一律回滚到 Stopped 并抛给调用方提示。
    /// <paramref name="onlyPids"/> 只用于自动化验收（把作用域限制在自己启动的 helper 进程），
    /// 正常运行传 null = 按策略作用于全机。
    /// </summary>
    public bool Start(PolicyTier tier, IReadOnlySet<int>? onlyPids = null, string trigger = "user-enabled:ui")
    {
        // 启动冷却期：程序刚起来的那几秒不接受开启。
        // 正常用户要等窗口出现、看清按钮才会点，不会在 5 秒内点到；而自动化脚本、
        // 被监控软件注入的调用、或任何"自己开起来"的路径，都会落进这个窗口里被挡住。
        // 挡下时记一条 WARN，事后能直接从日志看出"有人/有东西想在启动瞬间开引擎"。
        // auto-resume:lastrun 是启动时按记忆自动恢复的内部路径（它自己会等够时间再调），
        // 不受冷却期限制；其余入口（主窗口 / 托盘 / 外部调用）一律要过冷却期。
        var isAutoResume = trigger.StartsWith("auto-resume", StringComparison.OrdinalIgnoreCase);
        if (!isAutoResume && (DateTime.UtcNow - AppStartUtc).TotalSeconds < StartupCooldownSeconds)
        {
            Log.WriteNow(LogLevel.Warn, "event=engine-start-blocked reason=startup-cooldown trigger=" + trigger);
            RaiseStatus("程序刚启动，请稍等几秒再开启。");
            return false;
        }

        FileSnapshotJournal? journal = null;
        ForegroundTracker? tracker = null;

        lock (_gate)
        {
            if (_state != EngineState.Stopped)
            {
                return false;
            }
        }

        try
        {
            journal = FileSnapshotJournal.CreateInDefaultDirectory(SnapshotPaths.AppFolderName);
            // trigger 由调用方署名（main / tray / 其它）。写进会话首行后，事后可以只看 jsonl
            // 就判断这次是一键点出来的，还是某段代码自己开的。
            journal.Begin(trigger);

            tracker = new ForegroundTracker(new ForegroundTrackerOptions
            {
                // T31：本值现在是「hook 降级时的兜底轮询间隔」（700ms——降级时它是唯一感知路径，
                // 必须跟手）；hook 注册成功时 ForegroundTracker 内部放宽到 ≥3s（事件走 _wake 即时
                // 唤醒，轮询只是漏事件保险）。
                PollIntervalMs = 700,
            });
            tracker.Changed += OnForegroundChanged;

            lock (_gate)
            {
                // 档位 + 自定义规则一起注入：命中规则的进程在 Decide 里被改写，
                // 于是"档位怎么切都冲不掉用户规则"（改写在唯一的决策入口完成，没有旁路）。
                _policy = new PolicyEngine(PolicyProfile.ForTier(tier), CpuRules, _userWhitelist);
                _journal = journal;
                _tracker = tracker;
                _applier = new ActionApplier(ProcessControl.Default, journal, new ActionApplierOptions
                {
                    OnlyPids = onlyPids,
                    VerifyAfterApply = true,
                });
                _onlyPids = onlyPids ?? _pidScope;
                SessionId = journal.SessionId;
                JournalPath = journal.FilePath;
                Tier = tier;
                _state = EngineState.Running;
                PausedUntilUtc = null;
            }

            tracker.Start();
            StartAutoCleanTimer();
            StartAfterGameWatch(tracker);
            // T14：30 秒兜底，补"运行期间新启动、命中规则、但从不进前台"的进程。
            // 只为"首次出现"设一次，之后不追（约束 A，见 EngineHost.CpuRules.cs）。
            StartCpuRuleTimer();

            Log.Info("event=engine-start session=" + SessionId + " tier=" + tier
                     + " trigger=" + trigger
                     + " scope=" + (_onlyPids is null ? "all" : _onlyPids.Count + "pids"));
            // 不在这里 RaiseStatus：开关按钮自己就写着「已开启 · 标准档 · 点击关闭并恢复」，
            // 再往页面上抛一条「已开启：标准档」纯属重复，用户已经明确要求删掉。
            _ = Task.Run(() => ApplyCurrentProcessesAsync("startup-full"));
            return true;
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=engine-start-failed ex=\"" + Log.Flatten(ex) + "\"");

            StopAfterGameWatch(tracker);
            StopCpuRuleTimer();
            try { tracker?.Dispose(); } catch { /* 关闭路径不抛 */ }
            try { journal?.Dispose(); } catch { /* 关闭路径不抛 */ }

            lock (_gate)
            {
                _tracker = null;
                _journal = null;
                _applier = null;
                _state = EngineState.Stopped;
                SessionId = null;
                JournalPath = null;
            }

            RaiseStatus("开启失败：" + ex.Message);
            RaiseNotice("开启失败：" + ex.Message, isError: true);
            return false;
        }
    }

    /// <summary>
    /// 关闭并把本会话所有改动恢复原值。幂等：已停止时返回 null，不重复写 journal。
    /// 会阻塞（恢复要逐个进程读改写），调用方放在后台线程。
    /// </summary>
    public RecoverySummaryEventArgs? StopAndRestore(string reason = "user-disabled")
    {
        ForegroundTracker? tracker;
        FileSnapshotJournal? journal;

        lock (_gate)
        {
            tracker = _tracker;
            journal = _journal;
            _tracker = null;
            _journal = null;
            _applier = null;
            _onlyPids = _pidScope;

            if (_state == EngineState.Stopped && journal is null)
            {
                StopAutoCleanTimer();
                return null;
            }

            _state = EngineState.Stopped;
            PausedUntilUtc = null;
        }

        StopAutoCleanTimer();
        // T14：兜底定时器随引擎一起停。恢复链本身不依赖它 —— 亲和性的写回走的是
        // StopAndRestore → Restorer 那条既有路径，与这个定时器无关。
        StopCpuRuleTimer();

        // 事件驱动清理随引擎一起停：先取消在途的 10 分钟延迟，再拆 tracker（否则排队中的事件
        // 可能在 tracker 已停之后才走到协调器——那里虽然会因 _afterGame 为 null 直接返回，
        // 但先把延迟撤掉更干净，也避免"关闭引擎之后过 10 分钟还清一次"）。
        StopAfterGameWatch(tracker);

        try { tracker?.Stop(); } catch (Exception ex) { Log.WriteNow(LogLevel.Warn, "event=tracker-stop-failed ex=\"" + Log.Flatten(ex) + "\""); }
        try { tracker?.Dispose(); } catch { /* 关闭路径不抛 */ }

        _policy.Resume();

        SessionRestoreReport? report = null;
        if (journal is not null)
        {
            try
            {
                if (!journal.IsClosed)
                {
                    report = new Restorer().Restore(SnapshotReader.Read(journal.FilePath), reason);
                }
            }
            catch (Exception ex)
            {
                Log.WriteNow(LogLevel.Error, "event=restore-failed session=" + journal.SessionId + " ex=\"" + Log.Flatten(ex) + "\"");
            }
            finally
            {
                try { journal.Dispose(); } catch { /* 关闭路径不抛 */ }
            }
        }

        var summary = BuildRecovery(report, reason, fromStartupRecovery: false);
        Log.Info("event=engine-stop reason=" + reason + " restored=" + summary.Restored + " residual=" + summary.Residual);
        RaiseStatus("已关闭：" + summary.Summary);
        RaiseRecovery(summary);
        return summary;
    }

    /// <summary>紧急全部恢复（全局热键 / 托盘）。等价于"停止 + 恢复"，语义上不给"只恢复一半"的选项。</summary>
    public RecoverySummaryEventArgs? EmergencyRestoreAll() => StopAndRestore("emergency-hotkey");

    public void Pause(TimeSpan duration)
    {
        lock (_gate)
        {
            if (_state != EngineState.Running)
            {
                return;
            }

            _state = EngineState.Paused;
            PausedUntilUtc = DateTime.UtcNow + duration;
        }

        _policy.Pause(duration);
        Log.Info("event=engine-paused minutes=" + (int)duration.TotalMinutes);
        RaiseStatus("已暂停 " + (int)duration.TotalMinutes + " 分钟（已施加的改动保持，到时自动恢复调节）");
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_state != EngineState.Paused)
            {
                return;
            }

            _state = EngineState.Running;
            PausedUntilUtc = null;
        }

        _policy.Resume();
        Log.Info("event=engine-resumed");
        RaiseStatus("已恢复调节");
        _ = Task.Run(() => ApplyCurrentProcessesAsync("resume"));
    }

    /// <summary>暂停到期后由 UI 每秒轮询调用：状态回到 Running，不需要重新 Start。</summary>
    public void ResumeIfExpired()
    {
        if (State == EngineState.Paused && !_policy.IsPaused)
        {
            lock (_gate)
            {
                _state = EngineState.Running;
                PausedUntilUtc = null;
            }

            RaiseStatus("暂停已到期，继续调节");
            _ = Task.Run(() => ApplyCurrentProcessesAsync("resume-expired"));
        }
    }

    // ------------------------------------------------------------------
    // 用户白名单（Core 没有用户层入口：在 UI 侧过滤，报告记「需要 Core 侧扩展」）
    // ------------------------------------------------------------------

    public void SyncWhitelist(IReadOnlyList<string> names, bool notify = true)
    {
        lock (_gate)
        {
            _userWhitelist.Clear();
            foreach (var name in names)
            {
                var trimmed = name?.Trim();
                if (!string.IsNullOrWhiteSpace(trimmed))
                {
                    _userWhitelist.Add(trimmed);
                }
            }

            _policy.UserWhitelist = _userWhitelist;
        }

        if (notify)
        {
            RaiseNotice("用户白名单已更新（" + UserWhitelist.Count + " 项）；已施加的改动不会被自动恢复，请用「立即恢复全部」。", isError: false);
        }
    }

    // ------------------------------------------------------------------
    // 内存清理（T7）
    // ------------------------------------------------------------------

    /// <summary>
    /// 手动清理：**激进档（M6）**。用户点了「立即清理」就是明确表达意图，所以这条路径与自动清理
    /// 是两回事，三处一起放开：
    /// <list type="number">
    ///   <item>standby 用 <c>cmd=4</c> 清**全部**（自动路径恒用 <c>cmd=5</c> 只清低优先级）——
    ///   这是"可用内存数字大幅下降"的主要来源。</item>
    ///   <item>候选不受 <c>maxProcesses</c>（默认 30）与 <c>thresholdMb</c>（默认 300MB）约束：
    ///   不设数量上限、工作集门槛降到 1MB。</item>
    ///   <item><c>requireUserIdle: false</c> —— 不能因为"正在用电脑"就什么都不做。</item>
    /// </list>
    ///
    /// <para>
    /// <b>安全保护一条都没放开</b>（用户白名单 / session 0 / 关键进程 / 前台进程 /
    /// 拿不到创建时间的进程 / <see cref="_onlyPids"/> 作用域），逐进程失败也照旧不中断整轮。
    /// "要激进"不是放开这些的理由；<see cref="_onlyPids"/> 尤其不能碰——没有引擎运行时它就是
    /// 调用方给的作用域，放开会让 CleanNow 去修剪真实进程（踩过一次）。
    /// </para>
    ///
    /// <para>
    /// 非管理员时 <c>cmd=4</c> 会如实失败（<c>STATUS_PRIVILEGE_NOT_HELD</c> →
    /// <c>permission-denied</c>），结果里 <see cref="MemoryCleanResult.StandbyPermissionDenied"/> 为真，
    /// **不假装成功、不吞错误**；UI 据此提示"以管理员重启可获得更彻底的清理"。
    /// 其余步骤不受影响（一个步骤失败不中断整轮）。
    /// </para>
    ///
    /// <para>
    /// 自动清理（<see cref="TryAutoClean"/>）与 M5 的事件路径保持保守档，<c>requireUserIdle: true</c>
    /// 或"只放宽这一项"，力度一个字都没变。
    /// </para>
    ///
    /// <para>
    /// <b>破坏性变更（M6）</b>：参数由旧的 <c>bool purgeLowPriorityStandby</c> 换成
    /// <see cref="MemoryCleanProfile"/>。旧参数在激进档下已无意义（standby 一律请求、命令值只由档位
    /// 决定），留一个"传了没用"的参数只会误导后人。全项目唯一调用点是内存面板 VM。
    /// </para>
    /// </summary>
    public MemoryCleanResult CleanNow(MemoryCleanProfile profile = MemoryCleanProfile.Aggressive)
    {
        var config = _memStore.Load();
        var journal = MemoryCleanJournal.Create(appName: SnapshotPaths.AppFolderName, trigger: "ui-manual");

        MemoryCleanResult result;
        try
        {
            result = _cleaner.Clean(
                options: config.Options,
                dryRun: false,
                journal: journal,
                // 激进档自己请求 standby（且清全部）；保守档保持"调用方没请求就不碰"的既有语义。
                requestStandbyPurge: false,
                onlyPids: _onlyPids,
                requireUserIdle: false,
                profile: profile);
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=memclean-manual-failed ex=\"" + Log.Flatten(ex) + "\"");
            throw;
        }
        finally
        {
            if (!journal.IsClosed)
            {
                journal.Close("no-candidates");
            }
        }

        var now = DateTime.UtcNow;
        _lastAutoCleanUtc = now;
        try { _memStore.SaveLastRunUtc(now); } catch (Exception ex) { Log.Warn("event=memclean-save-lastrun-failed ex=" + Log.Flatten(ex)); }

        Log.Info("event=memclean-manual candidates=" + result.CandidateCount + " trimmed=" + result.TrimmedCount
                 + " released=" + result.ProcessReleasedBytes + " userActive=" + result.UserActive
                 + " profile=" + result.Profile
                 + " standby=" + result.Standby
                 + " systemDelta=" + result.SystemDeltaBytes);
        RaiseMemoryCleaned(result, "manual");
        return result;
    }

    public MemoryCleanConfig LoadMemoryConfig()
    {
        try
        {
            return _memStore.Load();
        }
        catch (Exception ex)
        {
            Log.Warn("event=memclean-config-load-failed ex=" + Log.Flatten(ex));
            return MemoryCleanConfig.Default;
        }
    }

    public MemoryCleanConfigStore MemoryStore => _memStore;

    /// <summary>
    /// 把 <c>sessions\</c> 顶层的历史门禁碎片文件搬进 <c>gates\mem-clean-gate.jsonl</c>
    /// （幂等治理，v1.2.34）。失败不打断主流程：门禁记录只是审计数据，丢一份也不影响会话回滚。
    /// </summary>
    private void MigrateGateFragmentsBestEffort()
    {
        try
        {
            var migrated = GateJournal.MigrateLegacyFragments();
            if (migrated > 0)
            {
                Log.Info("event=gate-fragments-migrated files=" + migrated);
            }
        }
        catch (Exception ex)
        {
            Log.Warn("event=gate-fragments-migrate-failed message=" + ex.Message);
        }
    }

    public Task<RecoverySummaryEventArgs?> RecoverStaleSessionsAsync() => Task.Run(() =>
    {
        // 先迁走门禁碎片，再扫会话：碎片文件从此不再混在 sessions/ 里。
        MigrateGateFragmentsBestEffort();

        try
        {
            var result = StartupRecovery.RecoverAll();
            var rows = new List<AppliedRow>();
            foreach (var report in result.Reports)
            {
                rows.AddRange(MapRestoreRows(report, "startup-recovery"));
            }

            var summary = new RecoverySummaryEventArgs
            {
                Kind = "startup-recovery",
                Restored = result.RestoredTotal,
                SkippedChanged = result.SkippedChangedTotal,
                SkippedGone = result.SkippedGoneTotal,
                SkippedOther = result.Reports.Sum(r => r.SkippedOther),
                Failed = result.FailedTotal,
                Total = result.Reports.Sum(r => r.Total),
                Residual = result.Reports.Sum(r => r.Residual),
                Rows = rows,
                FromStartupRecovery = true,
                Summary = result.StaleCount == 0
                    ? "未发现上次异常退出留下的残留改动"
                    : BuildStartupSummary(result),
            };

            Log.Info("event=startup-recovery stale=" + result.StaleCount + " restored=" + result.RestoredTotal);

            // 自愈跑完之后再做上限清理（顺序是必须的）：
            // ① 自愈要先看到**未 closed** 的会话才有回滚凭据 —— 上限清理虽然绝不删未 closed 的，
            //    但先把"这一轮自愈想看什么"执行完，可读性上也不该让目录在自愈之前发生变化；
            // ② 自愈会把 StaleNoChanges 的空会话原地 seal（见 StartupRecovery.SealEmptySession），
            //    于是它们在同一轮里立刻变成"可删"候选，上限清理正好能一并处理掉；
            // ③ 反过来的顺序会让本轮刚 seal 的那些文件多占一轮配额。
            PruneSessionsByCapBestEffort();

            if (result.StaleCount > 0 || result.FailedTotal > 0)
            {
                RaiseRecovery(summary);
            }

            return (RecoverySummaryEventArgs?)summary;
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=startup-recovery-failed ex=\"" + Log.Flatten(ex) + "\"");
            return null;
        }
    });

    /// <summary>
    /// 给 <c>sessions\</c> 封顶（数量 + 体积）。**失败绝不影响启动**，所以整段包了 try。
    /// <para>
    /// 节流到每 24 小时一轮：这是"目录治理"，不是每次启动都要做的热路径工作。
    /// 节流状态复用 <see cref="SessionRetention.PruneIfDue"/> 那套（同一个状态文件），
    /// 但这里刻意**不**调用 <c>PruneIfDue</c> 本身——它跑的是 keepDays 时间闸门，
    /// 与上限闸门要回答的问题不同（远程机器正是"时间闸门一个都没删到，目录却一直在长"）。
    /// </para>
    /// </summary>
    private static void PruneSessionsByCapBestEffort()
    {
        try
        {
            var last = SessionRetention.ReadLastPruneUtc();
            var now = DateTime.UtcNow;
            if (last is not null && now - last.Value < SessionRetention.DefaultMinInterval)
            {
                return;
            }

            var result = SessionRetention.PruneByCap();

            // 只有真扫到文件才推进时间戳；空目录不值得占掉今天的配额
            // （与 PruneIfDue 的既有约定一致）。
            if (result.Scanned > 0)
            {
                SessionRetention.WriteLastPruneUtc(null, now);
            }
        }
        catch (Exception ex)
        {
            // 上限清理是本轮启动的**附加**动作，任何失败都不能把启动搞坏。
            Log.Debug("event=session-cap-prune-failed " + Log.Flatten(ex));
        }
    }

    // ------------------------------------------------------------------
    // 落地
    // ------------------------------------------------------------------


    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopAutoCleanTimer();
        try
        {
            StopAndRestore("app-exit");
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=dispose-restore-failed ex=\"" + Log.Flatten(ex) + "\"");
        }

        _applyGate.Dispose();
    }
}
