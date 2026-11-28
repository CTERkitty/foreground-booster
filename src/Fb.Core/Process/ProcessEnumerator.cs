using System.Runtime.InteropServices;
using System.Text;

namespace Fb.Core;

/// <summary>
/// Enumerates processes through Toolhelp32 (no WMI, no performance counters) and reads the
/// per-process state needed by the snapshot contract.
/// <para>
/// The creation time from <c>GetProcessTimes</c> is the PID-reuse discriminator (PLAN 4.1):
/// pid + creation FILETIME identifies a process instance, a bare pid does not.
/// </para>
/// <para>
/// Every read failure is classified and recorded in <see cref="ProcessSnapshot.ReadErrors"/>
/// as <c>&lt;field&gt;:&lt;reason&gt;</c>. Nothing is swallowed silently: a null field always
/// has a matching token explaining why (except handleCount, see <see cref="ReadOneCore"/>).
/// </para>
/// </summary>
public static partial class ProcessEnumerator
{
    private const int SnapshotAttempts = 4;
    private const int SnapshotRetryDelayMs = 15;

    /// <summary>Diagnostics from the last Toolhelp32 process pass (surfaced by the CLI).</summary>
    public static int LastToolhelpEntryCount { get; private set; }

    /// <summary>Win32 error from the terminating Process32NextW call (18 = ERROR_NO_MORE_FILES).</summary>
    public static int LastToolhelpLastError { get; private set; }

    /// <summary>Marshal.SizeOf&lt;PROCESSENTRY32W&gt;() actually used as dwSize (must be 568 on x64).</summary>
    public static int LastToolhelpStructSize { get; private set; }

    /// <summary>1-based snapshot attempt that produced the list.</summary>
    public static int LastToolhelpAttempt { get; private set; }

    /// <summary>Device-path cache used to turn \Device\HarddiskVolumeN\foo into C:\foo.</summary>
    private static readonly Lazy<IReadOnlyDictionary<string, string>> DeviceMap =
        new(BuildDeviceMap, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>
    /// Enumerate every process on the machine (including kernel pseudo-processes such as
    /// System / Idle / Registry) and classify each one. Order follows the Toolhelp32 list.
    /// </summary>
    public static IReadOnlyList<ProcessSnapshot> EnumerateAll(bool includeIoPriority = true)
    {
        var entries = ReadToolhelpEntries();
        var sessions = TryGetSessionIds(out var sessionMap) ? sessionMap : null;
        var mainThreads = includeIoPriority ? ReadMainThreadIds() : null;

        var result = new List<ProcessSnapshot>(entries.Count);
        foreach (var entry in entries)
        {
            result.Add(ReadOneCore(
                entry.Pid,
                entry.ParentPid,
                entry.Name,
                sessions,
                mainThreads,
                includeIoPriority,
                out _));
        }

        ProcessClassifier.ClassifyAll(result);
        return result;
    }

    /// <summary>
    /// Read a single process by pid (parentPid is left 0 and the name is derived from the
    /// image path: a single-pid read does not resolve the process tree).
    /// </summary>
    public static ProcessSnapshot ReadOne(int pid, bool includeIoPriority = true)
    {
        var sessions = TryGetSessionIds(out var sessionMap) ? sessionMap : null;
        var mainThreads = includeIoPriority ? ReadMainThreadIds() : null;
        var snapshot = ReadOneCore(pid, parentPid: 0, toolhelpName: string.Empty, sessions, mainThreads, includeIoPriority, out _);
        ProcessClassifier.ClassifyAll(new[] { snapshot });
        return snapshot;
    }

    /// <summary>
    /// Reads pid -> SessionId for every process in one NtQuerySystemInformation call.
    /// This is deliberately independent of OpenProcess: a Medium-IL token gets ACCESS_DENIED
    /// from ProcessIdToSessionId for every session-0 process, which would hide the primary
    /// "system" signal of PLAN 3.4.
    /// </summary>
    public static bool TryGetSessionIds(out Dictionary<int, int> sessionIds)
    {
        sessionIds = new Dictionary<int, int>(320);
        var size = 1 << 20;

        for (var attempt = 0; attempt < 4; attempt++)
        {
            var buffer = Marshal.AllocHGlobal(size);
            try
            {
                var status = NativeMethods.NtQuerySystemInformation(
                    NativeMethods.SystemProcessInformation,
                    buffer,
                    size,
                    out var needed);

                if (status == NativeMethods.STATUS_INFO_LENGTH_MISMATCH)
                {
                    size = needed > size ? needed + 65536 : size * 2;
                    continue;
                }

                if (status != 0)
                {
                    return false;
                }

                var offset = 0;
                while (true)
                {
                    var entry = buffer + offset;
                    var next = Marshal.ReadInt32(entry, 0);
                    var pid = Marshal.ReadIntPtr(entry, SystemProcessPidOffset).ToInt32();
                    var session = Marshal.ReadInt32(entry, SystemProcessSessionIdOffset);
                    if (pid >= 0)
                    {
                        sessionIds[pid] = session;
                    }

                    if (next == 0)
                    {
                        break;
                    }

                    offset += next;
                }

                return sessionIds.Count > 1;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return false;
    }

    // SYSTEM_PROCESS_INFORMATION field offsets (x64 layout, stable since Vista):
    //   NextEntryOffset 0x00, ImageName UNICODE_STRING 0x38, UniqueProcessId 0x50,
    //   InheritedFromUniqueProcessId 0x58, SessionId 0x64.
    private const int SystemProcessPidOffset = 0x50;
    private const int SystemProcessSessionIdOffset = 0x64;

    /// <summary>
    /// Read the creation time of a live process. Returns false with the Win32 error code;
    /// ERROR_INVALID_PARAMETER means the pid does not exist (gone).
    /// </summary>
    public static bool TryGetCreationTimeUtc(int pid, out DateTime createTimeUtc, out long fileTime, out int win32Error)
    {
        createTimeUtc = default;
        fileTime = 0;
        win32Error = 0;

        using var handle = OpenForQuery(pid, out win32Error);
        if (handle is null || !handle.IsValid)
        {
            return false;
        }

        if (!NativeMethods.GetProcessTimes(handle, out var creation, out _, out _, out _))
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        fileTime = creation.ToTicks();
        createTimeUtc = ToUtc(creation);
        return true;
    }

    /// <summary>
    /// The process' main thread as the lowest thread id observed in a thread snapshot.
    /// Windows does not expose a "main thread" query for another process; the lowest tid is
    /// the conventional approximation (Process Hacker does the same) and the only consumer
    /// here is the IO-priority hint, where a wrong pick costs one thread's hint, not safety.
    /// </summary>
    public static bool TryGetMainThreadId(int pid, out int threadId)
    {
        threadId = 0;
        var map = ReadMainThreadIds();
        if (map.TryGetValue(pid, out var tid) && tid != 0)
        {
            threadId = tid;
            return true;
        }

        return false;
    }

    /// <summary>Open a process for the queries below (limited info first, then full query).</summary>
    internal static SafeProcessHandle? OpenForQuery(int pid, out int win32Error)
    {
        win32Error = 0;
        var handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_QUERY_INFORMATION,
            bInheritHandle: false,
            (uint)pid);
        if (handle.IsValid)
        {
            return handle;
        }

        win32Error = Marshal.GetLastWin32Error();
        handle.Dispose();

        // Some protected processes allow PROCESS_QUERY_LIMITED_INFORMATION but not the full
        // PROCESS_QUERY_INFORMATION right; retry with the limited right only.
        handle = NativeMethods.OpenProcess(
            NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION,
            bInheritHandle: false,
            (uint)pid);
        if (handle.IsValid)
        {
            win32Error = 0;
            return handle;
        }

        win32Error = Marshal.GetLastWin32Error();
        handle.Dispose();
        return null;
    }

    /// <summary>FILETIME 鈫?UTC DateTime at 100-ns resolution. Out-of-range values are clamped.</summary>
    internal static DateTime ToUtc(NativeMethods.FILETIME fileTime)
    {
        var ticks = fileTime.ToTicks();
        if (ticks <= 0)
        {
            return DateTime.MinValue;
        }

        try
        {
            return DateTime.FromFileTimeUtc(ticks);
        }
        catch (ArgumentOutOfRangeException)
        {
            return DateTime.MaxValue;
        }
    }

    private static ProcessSnapshot ReadOneCore(
        int pid,
        int parentPid,
        string toolhelpName,
        IReadOnlyDictionary<int, int>? sessions,
        IReadOnlyDictionary<int, int>? mainThreads,
        bool includeIoPriority,
        out int openError)
    {
        var errors = new List<string>();
        openError = 0;

        // Session id: prefer the SystemProcessInformation map (no handle needed), fall back to
        // ProcessIdToSessionId. Session 0 is the primary "system" signal of PLAN 3.4 and most
        // session-0 processes are exactly those a Medium-IL token cannot open.
        var sessionId = -1;
        if (sessions is not null && sessions.TryGetValue(pid, out var mappedSession))
        {
            sessionId = mappedSession;
        }
        else if (NativeMethods.ProcessIdToSessionId((uint)pid, out var session))
        {
            sessionId = (int)session;
        }
        else
        {
            errors.Add($"session:{Describe(Marshal.GetLastWin32Error())}");
        }

        using var handle = OpenForQuery(pid, out openError);
        if (handle is null || !handle.IsValid)
        {
            var reason = openError == NativeMethods.ERROR_INVALID_PARAMETER ? "gone" : Describe(openError);
            errors.Add($"process:{reason}");
            return new ProcessSnapshot
            {
                Pid = pid,
                ParentPid = parentPid,
                Name = NormalizeName(toolhelpName),
                SessionId = sessionId,
                Usable = false,
                ReadErrors = errors,
                PriorityClassName = "Unknown",
            };
        }

        // Creation time: the identity anchor. If this fails the record is unusable.
        long creationFileTime = 0;
        DateTime creationUtc = DateTime.MinValue;
        var usable = true;
        if (NativeMethods.GetProcessTimes(handle, out var creation, out _, out _, out _))
        {
            creationFileTime = creation.ToTicks();
            creationUtc = ToUtc(creation);
        }
        else
        {
            errors.Add($"create-time:{Describe(Marshal.GetLastWin32Error())}");
            usable = false;
        }

        string? path = null;
        if (TryQueryImagePath(handle, out var rawPath, out var pathError))
        {
            path = rawPath;
        }
        else
        {
            errors.Add($"path:{pathError}");
        }

        var name = NormalizeName(toolhelpName);
        if (name.Length == 0 && !string.IsNullOrEmpty(path))
        {
            name = NormalizeName(Path.GetFileName(path));
        }

        uint priorityClass = 0;
        if (NativeMethods.GetPriorityClass(handle) is var pc && pc != 0)
        {
            priorityClass = pc;
        }
        else
        {
            errors.Add($"priority-class:{Describe(Marshal.GetLastWin32Error())}");
        }

        PowerThrottlingState? power = null;
        var powerState = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
        {
            Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
        };
        if (NativeMethods.GetProcessInformation(
                handle,
                NativeMethods.ProcessPowerThrottling,
                ref powerState,
                (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>()))
        {
            power = new PowerThrottlingState
            {
                StateMask = powerState.StateMask,
                // The kernel only reports StateMask/ControlMask; the "executionSpeed" of the
                // PLAN contract is derived: throttled => low speed (1), not throttled => full (0).
                ExecutionSpeed = (powerState.StateMask & NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0 ? 1u : 0u,
                ControlMask = powerState.ControlMask,
            };
        }
        else
        {
            errors.Add($"power-throttling:{Describe(Marshal.GetLastWin32Error())}");
        }

        uint? memoryPriority = null;
        uint memoryPriorityValue = 0;
        if (NativeMethods.GetProcessInformation(
                handle,
                NativeMethods.ProcessMemoryPriority,
                ref memoryPriorityValue,
                sizeof(uint)))
        {
            memoryPriority = memoryPriorityValue;
        }
        else
        {
            errors.Add($"memory-priority:{Describe(Marshal.GetLastWin32Error())}");
        }

        uint? ioPriority = null;
        if (includeIoPriority)
        {
            if (TryReadIoPriority(pid, mainThreads, out var ioValue, out var ioError))
            {
                ioPriority = ioValue;
            }
            else if (ioError != "no-thread")
            {
                errors.Add($"io-priority:{ioError}");
            }
        }

        uint? handleCount = null;
        if (NativeMethods.GetProcessHandleCount(handle, out var hc))
        {
            handleCount = hc;
        }
        else
        {
            errors.Add($"handle-count:{Describe(Marshal.GetLastWin32Error())}");
        }

        bool? isCritical = null;
        if (NativeMethods.IsProcessCritical(handle, out var critical))
        {
            isCritical = critical;
        }
        else
        {
            errors.Add($"critical:{Describe(Marshal.GetLastWin32Error())}");
        }

        return new ProcessSnapshot
        {
            Pid = pid,
            ParentPid = parentPid,
            Name = name,
            Path = path,
            SessionId = sessionId,
            CreateTimeUtc = creationUtc,
            CreationFileTime = creationFileTime,
            PriorityClass = priorityClass,
            PriorityClassName = ProcessSnapshot.DescribePriorityClass(priorityClass),
            PowerThrottling = power,
            MemoryPriority = memoryPriority,
            IoPriority = ioPriority,
            HandleCount = handleCount,
            IsCritical = isCritical,
            Usable = usable,
            ReadErrors = errors,
        };
    }

    /// <summary>
    /// IO priority of the process' main thread via NtQueryInformationThread(ThreadIoPriority = 22).
    /// The documented Win32 GetThreadInformation does NOT accept this class on 10.0.26100
    /// (returns ERROR_INVALID_PARAMETER), so ntdll is the primary path and the wrapper is kept
    /// only as a fallback for builds where the class numbering differs.
    /// </summary>
    internal static bool TryReadIoPriority(
        int pid,
        IReadOnlyDictionary<int, int>? mainThreads,
        out uint ioPriority,
        out string error)
    {
        ioPriority = 0;
        error = string.Empty;

        var threads = mainThreads ?? ReadMainThreadIds();
        if (!threads.TryGetValue(pid, out var tid) || tid == 0)
        {
            error = "no-thread";
            return false;
        }

        using var thread = OpenThreadForQuery(tid, out var openError);
        if (thread is null || !thread.IsValid)
        {
            error = Describe(openError);
            return false;
        }

        uint value = 0;
        var status = NativeMethods.NtQueryInformationThread(
            thread.DangerousGetHandle(),
            NativeMethods.ThreadIoPriority,
            ref value,
            sizeof(uint),
            out _);
        if (status == 0)
        {
            ioPriority = value;
            return true;
        }

        uint viaWin32 = 0;
        if (NativeMethods.GetThreadInformation(thread, NativeMethods.ThreadIoPriority, ref viaWin32, sizeof(uint)))
        {
            ioPriority = viaWin32;
            return true;
        }

        var lastError = Marshal.GetLastWin32Error();
        if (IsStatus(status, 0xC0000022) || lastError == NativeMethods.ERROR_ACCESS_DENIED)
        {
            error = "access-denied";
        }
        else if (IsStatus(status, 0xC0000003) || lastError == NativeMethods.ERROR_INVALID_PARAMETER)
        {
            error = "not-supported";
        }
        else if (status != 0)
        {
            error = $"ntstatus-0x{status:X8}";
        }
        else
        {
            error = Describe(lastError);
        }

        return false;
    }


}
