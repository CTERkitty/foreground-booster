using System;
using System.Windows;
using System.Windows.Media;

namespace Fb.App.Controls;

/// <summary>
/// 圆环进度（T38，进度下载按钮的外圈）：底轨 + 从 12 点顺时针扫过的进度弧。
///
/// <para>
/// <b>为什么自绘</b>：WPF 的 <c>Ellipse</c> 没有 <c>stroke-dashoffset</c>（模板用它做进度），
/// 要用 XAML 表达就得在 code-behind 里反复重算 <c>PathGeometry</c> 的 Data —— 那和自绘一样是代码，
/// 但多一层绑定与解析。自绘只依赖一个 0~1 的 <see cref="Progress"/>，外部用一条
/// <c>DoubleAnimation</c> 推它即可（820ms 走满，与模板一致）。
/// </para>
/// </summary>
public sealed class RingArc : FrameworkElement
{
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(RingArc),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ThicknessProperty = DependencyProperty.Register(
        nameof(Thickness), typeof(double), typeof(RingArc),
        new FrameworkPropertyMetadata(3.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush), typeof(Brush), typeof(RingArc),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty ProgressBrushProperty = DependencyProperty.Register(
        nameof(ProgressBrush), typeof(Brush), typeof(RingArc),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public RingArc()
    {
        IsHitTestVisible = false;
        SnapsToDevicePixels = false;
    }

    /// <summary>进度 0~1。</summary>
    public double Progress
    {
        get => (double)GetValue(ProgressProperty);
        set => SetValue(ProgressProperty, value);
    }

    public double Thickness
    {
        get => (double)GetValue(ThicknessProperty);
        set => SetValue(ThicknessProperty, value);
    }

    public Brush? TrackBrush
    {
        get => (Brush?)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    public Brush? ProgressBrush
    {
        get => (Brush?)GetValue(ProgressBrushProperty);
        set => SetValue(ProgressBrushProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size < 8)
        {
            return;
        }

        var thickness = Math.Max(1.0, Math.Min(Thickness, size * 0.16));
        var center = new Point(ActualWidth / 2.0, ActualHeight / 2.0);
        var radius = (size / 2.0) - (thickness / 2.0) - 1.0;

        if (TrackBrush is { } track)
        {
            dc.DrawEllipse(null, new Pen(track, thickness), center, radius, radius);
        }

        var progress = Math.Clamp(Progress, 0, 1);
        if (progress <= 0.001 || ProgressBrush is not { } accent)
        {
            return;
        }

        // 从 12 点（-90°）顺时针扫过 progress 圈
        var start = -90.0;
        var end = start + (360.0 * progress);
        var geometry = BuildArc(center, radius, start, end);
        var pen = new Pen(accent, thickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        pen.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }

    private static Geometry BuildArc(Point center, double radius, double startDeg, double endDeg)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            var start = PointOnCircle(center, radius, startDeg);
            ctx.BeginFigure(start, isFilled: false, isClosed: false);

            var sweep = endDeg - startDeg;
            if (sweep >= 359.9)
            {
                // 整圈：两段半圆拼接（ArcSegment 单段画不出 360°）
                var mid = PointOnCircle(center, radius, startDeg + 180);
                var end = PointOnCircle(center, radius, startDeg + 359.9);
                ctx.ArcTo(mid, new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, true);
                ctx.ArcTo(end, new Size(radius, radius), 0, false, SweepDirection.Clockwise, true, true);
            }
            else
            {
                var end = PointOnCircle(center, radius, endDeg);
                ctx.ArcTo(end, new Size(radius, radius), 0, sweep > 180.0, SweepDirection.Clockwise, true, true);
            }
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
