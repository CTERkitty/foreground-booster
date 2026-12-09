using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Fb.App.ViewModels;

namespace Fb.App.Views;

public partial class MemoryPanelView : UserControl
{
    /// <summary>
    /// 液体胶囊的罐体宽度：**跟容器实际宽度走**（T38 起胶囊与上方三列数字平齐，不再是固定 214）。
    /// 拿不到实际宽度时回落到 214，避免首帧几何退化。
    /// </summary>
    private double TankWidth => TankHost is { ActualWidth: > 16 } host ? host.ActualWidth : 214.0;

    /// <summary>波浪带高度与振幅（DIP）。</summary>
    private const double WaveHeight = 22.0;
    private const double WaveAmplitude = 5.0;

    public MemoryPanelView()
    {
        InitializeComponent();

        // IsVisibleChanged 只会在可见性「变化」时触发；若首帧时 DataContext 还没就绪，
        // 这次通知会被丢掉，之后就一直按默认值 true 采样。Loaded 时按当前实际可见性补同步一次。
        Loaded += (_, _) =>
        {
            BuildLiquid();
            ApplyVisibility(IsVisible);
        };
    }

    /// <summary>
    /// 页面被切走时不再采样内存数字（分层窗口下每次刷新都会让整窗重新软件渲染一遍，
    /// 实测约占 1% 单核）。切回来时立刻补采一次，避免看到旧数字。
    /// </summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        ApplyVisibility(e.NewValue is true);
    }

    private void ApplyVisibility(bool visible)
    {
        if (DataContext is not MemoryPanelViewModel vm)
        {
            return;
        }

        vm.IsVisible = visible;
        if (visible)
        {
            vm.Tick();
        }
    }

    // ── T37：液体进度胶囊 ──────────────────────────────────────────────────
    //
    // 波浪是两条相位错开的填色正弦（宽 = 罐体两倍，高 22），横向线性平移循环：
    // 前浪 2.2s、后浪 3.1s（照设计模板的 lp-wave-f / lp-wave-b），方向相反。
    // 几何用代码生成而不是写死 Path 字符串：波长/振幅想调就调，也不用维护一长串坐标。

    private void BuildLiquid()
    {
        if (WaveFront is null || WaveBack is null)
        {
            return;
        }

        var width = TankWidth;
        WaveFront.Data = BuildWaveGeometry(width, phase: 0);
        WaveFrontShift.BeginAnimation(TranslateTransform.XProperty, Loop(-width, 2.2));

        WaveBack.Data = BuildWaveGeometry(width, phase: Math.PI);
        WaveBackShift.BeginAnimation(TranslateTransform.XProperty, Loop(0, 3.1, from: -width));

        BuildBubbles(width);
    }

    /// <summary>罐体尺寸变化（首次布局 / 窗口缩放）：重算裁剪圆角矩形并重建波浪与气泡。</summary>
    private void OnTankSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 16 || e.NewSize.Height <= 1)
        {
            return;
        }

        if (TankClip is not null)
        {
            TankClip.Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
        }

        BuildLiquid();
    }

    /// <summary>一条「填到底部」的正弦带：上边缘是正弦曲线，下边缘闭合到 WaveHeight。</summary>
    private static Geometry BuildWaveGeometry(double tankWidth, double phase)
    {
        var width = tankWidth * 2;
        var wavelength = tankWidth / 2.0; // 罐体宽里放两个波峰

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, WaveHeight), isFilled: true, isClosed: true);
            for (var x = 0.0; x <= width; x += 2.0)
            {
                var y = (WaveHeight / 2.0) - (WaveAmplitude * Math.Sin(((x / wavelength) * 2 * Math.PI) + phase));
                ctx.LineTo(new Point(x, y), isStroked: false, isSmoothJoin: false);
            }

            ctx.LineTo(new Point(width, WaveHeight), isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static DoubleAnimation Loop(double to, double seconds, double? from = null)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromSeconds(seconds),
            RepeatBehavior = RepeatBehavior.Forever,
        };

        if (from is { } start)
        {
            animation.From = start;
        }

        return animation;
    }

    /// <summary>三颗缓慢上浮的气泡（模板 lp-bubs）。位置按罐体宽度的百分比算，缩放时不会跑偏。</summary>
    private void BuildBubbles(double tankWidth)
    {
        if (BubbleLayer is null)
        {
            return;
        }

        BubbleLayer.Children.Clear();

        var specs = new (double Left, double Size, double Delay, double Duration)[]
        {
            (0.18, 5.0, 0.0, 2.1),
            (0.54, 3.5, 0.7, 1.8),
            (0.78, 4.0, 1.3, 2.3),
        };

        foreach (var (left, size, delay, duration) in specs)
        {
            var bubble = new Ellipse
            {
                Width = size,
                Height = size,
                Fill = new SolidColorBrush(Color.FromArgb(97, 255, 255, 255)),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
            };

            var translate = new TranslateTransform();
            bubble.RenderTransform = translate;
            Canvas.SetLeft(bubble, tankWidth * left);
            Canvas.SetBottom(bubble, 4);
            BubbleLayer.Children.Add(bubble);

            var rise = new DoubleAnimation(4, -44, TimeSpan.FromSeconds(duration))
            {
                BeginTime = TimeSpan.FromSeconds(delay),
                RepeatBehavior = RepeatBehavior.Forever,
            };
            translate.BeginAnimation(TranslateTransform.YProperty, rise);

            var fade = new DoubleAnimationUsingKeyFrames { RepeatBehavior = RepeatBehavior.Forever, BeginTime = TimeSpan.FromSeconds(delay) };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(0)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.65, KeyTime.FromPercent(0.25)));
            fade.KeyFrames.Add(new LinearDoubleKeyFrame(0.0, KeyTime.FromPercent(1)));
            bubble.BeginAnimation(UIElement.OpacityProperty, fade);
        }
    }
}
