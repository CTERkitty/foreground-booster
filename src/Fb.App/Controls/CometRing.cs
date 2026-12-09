using System;
using System.Windows;
using System.Windows.Media;

namespace Fb.App.Controls;

/// <summary>
/// 「彗星环」加载器（T37，改写自设计模板 comet-ring）：一道带渐隐尾巴的光沿圆环顺时针旋转，
/// 头部一颗高光亮点，圆心一枚微弱呼吸点。
///
/// <para>
/// <b>为什么自绘而不是 XAML 拼</b>：模板的尾巴是一条 <c>conic-gradient</c>（角向渐变），
/// WPF 没有对应画刷。这里用 <b>N 段渐隐圆弧</b>拼接近似那条角向渐变 —— 段数取 24 时
/// 相邻段的透明度差约 4%，肉眼已看不出分段（模板本身也是 250° 范围内渐变）。
/// </para>
///
/// <para>
/// 旋转由外部 Storyboard 推 <see cref="Angle"/>；圆心呼吸点由 <see cref="CorePulse"/> 推。
/// 两者都不在本类里起计时器，保持"控件只画、动画在 XAML"的分工。
/// </para>
/// </summary>
public sealed class CometRing : FrameworkElement
{
    /// <summary>整条光带的旋转角（度）。</summary>
    public static readonly DependencyProperty AngleProperty = DependencyProperty.Register(
        nameof(Angle), typeof(double), typeof(CometRing),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>光带颜色（主题键传入）。</summary>
    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(CometRing),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>轨道底色（内凹槽）。</summary>
    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(CometRing),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>圆心呼吸点的不透明度（0~1，由 Storyboard 推）。</summary>
    public static readonly DependencyProperty CorePulseProperty = DependencyProperty.Register(
        nameof(CorePulse), typeof(double), typeof(CometRing),
        new FrameworkPropertyMetadata(0.55, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>环带宽度（DIP）。</summary>
    public static readonly DependencyProperty RingThicknessProperty = DependencyProperty.Register(
        nameof(RingThickness), typeof(double), typeof(CometRing),
        new FrameworkPropertyMetadata(4.5, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>尾迹覆盖的角度（度）。模板是约 250°。</summary>
    private const double TailSweep = 250.0;

    /// <summary>尾迹分段数。24 段 × 约 10.4° —— 相邻段透明度差 &lt; 5%，看不出接缝。</summary>
    private const int TailSegments = 24;

    public CometRing()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    public double Angle
    {
        get => (double)GetValue(AngleProperty);
        set => SetValue(AngleProperty, value);
    }

    public Brush? AccentBrush
    {
        get => (Brush?)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public double CorePulse
    {
        get => (double)GetValue(CorePulseProperty);
        set => SetValue(CorePulseProperty, value);
    }

    public double RingThickness
    {
        get => (double)GetValue(RingThicknessProperty);
        set => SetValue(RingThicknessProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 12)
        {
            return;
        }

        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);
        var thickness = Math.Max(1.0, Math.Min(RingThickness, size * 0.12));
        var radius = (size / 2.0) - thickness;

        // ① 内凹槽：整圈淡色轨道
        if (TrackBrush is { } track)
        {
            dc.DrawEllipse(null, new Pen(track, thickness), center, radius, radius);
        }

        // ② 尾迹：N 段渐隐圆弧，从尾到头渐亮
        var accent = ResolveColor(AccentBrush, Colors.DeepSkyBlue);
        if (accent.A > 0)
        {
            var segSweep = TailSweep / TailSegments;
            for (var i = 0; i < TailSegments; i++)
            {
                var t = (i + 1) / (double)TailSegments;              // 0→1：尾 → 头
                var alpha = (byte)Math.Clamp(Math.Pow(t, 1.7) * 255.0, 0, 255);
                if (alpha < 3)
                {
                    continue;
                }

                var start = Angle - TailSweep + (segSweep * i);
                // 每段多画 1.5° 与下一段重叠，避免圆角接缝在低透明度下露出空隙
                var end = start + segSweep + 1.5;
                var arc = BuildArc(center, radius, start, end);
                var brush = new SolidColorBrush(Color.FromArgb(alpha, accent.R, accent.G, accent.B));
                brush.Freeze();
                var pen = new Pen(brush, thickness) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat };
                pen.Freeze();
                dc.DrawGeometry(null, pen, arc);
            }
        }

        // ③ 头部亮点：白心 + 同色柔晕（用两个同心圆近似 box-shadow 的双层光晕）
        var headAngle = Angle * Math.PI / 180.0;
        var head = new Point(center.X + (radius * Math.Cos(headAngle)), center.Y + (radius * Math.Sin(headAngle)));
        var halo = new SolidColorBrush(Color.FromArgb(90, accent.R, accent.G, accent.B));
        halo.Freeze();
        dc.DrawEllipse(halo, null, head, thickness * 1.9, thickness * 1.9);
        var core = new SolidColorBrush(Color.FromArgb(230, accent.R, accent.G, accent.B));
        core.Freeze();
        dc.DrawEllipse(core, null, head, thickness * 1.05, thickness * 1.05);
        dc.DrawEllipse(Brushes.White, null, head, thickness * 0.48, thickness * 0.48);

        // ④ 圆心呼吸点
        var pulse = Math.Clamp(CorePulse, 0, 1);
        var coreBrush = new SolidColorBrush(Color.FromArgb((byte)(pulse * 200), accent.R, accent.G, accent.B));
        coreBrush.Freeze();
        dc.DrawEllipse(coreBrush, null, center, thickness * 0.7, thickness * 0.7);
    }

    private static Color ResolveColor(Brush? brush, Color fallback) =>
        brush is SolidColorBrush solid ? solid.Color : fallback;

    /// <summary>构造一段圆弧几何（角度以度计，y 轴向下，顺时针为正）。</summary>
    private static Geometry BuildArc(Point center, double radius, double startDeg, double endDeg)
    {
        var start = PointOnCircle(center, radius, startDeg);
        var end = PointOnCircle(center, radius, endDeg);
        var isLarge = (endDeg - startDeg) >= 180.0;

        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(start, isFilled: false, isClosed: false);
            ctx.ArcTo(end, new Size(radius, radius), 0, isLarge, SweepDirection.Clockwise, isStroked: true, isSmoothJoin: true);
        }

        geometry.Freeze();
        return geometry;
    }

    private static Point PointOnCircle(Point center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180.0;
        return new Point(center.X + (radius * Math.Cos(radians)), center.Y + (radius * Math.Sin(radians)));
    }
}
