using System.Reflection;
using System.Text.Json;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// 2026-11 内存清理**流水线改造**的测试：5 步顺序与 standby 必须在最后、每步如实分类、
/// 中位数采样、全屏降级、dry-run 无副作用、journal 先记意图再执行。
///
/// <para>
/// <b>全部注入替身</b>：真实的 <see cref="WindowsMemoryStepNative"/> 会调
/// <c>NtSetSystemInformation</c> / <c>SetSystemFileCacheSize</c>，而在提升过的令牌下
/// （开发会话就是）它们真的会执行。这些用例一律走 <see cref="FakeStepNative"/> /
/// <see cref="FakePurger"/>，绝不在跑测试时改开发机的内核状态。
/// </para>
/// </summary>
internal static class MemoryCleanPipelineTests
{
    // ------------------------------------------------------------------
    // 注入件
    // ------------------------------------------------------------------

    /// <summary>记录修剪调用、并往共享时间线写一笔（用来证明步骤的真实执行顺序）。</summary>
    private sealed class PipelineControl : IProcessControl
    {
        private readonly List<string>? _timeline;

        public PipelineControl(List<string>? timeline = null) => _timeline = timeline;

        public List<ProcessTarget> TrimCalls { get; } = new();

        public WorkingSetTrimResult TrimWorkingSet(ProcessTarget target)
        {
            _timeline?.Add(MemoryStepResult.NameOf(MemoryCleanStep.WorkingSets));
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

    private sealed class FakePurger : IStandbyPurger
    {
        private readonly List<string>? _timeline;
        private readonly int _status;

        public FakePurger(List<string>? timeline = null, int status = 0)
        {
            _timeline = timeline;
            _status = status;
        }

        public int Calls { get; private set; }

        public bool IsAvailable => true;

        public StandbyPurgeResult PurgeLowPriorityStandby()
        {
            Calls++;
            _timeline?.Add(MemoryStepResult.NameOf(MemoryCleanStep.StandbyLists));
            return _status == 0 ? StandbyPurgeResult.Purged() : StandbyPurgeResult.Failure(_status);
        }
    }

    // ------------------------------------------------------------------
    // 辅助
    // ------------------------------------------------------------------

    private static MemoryCleanOptions Options() => new() { ThresholdMb = 300, MaxProcesses = 30, IdleMinutes = 5 };

    private static ProcessSnapshot[] Snapshots() => new[]
    {
        new ProcessSnapshot
        {
            Pid = 9101,
            Name = "pipelined",
            Path = "C:\\test\\pipelined.exe",
            SessionId = 1,
            IsCritical = false,
            Classification = ProcessClassification.Normal,
            CreateTimeUtc = DateTime.UtcNow.AddMinutes(-90),
            CreationFileTime = 0x1234_5678,
            Usable = true,
        },
    };

    private static MemoryCleaner PipelineCleaner(
        IProcessControl control,
        IMemoryStepNative steps,
        double idleMinutes = 30) =>
        new(
            control,
            _ => new WorkingSetSample(true, 900L * 1024 * 1024, null),
            () => new ForegroundSample(true, 4242, null, "test", IsFullscreen: false, FullscreenKnown: true),
            () => new IdleSample(true, (uint)(idleMinutes * 60_000), "test"),
            steps);

    private static void NoWait(int milliseconds)
    {
        // 测试里不真睡：等待的"发生时点"由 pipeline 的调用顺序证明，不需要真实延迟。
    }

    // ------------------------------------------------------------------
    // 一、步骤顺序：5 步、standby 必须最后
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryPipelineRunsFiveStepsInDocumentedOrderWithStandbyLast()
    {
        var timeline = new List<string>();
        var steps = new FakeStepNative(timeline);
        var control = new PipelineControl(timeline);
        var purger = new FakePurger(timeline);

        var result = PipelineCleaner(control, steps)
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                requestStandbyPurge: true,
                purger: purger,
                gamePresent: () => false,
                wait: NoWait);

        // **执行**顺序（不是计划顺序）：五步一步不少，standby 真的落在最后。
        Assert.Equal(
            "CombinePages,WorkingSets,FileCache,ModifiedPages,StandbyLists",
            string.Join(",", timeline));

        Assert.Equal(5, result.Steps.Count);
        Assert.Equal(5, result.PlannedSteps);
        Assert.Equal(5, result.ExpectedSteps);
        Assert.Equal(1, purger.Calls);
        Assert.Equal(StandbyPurgeOutcome.Purged, result.Standby.Outcome);
        Assert.False(result.Cancelled);
    }

    [Test]
    public static void MemoryPipelineStandbyStepIsSkippedWhenNotRequestedButKeepsItsPlace()
    {
        var steps = new FakeStepNative();
        var control = new PipelineControl();
        var purger = new FakePurger();

        var result = PipelineCleaner(control, steps)
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                requestStandbyPurge: false,
                purger: purger,
                gamePresent: () => false,
                wait: NoWait);

        // 没请求 ≠ 计划里没这一步：standby 仍然是第 5 步，只是如实记 skipped。
        Assert.Equal(5, result.Steps.Count);
        Assert.Equal("StandbyLists", result.Steps[^1].Step);
        Assert.Equal(MemoryStepState.Skipped, result.Steps[^1].State);
        Assert.Equal("not-requested", result.Steps[^1].Detail);
        Assert.Equal(0, purger.Calls);
        Assert.Equal(StandbyPurgeOutcome.NotRequested, result.Standby.Outcome);
    }

    // ------------------------------------------------------------------
    // 二、每步如实分类
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryPipelineClassificationCoversSucceededDeniedUnsupportedFailed()
    {
        var steps = new FakeStepNative()
            .With(MemoryCleanStep.CombinePages, 0)                              // Succeeded
            .With(MemoryCleanStep.FileCache, unchecked((int)0xC0000061))        // PermissionDenied
            .With(MemoryCleanStep.ModifiedPages, unchecked((int)0xC0000010));   // Unsupported

        // standby 走 purger（唯一的 standby 出口），这里让它返回一个"其它失败"。
        var purger = new FakePurger(status: unchecked((int)0xC000000E));

        var result = PipelineCleaner(new PipelineControl(), steps)
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                requestStandbyPurge: true,
                purger: purger,
                gamePresent: () => false,
                wait: NoWait);

        var states = result.Steps.ToDictionary(s => s.Step, s => s.State, StringComparer.Ordinal);

        Assert.Equal(MemoryStepState.Succeeded, states["CombinePages"]);
        Assert.Equal(MemoryStepState.Succeeded, states["WorkingSets"]);
        Assert.Equal(MemoryStepState.PermissionDenied, states["FileCache"]);
        Assert.Equal(MemoryStepState.Unsupported, states["ModifiedPages"]);
        Assert.Equal(MemoryStepState.Failed, states["StandbyLists"]);

        // 原始码与说明必须逐项留下——不允许只说一句"清理完成"。
        Assert.Equal(unchecked((int)0xC0000061), result.Steps[2].NativeStatus);
        Assert.Equal("permission-denied", result.Steps[2].StateToken);
        Assert.True(result.Steps[2].Detail.Contains("permission-denied", StringComparison.Ordinal), result.Steps[2].Detail);
        Assert.Equal(unchecked((int)0xC0000010), result.Steps[3].NativeStatus);
        Assert.Equal("unsupported", result.Steps[3].StateToken);

        // Standby 契约字段随之给出失败结局（不是 not-requested）。
        Assert.Equal(StandbyPurgeOutcome.Failed, result.Standby.Outcome);
        Assert.Equal(unchecked((int)0xC000000E), result.Standby.NtStatus);
    }

    [Test]
    public static void MemoryPipelineStepFailureDoesNotStopTheRemainingSteps()
    {
        var timeline = new List<string>();
        var steps = new FakeStepNative(timeline)
            .With(MemoryCleanStep.CombinePages, unchecked((int)0xC0000061))
            .With(MemoryCleanStep.FileCache, unchecked((int)0xC0000010))
            .With(MemoryCleanStep.ModifiedPages, unchecked((int)0xC0000061));

        var purger = new FakePurger(timeline);

        var result = PipelineCleaner(new PipelineControl(timeline), steps)
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                requestStandbyPurge: true,
                purger: purger,
                gamePresent: () => false,
                wait: NoWait);

        // 铁律：一个步骤失败不中断整轮——五步照样走完。
        Assert.Equal(
            "CombinePages,WorkingSets,FileCache,ModifiedPages,StandbyLists",
            string.Join(",", timeline));
        Assert.Equal(5, result.Steps.Count);
        Assert.Equal(1, purger.Calls);
    }

    // ------------------------------------------------------------------
    // 三、步骤间等待（可取消）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryPipelineWaitsAfterModifiedPagesAndAtTheEnd()
    {
        var waits = new List<int>();

        PipelineCleaner(new PipelineControl(), new FakeStepNative())
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                gamePresent: () => false,
                wait: waits.Add);

        // 同一个 wait 委托也服务于中位数采样（两轮 before/after 各 2 次 100ms 间隔），
        // 这里只看**流水线自己**的等待：500 = 脏页写盘后单独等；400 = 全部结束后、采 after 之前等。
        Assert.Equal(
            "500,400",
            string.Join(",", waits.Where(ms => ms != MemoryStatus.SamplerIntervalMs)));

        // 脏页刷写失败时不该白等那 500ms（只剩末尾的 400）。
        var failedWaits = new List<int>();
        PipelineCleaner(new PipelineControl(), new FakeStepNative().With(MemoryCleanStep.ModifiedPages, unchecked((int)0xC0000010)))
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                gamePresent: () => false,
                wait: failedWaits.Add);

        Assert.Equal(
            "400",
            string.Join(",", failedWaits.Where(ms => ms != MemoryStatus.SamplerIntervalMs)));
    }

    [Test]
    public static void MemoryPipelineStopsImmediatelyWhenTokenIsAlreadyCancelled()
    {
        var waits = new List<int>();
        var steps = new FakeStepNative();
        var control = new PipelineControl();

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var result = PipelineCleaner(control, steps)
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                gamePresent: () => false,
                wait: waits.Add,
                cancellationToken: cts.Token);

        Assert.True(result.Cancelled);
        Assert.Equal(0, steps.Calls.Count);       // 一个全局动作都没执行
        Assert.Equal(0, control.TrimCalls.Count);
        Assert.Equal(0, waits.Count);             // 也没傻等（等待是可取消的）
        Assert.Equal(0, result.Steps.Count);
    }

    // ------------------------------------------------------------------
    // 四、全屏（游戏）降级
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryPipelineDegradesToManagedHeapWhenFullscreenFromStart()
    {
        var steps = new FakeStepNative();
        var control = new PipelineControl();
        var purger = new FakePurger();

        var result = PipelineCleaner(control, steps)
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                requestStandbyPurge: true,
                purger: purger,
                gamePresent: () => true,
                wait: NoWait);

        Assert.True(result.GameProtected);
        Assert.Equal(5, result.PlannedSteps);            // 原本计划 5 步
        Assert.Equal(1, result.ExpectedSteps);           // 因检测到游戏降级为 1 步
        Assert.False(result.EscalatedToGameProtection);  // 第一步之前就降级，不算"中途"

        Assert.Equal(1, result.Steps.Count);
        Assert.Equal("ManagedHeap", result.Steps[0].Step);
        Assert.Equal(MemoryStepState.Succeeded, result.Steps[0].State);

        // 关键的"绝不动全局"：三个出口一个都没被碰。
        Assert.Equal(0, steps.Calls.Count);
        Assert.Equal(0, control.TrimCalls.Count);
        Assert.Equal(0, purger.Calls);
    }

    [Test]
    public static void MemoryPipelineEscalatesMidwayAndKeepsAlreadyRunSteps()
    {
        var steps = new FakeStepNative();
        var checks = 0;

        // 第 1 次问在 CombinePages 之前（假），第 2 次在它之后（真）→ 中途降级。
        bool Game()
        {
            checks++;
            return checks >= 2;
        }

        var result = PipelineCleaner(new PipelineControl(), steps)
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                gamePresent: Game,
                wait: NoWait);

        Assert.True(result.GameProtected);
        Assert.True(result.EscalatedToGameProtection, "已经执行过步骤之后才降级，必须被标记");
        Assert.Equal(5, result.PlannedSteps);
        Assert.Equal(1, result.ExpectedSteps);

        // 已执行的那一步如实保留，后面三步被换掉。
        Assert.Equal("CombinePages,ManagedHeap", string.Join(",", result.Steps.Select(s => s.Step)));
        Assert.Equal(1, steps.Calls.Count);
        Assert.Equal(MemoryCleanStep.CombinePages, steps.Calls[0]);
    }

    [Test]
    public static void MemoryPipelineRechecksFullscreenBeforeEveryStep()
    {
        var steps = new FakeStepNative();
        var control = new PipelineControl();

        // 第 3 次问正好落在 WorkingSets **执行之前**。若只在开始时问一次，这步就会照跑。
        var checks = 0;
        bool Game() => ++checks >= 3;

        var result = PipelineCleaner(control, steps)
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                gamePresent: Game,
                wait: NoWait);

        Assert.Equal("CombinePages,ManagedHeap", string.Join(",", result.Steps.Select(s => s.Step)));
        Assert.Equal(0, control.TrimCalls.Count);   // 工作集步被拦下：一个进程都没动
        Assert.True(result.EscalatedToGameProtection);
    }

    // ------------------------------------------------------------------
    // 五、dry-run 无副作用
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryPipelineDryRunExecutesNothingAndProbesNothing()
    {
        var steps = new FakeStepNative();
        var control = new PipelineControl();
        var purger = new FakePurger();
        var checks = 0;

        var result = PipelineCleaner(control, steps)
            .Clean(
                Options(),
                dryRun: true,
                requestStandbyPurge: true,     // 即使请求了，dry-run 也不能真的清
                purger: purger,
                snapshots: Snapshots(),
                requireUserIdle: false,
                gamePresent: () => { checks++; return true; },
                wait: NoWait);

        Assert.True(result.DryRun);
        Assert.Equal(0, steps.Calls.Count);
        Assert.Equal(0, control.TrimCalls.Count);
        Assert.Equal(0, purger.Calls);
        Assert.True(result.JournalPath is null);
        Assert.Equal(0, checks);                    // 连全屏探测都不做

        // 计划照样可见（5 步），但每一步都如实标 skipped。
        Assert.Equal(5, result.Steps.Count);
        Assert.True(result.Steps.All(s => s.State == MemoryStepState.Skipped), "dry-run 每步都必须是 skipped");
        Assert.Equal(StandbyPurgeOutcome.NotRequested, result.Standby.Outcome);
        Assert.False(result.GameProtected);
    }

    // ------------------------------------------------------------------
    // 六、中位数采样
    // ------------------------------------------------------------------

    [Test]
    public static void MemorySamplerTakesMedianOfThreeAvailReadings()
    {
        long[] reads = { 100L, 500L, 200L };
        var index = 0;
        var waits = new List<int>();

        var median = MemoryStatus.CaptureMedian(
            () => new MemoryStatus(true, 32L << 30, reads[index++], 50, DateTime.UtcNow, 0),
            waits.Add);

        Assert.True(median.Ok);
        // 中位数 200，而平均数是 266.67——取中位数，不是平均数。
        Assert.Equal(200L, median.AvailBytes);
        Assert.Equal(3, index);
        Assert.Equal("100,100", string.Join(",", waits));
        Assert.Equal(32L << 30, median.TotalBytes);
    }

    [Test]
    public static void MemorySamplerRejectsInconsistentTotalBytesAndTooFewSamples()
    {
        // 三次 TotalBytes 不一致 → 采样窗口里系统配置变了，前后读数不可比。
        long[] totals = { 32L << 30, 32L << 30, 33L << 30 };
        var index = 0;
        var inconsistent = MemoryStatus.CaptureMedian(
            () => new MemoryStatus(true, totals[index++], 1L << 30, 50, DateTime.UtcNow, 0),
            NoWait);

        Assert.False(inconsistent.Ok);
        Assert.Equal("total-bytes-changed", inconsistent.SamplingDetail);

        // 只有 1 次有效（< 2）→ 采样不可用。
        var attempt = 0;
        var sparse = MemoryStatus.CaptureMedian(
            () => attempt++ == 1
                ? new MemoryStatus(true, 32L << 30, 1L << 30, 50, DateTime.UtcNow, 0)
                : MemoryStatus.Unavailable(),
            NoWait);

        Assert.False(sparse.Ok);
        Assert.Equal("insufficient-samples:1", sparse.SamplingDetail);
    }

    [Test]
    public static void MemoryCleanSurfacesUnavailableSamplingInsteadOfFakeDelta()
    {
        long[] totals = { 32L << 30, 32L << 30, 33L << 30 };
        var index = 0;

        var result = PipelineCleaner(new PipelineControl(), new FakeStepNative())
            .Clean(
                Options(),
                snapshots: Snapshots(),
                requireUserIdle: false,
                gamePresent: () => false,
                wait: NoWait,
                sampler: () => new MemoryStatus(true, totals[index++ % totals.Length], 1L << 30, 50, DateTime.UtcNow, 0));

        Assert.True(result.SamplingUnavailable);
        Assert.False(result.Before.Ok);
        Assert.False(result.After.Ok);
        Assert.Equal(0, result.SystemDeltaBytes);
        Assert.Equal("total-bytes-changed", result.SamplingDetail);
    }

    // ------------------------------------------------------------------
    // 七、常量与向后兼容
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryStandbyCommandsAreFiveForAutomaticAndFourForManual()
    {
        // 2026-11 修掉的 bug（M1）：注释说"只清低优先级"，代码却写 4——而 4 是**清空全部**。
        // 低优先级是 5。这条断言就是这个 bug 的回归防线。
        Assert.Equal(5, NtSetSystemInformationPurger.LowPriorityStandbyCommand);

        // M6：值 4（清**全部**）现在有了常量，因为用户明确要求手动「立即清理」要立竿见影，
        // 而它正是"可用内存数字大幅下降"的主要来源。它只能由手动激进档到达。
        Assert.Equal(4, NtSetSystemInformationPurger.AllStandbyCommand);
        Assert.True(
            NtSetSystemInformationPurger.AllStandbyCommand != NtSetSystemInformationPurger.LowPriorityStandbyCommand,
            "两个档位必须是两个不同的命令值，否则'分档'这句话没有意义");

        // 档位 → 命令值的唯一映射（自动 5 / 手动 4）。写反了就等于"自动清理变激进"，
        // 所以这一段必须钉住，而不是靠读调用点相信它。
        Assert.Equal(5, MemoryCleanProfiles.StandbyCommand(MemoryCleanProfile.Conservative));
        Assert.Equal(4, MemoryCleanProfiles.StandbyCommand(MemoryCleanProfile.Aggressive));

        // 顺带钉住"公开面里的命令值出口恰好这两个"：既不允许出现第三个入口
        // （多一个就是多一条通往内核的路），也不允许哪个档位的常量被悄悄改值。
        var commandConstants = typeof(NtSetSystemInformationPurger)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.Name.EndsWith("Command", StringComparison.Ordinal))
            .OrderBy(f => f.Name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(2, commandConstants.Length);
        Assert.Equal(4, (int)commandConstants[0].GetRawConstantValue()!);  // AllStandbyCommand
        Assert.Equal(5, (int)commandConstants[1].GetRawConstantValue()!);  // LowPriorityStandbyCommand
    }

    [Test]
    public static void MemoryCleanResultKeepsEveryLegacyFieldAndAddsThePipelineOnes()
    {
        var names = typeof(MemoryCleanResult)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => p.Name)
            .ToHashSet(StringComparer.Ordinal);

        // 既有字段一个都不能少（接口向后兼容是硬要求）。
        string[] legacy =
        {
            "DryRun", "Trigger", "StartedAtUtc", "FinishedAtUtc", "DurationMs", "Before", "After",
            "ScannedProcesses", "CandidateCount", "TrimmedCount", "SkippedCount", "ProcessReleasedBytes",
            "SystemDeltaBytes", "ReleasedSource", "Candidates", "Processes", "SkipCounts", "ExcludedCounts",
            "TruncatedByLimit", "ForegroundPid", "UserIdleMinutes", "UserActive", "Standby", "BlockedBy",
            "LastBlockedSkipToken", "CooldownRemainingSeconds", "JournalPath", "Gate", "ProcessReleasedMb",
        };

        foreach (var name in legacy)
        {
            Assert.True(names.Contains(name), "既有字段不能消失：" + name);
        }

        string[] added =
        {
            "Steps", "GameProtected", "PlannedSteps", "ExpectedSteps",
            "EscalatedToGameProtection", "SamplingUnavailable", "Cancelled",
        };

        foreach (var name in added)
        {
            Assert.True(names.Contains(name), "流水线新增字段缺了：" + name);
        }

        // M6 新增字段（力度档）：同样只增不改。
        string[] addedM6 =
        {
            "Profile", "EffectiveThresholdMb", "EffectiveMaxProcesses",
            "EffectiveMaxProcessesUnlimited", "StandbyCommand", "StandbyPermissionDenied",
        };

        foreach (var name in addedM6)
        {
            Assert.True(names.Contains(name), "M6 新增字段缺了：" + name);
        }
    }

    // ------------------------------------------------------------------
    // 八、journal：先记意图，再执行
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryJournalRecordsStepIntentBeforeTheStepRuns()
    {
        var directory = NewTempDirectory();
        try
        {
            using var journal = MemoryCleanJournal.Create(directory, trigger: "test");

            PipelineCleaner(new PipelineControl(), new FakeStepNative())
                .Clean(
                    Options(),
                    dryRun: false,
                    journal: journal,
                    snapshots: Snapshots(),
                    requireUserIdle: false,
                    gamePresent: () => false,
                    wait: NoWait);

            journal.Close("completed");

            var text = File.ReadAllText(journal.FilePath);

            Assert.True(text.Contains("\"result\":\"step-attempt\"", StringComparison.Ordinal), "必须留下步骤意图");
            Assert.True(text.Contains("\"result\":\"step-done\"", StringComparison.Ordinal));
            Assert.True(text.Contains("\"step\":\"CombinePages\"", StringComparison.Ordinal));
            Assert.True(text.Contains("\"stepState\":\"succeeded\"", StringComparison.Ordinal));
            Assert.True(text.Contains("\"nativeStatus\":0", StringComparison.Ordinal));
            Assert.True(text.Contains("\"elapsedMs\"", StringComparison.Ordinal));

            // 先落盘意图，再执行：attempt 必须排在 done 之前。
            var attemptAt = text.IndexOf("\"result\":\"step-attempt\"", StringComparison.Ordinal);
            var doneAt = text.IndexOf("\"result\":\"step-done\"", StringComparison.Ordinal);
            Assert.True(attemptAt >= 0 && doneAt > attemptAt, "意图必须先于结局落盘");

            // 仍然满足 T4 的 jsonl 约定：一行一个合法 JSON 对象。
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                using var document = JsonDocument.Parse(line);
                Assert.Equal(JsonValueKind.Object, document.RootElement.ValueKind);
            }
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    // ------------------------------------------------------------------
    // 工具
    // ------------------------------------------------------------------

    private static string NewTempDirectory()
    {
        // 不用 Path.GetTempPath()：agent 沙箱拒写 %TEMP%。
        var directory = Path.Combine(AppContext.BaseDirectory, "_pipetest-" + Guid.NewGuid().ToString("N")[..8]);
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
