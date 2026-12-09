using Fb.Core;

namespace Fb.App.Engine;

/// <summary>引擎的三种对外状态。停止意味着"所有改动都已恢复"。</summary>
public enum EngineState
{
    Stopped = 0,
    Running = 1,
    Paused = 2,
}

public sealed class EngineStatusEventArgs : EventArgs
{
    public EngineState State { get; init; }
    public string? SessionId { get; init; }
    public string? JournalPath { get; init; }
    public PolicyTier Tier { get; init; }
    public string Message { get; init; } = string.Empty;
    public DateTime? PausedUntilUtc { get; init; }
}

/// <summary>UI 表格的一行：一个进程的一个字段。</summary>
/// <remarks>
/// T36：加 <see cref="IsSelected"/>（表格行勾选，用于底部"已选 N 项"汇总）。
/// 它是**可变**的（用户点复选框），但不发 PropertyChanged —— 汇总由 VM 在勾选事件里重算，
/// 这样一行只有一个观察者，不必给每行都挂通知链。
/// </remarks>
public sealed record AppliedRow(
    DateTime AtUtc,
    int Pid,
    string Name,
    string Field,
    string Before,
    string After,
    string Status,
    string Detail)
{
    public bool IsSkipped => Status.StartsWith("跳过", StringComparison.Ordinal);
    public bool IsApplied => Status is "已压制" or "已提升";
    public string TimeText => AtUtc.ToLocalTime().ToString("HH:mm:ss");

    /// <summary>表格行勾选状态（T36，见类型注释）。</summary>
    public bool IsSelected { get; set; }
}

public sealed class AppliedBatchEventArgs : EventArgs
{
    public IReadOnlyList<AppliedRow> Rows { get; init; } = Array.Empty<AppliedRow>();
}

/// <summary>一次恢复（关闭开关 / 热键 / 退出 / 启动时兜底）的结果。</summary>
public sealed class RecoverySummaryEventArgs : EventArgs
{
    public string Kind { get; init; } = "restore";
    public int Restored { get; init; }
    public int SkippedChanged { get; init; }
    public int SkippedGone { get; init; }
    public int SkippedOther { get; init; }
    public int Failed { get; init; }
    public int Total { get; init; }
    public int Residual { get; init; }
    public string Summary { get; init; } = string.Empty;
    public IReadOnlyList<AppliedRow> Rows { get; init; } = Array.Empty<AppliedRow>();
    public bool FromStartupRecovery { get; init; }

    public bool HasResidual => Residual > 0 || Failed > 0;
}

public sealed class ForegroundEventArgs : EventArgs
{
    public ForegroundInfo? Info { get; init; }
    public IReadOnlyList<AppliedRow> Rows { get; init; } = Array.Empty<AppliedRow>();
    public string? Note { get; init; }
}

public sealed class MemoryCleanedEventArgs : EventArgs
{
    public MemoryCleanResult Result { get; init; } = new();
    public string Trigger { get; init; } = "manual";
}

public sealed class NoticeEventArgs : EventArgs
{
    public string Message { get; init; } = string.Empty;
    public bool IsError { get; init; }
}

/// <summary>
/// 一轮「定时清理检查」的结果快照（T9b）。
///
/// <para>由后台线程整体替换引用、UI 线程只读同一个引用：record 不可变，读到的永远是某一轮的完整
/// 快照，不会读到"判定换了但门禁值还没换"的半更新状态。</para>
/// </summary>
/// <param name="CheckedAtUtc">这一轮开始检查的时间（UTC）。</param>
/// <param name="Executed">true = 门禁通过且真的执行了清理；false = 被门禁或冷却挡下。</param>
/// <param name="SkipReason">
/// 被挡时的 Core token：<c>cpu-busy</c> / <c>input-active</c> / <c>fullscreen</c> /
/// <c>cpu-unavailable</c> / <c>input-unavailable</c> / <c>foreground-unknown</c> / <c>cooling</c>。
/// 执行时为 null。
/// </param>
/// <param name="Gate">门禁实测值（CPU 空闲率 / 键鼠空闲分钟数 / 是否全屏游戏）。</param>
/// <param name="NextCheckUtc">宿主计划的下一次检查时间；null = 阈值模式，不按钟点。</param>
public sealed record MemoryGateStatus(
    DateTime CheckedAtUtc,
    bool Executed,
    string? SkipReason,
    MemoryCleanGateResult? Gate,
    DateTime? NextCheckUtc);

/// <summary>
/// 自动清理的两路开关。手动与自动的 <c>requireUserIdle</c> 分界由 EngineHost 保证：
/// 手动 = false、自动 = true（T7 §10.2 的裁决）。
/// </summary>
public sealed record AutoCleanSettings(
    bool ThresholdEnabled,
    int ThresholdPercent,
    bool IntervalEnabled,
    int IntervalMinutes,
    bool PurgeLowPriorityStandby)
{
    public static readonly AutoCleanSettings Disabled = new(false, 85, false, 60, false);

    public bool AnyEnabled => ThresholdEnabled || IntervalEnabled;
}
