namespace Fb.Core;

/// <summary>单字段落地状态。</summary>
public enum ApplyFieldStatus
{
    /// <summary>dry-run：算出了写入意图，但没有写。</summary>
    WouldApply = 0,

    /// <summary>真实写入并读回校验通过。</summary>
    Applied = 1,

    /// <summary>当前值已经等于目标值：不写、不落盘。</summary>
    Unchanged = 2,

    /// <summary>没写：被拒绝（白名单/不可读/journal 不可用/字段越界）。</summary>
    Skipped = 3,

    /// <summary>写了，但读回不一致（已通过 journal 记 verify-mismatch）。</summary>
    VerifyMismatch = 4,
}

/// <summary>单字段的落地结果。</summary>
public readonly record struct ApplyFieldOutcome(
    ProcessField Field,
    ApplyFieldStatus Status,
    string? Reason,
    FieldValue? Before,
    FieldValue? After,
    FieldValue? ReadBack,
    ProcessControlError Error)
{
    public string Describe()
    {
        var text = Field.Name() + ": ";
        switch (Status)
        {
            case ApplyFieldStatus.Applied:
                text += $"{Show(Before)} -> {Show(ReadBack ?? After)} verified";
                break;
            case ApplyFieldStatus.WouldApply:
                text += $"{Show(Before)} -> {Show(After)} (dry-run)";
                break;
            case ApplyFieldStatus.Unchanged:
                text += $"{Show(Before)} already-target";
                break;
            case ApplyFieldStatus.VerifyMismatch:
                text += $"{Show(Before)} -> want {Show(After)} but read back {Show(ReadBack)}";
                break;
            default:
                text += "skipped reason=" + (Reason ?? Error.Token());
                break;
        }

        return text;
    }

    private static string Show(FieldValue? value) => value is null ? "?" : FieldValueText.Describe(value.Value);
}

/// <summary>一个进程的整轮落地结果。</summary>
public readonly record struct ApplyOutcome(ProcessTarget Target, IReadOnlyList<ApplyFieldOutcome> Fields)
{
    public int AppliedCount => Fields.Count(field => field.Status == ApplyFieldStatus.Applied);

    public int WouldApplyCount => Fields.Count(field => field.Status == ApplyFieldStatus.WouldApply);

    public int SkippedCount => Fields.Count(field => field.Status == ApplyFieldStatus.Skipped);

    public int MismatchCount => Fields.Count(field => field.Status == ApplyFieldStatus.VerifyMismatch);

    /// <summary>本轮是否真的写了进程。</summary>
    public bool AnyWrite => Fields.Any(field => field.Status is ApplyFieldStatus.Applied or ApplyFieldStatus.VerifyMismatch);

    public string Describe()
    {
        var parts = Fields.Where(field => field.Status != ApplyFieldStatus.Unchanged).Select(field => field.Describe()).ToArray();
        return parts.Length == 0 ? "already-target" : string.Join("; ", parts);
    }
}

/// <summary>落地器的选项。</summary>
public sealed class ActionApplierOptions
{
    /// <summary>
    /// dry-run：只读当前值、算出写入意图，**不写进程、不落 journal change**。
    /// 默认 false —— 但 <c>Fb.Cli watch</c> 的默认值是 dry-run，由命令层显式传 true。
    /// </summary>
    public bool DryRun { get; init; }

    /// <summary>第二道保险：即便引擎放行，只允许写这些 pid（null = 不额外限制）。</summary>
    public IReadOnlySet<int>? OnlyPids { get; init; }

    /// <summary>写入后读回校验（默认开）。关掉只用于性能实验，验收要求开着。</summary>
    public bool VerifyAfterApply { get; init; } = true;
}

/// <summary>
/// 落地器（T3）：把 <see cref="PolicyDecision"/> 变成真实的 Win32 写入。
///
/// **顺序铁律（PLAN §4.2）**：
/// <c>Read(before)</c> → <c>journal.RecordChange(...)</c>（write-through，返回即已落盘）→ 写入
/// → 读回校验 → 不符则 <c>journal.RecordEvent("verify-mismatch", ...)</c>。
///
/// 三条不可绕过的工程约束：
/// 1. **没有 journal 就不写**（除 dry-run）。<c>RecordChange</c> 抛异常 → 该字段直接放弃，绝不在"没落盘"的情况下动进程。
/// 2. 失败不抛异常：access-denied / not-supported / gone 一律 <c>RecordSkip</c> 后继续下一个字段。
/// 3. 只依赖 <see cref="ISnapshotJournal"/> 接口与 <see cref="IProcessControl"/> 接口，不引用 T4 的任何具体类型。
///
/// <para>
/// <b>T14 补充：亲和性（「运行核心」）在两条路径上的口径不同</b>——用户原话「如果亲和性已被自定义过
/// 就不要碰」有"恢复路径"与"应用路径"两种解读，本项目按下面分派（阶段①设计已定，不是实施时自选）：
/// </para>
/// <list type="bullet">
///   <item>
///     <b>恢复路径</b>：用既有的 <c>expectedCurrent</c> 比对 —— 当前值不等于我们当初写进去的值，
///     说明别人（用户 / Process Lasso / 程序自己）动过，报 <c>skipped:changed-by-others</c>，
///     **一个字都不写**。落在 <see cref="Restorer"/> →
///     <see cref="IProcessControl.Restore(ProcessTarget, ProcessField, FieldValue, FieldValue)"/>。
///   </item>
///   <item>
///     <b>应用路径</b>（本文件）：按用户自己的白名单配置**照常应用**。用户配这条规则的目的就是
///     "让这个程序跑在这几个核上"；若因为"别人设过别的值"就跳过，这个功能等于没做。所以这里
///     **不做** expectedCurrent 式的"被人改过就不碰"检查 —— 那种检查只属于恢复路径。
///   </item>
/// </list>
/// <para>
/// 两者不冲突：它们说的是两件事 —— 恢复管"别把我后来改的抹掉"，应用管"我配的规则要生效"。
/// </para>
/// </summary>
public sealed class ActionApplier
{
    private readonly IProcessControl _control;
    private readonly ISnapshotJournal? _journal;
    private readonly HashSet<string> _recordedSkips = new(StringComparer.Ordinal);

    public ActionApplier(IProcessControl control, ISnapshotJournal? journal, ActionApplierOptions? options = null)
    {
        _control = control ?? throw new ArgumentNullException(nameof(control));
        _journal = journal;
        Options = options ?? new ActionApplierOptions();
    }

    public ActionApplierOptions Options { get; }

    /// <summary>被记录过的 skip 数量（去重后）。</summary>
    public int RecordedSkipCount => _recordedSkips.Count;

    /// <summary>落地一条决策。</summary>
    public ApplyOutcome Apply(PolicyDecision decision)
    {
        ArgumentNullException.ThrowIfNull(decision);

        var target = decision.Target;
        var dryRun = Options.DryRun;
        var outcomes = new List<ApplyFieldOutcome>(decision.Actions.Count);

        if (decision.IsSkipped)
        {
            // 进程级门禁（白名单/system/anticheat/out-of-scope/paused/self）。
            // PLAN §3.4 要求"白名单不写入、不告警"，所以只落一条 skip 记录（去重），没有任何写操作。
            if (decision.SkipToken is { } token)
            {
                RecordSkipOnce(target, ProcessField.PriorityClass, token);
            }

            return new ApplyOutcome(target, Array.Empty<ApplyFieldOutcome>());
        }

        if (Options.OnlyPids is { } onlyPids && !onlyPids.Contains(target.Pid))
        {
            RecordSkipOnce(target, ProcessField.PriorityClass, PolicySkipTokens.OutOfScope);
            return new ApplyOutcome(target, Array.Empty<ApplyFieldOutcome>());
        }

        if (!dryRun && _journal is null)
        {
            // 「先落盘再动手」不可绕过：没有可用的 journal 就一个字段都不写。
            RecordSkipOnce(target, ProcessField.PriorityClass, "journal-unavailable");
            return new ApplyOutcome(target, Array.Empty<ApplyFieldOutcome>());
        }

        // 安全护栏（PLAN 未明说，按"宁可不动"处理）：目标当前 PriorityClass 已经是 REALTIME 时整进程不动。
        // REALTIME 是用户/游戏显式设的，把它降成 HIGH 既可能改变玩家手感，也可能被反作弊盯上；
        // 这类进程一律只记录、不写（dry-run 也会如实显示这条决策）。
        var currentPriority = _control.Read(target, ProcessField.PriorityClass);
        if (currentPriority.Ok && currentPriority.Value.PriorityClass == 0x00000100)
        {
            RecordSkipOnce(target, ProcessField.PriorityClass, "realtime-untouched");
            return new ApplyOutcome(target, Array.Empty<ApplyFieldOutcome>());
        }

        foreach (var rule in decision.Actions)
        {
            outcomes.Add(ApplyField(decision, rule, dryRun));
        }

        return new ApplyOutcome(target, outcomes);
    }

    private ApplyFieldOutcome ApplyField(PolicyDecision decision, PolicyFieldRule rule, bool dryRun)
    {
        var target = decision.Target;
        var field = rule.Field;

        // 防御：工作集修剪必须走 TrimWorkingSet（它不可逆，不能被当成可恢复字段）。
        // 亲和性（AffinityMask）自 T14 起在这里**放行**：档位规则表里永远不会出现它
        // （PolicyProfile.IsCompliant 仍然禁止），只有用户的自定义规则经由
        // CpuRuleApplier.Rewrite 改写后才会出现 —— 那是"用户明确要求的"，不是档位偷偷加的。
        if (field is ProcessField.WorkingSetTrimmed)
        {
            return Skip(target, field, "field-not-owned-by-t3", ProcessControlError.InvalidArgument);
        }

        // 防御：REALTIME 任何路径都不许出现（T2 也会拒，这里提前给出可解释原因）。
        if (field == ProcessField.PriorityClass && rule.Value.PriorityClass == 0x00000100)
        {
            return Skip(target, field, "realtime-priority-class-forbidden", ProcessControlError.InvalidArgument);
        }

        var before = _control.Read(target, field);
        if (!before.Ok)
        {
            RecordSkipOnce(target, field, before.Error.Token());
            return new ApplyFieldOutcome(field, ApplyFieldStatus.Skipped, before.Error.Token(), null, rule.Value, null, before.Error);
        }

        if (before.Value == rule.Value)
        {
            return new ApplyFieldOutcome(field, ApplyFieldStatus.Unchanged, "already-target", before.Value, rule.Value, before.Value, ProcessControlError.None);
        }

        if (dryRun)
        {
            return new ApplyFieldOutcome(field, ApplyFieldStatus.WouldApply, null, before.Value, rule.Value, null, ProcessControlError.None);
        }

        // ---- 先落盘：RecordChange 返回（write-through 已 flush）之后才允许写进程 ----
        try
        {
            _journal!.RecordChange(
                target,
                field,
                FieldValueText.Serialize(before.Value),
                FieldValueText.Serialize(rule.Value),
                decision.DescribeReason());
        }
        catch (Exception ex)
        {
            RecordSkipOnce(target, field, "journal-error");
            return new ApplyFieldOutcome(
                field,
                ApplyFieldStatus.Skipped,
                $"journal-error: {ex.GetType().Name}: {ex.Message}",
                before.Value,
                rule.Value,
                null,
                ProcessControlError.Unknown);
        }

        var applied = _control.Apply(target, field, rule.Value);
        if (!applied.Ok)
        {
            RecordSkipOnce(target, field, applied.Error.Token());
            return new ApplyFieldOutcome(field, ApplyFieldStatus.Skipped, applied.Error.Token(), before.Value, rule.Value, null, applied.Error);
        }

        if (!Options.VerifyAfterApply)
        {
            return new ApplyFieldOutcome(field, ApplyFieldStatus.Applied, "unverified", before.Value, rule.Value, null, ProcessControlError.None);
        }

        var verify = _control.Read(target, field);
        if (!verify.Ok)
        {
            TryRecordEvent("verify-mismatch",
                $"pid={target.Pid} field={field.Name()} cause=readback-failed error={verify.Error.Token()} want={FieldValueText.Serialize(rule.Value)}");
            return new ApplyFieldOutcome(field, ApplyFieldStatus.VerifyMismatch, "readback-failed", before.Value, rule.Value, null, verify.Error);
        }

        if (verify.Value != rule.Value)
        {
            TryRecordEvent("verify-mismatch",
                $"pid={target.Pid} field={field.Name()} want={FieldValueText.Serialize(rule.Value)} got={FieldValueText.Serialize(verify.Value)}");
            return new ApplyFieldOutcome(field, ApplyFieldStatus.VerifyMismatch, "value-differs", before.Value, rule.Value, verify.Value, ProcessControlError.None);
        }

        return new ApplyFieldOutcome(field, ApplyFieldStatus.Applied, null, before.Value, rule.Value, verify.Value, ProcessControlError.None);
    }

    private ApplyFieldOutcome Skip(ProcessTarget target, ProcessField field, string reason, ProcessControlError error)
    {
        RecordSkipOnce(target, field, reason);
        return new ApplyFieldOutcome(field, ApplyFieldStatus.Skipped, reason, null, null, null, error);
    }

    /// <summary>
    /// 进程级 skip 每个 (pid, field, reason) 一个会话只记一次：
    /// 白名单进程每轮都会被判 skip，全量重记会把 jsonl 淹掉。
    /// </summary>
    private void RecordSkipOnce(ProcessTarget target, ProcessField field, string reason)
    {
        var key = $"{target.Pid}|{(int)field}|{reason}";
        if (!_recordedSkips.Add(key))
        {
            return;
        }

        try
        {
            _journal?.RecordSkip(target, field, reason);
        }
        catch (Exception)
        {
            // journal 写失败不能影响调节主流程；失败原因已通过 RecordedSkipCount 与调用方日志体现。
            _recordedSkips.Remove(key);
        }
    }

    private void TryRecordEvent(string kind, string reason)
    {
        try
        {
            _journal?.RecordEvent(kind, reason);
        }
        catch (Exception)
        {
            // 同上：可观测性失败不阻断主流程。
        }
    }
}
