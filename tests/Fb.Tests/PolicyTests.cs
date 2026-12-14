using System.Reflection;
using System.Runtime.CompilerServices;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T3 的策略层测试：全部在内存里跑（假 <see cref="IProcessControl"/> + 假 <see cref="ISnapshotJournal"/>），
/// 不对任何真实进程做写操作。
///
/// 关于接入（T3+T4 整合时已收口）：本套件已并入 <c>tests\Fb.Tests\TestHarness.cs</c> 的
/// <c>TestRunner.RunAll</c> —— Runner 现在扫描整个测试程序集，所有 public static + <c>[Test]</c> 的方法
/// 都会被执行，本文件的 22 条与 <see cref="MvvmTests"/> 的 8 条一起跑（共 30 条），无需任何额外注册。
/// 原先为了让 <c>build.ps1 -Target Test</c> 在没有接入 Runner 时也能变红而加的
/// <see cref="ModuleInitializerAttribute"/> 自跑入口已经移除：它在 Main 之前跑一遍会让同一批用例重复执行，
/// 并绕过 Runner 的汇总行与退出码，属于临时脚手架。
/// </summary>
internal static class PolicyTests
{
    // ---------------------------------------------------------------- 测试 harness

    // 整合收尾：这里原来有一个 [ModuleInitializer] Bootstrap()，在模块加载时自跑本套件并在失败时
    // Environment.Exit(1)。TestRunner 现在按程序集扫描 [Test]，22 条用例已被统一 Runner 覆盖，
    // 再保留自跑入口只会让同一批用例执行两遍、并在 Main 之前抢跑，故移除。
    // 下面的 RunAll() 保留：它的输出格式（按 MetadataToken 顺序、只打印名字）适合单独排查某个套件，
    // 但正常路径（build.ps1 -Target Test）不再经过它。

    internal static int RunAll()
    {
        var methods = typeof(PolicyTests)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(method => method.GetCustomAttribute<TestAttribute>() is not null)
            .OrderBy(method => method.MetadataToken)
            .ToArray();

        if (methods.Length == 0)
        {
            Console.WriteLine("policy suite: no tests found");
            return 1;
        }

        var passed = 0;
        var failures = new List<string>();

        foreach (var method in methods)
        {
            try
            {
                method.Invoke(null, null);
                passed++;
                Console.WriteLine($"  PASS {method.Name}");
            }
            catch (TargetInvocationException ex)
            {
                var inner = ex.InnerException ?? ex;
                failures.Add($"{method.Name}: {inner.GetType().Name}: {inner.Message}");
                Console.WriteLine($"  FAIL {method.Name}: {inner.Message}");
            }
        }

        Console.WriteLine($"policy suite: {passed}/{methods.Length} passed");
        foreach (var failure in failures)
        {
            Console.WriteLine("  " + failure);
        }

        return failures.Count;
    }

    private static void Check(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private static void Equal<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
        {
            throw new InvalidOperationException($"{what}: expected {expected}, got {actual}");
        }
    }

    // ---------------------------------------------------------------- fakes

    private sealed class FakeControl : IProcessControl
    {
        public List<string> Timeline { get; } = new();

        public Dictionary<(int Pid, ProcessField Field), FieldValue> Values { get; } = new();

        public HashSet<(int Pid, ProcessField Field)> FailingReads { get; } = new();

        public HashSet<(int Pid, ProcessField Field)> FailingApplies { get; } = new();

        /// <summary>写入时"实际落成"的值：用来模拟写入成功但读回不一致。</summary>
        public Dictionary<(int Pid, ProcessField Field), FieldValue> ActualApplied { get; } = new();

        public int ApplyCalls { get; private set; }

        public bool VerifyIdentity(ProcessTarget target, out ProcessControlError error)
        {
            error = ProcessControlError.None;
            return true;
        }

        public SnapshotReadResult ReadSnapshot(ProcessTarget target) =>
            SnapshotReadResult.Failure(ProcessControlError.NotSupported, 0, "fake");

        public FieldReadResult Read(ProcessTarget target, ProcessField field)
        {
            Timeline.Add("read:" + field.Name());
            if (FailingReads.Contains((target.Pid, field)))
            {
                return FieldReadResult.Failure(field, ProcessControlError.AccessDenied, 5, "fake-denied");
            }

            var value = Values.TryGetValue((target.Pid, field), out var stored) ? stored : Default(field);
            return FieldReadResult.Success(field, value);
        }

        public FieldApplyResult Apply(ProcessTarget target, ProcessField field, FieldValue value)
        {
            ApplyCalls++;
            Timeline.Add("apply:" + field.Name());
            if (FailingApplies.Contains((target.Pid, field)))
            {
                return FieldApplyResult.Failure(field, value, ProcessControlError.AccessDenied, 5, "fake-denied");
            }

            var before = Values.TryGetValue((target.Pid, field), out var stored) ? stored : Default(field);
            var actual = ActualApplied.TryGetValue((target.Pid, field), out var overridden) ? overridden : value;
            Values[(target.Pid, field)] = actual;
            return FieldApplyResult.Success(field, before, value);
        }

        public FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue value) =>
            FieldRestoreResult.Success(field, value);

        public FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue value, FieldValue expectedCurrent) =>
            FieldRestoreResult.Success(field, value);

        public WorkingSetTrimResult TrimWorkingSet(ProcessTarget target) =>
            WorkingSetTrimResult.Failure(ProcessControlError.NotSupported, 0, "fake");

        private static FieldValue Default(ProcessField field) => field switch
        {
            ProcessField.PriorityClass => FieldValue.FromPriorityClass(0x20),
            ProcessField.PowerThrottling => FieldValue.FromPowerThrottling(1u, 1u),
            ProcessField.MemoryPriority => FieldValue.FromMemoryPriority(5),
            ProcessField.IoPriority => FieldValue.FromIoPriority(2),
            // T14：亲和性自本轮起可读可写，假件也要给出同类值（原先落到 default 分支，
            // 会把一个 PriorityClass 值当亲和性返回，读回校验的语义就说不清了）。
            ProcessField.AffinityMask => FieldValue.FromAffinityMask(0xFFFF),
            _ => FieldValue.FromPriorityClass(0x20),
        };
    }

    private sealed class InMemoryJournal : ISnapshotJournal
    {
        private readonly List<string> _timeline;
        private readonly bool _throwOnChange;

        public InMemoryJournal(List<string> timeline, bool throwOnChange = false)
        {
            _timeline = timeline;
            _throwOnChange = throwOnChange;
        }

        public string SessionId => "test-session";

        public string FilePath => ":memory:";

        public List<string> Lines { get; } = new();

        public void Begin(string trigger) => Lines.Add("begin:" + trigger);

        public void RecordChange(ProcessTarget target, ProcessField field, string before, string after, string? context = null)
        {
            if (_throwOnChange)
            {
                _timeline.Add("journal:change-threw:" + field.Name());
                throw new IOException("fake disk full");
            }

            _timeline.Add("journal:change:" + field.Name());
            Lines.Add($"change {target.Pid} {field.Name()} {before}->{after}");
        }

        public void RecordSkip(ProcessTarget target, ProcessField field, string reason)
        {
            _timeline.Add("journal:skip:" + reason);
            Lines.Add($"skip {target.Pid} {field.Name()} {reason}");
        }

        public void RecordEvent(string kind, string reason)
        {
            _timeline.Add("journal:event:" + kind);
            Lines.Add($"event {kind} {reason}");
        }

        public void Close(string reason) => Lines.Add("close:" + reason);

        public void Dispose()
        {
        }
    }

    // ---------------------------------------------------------------- helpers

    private const int NotepadPid = 4242;

    private static ProcessTarget Target(int pid = NotepadPid) => new(pid, 133_000_000_000_000_000L);

    private static PolicyDecision Decision(params PolicyFieldRule[] rules) => new()
    {
        Target = Target(),
        Name = "notepad",
        Path = @"C:\Windows\System32\notepad.exe",
        Role = PolicyRole.Foreground,
        Tier = PolicyTier.Standard,
        Classification = ProcessClassification.Normal,
        Actions = rules,
    };

    private static ProcessSnapshot Snapshot(
        int pid,
        string name,
        ProcessClassification classification = ProcessClassification.Normal,
        bool usable = true,
        int sessionId = 1) => new()
    {
        Pid = pid,
        Name = name,
        Path = @"C:\Windows\System32\" + name + ".exe",
        SessionId = sessionId,
        Usable = usable,
        Classification = classification,
        ClassifyReasons = Array.Empty<string>(),
    };

    private static int IndexOf(List<string> timeline, string entry) => timeline.IndexOf(entry);

    // ---------------------------------------------------------------- 合并器（前台抖动抑制）

    [Test]
    public static void CoalescerSuppressesWithinDebounceWindow()
    {
        var coalescer = new ForegroundCoalescer(new ForegroundCoalescerOptions
        {
            DebounceMs = 250,
            MinDwellMs = 0,
            FlappingWindowMs = 10_000,
            FlappingThreshold = 99,
        });

        coalescer.Observe(1000, 0);
        var early = coalescer.Tick(100);
        Check(!early.Emit, "debounce: 100ms 内不应 emit");

        var settled = coalescer.Tick(300);
        Check(settled.Emit, "debounce: 250ms 之后应 emit");
        Equal(1000, settled.Pid, "emit pid");
    }

    [Test]
    public static void CoalescerSuppressesBeforeMinDwell()
    {
        var coalescer = new ForegroundCoalescer(new ForegroundCoalescerOptions
        {
            DebounceMs = 0,
            MinDwellMs = 1500,
            FlappingWindowMs = 60_000,
            FlappingThreshold = 99,
        });

        coalescer.Observe(1000, 0);
        var first = coalescer.Tick(10);
        Check(first.Emit, "第一次应 emit");

        coalescer.Observe(2000, 20);
        var second = coalescer.Tick(1000);
        Check(!second.Emit, "min-dwell 窗口内不应 emit 新目标");
        Equal("min-dwell", second.SuppressedReason, "suppressed reason");
    }

    [Test]
    public static void CoalescerSuppressesFlapping()
    {
        var coalescer = new ForegroundCoalescer(new ForegroundCoalescerOptions
        {
            DebounceMs = 0,
            MinDwellMs = 0,
            FlappingWindowMs = 10_000,
            FlappingThreshold = 3,
        });

        var now = 0L;
        var emits = 0;
        for (var i = 0; i < 6; i++)
        {
            coalescer.Observe(i % 2 == 0 ? 1000 : 2000, now);
            var step = coalescer.Tick(now + 5);
            if (step.Emit)
            {
                emits++;
            }

            now += 100;
        }

        Check(coalescer.IsFlapping, "10s 内同 pid 反复升降应被标 flapping");
        Check(emits <= 3, $"flapping 期间不应继续 emit（实际 {emits} 次）");
    }

    // ---------------------------------------------------------------- 策略档案

    [Test]
    public static void ProfileNeverContainsRealtimeOrUnownedFields()
    {
        foreach (var profile in PolicyProfile.All)
        {
            Check(profile.IsCompliant(out var violation), $"{profile.Name}: 违反合规约束 ({violation})");

            foreach (var rule in profile.Foreground.Concat(profile.Background))
            {
                Check(rule.Field != ProcessField.AffinityMask, $"{profile.Name}: 不应触碰亲和性");
                Check(rule.Field != ProcessField.WorkingSetTrimmed, $"{profile.Name}: 工作集修剪归 T7");
                if (rule.Field == ProcessField.PriorityClass)
                {
                    Check(rule.Value.PriorityClass != 0x00000100, $"{profile.Name}: 禁止 REALTIME");
                }
            }

            Check(!profile.WorkingSetTrimEnabled, $"{profile.Name}: WorkingSetTrimEnabled 必须为 false");
        }
    }

    [Test]
    public static void ForegroundRulesAreIdenticalAcrossTiers()
    {
        var light = string.Join('|', PolicyProfile.Light.Foreground.Select(rule => rule.Field + "=" + FieldValueText.Serialize(rule.Value)));
        var standard = string.Join('|', PolicyProfile.Standard.Foreground.Select(rule => rule.Field + "=" + FieldValueText.Serialize(rule.Value)));
        var extreme = string.Join('|', PolicyProfile.Extreme.Foreground.Select(rule => rule.Field + "=" + FieldValueText.Serialize(rule.Value)));

        Equal(light, standard, "light vs standard 前台规则");
        Equal(standard, extreme, "standard vs extreme 前台规则");
    }

    [Test]
    public static void ForegroundAppliesExactlyThreeThings()
    {
        var foreground = PolicyProfile.Standard.Foreground;
        Equal(3, foreground.Count, "前台规则条数");

        var priority = foreground.Single(rule => rule.Field == ProcessField.PriorityClass);
        Equal(0x80u, priority.Value.PriorityClass, "前台 PriorityClass 应为 HIGH");

        var throttle = foreground.Single(rule => rule.Field == ProcessField.PowerThrottling);
        Equal(0u, throttle.Value.ThrottlingStateMask, "前台应解除 EcoQoS");
        Equal(0u, throttle.Value.ThrottlingExecutionSpeed, "前台 ExecutionSpeed 应为 0");

        var memory = foreground.Single(rule => rule.Field == ProcessField.MemoryPriority);
        Equal(5u, memory.Value.MemoryPriority, "前台 MemoryPriority 应为 NORMAL(5)");
    }

    [Test]
    public static void LightTierOnlyLowersBackgroundPriority()
    {
        Equal(1, PolicyProfile.Light.Background.Count, "轻度档后台规则条数");
        Equal(0x4000u, PolicyProfile.Light.Background[0].Value.PriorityClass, "轻度档后台应为 BELOW_NORMAL");

        Check(PolicyProfile.Standard.Background.Count >= 4, "标准档后台至少四条规则");
        Check(PolicyProfile.Extreme.Background.Count >= PolicyProfile.Standard.Background.Count, "极致档不应少于标准档");
    }

    [Test]
    public static void TierParsingRoundTrips()
    {
        Check(PolicyProfile.TryParse("light", out var light) && light == PolicyTier.Light, "parse light");
        Check(PolicyProfile.TryParse("Extreme", out var extreme) && extreme == PolicyTier.Extreme, "parse extreme（大小写不敏感）");
        Check(PolicyProfile.TryParse("标准", out _) || PolicyProfile.TryParse("standard", out _), "parse standard");
        Check(!PolicyProfile.TryParse("bogus", out _), "非法档位应被拒绝");
    }

    // ---------------------------------------------------------------- 引擎（决策 + 硬白名单）

    [Test]
    public static void EngineSkipsWhitelistSystemAndAnticheat()
    {
        var engine = new PolicyEngine();

        var whitelist = engine.Decide(Snapshot(100, "audiodg", ProcessClassification.Whitelist), PolicyRole.Foreground);
        Equal("whitelist", whitelist.SkipToken, "audiodg skip token");
        Check(!whitelist.HasWork, "白名单进程不应有写动作");

        var system = engine.Decide(Snapshot(4, "lsass", ProcessClassification.System, sessionId: 0), PolicyRole.Foreground);
        Equal("system", system.SkipToken, "lsass skip token");

        var anticheat = engine.Decide(Snapshot(200, "vgc", ProcessClassification.Anticheat), PolicyRole.Background);
        Equal("anticheat", anticheat.SkipToken, "反作弊 skip token");

        var dwm = engine.Decide(Snapshot(300, "dwm", ProcessClassification.Whitelist), PolicyRole.Foreground);
        Equal("whitelist", dwm.SkipToken, "dwm skip token");
    }

    [Test]
    public static void EngineSkipsUserWhitelistWithoutAnyActions()
    {
        var engine = new PolicyEngine(userWhitelist: new[] { "  Notepad.EXE  " });
        var decision = engine.Decide(Snapshot(950, "notepad"), PolicyRole.Foreground);

        Equal(PolicySkipTokens.UserWhitelist, decision.SkipToken, "用户白名单必须使用 user-whitelist token");
        Check(decision.IsSkipped, "用户白名单目标必须 skip");
        Equal(0, decision.Actions.Count, "用户白名单目标不得携带任何字段动作");
    }

    [Test]
    public static void UserWhitelistDoesNotChangeBuiltInWhitelistToken()
    {
        var engine = new PolicyEngine(userWhitelist: new[] { "audiodg" });
        var decision = engine.Decide(Snapshot(951, "audiodg", ProcessClassification.Whitelist), PolicyRole.Foreground);

        Equal(PolicySkipTokens.Whitelist, decision.SkipToken, "内置白名单 token 不得被用户名单覆盖");
        Equal(0, decision.Actions.Count, "内置白名单目标不得携带任何字段动作");
    }

    [Test]
    public static void UserWhitelistSkipIsAuditedWithoutWriting()
    {
        var control = new FakeControl();
        var journal = new InMemoryJournal(control.Timeline);
        var applier = new ActionApplier(control, journal);
        var engine = new PolicyEngine(userWhitelist: new[] { "notepad" });
        var decision = engine.Decide(Snapshot(NotepadPid, "notepad"), PolicyRole.Background);

        applier.Apply(decision);

        Equal(0, control.ApplyCalls, "用户白名单目标不得写入任何进程字段");
        Check(journal.Lines.Any(line => line.EndsWith("user-whitelist", StringComparison.Ordinal)),
            "应记录 user-whitelist skip 原因");
    }

    [Test]
    public static void EngineSkipsUnusableProcess()
    {
        var engine = new PolicyEngine();
        var decision = engine.Decide(Snapshot(400, "protected-game", usable: false), PolicyRole.Foreground);
        Equal("access-denied", decision.SkipToken, "不可读进程 skip token");
    }

    [Test]
    public static void EngineGatesOnOnlyPids()
    {
        var engine = new PolicyEngine();
        var onlyPids = new HashSet<int> { 777 };

        var gated = engine.Decide(Snapshot(555, "notepad"), PolicyRole.Foreground, null, onlyPids);
        Equal("out-of-scope", gated.SkipToken, "不在 --only-pids 内应 out-of-scope");

        var allowed = engine.Decide(Snapshot(777, "notepad"), PolicyRole.Foreground, null, onlyPids);
        Check(!allowed.IsSkipped, "在 --only-pids 内应放行");
        Check(allowed.Actions.Count > 0, "放行后应有前台规则");
    }

    [Test]
    public static void EngineWhitelistBeatsOnlyPidsGate()
    {
        var engine = new PolicyEngine();
        var decision = engine.Decide(
            Snapshot(940, "audiodg", ProcessClassification.Whitelist),
            PolicyRole.Foreground,
            null,
            new HashSet<int> { 940 });

        Equal("whitelist", decision.SkipToken, "白名单优先于 only-pids 门控，仍应显示 whitelist");
    }

    [Test]
    public static void EngineForegroundDecisionCarriesReasons()
    {
        var engine = new PolicyEngine();
        var decision = engine.Decide(Snapshot(900, "notepad"), PolicyRole.Foreground);

        Check(!decision.IsSkipped, "普通进程不应被 skip");
        Equal(3, decision.Actions.Count, "前台应有 3 条规则");
        Check(!string.IsNullOrWhiteSpace(decision.Explanation), "决策必须可解释（Explanation 非空）");
        Check(!string.IsNullOrWhiteSpace(decision.DescribeReason()), "DescribeReason 非空");
    }

    // ---------------------------------------------------------------- 落地器（先落盘再动手）

    [Test]
    public static void ApplierCommitsJournalBeforeWriting()
    {
        var control = new FakeControl();
        var journal = new InMemoryJournal(control.Timeline);
        var applier = new ActionApplier(control, journal);

        var outcome = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(0x80), "foreground-high")));

        Equal(1, outcome.AppliedCount, "应完成一次写入");
        Check(outcome.AnyWrite, "AnyWrite 应为 true");

        var changeAt = IndexOf(control.Timeline, "journal:change:PriorityClass");
        var applyAt = IndexOf(control.Timeline, "apply:PriorityClass");
        Check(changeAt >= 0, "journal 必须记下 change");
        Check(applyAt > changeAt, $"必须先落盘再写入（change@{changeAt} apply@{applyAt}）");
        Check(journal.Lines.Any(line => line.Contains("0x20->0x80", StringComparison.Ordinal)), "change 记录应含 before->after 原值");
    }

    [Test]
    public static void ApplierRefusesToWriteWithoutJournal()
    {
        var control = new FakeControl();
        var applier = new ActionApplier(control, journal: null);

        var outcome = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(0x80), "foreground-high")));

        Equal(0, control.ApplyCalls, "没有 journal 时绝不允许写进程");
        Equal(0, outcome.AppliedCount, "不应有任何 applied");
        Equal(1, applier.RecordedSkipCount, "应记录一次 journal-unavailable skip");
        Check(control.Timeline.Count == 0, "没有 journal 时连字段都不应该读（直接放弃写入）");
    }

    [Test]
    public static void ApplierDoesNotWriteWhenJournalThrows()
    {
        var control = new FakeControl();
        var journal = new InMemoryJournal(control.Timeline, throwOnChange: true);
        var applier = new ActionApplier(control, journal);

        var outcome = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(0x80), "foreground-high")));

        Equal(0, control.ApplyCalls, "journal 写失败时必须放弃写入");
        Equal(1, outcome.SkippedCount, "应记为 skipped");
        Check(outcome.Fields[0].Reason?.Contains("journal-error", StringComparison.Ordinal) == true, "reason 应含 journal-error");
    }

    [Test]
    public static void ApplierSkipsUnreadableFieldAndContinues()
    {
        var control = new FakeControl();
        control.FailingReads.Add((NotepadPid, ProcessField.PriorityClass));
        var applier = new ActionApplier(control, new InMemoryJournal(control.Timeline));

        var outcome = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(0x80), "foreground-high"),
            new PolicyFieldRule(ProcessField.MemoryPriority, FieldValue.FromMemoryPriority(5), "foreground-normal")));

        Equal(1, outcome.SkippedCount, "PriorityClass 应 skipped");
        Equal(2, outcome.Fields.Count, "两个字段都应产出结果（失败不中断）");
        Check(outcome.Fields[1].Status == ApplyFieldStatus.Unchanged, "MemoryPriority 之后应继续处理（已是 5 → unchanged）");
        Check(!outcome.Fields[0].Error.Equals(ProcessControlError.None), "应带错误码");
        Equal("access-denied", outcome.Fields[0].Error.Token(), "错误 token");
    }

    [Test]
    public static void ApplierDoesNotTouchAlreadyTarget() 
    {
        var control = new FakeControl();
        control.Values[(NotepadPid, ProcessField.PriorityClass)] = FieldValue.FromPriorityClass(0x80);
        control.Values[(NotepadPid, ProcessField.MemoryPriority)] = FieldValue.FromMemoryPriority(5);
        var applier = new ActionApplier(control, new InMemoryJournal(control.Timeline));

        var outcome = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(0x80), "foreground-high"),
            new PolicyFieldRule(ProcessField.MemoryPriority, FieldValue.FromMemoryPriority(5), "foreground-normal")));

        Equal(0, control.ApplyCalls, "已是目标值时不应写入");
        Check(IndexOf(control.Timeline, "journal:change:PriorityClass") < 0, "不应为 unchanged 落 change 记录");
        Check(outcome.Fields.All(field => field.Status == ApplyFieldStatus.Unchanged), "全部字段应为 unchanged");
    }

    [Test]
    public static void ApplierRecordsVerifyMismatch()
    {
        var control = new FakeControl();
        control.ActualApplied[(NotepadPid, ProcessField.MemoryPriority)] = FieldValue.FromMemoryPriority(3);
        var journal = new InMemoryJournal(control.Timeline);
        var applier = new ActionApplier(control, journal);

        var outcome = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.MemoryPriority, FieldValue.FromMemoryPriority(1), "background-very-low")));

        Equal(1, outcome.MismatchCount, "读回不一致应记 mismatch");
        Check(IndexOf(control.Timeline, "journal:event:verify-mismatch") >= 0, "应通过 journal 记 verify-mismatch");
        Check(journal.Lines.Any(line => line.Contains("verify-mismatch", StringComparison.Ordinal)), "jsonl 内容应含 verify-mismatch");
    }

    [Test]
    public static void ApplierDryRunNeverWrites()
    {
        var control = new FakeControl();
        var journal = new InMemoryJournal(control.Timeline);
        var applier = new ActionApplier(control, journal, new ActionApplierOptions { DryRun = true });

        var outcome = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(0x80), "foreground-high")));

        Equal(0, control.ApplyCalls, "dry-run 绝不写进程");
        Equal(1, outcome.WouldApplyCount, "应报告 would-apply");
        Check(IndexOf(control.Timeline, "journal:change:PriorityClass") < 0, "dry-run 不应落 change 记录");
    }

    /// <summary>
    /// T14 修口径：这条用例原来断言"REALTIME / AffinityMask 一律不写"。
    /// 亲和性自 T14 起**由用户的自定义规则持有**（档位规则表里仍然永远没有它，见
    /// <c>PolicyProfile.IsCompliant</c>），所以 <see cref="ActionApplier"/> 必须放行它 ——
    /// 否则"指定运行核心"这条功能在落地那一刻就被自己拒掉了。
    /// REALTIME 与工作集修剪的禁令一个字都没变。
    /// </summary>
    [Test]
    public static void ApplierRejectsRealtimeAndIrreversibleFields()
    {
        var control = new FakeControl();
        var applier = new ActionApplier(control, new InMemoryJournal(control.Timeline));

        // ① REALTIME 仍然硬拒（PLAN 3.1，没有任何改动）。
        var realtime = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(0x100), "bad")));
        Equal(0, control.ApplyCalls, "REALTIME 一律不写");
        Equal(1, realtime.SkippedCount, "应 skipped");
        Check(realtime.Fields[0].Reason == "realtime-priority-class-forbidden", "REALTIME 拒绝原因");

        // ② 工作集修剪仍然硬拒：它不可逆，必须走 TrimWorkingSet，不能被当成可恢复字段写。
        var trim = applier.Apply(Decision(
            new PolicyFieldRule(ProcessField.WorkingSetTrimmed, FieldValue.FromAffinityMask(0xFF), "bad")));
        Equal(0, control.ApplyCalls, "工作集修剪不得从这条路径写");
        Equal(1, trim.SkippedCount, "应 skipped");
        Check(trim.Fields[0].Reason == "field-not-owned-by-t3", "不可逆字段拒绝原因");

        // ③ 亲和性放行（T14）：只有用户的自定义规则会产出它。
        var affinity = applier.Apply(Decision(
            new PolicyFieldRule(
                ProcessField.AffinityMask,
                FieldValue.FromAffinityMask(0xFF),
                "cpu-rule:game:affinity=0xFF")));
        Equal(1, control.ApplyCalls, "亲和性必须放行");
        Equal(1, affinity.AppliedCount, "应真的写上");
    }

    [Test]
    public static void ApplierRecordsProcessLevelSkipOnce()
    {
        var control = new FakeControl();
        var journal = new InMemoryJournal(control.Timeline);
        var applier = new ActionApplier(control, journal);
        var engine = new PolicyEngine();
        var decision = engine.Decide(Snapshot(940, "audiodg", ProcessClassification.Whitelist), PolicyRole.Foreground);

        applier.Apply(decision);
        applier.Apply(decision);

        var skipLines = journal.Lines.Count(line => line.StartsWith("skip ", StringComparison.Ordinal));
        Equal(1, skipLines, "同一 (pid, field, reason) 的 skip 只应记一次（避免刷爆 jsonl）");
        Equal(0, control.ApplyCalls, "白名单进程不允许任何写入");
    }
}
