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

    /// <summary>SYSTEM_INFORMATION_CLASS.SystemCombinePhysicalMemoryInformation = 0x82（= 130）。</summary>
    internal const int SystemCombinePhysicalMemoryInformation = 130;

    /// <summary>
    /// SYSTEM_INFORMATION_CLASS.<c>SystemRegistryReconciliationInformation</c> = <c>0x9B</c>（= 155）。
    ///
    /// <para>
    /// <b>M8（2026-11）新增：手动激进档的"注册表缓存"步。</b>调用形状是
    /// <c>NtSetSystemInformation(155, NULL, 0)</c>——输入缓冲区为空、长度为 0，这个信息类不需要参数。
    /// </para>
    ///
    /// <para><b>语义与数值的核实依据（逐条可查）</b>：</para>
    /// <list type="number">
    ///   <item><b>用途</b>：System Informer（phnt 的作者项目，也是该信息类最长期的使用者）
    ///   的 <c>SystemInformer/memlists.c</c> 把 <c>NtSetSystemInformation(SystemRegistryReconciliationInformation, NULL, 0)</c>
    ///   注册为菜单项 <i>"Empty registry cache"</i>（同一文件的另一个菜单项 "Empty working sets"
    ///   对应 <c>SystemMemoryListInformation</c> + <c>MemoryEmptyWorkingSets</c>）。
    ///   来源：https://github.com/winsiderss/systeminformer/blob/master/SystemInformer/memlists.c （PhpEmptyRegistryCacheCommand）。</item>
    ///   <item><b>数值</b>：<c>SystemRegistryReconciliationInformation = 0x9b</c>，与
    ///   <c>SystemProcessorFeaturesInformation = 0x9a</c>、<c>MaxSystemInfoClass = 0x9c</c> 相邻——
    ///   该枚举定义可在 phnt 派生头里核对（例如第三方头
    ///   https://github.com/DarthTon/Blackbone/blob/master/src/BlackBoneDrv/NativeEnums.h 的
    ///   <c>_SYSTEM_INFORMATION_CLASS</c>）。<c>0x9B</c> = 155。</item>
    /// </list>
    ///
    /// <para>
    /// <b>不确定的部分（如实说明，不假装确证）</b>：这个信息类**没有**微软文档，也**没有**上游公开的
    /// <c>SYSTEM_INFORMATION_CLASS</c> 头文件条目（它是"私有"类）。因此下面两点是<b>按上游工具的
    /// 实际用法处理、而非按内核反编译确证</b>：
    /// </para>
    /// <list type="bullet">
    ///   <item><b>所需特权</b>：按"内存清理类命令需要 <c>SeProfileSingleProcessPrivilege</c>"处理
    ///   （System Informer 的内存命令对话框在 <c>WM_INITDIALOG</c> 就
    ///   <c>PhAdjustPrivilege(NULL, SE_PROF_SINGLE_PROCESS_PRIVILEGE, TRUE)</c>；Mem Reduct 同样先启用该特权；
    ///   Pavise 的 <c>RegistryCache</c> 步也用 13）。<b>我没有该分支的内核反编译证据</b>，
    ///   所以拿不到特权时我们**不去撞内核**、直接如实报 <see cref="MemoryStepState.PermissionDenied"/>。
    ///   这个取舍的代价是：如果某台机器的内核其实不检查特权，我们在非管理员下会少做一步
    ///   （而不是"把一个本来能成的动作焊死在关"——与本模块 <c>cmd=3</c> 那个例外不同，那里有明确的反编译证据）。</item>
    ///   <item><b>实际释放了什么</b>：名称直译是"注册表协调"，上游把它呈现为"清空注册表缓存"。
    ///   能确证的是"上游工具用它做这件事"，不能确证的是内核内部的具体释放路径。
    ///   因此本步的 Detail 只写内核返回的结局，**不写"释放了 N MB"**——不编数字。</item>
    /// </list>
    /// </summary>
    internal const int SystemRegistryReconciliationInformation = 155;

    // ------------------------------------------------------------------
    // SYSTEM_MEMORY_LIST_COMMAND —— 权威取值表（ntddk.h / phnt ntexapi.h）
    //
    //     0  MemoryCaptureAccessedBits
    //     1  MemoryCaptureAndResetAccessedBits
    //     2  MemoryEmptyWorkingSets
    //     3  MemoryFlushModifiedList            ← 脏页刷写（不是"清空全部"！）
    //     4  MemoryPurgeStandbyList             ← 清空**全部** standby
    //     5  MemoryPurgeLowPriorityStandbyList  ← 只清**低优先级** standby
    //
    // ⚠ 2026-11 修正（M1）：本文件曾把低优先级写成 4。那是错的——4 是"清空全部"，
    // 5 才是"只清低优先级"。也就是说修正前本模块实际执行的是它自己在别处声明
    // "永久排除"的那个动作（值 3/4 的语义也被那句注释写反了）。
    //
    // ⚠ 2026-11 追加（M6）：值 4 **不再是"拼不出来"的那个值**——用户明确要求
    // "手动点『立即清理』要立竿见影"，而最大的差距正是这个命令。
    // 现在两个值都定义常量，但**各自只有一个调用点**，且由清理档位（MemoryCleanProfile）决定：
    //     保守档（自动路径恒用）→ 5  低优先级 standby
    //     激进档（只给手动路径）→ 4  全部 standby
    // 两处调用点都写了区别与适用场景，见 NtSetSystemInformationPurger。
    // ------------------------------------------------------------------

    /// <summary>值 5 = MemoryPurgeLowPriorityStandbyList（只清低优先级 standby）。**自动路径的唯一命令**。</summary>
    internal const int MemoryPurgeLowPriorityStandbyList = 5;

    /// <summary>
    /// 值 4 = MemoryPurgeStandbyList（清**全部** standby）。**只允许手动激进档使用**。
    ///
    /// <para>
    /// 它清的是"已经被读过、当前没人用"的文件缓存页（exe/dll/字体、被 mmap 的数据文件），
    /// 所以"可用内存"报表会立刻好看几百 MB 到几 GB，代价是这些页之后要重新读盘。
    /// 自动清理**绝不**用它（频繁清会因重新读写反而让游戏卡顿）。
    /// </para>
    /// </summary>
    internal const int MemoryPurgeStandbyList = 4;

    /// <summary>值 3 = MemoryFlushModifiedList（把修改页刷回磁盘）。</summary>
    internal const int MemoryFlushModifiedList = 3;

    /// <summary>
    /// 值 2 = <c>MemoryEmptyWorkingSets</c>（清空**所有**进程的工作集）。**只允许手动激进档使用**。
    ///
    /// <para>
    /// <b>它是"手动清理不够狠"的主因</b>（M8，2026-11）。在它之前，本项目的工作集步骤是
    /// <b>逐个进程</b> <c>TrimWorkingSet</c>（枚举 → 安全筛选 → 开句柄 → <c>SetProcessWorkingSetSizeEx</c>），
    /// 无论怎么放开候选上限，覆盖面都受"筛掉了谁"决定：白名单、前台、session 0、系统分类、
    /// 拿不到创建时间的进程**一个都不碰**。而这一条命令由内核遍历**整个进程表**，一次调用清空所有进程的
    /// 工作集（连本进程与刚才被筛掉的那些也一起清），这正是竞品（Pavise 的 <c>WorkingSets</c> 步、
    /// System Informer 的 "Empty working sets"）的做法。
    /// </para>
    ///
    /// <para>
    /// <b>为什么它有资格"更狠"</b>：工作集是进程当前驻留的物理页。清空它 = 把这些页收回到空闲/待命列表，
    /// 相关进程下次访问自己的代码与数据时**要重新缺页换入**（读盘）。所以"可用内存"会立刻上涨，
    /// 代价是全机程序随后的响应变慢一点。<b>代价落在所有进程上，所以它只能由用户在手动点击时触发</b>——
    /// 自动路径（定时/阈值轮、M5 事件、CLI <c>--scheduled</c>）用的是逐进程那条保守路径。
    /// </para>
    ///
    /// <para>
    /// <b>特权</b>：需要 <c>SeProfileSingleProcessPrivilege</c>。证据是内核
    /// <c>MmIssueMemoryListCommand</c> 的判定形状（与 <c>cmd=3</c> 的免检例外同一段反编译，
    /// 见 <c>WindowsMemoryStepApi.FlushModifiedList</c> 的注释）：
    /// <c>v3 == 3 || SeSinglePrivilegeCheck(SeProfileSingleProcessPrivilege, a3)</c>——
    /// 值为 2 的命令不是那个例外，必须走特权检查。拿不到特权时内核返回
    /// <c>STATUS_PRIVILEGE_NOT_HELD (0xC0000061)</c>，本模块如实分类为
    /// <see cref="MemoryStepState.PermissionDenied"/>。
    /// </para>
    /// </summary>
    internal const int MemoryEmptyWorkingSets = 2;

    // ------------------------------------------------------------------
    // 特权（LUID 的低 32 位；RtlAcquirePrivilege 与 LookupPrivilegeValue 都按这个序）
    // ------------------------------------------------------------------

    /// <summary>SeIncreaseQuotaPrivilege = 5。SetSystemFileCacheSize 需要它。</summary>
    internal const uint SeIncreaseQuotaPrivilege = 5;

    /// <summary>SeProfileSingleProcessPrivilege = 13。NtSetSystemInformation 的内存类命令需要它。</summary>
    internal const uint SeProfileSingleProcessPrivilege = 13;

    // ------------------------------------------------------------------
    // NTSTATUS 常量（本模块会真正撞上的那几种）
    // ------------------------------------------------------------------

    /// <summary>STATUS_PRIVILEGE_NOT_HELD —— 令牌里没有（或未能启用）该特权。</summary>
    internal const int StatusPrivilegeNotHeld = unchecked((int)0xC0000061);

    /// <summary>STATUS_ACCESS_DENIED —— 连尝试都被拒（更少见的路径）。</summary>
    internal const int StatusAccessDenied = unchecked((int)0xC0000022);

    /// <summary>STATUS_NOT_IMPLEMENTED —— 这个构建/版本不支持该信息类。</summary>
    internal const int StatusNotImplemented = unchecked((int)0xC0000002);

    /// <summary>STATUS_INVALID_INFO_CLASS —— 信息类号不认识。</summary>
    internal const int StatusInvalidInfoClass = unchecked((int)0xC0000003);

    /// <summary>STATUS_INVALID_DEVICE_REQUEST —— 信息类号认识但没有对应的处理程序。</summary>
    internal const int StatusInvalidDeviceRequest = unchecked((int)0xC0000010);

    /// <summary>STATUS_NOT_SUPPORTED —— 内核明确说不支持。</summary>
    internal const int StatusNotSupported = unchecked((int)0xC00000BB);

    /// <summary>STATUS_PRIVILEGED_INSTRUCTION —— 需要更高完整性等级。</summary>
    internal const int StatusPrivilegedInstruction = unchecked((int)0xC00000A1);

    /// <summary>STATUS_INFO_LENGTH_MISMATCH —— 传进去的结构体大小与内核期望的不符。</summary>
    internal const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);

    /// <summary>HRESULT_FROM_WIN32(ERROR_ACCESS_DENIED) = 0x80070005。</summary>
    internal const int HResultAccessDenied = unchecked((int)0x80070005);

    /// <summary>HRESULT_FROM_WIN32(ERROR_PRIVILEGE_NOT_HELD) = 0x80070522 —— Win32 侧的"特权不足"。</summary>
    internal const int HResultPrivilegeNotHeld = unchecked((int)0x80070522);

    /// <summary>HRESULT_FROM_WIN32(ERROR_NOT_ALL_ASSIGNED) = 0x8007051A —— AdjustTokenPrivileges 的"特权不在令牌里"信号。</summary>
    internal const int HResultNotAllAssigned = unchecked((int)0x8007051A);

    /// <summary>Win32 错误码 ERROR_NOT_ALL_ASSIGNED：AdjustTokenPrivileges 成功返回但它没能启用任何一个请求的特权。</summary>
    internal const int ErrorNotAllAssigned = 1300;

    /// <summary>把 Win32 错误码包成 HRESULT（HRESULT_FROM_WIN32 的等价实现，用于和 NTSTATUS 混在同一个 int 里）。</summary>
    internal static int HResultFromWin32(int error) =>
        error == 0 ? 0 : unchecked((int)((uint)0x80070000 | ((uint)error & 0xFFFFu)));

    [DllImport("ntdll.dll")]
    internal static extern int NtSetSystemInformation(
        int systemInformationClass,
        ref int systemInformation,
        int systemInformationLength);

    // ------------------------------------------------------------------
    // 合并物理页（memory combining）：NtSetSystemInformation(130, &info, sizeof(info))
    // ------------------------------------------------------------------

    /// <summary>
    /// MEMORY_COMBINE_INFORMATION（ntddk.h / phnt / Geoff Chappell "MEMORY_COMBINE_INFORMATION"）。
    ///
    /// <para>
    /// 布局：<c>HANDLE EventHandle; ULONG_PTR PagesCombined; ULONG Flags;</c>。
    /// 它是一个 <b>in/out</b> 结构：传入时为全零（或用 EventHandle 指定完成事件），
    /// 内核可能回写 <see cref="PagesCombined"/>，所以必须按引用传。
    /// </para>
    ///
    /// <para>
    /// 用 <see cref="IntPtr"/> / <see cref="UIntPtr"/> 而不是 <c>long</c>/<c>ulong</c>：
    /// 这样 x64 下 <c>Marshal.SizeOf</c> = 24、x86 下 = 12，与内核按同一套自然对齐算出的
    /// <c>sizeof</c> 一致（末尾 4 字节 padding 由编组器补上）。写死 24 会在 x86 上失败。
    /// </para>
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MEMORY_COMBINE_INFORMATION
    {
        public IntPtr EventHandle;
        public UIntPtr PagesCombined;
        public uint Flags;
    }

    /// <summary>本机实际的 <c>sizeof(MEMORY_COMBINE_INFORMATION)</c>（x64 = 24，x86 = 12）。</summary>
    internal static readonly int MemoryCombineInformationSize =
        Marshal.SizeOf<MEMORY_COMBINE_INFORMATION>();

    /// <summary>合并物理页的同一入口，但按结构体传（与上面的 <c>ref int</c> 重载区分开）。</summary>
    [DllImport("ntdll.dll", EntryPoint = "NtSetSystemInformation", ExactSpelling = true)]
    internal static extern int NtSetSystemInformationCombine(
        int systemInformationClass,
        ref MEMORY_COMBINE_INFORMATION systemInformation,
        int systemInformationLength);

    // ------------------------------------------------------------------
    // "无输入缓冲区"的同一入口：NtSetSystemInformation(155, NULL, 0)
    //
    // 需要它是因为既有两个重载都要求一个**非空**输入：`ref int`（4 字节命令值）与
    // `ref MEMORY_COMBINE_INFORMATION`（结构体）。而注册表缓存那一步的语义就是"什么都不用传"
    // （System Informer / Mem Reduct 都是 `NULL, 0`），硬塞一个 4 字节缓冲区只是为了让签名好写，
    // 却会与上游用法不一致 —— 而"参数长度不符"在这个 API 上是有具体返回码的
    // （STATUS_INFO_LENGTH_MISMATCH，见 MemoryStepClassifier 的 Unsupported 一档）。
    // ------------------------------------------------------------------

    /// <summary><c>NtSetSystemInformation(class, NULL, 0)</c>：用于不需要输入缓冲区的信息类。</summary>
    [DllImport("ntdll.dll", EntryPoint = "NtSetSystemInformation", ExactSpelling = true)]
    internal static extern int NtSetSystemInformationEmpty(
        int systemInformationClass,
        IntPtr systemInformation,
        int systemInformationLength);

    // ------------------------------------------------------------------
    // 系统文件缓存（kernel32，winbase.h）
    // ------------------------------------------------------------------

    /// <summary>
    /// SetSystemFileCacheSize（kernel32）。两个参数都是 <c>SIZE_T</c>：传**最大值**表示
    /// "恢复默认上限"，内核据此把系统文件缓存里可丢弃的页交还出去。需要 SeIncreaseQuotaPrivilege。
    /// 失败时用 <c>GetLastWin32Error</c> 取错误码。
    /// </summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetSystemFileCacheSize(UIntPtr minimum, UIntPtr maximum, uint flags);

    /// <summary>"无上限"的 SIZE_T：64 位下 ulong.MaxValue，32 位下 uint.MaxValue。</summary>
    internal static UIntPtr SizeTMax =>
        UIntPtr.Size == 8 ? new UIntPtr(ulong.MaxValue) : new UIntPtr(uint.MaxValue);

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

    /// <summary>
    /// NTSTATUS / HRESULT → 稳定 token。既有映射（<c>ok</c> / <c>not-admin</c>）语义未变，
    /// 只是补齐了"不支持"这一档：以前它们会掉进通用的 <c>ntstatus-0x…</c> 分支，
    /// 让"这台机器的内核不做这个动作"和"这个动作出错了"在日志里长得一样。
    /// </summary>
    internal static string DescribeNtStatus(int status) => status switch
    {
        0 => "ok",
        StatusPrivilegeNotHeld => "not-admin",
        StatusAccessDenied => "not-admin",
        StatusPrivilegedInstruction => "not-admin",
        HResultAccessDenied => "not-admin",
        HResultPrivilegeNotHeld => "not-admin",
        HResultNotAllAssigned => "not-admin",
        StatusNotImplemented => "unsupported",
        StatusInvalidInfoClass => "unsupported",
        StatusInvalidDeviceRequest => "unsupported",
        StatusNotSupported => "unsupported",
        _ => "ntstatus-0x" + unchecked((uint)status).ToString("X8", System.Globalization.CultureInfo.InvariantCulture),
    };
}
