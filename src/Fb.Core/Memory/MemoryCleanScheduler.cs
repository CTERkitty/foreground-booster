namespace Fb.Core;

/// <summary>一次"该不该清理"的判定结果。</summary>
public readonly record struct MemoryCleanDecision(
    bool ShouldRun,
    string? Trigger,
    string? BlockedReason,
    TimeSpan? CooldownRemaining)
{
    /// <summary>被挡下的原因 token，直接对应 jsonl 里的 <c>skipped:&lt;reason&gt;</c>。</summary>
    public string? SkipToken => BlockedReason is null ? null : "skipped:" + BlockedReason;

    public static MemoryCleanDecision Run(string trigger) => new(true, trigger, null, null);

    public static MemoryCleanDecision Blocked(string reason, TimeSpan? cooldownRemaining = null) =>
        new(false, null, reason, cooldownRemaining);
}

/// <summary>
/// 触发决策：阈值触发（PLAN §9.4 阈值 85%，范围 60–95）+ 定时触发（默认关闭，10–240 分钟），
/// 两者都必须让路给**固定 30 分钟冷却期**。
///
/// <para>
/// <b>为什么冷却期是硬编码常量而不是配置项</b>（任务书要求，这里留下理由）：
/// 冷却期的唯一职责是"防止把清理做成一个可以每 10 秒跑一次的按钮"。
/// 一旦它可配置，它就一定会被调到 0 或 1 分钟——因为调低它能让"释放量"这个数字变大，
/// 而代价（页面被换出后立刻重读、系统抖动）要几秒后才会由用户感受到。
/// 换言之：<b>这是那种"用户会自己关掉自己的刹车"的参数，所以不给开关</b>。
/// 它既不在 <see cref="MemoryCleanOptions"/> 里，也不在 config.json 里，
/// 连命令行都没有对应参数——三种输入源都不给它入口。
/// </para>
///
/// <para>
/// 另一种触发也不绕过它：<c>IntervalMinutes</c> 打开后，仍然受 30 分钟冷却约束，
/// 所以把间隔设成 10 分钟也不会真的每 10 分钟清一次（最密 30 分钟一次），
/// 并存时会被记为 <c>skipped:cooling</c>。
/// </para>
/// </summary>
public sealed class MemoryCleanScheduler
{
    /// <summary>固定冷却期（分钟）。**不可配置**，见类型注释。</summary>
    public const int CooldownMinutes = 30;

    /// <summary>固定冷却期。</summary>
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(CooldownMinutes);

    public const string CoolingReason = "cooling";
    public const string NotDueReason = "not-due";
    public const string ThresholdTrigger = "threshold";
    public const string IntervalTrigger = "interval";

    // ---- T9：固定 60 分钟节奏 + 空闲门禁 ----

    /// <summary>
    /// T9 定时门的固定节奏（分钟）：**60，不可配置**。
    /// 理由与冷却期同源——节奏可调就等于给了"让它更频繁地清一次"的开关，
    /// 而清理的收益（释放量）立刻可见、代价（游戏卡顿）要几秒后才被感受到。
    /// 想更频繁应当去调阈值触发，而不是把定时门调密。
    /// </summary>
    public const int ScheduledIntervalMinutes = 60;

    /// <summary>固定节奏（60 分钟）。</summary>
    public static readonly TimeSpan ScheduledInterval = TimeSpan.FromMinutes(ScheduledIntervalMinutes);

    /// <summary>定时门的触发名。<c>requireUserIdle</c> 在这条路径上恒为 true。</summary>
    public const string ScheduledTrigger = "scheduled";

    /// <summary>被挡下（门禁或冷却）时的 <c>trigger</c> 值，与 <see cref="RunIfDue"/> 保持一致。</summary>
    public const string BlockedTrigger = "blocked";

    private readonly MemoryCleaner _cleaner;
    private readonly MemoryCleanConfigStore? _store;
    private readonly Func<DateTime> _clock;
    private readonly string? _gateDirectory;

    public MemoryCleanScheduler(
        MemoryCleanOptions? options = null,
        MemoryCleanConfigStore? store = null,
        MemoryCleaner? cleaner = null,
        Func<DateTime>? clock = null,
        DateTime? lastRunUtc = null,
        string? gateDirectory = null)
    {
        Options = (options ?? MemoryCleanOptions.Default).Clamped();
        _store = store;
        _cleaner = cleaner ?? MemoryCleaner.Default;
        _clock = clock ?? (static () => DateTime.UtcNow);
        LastRunUtc = lastRunUtc ?? store?.Load().LastRunUtc;
        _gateDirectory = gateDirectory;
    }

    /// <summary>本调度器使用的（已钳制的）参数。</summary>
    public MemoryCleanOptions Options { get; }

    /// <summary>上次**真实**清理的 UTC 时间（来自 config.json 的 <c>lastRunUtc</c>）。</summary>
    public DateTime? LastRunUtc { get; private set; }

    /// <summary>纯判定，不产生任何副作用（便于测试与 dry-run 预览）。</summary>
    public MemoryCleanDecision Evaluate(MemoryStatus sample, DateTime nowUtc)
    {
        if (LastRunUtc is { } lastRun)
        {
            var since = nowUtc - lastRun;
            if (since < Cooldown)
            {
                return MemoryCleanDecision.Blocked(CoolingReason, Cooldown - since);
            }
        }

        if (sample.Ok && sample.LoadPercent >= Options.ThresholdPercent)
        {
            return MemoryCleanDecision.Run(ThresholdTrigger);
        }

        if (Options.IntervalMinutes > 0)
        {
            if (LastRunUtc is not { } previous || nowUtc - previous >= TimeSpan.FromMinutes(Options.IntervalMinutes))
            {
                return MemoryCleanDecision.Run(IntervalTrigger);
            }
        }

        return MemoryCleanDecision.Blocked(NotDueReason);
    }

    /// <summary>
    /// 判定 + 执行。被冷却挡住时**不枚举进程**（省一次 300+ 进程的开销），
    /// 返回一个 <see cref="MemoryCleanResult.BlockedBy"/> 已设置的空结果。
    /// 只有真实执行（非 dry-run）才会推进 <c>lastRunUtc</c>。
    /// <para>
    /// <paramref name="requireUserIdle"/> 透传给 <see cref="MemoryCleaner.Clean"/>：
    /// 定时/阈值这类自动触发保持 <c>true</c>，手动触发由调用方传 <c>false</c>。
    /// </para>
    /// <para>
    /// <paramref name="profile"/>（M6）同样透传：CLI 的**手动**路径传
    /// <see cref="MemoryCleanProfile.Aggressive"/>（清全部待命页 + 不设候选上限），
    /// 默认值恒为 <see cref="MemoryCleanProfile.Conservative"/>，所以其它调用方不受影响。
    /// <b><see cref="RunScheduledAsync"/> 那条自动路径不透传它</b>——它只用保守档。
    /// </para>
    /// </summary>
    public MemoryCleanResult RunIfDue(
        bool dryRun = false,
        bool requestStandbyPurge = false,
        IStandbyPurger? purger = null,
        IReadOnlyCollection<int>? onlyPids = null,
        bool requireUserIdle = true,
        MemoryCleanProfile profile = MemoryCleanProfile.Conservative)
    {
        var now = _clock();
        var before = MemoryStatus.Sample();
        var decision = Evaluate(before, now);

        if (!decision.ShouldRun)
        {
            return new MemoryCleanResult
            {
                DryRun = dryRun,
                Trigger = "blocked",
                StartedAtUtc = now,
                FinishedAtUtc = now,
                Before = before,
                After = before,
                BlockedBy = decision.BlockedReason,
                Standby = StandbyPurgeResult.NotRequested(),
                LastBlockedSkipToken = decision.SkipToken,
                CooldownRemainingSeconds = decision.CooldownRemaining?.TotalSeconds,
            };
        }

        var result = _cleaner.Clean(
            Options,
            dryRun,
            journal: null,
            requestStandbyPurge: requestStandbyPurge,
            purger: purger,
            onlyPids: onlyPids,
            requireUserIdle: requireUserIdle,
            profile: profile) with
        {
            Trigger = decision.Trigger ?? "cli",
        };

        if (!dryRun)
        {
            LastRunUtc = now;
            _store?.Save(Options, now);
        }

        return result;
    }

    /// <summary>
    /// T9 定时门：**先过空闲门禁，通过才清理**（顺序固定：门禁 → 冷却 → 清理）。
    ///
    /// <para>为什么门禁在冷却之前：冷却期的语义是"距上次真实清理不足 30 分钟就别再清"，
    /// 而门禁的语义是"现在这台机器不是在玩/不是在忙"。先判门禁有两点好处：
    /// ① 被门禁挡下的轮次**不消耗**冷却期（<see cref="LastRunUtc"/> 不动），
    /// 于是"跳过一次"不会连带吃掉下一个 30 分钟窗口；
    /// ② 日志里先出现的总是门禁实测值，排障时一眼就能看出"是忙还是被冷却挡的"。</para>
    ///
    /// <para>另外两类"不消耗"的东西：<b>不顺延</b>。被挡下的轮次不会把下一次提前或延后半小时，
    /// 下一轮仍然在 <see cref="ScheduledIntervalMinutes"/> 分钟后到来（节奏由
    /// <see cref="MemoryCleanScheduleLoop"/> 负责，见那里的说明）。</para>
    /// </summary>
    /// <param name="gate">已经算好的门禁结果；传 null 则现场评估一次（内部会把 CPU 双采样丢给线程池）。</param>
    /// <param name="journal">
    /// 清理会话日志；传 null（默认）则定时这条路线只写 mem-clean-gate 记录、不写 op=mem-clean 会话。
    /// 由 GUI 宿主传进来，好让「清理历史」那一栏和 T7 时期一样能看到自动清理的条目。
    /// </param>
    public async Task<MemoryCleanResult> RunScheduledAsync(
        bool dryRun = false,
        bool requestStandbyPurge = false,
        IStandbyPurger? purger = null,
        MemoryCleanJournal? journal = null,
        IReadOnlyCollection<int>? onlyPids = null,
        MemoryCleanGateResult? gate = null,
        Func<ForegroundSample>? foregroundProbe = null,
        Func<IdleSample>? idleProbe = null,
        Func<int, CpuIdleSample>? cpuProbe = null,
        int cpuSampleMs = CpuIdleProbe.DefaultSampleMs,
        CancellationToken cancellationToken = default)
    {
        var now = _clock();

        gate ??= await MemoryCleanGate
            .EvaluateAsync(Options, foregroundProbe, idleProbe, cpuProbe, cpuSampleMs, cancellationToken)
            .ConfigureAwait(false);

        if (Log.IsEnabled(LogLevel.Info))
        {
            Log.Info("event=mem-clean-gate " + gate.Describe()
                     + " dryRun=" + (dryRun ? "true" : "false")
                     + " cpuSampleMs=" + gate.CpuSampleMs
                     + " failures=" + gate.FailuresText);
        }

        var gateJournalPath = MemoryCleanJournal.RecordGateBestEffort(gate, directory: _gateDirectory, dryRun: dryRun);

        MemoryCleanDecision decision;
        if (!gate.Decision)
        {
            decision = MemoryCleanDecision.Blocked(gate.Reason);
        }
        else if (LastRunUtc is { } lastRun && now - lastRun < Cooldown)
        {
            decision = MemoryCleanDecision.Blocked(CoolingReason, Cooldown - (now - lastRun));
        }
        else
        {
            decision = MemoryCleanDecision.Run(ScheduledTrigger);
        }

        if (!decision.ShouldRun)
        {
            // dry-run 无副作用：仍然枚举一次候选，好回答"假如通过会清谁"；真实运行则不动任何进程。
            MemoryCleanResult blocked = dryRun
                ? _cleaner.Clean(
                        Options,
                        dryRun: true,
                        journal: null,
                        requestStandbyPurge: false,
                        purger: null,
                        snapshots: null,
                        onlyPids: onlyPids,
                        requireUserIdle: true)
                    with
                    {
                        Trigger = BlockedTrigger,
                        BlockedBy = decision.BlockedReason,
                        LastBlockedSkipToken = decision.SkipToken,
                        CooldownRemainingSeconds = decision.CooldownRemaining?.TotalSeconds,
                        Gate = gate,
                    }
                : BlockedResult(now, decision, gate);

            if (Log.IsEnabled(LogLevel.Info))
            {
                // 门禁实测值已由上面的 event=mem-clean-gate 回显过，这里只补"被挡下"的结论。
                Log.Info("event=mem-clean-scheduled-skipped skipToken=" + decision.SkipToken
                         + " gateJournal=" + (gateJournalPath ?? "none"));
            }

            // 关键：被挡下的轮次**不写** lastRunUtc —— 冷却期不因"跳过"而被消耗。
            return blocked;
        }

        var result = _cleaner.Clean(
            Options,
            dryRun,
            journal: journal,
            requestStandbyPurge: requestStandbyPurge,
            purger: purger,
            onlyPids: onlyPids,
            requireUserIdle: true) with
        {
            Trigger = dryRun ? "dry-run" : ScheduledTrigger,
            Gate = gate,
        };

        if (!dryRun)
        {
            LastRunUtc = now;
            _store?.Save(Options, now);
        }

        if (Log.IsEnabled(LogLevel.Info))
        {
            // 门禁实测值已由上面的 event=mem-clean-gate 回显过，这里只报执行结果。
            Log.Info("event=mem-clean-scheduled dryRun=" + (dryRun ? "true" : "false")
                     + " candidates=" + result.CandidateCount
                     + " trimmed=" + result.TrimmedCount
                     + " scanned=" + result.ScannedProcesses
                     + " releasedMb=" + result.ProcessReleasedMb);
        }

        return result;
    }

    private MemoryCleanResult BlockedResult(DateTime now, MemoryCleanDecision decision, MemoryCleanGateResult gate)
    {
        var before = MemoryStatus.Sample();
        return new MemoryCleanResult
        {
            DryRun = false,
            Trigger = BlockedTrigger,
            StartedAtUtc = now,
            FinishedAtUtc = now,
            Before = before,
            After = before,
            BlockedBy = decision.BlockedReason,
            Standby = StandbyPurgeResult.NotRequested(),
            LastBlockedSkipToken = decision.SkipToken,
            CooldownRemainingSeconds = decision.CooldownRemaining?.TotalSeconds,
            Gate = gate,
        };
    }
}

/// <summary>
/// T9 固定节奏（<see cref="MemoryCleanScheduler.ScheduledIntervalMinutes"/> 分钟）的定时门循环。
///
/// <para>
/// <b>它只做节奏，不做判定</b>：每一轮到点就调一次
/// <see cref="MemoryCleanScheduler.RunScheduledAsync"/>，由那里过门禁、过冷却、决定清理与否。
/// 门禁/冷却挡下的轮次**不影响节奏**——下一轮仍然按"本轮开始时间 + 60 分钟"到来（不顺延），
/// 所以一整天下来节拍是稳定的，不会因为连续被挡而漂移。
/// </para>
///
/// <para>
/// <b>为什么不直接用 <c>PeriodicTimer</c></b>：宿主（WPF 的 <c>EngineHost</c>）需要能在启动时立刻对齐
/// 到"下一个整点"，并且测试里要能不睡 60 分钟就把循环跑几轮。所以等待函数是**可注入**的
/// （<paramref name="delay"/>），默认才是 <c>Task.Delay</c>。
/// </para>
/// </summary>
public sealed class MemoryCleanScheduleLoop
{
    private readonly MemoryCleanScheduler _scheduler;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    public MemoryCleanScheduleLoop(
        MemoryCleanScheduler scheduler,
        Func<TimeSpan, CancellationToken, Task>? delay = null)
    {
        _scheduler = scheduler ?? throw new ArgumentNullException(nameof(scheduler));
        _delay = delay ?? (static (span, ct) => Task.Delay(span, ct));
    }

    /// <summary>本循环的节拍（恒为 <see cref="MemoryCleanScheduler.ScheduledInterval"/>）。</summary>
    public static TimeSpan Interval => MemoryCleanScheduler.ScheduledInterval;

    /// <summary>
    /// 跑 N 轮就返回（<paramref name="maxRounds"/> 为 null 表示直到取消）。
    /// 每轮的结果通过 <paramref name="onResult"/> 回给宿主（宿主拿去更新 UI / 写日志），
    /// 为 null 时只跑不看。异常不吞：门禁与清理内部都已 fail-closed，到这里还抛的就是真的 bug。
    /// </summary>
    public async Task RunAsync(
        Func<MemoryCleanResult, Task>? onResult = null,
        int? maxRounds = null,
        CancellationToken cancellationToken = default)
    {
        var round = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            var startedUtc = DateTime.UtcNow;

            var result = await _scheduler
                .RunScheduledAsync(dryRun: false, cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            round++;

            if (onResult is not null)
            {
                await onResult(result).ConfigureAwait(false);
            }

            if (maxRounds is { } limit && round >= limit)
            {
                return;
            }

            // 按"本轮开始时间 + 一个周期"对齐，而不是"本轮结束后再等一个周期"：
            // 后者会让每一轮的耗时累积成漂移，一天下来会偏离一个小时以上。
            var wait = startedUtc + Interval - DateTime.UtcNow;
            if (wait <= TimeSpan.Zero)
            {
                continue;
            }

            await _delay(wait, cancellationToken).ConfigureAwait(false);
        }
    }
}
