using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>
/// Foreground 跟踪专属的 Win32 入口（T3 写域：src\Fb.Core\Policy\）。
///
/// T2 的 <c>NativeMethods</c> 已经声明了 <c>SetWinEventHook</c> / <c>UnhookWinEvent</c> /
/// <c>GetForegroundWindow</c> / <c>GetWindowThreadProcessId</c> / <c>EVENT_SYSTEM_FOREGROUND</c>，
/// 本文件只补 T3 需要的窗口、监视器与消息泵入口。**不修改 T2 的 NativeMethods.cs**（契约文件）。
/// </summary>
internal static class ForegroundInterop
{
    // ---- WinEvent 事件常量（T2 只有 EVENT_SYSTEM_FOREGROUND = 0x0003） ----

    /// <summary>EVENT_SYSTEM_MINIMIZESTART：某个窗口开始最小化。</summary>
    public const uint EVENT_SYSTEM_MINIMIZESTART = 0x0016;

    /// <summary>EVENT_SYSTEM_MINIMIZEEND：某个窗口结束最小化（恢复）。</summary>
    public const uint EVENT_SYSTEM_MINIMIZEEND = 0x0017;

    /// <summary>OBJID_WINDOW：idObject 表示事件对象是窗口本身。</summary>
    public const int OBJID_WINDOW = 0;

    /// <summary>CHILDID_SELF：idChild 表示对象自身。</summary>
    public const int CHILDID_SELF = 0;

    // ---- 消息泵 ----

    /// <summary>PM_REMOVE：取出并移除消息。</summary>
    public const uint PM_REMOVE = 0x0001;

    /// <summary>QS_ALLINPUT：等待任意输入（含 sent/posted message）。</summary>
    public const uint QS_ALLINPUT = 0x04FF;

    /// <summary>MWMO_INPUTAVAILABLE：队列里已有消息时立即返回，不要只等新消息。</summary>
    public const uint MWMO_INPUTAVAILABLE = 0x0004;

    /// <summary>MsgWaitForMultipleObjectsEx 的返回值：句柄 0 被置位（本实现里 0 号句柄是 stop 事件）。</summary>
    public const uint WAIT_OBJECT_0 = 0;

    /// <summary>MsgWaitForMultipleObjectsEx 的返回值：超时。</summary>
    public const uint WAIT_TIMEOUT = 258;

    // ---- 监视器 / 全屏判定 ----

    /// <summary>MONITOR_DEFAULTTONEAREST：窗口不在任何监视器上时返回最近的监视器。</summary>
    public const uint MONITOR_DEFAULTTONEAREST = 2;

    /// <summary>MONITORINFOF_PRIMARY：主监视器标志位。</summary>
    public const uint MONITORINFOF_PRIMARY = 0x00000001;

    /// <summary>
    /// 全屏判定允许的边框误差（像素）。真实全屏独占/无边框窗口常有 1-2 px 溢出。
    ///
    /// <para>
    /// <b>2026-11 由 2 改为 4</b>（用户裁决）：大量游戏以**无框窗口**运行，有些还"故意留一条边"
    /// （贴边但差几像素、或把窗口铺满整个显示器却带 3 px 阴影），2 px 会漏判成非全屏——
    /// 于是"正在玩游戏"被认成"没在玩游戏"，清理就会在游戏运行时动手。
    /// 4 px 只放宽判定，不改变判定方式（仍是"窗口矩形 vs <c>rcMonitor</c>"，不看窗口样式）。
    /// </para>
    ///
    /// <para>
    /// <b>全项目只有这一处全屏判定的容差常量</b>，它有**两个**使用点，改一处两处都变：
    /// ① <c>ForegroundTracker.IsFullscreenWindow</c>（前台跟踪，事件驱动路径用它）；
    /// ② <c>ForegroundProbe.LooksFullscreen</c>（清理流水线的逐步"是否全屏"复查）。
    /// 两者同一语义，必须一致——留两套容差就是留两套判定，正是项目禁止的。
    /// </para>
    /// </summary>
    public const int FullscreenTolerancePx = 4;

    /// <summary>GetWindowLongPtrW 的索引：GWL_STYLE / GWL_EXSTYLE。</summary>
    public const int GWL_STYLE = -16;

    /// <summary>GWL_EXSTYLE 索引。</summary>
    public const int GWL_EXSTYLE = -20;

    /// <summary>WS_CHILD：子窗口（EnumChildWindows 里要排除）。</summary>
    public const long WS_CHILD = 0x40000000L;

    /// <summary>WS_EX_TOOLWINDOW：工具栏窗口（不作为前台目标）。</summary>
    public const long WS_EX_TOOLWINDOW = 0x00000080L;

    // ---- 结构体 ----

    /// <summary>RECT，像素坐标（GetWindowRect / GetMonitorInfo）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;

        public readonly int Width => Right - Left;

        public readonly int Height => Bottom - Top;
    }

    /// <summary>POINT（MSG.pt）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct POINT
    {
        public int X;
        public int Y;
    }

    /// <summary>MONITORINFO。调用前必须把 cbSize 设为 Marshal.SizeOf&lt;MONITORINFO&gt;()。</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    /// <summary>
    /// MSG。x64 原生布局是 48 字节：
    /// hwnd(8) message(4)+pad(4) wParam(8) lParam(8) time(4) pt(8) lPrivate(4)+pad(4)。
    /// 显式带 <see cref="lPrivate"/> 声明，让 CLR 算出的大小与原生一致，避免 PeekMessageW 越界写。
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public POINT pt;
        public uint lPrivate;
    }

    /// <summary>EnumChildWindows 回调。委托实例必须由调用方保活（GC 回收会导致原生侧悬空）。</summary>
    internal delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    // ---- 窗口 ----

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsIconic(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool IsZoomed(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr GetWindowLongPtrW(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetWindowTextLengthW(IntPtr hWnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetWindowTextW(IntPtr hWnd, [Out] char[] lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern int GetClassNameW(IntPtr hWnd, [Out] char[] lpClassName, int nMaxCount);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    public static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

    /// <summary>GA_ROOT = 2：取顶层祖先窗口。</summary>
    public const uint GA_ROOT = 2;

    // ---- 监视器 ----

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref MONITORINFO lpmi);

    // ---- 消息泵 ----

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool PeekMessageW(out MSG lpMsg, IntPtr hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    public static extern bool TranslateMessage(ref MSG lpMsg);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr DispatchMessageW(ref MSG lpMsg);

    // 注意：MsgWaitForMultipleObjectsEx 的文档页挂在 kernel32 下，但实际导出在 user32.dll
    //（kernel32 只转发 *MsgWaitForMultipleObjects 家族的一部分）。写 kernel32 会在运行时抛
    // EntryPointNotFoundException —— T3 实测踩到过，改 user32 后正常。
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint MsgWaitForMultipleObjectsEx(
        uint nCount,
        IntPtr[]? pHandles,
        uint dwMilliseconds,
        uint dwWakeMask,
        uint dwFlags);
}
