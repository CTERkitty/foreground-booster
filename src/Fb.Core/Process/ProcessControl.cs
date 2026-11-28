using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>
/// Win32 implementation of <see cref="IProcessControl"/>. All writes are performed through a
/// freshly opened handle so a recycled pid can never be hit:
/// <list type="number">
///   <item>open with the rights the field needs plus PROCESS_QUERY_LIMITED_INFORMATION,</item>
///   <item>compare the creation FILETIME with <see cref="ProcessTarget.CreationFileTime"/>,</item>
///   <item>only then touch the property.</item>
/// </list>
/// Nothing throws for a Win32 failure: every problem is returned as a
/// <see cref="ProcessControlError"/> token so T3/T4 can persist <c>skipped:&lt;reason&gt;</c>.
/// </summary>
public sealed partial class ProcessControl : IProcessControl
{
    /// <summary>Stateless singleton (no fields): safe to share between UI, policy and restorer.</summary>
    public static readonly ProcessControl Default = new();

    public bool VerifyIdentity(ProcessTarget target, out ProcessControlError error)
    {
        error = ProcessControlError.None;
        using var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)target.Pid);
        if (!handle.IsValid)
        {
            error = MapOpenError(Marshal.GetLastWin32Error());
            return false;
        }

        return ValidateIdentity(handle, target, out error, out _);
    }

    public SnapshotReadResult ReadSnapshot(ProcessTarget target)
    {
        var snapshot = ProcessEnumerator.ReadOne(target.Pid);
        if (!snapshot.Usable)
        {
            var reason = snapshot.ReadErrors.FirstOrDefault()
                         ?? "process:unknown";
            return SnapshotReadResult.Failure(
                reason.EndsWith("gone", StringComparison.Ordinal) ? ProcessControlError.Gone : ProcessControlError.Unknown,
                0,
                string.Join(";", snapshot.ReadErrors));
        }

        if (target.HasIdentity && snapshot.CreationFileTime != target.CreationFileTime)
        {
            return SnapshotReadResult.Failure(
                ProcessControlError.Gone,
                0,
                $"pid-reused: expected creation {target.CreationFileTime}, found {snapshot.CreationFileTime}");
        }

        return SnapshotReadResult.Success(snapshot);
    }

    public FieldReadResult Read(ProcessTarget target, ProcessField field)
    {
        switch (field)
        {
            case ProcessField.PriorityClass:
                return ReadPriorityClass(target);

            case ProcessField.PowerThrottling:
                return ReadPowerThrottling(target);

            case ProcessField.MemoryPriority:
                return ReadMemoryPriority(target);

            case ProcessField.IoPriority:
                return ReadIoPriority(target);

            case ProcessField.AffinityMask:
                // PLAN 3.1: affinity is deliberately never changed in v1; reading it is not
                // needed by any consumer, so the field reports not-supported instead of a
                // half-implemented value.
                return FieldReadResult.Failure(field, ProcessControlError.NotSupported, 0, "affinity-mask-not-used-in-v1");

            case ProcessField.WorkingSetTrimmed:
                return FieldReadResult.Failure(field, ProcessControlError.NotSupported, 0, "write-only-pseudo-field");

            default:
                return FieldReadResult.Failure(field, ProcessControlError.InvalidArgument, 0, "unknown-field");
        }
    }

    public FieldApplyResult Apply(ProcessTarget target, ProcessField field, FieldValue value)
    {
        if (value.Field != field)
        {
            return FieldApplyResult.Failure(field, value, ProcessControlError.InvalidArgument, 0, "field-value-mismatch");
        }

        switch (field)
        {
            case ProcessField.PriorityClass:
                return ApplyPriorityClass(target, value);

            case ProcessField.PowerThrottling:
                return ApplyPowerThrottling(target, value);

            case ProcessField.MemoryPriority:
                return ApplyMemoryPriority(target, value);

            case ProcessField.IoPriority:
                return ApplyIoPriority(target, value);

            case ProcessField.AffinityMask:
                return FieldApplyResult.Failure(field, value, ProcessControlError.NotSupported, 0, "affinity-mask-forbidden-in-v1");

            case ProcessField.WorkingSetTrimmed:
                // Deliberately not a FieldValue write: use TrimWorkingSet so the caller cannot
                // mistake an irreversible trim for a restorable field change.
                return FieldApplyResult.Failure(field, value, ProcessControlError.NotSupported, 0, "use-TrimWorkingSet");

            default:
                return FieldApplyResult.Failure(field, value, ProcessControlError.InvalidArgument, 0, "unknown-field");
        }
    }

    public FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue before) =>
        RestoreCore(target, field, before, expectedCurrent: null);

    public FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue before, FieldValue expectedCurrent) =>
        RestoreCore(target, field, before, expectedCurrent);

    public WorkingSetTrimResult TrimWorkingSet(ProcessTarget target)
    {
        var handle = NativeMethods.OpenProcess(NativeMethods.TrimWorkingSetAccess, false, (uint)target.Pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            handle.Dispose();
            return WorkingSetTrimResult.Failure(MapOpenError(err), err, "open-process");
        }

        using (handle)
        {
            if (!ValidateIdentity(handle, target, out var identityError, out var identityWin32))
            {
                return WorkingSetTrimResult.Failure(identityError, identityWin32, "identity");
            }

            var minusOne = new UIntPtr(unchecked((nuint)(nint)(-1)));
            // min == max == (SIZE_T)-1 is the documented "trim as much as possible" form
            // (same effect as EmptyWorkingSet). flags = 0 first; SIZE_QUOTA_EXCEEDED is the
            // documented flag for this form and is retried if a build insists on a flag.
            if (NativeMethods.SetProcessWorkingSetSizeEx(handle, minusOne, minusOne, 0))
            {
                return WorkingSetTrimResult.Success();
            }

            var firstError = Marshal.GetLastWin32Error();
            if (NativeMethods.SetProcessWorkingSetSizeEx(handle, minusOne, minusOne, NativeMethods.SIZE_QUOTA_EXCEEDED))
            {
                return WorkingSetTrimResult.Success();
            }

            var secondError = Marshal.GetLastWin32Error();
            return WorkingSetTrimResult.Failure(
                MapFieldError(secondError is 0 ? firstError : secondError),
                secondError is 0 ? firstError : secondError,
                "set-process-working-set-size-ex");
        }
    }

    private FieldRestoreResult RestoreCore(ProcessTarget target, ProcessField field, FieldValue before, FieldValue? expectedCurrent)
    {
        if (before.Field != field)
        {
            return FieldRestoreResult.Failure(field, before, ProcessControlError.InvalidArgument, 0, "field-value-mismatch");
        }

        if (expectedCurrent is { } expected)
        {
            var current = Read(target, field);
            if (!current.Ok)
            {
                return FieldRestoreResult.Failure(field, before, current.Error, current.Win32Error, current.Detail);
            }

            if (current.Value != expected)
            {
                return FieldRestoreResult.Failure(
                    field,
                    before,
                    ProcessControlError.ChangedByOthers,
                    0,
                    $"current {current.Value} != expected {expected}");
            }
        }

        var applied = Apply(target, field, before);
        return applied.Ok
            ? FieldRestoreResult.Success(field, before)
            : FieldRestoreResult.Failure(field, before, applied.Error, applied.Win32Error, applied.Detail);
    }

    // ------------------------------------------------------------------
    // Field implementations
    // ------------------------------------------------------------------


    private static FieldApplyResult ApplyPriorityClass(ProcessTarget target, FieldValue value)
    {
        // PLAN 3.1: REALTIME is a hard forbidden target class (it starves audio/input threads).
        // Restore() bypasses Apply's validation path? No: Restore calls Apply, so a recorded
        // before value of REALTIME could not be written back. That cannot happen in practice,
        // because this app never writes REALTIME, so no such "before" is ever recorded by us.
        if (value.PriorityClass == NativeMethods.REALTIME_PRIORITY_CLASS)
        {
            return FieldApplyResult.Failure(
                ProcessField.PriorityClass,
                value,
                ProcessControlError.InvalidArgument,
                0,
                "realtime-priority-class-forbidden");
        }

        using var handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            (uint)target.Pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldApplyResult.Failure(ProcessField.PriorityClass, value, MapOpenError(err), err, "open-process");
        }

        if (!ValidateIdentity(handle, target, out var identityError, out var identityWin32))
        {
            return FieldApplyResult.Failure(ProcessField.PriorityClass, value, identityError, identityWin32, "identity");
        }

        FieldValue? before = null;
        var beforeClass = NativeMethods.GetPriorityClass(handle);
        if (beforeClass != 0)
        {
            before = FieldValue.FromPriorityClass(beforeClass);
        }

        if (!NativeMethods.SetPriorityClass(handle, value.PriorityClass))
        {
            var err = Marshal.GetLastWin32Error();
            return FieldApplyResult.Failure(ProcessField.PriorityClass, value, MapFieldError(err), err, "set-priority-class");
        }

        return FieldApplyResult.Success(ProcessField.PriorityClass, before, value);
    }

    private static FieldApplyResult ApplyPowerThrottling(ProcessTarget target, FieldValue value)
    {
        using var handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            (uint)target.Pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldApplyResult.Failure(ProcessField.PowerThrottling, value, MapOpenError(err), err, "open-process");
        }

        if (!ValidateIdentity(handle, target, out var identityError, out var identityWin32))
        {
            return FieldApplyResult.Failure(ProcessField.PowerThrottling, value, identityError, identityWin32, "identity");
        }

        FieldValue? before = null;
        var beforeState = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
        };
        if (NativeMethods.GetProcessInformation(
                handle,
                NativeMethods.ProcessPowerThrottling,
                ref beforeState,
                (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>()))
        {
            var throttled = (beforeState.StateMask & NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0 ? 1u : 0u;
            before = FieldValue.FromPowerThrottling(beforeState.StateMask, throttled);
        }

        // StateMask is authoritative; ExecutionSpeed is the PLAN-level view of bit 0. Either
        // "stateMask bit set" or "executionSpeed != 0" means throttled.
        var wantThrottle = value.ThrottlingStateMask != 0 || value.ThrottlingExecutionSpeed != 0;
        var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = wantThrottle ? NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED : 0u,
        };

        if (!NativeMethods.SetProcessInformation(
                handle,
                NativeMethods.ProcessPowerThrottling,
                ref state,
                (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>()))
        {
            var err = Marshal.GetLastWin32Error();
            var unsupported = err == NativeMethods.ERROR_INVALID_PARAMETER;
            return FieldApplyResult.Failure(
                ProcessField.PowerThrottling,
                value,
                unsupported ? ProcessControlError.NotSupported : MapFieldError(err),
                err,
                "set-process-information:process-power-throttling");
        }

        return FieldApplyResult.Success(
            ProcessField.PowerThrottling,
            before,
            FieldValue.FromPowerThrottling(state.StateMask, wantThrottle ? 1u : 0u));
    }

    private static FieldApplyResult ApplyMemoryPriority(ProcessTarget target, FieldValue value)
    {
        if (value.MemoryPriority is < NativeMethods.MEMORY_PRIORITY_VERY_LOW or > NativeMethods.MEMORY_PRIORITY_NORMAL)
        {
            return FieldApplyResult.Failure(
                ProcessField.MemoryPriority,
                value,
                ProcessControlError.InvalidArgument,
                0,
                "memory-priority-out-of-range-1..5");
        }

        using var handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_SET_INFORMATION | NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            false,
            (uint)target.Pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return FieldApplyResult.Failure(ProcessField.MemoryPriority, value, MapOpenError(err), err, "open-process");
        }

        if (!ValidateIdentity(handle, target, out var identityError, out var identityWin32))
        {
            return FieldApplyResult.Failure(ProcessField.MemoryPriority, value, identityError, identityWin32, "identity");
        }

        FieldValue? before = null;
        uint beforePriority = 0;
        if (NativeMethods.GetProcessInformation(handle, NativeMethods.ProcessMemoryPriority, ref beforePriority, sizeof(uint)))
        {
            before = FieldValue.FromMemoryPriority(beforePriority);
        }

        var newPriority = value.MemoryPriority;
        if (!NativeMethods.SetProcessInformation(handle, NativeMethods.ProcessMemoryPriority, ref newPriority, sizeof(uint)))
        {
            var err = Marshal.GetLastWin32Error();
            var unsupported = err == NativeMethods.ERROR_INVALID_PARAMETER;
            return FieldApplyResult.Failure(
                ProcessField.MemoryPriority,
                value,
                unsupported ? ProcessControlError.NotSupported : MapFieldError(err),
                err,
                "set-process-information:process-memory-priority");
        }

        return FieldApplyResult.Success(ProcessField.MemoryPriority, before, value);
    }


    private static bool ValidateIdentity(SafeProcessHandle handle, ProcessTarget target, out ProcessControlError error, out int win32Error)
    {
        error = ProcessControlError.None;
        win32Error = 0;

        if (!target.HasIdentity)
        {
            return true;
        }

        if (!NativeMethods.GetProcessTimes(handle, out var creation, out _, out _, out _))
        {
            win32Error = Marshal.GetLastWin32Error();
            error = MapFieldError(win32Error);
            return false;
        }

        if (creation.ToTicks() != target.CreationFileTime)
        {
            error = ProcessControlError.Gone;
            return false;
        }

        return true;
    }

    private static ProcessControlError MapOpenError(int win32Error) => win32Error switch
    {
        NativeMethods.ERROR_ACCESS_DENIED => ProcessControlError.AccessDenied,
        NativeMethods.ERROR_INVALID_PARAMETER => ProcessControlError.Gone,
        NativeMethods.ERROR_INVALID_HANDLE => ProcessControlError.Gone,
        _ => ProcessControlError.Unknown,
    };

    private static ProcessControlError MapFieldError(int win32Error) => win32Error switch
    {
        NativeMethods.ERROR_ACCESS_DENIED => ProcessControlError.AccessDenied,
        NativeMethods.ERROR_INVALID_PARAMETER => ProcessControlError.InvalidArgument,
        NativeMethods.ERROR_INVALID_HANDLE => ProcessControlError.Gone,
        NativeMethods.ERROR_PARTIAL_COPY => ProcessControlError.AccessDenied,
        _ => ProcessControlError.Unknown,
    };
}
