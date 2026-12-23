using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Fb.App.Controls;

/// <summary>
/// 主控胶囊按钮的「流光」光层（T34）。
///
/// <para>
/// 只画光，不画底色：底色与描边仍由模板里的 <c>Capsule</c> Border 负责，所以深浅两套主题、
/// 开启/关闭两种底色（<c>ChipBrush</c> / <c>AccentGradient</c>）都不需要在这里重复判断 ——
/// 光层只是叠在它们上面的一圈亮边。
/// </para>
///
/// <para>
/// <b>为什么只有切边发光</b>：光被限制在「胶囊外轮廓 减去 内缩 <see cref="RimThickness"/> 的内胶囊」
/// 这一圈里（下称"切边环"），中心区域完全不参与，所以不会整块发亮。
/// </para>
///
/// <para>
/// <b>为什么不用 Clip / 不用 Effect</b>（两个坑都踩过，见 v1.2.28 与 T33）：
/// </para>
/// <list type="number">
/// <item><description>
/// 没有用 <c>DrawingContext.PushClip</c> 做切边环：WPF 的 clip 是二值遮罩，胶囊两端的半圆弧上
/// 会出硬阶梯。这里改成把每个光形与切边环做一次 <see cref="CombinedGeometry"/>（Intersect）求交，
/// 再把结果**当几何体填充** —— 填充边缘天然抗锯齿，与 <c>FloatingDockItemVisual</c> 用
/// <c>CombinedGeometry(Exclude)</c> 做透镜挖孔是同一手法。
/// </description></item>
/// <item><description>
/// 没有用 <c>BlurEffect</c>：分层窗口（<c>AllowsTransparency="True"</c>）整窗软件渲染，
/// Effect 会把子树栅格化到元素矩形并每帧重做一次卷积 —— 这个按钮是常驻动画，
/// 那样等于给一个后台工具挂上一份常亮的模糊开销。柔边全部交给渐变画刷（<see cref="RadialGradientBrush"/> /
/// <see cref="LinearGradientBrush"/>），观感等价而开销只剩一次几何填充。
/// </description></item>
/// </list>
///
/// <para>
/// 动画本身不在这里驱动：<see cref="SweepAngle"/> 与 <see cref="SlideProgress"/> 由
/// <c>App.xaml</c> 里 CapsuleToggle 模板的 Storyboard 推，参数照搬设计模板
/// （光片 3s 来回、楔形 6s 转一圈且 15/35/65/85% 处有停顿）。
/// </para>
/// </summary>
public sealed class CapsuleShimmer : FrameworkElement
{
    /// <summary>楔形（扇面）当前角度，单位度。对应模板 <c>.sh-spin</c> 的 <c>0deg → 360deg</c>。</summary>
    public static readonly DependencyProperty SweepAngleProperty = DependencyProperty.Register(
        nameof(SweepAngle), typeof(double), typeof(CapsuleShimmer),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>光片沿切边滑动的位置：0 = 最左，1 = 最右。对应模板 <c>.sh-slide</c> 的 <c>translate(100cqw - 100%, 0)</c>。</summary>
    public static readonly DependencyProperty SlideProgressProperty = DependencyProperty.Register(
        nameof(SlideProgress), typeof(double), typeof(CapsuleShimmer),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 光色。由模板以 <c>DynamicResource</c> 传入（深浅两套各一个键），本类只在此基础上调 alpha ——
    /// 这样换主题时光色跟着走，颜色本身不在这里写死。
    /// </summary>
    public static readonly DependencyProperty LightBrushProperty = DependencyProperty.Register(
        nameof(LightBrush), typeof(Brush), typeof(CapsuleShimmer),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 切边光带的宽度（DIP）。设计模板用 1.4px 的底板露出切边，但那是 48px 高的按钮；
    /// 本项目按钮高 76，取 3 才能保持同样的"一圈亮边"比例（1.4/48 ≈ 3/76 偏保守，实测 3 更清楚）。
    /// </summary>
    public static readonly DependencyProperty RimThicknessProperty = DependencyProperty.Register(
        nameof(RimThickness), typeof(double), typeof(CapsuleShimmer),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>楔形张角，单位度。模板 <c>--sh-spread: 90deg</c>。</summary>
    public static readonly DependencyProperty SpreadDegreesProperty = DependencyProperty.Register(
        nameof(SpreadDegrees), typeof(double), typeof(CapsuleShimmer),
        new FrameworkPropertyMetadata(90.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// 是否绘制流光（T34）。false 时 <see cref="OnRender"/> 直接返回，整层**零绘制**——
    /// 不只是视觉上隐掉，连几何布尔运算都不做。关闭引擎（正在恢复改动）期间用它停掉流光：
    /// 用户明确要求那一刻不要跑流光动画，而且恢复阶段本来就在做大量写盘/恢复，不该再叠绘制开销。
    /// </summary>
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(
        nameof(IsActive), typeof(bool), typeof(CapsuleShimmer),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>光片最大亮度（0~1）。模板里光片是纯白、只靠底板遮住中间；这里切边环已经很窄，0.55 更耐看。</summary>
    public static readonly DependencyProperty PlateOpacityProperty = DependencyProperty.Register(
        nameof(PlateOpacity), typeof(double), typeof(CapsuleShimmer),
        new FrameworkPropertyMetadata(0.55, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>楔形最大亮度（0~1）。</summary>
    public static readonly DependencyProperty SweepOpacityProperty = DependencyProperty.Register(
        nameof(SweepOpacity), typeof(double), typeof(CapsuleShimmer),
        new FrameworkPropertyMetadata(0.85, FrameworkPropertyMetadataOptions.AffectsRender));

    // 切边环缓存：只在尺寸/带宽变化时重建，动画期间每帧直接复用。
    private Geometry? _ring;
    private double _ringWidth;
    private double _ringHeight;
    private double _ringRim;

    public CapsuleShimmer()
    {
        // 纯装饰层：不参与命中测试，也不参与布局测量（尺寸永远由按钮给）。
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
        Focusable = false;

        // T34：流光动画原先由 App.xaml CapsuleToggle 模板里的 EventTrigger 驱动，
        // 但那里的 Storyboard.TargetName="Shimmer" 在 Loaded 广播时解析不到模板 NameScope，
        // 抛 InvalidOperationException 直接把应用打崩。改为控件自身 Loaded 时启动——
        // 参数（6s 匀速转一圈 / 3s 来回光片 / 30fps）原样保留。
        Loaded += (_, _) => StartShimmerAnimations();
    }

    /// <summary>
    /// 启动两条流光动画：楔形匀速转一圈（6s）、光片沿切边来回滑（3s，QuadraticEase）。
    /// 两者都是 Forever 循环。<see cref="IsActive"/> 为 false 时 <see cref="OnRender"/> 直接返回，
    /// 动画本身不产生视觉开销。
    /// </summary>
    private void StartShimmerAnimations()
    {
        var sweep = new DoubleAnimation
        {
            From = 0.0,
            To = 360.0,
            Duration = TimeSpan.FromSeconds(6.0),
            RepeatBehavior = RepeatBehavior.Forever,
        };
        Timeline.SetDesiredFrameRate(sweep, 30);
        BeginAnimation(SweepAngleProperty, sweep);

        var slide = new DoubleAnimation
        {
            From = 0.0,
            To = 1.0,
            Duration = TimeSpan.FromSeconds(3.0),
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseInOut },
        };
        Timeline.SetDesiredFrameRate(slide, 30);
        BeginAnimation(SlideProgressProperty, slide);
    }

    public double SweepAngle
    {
        get => (double)GetValue(SweepAngleProperty);
        set => SetValue(SweepAngleProperty, value);
    }

    public double SlideProgress
    {
        get => (double)GetValue(SlideProgressProperty);
        set => SetValue(SlideProgressProperty, value);
    }

    public Brush? LightBrush
    {
        get => (Brush?)GetValue(LightBrushProperty);
        set => SetValue(LightBrushProperty, value);
    }

    public double RimThickness
    {
        get => (double)GetValue(RimThicknessProperty);
        set => SetValue(RimThicknessProperty, value);
    }

    public double SpreadDegrees
    {
        get => (double)GetValue(SpreadDegreesProperty);
        set => SetValue(SpreadDegreesProperty, value);
    }

    public bool IsActive
    {
        get => (bool)GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    public double PlateOpacity
    {
        get => (double)GetValue(PlateOpacityProperty);
        set => SetValue(PlateOpacityProperty, value);
    }

    public double SweepOpacity
    {
        get => (double)GetValue(SweepOpacityProperty);
        set => SetValue(SweepOpacityProperty, value);
    }

    /// <summary>
    /// 铺满按钮内部（Grid 里 Stretch 的子元素本来就会拿到整个格子，这里显式返回可用尺寸，
    /// 免得 DesiredSize 为 0 时在某些布局下被压扁）。
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        return new Size(
            double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width,
            double.IsInfinity(availableSize.Height) ? 0 : availableSize.Height);
    }

    protected override void OnRender(DrawingContext dc)
    {
        // T34：关闭引擎（正在恢复改动）期间整层不画——零几何运算、零绘制。
        if (!IsActive)
        {
            return;
        }

        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 8 || height < 8)
        {
            return;
        }

        if (LightBrush is not { } light)
        {
            return;
        }

        var color = light is SolidColorBrush solid ? solid.Color : Colors.White;
        if (color.A == 0)
        {
            return;
        }

        // 胶囊：圆角半径 = 高度的一半（76 高 → 38，与模板 border-radius:99px 的"药丸"同形）。
        var radius = height / 2.0;
        var rim = Math.Max(0.5, Math.Min(RimThickness, radius * 0.6));
        var ring = GetRingGeometry(width, height, radius, rim);

        // ---- ① 光片：直径 = 按钮高度的一块亮斑，沿切边从左滑到右（模板 .sh-slide，正方形 = 高）----
        var plateOpacity = Clamp01(PlateOpacity);
        if (plateOpacity > 0.001)
        {
            var travel = Math.Max(0.0, width - height);
            var centerX = radius + Clamp01(SlideProgress) * travel;
            var center = new Point(centerX, radius);

            // 亮斑本身要比切边环宽，才能让整条边都吃到光；柔边靠径向渐变，不靠模糊。
            var plateRadius = Math.Max(radius, rim * 2.2);
            var plate = new EllipseGeometry(center, plateRadius, plateRadius);
            plate.Freeze();

            var plateBrush = new RadialGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = center,
                GradientOrigin = center,
                RadiusX = plateRadius,
                RadiusY = plateRadius,
            };
            plateBrush.GradientStops.Add(new GradientStop(WithAlpha(color, 1.0 * plateOpacity), 0.0));
            plateBrush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.55 * plateOpacity), 0.55));
            plateBrush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.0), 1.0));
            plateBrush.Freeze();

            dc.DrawGeometry(plateBrush, null, Intersect(plate, ring));
        }

        // ---- ② 楔形：90° 扇面绕按钮中心转，转到哪就把切边的哪一段点亮（模板 .sh-spin）----
        var sweepOpacity = Clamp01(SweepOpacity);
        if (sweepOpacity > 0.001)
        {
            var pivot = new Point(width / 2.0, height / 2.0);
            // 半径要盖住整个胶囊（最远点是左右两个端点，距离 = 宽/2），再留一倍余量让扇形边缘落到切边环之外。
            var reach = Math.Max(width, height) * 0.75;
            var endAngle = SweepAngle;
            var startAngle = endAngle - Math.Max(10.0, SpreadDegrees);

            var sector = BuildSector(pivot, reach, startAngle, endAngle);
            var tail = PointOnCircle(pivot, reach, startAngle);
            var head = PointOnCircle(pivot, reach, endAngle);

            // 沿"尾 → 头"方向做一条绝对坐标渐变：尾部透明、头部最亮，等效于 conic 渐变的
            // "transparent 0 → #fff 90deg → transparent"（角向极坐标渐变 WPF 没有，
            // 用一条弦上的线性渐变近似，观感是同一道拖尾光）。
            var sweepBrush = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = tail,
                EndPoint = head,
            };
            sweepBrush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.0), 0.0));
            sweepBrush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.45 * sweepOpacity), 0.40));
            sweepBrush.GradientStops.Add(new GradientStop(WithAlpha(color, 1.0 * sweepOpacity), 0.92));
            sweepBrush.GradientStops.Add(new GradientStop(WithAlpha(color, 0.55 * sweepOpacity), 1.0));
            sweepBrush.Freeze();

            dc.DrawGeometry(sweepBrush, null, Intersect(sector, ring));
        }
    }

    /// <summary>
    /// 切边环 = 胶囊外轮廓 − 内缩 <paramref name="rim"/> 的内胶囊。
    /// 尺寸不变时只算一次（Exclude 是几何布尔运算，虽然不贵但没必要每帧做）。
    /// </summary>
    private Geometry GetRingGeometry(double width, double height, double radius, double rim)
    {
        if (_ring is not null
            && Math.Abs(_ringWidth - width) < 0.01
            && Math.Abs(_ringHeight - height) < 0.01
            && Math.Abs(_ringRim - rim) < 0.01)
        {
            return _ring;
        }

        var outer = new RectangleGeometry(new Rect(0, 0, width, height), radius, radius);
        var innerWidth = Math.Max(1.0, width - (2 * rim));
        var innerHeight = Math.Max(1.0, height - (2 * rim));
        var innerRadius = Math.Max(0.5, radius - rim);
        var inner = new RectangleGeometry(new Rect(rim, rim, innerWidth, innerHeight), innerRadius, innerRadius);
        inner.Freeze();
        outer.Freeze();

        var ring = new CombinedGeometry(GeometryCombineMode.Exclude, outer, inner);
        ring.Freeze();

        _ring = ring;
        _ringWidth = width;
        _ringHeight = height;
        _ringRim = rim;
        return ring;
    }

    private static Geometry Intersect(Geometry shape, Geometry clip)
    {
        var result = new CombinedGeometry(GeometryCombineMode.Intersect, shape, clip);
        result.Freeze();
        return result;
    }

    /// <summary>从 <paramref name="startAngle"/> 扫到 <paramref name="endAngle"/> 的扇面（角度为度，顺时针为正，y 轴向下）。</summary>
    private static Geometry BuildSector(Point pivot, double reach, double startAngle, double endAngle)
    {
        var startPoint = PointOnCircle(pivot, reach, startAngle);
        var endPoint = PointOnCircle(pivot, reach, endAngle);
        var isLargeArc = endAngle - startAngle >= 180.0;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(pivot, isFilled: true, isClosed: true);
            ctx.LineTo(startPoint, isStroked: false, isSmoothJoin: false);
            ctx.ArcTo(endPoint, new Size(reach, reach), 0, isLargeArc, SweepDirection.Clockwise,
                isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point PointOnCircle(Point center, double radius, double angleDegrees)
    {
        var radians = angleDegrees * Math.PI / 180.0;
        return new Point(center.X + (radius * Math.Cos(radians)), center.Y + (radius * Math.Sin(radians)));
    }

    private static Color WithAlpha(Color color, double alphaScale)
    {
        var a = Math.Clamp((int)Math.Round(color.A * Clamp01(alphaScale)), 0, 255);
        return Color.FromArgb((byte)a, color.R, color.G, color.B);
    }

    private static double Clamp01(double value) => value < 0 ? 0 : value > 1 ? 1 : value;
}
