using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// M8b（2026-12）「**用户可见的释放量**」记账口径的测试。
///
/// <para>
/// <b>它要钉住的一件事</b>：激进档跑过那条全局清空工作集的命令（<c>cmd=2</c>）之后，
/// 用户看到的释放量**必须**把那一步的贡献算进去，而不是 0。
/// </para>
///
/// <para>
/// <b>为什么值得单独一组用例</b>：真机实测（2026-12-04，本机）显示激进档
/// <c>processReleasedBytes</c> 只有 0.62GB，同期系统可用内存 +3.29GB，而保守档逐进程那条路
/// 反而报出 2.3GB——用户在界面上看到的"手动清理"比自动清理还弱，
/// 而这正是他反馈的那件事。根因不是力度，是**记账**：全局命令一跑，逐进程循环里的每个 before
/// 都是"清空之后"才读的，那条命令的贡献落在逐进程 Σ 之外。
/// </para>
///
/// <para>
/// <b>全部注入替身</b>：真实的 native 在提升过的令牌下（本机开发会话就是）**真的会**清空全机
/// 工作集；而真实的全机工作集求和依赖测试机上此刻的内存占用，不可断言。所以这里
/// ①步骤执行器、②逐进程修剪、③standby、④全机工作集求和 四个都是替身。
/// </para>
/// </summary>
internal static class MemoryReleaseAccountingTests
{
    private const long Gib = 1024L * 1024 * 1024;

    /// <summary>逐进程替身固定报出的工作集：恒定值 ⇒ 逐进程 Σ 恒为 0（这正是问题现场）。</summary>
    private const long PerProcessBytes = 900L * 1024 * 1024;

    // ------------------------------------------------------------------
    // 替身
    // ------------------------------------------------------------------

    /// <summary>逐进程修剪替身：只记数，绝不碰真实进程。</summary>
    private sealed class CountingControl : IProcessControl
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

    private sealed class CountingPurger : IStandbyPurger
    {
        public int LowPriorityCalls { get; private set; }

        public int AllCalls { get; private set; }

        public bool IsAvailable => true;

        public StandbyPurgeResult PurgeLowPriorityStandby()
        {
            LowPriorityCalls++;
            return StandbyPurgeResult.Purged();
        }

        public StandbyPurgeResult PurgeAllStandby()
        {
            AllCalls++;
            return StandbyPurgeResult.PurgedAll();
        }
    }

    /// <summary>
    /// 全机工作集之和的**脚本化**替身：按调用顺序吐出预先排好的读数，并数清自己被调了几次
    /// （"保守档一次都不许碰它"这条断言就靠 <see cref="Calls"/>）。
    /// </summary>
    private sealed class ScriptedTotalWorkingSet
    {
        private readonly Queue<WorkingSetTotalSample> _script;

        public ScriptedTotalWorkingSet(params WorkingSetTotalSample[] script) => _script = new Queue<WorkingSetTotalSample>(script);

        public int Calls { get; private set; }

        public WorkingSetTotalSample Read()
        {
            Calls++;
            return _script.Count > 0
                ? _script.Dequeue()
                : new WorkingSetTotalSample(false, 0, 0, 0, "script-exhausted");
        }
    }

    /// <summary>抛异常的探针：证明"记账的辅助测量失败"绝不能让整轮清理崩掉。</summary>
    private sealed class ThrowingTotalWorkingSet
    {
        public int Calls { get; private set; }

        public WorkingSetTotalSample Read()
        {
            Calls++;
            throw new InvalidOperationException("boom");
        }
    }

    /// <summary>
    /// 逐进程工作集读数的替身。调用序是**固定**的（一个候选时）：
    /// ① 筛选阶段读一次（决定它够不够大）→ ② 修剪前重读一次（before）→ ③ 修剪后再读一次（after）。
    /// 所以前两次给 <c>before</c>、之后的都给 <c>after</c>，就能造出"这一轮逐进程真的收到了一笔账"。
    /// </summary>
    private sealed class ScriptedWorkingSet
    {
        private readonly long _before;
        private readonly long _after;
        private int _calls;

        public ScriptedWorkingSet(long before, long after)
        {
            _before = before;
            _after = after;
        }

        public WorkingSetSample Read(int pid)
        {
            _calls++;
            return _calls <= 2
                ? new WorkingSetSample(true, _before, null)
                : new WorkingSetSample(true, _after, null);
        }
    }

    // ------------------------------------------------------------------
    // 夹具
    // ------------------------------------------------------------------

    private static MemoryCleanOptions Options() => new() { ThresholdMb = 300, MaxProcesses = 30, IdleMinutes = 5 };

    private static ProcessSnapshot[] Snapshots() => new[]
    {
        new ProcessSnapshot
        {
            Pid = 21_001,
            Name = "release-worker",
            Path = "C:\\test\\release-worker.exe",
            SessionId = 1,
            IsCritical = false,
            Classification = ProcessClassification.Normal,
            CreateTimeUtc = DateTime.UtcNow.AddMinutes(-90),
            CreationFileTime = 0x1234_5678,
            Usable = true,
        },
    };

    /// <summary>一次真跑（journal 落在临时目录，绝不写用户的 sessions 目录）。</summary>
    private static MemoryCleanResult CleanWith(
        IProcessControl control,
        IMemoryStepNative steps,
        IStandbyPurger purger,
        MemoryCleanProfile profile,
        Func<WorkingSetTotalSample>? totalWorkingSet = null,
        IReadOnlyCollection<int>? onlyPids = null,
        double idleMinutes = 30,
        Func<int, WorkingSetSample>? workingSetReader = null)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "_releasetest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        try
        {
            using var journal = MemoryCleanJournal.Create(directory, trigger: "release-test");

            var cleaner = new MemoryCleaner(
                control,
                workingSetReader ?? (_ => new WorkingSetSample(true, PerProcessBytes, null)),
                () => new ForegroundSample(true, 4242, null, "test"),
                () => new IdleSample(true, (uint)(idleMinutes * 60_000), "test"),
                steps,
                totalWorkingSet);

            var result = cleaner.Clean(
                Options(),
                dryRun: false,
                journal: journal,
                requestStandbyPurge: false,
                purger: purger,
                snapshots: Snapshots(),
                onlyPids: onlyPids,
                requireUserIdle: false,
                profile: profile,
                gamePresent: () => false,
                wait: _ => { });

            journal.Close("completed");
            return result;
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // 残留临时目录不影响断言结论。
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private static MemoryStepResult WorkingSetsStep(MemoryCleanResult result) =>
        result.Steps.Single(step => step.Step == nameof(MemoryCleanStep.WorkingSets));

    // ------------------------------------------------------------------
    // ① 【核心】全局清空工作集之后，用户可见的释放量不为 0
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryAggressiveProfileCountsTheGlobalWorkingSetStepIntoTheVisibleRelease()
    {
        // 脚本给出"全机进程工作集之和"在全局命令前后的两次读数：12GB → 9GB。
        var totals = new ScriptedTotalWorkingSet(
            new WorkingSetTotalSample(true, 12 * Gib, 320, 0, null),
            new WorkingSetTotalSample(true, 9 * Gib, 320, 0, null));

        var control = new CountingControl();
        var result = CleanWith(
            control,
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Aggressive,
            totals.Read);

        // 两次采样：命令前一次、命令后一次。多一次都会让差值失真。
        Assert.Equal(2, totals.Calls);

        // ① 那一步的实测量被单独记下来了（3GB），且口径说清它含全局那一段。
        Assert.Equal<long?>(3 * Gib, result.GlobalWorkingSetReleasedBytes);
        Assert.Equal(MemoryCleanResult.ProcessAndGlobalLevel, result.TotalReleasedSource);

        // ② **旧口径在这次一分钱都没收到**：逐进程 before 全是"清空后"的读数，before == after。
        //    这正是问题现场——只报这一条，用户看到的就是 0。
        Assert.Equal(0L, result.ProcessReleasedBytes);

        // ③ 但用户看到的那个数字必须反映真实效果（这条就是本组用例存在的理由）。
        Assert.True(
            result.TotalReleasedBytes > 0,
            "全局清空工作集之后，用户可见的释放量不许是 0（实际 " + result.TotalReleasedBytes + "）");
        Assert.Equal(3 * Gib, result.TotalReleasedBytes);
        Assert.Equal(3072L, result.TotalReleasedMb);

        // ④ 步骤明细里也要有这一笔，日志/CLI/验收脚本才核对得上。
        var workingSets = WorkingSetsStep(result);
        Assert.Equal(MemoryStepState.Succeeded, workingSets.State);
        Assert.True(
            workingSets.Detail.Contains("global-released=" + (3 * Gib), StringComparison.Ordinal),
            "WorkingSets 的 detail 必须带上全局那一步的实测量：" + workingSets.Detail);

        // ⑤ 逐进程那一段的账目照旧保留（trimmed/released 口径一个字都没改）。
        Assert.Equal(1, control.TrimCalls.Count);
        Assert.Equal(1, result.TrimmedCount);
        Assert.True(workingSets.Detail.Contains("trimmed=1/1", StringComparison.Ordinal), workingSets.Detail);
        Assert.True(workingSets.Detail.Contains("released=0", StringComparison.Ordinal), workingSets.Detail);
    }

    [Test]
    public static void MemoryAggressiveProfileAddsBothHalvesOfTheReleaseIntoTheTotal()
    {
        // 这一轮逐进程那一段**也有**收入：替身让唯一那个候选从 900MB 缩到 100MB。
        var totalWorkingSets = new ScriptedTotalWorkingSet(
            new WorkingSetTotalSample(true, 20 * Gib, 300, 0, null),
            new WorkingSetTotalSample(true, 14 * Gib, 300, 0, null));   // 全局那段 6GB

        var result = CleanWith(
            new CountingControl(),
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Aggressive,
            totalWorkingSets.Read,
            workingSetReader: new ScriptedWorkingSet(PerProcessBytes, 100L * 1024 * 1024).Read);

        // 逐进程那段：唯一一个候选从 900MB 变成 100MB = 800 MiB。
        Assert.Equal(800L * 1024 * 1024, result.ProcessReleasedBytes);

        // 总量 = 两段相加（时间窗不重叠，不重复计算）。
        Assert.Equal(6 * Gib, result.GlobalWorkingSetReleasedBytes);
        Assert.Equal(6 * Gib + 800L * 1024 * 1024, result.TotalReleasedBytes);
        Assert.Equal(6944L, result.TotalReleasedMb);   // 6144 + 800

        // 逐进程 Σ 那一行（既有口径）只报它自己那一段，没有被全局那段污染。
        Assert.Equal(800L, result.ProcessReleasedMb);
    }

    // ------------------------------------------------------------------
    // ② 保守档：口径与数字**一个字都没变**，而且一次都不去测全局那一步
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryConservativeProfileNeverMeasuresTheGlobalStepAndKeepsTheLegacyNumber()
    {
        var totals = new ScriptedTotalWorkingSet(
            new WorkingSetTotalSample(true, 12 * Gib, 320, 0, null),
            new WorkingSetTotalSample(true, 0, 320, 0, null));

        var result = CleanWith(
            new CountingControl(),
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Conservative,
            totals.Read);

        // 保守档没有全局动作：探针**一次都不许被碰**（碰了就是在自动路径上做无谓的全机枚举）。
        Assert.Equal(0, totals.Calls);

        Assert.True(
            result.GlobalWorkingSetReleasedBytes is null,
            "测不到时报的是 null，不许填数字（实际 " + result.GlobalWorkingSetReleasedBytes + "）");
        Assert.Equal(MemoryCleanResult.ProcessLevel, result.TotalReleasedSource);

        // 用户可见的那个数 = 逐进程 Σ（字面上与旧版一致——这两个字段在保守档下恒等）。
        Assert.Equal(result.ProcessReleasedBytes, result.TotalReleasedBytes);
        Assert.Equal(0L, result.TotalReleasedBytes);

        // 保守档的 WorkingSets 明细里不该出现任何全局标记（M8 之前的措辞逐字保留）。
        var workingSets = WorkingSetsStep(result);
        Assert.Equal("trimmed=1/1 released=0", workingSets.Detail);
    }

    // ------------------------------------------------------------------
    // ③ 测不到就说测不到：绝不把它读作 0
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryUnavailableGlobalMeasurementIsReportedAsUnmeasuredNotZero()
    {
        // 采样器自己说"这次读不到"。
        var totals = new ScriptedTotalWorkingSet(
            new WorkingSetTotalSample(false, 0, 0, 0, "enumerate:Win32Exception"),
            new WorkingSetTotalSample(false, 0, 0, 0, "enumerate:Win32Exception"));

        var result = CleanWith(
            new CountingControl(),
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Aggressive,
            totals.Read);

        Assert.True(
            result.GlobalWorkingSetReleasedBytes is null,
            "测不到时报的是 null，不许填数字（实际 " + result.GlobalWorkingSetReleasedBytes + "）");
        Assert.Equal(result.ProcessReleasedBytes, result.TotalReleasedBytes);
        Assert.Equal(MemoryCleanResult.ProcessLevel, result.TotalReleasedSource);

        // 明细里明说"没测到"，而不是留空（留空会被读成 0）。
        var workingSets = WorkingSetsStep(result);
        Assert.True(
            workingSets.Detail.Contains("global-released=unmeasured", StringComparison.Ordinal),
            "测不到时必须写 unmeasured：" + workingSets.Detail);
    }

    [Test]
    public static void MemoryGlobalMeasurementThatDoesNotShrinkIsNotCountedAsNegative()
    {
        // 两次采样之间别的进程还在分配内存，读数是"不降反升"。那不是我们释放了负数，
        // 而是这一轮测不出来——照旧按"未测量"处理，不编负数、不冒充 0。
        var totals = new ScriptedTotalWorkingSet(
            new WorkingSetTotalSample(true, 9 * Gib, 300, 0, null),
            new WorkingSetTotalSample(true, 9 * Gib + 64 * 1024 * 1024, 301, 0, null));

        var result = CleanWith(
            new CountingControl(),
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Aggressive,
            totals.Read);

        Assert.True(
            result.GlobalWorkingSetReleasedBytes is null,
            "测不到时报的是 null，不许填数字（实际 " + result.GlobalWorkingSetReleasedBytes + "）");
        Assert.Equal(result.ProcessReleasedBytes, result.TotalReleasedBytes);
        Assert.True(result.TotalReleasedBytes >= 0, "总量不许为负");
        Assert.True(
            WorkingSetsStep(result).Detail.Contains("global-released=unmeasured", StringComparison.Ordinal),
            WorkingSetsStep(result).Detail);
    }

    [Test]
    public static void MemoryGlobalMeasurementFailureNeverAbortsTheRunOrTheGlobalCommand()
    {
        // 记账用的辅助测量抛异常——绝不能让那一步（乃至整轮）崩掉：
        // 全局清空工作集**已经做了**，把它报成 failed 才是真正的谎。
        var totals = new ThrowingTotalWorkingSet();

        var result = CleanWith(
            new CountingControl(),
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Aggressive,
            totals.Read);

        Assert.Equal(2, totals.Calls);

        var workingSets = WorkingSetsStep(result);
        Assert.Equal(MemoryStepState.Succeeded, workingSets.State);
        Assert.True(
            result.GlobalWorkingSetReleasedBytes is null,
            "测不到时报的是 null，不许填数字（实际 " + result.GlobalWorkingSetReleasedBytes + "）");
        Assert.Equal(result.ProcessReleasedBytes, result.TotalReleasedBytes);

        // 六步计划照常走完，standby 仍然最后。
        Assert.Equal(6, result.Steps.Count);
        Assert.Equal(nameof(MemoryCleanStep.StandbyLists), result.Steps[^1].Step);
    }

    [Test]
    public static void MemoryPartialGlobalMeasurementIsMarkedAsALowerBoundInTheDetail()
    {
        // 两次采样里有一部分进程读不到工作集（session 0 的受保护进程等）——那部分工作集
        // **没被计入**，所以这个数字只是下限。下限本身可以展示，但必须标出来，
        // 否则验收会把它当成精确值。
        var totals = new ScriptedTotalWorkingSet(
            new WorkingSetTotalSample(true, 12 * Gib, 318, 7, "partial"),
            new WorkingSetTotalSample(true, 10 * Gib, 314, 9, "partial"));

        var result = CleanWith(
            new CountingControl(),
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Aggressive,
            totals.Read);

        Assert.Equal<long?>(2 * Gib, result.GlobalWorkingSetReleasedBytes);

        var detail = WorkingSetsStep(result).Detail;
        Assert.True(
            detail.Contains("global-released=" + (2 * Gib), StringComparison.Ordinal),
            detail);
        Assert.True(
            detail.Contains("global-partial=9", StringComparison.Ordinal),
            "有进程读不到时必须标出下限（取两次采样中的较大者 9）：" + detail);

        // 完全读得到时不加这个标记（正常情形下 detail 保持干净）。
        var clean = CleanWith(
            new CountingControl(),
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Aggressive,
            new ScriptedTotalWorkingSet(
                new WorkingSetTotalSample(true, 12 * Gib, 320, 0, null),
                new WorkingSetTotalSample(true, 10 * Gib, 320, 0, null)).Read);

        Assert.False(
            WorkingSetsStep(clean).Detail.Contains("global-partial=", StringComparison.Ordinal),
            WorkingSetsStep(clean).Detail);
    }

    // ------------------------------------------------------------------
    // ④ 作用域收窄时不做全局动作，自然也不测它
    // ------------------------------------------------------------------
    [Test]
    public static void MemoryNarrowedScopeNeverMeasuresTheGlobalStep()
    {
        var totals = new ScriptedTotalWorkingSet(
            new WorkingSetTotalSample(true, 12 * Gib, 320, 0, null),
            new WorkingSetTotalSample(true, 1 * Gib, 320, 0, null));

        var result = CleanWith(
            new CountingControl(),
            new FakeStepNative(),
            new CountingPurger(),
            MemoryCleanProfile.Aggressive,
            totals.Read,
            onlyPids: new[] { 21_001 });

        Assert.Equal(0, totals.Calls);
        Assert.True(
            result.GlobalWorkingSetReleasedBytes is null,
            "测不到时报的是 null，不许填数字（实际 " + result.GlobalWorkingSetReleasedBytes + "）");
        Assert.Equal(result.ProcessReleasedBytes, result.TotalReleasedBytes);
        Assert.True(
            WorkingSetsStep(result).Detail.StartsWith("scope=only-pid ", StringComparison.Ordinal),
            WorkingSetsStep(result).Detail);
    }

    // ------------------------------------------------------------------
    // ⑤ 兼容性守卫：新字段只增，既有字段一个都不少
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryCleanResultKeepsTheLegacyReleaseFieldsAndAddsTheVisibleTotal()
    {
        var names = typeof(MemoryCleanResult)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(property => property.Name)
            .ToHashSet(StringComparer.Ordinal);

        // 既有两条（含主口径与系统对照）一个都不能少——它们承载着旧解析器与旧验收脚本。
        Assert.True(names.Contains("ProcessReleasedBytes"), "ProcessReleasedBytes 不能消失");
        Assert.True(names.Contains("SystemDeltaBytes"), "SystemDeltaBytes 不能消失");
        Assert.True(names.Contains("ReleasedSource"), "ReleasedSource 不能消失");

        // M8b 只增的三个。
        Assert.True(names.Contains("GlobalWorkingSetReleasedBytes"), "GlobalWorkingSetReleasedBytes 缺了");
        Assert.True(names.Contains("TotalReleasedBytes"), "TotalReleasedBytes 缺了");
        Assert.True(names.Contains("TotalReleasedSource"), "TotalReleasedSource 缺了");
        Assert.True(names.Contains("TotalReleasedMb"), "TotalReleasedMb 缺了");

        // 默认（任何没显式设置它们的路径）= 保守档那套数字：总量等于逐进程 Σ。
        var fresh = new MemoryCleanResult();
        Assert.Equal(0L, fresh.TotalReleasedBytes);
        Assert.True(fresh.GlobalWorkingSetReleasedBytes is null, "默认构造出来的结果不含全局动作");
        Assert.Equal(MemoryCleanResult.ProcessLevel, fresh.TotalReleasedSource);
        Assert.Equal(MemoryCleanProfile.Conservative, MemoryCleanProfiles.FromToken(fresh.Profile));
    }
}
