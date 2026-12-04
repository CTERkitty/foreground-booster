using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>ProcessControl 的字段读取（priority class / power throttling / memory priority / IO priority）。T12 从 ProcessControl.cs 逐字搬迁，无逻辑改动。</summary>
public sealed partial class ProcessControl : IProcessControl
{
    private static FieldReadResult ReadPriorityClass(ProcessTarget target)
    {
        using var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)target.Pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldReadResult.Failure(ProcessField.PriorityClass, MapOpenError(err), err, "open-process");
        }

        if (!ValidateIdentity(handle, target, out var identityError, out var identityWin32))
        {
            return FieldReadResult.Failure(ProcessField.PriorityClass, identityError, identityWin32, "identity");
        }

        var priorityClass = NativeMethods.GetPriorityClass(handle);
        if (priorityClass == 0)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldReadResult.Failure(ProcessField.PriorityClass, MapFieldError(err), err, "get-priority-class");
        }

        return FieldReadResult.Success(ProcessField.PriorityClass, FieldValue.FromPriorityClass(priorityClass));
    }

    private static FieldReadResult ReadPowerThrottling(ProcessTarget target)
    {
        using var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)target.Pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldReadResult.Failure(ProcessField.PowerThrottling, MapOpenError(err), err, "open-process");
        }

        if (!ValidateIdentity(handle, target, out var identityError, out var identityWin32))
        {
            return FieldReadResult.Failure(ProcessField.PowerThrottling, identityError, identityWin32, "identity");
        }

        var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
        };
        if (!NativeMethods.GetProcessInformation(
                handle,
                NativeMethods.ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>()))
        {
            var err = Marshal.GetLastWin32Error();
            var unsupported = err == NativeMethods.ERROR_INVALID_PARAMETER;
            return FieldReadResult.Failure(
                ProcessField.PowerThrottling,
                unsupported ? ProcessControlError.NotSupported : MapFieldError(err),
                err,
                "get-process-information:process-power-throttling");
        }

        var throttled = (state.StateMask & NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0 ? 1u : 0u;
        return FieldReadResult.Success(
            ProcessField.PowerThrottling,
            FieldValue.FromPowerThrottling(state.StateMask, throttled));
    }

    private static FieldReadResult ReadMemoryPriority(ProcessTarget target)
    {
        using var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)target.Pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldReadResult.Failure(ProcessField.MemoryPriority, MapOpenError(err), err, "open-process");
        }

        if (!ValidateIdentity(handle, target, out var identityError, out var identityWin32))
        {
            return FieldReadResult.Failure(ProcessField.MemoryPriority, identityError, identityWin32, "identity");
        }

        uint memoryPriority = 0;
        if (!NativeMethods.GetProcessInformation(
                handle,
                NativeMethods.ProcessMemoryPriority,
                ref memoryPriority,
                sizeof(uint)))
        {
            var err = Marshal.GetLastWin32Error();
            var unsupported = err == NativeMethods.ERROR_INVALID_PARAMETER;
            return FieldReadResult.Failure(
                ProcessField.MemoryPriority,
                unsupported ? ProcessControlError.NotSupported : MapFieldError(err),
                err,
                "get-process-information:process-memory-priority");
        }

        return FieldReadResult.Success(ProcessField.MemoryPriority, FieldValue.FromMemoryPriority(memoryPriority));
    }

    private static FieldReadResult ReadIoPriority(ProcessTarget target)
    {
        if (!ProcessEnumerator.TryReadIoPriority(target.Pid, mainThreads: null, out var ioPriority, out var ioError))
        {
            var error = ioError switch
            {
                "no-thread" => ProcessControlError.Gone,
                "not-supported" => ProcessControlError.NotSupported,
                "access-denied" => ProcessControlError.AccessDenied,
                _ => ProcessControlError.Unknown,
            };
            return FieldReadResult.Failure(ProcessField.IoPriority, error, 0, $"thread-io-priority:{ioError}");
        }

        return FieldReadResult.Success(ProcessField.IoPriority, FieldValue.FromIoPriority(ioPriority));
    }

    /// <summary>
    /// 读进程亲和性掩码（「运行核心」的当前值）。
    ///
    /// <para>
    /// 这个读不只为展示：恢复链用它做 <c>expectedCurrent</c> 比对 —— 当前值不等于我们当初写进去的值，
    /// 就说明别人（用户自己、Process Lasso、或程序自己）动过，此时**不覆盖**并记
    /// <c>skipped:changed-by-others</c>。这正是用户那句「如果亲和性已被自定义过就不要碰」
    /// 在**恢复路径**上的落实（应用路径按白名单配置照常应用，见 ActionApplier 的口径说明）。
    /// </para>
    /// </summary>
    private static FieldReadResult ReadAffinityMask(ProcessTarget target)
    {
        using var handle = NativeMethods.OpenProcess(NativeMethods.AffinityReadAccess, false, (uint)target.Pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldReadResult.Failure(ProcessField.AffinityMask, MapOpenError(err), err, "open-process");
        }

        if (!ValidateIdentity(handle, target, out var identityError, out var identityWin32))
        {
            return FieldReadResult.Failure(ProcessField.AffinityMask, identityError, identityWin32, "identity");
        }

        if (!NativeMethods.GetProcessAffinityMask(handle, out var processMask, out _))
        {
            var err = Marshal.GetLastWin32Error();
            var unsupported = err == NativeMethods.ERROR_INVALID_PARAMETER;
            return FieldReadResult.Failure(
                ProcessField.AffinityMask,
                unsupported ? ProcessControlError.NotSupported : MapFieldError(err),
                err,
                "get-process-affinity-mask");
        }

        return FieldReadResult.Success(ProcessField.AffinityMask, FieldValue.FromAffinityMask(processMask.ToUInt64()));
    }
}
