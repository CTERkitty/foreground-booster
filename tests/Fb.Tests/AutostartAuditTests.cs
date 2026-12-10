using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T40：开机自启「配置 vs 实况」审核的测试（P1 + P2）。
///
/// <para>
/// <b>被测的是纯判定函数</b>（<see cref="AutostartAudit.Diagnose"/>），事实由用例直接构造，
/// 所以这里不需要伪造注册表、计划任务或 exe 文件 —— 判定规则与"怎么读系统"是解耦的
/// （见 <see cref="AutostartFacts"/> 的说明）。
/// </para>
///
/// <para>
/// <b>最重要的一组断言是"无法判定时不报警"。</b>这个功能的失败方向不对称：
/// 漏报一条不一致，用户继续被旧版/提权任务困扰；误报一条，用户会去改一个本来就对的设定，
/// 而且很可能在改的过程中把自启弄坏。所以凡是读不到的事实（RunLevel / 版本），
/// 都必须安静地跳过，这一点每个用例都单独钉过。
/// </para>
/// </summary>
internal static class AutostartAuditTests
{
    private const string CurrentExe = @"D:\MyAPP\ForegroundBooster\ForegroundBooster.exe";
    private const string OldExe = @"C:\Program Files\ForegroundBooster\ForegroundBooster-portable-win-x64\ForegroundBooster.exe";

    /// <summary>一个"一切正常"的基准事实：配置与实际一致、路径与版本都相同、自愈没失败。</summary>
    private static AutostartFacts Healthy(bool runAsAdmin = false) =>
        new(
            ConfiguredRunAsAdmin: runAsAdmin,
            AutoStartEnabled: true,
            TaskInstalled: true,
            TaskExe: CurrentExe,
            TaskRunLevel: runAsAdmin ? AutostartAudit.HighestRunLevel : AutostartAudit.LowestRunLevel,
            CurrentExe: CurrentExe,
            CurrentVersion: "1.2.31",
            TaskExeVersion: "1.2.31",
            RepairFailure: null);

    // ------------------------------------------------------------------
    // 基准：健康的机器必须一条问题都不报（否则这个提示条会变成噪音）
    // ------------------------------------------------------------------

    /// <summary>一致时不报任何问题 —— 普通档与管理员档各测一次。</summary>
    [Test]
    public static void AuditReportsNothingWhenEverythingIsConsistent()
    {
        foreach (var runAsAdmin in new[] { false, true })
        {
            var result = AutostartAudit.Diagnose(Healthy(runAsAdmin));
            Assert.False(result.NeedsAttention, "一致时不该有任何提示（runAsAdmin=" + runAsAdmin + "）");
            Assert.Equal(0, result.Issues.Count);
            Assert.Equal(string.Empty, result.Text);
            Assert.Equal("none", result.Kinds);
        }
    }

    // ------------------------------------------------------------------
    // P1 主症状：config 写 false，任务却是 RunLevel=Highest（远程机器的真实组合）
    // ------------------------------------------------------------------

    /// <summary>
    /// <b>P1 的核心用例。</b>远程机器 <c>autoStartRunAsAdmin=false</c>，但计划任务仍是提权的那条。
    /// 必须报 <see cref="AutostartIssueKind.RunLevelMismatch"/>，且文案里要给出「以管理员重新启动」
    /// 这条可照着做的修法（否则用户仍然改不动）。
    /// </summary>
    [Test]
    public static void AuditFlagsRunLevelMismatchWhenConfigSaysNormalButTaskIsElevated()
    {
        var facts = Healthy(runAsAdmin: false) with
        {
            TaskRunLevel = AutostartAudit.HighestRunLevel,
        };

        var result = AutostartAudit.Diagnose(facts);

        Assert.True(result.NeedsAttention, "配置与实际不符必须报出来");
        Assert.Equal(1, result.Issues.Count);
        Assert.Equal(AutostartIssueKind.RunLevelMismatch, result.Issues[0].Kind);
        Assert.True(result.Text.Contains("最高权限", StringComparison.Ordinal), result.Text);
        Assert.True(result.Text.Contains("以管理员重新启动", StringComparison.Ordinal), "修法必须可操作：" + result.Text);
        Assert.True(result.Text.Contains("0x80070005", StringComparison.Ordinal), "要说明为什么当前权限改不掉：" + result.Text);
        Assert.Equal("RunLevelMismatch", result.Kinds);
    }

    /// <summary>反方向：配置写管理员档，任务却是最低权限 → 单独一个类别，修法不同（关一次开一次）。</summary>
    [Test]
    public static void AuditFlagsReverseRunLevelMismatch()
    {
        var facts = Healthy(runAsAdmin: true) with
        {
            TaskRunLevel = AutostartAudit.LowestRunLevel,
        };

        var result = AutostartAudit.Diagnose(facts);

        Assert.Equal(1, result.Issues.Count);
        Assert.Equal(AutostartIssueKind.RunLevelMismatchReverse, result.Issues[0].Kind);
        Assert.True(result.Text.Contains("最低权限", StringComparison.Ordinal), result.Text);
    }

    /// <summary>自启压根没开 / 任务不存在时，"权限不符"无从谈起，不该报。</summary>
    [Test]
    public static void AuditSkipsRunLevelCheckWhenAutoStartIsOffOrTaskMissing()
    {
        var offAndHigh = Healthy(runAsAdmin: false) with
        {
            AutoStartEnabled = false,
            TaskRunLevel = AutostartAudit.HighestRunLevel,
        };
        Assert.False(AutostartAudit.Diagnose(offAndHigh).NeedsAttention, "自启没开时不该谈权限不符");

        var noTask = Healthy(runAsAdmin: false) with
        {
            TaskInstalled = false,
            TaskExe = null,
            TaskRunLevel = AutostartAudit.HighestRunLevel,
        };
        Assert.False(AutostartAudit.Diagnose(noTask).NeedsAttention, "任务不存在时不该谈权限不符");
    }

    /// <summary>RunLevel 读不到（COM 失败 / 权限不足）→ 无法判定 → <b>不报</b>，绝不猜。</summary>
    [Test]
    public static void AuditNeverGuessesWhenRunLevelIsUnreadable()
    {
        var facts = Healthy(runAsAdmin: false) with { TaskRunLevel = null };
        Assert.False(AutostartAudit.Diagnose(facts).NeedsAttention, "读不到运行级别时必须安静");
    }

    // ------------------------------------------------------------------
    // P2：版本倒挂（自启指向旧版）
    // ------------------------------------------------------------------

    /// <summary>
    /// <b>P2 的核心用例。</b>自启指着 <c>C:\Program Files\...</c> 的 v1.2.17，当前跑的是 v1.2.31
    /// —— 必须报 <see cref="AutostartIssueKind.VersionBehind"/>，并说清"开机跑旧版"这个后果。
    /// </summary>
    [Test]
    public static void AuditFlagsVersionBehindWhenAutostartPointsAtOlderExe()
    {
        var facts = Healthy() with
        {
            TaskExe = OldExe,
            TaskExeVersion = "1.2.17",
            CurrentVersion = "1.2.31",
        };

        var result = AutostartAudit.Diagnose(facts);

        Assert.True(result.NeedsAttention);
        Assert.Equal(1, result.Issues.Count);
        Assert.Equal(AutostartIssueKind.VersionBehind, result.Issues[0].Kind);
        Assert.True(result.Text.Contains("1.2.17", StringComparison.Ordinal), result.Text);
        Assert.True(result.Text.Contains("1.2.31", StringComparison.Ordinal), result.Text);
        Assert.True(result.Text.Contains("开机跑旧版", StringComparison.Ordinal), "要点明后果：" + result.Text);
    }

    /// <summary>
    /// 版本**相同**但路径不同（同时装了两份同版本）：报"路径不符"而不是"版本倒挂"，
    /// 修法也不同（关一次开一次即可，不必删目录）。
    /// </summary>
    [Test]
    public static void AuditFlagsPathMismatchWhenVersionsAreEqualButPathDiffers()
    {
        var facts = Healthy() with
        {
            TaskExe = OldExe,
            TaskExeVersion = "1.2.31",
            CurrentVersion = "1.2.31",
        };

        var result = AutostartAudit.Diagnose(facts);

        Assert.Equal(1, result.Issues.Count);
        Assert.Equal(AutostartIssueKind.PathMismatch, result.Issues[0].Kind);
        Assert.True(result.Text.Contains("关掉再打开", StringComparison.Ordinal), result.Text);
    }

    /// <summary>自启指向的版本**更高**（降级运行）：不报倒挂，但仍是路径不符，要说出来。</summary>
    [Test]
    public static void AuditTreatsNewerAutostartVersionAsPathMismatchNotInversion()
    {
        var facts = Healthy() with
        {
            TaskExe = OldExe,
            TaskExeVersion = "1.3.0",
            CurrentVersion = "1.2.31",
        };

        var result = AutostartAudit.Diagnose(facts);

        Assert.Equal(1, result.Issues.Count);
        Assert.Equal(AutostartIssueKind.PathMismatch, result.Issues[0].Kind);
    }

    /// <summary>自启 exe 的版本读不出来（文件已被删掉）→ 不报倒挂，但仍要报路径不符。</summary>
    [Test]
    public static void AuditNeverGuessesVersionWhenTaskExeVersionIsUnreadable()
    {
        var facts = Healthy() with
        {
            TaskExe = OldExe,
            TaskExeVersion = null,
        };

        var result = AutostartAudit.Diagnose(facts);

        Assert.Equal(1, result.Issues.Count);
        Assert.Equal(AutostartIssueKind.PathMismatch, result.Issues[0].Kind);
        Assert.False(result.Kinds.Contains("VersionBehind", StringComparison.Ordinal), "读不到版本时不能声称倒挂");
    }

    /// <summary>路径相同（大小写/尾部反斜杠差异不算不同）时不报任何问题。</summary>
    [Test]
    public static void AuditTreatsSamePathWithDifferentCasingAsIdentical()
    {
        var facts = Healthy() with
        {
            TaskExe = CurrentExe.ToUpperInvariant() + @"\",
        };

        Assert.False(AutostartAudit.Diagnose(facts).NeedsAttention, "同一路径的大小写/尾斜杠差异不该报警");
    }

    // ------------------------------------------------------------------
    // P1 第 3 条：自愈失败升级为可见
    // ------------------------------------------------------------------

    /// <summary>自愈失败（典型：0x80070005 改不动管理员建的任务）必须在结果里出现，并带上原始原因。</summary>
    [Test]
    public static void AuditSurfacesRepairFailure()
    {
        var facts = Healthy() with
        {
            RepairFailure = "已有同名计划任务由管理员创建，当前权限改不了。原始错误：0x80070005",
        };

        var result = AutostartAudit.Diagnose(facts);

        Assert.Equal(1, result.Issues.Count);
        Assert.Equal(AutostartIssueKind.RepairFailed, result.Issues[0].Kind);
        Assert.True(result.Text.Contains("0x80070005", StringComparison.Ordinal), result.Text);
        Assert.True(result.Text.Contains("本次启动", StringComparison.Ordinal), result.Text);
    }

    /// <summary>多个问题同时存在时：全部都报，且按固定顺序拼接（便于阅读、也便于测试）。</summary>
    [Test]
    public static void AuditCombinesMultipleIssuesInStableOrder()
    {
        var facts = new AutostartFacts(
            ConfiguredRunAsAdmin: false,
            AutoStartEnabled: true,
            TaskInstalled: true,
            TaskExe: OldExe,
            TaskRunLevel: AutostartAudit.HighestRunLevel,
            CurrentExe: CurrentExe,
            CurrentVersion: "1.2.31",
            TaskExeVersion: "1.2.17",
            RepairFailure: "拒绝访问");

        var result = AutostartAudit.Diagnose(facts);

        Assert.Equal(3, result.Issues.Count, "权限不符 + 版本倒挂 + 自愈失败");
        Assert.Equal(AutostartIssueKind.RunLevelMismatch, result.Issues[0].Kind);
        Assert.Equal(AutostartIssueKind.VersionBehind, result.Issues[1].Kind);
        Assert.Equal(AutostartIssueKind.RepairFailed, result.Issues[2].Kind);
        Assert.Equal("RunLevelMismatch,VersionBehind,RepairFailed", result.Kinds);
    }

    /// <summary>版本倒挂时不该再重复报一条"路径不符"（同一个根因，报两遍只会让用户困惑）。</summary>
    [Test]
    public static void AuditDoesNotDoubleReportPathWhenVersionBehind()
    {
        var facts = Healthy() with { TaskExe = OldExe, TaskExeVersion = "1.2.17" };
        var result = AutostartAudit.Diagnose(facts);

        Assert.Equal(1, result.Issues.Count);
        Assert.False(result.Kinds.Contains("PathMismatch", StringComparison.Ordinal), "倒挂已覆盖路径问题，不重复报");
    }

    // ------------------------------------------------------------------
    // 版本比较本身：必须按数值段比，不能按字符串比
    // ------------------------------------------------------------------

    /// <summary>
    /// <b>1.2.9 与 1.2.31 是这一条的关键。</b>字符串比较会得出 "1.2.9" &gt; "1.2.31"，
    /// 于是一个真实存在的版本倒挂会被判成"正常"。必须按数值段逐段比。
    /// </summary>
    [Test]
    public static void CompareVersionsUsesNumericSegmentsNotStringOrder()
    {
        Assert.Equal(-1, AutostartAudit.Compare("1.2.9", "1.2.31"), "1.2.9 必须小于 1.2.31");
        Assert.Equal(1, AutostartAudit.Compare("1.2.31", "1.2.9"));
        Assert.Equal(-1, AutostartAudit.Compare("1.2.17", "1.2.21"));
        Assert.Equal(0, AutostartAudit.Compare("1.2.31", "1.2.31"));
        Assert.Equal(1, AutostartAudit.Compare("1.10.0", "1.9.9"), "10 > 9（数值，不是字符）");
    }

    /// <summary>段数不同时短的一方补 0：1.2 == 1.2.0，1.2 &lt; 1.2.1。</summary>
    [Test]
    public static void CompareVersionsPadsMissingSegmentsWithZero()
    {
        Assert.Equal(0, AutostartAudit.Compare("1.2", "1.2.0"));
        Assert.Equal(-1, AutostartAudit.Compare("1.2", "1.2.1"));
        Assert.Equal(1, AutostartAudit.Compare("2", "1.99.99"));
    }

    /// <summary>构建元数据后缀（+sha）要裁掉；预发布后缀（-beta）属于"无法判定"，返回 null 而不是猜。</summary>
    [Test]
    public static void CompareVersionsHandlesBuildMetadataAndRejectsPreRelease()
    {
        Assert.Equal(0, AutostartAudit.Compare("1.2.31+abc123", "1.2.31"), "+sha 应被裁掉");
        Assert.True(AutostartAudit.Compare("1.2.31-beta", "1.2.31") is null, "预发布后缀无法判定");
        Assert.True(AutostartAudit.Compare(null, "1.2.31") is null);
        Assert.True(AutostartAudit.Compare("", "1.2.31") is null);
        Assert.True(AutostartAudit.Compare("abc", "1.2.31") is null);
    }
}