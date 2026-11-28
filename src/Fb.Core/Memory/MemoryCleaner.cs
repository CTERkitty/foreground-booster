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

    /// <summary>
    /// 生产路径用默认值即可。三个探针参数存在的唯一理由是**可测**：
    /// 候选筛选的正确性不该依赖"测试机上恰好有个 dwm"或"用户此刻恰好在打字"。
    /// </summary>
    public MemoryCleaner(
        IProcessControl? control = null,
        Func<int, WorkingSetSample>? workingSetReader = null,
        Func<ForegroundSample>? foregroundProbe = null,
        Func<IdleSample>? idleProbe = null)
    {
        _control = control ?? ProcessControl.Default;
        _readWorkingSet = workingSetReader ?? (pid => TryReadWorkingSet(pid, out var bytes, out var reason)
            ? new WorkingSetSample(true, bytes, null)
            : new WorkingSetSample(false, 0, reason));
        _probeForeground = foregroundProbe ?? ForegroundProbe.Capture;
        _probeIdle = idleProbe ?? UserIdleProbe.Capture;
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
    /// no-identity/unreadable/small）不受它影响，一个都不放宽。
    /// </para>
    /// </summary>
    public MemoryCleanCandidateSet SelectCandidates(
        MemoryCleanOptions options,
        IReadOnlyList<ProcessSnapshot>? snapshots = null,
        IReadOnlyCollection<int>? onlyPids = null,
        bool requireUserIdle = true)
    {
        var opts = (options ?? MemoryCleanOptions.Default).Clamped();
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

            if (sizeSample.Bytes <= opts.ThresholdMb * 1024L * 1024L)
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

        // 按工作集降序，取前 MaxProcesses（PLAN §9.4 的 M）。
        pool.Sort(static (left, right) => right.WorkingSetBytes.CompareTo(left.WorkingSetBytes));

        var truncated = Math.Max(0, pool.Count - opts.MaxProcesses);
        var candidates = truncated == 0 ? pool : pool.GetRange(0, opts.MaxProcesses);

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
    /// 跑一轮清理。<paramref name="dryRun"/> 为真时**不写日志、不动任何进程**，
    /// 只把候选与排除账目算出来。
    /// <para>
    /// <paramref name="requireUserIdle"/> 语义同 <see cref="SelectCandidates"/>：手动触发传
    /// <c>false</c>、自动触发传 <c>true</c>（默认保守）。
    /// </para>
    /// </summary>
    public MemoryCleanResult Clean(
        MemoryCleanOptions? options = null,
        bool dryRun = false,
        MemoryCleanJournal? journal = null,
        bool requestStandbyPurge = false,
        IStandbyPurger? purger = null,
        IReadOnlyList<ProcessSnapshot>? snapshots = null,
        IReadOnlyCollection<int>? onlyPids = null,
        bool requireUserIdle = true)
    {
        var opts = (options ?? MemoryCleanOptions.Default).Clamped();
        var startedAtUtc = DateTime.UtcNow;
        var before = MemoryStatus.Sample();

        var selection = SelectCandidates(opts, snapshots, onlyPids, requireUserIdle);
        var outcomes = new List<MemoryCleanProcessOutcome>(selection.CandidateCount);
        var skipCounts = new Dictionary<string, int>(StringComparer.Ordinal);

        void CountSkip(string reason) =>
            skipCounts[reason] = skipCounts.TryGetValue(reason, out var count) ? count + 1 : 1;

        var trimmed = 0;
        long releasedTotal = 0;
        string? journalPath = null;

        if (!dryRun && selection.CandidateCount > 0)
        {
            var ownJournal = journal ?? MemoryCleanJournal.Create(trigger: "cli-memclean");
            journalPath = ownJournal.FilePath;

            try
            {
                foreach (var candidate in selection.Candidates)
                {
                    // before 在动它之前重新读一次：筛选与修剪之间的几十毫秒里它可能变过。
                    var freshSample = _readWorkingSet(candidate.Pid);
                    var beforeBytes = freshSample.Ok ? freshSample.Bytes : candidate.WorkingSetBytes;

                    // 先落盘意图，再动进程（崩溃时文件里留下"我打算剪谁"）。
                    ownJournal.RecordAttempt(candidate.Snapshot, beforeBytes);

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
                        ownJournal.RecordSkipped(candidate.Snapshot, beforeBytes, reason, ex.GetType().Name + ": " + ex.Message);
                        outcomes.Add(Outcome(candidate, beforeBytes, null, null, "skipped", reason, ex.GetType().Name));
                        continue;
                    }

                    if (!trim.Ok)
                    {
                        var reason = trim.Error.Token();
                        CountSkip(reason);
                        ownJournal.RecordSkipped(candidate.Snapshot, beforeBytes, reason, trim.Detail);
                        outcomes.Add(Outcome(candidate, beforeBytes, null, null, "skipped", reason, trim.Detail));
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

                    ownJournal.RecordTrimmed(candidate.Snapshot, beforeBytes, afterBytes, released);
                    outcomes.Add(Outcome(candidate, beforeBytes, afterBytes, released, "trimmed", null, null));
                }
            }
            finally
            {
                ownJournal.Close("completed");
            }
        }

        var after = MemoryStatus.Sample();
        var finishedAtUtc = DateTime.UtcNow;

        var standby = StandbyPurgeResult.NotRequested();
        if (requestStandbyPurge)
        {
            standby = (purger ?? NtSetSystemInformationPurger.Default).PurgeLowPriorityStandby();
        }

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
            // 系统差值是"整机"视角：别的进程同时在分配/释放，它和进程级 Σ 本来就不会相等。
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
        };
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
            // 现在自己算一次：窗口矩形是否覆盖整个监视器（容差 2px，与 T3 的判据同源）。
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

    /// <summary>窗口矩形是否覆盖整个监视器（全屏判定，容差 2px）。拿不到矩形/监视器信息就返回 false。</summary>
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
