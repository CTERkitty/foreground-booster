using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Fb.App.Controls;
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
            HookCleanAnimation();
        };

        DataContextChanged += (_, _) => HookCleanAnimation();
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

    // ── T41：清理按钮动画（代码驱动）───────────────────────────────────────
    //
    // 为什么全部写在代码里，而不是 XAML 触发器（改造时逐项实测的结论）：
    //   ① ControlTemplate.Triggers 的 DataTrigger 的 **Setter 会生效**（把胶囊染红验证过），
    //      但同一触发器的 **EnterActions 里的 Storyboard 不执行** —— 文字不淡出、环不出现、尺寸不变；
    //   ② Body.Width 是模板本地值，Trigger Setter 改不动；
    //   ③ Style.Triggers 里无 TargetName 的 Width 动画作用于模板根，同样无效。
    // 直接对模板元素 BeginAnimation 是唯一稳定可验证的路。
    //
    // 时间线与设计模板 download-ring 一致：
    //   收缩 580ms 弹簧 → 环淡入 260ms + 放大 (.84→1) → 环走满 820ms
    //   → 成功色 + 白勾一笔画 → 停 1.18s（VM 侧）→ 舒展回胶囊 580ms

    private MemoryPanelViewModel? _cleanVm;
    private bool _cleanPartResolved;

    private Grid? _shell;
    private Grid? _body;
    private Border? _capsule;
    private Ellipse? _circle;
    private RingArc? _ring;
    private ScaleTransform? _ringScale;
    private FrameworkElement? _label;
    private Path? _check;
    private ScaleTransform? _checkScale;
    private ScaleTransform? _pressScale;

    private void HookCleanAnimation()
    {
        if (DataContext is not MemoryPanelViewModel vm)
        {
            return;
        }

        if (!ReferenceEquals(vm, _cleanVm))
        {
            if (_cleanVm is not null)
            {
                _cleanVm.PropertyChanged -= OnCleanVmPropertyChanged;
            }

            _cleanVm = vm;
            _cleanVm.PropertyChanged += OnCleanVmPropertyChanged;
        }

        ResolveCleanParts();
        ApplyCleanState(animate: false);
    }

    private void OnCleanVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MemoryPanelViewModel.IsCleaning)
            or nameof(MemoryPanelViewModel.CleanJustFinished))
        {
            ApplyCleanState(animate: true);
        }
    }

    /// <summary>取模板部件。模板换掉或还没应用时返回 false，下次状态变化会再试。</summary>
    private bool ResolveCleanParts()
    {
        if (_cleanPartResolved &&
            _body is not null && _capsule is not null && _circle is not null && _ring is not null)
        {
            return true;
        }

        CleanButton.ApplyTemplate();

        _shell = CleanButton.Template?.FindName("Shell", CleanButton) as Grid;
        _body = CleanButton.Template?.FindName("Body", CleanButton) as Grid;
        _capsule = CleanButton.Template?.FindName("Capsule", CleanButton) as Border;
        _circle = CleanButton.Template?.FindName("Circle", CleanButton) as Ellipse;
        _ring = CleanButton.Template?.FindName("Ring", CleanButton) as RingArc;
        _label = CleanButton.Template?.FindName("Label", CleanButton) as FrameworkElement;
        _check = CleanButton.Template?.FindName("Check", CleanButton) as Path;
        _ringScale = CleanButton.Template?.FindName("RingScale", CleanButton) as ScaleTransform;
        _checkScale = CleanButton.Template?.FindName("CheckScale", CleanButton) as ScaleTransform;
        _pressScale = CleanButton.Template?.FindName("PressScale", CleanButton) as ScaleTransform;

        _cleanPartResolved = _body is not null && _capsule is not null && _circle is not null && _ring is not null;
        return _cleanPartResolved;
    }

    /// <summary>按当前 VM 状态落到对应形态。<paramref name="animate"/> = false 时瞬间落位（首帧）。</summary>
    private void ApplyCleanState(bool animate)
    {
        if (!ResolveCleanParts())
        {
            Debug.WriteLine("[clean-anim] 模板部件未取到，跳过");
            return;
        }

        var vm = _cleanVm;
        var cleaning = vm?.IsCleaning == true;
        var done = vm?.CleanJustFinished == true;

        if (done)
        {
            PlayDone(animate);
        }
        else if (cleaning)
        {
            PlayCleaning(animate);
        }
        else
        {
            PlayIdle(animate);
        }
    }

    private void PlayCleaning(bool animate)
    {
        var ms = animate ? 1.0 : 0.0;

        Animate(_body!, FrameworkElement.WidthProperty, 58, 580 * ms, Spring(ms));
        Animate(_body!, FrameworkElement.HeightProperty, 58, 580 * ms, Spring(ms));
        Animate(_label!, UIElement.OpacityProperty, 0, 180 * ms);
        Animate(_capsule!, UIElement.OpacityProperty, 0, 340 * ms);
        Animate(_circle!, UIElement.OpacityProperty, 1, 340 * ms);
        Animate(_check!, UIElement.OpacityProperty, 0, 120 * ms);
        Animate(_check!, Shape.StrokeDashOffsetProperty, 20, 120 * ms);
        Animate(_checkScale!, ScaleTransform.ScaleXProperty, 1, 120 * ms);
        Animate(_checkScale!, ScaleTransform.ScaleYProperty, 1, 120 * ms);
        Animate(_ring!, UIElement.OpacityProperty, 1, 260 * ms, beginMs: 200 * ms);
        Animate(_ringScale!, ScaleTransform.ScaleXProperty, 1, 480 * ms, Spring(ms), 200 * ms);
        Animate(_ringScale!, ScaleTransform.ScaleYProperty, 1, 480 * ms, Spring(ms), 200 * ms);
        Animate(_ring!, RingArc.ProgressProperty, 1, 820 * ms, new CubicEase { EasingMode = EasingMode.EaseInOut }, 280 * ms);

        // 清理中圆底用中性色（成功色只在完成态出现）
        _circle!.Fill = (Brush)FindResource("ChipBrush");
        _circle.Stroke = (Brush)FindResource("ControlBorderBrush");
    }

    private void PlayDone(bool animate)
    {
        var ms = animate ? 1.0 : 0.0;

        Animate(_body!, FrameworkElement.WidthProperty, 58, 160 * ms);
        Animate(_body!, FrameworkElement.HeightProperty, 58, 160 * ms);
        Animate(_label!, UIElement.OpacityProperty, 0, 120 * ms);
        Animate(_capsule!, UIElement.OpacityProperty, 0, 120 * ms);
        Animate(_circle!, UIElement.OpacityProperty, 1, 120 * ms);
        Animate(_ring!, UIElement.OpacityProperty, 0, 300 * ms);
        Animate(_ringScale!, ScaleTransform.ScaleXProperty, 1.2, 460 * ms);
        Animate(_ringScale!, ScaleTransform.ScaleYProperty, 1.2, 460 * ms);
        Animate(_check!, UIElement.OpacityProperty, 1, 120 * ms, beginMs: 30 * ms);
        Animate(_checkScale!, ScaleTransform.ScaleXProperty, 1, 500 * ms, Spring(ms), 30 * ms);
        Animate(_checkScale!, ScaleTransform.ScaleYProperty, 1, 500 * ms, Spring(ms), 30 * ms);
        Animate(_check!, Shape.StrokeDashOffsetProperty, 0, 300 * ms, new CubicEase { EasingMode = EasingMode.EaseOut }, 40 * ms);

        var success = (Brush)FindResource("SuccessBrush");
        _circle!.Fill = success;
        _circle.Stroke = success;
    }

    private void PlayIdle(bool animate)
    {
        var ms = animate ? 1.0 : 0.0;

        Animate(_body!, FrameworkElement.WidthProperty, 144, 580 * ms, Spring(ms));
        Animate(_body!, FrameworkElement.HeightProperty, 52, 580 * ms, Spring(ms));
        Animate(_label!, UIElement.OpacityProperty, 1, 260 * ms, beginMs: 200 * ms);
        Animate(_capsule!, UIElement.OpacityProperty, 1, 260 * ms, beginMs: 200 * ms);
        Animate(_circle!, UIElement.OpacityProperty, 0, 180 * ms);
        Animate(_ring!, UIElement.OpacityProperty, 0, 180 * ms);
        Animate(_ringScale!, ScaleTransform.ScaleXProperty, 1, 180 * ms);
        Animate(_ringScale!, ScaleTransform.ScaleYProperty, 1, 180 * ms);
        Animate(_ring!, RingArc.ProgressProperty, 0, 160 * ms);
        Animate(_check!, UIElement.OpacityProperty, 0, 160 * ms);
        Animate(_check!, Shape.StrokeDashOffsetProperty, 20, 160 * ms);
        Animate(_checkScale!, ScaleTransform.ScaleXProperty, 1, 160 * ms);
        Animate(_checkScale!, ScaleTransform.ScaleYProperty, 1, 160 * ms);

        _circle!.Fill = (Brush)FindResource("ChipBrush");
        _circle.Stroke = (Brush)FindResource("ControlBorderBrush");
    }

    /// <summary>往目标属性上叠一个新动画。durationMs = 0 表示立刻落位（首帧/关闭动效）。</summary>
    private static void Animate(
        DependencyObject target,
        DependencyProperty property,
        double to,
        double durationMs,
        IEasingFunction? ease = null,
        double beginMs = 0)
    {
        var animation = new DoubleAnimation
        {
            To = to,
            Duration = TimeSpan.FromMilliseconds(Math.Max(0, durationMs)),
            EasingFunction = ease,
            BeginTime = TimeSpan.FromMilliseconds(Math.Max(0, beginMs)),
            FillBehavior = FillBehavior.HoldEnd,
        };

        switch (target)
        {
            case UIElement ui:
                ui.BeginAnimation(property, animation);
                break;
            case Animatable animatable:
                animatable.BeginAnimation(property, animation);
                break;
            default:
                throw new ArgumentException("目标不是可动画对象", nameof(target));
        }
    }

    private static BackEase Spring(double scale) => new()
    {
        EasingMode = EasingMode.EaseOut,
        Amplitude = 0.45,
    };

    // ── T37：液体进度胶囊 ──────────────────────────────────────────────────
    //
    // 波浪是两条相位错开的填色正弦（宽 = 罐体两倍，高 22），横向线性平移循环：
    // 前浪 2.2s、后浪 3.1s（照设计模板 lp-wave-f / lp-wave-b），方向相反。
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