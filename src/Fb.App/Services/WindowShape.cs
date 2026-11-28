using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace Fb.App.Services;

/// <summary>
/// 让窗口外框的圆角弧度与页面里的卡片一致。
///
/// v1.2.13 起的做法：窗口是分层窗口（<c>AllowsTransparency="True"</c> + 透明背景 + 内层
/// <c>Border CornerRadius="20"</c>），圆角由 WPF 按 per-pixel alpha 抗锯齿绘制 ——
/// 这时本类**直接返回**，什么都不做。
///
/// 保留本类是因为旧路径仍可用：早期版本靠「关掉系统圆角（DWMWA_WINDOW_CORNER_PREFERENCE
/// = DONOTROUND）+ SetWindowRgn 裁 1 位区域」实现，弧边是硬像素台阶（深色窗口压在亮壁纸
/// 上尤其明显，用户原话「锯齿感有点重」），只在不能用分层窗口时才回退到它。
/// </summary>
internal static class WindowShape
{
    /// <summary>DWMWA_WINDOW_CORNER_PREFERENCE。</summary>
    private const int DwmwaWindowCornerPreference = 33;

    /// <summary>DWMWCP_DONOTROUND：让系统不要自己加圆角。</summary>
    private const int DwmwcpDoNotRound = 1;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [DllImport("gdi32.dll")]
    private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int widthEllipse, int heightEllipse);

    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);

    [DllImport("user32.dll")]
    private static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);

    /// <summary>
    /// 按 <paramref name="radiusDip"/> 的半径裁剪窗口外框。窗口最大化时清除区域，
    /// 否则四角会缺一块、露出桌面。失败时什么都不做（圆角只是外观，绝不能影响窗口可用）。
    /// </summary>
    public static void Apply(Window window, double radiusDip)
    {
        // 分层窗口：圆角由 WPF 的 Border 抗锯齿画，叠一层 1 位区域只会把平滑边缘切成台阶。
        if (window.AllowsTransparency)
        {
            return;
        }

        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            if (window.WindowState == WindowState.Maximized)
            {
                SetWindowRgn(hwnd, IntPtr.Zero, true);
                return;
            }

            var scale = PresentationSource.FromVisual(window)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            if (scale <= 0.1)
            {
                scale = 1.0;
            }

            // +1：SetWindowRgn 的右/下边界是开区间，取整时会差一个像素，不补会在右下留一条缝。
            var width = (int)Math.Ceiling(window.ActualWidth * scale) + 1;
            var height = (int)Math.Ceiling(window.ActualHeight * scale) + 1;
            if (width <= 2 || height <= 2)
            {
                return;
            }

            var preference = DwmwcpDoNotRound;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref preference, sizeof(int));

            var diameter = (int)Math.Round(radiusDip * 2 * scale);
            if (diameter < 2)
            {
                diameter = 2;
            }

            var region = CreateRoundRectRgn(0, 0, width, height, diameter, diameter);
            if (region == IntPtr.Zero)
            {
                return;
            }

            // SetWindowRgn 成功返回非 0 时区域归系统所有，不能再 DeleteObject；失败才要自己释放。
            if (SetWindowRgn(hwnd, region, true) == 0)
            {
                DeleteObject(region);
            }
        }
        catch
        {
            // 外观增强，静默失败。
        }
    }
}
