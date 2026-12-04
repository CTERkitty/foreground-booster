using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// M6「手动清理激进档」的测试：分档（手动 <c>cmd=4</c> / 自动 <c>cmd=5</c>）、手动放开候选限制、
/// 安全保护一条都不放开、以及"权限不足时如实报 permission-denied、绝不假装成功"。
///
/// <para>
/// <b>全部注入替身</b>：真实的 <see cref="NtSetSystemInformationPurger"/> 在提升过的令牌下
/// （本机开发会话就是）会**真的清一次 standby list**，<see cref="WindowsMemoryStepNative"/>
/// 会真的改内核状态。这些用例一律走 <see cref="FakeStepNative"/> / 本文件的两个 purger 替身，
/// 跑测试绝不动开发机的系统状态（与既有的 MemoryCleanPipelineTests 同一取舍）。
/// </para>
/// </summary>
internal static class MemoryCleanProfileTests
{
    // ------------------------------------------------------------------
    // 注入件
    // ------------------------------------------------------------------

    /// <summary>记录修剪调用；默认全部成功。</summary>
    private sealed class RecordingControl : IProcessControl
    {
        public List<ProcessTarget> TrimCalls { get; } = new();

        public WorkingSetTrimResult TrimWorkingSet(ProcessTarget target)
        {
            TrimCalls.Add(target);
            return WorkingSetTrimResult.Success();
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

    /// <summary>记录**调用了哪一档**的 purger。（"两档走的是不同命令"这件事必须可断言，不能靠读代码相信。）</summary>
    private sealed class RecordingPurger : IStandbyPurger
    {
        private readonly int _lowStatus;
        private readonly int _allStatus;

        public RecordingPurger(int lowStatus = 0, int allStatus = 0)
        {
            _lowStatus = lowStatus;
            _allStatus = allStatus;
        }

        public int LowPriorityCalls { get; private set; }

        public int AllCalls { get; private set; }

        public bool IsAvailable => true;

        public StandbyPurgeResult PurgeLowPriorityStandby()
        {
            LowPriorityCalls++;
            return _lowStatus == 0
                ? StandbyPurgeResult.Purged()
                : StandbyPurgeResult.Failure(_lowStatus, "low-priority-standby-list:rejected");
        }

        public StandbyPurgeResult PurgeAllStandby()
        {
            AllCalls++;
            return _allStatus == 0
                ? StandbyPurgeResult.PurgedAll()
                : StandbyPurgeResult.Failure(_allStatus, "all-standby-list:rejected");
        }
    }

    /// <summary>
    /// 只实现了旧契约（<see cref="IStandbyPurger.PurgeLowPriorityStandby"/>）的替身：
    /// 刻意**不覆写** <see cref="IStandbyPurger.PurgeAllStandby"/>，用来验证接口默认实现
    /// 是"如实说做不到"而不是"静默按低优先级清一遍再报成功"。
    /// </summary>
    private sealed class LegacyPurger : IStandbyPurger
    {
        public int LowPriorityCalls { get; private set; }

        public bool IsAvailable => true;

        public StandbyPurgeResult PurgeLowPriorityStandby()
        {
            LowPriorityCalls++;
            return StandbyPurgeResult.Purged();
        }
    }

    // ------------------------------------------------------------------
    // 辅助
    // ------------------------------------------------------------------

    private static ProcessSnapshot Snap(
        int pid,
        string name,
        int sessionId = 1,
        bool? isCritical = false,
        ProcessClassification classification = ProcessClassification.Normal,
        long creationFileTime = 0x1234_5678) =>
        new()
        {
            Pid = pid,
            Name = name,
            Path = "C:\\test\\" + name + ".exe",
            SessionId = sessionId,
            IsCritical = isCritical,
            Classification = classification,
            CreateTimeUtc = DateTime.UtcNow.AddMinutes(-90),
            CreationFileTime = creationFileTime,
            Usable = true,
        };

    private static MemoryCleanOptions Options(int thresholdMb = 300, int maxProcesses = 30) =>
        new() { ThresholdMb = thresholdMb, MaxProcesses = maxProcesses, IdleMinutes = 5 };

    /// <summary>
    /// 工作集按 pid 从字典读；前台固定 4242、键鼠空闲 0.5 分钟（**用户正在用电脑**）。
    /// 后者是刻意的：手动档必须在这种状态下照常清理（<c>requireUserIdle: false</c>）。
    /// </summary>
    private static MemoryCleaner Cleaner(
        IReadOnlyDictionary<int, long> workingSetsMb,
        IProcessControl? control = null) =>
        new(
            control,
            pid => workingSetsMb.TryGetValue(pid, out var mb)
                ? new WorkingSetSample(true, mb * 1024L * 1024L, null)
                : new WorkingSetSample(false, 0, "gone"),
            () => new ForegroundSample(true, 4242, null, "test"),
            () => new IdleSample(true, 30_000, "test"),
            new FakeStepNative());

    private static void NoWait(int milliseconds)
    {
        // 测试不真睡：等待的"发生时点"由 pipeline 的顺序断言覆盖，不需要真实延迟。
    }

    // ------------------------------------------------------------------
    // 一、分档：手动 cmd=4（清全部）/ 自动 cmd=5（只清低优先级）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryManualProfilePurgesAllStandbyWhileAutomaticKeepsLowPriority()
    {
        var snapshots = new[] { Snap(11_001, "worker") };
        var sets = new Dictionary<int, long> { [11_001] = 900 };
        var options = Options();

        // ① 手动（激进档）：清**全部** standby，且不要求调用方显式请求。
        var manualPurger = new RecordingPurger();
        var manual = Cleaner(sets)
            .Clean(
                options,
                snapshots: snapshots,
                requireUserIdle: false,
                requestStandbyPurge: false,          // 激进档自己请求 —— 用户点了按钮就是要立竿见影
                purger: manualPurger,
                profile: MemoryCleanProfile.Aggressive,
                gamePresent: () => false,
                wait: NoWait);

        Assert.Equal(1, manualPurger.AllCalls);
        Assert.Equal(0, manualPurger.LowPriorityCalls);
        Assert.Equal(4, manual.StandbyCommand);
        Assert.Equal(MemoryCleanProfiles.AggressiveToken, manual.Profile);
        Assert.Equal(StandbyPurgeOutcome.Purged, manual.Standby.Outcome);
        Assert.Equal("all-standby-list", manual.Standby.Detail);

        // ② 自动（保守档 + 显式请求）：只清低优先级，命令值必须是 5。
        var autoPurger = new RecordingPurger();
        var auto = Cleaner(sets)
            .Clean(
                options,
                snapshots: snapshots,
                requireUserIdle: true,
                requestStandbyPurge: true,
                purger: autoPurger,
                profile: MemoryCleanProfile.Conservative,
                gamePresent: () => false,
                wait: NoWait);

        Assert.Equal(0, autoPurger.AllCalls);
        Assert.Equal(1, autoPurger.LowPriorityCalls);
        Assert.Equal(5, auto.StandbyCommand);
        Assert.Equal(MemoryCleanProfiles.ConservativeToken, auto.Profile);
        Assert.Equal("low-priority-standby-list", auto.Standby.Detail);

        // ③ 自动（保守档、没请求）：一步都不碰 standby —— 既有语义一个字都没变。
        var idlePurger = new RecordingPurger();
        var untouched = Cleaner(sets)
            .Clean(
                options,
                snapshots: snapshots,
                requireUserIdle: true,
                requestStandbyPurge: false,
                purger: idlePurger,
                gamePresent: () => false,
                wait: NoWait);

        Assert.Equal(0, idlePurger.AllCalls);
        Assert.Equal(0, idlePurger.LowPriorityCalls);
        Assert.Equal(5, untouched.StandbyCommand);
        Assert.Equal(StandbyPurgeOutcome.NotRequested, untouched.Standby.Outcome);
        Assert.Equal("not-requested", untouched.Steps[^1].Detail);
    }

    // ------------------------------------------------------------------
    // 二、手动放开候选限制（数量上限 + 工作集门槛）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryManualProfileIgnoresMaxProcessesAndSizeThreshold()
    {
        // 7 个"大"进程（400–1000MB）+ 一个 20MB + 一个恰好 1MB。
        var bigMb = new[] { 400, 500, 600, 700, 800, 900, 1000 };
        var snapshots = bigMb
            .Select((mb, index) => Snap(12_000 + index, "big" + index))
            .Append(Snap(12_100, "small-ish"))
            .Append(Snap(12_101, "tiny"))
            .ToArray();

        var sets = new Dictionary<int, long>();
        for (var i = 0; i < bigMb.Length; i++)
        {
            sets[12_000 + i] = bigMb[i];
        }

        sets[12_100] = 20;
        sets[12_101] = 1;

        var options = Options(thresholdMb: 300, maxProcesses: 5);
        var cleaner = Cleaner(sets);

        // 保守档：配置说了算——最多 5 个、300MB 以下全记 small。
        var conservative = cleaner.SelectCandidates(options, snapshots, onlyPids: null, requireUserIdle: false);
        Assert.Equal(5, conservative.CandidateCount);
        Assert.Equal(2, conservative.TruncatedByLimit);
        Assert.Equal(2, conservative.ExcludedCounts["small"]);

        // 激进档（手动）：不设数量上限、门槛降到 1MB —— 20MB 的也进候选，只有 1MB 那个仍被记 small。
        var aggressive = cleaner.SelectCandidates(
            options,
            snapshots,
            onlyPids: null,
            requireUserIdle: false,
            profile: MemoryCleanProfile.Aggressive);

        Assert.Equal(8, aggressive.CandidateCount);
        Assert.Equal(0, aggressive.TruncatedByLimit);
        Assert.Equal(1, aggressive.ExcludedCounts["small"]);
        Assert.True(aggressive.Candidates.Any(c => c.Pid == 12_100), "20MB 的进程在激进档下必须进候选");

        // 生效限制必须被如实带出来（UI/CLI 显示的就是这两个数，不是配置里的 300/5）。
        var result = cleaner.Clean(
            options,
            dryRun: true,
            snapshots: snapshots,
            requireUserIdle: false,
            profile: MemoryCleanProfile.Aggressive);

        Assert.Equal(MemoryCleanProfiles.AggressiveThresholdMb, result.EffectiveThresholdMb);
        Assert.Equal(MemoryCleanProfiles.AggressiveMaxProcesses, result.EffectiveMaxProcesses);
        Assert.True(result.EffectiveMaxProcessesUnlimited);
        Assert.Equal(8, result.CandidateCount);
    }

    // ------------------------------------------------------------------
    // 三、安全保护一条都不放开
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryManualProfileKeepsEverySafetyFilterIntact()
    {
        var snapshots = new[]
        {
            Snap(13_001, "svchost", sessionId: 0),                                        // session 0
            Snap(13_002, "lsass", isCritical: true),                                      // 关键进程
            Snap(13_003, "dwm", classification: ProcessClassification.Whitelist),          // 白名单
            Snap(13_004, "audiodg", classification: ProcessClassification.System),         // 系统分类
            Snap(13_005, "chrome"),                                                       // 前台（下面的探针把它设为前台进程）
            Snap(13_006, "no-identity", creationFileTime: 0),                              // 拿不到创建时间
            Snap(Environment.ProcessId, "fb.tests"),                                       // 自己
            Snap(13_007, "normal-a"),                                                     // ← 候选
            Snap(13_008, "normal-b"),                                                     // ← 候选
        };

        var sets = new Dictionary<int, long>();
        foreach (var snapshot in snapshots)
        {
            sets[snapshot.Pid] = 900;
        }

        // 前台探针固定 4242：这里显式把 13_005 当作前台进程（与探针一致）来验证 foreground 门仍生效。
        var cleaner = new MemoryCleaner(
            null,
            pid => sets.TryGetValue(pid, out var mb)
                ? new WorkingSetSample(true, mb * 1024L * 1024L, null)
                : new WorkingSetSample(false, 0, "gone"),
            () => new ForegroundSample(true, 13_005, null, "test"),
            () => new IdleSample(true, 30_000, "test"),
            new FakeStepNative());

        var options = Options();

        var conservative = cleaner.SelectCandidates(options, snapshots, onlyPids: null, requireUserIdle: false);
        var aggressive = cleaner.SelectCandidates(
            options,
            snapshots,
            onlyPids: null,
            requireUserIdle: false,
            profile: MemoryCleanProfile.Aggressive);

        // 两档选出的是**同一批**候选：放开的只有数量与工作集门槛，安全筛选一个都没动。
        // 工作集并列时排序不保证稳定，所以按 pid 排序后比集合（不钉顺序）。
        Assert.Equal(2, conservative.CandidateCount);
        Assert.Equal(2, aggressive.CandidateCount);
        Assert.Equal(
            string.Join(",", conservative.Candidates.Select(c => c.Pid).OrderBy(pid => pid)),
            string.Join(",", aggressive.Candidates.Select(c => c.Pid).OrderBy(pid => pid)));
        Assert.Equal(
            "13007,13008",
            string.Join(",", aggressive.Candidates.Select(c => c.Pid).OrderBy(pid => pid)));

        foreach (var reason in new[] { "session0", "critical", "whitelist", "foreground", "no-identity", "self" })
        {
            Assert.Equal(
                conservative.ExcludedCounts[reason],
                aggressive.ExcludedCounts[reason]);
            Assert.True(aggressive.ExcludedCounts[reason] >= 1, "这一门必须仍然排除了一些进程：" + reason);
        }

        // whitelist 门同时收 System 分类与 Whitelist 分类（PLAN §3.4：非 Normal 一律不动）。
        Assert.Equal(2, aggressive.ExcludedCounts["whitelist"]);
    }

    [Test]
    public static void MemoryManualProfileStillHonoursOnlyPidScope()
    {
        var snapshots = new[] { Snap(14_001, "inside"), Snap(14_002, "outside") };
        var sets = new Dictionary<int, long> { [14_001] = 900, [14_002] = 900 };
        var control = new RecordingControl();

        var result = Cleaner(sets, control)
            .Clean(
                Options(),
                snapshots: snapshots,
                onlyPids: new[] { 14_001 },
                requireUserIdle: false,
                purger: new RecordingPurger(),
                profile: MemoryCleanProfile.Aggressive,
                gamePresent: () => false,
                wait: NoWait);

        // 激进档**不能**放开作用域：这正是"CleanNow 会修剪真实进程"那次的成因。
        Assert.Equal(1, result.CandidateCount);
        Assert.Equal(14_001, result.Candidates[0].Pid);
        Assert.Equal(1, result.ExcludedCounts["not-selected"]);
        Assert.Equal(1, control.TrimCalls.Count);
        Assert.Equal(14_001, control.TrimCalls[0].Pid);
    }

    // ------------------------------------------------------------------
    // 四、非管理员：如实报 permission-denied，不假装成功、不中断整轮
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryDeniedAllStandbyIsReportedAsPermissionDeniedWithoutPretendingSuccess()
    {
        var snapshots = new[] { Snap(15_001, "worker") };
        var sets = new Dictionary<int, long> { [15_001] = 900 };

        // 清全部 standby 需要 SeProfileSingleProcessPrivilege：非管理员令牌里根本没有它，
        // 真实实现会返回 STATUS_PRIVILEGE_NOT_HELD (0xC0000061)。这里用替身注入同一个码。
        var purger = new RecordingPurger(allStatus: unchecked((int)0xC0000061));
        var steps = new FakeStepNative();

        var result = new MemoryCleaner(
            new RecordingControl(),
            pid => sets.TryGetValue(pid, out var mb) ? new WorkingSetSample(true, mb * 1024L * 1024L, null) : new WorkingSetSample(false, 0, "gone"),
            () => new ForegroundSample(true, 4242, null, "test"),
            () => new IdleSample(true, 30_000, "test"),
            steps)
            .Clean(
                Options(),
                snapshots: snapshots,
                requireUserIdle: false,
                purger: purger,
                profile: MemoryCleanProfile.Aggressive,
                gamePresent: () => false,
                wait: NoWait);

        var standby = result.Steps.Single(s => s.Step == nameof(MemoryCleanStep.StandbyLists));

        // ① 分类必须是 permission-denied（不是 succeeded、也不是笼统的 failed）。
        Assert.Equal(MemoryStepState.PermissionDenied, standby.State);
        Assert.Equal("permission-denied", standby.StateToken);
        Assert.Equal(unchecked((int)0xC0000061), standby.NativeStatus);

        // ② 结果里的契约字段（UI 靠它提示"以管理员重启"）。
        Assert.Equal(StandbyPurgeOutcome.NotAdmin, result.Standby.Outcome);
        Assert.Equal("not-admin", result.Standby.Token);
        Assert.True(result.StandbyPermissionDenied);

        // ③ **绝不假装成功**：失败没有被吞掉。
        Assert.False(result.Standby.Ok);
        Assert.True(steps.Calls.Count >= 3, "其余步骤必须照常执行（一个步骤失败不中断整轮）");
        Assert.True(result.TrimmedCount >= 1, "standby 没权限不影响工作集修剪");
    }

    [Test]
    public static void MemoryPurgerWithoutAllStandbySupportSaysSoInsteadOfFakingSuccess()
    {
        // 只实现旧契约的替身：默认接口实现必须**如实说做不到**。
        // 注意必须**经接口类型**调用：默认接口成员不是实现类的成员，用具体类型调根本编译不过
        // （这条 C# 规则本身也顺带证明了默认实现只对"接口视角"生效）。
        var concrete = new LegacyPurger();
        IStandbyPurger legacy = concrete;
        var all = legacy.PurgeAllStandby();

        Assert.Equal(StandbyPurgeOutcome.Failed, all.Outcome);
        Assert.Equal("unsupported", all.Token);
        // MemoryNativeMethods 是 internal，但测试程序集有 InternalsVisibleTo（见 Fb.Core/Memory/InternalsVisibleToTests.cs）。
        Assert.Equal(MemoryNativeMethods.StatusNotSupported, all.NtStatus);
        Assert.False(all.Ok);

        // 低优先级那一档不受影响。
        Assert.True(legacy.PurgeLowPriorityStandby().Ok);
        Assert.Equal(1, concrete.LowPriorityCalls);

        // 走一轮：激进档 + 这种 purger → 结果里是"失败"，而不是"已清全部"。
        var snapshots = new[] { Snap(16_001, "worker") };
        var sets = new Dictionary<int, long> { [16_001] = 900 };

        var result = Cleaner(sets)
            .Clean(
                Options(),
                snapshots: snapshots,
                requireUserIdle: false,
                purger: legacy,
                profile: MemoryCleanProfile.Aggressive,
                gamePresent: () => false,
                wait: NoWait);

        Assert.Equal(StandbyPurgeOutcome.Failed, result.Standby.Outcome);
        Assert.False(result.StandbyPermissionDenied);   // 不是权限问题，就别往权限上推
        Assert.Equal("unsupported", result.Steps.Single(s => s.Step == nameof(MemoryCleanStep.StandbyLists)).StateToken);
    }

    // ------------------------------------------------------------------
    // 五、效果可见：系统可用内存的前后变化必须被带出来（不是只报进程级 Σ）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryManualProfileSurfacesSystemLevelBeforeAndAfter()
    {
        var snapshots = new[] { Snap(17_001, "worker") };
        var sets = new Dictionary<int, long> { [17_001] = 900 };

        // 采样序列：清理前三次读数取中位数、清理后三次又取中位数。
        // 3.00GB → 7.00GB 的变化必须原样出现在 Before/After 与 SystemDeltaBytes 上。
        long[] avail = { 3L << 30, 3L << 30, 3L << 30, 7L << 30, 7L << 30, 7L << 30 };
        var index = 0;

        var result = Cleaner(sets)
            .Clean(
                Options(),
                snapshots: snapshots,
                requireUserIdle: false,
                purger: new RecordingPurger(),
                profile: MemoryCleanProfile.Aggressive,
                gamePresent: () => false,
                wait: NoWait,
                sampler: () => new MemoryStatus(true, 16L << 30, avail[index++ % avail.Length], 50, DateTime.UtcNow, 0));

        Assert.True(result.Before.Ok);
        Assert.True(result.After.Ok);
        Assert.Equal(3L << 30, result.Before.AvailBytes);
        Assert.Equal(7L << 30, result.After.AvailBytes);
        Assert.Equal(4L << 30, result.SystemDeltaBytes);
        Assert.False(result.SamplingUnavailable);
    }

    // ------------------------------------------------------------------
    // 六、真实 native 的"非管理员必然失败"（只在非提升的令牌下才真调）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryRealPurgeAllReturnsNotAdminWithoutPrivilege()
    {
        // 与 MemoryCleanTests.MemoryStandbyPurgerReturnsNotAdminWithoutThrowing 同一取舍：
        // 令牌提升过时调用会**真的清一次全部 standby**，跑单元测试不该改开发机的系统状态。
        if (Environment.IsPrivilegedProcess)
        {
            // 这里能核对的只有"命令值确实是 4"（真实调用留到真机实测里做）。
            Assert.Equal(4, NtSetSystemInformationPurger.AllStandbyCommand);
            return;
        }

        var result = NtSetSystemInformationPurger.Default.PurgeAllStandby();

        Assert.Equal(StandbyPurgeOutcome.NotAdmin, result.Outcome);
        Assert.Equal("not-admin", result.Token);
        Assert.Equal(unchecked((int)0xC0000061), result.NtStatus);
        Assert.False(result.Ok);
    }
}
