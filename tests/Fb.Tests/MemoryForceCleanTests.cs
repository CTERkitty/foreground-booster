using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// M8（2026-11）「手动激进档补齐到竞品力度」的测试。
///
/// <para>本版给手动激进档补了两件事：</para>
/// <list type="number">
///   <item><b>全局清空工作集</b>：<c>NtSetSystemInformation(80, cmd=2)</c>——一条命令清空**所有**进程的
///   工作集。保守档仍走逐进程 <c>TrimWorkingSet</c>，一步都没改。</item>
///   <item><b>注册表缓存</b>：<c>NtSetSystemInformation(155, NULL, 0)</c>——只出现在激进档的计划里。</item>
/// </list>
///
/// <para>
/// <b>全部注入替身</b>：真实的 <see cref="NativeMemoryStepActions"/> / <see cref="WindowsPrivilegeApi"/>
/// 在提升过的令牌下（本机开发会话就是）**真的会动内核**——清空全机工作集、清注册表缓存一次，
/// 影响的是用户此刻正在用的所有程序。因此这里每一轮清理都注入
/// <see cref="ForceActions"/>（只记数、只写一条时间线）+ <see cref="ForcePrivilegeApi"/>（只返回状态码），
/// 与本模块既有测试同一取舍。
/// </para>
///
/// <para>
/// 断言的重点不是"代码里写了 2 和 155"，而是**行为**：激进档真的走了全局那条路、
/// 保守档真的没走、自动路径真的拿不到这两种动作、拿不到特权时真的如实报 <c>permission-denied</c>。
/// </para>
/// </summary>
internal static class MemoryForceCleanTests
{
    // ------------------------------------------------------------------
    // 替身（三个执行者共享一条时间线，用来证明"谁先谁后"）
    // ------------------------------------------------------------------

    private const string GlobalWorkingSetsMark = "actions:working-sets-global";
    private const string TrimMark = "control:trim";

    /// <summary>逐进程修剪替身：记录每次调用，并往共享时间线写一笔。</summary>
    private sealed class ForceControl : IProcessControl
    {
        private readonly List<string>? _timeline;

        public ForceControl(List<string>? timeline = null) => _timeline = timeline;

        public List<ProcessTarget> TrimCalls { get; } = new();

        public WorkingSetTrimResult TrimWorkingSet(ProcessTarget target)
        {
            _timeline?.Add(TrimMark);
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

    private sealed class ForcePurger : IStandbyPurger
    {
        private readonly List<string>? _timeline;

        public ForcePurger(List<string>? timeline = null) => _timeline = timeline;

        public int LowPriorityCalls { get; private set; }

        public int AllCalls { get; private set; }

        public bool IsAvailable => true;

        public StandbyPurgeResult PurgeLowPriorityStandby()
        {
            LowPriorityCalls++;
            _timeline?.Add("purger:standby-low-priority");
            return StandbyPurgeResult.Purged();
        }

        public StandbyPurgeResult PurgeAllStandby()
        {
            AllCalls++;
            _timeline?.Add("purger:standby-all");
            return StandbyPurgeResult.PurgedAll();
        }
    }

    /// <summary>特权替身：记录**请求了哪条特权**，并返回配置好的状态码（默认成功）。</summary>
    private sealed class ForcePrivilegeApi : IPrivilegeApi
    {
        private readonly int _status;

        public ForcePrivilegeApi(int status = 0) => _status = status;

        public List<uint> Enabled { get; } = new();

        public List<object?> Released { get; } = new();

        public int Enable(uint privilege, out object? state)
        {
            Enabled.Add(privilege);

            if (_status != 0)
            {
                state = null;
                return _status;
            }

            state = new object();
            return 0;
        }

        public void Release(object? state) => Released.Add(state);
    }

    /// <summary>
    /// 动作替身：把"哪一步的底层调用被真的请求了"按顺序记下来。
    ///
    /// <para>
    /// <b>这就是"激进档确实用了 cmd=2"的证据</b>：真实现里
    /// <see cref="IMemoryStepActions.EmptyAllWorkingSets"/> 是唯一会发那条命令的地方，
    /// 而命令值来自 <see cref="MemoryNativeMethods.MemoryEmptyWorkingSets"/>（另有常量断言钉住 = 2）。
    /// </para>
    /// </summary>
    private sealed class ForceActions : IMemoryStepActions
    {
        private readonly List<string>? _timeline;

        public ForceActions(List<string>? timeline = null) => _timeline = timeline;

        public int CombineCalls { get; private set; }

        public int FileCacheCalls { get; private set; }

        public int ModifiedCalls { get; private set; }

        public int WorkingSetsCalls { get; private set; }

        public int RegistryCacheCalls { get; private set; }

        public int CombinePhysicalMemory()
        {
            CombineCalls++;
            _timeline?.Add("actions:combine");
            return 0;
        }

        public int SetSystemFileCache()
        {
            FileCacheCalls++;
            _timeline?.Add("actions:file-cache");
            return 0;
        }

        public int FlushModifiedList()
        {
            ModifiedCalls++;
            _timeline?.Add("actions:modified-pages");
            return 0;
        }

        public int EmptyAllWorkingSets()
        {
            WorkingSetsCalls++;
            _timeline?.Add(GlobalWorkingSetsMark);
            return 0;
        }

        public int PurgeRegistryCache()
        {
            RegistryCacheCalls++;
            _timeline?.Add("actions:registry-cache");
            return 0;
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
            Pid = 21_001,
            Name = "force-worker",
            Path = "C:\\test\\force-worker.exe",
            SessionId = 1,
            IsCritical = false,
            Classification = ProcessClassification.Normal,
            CreateTimeUtc = DateTime.UtcNow.AddMinutes(-90),
            CreationFileTime = 0x1234_5678,
            Usable = true,
        },
    };

    /// <param name="idleMinutes">
    /// 键鼠空闲分钟数。默认 <c>0.5</c>（用户**正在**用电脑——手动档必须照常清理）。
    /// 要模拟自动路径（<c>requireUserIdle: true</c>）时必须给一个超过配置门槛的值，
    /// 否则候选会被 <c>user-active</c> 那一道门全部挡掉，测试就测不到"有候选时自动路径做了什么"。
    /// </param>
    private static MemoryCleaner CleanerFor(IProcessControl control, IMemoryStepNative steps, double idleMinutes = 0.5) =>
        new(
            control,
            _ => new WorkingSetSample(true, 900L * 1024 * 1024, null),
            () => new ForegroundSample(true, 4242, null, "test"),
            () => new IdleSample(true, (uint)(idleMinutes * 60_000), "test"),
            steps);

    /// <summary>
    /// 一次真跑（非 dry-run）。journal 落在**临时目录**里——绝不写用户的 sessions 目录。
    /// </summary>
    private static MemoryCleanResult CleanWith(
        IProcessControl control,
        IMemoryStepNative steps,
        IStandbyPurger purger,
        MemoryCleanProfile profile,
        IReadOnlyCollection<int>? onlyPids = null,
        bool requestStandbyPurge = false,
        bool requireUserIdle = false,
        Func<bool>? gamePresent = null,
        double idleMinutes = 0.5)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "_forcetest-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        try
        {
            using var journal = MemoryCleanJournal.Create(directory, trigger: "force-test");

            var result = CleanerFor(control, steps, idleMinutes)
                .Clean(
                    Options(),
                    dryRun: false,
                    journal: journal,
                    requestStandbyPurge: requestStandbyPurge,
                    purger: purger,
                    snapshots: Snapshots(),
                    onlyPids: onlyPids,
                    requireUserIdle: requireUserIdle,
                    profile: profile,
                    gamePresent: gamePresent ?? (() => false),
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

    /// <summary>
    /// 真实现的"动作层 + 特权层"装配，但两层都换成替身：命令值来自生产代码，内核不会被碰到。
    /// </summary>
    private static WindowsMemoryStepNative RealNativePath(ForcePrivilegeApi privileges, ForceActions actions) =>
        new(new WindowsMemoryStepApi(privileges, actions));

    // ------------------------------------------------------------------
    // ① 激进档：真的走全局清空工作集（cmd=2）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryAggressiveProfileEmptiesEveryWorkingSetWithTheGlobalCommand()
    {
        var timeline = new List<string>();
        var privileges = new ForcePrivilegeApi();
        var actions = new ForceActions(timeline);
        var control = new ForceControl(timeline);
        var purger = new ForcePurger(timeline);

        var result = CleanWith(
            control,
            RealNativePath(privileges, actions),
            purger,
            MemoryCleanProfile.Aggressive);

        // ① 命令值本身：2 = MemoryEmptyWorkingSets（权威取值表见 MemoryNativeMethods）。
        Assert.Equal(2, MemoryNativeMethods.MemoryEmptyWorkingSets);

        // ② 全局那条动作**真的被请求了**一次。真实现里它是唯一发 cmd=2 的地方。
        Assert.Equal(1, actions.WorkingSetsCalls);

        // ③ 它走的是 SeProfileSingleProcessPrivilege —— 与 standby 的 cmd=4/5 同一条特权。
        Assert.True(
            privileges.Enabled.Contains(MemoryNativeMethods.SeProfileSingleProcessPrivilege),
            "全局清空工作集必须申请 SeProfileSingleProcessPrivilege");

        // ④ 逐进程那一遍**没有**被全局命令顶掉：它带 PID 复用校验、负责逐进程记账与作用域收窄。
        Assert.Equal(1, control.TrimCalls.Count);
        Assert.Equal(21_001, control.TrimCalls[0].Pid);

        // ⑤ **整轮的真实调用顺序**（这条是"先全局、再逐进程、standby 仍最后"的证据链）：
        //    combine → 全局清空工作集 → 逐进程修剪 → 文件缓存 → 注册表缓存 → 脏页刷写 → 待命列表。
        Assert.Equal(
            "actions:combine," + GlobalWorkingSetsMark + "," + TrimMark
            + ",actions:file-cache,actions:registry-cache,actions:modified-pages,purger:standby-all",
            string.Join(",", timeline));

        var workingSets = result.Steps.Single(s => s.Step == nameof(MemoryCleanStep.WorkingSets));

        // ⑥ 结局与说明都要能看出"这一轮走了全局那一档"，否则两档的结局长得一模一样。
        Assert.Equal(MemoryStepState.Succeeded, workingSets.State);
        Assert.True(workingSets.Detail.StartsWith("global=ok ", StringComparison.Ordinal), workingSets.Detail);
        Assert.True(workingSets.Detail.Contains("trimmed=1/1", StringComparison.Ordinal), workingSets.Detail);

        // ⑦ 激进档既有的那两件事一个字都没变（standby 清全部、候选不受限）。
        Assert.Equal(1, purger.AllCalls);
        Assert.Equal(0, purger.LowPriorityCalls);
        Assert.Equal(4, result.StandbyCommand);
        Assert.Equal(1, result.TrimmedCount);
        Assert.Equal(MemoryCleanProfiles.AggressiveToken, result.Profile);
    }

    // ------------------------------------------------------------------
    // ② 保守档：一步都不改（逐进程 + 5 步计划）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryConservativeProfileKeepsThePerProcessTrimAndNeverTouchesTheGlobalCommand()
    {
        var timeline = new List<string>();
        var privileges = new ForcePrivilegeApi();
        var actions = new ForceActions(timeline);
        var control = new ForceControl(timeline);
        var purger = new ForcePurger(timeline);

        // 模拟**自动路径**的形态：保守档 + 用户空闲门生效 + 显式请求 standby（定时轮就是这样）。
        // idleMinutes 给 30 是为了让候选真的存在（否则 user-active 门会把候选全挡掉，
        // 这条用例就退化成"候选为空时什么也没发生"）。
        var result = CleanWith(
            control,
            RealNativePath(privileges, actions),
            purger,
            MemoryCleanProfile.Conservative,
            requestStandbyPurge: true,
            requireUserIdle: true,
            idleMinutes: 30);

        // ① 逐进程修剪照旧（候选确实存在），而且顺序里**没有**全局那一条。
        Assert.Equal(1, result.CandidateCount);
        Assert.Equal(1, control.TrimCalls.Count);
        Assert.Equal(
            "actions:combine," + TrimMark + ",actions:file-cache,actions:modified-pages,purger:standby-low-priority",
            string.Join(",", timeline));

        // ② 全局命令与注册表缓存**一次都没发生**（动作层视角）。
        Assert.Equal(0, actions.WorkingSetsCalls);
        Assert.Equal(0, actions.RegistryCacheCalls);

        // ③ 计划仍是 5 步、不含注册表缓存步。
        Assert.Equal(5, result.Steps.Count);
        Assert.Equal(MemoryCleanPipeline.OrderedSteps.Count, result.PlannedSteps);
        Assert.False(result.Steps.Any(s => s.Step == nameof(MemoryCleanStep.RegistryCache)));

        // ④ 工作集步骤的 Detail 与 M8 之前**逐字一致**（既有日志/UI/验收口径不漂移）。
        var workingSets = result.Steps.Single(s => s.Step == nameof(MemoryCleanStep.WorkingSets));
        Assert.Equal(MemoryStepState.Succeeded, workingSets.State);
        Assert.Equal("trimmed=1/1 released=0", workingSets.Detail);

        // ⑤ 保守档 standby 仍走低优先级那条命令。
        Assert.Equal(1, purger.LowPriorityCalls);
        Assert.Equal(0, purger.AllCalls);
        Assert.Equal(5, result.StandbyCommand);
    }

    [Test]
    public static void MemoryConservativePlanIsUnchangedAndCarriesNoRegistryCacheStep()
    {
        // 计划由 PlanFor 唯一映射；保守档拿到的必须就是 OrderedSteps 那一份（引用相等 = 一个字都没动）。
        Assert.True(
            ReferenceEquals(MemoryCleanPipeline.OrderedSteps, MemoryCleanPipeline.PlanFor(MemoryCleanProfile.Conservative)),
            "保守档的计划必须原样是 OrderedSteps");

        Assert.Equal(
            "CombinePages,WorkingSets,FileCache,ModifiedPages,StandbyLists",
            string.Join(",", MemoryCleanPipeline.OrderedSteps.Select(MemoryStepResult.NameOf)));

        Assert.False(
            MemoryCleanPipeline.OrderedSteps.Contains(MemoryCleanStep.RegistryCache),
            "注册表缓存不许进保守档的计划");
    }

    // ------------------------------------------------------------------
    // ③ 注册表缓存步（155）：只在激进档、位置在 FileCache 之后 ModifiedPages 之前
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryAggressiveProfileAddsRegistryCacheRightAfterFileCache()
    {
        var privileges = new ForcePrivilegeApi();
        var actions = new ForceActions();

        var result = CleanWith(
            new ForceControl(),
            RealNativePath(privileges, actions),
            new ForcePurger(),
            MemoryCleanProfile.Aggressive);

        // ① 信息类号：155 = 0x9B = SystemRegistryReconciliationInformation。
        Assert.Equal(155, MemoryNativeMethods.SystemRegistryReconciliationInformation);
        Assert.Equal(0x9B, MemoryNativeMethods.SystemRegistryReconciliationInformation);

        // ② 计划：6 步，注册表缓存紧随文件缓存之后、脏页刷写之前；standby 仍然最后。
        Assert.Equal(
            "CombinePages,WorkingSets,FileCache,RegistryCache,ModifiedPages,StandbyLists",
            string.Join(",", MemoryCleanPipeline.PlanFor(MemoryCleanProfile.Aggressive).Select(MemoryStepResult.NameOf)));

        Assert.Equal(6, result.Steps.Count);
        Assert.Equal(6, result.PlannedSteps);
        Assert.Equal(nameof(MemoryCleanStep.FileCache), result.Steps[2].Step);
        Assert.Equal(nameof(MemoryCleanStep.RegistryCache), result.Steps[3].Step);
        Assert.Equal(nameof(MemoryCleanStep.ModifiedPages), result.Steps[4].Step);
        Assert.Equal(nameof(MemoryCleanStep.StandbyLists), result.Steps[^1].Step);

        // ③ 那条动作真的被请求了一次（真实现里它会发 NtSetSystemInformation(155, NULL, 0)）。
        Assert.Equal(1, actions.RegistryCacheCalls);
        Assert.True(
            privileges.Enabled.Contains(MemoryNativeMethods.SeProfileSingleProcessPrivilege),
            "注册表缓存步必须与内存类命令走同一条特权");

        Assert.Equal(MemoryStepState.Succeeded, result.Steps[3].State);
    }

    [Test]
    public static void MemoryRegistryCacheSlugAndEnumValuesAreStable()
    {
        // 短名与枚举名解耦：日志、CLI、验收脚本按它记账，改名不许跟着漂。
        Assert.Equal("registry-cache", MemoryStepResult.SlugOf(nameof(MemoryCleanStep.RegistryCache)));

        // 枚举值给 6 而不是插在 3：既有成员的值必须稳定（0..5 一个都没动）。
        Assert.Equal(0, (int)MemoryCleanStep.CombinePages);
        Assert.Equal(1, (int)MemoryCleanStep.WorkingSets);
        Assert.Equal(2, (int)MemoryCleanStep.FileCache);
        Assert.Equal(3, (int)MemoryCleanStep.ModifiedPages);
        Assert.Equal(4, (int)MemoryCleanStep.StandbyLists);
        Assert.Equal(5, (int)MemoryCleanStep.ManagedHeap);
        Assert.Equal(6, (int)MemoryCleanStep.RegistryCache);
    }

    // ------------------------------------------------------------------
    // ④ 自动路径绝不含这两项
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryAutomaticPathsNeverReachEitherNewAction()
    {
        // 三条自动路径的档位来源都是"默认参数值"。它们一旦被改成 Aggressive，
        // "自动路径绝不被激进"这条红线就没了——所以这里按反射钉住。
        var cleanProfileDefault = (MemoryCleanProfile)typeof(MemoryCleaner)
            .GetMethod(nameof(MemoryCleaner.Clean))!
            .GetParameters()
            .Single(p => p.Name == "profile")
            .DefaultValue!;

        Assert.Equal(MemoryCleanProfile.Conservative, cleanProfileDefault);

        var runIfDueProfileDefault = (MemoryCleanProfile)typeof(MemoryCleanScheduler)
            .GetMethod(nameof(MemoryCleanScheduler.RunIfDue))!
            .GetParameters()
            .Single(p => p.Name == "profile")
            .DefaultValue!;

        Assert.Equal(MemoryCleanProfile.Conservative, runIfDueProfileDefault);

        // 认不出来的 token（null / 拼错）一律按保守档：fail-safe，绝不因拼写而变激进。
        Assert.Equal(MemoryCleanProfile.Conservative, MemoryCleanProfiles.FromToken(null));
        Assert.Equal(MemoryCleanProfile.Conservative, MemoryCleanProfiles.FromToken("agressive"));

        // 自动路径的完整形态跑一遍：不传档位 + 用户空闲门生效 + standby 显式请求。
        var privileges = new ForcePrivilegeApi();
        var actions = new ForceActions();
        var steps = new FakeStepNative();

        var result = CleanWith(
            new ForceControl(),
            steps,
            new ForcePurger(),
            MemoryCleanProfile.Conservative,
            requestStandbyPurge: true,
            requireUserIdle: true,
            idleMinutes: 30);

        // 候选确实存在（否则下面的断言只是"候选为空时什么也没发生"）。
        Assert.Equal(1, result.CandidateCount);

        // 替身执行器一次都没拿到这两个步骤——全局清空与注册表缓存在自动路径上不可达。
        Assert.False(steps.Calls.Contains(MemoryCleanStep.WorkingSets), "自动路径不许调用全局清空工作集");
        Assert.False(steps.Calls.Contains(MemoryCleanStep.RegistryCache), "自动路径不许调用注册表缓存");
        Assert.Equal(0, actions.WorkingSetsCalls);
        Assert.Equal(0, actions.RegistryCacheCalls);
        Assert.False(result.Steps.Any(s => s.Step == nameof(MemoryCleanStep.RegistryCache)));
        Assert.Equal(5, result.Steps.Count);
    }

    // ------------------------------------------------------------------
    // ⑤ 权限不足：如实分类为 permission-denied，不假装成功
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryGlobalWorkingSetsWithoutPrivilegeIsReportedAsPermissionDenied()
    {
        // 模拟"令牌里没有 SeProfileSingleProcessPrivilege"的机器（普通用户就是这条路径）。
        var privileges = new ForcePrivilegeApi(unchecked((int)0xC0000061)); // STATUS_PRIVILEGE_NOT_HELD
        var actions = new ForceActions();
        var api = new WindowsMemoryStepApi(privileges, actions);

        // ① 拿不到特权就**不去撞内核**：动作一次都没发生，返回的码与"内核拒绝"是同一个。
        Assert.Equal(unchecked((int)0xC0000061), api.EmptyAllWorkingSets());
        Assert.Equal(0, actions.WorkingSetsCalls);
        Assert.Equal(0, privileges.Released.Count);   // 没拿到就没有"假还原"
        Assert.Equal(MemoryStepState.PermissionDenied, MemoryStepClassifier.Classify(unchecked((int)0xC0000061)));

        // ② 整轮跑一遍：这一步必须如实落在 permission-denied，而不是"succeeded"。
        var control = new ForceControl();
        var purger = new ForcePurger();

        var result = CleanWith(
            control,
            new WindowsMemoryStepNative(api),
            purger,
            MemoryCleanProfile.Aggressive);

        var workingSets = result.Steps.Single(s => s.Step == nameof(MemoryCleanStep.WorkingSets));

        Assert.Equal(MemoryStepState.PermissionDenied, workingSets.State);
        Assert.Equal("permission-denied", workingSets.StateToken);
        Assert.Equal(unchecked((int)0xC0000061), workingSets.NativeStatus);
        Assert.True(
            workingSets.Detail.StartsWith("global=not-admin ", StringComparison.Ordinal),
            "Detail 必须说清全局那一条没成功：" + workingSets.Detail);

        // ③ 逐进程那部分的账目不被吞掉：它确实做了，但**不能**拿来冒充全局结局。
        Assert.True(workingSets.Detail.Contains("trimmed=1/1", StringComparison.Ordinal), workingSets.Detail);
        Assert.Equal(1, control.TrimCalls.Count);
        Assert.Equal(1, result.TrimmedCount);

        // ④ 一个步骤失败不中断整轮：后面的步骤照常走完，standby 仍然最后。
        Assert.Equal(6, result.Steps.Count);
        Assert.Equal(nameof(MemoryCleanStep.StandbyLists), result.Steps[^1].Step);
        Assert.Equal(MemoryStepState.Succeeded, result.Steps[^1].State);
        Assert.Equal(1, purger.AllCalls);
    }

    [Test]
    public static void MemoryRegistryCacheWithoutPrivilegeIsReportedAsPermissionDenied()
    {
        var privileges = new ForcePrivilegeApi(unchecked((int)0xC0000061));
        var actions = new ForceActions();
        var api = new WindowsMemoryStepApi(privileges, actions);

        Assert.Equal(unchecked((int)0xC0000061), api.PurgeRegistryCache());
        Assert.Equal(0, actions.RegistryCacheCalls);

        var result = CleanWith(
            new ForceControl(),
            new WindowsMemoryStepNative(api),
            new ForcePurger(),
            MemoryCleanProfile.Aggressive);

        var registry = result.Steps.Single(s => s.Step == nameof(MemoryCleanStep.RegistryCache));

        Assert.Equal(MemoryStepState.PermissionDenied, registry.State);
        Assert.Equal("permission-denied", registry.StateToken);
        Assert.Equal(unchecked((int)0xC0000061), registry.NativeStatus);

        // 一个步骤没权限不中断整轮：standby 那一步照常跑到。
        Assert.Equal(6, result.Steps.Count);
        Assert.Equal(nameof(MemoryCleanStep.StandbyLists), result.Steps[^1].Step);
        Assert.Equal(MemoryStepState.Succeeded, result.Steps[^1].State);
    }

    // ------------------------------------------------------------------
    // ⑥ 作用域收窄（--only-pid）时不做全局动作
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryGlobalWorkingSetsIsSkippedWhenTheScopeIsNarrowedByOnlyPid()
    {
        var privileges = new ForcePrivilegeApi();
        var actions = new ForceActions();
        var control = new ForceControl();

        var result = CleanWith(
            control,
            RealNativePath(privileges, actions),
            new ForcePurger(),
            MemoryCleanProfile.Aggressive,
            onlyPids: new[] { 21_001 });

        // 一条清空全机的命令与"只动我指定的这几个 pid"语义互斥：作用域是调用方给的边界。
        Assert.Equal(0, actions.WorkingSetsCalls);

        // 收窄时仍然逐个修剪（这就是"用 --only-pid 做功能验证"在激进档下依然安全的原因）。
        Assert.Equal(1, control.TrimCalls.Count);
        Assert.Equal(21_001, control.TrimCalls[0].Pid);

        var workingSets = result.Steps.Single(s => s.Step == nameof(MemoryCleanStep.WorkingSets));

        Assert.Equal(MemoryStepState.Succeeded, workingSets.State);
        Assert.True(
            workingSets.Detail.StartsWith("scope=only-pid ", StringComparison.Ordinal),
            "Detail 要说明这一轮为什么没走全局：" + workingSets.Detail);

        // 计划仍是激进档那一份（收窄作用域只改"碰谁"，不改"做哪几步"）。
        Assert.Equal(6, result.Steps.Count);
        Assert.True(result.Steps.Any(s => s.Step == nameof(MemoryCleanStep.RegistryCache)));
    }

    // ------------------------------------------------------------------
    // ⑦ 降级路径（游戏/全屏）仍然一步全局动作都不做
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryGameProtectionStillBlocksEveryForceAction()
    {
        var timeline = new List<string>();
        var privileges = new ForcePrivilegeApi();
        var actions = new ForceActions(timeline);
        var purger = new ForcePurger(timeline);

        var result = CleanWith(
            new ForceControl(timeline),
            RealNativePath(privileges, actions),
            purger,
            MemoryCleanProfile.Aggressive,
            gamePresent: () => true);   // 前台全屏 = 游戏在跑

        Assert.True(result.GameProtected);
        Assert.Equal(1, result.Steps.Count);
        Assert.Equal(nameof(MemoryCleanStep.ManagedHeap), result.Steps[0].Step);

        // 检测到游戏的降级路径**绝不做任何全局动作**：时间线上一条动作都没有。
        Assert.Equal(0, actions.CombineCalls);
        Assert.Equal(0, actions.WorkingSetsCalls);
        Assert.Equal(0, actions.FileCacheCalls);
        Assert.Equal(0, actions.RegistryCacheCalls);
        Assert.Equal(0, actions.ModifiedCalls);
        Assert.Equal(0, purger.AllCalls);
        Assert.Equal(0, purger.LowPriorityCalls);
        Assert.Equal(0, timeline.Count);
    }
}
