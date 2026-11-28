using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>
/// T7 内存模块专属的 Win32 / NT 入口。
///
/// <para>
/// 刻意**不**放进 <c>src\Fb.Core\Interop\NativeMethods.cs</c>：那份文件是 T3/T4/T8 共用的
/// 契约文件，T7 的写域只到 <c>src\Fb.Core\Memory\</c>（任务书红线）。同一个模式在 T3 已经用过
/// 一次（<c>Policy\ForegroundInterop.cs</c> 就是"新功能自带 interop，不改契约文件"）。
/// </para>
///
/// <para>每个布局与常量都写明出处，不靠"应该能行"：</para>
/// <list type="bullet">
///   <item><c>MEMORYSTATUSEX</c> / <c>GlobalMemoryStatusEx</c> — winbase.h；9 个字段顺序固定，
///   <c>dwLength</c> 必须先设为 <c>sizeof(MEMORYSTATUSEX)</c>（= 64 on x64）。</item>
///   <item><c>PROCESS_MEMORY_COUNTERS</c> / <c>GetProcessMemoryInfo</c> — psapi.h；
///   前两个 DWORD + 8 个 SIZE_T，x64 下 <c>cb</c> 必须是 72。</item>
///   <item><c>LASTINPUTINFO</c> / <c>GetLastInputInfo</c> — winuser.h；<c>dwTime</c> 是
///   <b>32 位</b> TickCount，会回绕，比较时必须用无符号减法。</item>
///   <item><c>NtSetSystemInformation</c> — ntdll.dll，未文档化但被 RAMMap / EmptyStandbyList /
///   Process Lasso 等工具长期使用；<c>SystemMemoryListInformation = 0x50</c> 是
///   <c>SYSTEM_INFORMATION_CLASS</c> 枚举值（ntddk.h / phnt.h），输入是一个 4 字节的
///   <c>SYSTEM_MEMORY_LIST_COMMAND</c>。</item>
/// </list>
/// </summary>
internal static class MemoryNativeMethods
{
    // ------------------------------------------------------------------
    // GlobalMemoryStatusEx
    // ------------------------------------------------------------------

    /// <summary>MEMORYSTATUSEX（winbase.h）。字段顺序与文档一致，不可重排。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    // ------------------------------------------------------------------
    // GetProcessMemoryInfo
    // ------------------------------------------------------------------

    /// <summary>PROCESS_MEMORY_COUNTERS（psapi.h）。这里只需要 WorkingSetSize，但布局必须完整。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct PROCESS_MEMORY_COUNTERS
    {
        public uint cb;
        public uint PageFaultCount;
        public UIntPtr PeakWorkingSetSize;
        public UIntPtr WorkingSetSize;
        public UIntPtr QuotaPeakPagedPoolUsage;
        public UIntPtr QuotaPagedPoolUsage;
        public UIntPtr QuotaPeakNonPagedPoolUsage;
        public UIntPtr QuotaNonPagedPoolUsage;
        public UIntPtr PagefileUsage;
        public UIntPtr PeakPagefileUsage;
    }

    /// <summary>PROCESS_MEMORY_COUNTERS 的 cb 值（x64 = 72，x86 = 40）。</summary>
    internal static readonly uint ProcessMemoryCountersSize = (uint)Marshal.SizeOf<PROCESS_MEMORY_COUNTERS>();

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetProcessMemoryInfo(
        IntPtr hProcess,
        ref PROCESS_MEMORY_COUNTERS ppsmemCounters,
        uint cb);

    // ------------------------------------------------------------------
    // GetLastInputInfo（全局用户空闲时长）
    // ------------------------------------------------------------------

    /// <summary>LASTINPUTINFO（winuser.h）。dwTime 是 32 位 TickCount，比较时必须无符号减法。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct LASTINPUTINFO
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    // ------------------------------------------------------------------
    // NtSetSystemInformation（standby list 清理）
    // ------------------------------------------------------------------

    /// <summary>SYSTEM_INFORMATION_CLASS.SystemMemoryListInformation = 0x50。</summary>
    internal const int SystemMemoryListInformation = 0x0050;

    // SYSTEM_MEMORY_LIST_COMMAND 的取值（ntddk.h / phnt.h）里，本模块**只**声明值 4。
    // 值 3（清空全部 standby list）被刻意排除：本文件连它的常量名都不定义，
    // 代码里因此没有任何一行能拼出那个调用。理由见 NtSetSystemInformationPurger 的类型注释。

    /// <summary>值 4 = MemoryPurgeLowPriorityStandbyList（只清低优先级 standby）。本模块唯一使用的命令。</summary>
    internal const int MemoryPurgeLowPriorityStandbyList = 4;

    /// <summary>STATUS_PRIVILEGE_NOT_HELD —— 令牌缺少 SeProfileSingleProcessPrivilege。</summary>
    internal const int StatusPrivilegeNotHeld = unchecked((int)0xC0000061);

    /// <summary>STATUS_ACCESS_DENIED —— 连尝试都被拒（更少见的路径）。</summary>
    internal const int StatusAccessDenied = unchecked((int)0xC0000022);

    [DllImport("ntdll.dll")]
    internal static extern int NtSetSystemInformation(
        int systemInformationClass,
        ref int systemInformation,
        int systemInformationLength);

    // ------------------------------------------------------------------
    // GetSystemTimes（T9：整机 CPU 空闲率）
    // ------------------------------------------------------------------

    /// <summary>
    /// FILETIME（minwinbase.h）。<c>GetSystemTimes</c> 用它返回**累计** 100ns tick 数，
    /// 是 64 位无符号量，两个 DWORD 拼起来才完整（不能用 <c>DateTime</c> 之类去解释）。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FILETIME
    {
        public uint dwLowDateTime;
        public uint dwHighDateTime;

        /// <summary>拼成 64 位无符号 tick（100ns 为单位）。</summary>
        internal readonly ulong ToUInt64() => ((ulong)dwHighDateTime << 32) | dwLowDateTime;
    }

    /// <summary>
    /// GetSystemTimes（kernel32，winbase.h）。注意语义陷阱：
    /// <c>lpKernelTime</c> <b>已包含</b> <c>lpIdleTime</c>——空闲率 = idleDelta / (kernelDelta + userDelta)。
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

    // ------------------------------------------------------------------
    // 共用小工具
    // ------------------------------------------------------------------

    /// <summary>Win32 错误码 → 稳定的 kebab-case token（与 ProcessEnumerator.Describe 的措辞一致）。</summary>
    internal static string DescribeWin32(int error) => error switch
    {
        0 => "ok",
        2 => "gone",            // ERROR_FILE_NOT_FOUND
        5 => "access-denied",   // ERROR_ACCESS_DENIED
        6 => "gone",            // ERROR_INVALID_HANDLE
        87 => "invalid-parameter", // ERROR_INVALID_PARAMETER
        1168 => "gone",         // ERROR_NOT_FOUND
        _ => "win32-" + error.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    /// <summary>NTSTATUS → 稳定 token（只区分本模块会遇到的几种）。</summary>
    internal static string DescribeNtStatus(int status) => status switch
    {
        0 => "ok",
        StatusPrivilegeNotHeld => "not-admin",
        StatusAccessDenied => "not-admin",
        _ => "ntstatus-0x" + unchecked((uint)status).ToString("X8", System.Globalization.CultureInfo.InvariantCulture),
    };
}
