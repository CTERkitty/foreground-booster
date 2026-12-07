using Fb.Core;

namespace Fb.App.Engine;

/// <summary>
/// 所有会给用户看的 token → 说人话的映射。UI 只从这里取文案，
/// 保证「不说系统更快」「不说已优化内存」这类红线的唯一出口。
/// </summary>
public static class UiText
{
    public static string HumanizeSkip(string? token) => token switch
    {
        null or "" => "无需调整",
        PolicySkipTokens.Whitelist => "在白名单中，未调整",
        PolicySkipTokens.System => "系统进程，未调整",
        PolicySkipTokens.Anticheat => "反作弊进程，未调整",
        PolicySkipTokens.AccessDenied => "没有权限访问，未调整",
        PolicySkipTokens.OutOfScope => "不在本次生效范围内，未调整",
        PolicySkipTokens.Paused => "已暂停，未调整",
        PolicySkipTokens.Self => "本程序自身，未调整",
        "user-whitelist" => "在您的用户白名单中，未调整",
        _ => token,
    };

    /// <summary>内存清理的排除/跳过原因。自动清理的 user-active 必须说人话。</summary>
    public static string HumanizeMemReason(string? token) => token switch
    {
        null or "" => "未说明",
        "self" => "本程序自身",
        "session0" => "系统服务会话（session 0）",
        "critical" => "关键进程",
        "foreground" => "当前前台程序",
        "foreground-host" => "前台的宿主进程",
        "whitelist" => "白名单 / 系统进程",
        "no-identity" => "拿不到创建时间，无法确认身份",
        "unreadable" => "读不到工作集",
        "small" => "工作集未超过阈值",
        "user-active" => "您正在使用电脑，自动清理已跳过（手动清理不受此限制）",
        "access-denied" => "权限不足",
        "gone" => "进程已退出",
        "not-selected" => "未进入候选（超过单轮上限）",
        "after-unreadable" => "修剪后读不到工作集",
        "exception" => "发生异常",
        "not-supported" => "本机不支持",
        "invalid-parameter" => "参数无效",
        _ => token,
    };

    /// <summary>
    /// 定时清理门禁的判定原因（T9b）。token 来自 <see cref="MemoryCleanGate"/> 与调度器：
    /// 通过是 "idle"；被挡是 cpu-busy / input-active / fullscreen / *-unavailable / foreground-unknown；
    /// 门禁过了但距上次清理仍在冷却期内（见 MemoryCleanScheduler.CooldownMinutes）是 "cooling"。UI 只显示这里的中文，不直接显示 token。
    /// </summary>
    public static string HumanizeGateReason(string? token) => token switch
    {
        null or "" => "未说明",
        MemoryCleanGate.RunReason => "机器空闲（门禁通过）",
        MemoryCleanGate.CpuBusyReason => "CPU 忙（空闲率低于阈值）",
        MemoryCleanGate.InputActiveReason => "用户正在操作（键鼠未空闲足够久）",
        MemoryCleanGate.FullscreenReason => "全屏游戏中（前台是全屏窗口）",
        MemoryCleanGate.CpuUnavailableReason => "CPU 空闲率测不出来（按不满足处理）",
        MemoryCleanGate.InputUnavailableReason => "键鼠空闲时长测不出来（按不满足处理）",
        MemoryCleanGate.ForegroundUnknownReason => "前台状态未知（按不满足处理）",
        MemoryCleanScheduler.CoolingReason => "冷却期内（距上次清理不足 " + MemoryCleanScheduler.CooldownMinutes + " 分钟）",
        MemoryCleanScheduler.NotDueReason => "还没到检查时间点",
        _ => token,
    };

    /// <summary>恢复行的结果说明：RestoreOutcome.Token() → 人话。注意 "skipped:not-supported"
    /// 的意思是「这条改动在本机没有回滚路径」，不是「已经恢复好了」。</summary>
    public static string HumanizeRestoreToken(string? token) => token switch
    {
        null or "" => "未说明",
        "restored" => "已恢复",
        "skipped:changed-by-others" => "跳过：已被其他程序修改",
        "skipped:gone" => "跳过：进程已退出",
        "skipped:unrecoverable" => "跳过：该字段本身不可恢复",
        "skipped:no-identity" => "跳过：无法确认是同一个进程",
        "skipped:not-supported" => "跳过：本机不支持该字段的写回",
        "failed" => "失败：写入未成功",
        "failed:invalid-record" => "失败：快照记录损坏",
        _ => token,
    };

    public static string TierName(PolicyTier tier) => tier switch
    {
        PolicyTier.Light => "轻度",
        PolicyTier.Standard => "标准",
        PolicyTier.Extreme => "重任务",
        _ => tier.ToString(),
    };

    public const string WorkingSetCaption =
        "页已被换出到待命列表，数据不丢；系统会在需要时读回，因此整机可用内存通常不变。";

    public const string MemoryBenefitCaption = "内存不紧张时收益接近零；本功能只在内存压力大时有意义。";

    // ------------------------------------------------------------------
    // 力度档（M6）：手动「立即清理」= 激进档，自动清理 = 保守档。
    // 这几条文案是"为什么手动更明显、代价是什么、没权限时怎么办"的唯一出口。
    // ------------------------------------------------------------------

    /// <summary>力度档 token → 短名（<c>conservative</c> / <c>aggressive</c>）。</summary>
    public static string ProfileName(string? token) => token switch
    {
        MemoryCleanProfiles.AggressiveToken => "手动激进档",
        MemoryCleanProfiles.ConservativeToken => "自动保守档",
        _ => "力度未知",
    };

    /// <summary>
    /// 这一档放开什么、代价是什么。**不承诺做不到的事**：激进档明说"之后要重新读盘"，
    /// 保守档明说"只清低优先级、候选受限"。
    /// </summary>
    public static string ProfileDescription(string? token) => token switch
    {
        MemoryCleanProfiles.AggressiveToken =>
            "清掉全部待命页（文件缓存）且不限制候选进程数量；之后打开程序可能需要重新读盘，会略慢一点。",
        MemoryCleanProfiles.ConservativeToken =>
            "只清低优先级的待命页，候选按配置限制（默认工作集 300MB 以上、最多 30 个进程）；代价小。",
        _ => "未说明。",
    };

    /// <summary>
    /// 手动激进档的"力度"行首：<c>力度：手动激进档（清掉全部待命页…）</c>。
    /// </summary>
    public static string ProfileLine(string? token) =>
        "力度：" + ProfileName(token) + "（" + ProfileDescription(token) + "）";

    /// <summary>
    /// 清全部待命页（<c>cmd=4</c>）需要 <c>SeProfileSingleProcessPrivilege</c>。
    /// 非管理员时这一步**真的没执行**，必须说清"为什么效果打折"以及"怎么办"，
    /// 而不是让用户疑惑"点了怎么没用"。
    /// </summary>
    public const string FullPurgeNeedsAdminHint =
        "清全部待命页需要管理员权限，本次未执行（其余步骤照常）。"
        + "以管理员身份重启本程序后，再点「立即清理」效果会更彻底。";

    /// <summary>自动清理勾选框（低优先级 standby 放行）的说明：它只管**自动**清理。</summary>
    public const string AutoStandbyOnlyHint =
        "只影响自动清理（只清低优先级待命页）。手动点「立即清理」一律清全部待命页，与本开关无关。";

    /// <summary>
    /// 手动清理过于频繁时的一次性提醒（T13）。文案由用户逐字指定，呈现层只转发
    /// <see cref="ManualCleanReminder.Text"/>，**本文件不得出现第二份字面量**——
    /// 字面量放在 Fb.Core 是为了让 Fb.Tests 能对它做逐字断言（测试项目只引用 Fb.Core）。
    /// 何时显示由 <see cref="ManualCleanReminder"/> 判定，见
    /// <see cref="ManualCleanReminderOptions"/> 里逐个阈值写下的理由。
    /// </summary>
    public const string ManualCleanFrequentReminder = ManualCleanReminder.Text;
}
