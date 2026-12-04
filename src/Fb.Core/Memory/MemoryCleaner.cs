using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>
/// T7 的清理引擎。三件事分开：
/// <list type="number">
///   <item><b>筛</b>：<see cref="SelectCandidates"/> 是**唯一**的候选入口。任何别的代码都不许
///   自己判断"这个进程能不能剪"，否则白名单/前台/session0 的判定迟早会分叉。</item>
///   <item><b>剪</b>：<see cref="Clean"/> 逐个 try/catch，一个失败绝不中断整轮（任务书硬要求）。</item>
///   <item><b>记</b>：真实修剪前先把意图写进 jsonl 并落盘（复用 T4 的 <see cref="MemoryCleanJournal"/>）。</item>
/// </list>
///
/// <para>
/// <b>前台与白名单不重写</b>：前台判定走 <see cref="ForegroundTracker.PollNow"/>（T3 的同一份实现，
/// 只是用完就 Dispose，不长期持有线程/Hook）；白名单走 <see cref="ProcessClassifier"/> 在枚举阶段
/// 已经算好的 <see cref="ProcessSnapshot.Classification"/>（T2 的同一份实现）。本类只做**组合**。
/// </para>
///
/// <para>
/// <b>修剪为什么调 <see cref="IProcessControl.TrimWorkingSet"/></b>：那个方法已经做了
/// "Open(PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION) → 校验 creation FILETIME →
/// SetProcessWorkingSetSizeEx(-1, -1, 0)"，并在 flags=0 被拒时按文档用 SIZE_QUOTA_EXCEEDED 重试一次。
/// 它等价于 EmptyWorkingSet，且额外挡住了 PID 复用。重写一遍只会丢掉这层校验。
/// </para>
///
/// <para>
/// <b>M8（2026-11）给激进档加了一条全局命令，逐进程那条路一条都没删</b>：手动激进档下，
/// <see cref="ExecuteWorkingSets"/> 会**先**调 <c>NtSetSystemInformation(80, cmd=2)</c>
/// 清空所有进程的工作集（力度、覆盖面都在那里，理由与代价写在
/// <see cref="MemoryNativeMethods.MemoryEmptyWorkingSets"/>），**再**照常逐个修剪。
/// 逐进程那一遍不是多余的：它带 PID 复用校验、尊重全部安全筛选、逐进程记账
/// （<c>released</c> 口径、jsonl、UI 列表都靠它），并且是保守档与 <c>--only-pid</c> 收窄时的**唯一**路径。
/// </para>
/// </summary>
public sealed partial class MemoryCleaner
{
    /// <summary>PROCESS_QUERY_INFORMATION：psapi 的 GetProcessMemoryInfo 在部分构建上要求它。</summary>
    private const uint ProcessQueryInformation = 0x0400;

    /// <summary>无状态，可共享（内部的 <see cref="IProcessControl"/> 也是无状态单例）。</summary>
    public static readonly MemoryCleaner Default = new();

    private readonly IProcessControl _control;
    private readonly Func<int, WorkingSetSample> _readWorkingSet;
    private readonly Func<ForegroundSample> _probeForeground;
    private readonly Func<IdleSample> _probeIdle;
    private readonly IMemoryStepNative? _stepNative;
    private readonly Func<WorkingSetTotalSample> _probeTotalWorkingSet;

    /// <summary>
    /// 生产路径用默认值即可。四个注入参数存在的唯一理由是**可测**：
    /// 候选筛选的正确性不该依赖"测试机上恰好有个 dwm"或"用户此刻恰好在打字"，
    /// 而流水线的系统级动作更不该在测试里被真的执行一次。
    /// </summary>
    /// <param name="stepNative">
    /// 步骤执行器。**测试必须传**：默认实现会真的调 <c>NtSetSystemInformation</c> /
    /// <c>SetSystemFileCacheSize</c>，不该因为"跑一次测试"而在开发机上动内核状态。
    /// </param>
    /// <param name="totalWorkingSetReader">
    /// 全机工作集之和的采样器（M8b），只给"全局清空工作集"那一步记账用
    /// （见 <see cref="MemoryCleaner.TotalWorkingSet"/> 的说明）。
    /// 默认走真实枚举；测试注入固定读数，否则断言就只能依赖测试机上此刻的真实内存占用。
    /// <b>它追加在参数表末尾，刻意不动任何既有参数的位置</b>：既有调用点一个字都不用改。
    /// </param>
    public MemoryCleaner(
        IProcessControl? control = null,
        Func<int, WorkingSetSample>? workingSetReader = null,
        Func<ForegroundSample>? foregroundProbe = null,
        Func<IdleSample>? idleProbe = null,
        IMemoryStepNative? stepNative = null,
        Func<WorkingSetTotalSample>? totalWorkingSetReader = null)
    {
        _control = control ?? ProcessControl.Default;
        _readWorkingSet = workingSetReader ?? (pid => TryReadWorkingSet(pid, out var bytes, out var reason)
            ? new WorkingSetSample(true, bytes, null)
            : new WorkingSetSample(false, 0, reason));
        _probeForeground = foregroundProbe ?? ForegroundProbe.Capture;
        _probeIdle = idleProbe ?? UserIdleProbe.Capture;
        _stepNative = stepNative;
        _probeTotalWorkingSet = totalWorkingSetReader ?? ReadTotalWorkingSets;
    }

    // ------------------------------------------------------------------
    // 一、筛
    // ------------------------------------------------------------------

    /// <summary>
    /// 唯一候选入口：枚举当前进程表并按 PLAN §9.4 全部条件筛选。
    /// <paramref name="snapshots"/> 只给测试注入用（生产路径永远走枚举）。
    /// <para>
    /// <paramref name="requireUserIdle"/> 只在**触发来源**上分叉：手动触发（用户点了「立即清理」
    /// 或显式跑 CLI）时用户在表达意图，传 <c>false</c>；自动触发（定时/阈值）传 <c>true</c>，
    /// 用户正在用电脑就不动手。其余筛选条件（self/session0/critical/foreground/白名单/
    /// no-identity/unreadable）不受它影响，一个都不放宽。
    /// </para>
    /// <para>
    /// <paramref name="profile"/> 决定**力度**（M6），它只影响两件事：
    /// </para>
    /// <list type="number">
    ///   <item><b>工作集门槛</b>：保守档用 <see cref="MemoryCleanOptions.ThresholdMb"/>（默认 300MB），
    ///   激进档用 <see cref="MemoryCleanProfiles.AggressiveThresholdMb"/>（1MB ≈ 不设门槛）。
    ///   注意激进档**刻意绕过 <see cref="MemoryCleanOptions.Clamped"/> 的下限**（50MB）——
    ///   那个下限是给配置输入源用的，不是给"档位常量"用的。</item>
    ///   <item><b>进程数上限</b>：保守档用 <see cref="MemoryCleanOptions.MaxProcesses"/>（默认 30），
    ///   激进档不设上限（按工作集降序清完所有候选）。</item>
    /// </list>
    /// <para>
    /// <b>安全保护一条都不受 <paramref name="profile"/> 影响</b>：self / session0 / critical /
    /// foreground / foreground-host / 白名单（<see cref="ProcessClassification"/> 非 Normal 一律不动）/
    /// no-identity / unreadable / <paramref name="onlyPids"/> 作用域，全部照旧生效。
    /// "要激进"从来不是放开这些的理由。
    /// </para>
    /// </summary>
    public MemoryCleanCandidateSet SelectCandidates(
        MemoryCleanOptions options,
        IReadOnlyList<ProcessSnapshot>? snapshots = null,
        IReadOnlyCollection<int>? onlyPids = null,
        bool requireUserIdle = true,
        MemoryCleanProfile profile = MemoryCleanProfile.Conservative)
    {
        var opts = (options ?? MemoryCleanOptions.Default).Clamped();
        var limits = MemoryCleanProfiles.EffectiveLimits(profile, opts);
        var all = snapshots ?? ProcessEnumerator.EnumerateAll(includeIoPriority: false);
        var excluded = new Dictionary<string, int>(StringComparer.Ordinal);

        void Exclude(string reason) =>
            excluded[reason] = excluded.TryGetValue(reason, out var count) ? count + 1 : 1;

        var foreground = _probeForeground();
        var idle = _probeIdle();

        // "用户正在用电脑"时默认不剪：没有进程级"最后前台时间"这种东西（见报告"已知限制"），
        // 所以用全局输入空闲时长做门槛，比逐进程猜测更保守。
        //
        // 这个门槛**只约束自动触发**（定时/阈值）：程序自作主张时，用户正在用电脑就别打扰。
        // 手动触发（UI「立即清理」/ 显式 CLI）是用户明确表达意图，requireUserIdle=false，
        // 该门槛不生效——但仍如实算出 userActive 放进结果集，UI 要能显示
        // "用户活跃中，本次手动清理不受此限制"，不能因为不生效就丢掉这个信息。
        var userActive = idle.Ok && idle.Minutes < opts.IdleMinutes;

        var pool = new List<MemoryCleanCandidate>();

        foreach (var snapshot in all)
        {
            // --only-pid：验收/调试用的显式收窄。默认 null = 不设限（生产路径）。
            if (onlyPids is { Count: > 0 } && !onlyPids.Contains(snapshot.Pid))
            {
                Exclude("not-selected");
                continue;
            }

            if (snapshot.Pid == Environment.ProcessId)
            {
                Exclude("self");
                continue;
            }

            // SessionId == 0 是内核/服务会话；读失败为 -1，绝不当成 0（T2 的约定）。
            if (snapshot.SessionId == 0)
            {
                Exclude("session0");
                continue;
            }

            if (snapshot.IsCritical == true)
            {
                Exclude("critical");
                continue;
            }

            if (foreground.Pid is { } fgPid && fgPid == snapshot.Pid)
            {
                Exclude("foreground");
                continue;
            }

            if (foreground.HostPid is { } hostPid && hostPid == snapshot.Pid)
            {
                Exclude("foreground-host");
                continue;
            }

            // PLAN §3.4 三层白名单：只有 Normal 才可动。这里用枚举阶段已经算好的分类，
            // 不重新判一次（ProcessClassifier 是唯一真相）。
            if (snapshot.Classification != ProcessClassification.Normal ||
                !ProcessClassifier.IsModifiable(snapshot.Classification))
            {
                Exclude("whitelist");
                continue;
            }

            if (snapshot.CreationFileTime == 0 || snapshot.CreateTimeUtc == default)
            {
                // 没有创建时间的进程无法在修剪前后确认"还是同一个 pid"，一律不碰。
                Exclude("no-identity");
                continue;
            }

            var sizeSample = _readWorkingSet(snapshot.Pid);
            if (!sizeSample.Ok)
            {
                Exclude("unreadable");
                continue;
            }

            if (sizeSample.Bytes <= limits.ThresholdBytes)
            {
                Exclude("small");
                continue;
            }

            // 门槛只在自动触发时生效；手动触发让用户意图优先（其余条件已在上面全部通过）。
            if (userActive && requireUserIdle)
            {
                Exclude("user-active");
                continue;
            }

            pool.Add(new MemoryCleanCandidate(
                snapshot,
                sizeSample.Bytes,
                snapshot.Name,
                snapshot.Path,
                snapshot.CreateTimeUtc,
                snapshot.CreationFileTime));
        }

        // 按工作集降序，取前 MaxProcesses（PLAN §9.4 的 M）。激进档不设上限（limits.MaxProcesses = 0）。
        pool.Sort(static (left, right) => right.WorkingSetBytes.CompareTo(left.WorkingSetBytes));

        var truncated = limits.IsUnlimited ? 0 : Math.Max(0, pool.Count - limits.MaxProcesses);
        var candidates = truncated == 0 ? pool : pool.GetRange(0, limits.MaxProcesses);

        return new MemoryCleanCandidateSet(
            candidates,
            excluded,
            all.Count,
            truncated,
            foreground.Pid,
            foreground.HostPid,
            Math.Round(idle.Minutes, 1),
            userActive,
            foreground.Detail,
            DateTime.UtcNow);
    }

    // ------------------------------------------------------------------
    // 二、剪
    // ------------------------------------------------------------------

    /// <summary>
    /// 跑一轮清理。<paramref name="dryRun"/> 为真时**不写日志、不动任何进程、不执行任何系统级动作**，
    /// 只把候选与排除账目算出来。
    /// <para>
    /// <paramref name="requireUserIdle"/> 语义同 <see cref="SelectCandidates"/>：手动触发传
    /// <c>false</c>、自动触发传 <c>true</c>（默认保守）。
    /// </para>
    /// <para>
    /// 2026-11 起本方法跑的是**流水线**（<see cref="MemoryCleanPipeline"/>）：
    /// <c>CombinePages → WorkingSets → FileCache → [RegistryCache] → ModifiedPages → StandbyLists</c>
    /// （方括号那一步只有激进档有），standby 永远最后；每步如实分类、一个步骤失败不中断整轮；
    /// 每一步执行前重新检查全屏，一旦发现游戏就立刻降级为"只回收本进程托管堆"。
    /// </para>
    /// <para>
    /// <paramref name="profile"/>（M6/M8）决定**力度**：保守档 = <c>cmd=5</c> 只清低优先级 standby +
    /// 沿用配置里的候选限制（默认：300MB/30 个）+ 工作集**逐个进程**修剪；
    /// 激进档 = <c>cmd=4</c> 清**全部** standby + 工作集改用**全局命令**（<c>cmd=2</c>，一条清空所有进程）
    /// + 不设进程数上限 + 工作集门槛降到 1MB + 多一步注册表缓存（类 155）。
    /// <b>默认恒为保守档</b>，于是既有调用方
    /// （定时/阈值轮、M5 事件路径、CLI <c>--scheduled</c>）一个字都不用改就保持低频保守。
    /// </para>
    /// <para>
    /// <b>激进档的两处越界动作都有各自的闸</b>：全局工作集命令在 <paramref name="onlyPids"/> 收窄时
    /// <b>不执行</b>（作用域是调用方给的显式边界），注册表缓存在本模块里根本不在保守档的计划中
    /// （<see cref="MemoryCleanPipeline.PlanFor"/>），且 <c>ExecuteStep</c> 还有第二道档位判断。
    /// </para>
    /// <para>
    /// 激进档下 standby **一律请求**（不再看 <paramref name="requestStandbyPurge"/>）：
    /// 用户点「立即清理」就是要立竿见影，而清全部 standby 正是那个数字的主要来源。
    /// 非管理员时这一步会如实落在 <see cref="MemoryStepState.PermissionDenied"/>，
    /// 结果里 <see cref="MemoryCleanResult.StandbyPermissionDenied"/> 为真（UI 据此提示以管理员重启），
    /// **不会假装成功、也不会吞掉错误**。
    /// </para>
    /// </summary>
    /// <param name="native">步骤执行器（测试注入替身用）。默认 <see cref="WindowsMemoryStepNative"/>。</param>
    /// <param name="gamePresent">"现在前台是不是全屏"。默认复用 <see cref="ForegroundProbe.IsForegroundFullscreen"/>。</param>
    /// <param name="wait">等待实现（测试注入零等待用）。</param>
    /// <param name="sampler">单次内存采样器（测试注入固定读数用）。中位数逻辑见 <see cref="MemoryStatus.CaptureMedian"/>。</param>
    /// <param name="cancellationToken">取消令牌：采样与步骤间等待都会响应它。</param>
    /// <param name="profile">
    /// 力度档（M6）。默认 <see cref="MemoryCleanProfile.Conservative"/>——**追加在参数表末尾**是为了
    /// 不改变任何既有调用点的参数位置。
    /// </param>
    public MemoryCleanResult Clean(
        MemoryCleanOptions? options = null,
        bool dryRun = false,
        MemoryCleanJournal? journal = null,
        bool requestStandbyPurge = false,
        IStandbyPurger? purger = null,
        IReadOnlyList<ProcessSnapshot>? snapshots = null,
        IReadOnlyCollection<int>? onlyPids = null,
        bool requireUserIdle = true,
        IMemoryStepNative? native = null,
        Func<bool>? gamePresent = null,
        Action<int>? wait = null,
        Func<MemoryStatus>? sampler = null,
        CancellationToken cancellationToken = default,
        MemoryCleanProfile profile = MemoryCleanProfile.Conservative)
    {
        var opts = (options ?? MemoryCleanOptions.Default).Clamped();
        var limits = MemoryCleanProfiles.EffectiveLimits(profile, opts);
        var aggressive = profile == MemoryCleanProfile.Aggressive;
        var startedAtUtc = DateTime.UtcNow;

        // 调用方显式收窄了作用域（--only-pid / M5 的 _onlyPids）。
        //
        // 它在这里的意义不止"少剪几个进程"：**全局清空工作集（cmd=2）在收窄时一律不执行**
        // （见 ExecuteWorkingSets）。一条清空全机工作集的命令与"只动我指定的这几个 pid"
        // 这两个语义互斥，而作用域是调用方明确给出的边界——全局命令不能越过它。
        // 于是 `--only-pid N` 在激进档下仍然是"只碰 N"，可以被安全地用来做功能验证。
        var scopeNarrowed = onlyPids is { Count: > 0 };

        // "清理前"读数：中位数（连采 3 次 + 每次间隔 100ms + TotalBytes 一致性校验），
        // 不是单次抓取——单次读数会被别的进程的活动和采样耗时本身污染。
        var before = MemoryStatus.CaptureMedian(sampler, wait, () => !cancellationToken.IsCancellationRequested);

        var selection = SelectCandidates(opts, snapshots, onlyPids, requireUserIdle, profile);
        var outcomes = new List<MemoryCleanProcessOutcome>(selection.CandidateCount);
        var skipCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        void CountSkip(string reason) =>
            skipCounts[reason] = skipCounts.TryGetValue(reason, out var count) ? count + 1 : 1;

        var trimmed = 0;
        long releasedTotal = 0;

        // M8b：**全局清空工作集那一步**的实测释放量。null 有两层含义，都必须与"释放 0"分开：
        //   · 这一步根本没跑（保守档 / --only-pid 收窄 / 游戏降级）；
        //   · 跑了但这次测不到（采样器不可用，或 after 不小于 before）。
        // 它是 ExecuteWorkingSets 里的局部赋值，这里先声明（闭包可见）。
        long? globalReleasedBytes = null;

        // 上面那次测量中被跳过、读不到工作集的进程数（两次采样相加）。
        // 大于 0 时 globalReleasedBytes 只是**下限**，detail 里要如实标出来。
        var globalUnreadable = 0;

        // 三个系统级动作走 stepNative（默认实现是真 P/Invoke）；
        // standby 走 purger —— 它是 standby 唯一的出口，命令值只写死在 NtSetSystemInformationPurger 里。
        // 优先级：本调用的 native 参数 > 构造注入的 stepNative > 默认实现。
        var stepNative = native ?? _stepNative ?? new WindowsMemoryStepNative();
        var stepPurger = purger ?? NtSetSystemInformationPurger.Default;

        // 真实动作才需要 journal：dry-run 一律不建、不写。
        // 注意条件从"有候选进程"放宽为"不是 dry-run"——合并物理页 / 文件缓存 / 脏页刷写 / standby
        // 这些系统级动作即使一个进程候选都没有也会执行，它们同样需要"先落盘意图"。
        var ownJournal = dryRun ? null : journal ?? MemoryCleanJournal.Create(trigger: "cli-memclean");
        var journalPath = ownJournal?.FilePath;

        MemoryCleanPipelineReport report;
        try
        {
            var pipeline = new MemoryCleanPipeline(
                execute: ExecuteStep,
                gamePresent: gamePresent,
                wait: wait,
                cancellationToken: cancellationToken,
                onIntent: step => ownJournal?.RecordStepAttempt(step),
                onStepResult: result => ownJournal?.RecordStepResult(result),
                // 计划由档位唯一决定（M8）：保守档 5 步、激进档 6 步（多一步注册表缓存）。
                // 这里不就地拼数组——计划只有 MemoryCleanPipeline 一个真相来源。
                steps: MemoryCleanPipeline.PlanFor(profile));

            report = pipeline.Run(dryRun);
        }
        finally
        {
            ownJournal?.Close("completed");
        }

        // 一条步骤摘要日志（2026-11 修复 I4）："每步如实分类"与"因检测到游戏降级"不能只躺在
        // 结果对象里——出问题时最先被翻的往往是日志，一行 key=value 就能回答"哪一步没成功"。
        // dry-run 不记：dry-run 承诺零副作用（不动作、不落盘、不写日志）。
        if (!dryRun)
        {
            Log.Info("event=memclean-steps " + MemoryStepResult.Summarize(report.Steps, report.GameProtected)
                     + " planned=" + report.PlannedSteps.ToString(System.Globalization.CultureInfo.InvariantCulture)
                     + " expected=" + report.ExpectedSteps.ToString(System.Globalization.CultureInfo.InvariantCulture)
                     + " cancelled=" + (report.Cancelled ? "true" : "false")
                     + " profile=" + MemoryCleanProfiles.Describe(profile, limits));
        }

        // 流水线内部已经在全部步骤后等待，这里拿到的就是稳定读数。
        var after = MemoryStatus.CaptureMedian(sampler, wait, () => !cancellationToken.IsCancellationRequested);
        var finishedAtUtc = DateTime.UtcNow;

        var standbyStep = FindStep(report, MemoryCleanStep.StandbyLists);
        var standby = standbyStep?.State switch
        {
            null => StandbyPurgeResult.NotRequested(),
            MemoryStepState.Skipped => StandbyPurgeResult.NotRequested(),
            // 成功也要分档：Detail 必须如实说明这次清的是"全部"还是"低优先级"，
            // 否则 jsonl / CLI / UI 上两种结局长得一模一样，"手动为什么更明显"就无从核对。
            MemoryStepState.Succeeded => aggressive ? StandbyPurgeResult.PurgedAll() : StandbyPurgeResult.Purged(),
            _ => StandbyPurgeResult.Failure(standbyStep.NativeStatus, standbyStep.Detail),
        };

        return new MemoryCleanResult
        {
            DryRun = dryRun,
            Trigger = dryRun ? "dry-run" : "cli",
            StartedAtUtc = startedAtUtc,
            FinishedAtUtc = finishedAtUtc,
            DurationMs = (finishedAtUtc - startedAtUtc).TotalMilliseconds,
            Before = before,
            After = after,
            ScannedProcesses = selection.ScannedProcesses,
            CandidateCount = selection.CandidateCount,
            TrimmedCount = trimmed,
            SkippedCount = outcomes.Count(o => !o.Trimmed),
            ProcessReleasedBytes = releasedTotal,
            // ---- M8b：可见释放量的口径（既有字段一个都没改，这里只增）----
            //
            // 全局清空工作集那一步的量**不属于**任何一个进程的 before/after 差值，所以它加不进
            // ProcessReleasedBytes（那个字段的语义是"逐进程 Σ"，改了会破坏一切既有解析器）；
            // 于是另立一个**总量**字段给用户看，并在它里面把那一步的实测量加上。
            GlobalWorkingSetReleasedBytes = globalReleasedBytes,
            TotalReleasedBytes = releasedTotal + (globalReleasedBytes ?? 0),
            TotalReleasedSource = globalReleasedBytes is null
                ? MemoryCleanResult.ProcessLevel
                : MemoryCleanResult.ProcessAndGlobalLevel,
            // 系统差值是"整机"视角：别的进程同时在分配/释放，它和进程级 Σ 本来就不会相等。
            // 采样不可用时两边 Ok 都是 false → 保持 0，且由 SamplingUnavailable 显式指出这个 0 没有意义。
            SystemDeltaBytes = after.Ok && before.Ok ? after.AvailBytes - before.AvailBytes : 0,
            Candidates = selection.Candidates,
            Processes = outcomes,
            SkipCounts = skipCounts,
            ExcludedCounts = selection.ExcludedCounts,
            TruncatedByLimit = selection.TruncatedByLimit,
            ForegroundPid = selection.ForegroundPid,
            UserIdleMinutes = selection.UserIdleMinutes,
            UserActive = selection.UserActive,
            Standby = standby,
            JournalPath = journalPath,
            Steps = report.Steps,
            GameProtected = report.GameProtected,
            PlannedSteps = report.PlannedSteps,
            ExpectedSteps = report.ExpectedSteps,
            EscalatedToGameProtection = report.EscalatedToGameProtection,
            SamplingUnavailable = !before.Ok || !after.Ok,
            SamplingDetail = !before.Ok ? before.SamplingDetail : !after.Ok ? after.SamplingDetail : null,
            Cancelled = report.Cancelled,
            // ---- M6：力度档与实际生效的限制（只增字段，既有字段一个都没改）----
            Profile = MemoryCleanProfiles.Token(profile),
            EffectiveThresholdMb = limits.ThresholdMb,
            EffectiveMaxProcesses = limits.MaxProcesses,
            EffectiveMaxProcessesUnlimited = limits.IsUnlimited,
            StandbyCommand = MemoryCleanProfiles.StandbyCommand(profile),
            StandbyPermissionDenied = standbyStep?.State == MemoryStepState.PermissionDenied,
        };

        // 一步的用例。全局动作走 stepNative；工作集走既有的逐个进程 TrimWorkingSet；
        // 降级路径只回收本进程托管堆。**一个步骤失败/不支持/无权限都不中断整轮**。
        MemoryStepExecution ExecuteStep(MemoryCleanStep step)
        {
            switch (step)
            {
                case MemoryCleanStep.WorkingSets:
                    return ExecuteWorkingSets();

                // M8：注册表缓存（类 155）。**只出现在激进档的计划里**
                // （MemoryCleanPipeline.PlanFor：保守档用的是不含此步的那一份）。
                //
                // 这里再判一次档位是**刻意的第二道闸**：万一以后有人把它加进 OrderedSteps，
                // 后果是自动路径（定时/阈值轮、M5 事件、--scheduled）开始在用户背后清注册表缓存——
                // 那正是 M8 明令禁止的。多一道判断的成本远低于那个后果。
                case MemoryCleanStep.RegistryCache when !aggressive:
                    return MemoryStepExecution.Skipped("conservative-profile");

                case MemoryCleanStep.RegistryCache:
                    return MemoryStepExecution.Of(stepNative.Execute(MemoryCleanStep.RegistryCache));

                case MemoryCleanStep.ManagedHeap:
                    // 降级路径：只回收**本进程**的托管堆，绝不调用任何系统级 API。
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                    return MemoryStepExecution.Ok("managed-heap-only");

                // standby 需管理员且默认关闭（PLAN §9.2）：保守档没请求就如实记 skipped，
                // 但**计划里的位置不变**——它仍然是第 5 步，仍然排在最后。
                //
                // 激进档（手动）例外：**一律请求**。用户点了「立即清理」就是要看见明显下降，
                // 而 standby 是那个数字的主要来源；要不要给权限是内核的事，我们的责任是
                // 试一次并如实回报（非管理员时下面的分支会得到 permission-denied）。
                case MemoryCleanStep.StandbyLists when !requestStandbyPurge && !aggressive:
                    return MemoryStepExecution.Skipped("not-requested");

                case MemoryCleanStep.StandbyLists:
                {
                    // 命令值只由档位决定，且只写在 NtSetSystemInformationPurger 的两个方法里：
                    //   激进档 → cmd=4 清全部（手动路径专用）
                    //   保守档 → cmd=5 只清低优先级（自动路径恒用）
                    var purge = aggressive
                        ? stepPurger.PurgeAllStandby()
                        : stepPurger.PurgeLowPriorityStandby();

                    return MemoryStepExecution.Of(purge.NtStatus, purge.ToString());
                }

                default:
                    return MemoryStepExecution.Of(stepNative.Execute(step));
            }
        }

        MemoryStepExecution ExecuteWorkingSets()
        {
            // ------------------------------------------------------------------
            // M8：激进档的"全局清空工作集"（cmd=2）。
            //
            // 为什么用全局命令、为什么只有激进档、为什么收窄时不做：
            //
            //  · **力度**：全局命令由内核遍历**整个进程表**，一条调用清空所有进程的工作集；
            //    逐进程修剪无论放开多少限制，覆盖面都由"筛掉了谁"决定（白名单、前台、session 0、
            //    系统分类、拿不到创建时间的进程一个都不碰），而且每次都要 Open + Trim + 读回。
            //    这正是"手动清理不够狠"的主因。
            //
            //  · **为什么只有手动激进档**：这条命令的代价落在**所有**进程上——它们下次访问自己的
            //    代码与数据都要重新缺页换入（读盘），用户会感觉全机变慢一点。用户点「立即清理」
            //    是明确授权"这一轮可以更狠"，自动路径**没有**这个授权（定时/阈值轮、M5 事件、
            //    --scheduled 一律保守档，见 MemoryCleanProfile）。
            //
            //  · **为什么 --only-pid 时不执行**：全局命令与"只动我指定的这几个 pid"语义互斥。
            //    作用域是调用方给出的显式边界，全局命令不能越过它——这也让 "--only-pid 做功能验证"
            //    在激进档下依然安全。
            // ------------------------------------------------------------------
            // ------------------------------------------------------------------
            // M8b：这一步的**释放量记账**（这是"手动清理看起来没效果"的第二个成因，与力度无关）。
            //
            // 全局命令一跑，所有进程的工作集就被清空了；紧接着的逐进程循环里，每个 before 都是
            // **清空之后**才读的，于是 Σ(before-after) 只覆盖"清空后又被逐进程修剪掉的那一小块"，
            // 那条命令本身的贡献一点都没进账。真机实测（2026-12-04，本机）：激进档
            // processReleasedBytes = 0.62GB，同期系统可用内存 +3.29GB；而保守档逐进程那条路
            // 反而能报出 2.3GB——**用户点「立即清理」看到的数字比自动清理还小**。
            //
            // 于是这里在命令前后各采一次"全机进程工作集之和"，差值就是那一步的真实释放量。
            // 两段账目时间窗不重叠（全局：清空前 → trim 前；逐进程：trim 前 → trim 后），
            // 相加不重复。测不到就保持 null（如实"未测量"），绝不填 0 冒充实测。
            // ------------------------------------------------------------------
            var globalRan = aggressive && !scopeNarrowed;
            var globalStatus = 0;
            if (globalRan)
            {
                var totalBefore = SafeTotalWorkingSet();
                globalStatus = stepNative.Execute(MemoryCleanStep.WorkingSets);
                var totalAfter = SafeTotalWorkingSet();

                if (totalBefore.Ok && totalAfter.Ok && totalBefore.Bytes > totalAfter.Bytes)
                {
                    globalReleasedBytes = totalBefore.Bytes - totalAfter.Bytes;

                    // 取两次采样中的**较大者**，不求和：同一个读不到的进程会被两次都数到，
                    // 相加会让"下限缺了多少"看起来翻倍。它是估计值，只用来表达"这个数不完整"。
                    globalUnreadable = Math.Max(totalBefore.UnreadableCount, totalAfter.UnreadableCount);
                }
            }

            if (selection.CandidateCount == 0 && !globalRan)
            {
                return MemoryStepExecution.Skipped("no-candidates");
            }

            // 全部候选都没被剪动时用来定性的第一个失败码；用 E_FAIL 兜底避免"失败却报成功"。
            var firstFailure = 0;

            foreach (var candidate in selection.Candidates)
            {
                // before 在动它之前重新读一次：筛选与修剪之间的几十毫秒里它可能变过。
                var freshSample = _readWorkingSet(candidate.Pid);
                var beforeBytes = freshSample.Ok ? freshSample.Bytes : candidate.WorkingSetBytes;

                // 先落盘意图，再动进程（崩溃时文件里留下"我打算剪谁"）。
                ownJournal?.RecordAttempt(candidate.Snapshot, beforeBytes);

                WorkingSetTrimResult trim;
                try
                {
                    trim = _control.TrimWorkingSet(ProcessTarget.FromSnapshot(candidate.Snapshot));
                }
                catch (Exception ex)
                {
                    // 铁律：一个进程失败不中断整轮。
                    var reason = "exception";
                    CountSkip(reason);
                    ownJournal?.RecordSkipped(candidate.Snapshot, beforeBytes, reason, ex.GetType().Name + ": " + ex.Message);
                    outcomes.Add(Outcome(candidate, beforeBytes, null, null, "skipped", reason, ex.GetType().Name));
                    firstFailure = firstFailure == 0 ? EFail : firstFailure;
                    continue;
                }

                if (!trim.Ok)
                {
                    var reason = trim.Error.Token();
                    CountSkip(reason);
                    ownJournal?.RecordSkipped(candidate.Snapshot, beforeBytes, reason, trim.Detail);
                    outcomes.Add(Outcome(candidate, beforeBytes, null, null, "skipped", reason, trim.Detail));

                    var failure = MemoryNativeMethods.HResultFromWin32(trim.Win32Error);
                    firstFailure = firstFailure == 0 ? (failure == 0 ? EFail : failure) : firstFailure;
                    continue;
                }

                trimmed++;

                long? afterBytes = null;
                long? released = null;
                if (_readWorkingSet(candidate.Pid) is { Ok: true } afterSample)
                {
                    afterBytes = afterSample.Bytes;
                    released = Math.Max(0, beforeBytes - afterSample.Bytes);
                    releasedTotal += released.Value;
                }
                else
                {
                    // 修剪成功但读不到 after：不编数字，如实记 null。
                    CountSkip("after-unreadable");
                }

                ownJournal?.RecordTrimmed(candidate.Snapshot, beforeBytes, afterBytes, released);
                outcomes.Add(Outcome(candidate, beforeBytes, afterBytes, released, "trimmed", null, null));
            }

            // Detail 要把"这一轮到底做过哪一档"写清楚，否则保守档与激进档的结局长得一模一样，
            // 「手动为什么更明显」就无从核对：
            //   保守档            → trimmed=12/12 released=1234567（既有口径，一个字都没改）
            //   激进档（全局已跑）→ global=ok global-released=NNN trimmed=12/12 released=1234567
            //   激进档（仅 pid）  → scope=only-pid trimmed=1/1 released=…
            //
            // M8b 追加 `global-released=`：全局那一步**实测**释放的字节数，或 `unmeasured`
            // （没测到就明说没测到——留空会让它读起来像 0）。
            var tally = new System.Text.StringBuilder();
            if (globalRan)
            {
                tally.Append("global=")
                     .Append(MemoryNativeMethods.DescribeNtStatus(globalStatus))
                     .Append(" global-released=")
                     .Append(globalReleasedBytes is { } measured
                         ? measured.ToString(System.Globalization.CultureInfo.InvariantCulture)
                         : "unmeasured");

                // 只在下限确实有缺失时才出现，避免正常情形下把 detail 撑长。
                if (globalReleasedBytes is not null && globalUnreadable > 0)
                {
                    tally.Append(" global-partial=")
                         .Append(globalUnreadable.ToString(System.Globalization.CultureInfo.InvariantCulture));
                }

                tally.Append(' ');
            }
            else if (aggressive && scopeNarrowed)
            {
                tally.Append("scope=only-pid ");
            }

            tally.Append("trimmed=").Append(trimmed.ToString(System.Globalization.CultureInfo.InvariantCulture))
                 .Append('/').Append(selection.CandidateCount.ToString(System.Globalization.CultureInfo.InvariantCulture))
                 .Append(" released=").Append(releasedTotal.ToString(System.Globalization.CultureInfo.InvariantCulture));

            var detail = tally.ToString();

            // 激进档：**全局命令的结局决定这一步的状态**。
            //
            // 为什么不让"逐进程那部分成功了"把它顶成 Succeeded：非管理员下 GetLastError 是
            // STATUS_PRIVILEGE_NOT_HELD，一次内核调用都没发生。若此时报成功，用户看到的是
            // "清理完成"而实际"清空全机工作集"根本没做——那正是本模块禁止的"假装成功"。
            // 逐进程的账目（trimmed/released）留在 detail 里，不丢，也不冒充全局结局。
            if (globalRan)
            {
                return globalStatus < 0
                    ? MemoryStepExecution.Of(globalStatus, detail)
                    : MemoryStepExecution.Ok(detail);
            }

            return trimmed > 0
                ? MemoryStepExecution.Ok(detail)
                : MemoryStepExecution.Of(firstFailure, detail);
        }

        // 全机工作集采样：探针抛异常**绝不能**中断整轮清理（与"一个步骤失败不中断整轮"同一条铁律）。
        // 返回 Ok=false 而不是 0——那会让"测不到"在账目上冒充"清空前本来就是零"。
        WorkingSetTotalSample SafeTotalWorkingSet()
        {
            try
            {
                return _probeTotalWorkingSet();
            }
            catch (Exception ex)
            {
                return new WorkingSetTotalSample(false, 0, 0, 0, "threw:" + ex.GetType().Name);
            }
        }
    }

    /// <summary>通用失败（E_FAIL）：某个候选连错误码都没留下时用它，保证不会"失败却报成功"。</summary>
    private const int EFail = unchecked((int)0x80004005);

    private static MemoryStepResult? FindStep(MemoryCleanPipelineReport report, MemoryCleanStep step)
    {
        var name = MemoryStepResult.NameOf(step);
        foreach (var result in report.Steps)
        {
            if (string.Equals(result.Step, name, StringComparison.Ordinal))
            {
                return result;
            }
        }

        return null;
    }

}

/// <summary>一次工作集读取的采样结果；失败时 <see cref="Reason"/> 是可读 token。</summary>
public readonly record struct WorkingSetSample(bool Ok, long Bytes, string? Reason);

/// <summary>
/// 一次性前台采样结果。用完不持有任何 Hook 或线程。
///
/// <para>
/// T9 追加两个字段（都是可选参数，旧的 4 参构造照常可用）：
/// <see cref="IsFullscreen"/> 直接来自 <see cref="ForegroundInfo.IsFullscreen"/>——
/// 全屏判定**只**由 T3 的 <c>ForegroundTracker.IsFullscreenWindow</c> 提供，
/// 本模块不重新实现一次（两套判定迟早会打架）。
/// <see cref="FullscreenKnown"/> 用来区分"不是全屏"与"没测出来"：
/// 降级到 raw Win32 的路径拿不到 tracker 的判定，只能置 false。
/// </para>
/// </summary>
public readonly record struct ForegroundSample(
    bool Ok,
    int? Pid,
    int? HostPid,
    string Detail,
    bool IsFullscreen = false,
    bool FullscreenKnown = false)
{
    public static ForegroundSample None(string detail) => new(false, null, null, detail);
}

/// <summary>
/// 用 T3 的 <see cref="ForegroundTracker"/> 做**一次性**前台采样。
/// <c>PollNow()</c> 只把观察投给去抖器（<c>ForegroundCoalescer.Observe</c>），真正生效要等
/// worker 线程下一次 <c>Step()</c> 里的 <c>Tick()</c>（DebounceMs=250ms）——所以必须先
/// <c>Start()</c> 再等一小会儿，只调 <c>PollNow()</c> 会拿到空的前台并永久降级到 raw 路径。
/// 采完立刻 Dispose。
/// </summary>
internal static class ForegroundProbe
{
    /// <summary>
    /// 等 tracker 去抖生效的上限（毫秒）；超时则降级 raw Win32（自算全屏判定）。
    /// 600 而不是 1200：实测本机 tracker 路径基本拿不到（GUI 宿主里去抖 worker 起不来），
    /// 每轮白等 1.2 秒没有意义；去抖本身只需 250ms，600 已经留足余量。
    /// </summary>
    private const int TrackerDwellMs = 600;

    public static ForegroundSample Capture()
    {
        try
        {
            using var tracker = new ForegroundTracker(new ForegroundTrackerOptions
            {
                UseWinEventHook = false,
                ResolveSnapshot = true,
            });

            tracker.Start();
            tracker.PollNow();

            var deadline = Environment.TickCount64 + TrackerDwellMs;
            while (!tracker.TryGetCurrent(out _) && Environment.TickCount64 < deadline)
            {
                Thread.Sleep(25);
            }

            if (tracker.TryGetCurrent(out var info))
            {
                return new ForegroundSample(
                    true,
                    info.Pid > 0 ? info.Pid : null,
                    info.HostPid > 0 ? info.HostPid : null,
                    "tracker",
                    IsFullscreen: info.IsFullscreen,
                    FullscreenKnown: true);
            }

            // tracker 没采到（例如锁定屏幕、前台窗口属于不可读进程）：降级到 raw Win32 再看一眼。
        }
        catch (Exception ex)
        {
            // 前台判定失败不应让整轮清理崩掉：继续用降级路径。
            return CaptureRaw("tracker-failed: " + ex.GetType().Name);
        }

        return CaptureRaw("tracker-empty");
    }

    private static ForegroundSample CaptureRaw(string why)
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                return ForegroundSample.None(why + "|no-window");
            }

            NativeMethods.GetWindowThreadProcessId(hwnd, out var pid);

            // 降级路径以前拿不到全屏判定 → FullscreenKnown=false → 门禁永远判 foreground-unknown
            // → 自动清理永远不触发（T9b 实测：每轮都是 skipped:foreground-unknown）。
            // 现在自己算一次：窗口矩形是否覆盖整个监视器
            //（容差取 ForegroundInterop.FullscreenTolerancePx，与 T3 的判据同源）。
            var fullscreen = LooksFullscreen(hwnd);
            return new ForegroundSample(
                pid != 0,
                pid != 0 ? (int)pid : null,
                null,
                why + "|raw|fs-" + (fullscreen ? "yes" : "no"),
                IsFullscreen: fullscreen,
                FullscreenKnown: true);
        }
        catch (Exception ex)
        {
            return ForegroundSample.None(why + "|raw-failed:" + ex.GetType().Name);
        }
    }

    /// <summary>
    /// 轻量全屏探测：只看"当前前台窗口是否覆盖整个监视器"，不建 tracker、不查进程身份。
    ///
    /// <para>
    /// 清理流水线在**每一步之前**都要重问一次，所以这里必须廉价、绝不抛、且**不新建第二套判定**：
    /// 走的是与 <see cref="CaptureRaw"/> 完全相同的 <see cref="LooksFullscreen"/>（T3 的
    /// <c>ForegroundInterop</c> + 同一份容差常量）。本文件里没有第二处
    /// "窗口矩形 vs 显示器矩形"的比较——那正是项目明令禁止的。
    /// </para>
    /// </summary>
    internal static bool IsForegroundFullscreen()
    {
        try
        {
            var hwnd = NativeMethods.GetForegroundWindow();
            return hwnd != IntPtr.Zero && LooksFullscreen(hwnd);
        }
        catch (Exception)
        {
            // 探测失败不抛，返回 false（"未见全屏"）：这是与 CaptureRaw 一致的降级口径，
            // 真正保守的判决属于门禁（MemoryCleanGate），不属于这个廉价探针。
            return false;
        }
    }

    /// <summary>窗口矩形是否覆盖整个监视器（全屏判定，容差取 <c>ForegroundInterop.FullscreenTolerancePx</c>）。拿不到矩形/监视器信息就返回 false。</summary>
    private static bool LooksFullscreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !ForegroundInterop.GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        var monitor = ForegroundInterop.MonitorFromWindow(hwnd, ForegroundInterop.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var info = new ForegroundInterop.MONITORINFO
        {
            cbSize = Marshal.SizeOf<ForegroundInterop.MONITORINFO>(),
        };

        if (!ForegroundInterop.GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        const int Tolerance = ForegroundInterop.FullscreenTolerancePx;
        var screen = info.rcMonitor;
        return Math.Abs(rect.Left - screen.Left) <= Tolerance
               && Math.Abs(rect.Top - screen.Top) <= Tolerance
               && Math.Abs(rect.Right - screen.Right) <= Tolerance
               && Math.Abs(rect.Bottom - screen.Bottom) <= Tolerance;
    }
}

/// <summary>全局用户空闲时长（键盘/鼠标最后一次输入的距今天数）。</summary>
public readonly record struct IdleSample(bool Ok, uint IdleMs, string Detail)
{
    public double Minutes => IdleMs / 60000.0;
}

/// <summary>
/// <c>GetLastInputInfo</c> 的包装。注意 <c>dwTime</c> 是 **32 位** TickCount（约 49.7 天回绕），
/// 所以减法必须是无符号的：<c>unchecked((uint)Environment.TickCount - dwTime)</c>。
/// </summary>
internal static class UserIdleProbe
{
    public static IdleSample Capture()
    {
        var info = new MemoryNativeMethods.LASTINPUTINFO
        {
            cbSize = (uint)Marshal.SizeOf<MemoryNativeMethods.LASTINPUTINFO>(),
        };

        if (!MemoryNativeMethods.GetLastInputInfo(ref info))
        {
            return new IdleSample(false, 0, MemoryNativeMethods.DescribeWin32(Marshal.GetLastWin32Error()));
        }

        var now = unchecked((uint)Environment.TickCount);
        var idleMs = unchecked(now - info.dwTime);

        // 上限钳到 24h：会话切换/时钟异常可能算出荒谬的大值，别让它污染判定与输出。
        const uint maxIdleMs = 24 * 60 * 60 * 1000;
        return new IdleSample(true, Math.Min(idleMs, maxIdleMs), "ok");
    }
}
