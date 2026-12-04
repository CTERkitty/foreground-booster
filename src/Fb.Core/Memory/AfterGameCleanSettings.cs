using System.Globalization;

namespace Fb.Core;

/// <summary>
/// 「游戏/全屏结束 → 延迟一段 → 复查 → 清理一次」这条**事件驱动**路径的两个时间参数
/// （用户 2026-11 裁决：延迟 10 分钟、最小间隔 30 分钟）。
///
/// <para>
/// <b>为什么不放进 <see cref="MemoryCleanOptions"/></b>：那个 record 描述的是"一次清理**怎么剪**"
/// （阈值 / 候选上限 / 门禁阈值），会被 CLI 参数、<c>--threshold-mb</c> 之类的入口改写；
/// 而这里两个数描述的是"**什么时候**值得清一次"，只由 config.json 与事件路径消费。
/// 混在一起会让 <c>MemCleanCommand</c> 无意间把"事件驱动的刹车"也一起改写。
/// 两者都落在 config.json 的同一个 <c>memClean</c> 段（用户手改的地方只有一个），
/// 但字段与解析各自独立。
/// </para>
///
/// <para>
/// <b>为什么这两个数可以配置、而冷却期不可以</b>：冷却期
/// （<see cref="MemoryCleanScheduler.CooldownMinutes"/>）的职责是"别把清理做成一个每 10 秒能按一次的按钮"，
/// 它是刹车，不给开关；而这里的两个数描述的是用户自己的作息（"我打完游戏多久之后你再来收拾"），
/// 不同机器差别很大，所以开放——但**下限仍然锁住**（延迟 ≥ 1 分钟、间隔 ≥ 10 分钟），
/// 免得把这条路径调成"退出即清"。
/// </para>
/// </summary>
public sealed record AfterGameCleanSettings
{
    // ---- 全屏退出后延迟多久复查（分钟）----

    /// <summary>默认延迟 10 分钟（用户裁决）。</summary>
    public const int DefaultDelayMinutes = 10;

    /// <summary>下限 1 分钟：0 就等于"退出即清"，正是用户否掉的方案。</summary>
    public const int MinDelayMinutes = 1;

    /// <summary>上限 120 分钟：再长就等于没这条路径了。</summary>
    public const int MaxDelayMinutes = 120;

    // ---- 距上次清理至少多少分钟（分钟）----

    /// <summary>默认最小间隔 30 分钟（用户裁决；任务书里旧稿的"5 分钟"已作废）。</summary>
    public const int DefaultMinIntervalMinutes = 30;

    /// <summary>下限 10 分钟：与固定的冷却期同量级，不允许调到"刚清完又清"。</summary>
    public const int MinMinIntervalMinutes = 10;

    /// <summary>上限 24 小时。</summary>
    public const int MaxMinIntervalMinutes = 24 * 60;

    /// <summary>全屏退出后延迟多少分钟才复查，默认 10，范围 1–120。</summary>
    public int DelayMinutes { get; init; } = DefaultDelayMinutes;

    /// <summary>距上次**真实**清理至少多少分钟才允许这次清理，默认 30，范围 10–1440。</summary>
    public int MinIntervalMinutes { get; init; } = DefaultMinIntervalMinutes;

    /// <summary>本轮被钳制的字段与原因，例如 <c>"delayMinutes 0 -&gt; 1"</c>。空表示全部合法。</summary>
    public IReadOnlyList<string> ClampNotes { get; init; } = Array.Empty<string>();

    /// <summary>默认（10 分钟延迟 / 30 分钟最小间隔）。</summary>
    public static AfterGameCleanSettings Default => new();

    /// <summary>把两个数钳进合法区间，并记录被钳的项（静默钳制，不抛异常）。</summary>
    public AfterGameCleanSettings Clamped()
    {
        var notes = new List<string>(2);
        var delay = Clamp(DelayMinutes, MinDelayMinutes, MaxDelayMinutes, nameof(DelayMinutes), notes);
        var interval = Clamp(MinIntervalMinutes, MinMinIntervalMinutes, MaxMinIntervalMinutes, nameof(MinIntervalMinutes), notes);

        return this with
        {
            DelayMinutes = delay,
            MinIntervalMinutes = interval,
            ClampNotes = notes,
        };
    }

    /// <summary>一行回显（CLI / 日志用）：<c>afterGameDelayMinutes=10 afterGameMinIntervalMinutes=30</c>。</summary>
    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "afterGameDelayMinutes={0} afterGameMinIntervalMinutes={1}",
        DelayMinutes,
        MinIntervalMinutes);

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
}
