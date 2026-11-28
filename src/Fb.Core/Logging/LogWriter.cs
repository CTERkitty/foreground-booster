using System.Collections.Concurrent;
using System.Globalization;
using System.Text;

namespace Fb.Core;

/// <summary>
/// 诊断日志的写盘器：一个有界队列 + 一个后台泵线程 + 按大小滚动。
///
/// <para>
/// <b>为什么这里用 <see cref="BlockingCollection{T}"/> 而不是自己写 Channel：</b>
/// 需求的核心是"调用线程永不阻塞"和"队列满时丢弃并计数"。
/// <see cref="BlockingCollection{T}.TryAdd"/> 在有界容量下天然非阻塞（满即返回 false），
/// 后台侧用带超时的 <see cref="BlockingCollection{T}.TryTake(out T, int)"/> 就能一次拿一批。
/// 一个专用线程比 async 状态机更容易把"关闭时把剩余条目写完"这件事说清楚，
/// 而诊断日志的吞吐需求（几百条/秒）远低于需要 async 的量级。
/// </para>
///
/// <para>
/// <b>为什么这里不调用 <c>FlushFileBuffers</c>：</b>
/// 承担"崩溃后必须还在"这条义务的是快照日志（<see cref="FileSnapshotJournal"/>），
/// 它每条记录都 FlushFileBuffers。诊断日志不承担这个义务——为它付每个批次的磁盘同步代价
/// 会把"关掉日志就不占性能"的承诺破坏掉。唯一的例外是异常路径：
/// <see cref="WriteImmediate"/> 是同步落盘的，因为那时进程马上就没了，异步队列来不及。
/// </para>
/// </summary>
public sealed class LogWriter : IDisposable
{
    /// <summary>默认队列容量。8192 条 × 约 120 字节 ≈ 1 MB 常驻上限。</summary>
    public const int DefaultQueueCapacity = 8192;

    /// <summary>一批最多写多少条，攒够就立即落盘，不等时间窗。</summary>
    public const int DefaultBatchSize = 64;

    /// <summary>时间窗：最长等这么久就把手上这一批写出去（毫秒）。</summary>
    public const int DefaultFlushIntervalMs = 200;

    /// <summary>单文件上限 10 MB。</summary>
    public const long DefaultMaxFileBytes = 10L * 1024 * 1024;

    /// <summary>最多保留 5 个文件（含当前在写的那个）。</summary>
    public const int DefaultMaxFiles = 5;

    private readonly BlockingCollection<LogEntry> _queue;
    private readonly string _logDirectory;
    private readonly int _batchSize;
    private readonly int _flushIntervalMs;
    private readonly long _maxFileBytes;
    private readonly int _maxFiles;
    private readonly Thread _pump;
    private readonly object _gate = new();

    private bool _shutdown;
    private long _dropped;
    private long _writtenEntries;
    private int _fileIndex;
    private string _currentPath = string.Empty;
    private long _currentBytes;
    private FileStream? _stream;

    /// <summary>
    /// 建一个写盘器并立即启动后台泵。
    /// 参数默认值即为生产值；测试会显式传小容量/小文件上限来验证丢弃与滚动。
    /// </summary>
    public LogWriter(
        string? directory = null,
        int queueCapacity = DefaultQueueCapacity,
        int batchSize = DefaultBatchSize,
        int flushIntervalMs = DefaultFlushIntervalMs,
        long maxFileBytes = DefaultMaxFileBytes,
        int maxFiles = DefaultMaxFiles)
    {
        if (queueCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(queueCapacity), "队列容量至少 1。");
        }

        if (batchSize < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "批大小至少 1。");
        }

        if (maxFileBytes < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFileBytes), "文件上限至少 1 字节。");
        }

        if (maxFiles < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxFiles), "文件数上限至少 1。");
        }

        // 空 = 用生产默认目录；不空就信调用方（测试会传临时目录）。目录不存在由 CreateDirectory 建。
        _logDirectory = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory;
        _batchSize = batchSize;
        _flushIntervalMs = Math.Max(1, flushIntervalMs);
        _maxFileBytes = maxFileBytes;
        _maxFiles = maxFiles;

        Directory.CreateDirectory(_logDirectory);
        _queue = new BlockingCollection<LogEntry>(new ConcurrentQueue<LogEntry>(), queueCapacity);
        _fileIndex = NextFileIndex();

        _pump = new Thread(PumpLoop)
        {
            IsBackground = true,
            Name = "Fb.LogPump",
        };
        _pump.Start();
    }

    /// <summary>生产环境的日志目录：<c>%LOCALAPPDATA%\ForegroundBooster\logs\</c>（PLAN 附录/用户要求）。</summary>
    public static string DefaultDirectory => Path.Combine(SnapshotPaths.AppDataDirectory, "logs");

    /// <summary>当前日志目录。</summary>
    public string LogDirectory => _logDirectory;

    /// <summary>当前正在写的文件路径（诊断用，日志本身不记它）。</summary>
    public string CurrentFilePath
    {
        get
        {
            lock (_gate)
            {
                return _currentPath;
            }
        }
    }

    /// <summary>因队列满（或关闭后）被丢弃的条目数。这个数字**不隐藏**——丢了多少必须能被看到。</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>已经真正写进文件的条目数。</summary>
    public long WrittenCount => Interlocked.Read(ref _writtenEntries);

    /// <summary>
    /// 入队。**永不阻塞**：队列满就丢弃并计数，返回 false。
    /// 返回值只用于测试断言，调用点通常忽略它。
    /// </summary>
    public bool TryEnqueue(LogEntry entry)
    {
        if (Volatile.Read(ref _shutdown))
        {
            Interlocked.Increment(ref _dropped);
            return false;
        }

        if (_queue.TryAdd(entry))
        {
            return true;
        }

        Interlocked.Increment(ref _dropped);
        return false;
    }

    /// <summary>
    /// 同步写一条并强制落盘。**只给异常路径用**——正常路径走 <see cref="TryEnqueue"/>。
    /// 这里允许 flushToDisk，因为调用它的时刻进程通常已经在死。
    /// </summary>
    public void WriteImmediate(LogEntry entry)
    {
        var sb = new StringBuilder(320);
        AppendLine(sb, entry);
        var bytes = Encoding.UTF8.GetBytes(sb.ToString());

        lock (_gate)
        {
            if (_stream is null)
            {
                OpenStreamLocked();
            }

            _stream!.Write(bytes, 0, bytes.Length);
            _stream.Flush(flushToDisk: true);
            _currentBytes += bytes.Length;
            Interlocked.Increment(ref _writtenEntries);
        }
    }

    /// <summary>
    /// 有序关闭：停止收新条目，让泵把手上剩余的全部写完，再关文件。
    /// 超时后不再等待（剩余条目算丢弃）。
    /// </summary>
    public void Shutdown(TimeSpan? timeout = null)
    {
        lock (_gate)
        {
            if (_shutdown)
            {
                return;
            }

            _shutdown = true;
        }

        _queue.CompleteAdding();
        _pump.Join(timeout ?? TimeSpan.FromSeconds(2));

        lock (_gate)
        {
            if (_stream is not null)
            {
                try
                {
                    _stream.Flush();
                }
                catch (IOException)
                {
                    // 关盘阶段写不出去也没别的办法；不让关闭流程抛异常。
                }

                _stream.Dispose();
                _stream = null;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose() => Shutdown();

    private void PumpLoop()
    {
        var batch = new List<LogEntry>(_batchSize);

        while (!_queue.IsCompleted)
        {
            if (!_queue.TryTake(out var first, _flushIntervalMs))
            {
                // 超时（或已 CompleteAdding 且队列空）：回到循环顶部重新判断 IsCompleted。
                continue;
            }

            batch.Clear();
            batch.Add(first);

            while (batch.Count < _batchSize && _queue.TryTake(out var more))
            {
                batch.Add(more);
            }

            WriteBatch(batch);
        }

        // 泵退出前把剩下的全部写完。
        batch.Clear();
        while (_queue.TryTake(out var rest))
        {
            batch.Add(rest);
        }

        if (batch.Count > 0)
        {
            WriteBatch(batch);
        }
    }

    private void WriteBatch(List<LogEntry> batch)
    {
        if (batch.Count == 0)
        {
            return;
        }

        var sb = new StringBuilder(batch.Count * 120);
        foreach (var entry in batch)
        {
            AppendLine(sb, entry);
        }

        var bytes = Encoding.UTF8.GetBytes(sb.ToString());

        lock (_gate)
        {
            if (_stream is null)
            {
                OpenStreamLocked();
            }

            _stream!.Write(bytes, 0, bytes.Length);
            // 只 flush 到 OS，不做 FlushFileBuffers —— 见类型注释。
            _stream.Flush();
            _currentBytes += bytes.Length;
            Interlocked.Add(ref _writtenEntries, batch.Count);

            if (_currentBytes >= _maxFileBytes)
            {
                RollLocked();
            }
        }
    }

    private void OpenStreamLocked()
    {
        _currentPath = ComposeFilePath(_fileIndex);
        // FileShare.ReadWrite：用户可以边跑边 tail；Delete：允许外部清理工具处理。
        _stream = new FileStream(
            _currentPath,
            FileMode.Append,
            FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024);
        _currentBytes = _stream.Length;

        // 保留策略挂在**这里**（每次开一个新文件之后），不再挂在滚动末尾 —— 理由见
        // TrimOldFilesLocked 的说明：10 MB 的滚动上限在真实负载下几乎到不了，
        // 挂在那里等于保留策略从不执行。此刻 _currentPath 已经就位，所以裁剪知道要放过哪个文件。
        TrimOldFilesLocked();
    }

    private void RollLocked()
    {
        if (_stream is not null)
        {
            try
            {
                _stream.Flush();
            }
            catch (IOException)
            {
                // 滚动时写不出去也不能崩，否则日志系统自己成了故障源。
            }

            _stream.Dispose();
            _stream = null;
        }

        _fileIndex = NextFileIndex();
        // 注意：TrimOldFilesLocked 由 OpenStreamLocked 自己调用（紧接在打开新文件之后），
        // 这里不再重复调用——保留策略与"打开了一个新文件"这件事绑定，而不是与"滚动了"绑定。
        OpenStreamLocked();
    }

    /// <summary>
    /// 把目录里超额的 <c>fb-*.log</c> 删到只剩 <paramref name="_maxFiles"/> 个。
    ///
    /// <para>
    /// <b>调用时机（本方法是 F1 的核心修复点）：</b>由 <see cref="OpenStreamLocked"/> 在**每次成功打开
    /// 一个新文件之后**调用。原来的实现只挂在 <see cref="RollLocked"/> 末尾，而滚动唯一的触发条件是
    /// <c>_currentBytes >= _maxFileBytes</c>（默认 10 MB）——实测生产日志单文件最大仅 112 KB，
    /// 永远到不了 10 MB，于是滚动不发生、保留策略从不执行（目录里堆到 77 个文件）。
    /// 改成挂在"打开新文件"之后，保留策略就与文件大小解耦了：每次进程启动建新文件时都会裁一次。
    /// </para>
    ///
    /// <para>
    /// <b>为什么必须显式放过当前文件：</b>本类的流是用 <c>FileShare.ReadWrite | FileShare.Delete</c>
    /// 打开的，所以正在写的那个文件**是删得掉的**——不会报错，只会静默把当前日志删掉、后续写入
    /// 落到已删除的目录项上。这是个很隐蔽的坑，所以这里用 <c>_currentPath</c> 做硬保护，
    /// 无论排序结果如何都不删它。
    /// </para>
    ///
    /// <para>
    /// <b>为什么按文件名排序而不是 mtime：</b>文件名形如
    /// <c>fb-&lt;yyyyMMdd&gt;-&lt;NNN&gt;.log</c>，字典序天然等价于"日期 + 当日序号"的时间序，
    /// 稳定且确定。mtime 会被外部工具（复制、备份、杀软扫描）触碰而乱序，而且同一秒内创建的多个
    /// 文件 mtime 相同则排序不稳定——那会让"删最旧的"变成"随机删"。
    /// </para>
    /// </summary>
    private void TrimOldFilesLocked()
    {
        try
        {
            var files = Directory.GetFiles(_logDirectory, "fb-*.log");
            if (files.Length <= _maxFiles)
            {
                return;
            }

            // 升序 = 由旧到新：按文件名排序即可（fb-<yyyyMMdd>-<NNN>.log 的字典序即时间序），
            // 序号固定补零到 3 位，故同日内的字典序等于数值序。当前文件先排除，避免它占名额。
            var ordered = files
                .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
                .ToArray();

            // 要删掉这么多个（当前文件不占这 _maxFiles 的名额之外的部分）。
            var excess = ordered.Length - _maxFiles;
            var doomed = new List<string>(excess);

            foreach (var path in ordered)
            {
                if (doomed.Count >= excess)
                {
                    break;
                }

                if (string.Equals(path, _currentPath, StringComparison.OrdinalIgnoreCase))
                {
                    // 绝不删正在写的那个文件：流是 FileShare.Delete 打开的，删得掉且不报错，
                    // 那会让后续写入悄悄落到已删除的目录项上。
                    continue;
                }

                doomed.Add(path);
            }

            foreach (var path in doomed)
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // 别人正开着就留着，下次再清。
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private string ComposeFilePath(int index) =>
        Path.Combine(_logDirectory, $"fb-{DateTime.Now:yyyyMMdd}-{index:D3}.log");

    /// <summary>
    /// 当天下一个可用序号：**取当天已有文件的最大序号 + 1**，而不是"第一个空着的号"。
    ///
    /// <para>
    /// <b>为什么不能再用"第一个空号"：</b>保留策略一旦真正生效（见 <see cref="TrimOldFilesLocked"/>），
    /// 旧文件会被删掉，空出来的编号就会在下次启动时被重用——新写的文件于是拿到一个**很旧**的编号，
    /// 而 <see cref="TrimOldFilesLocked"/> 按文件名排序，会把"编号小 = 文件旧"当成时间序，
    /// 结果新文件看着像最旧的、旧文件看着像最新的，诊断时会被完全误读。
    /// 改成 max + 1 之后，编号只增不减，文件名序才真正等于时间序。
    /// </para>
    ///
    /// <para>
    /// <b>跨天语义不变：</b>文件名里带日期，跨天后当天没有任何文件，序号自然从 001 重新开始——
    /// "一天一组文件"这个既有语义保持原样。
    /// </para>
    ///
    /// <para>
    /// <b>已知取舍（如实报告，未擅自改变）：</b>同一天内每启动一次进程仍然会新起一个文件，
    /// 即"一个进程一个文件"的既有诊断习惯被保留；放大量由保留策略兜住（目录里始终 ≤ _maxFiles 个）。
    /// 若改成"一天一个文件、重启就追加"，会牺牲"哪个文件属于哪次运行"的可辨识度，故未采用。
    /// </para>
    /// </summary>
    private int NextFileIndex()
    {
        var prefix = $"fb-{DateTime.Now:yyyyMMdd}-";
        var highest = 0;

        try
        {
            foreach (var path in Directory.GetFiles(_logDirectory, prefix + "*.log"))
            {
                var name = Path.GetFileNameWithoutExtension(path);
                if (name.Length <= prefix.Length)
                {
                    continue;
                }

                // 只认纯数字尾巴，避免把外部放进来的怪名字算进来。
                if (int.TryParse(name.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                    && index > highest)
                {
                    highest = index;
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        // D3 只排到 999；到顶就复用 999 追加，宁可合并也不能让编号进位破坏字典序。
        return highest >= 999 ? 999 : highest + 1;
    }

    private static void AppendLine(StringBuilder sb, LogEntry entry)
    {
        sb.Append(entry.TsUtc.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture));
        sb.Append(" [").Append(LogLevels.ShortName(entry.Level)).Append("] ");
        sb.Append(entry.Message);
        sb.Append('\n');
    }
}
