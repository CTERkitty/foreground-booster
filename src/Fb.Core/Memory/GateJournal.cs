using System.Text;
using System.Text.Json;

namespace Fb.Core;

/// <summary>
/// 门禁记录聚合文件（v1.2.34 起）。
///
/// <para>
/// <b>背景</b>：T9 的门禁记录以前每次评估都在 <c>sessions\</c> 里开一个新 jsonl
/// （<c>trigger="scheduled-gate"</c>），一天 24 条、一年近万条碎片文件。它们
/// 不是"会话"——没有首尾会话结构可言，却逼得 <see cref="SessionRetention"/> 的
/// 上限清理、<see cref="MemCleanHistory"/> 的读取、启动自愈三条链路都要为它们
/// 各加一层特判。
/// </para>
///
/// <para>
/// <b>方案</b>：门禁评估不再各写各的文件，而是统一追加到
/// <c>%LOCALAPPDATA%\ForegroundBooster\gates\mem-clean-gate.jsonl</c>——
/// 与 <c>sessions\</c> 完全隔离的独立目录，天然不会被当成会话：
/// </para>
/// <list type="bullet">
///   <item><description>上限清理（<see cref="SessionRetention"/>）只扫 <c>sessions\</c>，看不到它；</description>
///   <item><description><see cref="MemCleanHistory"/> 只读 <c>sessions\*.jsonl</c>，也看不到它；</description>
///   <item><description>单文件按 <see cref="MaxFileBytes"/> 滚动归档（保留 <see cref="MaxArchives"/> 份），体积有界。</description>
/// </list>
///
/// <para>
/// <b>行格式不变</b>：每行仍是一条 <c>op:"mem-clean-gate"</c> 的 JSON 记录，字段、
/// 序列化选项（<see cref="SnapshotJson.Options"/>）与 T9 时完全一致，所以历史碎片
/// 可以被 <see cref="MigrateLegacyFragments"/> 原样搬进聚合文件。
/// </para>
/// </summary>
public static class GateJournal
{
    /// <summary>聚合目录名：<c>%LOCALAPPDATA%\ForegroundBooster\gates</c>。</summary>
    public const string FolderName = "gates";

    /// <summary>聚合文件名。</summary>
    public const string FileName = "mem-clean-gate.jsonl";

    /// <summary>单文件体积上限：超过即滚动归档。</summary>
    public const long MaxFileBytes = 10 * 1024 * 1024;

    /// <summary>最多保留的归档份数（<c>.1</c> 最新，<c>.3</c> 最旧）。</summary>
    public const int MaxArchives = 3;

    private static readonly string? _defaultDirectory = ResolveDefaultDirectory();

    private static string? ResolveDefaultDirectory()
    {
        var root = SnapshotPaths.AppDataDirectory;
        return string.IsNullOrEmpty(root) ? null : Path.Combine(root, FolderName);
    }

    /// <summary>默认目录（<c>%LOCALAPPDATA%\ForegroundBooster\gates</c>）；不可用时为 null。</summary>
    public static string? DefaultDirectory => _defaultDirectory;

    /// <summary>聚合文件完整路径；目录不可用时为 null。</summary>
    public static string? JournalFilePath(string? directory = null)
    {
        var dir = directory ?? DefaultDirectory;
        return string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, FileName);
    }

    /// <summary>
    /// 把一次门禁评估追加到聚合文件，<b>永不抛</b>（与旧的 best-effort 约定一致）。
    /// 返回写入的路径；跳过或失败返回 null。
    /// </summary>
    public static string? Append(MemoryCleanGateResult? gate, string? directory = null)
    {
        if (gate is null)
        {
            return null;
        }

        var dir = directory ?? DefaultDirectory;
        if (string.IsNullOrEmpty(dir))
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, FileName);
            MaybeRotate(path);

            var record = new MemoryCleanRecord
            {
                TsUtc = gate.SampledAtUtc,
                Op = MemoryCleanJournal.GateOp,
                SessionId = SnapshotPaths.CreateSessionId(0),
                Pid = Environment.ProcessId,
                Result = gate.Decision ? "run" : "skipped",
                Reason = gate.Reason,
                CpuIdle = gate.CpuOk ? gate.CpuIdlePercent : null,
                InputIdle = gate.InputOk ? gate.InputIdleMinutes : null,
                Fullscreen = gate.FullscreenKnown ? gate.Fullscreen : null,
                Decision = gate.DecisionToken,
                Detail = gate.Describe() + " failures=" + gate.FailuresText + " fg=" + gate.ForegroundDetail,
            };

            var line = Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(record, SnapshotJson.Options) + "\n");
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            stream.Write(line, 0, line.Length);
            stream.Flush(flushToDisk: true);
            return path;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 把 <c>sessions\</c> 顶层的历史门禁碎片文件迁移进聚合文件。
    /// <b>一次性治理，幂等</b>：只认 <c>op:"mem-clean-gate"</c> 记录，按
    /// <c>(ts, pid, detail)</c> 去重（聚合文件里已有的、以及本批次重复的都跳过）；
    /// 迁完源文件即删。不含门禁记录的文件（真会话）原样保留。
    /// </summary>
    /// <returns>迁移的碎片文件数；无事可做时 0。</returns>
    public static int MigrateLegacyFragments(string? sessionsDirectory = null, string? journalDirectory = null)
    {
        var sessions = string.IsNullOrWhiteSpace(sessionsDirectory)
            ? SnapshotPaths.DefaultDirectory
            : sessionsDirectory!;
        if (string.IsNullOrEmpty(sessions) || !Directory.Exists(sessions))
        {
            return 0;
        }

        var journalDir = journalDirectory ?? DefaultDirectory;
        if (string.IsNullOrEmpty(journalDir))
        {
            return 0;
        }

        var journalPath = Path.Combine(journalDir, FileName);

        // 全新配置下 gates 目录可能还不存在（首次门禁记录才会创建它），
        // 迁移必须能直接写入，否则会被外层 best-effort 吞掉、每次都失败。
        Directory.CreateDirectory(journalDir);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (File.Exists(journalPath))
        {
            foreach (var line in File.ReadLines(journalPath))
            {
                if (TryReadGateKey(line, out var key))
                {
                    seen.Add(key);
                }
            }
        }

        int migrated = 0;
        var batch = new HashSet<string>(StringComparer.Ordinal);
        var pending = new List<string>();

        foreach (var file in Directory.EnumerateFiles(sessions, "*.jsonl", SearchOption.TopDirectoryOnly))
        {
            bool isFragment = false;
            pending.Clear();

            try
            {
                foreach (var line in File.ReadLines(file))
                {
                    if (!TryReadGateKey(line, out var key))
                    {
                        continue;
                    }

                    isFragment = true;
                    if (seen.Contains(key) || !batch.Add(key))
                    {
                        continue;
                    }

                    pending.Add(line);
                }
            }
            catch (IOException)
            {
                // 当前会话的日志文件由本程序独占打开，其他会话可能正在被写 ——
                // 读不到就跳过，下次启动再迁（真碎片不会丢，会话文件本来也不是碎片）。
                continue;
            }

            if (!isFragment)
            {
                continue;
            }

            if (pending.Count > 0)
            {
                var text = string.Join("\n", pending) + "\n";
                var bytes = Encoding.UTF8.GetBytes(text);
                using var stream = new FileStream(journalPath, FileMode.Append, FileAccess.Write, FileShare.Read);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);

                // 只有真正追加了记录才算"迁移"；全为重复的碎片文件照样删除（旧格式残留），
                // 但不再计入返回的迁移数，保证返回值与"搬进去过几条"语义一致。
                migrated++;
            }

            File.Delete(file);
        }

        return migrated;
    }

    /// <summary>
    /// 从一行 jsonl 里取门禁记录的去重键 <c>ts|pid|detail</c>；不是门禁记录返回 false。
    /// </summary>
    private static bool TryReadGateKey(string line, out string key)
    {
        key = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!document.RootElement.TryGetProperty("op", out var op) ||
                op.ValueKind != JsonValueKind.String ||
                op.GetString() != MemoryCleanJournal.GateOp)
            {
                return false;
            }

            string ts = document.RootElement.TryGetProperty("ts", out var tsElement) &&
                         tsElement.ValueKind == JsonValueKind.String
                ? tsElement.GetString()!
                : string.Empty;
            long pid = document.RootElement.TryGetProperty("pid", out var pidElement) &&
                       pidElement.TryGetInt64(out long value)
                ? value
                : 0;
            string detail = document.RootElement.TryGetProperty("detail", out var detailElement) &&
                            detailElement.ValueKind == JsonValueKind.String
                ? detailElement.GetString()!
                : string.Empty;

            key = ts + "|" + pid + "|" + detail;
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// 超过 <see cref="MaxFileBytes"/> 即滚动：当前文件 → <c>.1</c>，<c>.1</c> → <c>.2</c>，
    /// <c>.2</c> → <c>.3</c>，超出份数的最旧归档被覆盖。
    /// </summary>
    private static void MaybeRotate(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists || info.Length < MaxFileBytes)
        {
            return;
        }

        var dir = Path.GetDirectoryName(path)!;
        var stem = Path.GetFileNameWithoutExtension(path);
        for (int i = MaxArchives - 1; i >= 1; i--)
        {
            var src = Path.Combine(dir, stem + "." + i);
            var dst = Path.Combine(dir, stem + "." + (i + 1));
            if (File.Exists(src))
            {
                File.Move(src, dst, overwrite: true);
            }
        }

        File.Move(path, Path.Combine(dir, stem + ".1"), overwrite: true);
    }
}
