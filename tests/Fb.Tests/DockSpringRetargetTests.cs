using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T25 第三轮：<see cref="DockSpring.SpringToRetarget"/> —— 点击重定向时的反向动量处理。
/// <para>
/// 背景：用户报告"频繁快速点击后灰色椭圆（深色主题下的选中透镜）跳动不自然"。
/// 离屏逐帧实测（真实 WPF、同一套注入点击序列）定位到：连点不同项时每次按下都换目标，
/// 而规格语义（§2.1 <c>springTo</c>）**保留速度**，于是弹簧先"刹车"再倒车，透镜朝旧方向
/// 多走一段才折返 —— 100 ms 间隔跨全条 0↔4 来回时反向位移累积 40.6 px、单帧 19.5 px、
/// 速度反号 5 次；而 600 ms 从容点击同样来回只有 2.3 px、0 次反号。
/// </para>
/// <para>
/// 修复：反向重定向时清掉反向速度（同向不动）。<see cref="DockSprings.TravelSpring"/> 的
/// duration 400 ms / bounce 0.15 一律不变 —— 规格定义的"弹性手感"保留，只去掉动量冲突。
/// </para>
/// </summary>
internal static class DockSpringRetargetTests
{
    private static DockSpringDescription Spring => DockSprings.TravelSpring;

    private const double Dt = 1.0 / 60.0;

    /// <summary>让弹簧在 <paramref name="sign"/> 方向上积累速度：目标设在远处，步进若干帧。</summary>
    private static DockSpring Moving(double from, double sign, int frames = 6)
    {
        var s = new DockSpring(Spring, from);
        s.SpringTo(from + (sign * 10.0), Spring);
        for (int i = 0; i < frames; i++)
        {
            s.Step(Dt);
        }

        return s;
    }

    private static void Near(double expected, double actual, double tol, string what)
    {
        if (!double.IsFinite(actual) || Math.Abs(expected - actual) > tol)
        {
            throw new AssertionException($"{what}: expected <{expected}> ±{tol} but was <{actual}>.");
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 语义
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void Retarget_OppositeDirection_ClearsVelocity()
    {
        var s = Moving(0, +1);
        Assert.True(s.Velocity > 0, $"前置条件：速度应为正，实际 {s.Velocity}");

        s.SpringToRetarget(-1, Spring);

        Assert.True(s.Velocity == 0.0, $"反向重定向后速度必须清零，实际 {s.Velocity}");
        Assert.False(s.IsResting, "重定向后不得处于静止态（否则不会再积分）");
        Near(-1.0, s.Target, 1e-12, "目标必须换成新目标");
    }

    [Test]
    public static void Retarget_SameDirection_KeepsVelocity()
    {
        var s = Moving(0, +1);
        double v0 = s.Velocity;

        // 注意：Moving 跑 6 帧（100 ms）后 value 已到约 5.1 项（Δ=10 的阶跃走了一半多），
        // 所以新目标必须明显更大，才是"同向"。
        s.SpringToRetarget(50, Spring);

        Near(v0, s.Velocity, 1e-12, "同向重定向必须保留速度（与规格 springTo 一致）");
    }

    [Test]
    public static void Retarget_ZeroVelocity_IsNoOpBesidesTarget()
    {
        var s = new DockSpring(Spring, 3.0);

        s.SpringToRetarget(1, Spring);

        Assert.True(s.Velocity == 0.0, "静止弹簧重定向后速度仍为 0");
        Near(1.0, s.Target, 1e-12, "目标应更新");
    }

    [Test]
    public static void SpringTo_StillKeepsReverseVelocity_RegressionGuard()
    {
        // 规格 §2.1：springTo 一律保留速度。这条钉住旧语义，防止"顺手把 SpringTo 也改了"。
        var s = Moving(0, +1);
        double v0 = s.Velocity;

        s.SpringTo(-1, Spring);

        Near(v0, s.Velocity, 1e-12, "SpringTo 必须继续保留反向速度（规格语义不变）");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 反向动量 → 折返位移（这是用户看到的"跳"）
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void Retarget_DoesNotOvershootPastStartInOldDirection()
    {
        var a = Moving(0, +1);
        double start = a.Value;
        a.SpringToRetarget(-2, Spring);
        double peak = start;
        for (int i = 0; i < 30; i++)
        {
            a.Step(Dt);
            peak = Math.Max(peak, a.Value);
        }

        Assert.True(peak <= start + 1e-9, $"清速后不得再朝旧方向前进：起点 {start:0.####}，峰值 {peak:0.####}");
    }

    [Test]
    public static void SpringTo_DoesOvershootPastStartInOldDirection_Control()
    {
        // 对照组：证明差异来自"清速"，而不是弹簧本身不会前进 —— 同一注入条件下旧语义确实会折返。
        var b = Moving(0, +1);
        double start = b.Value;
        b.SpringTo(-2, Spring);
        double peak = start;
        for (int i = 0; i < 30; i++)
        {
            b.Step(Dt);
            peak = Math.Max(peak, b.Value);
        }

        Assert.True(peak > start + 0.01, $"对照（SpringTo 保留速度）应当继续朝旧方向前进：起点 {start:0.####}，峰值 {peak:0.####}");
    }

    [Test]
    public static void Retarget_FrequentClicks_CutsBacktrack()
    {
        // 模拟"频繁快速点击"：每 100 ms 在两端之间换一次目标（1 项宽，与真实相邻两项同量级）。
        double Backtrack(bool retarget)
        {
            var s = new DockSpring(Spring, 0);
            double total = 0;
            double prev = s.Value;
            for (int click = 0; click < 8; click++)
            {
                double target = click % 2 == 0 ? 1.0 : 0.0;
                double dir = target > s.Value ? 1.0 : -1.0;
                if (retarget)
                {
                    s.SpringToRetarget(target, Spring);
                }
                else
                {
                    s.SpringTo(target, Spring);
                }

                for (int f = 0; f < 6; f++)
                {
                    s.Step(Dt);
                    double step = (s.Value - prev) * dir;
                    if (step < 0)
                    {
                        total += -step;
                    }

                    prev = s.Value;
                }
            }

            return total;
        }

        double oldBack = Backtrack(false);
        double newBack = Backtrack(true);

        Assert.True(oldBack > 0.0, "前置条件：旧语义下应存在反向位移");
        Assert.True(
            newBack < oldBack * 0.5,
            $"频繁连点的反向位移应显著下降：SpringTo {oldBack:0.####} 项 → SpringToRetarget {newBack:0.####} 项");
    }

    // ─────────────────────────────────────────────────────────────────────────
    // reverseKeep 参数
    // ─────────────────────────────────────────────────────────────────────────

    [Test]
    public static void Retarget_ReverseKeepHalf_RetainsHalfVelocity()
    {
        var s = Moving(0, +1);
        double v0 = s.Velocity;

        s.SpringToRetarget(-1, Spring, 0.5);

        Near(v0 * 0.5, s.Velocity, 1e-12, "reverseKeep=0.5 应保留一半反向速度");
    }

    [Test]
    public static void Retarget_ReverseKeepOne_EqualsSpringTo()
    {
        var a = Moving(0, +1);
        var b = Moving(0, +1);

        a.SpringToRetarget(-1, Spring, 1.0);
        b.SpringTo(-1, Spring);

        Near(b.Velocity, a.Velocity, 1e-12, "reverseKeep=1 必须等价于 SpringTo");
        Near(b.Value, a.Value, 1e-12, "值也不得被改动");
    }

    [Test]
    public static void Retarget_ReverseKeepOutOfRange_Throws()
    {
        var s = new DockSpring(Spring, 0);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => s.SpringToRetarget(1, Spring, 1.5),
            "reverseKeep > 1 必须抛出");

        var t = new DockSpring(Spring, 0);
        Assert.Throws<ArgumentOutOfRangeException>(
            () => t.SpringToRetarget(1, Spring, -0.1),
            "reverseKeep < 0 必须抛出");
    }
}
