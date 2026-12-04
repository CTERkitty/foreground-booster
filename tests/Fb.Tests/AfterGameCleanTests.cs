using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// M5「游戏/全屏结束后清理一次」（事件驱动）测试。
///
/// <para>
/// <b>隔离</b>：前台采样、时钟、延迟、清理动作全部注入 —— 测试期间
/// <b>不建 ForegroundTracker、不读真实前台、不睡 10 分钟、不修剪任何进程、不执行任何系统级动作</b>
/// （清理走 <see cref="FakeStepNative"/> + 恒"读不到工作集"的 cleaner，候选永远为 0；
/// standby 不请求，所以真实 purger 一次都不会被调到）。
/// 唯一碰真实世界的只有 <c>MemoryStatus.Sample()</c> 的只读采样（与既有 T7/T9 测试同款）。
/// </para>
///
/// <para>
/// <b>不能在这里验证的</b>：「真的启动一个全屏游戏、退出、等 10 分钟看它清一次」——
/// 那需要真实游戏与真实前台事件，只能人工验。本文件证明的是"给定这些前台事件，判定与动作正确"。
/// </para>
/// </summary>
internal static class AfterGameCleanTests
{
    /// <summary>保守档：与 config.json 默认值一致（thresholdMb=300 / maxProcesses=30）。</summary>
    private static readonly MemoryCleanOptions Conservative = new MemoryCleanOptions();

    // ------------------------------------------------------------------
    // 注入件
    // ------------------------------------------------------------------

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

    private sealed class TestClock
    {
        public DateTime Now { get; set; } = new(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);

        public DateTime Read() => Now;
    }

    /// <summary>可控延迟：不去睡，由测试决定"到期"还是"取消"。</summary>
    private sealed class ManualDelay
    {
        private readonly List<(TimeSpan Span, TaskCompletionSource Tcs)> _waits = new();

        public IReadOnlyList<TimeSpan> Spans
        {
            get { lock (_waits) { return _waits.Select(w => w.Span).ToArray(); } }
        }

        public int CanceledCount
        {
            get { lock (_waits) { return _waits.Count(w => w.Tcs.Task.IsCanceled); } }
        }

        public int CompletedCount
        {
            get { lock (_waits) { return _waits.Count(w => w.Tcs.Task.IsCompletedSuccessfully); } }
        }

        public Task Wait(TimeSpan span, CancellationToken cancellationToken)
        {
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_waits)
            {
                _waits.Add((span, tcs));
            }

            cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
            return tcs.Task;
        }

        /// <summary>让最近一次尚未结束的延迟"到期"。</summary>
        public void CompleteNext()
        {
            TaskCompletionSource? next;
            lock (_waits)
            {
                next = _waits.FirstOrDefault(w => !w.Tcs.Task.IsCompleted).Tcs;
            }

            next?.TrySetResult();
        }

        public bool WaitForCall(int count, int timeoutMs = 5000)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (Environment.TickCount64 < deadline)
            {
                lock (_waits)
                {
                    if (_waits.Count >= count)
                    {
                        return true;
                    }
                }

                Thread.Sleep(5);
            }

            return false;
        }
    }

    private static ForegroundSample Fg(bool fullscreen, bool known = true, int? pid = 4242) =>
        new(true, pid, null, "test", fullscreen, known);

    private static IdleSample Idle(double minutes) => new(true, (uint)Math.Round(minutes * 60_000), "test");

    private static CpuIdleSample Cpu(double percent) => new(true, percent, 1000, "test");

    /// <summary>候选恒为 0 的 cleaner：任何真实修剪都记在 <see cref="RecordingControl"/> 里（绝不动真进程）。</summary>
    private static MemoryCleaner QuietCleaner(RecordingControl control, double idleMinutes = 30) =>
        new(
            control,
            _ => new WorkingSetSample(false, 0, "test-unreadable"),
            () => Fg(fullscreen: false),
            () => Idle(idleMinutes),
            new FakeStepNative());

    private static AfterGameCleanCoordinator MakeCoordinator(
        RecordingControl? control = null,
        MemoryCleaner? cleaner = null,
        MemoryCleanConfigStore? store = null,
        Func<ForegroundSample>? probe = null,
        TestClock? clock = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        AfterGameCleanSettings? settings = null,
        List<AfterGameCleanStatus>? outcomes = null,
        double cleanerIdleMinutes = 30)
    {
        var theClock = clock ?? new TestClock();
        return new AfterGameCleanCoordinator(
            settings: settings ?? AfterGameCleanSettings.Default,
            cleanOptions: Conservative,
            cleaner: cleaner ?? QuietCleaner(control ?? new RecordingControl(), cleanerIdleMinutes),
            store: store,
            onlyPids: null,
            purgeStandby: false,
            foregroundProbe: probe ?? (() => Fg(fullscreen: false)),
            clock: theClock.Read,
            delay: delay,
            journalFactory: null,
            onOutcome: outcomes is null ? null : outcomes.Add);
    }

    private static void WaitUntil(Func<bool> condition, string what, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
            {
                return;
            }

            Thread.Sleep(10);
        }

        Assert.True(condition(), "等待超时：" + what);
    }

    private static string NewTempDirectory()
    {
        // 不用 Path.GetTempPath()：agent 沙箱拒写 %TEMP%。
        var directory = Path.Combine(AppContext.BaseDirectory, "_aftergame-" + Guid.NewGuid().ToString("N")[..8]);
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
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------------------------------
    // 常量与默认值
    // ------------------------------------------------------------------

    [Test]
    public static void AfterGameFullscreenToleranceIsFourPixels()
    {
        // 用户裁决：很多游戏以无框窗口运行、故意留一条边，2px 会漏判成"非全屏"，
        // 于是"正在玩游戏"被认成"没在玩游戏"。这个常量的两个使用点
        //（ForegroundTracker.IsFullscreenWindow 与 ForegroundProbe.LooksFullscreen）本就必须一致，
        // 所以在这里把它钉死：有人改回 2（或改别处去）会立刻红。
        Assert.Equal(4, ForegroundInterop.FullscreenTolerancePx);

        // 全屏判定仍然只有"矩形 vs 显示器矩形"一种实现：本任务的协调器里没有任何窗口矩形比较，
        // 只消费 ForegroundSample.IsFullscreen（这里用"源码里不出现这些 API/调用"做一个粗但有效的护栏；
        // 类型注释里会**提到** MemoryCleanGate 的名字，所以检查的是"调用点"而不是"名字"）。
        var coordinatorSource = File.ReadAllText(Path.Combine(SourceRoot(), "src", "Fb.Core", "Memory", "AfterGameCleanCoordinator.cs"));
        Assert.False(coordinatorSource.Contains("GetMonitorInfoW", StringComparison.Ordinal), "协调器不得自己判全屏");
        Assert.False(coordinatorSource.Contains("MonitorFromWindow", StringComparison.Ordinal), "协调器不得自己判全屏");
        Assert.False(coordinatorSource.Contains("MemoryCleanGate.", StringComparison.Ordinal), "事件驱动路径不得调用门禁");
        Assert.False(coordinatorSource.Contains("CpuIdleProbe", StringComparison.Ordinal), "事件驱动路径不得做 CPU 空闲采样");
        Assert.False(coordinatorSource.Contains("UserIdleProbe", StringComparison.Ordinal), "事件驱动路径不得做键鼠空闲采样");
    }

    private static string SourceRoot()
    {
        // 测试 exe 在 tests/Fb.Tests/bin/Release/net8.0-windows/ 下，往上 5 层是仓库根。
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && directory is not null; i++)
        {
            if (File.Exists(Path.Combine(directory.FullName, "build.ps1")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new AssertionException("找不到仓库根（build.ps1）");
    }

    [Test]
    public static void AfterGameSettingsDefaultToTenAndThirtyMinutes()
    {
        Assert.Equal(10, AfterGameCleanSettings.DefaultDelayMinutes);
        Assert.Equal(30, AfterGameCleanSettings.DefaultMinIntervalMinutes);

        var settings = AfterGameCleanSettings.Default;
        Assert.Equal(10, settings.DelayMinutes);
        Assert.Equal(30, settings.MinIntervalMinutes);
        Assert.True(
            settings.Describe().Contains("afterGameDelayMinutes=10", StringComparison.Ordinal),
            "Describe 必须回显延迟：" + settings.Describe());
        Assert.True(
            settings.Describe().Contains("afterGameMinIntervalMinutes=30", StringComparison.Ordinal),
            "Describe 必须回显最小间隔：" + settings.Describe());

        // 钳制：下限锁住"退出即清"与"刚清完又清"。
        var clamped = new AfterGameCleanSettings { DelayMinutes = 0, MinIntervalMinutes = 5 }.Clamped();
        Assert.Equal(1, clamped.DelayMinutes);
        Assert.Equal(10, clamped.MinIntervalMinutes);
        Assert.Equal(2, clamped.ClampNotes.Count);
    }

    // ------------------------------------------------------------------
    // ① 事件检测：只有「全屏 → 非全屏」才启动延迟
    // ------------------------------------------------------------------

    [Test]
    public static void AfterGameFullscreenExitArmsTenMinuteDelay()
    {
        var clock = new TestClock();
        var delay = new ManualDelay();
        var outcomes = new List<AfterGameCleanStatus>();
        using var coordinator = MakeCoordinator(clock: clock, delay: delay.Wait, outcomes: outcomes);

        coordinator.Observe(Fg(fullscreen: true));
        Assert.False(coordinator.IsPending, "只观察到全屏不该启动延迟");
        Assert.True(coordinator.LastStatus is null, "全屏本身不是触发条件，不该记结局");

        clock.Now += TimeSpan.FromMinutes(1);
        coordinator.Observe(Fg(fullscreen: false));

        Assert.True(coordinator.IsPending, "全屏 → 非全屏必须启动延迟");
        Assert.Equal(clock.Now, coordinator.PendingSinceUtc!.Value);
        Assert.Equal(AfterGameCleanStatus.OutcomeDelayArmed, coordinator.LastStatus!.Outcome);
        Assert.Equal(1, outcomes.Count);

        Assert.True(delay.WaitForCall(1), "延迟必须被排定");
        Assert.Equal(TimeSpan.FromMinutes(10), delay.Spans.Single(), "延迟必须是 10 分钟（不是 5 分钟）");
    }

    [Test]
    public static void AfterGameNonFullscreenToNonFullscreenNeverArms()
    {
        var delay = new ManualDelay();
        using var coordinator = MakeCoordinator(delay: delay.Wait);

        coordinator.Observe(Fg(fullscreen: false));
        coordinator.Observe(Fg(fullscreen: false));
        coordinator.Observe(Fg(fullscreen: false));

        Assert.False(coordinator.IsPending, "一直非全屏是常态，绝不能触发");
        Assert.True(coordinator.LastStatus is null, "常态不该产生任何结局/日志");
        Assert.Equal(0, delay.Spans.Count);
    }

    [Test]
    public static void AfterGameUnknownForegroundStateDoesNotArm()
    {
        using var coordinator = MakeCoordinator();

        coordinator.Observe(Fg(fullscreen: true));
        coordinator.Observe(new ForegroundSample(false, null, null, "probe-failed"));

        Assert.False(coordinator.IsPending, "前台状态未知既不是全屏也不是非全屏，不能制造假转换");
        Assert.True(coordinator.LastStatus is null);
    }

    [Test]
    public static void AfterGameRefocusFullscreenCancelsPendingDelay()
    {
        var delay = new ManualDelay();
        using var coordinator = MakeCoordinator(delay: delay.Wait);

        coordinator.Observe(Fg(fullscreen: true));
        coordinator.Observe(Fg(fullscreen: false));
        Assert.True(coordinator.IsPending);
        Assert.True(delay.WaitForCall(1));

        // 用户又开了游戏（或全屏视频）。
        coordinator.Observe(Fg(fullscreen: true));

        Assert.False(coordinator.IsPending, "又进全屏必须取消在途延迟");
        Assert.Equal(AfterGameCleanStatus.OutcomeCancelledFullscreen, coordinator.LastStatus!.Outcome);
        WaitUntil(() => delay.CanceledCount == 1, "延迟任务应被取消");
        Assert.Equal(0, delay.CompletedCount, "被取消的延迟不该再到期");
    }

    [Test]
    public static void AfterGameNonFullscreenEventsDuringDelayDoNotResetIt()
    {
        var clock = new TestClock();
        var delay = new ManualDelay();
        using var coordinator = MakeCoordinator(clock: clock, delay: delay.Wait);

        coordinator.Observe(Fg(fullscreen: true));
        coordinator.Observe(Fg(fullscreen: false));
        var armedAt = coordinator.PendingSinceUtc!.Value;
        Assert.True(delay.WaitForCall(1));

        clock.Now += TimeSpan.FromMinutes(5);
        coordinator.Observe(Fg(fullscreen: false)); // 换了个普通窗口：非全屏 → 非全屏

        Assert.True(coordinator.IsPending, "延迟不该被取消");
        Assert.Equal(armedAt, coordinator.PendingSinceUtc!.Value);
        Assert.Equal(1, delay.Spans.Count, "延迟不该被重新排一次（否则来回切窗口会把清理无限推迟）");
    }

    // ------------------------------------------------------------------
    // ② 延迟到期 → 复查
    // ------------------------------------------------------------------

    [Test]
    public static void AfterGameDelayExpiryRecheckSeesFullscreenAndCancels()
    {
        var control = new RecordingControl();
        var clock = new TestClock();
        var delay = new ManualDelay();
        var fullscreen = true;

        using var coordinator = MakeCoordinator(
            control: control,
            probe: () => Fg(fullscreen),
            clock: clock,
            delay: delay.Wait);

        coordinator.Observe(Fg(fullscreen: true));
        coordinator.Observe(Fg(fullscreen: false));
        Assert.True(delay.WaitForCall(1));

        // 10 分钟到了，但用户已经把游戏重新打开（复查时必须发现）。
        clock.Now += TimeSpan.FromMinutes(10);
        delay.CompleteNext();

        WaitUntil(
            () => coordinator.LastStatus?.Outcome == AfterGameCleanStatus.OutcomeCancelledFullscreen,
            "到期复查发现又全屏 → 取消");

        Assert.Equal(0, control.TrimCalls.Count, "取消的轮次绝不能修剪任何进程");
        Assert.True(coordinator.LastStatus!.Result is null);
    }

    [Test]
    public static void AfterGameDelayExpiryRecheckCleansWhenAllConditionsPass()
    {
        var control = new RecordingControl();
        var clock = new TestClock();
        var delay = new ManualDelay();
        var outcomes = new List<AfterGameCleanStatus>();

        using var coordinator = MakeCoordinator(
            control: control,
            probe: () => Fg(fullscreen: false),
            clock: clock,
            delay: delay.Wait,
            outcomes: outcomes);

        coordinator.Observe(Fg(fullscreen: true));
        coordinator.Observe(Fg(fullscreen: false));
        Assert.True(delay.WaitForCall(1));

        clock.Now += TimeSpan.FromMinutes(10);
        delay.CompleteNext();

        WaitUntil(() => coordinator.LastStatus?.Outcome == AfterGameCleanStatus.OutcomeCleaned, "到期复查应真的清理一次");

        var result = coordinator.LastStatus!.Result;
        Assert.NotNull(result, "清理结局必须带上结果对象");
        Assert.Equal(AfterGameCleanStatus.TriggerToken, result!.Trigger, "trigger 必须是 after-game");
        Assert.Equal(0, control.TrimCalls.Count, "测试机上一个进程都不该被修剪（候选恒为 0）");
        Assert.True(outcomes.Count >= 2, "延迟排定与清理结局都要回调宿主");

        // 清理必须走保守档。
        Assert.Equal(MemoryCleanOptions.DefaultThresholdMb, coordinator.CleanOptions.ThresholdMb);
        Assert.Equal(MemoryCleanOptions.DefaultMaxProcesses, coordinator.CleanOptions.MaxProcesses);
    }

    [Test]
    public static void AfterGameRecheckCancelsWhenFullscreenAgain()
    {
        var control = new RecordingControl();
        using var coordinator = MakeCoordinator(control: control, probe: () => Fg(fullscreen: true));

        // 从"全屏 → 非全屏"起算，但那一刻用户就又切回全屏了（复查直接看当前状态）。
        coordinator.Observe(Fg(fullscreen: false)); // 首次样本：非全屏（无转换）
        var result = coordinator.RecheckAsync().GetAwaiter().GetResult();

        Assert.True(result is null, "复查时若处于全屏必须取消");
        Assert.Equal(AfterGameCleanStatus.OutcomeCancelledFullscreen, coordinator.LastStatus!.Outcome);
        Assert.Equal(0, control.TrimCalls.Count);
    }

    [Test]
    public static void AfterGameRecheckIsConservativeWhenForegroundUnknown()
    {
        var control = new RecordingControl();
        using var coordinator = MakeCoordinator(
            control: control,
            probe: () => new ForegroundSample(false, null, null, "probe-failed"));

        var result = coordinator.RecheckAsync().GetAwaiter().GetResult();

        Assert.True(result is null, "前台状态测不出来时保守不清（fail-closed）");
        Assert.Equal(AfterGameCleanStatus.OutcomeForegroundUnknown, coordinator.LastStatus!.Outcome);
        Assert.Equal(0, control.TrimCalls.Count);
    }

    [Test]
    public static void AfterGameRecheckSkipsWithinThirtyMinuteMinInterval()
    {
        var directory = NewTempDirectory();
        var control = new RecordingControl();
        var clock = new TestClock();

        try
        {
            var store = new MemoryCleanConfigStore(Path.Combine(directory, "config.json"));
            store.Save(Conservative, clock.Now - TimeSpan.FromMinutes(5)); // 5 分钟前刚清过

            using var coordinator = MakeCoordinator(
                control: control,
                store: store,
                probe: () => Fg(fullscreen: false),
                clock: clock);

            var result = coordinator.RecheckAsync().GetAwaiter().GetResult();

            Assert.True(result is null, "距上次清理 < 30 分钟必须跳过");
            Assert.Equal(AfterGameCleanStatus.OutcomeSkippedMinInterval, coordinator.LastStatus!.Outcome);
            Assert.True(
                coordinator.LastStatus!.Detail!.Contains("remainingMinutes=25.0", StringComparison.Ordinal),
                "日志必须写明还差多久：" + coordinator.LastStatus!.Detail);
            Assert.Equal(0, control.TrimCalls.Count);

            // 30 分钟一到，同样的输入就该放行。
            clock.Now += TimeSpan.FromMinutes(26);
            var second = coordinator.RecheckAsync().GetAwaiter().GetResult();
            Assert.NotNull(second);
            Assert.Equal(AfterGameCleanStatus.OutcomeCleaned, coordinator.LastStatus!.Outcome);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void AfterGameCleanAdvancesSharedLastRunUtc()
    {
        var directory = NewTempDirectory();
        var clock = new TestClock();

        try
        {
            var path = Path.Combine(directory, "config.json");
            var store = new MemoryCleanConfigStore(path);

            using var coordinator = MakeCoordinator(
                control: new RecordingControl(),
                store: store,
                probe: () => Fg(fullscreen: false),
                clock: clock);

            Assert.True(store.Load().LastRunUtc is null, "起点：没有 lastRunUtc");

            var result = coordinator.RecheckAsync().GetAwaiter().GetResult();
            Assert.NotNull(result);

            // "上次清理时间"三条路径共享：事件驱动清完必须写回 config.json，
            // 否则紧接着的手动清理/定时清理看不到这一次，30 分钟最小间隔形同虚设。
            Assert.Equal(clock.Now, store.Load().LastRunUtc!.Value);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    // ------------------------------------------------------------------
    // ③ 不经过门禁（这是本任务的核心诉求）
    // ------------------------------------------------------------------

    [Test]
    public static void AfterGamePathIgnoresMemoryCleanGateConditions()
    {
        var control = new RecordingControl();

        // 先证明"同样的实测值，门禁一定拒绝"：CPU 只有 10% 空闲（<60）、键鼠刚动过（0.5 分钟 <5）。
        var gate = MemoryCleanGate.Combine(Conservative, Fg(fullscreen: false), Idle(0.5), Cpu(10));
        Assert.False(gate.Decision, "门禁在 CPU 忙 + 用户活跃时必须拒绝");
        Assert.Equal(MemoryCleanGate.CpuBusyReason, gate.Reason);

        // 事件驱动路径在**完全相同**的条件下仍然清理：它压根不看门禁三条件。
        using var coordinator = MakeCoordinator(
            control: control,
            probe: () => Fg(fullscreen: false),
            cleanerIdleMinutes: 0.5);

        var result = coordinator.RecheckAsync().GetAwaiter().GetResult();

        Assert.NotNull(result, "事件路径不受门禁三条件约束，必须照清");
        Assert.Equal(AfterGameCleanStatus.OutcomeCleaned, coordinator.LastStatus!.Outcome);
        Assert.True(result!.UserActive, "结果如实反映'用户活跃中'——但不作为拦截理由");
        Assert.True(
            coordinator.LastStatus!.Detail!.Contains("gate=skipped(by-design)", StringComparison.Ordinal),
            "日志必须显式写明这次没走门禁：" + coordinator.LastStatus!.Detail);
    }

    // ------------------------------------------------------------------
    // ④ 配置（config.json）
    // ------------------------------------------------------------------

    [Test]
    public static void AfterGameConfigStoreRoundTripsDelayAndInterval()
    {
        var directory = NewTempDirectory();

        try
        {
            var path = Path.Combine(directory, "config.json");

            // ① 缺字段 → 默认值（老 config.json 不用手改就能升级）
            var fresh = new MemoryCleanConfigStore(path).Load();
            Assert.Equal(10, fresh.AfterGame.DelayMinutes);
            Assert.Equal(30, fresh.AfterGame.MinIntervalMinutes);

            // ② 写回再读 → 原值返回
            var store = new MemoryCleanConfigStore(path);
            store.Save(Conservative, lastRunUtc: null, afterGame: new AfterGameCleanSettings
            {
                DelayMinutes = 15,
                MinIntervalMinutes = 45,
            });

            var reloaded = store.Load();
            Assert.Equal(15, reloaded.AfterGame.DelayMinutes);
            Assert.Equal(45, reloaded.AfterGame.MinIntervalMinutes);

            var text = File.ReadAllText(path);
            Assert.True(text.Contains("\"afterGameDelayMinutes\": 15", StringComparison.Ordinal), "config.json 必须有 afterGameDelayMinutes");
            Assert.True(text.Contains("\"afterGameMinIntervalMinutes\": 45", StringComparison.Ordinal), "config.json 必须有 afterGameMinIntervalMinutes");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void AfterGameConfigLegacyFileWithoutFieldsUsesDefaults()
    {
        var directory = NewTempDirectory();

        try
        {
            var path = Path.Combine(directory, "config.json");

            // 一份"旧版本"的 config.json：只有 M5 之前的字段，还有别的模块的段。
            File.WriteAllText(path, """
            {
              "memClean": {
                "thresholdMb": 300,
                "idleMinutes": 5,
                "maxProcesses": 30,
                "thresholdPercent": 95,
                "intervalMinutes": 240,
                "idleCpuPercent": 60,
                "idleInputMinutes": 5,
                "lastRunUtc": "2026-12-04T00:00:00.0000000Z"
              },
              "ui": { "themeMode": "Dark" }
            }
            """);

            var config = new MemoryCleanConfigStore(path).Load();

            Assert.Equal(10, config.AfterGame.DelayMinutes);
            Assert.Equal(30, config.AfterGame.MinIntervalMinutes);
            Assert.Equal(300, config.Options.ThresholdMb);
            Assert.NotNull(config.LastRunUtc);

            // 写回之后：新字段出现，其他模块的段与旧字段一个都没被吃掉。
            new MemoryCleanConfigStore(path).SaveLastRunUtc(config.LastRunUtc);
            var text = File.ReadAllText(path);
            Assert.True(text.Contains("\"afterGameDelayMinutes\": 10", StringComparison.Ordinal));
            Assert.True(text.Contains("\"themeMode\": \"Dark\"", StringComparison.Ordinal), "不得覆盖其他模块的字段");
            Assert.True(text.Contains("\"thresholdPercent\": 95", StringComparison.Ordinal), "旧字段必须原样保留");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void AfterGameConfigClampsOutOfRangeValues()
    {
        var directory = NewTempDirectory();

        try
        {
            var path = Path.Combine(directory, "config.json");
            File.WriteAllText(path, """
            { "memClean": { "afterGameDelayMinutes": 0, "afterGameMinIntervalMinutes": 99999 } }
            """);

            var config = new MemoryCleanConfigStore(path).Load();
            Assert.Equal(AfterGameCleanSettings.MinDelayMinutes, config.AfterGame.DelayMinutes);
            Assert.Equal(AfterGameCleanSettings.MaxMinIntervalMinutes, config.AfterGame.MinIntervalMinutes);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    // ------------------------------------------------------------------
    // ⑤ 可观测（日志行）
    // ------------------------------------------------------------------

    [Test]
    public static void AfterGameStatusDescribeIsStableKeyValue()
    {
        // token 一旦改动，下游（jq / 正则 / 用户的排障手册）就断了：钉住它们。
        Assert.Equal("event=memclean-after-game", AfterGameCleanStatus.LogEvent);
        Assert.Equal("delay-armed", AfterGameCleanStatus.OutcomeDelayArmed);
        Assert.Equal("cancelled-fullscreen", AfterGameCleanStatus.OutcomeCancelledFullscreen);
        Assert.Equal("skipped-min-interval", AfterGameCleanStatus.OutcomeSkippedMinInterval);
        Assert.Equal("foreground-unknown", AfterGameCleanStatus.OutcomeForegroundUnknown);
        Assert.Equal("cleaned", AfterGameCleanStatus.OutcomeCleaned);
        Assert.Equal("after-game", AfterGameCleanStatus.TriggerToken);

        var status = new AfterGameCleanStatus(
            AfterGameCleanStatus.OutcomeCleaned,
            Detail: "profile=conservative delayMinutes=10 gate=skipped(by-design)",
            ObservedAtUtc: new DateTime(2026, 12, 4, 12, 10, 0, DateTimeKind.Utc),
            FullscreenExitedAtUtc: new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc),
            LastCleanUtc: null,
            Result: null);

        var line = status.Describe();
        Console.WriteLine("      log-sample: " + line);

        Assert.True(line.StartsWith("event=memclean-after-game outcome=cleaned trigger=after-game", StringComparison.Ordinal), "日志行格式：" + line);
        Assert.True(line.Contains("detail=profile=conservative", StringComparison.Ordinal));
        Assert.True(line.Contains("fullscreenExitedUtc=2026-12-04T12:00:00.0000000Z", StringComparison.Ordinal));

        // 另外两条最常见结局的日志行也打出来：事后排障时用户看到的就是这些（逐字来自 Describe）。
        var skipped = new AfterGameCleanStatus(
            AfterGameCleanStatus.OutcomeSkippedMinInterval,
            "sinceLastCleanMinutes=5.0 remainingMinutes=25.0 minIntervalMinutes=30",
            new DateTime(2026, 12, 4, 12, 10, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 4, 12, 5, 0, DateTimeKind.Utc),
            Result: null);
        Console.WriteLine("      log-sample: " + skipped.Describe());
        Assert.True(skipped.Describe().Contains("outcome=skipped-min-interval", StringComparison.Ordinal));

        var cancelled = new AfterGameCleanStatus(
            AfterGameCleanStatus.OutcomeCancelledFullscreen,
            "stage=recheck pid=1234",
            new DateTime(2026, 12, 4, 12, 10, 0, DateTimeKind.Utc),
            new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc),
            null,
            Result: null);
        Console.WriteLine("      log-sample: " + cancelled.Describe());
        Assert.True(cancelled.Describe().Contains("outcome=cancelled-fullscreen", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------
    // ⑥ 生命周期
    // ------------------------------------------------------------------

    [Test]
    public static void AfterGameDisposeCancelsPendingDelay()
    {
        var delay = new ManualDelay();
        var coordinator = MakeCoordinator(delay: delay.Wait);

        coordinator.Observe(Fg(fullscreen: true));
        coordinator.Observe(Fg(fullscreen: false));
        Assert.True(delay.WaitForCall(1));

        coordinator.Dispose();

        Assert.False(coordinator.IsPending, "Dispose 必须撤掉在途延迟");
        WaitUntil(() => delay.CanceledCount == 1, "延迟任务应被取消");

        // 之后的事件一律空转（引擎已经关了）。
        coordinator.Observe(Fg(fullscreen: true));
        coordinator.Observe(Fg(fullscreen: false));
        Assert.False(coordinator.IsPending);
    }

    [Test]
    public static void AfterGameIsDisabledByDefaultPurgeOff()
    {
        // 保守档：standby 不请求（真实 purger 一次都不会被调到，测试期间不动内核）。
        using var coordinator = MakeCoordinator();

        Assert.Equal(0, coordinator.Settings.ClampNotes.Count, "默认值必须合法，不该被钳");
        Assert.Equal(AfterGameCleanSettings.DefaultDelayMinutes, coordinator.Settings.DelayMinutes);
        Assert.Equal(AfterGameCleanSettings.DefaultMinIntervalMinutes, coordinator.Settings.MinIntervalMinutes);

        // 默认参数未开启任何"更激进"的东西：清理参数就是自动档参数本身。
        Assert.Equal(MemoryCleanOptions.DefaultThresholdMb, coordinator.CleanOptions.ThresholdMb);
        Assert.Equal(MemoryCleanOptions.DefaultIdleMinutes, coordinator.CleanOptions.IdleMinutes);
        Assert.Equal(MemoryCleanOptions.DefaultMaxProcesses, coordinator.CleanOptions.MaxProcesses);
        Assert.Equal(MemoryCleanOptions.DefaultThresholdPercent, coordinator.CleanOptions.ThresholdPercent);
    }
}
