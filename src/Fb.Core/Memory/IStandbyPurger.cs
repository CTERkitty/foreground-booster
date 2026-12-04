namespace Fb.Core;

/// <summary>低优先级 standby list 清理的四种结局（不含"还没请求"）。</summary>
public enum StandbyPurgeOutcome
{
    /// <summary>内核接受了调用（需要管理员；普通权限下事实上不会出现）。</summary>
    Purged = 0,

    /// <summary>令牌没有 SeProfileSingleProcessPrivilege：普通权限下的**预期**结果，不是错误。</summary>
    NotAdmin = 1,

    /// <summary>内核拒绝了别的什么原因（NTSTATUS 原样带出）。</summary>
    Failed = 2,

    /// <summary>本轮没有请求清理 standby（默认行为）。</summary>
    NotRequested = 3,
}

/// <summary>
/// 一次 standby 清理请求的结果。
///
/// <para>
/// <see cref="Token"/> 是给脚本和 jsonl 用的稳定字符串：<c>purged</c> / <c>not-admin</c> /
/// <c>failed:&lt;ntstatus&gt;</c> / <c>not-requested</c>。<b>绝不重试</b>：权限不足是令牌属性，
/// 同一个进程里重试一万次也还是不足，只会把日志灌满。
/// </para>
/// </summary>
public readonly record struct StandbyPurgeResult(
    StandbyPurgeOutcome Outcome,
    int NtStatus,
    string Token,
    string? Detail)
{
    public bool Ok => Outcome == StandbyPurgeOutcome.Purged;

    public static StandbyPurgeResult NotRequested() =>
        new(StandbyPurgeOutcome.NotRequested, 0, "not-requested", null);

    public static StandbyPurgeResult Purged() =>
        new(StandbyPurgeOutcome.Purged, 0, "purged", "low-priority-standby-list");

    /// <summary>
    /// 清**全部** standby 成功（M6）。与 <see cref="Purged"/> 的唯一区别是
    /// <see cref="Detail"/>——它让"这次清的是哪一档"在 jsonl / CLI / UI 里都可核对，
    /// 不必去猜调用点。
    /// </summary>
    public static StandbyPurgeResult PurgedAll() =>
        new(StandbyPurgeOutcome.Purged, 0, "purged", "all-standby-list");

    public static StandbyPurgeResult Failure(int ntStatus, string? detail = null) =>
        new(
            ntStatus == MemoryNativeMethods.StatusPrivilegeNotHeld
                ? StandbyPurgeOutcome.NotAdmin
                : StandbyPurgeOutcome.Failed,
            ntStatus,
            MemoryNativeMethods.DescribeNtStatus(ntStatus),
            detail);

    public override string ToString() =>
        Detail is null ? Token : Token + " (" + Detail + ")";
}

/// <summary>
/// PLAN §9.2 动作 B 的抽象。存在的意义是让 CLI 与调度器**不直接依赖** ntdll，
/// 也让"普通权限必然 not-admin"这条事实可以在测试里被替身验证，不必真去碰内核。
///
/// <para>
/// <b>两个档位（M6）</b>：<see cref="PurgeLowPriorityStandby"/> 是保守档（命令值 <c>5</c>），
/// <see cref="PurgeAllStandby"/> 是激进档（命令值 <c>4</c>，清全部）。哪个档位被哪个路径使用，
/// 由 <see cref="MemoryCleanProfile"/> 决定，**不在这里判**——本接口只负责"照办并如实回报"。
/// </para>
/// </summary>
public interface IStandbyPurger
{
    /// <summary>本机/本令牌看起来是否有机会成功（仅用于输出提示，不作门禁）。</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// 只清**低优先级** standby list（命令值 <c>5</c>）。永不抛异常；权限不足返回
    /// <see cref="StandbyPurgeOutcome.NotAdmin"/>。**不重试**。
    /// </summary>
    StandbyPurgeResult PurgeLowPriorityStandby();

    /// <summary>
    /// 清**全部** standby list（命令值 <c>4</c>）。**只有手动激进档能调它**——
    /// 它释放得多，代价是那些页之后要重新读盘。
    ///
    /// <para>
    /// 默认实现返回 <c>unsupported</c>（<b>不假装成功</b>）：这是给"实现者还没支持这一档"留的
    /// 诚实出口——默认接口实现让既有实现者不必改代码就能编译，但绝不会把"只清了低优先级"
    /// 报成"已经清了全部"。真实现见 <see cref="NtSetSystemInformationPurger.PurgeAllStandby"/>。
    /// </para>
    ///
    /// <para>同样永不抛异常、不重试；权限不足返回 <see cref="StandbyPurgeOutcome.NotAdmin"/>。</para>
    /// </summary>
    StandbyPurgeResult PurgeAllStandby() =>
        StandbyPurgeResult.Failure(
            MemoryNativeMethods.StatusNotSupported,
            "purge-all-not-supported-by-this-purger");
}
