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
/// </summary>
public interface IStandbyPurger
{
    /// <summary>本机/本令牌看起来是否有机会成功（仅用于输出提示，不作门禁）。</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// 只清**低优先级** standby list（命令值 4）。永不抛异常；权限不足返回
    /// <see cref="StandbyPurgeOutcome.NotAdmin"/>。**不重试**。
    /// </summary>
    StandbyPurgeResult PurgeLowPriorityStandby();
}
