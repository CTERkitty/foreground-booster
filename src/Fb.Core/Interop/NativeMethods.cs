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

    // ---------------------------------------------------------------------
    // Monitor work area (user32) —— 供 UI 层量「当前显示器工作区」用
    //
    // 为什么这里另有一组 MonitorFromWindow / GetMonitorInfoW：Fb.Core 内部的
    // Policy/ForegroundInterop.cs 也声明了一套，但那是 internal、只服务于全屏判定，
    // Fb.App 看不见。本项目各域的 Win32 入口按文件分域声明（见 ForegroundInterop
    // 文件头注释的同一约定），所以这里再声明一组给 UI 层用，而不是把 internal 类型
    // 提升成 public 去暴露一整片无关 API。
    // ---------------------------------------------------------------------

    /// <summary>MONITOR_DEFAULTTONEAREST: 窗口不在任何监视器上时返回最近的一台。</summary>
    public const uint MONITOR_DEFAULTTONEAREST = 0x00000002;

    /// <summary>物理像素矩形（GetMonitorInfoW 的 rcMonitor / rcWork 都是这个单位）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        /// <summary>Right - Left，物理像素。</summary>
        public readonly int Width => Right - Left;

        /// <summary>Bottom - Top，物理像素。</summary>
        public readonly int Height => Bottom - Top;
    }

    /// <summary>
    /// MONITORINFO（40 字节）。调用前 <see cref="cbSize"/> 必须等于
    /// <c>Marshal.SizeOf&lt;MONITORINFO&gt;()</c>，否则 GetMonitorInfoW 返回 FALSE +
    /// ERROR_INVALID_PARAMETER。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    /// <summary>
    /// MonitorFromWindow: 取 hwnd 所在的监视器句柄。失败返回 NULL（不抛异常，
    /// 也不会置 last error，所以这里不声明 SetLastError）。
    /// </summary>
    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    /// <summary>
    /// GetMonitorInfoW: 成功时 <c>lpmi.rcWork</c> 是**物理像素**的工作区
    /// （已扣掉任务栏与贴靠的 AppBar）。要换成 DIP 必须自己除以 DPI 比例，
    /// 这个 API 不做任何 DPI 虚拟化。
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    // ---------------------------------------------------------------------
    // 托盘图标 (shell32 + user32)
    //
    // 直接从 WinForms 的 NotifyIcon 换成了 Shell_NotifyIconW：WinForms 会带进
    // 整个 System.Windows.Forms 程序集（约 21 MB 发布体积），而托盘只需要下面这几个入口。
    // ---------------------------------------------------------------------

    /// <summary>NIM_ADD: 添加图标。</summary>
    public const uint NIM_ADD = 0x00000000;

    /// <summary>NIM_MODIFY: 修改已有图标（改图标 / 改提示文字 / 弹气泡都走这个）。</summary>
    public const uint NIM_MODIFY = 0x00000001;

    /// <summary>NIM_DELETE: 删除图标。进程退出前必须调，否则图标会留在通知区直到鼠标划过。</summary>
    public const uint NIM_DELETE = 0x00000002;

    /// <summary>NIF_MESSAGE: uCallbackMessage 有效（托盘把鼠标消息投递到 hWnd）。</summary>
    public const uint NIF_MESSAGE = 0x00000001;

    /// <summary>NIF_ICON: hIcon 有效。</summary>
    public const uint NIF_ICON = 0x00000002;

    /// <summary>NIF_TIP: szTip 有效（鼠标悬停的多行提示）。</summary>
    public const uint NIF_TIP = 0x00000004;

    /// <summary>NIF_INFO: 气泡提示字段有效（szInfo / szInfoTitle / dwInfoFlags / uTimeout）。</summary>
    public const uint NIF_INFO = 0x00000010;

    /// <summary>NIIF_INFO: 气泡用「信息」图标。等价的还有 NONE / WARNING / ERROR。</summary>
    public const uint NIIF_INFO = 0x00000001;

    /// <summary>WM_NULL: 菜单关闭后往托盘窗口补投一条空消息。</summary>
    public const int WM_NULL = 0x0000;

    /// <summary>WM_APP: 自定义消息的起始值。托盘回调用它 +1。</summary>
    public const int WM_APP = 0x8000;

    /// <summary>WM_CONTEXTMENU: 键盘/上下文菜单键触发。</summary>
    public const int WM_CONTEXTMENU = 0x007B;

    /// <summary>WM_LBUTTONUP: 左键抬起。</summary>
    public const int WM_LBUTTONUP = 0x0202;

    /// <summary>WM_LBUTTONDBLCLK: 左键双击（托盘「打开主窗口」的触发消息）。</summary>
    public const int WM_LBUTTONDBLCLK = 0x0203;

    /// <summary>WM_RBUTTONUP: 右键抬起（托盘右键菜单的触发消息）。</summary>
    public const int WM_RBUTTONUP = 0x0205;

    /// <summary>
    /// NOTIFYICONDATAW（Vista+ 布局：x64 下 976 字节，x86 下 956）。
    ///
    /// <para>
    /// 坑一：<c>cbSize</c> 必须精确等于结构体真实大小，否则 Shell_NotifyIconW 直接
    /// 返回 FALSE + ERROR_INVALID_PARAMETER，图标不出现、也没有任何提示。这里不硬编码
    /// 976，而是由 <see cref="Create"/> 用 Marshal.SizeOf 现算，32/64 位都自动对。
    /// </para>
    /// <para>
    /// 坑二：<c>uTimeout</c> 与 <c>uVersion</c> 在原头文件里是 union。本实现**不调**
    /// NIM_SETVERSION，走的是 legacy 回调语义（lParam 就是鼠标消息本身、wParam 是
    /// 图标 uID），比 v4 语义简单且够用，所以这个字段只当气泡超时用。
    /// </para>
    /// <para>
    /// 坑三：szTip / szInfo / szInfoTitle 是内联定长字符数组，用 ByValTStr 表达会让结构体
    /// 变成非 blittable —— 每次调用都要 marshaller 复制一遍。Shell_NotifyIconW 是进程内
    /// shell 调用，这点开销可忽略。**字符串字段绝不能是 null**，用 <see cref="Create"/> 建。
    /// </para>
    /// </summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;

        public uint dwState;
        public uint dwStateMask;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;

        public uint uTimeout;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;

        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;

        /// <summary>
        /// 建一个「所有字段合法」的实例：cbSize 现算，三个内联字符串显式初始化成空串
        /// （ByValTStr 遇到 null 会在 marshal 阶段抛异常）。
        /// </summary>
        public static NOTIFYICONDATAW Create() => new()
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            szTip = string.Empty,
            szInfo = string.Empty,
            szInfoTitle = string.Empty,
        };
    }

    /// <summary>
    /// Shell_NotifyIconW: 托盘图标唯一的入口。dwMessage 是 NIM_*，lpData 必须带正确的
    /// cbSize 与 uID。返回 FALSE 时不保证写了 last error（例如 explorer 还没就绪），
    /// 所以调用方只能记日志，不能靠 GetLastWin32Error 判断原因。
    /// </summary>
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    /// <summary>
    /// RegisterWindowMessageW: 注册一条全局自定义消息。托盘用它拿 "TaskbarCreated"，
    /// explorer.exe 重启后会广播这条消息 —— 不重新 NIM_ADD 图标就永久消失。
    /// 返回 0 表示失败。
    /// </summary>
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern uint RegisterWindowMessageW(string lpString);

    /// <summary>
    /// SetForegroundWindow: 弹出托盘右键菜单前必须先抢前台，否则菜单弹出后
    /// 点别处不会关闭（Win32 菜单的已知行为，WinForms 的 NotifyIcon 内部也在做同样的事）。
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool SetForegroundWindow(IntPtr hWnd);

    /// <summary>BringWindowToTop: 把窗口提到 Z 序顶端（不改变键盘焦点归属）。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool BringWindowToTop(IntPtr hWnd);

    /// <summary>
    /// AttachThreadInput: 把两个线程的输入队列临时接在一起。接上之后，本线程就有资格
    /// 替对方窗口改前台（SetForegroundWindow 的「前台权限」是 Win32 出了名的难拿：
    /// 只有「最近被用户点过/敲过键」的进程才允许抢前台，托盘双击、第二次启动这类
    /// 场景里调用方往往不是那个进程，光调 SetForegroundWindow 会被系统静默拒绝）。
    /// 用完必须Detach，否则两条线程的输入会互相干扰。
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, [MarshalAs(UnmanagedType.Bool)] bool fAttach);

    /// <summary>GetCurrentThreadId: 本线程的 Win32 线程 id（注意不是 CLR 的托管线程 id）。</summary>
    [DllImport("kernel32.dll")]
    public static extern uint GetCurrentThreadId();

    /// <summary>PostMessageW: 异步投递消息，不阻塞、不等对方处理（菜单关闭后补 WM_NULL 用）。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PostMessageW(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// LookupIconIdFromDirectoryEx: 在内存里的 ICO 目录（ICONDIR）中挑最匹配 cx×cy 的
    /// 那一帧，返回它在资源块里的**字节偏移**（不是资源 ID，尽管名字叫 Id）。
    /// 传 fIcon = true 表示按图标（而不是光标）解析。
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern int LookupIconIdFromDirectoryEx(
        byte[] presbits,
        [MarshalAs(UnmanagedType.Bool)] bool fIcon,
        int cxDesired,
        int cyDesired,
        uint Flags);

    /// <summary>
    /// CreateIconFromResourceEx: 把 RT_ICON 格式的图像数据（Vista 之后也可以是内嵌 PNG）
    /// 变成一个 HICON。**返回的 HICON 归调用方所有**，用完必须 DestroyIcon，否则每个
    /// 实例泄漏一个 GDI 对象。dwVer 传 0x00030000。
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr CreateIconFromResourceEx(
        byte[] presbits,
        uint dwResSize,
        [MarshalAs(UnmanagedType.Bool)] bool fIcon,
        uint dwVer,
        int cxDesired,
        int cyDesired,
        uint Flags);

    /// <summary>DestroyIcon: 释放 CreateIconFromResourceEx 造出来的 HICON。</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool DestroyIcon(IntPtr hIcon);
}
