using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fb.Core;

/// <summary>
/// T7 的清理记录：<b>复用 T4 的 jsonl 会话日志机制</b>（同一个目录、同一个文件名约定、
/// 同一套 <c>FileSnapshotJournal.OpenAppend</c> 打开方式与 <c>Flush(flushToDisk:true)</c>），
/// 只把 <c>op</c> 写成 <c>"mem-clean"</c>。
///
/// <para>
/// <b>为什么不复用 <c>FileSnapshotJournal</c> 实例</b>：它的 <c>RecordChange</c> 只写
/// <c>op:"change"</c> + 一个可回滚的字段，而工作集修剪是**不可回滚**的（T4 §2.5 已判定
/// <c>WorkingSetTrimmed</c> → <c>skipped:unrecoverable</c>）。硬把它塞进 <c>op:"change"</c>
/// 会给启动自愈制造"看起来应该回滚、实际永远回滚不了"的假任务；
/// 而且 <c>SnapshotRecord</c> 没有 <c>released</c> 字段（不改 T4 的契约文件）。
/// </para>
///
/// <para>
/// <b>为什么不是"另一套日志格式"</b>：文件仍是 <c>%LOCALAPPDATA%\ForegroundBooster\sessions\*.jsonl</c>，
/// 仍是 <c>fb.session/1</c>、仍是一行一个 JSON 对象、仍带首尾记录，只是多了一种
/// <c>op</c>。它自己的记录格式见 <see cref="MemoryCleanRecord"/>（用
/// <see cref="SnapshotJson.Options"/> 序列化，所以缩进/转义/空值处理与 T4 完全一致）。
/// <see cref="SnapshotReader"/> 对未知 <c>op</c> 是**保留并计入 UnknownOps**，不会报错也不会
/// 误判 stale（stale 只认 <c>op:"change"</c>），所以 <c>verify</c>/<c>recover</c> 吃这份文件不会出问题。
/// </para>
///
/// <para>
/// <b>先落盘再执行</b>：每个候选进程在动它之前先写一条 <c>result:"attempt"</c> 记录并落盘，
/// 动作完成后再写 <c>result:"trimmed"</c> / <c>result:"skipped"</c>。若进程在这两步之间被强杀，
/// 文件里留下的是"我曾经打算修剪 pid=X（工作集 412MB）"，而不是一句"无事发生"。
/// </para>
/// </summary>
public sealed class MemoryCleanJournal : IDisposable
{
    /// <summary>本模块写入的 <c>op</c> 值。</summary>
    public const string Op = "mem-clean";

    /// <summary>
    /// T9 门禁记录的 <c>op</c> 值：一次门禁评估一行（<c>op:"mem-clean-gate"</c>）。
    /// 单独一种 op 而不是塞进 <c>mem-clean</c>：门禁记录没有 pid/before/after，
    /// 混在进程记录里会让"按 pid 聚合"的读法读出空值。
    /// </summary>
    public const string GateOp = "mem-clean-gate";

    /// <summary>与 T4 同步的 schema 标签（引用而非复制，杜绝第二个字面量分叉）。</summary>
    public const string SchemaTag = FileSnapshotJournal.SchemaTag;

    /// <summary>与 T4 同步的 schema 版本。</summary>
    public const int SchemaVersion = FileSnapshotJournal.SchemaVersion;

    private readonly FileStream _stream;
    private bool _closed;

    private MemoryCleanJournal(string directory, string sessionId, string filePath, FileStream stream, string appName)
    {
        Directory = directory;
        SessionId = sessionId;
        FilePath = filePath;
        AppName = appName;
        _stream = stream;
    }

    public string Directory { get; }

    public string SessionId { get; }

    public string FilePath { get; }

    public string AppName { get; }

    public int RecordCount { get; private set; }

    public bool IsClosed => _closed;

    /// <summary>
    /// 在 <paramref name="directory"/>（默认 <see cref="SnapshotPaths.DefaultDirectory"/>）里开一个新会话文件，
    /// 并立刻写首记录 <c>op:"session-open"</c>。
    /// </summary>
    public static MemoryCleanJournal Create(string? directory = null, string appName = SnapshotPaths.AppFolderName, string trigger = "cli-memclean")
    {
        var dir = string.IsNullOrWhiteSpace(directory) ? SnapshotPaths.DefaultDirectory : directory!;
        System.IO.Directory.CreateDirectory(dir);

        var sessionId = SnapshotPaths.CreateSessionId(Environment.ProcessId);
        var filePath = SnapshotPaths.ComposeFilePath(dir, sessionId);
        var stream = FileSnapshotJournal.OpenAppend(filePath);

        var journal = new MemoryCleanJournal(dir, sessionId, filePath, stream, appName);
        journal.WriteHead(trigger);
        return journal;
    }

    /// <summary>写一条"我打算修剪它"的意图记录（在动进程之前）。</summary>
    public void RecordAttempt(ProcessSnapshot snapshot, long workingSetBytes) =>
        Append(new MemoryCleanRecord
        {
            TsUtc = DateTime.UtcNow,
            SessionId = SessionId,
            Pid = snapshot.Pid,
            Name = snapshot.Name,
            Path = snapshot.Path,
            CreateTimeUtc = snapshot.CreateTimeUtc,
            CreationFileTime = snapshot.CreationFileTime,
            Before = workingSetBytes,
            Result = "attempt",
        });

    /// <summary>写一条修剪结果（<c>after</c> 读不到时为 null，<c>released</c> 同样为 null——不编数字）。</summary>
    public void RecordTrimmed(ProcessSnapshot snapshot, long before, long? after, long? released) =>
        Append(new MemoryCleanRecord
        {
            TsUtc = DateTime.UtcNow,
            SessionId = SessionId,
            Pid = snapshot.Pid,
            Name = snapshot.Name,
            Path = snapshot.Path,
            CreateTimeUtc = snapshot.CreateTimeUtc,
            CreationFileTime = snapshot.CreationFileTime,
            Before = before,
            After = after,
            Released = released,
            Result = "trimmed",
        });

    /// <summary>
    /// 写一条被跳过的进程（含 <c>skipped:&lt;reason&gt;</c> 的 reason 部分）。
    /// 只有**已经进入候选名单**的进程才写这个；在筛选阶段被排除的（前台/白名单/session0）
    /// 只计入汇总，不逐条落盘——否则 300+ 进程的机器上每次清理都要写几百行噪音。
    /// </summary>
    public void RecordSkipped(ProcessSnapshot snapshot, long before, string reason, string? detail = null) =>
        Append(new MemoryCleanRecord
        {
            TsUtc = DateTime.UtcNow,
            SessionId = SessionId,
            Pid = snapshot.Pid,
            Name = snapshot.Name,
            Path = snapshot.Path,
            CreateTimeUtc = snapshot.CreateTimeUtc,
            CreationFileTime = snapshot.CreationFileTime,
            Before = before,
            Result = "skipped",
            Reason = reason,
            Detail = detail,
        });

    // ------------------------------------------------------------------
    // 流水线步骤记录（2026-11 增补）：一步一行，先记意图再记结局
    // ------------------------------------------------------------------

    /// <summary>步骤意图记录的 <c>result</c> 值。</summary>
    public const string StepAttemptResult = "step-attempt";

    /// <summary>步骤结局记录的 <c>result</c> 值。</summary>
    public const string StepDoneResult = "step-done";

    /// <summary>
    /// 写一条"我打算执行这一步"的意图记录（在**执行之前**调用）。
    ///
    /// <para>
    /// 与进程级 <see cref="RecordAttempt"/> 同一个道理：真实动作不可回滚，若进程在这行之后被强杀，
    /// 文件里留下的必须是"我曾经打算合并物理页/刷脏页/清 standby"，
    /// 而不是一句什么都没发生的空白。
    /// </para>
    /// </summary>
    public void RecordStepAttempt(MemoryCleanStep step) =>
        Append(new MemoryCleanRecord
        {
            TsUtc = DateTime.UtcNow,
            SessionId = SessionId,
            Pid = Environment.ProcessId,
            Result = StepAttemptResult,
            Step = MemoryStepResult.NameOf(step),
        });

    /// <summary>写一条步骤结局记录：状态码、分类、耗时、说明逐项落盘。</summary>
    public void RecordStepResult(MemoryStepResult result) =>
        Append(new MemoryCleanRecord
        {
            TsUtc = DateTime.UtcNow,
            SessionId = SessionId,
            Pid = Environment.ProcessId,
            Result = StepDoneResult,
            Step = result.Step,
            StepState = result.StateToken,
            NativeStatus = result.NativeStatus,
            ElapsedMs = result.ElapsedMs,
            Reason = result.StateToken,
            Detail = result.Detail,
        });

    /// <summary>
    /// 写尾记录（<c>op:"session-closed"</c>）并关闭流。幂等。
    /// </summary>
    public void Close(string reason)
    {
        if (_closed)
        {
            return;
        }

        _closed = true;

        var record = new SnapshotRecord
        {
            TsUtc = DateTime.UtcNow,
            Op = SnapshotOps.SessionClosed,
            SessionId = SessionId,
            Reason = reason,
        };

        AppendRecord(record);
        try
        {
            _stream.Dispose();
        }
        catch (IOException)
        {
            // 关闭失败只影响"尾巴记录是否完整"，不影响已经落盘的清理记录；不抛。
        }
    }

    /// <summary>
    /// T9：写一条门禁记录（<c>op:"mem-clean-gate"</c>）。字段即任务书要求的
    /// <c>cpuIdle / inputIdle / fullscreen / decision / reason</c>：实测值与判定分开存，
    /// 这样事后能回答"当时到底是忙还是全屏"。测不出来的项写 null（不是 0）。
    /// </summary>
    public void RecordGate(MemoryCleanGateResult gate) =>
        Append(new MemoryCleanRecord
        {
            TsUtc = gate.SampledAtUtc,
            Op = GateOp,
            SessionId = SessionId,
            Pid = Environment.ProcessId,
            Result = gate.Decision ? "run" : "skipped",
            Reason = gate.Reason,
            CpuIdle = gate.CpuOk ? gate.CpuIdlePercent : null,
            InputIdle = gate.InputOk ? gate.InputIdleMinutes : null,
            Fullscreen = gate.FullscreenKnown ? gate.Fullscreen : null,
            Decision = gate.DecisionToken,
            Detail = gate.Describe() + " failures=" + gate.FailuresText + " fg=" + gate.ForegroundDetail,
        });

    /// <summary>
    /// T9：best-effort 把一次门禁评估落盘，**永不抛**。
    /// 门禁的职责是回答"该不该清理"，不能因为写日志失败（<c>%LOCALAPPDATA%</c> 被路径沙箱拒绝、
    /// 磁盘满）就把一轮清理变成异常。dry-run 一律不落盘（与 <see cref="MemoryCleaner.Clean"/> 的约定一致）。
    /// 返回写成功的文件路径；跳过或失败返回 null。
    /// </summary>
    public static string? RecordGateBestEffort(MemoryCleanGateResult? gate, string? directory = null, bool dryRun = false)
    {
        if (gate is null || dryRun)
        {
            return null;
        }

        try
        {
            using var journal = Create(directory, trigger: "scheduled-gate");
            journal.RecordGate(gate);
            var path = journal.FilePath;
            journal.Close("gate");
            return path;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public void Dispose() => Close("disposed");
    private void WriteHead(string trigger)
    {
        var record = new SnapshotRecord
        {
            TsUtc = DateTime.UtcNow,
            Op = SnapshotOps.SessionOpen,
            Schema = SchemaTag,
            Version = SchemaVersion,
            SessionId = SessionId,
            App = AppName,
            Machine = Environment.MachineName,
            Pid = Environment.ProcessId,
            Trigger = trigger,
        };

        AppendRecord(record);
    }

    private void Append(MemoryCleanRecord record)
    {
        // jsonl 的"l"就是换行：每条记录必须自成一行，否则 SnapshotReader 只会读到一条超长行。
        var body = JsonSerializer.SerializeToUtf8Bytes(record, SnapshotJson.Options);
        var line = new byte[body.Length + 1];
        Buffer.BlockCopy(body, 0, line, 0, body.Length);
        line[^1] = (byte)'\n';
        AppendBytes(line);
    }

    private void AppendRecord(SnapshotRecord record) => AppendBytes(SnapshotJson.SerializeLine(record));

    private void AppendBytes(byte[] lineThenNewLine)
    {
        _stream.Write(lineThenNewLine, 0, lineThenNewLine.Length);
        // 与 T4 一致：不返回直到卷缓存把字节交给设备。
        _stream.Flush(flushToDisk: true);
        RecordCount++;
    }
}

/// <summary>
/// 一条 <c>op:"mem-clean"</c> 记录。属性名与 T4 的 <see cref="SnapshotRecord"/> 保持同一套命名
/// （camelCase、显式 <c>[JsonPropertyName]</c>），这样同一份 jsonl 里两种记录读起来一致。
/// </summary>
public sealed record MemoryCleanRecord
{
    [JsonPropertyName("ts")]
    public DateTime TsUtc { get; init; }

    [JsonPropertyName("op")]
    public string Op { get; init; } = MemoryCleanJournal.Op;

    [JsonPropertyName("schema")]
    public string Schema { get; init; } = MemoryCleanJournal.SchemaTag;

    [JsonPropertyName("version")]
    public int Version { get; init; } = MemoryCleanJournal.SchemaVersion;

    [JsonPropertyName("sessionId")]
    public string? SessionId { get; init; }

    [JsonPropertyName("pid")]
    public int Pid { get; init; }

    [JsonPropertyName("name")]
    public string? Name { get; init; }

    [JsonPropertyName("path")]
    public string? Path { get; init; }

    [JsonPropertyName("createTimeUtc")]
    public DateTime? CreateTimeUtc { get; init; }

    [JsonPropertyName("creationFileTime")]
    public long CreationFileTime { get; init; }

    /// <summary>动作前的工作集字节数。</summary>
    [JsonPropertyName("before")]
    public long? Before { get; init; }

    /// <summary>动作后的工作集字节数（读不到时为 null）。</summary>
    [JsonPropertyName("after")]
    public long? After { get; init; }

    /// <summary><c>before - after</c>（钳到非负；读不到 after 时为 null）。</summary>
    [JsonPropertyName("released")]
    public long? Released { get; init; }

    /// <summary><c>attempt</c> / <c>trimmed</c> / <c>skipped</c>。</summary>
    [JsonPropertyName("result")]
    public string Result { get; init; } = "attempt";

    /// <summary>跳过原因（<c>access-denied</c>、<c>identity</c>、<c>gone</c>…）。</summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    [JsonPropertyName("detail")]
    public string? Detail { get; init; }

    // ---- 流水线步骤记录专用字段（result: step-attempt / step-done）。进程级记录下它们全是 null ----

    /// <summary>流水线步骤名（<c>CombinePages</c> / <c>WorkingSets</c> / …）。</summary>
    [JsonPropertyName("step")]
    public string? Step { get; init; }

    /// <summary>步骤结局分类 token：<c>succeeded</c> / <c>unsupported</c> / <c>permission-denied</c> / <c>failed</c> / <c>skipped</c> / <c>cancelled</c>。</summary>
    [JsonPropertyName("stepState")]
    public string? StepState { get; init; }

    /// <summary>步骤的原始 NTSTATUS / HRESULT（<c>&gt;= 0</c> 为成功）。</summary>
    [JsonPropertyName("nativeStatus")]
    public int? NativeStatus { get; init; }

    /// <summary>步骤耗时（毫秒）。</summary>
    [JsonPropertyName("elapsedMs")]
    public long? ElapsedMs { get; init; }

    // ---- T9 门禁记录专用字段（op:"mem-clean-gate"）。普通 mem-clean 记录下它们全是 null ----

    /// <summary>CPU 空闲率实测值（%）；测不出来时 null。</summary>
    [JsonPropertyName("cpuIdle")]
    public double? CpuIdle { get; init; }

    /// <summary>距上次键鼠输入的分钟数实测值；测不出来时 null。</summary>
    [JsonPropertyName("inputIdle")]
    public double? InputIdle { get; init; }

    /// <summary>前台是否全屏；未知（降级路径）时 null。</summary>
    [JsonPropertyName("fullscreen")]
    public bool? Fullscreen { get; init; }

    /// <summary>门禁判定：<c>run</c> / <c>skip</c>。</summary>
    [JsonPropertyName("decision")]
    public string? Decision { get; init; }
}
