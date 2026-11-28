using System.Runtime.InteropServices;

namespace Fb.App.Services;

/// <summary>
/// CPU 拓扑（P/E 核）只读探测。
///
/// 用 <c>GetSystemCpuSetInformation</c> 读 <c>SYSTEM_CPU_SET_INFORMATION.EfficiencyClass</c>：
/// 这是 Windows 10 2004+ 的官方渠道，Intel 12 代以后会给 P 核更大的 EfficiencyClass 值
/// （E 核 = 1，P 核 = 2）。绝不用老式 affinity 掩码去"猜"——那在超线程/混合架构上会错。
/// 任何失败都降级成"未知拓扑"，不抛到 UI。
/// </summary>
public sealed record CpuTopologyResult(
    bool Ok,
    string Summary,
    IReadOnlyList<int> PCoreLogical,
    IReadOnlyList<int> ECoreLogical,
    string? Detail)
{
    public static CpuTopologyResult Unknown(string detail) =>
        new(false, "未知拓扑", Array.Empty<int>(), Array.Empty<int>(), detail);

    public string ShortSummary => Ok
        ? Summary
        : "未知拓扑（" + (Detail ?? "本机未提供 P/E 分类") + "）";
}

public static class CpuTopology
{
    private const uint CpuSetInformationType = 0; // CpuSetInformation
    private const int RelationProcessorCore = 0; // LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore

    // SYSTEM_CPU_SET_INFORMATION 第 i 项的固定偏移（x64 与 x86 都对齐到 4 字节）：
    // 0 Size / 4 Type / 8 Id / 12 Group / 14 LogicalProcessorIndex / 15 CoreIndex
    // / 16 LastLevelCacheIndex / 17 NumaNodeIndex / 18 EfficiencyClass
    private const int OffsetSize = 0;
    private const int OffsetType = 4;
    private const int OffsetLogicalIndex = 14;
    private const int OffsetEfficiency = 18;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemCpuSetInformation(
        IntPtr information,
        uint bufferLength,
        out uint returnedLength,
        IntPtr process,
        uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetLogicalProcessorInformationEx(
        int relationship,
        IntPtr buffer,
        ref uint returnedLength);

    /// <summary>
    /// 物理核数（<c>RelationProcessorCore</c> 的条目数）。用来把逻辑处理器换算成"核"：
    /// 12 代以后的 Intel 是 P 核带 SMT、E 核不带，所以「12 个 P 逻辑处理器」其实是 6 个 P 核。
    /// 只做算术校验，不猜：只有 <c>p/2 + e == 物理核数</c> 成立时才折半。
    /// </summary>
    private static int CountPhysicalCores()
    {
        var length = 0u;
        GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref length);
        if (length == 0)
        {
            return 0;
        }

        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref length))
            {
                return 0;
            }

            var count = 0;
            var offset = 0;
            while (offset + 8 <= length)
            {
                // SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX: Relationship(4) 然后是 Size(4)。
                var size = Marshal.ReadInt32(buffer, offset + 4);
                if (size < 8)
                {
                    break;
                }

                count++;
                offset += size;
            }

            return count;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public static CpuTopologyResult Probe()
    {
        var sets = ReadCpuSets(out var failure);
        if (sets is null)
        {
            return CpuTopologyResult.Unknown(failure ?? "GetSystemCpuSetInformation 失败");
        }

        if (sets.Count == 0)
        {
            return CpuTopologyResult.Unknown("系统没有返回 CPU Set 信息");
        }

        var classes = sets.Select(s => s.EfficiencyClass).Distinct().OrderBy(x => x).ToArray();
        if (classes.Length <= 1 || classes.All(c => c == 0))
        {
            return new CpuTopologyResult(
                false,
                "未知拓扑",
                Array.Empty<int>(),
                Array.Empty<int>(),
                "本机 CPU 未报告 EfficiencyClass（常见于非混合架构或较旧 CPU），无法区分 P/E 核");
        }

        var max = classes[^1];
        var min = classes[0];
        var p = sets.Where(s => s.EfficiencyClass == max).Select(s => s.LogicalIndex).OrderBy(x => x).ToArray();
        var e = sets.Where(s => s.EfficiencyClass == min).Select(s => s.LogicalIndex).OrderBy(x => x).ToArray();

        // 逻辑编号可能不连续（SMT + 混合架构），用连续段压缩成 "0–11, 16–17"。
        // 核数换算只做算术校验：p/2 + e == 物理核数 成立才认为 P 核带 SMT（12 代以后的 Intel 事实）。
        var physical = CountPhysicalCores();
        var pCores = p.Length;
        var pThreads = 1;
        if (physical > 0 && physical < sets.Count && p.Length % 2 == 0 && p.Length / 2 + e.Length == physical)
        {
            pCores = p.Length / 2;
            pThreads = 2;
        }

        var eCores = physical > 0 && physical >= pCores ? physical - pCores : e.Length;

        var summary = Describe("P", pCores, p) + " + " + Describe("E", eCores, e);
        var detail = "来源：GetSystemCpuSetInformation，EfficiencyClass P=" + max + " / E=" + min
                     + "，共 " + sets.Count + " 个逻辑处理器"
                     + (physical > 0 ? "；物理核 " + physical + "（GetLogicalProcessorInformationEx）" : string.Empty)
                     + (pThreads == 2 ? "；P 核每核 2 线程（SMT）" : string.Empty);

        if (physical == 0)
        {
            detail += "；未能读到物理核数，核数按逻辑处理器计";
        }
        return new CpuTopologyResult(true, summary, p, e, detail);
    }

    private static string Describe(string label, int cores, IReadOnlyList<int> logical)
    {
        if (logical.Count == 0)
        {
            return "0 " + label + " 核";
        }

        return cores + " " + label + " 核（逻辑 " + Compact(logical) + "）";
    }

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

            parts.Add(start == prev ? start.ToString() : start + "–" + prev);
            start = prev = current;
        }

        parts.Add(start == prev ? start.ToString() : start + "–" + prev);
        return string.Join(", ", parts);
    }

    private static List<CpuSetEntry>? ReadCpuSets(out string? failure)
    {
        failure = null;
        var length = (uint)Math.Max(4096, Environment.ProcessorCount * 64);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetSystemCpuSetInformation(buffer, length, out var returned, IntPtr.Zero, 0))
                {
                    var error = Marshal.GetLastWin32Error();
                    // ERROR_INSUFFICIENT_BUFFER = 122：拿到的 returned 是新尺寸，重试一次。
                    if (error == 122 && returned > length)
                    {
                        length = returned;
                        continue;
                    }

                    failure = "Win32Error=" + error;
                    return null;
                }

                var entries = new List<CpuSetEntry>();
                var offset = 0;
                while (offset + 24 <= returned)
                {
                    var size = Marshal.ReadInt32(buffer, offset + OffsetSize);
                    if (size < 24)
                    {
                        break;
                    }

                    var type = Marshal.ReadInt32(buffer, offset + OffsetType);
                    if (type == CpuSetInformationType)
                    {
                        entries.Add(new CpuSetEntry(
                            Marshal.ReadByte(buffer, offset + OffsetLogicalIndex),
                            Marshal.ReadByte(buffer, offset + OffsetEfficiency)));
                    }

                    offset += size;
                }

                return entries;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        failure ??= "重试后仍未拿到缓冲区";
        return null;
    }

    private readonly record struct CpuSetEntry(int LogicalIndex, int EfficiencyClass);
}
