namespace Fb.Core;

/// <summary>一个通过全部筛选条件的候选进程（此刻它还<b>没有</b>被动过）。</summary>
public sealed record MemoryCleanCandidate(
    ProcessSnapshot Snapshot,
    long WorkingSetBytes,
    string Name,
    string? Path,
    DateTime? CreateTimeUtc,
    long CreationFileTime)
{
    public int Pid => Snapshot.Pid;

    public int WorkingSetMb => (int)MemoryStatus.ToMegabytes(WorkingSetBytes);
}

/// <summary>
/// <see cref="MemoryCleaner.SelectCandidates"/> 的完整输出：候选 + **每一档排除的计数**。
///
/// <para>
/// 排除计数的存在是为了自证：只看"候选列表里没有 dwm"并不能证明是<b>我们</b>把它排掉的
/// （也许它只是工作集不够大）。有了 <see cref="ExcludedCounts"/> 就能指出
/// "whitelist 排除了 N 个、session0 排除了 M 个、foreground 排除了 1 个"，
/// 验收时才拿得出真正可核对的东西。
/// </para>
/// </summary>
public sealed record MemoryCleanCandidateSet(
    IReadOnlyList<MemoryCleanCandidate> Candidates,
    IReadOnlyDictionary<string, int> ExcludedCounts,
    int ScannedProcesses,
    int TruncatedByLimit,
    int? ForegroundPid,
    int? ForegroundHostPid,
    double UserIdleMinutes,
    bool UserActive,
    string ForegroundProbe,
    DateTime SampledAtUtc)
{
    public int CandidateCount => Candidates.Count;

    /// <summary>被筛掉的总数（不含因 MaxProcesses 被截断的部分）。</summary>
    public int ExcludedTotal
    {
        get
        {
            var total = 0;
            foreach (var pair in ExcludedCounts)
            {
                total += pair.Value;
            }

            return total;
        }
    }
}

/// <summary>一个候选被真实处理后的结局。<c>ReleasedBytes == null</c> 表示 after 读不到，不是"释放 0"。</summary>
public sealed record MemoryCleanProcessOutcome(
    int Pid,
    string Name,
    string? Path,
    DateTime? CreateTimeUtc,
    long CreationFileTime,
    long BeforeBytes,
    long? AfterBytes,
    long? ReleasedBytes,
    string Result,
    string? Reason,
    string? Detail)
{
    public bool Trimmed => string.Equals(Result, "trimmed", StringComparison.Ordinal);

    public long BeforeMb => MemoryStatus.ToMegabytes(BeforeBytes);

    public long? AfterMb => AfterBytes is { } after ? MemoryStatus.ToMegabytes(after) : null;

    public long? ReleasedKb => ReleasedBytes is { } released ? released / 1024 : null;
}

/// <summary>
/// 一次清理的完整结果。字段设计围绕两件事：
/// <list type="number">
///   <item><b>两条释放量都记</b>：<see cref="ProcessReleasedBytes"/>（逐进程 Σ before-after，主口径）
///   与 <see cref="SystemDeltaBytes"/>（系统可用内存前后差，仅对照）。二者不相等是**常态**——
///   别的进程同时在分配/释放内存——所以本类型把"以哪个为准"写成
///   <see cref="ReleasedSource"/> 常量，而不是让调用方猜。</item>
///   <item><b>skip 原因可计数</b>：<see cref="SkipCounts"/> 的键就是 jsonl 里
///   <c>skipped:&lt;reason&gt;</c> 的 reason 部分，两边能直接对上。</item>
/// </list>
/// </summary>
public sealed record MemoryCleanResult
{
    /// <summary>主口径永远是进程级：系统差值会被其他进程的活动污染，不能当作"我们释放了多少"。</summary>
    public const string ProcessLevel = "process-level";

    /// <summary>
    /// 总量口径 = 进程级 Σ **加上**"全局清空工作集"那一步的实测量（M8b，激进档且测到时）。
    /// 保守档永远不会读到它（那一档没有任何全局动作）。
    /// </summary>
    public const string ProcessAndGlobalLevel = "process-level+global-working-sets";

    public bool DryRun { get; init; }

    /// <summary><c>cli</c> / <c>threshold</c> / <c>interval</c> / <c>dry-run</c>。</summary>
    public string Trigger { get; init; } = "cli";

    public DateTime StartedAtUtc { get; init; }

    public DateTime FinishedAtUtc { get; init; }

    public double DurationMs { get; init; }

    public MemoryStatus Before { get; init; }

    public MemoryStatus After { get; init; }

    public int ScannedProcesses { get; init; }

    public int CandidateCount { get; init; }

    public int TrimmedCount { get; init; }

    public int SkippedCount { get; init; }

    /// <summary>进程级总释放字节：Σ(before - after)，只累加 after 可读的进程。</summary>
    public long ProcessReleasedBytes { get; init; }

    /// <summary>系统可用内存前后差（after.avail - before.avail），可为负。<b>仅对照</b>。</summary>
    public long SystemDeltaBytes { get; init; }

    /// <summary>释放量的权威口径，恒为 <see cref="ProcessLevel"/>。</summary>
    public string ReleasedSource { get; init; } = ProcessLevel;

    // ------------------------------------------------------------------
    // 以下三个字段是 M8b（2026-12）**只增**的：既有的两条释放量（ProcessReleasedBytes /
    // SystemDeltaBytes）名称与语义一个字都没改，这里补的是"用户可见的那个数"。
    //
    // 起因是一次真机实测：激进档跑了全局 cmd=2（清空**所有**进程工作集，系统可用内存 +3.29GB），
    // 而 ProcessReleasedBytes 只报 0.62GB——因为它的每个 before 都是在全局命令**之后**才读的，
    // 那条命令的贡献落在它之外。相比之下保守档（逐进程那条路）反而报了 2.3GB，
    // 于是"手动清理"在界面上看起来比自动清理还弱——而用户的全部诉求正是"点一下就要看见效果"。
    // ------------------------------------------------------------------

    /// <summary>
    /// **全局清空工作集**那一步的实测释放字节 =
    /// 命令前后"全机进程工作集之和"的差。
    ///
    /// <para>
    /// <c>null</c> 表示"没测"，绝不能读作"释放 0"：它涵盖三种情形——
    /// 这一步没跑（保守档、<c>--only-pid</c> 收窄、游戏降级路径）、采样器不可用、
    /// 或采样结果不降反升（不编负数）。三种情形的区分见
    /// <see cref="MemoryCleanResult.Steps"/> 里 <c>WorkingSets</c> 那一步的 <c>detail</c>
    /// （<c>global-released=unmeasured</c>）与 <c>ReleasedSource</c> 族字段。
    /// </para>
    ///
    /// <para>
    /// <b>它是下限</b>：读不到工作集的进程（session 0 的受保护进程等）不计入，两次采样之间
    /// 各进程也已经开始重新换入代码页。方向一致朝"少报"，所以可安全展示给用户。
    /// </para>
    /// </summary>
    public long? GlobalWorkingSetReleasedBytes { get; init; }

    /// <summary>
    /// **用户可见的"本轮释放量"**：<see cref="GlobalWorkingSetReleasedBytes"/>（有则加）
    /// + <see cref="ProcessReleasedBytes"/>。UI 的「已回收工作集」与 CLI 的
    /// <c>total released</c> 都读它。
    ///
    /// <list type="number">
    ///   <item><b>保守档下它恒等于 <see cref="ProcessReleasedBytes"/></b>（那一档没有全局动作），
    ///   于是自动路径显示的数字与旧版一字不差——这条是刻意的：本字段不许改变既有的保守档语义。</item>
    ///   <item>两段账目的时间窗不重叠：全局那一步量的是"清空前 → trim 前"，逐进程 Σ 量的是
    ///   "trim 前 → trim 后"，相加不会重复计算。</item>
    ///   <item>它**仍然不等于**"整机可用内存的变化"（那是 <see cref="SystemDeltaBytes"/>，
    ///   会被别的进程的分配/释放污染）。两个数字一起看才是完整的画面。</item>
    /// </list>
    /// </summary>
    public long TotalReleasedBytes { get; init; }

    /// <summary>
    /// <see cref="TotalReleasedBytes"/> 的构成口径：<see cref="ProcessLevel"/>（只含逐进程 Σ）
    /// 或 <see cref="ProcessAndGlobalLevel"/>（另含全局清空工作集那一步的实测量）。
    /// </summary>
    public string TotalReleasedSource { get; init; } = ProcessLevel;

    public IReadOnlyList<MemoryCleanCandidate> Candidates { get; init; } = Array.Empty<MemoryCleanCandidate>();

    public IReadOnlyList<MemoryCleanProcessOutcome> Processes { get; init; } = Array.Empty<MemoryCleanProcessOutcome>();

    /// <summary>skip 原因计数（键 = jsonl 里 <c>skipped:</c> 后面的 token）。</summary>
    public IReadOnlyDictionary<string, int> SkipCounts { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    /// <summary>筛选阶段的排除计数（键 = <c>session0</c>/<c>critical</c>/<c>foreground</c>/<c>whitelist</c>/…）。</summary>
    public IReadOnlyDictionary<string, int> ExcludedCounts { get; init; } = new Dictionary<string, int>(StringComparer.Ordinal);

    public int TruncatedByLimit { get; init; }

    public int? ForegroundPid { get; init; }

    public double UserIdleMinutes { get; init; }

    public bool UserActive { get; init; }

    /// <summary>standby 清理的结局（默认 <c>not-requested</c>）。</summary>
    public StandbyPurgeResult Standby { get; init; } = StandbyPurgeResult.NotRequested();

    /// <summary>被挡下的原因（<c>cooling</c> / <c>not-due</c> / <c>user-active</c>），为 null 表示跑完了。</summary>
    public string? BlockedBy { get; init; }

    /// <summary>被挡下时的 <c>skipped:&lt;reason&gt;</c> 完整 token（与 jsonl 措辞一致）。</summary>
    public string? LastBlockedSkipToken { get; init; }

    /// <summary>冷却期还剩多少秒（非冷却原因被挡时为 null）。</summary>
    public double? CooldownRemainingSeconds { get; init; }

    /// <summary>jsonl 会话文件路径（dry-run 为 null：dry-run 不落盘）。</summary>
    public string? JournalPath { get; init; }

    /// <summary>真实修剪的进程数（= 有 after 数字的进程数不计其内，只算 API 返回成功的）。</summary>
    public long ProcessReleasedMb => MemoryStatus.ToMegabytes(ProcessReleasedBytes);

    /// <summary><see cref="TotalReleasedBytes"/> 的 MB 表示（CLI/UI 展示用）。</summary>
    public long TotalReleasedMb => MemoryStatus.ToMegabytes(TotalReleasedBytes);

    /// <summary>
    /// T9：本轮走过的空闲门禁实测值与判定。只有 <c>--scheduled</c> / 固定节奏循环这条路径会填它；
    /// 手动触发或纯阈值触发为 null（那些路径不过门禁）。
    /// </summary>
    public MemoryCleanGateResult? Gate { get; init; }

    // ------------------------------------------------------------------
    // 以下字段是 2026-11 流水线改造**只增**的（既有字段的名称与语义一个字都没改）
    // ------------------------------------------------------------------

    /// <summary>
    /// 流水线里每一步的结局，顺序与 <see cref="MemoryCleanPipeline.OrderedSteps"/> 一致
    /// （<c>CombinePages → WorkingSets → FileCache → ModifiedPages → StandbyLists</c>）。
    ///
    /// <para>
    /// 存在的意义是**不允许笼统报"清理完成"**：哪一步成功、哪一步这台机器不支持、
    /// 哪一步没权限，各自一个 <see cref="MemoryStepResult"/>，用户与 CLI/UI 都能逐个看到。
    /// </para>
    /// </summary>
    public IReadOnlyList<MemoryStepResult> Steps { get; init; } = Array.Empty<MemoryStepResult>();

    /// <summary>本次是否因检测到全屏（游戏）而降级为"只回收本进程托管堆"。</summary>
    public bool GameProtected { get; init; }

    /// <summary>原本计划的步骤数（正常为 5）。</summary>
    public int PlannedSteps { get; init; }

    /// <summary>
    /// 最终计划的步骤数：降级为 <c>1</c>（只回收自身托管堆），否则等于 <see cref="PlannedSteps"/>。
    /// <c>PlannedSteps=5</c> 而 <c>ExpectedSteps=1</c> 读作"原本计划 5 步，因检测到游戏降级为 1 步"。
    /// </summary>
    public int ExpectedSteps { get; init; }

    /// <summary>是否**中途**降级（在已经执行过至少一步之后才检测到游戏）。</summary>
    public bool EscalatedToGameProtection { get; init; }

    /// <summary>
    /// 清理前/后的中位数采样是否不可用。为真时 <see cref="Before"/> / <see cref="After"/> 的
    /// <c>Ok</c> 都是 false，<see cref="SystemDeltaBytes"/> 因此**没有任何意义**（不要当成 0 释放）。
    /// </summary>
    public bool SamplingUnavailable { get; init; }

    /// <summary>采样不可用/流水线取消的可读原因（否则为 null）。</summary>
    public string? SamplingDetail { get; init; }

    /// <summary>流水线是否被取消（提前收尾，未走完计划）。</summary>
    public bool Cancelled { get; init; }

    // ------------------------------------------------------------------
    // 以下字段是 2026-11 / M6「手动清理激进档」**只增**的（既有字段的名称与语义一个字都没改）。
    // 默认值一律是**保守档**：任何没显式设置它们的路径读到的都是最保守的那一套数字，
    // 不会出现"某个未接线的结果看起来像激进档"。
    // ------------------------------------------------------------------

    /// <summary>本轮使用的力度档 token：<c>conservative</c> / <c>aggressive</c>（见 <see cref="MemoryCleanProfile"/>）。</summary>
    public string Profile { get; init; } = MemoryCleanProfiles.ConservativeToken;

    /// <summary>本轮**实际生效**的候选工作集下限（MB）。激进档为 1（≈ 不设门槛），保守档为配置值。</summary>
    public int EffectiveThresholdMb { get; init; } = MemoryCleanOptions.DefaultThresholdMb;

    /// <summary>本轮**实际生效**的进程数上限（0 = 不设上限）。激进档恒为 0。</summary>
    public int EffectiveMaxProcesses { get; init; } = MemoryCleanOptions.DefaultMaxProcesses;

    /// <summary><see cref="EffectiveMaxProcesses"/> 是否为"不设上限"。</summary>
    public bool EffectiveMaxProcessesUnlimited { get; init; }

    /// <summary>本轮 standby 调用使用的命令值：<c>4</c> = 清全部（手动激进档）、<c>5</c> = 只清低优先级（保守档）。</summary>
    public int StandbyCommand { get; init; } = NtSetSystemInformationPurger.LowPriorityStandbyCommand;

    /// <summary>
    /// 本轮 standby 清理是否**因为权限不足**而未执行（<c>STATUS_PRIVILEGE_NOT_HELD</c>）。
    ///
    /// <para>
    /// 只在手动激进档下有意义（保守档不请求时是 <c>false</c>）。它的存在是为了让
    /// "点了按钮却没清掉待命列表"这件事有一个**明确、可断言的出口**：
    /// UI 据此提示"以管理员重启可获得更彻底的清理"，而不是让用户疑惑"点了怎么没用"。
    /// </para>
    /// </summary>
    public bool StandbyPermissionDenied { get; init; }
}
