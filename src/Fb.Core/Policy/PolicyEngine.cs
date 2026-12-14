namespace Fb.Core;

/// <summary>
/// skip 的稳定 token。这些值会原样进 jsonl 的 <c>skipped:&lt;reason&gt;</c>，
/// 与 <see cref="ProcessControlError.Token"/> 的取名风格保持一致。
/// </summary>
public static class PolicySkipTokens
{
    /// <summary>PLAN §3.4 层1/层3 名单命中。</summary>
    public const string Whitelist = "whitelist";

    /// <summary>用户在设置中明确加入的白名单命中。</summary>
    public const string UserWhitelist = "user-whitelist";

    /// <summary>会话 0 / IsProcessCritical / System32 核心组件。</summary>
    public const string System = "system";

    /// <summary>反作弊 / DRM 及其子孙进程。</summary>
    public const string Anticheat = "anticheat";

    /// <summary>进程读不到（权限/已退出），不猜、不写。</summary>
    public const string AccessDenied = "access-denied";

    /// <summary>超出本次可写范围（--only-pids）。</summary>
    public const string OutOfScope = "out-of-scope";

    /// <summary>用户暂停自动调节（PLAN §3.3，默认 30 分钟）。</summary>
    public const string Paused = "paused";

    /// <summary>CLI 自己，永远不碰。</summary>
    public const string Self = "self";
}

/// <summary>
/// 策略引擎（T3）：把「进程快照 + 分类 + 档位 + 作用域」变成可解释的 <see cref="PolicyDecision"/>。
///
/// 白名单是**硬门禁**且优先级最高（PLAN §3.4：硬编码优先于用户配置），
/// 一旦命中 <see cref="ProcessClassifier"/> 给出的 Whitelist / System / Anticheat，决策只剩 skip，
/// 绝不会带回任何 <see cref="PolicyDecision.Actions"/>。作用域门控（--only-pids）排在白名单之后，
/// 这样即使锁定了可写范围，白名单进程在 verbose 输出里仍然显示为 whitelist/system skip。
/// </summary>
public sealed class PolicyEngine
{
    private long _pausedUntilMs = long.MinValue / 4;

    public PolicyEngine(
        PolicyProfile? profile = null,
        CpuRuleSet? cpuRules = null,
        IEnumerable<string>? userWhitelist = null)
    {
        Profile = profile ?? PolicyProfile.Default;
        CpuRules = cpuRules ?? CpuRuleSet.Empty;
        UserWhitelist = NormalizeUserWhitelist(userWhitelist);
    }

    /// <summary>当前档位（可热切换）。</summary>
    public PolicyProfile Profile { get; set; }

    /// <summary>
    /// 用户的自定义规则集（「指定程序跑哪些核 + 要不要效率模式」，T14）。
    ///
    /// <para>
    /// <b>默认为空集，而空集时 <see cref="Decide"/> 的行为与引入本功能前逐字一致</b>——
    /// 这是"不做总开关、白名单即开关"（用户裁决）的落地点：清空白名单 = 整块功能关闭，
    /// 且不会在决策路径上留下任何分支痕迹。
    /// </para>
    /// </summary>
    public CpuRuleSet CpuRules { get; set; } = CpuRuleSet.Empty;

    private IReadOnlySet<string> _userWhitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 用户配置的白名单。它与 <see cref="ProcessClassifier"/> 的内置名单分开维护：
    /// 内置 system/anticheat/whitelist 分类始终优先，用户名单只补充可调节进程的 skip 门禁。
    /// </summary>
    public IReadOnlySet<string> UserWhitelist
    {
        get => Volatile.Read(ref _userWhitelist);
        set => Volatile.Write(ref _userWhitelist, NormalizeUserWhitelist(value));
    }

    /// <summary>是否处于暂停状态（PLAN §3.3 的「暂停 30 分钟」）。</summary>
    public bool IsPaused => Environment.TickCount64 < Interlocked.Read(ref _pausedUntilMs);

    /// <summary>暂停剩余时间；未暂停时为 <see cref="TimeSpan.Zero"/>。</summary>
    public TimeSpan PausedRemaining
    {
        get
        {
            var remaining = Interlocked.Read(ref _pausedUntilMs) - Environment.TickCount64;
            return remaining <= 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(remaining);
        }
    }

    /// <summary>暂停自动调节一段时间（默认由 UI 传 30 分钟）。</summary>
    public void Pause(TimeSpan duration)
    {
        Interlocked.Exchange(ref _pausedUntilMs, Environment.TickCount64 + (long)duration.TotalMilliseconds);
    }

    /// <summary>取消暂停。</summary>
    public void Resume() => Interlocked.Exchange(ref _pausedUntilMs, long.MinValue / 4);

    /// <summary>对单个进程出决策。</summary>
    /// <param name="snapshot">该进程快照（T2 的 ProcessSnapshot）。</param>
    /// <param name="role">前台 / 后台。</param>
    /// <param name="byPid">全量快照索引，用于反作弊祖先链解析；为 null 时只做名字判定。</param>
    /// <param name="onlyPids">可写范围（--only-pids）；null 表示不限制。</param>
    public PolicyDecision Decide(
        ProcessSnapshot snapshot,
        PolicyRole role,
        IReadOnlyDictionary<int, ProcessSnapshot>? byPid = null,
        IReadOnlySet<int>? onlyPids = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var classified = ProcessClassifier.Classify(snapshot, byPid);
        var reasons = classified.Reasons;

        var decision = new PolicyDecision
        {
            Target = ProcessTarget.FromSnapshot(snapshot),
            Name = string.IsNullOrEmpty(snapshot.Name) ? null : snapshot.Name,
            Path = snapshot.Path,
            Role = role,
            Tier = Profile.Tier,
            Classification = classified.Classification,
            ClassificationReasons = reasons,
        };

        if (snapshot.Pid == Environment.ProcessId)
        {
            return Skip(decision, PolicySkipTokens.Self, "this-process", "CLI 自身不参与调节");
        }

        // ---- PLAN §3.4：三层硬白名单，优先级最高 ----
        // 注意顺序：分类先于"不可读"判断。分类只看名字/会话/祖先链（Toolhelp 快照即可，不需要 OpenProcess 权限），
        // 而 lsass/dwm 这类受保护进程恰恰是读不到字段的那一批 —— 若先判 access-denied，
        // 白名单进程会全部被标成"不可读"，既不符合 §3.4 的语义，也让 UI 无法解释"为什么不动"。
        switch (classified.Classification)
        {
            case ProcessClassification.Anticheat:
                return Skip(decision, PolicySkipTokens.Anticheat, First(reasons), "反作弊/DRM 及其子孙进程硬白名单（PLAN 3.4 层 2）");
            case ProcessClassification.System:
                return Skip(decision, PolicySkipTokens.System, First(reasons), "系统关键/会话 0/System32 核心组件（PLAN 3.4 补充）");
            case ProcessClassification.Whitelist:
                return Skip(decision, PolicySkipTokens.Whitelist, First(reasons), "系统与音频合成层 / 共存工具硬白名单（PLAN 3.4 层 1、层 3）");
        }

        // 用户名单补充硬门禁，但不能覆盖内置 system/anticheat/whitelist 的 token。
        // 统一在策略入口判定，启动全量、前台切换、CPU 规则兜底/重扫及恢复后新入口都只能得到
        // user-whitelist skip，因此 ActionApplier 不会读取或写入任何字段。
        var userName = CpuRule.NormalizeName(snapshot.Name);
        if (userName.Length > 0 && UserWhitelist.Contains(userName))
        {
            return Skip(decision, PolicySkipTokens.UserWhitelist, "name:" + userName, "用户白名单命中，不写入任何字段");
        }

        if (!snapshot.Usable)
        {
            var detail = snapshot.ReadErrors.Count == 0 ? "unusable" : string.Join(";", snapshot.ReadErrors);
            return Skip(decision, PolicySkipTokens.AccessDenied, detail, "进程不可读（权限或已退出），不猜、不写");
        }

        // ---- 作用域门控：只在显式限制时才生效 ----
        if (onlyPids is not null && !onlyPids.Contains(snapshot.Pid))
        {
            return Skip(decision, PolicySkipTokens.OutOfScope, "only-pids", "不在 --only-pids 允许列表内");
        }

        if (IsPaused)
        {
            return Skip(decision, PolicySkipTokens.Paused, PausedRemaining.ToString(), "用户暂停自动调节（PLAN 3.3）");
        }

        var rules = role == PolicyRole.Foreground ? Profile.Foreground : Profile.Background;

        // ---- 自定义规则优先（用户裁决：「自定义指定程序必须跑在指定的核心，优先级最高」）----
        // 命中时**改写**档位规则而不是追加（追加会让同一个字段落地两次，先压制再解除，
        // 中间那一瞬间进程真的被限速过，第一条的读回校验还会报 mismatch）。
        // 未命中时 actions 与 rules 是同一个引用，走的是与改造前完全相同的路径。
        var matched = CpuRules.Match(snapshot.Name);
        var actions = matched is null ? rules : CpuRuleApplier.Rewrite(matched, role, rules);

        if (actions.Count == 0)
        {
            return decision with
            {
                CpuRule = matched?.Name,
                Explanation = $"{Profile.Name} 档：{DescribeRole(role)} 无动作",
            };
        }

        return decision with
        {
            Actions = actions,
            CpuRule = matched?.Name,
            Explanation = matched is null
                ? Explain(role)
                : Explain(role) + "；" + CpuRuleApplier.Describe(matched, role),
        };
    }

    /// <summary>对当前前台进程出决策。</summary>
    public PolicyDecision DecideForeground(
        ProcessSnapshot snapshot,
        IReadOnlyDictionary<int, ProcessSnapshot>? byPid = null,
        IReadOnlySet<int>? onlyPids = null) =>
        Decide(snapshot, PolicyRole.Foreground, byPid, onlyPids);

    /// <summary>对后台进程出决策。</summary>
    public PolicyDecision DecideBackground(
        ProcessSnapshot snapshot,
        IReadOnlyDictionary<int, ProcessSnapshot>? byPid = null,
        IReadOnlySet<int>? onlyPids = null) =>
        Decide(snapshot, PolicyRole.Background, byPid, onlyPids);

    /// <summary>对一次完整枚举批量出决策（前台 pid 走前台规则，其余走后台规则）。</summary>
    public IReadOnlyList<PolicyDecision> DecideAll(
        IReadOnlyList<ProcessSnapshot> processes,
        int foregroundPid,
        IReadOnlySet<int>? onlyPids = null,
        bool includeBackground = true)
    {
        ArgumentNullException.ThrowIfNull(processes);

        var byPid = new Dictionary<int, ProcessSnapshot>(processes.Count);
        foreach (var process in processes)
        {
            byPid[process.Pid] = process;
        }

        var decisions = new List<PolicyDecision>(processes.Count);
        foreach (var process in processes)
        {
            var role = foregroundPid > 0 && process.Pid == foregroundPid ? PolicyRole.Foreground : PolicyRole.Background;
            if (role == PolicyRole.Background && !includeBackground)
            {
                continue;
            }

            decisions.Add(Decide(process, role, byPid, onlyPids));
        }

        return decisions;
    }

    private PolicyDecision Skip(PolicyDecision decision, string token, string? detail, string explanation) =>
        decision with
        {
            Actions = Array.Empty<PolicyFieldRule>(),
            SkipToken = token,
            SkipDetail = detail,
            Explanation = explanation + $"（{Profile.Name} 档）",
        };

    private static string? First(IReadOnlyList<string> reasons) => reasons.Count == 0 ? null : reasons[0];

    private static IReadOnlySet<string> NormalizeUserWhitelist(IEnumerable<string>? names)
    {
        var normalized = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (names is null)
        {
            return normalized;
        }

        foreach (var name in names)
        {
            var value = CpuRule.NormalizeName(name);
            if (value.Length > 0)
            {
                normalized.Add(value);
            }
        }

        return normalized;
    }

    private static string DescribeRole(PolicyRole role) => role == PolicyRole.Foreground ? "前台" : "后台";

    private string Explain(PolicyRole role)
    {
        if (role == PolicyRole.Foreground)
        {
            // 措辞口径（T14）：PLAN 3.1 的"不动亲和性"对**档位**继续成立（档位规则表里
            // 永远没有 AffinityMask，PolicyProfile.IsCompliant 盯着）；用户的自定义规则是
            // 另一条路径，命中时这句说明后面会再拼上规则的说明。
            return $"{Profile.Name} 档前台：PriorityClass=HIGH(0x80) + 解除 EcoQoS(stateMask=0) + MemoryPriority=NORMAL(5)；"
                   + "档位不动线程优先级/亲和性，不挂起进程（PLAN 3.1）";
        }

        var parts = string.Join("、", Profile.Background.Select(rule => rule.Reason));
        return $"{Profile.Name} 档后台：{parts}（PLAN 3.2）";
    }
}
