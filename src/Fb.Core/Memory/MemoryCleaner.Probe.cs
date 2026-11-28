using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>MemoryCleaner 的工作集读取与结果构造（TryReadWorkingSet / TryQuery / Outcome）。T12 从 MemoryCleaner.cs 逐字搬迁，方法体逐字未改。</summary>
public sealed partial class MemoryCleaner
{
    private static MemoryCleanProcessOutcome Outcome(
        MemoryCleanCandidate candidate,
        long beforeBytes,
        long? afterBytes,
        long? released,
        string result,
        string? reason,
        string? detail) =>
        new(
            candidate.Pid,
            candidate.Name,
            candidate.Path,
            candidate.CreateTimeUtc,
            candidate.CreationFileTime,
            beforeBytes,
            afterBytes,
            released,
            result,
            reason,
            detail);

    // ------------------------------------------------------------------
    // 三、读工作集
    // ------------------------------------------------------------------

    /// <summary>
    /// 读单个进程的工作集字节数。失败**不抛异常**，返回 false 并用
    /// <paramref name="reason"/> 给出 kebab-case 原因（如 <c>access-denied</c>、<c>gone</c>）。
    /// </summary>
    public static bool TryReadWorkingSet(int pid, out long bytes, out string? reason)
    {
        bytes = 0;
        reason = null;

        using var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (handle.IsValid && TryQuery(handle, out bytes, out reason))
        {
            return true;
        }

        var limitedError = Marshal.GetLastWin32Error();

        // 老构建的 psapi 只认 PROCESS_QUERY_INFORMATION，给一次降级尝试（不是重试同一个调用）。
        using var fallback = NativeMethods.OpenProcess(ProcessQueryInformation, false, (uint)pid);
        if (!fallback.IsValid)
        {
            var error = Marshal.GetLastWin32Error();
            reason = MemoryNativeMethods.DescribeWin32(error != 0 ? error : limitedError);
            return false;
        }

        return TryQuery(fallback, out bytes, out reason);
    }

    private static bool TryQuery(SafeProcessHandle handle, out long bytes, out string? reason)
    {
        bytes = 0;
        reason = null;

        var counters = new MemoryNativeMethods.PROCESS_MEMORY_COUNTERS
        {
            cb = MemoryNativeMethods.ProcessMemoryCountersSize,
        };

        if (!MemoryNativeMethods.GetProcessMemoryInfo(
                handle.DangerousGetHandle(),
                ref counters,
                MemoryNativeMethods.ProcessMemoryCountersSize))
        {
            reason = MemoryNativeMethods.DescribeWin32(Marshal.GetLastWin32Error());
            return false;
        }

        bytes = counters.WorkingSetSize.ToUInt64() > long.MaxValue
            ? long.MaxValue
            : (long)counters.WorkingSetSize.ToUInt64();
        return true;
    }
}
