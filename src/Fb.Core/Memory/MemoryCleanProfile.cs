namespace Fb.Core;

/// <summary>
/// 清理**力度档**（M6，2026-11）。
///
/// <para>
/// 存在的理由只有一个：**手动与自动两条路径必须给出不同力度**。
/// 用户点「立即清理」是明确表达意图，他要的是立竿见影（清全部 standby + 尽可能多的进程）；
/// 而自动清理（定时/阈值轮、以及 M5 的"游戏/全屏结束后一次"）必须保持低频保守——
/// 清得越狠，之后重新读写内存的抖动越明显，游戏里就会卡。
/// </para>
///
/// <para>
/// <b>默认值恒为 <see cref="Conservative"/>。</b>这是刻意的：所有既有调用方（自动路径、
/// M5 事件路径、CLI <c>--scheduled</c>、以及任何忘了传档位的新代码）拿到的都是保守档，
/// 于是"自动路径绝不被激进"这条红线不依赖调用方记得传参。
/// </para>
/// </summary>
public enum MemoryCleanProfile
{
    /// <summary>
    /// 保守档：standby 用 <c>cmd=5</c>（只清**低优先级**），候选筛选沿用配置里的
    /// <c>thresholdMb</c> / <c>maxProcesses</c>。**自动路径恒用这一档。**
    /// </summary>
    Conservative = 0,

    /// <summary>
    /// 激进档：standby 用 <c>cmd=4</c>（清**全部**），候选不受 <c>maxProcesses</c> /
    /// <c>thresholdMb</c> 约束（不设数量上限、工作集门槛降到
    /// <see cref="MemoryCleanProfiles.AggressiveThresholdMb"/>），
    /// 工作集改用**全局命令** <c>cmd=2</c>（一条清空所有进程，M8），
    /// 并且**多一步**注册表缓存（类 155，M8）。
    /// <b>只给手动路径</b>（UI「立即清理」/ 显式手动 CLI）。
    ///
    /// <para>
    /// 它**不放开**任何安全保护：用户白名单、关键进程（<c>IsProcessCritical</c> / session 0 /
    /// 系统分类）、前台进程、拿不到创建时间的进程、以及调用方给的 <c>onlyPids</c> 作用域
    /// 一条都不动（见 <see cref="MemoryCleaner.SelectCandidates"/>）。
    /// </para>
    ///
    /// <para>
    /// <b>两条"越界"动作用的是另外两种授权，不是"放开筛选"</b>（M8）：
    /// </para>
    /// <list type="number">
    ///   <item><b>全局清空工作集</b>（<c>cmd=2</c>）确实会碰到白名单/前台/系统进程——
    ///   它不是"筛得更宽"，而是**另一条命令**：内核遍历整个进程表。它的授权来自
    ///   "用户点了「立即清理」"这一动作本身，代价（全机程序随后要重新缺页换入）由用户当场承担。
    ///   因此它在 <c>--only-pid</c> 收窄时**不执行**（执行的前提是 <c>onlyPids</c> 为空）。</item>
    ///   <item><b>注册表缓存</b>（类 155）只出现在激进档的计划里
    ///   （<see cref="MemoryCleanPipeline.PlanFor"/>），保守档的计划不含这一步。</item>
    /// </list>
    /// </summary>
    Aggressive = 1,

    /// <summary>
    /// 仅待命页档（T38）：**只清低优先级待命页，一个进程都不碰**。
    /// <para>
    /// 用途：用户在同一次深度清理后的 10 分钟内再按一次「立即清理」——那时系统缓存刚清过，
    /// 再跑一遍进程工作集修剪既没有收益，又会让刚被换出的页面立刻被重新读回（等于白折腾）。
    /// 这一档只回收系统缓存的待命页，代价最小。
    /// </para>
    /// <para>
    /// 与 <see cref="Conservative"/> 的区别：保守档**仍会**修剪进程工作集（门槛 300MB / 上限 30 个）、
    /// 合并物理页、刷脏页。本档这三步全部跳过，只留 standby 一步（<c>cmd=5</c>，只清低优先级）。
    /// </para>
    /// </summary>
    StandbyOnly = 2,
}

/// <summary>
/// 力度档的常量与规则：**唯一真相**。CLI / UI / 测试都从这里取数字，不各自再写一份
/// （"两个地方各写一个 300"迟早会分叉，而分叉出来的正是"手动清理为什么没效果"这类问题）。
/// </summary>
public static class MemoryCleanProfiles
{
    /// <summary>保守档的稳定 token（日志/JSON/UI 共用）。</summary>
    public const string ConservativeToken = "conservative";

    /// <summary>激进档的稳定 token。</summary>
    public const string AggressiveToken = "aggressive";

    /// <summary>
    /// 激进档的有效工作集下限（MB）：<c>1</c>。
    ///
    /// <para>
    /// 为什么是 1 而不是 0：0 会让 <c>thresholdMb=0</c> 这个数字在输出里读作"门槛被关掉了"，
    /// 而 1MB 已经低于任何真实进程的工作集（连 conhost 都有几 MB），效果等价于"不设门槛"，
    /// 但输出里仍然是一个明确的数字。小于等于该值的进程会被记 <c>small</c> 排除——
    /// 仍然**如实计数**，不是静默放过。
    /// </para>
    /// </summary>
    public const int AggressiveThresholdMb = 1;

    /// <summary>
    /// 激进档的进程数上限：<c>0</c> = 不设上限（清完所有通过安全筛选的候选，按工作集降序）。
    ///
    /// <para>
    /// 代价要说清楚：每个候选都要 Open + Trim + 读回，几百个进程时这一轮会花 1–3 秒
    /// （UI 上表现为「正在清理…」多转一会儿），且很小的工作集修剪后立刻会被重新读回、
    /// 收益接近 0。用户明确要求"立竿见影"，这个代价是可接受的——但**只在这条手动路径上**。
    /// </para>
    /// </summary>
    public const int AggressiveMaxProcesses = 0;

    /// <summary>档位 → 稳定 token。</summary>
    public static string Token(MemoryCleanProfile profile) => profile switch
    {
        MemoryCleanProfile.Aggressive => AggressiveToken,
        MemoryCleanProfile.StandbyOnly => StandbyOnlyToken,
        _ => ConservativeToken,
    };

    /// <summary>仅待命页档的稳定 token。</summary>
    public const string StandbyOnlyToken = "standby-only";

    /// <summary>稳定 token → 档位（认不出来按保守档处理：fail-safe，绝不因拼错而变激进）。</summary>
    public static MemoryCleanProfile FromToken(string? token) =>
        string.Equals(token, AggressiveToken, StringComparison.OrdinalIgnoreCase)
            ? MemoryCleanProfile.Aggressive
            : string.Equals(token, StandbyOnlyToken, StringComparison.OrdinalIgnoreCase)
                ? MemoryCleanProfile.StandbyOnly
                : MemoryCleanProfile.Conservative;

    /// <summary>本轮**实际**生效的限制。保守档取配置值，激进档取本类的两个常量。</summary>
    public static MemoryCleanLimits EffectiveLimits(MemoryCleanProfile profile, MemoryCleanOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        return profile switch
        {
            MemoryCleanProfile.Aggressive => new MemoryCleanLimits(AggressiveThresholdMb, AggressiveMaxProcesses),
            // T38：仅待命页档不剪进程，候选上限给 0（不设限）也无妨——计划里根本没有 WorkingSets 这一步。
            MemoryCleanProfile.StandbyOnly => new MemoryCleanLimits(options.ThresholdMb, 0),
            _ => new MemoryCleanLimits(options.ThresholdMb, options.MaxProcesses),
        };
    }

    /// <summary>
    /// 一行说明（CLI 人类摘要与日志共用）：<c>aggressive thresholdMb=1 maxProcesses=unlimited</c>。
    /// </summary>
    public static string Describe(MemoryCleanProfile profile, MemoryCleanLimits limits) =>
        Token(profile)
        + " thresholdMb=" + limits.ThresholdMb.ToString(System.Globalization.CultureInfo.InvariantCulture)
        + " maxProcesses=" + limits.DescribeMaxProcesses();

    /// <summary>
    /// 这一档的 standby 命令值：激进档 <c>4</c>（清全部）、保守档 <c>5</c>（只清低优先级）。
    ///
    /// <para>
    /// 值得单独写成方法并公开：它是本次（M6）"手动清理为什么终于明显了"的核心，
    /// 而串起它的两个命令值分别在
    /// <see cref="NtSetSystemInformationPurger.AllStandbyCommand"/> 与
    /// <see cref="NtSetSystemInformationPurger.LowPriorityStandbyCommand"/>，
    /// 各有注释说明区别与适用场景。
    /// </para>
    /// </summary>
    public static int StandbyCommand(MemoryCleanProfile profile) =>
        profile == MemoryCleanProfile.Aggressive
            ? NtSetSystemInformationPurger.AllStandbyCommand
            : NtSetSystemInformationPurger.LowPriorityStandbyCommand;
}

/// <summary>
/// 一轮清理**实际**使用的候选限制。用它而不是直接读 <see cref="MemoryCleanOptions"/>：
/// 激进档下这两个值来自档位常量，与配置里的值**无关**，输出里必须显示生效的那个数。
/// </summary>
public readonly record struct MemoryCleanLimits(int ThresholdMb, int MaxProcesses)
{
    /// <summary><see cref="MaxProcesses"/> 取该值表示"不设上限"。</summary>
    public const int Unlimited = 0;

    /// <summary>是否不设进程数上限。</summary>
    public bool IsUnlimited => MaxProcesses <= Unlimited;

    /// <summary>日志/输出里的写法：<c>unlimited</c> 或数字。</summary>
    public string DescribeMaxProcesses() =>
        IsUnlimited
            ? "unlimited"
            : MaxProcesses.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>工作集门槛（字节）。</summary>
    public long ThresholdBytes => (long)ThresholdMb * 1024 * 1024;
}
