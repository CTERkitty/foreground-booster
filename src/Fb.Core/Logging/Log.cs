namespace Fb.Core;

/// <summary>
/// 诊断日志的静态门面。
///
/// <para>
/// <b>零开销契约（这是本模块存在的第一理由）：</b>
/// 用户明确要求"可以关掉，因为我担心日志会太占用性能"。因此关掉时必须是真正的零开销，
/// 而不是"少写点"。调用点的正确写法是：
/// </para>
/// <code>
/// if (Log.IsEnabled(LogLevel.Debug))
/// {
///     Log.Debug("event=policy-decision pid=" + pid + " reason=" + reason);
/// }
/// </code>
/// <para>
/// 关掉时 <see cref="IsEnabled"/> 只做一次 volatile 读 + 一次比较，字符串拼接根本不会执行，
/// 也不会分配任何对象。反过来，写成 <c>Log.Debug("..." + pid)</c> 而不判 IsEnabled，
/// 拼接就已经发生了——这是本设计唯一的"使用纪律"，测试里有专门的分配断言守着它。
/// </para>
///
/// <para>
/// <b>与快照日志的边界：</b>本类是诊断日志，可以关。<see cref="FileSnapshotJournal"/> 写的是
/// 回滚凭据，不可关。两者都落在 %LOCALAPPDATA%\ForegroundBooster 下，但语义完全不同。
/// </para>
/// </summary>
public static class Log
{
    /// <summary>
    /// 当前最低记录级别。<c>volatile int</c> 而不是 <c>volatile LogLevel</c>：
    /// C# 不允许对枚举字段声明 volatile，而这里真正需要的只是"跨线程可见的 int 读"。
    /// </summary>
    private static volatile int _levelValue = (int)LogLevel.Warn;

    private static readonly object InitGate = new();

    private static LogWriter? _writer;

    /// <summary>当前最低记录级别。运行期可改；改小（更啰嗦）时若之前是 Off 会自动补建写盘器。</summary>
    public static LogLevel Level
    {
        get => (LogLevel)_levelValue;
        set => _levelValue = (int)value;
    }

    /// <summary>底层写盘器（未初始化时为 null）。测试与 UI 需要读路径/丢弃计数时用。</summary>
    public static LogWriter? Writer => _writer;

    /// <summary>当前日志文件路径（未启用为 null）。UI「打开日志目录」用。</summary>
    public static string? CurrentFilePath => _writer?.CurrentFilePath;

    /// <summary>累计丢弃条目数。UI 上应当能看到——丢了多少不能瞒着用户。</summary>
    public static long DroppedCount => _writer?.DroppedCount ?? 0;

    /// <summary>
    /// 这个级别现在会被记录吗？
    /// <b>hot path 上唯一应该被调用的成员</b>：一次 volatile 读 + 一次比较，无分配、无锁。
    /// </summary>
    public static bool IsEnabled(LogLevel level)
    {
        var current = _levelValue;
        return level != LogLevel.Off && (int)level <= current;
    }

    /// <summary>
    /// 初始化。重复调用是安全的：只调整级别，不会重建写盘器（避免丢失已打开的会话）。
    /// <paramref name="level"/> 为 Off 时**不建目录、不建线程、不开文件**。
    /// <para>
    /// 环境变量 <c>FB_LOG_LEVEL</c>（off/error/warn/info/debug/trace）可以覆盖这里的级别。
    /// 存在的理由很实际：程序出问题时用户要能"把日志打开再复现一次"，
    /// 而他面对的是已经发布的 exe —— 让他去改 config.json 再重启，不如让他设一个环境变量。
    /// </para>
    /// </summary>
    public static void Initialize(LogLevel level = LogLevel.Warn, string? directory = null)
    {
        var fromEnvironment = Environment.GetEnvironmentVariable("FB_LOG_LEVEL");
        if (!string.IsNullOrWhiteSpace(fromEnvironment) && LogLevels.TryParse(fromEnvironment, out var overrideLevel))
        {
            level = overrideLevel;
        }

        Level = level;

        if (level == LogLevel.Off)
        {
            return;
        }

        lock (InitGate)
        {
            _writer ??= new LogWriter(directory);
        }
    }

    /// <summary>Error 级别。调用前请用 <see cref="IsEnabled"/> 判断拼串是否值得。</summary>
    public static void Error(string message) => Write(LogLevel.Error, message);

    /// <summary>Warn 级别（默认就在记的唯一级别）。</summary>
    public static void Warn(string message) => Write(LogLevel.Warn, message);

    /// <summary>Info 级别。</summary>
    public static void Info(string message) => Write(LogLevel.Info, message);

    /// <summary>Debug 级别。</summary>
    public static void Debug(string message) => Write(LogLevel.Debug, message);

    /// <summary>Trace 级别。</summary>
    public static void Trace(string message) => Write(LogLevel.Trace, message);

    /// <summary>任意级别入队。级别不够时立即返回，不构造任何东西。</summary>
    public static void Write(LogLevel level, string message)
    {
        if (!IsEnabled(level))
        {
            return;
        }

        var writer = _writer ?? EnsureWriter();
        writer?.TryEnqueue(new LogEntry(DateTime.UtcNow, level, message));
    }

    /// <summary>
    /// 同步落盘一条，供**异常路径**使用（进程马上要死，异步队列来不及）。
    /// 注意这仍然尊重当前级别：Off 时连异常也不记——那是用户的选择，不偷偷绕过。
    /// </summary>
    public static void WriteNow(LogLevel level, string message)
    {
        if (!IsEnabled(level))
        {
            return;
        }

        var writer = _writer ?? EnsureWriter();
        writer?.WriteImmediate(new LogEntry(DateTime.UtcNow, level, message));
    }

    /// <summary>
    /// 挂未处理异常钩子。**这是整个日志系统里最有价值的两行**：
    /// 真正需要修 bug 的时刻，恰恰是没有任何正常日志可读的时刻。
    /// </summary>
    public static void InstallCrashHandlers()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            try
            {
                WriteNow(LogLevel.Error, $"event=unhandled-exception is-terminating={e.IsTerminating}");
                if (e.ExceptionObject is Exception exception)
                {
                    WriteNow(LogLevel.Error, "exception=\"" + Flatten(exception) + "\"");
                }

                Shutdown(TimeSpan.FromMilliseconds(500));
            }
            catch
            {
                // 钩子里绝不能抛 —— 抛了会掩盖原始异常。
            }
        };

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            try
            {
                WriteNow(LogLevel.Error, "event=unobserved-task-exception exception=\"" + Flatten(e.Exception) + "\"");
                e.SetObserved();
            }
            catch
            {
            }
        };
    }

    /// <summary>有序关闭：把队列里剩余的条目写完再关文件。超时后不再等。</summary>
    public static void Shutdown(TimeSpan? timeout = null)
    {
        LogWriter? writer;
        lock (InitGate)
        {
            writer = _writer;
        }

        writer?.Shutdown(timeout);
    }

    /// <summary>把异常压成单行（换行变字面 \n），保证一行一条日志、grep 不被截断。</summary>
    public static string Flatten(Exception exception) => exception
        .ToString()
        .Replace("\\", "\\\\")
        .Replace("\"", "'")
        .Replace("\r\n", "\\n")
        .Replace("\n", "\\n");

    private static LogWriter? EnsureWriter()
    {
        lock (InitGate)
        {
            if (_writer is null && _levelValue != (int)LogLevel.Off)
            {
                _writer = new LogWriter();
            }

            return _writer;
        }
    }
}
