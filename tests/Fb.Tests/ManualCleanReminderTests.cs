using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T13（「频繁手动清理」提醒）判据测试。
///
/// <para>
/// 全部是纯逻辑：判据类型不读时钟、不做任何 native 调用，时间与释放量一律由用例给定，
/// 所以结论与"测试机上此刻几点、内存多少"无关，也**不会**触发任何真实清理
/// （本机令牌是 elevated 的，碰内核的测试必须用替身，见 <c>FakeStepNative</c>；这里根本没走到那一步）。
/// </para>
///
/// <para>
/// 两向都钉住：满足触发条件时提醒出现（用例 4 / 5 的另一半），不满足时不出现
/// （用例 3 / 5 / 6 / 7 / 8 的尾段）。
/// </para>
/// </summary>
internal static class ManualCleanReminderTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    private const long EightGb = 8L * 1024 * 1024 * 1024;
    private const long HundredMb = 100L * 1024 * 1024;

    // ------------------------------------------------------------------
    // 文案：逐字
    // ------------------------------------------------------------------

    [Test]
    public static void ReminderTextIsVerbatimUserWording()
    {
        // 需求原文（用户逐字指定）。下面这一段不做任何拼接、不做任何 trim，
        // 与 Fb.Core 里的常量必须一字不差：不许改字、不许改标点、不许加"温馨提示"之类的包装。
        const string expected = "频繁的手动清理内存并不一定提升流畅度，反而因为要回写重读导致系统卡顿";

        Assert.Equal(expected.Length, ManualCleanReminder.Text.Length, "长度不一致，说明有字被增删。");

        // 逐字符比对（不只依赖字符串相等，出问题时能指出第一个不同的位置）。
        for (var i = 0; i < expected.Length; i++)
        {
            if (expected[i] != ManualCleanReminder.Text[i])
            {
                throw new AssertionException(
                    $"第 {i} 个字符不一致：期望 <{expected[i]}>(U+{(int)expected[i]:X4})，"
                    + $"实际 <{ManualCleanReminder.Text[i]}>(U+{(int)ManualCleanReminder.Text[i]:X4})。");
            }
        }

        Assert.Equal(expected, ManualCleanReminder.Text);
        Assert.False(ManualCleanReminder.Text.EndsWith("。", StringComparison.Ordinal), "原文末尾没有句号，不得添加。");
        Assert.False(ManualCleanReminder.Text.Contains('\n') || ManualCleanReminder.Text.Contains('\r'), "必须是单行文案。");
        Assert.False(ManualCleanReminder.Text.StartsWith(" ", StringComparison.Ordinal), "不得有前导空格。");
    }

    // ------------------------------------------------------------------
    // 默认阈值（改这几个数就等于改产品行为，所以钉住）
    // ------------------------------------------------------------------

    [Test]
    public static void ReminderDefaultsAreTenMinutesThreeTimes256MbAndThirtyMinutes()
    {
        var options = ManualCleanReminderOptions.Default;

        Assert.Equal(TimeSpan.FromMinutes(10), options.Window);
        Assert.Equal(3, options.CountThreshold);
        Assert.Equal(256L * 1024 * 1024, options.MinReleasedBytes);
        Assert.Equal(TimeSpan.FromMinutes(30), options.HoldAfterRemind);

        Assert.Equal(10, ManualCleanReminderOptions.DefaultWindowMinutes);
        Assert.Equal(3, ManualCleanReminderOptions.DefaultCountThreshold);
        Assert.Equal(256, ManualCleanReminderOptions.DefaultMinReleasedMb);
        Assert.Equal(30, ManualCleanReminderOptions.DefaultHoldMinutes);
    }

    // ------------------------------------------------------------------
    // 触发：窗口内多次 + 本次确有可观释放
    // ------------------------------------------------------------------

    [Test]
    public static void ReminderStaysSilentForTheFirstTwoManualCleans()
    {
        var reminder = new ManualCleanReminder();

        // 手动激进档单次实测可释放 8GB —— 一次两次正是用户要的效果，这时候开口就是噪音。
        var first = reminder.Observe(T0, EightGb);
        Assert.False(first.Show, "第 1 次手动清理不得出现提醒。");
        Assert.Equal(1, first.CountInWindow);

        var second = reminder.Observe(T0.AddMinutes(2), EightGb);
        Assert.False(second.Show, "第 2 次手动清理不得出现提醒（手滑点两下属于正常试用）。");
        Assert.Equal(2, second.CountInWindow);
        Assert.False(second.WindowSatisfied);
        Assert.True(second.ReleasedSatisfied);
    }

    [Test]
    public static void ReminderAppearsOnTheThirdManualCleanWithinWindow()
    {
        var reminder = new ManualCleanReminder();

        reminder.Observe(T0, EightGb);
        reminder.Observe(T0.AddMinutes(2), EightGb);
        var third = reminder.Observe(T0.AddMinutes(4), EightGb);

        Assert.True(third.Show, "10 分钟内的第 3 次手动清理必须出现提醒。");
        Assert.Equal(3, third.CountInWindow);
        Assert.True(third.WindowSatisfied);
        Assert.True(third.ReleasedSatisfied);
        Assert.False(third.HeldFromEarlierRemind, "这是本次新触发的，不是靠保持期显示。");
    }

    [Test]
    public static void ReminderStaysSilentWhenThisCleanReleasedLittle()
    {
        var reminder = new ManualCleanReminder();

        reminder.Observe(T0, EightGb);
        reminder.Observe(T0.AddMinutes(1), EightGb);

        // 第 3 次只清出 100MB：这次几乎没有产生"回写重读"的代价，不加一句说教。
        var third = reminder.Observe(T0.AddMinutes(2), HundredMb);
        Assert.False(third.Show, "本次释放量不足门槛时不得出现提醒。");
        Assert.True(third.WindowSatisfied, "次数这一条其实是满足的——挡住它的是释放量。");
        Assert.False(third.ReleasedSatisfied);
    }

    [Test]
    public static void ReminderDoesNotCountCleansOutsideTheWindow()
    {
        var reminder = new ManualCleanReminder();

        // 每次相隔 11 分钟：任何时刻窗口（10 分钟）内都只有这一次，不构成"频繁"。
        var first = reminder.Observe(T0, EightGb);
        var second = reminder.Observe(T0.AddMinutes(11), EightGb);
        var third = reminder.Observe(T0.AddMinutes(22), EightGb);

        Assert.False(first.Show);
        Assert.False(second.Show);
        Assert.False(third.Show, "窗口外的清理不参与计数。");
        Assert.Equal(1, third.CountInWindow);
        Assert.False(third.WindowSatisfied);
    }

    // ------------------------------------------------------------------
    // 保持期：出现后不闪、过期后自行消失（"不常驻"）
    // ------------------------------------------------------------------

    [Test]
    public static void ReminderPersistsForTheHoldPeriodThenDisappears()
    {
        var reminder = new ManualCleanReminder();

        reminder.Observe(T0, EightGb);
        reminder.Observe(T0.AddMinutes(1), EightGb);
        var third = reminder.Observe(T0.AddMinutes(2), EightGb);
        Assert.True(third.Show);

        // 触发之后：30 分钟内一直应显示，超过就不该再占版面（界面每秒问一次 ShouldShow）。
        Assert.True(reminder.ShouldShow(T0.AddMinutes(2)));
        Assert.True(reminder.ShouldShow(T0.AddMinutes(31)));
        Assert.False(reminder.ShouldShow(T0.AddMinutes(33)), "距上次提醒满 30 分钟后必须自行消失。");
    }

    [Test]
    public static void ReminderIsNotDroppedByALowReleaseCleanDuringHoldPeriod()
    {
        var reminder = new ManualCleanReminder();

        reminder.Observe(T0, EightGb);
        reminder.Observe(T0.AddMinutes(1), EightGb);
        reminder.Observe(T0.AddMinutes(2), EightGb);

        // 提醒已出现；用户又在 3 分钟后再清一次，这次只清出 100MB。
        // 释放量门槛不满足，但提示不许因此闪一下就没（保持期内继续显示）。
        var fourth = reminder.Observe(T0.AddMinutes(5), HundredMb);
        Assert.True(fourth.Show, "保持期内不得因为一次低释放量的清理把提醒抖掉。");
        Assert.True(fourth.HeldFromEarlierRemind);

        // 反向：保持期过后，一次孤立的清理（窗口内只有这一次）不满足条件 → 不显示。
        var later = reminder.Observe(T0.AddMinutes(40), HundredMb);
        Assert.False(later.Show, "保持期过后、且本次不成规模，提醒必须消失。");
        Assert.Equal(1, later.CountInWindow);
    }

    [Test]
    public static void ReminderHoldPeriodIsNotExtendedByNonTriggeringCleans()
    {
        var reminder = new ManualCleanReminder();

        reminder.Observe(T0, EightGb);
        reminder.Observe(T0.AddMinutes(1), EightGb);
        var third = reminder.Observe(T0.AddMinutes(2), EightGb);
        Assert.True(third.Show);

        // 18 分钟后再清一次：这一次本身不构成触发（窗口内只剩它自己），只是靠保持期继续显示。
        // 保持期的起点是**最近一次真正触发**的时刻（T0+2），而不是"最近一次清理"——
        // 否则用户偶尔清一次就能把这条提醒无限续命，那就等于常驻了。
        var casual = reminder.Observe(T0.AddMinutes(20), EightGb);
        Assert.True(casual.Show);
        Assert.True(casual.HeldFromEarlierRemind, "这一次本身不满足触发条件，显示是靠保持期。");
        Assert.False(reminder.ShouldShow(T0.AddMinutes(45)), "距最近一次触发已 43 分钟，提醒必须消失。");
    }

    // ------------------------------------------------------------------
    // 可注入与健壮性
    // ------------------------------------------------------------------

    [Test]
    public static void ReminderThresholdsAreInjectable()
    {
        // 判据不是写死的：阈值全在 Options 上，将来若要接 config.json 只需换一个实例。
        var options = new ManualCleanReminderOptions
        {
            Window = TimeSpan.FromMinutes(5),
            CountThreshold = 2,
            MinReleasedBytes = 64L * 1024 * 1024,
            HoldAfterRemind = TimeSpan.FromMinutes(1),
        };

        var reminder = new ManualCleanReminder(options);
        Assert.Equal(options, reminder.Options);

        // 5 分钟窗口 + 2 次 + 64MB：第 2 次就该出现（默认阈值下这一次是不会出现的）。
        Assert.False(reminder.Observe(T0, 64L * 1024 * 1024).Show);
        Assert.True(reminder.Observe(T0.AddMinutes(1), 64L * 1024 * 1024).Show);
        Assert.False(reminder.ShouldShow(T0.AddMinutes(3)), "保持期只有 1 分钟，3 分钟后应已消失。");
    }

    [Test]
    public static void ReminderSurvivesClockGoingBackwards()
    {
        // 时钟回拨（对时 / 睡眠唤醒）不该抛，也不该让"窗口裁剪"把全部记录留下导致队列无限增长。
        var reminder = new ManualCleanReminder();

        var forward = reminder.Observe(T0.AddMinutes(20), EightGb);
        Assert.Equal(1, forward.CountInWindow);

        var backwards = reminder.Observe(T0, EightGb);
        Assert.Equal(2, backwards.CountInWindow);
        Assert.False(backwards.Show);
    }
}
