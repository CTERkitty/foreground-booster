namespace Fb.Core;

/// <summary>
/// 诊断日志级别。<b>数值顺序即严重度递减</b>：Error(1) 最严重，Trace(5) 最啰嗦，Off(0) 关闭一切。
/// <para>
/// 过滤规则统一写成 <c>(int)level &lt;= current</c>，因此 Off(0) 天然拒绝所有级别，
/// 不需要在调用点额外判断"是不是关了"。
/// </para>
/// </summary>
public enum LogLevel
{
    /// <summary>关闭。这不是"最低级别"，而是彻底不记录——零开销路径。</summary>
    Off = 0,

    /// <summary>错误：操作失败、异常、回滚失败。用户应当知道。</summary>
    Error = 1,

    /// <summary>告警（默认级别）：被拒绝的写入、权限不足、降级运行、可疑状态。</summary>
    Warn = 2,

    /// <summary>信息：启动/退出、命令分发、档位切换、会话开闭。</summary>
    Info = 3,

    /// <summary>调试：每一次策略决策的理由。</summary>
    Debug = 4,

    /// <summary>跟踪：逐条进程字段读写细节，量极大。</summary>
    Trace = 5,
}

/// <summary>
/// 一条待写出的诊断日志。
/// <para>
/// <see cref="Message"/> 在入队前就已格式化成 key=value 串，后台消费者不再做任何格式化。
/// 这样做有两个理由：① 后台线程不持有任何业务对象引用，不会因为延迟格式化读到已经变化的状态；
/// ② 格式化成本由"实际记录这一条"的线程承担，与是否落盘解耦。
/// </para>
/// </summary>
public readonly struct LogEntry
{
    public LogEntry(DateTime tsUtc, LogLevel level, string message)
    {
        TsUtc = tsUtc;
        Level = level;
        Message = message;
    }

    /// <summary>UTC 时间戳。日志一律用 UTC，避免跨时区/夏令时把时间线搅乱。</summary>
    public DateTime TsUtc { get; }

    public LogLevel Level { get; }

    /// <summary>已格式化的 key=value 正文（不含时间戳与级别前缀）。</summary>
    public string Message { get; }
}

/// <summary>级别的短名，用于日志行的 <c>[WARN]</c> 这类标记。固定字符串，不可本地化。</summary>
public static class LogLevels
{
    /// <summary>固定宽度的短名：ERR / WARN / INFO / DBG / TRACE / OFF。宽度不一，读日志时不强求对齐。</summary>
    public static string ShortName(LogLevel level) => level switch
    {
        LogLevel.Off => "OFF",
        LogLevel.Error => "ERR",
        LogLevel.Warn => "WARN",
        LogLevel.Info => "INFO",
        LogLevel.Debug => "DBG",
        LogLevel.Trace => "TRACE",
        _ => "?",
    };

    /// <summary>解析短名（大小写不敏感），供 config.json 手改用。无法识别时返回 false。</summary>
    public static bool TryParse(string? text, out LogLevel level)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "off": level = LogLevel.Off; return true;
            case "err":
            case "error": level = LogLevel.Error; return true;
            case "warn":
            case "warning": level = LogLevel.Warn; return true;
            case "info": level = LogLevel.Info; return true;
            case "dbg":
            case "debug": level = LogLevel.Debug; return true;
            case "trace": level = LogLevel.Trace; return true;
            default: level = LogLevel.Warn; return false;
        }
    }
}
