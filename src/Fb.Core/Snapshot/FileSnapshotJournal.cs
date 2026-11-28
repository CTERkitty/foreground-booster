using System.Globalization;

namespace Fb.Core;

/// <summary>
/// Append-only jsonl implementation of <see cref="ISnapshotJournal"/> (PLAN 4.2).
/// <para>
/// <b>Durability contract.</b> Every public write returns only after the record is on the disk,
/// not merely in the OS cache, because the whole point of this file is to survive a power loss or
/// a hard kill of this very process. That is achieved with
/// <c>new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1,
/// FileOptions.WriteThrough)</c> plus an explicit <c>Flush(flushToDisk: true)</c> per record:
/// </para>
/// <list type="number">
///   <item><c>bufferSize: 1</c> keeps FileStream's own user-mode buffer effectively empty, so a
///     record never sits inside managed memory waiting for 4 KiB to accumulate.</item>
///   <item><c>FileOptions.WriteThrough</c> maps to <c>FILE_FLAG_WRITE_THROUGH</c> on the handle,
///     which makes the device layer skip the "lazy write" path for these writes instead of
///     deferring them to the lazy-writer thread.</item>
///   <item><c>Flush(flushToDisk: true)</c> is the authoritative step: FileStream calls
///     <c>FlushFileBuffers</c> on the handle, which does not return until the volume's cache has
///     handed the bytes to the device. <c>FileOptions.WriteThrough</c> alone is documented as a
///     hint that can be ignored by some devices/filesystems; <c>FlushFileBuffers</c> is the part
///     the API contract actually guarantees, which is why both are used instead of only one.
///     (A separate <c>FlushFileBuffers</c> P/Invoke would be redundant — FileStream already owns
///     the handle and issues exactly that call.)</item>
/// </list>
/// <para>
/// <b>FileShare.Read</b> is deliberate and is not the same as ReadWrite: a second process must be
/// able to read the journal while this one keeps appending (that is what makes
/// <c>Fb.Cli verify</c> and the crash-safety story useful while the app is still running), but no
/// second process may ever open it for writing and splice its own bytes into the middle of ours.
/// </para>
/// <para>
/// <b>Ordering vs. the Win32 write.</b> The caller (T3) must call <see cref="RecordChange"/>
/// <i>before</i> applying the value: on a crash the journal then claims a change that may not have
/// happened, which the restorer resolves safely (its "current == after" precondition simply fails),
/// whereas the reverse order would produce an applied change with no rollback duty recorded — an
/// unrecoverable state (PLAN 4.2).
/// </para>
/// </summary>
public sealed class FileSnapshotJournal : ISnapshotJournal
{
    private readonly object _gate = new();
    private FileStream? _stream;
    private bool _beginWritten;
    private bool _closeWritten;
    private int _recordCount;

    /// <summary>Opens (or creates) the journal for the given session id inside <paramref name="directory"/>.</summary>
    public FileSnapshotJournal(string directory, string? sessionId = null, string? appName = null)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("directory is required", nameof(directory));
        }

        SessionId = string.IsNullOrWhiteSpace(sessionId)
            ? SnapshotPaths.CreateSessionId(Environment.ProcessId)
            : sessionId!.Trim();

        Directory = directory;
        FilePath = SnapshotPaths.ComposeFilePath(directory, SessionId);
        AppName = appName ?? "Fb.Core.FileSnapshotJournal";

        System.IO.Directory.CreateDirectory(directory);
        _stream = OpenAppend(FilePath);
    }

    /// <summary>Convenience overload: a fresh session id inside <see cref="SnapshotPaths.DefaultDirectory"/>.</summary>
    public static FileSnapshotJournal CreateInDefaultDirectory(string? appName = null) =>
        new(SnapshotPaths.DefaultDirectory, null, appName);

    public string SessionId { get; }

    /// <summary>Directory holding the journal (exposed so callers can locate siblings).</summary>
    public string Directory { get; }

    public string FilePath { get; }

    /// <summary>Written into the head record's <c>app</c> member.</summary>
    public string AppName { get; set; }

    /// <summary>
    /// Optional image-path resolver used to fill the PLAN 4.1 <c>path</c> member. Kept as a delegate
    /// rather than being hard-wired, because resolving a path requires enumerating process modules
    /// (expensive) and the rollback never depends on it — only human triage does.
    /// </summary>
    public Func<int, string?>? PathLookup { get; set; }

    public bool IsClosed
    {
        get
        {
            lock (_gate)
            {
                return _closeWritten;
            }
        }
    }

    /// <summary>Records successfully appended so far (head and tail included).</summary>
    public int RecordCount
    {
        get
        {
            lock (_gate)
            {
                return _recordCount;
            }
        }
    }

    public void Begin(string trigger)
    {
        lock (_gate)
        {
            ThrowIfClosed();
            if (_beginWritten)
            {
                throw new InvalidOperationException(
                    $"Begin was already called for session '{SessionId}' (journal is append-once).");
            }

            var record = new SnapshotRecord
            {
                TsUtc = DateTime.UtcNow,
                Op = SnapshotOps.SessionOpen,
                Schema = SchemaTag,
                Version = SchemaVersion,
                SessionId = SessionId,
                App = AppName,
                Machine = SafeMachineName(),
                Trigger = string.IsNullOrWhiteSpace(trigger) ? "unspecified" : trigger,
                Pid = Environment.ProcessId,
                Path = FilePath,
            };

            Append(record);
            _beginWritten = true;
        }
    }

    public void RecordChange(ProcessTarget target, ProcessField field, string before, string after, string? context = null)
    {
        if (target.Pid <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(target), target.Pid, "a change record needs a positive pid");
        }

        // A before/after slot is what makes the record a rollback duty. A null before would read
        // back as "unknown original value" and silently disable the rollback, so it is rejected
        // here instead of producing an unusable journal line.
        if (string.IsNullOrWhiteSpace(before))
        {
            throw new ArgumentException(
                $"before value for {field.Name()} of {target} must be a non-empty invariant string",
                nameof(before));
        }

        if (string.IsNullOrWhiteSpace(after))
        {
            throw new ArgumentException(
                $"after value for {field.Name()} of {target} must be a non-empty invariant string",
                nameof(after));
        }

        var record = new SnapshotRecord
        {
            TsUtc = DateTime.UtcNow,
            Op = SnapshotOps.Change,
            SessionId = SessionId,
            Pid = target.Pid,
            CreationFileTime = target.HasIdentity ? target.CreationFileTime : null,
            CreateTimeUtc = target.HasIdentity ? FromFileTimeUtc(target.CreationFileTime) : null,
            Path = TryLookupPath(target.Pid),
            Field = field.Name(),
            Before = before,
            After = after,
            Context = context,
        };

        lock (_gate)
        {
            ThrowIfClosed();
            ThrowIfNotBegun(nameof(RecordChange));
            Append(record);
        }
    }

    public void RecordSkip(ProcessTarget target, ProcessField field, string reason)
    {
        var record = new SnapshotRecord
        {
            TsUtc = DateTime.UtcNow,
            Op = SnapshotOps.Skip,
            SessionId = SessionId,
            Pid = target.Pid > 0 ? target.Pid : null,
            CreationFileTime = target.HasIdentity ? target.CreationFileTime : null,
            CreateTimeUtc = target.HasIdentity ? FromFileTimeUtc(target.CreationFileTime) : null,
            Path = target.Pid > 0 ? TryLookupPath(target.Pid) : null,
            Field = field.Name(),
            Reason = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason,
        };

        lock (_gate)
        {
            ThrowIfClosed();
            ThrowIfNotBegun(nameof(RecordSkip));
            Append(record);
        }
    }

    public void RecordEvent(string kind, string reason)
    {
        var record = new SnapshotRecord
        {
            TsUtc = DateTime.UtcNow,
            Op = SnapshotOps.Event,
            SessionId = SessionId,
            Kind = string.IsNullOrWhiteSpace(kind) ? "unspecified" : kind,
            Reason = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason,
            Pid = Environment.ProcessId,
        };

        lock (_gate)
        {
            ThrowIfClosed();
            ThrowIfNotBegun(nameof(RecordEvent));
            Append(record);
        }
    }

    /// <summary>
    /// Writes the tail record and closes the file. Idempotent: a second call is a no-op, and a
    /// <see cref="Close"/> followed by <see cref="Dispose"/> does not append a second tail.
    /// </summary>
    public void Close(string reason)
    {
        lock (_gate)
        {
            if (_closeWritten)
            {
                return;
            }

            var record = new SnapshotRecord
            {
                TsUtc = DateTime.UtcNow,
                Op = SnapshotOps.SessionClosed,
                SessionId = SessionId,
                Reason = string.IsNullOrWhiteSpace(reason) ? "unspecified" : reason,
                Pid = Environment.ProcessId,
            };

            // The tail record is what tells StartupRecovery "nothing to do". If the journal was
            // somehow never begun we still close it, because an un-closed empty file would be
            // treated as stale forever.
            Append(record);
            _closeWritten = true;
            _stream?.Dispose();
            _stream = null;
        }
    }

    /// <summary>
    /// Closes the handle <b>without</b> writing the tail record. This is the crash path: the file
    /// stays "stale" on purpose so the next start rolls it back (PLAN 4.3). Prefer
    /// <see cref="Close"/> for an orderly shutdown.
    /// </summary>
    public void Dispose()
    {
        lock (_gate)
        {
            _stream?.Dispose();
            _stream = null;
            // Not marked closed: Dispose without Close is exactly the "abnormal termination"
            // signature that StartupRecovery looks for.
        }
    }

    public const string SchemaTag = "fb.session/1";

    public const int SchemaVersion = 1;

    /// <summary>
    /// Opens the journal file in the PLAN-prescribed append mode. Exposed so <see cref="Restorer"/>
    /// can append its own outcome records with the identical durability settings instead of
    /// duplicating (and drifting from) this policy.
    /// </summary>
    public static FileStream OpenAppend(string filePath) =>
        new(filePath, FileMode.Append, FileAccess.Write, FileShare.Read, bufferSize: 1, FileOptions.WriteThrough);

    /// <summary>
    /// Appends one already-serialised record and forces it to disk. Must be called under the lock.
    /// </summary>
    private void Append(SnapshotRecord record)
    {
        var stream = _stream ?? throw new ObjectDisposedException(nameof(FileSnapshotJournal));
        var bytes = SnapshotJson.SerializeLine(record);
        stream.Write(bytes, 0, bytes.Length);
        // flushToDisk: true -> FlushFileBuffers. Returning before this completes would defeat the
        // entire purpose of the journal.
        stream.Flush(flushToDisk: true);
        _recordCount++;
    }

    private void ThrowIfClosed()
    {
        if (_closeWritten)
        {
            throw new InvalidOperationException(
                $"session '{SessionId}' is already closed; the journal accepts no further records.");
        }
    }

    private void ThrowIfNotBegun(string operation)
    {
        if (!_beginWritten)
        {
            throw new InvalidOperationException(
                $"{operation} requires Begin(trigger) to be called first (head record is mandatory).");
        }
    }

    private string? TryLookupPath(int pid)
    {
        var lookup = PathLookup;
        if (lookup is null || pid <= 0)
        {
            return null;
        }

        try
        {
            var path = lookup(pid);
            return string.IsNullOrWhiteSpace(path) ? null : path;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or NotSupportedException)
        {
            // Path lookup is advisory only; never let it break the durability path.
            return null;
        }
    }

    private static DateTime FromFileTimeUtc(long fileTime) => DateTime.FromFileTimeUtc(fileTime);

    private static string SafeMachineName()
    {
        try
        {
            return Environment.MachineName;
        }
        catch (InvalidOperationException)
        {
            return "unknown";
        }
    }

    /// <summary>Formats a session id for logs without leaking the full random suffix.</summary>
    public override string ToString() =>
        string.Create(CultureInfo.InvariantCulture, $"journal({SessionId}) records={RecordCount} closed={IsClosed}");
}
