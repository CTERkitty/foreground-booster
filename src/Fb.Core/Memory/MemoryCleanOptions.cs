namespace Fb.Core;

/// <summary>
/// T7 内存清理的全部**可配置**参数（PLAN §9.4 参数表）。
///
/// <para>
/// 一件事必须说清楚：**冷却期不在这里**。固定时长见
/// <see cref="MemoryCleanScheduler.CooldownMinutes"/> 这个 <c>const</c>，没有选项、没有
/// config.json 字段、没有命令行开关。理由写在 <see cref="MemoryCleanScheduler"/> 的类型注释里。
/// </para>
///
/// <para>
/// 所有构造出来的实例都应当经过 <see cref="Clamped"/>：范围之外的输入被钳进区间而不是
/// 抛异常——配置文件和命令行都是"手能改"的输入源，为它们崩掉一次后台清理不值得。
/// 钳制是**静默**的，但钳过的痕迹会出现在 <see cref="ClampNotes"/> 里，让 CLI 能原样回显。
/// </para>
/// </summary>
public sealed record MemoryCleanOptions
{
    // 候选工作集阈值（MB）
    public const int DefaultThresholdMb = 300;
    public const int MinThresholdMb = 50;
    public const int MaxThresholdMb = 2000;

    // 候选距上次前台交互的分钟数（PLAN §9.4 的 N）
    public const int DefaultIdleMinutes = 5;
    public const int MinIdleMinutes = 1;
    public const int MaxIdleMinutes = 30;

    // 单次修剪上限（PLAN §9.4 的 M）
    public const int DefaultMaxProcesses = 30;
    public const int MinMaxProcesses = 5;
    public const int MaxMaxProcesses = 100;

    // 阈值触发：使用率 >= 该百分比
    // 默认取上限 95：用户明确要求"默认拉满"（2026-11-24）。95 而不是 100 是因为
    // 阈值模式的意义在"内存真的紧张了才动手"，取 100 等于永不触发。
    public const int DefaultThresholdPercent = 95;
    public const int MinThresholdPercent = 60;
    public const int MaxThresholdPercent = 95;

    // 定时触发（0 = 关闭；默认 240 分钟 = 上限，同样按用户要求"拉满"）
    // 注意：默认开启高频清理会打架，所以默认值取的是**上限**（最不激进的那一端），
    // 而不是小间隔。真正防止误伤的仍是 T9 的三道门禁和冷却期（见 MemoryCleanScheduler.CooldownMinutes）。
    public const int DefaultIntervalMinutes = 240;
    public const int MinIntervalMinutes = 10;
    public const int MaxIntervalMinutes = 240;

    // T9 空闲门禁：CPU 空闲率下限（%）
    // 默认 60 而不是 80：2026-11-24 在本机实测，桌面静置时整机 CPU 空闲率只有 66–71%
    // （动态壁纸 + 一堆常驻套件），80 会让自动清理永远轮不到；游戏时通常在 20% 以下，
    // 60 仍能把"正在玩游戏"挡在外面。可配置，范围 50–99。
    public const int DefaultIdleCpuPercent = 60;
    public const int MinIdleCpuPercent = 50;
    public const int MaxIdleCpuPercent = 99;

    // T9 空闲门禁：键鼠空闲下限（分钟）
    public const int DefaultIdleInputMinutes = 5;
    public const int MinIdleInputMinutes = 1;
    public const int MaxIdleInputMinutes = 60;

    /// <summary>候选进程的工作集必须**大于**该值（MB），默认 300，范围 50–2000。</summary>
    public int ThresholdMb { get; init; } = DefaultThresholdMb;

    /// <summary>候选进程必须"距上次前台交互"超过该分钟数，默认 5，范围 1–30。</summary>
    public int IdleMinutes { get; init; } = DefaultIdleMinutes;

    /// <summary>单次最多修剪多少个进程，默认 30，范围 5–100。按工作集降序取前 N。</summary>
    public int MaxProcesses { get; init; } = DefaultMaxProcesses;

    /// <summary>阈值触发：系统内存使用率 ≥ 该百分比才清理，默认 85，范围 60–95。</summary>
    public int ThresholdPercent { get; init; } = DefaultThresholdPercent;

    /// <summary>定时触发间隔（分钟）。<b>0 = 关闭</b>（默认）；打开时范围 10–240。</summary>
    public int IntervalMinutes { get; init; } = DefaultIntervalMinutes;

    // ---- T9 空闲门禁（只在"固定 60 分钟定时门"这条路径上生效）----

    /// <summary>整机 CPU 空闲率（%）<b>至少</b>达到该值才允许自动清理，默认 80，范围 50–99。</summary>
    public int IdleCpuPercent { get; init; } = DefaultIdleCpuPercent;

    /// <summary>距上次键鼠输入<b>至少</b>该分钟数才允许自动清理，默认 5，范围 1–60。</summary>
    public int IdleInputMinutes { get; init; } = DefaultIdleInputMinutes;

    /// <summary>本轮被钳制的字段与原因，例如 <c>"thresholdMb 5 -> 50"</c>。空表示全部合法。</summary>
    public IReadOnlyList<string> ClampNotes { get; init; } = Array.Empty<string>();

    /// <summary>默认参数（全部走 PLAN §9.4 的默认值，定时触发关闭）。</summary>
    public static MemoryCleanOptions Default => new();

    /// <summary>
    /// 把所有字段钳进合法区间，并记录被钳的项。
    ///
    /// <para>
    /// <b>注意它管的是"配置输入"，不是"力度档"</b>（M6）：手动激进档刻意不经过这里的下限
    /// （<c>thresholdMb=1</c> / 不设进程数上限），因为那些数字来自
    /// <see cref="MemoryCleanProfiles"/> 的常量而不是任何输入源——钳制是为"手能改的输入"
    /// 准备的护栏，不是给档位常量用的。生效值一律看
    /// <see cref="MemoryCleanResult.EffectiveThresholdMb"/> / <see cref="MemoryCleanResult.EffectiveMaxProcesses"/>。
    /// </para>
    /// </summary>
    public MemoryCleanOptions Clamped()
    {
        var notes = new List<string>(6);

        var thresholdMb = Clamp(ThresholdMb, MinThresholdMb, MaxThresholdMb, nameof(ThresholdMb), notes);
        var idleMinutes = Clamp(IdleMinutes, MinIdleMinutes, MaxIdleMinutes, nameof(IdleMinutes), notes);
        var maxProcesses = Clamp(MaxProcesses, MinMaxProcesses, MaxMaxProcesses, nameof(MaxProcesses), notes);
        var thresholdPercent = Clamp(ThresholdPercent, MinThresholdPercent, MaxThresholdPercent, nameof(ThresholdPercent), notes);

        // 定时触发的 0 是"关闭"这一合法状态，不能按范围钳成 5。
        var intervalMinutes = IntervalMinutes <= 0
            ? 0
            : Clamp(IntervalMinutes, MinIntervalMinutes, MaxIntervalMinutes, nameof(IntervalMinutes), notes);

        // T9 门禁阈值没有"关闭"状态：0 会被钳到下限（等于永远不满足 → 等价于关掉自动清理）。
        var idleCpuPercent = Clamp(IdleCpuPercent, MinIdleCpuPercent, MaxIdleCpuPercent, nameof(IdleCpuPercent), notes);
        var idleInputMinutes = Clamp(IdleInputMinutes, MinIdleInputMinutes, MaxIdleInputMinutes, nameof(IdleInputMinutes), notes);

        return this with
        {
            ThresholdMb = thresholdMb,
            IdleMinutes = idleMinutes,
            MaxProcesses = maxProcesses,
            ThresholdPercent = thresholdPercent,
            IntervalMinutes = intervalMinutes,
            IdleCpuPercent = idleCpuPercent,
            IdleInputMinutes = idleInputMinutes,
            ClampNotes = notes,
        };
    }

    private static int Clamp(int value, int min, int max, string field, List<string> notes)
    {
        if (value < min)
        {
            notes.Add($"{char.ToLowerInvariant(field[0])}{field[1..]} {value} -> {min}");
            return min;
        }

        if (value > max)
        {
            notes.Add($"{char.ToLowerInvariant(field[0])}{field[1..]} {value} -> {max}");
            return max;
        }

        return value;
    }

    /// <summary>一行回显，给 CLI 用：<c>thresholdMb=300 idleMinutes=5 maxProcesses=30 thresholdPercent=85 intervalMinutes=0(off) idleCpuPercent=80 idleInputMinutes=5</c>。</summary>
    public string Describe() => string.Format(
        System.Globalization.CultureInfo.InvariantCulture,
        "thresholdMb={0} idleMinutes={1} maxProcesses={2} thresholdPercent={3} intervalMinutes={4} idleCpuPercent={5} idleInputMinutes={6}",
        ThresholdMb,
        IdleMinutes,
        MaxProcesses,
        ThresholdPercent,
        IntervalMinutes <= 0 ? "0(off)" : IntervalMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture),
        IdleCpuPercent,
        IdleInputMinutes);
}
