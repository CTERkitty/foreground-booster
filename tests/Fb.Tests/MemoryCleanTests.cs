using System.Reflection;
using System.Text.Json;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T7（内存清理）测试。全是**纯逻辑**用例：候选筛选、冷却期、截断、日志格式、not-admin 降级。
/// 唯一碰真实进程的两条只读并只作用于**本进程自己**，绝不修剪任何别人的进程。
/// </summary>
internal static class MemoryCleanTests
{
    // ------------------------------------------------------------------
    // 探针注入：让"测试机上恰好有个 dwm""用户此刻恰好在打字"不再影响结论
    // ------------------------------------------------------------------

    private sealed class FakeControl : IProcessControl
    {
        private readonly Dictionary<int, WorkingSetTrimResult> _results = new();

        public List<ProcessTarget> TrimCalls { get; } = new();

        public FakeControl With(int pid, WorkingSetTrimResult result)
        {
            _results[pid] = result;
            return this;
        }

        public WorkingSetTrimResult TrimWorkingSet(ProcessTarget target)
        {
            TrimCalls.Add(target);
            return _results.TryGetValue(target.Pid, out var result) ? result : WorkingSetTrimResult.Success();
        }

        public bool VerifyIdentity(ProcessTarget target, out ProcessControlError error)
        {
            error = ProcessControlError.None;
            return true;
        }

        public SnapshotReadResult ReadSnapshot(ProcessTarget target) => throw new NotSupportedException();

        public FieldReadResult Read(ProcessTarget target, ProcessField field) => throw new NotSupportedException();

        public FieldApplyResult Apply(ProcessTarget target, ProcessField field, FieldValue value) => throw new NotSupportedException();

        public FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue before) => throw new NotSupportedException();

        public FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue before, FieldValue expectedCurrent) =>
            throw new NotSupportedException();
    }

    private static ProcessSnapshot Snap(
        int pid,
        string name,
        long workingSetMb,
        int sessionId = 1,
        bool? isCritical = false,
        ProcessClassification classification = ProcessClassification.Normal,
        long creationFileTime = 0x1234_5678,
        string? path = null) =>
        new()
        {
            Pid = pid,
            Name = name,
            Path = path ?? "C:\\test\\" + name + ".exe",
            SessionId = sessionId,
            IsCritical = isCritical,
            Classification = classification,
            CreateTimeUtc = DateTime.UtcNow.AddMinutes(-90),
            CreationFileTime = creationFileTime,
            Usable = true,
        };

    /// <summary>工作集从参数字典读，其它一切走固定探针。</summary>
    /// <param name="steps">
    /// 步骤执行器。<b>默认就是假的</b>——真实实现会调 <c>NtSetSystemInformation</c> /
    /// <c>SetSystemFileCacheSize</c>，而本机开发会话是提升过的令牌（Acquire 会成功），
    /// 走真实实现等于"跑一次测试就动一次内核状态"。测试一律用 <see cref="FakeStepNative"/>。
    /// </param>
    private static MemoryCleaner Cleaner(
        IReadOnlyDictionary<int, long> workingSetsMb,
        FakeControl? control = null,
        int? foregroundPid = null,
        double idleMinutes = 30,
        FakeStepNative? steps = null) =>
        new(
            control,
            pid => workingSetsMb.TryGetValue(pid, out var mb)
                ? new WorkingSetSample(true, mb * 1024L * 1024L, null)
                : new WorkingSetSample(false, 0, "gone"),
            () => new ForegroundSample(true, foregroundPid, null, "test"),
            () => new IdleSample(true, (uint)(idleMinutes * 60_000), "test"),
            steps ?? new FakeStepNative());

    private static MemoryCleanOptions Options(
        int thresholdMb = 300,
        int maxProcesses = 30,
        double idleMinutes = 5) =>
        new()
        {
            ThresholdMb = thresholdMb,
            MaxProcesses = maxProcesses,
            IdleMinutes = (int)idleMinutes,
        };

    // ------------------------------------------------------------------
    // 1. 参数钳制
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryOptionsClampToDocumentedRanges()
    {
        var clamped = new MemoryCleanOptions
        {
            ThresholdMb = 5,
            IdleMinutes = 0,
            MaxProcesses = 500,
            ThresholdPercent = 10,
            IntervalMinutes = 5,
        }.Clamped();

        Assert.Equal(50, clamped.ThresholdMb);
        Assert.Equal(1, clamped.IdleMinutes);
        Assert.Equal(100, clamped.MaxProcesses);
        Assert.Equal(60, clamped.ThresholdPercent);
        Assert.Equal(10, clamped.IntervalMinutes);
        Assert.True(clamped.ClampNotes.Count >= 4, "每次钳制都应留下一条可读说明");

        // 0 = 关闭，不能被钳成 10（那会把"默认关闭"变成"每 10 分钟跑一次"）。
        var off = new MemoryCleanOptions { IntervalMinutes = 0 }.Clamped();
        Assert.Equal(0, off.IntervalMinutes);

        // 上界
        var high = new MemoryCleanOptions
        {
            ThresholdMb = 9000,
            IdleMinutes = 999,
            MaxProcesses = 1,
            ThresholdPercent = 99,
            IntervalMinutes = 9999,
        }.Clamped();
        Assert.Equal(2000, high.ThresholdMb);
        Assert.Equal(30, high.IdleMinutes);
        Assert.Equal(5, high.MaxProcesses);
        Assert.Equal(95, high.ThresholdPercent);
        Assert.Equal(240, high.IntervalMinutes);
    }

    // ------------------------------------------------------------------
    // 2. 冷却期：固定 30 分钟，且没有配置入口
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryCooldownIsFixedThirtyMinutesAndNotConfigurable()
    {
        Assert.Equal(30, MemoryCleanScheduler.CooldownMinutes);
        Assert.Equal(TimeSpan.FromMinutes(30), MemoryCleanScheduler.Cooldown);

        // 反射证明"不可配置"：Options 上没有 cooldown 字段，内存清理的配置模型里也没有。
        var offenders = typeof(MemoryCleanOptions)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .Where(n => n.Contains("cooldown", StringComparison.OrdinalIgnoreCase))
            .ToList();

        Assert.Equal(0, offenders.Count);
    }

    [Test]
    public static void MemorySchedulerBlocksInsideCooldown()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var scheduler = new MemoryCleanScheduler(
            new MemoryCleanOptions { ThresholdPercent = 60 },
            store: null,
            cleaner: Cleaner(new Dictionary<int, long>()),
            clock: () => now,
            lastRunUtc: now.AddMinutes(-4));

        var decision = scheduler.Evaluate(new MemoryStatus(true, 32L << 30, 1L << 30, 99, now, 0), now);

        Assert.False(decision.ShouldRun);
        Assert.Equal("cooling", decision.BlockedReason);
        Assert.Equal("skipped:cooling", decision.SkipToken);
        Assert.NotNull(decision.CooldownRemaining);
        Assert.True(decision.CooldownRemaining!.Value.TotalMinutes is > 25.9 and < 26.1);
    }

    [Test]
    public static void MemorySchedulerRunsOnThresholdAfterCooldown()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var scheduler = new MemoryCleanScheduler(
            new MemoryCleanOptions { ThresholdPercent = 85 },
            store: null,
            cleaner: Cleaner(new Dictionary<int, long>()),
            clock: () => now,
            lastRunUtc: now.AddMinutes(-31));

        var decision = scheduler.Evaluate(new MemoryStatus(true, 32L << 30, 1L << 30, 90, now, 0), now);

        Assert.True(decision.ShouldRun);
        Assert.Equal("threshold", decision.Trigger);
    }

    [Test]
    public static void MemorySchedulerRunsOnIntervalWhenThresholdNotReached()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var scheduler = new MemoryCleanScheduler(
            new MemoryCleanOptions { ThresholdPercent = 95, IntervalMinutes = 45 },
            store: null,
            cleaner: Cleaner(new Dictionary<int, long>()),
            clock: () => now,
            lastRunUtc: now.AddMinutes(-46));

        var decision = scheduler.Evaluate(new MemoryStatus(true, 32L << 30, 18L << 30, 50, now, 0), now);

        Assert.True(decision.ShouldRun);
        Assert.Equal("interval", decision.Trigger);
    }

    [Test]
    public static void MemorySchedulerIdleWhenIntervalOff()
    {
        var now = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
        var scheduler = new MemoryCleanScheduler(
            new MemoryCleanOptions { ThresholdPercent = 95, IntervalMinutes = 0 },
            store: null,
            cleaner: Cleaner(new Dictionary<int, long>()),
            clock: () => now,
            lastRunUtc: now.AddHours(-6));

        var decision = scheduler.Evaluate(new MemoryStatus(true, 32L << 30, 18L << 30, 50, now, 0), now);

        Assert.False(decision.ShouldRun);
        Assert.Equal("not-due", decision.BlockedReason);
    }

    // ------------------------------------------------------------------
    // 3. 候选筛选（唯一入口）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryCandidatesExcludeSession0CriticalForegroundWhitelistAndSelf()
    {
        var snapshots = new[]
        {
            Snap(1000, "svchost", 900, sessionId: 0),                                        // session0
            Snap(1001, "dwm", 900, classification: ProcessClassification.Whitelist),          // 白名单
            Snap(1002, "lsass", 900, isCritical: true),                                       // 关键进程
            Snap(1003, "myapp", 900),                                                         // ← 唯一候选
            Snap(1004, "chrome", 900),                                                        // 前台
            Snap(Environment.ProcessId, "fb.tests", 900),                                     // 自己
            Snap(1005, "audiodg", 900, classification: ProcessClassification.System),         // System 分类
        };

        var sets = new Dictionary<int, long>
        {
            [1000] = 900, [1001] = 900, [1002] = 900, [1003] = 900, [1004] = 900, [1005] = 900,
            [Environment.ProcessId] = 900,
        };

        var selection = Cleaner(sets, foregroundPid: 1004).SelectCandidates(Options(), snapshots);

        Assert.Equal(1, selection.CandidateCount);
        Assert.Equal(1003, selection.Candidates[0].Pid);
        Assert.Equal(7, selection.ScannedProcesses);
        Assert.Equal(1, selection.ExcludedCounts["session0"]);
        // dwm(Whitelist) 与 audiodg(System) 都归同一个 whitelist 门："非 Normal 一律不动"。
        Assert.Equal(2, selection.ExcludedCounts["whitelist"]);
        Assert.Equal(1, selection.ExcludedCounts["critical"]);
        Assert.Equal(1, selection.ExcludedCounts["foreground"]);
        Assert.Equal(1, selection.ExcludedCounts["self"]);
        Assert.Equal(1004, selection.ForegroundPid);
    }

    [Test]
    public static void MemoryCandidatesRequireIdentityAndMinimumSize()
    {
        var snapshots = new[]
        {
            Snap(2001, "no-identity", 900, creationFileTime: 0),
            Snap(2002, "tiny", 299),          // 299MB < 300MB 阈值
            Snap(2003, "exactly-at-threshold", 300), // 阈值是"大于"，等于也不算
            Snap(2004, "just-over", 301),     // ← 唯一候选
        };

        var sets = new Dictionary<int, long> { [2001] = 900, [2002] = 299, [2003] = 300, [2004] = 301 };
        var selection = Cleaner(sets, foregroundPid: null).SelectCandidates(Options(thresholdMb: 300), snapshots);

        Assert.Equal(1, selection.CandidateCount);
        Assert.Equal(2004, selection.Candidates[0].Pid);
        Assert.Equal(1, selection.ExcludedCounts["no-identity"]);
        Assert.Equal(2, selection.ExcludedCounts["small"]);
    }

    [Test]
    public static void MemoryCandidatesSkipEveryoneWhenUserIsActive()
    {
        var snapshots = new[] { Snap(3001, "big", 900), Snap(3002, "bigger", 1200) };
        var sets = new Dictionary<int, long> { [3001] = 900, [3002] = 1200 };

        // 空闲 0.5 分钟 < 要求的 5 分钟 → 用户正在用，一个都不碰。
        var active = Cleaner(sets, idleMinutes: 0.5).SelectCandidates(Options(idleMinutes: 5), snapshots);
        Assert.Equal(0, active.CandidateCount);
        Assert.True(active.UserActive);
        Assert.Equal(2, active.ExcludedCounts["user-active"]);

        // 空闲 30 分钟 → 正常入选。
        var idle = Cleaner(sets, idleMinutes: 30).SelectCandidates(Options(idleMinutes: 5), snapshots);
        Assert.Equal(2, idle.CandidateCount);
        Assert.False(idle.UserActive);
    }

    [Test]
    public static void MemoryCandidatesIgnoreIdleGateOnManualTrigger()
    {
        var snapshots = new[] { Snap(3101, "manual-big", 900), Snap(3102, "manual-bigger", 1200) };
        var sets = new Dictionary<int, long> { [3101] = 900, [3102] = 1200 };
        var cleaner = Cleaner(sets, idleMinutes: 0.5);

        // 用户正在用（空闲 0.5 分钟 < 门槛 5 分钟），但这是手动触发：用户明确表达了意图。
        var manual = cleaner.SelectCandidates(Options(idleMinutes: 5), snapshots, onlyPids: null, requireUserIdle: false);

        Assert.Equal(2, manual.CandidateCount);
        // 门槛不生效，但 userActive 仍要如实算出来（UI 要显示"用户活跃中，本次手动清理不受此限制"）。
        Assert.True(manual.UserActive);
        Assert.Equal(0.5, manual.UserIdleMinutes);
        Assert.False(manual.ExcludedCounts.ContainsKey("user-active"));

        // Clean 必须把 requireUserIdle 透传到筛选（否则 CLI 传了也白传）。
        var result = cleaner.Clean(Options(idleMinutes: 5), dryRun: true, snapshots: snapshots, requireUserIdle: false);
        Assert.Equal(2, result.CandidateCount);
        Assert.True(result.UserActive);
    }

    [Test]
    public static void MemoryCandidatesKeepIdleGateOnScheduledTrigger()
    {
        var snapshots = new[] { Snap(3201, "scheduled-big", 900), Snap(3202, "scheduled-bigger", 1200) };
        var sets = new Dictionary<int, long> { [3201] = 900, [3202] = 1200 };

        // 同一个活跃用户、同一批进程：自动触发（定时/阈值）必须一个都不碰。
        var scheduled = Cleaner(sets, idleMinutes: 0.5)
            .SelectCandidates(Options(idleMinutes: 5), snapshots, onlyPids: null, requireUserIdle: true);

        Assert.Equal(0, scheduled.CandidateCount);
        Assert.True(scheduled.UserActive);
        Assert.Equal(2, scheduled.ExcludedCounts["user-active"]);
    }

    [Test]
    public static void MemoryCandidatesSortDescendingAndTruncateToMaxProcesses()
    {
        var snapshots = Enumerable.Range(0, 7)
            .Select(i => Snap(4000 + i, "p" + i, 400 + i * 100))  // 400..1000 MB
            .ToArray();
        var sets = snapshots.ToDictionary(s => s.Pid, s => (long)(400 + (s.Pid - 4000) * 100));

        var selection = Cleaner(sets, foregroundPid: null)
            .SelectCandidates(Options(maxProcesses: 5), snapshots);

        Assert.Equal(5, selection.CandidateCount);
        Assert.Equal(2, selection.TruncatedByLimit);
        Assert.Equal(1000, selection.Candidates[0].WorkingSetMb);  // 最大的排在第一个
        Assert.Equal(600, selection.Candidates[4].WorkingSetMb);
        for (var i = 1; i < selection.Candidates.Count; i++)
        {
            Assert.True(selection.Candidates[i - 1].WorkingSetBytes > selection.Candidates[i].WorkingSetBytes);
        }
    }

    // ------------------------------------------------------------------
    // 4. 执行
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryCleanDryRunTouchesNothing()
    {
        var control = new FakeControl();
        var snapshots = new[] { Snap(5001, "big", 900), Snap(5002, "bigger", 1500) };
        var sets = new Dictionary<int, long> { [5001] = 900, [5002] = 1500 };
        var cleaner = Cleaner(sets, control);

        var result = cleaner.Clean(Options(), dryRun: true, snapshots: snapshots);

        Assert.Equal(0, control.TrimCalls.Count);
        Assert.Equal(0, result.TrimmedCount);
        Assert.Equal(0, result.Processes.Count);
        Assert.True(result.JournalPath is null);
        Assert.True(result.DryRun);
    }

    [Test]
    public static void MemoryCleanSkipsAccessDeniedAndContinues()
    {
        var directory = NewTempDirectory();
        try
        {
            // 600MB → 修剪后 100MB；access-denied 的那位必须不影响后面那位。
            var reads = new Dictionary<int, long> { [6001] = 600, [6002] = 700 };
            var snapshots = new[] { Snap(6002, "denied", 700), Snap(6001, "ok", 600) };
            var control = new FakeControl()
                .With(6002, WorkingSetTrimResult.Failure(ProcessControlError.AccessDenied, 5, "open-process"));
            var cleaner = Cleaner(reads, control);

            using var journal = MemoryCleanJournal.Create(directory, trigger: "test");
            // 显式注入"不在游戏中"：不注入会落到真实全屏探测 ForegroundProbe.IsForegroundFullscreen，
            // 编排窗口恰好全屏时流水线按"游戏中"降级为 ManagedHeapOnly，TrimCalls 变 0（环境性 flaky）。
            var result = cleaner.Clean(Options(), dryRun: false, journal: journal, snapshots: snapshots, gamePresent: () => false);

            Assert.Equal(2, control.TrimCalls.Count);
            Assert.Equal(1, result.TrimmedCount);
            Assert.Equal(1, result.SkippedCount);
            Assert.Equal(1, result.SkipCounts["access-denied"]);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    // ------------------------------------------------------------------
    // 5. 日志（复用 T4 jsonl，op = mem-clean）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryJournalWritesMemCleanRecordsInT4Format()
    {
        var directory = NewTempDirectory();
        try
        {
            var snapshot = Snap(7001, "journaled", 900, path: "C:\\test\\journaled.exe");
            using (var journal = MemoryCleanJournal.Create(directory, trigger: "test"))
            {
                journal.RecordAttempt(snapshot, 900L * 1024 * 1024);
                journal.RecordTrimmed(snapshot, 900L * 1024 * 1024, 300L * 1024 * 1024, 600L * 1024 * 1024);
                journal.RecordSkipped(snapshot, 900L * 1024 * 1024, "access-denied", "open-process");
                journal.Close("completed");

                var text = File.ReadAllText(journal.FilePath);
                Assert.True(text.Contains("\"op\":\"mem-clean\""), "op 必须是 mem-clean");
                Assert.True(text.Contains("\"released\":629145600"), "released 必须逐条落盘");
                Assert.True(text.Contains("\"result\":\"skipped\""));
                Assert.True(text.Contains("access-denied"));
                Assert.True(text.Contains("\"path\":\"C:\\\\test\\\\journaled.exe\""));

                // 每一行都必须是合法 JSON（T4 的 jsonl 约定）。
                var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                Assert.True(lines.Length >= 5, "head + 3 records + close");
                foreach (var line in lines)
                {
                    using var document = JsonDocument.Parse(line);
                    Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
                }
            }
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    // ------------------------------------------------------------------
    // 6. 真实系统调用（只读 / 只影响本进程自己）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryStatusSampleReadsRealNumbers()
    {
        var status = MemoryStatus.Sample();
        Assert.True(status.Ok);
        Assert.True(status.TotalBytes > 0);
        Assert.True(status.AvailBytes > 0);
        Assert.True(status.AvailBytes <= status.TotalBytes);
        Assert.True(status.LoadPercent is >= 0 and <= 100);
    }

    [Test]
    public static void MemoryTryReadWorkingSetReadsOwnProcess()
    {
        Assert.True(
            MemoryCleaner.TryReadWorkingSet(Environment.ProcessId, out var bytes, out var reason),
            "读取自身工作集不应失败：" + reason);
        Assert.True(bytes > 0);
    }

    [Test]
    public static void MemoryStandbyPurgerReturnsNotAdminWithoutThrowing()
    {
        // 命令值必须与 phnt 的 SYSTEM_MEMORY_LIST_COMMAND 一致：5 = 低优先级 standby。
        // 这就是 2026-11 那个"注释说低优先级、代码写 4（其实是清空全部）"的 bug 的回归防线。
        Assert.Equal(5, NtSetSystemInformationPurger.LowPriorityStandbyCommand);

        // 真实实现只在"注定失败"的路径上才允许被调用：令牌提升过时它会**真的清一次** standby list，
        // 而跑单元测试不该改开发机的系统状态（本机的开发会话就是提升过的）。
        if (Environment.IsPrivilegedProcess)
        {
            return;
        }

        var result = NtSetSystemInformationPurger.Default.PurgeLowPriorityStandby();

        Assert.Equal(StandbyPurgeOutcome.NotAdmin, result.Outcome);
        Assert.Equal("not-admin", result.Token);
        Assert.Equal(unchecked((int)0xC0000061), result.NtStatus);
        Assert.False(result.Outcome == StandbyPurgeOutcome.Failed && result.Token.Length == 0);
    }

    // ------------------------------------------------------------------
    // 工具
    // ------------------------------------------------------------------

    private static string NewTempDirectory()
    {
        // 不用 Path.GetTempPath()：agent 沙箱拒写 %TEMP%。
        var directory = Path.Combine(AppContext.BaseDirectory, "_memcleantest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // 清理失败不影响断言结论。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>
/// 假的步骤执行器（<c>MemoryCleanTests</c> / <c>MemoryCleanGateTests</c> 共用）。
///
/// <para>
/// 必要性与"可注入的 <see cref="IStandbyPurger"/>"同源，但更硬一层：真实的
/// <see cref="WindowsMemoryStepNative"/> 会调 <c>NtSetSystemInformation</c> /
/// <c>SetSystemFileCacheSize</c>，而在**提升过令牌**的开发会话里（本机就是）特权
/// Acquire 会成功，于是它们真的会执行——那意味着"跑一次单元测试就改一次开发机的内核状态"。
/// 所以测试路径上的 <see cref="MemoryCleaner"/> 一律注入本替身。
/// </para>
/// </summary>
internal sealed class FakeStepNative : IMemoryStepNative
{
    private readonly Dictionary<MemoryCleanStep, int> _statuses = new();
    private readonly List<string>? _timeline;

    /// <param name="timeline">
    /// 可选共享时间线：每执行一步就往里写一笔。用来证明"五步的真实**执行**顺序"
    /// （而不只是计划顺序）——把本替身、<c>PipelineControl</c> 与 <c>FakePurger</c>
    /// 接到同一个 <c>List&lt;string&gt;</c> 上即可。
    /// </param>
    public FakeStepNative(List<string>? timeline = null) => _timeline = timeline;

    /// <summary>按调用顺序记录的步骤（用来断言顺序与"没被调用"）。</summary>
    public List<MemoryCleanStep> Calls { get; } = new();

    /// <summary>覆盖某一步的返回状态码（默认 0 = 成功）。</summary>
    public FakeStepNative With(MemoryCleanStep step, int status)
    {
        _statuses[step] = status;
        return this;
    }

    public int Execute(MemoryCleanStep step)
    {
        Calls.Add(step);
        _timeline?.Add(MemoryStepResult.NameOf(step));
        return _statuses.TryGetValue(step, out var status) ? status : 0;
    }
}
