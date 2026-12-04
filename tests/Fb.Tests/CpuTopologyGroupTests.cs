using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// CPU 物理核分组（T14 阶段②）的测试。
///
/// <para>
/// 分组本身是**纯函数**（<see cref="CpuCoreLayout.Group"/>），所以这里大部分用例喂的是合成条目表：
/// 多处理器组、CoreIndex 重复、SMT 线程对、非连续逻辑编号、全 0 能效等级 —— 这些在真机上没法构造。
/// 最后一条用例用**项目自己的探测代码**（<see cref="CpuSetProbe.Read"/>，全程只读）断言本机形状，
/// 这样"本机是 6 P 核 + 4 E 核"这个事实由产品代码本身给出，而不是靠一段临时脚本。
/// </para>
/// </summary>
internal static class CpuTopologyGroupTests
{
    /// <summary>
    /// 本机 i5-12600KF 的真实形状（实测输出见报告）：
    /// <list type="bullet">
    ///   <item>P 核：CoreIndex 0,2,4,6,8,10，每核 2 个逻辑处理器（0/1、2/3…10/11），EfficiencyClass = 1</item>
    ///   <item>E 核：CoreIndex 12,13,14,15，每核 1 个逻辑处理器（12–15），EfficiencyClass = 0</item>
    /// </list>
    /// 注意 P 核的 CoreIndex 是**偶数**（0/2/4…），因此格子标签形如 <c>C08 → 8 9</c>。
    /// </summary>
    private static CpuSetInfo[] LocalShape()
    {
        var sets = new List<CpuSetInfo>();
        for (var core = 0; core < 12; core += 2)
        {
            sets.Add(new CpuSetInfo(Group: 0, LogicalIndex: core, CoreIndex: core, EfficiencyClass: 1));
            sets.Add(new CpuSetInfo(Group: 0, LogicalIndex: core + 1, CoreIndex: core, EfficiencyClass: 1));
        }

        for (var logical = 12; logical < 16; logical++)
        {
            sets.Add(new CpuSetInfo(Group: 0, LogicalIndex: logical, CoreIndex: logical, EfficiencyClass: 0));
        }

        return sets.ToArray();
    }

    // ------------------------------------------------------------------
    // 合成数据分组
    // ------------------------------------------------------------------

    [Test]
    public static void GroupSplitsLogicalProcessorsByCoreIndex()
    {
        var layout = CpuCoreLayout.Group(new[]
        {
            new CpuSetInfo(0, 0, 0, 2), new CpuSetInfo(0, 1, 0, 2),
            new CpuSetInfo(0, 2, 1, 2), new CpuSetInfo(0, 3, 1, 2),
            new CpuSetInfo(0, 4, 2, 1), new CpuSetInfo(0, 5, 3, 1),
        });

        Assert.True(layout.Grouped);
        Assert.True(layout.IsHybrid);
        Assert.Equal(4, layout.Cores.Count, "4 颗物理核");
        Assert.Equal(2, layout.PerformanceCores.Count);
        Assert.Equal(2, layout.EfficiencyCores.Count);

        Assert.Equal(2, layout.Cores[0].ThreadCount);
        Assert.True(layout.Cores[0].HasSmt);
        Assert.Equal("C00", layout.Cores[0].Label);
        Assert.Equal("0 1", layout.Cores[0].ThreadText, "UI 上那一行线程号");
        Assert.Equal("C02", layout.Cores[2].Label);
        Assert.Equal(1, layout.Cores[2].ThreadCount);
        Assert.False(layout.Cores[2].HasSmt, "线程数 1 就是每核单线程");

        Assert.True(layout.IsPerformance(0));
        Assert.True(layout.IsPerformance(1));
        Assert.False(layout.IsPerformance(4));
        Assert.True(layout.IsKnown(5));
        Assert.False(layout.IsKnown(99));

        Assert.Equal(4, layout.PerformanceLogicalProcessors.Count, "两个 P 核各 2 线程");
        Assert.Equal(2, layout.EfficiencyLogicalProcessors.Count, "两个 E 核各 1 线程");
    }

    [Test]
    public static void GroupKeepsProcessorGroupsApart()
    {
        // 两个处理器组里 CoreIndex 都是 0 —— 它们必须是两颗**不同**的物理核。
        // 只用 CoreIndex 分组会把它们认成一个，所以分组键必须是 (Group, CoreIndex)。
        var layout = CpuCoreLayout.Group(new[]
        {
            new CpuSetInfo(Group: 0, LogicalIndex: 0, CoreIndex: 0, EfficiencyClass: 2),
            new CpuSetInfo(Group: 1, LogicalIndex: 64, CoreIndex: 0, EfficiencyClass: 2),
        });

        Assert.Equal(2, layout.Cores.Count, "跨组的同号 CoreIndex 不得合并");
        Assert.Equal(0, layout.Cores[0].Group);
        Assert.Equal(1, layout.Cores[1].Group);
    }

    [Test]
    public static void GroupWithoutEfficiencyClassesStillGroups()
    {
        // 非混合架构（老 CPU）常见形态：EfficiencyClass 全是 0。
        // 分不出 P/E，但**核仍然要分出来** —— 这类机器上"指定程序跑哪几个核"照样该能用。
        var layout = CpuCoreLayout.Group(new[]
        {
            new CpuSetInfo(0, 0, 0, 0), new CpuSetInfo(0, 1, 0, 0),
            new CpuSetInfo(0, 2, 1, 0), new CpuSetInfo(0, 3, 1, 0),
        });

        Assert.True(layout.Grouped, "能分组");
        Assert.False(layout.IsHybrid, "没有 P/E 之分");
        Assert.Equal(2, layout.Cores.Count);
        Assert.Equal(2, layout.PerformanceCores.Count);
        Assert.Equal(0, layout.EfficiencyCores.Count);
        Assert.Equal(4, layout.AllLogicalProcessors.Count);
    }

    [Test]
    public static void GroupOfEmptyInputIsNotGrouped()
    {
        var layout = CpuCoreLayout.Group(Array.Empty<CpuSetInfo>());

        Assert.False(layout.Grouped);
        Assert.Equal(0, layout.Cores.Count);
        Assert.Equal(0, layout.AllLogicalProcessors.Count);
        Assert.Equal(0, layout.QuickSelect(CpuQuickSelect.All).Count, "分不了组时选择器必须给出空集（UI 据此禁用）");
    }

    [Test]
    public static void NormalizeDropsUnknownIndexesAndSorts()
    {
        var layout = CpuCoreLayout.Group(LocalShape());
        var normalized = layout.Normalize(new[] { 5, 0, 5, 99, -1 });

        Assert.Equal(2, normalized.Count, "不存在的索引要被丢掉");
        Assert.Equal(0, normalized[0]);
        Assert.Equal(5, normalized[1]);
    }

    // ------------------------------------------------------------------
    // 五个快捷按钮
    // ------------------------------------------------------------------

    [Test]
    public static void QuickSelectImplementsTheFiveButtons()
    {
        var layout = CpuCoreLayout.Group(LocalShape());

        Assert.Equal(16, layout.AllLogicalProcessors.Count);
        Assert.Equal(16, layout.QuickSelect(CpuQuickSelect.All).Count, "全选");

        var performance = layout.QuickSelect(CpuQuickSelect.PerformanceOnly);
        Assert.Equal(12, performance.Count, "只选性能核：6 个 P 核 × 2 线程");
        Assert.True(performance.All(layout.IsPerformance));

        var efficiency = layout.QuickSelect(CpuQuickSelect.EfficiencyOnly);
        Assert.Equal(4, efficiency.Count, "只选能效核：4 个 E 核 × 1 线程");
        Assert.True(efficiency.All(l => !layout.IsPerformance(l)));

        Assert.Equal(10, layout.QuickSelect(CpuQuickSelect.RemoveSmt).Count, "每核留单线程：10 颗物理核各留一个线程");

        // 每核留单线程作用于"当前选择"：只选了性能核的一对线程 → 去掉其中一个。
        var trimmed = layout.QuickSelect(CpuQuickSelect.RemoveSmt, new[] { 0, 1, 12 });
        Assert.Equal(2, trimmed.Count);
        Assert.Equal(0, trimmed[0]);
        Assert.Equal(12, trimmed[1]);

        // 每核用满线程：只选了逻辑 0 → 把它的兄弟线程 1 补上。
        var completed = layout.QuickSelect(CpuQuickSelect.AddSmt, new[] { 0 });
        Assert.Equal(2, completed.Count);
        Assert.Equal(0, completed[0]);
        Assert.Equal(1, completed[1]);

        // E 核本来就没有第二条线程：补了还是它自己。
        Assert.Equal(1, layout.QuickSelect(CpuQuickSelect.AddSmt, new[] { 12 }).Count);
    }

    [Test]
    public static void CompactProducesRangesAndDashes()
    {
        Assert.Equal("-", CpuCoreLayout.Compact(Array.Empty<int>()));
        Assert.Equal("3", CpuCoreLayout.Compact(new[] { 3 }));
        Assert.Equal("0–11, 16–17", CpuCoreLayout.Compact(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 16, 17 }));
        Assert.Equal("0, 2, 4", CpuCoreLayout.Compact(new[] { 0, 2, 4 }));
    }

    // ------------------------------------------------------------------
    // 本机真机（只读）
    // ------------------------------------------------------------------

    [Test]
    public static void LocalMachineGroupingMatchesProbedTopology()
    {
        var probe = CpuSetProbe.Read();
        Assert.True(probe.Ok, "本机应能读到 CPU Set 信息：" + probe.Failure);

        var layout = CpuCoreLayout.Group(probe.Sets);
        Assert.True(layout.Grouped);
        Assert.Equal(probe.Sets.Count, layout.AllLogicalProcessors.Count, "每个逻辑处理器都应归属某一颗物理核");
        Assert.Equal(probe.PhysicalCoreCount, layout.Cores.Count,
            "分组数应与 GetLogicalProcessorInformationEx 的物理核数一致（两条独立渠道互证）");

        Console.WriteLine("        本机实测：" + DescribeShape(layout));

        // 形状断言只在 16 逻辑处理器的机器上做 —— 换台机器跑测试不该假失败。
        if (Environment.ProcessorCount != 16)
        {
            Console.WriteLine("        (本机逻辑处理器 " + Environment.ProcessorCount
                              + " ≠ 16，跳过 12600KF 形状断言，上面只打印实测值)");
            return;
        }

        Assert.Equal(10, layout.Cores.Count, "10 颗物理核");
        Assert.Equal(6, layout.PerformanceCores.Count, "6 个 P 核");
        Assert.Equal(4, layout.EfficiencyCores.Count, "4 个 E 核");
        Assert.True(layout.IsHybrid, "本机是混合架构");
        Assert.True(layout.PerformanceCores.All(c => c.ThreadCount == 2), "P 核每核 2 线程（SMT）");
        Assert.True(layout.EfficiencyCores.All(c => c.ThreadCount == 1), "E 核每核 1 线程");
        Assert.Equal(12, layout.PerformanceLogicalProcessors.Count);
        Assert.Equal(4, layout.EfficiencyLogicalProcessors.Count);
    }

    private static string DescribeShape(CpuCoreLayout layout) =>
        layout.Cores.Count + " 物理核 / " + layout.AllLogicalProcessors.Count + " 逻辑处理器"
        + "，P " + layout.PerformanceCores.Count + " 核（" + layout.PerformanceLogicalProcessors.Count + " 线程）"
        + " + E " + layout.EfficiencyCores.Count + " 核（" + layout.EfficiencyLogicalProcessors.Count + " 线程）"
        + "；P: " + string.Join(" ", layout.PerformanceCores.Select(c => c.Label + "[" + c.ThreadText + "]"))
        + "；E: " + string.Join(" ", layout.EfficiencyCores.Select(c => c.Label + "[" + c.ThreadText + "]"));
}
