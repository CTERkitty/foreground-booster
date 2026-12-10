using System.Globalization;

namespace Fb.Core;

/// <summary>自启通道的「实际状态」快照：全部由调用方（<c>ShellServices</c>）读系统得到后塞进来。</summary>
/// <remarks>
/// <b>为什么是"事实入参"而不是自己去读系统。</b>本类要回答的是纯粹的判定问题
/// （配置与实况是否一致、自启指向的版本是不是旧的），把读取留给调用方有两个好处：
/// ① 判定逻辑可以在测试里用任意组合的事实直接验证，不需要伪造注册表/计划任务/文件；
/// ② 将来多一条通道（或换一种读法）只需要改调用方，判定规则一个字都不用动。
/// </remarks>
/// <param name="ConfiguredRunAsAdmin">用户配置里的 <c>autoStartRunAsAdmin</c>（意图）。</param>
/// <param name="AutoStartEnabled">自启当前是否开着（三处任一存在即为 true）。</param>
/// <param name="TaskInstalled">登录计划任务是否存在。</param>
/// <param name="TaskExe">计划任务动作里记的 exe 路径（读不到为 null）。</param>
/// <param name="TaskRunLevel">计划任务的运行级别：0 = 最低权限，1 = 最高权限（读不到为 null）。</param>
/// <param name="CurrentExe">当前**正在运行**的 exe 路径（<c>Environment.ProcessPath</c>）。</param>
/// <param name="CurrentVersion">当前运行实例的版本串，如 <c>1.2.31</c>。</param>
/// <param name="TaskExeVersion">自启 exe 的文件版本串（读不到为 null = 无法判定，按"不报"处理）。</param>
/// <param name="RepairFailure">本次启动自愈失败时的原因（成功或没跑为 null）。</param>
public sealed record AutostartFacts(
    bool ConfiguredRunAsAdmin,
    bool AutoStartEnabled,
    bool TaskInstalled,
    string? TaskExe,
    int? TaskRunLevel,
    string? CurrentExe,
    string? CurrentVersion,
    string? TaskExeVersion,
    string? RepairFailure);

/// <summary>一条要在设置页上显示的自启问题。<see cref="Kind"/> 供测试断言，<see cref="Text"/> 给用户看。</summary>
/// <param name="Kind">问题类别。</param>
/// <param name="Text">面向用户的中文说明，含可照着做的修法。</param>
public sealed record AutostartIssue(AutostartIssueKind Kind, string Text);

/// <summary>自启问题的类别。<b>顺序即拼接顺序</b>（配置不符 → 版本倒挂 → 路径不符 → 自愈失败）。</summary>
public enum AutostartIssueKind
{
    /// <summary>配置写「普通权限」，但计划任务实际是最高权限（远程机器的核心症状）。</summary>
    RunLevelMismatch = 0,

    /// <summary>配置写「管理员权限」，但计划任务实际是最低权限。</summary>
    RunLevelMismatchReverse = 1,

    /// <summary>自启指向的 exe 版本**低于**当前运行的版本（开机跑旧版）。</summary>
    VersionBehind = 2,

    /// <summary>自启指向的 exe 与当前运行的 exe 不是同一个文件（且版本无法比较或相同）。</summary>
    PathMismatch = 3,

    /// <summary>本次启动的自愈没能写成功（典型：计划任务由管理员创建，当前权限改不了）。</summary>
    RepairFailed = 4,
}

/// <summary>一次审核的结论。</summary>
/// <param name="Issues">按 <see cref="AutostartIssueKind"/> 顺序排列的问题清单，可能为空。</param>
public sealed record AutostartAuditResult(IReadOnlyList<AutostartIssue> Issues)
{
    /// <summary>需要在设置页显示警告条时为 true。</summary>
    public bool NeedsAttention => Issues.Count > 0;

    /// <summary>多行文本，直接绑到设置页的警告条；无问题时为空串（绑定用 EmptyToCollapsed 收起）。</summary>
    public string Text => Issues.Count == 0
        ? string.Empty
        : string.Join(Environment.NewLine + Environment.NewLine, Issues.Select(i => i.Text));

    /// <summary>只含类别的一行摘要，供日志用。</summary>
    public string Kinds => Issues.Count == 0
        ? "none"
        : string.Join(",", Issues.Select(i => i.Kind.ToString()));
}

/// <summary>
/// 开机自启的「配置 vs 实况」审核。把过去只写进日志（而且日志级别设成 Error 就看不到）的
/// 不一致，变成设置页上一条**看得见、能照着修**的警告。
///
/// <para>
/// <b>第一职责是"说清楚"，不是"自动修"。</b>这些不一致里有两类根本修不了：由管理员创建的计划任务，
/// 普通权限连改都改不动（<c>0x80070005</c>）；自启指向另一份安装目录时，删它同样要管理员权限。
/// 所以这里的产出是**可操作的指引**，而不是一个"修一下"按钮——按下去必然失败反而更糟。
/// </para>
///
/// <para>
/// <b>无法判定时一律不报。</b><see cref="AutostartFacts.TaskRunLevel"/> 为 null（计划任务读不到）
/// 或 <see cref="AutostartFacts.TaskExeVersion"/> 为 null（版本读不出来，例如 exe 已被删掉）
/// 时，对应的判定直接跳过。理由与保留策略同源：误报一条"你配置错了"会让用户去改一个本来就对的设定。
/// </para>
/// </summary>
public static class AutostartAudit
{
    /// <summary>把已读到的事实翻译成"要不要在设置页报警"。</summary>
    public static AutostartAuditResult Diagnose(AutostartFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        var issues = new List<AutostartIssue>();

        // ① 运行级别与配置不符：远程机器的核心症状——config 写 false，任务却是提权的。
        //    只有在自启确实开着、任务确实存在时才谈得上"不符"；否则只是"还没建"。
        if (facts.AutoStartEnabled && facts.TaskInstalled && facts.TaskRunLevel is int level)
        {
            if (!facts.ConfiguredRunAsAdmin && level == HighestRunLevel)
            {
                issues.Add(new AutostartIssue(
                    AutostartIssueKind.RunLevelMismatch,
                    "开机自启的实际权限与你设置里选的不一致：设置里是「普通权限」，"
                    + "但登录计划任务仍然是「最高权限」。这条任务多半是以前用管理员权限创建的，"
                    + "当前权限改不掉它（会报 0x80070005），所以每次开机都会以管理员身份启动。"
                    + "修法：先点下面的「以管理员重新启动」，再打开「以管理员权限自启」这个开关一次"
                    + "（重建时会把任务控制权交回当前用户），然后按你的真实需要把它关回普通权限。"));
            }
            else if (facts.ConfiguredRunAsAdmin && level == LowestRunLevel)
            {
                issues.Add(new AutostartIssue(
                    AutostartIssueKind.RunLevelMismatchReverse,
                    "开机自启的实际权限与你设置里选的不一致：设置里是「以管理员权限自启」，"
                    + "但登录计划任务仍是「最低权限」。"
                    + "修法：点「以管理员重新启动」，再把这个开关关一次、开一次，任务就会用最高权限重建。"));
            }
        }

        // ② 版本倒挂：自启指向的 exe 比当前运行的旧 → 开机永远跑旧版。
        //    这一条比"路径不同"更能说明后果，所以先判它，并在命中时不再重复报路径不符。
        var comparison = Compare(facts.TaskExeVersion, facts.CurrentVersion);
        var versionBehind = comparison is int diff && diff < 0;

        if (!string.IsNullOrWhiteSpace(facts.TaskExe) &&
            !string.IsNullOrWhiteSpace(facts.CurrentExe) &&
            !PathsEqual(facts.TaskExe, facts.CurrentExe))
        {
            if (versionBehind)
            {
                issues.Add(new AutostartIssue(
                    AutostartIssueKind.VersionBehind,
                    "开机自启指向的是旧版本：自启运行 " + Describe(facts.TaskExe, facts.TaskExeVersion)
                    + "，而你现在打开的是 " + Describe(facts.CurrentExe, facts.CurrentVersion)
                    + "。结果是每次开机跑旧版、你手动打开的才是新版。"
                    + "修法：把旧版本那份目录整个删掉（或改名），然后在**当前这份**文件夹里打开一次程序，"
                    + "自启会自动改指向这里；若那条计划任务由管理员创建、改不了，就点「以管理员重新启动」"
                    + "再打开一次本页。"));
            }
            else
            {
                issues.Add(new AutostartIssue(
                    AutostartIssueKind.PathMismatch,
                    "开机自启指向的不是当前这份程序：自启 " + Describe(facts.TaskExe, facts.TaskExeVersion)
                    + "，当前 " + Describe(facts.CurrentExe, facts.CurrentVersion)
                    + "。换目录或同时装了两份时会这样，开机跑的可能是另一份。"
                    + "修法：在本页把「开机自动启动」关掉再打开一次，自启就会改指向当前所在位置。"));
            }
        }

        // ③ 自愈失败：过去只写一条 WARN 日志，用户把日志级别设成 Error 就永远看不到。
        if (!string.IsNullOrWhiteSpace(facts.RepairFailure))
        {
            issues.Add(new AutostartIssue(
                AutostartIssueKind.RepairFailed,
                "本次启动尝试修复开机自启失败：" + facts.RepairFailure.Trim()
                + " 自启可能仍指向旧位置或旧版本。"));
        }

        return new AutostartAuditResult(issues);
    }

    /// <summary>计划任务 <c>TASK_RUNLEVEL_HIGHEST</c>。</summary>
    public const int HighestRunLevel = 1;

    /// <summary>计划任务 <c>TASK_RUNLEVEL_LUA</c>（最低权限）。</summary>
    public const int LowestRunLevel = 0;

    /// <summary>
    /// 比较两个版本串：返回负/零/正，或 null（任一无法解析 → 无法判定）。
    /// <para>
    /// 按**数值段**逐段比较（<c>1.2.31</c> vs <c>1.2.9</c> 必须判成新版更大），
    /// 绝不能用字符串比较——那会把 <c>1.2.9</c> 判成大于 <c>1.2.31</c>。
    /// 段数不同时短的一方补 0（<c>1.2</c> 与 <c>1.2.0</c> 相等）。
    /// 认不出数字的段（如 <c>1.2.31-beta</c> 的 <c>beta</c>）整条视为无法判定，
    /// 宁可不说，也不给一个可能是错的结论。
    /// </para>
    /// </summary>
    public static int? Compare(string? left, string? right)
    {
        var a = Parse(left);
        var b = Parse(right);
        if (a is null || b is null)
        {
            return null;
        }

        var length = Math.Max(a.Count, b.Count);
        for (var i = 0; i < length; i++)
        {
            var x = i < a.Count ? a[i] : 0;
            var y = i < b.Count ? b[i] : 0;
            if (x != y)
            {
                return x < y ? -1 : 1;
            }
        }

        return 0;
    }

    private static List<int>? Parse(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        // 裁掉可能存在的构建元数据/预发布后缀，再按点分。
        var trimmed = version.Trim();
        var plus = trimmed.IndexOf('+');
        if (plus >= 0)
        {
            trimmed = trimmed[..plus];
        }

        var parts = trimmed.Split('.');
        var numbers = new List<int>(parts.Length);
        foreach (var part in parts)
        {
            if (!int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out var value))
            {
                return null;
            }

            numbers.Add(value);
        }

        return numbers;
    }

    private static bool PathsEqual(string left, string right)
    {
        try
        {
            return string.Equals(
                Path.GetFullPath(left).TrimEnd('\\'),
                Path.GetFullPath(right).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // 路径里有非法字符：退回原样比较，至少不会因为一个坏路径把整条判定吞掉。
            return string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string Describe(string? path, string? version)
    {
        var p = string.IsNullOrWhiteSpace(path) ? "(未知)" : path;
        return string.IsNullOrWhiteSpace(version) ? p : p + "（" + version + "）";
    }
}