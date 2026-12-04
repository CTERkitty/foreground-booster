namespace Fb.Core;

/// <summary>PLAN §3.2 的三档策略。默认档为 <see cref="PolicyTier.Standard"/>（游戏/默认）。</summary>
public enum PolicyTier
{
    /// <summary>轻度（办公）：后台只降优先级，其他地方不动。</summary>
    Light = 0,

    /// <summary>标准（游戏/默认）：后台 IDLE + EcoQoS 限速 + 内存/IO 优先级最低。</summary>
    Standard = 1,

    /// <summary>极致（重任务）：与标准相同；工作集修剪已拆到 T7，v1 不执行（见 PLAN §4.4）。</summary>
    Extreme = 2,
}

/// <summary>一条字段级策略：要写什么值、为什么。</summary>
public readonly record struct PolicyFieldRule(ProcessField Field, FieldValue Value, string Reason)
{
    public override string ToString() => $"{Field}->{FieldValueText.Serialize(Value)} ({Reason})";
}

/// <summary>
/// 一套策略档位。字段清单与数值严格照抄 PLAN §3.1 / §3.2：
/// * 前台永远只有三件事：PriorityClass=HIGH(0x80)、PowerThrottling StateMask=0、MemoryPriority=NORMAL(5)。
/// * 不动线程优先级（SetThreadPriority）、不改亲和性、绝不挂起进程、**绝不使用 REALTIME(0x100)**。
/// </summary>
public sealed class PolicyProfile
{
    /// <summary>HIGH_PRIORITY_CLASS（PLAN §3.1 唯一允许的前台提升）。</summary>
    public const uint PriorityHigh = 0x00000080;

    /// <summary>BELOW_NORMAL_PRIORITY_CLASS（轻度档的后台降级）。</summary>
    public const uint PriorityBelowNormal = 0x00004000;

    /// <summary>IDLE_PRIORITY_CLASS（标准/极致档的后台降级）。</summary>
    public const uint PriorityIdle = 0x00000040;

    /// <summary>MEMORY_PRIORITY_NORMAL。</summary>
    public const uint MemoryPriorityNormal = 5;

    /// <summary>MEMORY_PRIORITY_VERY_LOW。</summary>
    public const uint MemoryPriorityVeryLow = 1;

    /// <summary>IO_PRIORITY_VERY_LOW。</summary>
    public const uint IoPriorityVeryLow = 0;

    /// <summary>PROCESS_POWER_THROTTLING_EXECUTION_SPEED：StateMask 里的 EcoQoS 位。</summary>
    public const uint EcoQosStateMask = 0x00000001;

    private readonly PolicyFieldRule[] _foreground;
    private readonly PolicyFieldRule[] _background;

    private PolicyProfile(
        string name,
        PolicyTier tier,
        string description,
        PolicyFieldRule[] foreground,
        PolicyFieldRule[] background,
        bool workingSetTrimEnabled)
    {
        Name = name;
        Tier = tier;
        Description = description;
        _foreground = foreground;
        _background = background;
        WorkingSetTrimEnabled = workingSetTrimEnabled;
    }

    /// <summary>档位显示名（light / standard / extreme）。</summary>
    public string Name { get; }

    public PolicyTier Tier { get; }

    /// <summary>一句话说明，直接进 UI 的档位说明。</summary>
    public string Description { get; }

    /// <summary>前台规则（三档相同：PLAN §3.1 的三件事）。</summary>
    public IReadOnlyList<PolicyFieldRule> Foreground => _foreground;

    /// <summary>后台规则。</summary>
    public IReadOnlyList<PolicyFieldRule> Background => _background;

    /// <summary>
    /// 工作集修剪开关。v1 恒为 false：PLAN §4.4 明确修剪不完全可逆，
    /// 且已升级为独立模块 T7，T3 不执行任何不可逆操作。
    /// </summary>
    public bool WorkingSetTrimEnabled { get; }

    /// <summary>轻度档（办公）。</summary>
    public static PolicyProfile Light { get; } = new(
        "light",
        PolicyTier.Light,
        "办公：前台 HIGH；后台只降到 BelowNormal，其余不动",
        ForegroundRules(),
        new[]
        {
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(PriorityBelowNormal), "background:light=below-normal (PLAN 3.2 轻度)"),
        },
        workingSetTrimEnabled: false);

    /// <summary>标准档（游戏/默认）。</summary>
    public static PolicyProfile Standard { get; } = new(
        "standard",
        PolicyTier.Standard,
        "标准：前台 HIGH；后台 IDLE + EcoQoS 限速 + 内存/IO 优先级最低",
        ForegroundRules(),
        new[]
        {
            new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(PriorityIdle), "background:standard=idle (PLAN 3.2 标准)"),
            new PolicyFieldRule(ProcessField.PowerThrottling, FieldValue.FromPowerThrottling(EcoQosStateMask, 1), "background:standard=ecoqos-throttle (PLAN 3.2 标准)"),
            new PolicyFieldRule(ProcessField.MemoryPriority, FieldValue.FromMemoryPriority(MemoryPriorityVeryLow), "background:standard=memory-very-low (PLAN 3.2 标准)"),
            new PolicyFieldRule(ProcessField.IoPriority, FieldValue.FromIoPriority(IoPriorityVeryLow), "background:standard=io-very-low (PLAN 3.2 标准)"),
        },
        workingSetTrimEnabled: false);

    /// <summary>极致档（重任务）。工作集修剪留给 T7，此处与标准一致但显式标注。</summary>
    public static PolicyProfile Extreme { get; } = new(
        "extreme",
        PolicyTier.Extreme,
        "重任务：同标准；工作集修剪（T7）v1 未启用",
        ForegroundRules(),
        Standard.Background.ToArray(),
        workingSetTrimEnabled: false);

    /// <summary>三档全部实例（UI 列表用）。</summary>
    public static IReadOnlyList<PolicyProfile> All { get; } = new[] { Light, Standard, Extreme };

    /// <summary>默认档。</summary>
    public static PolicyProfile Default => Standard;

    /// <summary>按档位取策略。</summary>
    public static PolicyProfile ForTier(PolicyTier tier) => tier switch
    {
        PolicyTier.Light => Light,
        PolicyTier.Extreme => Extreme,
        _ => Standard,
    };

    /// <summary>解析 CLI/配置里的档位名（light|standard|extreme，大小写不敏感）。</summary>
    public static bool TryParse(string? text, out PolicyTier tier)
    {
        tier = PolicyTier.Standard;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        switch (text.Trim().ToLowerInvariant())
        {
            case "light":
            case "轻度":
                tier = PolicyTier.Light;
                return true;
            case "standard":
            case "标准":
            case "default":
                tier = PolicyTier.Standard;
                return true;
            case "extreme":
            case "极致":
                tier = PolicyTier.Extreme;
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// 硬约束自检：任何**档位**策略都不得包含 REALTIME、亲和性或工作集修剪字段。
    /// 构造函数之外没有入口能改字段，所以这是防御式断言，供测试与工厂复用。
    ///
    /// <para>
    /// <b>T14 口径</b>：亲和性（<see cref="ProcessField.AffinityMask"/>）自 T14 起全局可写，
    /// 但**档位永远不许碰它** —— 它只由用户逐条指定的自定义规则产出
    /// （<see cref="CpuRuleApplier"/>）。这条检查因此继续成立、继续拦人：
    /// 它保证"档位切换不会顺手改掉用户的核心设置"这件事在结构上不可能发生。
    /// </para>
    /// </summary>
    public bool IsCompliant(out string? violation)
    {
        foreach (var rule in _foreground.Concat(_background))
        {
            if (rule.Field == ProcessField.PriorityClass && rule.Value.PriorityClass == 0x00000100)
            {
                violation = "realtime-priority-class-forbidden";
                return false;
            }

            if (rule.Field is ProcessField.AffinityMask or ProcessField.WorkingSetTrimmed)
            {
                violation = $"field-not-owned-by-t3:{rule.Field}";
                return false;
            }
        }

        violation = null;
        return true;
    }

    private static PolicyFieldRule[] ForegroundRules() => new[]
    {
        new PolicyFieldRule(ProcessField.PriorityClass, FieldValue.FromPriorityClass(PriorityHigh), "foreground:priority=high (PLAN 3.1)"),
        new PolicyFieldRule(ProcessField.PowerThrottling, FieldValue.FromPowerThrottling(0u, 0u), "foreground:clear-ecoqos (PLAN 3.1)"),
        new PolicyFieldRule(ProcessField.MemoryPriority, FieldValue.FromMemoryPriority(MemoryPriorityNormal), "foreground:memory-normal (PLAN 3.1)"),
    };
}

/// <summary>
/// jsonl 用的字段值序列化。格式由 ISnapshotJournal 契约规定：
/// PriorityClass → "0x80"、MemoryPriority/IoPriority → "5"/"0"、
/// PowerThrottling → "stateMask=0,executionSpeed=1"。
/// </summary>
public static class FieldValueText
{
    /// <summary>不变字符串形式（写进 journal 的 before / after）。</summary>
    public static string Serialize(FieldValue value) => value.Field switch
    {
        ProcessField.PriorityClass => "0x" + value.PriorityClass.ToString("x"),
        ProcessField.PowerThrottling => $"stateMask={value.ThrottlingStateMask},executionSpeed={value.ThrottlingExecutionSpeed}",
        ProcessField.MemoryPriority => value.MemoryPriority.ToString(),
        ProcessField.IoPriority => value.IoPriority.ToString(),
        ProcessField.AffinityMask => "0x" + value.AffinityMask.ToString("x"),
        _ => value.ToString() ?? string.Empty,
    };

    /// <summary>人类可读形式（控制台/UI 用）。</summary>
    public static string Describe(FieldValue value) => value.Field switch
    {
        ProcessField.PriorityClass =>
            $"{ProcessSnapshot.DescribePriorityClass(value.PriorityClass)}(0x{value.PriorityClass:x})",
        ProcessField.PowerThrottling =>
            value.ThrottlingStateMask == 0 ? "no-throttle" : $"throttled(stateMask={value.ThrottlingStateMask},executionSpeed={value.ThrottlingExecutionSpeed})",
        ProcessField.MemoryPriority => value.MemoryPriority.ToString(),
        ProcessField.IoPriority => value.IoPriority.ToString(),
        ProcessField.AffinityMask => "0x" + value.AffinityMask.ToString("x"),
        _ => value.ToString() ?? string.Empty,
    };
}
