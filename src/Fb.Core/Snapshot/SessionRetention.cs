using System.Globalization;

namespace Fb.Core;

/// <summary>
/// <c>sessions\</c> 目录的保留策略：把**已经正常关闭且足够旧**的会话文件删掉，给目录封顶。
///
/// <para>
/// <b>这个类的第一职责是"不误删"，第二职责才是省空间。</b>那个目录里混着三种东西，只有一种可以删：
/// </para>
/// <list type="number">
///   <item><b>未正常关闭的会话（stale）——绝对不能删。</b>它们是崩溃自愈的唯一凭据：程序下次启动
///     就靠这些 <c>op:"change"</c> 记录把进程属性回滚回去。删掉它们等于把"开关语义严格可逆 +
///     崩溃自愈"这个核心承诺直接抹掉。所以判定只看一件事：<b>尾部有没有 <c>session-closed</c></b>。
///     没有 → 无论多旧都保留（本机实测有过 60 天级的样本）。</item>
///   <item><b>门禁文件——本类不删。</b><see cref="MemoryCleanJournal.GateOp"/> 那些记录与快照会话
///     同目录、同命名格式、同一个 <see cref="SnapshotPaths.ComposeFilePath"/> 生成
///     （见 <c>MemoryCleanJournal.Create</c>），所以<b>任何按目录或文件名做的保留策略都会误删它们</b>。
///     更麻烦的是：本机实测 607 个门禁文件里每一个的尾部都写着 <c>session-closed</c>
///     （<c>MemoryCleanJournal.Close("gate")</c> 写的），所以"尾部 sealed"这一条<b>根本区分不出</b>
///     门禁文件。唯一可靠的判据是内容：头部记录的 <c>trigger</c> 是
///     <c>"scheduled-gate"</c>，或者尾部窗口里出现过 <c>op:"mem-clean-gate"</c>。
///     门禁碎片按它自己的聚合策略管理（那是 T4 的范围），本类一律放过。</item>
///   <item><b>已正常关闭的普通会话——可以删</b>（超过 <see cref="DefaultKeepDays"/> 天时）。它的回滚职责
///     在写下尾记录那一刻就已经解除，留下的只是历史。</item>
/// </list>
///
/// <para>
/// <b>判定顺序是有意义的，不能重排。</b>先看尾部是否 sealed（最便宜、最关键的闸门），再看修改时间
/// （纯元数据），最后才读头部判门禁（最贵）。顺序反过来的话，744 个文件每个都要先读一次头部——
/// 而这恰好是本次改造要消灭的全量 IO。
/// </para>
///
/// <para>
/// <b>天然保护。</b>正在被写的会话文件是用 <c>FileShare.Read</c>（不含 <c>Delete</c>）打开的
/// （见 <see cref="FileSnapshotJournal.OpenAppend"/>），所以 <see cref="File.Delete"/> 会抛
/// <see cref="IOException"/>。本类捕获它并计入失败，<b>绝不因为它中断整轮</b>——目录里有一个
/// 被占用的文件，不代表其余几百个也删不掉。注意这与日志不同：<c>LogWriter</c> 用的是
/// <c>FileShare.ReadWrite | FileShare.Delete</c>，日志文件删得掉，会话文件删不掉。</para>
///
/// <para>
/// <b>节流。</b>调用方（<c>recover --stale</c>，每 15 分钟一轮）不该每轮都真跑一次 prune。
/// <see cref="PruneIfDue"/> 用一个状态文件记录上次真跑时间，默认 24 小时内只跑一次。
/// 为什么用文件而不是配置项：节流是纯粹的运行期状态（"上次什么时候跑的"），
/// 放进 config.json 会引入一个用户看不懂、也不该手改的字段，还会跟 <c>MemoryCleanConfigStore</c>
/// 的"用户选项"语义混淆。状态文件写在 sessions 目录里、用非 <c>.jsonl</c> 扩展名，
/// 因此不会被 <see cref="SnapshotPaths.EnumerateSessionFiles"/> 或任何会话读者当成会话文件。
/// 读不到状态文件时按"从未跑过"处理（多跑一次无副作用——判定与时间无关，只多一次扫描）。
/// </para>
/// </summary>
public static class SessionRetention
{
    /// <summary>默认保留天数。用户裁决：7 天。</summary>
    public const int DefaultKeepDays = 7;

    /// <summary>节流默认间隔：24 小时最多真跑一轮 prune。</summary>
    public static readonly TimeSpan DefaultMinInterval = TimeSpan.FromHours(24);

    /// <summary>
    /// 门禁会话在头部 <c>trigger</c> 里写的值（见 <c>MemoryCleanJournal.RecordGateBestEffort</c>
    /// 的 <c>trigger: "scheduled-gate"</c>）。这里定义成常量是为了让保留策略有一个具名判据；
    /// 注意那份文件不属于本任务的可改范围，所以两处是同一个字面量的两个副本，
    /// 改动任意一处都必须同步另一处。
    /// </summary>
    public const string GateTrigger = "scheduled-gate";

    /// <summary>
    /// 节流状态文件名。刻意<b>不以 <c>.jsonl</c> 结尾</b>：会话枚举只认 <c>*.jsonl</c>，
    /// 这个文件因此永远不会被当成会话。
    /// </summary>
    public const string ThrottleStateFileName = ".session-prune.state";

    /// <summary>
    /// 删掉（或只是列出）满足全部条件的会话文件：
    /// ① 尾部已 sealed；② 最后修改时间早于 <c>now - keepDays</c> 天；③ 不是门禁文件。
    /// 三个条件是 AND，缺一即保留。
    /// </summary>
    /// <param name="keepDays">保留天数，默认 7。小于 1 直接拒绝——"保留 0 天"会在一轮里删光所有历史文件，属于不可逆操作，不接受隐式语义。</param>
    /// <param name="dryRun">true 时只判定不删除，<see cref="SessionRetentionResult.Planned"/> 就是"将删除"清单。</param>
    /// <param name="directory">目标目录，null 用 <see cref="SnapshotPaths.DefaultDirectory"/>。</param>
    public static SessionRetentionResult Prune(int keepDays = DefaultKeepDays, bool dryRun = false, string? directory = null)
    {
        if (keepDays < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(keepDays),
                keepDays,
                "保留天数至少 1；保留 0 天会一次删光整个目录，不接受这个隐式语义。");
        }

        var dir = string.IsNullOrWhiteSpace(directory) ? SnapshotPaths.DefaultDirectory : directory!;
        var cutoffUtc = DateTime.UtcNow.AddDays(-keepDays);

        var scanned = 0;
        var deleted = 0;
        var kept = 0;
        var failed = 0;
        var keptUnsealed = 0;
        var keptRecent = 0;
        var keptGate = 0;
        var keptUnknown = 0;
        var planned = new List<SessionPruneEntry>();
        var failures = new List<string>();

        foreach (var file in SnapshotPaths.EnumerateSessionFiles(dir))
        {
            scanned++;

            // ① 尾部 sealed 吗？只读最后 4 KB。未 sealed 一律留。
            //    注意这一条必须**按完整行**判定（半行不算，见 SessionTailProbe 的类注释）。
            var probe = SessionTailProbe.Probe(file);
            if (!probe.Readable)
            {
                keptUnknown++;
                kept++;
                continue;
            }

            if (!probe.IsClosed)
            {
                // 崩溃回滚的凭据。无论多旧都不动。
                keptUnsealed++;
                kept++;
                continue;
            }

            // ② 够旧吗？纯元数据，不读内容。
            DateTime lastWriteUtc;
            long length;
            try
            {
                var info = new FileInfo(file);
                lastWriteUtc = info.LastWriteTimeUtc;
                length = info.Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                keptUnknown++;
                kept++;
                continue;
            }

            if (lastWriteUtc >= cutoffUtc)
            {
                keptRecent++;
                kept++;
                continue;
            }

            // ③ 是门禁文件吗？只有"确证不是"才允许继续往下走；读不到头部就当门禁处理。
            //    这里刻意反过来写：把"无法判定"归到保留一侧，是本次唯一的红线。
            var headTrigger = SessionTailProbe.ReadHeadTrigger(file);
            if (headTrigger is null)
            {
                keptUnknown++;
                kept++;
                continue;
            }

            if (string.Equals(headTrigger, GateTrigger, StringComparison.Ordinal) || probe.GateMarkerSeen)
            {
                keptGate++;
                kept++;
                continue;
            }

            var entry = new SessionPruneEntry(
                FilePath: file,
                SessionId: Path.GetFileNameWithoutExtension(file),
                LastWriteUtc: lastWriteUtc,
                Length: length,
                HeadTrigger: headTrigger,
                LastOp: probe.LastOp);

            planned.Add(entry);

            if (dryRun)
            {
                continue;
            }

            try
            {
                File.Delete(file);
                deleted++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                // 被正在写的会话占用（FileShare.Read 不含 Delete）、权限不足、文件已被别人删掉……
                // 全都只是这一条失败，绝不让整轮中断。
                failed++;
                failures.Add(Path.GetFileName(file) + ": " + ex.GetType().Name + ": " + ex.Message);
            }
        }

        var result = new SessionRetentionResult
        {
            Directory = dir,
            KeepDays = keepDays,
            DryRun = dryRun,
            Throttled = false,
            CutoffUtc = cutoffUtc,
            Scanned = scanned,
            PlannedCount = planned.Count,
            Deleted = deleted,
            Kept = kept,
            Failed = failed,
            KeptUnsealed = keptUnsealed,
            KeptRecent = keptRecent,
            KeptGate = keptGate,
            KeptUnknown = keptUnknown,
            Planned = planned,
            Failures = failures,
        };

        // 低频（默认 24 小时一次）日志，与 event=startup-recovery 无关，用独立事件名。
        if (!dryRun && Log.IsEnabled(LogLevel.Info))
        {
            Log.Info("event=session-prune " + result.Summary);
        }

        return result;
    }

    /// <summary>
    /// 带节流的 prune：距上次真跑不足 <paramref name="minInterval"/> 时直接返回
    /// <see cref="SessionRetentionResult.Throttled"/> = true 的空结果，不做任何 IO 判定。
    /// <paramref name="dryRun"/> 为 true 时不读也不写节流状态——人工核对不该消耗掉今天的配额。
    /// </summary>
    public static SessionRetentionResult PruneIfDue(
        TimeSpan? minInterval = null,
        int keepDays = DefaultKeepDays,
        bool dryRun = false,
        string? directory = null)
    {
        var dir = string.IsNullOrWhiteSpace(directory) ? SnapshotPaths.DefaultDirectory : directory!;
        var interval = minInterval ?? DefaultMinInterval;

        if (dryRun)
        {
            return Prune(keepDays, dryRun: true, directory: dir);
        }

        var last = ReadLastPruneUtc(dir);
        var now = DateTime.UtcNow;
        if (last is not null && now - last.Value < interval)
        {
            return new SessionRetentionResult
            {
                Directory = dir,
                KeepDays = keepDays,
                DryRun = false,
                Throttled = true,
                CutoffUtc = now.AddDays(-keepDays),
                LastPruneUtc = last,
                Scanned = 0,
                Kept = 0,
            };
        }

        var result = Prune(keepDays, dryRun: false, directory: dir);

        // 只有真跑过才推进时间戳。被节流或目录不存在（0 个文件）时不推进——
        // 后者没有意义，前者根本走不到这里。
        if (result.Scanned > 0)
        {
            WriteLastPruneUtc(dir, now);
            result = result with { LastPruneUtc = now };
        }

        return result;
    }

    /// <summary>读节流状态里的"上次真跑时间"；没有、坏掉、读不了都返回 null（按从未跑过处理）。</summary>
    public static DateTime? ReadLastPruneUtc(string? directory = null)
    {
        var dir = string.IsNullOrWhiteSpace(directory) ? SnapshotPaths.DefaultDirectory : directory!;
        try
        {
            var path = Path.Combine(dir, ThrottleStateFileName);
            if (!File.Exists(path))
            {
                return null;
            }

            var text = File.ReadAllText(path).Trim();
            return DateTime.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                out var parsed)
                ? parsed
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// 写节流状态。失败不抛：节流的代价是"下一轮多扫一次目录"，
    /// 而把它变成异常会让保留策略的调用方（启动/计划任务）多一个失败模式，不划算。
    /// </summary>
    public static bool WriteLastPruneUtc(string? directory, DateTime utc)
    {
        var dir = string.IsNullOrWhiteSpace(directory) ? SnapshotPaths.DefaultDirectory : directory!;
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(
                Path.Combine(dir, ThrottleStateFileName),
                utc.ToString("o", CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }
}

/// <summary>
/// 保留策略的一轮结果。<see cref="Planned"/> 里的每一条都是"判定为可删"的文件：
/// dryRun 时它是"将删除"清单，真跑时它是"本轮求删"清单（与实际删除数之差由
/// <see cref="Failed"/> 解释）。
/// </summary>
public sealed record SessionRetentionResult
{
    public required string Directory { get; init; }

    public required int KeepDays { get; init; }

    public required bool DryRun { get; init; }

    /// <summary>被节流跳过（没做任何判定）时为 true，此时其余计数都是 0。</summary>
    public bool Throttled { get; init; }

    /// <summary>早于这个时刻的文件才算"够旧"。UTC。</summary>
    public DateTime CutoffUtc { get; init; }

    /// <summary>本轮看到的会话文件数（含门禁碎片）。</summary>
    public int Scanned { get; init; }

    /// <summary>判定为可删的文件数（dryRun 时即"将删除"数）。</summary>
    public int PlannedCount { get; init; }

    /// <summary>实际删除成功数。dryRun 时恒为 0。</summary>
    public int Deleted { get; init; }

    /// <summary>保留下来的文件数。</summary>
    public int Kept { get; init; }

    /// <summary>删除失败数（被占用/权限/文件已消失）。</summary>
    public int Failed { get; init; }

    /// <summary>因"未 sealed"而保留：崩溃回滚的凭据。</summary>
    public int KeptUnsealed { get; init; }

    /// <summary>因"还没到 keepDays"而保留。</summary>
    public int KeptRecent { get; init; }

    /// <summary>因"是门禁文件"而保留。</summary>
    public int KeptGate { get; init; }

    /// <summary>因"内容读不出来、无法判定"而保留（保守侧的兜底）。</summary>
    public int KeptUnknown { get; init; }

    /// <summary>本轮真跑后的时间戳（<see cref="SessionRetention.PruneIfDue"/> 写回用）。</summary>
    public DateTime? LastPruneUtc { get; init; }

    /// <summary>"将删除"清单，供人工核对。</summary>
    public IReadOnlyList<SessionPruneEntry> Planned { get; init; } = Array.Empty<SessionPruneEntry>();

    /// <summary>删除失败的原因（文件名 + 异常类型 + 消息），逐条列出，便于事后追。</summary>
    public IReadOnlyList<string> Failures { get; init; } = Array.Empty<string>();

    /// <summary>一行式摘要，直接可以进日志或报告。</summary>
    public string Summary =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"dryRun={DryRun} throttled={Throttled} scanned={Scanned} planned={PlannedCount} deleted={Deleted} " +
            $"kept={Kept} kept-unsealed={KeptUnsealed} kept-recent={KeptRecent} kept-gate={KeptGate} " +
            $"kept-unknown={KeptUnknown} failed={Failed} keepDays={KeepDays} dir=\"{Directory}\"");
}

/// <summary>一条"判定为可删"的候选，足够人工核对"它到底是什么文件"。</summary>
/// <param name="FilePath">绝对路径。</param>
/// <param name="SessionId">文件名主干（即会话 id）。</param>
/// <param name="LastWriteUtc">最后修改时间（UTC），判定"够旧"用的就是它。</param>
/// <param name="Length">字节数。门禁碎片通常 &lt;1 KB，是个好认的特征。</param>
/// <param name="HeadTrigger">头部 <c>trigger</c>；走到这一步时它一定非 null 且不等于 <c>scheduled-gate</c>。</param>
/// <param name="LastOp">尾部窗口里最后一条可解析记录的 <c>op</c>。</param>
public sealed record SessionPruneEntry(
    string FilePath,
    string SessionId,
    DateTime LastWriteUtc,
    long Length,
    string? HeadTrigger,
    string? LastOp);
