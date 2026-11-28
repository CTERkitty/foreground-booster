using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>ProcessControl 的字段写入（priority class / power throttling / memory priority / IO priority）。T12 从 ProcessControl.cs 逐字搬迁，无逻辑改动。</summary>
public sealed partial class ProcessControl : IProcessControl
{
    private static FieldApplyResult ApplyIoPriority(ProcessTarget target, FieldValue value)
    {
        if (value.IoPriority > NativeMethods.IO_PRIORITY_CRITICAL)
        {
            return FieldApplyResult.Failure(
                ProcessField.IoPriority,
                value,
                ProcessControlError.InvalidArgument,
                0,
                "io-priority-out-of-range-0..4");
        }

        if (!ProcessEnumerator.TryGetMainThreadId(target.Pid, out var threadId))
        {
            return FieldApplyResult.Failure(ProcessField.IoPriority, value, ProcessControlError.Gone, 0, "main-thread-not-found");
        }

        // Identity is validated through the process (the thread id could belong to a reused
        // process); a failed process open means gone/denied before we touch the thread.
        if (!ProcessControl.Default.VerifyIdentity(target, out var identityError))
        {
            return FieldApplyResult.Failure(ProcessField.IoPriority, value, identityError, 0, "identity");
        }

        using var thread = NativeMethods.OpenThread(
            NativeMethods.THREAD_SET_INFORMATION | NativeMethods.THREAD_QUERY_LIMITED_INFORMATION,
            false,
            (uint)threadId);
        if (!thread.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldApplyResult.Failure(ProcessField.IoPriority, value, MapOpenError(err), err, "open-thread");
        }

        FieldValue? before = null;
        uint current = 0;
        if (NativeMethods.NtQueryInformationThread(thread.DangerousGetHandle(), NativeMethods.ThreadIoPriority, ref current, sizeof(uint), out _) == 0)
        {
            before = FieldValue.FromIoPriority(current);
        }

        // ntdll first: on 10.0.26100 the Win32 SetThreadInformation rejects ThreadIoPriority
        // with ERROR_INVALID_PARAMETER, while NtSetInformationThread(class 22) succeeds.
        var newPriority = value.IoPriority;
        var status = NativeMethods.NtSetInformationThread(thread.DangerousGetHandle(), NativeMethods.ThreadIoPriority, ref newPriority, sizeof(uint));
        if (status == 0)
        {
            return FieldApplyResult.Success(ProcessField.IoPriority, before, value);
        }

        int? viaWin32 = null;
        if (NativeMethods.SetThreadInformation(thread, NativeMethods.ThreadIoPriority, ref newPriority, sizeof(uint)))
        {
            return FieldApplyResult.Success(ProcessField.IoPriority, before, value);
        }

        viaWin32 = Marshal.GetLastWin32Error();

        const uint statusInvalidInfoClass = 0xC0000003;
        const uint statusInvalidParameter = 0xC000000D;
        const uint statusAccessDenied = 0xC0000022;
        var unsignedStatus = unchecked((uint)status);
        var error = unsignedStatus switch
        {
            statusAccessDenied => ProcessControlError.AccessDenied,
            statusInvalidInfoClass or statusInvalidParameter => ProcessControlError.NotSupported,
            _ when viaWin32 == NativeMethods.ERROR_INVALID_PARAMETER => ProcessControlError.NotSupported,
            _ when viaWin32 == NativeMethods.ERROR_ACCESS_DENIED => ProcessControlError.AccessDenied,
            _ => ProcessControlError.Unknown,
        };

        return FieldApplyResult.Failure(
            ProcessField.IoPriority,
            value,
            error,
            viaWin32.Value,
            $"set-thread-information:thread-io-priority:ntstatus-0x{status:X8}:win32-{viaWin32.Value}");
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------
}
