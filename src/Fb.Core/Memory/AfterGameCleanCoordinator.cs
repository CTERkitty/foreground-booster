using System.Globalization;

namespace Fb.Core;

/// <summary>
/// 一次「游戏/全屏结束后清理」的结局。既是给宿主的只读状态，也是那行日志的载荷
/// （<see cref="Describe"/> 产出的就是写进日志的 <c>key=value</c> 原文，测试直接断言它）。
/// </summary>
public sealed record AfterGameCleanStatus(
    string Outcome,
    string? Detail,
    DateTime ObservedAtUtc,
    DateTime? FullscreenExitedAtUtc,
    DateTime? LastCleanUtc,
    MemoryCleanResult? Result)
{
    /// <summary>检测到「全屏 → 非全屏」转换，已启动延迟（还未清理）。</summary>
    public const string OutcomeDelayArmed = "delay-armed";

    /// <summary>延迟期间又一次「全屏 → 非全屏」转换：不重置延迟，也不重复计时。</summary>
    public const string OutcomeDelayPending = "delay-pending";

    /// <summary>因"此刻又处于全屏"取消本次清理（复查阶段或延迟期间）。</summary>
    public const string OutcomeCancelledFullscreen = "cancelled-fullscreen";

    /// <summary>距上次清理不足最小间隔，跳过。</summary>
    public const string OutcomeSkippedMinInterval = "skipped-min-interval";

    /// <summary>前台全屏状态测不出来：保守不清（fail-closed）。</summary>
    public const string OutcomeForegroundUnknown = "foreground-unknown";

    /// <summary>真的执行了一次清理。</summary>
    public const string OutcomeCleaned = "cleaned";

    /// <summary>清理执行本身抛异常。</summary>
    public const string OutcomeFailed = "failed";

    /// <summary>这条路径的触发名，进 <see cref="MemoryCleanResult.Trigger"/> 与 journal 首行。</summary>
    public const string TriggerToken = "after-game";

    /// <summary>日志前缀：一条事件驱动清理的一生都记这个 event 名。</summary>
    public const string LogEvent = "event=memclean-after-game";

    /// <summary>把本结局铺成一行 <c>key=value</c>；字段顺序稳定（jq / 正则可直接切）。</summary>
    public string Describe()
    {
        var builder = new System.Text.StringBuilder(160);
        builder.Append(LogEvent)
            .Append(" outcome=").Append(Outcome)
            .Append(" trigger=").Append(TriggerToken);

        if (Detail is not null)
        {
            builder.Append(" detail=").Append(Detail);
        }

        if (FullscreenExitedAtUtc is { } exited)
        {
            builder.Append(" fullscreenExitedUtc=").Append(exited.ToString("o", CultureInfo.InvariantCulture));
        }

        if (LastCleanUtc is { } last)
        {
            builder.Append(" lastCleanUtc=").Append(last.ToString("o", CultureInfo.InvariantCulture));
        }

        if (Result is { } result)
        {
            builder.Append(" candidates=").Append(result.CandidateCount.ToString(CultureInfo.InvariantCulture))
                .Append(" trimmed=").Append(result.TrimmedCount.ToString(CultureInfo.InvariantCulture))
                .Append(" scanned=").Append(result.ScannedProcesses.ToString(CultureInfo.InvariantCulture))
                .Append(" releasedMb=").Append(result.ProcessReleasedMb.ToString("0.#", CultureInfo.InvariantCulture))
                .Append(" gameProtected=").Append(result.GameProtected ? "true" : "false")
                .Append(" durationMs=").Append(result.DurationMs.ToString("0", CultureInfo.InvariantCulture));
        }

        return builder.ToString();
    }
}

/// <summary>
/// 事件驱动的「游戏/全屏结束 → 延迟 → 复查 → 清理一次」协调器（用户 2026-11 裁决的落地）。
///
/// <para><b>完整触发逻辑（三段判定，缺一不清）</b></para>
/// <code>
///   ① 观察到「全屏 → 非全屏」的转换
///      ↓ 不立即清理，启动 DelayMinutes（默认 10 分钟）延迟
///   ② 延迟到期 → 重新复查前台
///      ├─ 此刻又处于全屏（用户重新开了游戏）→ 取消本次清理，记日志
///      ├─ 距上次清理 &lt; MinIntervalMinutes（默认 30 分钟）→ 跳过，记原因
///      └─ 都通过 → 执行一次清理（保守档 = 自动档参数）
/// </code>
///
/// <para><b>为什么这条路径**不过** <see cref="MemoryCleanGate"/></b>：门禁的三条件是
/// "CPU 空闲 / 键鼠空闲 5 分钟 / 前台非全屏"，它服务的是"定时或阈值到点了，但现在适合动手吗"。
/// 本路径的时机判据更精确——事件本身就说明"游戏刚退出了"，清理不会卡游戏；
/// 而用户此刻多半正要用电脑，"键鼠空闲 5 分钟"会把刚退游戏的场面全部挡掉，
/// 于是这条路径永远轮不到（正是要修的症状）。所以本类**不引用**门禁的任何 API。</para>
///
/// <para><b>仍受的两道既有保护</b>：① 清理时必须不打扰游戏——由
/// <see cref="MemoryCleanPipeline"/> 的逐步"是否全屏"复查负责（一旦发现游戏，立刻降级为
/// 只回收本进程托管堆），本类不重写那套判定；② 前台全屏判定**只**复用
/// <see cref="ForegroundSample.IsFullscreen"/>（它来自 <c>ForegroundTracker.IsFullscreenWindow</c>），
/// 本文件里没有任何第二处"窗口矩形 vs 显示器矩形"的比较。</para>
///
/// <para><b>线程与节奏</b>：<see cref="Observe"/> 只做状态机（几微秒，可从前台事件线程调用）；
/// 延迟与清理都在线程池上，绝不阻塞事件来源。<see cref="Observe"/> 可被任意线程并发调用。</para>
/// </summary>
public sealed class AfterGameCleanCoordinator : IDisposable
{
    /// <summary>本路径使用的清理档位说明（写进日志，便于事后核对"这次是保守档"）。</summary>
    public const string ConservativeProfileToken = "conservative";

    private readonly object _gate = new();
    private readonly AfterGameCleanSettings _settings;
    private readonly MemoryCleanOptions _cleanOptions;
    private readonly MemoryCleaner _cleaner;
    private readonly MemoryCleanConfigStore? _store;
    private readonly IReadOnlyCollection<int>? _onlyPids;
    private readonly bool _purgeStandby;
    private readonly Func<ForegroundSample> _probe;
    private readonly Func<DateTime> _clock;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly Func<MemoryCleanJournal>? _journalFactory;
    private readonly Action<AfterGameCleanStatus>? _onOutcome;

    // ---- 状态机（全部在 _gate 下读写）----
    private bool? _wasFullscreen;
    private CancellationTokenSource? _pendingCts;
    private DateTime? _pendingSinceUtc;
    private DateTime? _fullscreenExitedUtc;
    private AfterGameCleanStatus? _lastStatus;
    private bool _disposed;

    /// <param name="settings">延迟与最小间隔（默认 10 / 30 分钟）。</param>
    /// <param name="cleanOptions">
    /// 清理参数。<b>必须传保守档</b>（生产传 config.json 里的自动档：thresholdMb=300 / maxProcesses=30）；
    /// 激进档只留给手动路径，本路径绝不能激进。
    /// </param>
    /// <param name="cleaner">清理器；测试注入隔离替身，生产用 <see cref="MemoryCleaner.Default"/>。</param>
    /// <param name="store">
    /// config.json 读写器（<c>lastRunUtc</c> 的**唯一**来源）。事件驱动清理也写它——
    /// "上次清理时间"是全项目共享的运行状态：手动、定时、事件三条路径都算一次真实清理，
    /// 否则 30 分钟最小间隔形同虚设（手动清完 1 分钟后事件路径又来一次）。
    /// </param>
    /// <param name="onlyPids">调试/验收用的 pid 作用域（生产：引擎的 <c>_pidScope</c>）。</param>
    /// <param name="purgeStandby">是否清低优先级 standby（命令值 <c>cmd=5</c>，自动路径的同一开关）。</param>
    /// <param name="foregroundProbe">复查用的前台采样；默认 <see cref="ForegroundProbe.Capture"/>（既有实现）。</param>
    /// <param name="clock">时钟（可注入，测试推进时间用）。</param>
    /// <param name="delay">延迟实现（可注入，测试免等待）。</param>
    /// <param name="journalFactory">会话日志工厂；返回 null 表示这次不写 jsonl。</param>
    /// <param name="onOutcome">每次结局的回调（宿主拿去做 UI 事件）。</param>
    public AfterGameCleanCoordinator(
        AfterGameCleanSettings? settings = null,
        MemoryCleanOptions? cleanOptions = null,
        MemoryCleaner? cleaner = null,
        MemoryCleanConfigStore? store = null,
        IReadOnlyCollection<int>? onlyPids = null,
        bool purgeStandby = false,
        Func<ForegroundSample>? foregroundProbe = null,
        Func<DateTime>? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Func<MemoryCleanJournal>? journalFactory = null,
        Action<AfterGameCleanStatus>? onOutcome = null)
    {
        _settings = (settings ?? AfterGameCleanSettings.Default).Clamped();
        _cleanOptions = (cleanOptions ?? MemoryCleanOptions.Default).Clamped();
        _cleaner = cleaner ?? MemoryCleaner.Default;
        _store = store;
        _onlyPids = onlyPids;
        _purgeStandby = purgeStandby;
        _probe = foregroundProbe ?? ForegroundProbe.Capture;
        _clock = clock ?? (static () => DateTime.UtcNow);
        _delay = delay ?? (static (span, ct) => Task.Delay(span, ct));
        _journalFactory = journalFactory;
        _onOutcome = onOutcome;
    }

    /// <summary>本协调器实际使用的（已钳制的）时间参数。</summary>
    public AfterGameCleanSettings Settings => _settings;

    /// <summary>本协调器实际使用的保守档清理参数。</summary>
    public MemoryCleanOptions CleanOptions => _cleanOptions;

    /// <summary>是否有一次延迟正在计时（UI 可显示"退出游戏后 X 分钟清理"）。</summary>
    public bool IsPending
    {
        get { lock (_gate) { return _pendingCts is not null; } }
    }

    /// <summary>本次延迟的起点（检测到"全屏 → 非全屏"的时刻）。</summary>
    public DateTime? PendingSinceUtc
    {
        get { lock (_gate) { return _pendingSinceUtc; } }
    }

    /// <summary>最近一次结局。</summary>
    public AfterGameCleanStatus? LastStatus
    {
        get { lock (_gate) { return _lastStatus; } }
    }

    // ------------------------------------------------------------------
    // ① 事件检测（前台事件线程调用，必须快速返回）
    // ------------------------------------------------------------------

    /// <summary>
    /// 喂一个前台样本。只认「全屏 → 非全屏」这一种转换；其余一律不动作
    /// （尤其是"非全屏 → 非全屏"，它是常态，绝不能触发延迟）。
    /// <para>
    /// <paramref name="sample"/> 的 <c>FullscreenKnown=false</c>（前台状态未知）时不改变状态机：
    /// 未知既不是"全屏"也不是"非全屏"，拿它去判转换只会造出假转换。
    /// </para>
    /// </summary>
    public void Observe(ForegroundSample sample)
    {
        if (!sample.FullscreenKnown)
        {
            return;
        }

        var armDelay = false;
        var cancelPending = false;
        var alreadyPending = false;
        var now = _clock();

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var previous = _wasFullscreen;
            _wasFullscreen = sample.IsFullscreen;

            if (sample.IsFullscreen)
            {
                // 又进全屏（用户重新开了游戏）：延迟中的那次作废。
                cancelPending = _pendingCts is not null;
            }
            else if (previous == true)
            {
                if (_pendingCts is null)
                {
                    armDelay = true;
                }
                else
                {
                    // 延迟期间又切了一次"全屏 → 非全屏"：**不重置**延迟。
                    // 重置会让"来回切全屏"（看视频、切窗口）把这次清理无限推迟——恰恰是用户最不想要的。
                    alreadyPending = true;
                }
            }
        }

        if (cancelPending)
        {
            CancelPending("stage=observe");
            return;
        }

        if (armDelay)
        {
            BeginDelay(now);
            return;
        }

        if (alreadyPending)
        {
            Publish(new AfterGameCleanStatus(
                AfterGameCleanStatus.OutcomeDelayPending,
                Detail: "delayMinutes=" + _settings.DelayMinutes.ToString(CultureInfo.InvariantCulture),
                ObservedAtUtc: now,
                FullscreenExitedAtUtc: FullscreenExitedUtc(),
                LastCleanUtc: ResolveLastCleanUtc(),
                Result: null));
        }
    }

    // ------------------------------------------------------------------
    // ② 延迟
    // ------------------------------------------------------------------

    private void BeginDelay(DateTime now)
    {
        CancellationTokenSource cts;
        lock (_gate)
        {
            if (_disposed || _pendingCts is not null)
            {
                return;
            }

            cts = new CancellationTokenSource();
            _pendingCts = cts;
            _pendingSinceUtc = now;
            _fullscreenExitedUtc = now;
        }

        // 先记"已排定"，再计时：万一下面抛了，日志里也留着"本来打算 10 分钟后复查"。
        Publish(new AfterGameCleanStatus(
            AfterGameCleanStatus.OutcomeDelayArmed,
            Detail: string.Format(
                CultureInfo.InvariantCulture,
                "delayMinutes={0} minIntervalMinutes={1} profile={2}",
                _settings.DelayMinutes,
                _settings.MinIntervalMinutes,
                ConservativeProfileToken),
            ObservedAtUtc: now,
            FullscreenExitedAtUtc: now,
            LastCleanUtc: ResolveLastCleanUtc(),
            Result: null));

        var delay = TimeSpan.FromMinutes(_settings.DelayMinutes);

        // 丢给线程池：前台事件线程（tracker 的 worker）绝不能在这里等 10 分钟，
        // 也不能因为"注入的 delay 同步完成"而在它上面跑一次完整清理。
        _ = Task.Run(async () =>
        {
            try
            {
                await RunDelayedAsync(delay, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Publish(new AfterGameCleanStatus(
                    AfterGameCleanStatus.OutcomeFailed,
                    Detail: "delay-path-threw:" + ex.GetType().Name,
                    ObservedAtUtc: _clock(),
                    FullscreenExitedAtUtc: FullscreenExitedUtc(),
                    LastCleanUtc: ResolveLastCleanUtc(),
                    Result: null));
            }
        });
    }

    private async Task RunDelayedAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        try
        {
            await _delay(delay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return; // 取消（又进全屏 / 引擎停止）——CancelPending 已经记过结局。
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return;
        }

        await RecheckAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>因"又处于全屏"或"引擎停止"取消本次延迟。没有在途延迟时什么都不做（不刷日志）。</summary>
    private void CancelPending(string detail)
    {
        CancellationTokenSource? cts;
        DateTime? exitedAt;
        DateTime? since;

        lock (_gate)
        {
            cts = _pendingCts;
            _pendingCts = null;
            since = _pendingSinceUtc;
            _pendingSinceUtc = null;
            exitedAt = _fullscreenExitedUtc;
        }

        if (cts is null)
        {
            return;
        }

        TryCancel(cts);

        Publish(new AfterGameCleanStatus(
            AfterGameCleanStatus.OutcomeCancelledFullscreen,
            Detail: detail + " pendingSinceUtc=" + (since?.ToString("o", CultureInfo.InvariantCulture) ?? "-"),
            ObservedAtUtc: _clock(),
            FullscreenExitedAtUtc: exitedAt,
            LastCleanUtc: ResolveLastCleanUtc(),
            Result: null));
    }

    // ------------------------------------------------------------------
    // ③ 复查 + 清理
    // ------------------------------------------------------------------

    /// <summary>
    /// 到期复查（也是延迟到期后实际被调用的入口；测试可直接调用它跳过等待）。
    /// 三段判定按用户在意的顺序：先"是不是又在玩游戏"，再"是不是刚清过"，最后才动手。
    /// </summary>
    /// <returns>真的执行了清理时返回结果；被拦下时返回 null（原因在 <see cref="LastStatus"/>）。</returns>
    public async Task<MemoryCleanResult?> RecheckAsync(CancellationToken cancellationToken = default)
    {
        CancellationTokenSource? pending;
        DateTime? exitedAt;
        var now = _clock();

        lock (_gate)
        {
            if (_disposed)
            {
                return null;
            }

            pending = _pendingCts;
            _pendingCts = null;
            _pendingSinceUtc = null;
            exitedAt = _fullscreenExitedUtc;
        }

        // 本次延迟的取消源用完了就释放（它只服务那一次等待）。
        if (pending is not null)
        {
            TryDispose(pending);
        }

        // ---- 复查一：此刻是不是又全屏了 ----
        var probe = CaptureForeground();
        if (!probe.Ok || !probe.FullscreenKnown)
        {
            Publish(new AfterGameCleanStatus(
                AfterGameCleanStatus.OutcomeForegroundUnknown,
                Detail: "stage=recheck probe=" + probe.Detail,
                ObservedAtUtc: now,
                FullscreenExitedAtUtc: exitedAt,
                LastCleanUtc: ResolveLastCleanUtc(),
                Result: null));
            return null;
        }

        if (probe.IsFullscreen)
        {
            Publish(new AfterGameCleanStatus(
                AfterGameCleanStatus.OutcomeCancelledFullscreen,
                Detail: "stage=recheck pid=" + (probe.Pid?.ToString(CultureInfo.InvariantCulture) ?? "?"),
                ObservedAtUtc: now,
                FullscreenExitedAtUtc: exitedAt,
                LastCleanUtc: ResolveLastCleanUtc(),
                Result: null));
            return null;
        }

        // ---- 复查二：距上次清理够不够久 ----
        var lastClean = ResolveLastCleanUtc();
        var minInterval = TimeSpan.FromMinutes(_settings.MinIntervalMinutes);
        if (lastClean is { } last)
        {
            var since = now - last;
            if (since < minInterval)
            {
                var remaining = minInterval - since;
                Publish(new AfterGameCleanStatus(
                    AfterGameCleanStatus.OutcomeSkippedMinInterval,
                    Detail: string.Format(
                        CultureInfo.InvariantCulture,
                        "sinceLastCleanMinutes={0:0.0} remainingMinutes={1:0.0} minIntervalMinutes={2}",
                        since.TotalMinutes,
                        remaining.TotalMinutes,
                        _settings.MinIntervalMinutes),
                    ObservedAtUtc: now,
                    FullscreenExitedAtUtc: exitedAt,
                    LastCleanUtc: last,
                    Result: null));
                return null;
            }
        }

        // ---- 都通过：执行一次清理（保守档） ----
        MemoryCleanResult result;
        try
        {
            result = await RunCleanAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Publish(new AfterGameCleanStatus(
                AfterGameCleanStatus.OutcomeFailed,
                Detail: "clean-threw:" + ex.GetType().Name,
                ObservedAtUtc: now,
                FullscreenExitedAtUtc: exitedAt,
                LastCleanUtc: lastClean,
                Result: null));
            return null;
        }

        // 只有真实执行才推进"上次清理时间"（dry-run 不写）。
        if (!result.DryRun)
        {
            SaveLastCleanUtc(now);
        }

        Publish(new AfterGameCleanStatus(
            AfterGameCleanStatus.OutcomeCleaned,
            Detail: "profile=" + ConservativeProfileToken
                    + " delayMinutes=" + _settings.DelayMinutes.ToString(CultureInfo.InvariantCulture)
                    + " gate=skipped(by-design)",
            ObservedAtUtc: now,
            FullscreenExitedAtUtc: exitedAt,
            LastCleanUtc: lastClean,
            Result: result));

        return result;
    }

    /// <summary>
    /// 真跑一轮清理。参数一律取自保守档（<see cref="CleanOptions"/>）。
    ///
    /// <para>
    /// 只放宽 <c>requireUserIdle: false</c> 这一项——它约束的是"用户正在用电脑就别自己动手"，
    /// 而用户刚退出游戏、多半马上要用电脑，正是这条路径存在的意义。
    /// <b>不调 <see cref="MemoryCleanGate"/></b>：CPU/键鼠/全屏三条件在这里全都不适用（见类型注释）。
    /// </para>
    ///
    /// <para>游戏保护照旧生效：不传 <c>gamePresent</c>，由流水线使用既有默认实现，
    /// 每一步执行前重新检查全屏，一旦是就降级为只回收本进程托管堆。</para>
    /// </summary>
    private Task<MemoryCleanResult> RunCleanAsync(CancellationToken cancellationToken) => Task.Run(
        () =>
        {
            MemoryCleanJournal? journal = null;
            if (_journalFactory is not null)
            {
                try
                {
                    journal = _journalFactory();
                }
                catch (Exception ex)
                {
                    Log.Warn("event=memclean-after-game-journal-failed ex=" + Log.Flatten(ex));
                }
            }

            try
            {
                var result = _cleaner.Clean(
                    options: _cleanOptions,
                    dryRun: false,
                    journal: journal,
                    requestStandbyPurge: _purgeStandby,
                    onlyPids: _onlyPids,
                    requireUserIdle: false,
                    cancellationToken: cancellationToken);

                return result with { Trigger = AfterGameCleanStatus.TriggerToken };
            }
            finally
            {
                if (journal is { IsClosed: false })
                {
                    journal.Close("completed");
                }
            }
        },
        cancellationToken);

    // ------------------------------------------------------------------
    // 读取 / 记录
    // ------------------------------------------------------------------

    private ForegroundSample CaptureForeground()
    {
        try
        {
            return _probe();
        }
        catch (Exception ex)
        {
            return ForegroundSample.None("probe-threw:" + ex.GetType().Name);
        }
    }

    /// <summary>"上次真实清理"的唯一真相：config.json 的 <c>lastRunUtc</c>。读失败按"没有记录"处理。</summary>
    private DateTime? ResolveLastCleanUtc()
    {
        if (_store is null)
        {
            return null;
        }

        try
        {
            return _store.Load().LastRunUtc;
        }
        catch (Exception ex)
        {
            Log.Warn("event=memclean-after-game-lastrun-read-failed ex=" + Log.Flatten(ex));
            return null;
        }
    }

    private void SaveLastCleanUtc(DateTime now)
    {
        if (_store is null)
        {
            return;
        }

        try
        {
            _store.SaveLastRunUtc(now);
        }
        catch (Exception ex)
        {
            // 写不进去不该把一次已经完成的清理变成失败：日志留痕即可。
            Log.Warn("event=memclean-after-game-lastrun-save-failed ex=" + Log.Flatten(ex));
        }
    }

    private DateTime? FullscreenExitedUtc()
    {
        lock (_gate)
        {
            return _fullscreenExitedUtc;
        }
    }

    /// <summary>落一条日志 + 记状态 + 回调宿主。日志失败绝不外抛（它只是可观测性）。</summary>
    private void Publish(AfterGameCleanStatus status)
    {
        lock (_gate)
        {
            _lastStatus = status;
        }

        try
        {
            if (Log.IsEnabled(LogLevel.Info))
            {
                Log.Info(status.Describe());
            }
        }
        catch (Exception)
        {
            // 记日志失败不影响清理结论。
        }

        try
        {
            _onOutcome?.Invoke(status);
        }
        catch (Exception)
        {
            // 宿主回调抛异常不能反噬清理线程。
        }
    }

    private static void TryCancel(CancellationTokenSource cts)
    {
        try
        {
            cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已经释放：本来就是要它停，忽略。
        }
    }

    private static void TryDispose(CancellationTokenSource cts)
    {
        try
        {
            cts.Dispose();
        }
        catch (Exception)
        {
            // 释放失败无关紧要。
        }
    }

    /// <summary>停止监听：取消在途延迟、释放令牌源。之后的 <see cref="Observe"/> 一律空转。</summary>
    public void Dispose()
    {
        CancellationTokenSource? pending;
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            pending = _pendingCts;
            _pendingCts = null;
            _pendingSinceUtc = null;
        }

        if (pending is not null)
        {
            TryCancel(pending);
            TryDispose(pending);
        }
    }
}
