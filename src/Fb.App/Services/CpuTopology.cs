using Fb.Core;

namespace Fb.App.Services;

/// <summary>
/// CPU 拓扑（P/E 核）的面板视图：把 <see cref="CpuSetProbe"/> 读到的真机数据写成人话。
///
/// <para>
/// 探测本身（<c>GetSystemCpuSetInformation</c> / <c>GetLogicalProcessorInformationEx</c>）与
/// 物理核分组（<see cref="CpuCoreLayout.Group"/>）都在 Fb.Core，这里只做三件事：
/// 组装 Summary/Detail、决定"未知拓扑"的文案、把分组结果（<see cref="CpuTopologyResult.Layout"/>）
/// 交给面板的核心选择器。任何失败都降级成"未知拓扑"，不抛到 UI。
/// </para>
///
/// <para>
/// 用 <c>EfficiencyClass</c> 而不是老式 affinity 掩码去区分 P/E：后者在超线程 / 混合架构上会错。
/// 本机 i5-12600KF 实测 P=1、E=0（**比较的是相对大小，不写死具体数值** —— 别的机器可以是 2/1）。
/// </para>
/// </summary>
public sealed record CpuTopologyResult(
    bool Ok,
    string Summary,
    IReadOnlyList<int> PCoreLogical,
    IReadOnlyList<int> ECoreLogical,
    string? Detail)
{
    /// <summary>
    /// 物理核分组（逻辑处理器 → 物理核），面板的核心选择器用它。
    ///
    /// <para>
    /// <b>不要拿它当 <see cref="Ok"/> 用。</b>两者语义不同：<see cref="Ok"/> = false 说的是
    /// "本机分不出 P/E"（非混合架构），而那种机器上"哪些逻辑处理器属于同一颗物理核"仍然是
    /// 已知的（CoreIndex 一直有值）—— 面板照样能让人挑核心，只是"只选性能核 / 只选能效核"
    /// 退化成"全选 / 空选"而已。
    /// </para>
    /// </summary>
    public CpuCoreLayout Layout { get; init; } = CpuCoreLayout.Unknown("未分组");

    public static CpuTopologyResult Unknown(string detail) =>
        new(false, "未知拓扑", Array.Empty<int>(), Array.Empty<int>(), detail);

    public string ShortSummary => Ok
        ? Summary
        : "未知拓扑（" + (Detail ?? "本机未提供 P/E 分类") + "）";
}

public static class CpuTopology
{
    public static CpuTopologyResult Probe()
    {
        var probe = CpuSetProbe.Read();
        if (!probe.Ok)
        {
            return CpuTopologyResult.Unknown(probe.Failure ?? "GetSystemCpuSetInformation 失败");
        }

        var sets = probe.Sets;
        var layout = CpuCoreLayout.Group(sets);

        var classes = sets.Select(s => s.EfficiencyClass).Distinct().OrderBy(x => x).ToArray();
        if (classes.Length <= 1 || classes.All(c => c == 0))
        {
            return new CpuTopologyResult(
                false,
                "未知拓扑",
                Array.Empty<int>(),
                Array.Empty<int>(),
                "本机 CPU 未报告 EfficiencyClass（常见于非混合架构或较旧 CPU），无法区分 P/E 核")
            {
                // 分不出 P/E，但"哪些逻辑处理器属于同一颗物理核"仍然成立 —— 把分组带出去，
                // 面板的核心选择器照样能用（这是 T14 与旧版行为一处有意的区别）。
                Layout = layout,
            };
        }

        var max = classes[^1];
        var min = classes[0];
        var p = sets.Where(s => s.EfficiencyClass == max).Select(s => s.LogicalIndex).OrderBy(x => x).ToArray();
        var e = sets.Where(s => s.EfficiencyClass == min).Select(s => s.LogicalIndex).OrderBy(x => x).ToArray();

        // 核数**直接数**分组结果（一颗物理核一条），不再靠 "p/2 + e == 物理核数" 去猜
        // "P 核带不带 SMT" —— CoreIndex 已经把答案摆在那里了。
        var physical = probe.PhysicalCoreCount;
        var pCores = layout.PerformanceCores.Count;
        var eCores = layout.EfficiencyCores.Count;
        var pThreads = layout.PerformanceCores.Count > 0 && layout.PerformanceCores.All(c => c.HasSmt) ? 2 : 1;

        var summary = Describe("P", pCores, p) + " + " + Describe("E", eCores, e);
        var detail = "来源：GetSystemCpuSetInformation，EfficiencyClass P=" + max + " / E=" + min
                     + "，共 " + sets.Count + " 个逻辑处理器"
                     + (physical > 0 ? "；物理核 " + physical + "（GetLogicalProcessorInformationEx）" : string.Empty)
                     + (pThreads == 2 ? "；P 核每核 2 线程（SMT）" : string.Empty)
                     + "；按 (Group, CoreIndex) 分组：P " + pCores + " 核 / E " + eCores + " 核";

        if (physical > 0 && physical != pCores + eCores)
        {
            // 两条渠道不一致时如实写出来，不隐藏。此时以分组结果为准（它带 CoreIndex，更直接）。
            detail += "（与 GetLogicalProcessorInformationEx 的 " + physical + " 个物理核不一致，以分组为准）";
        }

        if (physical == 0)
        {
            detail += "；未能读到物理核数（GetLogicalProcessorInformationEx），核数只按 CoreIndex 分组计";
        }

        return new CpuTopologyResult(true, summary, p, e, detail) { Layout = layout };
    }

    private static string Describe(string label, int cores, IReadOnlyList<int> logical)
    {
        if (logical.Count == 0)
        {
            return "0 " + label + " 核";
        }

        return cores + " " + label + " 核（逻辑 " + Compact(logical) + "）";
    }

    /// <summary>
    /// 段压缩文本，如 <c>0–11, 16–17</c>。实现在 Fb.Core 的
    /// <see cref="CpuCoreLayout.Compact"/>（那里能被测试直接覆盖，这里只是转发）。
    /// </summary>
    public static string Compact(IReadOnlyList<int> sorted) => CpuCoreLayout.Compact(sorted);
}
