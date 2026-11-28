using System.IO;
using System.Text;
using System.Text.Json;
using Fb.Core;

namespace Fb.App.Services;

public sealed record MemCleanHistoryItem(string TimeText, string SummaryText, DateTime AtLocal);

/// <summary>
/// 内存清理历史：只读 jsonl，按 <c>op=="mem-clean"</c> 的记录按会话聚合。
/// 不修改任何文件，格式不认识的记录直接跳过。
///
/// <para>
/// <b>只读窗口内的文件（T2）。</b><see cref="ShellServices.SessionsDirectory"/> 下混着几百个门禁
/// 碎片与快照会话，而内存面板每次刷新都会调这里；改造前它对目录里<b>每一个</b>文件
/// <c>File.ReadAllLines</c> 全量读，文件数只增不减时这段耗时会线性长上去。现在先按最后修改时间
/// 过滤（<see cref="DefaultKeepDays"/> 天，默认比 <c>SessionRetention.DefaultKeepDays</c> 宽，
/// 因为本面板展示的是"用户看得到的历史"，不该被保留策略的天数牵着走），窗口外的文件连打开都不打开。
/// </para>
///
/// <para>
/// <b>容错语义不变（踩过的坑）。</b>绝不能因为单个文件读不了就让整份历史变空，所以：
/// ① 每个文件的打开与读取整体包在自己的 try 里，异常只 <c>continue</c> 掉这一个文件；
/// ② 这里用<b>显式</b>的 <see cref="StreamReader"/> 逐行读并当场处理，不是
/// <c>File.ReadLines</c> —— 后者是延迟枚举，真正的 IO 异常会抛在 <c>foreach</c> 里，
/// 一旦被更外层的 <c>catch</c> 接住就整份历史变空。读的时机必须由本方法自己掌握。
/// </para>
/// </summary>
public static class MemCleanHistory
{
    /// <summary>
    /// 默认只扫最近这么多天的会话文件。比 <c>SessionRetention.DefaultKeepDays</c>（7）宽：
    /// 前者管"文件删不删"，这里管"面板上还看得到多久"，两者不该耦合。
    /// </summary>
    public const int DefaultKeepDays = 30;

    public static IReadOnlyList<MemCleanHistoryItem> Load(int max = 20, string? directory = null, int keepDays = DefaultKeepDays)
    {
        try
        {
            var dir = string.IsNullOrWhiteSpace(directory) ? SnapshotPaths.DefaultDirectory : directory!;
            if (!Directory.Exists(dir))
            {
                return Array.Empty<MemCleanHistoryItem>();
            }

            // keepDays<=0 表示"不限窗口"（所有文件都看），不抛异常：这是个只读的历史视图，
            // 参数写错时退回"看得更多"比让面板报错合理。
            var cutoffUtc = keepDays > 0 ? DateTime.UtcNow.AddDays(-keepDays) : DateTime.MinValue;

            var sessions = new Dictionary<string, SessionAccumulator>(StringComparer.Ordinal);

            foreach (var file in Directory.EnumerateFiles(dir, "*.jsonl"))
            {
                if (cutoffUtc != DateTime.MinValue)
                {
                    DateTime lastWriteUtc;
                    try
                    {
                        lastWriteUtc = File.GetLastWriteTimeUtc(file);
                    }
                    catch (Exception)
                    {
                        // 拿不到时间戳的文件跳过（它连元数据都读不了，内容更没指望）。
                        continue;
                    }

                    if (lastWriteUtc < cutoffUtc)
                    {
                        continue;
                    }
                }

                try
                {
                    using var stream = new FileStream(
                        file,
                        FileMode.Open,
                        FileAccess.Read,
                        // 与 SnapshotReader 一致：会话可能正被另一个进程追加写，共享读不能阻塞它。
                        FileShare.ReadWrite | FileShare.Delete,
                        bufferSize: 4096,
                        FileOptions.SequentialScan);
                    using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 4096);

                    string? line;
                    while ((line = reader.ReadLine()) is not null)
                    {
                        Accumulate(line, file, sessions);
                    }
                }
                catch (Exception)
                {
                    // 单个文件读不了（被占用/权限/编码）不该让整份历史变空。
                    continue;
                }
            }

            return sessions.Values
                .Where(a => a.At != default)
                .OrderByDescending(a => a.At)
                .Take(max)
                .Select(a => new MemCleanHistoryItem(
                    a.At.ToLocalTime().ToString("MM-dd HH:mm"),
                    a.Trimmed > 0
                        ? "修剪 " + a.Trimmed + " 个进程 · 已回收工作集 " + (a.ReleasedBytes / (1024.0 * 1024.0)).ToString("0.0") + " MB"
                        : "候选 " + a.Attempts + " 个，全部跳过（" + a.Skipped + " 项）",
                    a.At.ToLocalTime()))
                .ToArray();
        }
        catch (Exception)
        {
            return Array.Empty<MemCleanHistoryItem>();
        }
    }

    /// <summary>
    /// 处理一行。不是 <c>op:"mem-clean"</c> 就立刻返回——先用子串预筛，
    /// 避免对每个快照记录都付一次 JSON 解析的钱。
    /// </summary>
    private static void Accumulate(string line, string file, Dictionary<string, SessionAccumulator> sessions)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.Contains("\"mem-clean\"", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (!root.TryGetProperty("op", out var op) || op.GetString() != "mem-clean")
            {
                return;
            }

            var sessionId = root.TryGetProperty("sessionId", out var sid) ? sid.GetString() : null;
            var key = string.IsNullOrWhiteSpace(sessionId) ? file : sessionId!;
            if (!sessions.TryGetValue(key, out var acc))
            {
                acc = new SessionAccumulator();
                sessions[key] = acc;
            }

            // MemoryCleanRecord 的时间字段叫 "ts"（与 SnapshotRecord 同一套命名），
            // 兼容早期写 "tsUtc" 的实现。
            var when = default(DateTime);
            var tsOk = root.TryGetProperty("ts", out var ts) && ts.TryGetDateTime(out when);
            if (!tsOk)
            {
                tsOk = root.TryGetProperty("tsUtc", out var tsAlt) && tsAlt.TryGetDateTime(out when);
            }

            if (tsOk && when != default)
            {
                if (acc.At == default || when < acc.At)
                {
                    acc.At = when;
                }
            }

            var result = root.TryGetProperty("result", out var r) ? r.GetString() : null;
            switch (result)
            {
                case "trimmed":
                    acc.Trimmed++;
                    if (root.TryGetProperty("released", out var released) && released.TryGetInt64(out var bytes))
                    {
                        acc.ReleasedBytes += Math.Max(0, bytes);
                    }

                    break;
                case "skipped":
                    acc.Skipped++;
                    break;
                case "attempt":
                    acc.Attempts++;
                    break;
            }
        }
        catch (JsonException)
        {
            return;
        }
    }

    private sealed class SessionAccumulator
    {
        public DateTime At;
        public int Attempts;
        public int Trimmed;
        public int Skipped;
        public long ReleasedBytes;
    }
}
