using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>
/// Hand-written P/Invoke declarations for the Win32 surface used by ForegroundBooster.
/// No third-party interop package is referenced (no Vanara / CsWin32 / PInvoke.NET):
/// every entry point below is declared here, with SetLastError = true so callers can read
/// <see cref="Marshal.GetLastWin32Error"/> immediately after a failure.
///
/// Conventions used throughout this file:
///   * HANDLE-like values are marshalled as <see cref="IntPtr"/> and wrapped in the
///     SafeHandle types from Interop/SafeHandles.cs at the call site.
///   * BOOL is marshalled as <see cref="int"/> (a 4-byte Win32 BOOL, never C# bool:
///     MarshalAs(UnmanagedType.Bool) is avoided to keep the structs blittable).
///   * Structures are [StructLayout(LayoutKind.Sequential)] with explicit field order.
/// </summary>
public static class NativeMethods
{
    // ---------------------------------------------------------------------
    // Priorities and information classes
    // ---------------------------------------------------------------------

    /// <summary>IDLE_PRIORITY_CLASS: threads run only when the system is idle.</summary>
    public const uint IDLE_PRIORITY_CLASS = 0x00000040;

    /// <summary>BELOW_NORMAL_PRIORITY_CLASS: "light" background tier (PLAN 3.2).</summary>
    public const uint BELOW_NORMAL_PRIORITY_CLASS = 0x00004000;

    /// <summary>NORMAL_PRIORITY_CLASS: the process default.</summary>
    public const uint NORMAL_PRIORITY_CLASS = 0x00000020;

    /// <summary>ABOVE_NORMAL_PRIORITY_CLASS.</summary>
    public const uint ABOVE_NORMAL_PRIORITY_CLASS = 0x00008000;

    /// <summary>HIGH_PRIORITY_CLASS: the foreground target class (PLAN 3.1).</summary>
    public const uint HIGH_PRIORITY_CLASS = 0x00000080;

    /// <summary>
    /// REALTIME_PRIORITY_CLASS: deliberately never used. Realtime class starves audio/input
    /// threads (crackling, frozen cursor), so it is a hard forbidden value in this project.
    /// </summary>
    public const uint REALTIME_PRIORITY_CLASS = 0x00000100;

    /// <summary>MEMORY_PRIORITY_* values accepted by ProcessMemoryPriority (1..5).</summary>
    public const uint MEMORY_PRIORITY_VERY_LOW = 1;
    public const uint MEMORY_PRIORITY_LOW = 2;
    public const uint MEMORY_PRIORITY_MEDIUM = 3;
    public const uint MEMORY_PRIORITY_BELOW_NORMAL = 4;
    public const uint MEMORY_PRIORITY_NORMAL = 5;

    /// <summary>IO_PRIORITY_HINT values (0..4), used by ThreadIoPriority.</summary>
    public const uint IO_PRIORITY_VERY_LOW = 0;
    public const uint IO_PRIORITY_LOW = 1;
    public const uint IO_PRIORITY_NORMAL = 2;
    public const uint IO_PRIORITY_HIGH = 3;
    public const uint IO_PRIORITY_CRITICAL = 4;

    /// <summary>
    /// PROCESS_INFORMATION_CLASS.ProcessMemoryPriority.
    /// Verified on this machine: GetProcessInformation(ProcessMemoryPriority) succeeds for
    /// an ordinary user process and returns MEMORY_PRIORITY_NORMAL (5) for a fresh process.
    /// </summary>
    public const int ProcessMemoryPriority = 0;

    /// <summary>
    /// PROCESS_INFORMATION_CLASS.ProcessPowerThrottling (aka EcoQoS).
    /// The documented enum has a gap after ProcessMemoryPriority; the ABI value used by
    /// .NET itself is 4. Verified empirically at runtime (see CapabilityProbe).
    /// </summary>
    public const int ProcessPowerThrottling = 4;

    /// <summary>PROCESS_POWER_THROTTLING_CURRENT_VERSION.</summary>
    public const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;

    /// <summary>PROCESS_POWER_THROTTLING_EXECUTION_SPEED control bit.</summary>
    public const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    /// <summary>
    /// THREADINFOCLASS.ThreadIoPriority = 22 in the ntdll enum (BasicInformation=0 ...
    /// PagePriority=24 ...). Payload is IO_PRIORITY_HINT (a single ULONG).
    /// <para>
    /// Measured on this machine (10.0.26100): the documented Win32 <c>GetThreadInformation</c> /
    /// <c>SetThreadInformation</c> only accept classes 0..3 (MemoryPriority, AbsoluteCpuPriority,
    /// DynamicCodePolicy, PowerThrottling) and reject ThreadIoPriority with
    /// ERROR_INVALID_PARAMETER; the ntdll entry points with class 22 succeed
    /// (query returned 2 = Normal, set 0 = VeryLow, re-query returned 0). So IO priority must go
    /// through NtQuery/NtSetInformationThread with 22, never through the Win32 wrapper.
    /// (An earlier revision used 27, which is ThreadCSwitchMon -> STATUS_INVALID_INFO_CLASS.)
    /// </para>
    /// </summary>
    public const int ThreadIoPriority = 22;

    // ---------------------------------------------------------------------
    // Access rights
    // ---------------------------------------------------------------------

    public const uint PROCESS_TERMINATE = 0x0001;
    public const uint PROCESS_SET_QUOTA = 0x0100;
    public const uint PROCESS_SET_INFORMATION = 0x0200;
    public const uint PROCESS_QUERY_INFORMATION = 0x0400;
    public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    public const uint PROCESS_SUSPEND_RESUME = 0x0800;

    public const uint THREAD_QUERY_INFORMATION = 0x0040;
    public const uint THREAD_SET_INFORMATION = 0x0020;
    public const uint THREAD_QUERY_LIMITED_INFORMATION = 0x0800;

    /// <summary>PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION: working-set trim (PLAN 9.3).</summary>
    public const uint TrimWorkingSetAccess =
        PROCESS_SET_QUOTA | PROCESS_QUERY_LIMITED_INFORMATION;

    /// <summary>
    /// 读亲和性所需权限。文档写的是 <c>PROCESS_QUERY_INFORMATION</c>，而
    /// <c>PROCESS_QUERY_LIMITED_INFORMATION</c> 同样被接受，且能在更多进程上成功
    /// （受保护进程往往只给 LIMITED）。这里用后者，与既有的 <c>ReadPriorityClass</c> 同一口径。
    /// </summary>
    public const uint AffinityReadAccess = PROCESS_QUERY_LIMITED_INFORMATION;

    /// <summary>写亲和性所需权限（<c>SetProcessAffinityMask</c> 需要 PROCESS_SET_INFORMATION）。</summary>
    public const uint AffinityWriteAccess =
        PROCESS_SET_INFORMATION | PROCESS_QUERY_LIMITED_INFORMATION;

    // ---------------------------------------------------------------------
    // Window / foreground constants
    // ---------------------------------------------------------------------

    /// <summary>EVENT_SYSTEM_FOREGROUND: fires when the foreground window changes.</summary>
    public const uint EVENT_SYSTEM_FOREGROUND = 0x0003;

    /// <summary>WINEVENT_OUTOFCONTEXT: the hook runs on our message loop, no DLL injection.</summary>
    public const uint WINEVENT_OUTOFCONTEXT = 0x0000;

    /// <summary>WINEVENT_SKIPOWNPROCESS: do not report our own windows.</summary>
    public const uint WINEVENT_SKIPOWNPROCESS = 0x0002;

    /// <summary>WINEVENT_SKIPOWNTHREAD: do not report our own threads' windows.</summary>
    public const uint WINEVENT_SKIPOWNTHREAD = 0x0001;

    // ---------------------------------------------------------------------
    // Toolhelp32 constants
    // ---------------------------------------------------------------------

    public const uint TH32CS_SNAPPROCESS = 0x00000002;
    public const uint TH32CS_SNAPTHREAD = 0x00000004;

    /// <summary>Win32 ERROR_NO_MORE_FILES: the normal end of a Toolhelp32 enumeration.</summary>
    public const int ERROR_NO_MORE_FILES = 18;

    public const int ERROR_INVALID_PARAMETER = 87;
    public const int ERROR_ACCESS_DENIED = 5;
    public const int ERROR_INVALID_HANDLE = 6;
    public const int ERROR_PARTIAL_COPY = 299;
    public const int ERROR_NOT_ALL_ASSIGNED = 1300;

    /// <summary>MAX_PATH; Toolhelp32 embeds a fixed 260-wchar name buffer.</summary>
    public const int MAX_PATH = 260;

    // ---------------------------------------------------------------------
    // Structures
    // ---------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    public struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;

        /// <summary>Raw 100-ns ticks since 1601-01-01 UTC.</summary>
        public readonly long ToTicks() => ((long)dwHighDateTime << 32) | dwLowDateTime;
    }

    /// <summary>
    /// PROCESS_POWER_THROTTLING_STATE. Version must be 1; ControlMask selects which bits of
    /// StateMask are meaningful (EXECUTION_SPEED = EcoQoS throttling). A process that is not
    /// throttled reports StateMask = 0.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    /// <summary>MEMORY_PRIORITY_INFORMATION (single ULONG 1..5).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MEMORY_PRIORITY_INFORMATION
    {
        public uint MemoryPriority;
    }

    /// <summary>PROCESSENTRY32W. dwSize MUST be initialised to sizeof(PROCESSENTRY32W).</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct PROCESSENTRY32W
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = MAX_PATH)]
        public string szExeFile;
    }

    /// <summary>THREADENTRY32. dwSize MUST be initialised to sizeof(THREADENTRY32).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct THREADENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ThreadID;
        public uint th32OwnerProcessID;
        public int tpBasePri;
        public int tpDeltaPri;
        public uint dwFlags;
    }

    // ---------------------------------------------------------------------
    // Window / hook APIs (user32)
    // ---------------------------------------------------------------------

    /// <summary>
    /// Re-export of the WINEVENTPROC callback. Keep a strong reference for the lifetime of
    /// the hook: if the delegate is collected the native side calls into freed memory.
    /// </summary>
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    public delegate void WinEventDelegate(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime);

    /// <summary>
    /// SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, NULL, cb,
    ///                 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS).
    /// Returns an opaque hook handle (NULL on failure). Call UnhookWinEvent with it.
    /// WINEVENT_OUTOFCONTEXT is mandatory: it delivers the event to our thread's message
    /// queue instead of injecting into the target process.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SetWinEventHook(
        uint eventMin,
        uint eventMax,
        IntPtr hmodWinEventProc,
        WinEventDelegate pfnWinEventProc,
        uint idProcess,
        uint idThread,
        uint dwFlags);

    /// <summary>UnhookWinEvent: releases a hook returned by SetWinEventHook.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool UnhookWinEvent(IntPtr hWinEventHook);

    /// <summary>GetForegroundWindow: NULL when no window has the foreground (locking, UAC...).</summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetForegroundWindow();

    /// <summary>
    /// GetWindowThreadProcessId: returns the owning thread id, writes the process id to
    /// lpdwProcessId. Returns 0 for an invalid window handle.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    // ---------------------------------------------------------------------
    // Process / thread APIs (kernel32)
    // ---------------------------------------------------------------------

    /// <summary>
    /// OpenProcess: NULL on failure; call GetLastError to distinguish ERROR_ACCESS_DENIED
    /// (live but protected) from ERROR_INVALID_PARAMETER (no such pid = gone).
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern SafeProcessHandle OpenProcess(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwProcessId);

    /// <summary>OpenThread: NULL on failure (thread already exited or access denied).</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern SafeThreadHandle OpenThread(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwThreadId);

    /// <summary>CloseHandle: used by all SafeHandle types in this project.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool CloseHandle(IntPtr hObject);

    /// <summary>
    /// GetPriorityClass: returns one of the *_PRIORITY_CLASS constants, or 0 on failure
    /// (ERROR_INVALID_HANDLE for a dead handle, ERROR_ACCESS_DENIED without
    /// PROCESS_QUERY_(LIMITED_)INFORMATION).
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern uint GetPriorityClass(SafeProcessHandle hProcess);

    /// <summary>
    /// SetPriorityClass: needs PROCESS_SET_INFORMATION. Returns FALSE + ERROR_INVALID_PARAMETER
    /// when the requested class is not valid for the process (e.g. REALTIME is refused).
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetPriorityClass(SafeProcessHandle hProcess, uint dwPriorityClass);

    /// <summary>
    /// GetProcessAffinityMask: 读进程的亲和性掩码，并顺带给出**本机可用处理器掩码**。
    ///
    /// <para>
    /// <c>lpSystemAffinityMask</c> 是本进程所属处理器组内当前可用的处理器集合，正是
    /// "这个核能不能被这个进程用"的判据：<c>want &amp; ~systemMask != 0</c> 就说明用户配的核心
    /// 里有本机不存在（或系统屏蔽掉）的索引。T14 用它做**入口侧的越界检查**，而不是自己数核数
    /// —— 数核数会把"被系统保留的核"也算进去，写下去必然失败。
    /// </para>
    ///
    /// <para>
    /// 掩码是 <c>KAFFINITY</c> = <c>ULONG_PTR</c>，**单组最多 64 个逻辑处理器**。
    /// 超过 64 个逻辑处理器的机器需要处理器组 API（<c>SetThreadGroupAffinity</c>），
    /// 本版不做：那种机器上 <c>&gt;= 64</c> 的索引会走"越界"分支被拒成 not-supported，
    /// 而不是悄悄按低 64 位写进去（宁可什么都不做，也不做一半）。
    /// </para>
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessAffinityMask(
        SafeProcessHandle hProcess,
        out UIntPtr lpProcessAffinityMask,
        out UIntPtr lpSystemAffinityMask);

    /// <summary>
    /// SetProcessAffinityMask: 设置进程的亲和性掩码。需要 PROCESS_SET_INFORMATION。
    /// 掩码为 0、或含被系统屏蔽的位时返回 FALSE + ERROR_INVALID_PARAMETER
    /// （调用方在调它之前就应该用 <see cref="GetProcessAffinityMask"/> 的 systemMask 挡掉）。
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessAffinityMask(SafeProcessHandle hProcess, UIntPtr dwProcessAffinityMask);

    /// <summary>
    /// GetProcessInformation: the read counterpart of SetProcessInformation. Used for
    /// ProcessMemoryPriority (0) and ProcessPowerThrottling (4); the buffer size must match
    /// the information class (4 bytes / 12 bytes respectively). Returns FALSE +
    /// ERROR_INVALID_PARAMETER on builds that do not implement the class.
    /// </summary>
    /// <remarks>Overload for ProcessMemoryPriority (payload is a single ULONG).</remarks>
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessInformation")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessInformation(
        SafeProcessHandle hProcess,
        int processInformationClass,
        ref uint processInformation,
        uint processInformationSize);

    /// <remarks>Overload for ProcessPowerThrottling (payload is PROCESS_POWER_THROTTLING_STATE).</remarks>
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "GetProcessInformation")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessInformation(
        SafeProcessHandle hProcess,
        int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        uint processInformationSize);

    /// <summary>
    /// SetProcessInformation: ProcessMemoryPriority expects MEMORY_PRIORITY_INFORMATION
    /// (needs PROCESS_SET_INFORMATION); ProcessPowerThrottling expects
    /// PROCESS_POWER_THROTTLING_STATE with Version = 1. Writing StateMask=EXECUTION_SPEED
    /// turns EcoQoS throttling on, clearing it turns it off.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessInformation")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessInformation(
        SafeProcessHandle hProcess,
        int processInformationClass,
        ref uint processInformation,
        uint processInformationSize);

    /// <remarks>Overload for ProcessPowerThrottling.</remarks>
    [DllImport("kernel32.dll", SetLastError = true, EntryPoint = "SetProcessInformation")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessInformation(
        SafeProcessHandle hProcess,
        int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        uint processInformationSize);

    /// <summary>
    /// GetThreadInformation: read counterpart for ThreadIoPriority (class 27). The payload
    /// is a single ULONG IO_PRIORITY_HINT. Returns FALSE + ERROR_INVALID_PARAMETER when the
    /// class is not accepted by this build (CapabilityProbe reports it as not-supported).
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetThreadInformation(
        SafeThreadHandle hThread,
        int threadInformationClass,
        ref uint threadInformation,
        uint threadInformationSize);

    /// <summary>
    /// SetThreadInformation: same payload as GetThreadInformation. Needs
    /// THREAD_SET_INFORMATION. Only the process' main thread is ever touched (PLAN 3.2),
    /// because per-thread priority edits on arbitrary threads deadlock easily.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetThreadInformation(
        SafeThreadHandle hThread,
        int threadInformationClass,
        ref uint threadInformation,
        uint threadInformationSize);

    /// <summary>
    /// SetProcessWorkingSetSizeEx(hProcess, (SIZE_T)-1, (SIZE_T)-1, flags):
    /// min == max == -1 is the documented "trim as much as possible" form used by
    /// EmptyWorkingSet. SIZE_QUOTA_EXCEEDED (0x1) is accepted as a flag for the same
    /// effect; ProcessControl tries flags = 0 first (the EmptyWorkingSet equivalent) and
    /// never treats a trim as reversible (PLAN 4.4: unrecoverable:working-set).
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetProcessWorkingSetSizeEx(
        SafeProcessHandle hProcess,
        UIntPtr dwMinimumWorkingSetSize,
        UIntPtr dwMaximumWorkingSetSize,
        uint Flags);

    /// <summary>SIZE_QUOTA_EXCEEDED flag for SetProcessWorkingSetSizeEx.</summary>
    public const uint SIZE_QUOTA_EXCEEDED = 0x00000001;

    /// <summary>
    /// QueryFullProcessImageNameW: needs PROCESS_QUERY_LIMITED_INFORMATION. The size is
    /// in/out (wchar count, terminator excluded on output). The returned path is normally
    /// a DOS path, but for some system/hosted processes it is a device path
    /// (\Device\HarddiskVolumeN\...); ProcessEnumerator maps those back via QueryDosDevice.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool QueryFullProcessImageNameW(
        SafeProcessHandle hProcess,
        uint dwFlags,
        [Out] System.Text.StringBuilder lpExeName,
        ref uint lpdwSize);

    /// <summary>
    /// GetProcessTimes: creation time is the PID-reuse discriminator (PLAN 4.1). The
    /// FILETIME is 100-ns ticks since 1601-01-01 UTC; kernels always return 4 quadwords,
    /// and lpExitTime is 0 while the process is still running.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessTimes(
        SafeProcessHandle hProcess,
        out FILETIME lpCreationTime,
        out FILETIME lpExitTime,
        out FILETIME lpKernelTime,
        out FILETIME lpUserTime);

    /// <summary>
    /// IsProcessCritical: needs PROCESS_QUERY_LIMITED_INFORMATION. Writes TRUE for
    /// processes the kernel refuses to terminate (smss, csrss, wininit, services, lsass...).
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsProcessCritical(SafeProcessHandle hProcess, [MarshalAs(UnmanagedType.Bool)] out bool critical);

    /// <summary>GetProcessHandleCount: needs PROCESS_QUERY_INFORMATION; informational only.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetProcessHandleCount(SafeProcessHandle hProcess, out uint pdwHandleCount);

    /// <summary>
    /// ProcessIdToSessionId: maps a pid to its terminal-services session (0 = services).
    /// Session 0 processes are never touched (PLAN 3.4).
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

    /// <summary>ProcessIdToSessionId is enough; this is the current process' session for hosts.</summary>
    [DllImport("kernel32.dll")]
    public static extern uint WTSGetActiveConsoleSessionId();

    /// <summary>GetCurrentProcessId: used to exclude ourselves from enumeration.</summary>
    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentProcessId();

    // ---------------------------------------------------------------------
    // Toolhelp32 (kernel32)
    // ---------------------------------------------------------------------

    /// <summary>
    /// CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0): snapshot handle, INVALID_HANDLE_VALUE
    /// on failure. The first call can transiently fail with ERROR_BAD_LENGTH while the
    /// process list is mutating, so ProcessEnumerator retries a few times.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    public static extern SafeSnapshotHandle CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    /// <summary>Process32FirstW: fills the first PROCESSENTRY32W; dwSize must be preset.</summary>
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Process32FirstW(SafeSnapshotHandle hSnapshot, ref PROCESSENTRY32W lppe);

    /// <summary>Process32NextW: advances the process snapshot; FALSE + ERROR_NO_MORE_FILES at the end.</summary>
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Process32NextW(SafeSnapshotHandle hSnapshot, ref PROCESSENTRY32W lppe);

    /// <summary>Thread32FirstW: first THREADENTRY32 of a TH32CS_SNAPTHREAD snapshot.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Thread32First(SafeSnapshotHandle hSnapshot, ref THREADENTRY32 lpte);

    /// <summary>Thread32Next: advances the thread snapshot.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Thread32Next(SafeSnapshotHandle hSnapshot, ref THREADENTRY32 lpte);

    // ---------------------------------------------------------------------
    // Path helpers (kernel32)
    // ---------------------------------------------------------------------

    /// <summary>
    /// QueryDosDeviceW: maps a device name (\Device\HarddiskVolume3) to its DOS drive
    /// (C:). Used to normalise device paths returned by QueryFullProcessImageName.
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    public static extern uint QueryDosDeviceW(string lpDeviceName, [Out] System.Text.StringBuilder lpTargetPath, uint ucchMax);

    /// <summary>(undocumented) ntdll fallback for thread IO priority, used only when the
    /// documented SetThreadInformation wrapper refuses ThreadIoPriority.</summary>
    [DllImport("ntdll.dll")]
    public static extern int NtSetInformationThread(IntPtr threadHandle, int threadInformationClass, ref uint threadInformation, uint threadInformationLength);

    /// <summary>ntdll read counterpart of NtSetInformationThread for ThreadIoPriority.</summary>
    [DllImport("ntdll.dll")]
    public static extern int NtQueryInformationThread(IntPtr threadHandle, int threadInformationClass, ref uint threadInformation, uint threadInformationLength, out uint returnLength);

    /// <summary>SYSTEM_INFORMATION_CLASS.SystemProcessInformation.</summary>
    public const int SystemProcessInformation = 5;

    /// <summary>STATUS_INFO_LENGTH_MISMATCH: the buffer was too small, retry with ReturnLength.</summary>
    public const int STATUS_INFO_LENGTH_MISMATCH = unchecked((int)0xC0000004);

    /// <summary>
    /// NtQuerySystemInformation: the only process table source that does not need a handle per
    /// process, i.e. the only way a Medium-IL token can learn the SessionId of session-0
    /// processes (ProcessIdToSessionId opens the process and returns ACCESS_DENIED there).
    /// Class 5 returns a linked list of SYSTEM_PROCESS_INFORMATION records.
    /// </summary>
    [DllImport("ntdll.dll")]
    public static extern int NtQuerySystemInformation(int systemInformationClass, IntPtr systemInformation, int systemInformationLength, out int returnLength);

    /// <summary>
    /// RtlGetVersion: reports the real build even when the executable has no
    /// supportedOS manifest entry (GetVersionEx lies without a manifest, and
    /// Environment.OSVersion is derived from the same shim). Used by CapabilityProbe.
    /// </summary>
    [DllImport("ntdll.dll")]
    public static extern int RtlGetVersion(ref OSVERSIONINFOW lpVersionInformation);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct OSVERSIONINFOW
    {
        public uint dwOSVersionInfoSize;
        public uint dwMajorVersion;
        public uint dwMinorVersion;
        public uint dwBuildNumber;
        public uint dwPlatformId;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szCSDVersion;
    }
}
