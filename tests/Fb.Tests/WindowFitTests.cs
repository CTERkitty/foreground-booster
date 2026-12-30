using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// 主窗口尺寸策略的回归测试。起因：1080p + 175% 时工作区只有约 1097 × 570 DIP，
/// 旧版 MinWidth=980 / MinHeight=660 直接卡死拖拽缩小，且 660 DIP 比工作区还高，窗口必然出屏。
/// </summary>
public static class WindowFitTests
{
    private const double Epsilon = 1e-6;

    [Test]
    public static void WindowFit1080pAt175PercentFitsWorkArea()
    {
        // 1920×1080、175%：任务栏取 48 DIP（84 物理像素），工作区约 1097 × 569 DIP。
        var workWidth = 1920 / 1.75;
        var workHeight = (1080 - 84) / 1.75;

        var fit = WindowFit.Fit(0, 0, workWidth, workHeight);

        Assert.Equal(780.0, fit.MinWidth);
        Assert.Equal(480.0, fit.MinHeight);
        Assert.Equal(980.0, fit.Width);
        Assert.Equal(480.0, fit.Height);
        Assert.True(fit.MinWidth < 980, "宽度下限必须小于旧值，用户才有拖拽收窄的余地");
        Assert.True(fit.Height < 660, "新初始高度必须低于旧的 MinHeight，否则仍会被 WPF 顶回去");
        Assert.True(fit.Left >= 0 && fit.Top >= 0);
        Assert.True(fit.Left + fit.Width <= workWidth + Epsilon, "右边缘不能超出工作区");
        Assert.True(fit.Top + fit.Height <= workHeight + Epsilon, "下边缘不能超出工作区");
        Assert.True(Math.Abs(fit.Left - (workWidth - fit.Width) / 2) < Epsilon);
        Assert.True(Math.Abs(fit.Top - (workHeight - fit.Height) / 2) < Epsilon);
    }

    [Test]
    public static void WindowFitKeepsExistingLookOn2560x1440At125Percent()
    {
        // 当前开发机工作区：{X=56, Y=0, Width=1992, Height=1152} DIP。
        var fit = WindowFit.Fit(56, 0, 1992, 1152);

        Assert.Equal(780.0, fit.MinWidth);
        Assert.Equal(480.0, fit.MinHeight);
        Assert.Equal(980.0, fit.Width);
        Assert.Equal(960.0, fit.Height);
        Assert.Equal(562.0, fit.Left);
        Assert.Equal(96.0, fit.Top);
        Assert.True(fit.Left + fit.Width <= 56 + 1992 + Epsilon);
        Assert.True(fit.Top + fit.Height <= 1152 + Epsilon);
    }

    [Test]
    public static void WindowFit1080pAt150PercentAlsoFits()
    {
        // 仍会命中的邻近场景：150% 下旧 MinHeight=660 同样超过约 672 DIP 高的工作区。
        var fit = WindowFit.Fit(0, 0, 1920 / 1.5, (1080 - 72) / 1.5);

        Assert.Equal(980.0, fit.Width);
        Assert.Equal(542.0, fit.Height);
        Assert.Equal(65.0, fit.Top);
        Assert.True(fit.Height < 660);
        Assert.True(fit.Top + fit.Height <= 672 + Epsilon);
    }

    [Test]
    public static void WindowFitYieldsMinimumToWorkAreaOnTinyScreen()
    {
        // 工作区比设计下限还小时，最小尺寸必须跟着降，否则 WPF 仍会强制 780×480 撑出屏幕。
        var fit = WindowFit.Fit(10, 20, 600, 420);

        Assert.Equal(600.0, fit.MinWidth);
        Assert.Equal(420.0, fit.MinHeight);
        Assert.Equal(600.0, fit.Width);
        Assert.Equal(420.0, fit.Height);
        Assert.Equal(10.0, fit.Left);
        Assert.Equal(20.0, fit.Top);
        Assert.True(fit.MinWidth <= 600 && fit.MinHeight <= 420);
    }

    [Test]
    public static void WindowFitTallWorkAreaKeepsAutoHeightCap()
    {
        var fit = WindowFit.Fit(100, 200, 3000, 2000);

        Assert.Equal(780.0, fit.MinWidth);
        Assert.Equal(480.0, fit.MinHeight);
        Assert.Equal(980.0, fit.Width);
        Assert.Equal(960.0, fit.Height);
        Assert.Equal(1110.0, fit.Left);
        Assert.Equal(720.0, fit.Top);
    }

    [Test]
    public static void WindowFitCentersWithinOffsetSecondaryMonitor()
    {
        // 副屏工作区的 Left/Top 不是 0：位置必须相对该工作区居中，且不能跑回主屏。
        var fit = WindowFit.Fit(2560, 100, 1097.142857142857, 569.1428571428572);

        Assert.True(fit.Left >= 2560);
        Assert.True(fit.Top >= 100);
        Assert.True(fit.Left + fit.Width <= 2560 + 1097.142857142857 + Epsilon);
        Assert.True(fit.Top + fit.Height <= 100 + 569.1428571428572 + Epsilon);
        Assert.True(Math.Abs(fit.Left - (2560 + (1097.142857142857 - fit.Width) / 2)) < Epsilon);
        Assert.True(Math.Abs(fit.Top - (100 + (569.1428571428572 - fit.Height) / 2)) < Epsilon);
    }

    [Test]
    public static void WindowFitAlwaysStaysInsideWorkAreaAcrossCommonDpiMatrix()
    {
        var resolutions = new (int Width, int Height)[]
        {
            (1366, 768), (1600, 900), (1920, 1080), (2560, 1440), (3840, 2160),
        };
        var scales = new[] { 1.0, 1.25, 1.5, 1.75, 2.0 };

        foreach (var (pixelWidth, pixelHeight) in resolutions)
        {
            foreach (var scale in scales)
            {
                var workWidth = pixelWidth / scale;
                var workHeight = (pixelHeight - 48 * scale) / scale;
                var fit = WindowFit.Fit(0, 0, workWidth, workHeight);
                var label = $"{pixelWidth}x{pixelHeight}@{scale:P0}";

                Assert.True(fit.MinWidth <= fit.Width + Epsilon, label + " 初始宽度不能小于最小宽度");
                Assert.True(fit.MinHeight <= fit.Height + Epsilon, label + " 初始高度不能小于最小高度");
                Assert.True(fit.MinWidth <= workWidth + Epsilon, label + " 最小宽度超出工作区");
                Assert.True(fit.MinHeight <= workHeight + Epsilon, label + " 最小高度超出工作区");
                Assert.True(fit.Width <= workWidth + Epsilon, label + " 初始宽度超出工作区");
                Assert.True(fit.Height <= workHeight + Epsilon, label + " 初始高度超出工作区");
                Assert.True(fit.Left >= -Epsilon && fit.Top >= -Epsilon, label + " 窗口位置跑到工作区外");
                Assert.True(fit.Left + fit.Width <= workWidth + Epsilon, label + " 右边缘超出工作区");
                Assert.True(fit.Top + fit.Height <= workHeight + Epsilon, label + " 下边缘超出工作区");
            }
        }
    }

    [Test]
    public static void WindowFitRejectsInvalidWorkArea()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFit.Fit(0, 0, 0, 500));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFit.Fit(0, 0, 500, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFit.Fit(0, 0, -1, 500));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFit.Fit(0, 0, double.NaN, 500));
        Assert.Throws<ArgumentOutOfRangeException>(() => WindowFit.Fit(0, 0, 500, double.PositiveInfinity));
    }
}
