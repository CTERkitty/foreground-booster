using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>真机探测结果。<see cref="PhysicalCoreCount"/> 是另一条渠道（<c>GetLogicalProcessorInformationEx</c>）
/// 给出的物理核数，只作交叉校验用（分组结果自带 CoreIndex，更直接）。</summary>
public sealed record CpuSetProbeResult(
    bool Ok,
    IReadOnlyList<CpuSetInfo> Sets,
    int PhysicalCoreCount,
    int Win32Error,
    string? Failure)
{
    public static CpuSetProbeResult Failed(string failure, int win32Error = 0) =>
        new(false, Array.Empty<CpuSetInfo>(), 0, win32Error, failure);
}

/// <summary>
/// 读 <c>GetSystemCpuSetInformation</c>（Windows 10 2004+ 的官方渠道），拿到每个逻辑处理器的
/// <c>Group</c> / <c>LogicalProcessorIndex</c> / <c>CoreIndex</c> / <c>EfficiencyClass</c>。
///
/// <para>
/// <b>为什么这段 P/Invoke 在 Core 而不是 App</b>：它是纯只读的系统查询，没有 UI 依赖；
/// 放在这里测试程序集才能**用项目自己的代码**断言真机分组（"本机是 6 P 核 + 4 E 核"这类
/// 事实必须由产品代码本身给出，而不是靠一段临时的探测脚本）。App 侧
/// <c>CpuTopology</c> 只负责把这些数字写成人话。
/// </para>
///
/// <para>
/// 全程只读：只调 <c>GetSystemCpuSetInformation</c> 与 <c>GetLogicalProcessorInformationEx</c>，
/// 不打开任何进程句柄、不写任何东西。任何失败都降级成 <see cref="CpuSetProbeResult.Failure"/>。
/// </para>
/// </summary>
public static class CpuSetProbe
{
    private const uint CpuSetInformationType = 0; // CpuSetInformation
    private const int RelationProcessorCore = 0; // LOGICAL_PROCESSOR_RELATIONSHIP.RelationProcessorCore

    // SYSTEM_CPU_SET_INFORMATION 第 i 项的固定偏移（x64 与 x86 都对齐到 4 字节）：
    // 0 Size / 4 Type / 8 Id / 12 Group / 14 LogicalProcessorIndex / 15 CoreIndex
    // / 16 LastLevelCacheIndex / 17 NumaNodeIndex / 18 EfficiencyClass
    private const int OffsetSize = 0;
    private const int OffsetType = 4;
    private const int OffsetGroup = 12;
    private const int OffsetLogicalIndex = 14;
    private const int OffsetCoreIndex = 15;
    private const int OffsetEfficiency = 18;

    /// <summary>ERROR_INSUFFICIENT_BUFFER：缓冲区小了，<c>returnedLength</c> 是新的尺寸。</summary>
    private const int ErrorInsufficientBuffer = 122;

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

    /// <summary>读本机全部逻辑处理器条目；失败时 <c>Ok</c> = false 且 <c>Failure</c> 有原因。</summary>
    public static CpuSetProbeResult Read()
    {
        var length = (uint)Math.Max(4096, Environment.ProcessorCount * 64);

        for (var attempt = 0; attempt < 2; attempt++)
        {
            var buffer = Marshal.AllocHGlobal((int)length);
            try
            {
                if (!GetSystemCpuSetInformation(buffer, length, out var returned, IntPtr.Zero, 0))
                {
                    var error = Marshal.GetLastWin32Error();
                    if (error == ErrorInsufficientBuffer && returned > length)
                    {
                        length = returned;
                        continue;
                    }

                    return CpuSetProbeResult.Failed("GetSystemCpuSetInformation Win32Error=" + error, error);
                }

                var entries = new List<CpuSetInfo>();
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
                        entries.Add(new CpuSetInfo(
                            Group: unchecked((ushort)Marshal.ReadInt16(buffer, offset + OffsetGroup)),
                            LogicalIndex: Marshal.ReadByte(buffer, offset + OffsetLogicalIndex),
                            CoreIndex: Marshal.ReadByte(buffer, offset + OffsetCoreIndex),
                            EfficiencyClass: Marshal.ReadByte(buffer, offset + OffsetEfficiency)));
                    }

                    offset += size;
                }

                if (entries.Count == 0)
                {
                    return CpuSetProbeResult.Failed("系统没有返回 CPU Set 信息");
                }

                return new CpuSetProbeResult(true, entries, ReadPhysicalCoreCount(), 0, null);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return CpuSetProbeResult.Failed("重试后仍未拿到缓冲区", ErrorInsufficientBuffer);
    }

    /// <summary>
    /// <c>RelationProcessorCore</c> 的条目数 = 物理核数。**只作交叉校验**：
    /// 分组结果里的物理核数由 <c>(Group, CoreIndex)</c> 直接数出来，这个值用来验证"两条独立渠道
    /// 是否一致"。返回 0 = 没读到（不是"零个核"）。
    /// </summary>
    private static int ReadPhysicalCoreCount()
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
}
