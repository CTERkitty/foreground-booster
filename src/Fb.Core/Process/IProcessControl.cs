namespace Fb.Core;

// =====================================================================================
//  CONTRACT: IProcessControl -- 由 T2 定义，T3 与 T4 共同依赖。
//  改动此文件（任何类型、任何成员、任何枚举值）必须同步三方：
//      T2 实现  src/Fb.Core/Process/ProcessControl.cs
//      T3 使用  src/Fb.Core/Policy/ActionApplier.cs        (apply 路径)
//      T4 使用  src/Fb.Core/Snapshot/Restorer.cs           (restore 路径)
//  设计约束（为什么这样定）：
//    1. 所有写操作都接 ProcessTarget = (pid, creationFileTime) 而不是裸 pid：
//       PID 会被复用，回滚必须拒绝「同 pid 但不是同一个进程」。ProcessTarget 提供
//       从 int 的隐式转换，所以 Apply(pid, field, value) 这种写法仍然编译得过，
//       只是表示「不校验身份」（仅用于即时探测，绝不用于回滚）。
//    2. Restore 有 4 参数重载：先读当前值，只有 current == expectedCurrent 才写回
//       before，否则返回 ChangedByOthers —— 这是「不覆盖第三方改动」的唯一实现点
//       （PLAN 4.5 / R7）。3 参数重载是不带校验的直接写回，调用方自行承担判断。
//    3. 失败不抛异常：全部返回结果结构体 + ProcessControlError 枚举，便于 T4 把
//       skipped:<reason> 原样写进 jsonl，也便于 UI 汇总因权限跳过 N 个。
//    4. Apply 返回 Before：调用方（T3）在写入之前必须先用 Read 读原值并落盘，
//       Apply 的 Before 只是二次确认用的旁证，不替代「先落盘再写入」的顺序。
//    5. 字段名使用 PLAN 4.1 的 Pascal 命名（PriorityClass 等），可直接作为
//       jsonl 的 field 值。
//    6. **T14 补充**：AffinityMask（运行核心）自 T14 起实现读写，推翻 PLAN §3.1 的
//       "v1 绝不改亲和性"。三条边界不变：① 档位规则表里永远没有它（只有用户的自定义
//       规则能产出）；② 恢复照走既有的 expectedCurrent 比对，"不是我们写的就不覆盖"；
//       ③ 越界掩码被拒成 NotSupported，不静默截断。理由见 ProcessControl.ApplyAffinityMask。
// =====================================================================================

/// <summary>
/// Fields this layer can read and (for most of them) write. Names match PLAN 4.1.
/// </summary>
public enum ProcessField
{
    /// <summary>GetPriorityClass / SetPriorityClass (PROCESS_SET_INFORMATION).</summary>
    PriorityClass = 0,

    /// <summary>EcoQoS: PROCESS_POWER_THROTTLING_STATE {Version, ControlMask, StateMask}.</summary>
    PowerThrottling = 1,

    /// <summary>MEMORY_PRIORITY_INFORMATION, 1..5.</summary>
    MemoryPriority = 2,

    /// <summary>IO_PRIORITY_HINT of the process' main thread, 0..4 (thread level only).</summary>
    IoPriority = 3,

    /// <summary>
    /// 运行核心（CPU 亲和性）。**T14 起可读可写**，推翻 PLAN §3.1 的"v1 绝不改亲和性"
    /// （理由见 <c>ProcessControl.ApplyAffinityMask</c>）。
    /// <para>
    /// 它只由**用户逐条指定的自定义规则**产出：档位规则表里永远不含这个字段
    /// （<see cref="PolicyProfile.IsCompliant"/> 仍然禁止），所以"档位不会偷偷改亲和性"这条承诺没变。
    /// 请求值含本机不可用的位（或为空）时返回 <see cref="ProcessControlError.NotSupported"/>，
    /// 什么都不写 —— **不静默截断**。
    /// </para>
    /// </summary>
    AffinityMask = 4,

    /// <summary>Pseudo-field: working-set trim. Write-only, not reversible (PLAN 4.4).</summary>
    WorkingSetTrimmed = 5,
}

public static class ProcessFields
{
    /// <summary>PLAN 4.1 field name, also used as the jsonl "field" value.</summary>
    public static string Name(this ProcessField field) => field switch
    {
        ProcessField.PriorityClass => "PriorityClass",
        ProcessField.PowerThrottling => "PowerThrottling",
        ProcessField.MemoryPriority => "MemoryPriority",
        ProcessField.IoPriority => "IoPriority",
        ProcessField.AffinityMask => "AffinityMask",
        ProcessField.WorkingSetTrimmed => "WorkingSetTrimmed",
        _ => field.ToString(),
    };
}

/// <summary>
/// Process identity: pid plus the kernel creation FILETIME (100-ns ticks since 1601 UTC).
/// <see cref="CreationFileTime"/> == 0 means "do not verify identity" (immediate probing
/// only; never use it for a rollback).
/// </summary>
public readonly record struct ProcessTarget(int Pid, long CreationFileTime)
{
    public bool HasIdentity => CreationFileTime != 0;

    public static ProcessTarget FromPid(int pid) => new(pid, 0);

    public static ProcessTarget FromSnapshot(ProcessSnapshot snapshot) =>
        new(snapshot.Pid, snapshot.CreationFileTime);

    /// <summary>Implicit so that <c>Apply(pid, field, value)</c> keeps working (no identity check).</summary>
    public static implicit operator ProcessTarget(int pid) => new(pid, 0);

    public override string ToString() =>
        HasIdentity ? $"pid={Pid},creation={CreationFileTime}" : $"pid={Pid},creation=unchecked";
}

/// <summary>
/// Why an operation did not succeed. Serialised as a kebab-case token and used verbatim in
/// the jsonl <c>skipped:&lt;reason&gt;</c> markers (PLAN 4.5 / R5 / R6 / R7).
/// </summary>
public enum ProcessControlError
{
    None = 0,

    /// <summary>OpenProcess / Set* refused the handle (ERROR_ACCESS_DENIED, protected or elevated).</summary>
    AccessDenied = 1,

    /// <summary>This Windows build/hardware does not implement the API (ERROR_INVALID_PARAMETER on the class).</summary>
    NotSupported = 2,

    /// <summary>The process no longer exists, or the pid now belongs to a different creation time.</summary>
    Gone = 3,

    /// <summary>Restore only: the current value is not the value this app wrote, so it was left alone.</summary>
    ChangedByOthers = 4,

    /// <summary>The value itself was rejected (out of range, unknown priority class, ...).</summary>
    InvalidArgument = 5,

    /// <summary>Anything else; <see cref="ProcessControlErrorDetail"/> carries the Win32 code and text.</summary>
    Unknown = 6,
}

public static class ProcessControlErrorExtensions
{
    /// <summary>Stable token: "access-denied", "not-supported", "gone", "changed-by-others", ...</summary>
    public static string Token(this ProcessControlError error) => error switch
    {
        ProcessControlError.None => "ok",
        ProcessControlError.AccessDenied => "access-denied",
        ProcessControlError.NotSupported => "not-supported",
        ProcessControlError.Gone => "gone",
        ProcessControlError.ChangedByOthers => "changed-by-others",
        ProcessControlError.InvalidArgument => "invalid-argument",
        ProcessControlError.Unknown => "unknown",
        _ => "unknown",
    };

    /// <summary>True when the caller should NOT retry (the state cannot change without user action).</summary>
    public static bool IsTerminal(this ProcessControlError error) =>
        error is ProcessControlError.Gone or ProcessControlError.ChangedByOthers;
}

/// <summary>
/// A field value in a single structure so that one Apply/Restore signature covers every
/// field. Only the members relevant to <see cref="Field"/> are meaningful; the factories
/// below are the only supported way to build one.
/// </summary>
public readonly struct FieldValue : IEquatable<FieldValue>
{
    public ProcessField Field { get; init; }

    public uint PriorityClass { get; init; }

    public uint ThrottlingStateMask { get; init; }

    public uint ThrottlingExecutionSpeed { get; init; }

    public uint MemoryPriority { get; init; }

    public uint IoPriority { get; init; }

    public ulong AffinityMask { get; init; }

    public static FieldValue FromPriorityClass(uint priorityClass) =>
        new() { Field = ProcessField.PriorityClass, PriorityClass = priorityClass };

    public static FieldValue FromPowerThrottling(uint stateMask, uint executionSpeed) =>
        new()
        {
            Field = ProcessField.PowerThrottling,
            ThrottlingStateMask = stateMask,
            ThrottlingExecutionSpeed = executionSpeed,
        };

    public static FieldValue FromPowerThrottling(PowerThrottlingState state) =>
        FromPowerThrottling(state.StateMask, state.ExecutionSpeed);

    public static FieldValue FromMemoryPriority(uint memoryPriority) =>
        new() { Field = ProcessField.MemoryPriority, MemoryPriority = memoryPriority };

    public static FieldValue FromIoPriority(uint ioPriority) =>
        new() { Field = ProcessField.IoPriority, IoPriority = ioPriority };

    public static FieldValue FromAffinityMask(ulong affinityMask) =>
        new() { Field = ProcessField.AffinityMask, AffinityMask = affinityMask };

    /// <summary>Equality is per-field: only the members relevant to <see cref="Field"/> are compared.</summary>
    public bool Equals(FieldValue other)
    {
        if (Field != other.Field)
        {
            return false;
        }

        return Field switch
        {
            ProcessField.PriorityClass => PriorityClass == other.PriorityClass,
            ProcessField.PowerThrottling =>
                ThrottlingStateMask == other.ThrottlingStateMask &&
                ThrottlingExecutionSpeed == other.ThrottlingExecutionSpeed,
            ProcessField.MemoryPriority => MemoryPriority == other.MemoryPriority,
            ProcessField.IoPriority => IoPriority == other.IoPriority,
            ProcessField.AffinityMask => AffinityMask == other.AffinityMask,
            _ => false,
        };
    }

    public override bool Equals(object? obj) => obj is FieldValue other && Equals(other);

    public override int GetHashCode() => Field switch
    {
        ProcessField.PriorityClass => HashCode.Combine(Field, PriorityClass),
        ProcessField.PowerThrottling => HashCode.Combine(Field, ThrottlingStateMask, ThrottlingExecutionSpeed),
        ProcessField.MemoryPriority => HashCode.Combine(Field, MemoryPriority),
        ProcessField.IoPriority => HashCode.Combine(Field, IoPriority),
        ProcessField.AffinityMask => HashCode.Combine(Field, AffinityMask),
        _ => HashCode.Combine(Field),
    };

    public static bool operator ==(FieldValue left, FieldValue right) => left.Equals(right);

    public static bool operator !=(FieldValue left, FieldValue right) => !left.Equals(right);

    /// <summary>Compact log/jsonl friendly rendering, e.g. "PowerThrottling{stateMask=1,executionSpeed=1}".</summary>
    public override string ToString() => Field switch
    {
        ProcessField.PriorityClass => $"PriorityClass{{value={PriorityClass}({ProcessSnapshot.DescribePriorityClass(PriorityClass)})}}",
        ProcessField.PowerThrottling =>
            $"PowerThrottling{{stateMask={ThrottlingStateMask},executionSpeed={ThrottlingExecutionSpeed}}}",
        ProcessField.MemoryPriority => $"MemoryPriority{{value={MemoryPriority}}}",
        ProcessField.IoPriority => $"IoPriority{{value={IoPriority}}}",
        ProcessField.AffinityMask => $"AffinityMask{{value=0x{AffinityMask:X}}}",
        _ => Field.ToString(),
    };
}

/// <summary>Result of <see cref="IProcessControl.Read"/>.</summary>
public readonly record struct FieldReadResult(
    bool Ok,
    ProcessField Field,
    FieldValue Value,
    ProcessControlError Error,
    int Win32Error,
    string? Detail)
{
    public static FieldReadResult Success(ProcessField field, FieldValue value) =>
        new(true, field, value, ProcessControlError.None, 0, null);

    public static FieldReadResult Failure(ProcessField field, ProcessControlError error, int win32Error, string? detail) =>
        new(false, field, default, error, win32Error, detail);
}

/// <summary>Result of <see cref="IProcessControl.Apply"/>. <see cref="Before"/> is best-effort evidence only.</summary>
public readonly record struct FieldApplyResult(
    bool Ok,
    ProcessField Field,
    FieldValue? Before,
    FieldValue Applied,
    ProcessControlError Error,
    int Win32Error,
    string? Detail)
{
    public static FieldApplyResult Success(ProcessField field, FieldValue? before, FieldValue applied) =>
        new(true, field, before, applied, ProcessControlError.None, 0, null);

    public static FieldApplyResult Failure(ProcessField field, FieldValue applied, ProcessControlError error, int win32Error, string? detail) =>
        new(false, field, null, applied, error, win32Error, detail);
}

/// <summary>Result of <see cref="IProcessControl.Restore"/>.</summary>
public readonly record struct FieldRestoreResult(
    bool Ok,
    ProcessField Field,
    FieldValue Before,
    ProcessControlError Error,
    int Win32Error,
    string? Detail)
{
    public static FieldRestoreResult Success(ProcessField field, FieldValue before) =>
        new(true, field, before, ProcessControlError.None, 0, null);

    public static FieldRestoreResult Failure(ProcessField field, FieldValue before, ProcessControlError error, int win32Error, string? detail) =>
        new(false, field, before, error, win32Error, detail);
}

/// <summary>Result of <see cref="IProcessControl.ReadSnapshot"/>.</summary>
public readonly record struct SnapshotReadResult(
    bool Ok,
    ProcessSnapshot? Snapshot,
    ProcessControlError Error,
    int Win32Error,
    string? Detail)
{
    public static SnapshotReadResult Success(ProcessSnapshot snapshot) =>
        new(true, snapshot, ProcessControlError.None, 0, null);

    public static SnapshotReadResult Failure(ProcessControlError error, int win32Error, string? detail) =>
        new(false, null, error, win32Error, detail);
}

/// <summary>
/// Result of a working-set trim. Never reported as "restorable": the pages that were
/// evicted are re-faulted on demand, the byte count cannot be written back (PLAN 4.4).
/// </summary>
public readonly record struct WorkingSetTrimResult(
    bool Ok,
    ProcessControlError Error,
    int Win32Error,
    string? Detail)
{
    public static WorkingSetTrimResult Success() => new(true, ProcessControlError.None, 0, null);

    public static WorkingSetTrimResult Failure(ProcessControlError error, int win32Error, string? detail) =>
        new(false, error, win32Error, detail);
}

/// <summary>
/// The process-control contract shared by T3 (foreground/policy/apply) and T4
/// (snapshot store / restore / self-heal). See the file header for the invariants.
/// </summary>
public interface IProcessControl
{
    /// <summary>
    /// Verify that the pid still is the process identified by <paramref name="target"/>.
    /// Returns false with <see cref="ProcessControlError.Gone"/> when the pid does not exist
    /// or belongs to a different creation time (PID reuse).
    /// </summary>
    bool VerifyIdentity(ProcessTarget target, out ProcessControlError error);

    /// <summary>
    /// Read every field of one process (same record shape as the bulk enumerator).
    /// Never throws: unreadable fields are null and listed in ReadErrors.
    /// </summary>
    SnapshotReadResult ReadSnapshot(ProcessTarget target);

    /// <summary>Read a single field. Missing identity checks only the pid.</summary>
    FieldReadResult Read(ProcessTarget target, ProcessField field);

    /// <summary>
    /// Read before 鈫?write after. Does NOT persist anything: the caller (T3) must write the
    /// "before" record to the session jsonl and flush it BEFORE calling Apply (PLAN 4.2).
    /// </summary>
    FieldApplyResult Apply(ProcessTarget target, ProcessField field, FieldValue value);

    /// <summary>Write <paramref name="before"/> back without comparing the current value.</summary>
    FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue before);

    /// <summary>
    /// Write <paramref name="before"/> back only when the current value still equals
    /// <paramref name="expectedCurrent"/>; otherwise return
    /// <see cref="ProcessControlError.ChangedByOthers"/> and change nothing.
    /// </summary>
    FieldRestoreResult Restore(ProcessTarget target, ProcessField field, FieldValue before, FieldValue expectedCurrent);

    /// <summary>
    /// Trim the working set (SetProcessWorkingSetSizeEx(-1,-1)). Write-only; the caller must
    /// have persisted the intent first. PLAN 9.3: needs PROCESS_SET_QUOTA.
    /// </summary>
    WorkingSetTrimResult TrimWorkingSet(ProcessTarget target);
}
