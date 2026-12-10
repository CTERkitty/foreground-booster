using System;
using System.Diagnostics;
using System.Windows.Media;

namespace Fb.App.Controls;

/// <summary>
/// 设计模板里 CSS <c>cubic-bezier(x1,y1,x2,y2)</c> 缓动的精确实现（牛顿迭代 + 二分保底）。
///
/// <para>
/// <b>为什么不用 WPF 自带的 EasingFunction</b>：WPF 只有 <see cref="BackEase"/> /
/// <see cref="ElasticEase"/> 这类"形状固定、幅度可调"的缓动，无法表达模板里
/// <c>cubic-bezier(.3,1.45,.5,1)</c>「前段冲过头 1.45、再回落」这种具体控制点。
/// 而本任务的红线是「不要改模板的动画数值（时长、缓动、位移量）」——
/// 所以这里把 CSS 的三次贝塞尔**原样**解出来。WPF 的
/// <c>SplineDoubleKeyFrame</c> 同样接受 KeySpline 控制点，但它是关键帧而不是
/// 「整条动画的缓动」，对多点关键帧（如墨点的 0/.55/1 三段）无法表达 CSS 语义。
/// </para>
/// </summary>
internal static class CssEase
{
    /// <summary>CSS 默认缓动 <c>ease</c> = <c>cubic-bezier(.25,.1,.25,1)</c>。</summary>
    public const double DefaultX1 = 0.25, DefaultY1 = 0.1, DefaultX2 = 0.25, DefaultY2 = 1.0;

    /// <summary>求 <c>cubic-bezier(x1,y1,x2,y2)</c> 在时间进度 <paramref name="progress"/>（0~1）处的值。</summary>
    public static double Bezier(double x1, double y1, double x2, double y2, double progress)
    {
        if (progress <= 0.0)
        {
            return 0.0;
        }

        if (progress >= 1.0)
        {
            return 1.0;
        }

        var t = SolveParameter(x1, x2, progress);
        var mt = 1.0 - t;

        // y(t) = 3(1-t)²t·y1 + 3(1-t)t²·y2 + t³（端点 0 与 1 的项已省略）
        return (3.0 * mt * mt * t * y1) + (3.0 * mt * t * t * y2) + (t * t * t);
    }

    /// <summary>CSS 默认缓动 <c>ease</c>。</summary>
    public static double Default(double progress) => Bezier(DefaultX1, DefaultY1, DefaultX2, DefaultY2, progress);

    /// <summary>给定时间进度反解贝塞尔参数 t（x(t) 单调递增，故可解）。</summary>
    private static double SolveParameter(double x1, double x2, double x)
    {
        // x(t) = 3(1-t)²t·x1 + 3(1-t)t²·x2 + t³
        double BezierX(double t)
        {
            var mt = 1.0 - t;
            return (3.0 * mt * mt * t * x1) + (3.0 * mt * t * t * x2) + (t * t * t);
        }

        // ① 牛顿迭代（收敛快，绝大多数控制点 4~6 次即可）
        var guess = x;
        for (var i = 0; i < 8; i++)
        {
            var error = BezierX(guess) - x;
            if (Math.Abs(error) < 1e-6)
            {
                return guess;
            }

            var mt = 1.0 - guess;
            // dx/dt = 3(1-t)²x1 + 6(1-t)t(x2-x1) + 3t²(1-x2)
            var derivative = (3.0 * mt * mt * x1) + (6.0 * mt * guess * (x2 - x1)) + (3.0 * guess * guess * (1.0 - x2));
            if (Math.Abs(derivative) < 1e-9)
            {
                break;
            }

            guess -= error / derivative;
        }

        // ② 二分保底（控制点极端时牛顿可能越界）
        double low = 0.0, high = 1.0;
        guess = Math.Clamp(guess, 0.0, 1.0);
        for (var i = 0; i < 40; i++)
        {
            var value = BezierX(guess);
            if (Math.Abs(value - x) < 1e-6)
            {
                return guess;
            }

            if (value < x)
            {
                low = guess;
            }
            else
            {
                high = guess;
            }

            guess = (low + high) * 0.5;
        }

        return guess;
    }
}

/// <summary>
/// 逐帧泵：只在「确实有东西在动」时订阅 <see cref="CompositionTarget.Rendering"/>，
/// 静止后立刻退订，避免常驻帧回调把整窗拖进无谓重绘（本项目是分层窗口，重绘很贵）。
/// </summary>
internal sealed class FramePump
{
    private readonly Action<double> _onFrame;
    private bool _hooked;
    private TimeSpan _last = TimeSpan.MinValue;

    public FramePump(Action<double> onFrame)
    {
        _onFrame = onFrame;
    }

    /// <summary>是否正在逐帧回调。</summary>
    public bool Running => _hooked;

    /// <summary>开始（或继续）逐帧回调。重复调用无副作用。</summary>
    public void Run()
    {
        if (_hooked)
        {
            return;
        }

        _hooked = true;
        _last = TimeSpan.MinValue;
        CompositionTarget.Rendering += OnRendering;
    }

    /// <summary>停止逐帧回调。在回调内部调用同样安全。</summary>
    public void Stop()
    {
        if (!_hooked)
        {
            return;
        }

        _hooked = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        var now = e is RenderingEventArgs args ? args.RenderingTime : _last;
        var dtMs = 0.0;
        if (_last != TimeSpan.MinValue && now > _last)
        {
            // 卡顿/断点后的巨大 dt 钳到 50ms：动画最多"慢一拍"，不会跳变。
            dtMs = Math.Min((now - _last).TotalMilliseconds, 50.0);
        }

        _last = now;
        _onFrame(dtMs);
    }
}

/// <summary>
/// 多点关键帧求值工具：把 CSS <c>@keyframes</c>（offset + value 对）在**已缓动**的进度上
/// 做分段线性插值。
///
/// <para>
/// <b>为什么这样才对</b>：Web Animations 的 <c>easing</c> 作用在整个迭代进度上，
/// 关键帧之间默认线性。所以正确顺序是「先缓动总进度 → 再在关键帧间隔里线性插值」，
/// 不是"每段各用一次缓动"（后者会让 <c>cubic-bezier(.3,.7,.4,1)</c> 这类曲线跑三次，
/// 手感明显不同）。本类就是前一种语义。
/// </para>
/// </summary>
internal static class KeyFrames
{
    /// <summary>在已缓动进度 <paramref name="p"/> 上按 offsets/values 分段线性取值。</summary>
    public static double Sample(ReadOnlySpan<double> offsets, ReadOnlySpan<double> values, double p)
    {
        if (offsets.Length == 0 || values.Length == 0)
        {
            return 0.0;
        }

        if (p <= offsets[0])
        {
            return values[0];
        }

        for (var i = 1; i < offsets.Length; i++)
        {
            if (p > offsets[i])
            {
                continue;
            }

            var span = offsets[i] - offsets[i - 1];
            if (span <= 1e-9)
            {
                return values[i];
            }

            var local = (p - offsets[i - 1]) / span;
            return values[i - 1] + ((values[i] - values[i - 1]) * local);
        }

        return values[values.Length - 1];
    }
}

/// <summary>
/// 一个「从 from 到 to」的时长型补间：由 <see cref="DialKnob"/> / <see cref="InkSwitch"/>
/// 的自绘帧回调推进。模板里的每个 CSS <c>transition</c>/<c>animation</c> 都对应一个实例。
/// </summary>
internal struct Tween
{
    private const double Never = double.NegativeInfinity;

    /// <summary>起点值。</summary>
    public double From;

    /// <summary>终点值。</summary>
    public double To;

    /// <summary>时长（毫秒）。</summary>
    public double DurationMs;

    /// <summary>起始时刻（毫秒，控件内部单调时钟）。<see cref="double.NegativeInfinity"/> = 未启动。</summary>
    public double StartMs;

    /// <summary>缓动：把 [0,1] 时间进度映射成值进度。</summary>
    public Func<double, double> Ease;

    /// <summary>构造一个未启动的补间。</summary>
    public static Tween Create(double value) => new()
    {
        From = value,
        To = value,
        DurationMs = 0.0,
        StartMs = Never,
        Ease = CssEase.Default,
    };

    /// <summary>是否仍在动（含 delay 未到的等待期不算动）。</summary>
    public readonly bool IsActive(double nowMs) => !double.IsNegativeInfinity(StartMs) && nowMs < StartMs + DurationMs;

    /// <summary>取当前值。未启动 → <see cref="To"/>。</summary>
    public readonly double Value(double nowMs)
    {
        if (double.IsNegativeInfinity(StartMs))
        {
            return To;
        }

        if (DurationMs <= 0.0)
        {
            return To;
        }

        var t = (nowMs - StartMs) / DurationMs;
        if (t <= 0.0)
        {
            return From;
        }

        if (t >= 1.0)
        {
            return To;
        }

        var eased = (Ease ?? CssEase.Default)(t);
        return From + ((To - From) * eased);
    }

    /// <summary>从当前值起跳（目标不变时不重启，避免拖拽中每帧打断动画）。</summary>
    public void Retarget(double target, double durationMs, Func<double, double> ease, double nowMs, double delayMs = 0.0)
    {
        if (Math.Abs(To - target) < 1e-9 && !double.IsNegativeInfinity(StartMs))
        {
            return;
        }

        From = Value(nowMs);
        To = target;
        DurationMs = durationMs;
        StartMs = nowMs + delayMs;
        Ease = ease;
    }

    /// <summary>立刻就位（无动画）。</summary>
    public void Jump(double value)
    {
        From = value;
        To = value;
        DurationMs = 0.0;
        StartMs = Never;
    }
}