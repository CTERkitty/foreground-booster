using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T25：悬停磁吸的连续化（<see cref="DockGeometry.HoverLean"/>）与两个渐隐窗
/// （<see cref="DockGeometry.SmoothStep01"/> / <see cref="DockGeometry.HoverWeight"/>）。
///
/// <para>
/// 这一组存在的意义：上游 <c>_leanAt</c> 用 <c>Math.Round</c> 做磁吸，鼠标跨过两项中线时
/// 目标值**瞬移 (1 - HoverMagnet) 项宽**。用户反馈"dock 栏有不自然的跳动"，这一条是
/// 数学上可证的不连续点。<see cref="HoverLean_HasNoStepWhereTheLegacyRoundVersionJumps"/>
/// 把旧公式当对照跑一遍，直接给出"旧实现最大单步跳变 / 新实现最大单步跳变"的倍数关系。
/// </para>
/// </summary>
public static class DockHoverLeanTests
{
    /// <summary>旧实现（上游 _leanAt 的逐字复刻），仅作对照，不参与生产代码。</summary>
    private static double LegacyLean(double raw)
    {
        double nearest = Math.Round(raw, MidpointRounding.AwayFromZero);
        return nearest + (raw - nearest) * DockGeometry.HoverMagnet;
    }

    private static void Near(double expected, double actual, double tolerance, string? message = null)
    {
        Assert.True(
            Math.Abs(expected - actual) <= tolerance,
            message ?? $"期望 {expected:0.########}，实际 {actual:0.########}（容差 {tolerance:0.########}）");
    }

    private static double MaxStep(Func<double, double> f, double from, double to, double step)
    {
        double worst = 0.0;
        double prev = f(from);
        for (double x = from + step; x <= to + 1e-12; x += step)
        {
            double cur = f(x);
            double jump = Math.Abs(cur - prev);
            if (jump > worst)
            {
                worst = jump;
            }

            prev = cur;
        }

        return worst;
    }

    [Test]
    public static void HoverLean_HasNoStepWhereTheLegacyRoundVersionJumps()
    {
        // 用户划过整条 dock 的等效区间（4 项跨度），采样步长 1e-4 项宽。
        const double from = 0.0;
        const double to = 4.0;
        const double step = 1e-4;

        double legacy = MaxStep(LegacyLean, from, to, step);
        // HoverLean 带默认参数，方法组无法直接转 Func<double,double>，用 lambda 包一层。
        double current = MaxStep(x => DockGeometry.HoverLean(x), from, to, step);

        // 旧实现在每个 n+0.5 处跳 (1 - magnet) = 0.8 项宽；采样步长 1e-4 只会把跳变
        // 摊成"一步"，所以 legacy 约等于 0.8。
        Assert.True(legacy > 0.7,
            $"对照公式应当有 ~0.8 项宽的阶跃，实际最大单步跳变 {legacy:0.####}（样本失效？）");

        // 新实现的最大单步跳变应当正比于采样步长（斜率上限 1+A = 1.8），即 2e-4 量级。
        Assert.True(current < 1e-3,
            $"HoverLean 应当处处连续，但采样到最大单步跳变 {current:0.######} 项宽");

        // 阶跃被削掉至少两个数量级 —— 这条断言就是"跳动消失"的机器可验证形式。
        Assert.True(legacy / current > 100.0,
            $"连续化后单步跳变只降到 1/{legacy / current:0.#}，未达到 100 倍改善");
    }

    [Test]
    public static void HoverLean_IsMonotonicNonDecreasing()
    {
        // h'(d) = 1 - A·cos(2πd)，A = 1 - magnet ≤ 1 → 导数恒 ≥ 0，不应出现回退。
        double prev = DockGeometry.HoverLean(-1.0);
        for (double x = -1.0 + 1e-3; x <= 5.0; x += 1e-3)
        {
            double cur = DockGeometry.HoverLean(x);
            Assert.True(cur >= prev - 1e-12,
                $"HoverLean 在 raw={x:0.####} 处回退（{prev:0.######} → {cur:0.######}）");
            prev = cur;
        }
    }

    [Test]
    public static void HoverLean_PinsToTheItemCentreAndIsLinearWhenMagnetIsOne()
    {
        // magnet = 1 → A = 0 → lean 恒等于 raw（完全跟手）。
        for (int i = 0; i < 5; i++)
        {
            Near(i, DockGeometry.HoverLean(i, magnet: 1.0), 1e-12);
        }

        Near(0.37, DockGeometry.HoverLean(0.37, magnet: 1.0), 1e-12);
    }

    [Test]
    public static void HoverLean_IsStronglyMagneticAtTheItemCentre()
    {
        // 项中心附近 h'(d) → 1 - A = magnet（0.2），**与旧式局部完全同构**：
        // 磁吸手感不变，被改掉的只有跨中线处那个瞬移点。
        Near(2.0, DockGeometry.HoverLean(2.0), 1e-12);

        const double offset = 0.02;
        double delta = DockGeometry.HoverLean(2.0 + offset) - 2.0;
        Near(offset * DockGeometry.HoverMagnet, delta, 2e-4,
            $"项中心附近的局部斜率应等于 magnet={DockGeometry.HoverMagnet}，实际位移 {delta:0.######} 项宽");
    }

    [Test]
    public static void HoverLean_MatchesLegacyAtItemCentresAndStaysWithinHalfItem()
    {
        // 两版在项中心处必须一致（这是磁吸的锚点），且连续版不会跑出 ±1 项。
        for (int i = 0; i < 5; i++)
        {
            Near(LegacyLean(i), DockGeometry.HoverLean(i), 1e-12);
        }

        for (double x = 0.0; x <= 4.0; x += 0.01)
        {
            double lean = DockGeometry.HoverLean(x);
            Assert.True(lean >= x - 0.5 - 1e-9 && lean <= x + 0.5 + 1e-9,
                $"raw={x:0.##} 时 lean={lean:0.####} 偏离超过半项");
        }
    }

    [Test]
    public static void HoverLean_ClampsOutOfRangeMagnetAndHandlesNonFiniteRaw()
    {
        // magnet 越界钳进 [0,1]：等价于 magnet=0 / magnet=1 两端。
        Near(DockGeometry.HoverLean(1.3, 0.0), DockGeometry.HoverLean(1.3, -5.0), 1e-12);
        Near(DockGeometry.HoverLean(1.3, 1.0), DockGeometry.HoverLean(1.3, 9.0), 1e-12);

        // 非有限输入返回 0，不抛异常（OnMouseMove 里 p.X 理论上可能拿到 NaN）。
        Near(0.0, DockGeometry.HoverLean(double.NaN), 1e-12);
        Near(0.0, DockGeometry.HoverLean(double.PositiveInfinity), 1e-12);
    }

    [Test]
    public static void SmoothStep01_HasZeroSlopeAtBothEnds()
    {
        Assert.Equal(0.0, DockGeometry.SmoothStep01(0.0));
        Assert.Equal(1.0, DockGeometry.SmoothStep01(1.0));
        Near(0.5, DockGeometry.SmoothStep01(0.5), 1e-12);

        // 两端一阶导数为 0 → 用差分近似验证（C¹，渐隐窗边界不留折点）。
        const double h = 1e-5;
        double slopeAtZero = (DockGeometry.SmoothStep01(h) - DockGeometry.SmoothStep01(0.0)) / h;
        double slopeAtOne = (DockGeometry.SmoothStep01(1.0) - DockGeometry.SmoothStep01(1.0 - h)) / h;
        Assert.True(Math.Abs(slopeAtZero) < 1e-3, $"0 处斜率应趋近 0，实际 {slopeAtZero:0.######}");
        Assert.True(Math.Abs(slopeAtOne) < 1e-3, $"1 处斜率应趋近 0，实际 {slopeAtOne:0.######}");

        // 越界钳位、非有限输入不抛异常。
        Assert.Equal(0.0, DockGeometry.SmoothStep01(-3.0));
        Assert.Equal(1.0, DockGeometry.SmoothStep01(7.0));
        Assert.Equal(0.0, DockGeometry.SmoothStep01(double.NaN));
    }

    [Test]
    public static void HoverWeight_FadesToZeroAtReachWithoutAStep()
    {
        // 满强度在 offset = 0，恰好在 ±HoverReach 处为 0（上游是硬截断，这里是平滑窗）。
        Near(1.0, DockGeometry.HoverWeight(0.0), 1e-12);
        Near(0.0, DockGeometry.HoverWeight(DockGeometry.HoverReach), 1e-12);
        Near(0.0, DockGeometry.HoverWeight(-DockGeometry.HoverReach), 1e-12);
        Near(0.0, DockGeometry.HoverWeight(DockGeometry.HoverReach * 3.0), 1e-12);

        // 对称且单调递减。
        double prev = DockGeometry.HoverWeight(0.0);
        for (double d = 0.005; d <= 0.6; d += 0.005)
        {
            Near(DockGeometry.HoverWeight(d), DockGeometry.HoverWeight(-d), 1e-12);
            double cur = DockGeometry.HoverWeight(d);
            Assert.True(cur <= prev + 1e-12, $"HoverWeight 在 {d:0.###} 处不单调");
            prev = cur;
        }

        // 关键：在窗口边界外侧，连续版不会有"从非零直接掉到 0"的断崖。
        const double eps = 1e-6;
        double justInside = DockGeometry.HoverWeight(DockGeometry.HoverReach - eps);
        double justOutside = DockGeometry.HoverWeight(DockGeometry.HoverReach + eps);
        Assert.True(justInside < 1e-5, $"边界内侧权重 {justInside:0.######} 应当已趋近 0");
        Near(0.0, justOutside, 1e-12);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // T25 第二轮：悬停块与选中透镜的分离度（HoverLensClearance）
    //
    // 用户第二次反馈"还是不自然"，根因是**两个高亮同时以接近满强度出现**：
    // 两个胶囊的宽度都是 lens，中心间距小于 lens/pitch 时边缘就叠在一起，并集轮廓
    // 变成一个带凹口的宽胶囊（视频里"CPU拓扑与电源同时亮"）。原来的淡出窗把
    // HoverReach(0.5 项) 当分母，|Δ|=1 项（相邻两项）时仍是满强度。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>本项目真实的 Dock 几何：宽 434、5 项 → pitch 85.2、lens 93.2。</summary>
    private static DockLayoutResult RealLayout => DockGeometry.DockLayout(434.0, 5);

    [Test]
    public static void HoverLensClearance_HidesTheHoverBlockBeforeTheTwoCapsulesCanTouch()
    {
        var layout = RealLayout;
        double touch = layout.Lens / layout.Pitch;   // 两胶囊边缘相碰的间距（项），本项目 ≈ 1.094

        // 相邻两项（用户视频里的场景：CPU 拓扑 + 电源）必须是 0 —— 这是本次修复的靶心。
        Assert.Equal(0.0, DockGeometry.HoverLensClearance(1.0, layout.Pitch, layout.Lens));
        Assert.Equal(0.0, DockGeometry.HoverLensClearance(-1.0, layout.Pitch, layout.Lens));

        // 相碰点及其以内全部隐去。
        Assert.Equal(0.0, DockGeometry.HoverLensClearance(touch, layout.Pitch, layout.Lens));
        Assert.Equal(0.0, DockGeometry.HoverLensClearance(touch - 0.05, layout.Pitch, layout.Lens));

        // 回归对照：旧窗口在 |Δ| = 0.5 与 0.41 项处给的是 1.0 与 0.92，本次必须为 0。
        Assert.Equal(0.0, DockGeometry.HoverLensClearance(0.5, layout.Pitch, layout.Lens));
        Assert.Equal(0.0, DockGeometry.HoverLensClearance(0.41, layout.Pitch, layout.Lens));
        Assert.Equal(0.0, DockGeometry.HoverLensClearance(0.0, layout.Pitch, layout.Lens));
    }

    [Test]
    public static void HoverLensClearance_IsFullyVisibleOnlyAfterRealSeparation()
    {
        var layout = RealLayout;
        double touch = layout.Lens / layout.Pitch;

        // 明确分开之后才满强度：窗口终点 = 相碰点 + FadeSpan ≈ 1.694 项（中心距约 144 px，
        // 两胶囊之间留出约 51 px 空隙，肉眼一眼分得开）。
        double end = touch + DockGeometry.HoverLensFadeSpan;
        Near(1.0, DockGeometry.HoverLensClearance(end, layout.Pitch, layout.Lens), 1e-12);
        Near(1.0, DockGeometry.HoverLensClearance(end + 1.0, layout.Pitch, layout.Lens), 1e-12);
        Near(1.0, DockGeometry.HoverLensClearance(-4.0, layout.Pitch, layout.Lens), 1e-12);

        // 中间是平滑过渡，且单调不减（鼠标扫过时"溶出"而不是"弹出"）。
        double prev = DockGeometry.HoverLensClearance(0.0, layout.Pitch, layout.Lens);
        for (double d = 0.0; d <= end + 0.2; d += 0.005)
        {
            double cur = DockGeometry.HoverLensClearance(d, layout.Pitch, layout.Lens);
            Assert.True(cur >= prev - 1e-12,
                $"clearance 在 |Δ|={d:0.###} 项处回退（{prev:0.######} → {cur:0.######}）");
            Assert.True(cur >= 0.0 && cur <= 1.0, $"clearance 越界：{cur:0.######}");
            prev = cur;
        }
    }

    [Test]
    public static void HoverLensClearance_IsSymmetricAndC1()
    {
        var layout = RealLayout;

        // 对称：鼠标在透镜左边还是右边，观感必须一致。
        for (double d = 0.0; d <= 3.0; d += 0.01)
        {
            Near(
                DockGeometry.HoverLensClearance(d, layout.Pitch, layout.Lens),
                DockGeometry.HoverLensClearance(-d, layout.Pitch, layout.Lens),
                1e-12);
        }

        // C¹：窗口两端一阶导数为 0，鼠标扫过时不会在边界留下折点（否则就是新的"跳动"）。
        const double h = 1e-5;
        double start = layout.Lens / layout.Pitch;
        double end = start + DockGeometry.HoverLensFadeSpan;
        double slopeAtStart = (DockGeometry.HoverLensClearance(start + h, layout.Pitch, layout.Lens)
                               - DockGeometry.HoverLensClearance(start, layout.Pitch, layout.Lens)) / h;
        double slopeAtEnd = (DockGeometry.HoverLensClearance(end, layout.Pitch, layout.Lens)
                             - DockGeometry.HoverLensClearance(end - h, layout.Pitch, layout.Lens)) / h;
        Assert.True(Math.Abs(slopeAtStart) < 1e-3, $"窗口起点斜率应为 0，实际 {slopeAtStart:0.######}");
        Assert.True(Math.Abs(slopeAtEnd) < 1e-3, $"窗口终点斜率应为 0，实际 {slopeAtEnd:0.######}");
    }

    [Test]
    public static void HoverLensClearance_DegenerateInputsKeepTheHoverCueVisible()
    {
        // pitch/lensWidth 非有限或 pitch ≤ 0 时不下判断：宁可照旧显示悬停块，也不要因为
        // 一次布局异常把"指针在哪"这个唯一反馈整个抹掉。
        Assert.Equal(1.0, DockGeometry.HoverLensClearance(0.0, 0.0, 93.2));
        Assert.Equal(1.0, DockGeometry.HoverLensClearance(0.0, double.NaN, 93.2));
        Assert.Equal(1.0, DockGeometry.HoverLensClearance(1.0, 85.2, double.PositiveInfinity));

        // separation 非有限（理论上 p.X 可能拿到 NaN）→ 幂等、不抛。
        Assert.Equal(1.0, DockGeometry.HoverLensClearance(double.NaN, 85.2, 93.2));
    }
}
