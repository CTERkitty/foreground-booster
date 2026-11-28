using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// 钉住 Dock 悬浮条的**纯计算层**（<see cref="DockGeometry"/> / <see cref="DockSpring"/> /
/// <see cref="DockSprings"/>），防止后续 UI 任务悄悄改坏几何公式或弹簧语义。
/// <para>
/// 全部依据 docs/DOCK-MIGRATION-SPEC.md（第 1 章布局几何、第 2 章物理弹簧、第 5 章果冻形变）。
/// </para>
/// </summary>
internal static class DockTests
{
    // 浮点近似比较用：hand-rolled harness 没有提供，故在本文件内定义（不改 TestHarness.cs）。
    private static void Near(double expected, double actual, double tolerance, string what)
    {
        if (double.IsNaN(actual) || Math.Abs(expected - actual) > tolerance)
        {
            throw new AssertionException($"{what}: expected <{expected}> ±{tolerance} but was <{actual}>.");
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // §1.3 _dockLayout —— 三个分支
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void DockLayout_CountOne_UsesBranchA()
    {
        // 分支 A（L139–141）：count <= 1 → pitch = span - 8、lens = span、inset = 4。
        var layout = DockGeometry.DockLayout(426.0, 1);

        Assert.Equal(418.0, layout.Pitch, "count=1 must use pitch = span - _barPadding*2.");
        Assert.Equal(426.0, layout.Lens, "count=1 must use lens = span.");
        Assert.Equal(DockGeometry.BarPadding, layout.Inset, "count=1 must use inset = _barPadding.");
    }

    [Test]
    public static void DockLayout_CountZero_DoesNotDivideByZero()
    {
        // 空列表也走分支 A（§1.6：_lastIndex = max(0, length-1)）；关键是不得抛除零异常
        // （分支 C 的 (span-lens)/(count-1) 在 count=1 时会炸，所以分支 A 必须先行返回）。
        var layout = DockGeometry.DockLayout(426.0, 0);

        Assert.Equal(418.0, layout.Pitch);
        Assert.Equal(426.0, layout.Lens);
    }

    [Test]
    public static void DockLayout_CountFiveWideBar_UsesBranchB()
    {
        // 分支 B（L142–145）：span=426、count=5 → pitch = 418/5 = 83.6 >= 76。
        // 规格 L179：本项目的 434 宽条（span=426）在 5 项时走分支 B。
        var layout = DockGeometry.DockLayout(426.0, 5);

        Near(83.6, layout.Pitch, 1e-9, "branch B pitch = (span-8)/count");
        Near(91.6, layout.Lens, 1e-9, "branch B lens = pitch + 8");
        Assert.Equal(DockGeometry.BarPadding, layout.Inset, "branch B inset = _barPadding = 4");

        // 透镜静止时比项宽出 BarPadding*2 = 8（左右各 4）。
        Near(layout.Pitch + DockGeometry.BarPadding * 2.0, layout.Lens, 1e-9, "lens - pitch must be 8");
    }

    [Test]
    public static void DockLayout_CountFiveNarrowBoundary_BranchBAtExactly76()
    {
        // 临界值两侧 —— 上侧：(span-8)/5 == 76 时仍走分支 B（条件是 >= 84 = _minLensWidth）。
        // span = 76*5 + 8 = 388（**不是**规格临界表散文里写的 380，见 DockGeometry.DockLayout 的说明）。
        var layout = DockGeometry.DockLayout(388.0, 5);

        Near(76.0, layout.Pitch, 1e-9, "boundary pitch must be exactly 76");
        Near(84.0, layout.Lens, 1e-9, "boundary lens must be exactly _minLensWidth = 84");
        Assert.Equal(DockGeometry.BarPadding, layout.Inset, "boundary (branch B side) keeps inset = 4");
    }

    [Test]
    public static void DockLayout_CountFiveNarrowBoundary_BranchCJustBelow76()
    {
        // 临界值两侧 —— 下侧：pitch 略小于 76 即切到分支 C（L146–148）。
        const double span = 387.9; // (387.9-8)/5 = 75.98 < 76
        var layout = DockGeometry.DockLayout(span, 5);

        // 分支 C 的 pitch 不用 (span-8)/count，而是 (span-lens)/(count-1) = (387.9-84)/4。
        Near(75.975, layout.Pitch, 1e-9, "branch C pitch = (span - lens)/(count-1)");
        Near(DockGeometry.MinLensWidth, layout.Lens, 1e-9, "branch C lens is fixed at _minLensWidth = 84");

        // 窄屏的判别特征：lens > pitch（相邻静止透镜会重叠），且 inset 远大于 4。
        Assert.True(layout.Lens > layout.Pitch, "branch C must have lens > pitch (neighbouring lenses overlap).");
        Assert.True(layout.Inset > DockGeometry.BarPadding, "branch C inset must exceed _barPadding = 4.");
        Near((layout.Lens - layout.Pitch) / 2.0, layout.Inset, 1e-9, "branch C inset = (lens - closed)/2");
    }

    [Test]
    public static void DockLayout_BranchC_ClampsLensToSpanWhenSpanIsTiny()
    {
        // 分支 C 的 lens = min(_minLensWidth, span)：span 比 84 还小时取 span，不能返回比 span 更宽的透镜。
        var layout = DockGeometry.DockLayout(60.0, 4);

        Near(60.0, layout.Lens, 1e-9, "narrow lens must clamp to span when span < _minLensWidth");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // §1.4 _lensRect
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void LensRect_AtRestIsCenteredOnTheItemAndExactlyLensWide()
    {
        // lift=0、stretch=0 时：宽度 == 透镜宽度，且水平居中于 (position+0.5)*pitch（规格 L189、L198）。
        const double pitch = 83.6;
        const double width = 91.6;
        const double height = 68.0; // 本项目 Dock 高度（**不是**上游的 62）
        const double position = 2.0;

        var rect = DockGeometry.LensRect(position, 0.0, pitch, width, height, 0.0);

        Near(width, rect.Width, 1e-9, "resting lens width");
        Near(height, rect.Height, 1e-9, "resting lens height");
        Near((position + 0.5) * pitch, rect.CenterX, 1e-9, "resting lens must be centred on the item");
        Near(0.0, rect.Top, 1e-9, "resting lens fills the bar height, so top must be 0");
    }

    [Test]
    public static void LensRect_RestingLensOverhangsItsItemByBarPaddingOnEachSide()
    {
        // 规格 L198：静止透镜比它的项左右各宽出 _barPadding = 4。
        const double pitch = 83.6;
        const double width = 91.6;
        const double height = 68.0;

        var rect = DockGeometry.LensRect(0.0, 0.0, pitch, width, height, 0.0);

        // 项的左右边界是 itemCenter ± pitch/2；透镜的是 itemCenter ± width/2（width = pitch + 8）。
        double itemCenter = 0.5 * pitch;
        double itemLeft = itemCenter - pitch / 2.0;
        Near(DockGeometry.BarPadding, itemLeft - rect.Left, 1e-9, "left overhang must be 4");
        Near(width - pitch, DockGeometry.BarPadding * 2.0, 1e-9, "lens must be 8 wider than the item");
    }

    [Test]
    public static void LensRect_LiftOneGrowsAllFourSidesByLensGrowth()
    {
        // 规格 §1.4：lift=1 时四边各增长 _lensGrowth = 8（growth/2），**纵向也增长**。
        const double width = 91.6;
        const double height = 68.0;

        var rect = DockGeometry.LensRect(0.0, 0.0, 83.6, width, height, 1.0);

        Near(width + DockGeometry.LensGrowth * 2.0, rect.Width, 1e-9, "lift=1 width grows by 16");
        Near(height + DockGeometry.LensGrowth * 2.0, rect.Height, 1e-9, "lift=1 height grows by 16");
        Near(-DockGeometry.LensGrowth, rect.Top, 1e-9, "lift=1 must overhang the bar by 8 at the top");
    }

    [Test]
    public static void LensRect_JellyStretchTradesWidthForHeight()
    {
        // 规格 §5.3：lensWidth = (width+16*lift)*(1+stretch)、lensHeight = (height+16*lift)*(1-stretch*1.4)。
        // 用 §5.2 的 "快速滑行" 值 stretch = +0.193 验证（宽 ×1.193、高 ×(1-0.2702)）。
        const double width = 100.0;
        const double height = 68.0;
        const double stretch = 0.193;

        var rect = DockGeometry.LensRect(0.0, stretch, 83.6, width, height, 0.0);

        Near(width * (1.0 + stretch), rect.Width, 1e-9, "stretched width");
        Near(height * (1.0 - stretch * DockGeometry.JellyAspect), rect.Height, 1e-9, "squashed height");
        Assert.True(rect.Width > width && rect.Height < height, "positive stretch widens and flattens the lens.");
    }

    [Test]
    public static void LensRect_UsesCallerSuppliedHeightNotTheUpstreamBarHeightConstant()
    {
        // 本项目的 Dock 高度是 68，而上游的 _barHeight 是 62。几何函数必须参数化高度：
        // 传 68 得到 68 的透镜，传 62 得到 62 的透镜，绝不能把 62 硬编码进去。
        var atSixtyEight = DockGeometry.LensRect(0.0, 0.0, 83.6, 91.6, 68.0, 0.0);
        var atSixtyTwo = DockGeometry.LensRect(0.0, 0.0, 83.6, 91.6, 62.0, 0.0);

        Near(68.0, atSixtyEight.Height, 1e-9, "height=68 must be honoured");
        Near(62.0, atSixtyTwo.Height, 1e-9, "height=62 must be honoured");
        Assert.Equal(62.0, DockGeometry.BarHeight, "BarHeight stays 62 as the upstream-default constant only.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // §3.5 _rubberBand / §5.1 _saturate
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void RubberBand_IsMonotonicAndNeverReachesItsLimit()
    {
        const double limit = DockGeometry.Overdrag; // 0.35（项单位）
        double previous = 0.0;

        foreach (var overshoot in new[] { 0.0, 0.01, 0.1, 0.5, 1.0, 5.0, 50.0, 5000.0 })
        {
            double banded = DockGeometry.RubberBand(overshoot, limit);

            Assert.True(banded >= previous, $"RubberBand must be monotonically non-decreasing (at {overshoot}).");
            Assert.True(banded < limit, $"RubberBand must approach but never reach the limit (at {overshoot}).");
            Assert.True(banded >= 0.0, $"RubberBand must stay non-negative for positive overshoot (at {overshoot}).");
            previous = banded;
        }

        // 趋近性：巨大的越界量应逼近上限（而不是停在半路）。
        Assert.True(DockGeometry.RubberBand(1e6, limit) > limit * 0.99, "Huge overshoot must approach the limit.");
    }

    [Test]
    public static void RubberBand_IsOddAroundZero()
    {
        // 规格 L396 的公式带 sign(overshoot)，所以向左越界必须得到等量负值。
        foreach (var overshoot in new[] { 0.05, 0.35, 3.0, 120.0 })
        {
            Near(
                -DockGeometry.RubberBand(overshoot, 0.35),
                DockGeometry.RubberBand(-overshoot, 0.35),
                1e-12,
                "RubberBand must be odd in overshoot");
        }

        Assert.Equal(0.0, DockGeometry.RubberBand(0.0, 0.35), "Zero overshoot must map to zero.");
        Assert.Equal(0.0, DockGeometry.RubberBand(10.0, 0.0), "A non-positive limit must not divide by zero.");
    }

    [Test]
    public static void RubberBand_MatchesTheSpecFormulaAtAKnownPoint()
    {
        // limit * (1 - 1/(|overshoot| * 0.55/limit + 1))，代入 overshoot=0.1、limit=0.35。
        double expected = 0.35 * (1.0 - 1.0 / (0.1 * 0.55 / 0.35 + 1.0));
        Near(expected, DockGeometry.RubberBand(0.1, 0.35), 1e-12, "RubberBand literal formula");
    }

    [Test]
    public static void Saturate_IsZeroAtZeroOddAndBounded()
    {
        Assert.Equal(0.0, DockGeometry.Saturate(0.0), "Saturate(0) must be exactly 0.");

        foreach (var value in new[] { 0.1, 0.5, 1.0, 2.0, 8.0 })
        {
            double positive = DockGeometry.Saturate(value);

            Near(-positive, DockGeometry.Saturate(-value), 1e-12, "Saturate must be an odd function");
            Assert.True(positive > 0.0 && positive < 1.0, $"Saturate must stay inside (0,1) for positive input (at {value}).");
        }

        // 极大输入：e^(2v) 溢出为 +∞ 时结果**饱和到 1**（浮点上是精确的 1，仍属有界）。
        Near(1.0, DockGeometry.Saturate(8.0), 1e-6, "Saturate saturates towards 1");
        Assert.True(DockGeometry.Saturate(400.0) <= 1.0, "Saturate must never exceed 1 at extreme input.");
        Assert.True(DockGeometry.Saturate(double.MaxValue) <= 1.0, "Saturate must stay bounded at double.MaxValue.");
        Assert.True(DockGeometry.Saturate(-double.MaxValue) >= -1.0, "Saturate must stay bounded at -double.MaxValue.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // §5.1 果冻形变合成公式（用 §5.2 的数值示例交叉验证）
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void JellyTarget_MatchesTheSpecWorkedExamples()
    {
        // §5.2 表格：静止 → 0；快速滑行 v=6 → +0.193；抵达减速 b=50 → -0.145；同时 v=3/b=25 → +0.038。
        Near(0.0, DockGeometry.JellyTarget(0.0, 0.0), 1e-12, "at rest the jelly target must be 0");
        Near(0.193, DockGeometry.JellyTarget(6.0, 0.0), 2e-3, "fast glide");
        Near(-0.145, DockGeometry.JellyTarget(0.001, -50.0), 2e-3, "arriving and braking");
        Near(0.038, DockGeometry.JellyTarget(3.0, -25.0), 2e-3, "gliding while braking");
    }

    [Test]
    public static void JellyTarget_OnlyBrakesAgainstMotionNotAlongIt()
    {
        // braking = max(0, -a * sign(v))：沿运动方向的加速度（助推）不产生压缩，
        // 逆运动方向的加速度（刹车）才产生负向压缩。
        Assert.Equal(0.0, DockGeometry.JellyTarget(0.0, -50.0), "With zero velocity there is no motion to brake.");
        Assert.True(DockGeometry.JellyTarget(3.0, 25.0) > 0.0, "Acceleration along motion must not squash the lens.");
        Assert.True(DockGeometry.JellyTarget(3.0, -25.0) < DockGeometry.JellyTarget(3.0, 0.0), "Braking must subtract.");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // §2.1 DockSpring 的积分、静止语义与"保留速度"
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void Spring_ConvergesToItsTargetInFiniteSteps()
    {
        var spring = new DockSpring(DockSprings.PressSpring);
        spring.SpringTo(100.0);

        int steps = 0;
        while (!spring.IsResting && steps < 4000)
        {
            spring.Step(1.0 / 60.0);
            steps++;
        }

        Assert.True(spring.IsResting, $"Spring must settle within a bounded number of steps (took {steps}).");
        Near(100.0, spring.Value, 1e-3, "settled value must equal the target");
        Assert.Equal(0.0, spring.Velocity, "A settled spring must report zero velocity.");
    }

    [Test]
    public static void Spring_UndampedOvershoot_IsBounded()
    {
        // _pressSpring 的 ratio = 0.593（欠阻尼）→ 允许超调，但必须有界：
        // 解析超调量约 exp(-πζ/√(1-ζ²)) ≈ 9.9%，这里放宽到 15% 作为回归上界。
        var spring = new DockSpring(DockSprings.PressSpring);
        spring.SpringTo(100.0);

        double peak = 0.0;
        for (int i = 0; i < 4000 && !spring.IsResting; i++)
        {
            spring.Step(1.0 / 60.0);
            peak = Math.Max(peak, spring.Value);
        }

        Assert.True(peak > 100.0, "An under-damped spring must overshoot at least slightly.");
        Assert.True(peak < 115.0, $"Overshoot must stay bounded (peak was {peak}).");
    }

    [Test]
    public static void Spring_CriticallyDampedSpring_DoesNotOvershoot()
    {
        // _trackSpring / _liftSpring / _fadeSpring 等都是 ratio = 1（临界阻尼，规格 §2.2）。
        var spring = new DockSpring(DockSprings.TrackSpring);
        spring.SpringTo(1.0);

        double peak = 0.0;
        for (int i = 0; i < 4000 && !spring.IsResting; i++)
        {
            spring.Step(1.0 / 60.0);
            peak = Math.Max(peak, spring.Value);
        }

        Assert.True(peak <= 1.0 + 1e-9, $"A critically damped spring must not overshoot (peak was {peak}).");
    }

    [Test]
    public static void Spring_ResettingTheTargetPreservesVelocity()
    {
        // ⚠ 关键回归断言 —— 这是本类相对 DoubleAnimation 的存在理由（规格 L283–L289）。
        // 重设目标时**不得**重置速度，也不得移动值。
        var spring = new DockSpring(DockSprings.PressSpring);
        spring.SpringTo(100.0);

        for (int i = 0; i < 10; i++)
        {
            spring.Step(1.0 / 60.0);
        }

        double velocityBefore = spring.Velocity;
        double valueBefore = spring.Value;
        Assert.True(velocityBefore > 0.0, "The spring must be moving before the target is reset.");

        spring.SpringTo(200.0);

        Assert.Equal(velocityBefore, spring.Velocity, "Resetting the target must NOT reset the velocity.");
        Assert.Equal(valueBefore, spring.Value, "Resetting the target must NOT move the value.");
        Assert.Equal(200.0, spring.Target, "The new target must be visible immediately.");
    }

    [Test]
    public static void Spring_FollowsARetargetedEveryFrameInsteadOfBeingPinned()
    {
        // 复刻"手指每帧移动、每帧重设目标"的场景：这是 DoubleAnimation 会踩的坑
        // （每帧 BeginAnimation 把值钉在原地）。持速积分器必须真的跟着走。
        var spring = new DockSpring(DockSprings.FollowSpring);
        spring.JumpTo(0.0);

        double target = 0.0;
        for (int i = 0; i < 60; i++)
        {
            target += 0.05;            // 手指每帧前进 0.05
            spring.SpringTo(target);
            spring.Step(1.0 / 60.0);
        }

        Assert.True(spring.Value > 1.0, $"Per-frame retargeting must advance the value (was {spring.Value}).");
        Assert.True(spring.Value < target + 1e-9, "The spring must not run ahead of its target.");
    }

    [Test]
    public static void Spring_JumpTo_ParksValueAndClearsVelocity()
    {
        var spring = new DockSpring(DockSprings.PressSpring);
        spring.SpringTo(1.0);
        spring.Step(1.0 / 60.0);
        Assert.False(spring.IsResting, "The spring should be moving before jumpTo.");

        spring.JumpTo(0.42);

        Assert.True(spring.IsResting, "jumpTo must leave the spring resting (spec §2.1).");
        Assert.Equal(0.42, spring.Value);
        Assert.Equal(0.42, spring.Target, "While resting, Target reads as the current value.");
        Assert.Equal(0.0, spring.Velocity);
    }

    [Test]
    public static void Spring_WhileRestingTargetReadsAsCurrentValue()
    {
        // 规格 §2.1：_simulation == null 时 target 读作 _value —— 调用点那类
        // "只在变化时重设"的判断（`if (target != spring.Target)`）靠它天然收敛。
        var spring = new DockSpring(DockSprings.JellySpring, restTolerance: DockGeometry.JellyRest);
        spring.SpringTo(0.5);

        for (int i = 0; i < 4000 && !spring.IsResting; i++)
        {
            spring.Step(1.0 / 60.0);
        }

        Assert.True(spring.IsResting, "The jelly spring must settle.");
        Assert.Equal(spring.Value, spring.Target, "While resting, Target must read as the current value.");
    }

    [Test]
    public static void Spring_ClampsLargeDtSoACatchUpFrameCannotExplode()
    {
        // 卡顿/断点后若把巨大的 dt 直接喂给显式积分器会发散。dt 必须钳位到 1/30 s。
        var spring = new DockSpring(DockSprings.PressSpring);
        spring.SpringTo(1.0);

        spring.Step(100.0);

        Assert.True(double.IsFinite(spring.Value), "A huge dt must not produce NaN/Infinity.");
        Assert.True(Math.Abs(spring.Value) < 10.0, $"A huge dt must be clamped (value was {spring.Value}).");

        // 钳位后的第一帧应当等价于恰好推进 1/30 s（而不是推进 100 s）。
        var reference = new DockSpring(DockSprings.PressSpring);
        reference.SpringTo(1.0);
        reference.Step(DockSpring.MaxStepSeconds);

        Near(reference.Value, spring.Value, 1e-12, "Step(100) must behave exactly like Step(1/30)");
    }

    [Test]
    public static void Spring_StepOnARestingSpringIsANoOp()
    {
        var spring = new DockSpring(DockSprings.PressSpring, initialValue: 3.0);

        Assert.False(spring.Step(1.0 / 60.0), "Stepping a resting spring must report no motion.");
        Assert.Equal(3.0, spring.Value);
        Assert.Equal(3.0, spring.Target);
    }

    [Test]
    public static void Spring_JellyRestToleranceIsWiderThanTheDefault()
    {
        // 规格 §2.3：_jelly 的 rest 放大到 3e-3，避免果冻值在极小残差上永远微动。
        var spring = new DockSpring(DockSprings.JellySpring, restTolerance: DockGeometry.JellyRest);

        Assert.Equal(DockGeometry.JellyRest, spring.RestTolerance);
        Near(DockGeometry.JellyRest * Math.Sqrt(DockSprings.JellySpring.Stiffness), spring.RestVelocityTolerance, 1e-12,
            "velocity tolerance = rest * sqrt(k/m)");
    }

    [Test]
    public static void Spring_AccelerationMatchesTheSpecFormula()
    {
        // 规格 §2.1：a = (k*(target-value) - damping*velocity) / mass。
        var spring = new DockSpring(DockSprings.PressSpring, initialValue: 0.0);
        spring.SpringTo(1.0);

        double expected = DockSprings.PressSpring.Stiffness * 1.0 / DockSprings.PressSpring.Mass;
        Near(expected, spring.Acceleration, 1e-9, "acceleration at rest-from-zero must be k*(target)/m");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // §2.2 / §2.3 弹簧参数与 duration+bounce 换算
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void WithDurationAndBounce_UsesTheSpecConversionRelations()
    {
        // 规格 §2.3：ω ≈ 2π/duration、k = ω²·m、c = 2·ratio·√(k·m)，且 ratio = 1 - bounce。
        var track = DockSprings.TrackSpring; // duration 120 ms, bounce 0（= ratio 1）

        Near(2.0 * Math.PI / 0.120, track.AngularFrequency, 1e-9, "omega = 2*pi/duration");
        Near(1.0, track.DampingRatio, 1e-12, "ratio = 1 - bounce");
        Near(2.0 * track.DampingRatio * Math.Sqrt(track.Stiffness * track.Mass), track.Damping, 1e-9,
            "damping = 2*ratio*sqrt(k*m)");

        // 规格 §2.2 直接给出的圆整值：ω ≈ 52.4、damping ≈ 104.7。
        Near(52.4, track.AngularFrequency, 0.05, "spec-quoted omega for _trackSpring");
        Near(104.7, track.Damping, 0.1, "spec-quoted damping for _trackSpring");
    }

    [Test]
    public static void WithDurationAndBounce_AgreesWithTheDirectStiffnessRatioForm()
    {
        // 规格里 _pressSpring 同时给了两种写法：(mass 1, stiffness 311, ratio 0.593)
        // 与 "ω ≈ 17.63、damping ≈ 20.91"。用 duration = 2π/ω 反推应当回到同一组参数。
        var direct = DockSprings.PressSpring;
        double durationSeconds = 2.0 * Math.PI / direct.AngularFrequency;

        var derived = DockSpringDescription.WithDurationAndBounce(
            durationSeconds,
            bounce: 1.0 - direct.DampingRatio,
            mass: direct.Mass);

        Near(direct.Stiffness, derived.Stiffness, 1e-6, "derived stiffness must match the direct form");
        Near(direct.DampingRatio, derived.DampingRatio, 1e-12, "derived ratio must match 1 - bounce");
        Near(direct.Damping, derived.Damping, 1e-6, "derived damping must match the direct form");

        // 规格 §2.2 的同组圆整值。
        Near(17.63, direct.AngularFrequency, 0.01, "spec-quoted omega for _pressSpring");
        Near(20.91, direct.Damping, 0.01, "spec-quoted damping for _pressSpring");
    }

    [Test]
    public static void SpringParameters_MatchTheSpecTableNumbers()
    {
        // 规格 §2.2 表格里可直接核对的圆整值。
        Near(32.0, DockSprings.FollowSpring.AngularFrequency, 1e-9, "_followSpring omega = 32");
        Near(57.6, DockSprings.FollowSpring.Damping, 1e-9, "_followSpring damping = 57.6");
        Assert.Equal(0.9, DockSprings.FollowSpring.DampingRatio);

        Near(10.0, DockSprings.JellySpring.AngularFrequency, 1e-9, "_jellySpring omega = 10");
        Near(8.0, DockSprings.JellySpring.Damping, 1e-9, "_jellySpring damping = 8");
        Assert.Equal(0.4, DockSprings.JellySpring.DampingRatio, "_jellySpring is under-damped (ratio 0.4).");

        // duration+bounce 组的等价 ratio（ratio = 1 - bounce）。
        Assert.Equal(1.0, DockSprings.LiftSpring.DampingRatio, "250 ms, bounce 0");
        Near(0.85, DockSprings.TravelSpring.DampingRatio, 1e-12, "400 ms, bounce 0.15");
        Near(0.68, DockSprings.SettleSpring.DampingRatio, 1e-12, "500 ms, bounce 0.32");
        Near(0.82, DockSprings.HoverSpring.DampingRatio, 1e-12, "260 ms, bounce 0.18");
        Assert.Equal(1.0, DockSprings.FadeSpring.DampingRatio, "200 ms, bounce 0");
        Assert.Equal(1.0, DockSprings.GlowInSpring.DampingRatio, "100 ms, bounce 0");
        Assert.Equal(1.0, DockSprings.GlowOutSpring.DampingRatio, "500 ms, bounce 0");
    }

    [Test]
    public static void SpringParameters_AllElevenGroupsAreDistinctAndUsable()
    {
        // 规格 §2.2 的表格共 11 组（标题写"十二组"，但表格只有 11 行；见 DockSprings 的说明）。
        var groups = new[]
        {
            DockSprings.TrackSpring, DockSprings.PressSpring, DockSprings.FollowSpring,
            DockSprings.LiftSpring, DockSprings.TravelSpring, DockSprings.JellySpring,
            DockSprings.SettleSpring, DockSprings.HoverSpring, DockSprings.FadeSpring,
            DockSprings.GlowInSpring, DockSprings.GlowOutSpring,
        };

        Assert.Equal(11, groups.Length, "The spec table lists exactly 11 spring groups.");

        foreach (var group in groups)
        {
            Assert.True(group.Stiffness > 0.0, $"{group} must have a positive stiffness.");
            Assert.True(group.DampingRatio > 0.0, $"{group} must have a positive damping ratio.");

            // 每组都要能真正收敛：给个目标、跑够步数，必须静止在目标上。
            var spring = new DockSpring(group);
            spring.SpringTo(1.0);
            for (int i = 0; i < 4000 && !spring.IsResting; i++)
            {
                spring.Step(1.0 / 60.0);
            }

            Assert.True(spring.IsResting, $"{group} must settle within 4000 frames.");
            Near(1.0, spring.Value, 2e-3, $"{group} must settle on its target");
        }
    }

    [Test]
    public static void SpringDescription_RejectsNonsenseParameters()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new DockSpringDescription(0.0, 100.0, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new DockSpringDescription(1.0, -1.0, 0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = new DockSpringDescription(1.0, 100.0, -0.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = DockSpringDescription.WithDurationAndBounce(0.0, 0.0));
        Assert.Throws<ArgumentOutOfRangeException>(() => _ = DockSpringDescription.WithDurationAndBounce(0.2, 1.5));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // §1.1 常量总表 —— 数值不变量
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void Constants_MatchTheSpecTable()
    {
        Assert.Equal(4.0, DockGeometry.BarPadding, "_barPadding");
        Assert.Equal(21.0, DockGeometry.EdgeMargin, "_edgeMargin");
        Assert.Equal(8.0, DockGeometry.ShadowRoom, "_shadowRoom");
        Assert.Equal(8.0, DockGeometry.HitSlop, "_hitSlop");
        Assert.Equal(86.0, DockGeometry.MaxItemExtent, "_maxItemExtent");
        Assert.Equal(84.0, DockGeometry.MinLensWidth, "_minLensWidth");
        Assert.Equal(5, DockGeometry.FullWidthCount, "_fullWidthCount");
        Assert.Equal(28.0, DockGeometry.IconSize, "_iconSize");
        Assert.Equal(2.0, DockGeometry.LabelGap, "_labelGap");
        Assert.Equal(2.0, DockGeometry.LabelInset, "_labelInset");
        Assert.Equal(10.0, DockGeometry.LabelSize, "_labelSize");
        Assert.Equal(14.5, DockGeometry.LabelLeading, "_labelLeading");
        Assert.Equal(9.0, DockGeometry.MinLabelSize, "_minLabelSize");
        Assert.Equal(1.0 / 8.0, DockGeometry.PressGrowth, "_pressGrowth = 1/8");
        Assert.Equal(16.0, DockGeometry.MaxPressGrowth, "_maxPressGrowth");
        Assert.Equal(8.0, DockGeometry.LensGrowth, "_lensGrowth");
        Assert.Equal(0.16, DockGeometry.LensMagnify, "_lensMagnify");
        Assert.Equal(0.975, DockGeometry.LiftSnap, "_liftSnap");
        Assert.Equal(0.04, DockGeometry.LiftRelease, "_liftRelease");
        Assert.Equal(0.2, DockGeometry.HoverMagnet, "_hoverMagnet");
        Assert.Equal(0.5, DockGeometry.HoverParallax, "_hoverParallax");
        Assert.Equal(0.08, DockGeometry.HoverAlpha, "_hoverAlpha");
        Assert.Equal(0.4, DockGeometry.HoverSwell, "_hoverSwell");
        Assert.Equal(3.0, DockGeometry.JellySpeed, "_jellySpeed");
        Assert.Equal(0.2, DockGeometry.JellyStretch, "_jellyStretch");
        Assert.Equal(25.0, DockGeometry.JellyBrake, "_jellyBrake");
        Assert.Equal(0.15, DockGeometry.JellySquash, "_jellySquash");
        Assert.Equal(1.4, DockGeometry.JellyAspect, "_jellyAspect");
        Assert.Equal(3e-3, DockGeometry.JellyRest, "_jellyRest");
        Assert.Equal(28.0, DockGeometry.GlowReach, "_glowReach");
        Assert.Equal(3.0, DockGeometry.GlowGrowth, "_glowGrowth");
        Assert.Equal(0.06, DockGeometry.GlowPeak, "_glowPeak");
        Assert.Equal(0.7, DockGeometry.GlowWash, "_glowWash");
        Assert.Equal(0.35, DockGeometry.Overdrag, "_overdrag");
        Assert.Equal(7.0 / 32.0, DockGeometry.PullLimit, "_pullLimit = 7/32");
        Assert.Equal(0.5, DockGeometry.PullStretch, "_pullStretch");
        Assert.Equal(100.0, DockGeometry.FlingProjectionMs, "_flingProjection = 100 ms");
    }

    [Test]
    public static void Constants_BarWidthCapFollowsTheSpecFormula()
    {
        // 规格 §1.2：宽度上限 = count >= 5 ? 无穷 : count * 86 + 4*4 = count*86 + 16。
        // 4 项时 4*86+16 = 360（规格 L117 明写此值）。
        static double CapFor(int count) =>
            count >= DockGeometry.FullWidthCount
                ? double.PositiveInfinity
                : count * DockGeometry.MaxItemExtent + DockGeometry.BarPadding * 4.0;

        Assert.Equal(360.0, CapFor(4), "4 items cap at 4*86+16 = 360");
        Assert.Equal(188.0, CapFor(2), "2 items cap at 2*86+16 = 188");
        Assert.True(double.IsPositiveInfinity(CapFor(5)), "5 items and above use the full available width.");
    }
}
