namespace Fb.Core;

// =====================================================================================
//  CONTRACT: ISnapshotJournal —— 由编排者在 T3/T4 并行开工前定稿，双方共同依赖。
//
//  为什么需要这个契约：T3（策略执行器）和 T4（快照持久化）是并行开发的两个任务，
//  但产品最核心的安全承诺是「先落盘，再动手」——进程属性一旦被改，必须保证有据可查、
//  崩溃后可回滚。这个顺序跨越了两个任务的边界，因此契约必须由第三方先定死，
//  不允许任何一方在实现时自行发明。
//
//  写侧（T3 使用）：Read(before) → RecordChange(before, after) → 写入 → 读回校验
//  读侧（T4 使用）：自己拥有 jsonl 格式，负责 Restorer / verify / recover
//
//  改动此文件（任何成员、任何枚举值）必须同步两方：
//      T3 使用  src/Fb.Core/Policy/ActionApplier.cs
//      T4 实现  src/Fb.Core/Snapshot/FileSnapshotJournal.cs
// =====================================================================================

/// <summary>
/// 「先落盘再动手」的落盘出口。<see cref="RecordChange"/> 返回之后，调用方才有权改进程。
/// 实现方（T4）必须保证：返回即已 FlushFileBuffers，另一进程此刻能读到该记录。
/// </summary>
public interface ISnapshotJournal : IDisposable
{
    /// <summary>本会话标识，形如 <c>yyyyMMdd-HHmmss-&lt;pid&gt;-&lt;guid8&gt;</c>。Fb.Cli verify --session 用它定位文件。</summary>
    string SessionId { get; }

    /// <summary>jsonl 文件的绝对路径。</summary>
    string FilePath { get; }

    /// <summary>
    /// 写头记录 <c>session-open</c>。必须在任何 <see cref="RecordChange"/> 之前调用且只调用一次。
    /// </summary>
    /// <param name="trigger">本次会话是怎么开始的，如 "user-enabled"、"startup-recovery"。</param>
    void Begin(string trigger);

    /// <summary>
    /// 落一条字段变更意图。<b>必须在实际写入进程之前调用</b>，这是整个可逆性承诺的根本。
    /// </summary>
    /// <param name="target">pid + creationFileTime 双键。回滚时用它拒绝「同 pid 但已不是同一进程」。</param>
    /// <param name="field">被改的字段。</param>
    /// <param name="before">读取到的原值（统一序列化为不变字符串，如 "0x80" / "5" / "stateMask=0,executionSpeed=1"）。</param>
    /// <param name="after">即将写入的值，同样序列化。<b>回滚时的比对基准就是它</b>。</param>
    /// <param name="context">可选的人类可读说明，如 "foreground: chrome.exe"。</param>
    void RecordChange(ProcessTarget target, ProcessField field, string before, string after, string? context = null);

    /// <summary>
    /// 落一条「我评估过但决定不动」的记录（白名单、权限不足、不支持等）。
    /// 与 <see cref="RecordChange"/> 的区别：这条不产生回滚义务，但必须留痕供 UI 汇总。
    /// </summary>
    /// <param name="reason">稳定 token，如 "whitelist"、"access-denied"、"not-supported"、"flapping"。</param>
    void RecordSkip(ProcessTarget target, ProcessField field, string reason);

    /// <summary>落一条自由事件（"flapping"、"policy-changed"、"coexistence-mode-on" 等）。</summary>
    void RecordEvent(string kind, string reason);

    /// <summary>
    /// 写尾记录 <c>session-closed</c> 并关闭文件。调用后不再接受任何写入。
    /// 正常退出、用户关闭开关、异常钩子回滚完成都走这里；区别只在 <paramref name="reason"/>。
    /// 未被 Close 的文件会在下次启动被 T4 的 StartupRecovery 判为残留并回滚。
    /// </summary>
    void Close(string reason);
}
