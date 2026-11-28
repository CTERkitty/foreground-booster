using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// 钉住「前台抖动源」识别规则（<see cref="ForegroundJitterGuard"/>）。
/// <para>
/// 这套规则是 v1.2.21 加的：有些常驻程序每隔几秒把自己顶成前台又退回去，每顶一次引擎就要
/// 压制新前台 + 降回旧前台（6 条 FlushFileBuffers 记录）。规则按**行为**而不是进程名识别，
/// 所以必须钉住三条边界：抖动的要认出来、正常切换的不许误伤、用户自己在切换时也不许误伤。
/// </para>
/// </summary>
internal static class JitterTests
{
    private static ForegroundJitterGuard NewGuard() => new(new ForegroundJitterOptions
    {
        WindowMs = 60_000,
        HitsToFlag = 5,
        ShortDwellMs = 6_000,
        BanMs = 300_000,
        TrackCapacity = 64,
    });

    /// <summary>模拟一次「pid 前台停留 dwellMs 后被别人顶掉」，返回该次观察的判定。</summary>
    private static JitterVerdict Step(ForegroundJitterGuard guard, ref long now, int pid, int dwellMs, bool userActive = false)
    {
        var verdict = guard.Observe(pid, now, userActive);
        now += dwellMs;
        return verdict;
    }

    [Test]
    public static void Jitter_FastAlternation_IsFlagged()
    {
        // 典型抖动源：每 3 秒被顶掉一次，60 秒内足够多次。
        var guard = NewGuard();
        long now = 1_000;

        var flagged = false;
        for (var i = 0; i < 6; i++)
        {
            if (Step(guard, ref now, 4242, 3_000).Reason == "flagged")
            {
                flagged = true;
            }

            // 中间夹着别的进程（真实前台），保证「上一个」被结算。
            _ = guard.Observe(9001, now, false);
            now += 3_000;
        }

        Assert.True(flagged, "每 3 秒被顶一次、连续 6 轮的进程必须被判为抖动源。");
        Assert.True(guard.IsSuppressed(4242, now), "判定之后该 pid 必须处于跳过期内。");
    }

    [Test]
    public static void Jitter_LongDwell_IsNotFlagged()
    {
        // 用户正常使用：每个应用停 30 秒以上。
        var guard = NewGuard();
        long now = 1_000;

        for (var i = 0; i < 10; i++)
        {
            var verdict = Step(guard, ref now, 555, 30_000);
            Assert.False(verdict.Skip, "停留 30 秒的正常前台不该被判为抖动（第 " + (i + 1) + " 轮）。");
            _ = guard.Observe(666, now, false);
            now += 30_000;
        }

        Assert.False(guard.IsSuppressed(555, now), "正常前台不该进入跳过期。");
    }

    [Test]
    public static void Jitter_FewQuickSwitches_IsNotFlagged()
    {
        // 用户 Alt+Tab 来回切三四次（每次停 1 秒），次数不到阈值，不该判。
        var guard = NewGuard();
        long now = 1_000;

        for (var i = 0; i < 3; i++)
        {
            var verdict = Step(guard, ref now, 777, 1_000, userActive: true);
            Assert.False(verdict.Skip, "用户自己在切（次数未达阈值）不该被判（第 " + (i + 1) + " 轮）。");
            _ = guard.Observe(888, now, true);
            now += 1_000;
        }

        Assert.False(guard.IsSuppressed(777, now), "未达阈值不该进入跳过期。");
    }

    [Test]
    public static void Jitter_UserActive_SuppressesFlagging()
    {
        // 同样的高频切换，但每次都有键鼠输入 → 是用户在操作，规则必须让路。
        var guard = NewGuard();
        long now = 1_000;

        for (var i = 0; i < 10; i++)
        {
            var verdict = Step(guard, ref now, 1357, 2_000, userActive: true);
            Assert.False(verdict.Skip, "有键鼠输入时不许判抖动（第 " + (i + 1) + " 轮）。");
            _ = guard.Observe(2468, now, true);
            now += 2_000;
        }

        Assert.Equal(0, guard.FlaggedCount, "有用户输入时 FlaggedCount 必须保持 0。");
    }

    [Test]
    public static void Jitter_WindowExpiry_ClearsHistory()
    {
        // 抖动之后安静很久：窗口外的旧样本要被丢掉，不能一直赖在账上。
        var guard = NewGuard();
        long now = 1_000;

        for (var i = 0; i < 4; i++)
        {
            _ = guard.Observe(4242, now, false);
            now += 2_000;
            _ = guard.Observe(9001, now, false);
            now += 2_000;
        }

        // 静置 10 分钟，超过 WindowMs(60s)。
        now += 600_000;

        var verdict = guard.Observe(4242, now, false);
        Assert.False(verdict.Skip, "窗口外的旧样本不该继续触发判定。");
    }

    [Test]
    public static void Jitter_BanExpires()
    {
        var guard = NewGuard();
        long now = 1_000;
        var flaggedAt = -1L;

        for (var i = 0; i < 6 && flaggedAt < 0; i++)
        {
            if (Step(guard, ref now, 4242, 3_000).Reason == "flagged")
            {
                flaggedAt = now;
            }

            _ = guard.Observe(9001, now, false);
            now += 3_000;
        }

        Assert.True(flaggedAt > 0, "前置条件：必须先判定成功。");
        Assert.True(guard.IsSuppressed(4242, now), "跳过期应当是 300 秒，现在还在期内。");
        Assert.False(guard.IsSuppressed(4242, now + 300_001), "过了 300 秒必须自动解除。");
    }

    [Test]
    public static void Jitter_PidZeroIsIgnored()
    {
        var guard = NewGuard();
        long now = 1_000;

        var verdict = guard.Observe(0, now, false);
        Assert.False(verdict.Skip, "没有前台（pid<=0）时不该跳过任何东西。");
        Assert.Equal(0, guard.FlaggedCount, "pid<=0 不该产生判定。");
    }

    [Test]
    public static void Jitter_Reset_ClearsEverything()
    {
        var guard = NewGuard();
        long now = 1_000;

        for (var i = 0; i < 6; i++)
        {
            _ = guard.Observe(4242, now, false);
            now += 3_000;
            _ = guard.Observe(9001, now, false);
            now += 3_000;
        }

        guard.Reset();
        Assert.Equal(0, guard.FlaggedCount, "Reset 后 FlaggedCount 归零。");
        Assert.Equal(0, guard.SuppressedPids(now).Count, "Reset 后不该还有被跳过的 pid。");
    }
}
