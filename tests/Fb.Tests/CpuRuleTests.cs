using System.Diagnostics;
using System.Text.Json.Nodes;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T14「白名单项 = { 程序, 运行核心, 效率模式 }」的测试。
///
/// <para>
/// <b>测试隔离是硬要求</b>：本机令牌是 elevated，真实 native 调用会真动内核。所以：
/// </para>
/// <list type="bullet">
///   <item>规则改写 / 落地 / 恢复的所有断言都跑在**假 IProcessControl + 内存 journal** 上，
///   绝不碰任何真实进程；</item>
///   <item>唯一两处真机调用是**只读**的：读本机 CPU 拓扑（GetSystemCpuSetInformation）与
///   读**本测试进程自己**的亲和性掩码（GetProcessAffinityMask）；</item>
///   <item>真机写入只测**必然被拒**的越界掩码 —— 它被拒了才不会写，所以读完还是没写；
///   真正改一个真实进程亲和性的端到端验证放在报告的独立受控 helper 里做，不放进本套件
///   （本套件要能在任何机器上跑，不能依赖"能创建进程"这种环境能力）。</item>
/// </list>
/// </summary>
internal static class CpuRuleTests
{
    private const int NotepadPid = 4242;
    private const long NotepadCreation = 133_000_000_000_000_000L;

    // ------------------------------------------------------------------
    // 假件（照 PolicyTests 的既有风格）
    // ------------------------------------------------------------------

    private sealed class FakeControl : IProcessControl
    {
        private readonly List<string> _timeline;

        public FakeControl(List<string>? timeline = null) => _timeline = timeline ?? new List<string>();

        public Dictionary<(int Pid, ProcessField Field), FieldValue> Values { get; } = new();

        public HashSet<(int Pid, ProcessField Field)> FailingReads { get; } = new();

        public HashSet<(int Pid, ProcessField Field)> FailingApplies { get; } = new();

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
            _timeline.Add("read:" + field.Name());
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
            _timeline.Add("apply:" + field.Name());
            if (FailingApplies.Contains((target.Pid, field)))
            {
                return FieldApplyResult.Failure(field, value, ProcessControlError.AccessDenied, 5, "fake-denied");
            }

            var before = Values.TryGetValue((target.Pid, field), out var stored) ? stored : Default(field);
            Values[(target.Pid, field)] = value;
            return FieldApplyResult.Success(field, before, value);
        }

        public FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue before)
        {
            _timeline.Add("restore:" + field.Name());
            Values[(target.Pid, field)] = before;
            return FieldRestoreResult.Success(field, before);
        }

        /// <summary>带 expectedCurrent 语义的恢复：与 <c>ProcessControl.RestoreCore</c> 的判定一致。</summary>
        public FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue before, FieldValue expectedCurrent)
        {
            _timeline.Add("restore-checked:" + field.Name());

            var current = Read(target, field);
            if (!current.Ok)
            {
                return FieldRestoreResult.Failure(field, before, current.Error, current.Win32Error, current.Detail);
            }

            if (!current.Value.Equals(expectedCurrent))
            {
                return FieldRestoreResult.Failure(
                    field, before, ProcessControlError.ChangedByOthers, 0, "fake:current != expected");
            }

            Values[(target.Pid, field)] = before;
            return FieldRestoreResult.Success(field, before);
        }

        public WorkingSetTrimResult TrimWorkingSet(ProcessTarget target) =>
            WorkingSetTrimResult.Failure(ProcessControlError.NotSupported, 0, "fake");

        private static FieldValue Default(ProcessField field) => field switch
        {
            ProcessField.PriorityClass => FieldValue.FromPriorityClass(0x20),
            ProcessField.PowerThrottling => FieldValue.FromPowerThrottling(0u, 0u),
            ProcessField.MemoryPriority => FieldValue.FromMemoryPriority(5),
            ProcessField.IoPriority => FieldValue.FromIoPriority(2),
            ProcessField.AffinityMask => FieldValue.FromAffinityMask(0xFFFF),
            _ => FieldValue.FromPriorityClass(0x20),
        };
    }

    private sealed class InMemoryJournal : ISnapshotJournal
    {
        private readonly List<string> _timeline;

        public InMemoryJournal(List<string> timeline) => _timeline = timeline;

        public string SessionId => "test-session";

        public string FilePath => ":memory:";

        public List<string> Lines { get; } = new();

        public void Begin(string trigger) => Lines.Add("begin:" + trigger);

        public void RecordChange(ProcessTarget target, ProcessField field, string before, string after, string? context = null)
        {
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

    // ------------------------------------------------------------------
    // 小工具
    // ------------------------------------------------------------------

    private static ProcessTarget Target(int pid = NotepadPid) => new(pid, NotepadCreation);

    private static ProcessSnapshot Snapshot(int pid = NotepadPid, string name = "notepad") => new()
    {
        Pid = pid,
        Name = name,
        Path = @"C:\Windows\System32\" + name + ".exe",
        SessionId = 1,
        Usable = true,
        CreationFileTime = NotepadCreation,
    };

    private static CpuRuleSet Rules(params CpuRule[] rules) => new(rules);

    private static PolicyDecision Decision(ProcessTarget target, params PolicyFieldRule[] rules) => new()
    {
        Target = target,
        Name = "notepad",
        Path = @"C:\Windows\System32\notepad.exe",
        Role = PolicyRole.Background,
        Tier = PolicyTier.Standard,
        Classification = ProcessClassification.Normal,
        Actions = rules,
        Explanation = "unit-test",
    };

    private static PolicyFieldRule? PowerRule(IReadOnlyList<PolicyFieldRule> actions)
    {
        foreach (var action in actions)
        {
            if (action.Field == ProcessField.PowerThrottling)
            {
                return action;
            }
        }

        return null;
    }

    private static IReadOnlyList<PolicyFieldRule> PowerRules(IReadOnlyList<PolicyFieldRule> actions) =>
        actions.Where(a => a.Field == ProcessField.PowerThrottling).ToArray();

    private static PolicyFieldRule AffinityRule(IReadOnlyList<PolicyFieldRule> actions) =>
        actions.Single(a => a.Field == ProcessField.AffinityMask);

    private static string FieldText(FieldValue value) => FieldValueText.Serialize(value);

    private static SnapshotSession Session(ProcessTarget target, string before, string after) => new()
    {
        SessionId = "test-session",
        FilePath = ":memory:",
        HasCloseRecord = true,
        Records = new[]
        {
            new SnapshotRecord
            {
                TsUtc = DateTime.UtcNow,
                Op = SnapshotOps.Change,
                SessionId = "test-session",
                Pid = target.Pid,
                CreationFileTime = target.CreationFileTime,
                Field = ProcessField.AffinityMask.Name(),
                Before = before,
                After = after,
            },
        },
    };

    private static string NewTempDirectory()
    {
        // 不用 Path.GetTempPath()：本机 agent 沙箱拒写 %TEMP%，会让写盘测试全部假失败。
        var directory = Path.Combine(AppContext.BaseDirectory, "_cpurule-" + Guid.NewGuid().ToString("N"));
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
            // 清理失败不影响结论。
        }
    }

    // ------------------------------------------------------------------
    // 规则与规则集
    // ------------------------------------------------------------------

    [Test]
    public static void RuleMaskIsBuiltFromLogicalIndexes()
    {
        var rule = new CpuRule { Name = "notepad", Cores = new[] { 0, 2, 3 } };
        Assert.Equal(0b1101UL, rule.AffinityMask, "掩码按逻辑处理器索引置位");

        // 去重 + 升序
        var normalised = new CpuRule { Name = "notepad", Cores = CpuRule.NormalizeCores(new[] { 3, 1, 3, 0 }) };
        Assert.Equal(3, normalised.Cores.Count);
        Assert.Equal(0, normalised.Cores[0]);
        Assert.Equal(3, normalised.Cores[2]);
    }

    [Test]
    public static void RuleWithOutOfRangeIndexHasNoUsableMask()
    {
        // 「越界不静默截断」的第一道防线在掩码本身：只要有一个索引**连掩码都表达不了**
        // （0–63 之外），整体掩码就是 0（= "这个集合说不出来"），而不是悄悄丢掉越界那一位。
        // 注意区分两层的"越界"：
        //   · 掩码层（这里）：0–63 之外 —— CpuRule 能自己判；
        //   · 本机层：索引在 0–63 内但本机没有那个核（例如本机 16 个逻辑处理器时的 42）——
        //     那要由 ProcessControl 用 systemMask 判，见真机用例。
        var rule = new CpuRule { Name = "notepad", Cores = new[] { 0, 1, 64 } };
        Assert.Equal(0UL, rule.AffinityMask, "含掩码表达不了的索引时，掩码必须是 0，不能是 {0,1} 的子集");
        Assert.False(rule.IsValid);
        Assert.True(rule.ValidationError!.Contains("越界", StringComparison.Ordinal), "校验信息要说清是越界");

        // 0–63 之内的索引掩码层是合法的（它换台机器可能就是有效核）。
        var inRange = new CpuRule { Name = "notepad", Cores = new[] { 0, 42 } };
        Assert.True(inRange.IsValid, "42 < 64，掩码层合法");
        Assert.Equal((1UL << 0) | (1UL << 42), inRange.AffinityMask);
    }

    [Test]
    public static void RuleNameMatchingIgnoresCaseAndExtension()
    {
        var set = new CpuRuleSet(new[] { new CpuRule { Name = @"D:\Tools\NotePad.exe", Cores = new[] { 0 } } });

        Assert.Equal("NotePad", set.Rules[0].Name, "归一化只去掉目录与扩展名，大小写照用户输入保留");
        Assert.NotNull(set.Match("notepad"));
        Assert.NotNull(set.Match("NOTEPAD"));
        Assert.NotNull(set.Match("NotePad.exe"), "带扩展名也该命中");
        Assert.True(set.Match("notepad2") is null, "不同程序不得相互命中");
        Assert.True(set.Match(null) is null);
    }

    [Test]
    public static void RuleSetKeepsFirstOfDuplicateNames()
    {
        var set = new CpuRuleSet(new[]
        {
            new CpuRule { Name = "game", Cores = new[] { 0 }, Eco = false },
            new CpuRule { Name = "GAME", Cores = new[] { 4 }, Eco = true },
        });

        Assert.Equal(1, set.Count, "重名只保留一条");
        Assert.Equal(1, set.Rules[0].Cores.Count, "先到者胜");
        Assert.False(set.Rules[0].Eco);
    }

    // ------------------------------------------------------------------
    // 自定义规则优先 / 效率模式仅后台（约束 C）
    // ------------------------------------------------------------------

    [Test]
    public static void EmptyRuleSetKeepsLegacyDecisionByteForByte()
    {
        // 「不做总开关、白名单即开关」：空规则集时决策必须与引入本功能前**逐字一致**。
        foreach (var profile in PolicyProfile.All)
        {
            var legacy = new PolicyEngine(profile);
            var empty = new PolicyEngine(profile, CpuRuleSet.Empty);

            foreach (var role in new[] { PolicyRole.Foreground, PolicyRole.Background })
            {
                var a = legacy.Decide(Snapshot(), role);
                var b = empty.Decide(Snapshot(), role);

                Assert.Equal(a.Actions.Count, b.Actions.Count, profile.Name + "：" + role + " 动作条数不得变化");
                for (var i = 0; i < a.Actions.Count; i++)
                {
                    Assert.Equal(a.Actions[i].Field, b.Actions[i].Field);
                    Assert.Equal(FieldText(a.Actions[i].Value), FieldText(b.Actions[i].Value));
                    Assert.Equal(a.Actions[i].Reason, b.Actions[i].Reason);
                }

                Assert.Equal(a.Explanation, b.Explanation, profile.Name + "：" + role + " 说明文字不得变化");
                Assert.True(a.CpuRule is null && b.CpuRule is null, "没命中规则时 CpuRule 必须是 null");
            }
        }
    }

    [Test]
    public static void EcoQosOnlyAppliesInBackgroundAndIsReleasedInForeground()
    {
        var engine = new PolicyEngine(
            PolicyProfile.Standard,
            Rules(new CpuRule { Name = "notepad", Cores = new[] { 0, 1 }, Eco = true }));

        var background = engine.Decide(Snapshot(), PolicyRole.Background);
        var backgroundEco = PowerRule(background.Actions);
        Assert.NotNull(backgroundEco, "后台必须有一条 EcoQoS 规则");
        Assert.Equal(1u, backgroundEco!.Value.Value.ThrottlingStateMask, "后台应压制（状态位 0 置位）");

        var foreground = engine.Decide(Snapshot(), PolicyRole.Foreground);
        var foregroundEco = PowerRule(foreground.Actions);
        Assert.NotNull(foregroundEco, "前台也必须有一条 EcoQoS 规则 —— 内容是解除");
        Assert.Equal(0u, foregroundEco!.Value.Value.ThrottlingStateMask, "切到前台必须自动解除（用户原话）");

        // 约束 C 的可断言形式：判定是**纯逻辑 + 按角色**，不含时间/轮询状态。
        // 同一进程、同一角色连续两次决策必须逐字相同；角色一变结果就变（事件驱动）。
        var again = engine.Decide(Snapshot(), PolicyRole.Background);
        Assert.Equal(FieldText(backgroundEco.Value.Value), FieldText(PowerRule(again.Actions)!.Value.Value));

        // 运行核心（亲和性）两项角色下都必须有，且值相同 —— 它无条件生效，不分前后台。
        Assert.Equal(
            AffinityRule(background.Actions).Value.AffinityMask,
            AffinityRule(foreground.Actions).Value.AffinityMask,
            "运行核心不分前后台，两边的目标值必须一致");
    }

    [Test]
    public static void CustomRuleOutranksEveryTierAndSurvivesTierSwitch()
    {
        var rule = new CpuRule { Name = "notepad", Cores = new[] { 0, 2 }, Eco = false };

        foreach (var profile in PolicyProfile.All)
        {
            var engine = new PolicyEngine(profile, Rules(rule));
            var decision = engine.Decide(Snapshot(), PolicyRole.Background);

            Assert.Equal(rule.Name, decision.CpuRule, profile.Name + " 档：应记录命中的规则名");
            Assert.Equal(rule.AffinityMask, AffinityRule(decision.Actions).Value.AffinityMask,
                profile.Name + " 档：运行核心必须生效");

            // Eco=false 的语义："我不受效率模式限制" —— 档位想压制也不行。
            foreach (var eco in PowerRules(decision.Actions))
            {
                Assert.Equal(0u, eco.Value.ThrottlingStateMask,
                    profile.Name + " 档：用户没开效率模式，档位不许压制");
                Assert.True(CpuRuleApplier.IsCustomRuleAction(eco), "改写出来的这条必须带自定义规则标记");
            }

            // 标准/极致档后台原本有 EcoQoS 压制规则 → 必须被**改写**（不是追加）成解除。
            if (profile.Tier != PolicyTier.Light)
            {
                Assert.Equal(1, PowerRules(decision.Actions).Count,
                    profile.Name + " 档：EcoQoS 规则只能有一条（改写而不是追加）");
            }
        }
    }

    [Test]
    public static void CustomRuleWithoutCoresStillOnlyRewritesEcoQos()
    {
        // 用户只设了效率模式、没选核心：不得因此凭空多出 AffinityMask 规则。
        var engine = new PolicyEngine(
            PolicyProfile.Standard,
            Rules(new CpuRule { Name = "notepad", Cores = Array.Empty<int>(), Eco = false }));

        var decision = engine.Decide(Snapshot(), PolicyRole.Background);
        Assert.True(decision.Actions.All(a => a.Field != ProcessField.AffinityMask), "没选核心就不许产出亲和性规则");
        Assert.Equal(0u, PowerRule(decision.Actions)!.Value.Value.ThrottlingStateMask, "但仍要覆盖档位压制");
    }

    [Test]
    public static void LightTierGetsNoEcoQosRuleWhenRuleDoesNotAskForIt()
    {
        // 轻档后台本来就不动 EcoQoS：用户没开效率模式时，不许"无中生有"地动它。
        var engine = new PolicyEngine(
            PolicyProfile.Light,
            Rules(new CpuRule { Name = "notepad", Cores = new[] { 0 }, Eco = false }));

        var decision = engine.Decide(Snapshot(), PolicyRole.Background);
        Assert.Equal(0, PowerRules(decision.Actions).Count, "档位本来不压制 → 不该凭空加一条解除");
    }

    [Test]
    public static void CustomRuleActionsAreTaggedForTheFirstSightPath()
    {
        // 30 秒兜底靠这个标记把"自定义规则产出的字段"从决策里挑出来。
        // 若有人改了 Reason 的写法而忘了这里，这条断言会立刻变红。
        var engine = new PolicyEngine(
            PolicyProfile.Standard,
            Rules(new CpuRule { Name = "notepad", Cores = new[] { 0, 1 }, Eco = true }));

        var decision = engine.Decide(Snapshot(), PolicyRole.Background);
        var owned = decision.Actions.Where(CpuRuleApplier.IsCustomRuleAction).ToArray();

        Assert.Equal(2, owned.Length, "应有运行核心 + 后台效率模式两条");
        Assert.True(owned.Any(a => a.Field == ProcessField.AffinityMask));
        Assert.True(owned.Any(a => a.Field == ProcessField.PowerThrottling));
        Assert.True(owned.All(a => a.Reason.StartsWith(CpuRuleApplier.ReasonPrefix, StringComparison.Ordinal)));
    }

    // ------------------------------------------------------------------
    // 亲和性：落地 → 恢复（复用既有 Restorer，一个字都没为它新写）
    // ------------------------------------------------------------------

    [Test]
    public static void AffinityIsJournaledBeforeItIsApplied()
    {
        var timeline = new List<string>();
        var control = new FakeControl(timeline);
        var journal = new InMemoryJournal(timeline);
        var applier = new ActionApplier(control, journal);
        var target = Target();

        var outcome = applier.Apply(Decision(target, new PolicyFieldRule(
            ProcessField.AffinityMask, FieldValue.FromAffinityMask(0x3), "cpu-rule:notepad:affinity=0x3")));

        Assert.Equal(1, outcome.AppliedCount);
        var journalIndex = timeline.IndexOf("journal:change:AffinityMask");
        var applyIndex = timeline.IndexOf("apply:AffinityMask");
        Assert.True(journalIndex >= 0, "必须先落一条 journal change");
        Assert.True(applyIndex >= 0, "然后才写进程");
        Assert.True(journalIndex < applyIndex, "顺序铁律：先落盘再动进程");
    }

    [Test]
    public static void AffinityApplyThenRestoreRoundTripsThroughTheExistingRestorer()
    {
        var control = new FakeControl();
        var applier = new ActionApplier(control, new InMemoryJournal(new List<string>()));
        var target = Target();

        control.Values[(NotepadPid, ProcessField.AffinityMask)] = FieldValue.FromAffinityMask(0xFFFF);

        var outcome = applier.Apply(Decision(target, new PolicyFieldRule(
            ProcessField.AffinityMask, FieldValue.FromAffinityMask(0x3), "cpu-rule:notepad:affinity=0x3")));
        Assert.Equal(1, outcome.AppliedCount);
        Assert.Equal(0x3UL, control.Values[(NotepadPid, ProcessField.AffinityMask)].AffinityMask, "应真的写上");

        // 恢复：走既有的 Restorer（写完还要读回校验），没有为亲和性新写任何机制。
        var report = new Restorer(control).Restore(Session(target, "0xFFFF", "0x3"), "user-disabled", appendJournal: false);

        Assert.Equal(1, report.Total);
        Assert.Equal(1, report.Restored, "应恢复成功");
        Assert.Equal(0, report.SkippedChanged);
        Assert.Equal(0, report.Residual, "不该留残留");
        Assert.Equal(0xFFFFUL, control.Values[(NotepadPid, ProcessField.AffinityMask)].AffinityMask, "必须回到原值");
    }

    [Test]
    public static void AffinityRestoreDoesNotOverwriteAValueSomebodyElseSet()
    {
        // 用户那句「如果亲和性已被自定义过就不要碰」在**恢复路径**上的落实：
        // 当前值不是我们当初写进去的 → 报 skipped:changed-by-others，一个字都不写。
        var control = new FakeControl();
        var applier = new ActionApplier(control, new InMemoryJournal(new List<string>()));
        var target = Target();

        control.Values[(NotepadPid, ProcessField.AffinityMask)] = FieldValue.FromAffinityMask(0xFFFF);
        applier.Apply(Decision(target, new PolicyFieldRule(
            ProcessField.AffinityMask, FieldValue.FromAffinityMask(0x3), "cpu-rule:notepad:affinity=0x3")));

        // 第三方（用户手改 / Process Lasso / 程序自己）把它改成了别的值。
        control.Values[(NotepadPid, ProcessField.AffinityMask)] = FieldValue.FromAffinityMask(0x30);

        var report = new Restorer(control).Restore(Session(target, "0xFFFF", "0x3"), "user-disabled", appendJournal: false);

        Assert.Equal(0, report.Restored);
        Assert.Equal(1, report.SkippedChanged, "当前值 ≠ 我们写的值 → 必须报 changed-by-others");
        Assert.Equal(0x30UL, control.Values[(NotepadPid, ProcessField.AffinityMask)].AffinityMask,
            "别人的值必须原封不动");
    }

    [Test]
    public static void ApplyPathStillAppliesWhenTheCurrentValueIsSomeoneElses()
    {
        // 澄清阶段①的约束 B：**应用路径照常应用**（用户配规则就是为了让它生效），
        // "被人改过就不碰"只属于恢复路径（上一条用例）。
        var control = new FakeControl();
        var applier = new ActionApplier(control, new InMemoryJournal(new List<string>()));
        var target = Target();

        control.Values[(NotepadPid, ProcessField.AffinityMask)] = FieldValue.FromAffinityMask(0x30);

        var outcome = applier.Apply(Decision(target, new PolicyFieldRule(
            ProcessField.AffinityMask, FieldValue.FromAffinityMask(0x3), "cpu-rule:notepad:affinity=0x3")));

        Assert.Equal(1, outcome.AppliedCount, "应用路径不做'被人改过就不碰'的检查");
        Assert.Equal(0x3UL, control.Values[(NotepadPid, ProcessField.AffinityMask)].AffinityMask);
    }

    [Test]
    public static void ActionApplierAllowsAffinityButStillRefusesWorkingSetTrim()
    {
        var control = new FakeControl();
        var journal = new InMemoryJournal(new List<string>());
        var applier = new ActionApplier(control, journal);
        var target = Target();

        // 工作集修剪仍然硬拒：它不可逆，必须走 TrimWorkingSet，不能被当成可恢复字段写。
        var trim = applier.Apply(Decision(target, new PolicyFieldRule(
            ProcessField.WorkingSetTrimmed, FieldValue.FromAffinityMask(1), "test")));
        Assert.Equal(0, trim.AppliedCount, "工作集修剪不得从这条路径写");
        Assert.Equal(ApplyFieldStatus.Skipped, trim.Fields[0].Status);
        Assert.Equal("field-not-owned-by-t3", trim.Fields[0].Reason);

        // 亲和性放行（T14）：它是用户规则产出的。
        var affinity = applier.Apply(Decision(target, new PolicyFieldRule(
            ProcessField.AffinityMask, FieldValue.FromAffinityMask(0x3), "cpu-rule:notepad:affinity=0x3")));
        Assert.Equal(1, affinity.AppliedCount, "亲和性必须放行");
    }

    // ------------------------------------------------------------------
    // 真机只读：越界写入被拒且什么都没写
    // ------------------------------------------------------------------

    [Test]
    public static void AffinityReadWorksOnThisMachineAndOutOfRangeWriteWritesNothing()
    {
        if (Environment.ProcessorCount >= 64)
        {
            Console.WriteLine("        (本机逻辑处理器 ≥ 64，跳过越界索引用例：本版单组掩码表达不了)");
            return;
        }

        // 只读**本测试进程自己**的亲和性，不改任何进程。
        var target = ProcessTarget.FromPid(Environment.ProcessId);
        var before = ProcessControl.Default.Read(target, ProcessField.AffinityMask);
        Assert.True(before.Ok, "读本进程亲和性应成功：" + (before.Detail ?? before.Error.Token()));
        Assert.True(before.Value.AffinityMask != 0, "掩码不该为 0");
        Console.WriteLine("        本进程亲和性实测 = 0x" + before.Value.AffinityMask.ToString("X"));

        // 一个必然不存在的核心索引（本机 16 个逻辑处理器 → 63 位必然越界）。
        // 期望：被拒成 not-supported，且**一个字都不写**（不是悄悄按子集写下去）。
        var bogus = FieldValue.FromAffinityMask(1UL << 63);
        var refused = ProcessControl.Default.Apply(target, ProcessField.AffinityMask, bogus);
        Assert.False(refused.Ok, "越界掩码必须被拒");
        Assert.Equal(ProcessControlError.NotSupported, refused.Error, "越界应报 not-supported");
        Assert.True((refused.Detail ?? string.Empty).Contains("out-of-range", StringComparison.Ordinal),
            "拒绝原因要写清是越界：" + refused.Detail);

        // 空掩码同样被拒（不是"设成 0"）。
        var empty = ProcessControl.Default.Apply(target, ProcessField.AffinityMask, FieldValue.FromAffinityMask(0));
        Assert.False(empty.Ok, "空掩码必须被拒");
        Assert.Equal(ProcessControlError.NotSupported, empty.Error);

        var after = ProcessControl.Default.Read(target, ProcessField.AffinityMask);
        Assert.True(after.Ok);
        Assert.Equal(before.Value.AffinityMask, after.Value.AffinityMask, "两次被拒之后，亲和性必须还是原值");
    }

    [Test]
    public static void RestorerAcceptsAffinityFieldNameFromJournal()
    {
        // journal 里存的是 "0x..." 文本，必须能被解析回来 —— 否则崩机恢复会整条跳过。
        Assert.True(ProcessFieldValueCodec.TryParse(ProcessField.AffinityMask, "0xFF", out var value));
        Assert.Equal(0xFFUL, value.AffinityMask);
        Assert.True(ProcessFieldValueCodec.TryParse(ProcessField.AffinityMask, "255", out var decimalForm));
        Assert.Equal(0xFFUL, decimalForm.AffinityMask);
        Assert.Equal("0xFF", ProcessFieldValueCodec.Format(FieldValue.FromAffinityMask(0xFF)));
    }

    // ------------------------------------------------------------------
    // 真机端到端：只动本用例自己启动的 helper 进程
    // ------------------------------------------------------------------

    /// <summary>
    /// 亲和性「设置 → 读回 → 恢复 → 再读回」的真机端到端验证，外加"被第三方改过时不覆盖"。
    ///
    /// <para>
    /// <b>作用对象严格限定在本用例自己启动的 helper 进程上</b>（<c>cmd /c ping</c>，收尾时杀掉）：
    /// 本机令牌是 elevated，这个用例确实会真写内核 —— 正因如此它绝不碰任何用户正在跑的程序。
    /// 起不来 helper 的环境（沙箱禁止创建进程）会打印原因并跳过，不做假通过：真机断言是
    /// 对 fake 断言的补充，不是替代。
    /// </para>
    /// </summary>
    [Test]
    public static void AffinityRoundTripsOnAControlledHelperProcess()
    {
        Process? helper = null;
        try
        {
            try
            {
                helper = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 > nul")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false,
                });
            }
            catch (Exception ex)
            {
                Console.WriteLine("        (无法创建 helper 进程：" + ex.GetType().Name + " —— 跳过真机写入验证)");
                return;
            }

            if (helper is null)
            {
                Console.WriteLine("        (helper 进程没有启动 —— 跳过真机写入验证)");
                return;
            }

            // 等一下让它完成初始化，并用带创建时间的身份（restore 必须能校验 pid 没被复用）。
            ProcessSnapshot? snapshot = null;
            for (var attempt = 0; attempt < 20 && snapshot is null; attempt++)
            {
                Thread.Sleep(50);
                var probed = ProcessEnumerator.ReadOne(helper.Id);
                if (probed.Usable)
                {
                    snapshot = probed;
                }
            }

            Assert.NotNull(snapshot, "应能读到 helper 进程的快照");
            var target = ProcessTarget.FromSnapshot(snapshot!);

            var original = ProcessControl.Default.Read(target, ProcessField.AffinityMask);
            Assert.True(original.Ok, "应能读到 helper 的亲和性：" + (original.Detail ?? original.Error.Token()));
            Console.WriteLine("        helper(pid " + helper.Id + ") 原始亲和性 = 0x"
                              + original.Value.AffinityMask.ToString("X"));

            // ---- ① 设：只留逻辑处理器 0（本机至少 2 个，必然存在）----
            var single = FieldValue.FromAffinityMask(1UL);
            var applied = ProcessControl.Default.Apply(target, ProcessField.AffinityMask, single);
            Assert.True(applied.Ok, "应能设置 helper 的亲和性：" + (applied.Detail ?? applied.Error.Token()));

            var afterApply = ProcessControl.Default.Read(target, ProcessField.AffinityMask);
            Assert.True(afterApply.Ok);
            Assert.Equal(1UL, afterApply.Value.AffinityMask, "写进去的值必须读得回来");
            Console.WriteLine("        写入后读回 = 0x" + afterApply.Value.AffinityMask.ToString("X"));

            // ---- ② 正常恢复：走既有的 Restorer（带 expectedCurrent 比对）----
            var report = new Restorer(ProcessControl.Default).Restore(
                AffinitySession(target, original.Value, single), "user-disabled", appendJournal: false);

            Assert.Equal(1, report.Total);
            Assert.Equal(1, report.Restored, "恢复必须成功");
            Assert.Equal(0, report.Residual, "不该有残留");

            var afterRestore = ProcessControl.Default.Read(target, ProcessField.AffinityMask);
            Assert.Equal(original.Value.AffinityMask, afterRestore.Value.AffinityMask, "必须回到原值");
            Console.WriteLine("        恢复后读回 = 0x" + afterRestore.Value.AffinityMask.ToString("X"));

            // ---- ③ 被第三方改过：恢复时不覆盖 ----
            Assert.True(ProcessControl.Default.Apply(target, ProcessField.AffinityMask, single).Ok);
            var byOthers = FieldValue.FromAffinityMask(0b11UL); // 假装别人把它设成了核 0+1
            Assert.True(ProcessControl.Default.Apply(target, ProcessField.AffinityMask, byOthers).Ok,
                "模拟第三方写入");

            var skipped = new Restorer(ProcessControl.Default).Restore(
                AffinitySession(target, original.Value, single), "user-disabled", appendJournal: false);

            Assert.Equal(0, skipped.Restored);
            Assert.Equal(1, skipped.SkippedChanged, "当前值 ≠ 我们写的值 → 必须报 changed-by-others");
            var afterSkipped = ProcessControl.Default.Read(target, ProcessField.AffinityMask);
            Assert.Equal(byOthers.AffinityMask, afterSkipped.Value.AffinityMask,
                "第三方写的值必须原封不动（一个字都不许写回去）");
            Console.WriteLine("        第三方改过后恢复：skipped:changed-by-others，值保持 0x"
                              + afterSkipped.Value.AffinityMask.ToString("X"));

            // ---- ④ 收尾：把 helper 恢复原值（它马上就会被杀掉，但保持"测试不留副作用"的口径）----
            ProcessControl.Default.Apply(target, ProcessField.AffinityMask, original.Value);
        }
        finally
        {
            try
            {
                if (helper is { HasExited: false })
                {
                    helper.Kill();
                }
            }
            catch (Exception)
            {
                // helper 是 30 秒的 ping，杀不掉也会自己退出。
            }

            helper?.Dispose();
        }
    }

    private static SnapshotSession AffinitySession(ProcessTarget target, FieldValue before, FieldValue after) => new()
    {
        SessionId = "helper-verify",
        FilePath = ":memory:",
        HasCloseRecord = true,
        Records = new[]
        {
            new SnapshotRecord
            {
                TsUtc = DateTime.UtcNow,
                Op = SnapshotOps.Change,
                SessionId = "helper-verify",
                Pid = target.Pid,
                CreationFileTime = target.CreationFileTime,
                Field = ProcessField.AffinityMask.Name(),
                Before = ProcessFieldValueCodec.Format(before),
                After = ProcessFieldValueCodec.Format(after),
            },
        },
    };

    // ------------------------------------------------------------------
    // config.json 的 cpuRules 段
    // ------------------------------------------------------------------

    [Test]
    public static void ConfigStoreLoadsEmptyWhenSectionMissingAndDoesNotTouchTheFile()
    {
        var dir = NewTempDirectory();
        try
        {
            var path = Path.Combine(dir, "config.json");
            var original = """
                           {
                             "ui": { "userWhitelist": [ "steam" ], "themeMode": "Dark" },
                             "memClean": { "thresholdPercent": 88 }
                           }
                           """;
            File.WriteAllText(path, original);

            var store = new CpuRuleConfigStore(path);
            var loaded = store.Load();

            Assert.True(loaded.RuleSet.IsEmpty, "旧 config.json 缺 cpuRules 段时必须能正常加载（空规则集）");
            Assert.Equal(0, loaded.RuleSet.Count);
            Assert.True(loaded.Notes.Any(n => n.Contains("cpuRules-section-missing", StringComparison.Ordinal)),
                "说明里应指出是缺段");
            Assert.Equal(original, File.ReadAllText(path), "只读加载绝不能改写文件");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    [Test]
    public static void ConfigStoreSaveKeepsEveryOtherSectionByteForByte()
    {
        var dir = NewTempDirectory();
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """
                                    {
                                      "ui": { "userWhitelist": [ "steam" ], "themeMode": "Dark", "keepMe": 7 },
                                      "memClean": { "thresholdPercent": 88 },
                                      "unknownSection": { "a": [ 1, 2, 3 ] }
                                    }
                                    """);

            var store = new CpuRuleConfigStore(path);
            Assert.True(store.Save(new[]
            {
                new CpuRule { Name = "notepad", Cores = new[] { 0, 1 }, Eco = true },
                new CpuRule { Name = "game.exe", Cores = new[] { 8, 9 }, Eco = false },
            }));

            var root = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            Assert.NotNull(root);
            Assert.Equal("steam", root!["ui"]!["userWhitelist"]![0]!.GetValue<string>(), "ui 段必须原样保留");
            Assert.Equal("Dark", root["ui"]!["themeMode"]!.GetValue<string>());
            Assert.Equal(7, root["ui"]!["keepMe"]!.GetValue<int>(), "我们不认识的子键也要保留");
            Assert.Equal(88, root["memClean"]!["thresholdPercent"]!.GetValue<int>(), "memClean 段必须原样保留");
            Assert.Equal(3, root["unknownSection"]!["a"]!.AsArray().Count, "整个未知段也必须保留");

            // 读回：名字归一化 + 顺序保持。
            var reloaded = store.Load();
            Assert.Equal(2, reloaded.RuleSet.Count);
            Assert.Equal("notepad", reloaded.RuleSet[0].Name);
            Assert.Equal("game", reloaded.RuleSet[1].Name, "写入时就该把 .exe 去掉");
            Assert.True(reloaded.RuleSet[0].Eco);
            Assert.False(reloaded.RuleSet[1].Eco);
            Assert.Equal(2, reloaded.RuleSet[0].Cores.Count);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    [Test]
    public static void ConfigStoreKeepsOutOfRangeIndexAndSaysSo()
    {
        var dir = NewTempDirectory();
        try
        {
            var path = Path.Combine(dir, "config.json");
            File.WriteAllText(path, """
                                    { "cpuRules": { "rules": [ { "name": "game", "cores": [ 0, 64 ], "eco": false } ] } }
                                    """);

            var store = new CpuRuleConfigStore(path);
            var loaded = store.Load();

            Assert.Equal(1, loaded.RuleSet.Count);
            Assert.Equal(2, loaded.RuleSet[0].Cores.Count, "越界索引必须**保留**在规则里（不静默截断）");
            Assert.Equal(0UL, loaded.RuleSet[0].AffinityMask, "整体掩码必须是 0（表达不出来），不是子集");
            Assert.False(loaded.RuleSet[0].IsValid);
            Assert.True(loaded.Notes.Any(n => n.Contains("越界", StringComparison.Ordinal)),
                "说明里要如实指出这条规则不合法");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    [Test]
    public static void ConfigStoreToleratesHandEditedShapes()
    {
        var dir = NewTempDirectory();
        try
        {
            var path = Path.Combine(dir, "config.json");

            // cpuRules 直接就是数组（退化写法）+ cores 用字符串 + eco 用字符串。
            File.WriteAllText(path, """
                                    { "cpuRules": [ { "name": "notepad", "cores": [ "0", 1 ], "eco": "true" } ] }
                                    """);

            var store = new CpuRuleConfigStore(path);
            var loaded = store.Load();

            Assert.Equal(1, loaded.RuleSet.Count, "手改过的退化写法也要认");
            Assert.True(loaded.RuleSet[0].Eco, "字符串 \"true\" 也当 true");
            Assert.Equal(2, loaded.RuleSet[0].Cores.Count);

            // 坏 JSON：不抛，降级成空规则集，并且**不覆盖**用户的文件（只在 Save 时才备份重写）。
            File.WriteAllText(path, "{ this is not json");
            var broken = store.Load();
            Assert.True(broken.RuleSet.IsEmpty);
            Assert.True(broken.Notes.Any(n => n.Contains("config-invalid-json", StringComparison.Ordinal)));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }
}
