using System.Globalization;

namespace Fb.Core;

// =====================================================================================
//  为什么"物理核分组"是一个不碰 Win32 的纯函数（T14）：
//
//  GetSystemCpuSetInformation 只能在真机上跑，测试机可能是 4 核办公本、也可能是没有
//  P/E 之分的单类 CPU，没法构造"6 P 核 + 4 E 核"的合成场景。把
//  「逻辑处理器条目 → 物理核分组」抽成纯函数之后：
//      · 测试可以喂任意合成的条目表（多 processor group、CoreIndex 重复、SMT 线程对、
//        非连续逻辑编号、单类 CPU、全 0 能效等级），断言分组结果；
//      · App 层的 CpuTopology 只负责把真机数据搬进来，一行判定逻辑都不写。
//
//  CoreIndex 的语义（本机 i5-12600KF 实测，见 docs 报告）：
//      逻辑 0/1 → CoreIndex 0，逻辑 2/3 → CoreIndex 2 …… 即 P 核的 CoreIndex 是偶数，
//      每个 CoreIndex 下挂 2 个逻辑处理器；E 核 CoreIndex 12..15，每个只挂 1 个。
//      结论：**同一个 (processor group, CoreIndex) 下的逻辑处理器 = 同一颗物理核的线程**。
//      多组机器上不同 group 的 CoreIndex 会重复，所以分组键必须带上 Group。
// =====================================================================================

/// <summary>
/// 一个逻辑处理器在操作系统里的原始条目，对应 <c>SYSTEM_CPU_SET_INFORMATION</c> 的一项。
/// 纯数据、可合成，用于在没有真机的情况下测试分组逻辑。
/// </summary>
/// <param name="Group">处理器组号（<c>SYSTEM_CPU_SET_INFORMATION.Group</c>）。</param>
/// <param name="LogicalIndex">组内逻辑处理器索引（0 基）。亲和性掩码用的是这**一组**编号。</param>
/// <param name="CoreIndex">该逻辑处理器所属物理核在**组内**的编号。</param>
/// <param name="EfficiencyClass">能效等级；混合架构上性能核与能效核取值不同（本机 P=1、E=0）。</param>
public readonly record struct CpuSetInfo(int Group, int LogicalIndex, int CoreIndex, int EfficiencyClass);

/// <summary>一颗物理核：同一 <c>(Group, CoreIndex)</c> 下的全部逻辑处理器（即它的线程）。</summary>
public sealed record CpuPhysicalCore(
    int Group,
    int CoreIndex,
    int EfficiencyClass,
    bool IsPerformanceCore,
    IReadOnlyList<int> LogicalProcessors)
{
    /// <summary>这颗物理核的线程数（1 = 每核单线程，2 = 每核多线程，即 SMT）。</summary>
    public int ThreadCount => LogicalProcessors.Count;

    /// <summary>是否每核多线程（SMT，线程数 &gt; 1）。</summary>
    public bool HasSmt => LogicalProcessors.Count > 1;

    /// <summary>该核最小（也就是第一个）逻辑处理器索引；空核返回 -1（正常不会出现）。</summary>
    public int FirstLogicalProcessor => LogicalProcessors.Count == 0 ? -1 : LogicalProcessors[0];

    /// <summary>UI 上的核标签：两位编号，如 <c>C08</c>。</summary>
    public string Label => "C" + CoreIndex.ToString("D2", CultureInfo.InvariantCulture);

    /// <summary>UI 上核里那一行线程号，如 <c>8 9</c>；E 核只有一个号，如 <c>12</c>。</summary>
    public string ThreadText => string.Join(" ", LogicalProcessors);

    public override string ToString() => Label + "[" + ThreadText + "]";
}

/// <summary>核心集合的快捷选择方式（对应 UI 上那五个按钮）。</summary>
public enum CpuQuickSelect
{
    /// <summary>全选：本机所有逻辑处理器。</summary>
    All = 0,

    /// <summary>只选性能核：所有性能核（P 核）的全部线程。</summary>
    PerformanceOnly = 1,

    /// <summary>只选能效核：所有能效核（E 核）的全部线程。</summary>
    EfficiencyOnly = 2,

    /// <summary>每核留单线程：每颗物理核只保留一个线程（编号最小的那个）。</summary>
    RemoveSmt = 3,

    /// <summary>每核用满线程：已选中的核，把它的兄弟线程一起补上。</summary>
    AddSmt = 4,
}

/// <summary>
/// CPU 物理核分组结果：逻辑处理器 → 物理核的映射，以及 P/E 分类。
///
/// <para>
/// <b>它和 <c>CpuTopologyResult.Ok</c> 不是同一件事。</b>既有面板上的"未知拓扑"指的是
/// "本机没有 P/E 之分"（无法区分性能核与能效核），而这里的 <see cref="Grouped"/> 指的是
/// "能不能把逻辑处理器归到物理核上"。单类 CPU（没有 E 核的老机器）分不了 P/E，但
/// CoreIndex 照样有值、分组照样成立 —— 那种机器上"指定程序跑哪几个核"仍然应该能用。
/// </para>
/// </summary>
public sealed class CpuCoreLayout
{
    private readonly IReadOnlyList<CpuPhysicalCore> _cores;
    private readonly Dictionary<int, CpuPhysicalCore> _byLogical;

    private CpuCoreLayout(
        bool grouped,
        bool isHybrid,
        int performanceEfficiencyClass,
        int efficiencyEfficiencyClass,
        IReadOnlyList<CpuPhysicalCore> cores,
        string? detail)
    {
        Grouped = grouped;
        IsHybrid = isHybrid;
        PerformanceEfficiencyClass = performanceEfficiencyClass;
        EfficiencyEfficiencyClass = efficiencyEfficiencyClass;
        _cores = cores;
        Detail = detail;

        _byLogical = new Dictionary<int, CpuPhysicalCore>(cores.Sum(c => c.ThreadCount));
        foreach (var core in cores)
        {
            foreach (var logical in core.LogicalProcessors)
            {
                _byLogical[logical] = core;
            }
        }

        var all = new List<int>(_byLogical.Count);
        var performance = new List<int>();
        var efficiency = new List<int>();
        var pCores = new List<CpuPhysicalCore>();
        var eCores = new List<CpuPhysicalCore>();
        foreach (var core in cores)
        {
            (core.IsPerformanceCore ? pCores : eCores).Add(core);
            foreach (var logical in core.LogicalProcessors)
            {
                all.Add(logical);
                (core.IsPerformanceCore ? performance : efficiency).Add(logical);
            }
        }

        all.Sort();
        performance.Sort();
        efficiency.Sort();
        AllLogicalProcessors = all;
        PerformanceLogicalProcessors = performance;
        EfficiencyLogicalProcessors = efficiency;
        PerformanceCores = pCores;
        EfficiencyCores = eCores;
        HasSmt = cores.Any(c => c.HasSmt);
    }

    /// <summary>是否拿到了可用的物理核分组（false = 本机没给出 CPU Set 信息）。</summary>
    public bool Grouped { get; }

    /// <summary>是否存在 P/E 之分（能效等级至少两类且不全是 0）。</summary>
    public bool IsHybrid { get; }

    /// <summary>被当作性能核（P）的能效等级值。非混合架构时与 <see cref="EfficiencyEfficiencyClass"/> 相同。</summary>
    public int PerformanceEfficiencyClass { get; }

    /// <summary>被当作能效核（E）的能效等级值。</summary>
    public int EfficiencyEfficiencyClass { get; }

    /// <summary>按 (Group, CoreIndex) 升序排列的全部物理核。</summary>
    public IReadOnlyList<CpuPhysicalCore> Cores => _cores;

    /// <summary>性能核（P）/ 能效核（E）视图。</summary>
    public IReadOnlyList<CpuPhysicalCore> PerformanceCores { get; }

    public IReadOnlyList<CpuPhysicalCore> EfficiencyCores { get; }

    /// <summary>全部逻辑处理器索引（升序）。</summary>
    public IReadOnlyList<int> AllLogicalProcessors { get; }

    public IReadOnlyList<int> PerformanceLogicalProcessors { get; }

    public IReadOnlyList<int> EfficiencyLogicalProcessors { get; }

    /// <summary>本机是否存在每核多线程（SMT）的物理核。</summary>
    public bool HasSmt { get; }

    /// <summary>分组来源说明，直接进面板的次要文字。</summary>
    public string? Detail { get; }

    /// <summary>拿不到 CPU Set 信息时的占位结果（<see cref="Grouped"/> = false，UI 据此禁用选择器）。</summary>
    public static CpuCoreLayout Unknown(string detail) =>
        new(false, false, 0, 0, Array.Empty<CpuPhysicalCore>(), detail);

    /// <summary>该逻辑处理器是否已知（属于某一颗物理核）。</summary>
    public bool IsKnown(int logicalProcessor) => _byLogical.ContainsKey(logicalProcessor);

    /// <summary>该逻辑处理器是否属于性能核；未知索引返回 false。</summary>
    public bool IsPerformance(int logicalProcessor) =>
        _byLogical.TryGetValue(logicalProcessor, out var core) && core.IsPerformanceCore;

    /// <summary>该逻辑处理器所在的物理核；未知索引返回 null。</summary>
    public CpuPhysicalCore? CoreOf(int logicalProcessor) =>
        _byLogical.TryGetValue(logicalProcessor, out var core) ? core : null;

    /// <summary>把索引集合规范化成"存在、去重、升序"的逻辑处理器列表。</summary>
    public IReadOnlyList<int> Normalize(IEnumerable<int>? logicalProcessors)
    {
        if (logicalProcessors is null)
        {
            return Array.Empty<int>();
        }

        var set = new SortedSet<int>();
        foreach (var logical in logicalProcessors)
        {
            if (_byLogical.ContainsKey(logical))
            {
                set.Add(logical);
            }
        }

        return set.ToArray();
    }

    /// <summary>
    /// 五个快捷按钮的纯实现。
    /// <paramref name="current"/> 对 <see cref="CpuQuickSelect.RemoveSmt"/> /
    /// <see cref="CpuQuickSelect.AddSmt"/> 才是输入（这两个是"改当前选择"），
    /// 其余三个是"重设选择"，忽略它。传 null 表示以"全选"为基底。
    /// </summary>
    public IReadOnlyList<int> QuickSelect(CpuQuickSelect kind, IReadOnlyCollection<int>? current = null)
    {
        if (!Grouped)
        {
            return Array.Empty<int>();
        }

        switch (kind)
        {
            case CpuQuickSelect.All:
                return AllLogicalProcessors;

            case CpuQuickSelect.PerformanceOnly:
                return PerformanceLogicalProcessors;

            case CpuQuickSelect.EfficiencyOnly:
                return EfficiencyLogicalProcessors;

            case CpuQuickSelect.RemoveSmt:
            {
                // 每颗物理核只留一个线程：留编号最小的那个（与"去超线程"的直觉一致，
                // 也因为 P 核的 0/2/4… 是它的主线程编号）。
                var seed = new HashSet<int>(Normalize(current ?? AllLogicalProcessors));
                var kept = new List<int>(_cores.Count);
                foreach (var core in _cores)
                {
                    foreach (var logical in core.LogicalProcessors)
                    {
                        if (seed.Contains(logical))
                        {
                            kept.Add(logical);
                            break;
                        }
                    }
                }

                kept.Sort();
                return kept;
            }

            case CpuQuickSelect.AddSmt:
            {
                // 只要一颗核上还有线程被选中，就把它的兄弟线程一起补上 —— 补完还是超线程。
                var set = new HashSet<int>(Normalize(current ?? AllLogicalProcessors));
                var merged = new List<int>(set);
                foreach (var core in _cores)
                {
                    if (!core.LogicalProcessors.Any(set.Contains))
                    {
                        continue;
                    }

                    foreach (var logical in core.LogicalProcessors)
                    {
                        if (set.Add(logical))
                        {
                            merged.Add(logical);
                        }
                    }
                }

                merged.Sort();
                return merged;
            }

            default:
                return Array.Empty<int>();
        }
    }

    /// <summary>
    /// 逻辑处理器条目表 → 物理核分组。<b>不碰 Win32，可喂合成数据</b>。
    ///
    /// <para>
    /// 分组键是 <c>(Group, CoreIndex)</c> 而不是单独的 CoreIndex：多处理器组的机器上
    /// 每个组都从 CoreIndex 0 开始编号，只用 CoreIndex 会把两个不同物理核认成一个。
    /// </para>
    /// </summary>
    public static CpuCoreLayout Group(IReadOnlyList<CpuSetInfo> sets)
    {
        if (sets is null || sets.Count == 0)
        {
            return Unknown("系统没有返回 CPU Set 信息");
        }

        var classes = sets.Select(s => s.EfficiencyClass).Distinct().OrderBy(x => x).ToArray();

        // "全 0" 表示本机没有报告能效等级（非混合架构，或较旧的构建）。
        // 注意：**它不影响分组** —— CoreIndex 与能效等级无关，那种机器上"指定核心"照样该能用，
        // 只是没有"性能核 / 能效核"这两个按钮的语义（它们会退化成全部 / 空集）。
        var isHybrid = classes.Any(c => c != 0) && classes.Length >= 2;
        var performanceClass = classes[^1];
        var efficiencyClass = isHybrid ? classes[0] : classes[^1];

        var cores = sets
            .GroupBy(s => (s.Group, s.CoreIndex))
            .Select(g =>
            {
                var coreClass = g.Max(x => x.EfficiencyClass);
                var threads = g.Select(x => x.LogicalIndex).Distinct().OrderBy(x => x).ToArray();
                return new CpuPhysicalCore(
                    g.Key.Group,
                    g.Key.CoreIndex,
                    coreClass,
                    coreClass == performanceClass,
                    threads);
            })
            .OrderBy(c => c.Group)
            .ThenBy(c => c.CoreIndex)
            .ToArray();

        var detail = "来源：GetSystemCpuSetInformation，"
                     + cores.Length + " 个物理核 / " + sets.Count + " 个逻辑处理器"
                     + "，能效等级 P=" + performanceClass + " / E=" + efficiencyClass
                     + (isHybrid ? "（混合架构）" : "（本机无 P/E 之分，分组仍可用）")
                     + (cores.Any(c => c.HasSmt) ? "；存在每核多线程（SMT）的核" : string.Empty);

        return new CpuCoreLayout(true, isHybrid, performanceClass, efficiencyClass, cores, detail);
    }

    /// <summary>把升序索引压成 <c>"0–11, 16–17"</c> 这样的连续段文本（既有面板一直用它）。</summary>
    public static string Compact(IReadOnlyList<int> sorted)
    {
        if (sorted.Count == 0)
        {
            return "-";
        }

        var parts = new List<string>();
        var start = sorted[0];
        var prev = sorted[0];

        for (var i = 1; i < sorted.Count; i++)
        {
            var current = sorted[i];
            if (current == prev + 1)
            {
                prev = current;
                continue;
            }

            parts.Add(start == prev ? start.ToString(CultureInfo.InvariantCulture) : start + "–" + prev);
            start = prev = current;
        }

        parts.Add(start == prev ? start.ToString(CultureInfo.InvariantCulture) : start + "–" + prev);
        return string.Join(", ", parts);
    }
}
