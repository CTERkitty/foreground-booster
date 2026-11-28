using System.Diagnostics;

namespace Fb.Core;

/// <summary>What a session journal looks like from the outside, before it is touched.</summary>
public enum SessionState
{
    /// <summary>File exists but holds no records (the writer died right after creating it).</summary>
    Empty = 0,

    /// <summary>Has a <c>session-closed</c> tail record: nothing to do.</summary>
    Closed = 1,

    /// <summary>No tail record and at least one change record: a self-heal candidate (PLAN 4.3).</summary>
    Stale = 2,

    /// <summary>No tail record, but its owner looks alive right now: probably a running session.</summary>
    StaleButLive = 3,

    /// <summary>No tail record and no change records: nothing to roll back, only a missing tail.</summary>
    StaleNoChanges = 4,

    /// <summary>Could not be read at all (I/O or access error).</summary>
    Unreadable = 5,
}

/// <summary>One entry of the startup scan.</summary>
public sealed class StaleSessionCandidate
{
    public required string SessionId { get; init; }

    public required string FilePath { get; init; }

    public required SessionState State { get; init; }

    public string? Reason { get; init; }

    /// <summary>Number of change records that a rollback would visit.</summary>
    public int ChangeCount { get; init; }

    public DateTime? OpenedAtUtc { get; init; }

    public DateTime? ClosedAtUtc { get; init; }

    public bool NeedsRollback => State == SessionState.Stale;
}

/// <summary>Aggregate of one startup sweep.</summary>
public sealed class StartupRecoveryResult
{
    public IReadOnlyList<StaleSessionCandidate> Candidates { get; init; } = Array.Empty<StaleSessionCandidate>();

    public IReadOnlyList<SessionRestoreReport> Reports { get; init; } = Array.Empty<SessionRestoreReport>();

    /// <summary>Session ids skipped because their owner process still looks alive (and --force was absent).</summary>
    public IReadOnlyList<string> SkippedLive { get; init; } = Array.Empty<string>();

    /// <summary>Unreadable journals, reported but never fatal.</summary>
    public IReadOnlyList<string> Unreadable { get; init; } = Array.Empty<string>();

    /// <summary>Journal files the scan saw (closed ones included).</summary>
    public int FilesSeen { get; init; }

    /// <summary>
    /// Files dropped by the tail probe without being parsed at all: they already carry a
    /// <c>session-closed</c> tail and the caller did not ask for closed sessions. This is the
    /// number that makes the sweep cheap — it should dominate <see cref="ParsedFiles"/>.
    /// </summary>
    public int ClosedSkipped { get; init; }

    /// <summary>Files that had to be read in full (everything not closed-skipped).</summary>
    public int ParsedFiles { get; init; }

    /// <summary>Wall-clock milliseconds the scan itself took.</summary>
    public long ElapsedMs { get; init; }

    public int StaleCount => Candidates.Count(c => c.State == SessionState.Stale);

    public int RestoredTotal => Reports.Sum(r => r.Restored);

    public int SkippedChangedTotal => Reports.Sum(r => r.SkippedChanged);

    public int SkippedGoneTotal => Reports.Sum(r => r.SkippedGone);

    public int FailedTotal => Reports.Sum(r => r.Failed);
}

/// <summary>
/// Startup self-heal (PLAN 4.3): find every session that never reached its closing record and roll
/// it back.
/// <para>
/// <b>Why several sessions, not just the newest.</b> A single machine can accumulate stale
/// journals: the user may have killed the app twice in a row, or the recovery itself may have been
/// interrupted (it is best-effort by design — the crash hooks are not allowed to hang shutdown).
/// Each stale journal still pins a process at a value this app wrote, so all of them are visited,
/// oldest file name first.
/// </para>
/// <para>
/// <b>Why a "still alive" session is skipped.</b> A journal with no tail record is not proof of a
/// crash: the app may simply be running right now. Rolling back a live session would fight the app
/// that is about to write the next record. The heuristic is deliberately crude and deliberately
/// conservative — the pid from the file name must still exist <i>and</i> the file must have been
/// touched recently. False "live" only postpones a rollback to the next sweep (the journal stays
/// stale); a false "dead" would be a real intervention, so the test errs towards waiting.
/// Running a sweep with <c>--force</c> bypasses the heuristic for a known-dead owner.
/// </para>
/// </summary>
public static class StartupRecovery
{
    /// <summary>How recently a stale journal must have been written for its owner to count as alive.</summary>
    public static readonly TimeSpan LiveWindow = TimeSpan.FromMinutes(2);

    /// <summary>Inspects every journal without writing anything.</summary>
    /// <para>
    /// <b>两阶段扫描（T2）。</b>先只读每个文件的尾部约 4 KB 做浅判
    /// （<see cref="SessionTailProbe.IsClosed"/>）：已经写下 <c>session-closed</c> 的会话直接跳过，
    /// <b>不整文件解析</b>。只有未关闭的才交给 <see cref="SnapshotReader.TryRead"/> 全解析。
    /// 本机实测该目录 744 个文件 / 35 MB，其中 741 个已关闭，而改造前每一个都要被整读一遍——
    /// 这就是 <c>recover --stale</c> 中位 9.3 秒的全部来源。
    /// </para>
    /// <para>
    /// <b>语义不变。</b><paramref name="includeClosed"/> 为 true 时不做浅判跳过（调用方要看 closed
    /// 候选，浅判能给的只有一个布尔值，凑不出候选条目），走的是与改造前逐字相同的路径。
    /// 文件读不出来时也不跳过：整读会失败并把该文件报进
    /// <see cref="StartupRecoveryResult.Unreadable"/>，与改造前的行为保持一致。
    /// </para>
    /// </summary>
    public static StartupRecoveryResult Scan(string? directory = null, bool includeClosed = false)
    {
        var candidates = new List<StaleSessionCandidate>();
        var unreadable = new List<string>();
        var filesSeen = 0;
        var closedSkipped = 0;
        var parsed = 0;
        var stopwatch = Stopwatch.StartNew();

        foreach (var file in SnapshotPaths.EnumerateSessionFiles(directory))
        {
            filesSeen++;

            if (!includeClosed)
            {
                // 浅判：只读尾部 ~4 KB，不解析整份文件。
                // 读不出来（Readable=false）时刻意**不**在这里下结论，留给下面的整读分支去报
                // unreadable —— 浅判只负责回答"已经关干净了吗"这一个问题。
                var probe = SessionTailProbe.Probe(file);
                if (probe.Readable && probe.IsClosed)
                {
                    closedSkipped++;
                    continue;
                }
            }

            parsed++;
            var session = SnapshotReader.TryRead(file, out var error);
            if (session is null)
            {
                unreadable.Add($"{Path.GetFileName(file)}: {error}");
                candidates.Add(new StaleSessionCandidate
                {
                    SessionId = Path.GetFileNameWithoutExtension(file),
                    FilePath = file,
                    State = SessionState.Unreadable,
                    Reason = error,
                });
                continue;
            }

            var state = Classify(session);
            if (state == SessionState.Closed && !includeClosed)
            {
                continue;
            }

            candidates.Add(new StaleSessionCandidate
            {
                SessionId = session.SessionId,
                FilePath = session.FilePath,
                State = state,
                Reason = DescribeState(state, session),
                ChangeCount = session.Changes.Count,
                OpenedAtUtc = session.OpenedAtUtc,
                ClosedAtUtc = session.ClosedAtUtc,
            });
        }

        stopwatch.Stop();

        var result = new StartupRecoveryResult
        {
            Candidates = candidates,
            Unreadable = unreadable,
            FilesSeen = filesSeen,
            ClosedSkipped = closedSkipped,
            ParsedFiles = parsed,
            ElapsedMs = stopwatch.ElapsedMilliseconds,
        };

        // 低频统计：每轮扫描一行。刻意用独立的 event 名（不复用 event=startup-recovery，
        // 那一行的文本被 package.ps1 -Target SelfTest 断言）。级别用 Info：
        // 默认 Warn 下不写盘，排查扫描性能时用 FB_LOG_LEVEL=info 打开即可。
        if (Log.IsEnabled(LogLevel.Info))
        {
            Log.Info(
                "event=recover-scan files=" + result.FilesSeen +
                " closed-skipped=" + result.ClosedSkipped +
                " parsed=" + result.ParsedFiles +
                " elapsedMs=" + result.ElapsedMs);
        }

        return result;
    }

    /// <summary>
    /// Rolls back every stale session. Never throws for a single bad journal: a failure is reported
    /// in that session's own report so the remaining sessions still get their chance.
    /// </summary>
    public static StartupRecoveryResult RecoverAll(
        string? directory = null,
        bool force = false,
        string closeReason = "recovered-on-start")
    {
        var scan = Scan(directory, includeClosed: false);
        var reports = new List<SessionRestoreReport>();
        var skippedLive = new List<string>();

        foreach (var candidate in scan.Candidates)
        {
            switch (candidate.State)
            {
                case SessionState.Stale:
                    if (!force && LooksLive(candidate))
                    {
                        skippedLive.Add(candidate.SessionId);
                        continue;
                    }

                    var session = SnapshotReader.TryRead(candidate.FilePath, out _);
                    if (session is null)
                    {
                        continue;
                    }

                    reports.Add(new Restorer().Restore(session, closeReason));
                    break;

                case SessionState.StaleButLive:
                    if (!force)
                    {
                        skippedLive.Add(candidate.SessionId);
                        continue;
                    }

                    var forced = SnapshotReader.TryRead(candidate.FilePath, out _);
                    if (forced is not null)
                    {
                        reports.Add(new Restorer().Restore(forced, closeReason));
                    }

                    break;

                case SessionState.StaleNoChanges:
                    // Nothing to undo; seal it so it stops showing up as stale on every sweep.
                    SealEmptySession(candidate.FilePath, closeReason);
                    break;
            }
        }

        return new StartupRecoveryResult
        {
            Candidates = scan.Candidates,
            Reports = reports,
            SkippedLive = skippedLive,
            Unreadable = scan.Unreadable,
            FilesSeen = scan.FilesSeen,
            ClosedSkipped = scan.ClosedSkipped,
            ParsedFiles = scan.ParsedFiles,
            ElapsedMs = scan.ElapsedMs,
        };
    }

    /// <summary>
    /// Rolls back one named session (what <c>Fb.Cli recover --session &lt;id&gt;</c> calls). Returns
    /// null and a message when the session cannot be resolved or read.
    /// </summary>
    public static SessionRestoreReport? RecoverSession(
        string sessionArg,
        string? directory,
        string closeReason,
        out string? error)
    {
        if (!SnapshotPaths.TryResolveSessionFile(sessionArg, directory, out var filePath, out error))
        {
            return null;
        }

        var session = SnapshotReader.TryRead(filePath, out var readError);
        if (session is null)
        {
            error = readError;
            return null;
        }

        error = null;
        return new Restorer().Restore(session, closeReason);
    }

    /// <summary>Classification without touching the file's contents beyond what <paramref name="session"/> holds.</summary>
    public static SessionState Classify(SnapshotSession session)
    {
        if (session.HasCloseRecord)
        {
            return SessionState.Closed;
        }

        if (session.Records.Count == 0)
        {
            return SessionState.Empty;
        }

        if (session.Changes.Count == 0)
        {
            return SessionState.StaleNoChanges;
        }

        return LooksLive(session) ? SessionState.StaleButLive : SessionState.Stale;
    }

    /// <summary>
    /// Conservative "is the owner still running" probe. See the class remarks for why both the pid
    /// and the file's recent write time have to agree.
    /// </summary>
    public static bool LooksLive(SnapshotSession session) =>
        LooksLive(session.SessionId, session.FilePath);

    public static bool LooksLive(StaleSessionCandidate candidate) =>
        LooksLive(candidate.SessionId, candidate.FilePath);

    private static bool LooksLive(string sessionId, string filePath)
    {
        var pid = SnapshotPaths.ParsePid(sessionId);
        if (pid <= 0)
        {
            return false;
        }

        if (!IsProcessAlive(pid))
        {
            return false;
        }

        try
        {
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(filePath);
            return age >= TimeSpan.Zero && age < LiveWindow;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // ArgumentException: no such pid. Win32Exception: not queryable -> treat as gone; the
            // rollback will independently verify the identity before touching anything.
            return false;
        }
    }

    private static string DescribeState(SessionState state, SnapshotSession session) => state switch
    {
        SessionState.Closed => "closed:" + (session.CloseReason ?? "unspecified"),
        SessionState.Empty => "file exists but holds no records",
        SessionState.Stale => "no session-closed record; " + session.Changes.Count + " change(s) to roll back",
        SessionState.StaleButLive => "no session-closed record but the owner still looks alive",
        SessionState.StaleNoChanges => "no session-closed record and nothing to roll back",
        _ => "unreadable",
    };

    /// <summary>
    /// Appends a closing record to a stale journal that has nothing to roll back. Without this the
    /// file would be re-examined on every single sweep forever.
    /// </summary>
    private static void SealEmptySession(string filePath, string reason)
    {
        try
        {
            using var stream = FileSnapshotJournal.OpenAppend(filePath);
            if (!SnapshotReader.EndsWithNewline(filePath))
            {
                var newline = System.Text.Encoding.UTF8.GetBytes("\n");
                stream.Write(newline, 0, newline.Length);
                stream.Flush(flushToDisk: true);
            }

            var record = new SnapshotRecord
            {
                TsUtc = DateTime.UtcNow,
                Op = SnapshotOps.SessionClosed,
                SessionId = Path.GetFileNameWithoutExtension(filePath),
                Reason = reason,
                App = "Fb.Core.StartupRecovery",
            };

            var bytes = SnapshotJson.SerializeLine(record);
            stream.Write(bytes, 0, bytes.Length);
            stream.Flush(flushToDisk: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            // Best effort: sealing is cosmetic, it must never break startup.
        }
    }
}
