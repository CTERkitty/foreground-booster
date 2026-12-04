using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// 特权层的可测性用例（2026-11 / M3 修复 I5）。
///
/// <para>
/// 覆盖三条以前只有注释、没有断言的行为：
/// </para>
/// <list type="number">
///   <item>拿不到特权 → 如实返回 <c>PermissionDenied</c>，且<b>动作一次都没执行</b>；</item>
///   <item>启用过就一定要还原（成功路径与动作抛异常路径各自成对，未启用过则不假还原）；</item>
///   <item>命令 3（脏页刷写）免特权、绝不被特权失败挡掉（B1 的回归防线）。</item>
/// </list>
/// <para>
/// 另外覆盖 B1 顺带修出来的进程级引用计数（I1）、<c>Pause</c> 在已释放令牌源上的行为（I3），
/// 以及日志/CLI 共用的步骤摘要行（I4）。
/// </para>
///
/// <para>
/// <b>全程不碰真实令牌、不碰内核</b>：特权层与动作层都换成替身
/// （<see cref="FakePrivilegeApi"/> / <see cref="FakeStepActions"/>）。真实的
/// <c>WindowsPrivilegeApi</c> 与 <c>NativeMemoryStepActions</c> 在本文件里一次都没有被调用——
/// 开发会话的令牌是提升过的，真调一次就是真的改一次开发机的内核状态。
/// </para>
/// </summary>
internal static class MemoryCleanPrivilegeTests
{
    /// <summary>STATUS_PRIVILEGE_NOT_HELD：真实实现里 ERROR_NOT_ALL_ASSIGNED (1300) 映射到的结局。</summary>
    private const int PrivilegeMissing = unchecked((int)0xC0000061);

    private const int ActionFailed = unchecked((int)0xC0000010);

    // ------------------------------------------------------------------
    // 替身
    // ------------------------------------------------------------------

    /// <summary>特权替身：可配置"成功 / 特权不在令牌里 / 直接抛"，并记录每一次启用与还原。</summary>
    private sealed class FakePrivilegeApi : IPrivilegeApi
    {
        private readonly int _status;
        private readonly bool _throws;

        public FakePrivilegeApi(int status = 0, bool throws = false)
        {
            _status = status;
            _throws = throws;
        }

        /// <summary>每次 <see cref="Enable"/> 请求的特权（LUID 低 32 位），按调用顺序。</summary>
        public List<uint> Enabled { get; } = new();

        /// <summary>每次 <see cref="Release"/> 交出的状态。计数 = 真还了几次。</summary>
        public List<object?> Released { get; } = new();

        public int Enable(uint privilege, out object? state)
        {
            Enabled.Add(privilege);

            if (_throws)
            {
                throw new InvalidOperationException("token-api-exploded");
            }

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

    /// <summary>动作替身：只记数、返回指定状态，绝不碰内核。</summary>
    private sealed class FakeStepActions : IMemoryStepActions
    {
        private readonly int _status;
        private readonly bool _throws;

        public FakeStepActions(int status = 0, bool throws = false)
        {
            _status = status;
            _throws = throws;
        }

        public int CombineCalls { get; private set; }

        public int FileCacheCalls { get; private set; }

        public int ModifiedCalls { get; private set; }

        /// <summary>M8：全局清空工作集（<c>cmd=2</c>）被调用的次数。</summary>
        public int WorkingSetsCalls { get; private set; }

        /// <summary>M8：注册表缓存（类 155）被调用的次数。</summary>
        public int RegistryCacheCalls { get; private set; }

        public int CombinePhysicalMemory()
        {
            CombineCalls++;
            if (_throws)
            {
                throw new InvalidOperationException("combine-exploded");
            }

            return _status;
        }

        public int SetSystemFileCache()
        {
            FileCacheCalls++;
            return _status;
        }

        public int FlushModifiedList()
        {
            ModifiedCalls++;
            return _status;
        }

        public int EmptyAllWorkingSets()
        {
            WorkingSetsCalls++;
            return _status;
        }

        public int PurgeRegistryCache()
        {
            RegistryCacheCalls++;
            return _status;
        }
    }

    // ------------------------------------------------------------------
    // ① 拿不到特权：如实分类，且动作一次都没执行
    // ------------------------------------------------------------------

    [Test]
    public static void PrivilegedStepsReportPermissionDeniedAndNeverRunTheAction()
    {
        var privileges = new FakePrivilegeApi(PrivilegeMissing);
        var actions = new FakeStepActions();
        var api = new WindowsMemoryStepApi(privileges, actions);

        Assert.Equal(PrivilegeMissing, api.CombinePhysicalMemory());
        Assert.Equal(PrivilegeMissing, api.SetSystemFileCache());

        // 关键：不是"返回了失败码"就算数——动作必须**一次都没发生**
        // （提升过的会话里真调一次就是真的动一次内核）。
        Assert.Equal(0, actions.CombineCalls);
        Assert.Equal(0, actions.FileCacheCalls);

        // 分类必须落在 permission-denied 这一档，而不是笼统的 failed。
        Assert.Equal(MemoryStepState.PermissionDenied, MemoryStepClassifier.Classify(PrivilegeMissing));
        Assert.Equal(MemoryStepState.PermissionDenied, MemoryStepClassifier.Classify(MemoryNativeMethods.HResultPrivilegeNotHeld));
        Assert.Equal("permission-denied", MemoryStepResult.TokenOf(MemoryStepClassifier.Classify(PrivilegeMissing)));
    }

    // ------------------------------------------------------------------
    // ② 启用过必还原（成对性）
    // ------------------------------------------------------------------

    [Test]
    public static void PrivilegeIsAlwaysReleasedWhenItWasAcquired()
    {
        var privileges = new FakePrivilegeApi();
        var actions = new FakeStepActions();
        var api = new WindowsMemoryStepApi(privileges, actions);

        Assert.Equal(0, api.CombinePhysicalMemory());
        Assert.Equal(1, actions.CombineCalls);
        Assert.Equal(1, privileges.Enabled.Count);
        Assert.Equal(1, privileges.Released.Count);      // 启用过就一定还原

        // 动作抛异常时也不许漏还原：Release 在 finally 里。
        var throwingPrivileges = new FakePrivilegeApi();
        var throwingApi = new WindowsMemoryStepApi(throwingPrivileges, new FakeStepActions(throws: true));

        Assert.Throws<InvalidOperationException>(() => throwingApi.CombinePhysicalMemory());
        Assert.Equal(1, throwingPrivileges.Enabled.Count);
        Assert.Equal(1, throwingPrivileges.Released.Count);

        // 压根没拿到特权时不做"假还原"：没有状态可还。
        var missing = new FakePrivilegeApi(PrivilegeMissing);
        var missingApi = new WindowsMemoryStepApi(missing, new FakeStepActions());
        Assert.Equal(PrivilegeMissing, missingApi.CombinePhysicalMemory());
        Assert.Equal(0, missing.Released.Count);
    }

    // ------------------------------------------------------------------
    // ③ 命令 3 免特权：B1 的回归防线
    // ------------------------------------------------------------------

    [Test]
    public static void ModifiedPageFlushRunsWithoutAnyPrivilegeAndIsNeverBlockedByIt()
    {
        // 模拟一台"令牌里没有 SeProfileSingleProcessPrivilege"的机器（普通用户就是）。
        var privileges = new FakePrivilegeApi(PrivilegeMissing);
        var actions = new FakeStepActions();
        var api = new WindowsMemoryStepApi(privileges, actions);

        Assert.Equal(PrivilegeMissing, api.CombinePhysicalMemory());   // 合并页确实需要特权

        // 脏页刷写：内核 MmIssueMemoryListCommand 对 cmd==3 短路免检特权，
        // 所以这一步必须照跑，而且**一次特权申请都不该发生**。
        Assert.Equal(0, api.FlushModifiedList());
        Assert.Equal(1, actions.ModifiedCalls);
        Assert.Equal(1, privileges.Enabled.Count);   // 只有上面的 Combine 申请过

        // 经默认步骤执行器（WindowsMemoryStepNative）也一样：不允许被特权失败挡掉。
        var viaNative = new WindowsMemoryStepNative(new WindowsMemoryStepApi(privileges, actions));
        Assert.Equal(0, viaNative.Execute(MemoryCleanStep.ModifiedPages));
        Assert.Equal(2, actions.ModifiedCalls);
        Assert.Equal(1, privileges.Enabled.Count);

        // 内核那一侧的真实失败码也要照原样带出来（不粉饰成成功）。
        var failing = new WindowsMemoryStepApi(privileges, new FakeStepActions(status: ActionFailed));
        Assert.Equal(ActionFailed, failing.FlushModifiedList());
        Assert.Equal(MemoryStepState.Unsupported, MemoryStepClassifier.Classify(ActionFailed));
    }

    // ------------------------------------------------------------------
    // 压码：底层抛异常不上抛
    // ------------------------------------------------------------------

    [Test]
    public static void PrivilegeGuardCompressesAThrowingApiIntoAFailureCode()
    {
        var guard = PrivilegeGuard.Acquire(MemoryNativeMethods.SeProfileSingleProcessPrivilege, new FakePrivilegeApi(throws: true));

        Assert.False(guard.Ok);
        Assert.Equal(MemoryNativeMethods.StatusInvalidDeviceRequest, guard.Status);

        guard.Dispose();   // 幂等，且没有状态可还
        guard.Dispose();
    }

    // ------------------------------------------------------------------
    // I1：引用计数 —— 计数归零才动令牌
    // ------------------------------------------------------------------

    [Test]
    public static void PrivilegeRefCountRestoresOnlyWhenTheLastHolderLeaves()
    {
        const uint profile = MemoryNativeMethods.SeProfileSingleProcessPrivilege;
        var refs = new PrivilegeRefCount();

        // 流 A 先启用（该特权本来在令牌里是禁用的）。
        Assert.True(refs.Enter(profile, hasPrevious: true, previousAttributes: 0, out var baselineA, out var hasBaselineA));
        Assert.True(hasBaselineA);
        Assert.Equal(0u, baselineA);

        // 流 B 后启用：它读到的是"已经启用"，但基准由 A 记着，B 不许覆盖。
        Assert.False(refs.Enter(profile, hasPrevious: true, previousAttributes: 2, out _, out _));
        Assert.Equal(2, refs.CountOf(profile));

        // B 先退出：还有 A 在用，令牌一个字节都不许动（这正是 I1 那条误报的成因）。
        Assert.False(refs.Exit(profile, out _, out _));
        Assert.Equal(1, refs.CountOf(profile));

        // A 退出：计数归零，这次才还原，而且还原到 A 记的基准（0 = 禁用）。
        Assert.True(refs.Exit(profile, out var baseline, out var hasBaseline));
        Assert.True(hasBaseline);
        Assert.Equal(0u, baseline);
        Assert.Equal(0, refs.CountOf(profile));

        // 没有记录时绝不猜一个属性值去写令牌。
        Assert.False(refs.Exit(profile, out _, out _));
    }

    [Test]
    public static void PrivilegeRefCountRestoresTheBaselineOfTheFirstHolder()
    {
        const uint quota = MemoryNativeMethods.SeIncreaseQuotaPrivilege;
        var refs = new PrivilegeRefCount();

        // 该特权本来就在令牌里启用着（基准 = 2 = enabled）：最后一个离开的人要把它恢复成
        // "仍然启用"，而不是顺手关掉。
        Assert.True(refs.Enter(quota, hasPrevious: true, previousAttributes: 2, out _, out _));
        Assert.False(refs.Enter(quota, hasPrevious: true, previousAttributes: 2, out _, out _));
        Assert.False(refs.Exit(quota, out _, out _));

        Assert.True(refs.Exit(quota, out var baseline, out var hasBaseline));
        Assert.True(hasBaseline);
        Assert.Equal(2u, baseline);

        // 计数归零后表里不再留记录（第二个特权从没被碰过，也必须是 0）。
        Assert.Equal(0, refs.CountOf(quota));
        Assert.Equal(0, refs.CountOf(MemoryNativeMethods.SeProfileSingleProcessPrivilege));
    }

    // ------------------------------------------------------------------
    // N1：读 previous / 改令牌 / 登记基准必须落在同一临界区
    // ------------------------------------------------------------------

    /// <summary>
    /// N1 的确定性验证：把"第一条流已经在临界区里（= 已读完 previous、已改完令牌，正要去登记基准）"
    /// 这个瞬间<b>钉住</b>，再断言第二条流的登记被挡在临界区之外。
    ///
    /// <para>
    /// 真实的交错（A 改完令牌但还没登记 → B 读到 enabled → B 抢先登记 → 基准被记成 enabled →
    /// 归零时特权残留）没法靠"睡一会儿"稳定复现，所以这里直接验证它的<b>充要条件</b>：
    /// "改令牌 + 登记基准"与外部并发流的登记必须互斥。互斥一旦成立，B 只能排在 A 的登记之后，
    /// 于是它撞上的是"已经有持有者"、基准不会被改写——基准误记在结构上不可能发生。
    /// </para>
    ///
    /// <para>
    /// <b>全程不碰真实令牌</b>：只用纯逻辑的 <see cref="PrivilegeRefCount"/>；生产路径里
    /// "AdjustTokenPrivileges 在临界区内"由 <c>WindowsPrivilegeApi.Enable</c> / <c>Release</c>
    /// 的代码结构保证（改令牌的两处入口都在 <c>InCriticalSection</c> 里）。
    /// 本用例顺带钉住另一件事：临界区内调用 <c>Enter</c> 不会死锁（同一把锁可重入）。
    /// </para>
    /// </summary>
    [Test]
    public static void BaselineIsRegisteredInsideTheSameCriticalSectionAsTheTokenAdjustment()
    {
        const uint profile = MemoryNativeMethods.SeProfileSingleProcessPrivilege;
        var refs = new PrivilegeRefCount();

        using var inCriticalSection = new ManualResetEventSlim(false);
        using var mayLeaveCriticalSection = new ManualResetEventSlim(false);
        using var secondRegistered = new ManualResetEventSlim(false);

        // 流 A：进入临界区 = 读完 previous、改完令牌；随后在**同一临界区内**登记基准。
        var first = new Thread(() =>
        {
            refs.InCriticalSection(() =>
            {
                inCriticalSection.Set();
                mayLeaveCriticalSection.Wait(TimeSpan.FromSeconds(10));

                // 生产路径正是这个形状（WindowsPrivilegeApi.AdjustAndRegister）。
                refs.Enter(profile, hasPrevious: true, previousAttributes: 0, out _, out _);
            });
        })
        {
            IsBackground = true,
        };
        first.Start();

        Assert.True(inCriticalSection.Wait(TimeSpan.FromSeconds(10)), "第一条流没能进入临界区");

        // 流 B：它读到的"当前属性"已经是 enabled（2）——因为 A 已经把令牌改过了。
        var second = new Thread(() =>
        {
            refs.Enter(profile, hasPrevious: true, previousAttributes: 2, out _, out _);
            secondRegistered.Set();
        })
        {
            IsBackground = true,
        };
        second.Start();

        // ① 互斥：A 还在临界区里时，B 的登记必须进不来——这正是 N1 的那条窗口。
        //    这条断言只会"漏检"不会"误报"：实现正确时 B 必然被锁挡住，万一 B 还没被调度起来，
        //    最多是这次没测出来，不会假失败。
        Assert.False(
            secondRegistered.Wait(TimeSpan.FromMilliseconds(300)),
            "登记基准必须与\"读 previous / 改令牌\"互斥（N1）：否则后到的流会把基准覆盖成\"已启用\"");

        mayLeaveCriticalSection.Set();

        // ② 放行后 B 必须登记得上（否则就是把登记永久挡住了，属于修过头）。
        Assert.True(secondRegistered.Wait(TimeSpan.FromSeconds(10)), "第一条流离开临界区后，第二条流必须能登记");
        Assert.True(first.Join(TimeSpan.FromSeconds(10)), "第一条流必须已退出临界区");

        // ③ 关键断言：基准仍是 A 记下的 0（本来就是禁用），没有被 B 读到的 2 覆盖。
        Assert.Equal(2, refs.CountOf(profile));
        Assert.False(refs.Exit(profile, out _, out _));                 // B 先走：还有 A 在，令牌一个字节都不动
        Assert.True(refs.Exit(profile, out var baseline, out var hasBaseline));
        Assert.True(hasBaseline);
        Assert.Equal(0u, baseline);                                     // ← 修 N1 之前这里会是 2（= 特权残留）
        Assert.Equal(0, refs.CountOf(profile));
    }

    /// <summary>
    /// 临界区里的动作抛异常时，锁必须被释放：真实路径上 <c>AdjustTokenPrivileges</c> 抛出
    /// （或 marshal 失败）就会走这条路，锁泄漏会让之后每一次 Acquire 都永久卡死。
    /// </summary>
    [Test]
    public static void CriticalSectionIsReleasedEvenWhenTheTokenAdjustmentThrows()
    {
        var refs = new PrivilegeRefCount();

        Assert.Throws<InvalidOperationException>(() =>
            refs.InCriticalSection(() =>
            {
                throw new InvalidOperationException("adjust-exploded");
            }));

        // 锁没被吞掉：后续登记照常（同一条"改令牌抛异常"的真实形状）。
        Assert.True(refs.Enter(MemoryNativeMethods.SeIncreaseQuotaPrivilege, hasPrevious: false, previousAttributes: 0, out _, out _));
        Assert.Equal(1, refs.CountOf(MemoryNativeMethods.SeIncreaseQuotaPrivilege));
        Assert.True(refs.Exit(MemoryNativeMethods.SeIncreaseQuotaPrivilege, out _, out _));
    }

    // ------------------------------------------------------------------
    // I3：令牌源已被释放时不许抛
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryPipelineSurvivesADisposedCancellationTokenSource()
    {
        var cts = new CancellationTokenSource();
        var token = cts.Token;

        var pipeline = new MemoryCleanPipeline(
            execute: step =>
            {
                if (step == MemoryCleanStep.ModifiedPages)
                {
                    // 模拟 EngineHost.StopAutoCleanTimer 在在途的一轮跑着时释放令牌源：
                    // 已 Dispose 的 CTS 上访问 WaitHandle / WaitOne 会抛 ObjectDisposedException，
                    // 异常会一路上抛成 UI 的"清理失败"。
                    cts.Dispose();
                }

                return MemoryStepExecution.Ok();
            },
            gamePresent: () => false,
            wait: _ => { },
            cancellationToken: token);

        MemoryCleanPipelineReport? report = null;
        Exception? thrown = null;

        try
        {
            report = pipeline.Run();
        }
        catch (Exception ex)
        {
            thrown = ex;
        }

        Assert.True(thrown is null, "已释放的令牌源不得让整轮清理抛异常（I3）：" + thrown);
        Assert.True(report is not null);
        Assert.False(report!.Cancelled);
        Assert.Equal(5, report.Steps.Count);   // 五步照样走完
    }

    [Test]
    public static void MemoryPipelineStopsCleanlyWhenTheTokenWasCancelledAndThenDisposed()
    {
        var cts = new CancellationTokenSource();
        var token = cts.Token;
        cts.Cancel();
        cts.Dispose();

        var pipeline = new MemoryCleanPipeline(
            execute: _ => MemoryStepExecution.Ok(),
            gamePresent: () => false,
            wait: _ => { },
            cancellationToken: token);

        var report = pipeline.Run();

        Assert.True(report.Cancelled);
        Assert.Equal(0, report.Steps.Count);
    }

    // ------------------------------------------------------------------
    // I4：步骤摘要行（日志 event=memclean-steps 与 CLI 人类摘要共用）
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryStepSummaryLineNamesEveryStepAndItsOutcome()
    {
        var steps = new[]
        {
            new MemoryStepResult(MemoryStepResult.NameOf(MemoryCleanStep.CombinePages), MemoryStepState.Succeeded, 0, 12, "ok"),
            new MemoryStepResult(MemoryStepResult.NameOf(MemoryCleanStep.WorkingSets), MemoryStepState.Succeeded, 0, 34, "trimmed=1/1"),
            new MemoryStepResult(MemoryStepResult.NameOf(MemoryCleanStep.FileCache), MemoryStepState.PermissionDenied, PrivilegeMissing, 1, "permission-denied:not-admin"),
            new MemoryStepResult(MemoryStepResult.NameOf(MemoryCleanStep.ModifiedPages), MemoryStepState.Succeeded, 0, 8, "ok"),
            new MemoryStepResult(MemoryStepResult.NameOf(MemoryCleanStep.StandbyLists), MemoryStepState.Skipped, 0, 0, "not-requested"),
        };

        Assert.Equal(
            "combine=ok working-sets=ok file-cache=permission-denied modified-pages=ok standby=skipped game-protected=false",
            MemoryStepResult.Summarize(steps, gameProtected: false));

        Assert.True(
            MemoryStepResult.Summarize(steps, gameProtected: true).EndsWith("game-protected=true", StringComparison.Ordinal),
            "降级必须能被一眼看出来");

        // 短名与枚举名解耦：日志、CLI 的 steps 块与验收脚本都按它对账，重命名枚举成员不许改它。
        Assert.Equal("combine", MemoryStepResult.SlugOf(MemoryStepResult.NameOf(MemoryCleanStep.CombinePages)));
        Assert.Equal("working-sets", MemoryStepResult.SlugOf(MemoryStepResult.NameOf(MemoryCleanStep.WorkingSets)));
        Assert.Equal("managed-heap", MemoryStepResult.SlugOf(MemoryStepResult.NameOf(MemoryCleanStep.ManagedHeap)));
    }
}
