using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fb.Core;

/// <summary>
/// T3 自用的 <see cref="ISnapshotJournal"/> 实现：append-only JSONL，write-through（每条 flush 到盘）。
///
/// 关于归属：快照日志的正式实现是 T4 的 <c>FileSnapshotJournal</c>（同一接口、同一 PLAN §4.2 格式）。
/// T3 需要它才能真正验证「先落盘再动手」——所以这里按接口实现了一个最小可用版本，
/// 只依赖 <see cref="ISnapshotJournal"/> 契约，不引用 T4 的任何类型；T4 就绪后可在命令层直接换成 T4 的实现。
///
/// 落盘策略（PLAN §4.2）：<c>FileMode.Append</c> + <c>FileShare.Read</c> + <c>FileOptions.WriteThrough</c>，
/// 每条记录写完后 <c>Flush(flushToDisk: true)</c>（内部即 FlushFileBuffers）。
/// 这样 <see cref="RecordChange"/> 返回时记录已经真的在盘上，调用方才被允许动进程。
/// </summary>
public sealed class WriteThroughJournal : ISnapshotJournal
{
    // 编码策略（T3/T4 统一，勿再分叉）：显式 UnsafeRelaxedJsonEscaping —— 非 ASCII 字符（中文 context）
    // 按 UTF-8 原样直出，不转成 \uXXXX，反序列化回来仍是原文。
    // 为什么直出而不是转义：① 两个实现写的是同一份 jsonl 契约、落在同一目录，字节风格必须一致
    //   （T4 的 SnapshotJson.Options 就是 UnsafeRelaxedJsonEscaping）；② 这是只落磁盘的审计文件，
    //   从不塞进 HTML/JS 上下文，encoder 名字里的 "Unsafe" 在此不构成风险。
    // 历史教训：上一版注释写的是「刻意用默认 encoder 把非 ASCII 转成 \uXXXX」，与实现相反 ——
    //   默认 encoder（JavaScriptEncoder.Default）确实会转义，但那份注释从未与实际写出物对齐过；
    //   现在改成显式设置，既让注释说真话，也不再依赖框架默认值。
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        Encoder = JsonDefaults.Encoder,
    };

    private readonly object _gate = new();
    private readonly FileStream _stream;
    private bool _begun;
    private bool _closed;
    private bool _disposed;

    private WriteThroughJournal(string sessionId, string filePath, FileStream stream)
    {
        SessionId = sessionId;
        FilePath = filePath;
        _stream = stream;
    }

    /// <inheritdoc />
    public string SessionId { get; }

    /// <inheritdoc />
    public string FilePath { get; }

    /// <summary>当前会话目录：<c>%LOCALAPPDATA%\ForegroundBooster\sessions</c>（PLAN §4.2）。</summary>
    public static string DefaultDirectory => Path.Combine(
        SnapshotPaths.AppDataDirectory,
        SnapshotPaths.SessionsFolderName);

    /// <summary>创建（并立即占位）一个新的会话文件。</summary>
    public static WriteThroughJournal Create(string? directory = null)
    {
        directory ??= DefaultDirectory;
        Directory.CreateDirectory(directory);

        var now = DateTime.Now;
        var sessionId = Guid.NewGuid().ToString("N")[..8];
        var name = $"{now:yyyyMMdd-HHmmss}-{Environment.ProcessId}-{sessionId}.jsonl";
        var path = Path.Combine(directory, name);

        var stream = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.Read,
            bufferSize: 1,
            FileOptions.WriteThrough);

        return new WriteThroughJournal(sessionId, path, stream);
    }

    /// <summary>写会话头。只允许调用一次。</summary>
    public void Begin(string trigger)
    {
        lock (_gate)
        {
            ThrowIfDisposed();
            if (_begun)
            {
                throw new InvalidOperationException("journal session already begun");
            }

            _begun = true;
            WriteLine(new JsonObject
            {
                ["ts"] = Timestamp(),
                ["op"] = "session-open",
                ["schema"] = FileSnapshotJournal.SchemaTag,
                ["sessionId"] = SessionId,
                ["pid"] = Environment.ProcessId,
                ["trigger"] = trigger,
            });
        }
    }

    /// <inheritdoc />
    public void RecordChange(ProcessTarget target, ProcessField field, string before, string after, string? context = null)
    {
        lock (_gate)
        {
            ThrowIfWritable();
            var row = new JsonObject
            {
                ["ts"] = Timestamp(),
                ["op"] = "change",
                ["field"] = field.Name(),
                ["pid"] = target.Pid,
            };
            if (target.HasIdentity)
            {
                row["creationFileTime"] = target.CreationFileTime;
            }

            row["before"] = before;
            row["after"] = after;
            row["verify"] = "pending";
            if (context is not null)
            {
                row["context"] = context;
            }

            WriteLine(row);
        }
    }

    /// <inheritdoc />
    public void RecordSkip(ProcessTarget target, ProcessField field, string reason)
    {
        lock (_gate)
        {
            ThrowIfWritable();
            WriteLine(new JsonObject
            {
                ["ts"] = Timestamp(),
                ["op"] = "skip",
                ["field"] = field.Name(),
                ["pid"] = target.Pid,
                ["reason"] = reason,
            });
        }
    }

    /// <inheritdoc />
    public void RecordEvent(string kind, string reason)
    {
        lock (_gate)
        {
            ThrowIfWritable();
            WriteLine(new JsonObject
            {
                ["ts"] = Timestamp(),
                ["op"] = "event",
                ["kind"] = kind,
                ["reason"] = reason,
            });
        }
    }

    /// <inheritdoc />
    public void Close(string reason)
    {
        lock (_gate)
        {
            if (_closed || _disposed)
            {
                return;
            }

            WriteLine(new JsonObject
            {
                ["ts"] = Timestamp(),
                ["op"] = "session-closed",
                ["sessionId"] = SessionId,
                ["reason"] = reason,
            });
            _closed = true;
            _stream.Flush(true);
        }
    }

    /// <summary>会话是否已写入 session-closed。</summary>
    public bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _closed;
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            try
            {
                _stream.Flush(true);
            }
            catch (Exception)
            {
                // 关闭阶段的 flush 失败无法上报，也不能掩盖调用方的退出码。
            }

            _stream.Dispose();
        }
    }

    private void WriteLine(JsonObject row)
    {
        var json = row.ToJsonString(JsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json + "\n");
        _stream.Write(bytes, 0, bytes.Length);
        _stream.Flush(true);
    }

    private static string Timestamp() =>
        DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", System.Globalization.CultureInfo.InvariantCulture);

    private void ThrowIfDisposed()
    {
        if (_disposed)
        {
            throw new ObjectDisposedException(nameof(WriteThroughJournal));
        }
    }

    private void ThrowIfWritable()
    {
        ThrowIfDisposed();
        if (!_begun)
        {
            throw new InvalidOperationException("journal session not begun (call Begin first)");
        }

        if (_closed)
        {
            throw new InvalidOperationException("journal session already closed");
        }
    }
}
