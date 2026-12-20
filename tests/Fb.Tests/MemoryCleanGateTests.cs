using System.Text.Json;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T9（空闲门禁）测试。三探头全部注入固定值，所以结论与"测试机上此刻有没有人在打字"无关。
/// 唯一碰真实世界的两处：<c>GetSystemTimes</c> 一次 50ms 采样（只读）与一次真实调度器轮次
/// （候选恒为 0，<see cref="FakeControl"/> 记录到任何 TrimWorkingSet 调用都算失败）。
/// </summary>
internal static class MemoryCleanGateTests
{
    private static readonly MemoryCleanOptions Defaults = new MemoryCleanOptions();

    /// <summary>
    /// 测试专用的门禁聚合目录（F10 修复：不传 <c>gateDirectory</c> 的调度器会把
    /// <c>op:"mem-clean-gate"</c> 写进真实的 <c>%LOCALAPPDATA%\ForegroundBooster\gates</c>，
    /// 测试机上的门禁碎片就此污染）。
    /// </summary>
    private static string NewGateTempDirectory()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "_memgatest-" + Guid.NewGuid().ToString("N")[..8]);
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

    // ------------------------------------------------------------------
    // 注入件
    // ------------------------------------------------------------------

    private sealed class FakeControl : IProcessControl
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

    private static ForegroundSample Foreground(bool fullscreen = false, bool known = true, int? pid = 4321) =>
        new(true, pid, null, "test", fullscreen, known);

    private static IdleSample Idle(double minutes) => new(true, (uint)Math.Round(minutes * 60_000), "test");

    private static CpuIdleSample Cpu(double percent) => new(true, percent, 1000, "test");

    private static MemoryCleanGateResult Gate(
        MemoryCleanOptions? options = null,
        bool fullscreen = false,
        bool known = true,
        double idleMinutes = 30,
        double cpuPercent = 95) =>
        MemoryCleanGate.Combine(options ?? Defaults, Foreground(fullscreen, known), Idle(idleMinutes), Cpu(cpuPercent));

    /// <summary>候选恒为 0 的 cleaner：任何修剪调用都记在 <see cref="FakeControl"/> 里（绝不动真进程）。</summary>
    /// <remarks>
    /// 第五个参数（假的步骤执行器）同样不能省：调度器这条路径会真的走到流水线，
    /// 真实实现会在提升过的令牌下执行系统级动作。见 <see cref="FakeStepNative"/>。
    /// </remarks>
    private static MemoryCleaner QuietCleaner(FakeControl control) =>
        new(
            control,
            _ => new WorkingSetSample(false, 0, "test-unreadable"),
            () => Foreground(),
            () => Idle(30),
            new FakeStepNative());

    // ------------------------------------------------------------------
    // 选项与阈值
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryGateDefaultsAreSixtyPercentAndFiveMinutes()
    {
        // 60 而不是 80：本机桌面静置实测整机 CPU 空闲率只有 66–71%，
        // 门槛 80 会让固定间隔清理永远等不到机会；游戏时整机通常 <20%，60 仍挡得住。
        Assert.Equal(60, Defaults.IdleCpuPercent);
        Assert.Equal(5, Defaults.IdleInputMinutes);
        Assert.Equal(60, MemoryCleanOptions.DefaultIdleCpuPercent);
        Assert.Equal(5, MemoryCleanOptions.DefaultIdleInputMinutes);
        Assert.Equal(50, MemoryCleanOptions.MinIdleCpuPercent);
        Assert.Equal(99, MemoryCleanOptions.MaxIdleCpuPercent);
        Assert.Equal(1, MemoryCleanOptions.MinIdleInputMinutes);
        Assert.Equal(60, MemoryCleanOptions.MaxIdleInputMinutes);
    }

    [Test]
    public static void MemoryGateClampsThresholdsToDocumentedRanges()
    {
        var low = new MemoryCleanOptions { IdleCpuPercent = 10, IdleInputMinutes = 0 }.Clamped();
        Assert.Equal(50, low.IdleCpuPercent);
        Assert.Equal(1, low.IdleInputMinutes);
        Assert.True(low.ClampNotes.Count >= 2, "两条越界都应留下可读说明：" + string.Join(";", low.ClampNotes));

        var high = new MemoryCleanOptions { IdleCpuPercent = 500, IdleInputMinutes = 999 }.Clamped();
        Assert.Equal(99, high.IdleCpuPercent);
        Assert.Equal(60, high.IdleInputMinutes);

        Assert.True(Defaults.Clamped().Describe().Contains("idleCpuPercent=60", StringComparison.Ordinal), "Describe 必须回显门禁阈值");
        Assert.True(Defaults.Clamped().Describe().Contains("idleInputMinutes=5", StringComparison.Ordinal), "Describe 必须回显门禁阈值");
    }

    [Test]
    public static void MemoryGateThresholdsAreConfigurable()
    {
        var strict = Defaults with { IdleCpuPercent = 95, IdleInputMinutes = 20 };

        Assert.False(Gate(strict, idleMinutes: 15, cpuPercent: 96).Decision, "键鼠只空闲 15 分钟 < 20，应跳过");

        var busyCpu = Gate(strict, idleMinutes: 30, cpuPercent: 90);
        Assert.False(busyCpu.Decision, "CPU 90 < 95，应跳过");
        Assert.Equal("cpu-busy", busyCpu.Reason);

        Assert.True(Gate(strict, idleMinutes: 30, cpuPercent: 99).Decision, "三门禁全过应执行");
    }

    // ------------------------------------------------------------------
    // 三门禁判定
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryGateRunsOnlyWhenAllThreePass()
    {
        var gate = Gate(idleMinutes: 30, cpuPercent: 95);

        Assert.True(gate.Decision);
        Assert.Equal("run", gate.DecisionToken);
        Assert.Equal(MemoryCleanGate.RunReason, gate.Reason);
        Assert.Equal(0, gate.Failures.Count);
        Assert.True(gate.SkipToken is null, "通过时不应有 skip token");
    }

    [Test]
    public static void MemoryGateSkipsOnBusyCpu()
    {
        var gate = Gate(idleMinutes: 30, cpuPercent: 55.5);

        Assert.False(gate.Decision);
        Assert.Equal("cpu-busy", gate.Reason);
        Assert.Equal("skipped:cpu-busy", gate.SkipToken);
        Assert.Equal(1, gate.Failures.Count);
        Assert.Equal(55.5, gate.CpuIdlePercent);
    }

    [Test]
    public static void MemoryGateSkipsWhenInputIsActive()
    {
        var gate = Gate(idleMinutes: 0.5);

        Assert.False(gate.Decision);
        Assert.Equal("input-active", gate.Reason);
        Assert.Equal("skipped:input-active", gate.SkipToken);
        Assert.Equal(0.5, gate.InputIdleMinutes);
    }

    [Test]
    public static void MemoryGateSkipsOnFullscreenForeground()
    {
        var gate = Gate(fullscreen: true);

        Assert.False(gate.Decision);
        Assert.Equal("fullscreen", gate.Reason);
        Assert.True(gate.FullscreenKnown, "tracker 路径下全屏状态是已知的");
        Assert.True(gate.Fullscreen);
    }

    [Test]
    public static void MemoryGateFailsClosedWhenProbeIsUnavailable()
    {
        // ① 前台全屏状态未知（降级到 raw Win32 的路径）→ 不满足，绝不假定"不是全屏"
        var unknownForeground = MemoryCleanGate.Combine(Defaults, Foreground(known: false), Idle(30), Cpu(95));
        Assert.False(unknownForeground.Decision);
        Assert.Equal("foreground-unknown", unknownForeground.Reason);

        // ② CPU 测不出来
        var noCpu = MemoryCleanGate.Combine(Defaults, Foreground(), Idle(30), CpuIdleSample.Unavailable("sample1:win32-5", 1000));
        Assert.False(noCpu.Decision);
        Assert.Equal("cpu-unavailable", noCpu.Reason);
        Assert.False(noCpu.CpuOk);
        Assert.Equal("unavailable", noCpu.CpuIdleText);

        // ③ 键鼠空闲测不出来
        var noIdle = MemoryCleanGate.Combine(Defaults, Foreground(), new IdleSample(false, 0, "win32-5"), Cpu(95));
        Assert.False(noIdle.Decision);
        Assert.Equal("input-unavailable", noIdle.Reason);
    }

    [Test]
    public static void MemoryGateReportsEveryFailingCondition()
    {
        var gate = MemoryCleanGate.Combine(Defaults, Foreground(fullscreen: true), Idle(0.1), Cpu(10));

        Assert.False(gate.Decision);
        Assert.Equal(3, gate.Failures.Count, "三门禁全不满足时应全部列出：" + gate.FailuresText);
        Assert.Equal("cpu-busy", gate.Reason, "优先级固定为 CPU → 键鼠 → 全屏");
    }

    [Test]
    public static void MemoryGateDescribeHasRequiredFields()
    {
        var text = Gate(idleMinutes: 0.5, cpuPercent: 95).Describe();

        Assert.True(text.Contains("cpuIdle=95.0", StringComparison.Ordinal), text);
        Assert.True(text.Contains("inputIdle=0.5", StringComparison.Ordinal), text);
        Assert.True(text.Contains("fullscreen=false", StringComparison.Ordinal), text);
        Assert.True(text.Contains("decision=skip", StringComparison.Ordinal), text);
        Assert.True(text.Contains("reason=input-active", StringComparison.Ordinal), text);
    }

    [Test]
    public static void MemoryGateCpuProbeReadsRealNumbers()
    {
        // 唯一一次真实系统调用：50ms 双采样，只读，不碰任何进程。
        var sample = CpuIdleProbe.Capture(50);

        Assert.True(sample.Ok, "GetSystemTimes 双采样应成功：" + sample.Detail);
        Assert.True(sample.IdlePercent >= 0 && sample.IdlePercent <= 100, "空闲率必须落在 0-100：" + sample.IdlePercent);
        Assert.Equal(50, sample.SampleMs);
    }

    // ------------------------------------------------------------------
    // 调度器：门禁 → 冷却 → 清理
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryScheduledIntervalIsFixedSixtyMinutes()
    {
        Assert.Equal(60, MemoryCleanScheduler.ScheduledIntervalMinutes);
        Assert.Equal(TimeSpan.FromMinutes(60), MemoryCleanScheduler.ScheduledInterval);
        Assert.Equal(MemoryCleanScheduler.ScheduledInterval, MemoryCleanScheduleLoop.Interval);

        // 节奏不可配置：Options 里不许出现任何 scheduled*/interval 相关的 60 分钟入口。
        var props = typeof(MemoryCleanOptions).GetProperties().Select(p => p.Name).ToArray();
        Assert.False(props.Any(n => n.Contains("Scheduled", StringComparison.OrdinalIgnoreCase)), "定时门节奏不得成为配置项");
    }

    [Test]
    public static void MemoryScheduledSkipsWithoutConsumingCooldown()
    {
        var gateDir = NewGateTempDirectory();
        try
        {
        var control = new FakeControl();
        var now = new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);
        var scheduler = new MemoryCleanScheduler(Defaults, cleaner: QuietCleaner(control), clock: () => now, gateDirectory: gateDir);

        var skipped = scheduler
            .RunScheduledAsync(dryRun: false, gate: Gate(idleMinutes: 0.5))
            .GetAwaiter()
            .GetResult();

        Assert.Equal("blocked", skipped.Trigger);
        Assert.Equal("input-active", skipped.BlockedBy);
        Assert.Equal("skipped:input-active", skipped.LastBlockedSkipToken);
        Assert.NotNull(skipped.Gate, "被挡下的轮次也要带上门禁实测值");
        Assert.True(scheduler.LastRunUtc is null, "门禁未过的轮次绝不能消耗冷却期");
        Assert.Equal(0, control.TrimCalls.Count);

        // 紧接着一次门禁全过的轮次必须真的执行（如果上一步冒进了冷却期，这里会被 skipped:cooling 挡下）。
        var ran = scheduler
            .RunScheduledAsync(dryRun: false, gate: Gate())
            .GetAwaiter()
            .GetResult();

        Assert.Equal(MemoryCleanScheduler.ScheduledTrigger, ran.Trigger);
        Assert.NotNull(scheduler.LastRunUtc, "真实执行后才推进 lastRunUtc");
        Assert.Equal(0, control.TrimCalls.Count, "候选为 0 时不应有任何修剪调用");
        }
        finally
        {
            TryDeleteDirectory(gateDir);
        }
    }

    [Test]
    public static void MemoryScheduledBlocksOnCooldownAfterRealRun()
    {
        var gateDir = NewGateTempDirectory();
        try
        {
        var control = new FakeControl();
        var now = new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);
        var scheduler = new MemoryCleanScheduler(Defaults, cleaner: QuietCleaner(control), clock: () => now, gateDirectory: gateDir);

        scheduler.RunScheduledAsync(dryRun: false, gate: Gate()).GetAwaiter().GetResult();
        Assert.NotNull(scheduler.LastRunUtc);

        // 同一时刻再来一轮：门禁仍是全过，但必须被 30 分钟冷却挡下。
        var again = scheduler.RunScheduledAsync(dryRun: false, gate: Gate()).GetAwaiter().GetResult();
        Assert.Equal("blocked", again.Trigger);
        Assert.Equal(MemoryCleanScheduler.CoolingReason, again.BlockedBy);
        Assert.Equal("skipped:cooling", again.LastBlockedSkipToken);
        Assert.NotNull(again.CooldownRemainingSeconds);
        Assert.True(again.CooldownRemainingSeconds > 0, "冷却剩余应为正数");

        // 冷却被门禁挡下的轮次**不会**被推进：门禁优先于冷却，这里顺序是门禁先过、冷却后挡。
        Assert.Equal(now, scheduler.LastRunUtc);
        }
        finally
        {
            TryDeleteDirectory(gateDir);
        }
    }

    [Test]
    public static void MemoryScheduledGateWinsOverCooldown()
    {
        var gateDir = NewGateTempDirectory();
        try
        {
        var control = new FakeControl();
        var now = new DateTime(2026, 11, 23, 12, 0, 0, DateTimeKind.Utc);
        var scheduler = new MemoryCleanScheduler(Defaults, cleaner: QuietCleaner(control), clock: () => now, gateDirectory: gateDir);

        scheduler.RunScheduledAsync(dryRun: false, gate: Gate()).GetAwaiter().GetResult();

        // 冷却期内、且门禁不过：BlockedBy 必须是门禁原因（先判门禁），不是 cooling。
        var blocked = scheduler
            .RunScheduledAsync(dryRun: false, gate: Gate(fullscreen: true))
            .GetAwaiter()
            .GetResult();

        Assert.Equal("fullscreen", blocked.BlockedBy);
        Assert.True(blocked.CooldownRemainingSeconds is null, "被门禁挡下时不该报冷却剩余");
        }
        finally
        {
            TryDeleteDirectory(gateDir);
        }
    }

    [Test]
    public static void MemoryScheduleLoopRunsFixedRhythm()
    {
        var gateDir = NewGateTempDirectory();
        try
        {
        var control = new FakeControl();
        var scheduler = new MemoryCleanScheduler(Defaults, cleaner: QuietCleaner(control), gateDirectory: gateDir);

        var waits = new List<TimeSpan>();
        var loop = new MemoryCleanScheduleLoop(scheduler, (span, _) =>
        {
            waits.Add(span);
            return Task.CompletedTask;
        });

        var results = new List<MemoryCleanResult>();
        loop.RunAsync(
                result =>
                {
                    results.Add(result);
                    return Task.CompletedTask;
                },
                maxRounds: 2)
            .GetAwaiter()
            .GetResult();

        Assert.Equal(2, results.Count, "maxRounds=2 应恰好跑两轮");
        Assert.Equal(1, waits.Count, "两轮之间只等一次（最后一轮跑完就返回）");
        Assert.Equal(0, control.TrimCalls.Count, "测试期间绝不能修剪任何进程");
        }
        finally
        {
            TryDeleteDirectory(gateDir);
        }
    }

    // ------------------------------------------------------------------
    // 持久化：gate 记录 + config.json 新字段
    // ------------------------------------------------------------------

    [Test]
    public static void MemoryGateJournalWritesGateRecord()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "_memgatetest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            using (var journal = MemoryCleanJournal.Create(dir, trigger: "test-gate"))
            {
                journal.RecordGate(Gate(idleMinutes: 0.5, cpuPercent: 40));
            }

            var file = Directory.GetFiles(dir, "*.jsonl").Single();
            var lines = File.ReadAllLines(file).Where(line => line.Length > 0).ToArray();
            var gateLine = lines.Single(line => line.Contains("mem-clean-gate", StringComparison.Ordinal));

            using var doc = JsonDocument.Parse(gateLine);
            var root = doc.RootElement;

            Assert.Equal(MemoryCleanJournal.GateOp, root.GetProperty("op").GetString());
            Assert.Equal("skip", root.GetProperty("decision").GetString());
            Assert.Equal("cpu-busy", root.GetProperty("reason").GetString());
            Assert.Equal(40.0, root.GetProperty("cpuIdle").GetDouble());
            Assert.Equal(0.5, root.GetProperty("inputIdle").GetDouble());
            Assert.False(root.GetProperty("fullscreen").GetBoolean());
            Assert.Equal("skipped", root.GetProperty("result").GetString());

            // 每条记录都必须是独立合法 JSON（jsonl 的硬要求）。
            foreach (var line in lines)
            {
                using var parsed = JsonDocument.Parse(line);
                Assert.True(parsed.RootElement.TryGetProperty("op", out _), "每条记录都应带 op");
            }
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
                // 清理失败不影响结论。
            }
        }
    }

    [Test]
    public static void MemoryGateConfigStoreRoundTripsNewFields()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "_memgatecfg-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "config.json");

        try
        {
            // ① 缺字段 → 默认值（老配置无需手改即可升级）
            var fresh = new MemoryCleanConfigStore(path).Load();
            Assert.Equal(60, fresh.Options.IdleCpuPercent);
            Assert.Equal(5, fresh.Options.IdleInputMinutes);

            // ② 写回再读 → 原值返回
            var store = new MemoryCleanConfigStore(path);
            store.Save(new MemoryCleanOptions { IdleCpuPercent = 70, IdleInputMinutes = 12 }, lastRunUtc: null);

            var reloaded = store.Load();
            Assert.Equal(70, reloaded.Options.IdleCpuPercent);
            Assert.Equal(12, reloaded.Options.IdleInputMinutes);

            var text = File.ReadAllText(path);
            Assert.True(text.Contains("\"idleCpuPercent\": 70", StringComparison.Ordinal), "config.json 必须有 idleCpuPercent 字段");
            Assert.True(text.Contains("\"idleInputMinutes\": 12", StringComparison.Ordinal), "config.json 必须有 idleInputMinutes 字段");
            Assert.False(text.Contains("scheduledIntervalMinutes", StringComparison.Ordinal), "定时节奏不得写进配置");
        }
        finally
        {
            try
            {
                Directory.Delete(dir, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
