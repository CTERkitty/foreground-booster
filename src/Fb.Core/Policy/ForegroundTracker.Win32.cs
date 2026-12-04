using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Fb.Core;

/// <summary>ForegroundTracker 的静态 Win32 读取辅助（进程名 / UWP 子进程 / 窗口标题 / 全屏判定）。T12 从 ForegroundTracker.cs 逐字搬迁，容差逻辑与判定顺序未改。</summary>
public sealed partial class ForegroundTracker : IDisposable
{
    private static string? GetProcessName(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            var name = process.ProcessName;
            return string.IsNullOrEmpty(name) ? null : name.ToLowerInvariant();
        }
        catch (ArgumentException)
        {
            return null; // 进程已退出
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static int FindUwpChildPid(IntPtr frameWindow, int hostPid)
    {
        var found = -1;
        ForegroundInterop.EnumWindowsProc callback = (child, _) =>
        {
            NativeMethods.GetWindowThreadProcessId(child, out var childPid);
            if (childPid == 0 || (int)childPid == hostPid)
            {
                return true;
            }

            if (!ForegroundInterop.IsWindowVisible(child))
            {
                return true;
            }

            found = (int)childPid;
            return false; // 取第一个可见子窗口的进程就够
        };

        try
        {
            ForegroundInterop.EnumChildWindows(frameWindow, callback, IntPtr.Zero);
        }
        finally
        {
            GC.KeepAlive(callback);
        }

        return found;
    }

    private static string? GetWindowTitle(IntPtr hwnd)
    {
        var length = ForegroundInterop.GetWindowTextLengthW(hwnd);
        if (length <= 0)
        {
            return null;
        }

        var buffer = new char[length + 1];
        var copied = ForegroundInterop.GetWindowTextW(hwnd, buffer, buffer.Length);
        return copied <= 0 ? null : new string(buffer, 0, copied);
    }

    /// <summary>
    /// 窗口矩形覆盖整个监视器（含任务栏区域）即视为全屏。
    /// 容差取 <see cref="ForegroundInterop.FullscreenTolerancePx"/>（唯一来源，当前 4 px），不在本地另写数值。
    /// </summary>
    private static bool IsFullscreenWindow(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !ForegroundInterop.GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        var monitor = ForegroundInterop.MonitorFromWindow(hwnd, ForegroundInterop.MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero)
        {
            return false;
        }

        var info = new ForegroundInterop.MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<ForegroundInterop.MONITORINFO>() };
        if (!ForegroundInterop.GetMonitorInfoW(monitor, ref info))
        {
            return false;
        }

        const int Tolerance = ForegroundInterop.FullscreenTolerancePx;
        var screen = info.rcMonitor;
        return Math.Abs(rect.Left - screen.Left) <= Tolerance
               && Math.Abs(rect.Top - screen.Top) <= Tolerance
               && Math.Abs(rect.Right - screen.Right) <= Tolerance
               && Math.Abs(rect.Bottom - screen.Bottom) <= Tolerance;
    }
}
