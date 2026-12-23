using System;
using System.Windows;
using System.Windows.Interop;
using Fb.Core;

namespace Fb.App.Services;

/// <summary>
/// 强制把窗口抢到前台。
///
/// <para>
/// 为什么不能用 <c>Window.Activate()</c> 了事：WPF 的 Activate 内部只是调一次
/// <c>SetForegroundWindow</c>，而 Win32 规定「只有最近获得用户输入（点击/击键）的进程
/// 才允许把前台抢过来」。以下场景调用方全都不满足这个条件：
///   * 托盘图标双击（输入落在资源管理器的托盘窗口上）；
///   * 第二次启动程序触发的唤醒（输入落在新进程/桌面上，那个进程随即退出）；
///   * 开机自启后用户已经在使用别的窗口。
/// 此时 SetForegroundWindow 返回 false 且被静默忽略——窗口只是「显示出来」，
/// 却压在用户正在看的窗口底下，用户看到的就是「点了没反应」。
/// </para>
///
/// <para>
/// 标准解法：先 AttachThreadInput 把自己线程和「当前前台窗口所在线程」的输入队列
/// 接起来，这样本线程就获得了替目标窗口改前台的权限；SetForegroundWindow +
/// BringWindowToTop 之后再断开。失败不抛异常（返回 false 顶多是没抢到，不丢窗口）。
/// </para>
/// </summary>
public static class ForegroundForcer
{
    public static void Force(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        Force(new WindowInteropHelper(window).Handle);
    }

    public static void Force(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        uint selfThread = NativeMethods.GetCurrentThreadId();
        IntPtr foreground = NativeMethods.GetForegroundWindow();
        uint foregroundThread = foreground != IntPtr.Zero
            ? NativeMethods.GetWindowThreadProcessId(foreground, out _)
            : 0;

        bool attached = false;
        if (foregroundThread != 0 && foregroundThread != selfThread)
        {
            attached = NativeMethods.AttachThreadInput(selfThread, foregroundThread, true);
        }

        try
        {
            NativeMethods.BringWindowToTop(hwnd);
            NativeMethods.SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached)
            {
                NativeMethods.AttachThreadInput(selfThread, foregroundThread, false);
            }
        }
    }
}
