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

    /// <summary>
    /// T9：本轮走过的空闲门禁实测值与判定。只有 <c>--scheduled</c> / 固定节奏循环这条路径会填它；
    /// 手动触发或纯阈值触发为 null（那些路径不过门禁）。
    /// </summary>
    public MemoryCleanGateResult? Gate { get; init; }
}
