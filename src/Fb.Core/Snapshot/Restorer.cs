using System.Globalization;
using System.Text;

namespace Fb.Core;

/// <summary>Per-record rollback verdict. The <see cref="Token"/> strings are stable output text.</summary>
public enum RestoreOutcome
{
    /// <summary>The value still equalled what we wrote, so the original value was written back and read back.</summary>
    Restored = 0,

    /// <summary>Somebody else changed the value after us: we must not touch it (PLAN 4.4).</summary>
    SkippedChangedByOthers = 1,

    /// <summary>The target process no longer exists, or the pid now belongs to a different process.</summary>
    SkippedGone = 2,

    /// <summary>The field cannot be rolled back at all (working-set trim, PLAN 4.4).</summary>
    SkippedUnrecoverable = 3,

    /// <summary>The record carries no creation FILETIME, so the pid cannot be trusted as an identity.</summary>
    SkippedNoIdentity = 4,

    /// <summary>The process exists but the OS refused the operation (not fatal; reported).</summary>
    SkippedNotSupported = 5,

    /// <summary>Access was denied (usually a higher-integrity process); nothing was written.</summary>
    Failed = 6,

    /// <summary>The record itself is unusable (unknown field token, unparsable before/after).</summary>
    InvalidRecord = 7,
}

public static class RestoreOutcomeExtensions
{
    public static string Token(this RestoreOutcome outcome) => outcome switch
    {
        RestoreOutcome.Restored => "restored",
        RestoreOutcome.SkippedChangedByOthers => "skipped:changed-by-others",
        RestoreOutcome.SkippedGone => "skipped:gone",
        RestoreOutcome.SkippedUnrecoverable => "skipped:unrecoverable",
        RestoreOutcome.SkippedNoIdentity => "skipped:no-identity",
        RestoreOutcome.SkippedNotSupported => "skipped:not-supported",
        RestoreOutcome.Failed => "failed",
        RestoreOutcome.InvalidRecord => "failed:invalid-record",
        _ => "unknown",
    };

    /// <summary>
    /// True when a record may still hold a value this app wrote, i.e. when the rollback could not
    /// reach a conclusion. <see cref="RestoreOutcome.Restored"/> is by definition already put back
    /// (the restorer re-reads the field after writing it), a changed-by-others entry is no longer
    /// ours, a gone target has nothing left to put back, and an unrecoverable field never had a
    /// rollback path — none of those are residue.
    /// </summary>
    public static bool IsResidual(this RestoreOutcome outcome) =>
        outcome is RestoreOutcome.Failed or RestoreOutcome.InvalidRecord;
}

/// <summary>One rollback attempt, in the (reverse) order it was attempted.</summary>
public sealed class RestoreEntry
{
    public required SnapshotRecord Record { get; init; }

    public required RestoreOutcome Outcome { get; init; }

    public ProcessField Field { get; init; }

    public int Pid { get; init; }

    public string? Before { get; init; }

    public string? After { get; init; }

    /// <summary>Literal text stored in the journal, so `verify` can re-check it byte for byte.</summary>
    public string? ExpectedText { get; init; }

    /// <summary>Explanation, usually "current 0x20 != expected 0x80".</summary>
    public string? Detail { get; init; }

    public ProcessControlError Error { get; init; }

    public string Token => Outcome.Token();
}

/// <summary>Result of rolling back one session.</summary>
public sealed class SessionRestoreReport
{
    public required string SessionId { get; init; }

    public required string FilePath { get; init; }

    /// <summary>Rollback attempts, newest record first.</summary>
    public IReadOnlyList<RestoreEntry> Entries { get; init; } = Array.Empty<RestoreEntry>();

    /// <summary>True when a <c>session-closed</c> tail record was appended by this run.</summary>
    public bool CloseAppended { get; init; }

    /// <summary>Set when the tail record could not be appended (the rollback itself still stands).</summary>
    public string? AppendError { get; init; }

    public int Restored => Entries.Count(e => e.Outcome == RestoreOutcome.Restored);

    public int SkippedChanged => Entries.Count(e => e.Outcome == RestoreOutcome.SkippedChangedByOthers);

    public int SkippedGone => Entries.Count(e => e.Outcome == RestoreOutcome.SkippedGone);

    public int SkippedOther => Entries.Count(e =>
        e.Outcome is RestoreOutcome.SkippedUnrecoverable
            or RestoreOutcome.SkippedNoIdentity
            or RestoreOutcome.SkippedNotSupported);

    public int Failed => Entries.Count(e =>
        e.Outcome is RestoreOutcome.Failed or RestoreOutcome.InvalidRecord);

    public int Total => Entries.Count;

    /// <summary>Records that still hold a value this app wrote (should be zero after a clean rollback).</summary>
    public int Residual => Entries.Count(e => e.Outcome.IsResidual());

    public string Summary =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"session {SessionId}: records {Total}, restored {Restored}, skipped-changed {SkippedChanged}, " +
            $"skipped-gone {SkippedGone}, skipped-other {SkippedOther}, failed {Failed}, residual {Residual}");
}

/// <summary>
/// Rolls a session journal back (PLAN 4.3 / 4.4).
/// <para>
/// <b>Why the write only happens when the current value still equals <c>after</c>.</b> The journal
/// records an intent, not a fact: the process may have died before the Win32 call, the user may
/// have set the priority by hand afterwards, or the app itself may have moved the value again. If
/// the current value is still exactly the one we wrote, the change is provably "ours" and undoing
/// it is a pure restoration. If it is anything else, somebody (or a newer record in the same
/// journal) owns the current value, and overwriting it would move a process to a state nobody
/// asked for — the one outcome this feature must never produce. Therefore a mismatch is reported
/// as <c>skipped:changed-by-others</c> and left alone.
/// </para>
/// <para>
/// <b>Why reverse order, without de-duplication.</b> Each record is a differential step
/// (<c>before -&gt; after</c>). Replaying the steps backwards unwinds the chain exactly:
/// <c>(0x40-&gt;0x80)</c> then <c>(0x80-&gt;0x40)</c> is undone by first re-writing <c>0x80</c> and then
/// <c>0x40</c>, which lands on the original value <c>0x40</c>. Collapsing the two records into
/// "the last one" would restore <c>0x80</c> — a value the process never started with. Reverse
/// replay also means the <c>after</c>-match precondition stays satisfiable at every step, because
/// the step being undone is always the one that produced the current value.
/// </para>
/// <para>
/// <b>Why the identity is (pid, creationFileTime).</b> A pid is reused by the OS. Rolling back
/// "pid 4321" after 4321 has become an unrelated process would change a stranger's process — the
/// single most dangerous thing this code could do. The stored creation FILETIME is compared inside
/// the same handle window that performs the write (see
/// <see cref="IProcessControl.Restore(ProcessTarget, ProcessField, FieldValue, FieldValue)"/>), so a
/// mismatch is reported as <c>skipped:gone</c> and nothing is written.
/// </para>
/// </summary>
public sealed class Restorer
{
    private readonly IProcessControl _control;

    public Restorer(IProcessControl? control = null)
    {
        _control = control ?? ProcessControl.Default;
    }

    /// <summary>
    /// Rolls back every change record of <paramref name="session"/>, newest first, then appends the
    /// outcome records and (if the session had no tail) the <c>session-closed</c> record.
    /// </summary>
    public SessionRestoreReport Restore(SnapshotSession session, string closeReason = "recovered-on-start", bool appendJournal = true)
    {
        ArgumentNullException.ThrowIfNull(session);

        var changes = session.Changes;
        var entries = new List<RestoreEntry>(changes.Count);
        var residuals = new List<RestoreEntry>();

        // Reverse replay: the newest intent produced the current value, so it is undone first.
        for (var i = changes.Count - 1; i >= 0; i--)
        {
            var entry = RestoreOne(changes[i]);
            entries.Add(entry);
            if (entry.Outcome.IsResidual())
            {
                residuals.Add(entry);
            }
        }

        WriteResidualSummary(session.SessionId, residuals);

        var closeAppended = false;
        string? appendError = null;

        if (appendJournal)
        {
            (closeAppended, appendError) = AppendOutcomeRecords(session, entries, closeReason);
        }

        return new SessionRestoreReport
        {
            SessionId = session.SessionId,
            FilePath = session.FilePath,
            Entries = entries,
            CloseAppended = closeAppended,
            AppendError = appendError,
        };
    }

    /// <summary>
    /// 把同一会话里的残留条目聚合成每（字段、令牌、错误）一条 WARN。
    /// 旧写法逐条各写一行：2026-12-29 实机一次回滚 0.5 秒刷了 20 行
    /// （MemoryPriority / PowerThrottling 各 10 行），日志被噪声淹没；聚合后
    /// 典型只剩 1～2 行，字段、令牌、错误与涉及进程数仍然保留。逐条明细仍进会话日志。
    /// </summary>
    private static void WriteResidualSummary(string sessionId, List<RestoreEntry> residuals)
    {
        if (residuals.Count == 0)
        {
            return;
        }

        try
        {
            if (!Log.IsEnabled(LogLevel.Warn))
            {
                return;
            }

            foreach (var group in residuals
                .GroupBy(entry => (Field: entry.Field.Name(), Token: entry.Token, Error: entry.Error.Token()))
                .OrderBy(group => group.Key.Field, StringComparer.Ordinal))
            {
                var pids = group.Select(entry => entry.Pid).Distinct().ToList();
                var shown = pids.Count > 6 ? pids.Take(6).ToList() : pids;
                Log.Warn("event=snapshot-restore-residual session=" + sessionId
                    + " field=" + group.Key.Field
                    + " token=" + group.Key.Token
                    + " error=" + group.Key.Error
                    + " count=" + group.Count()
                    + " pids=" + string.Join(",", shown)
                    + (pids.Count > shown.Count ? ",+" + (pids.Count - shown.Count) + "more" : ""));
            }
        }
        catch
        {
            // Diagnostics must never change restore semantics or hide the report.
        }
    }

    /// <summary>Undoes one change record. Never throws: every failure becomes a report entry.</summary>
    private RestoreEntry RestoreOne(SnapshotRecord record)
    {
        if (!ProcessFieldValueCodec.TryParseFieldName(record.Field, out var field))
        {
            return Fail(record, RestoreOutcome.InvalidRecord, ProcessControlError.InvalidArgument,
                $"unknown field token '{record.Field}'");
        }

        var target = record.ToTarget();

        if (record.Pid is null or <= 0)
        {
            return Fail(record, field, RestoreOutcome.InvalidRecord, ProcessControlError.InvalidArgument,
                "record has no pid");
        }

        if (!target.HasIdentity)
        {
            // Without a creation FILETIME we cannot tell "the same process" from "a recycled pid",
            // and guessing is exactly what R9 forbids.
            return Fail(record, field, RestoreOutcome.SkippedNoIdentity, ProcessControlError.InvalidArgument,
                "record has no creationFileTime; pid identity cannot be verified");
        }

        if (field == ProcessField.WorkingSetTrimmed)
        {
            // Trimming is a one-way door (PLAN 4.4): the pages are gone, they cannot be written back.
            return Fail(record, field, RestoreOutcome.SkippedUnrecoverable, ProcessControlError.NotSupported,
                "working-set trim is irreversible (unrecoverable:working-set)");
        }

        if (!ProcessFieldValueCodec.TryParse(field, record.Before, out var before))
        {
            return Fail(record, field, RestoreOutcome.InvalidRecord, ProcessControlError.InvalidArgument,
                $"unparsable before '{record.Before}'");
        }

        if (!ProcessFieldValueCodec.TryParse(field, record.After, out var expected))
        {
            return Fail(record, field, RestoreOutcome.InvalidRecord, ProcessControlError.InvalidArgument,
                $"unparsable after '{record.After}'");
        }

        var result = _control.Restore(target, field, before, expected);
        if (!result.Ok)
        {
            var outcome = result.Error switch
            {
                ProcessControlError.Gone => RestoreOutcome.SkippedGone,
                ProcessControlError.ChangedByOthers => RestoreOutcome.SkippedChangedByOthers,
                ProcessControlError.NotSupported => RestoreOutcome.SkippedNotSupported,
                ProcessControlError.InvalidArgument => RestoreOutcome.InvalidRecord,
                _ => RestoreOutcome.Failed,
            };

            return new RestoreEntry
            {
                Record = record,
                Outcome = outcome,
                Field = field,
                Pid = target.Pid,
                Before = record.Before,
                After = record.After,
                ExpectedText = record.After,
                Detail = result.Detail,
                Error = result.Error,
            };
        }

        // The write is not trusted until it has been read back: a "restored" line in the report has
        // to mean the process really holds the original value again.
        var readBack = _control.Read(target, field);
        if (!readBack.Ok)
        {
            return new RestoreEntry
            {
                Record = record,
                Outcome = readBack.Error == ProcessControlError.Gone ? RestoreOutcome.SkippedGone : RestoreOutcome.Failed,
                Field = field,
                Pid = target.Pid,
                Before = record.Before,
                After = record.After,
                ExpectedText = record.After,
                Detail = "write succeeded but read-back failed: " + (readBack.Detail ?? readBack.Error.Token()),
                Error = readBack.Error,
            };
        }

        if (!readBack.Value.Equals(before))
        {
            return new RestoreEntry
            {
                Record = record,
                Outcome = RestoreOutcome.Failed,
                Field = field,
                Pid = target.Pid,
                Before = record.Before,
                After = record.After,
                ExpectedText = record.After,
                Detail = string.Create(CultureInfo.InvariantCulture,
                    $"read-back mismatch: wanted {ProcessFieldValueCodec.Format(before)} but found {ProcessFieldValueCodec.Format(readBack.Value)}"),
                Error = ProcessControlError.Unknown,
            };
        }

        return new RestoreEntry
        {
            Record = record,
            Outcome = RestoreOutcome.Restored,
            Field = field,
            Pid = target.Pid,
            Before = record.Before,
            After = record.After,
            ExpectedText = record.After,
            Detail = string.Create(CultureInfo.InvariantCulture,
                $"{field.Name()} {ProcessFieldValueCodec.Format(expected)} -> {ProcessFieldValueCodec.Format(before)}"),
            Error = ProcessControlError.None,
        };
    }

    private static RestoreEntry Fail(SnapshotRecord record, RestoreOutcome outcome, ProcessControlError error, string detail) =>
        Fail(record, ProcessField.PriorityClass, outcome, error, detail);

    private static RestoreEntry Fail(
        SnapshotRecord record,
        ProcessField field,
        RestoreOutcome outcome,
        ProcessControlError error,
        string detail) =>
        new()
        {
            Record = record,
            Outcome = outcome,
            Field = field,
            Pid = record.Pid ?? 0,
            Before = record.Before,
            After = record.After,
            ExpectedText = record.After,
            Detail = detail,
            Error = error,
        };

    /// <summary>
    /// Appends one <c>restore</c> record per attempt plus the closing record, using the same
    /// append-only + WriteThrough + Flush(flushToDisk) policy as the live writer.
    /// <para>
    /// A torn last line is terminated first: the killed writer may have left a partial JSON line
    /// behind, and appending to it would glue our record onto the garbage and lose it.
    /// </para>
    /// </summary>
    private static (bool CloseAppended, string? Error) AppendOutcomeRecords(
        SnapshotSession session,
        IReadOnlyList<RestoreEntry> entries,
        string closeReason)
    {
        var sessionId = session.SessionId;
        var filePath = session.FilePath;

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath) ?? ".");

            using var stream = FileSnapshotJournal.OpenAppend(filePath);

            if (!SnapshotReader.EndsWithNewline(filePath))
            {
                // Seal the torn line so the next record starts on a fresh line.
                var newline = Encoding.UTF8.GetBytes("\n");
                stream.Write(newline, 0, newline.Length);
                stream.Flush(flushToDisk: true);
            }

            foreach (var entry in entries)
            {
                var record = new SnapshotRecord
                {
                    TsUtc = DateTime.UtcNow,
                    Op = SnapshotOps.Restore,
                    SessionId = sessionId,
                    Pid = entry.Pid > 0 ? entry.Pid : null,
                    CreationFileTime = entry.Record.CreationFileTime,
                    CreateTimeUtc = entry.Record.CreateTimeUtc,
                    Path = entry.Record.Path,
                    Field = entry.Field.Name(),
                    Before = entry.Before,
                    After = entry.After,
                    Result = entry.Token,
                    Detail = entry.Detail,
                    App = "Fb.Core.Restorer",
                };

                var bytes = SnapshotJson.SerializeLine(record);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);
            }

            if (!session.HasCloseRecord)
            {
                // Only one tail record per file: a session that already closed normally keeps its
                // original reason, we merely appended an audit trail after it.
                var close = new SnapshotRecord
                {
                    TsUtc = DateTime.UtcNow,
                    Op = SnapshotOps.SessionClosed,
                    SessionId = sessionId,
                    Reason = string.IsNullOrWhiteSpace(closeReason) ? "recovered-on-start" : closeReason,
                    App = "Fb.Core.Restorer",
                };

                var bytes = SnapshotJson.SerializeLine(close);
                stream.Write(bytes, 0, bytes.Length);
                stream.Flush(flushToDisk: true);

                return (true, null);
            }

            return (false, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // The rollback already happened; failing to write the audit trail must not turn a
            // successful restore into a failure. It IS reported, because a session that stays
            // "stale" will be probed again on the next start.
            return (false, ex.GetType().Name + ": " + ex.Message);
        }
    }
}
