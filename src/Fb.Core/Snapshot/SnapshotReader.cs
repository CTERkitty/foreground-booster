using System.Text;
using System.Text.Json;

namespace Fb.Core;

/// <summary>
/// Tolerant parser for session journals (PLAN 4.2 / 4.3).
/// <para>
/// The journal is a file that a <b>killed</b> process may have been writing, so the reader's first
/// duty is to never throw on damage. Three independent damages are handled:
/// </para>
/// <list type="number">
///   <item><b>A torn final line.</b> If the file's last byte is not <c>\n</c>, the last line was cut
///     mid-write (the process died between <c>Write</c> and <c>FlushFileBuffers</c>). It is counted
///     in <see cref="SnapshotSession.PartialLinesDiscarded"/> and dropped — never parsed, never
///     reported as corruption.</item>
///   <item><b>An unparsable complete line.</b> Counted in
///     <see cref="SnapshotSession.MalformedLines"/> and skipped. A single bad line must not cost us
///     the rollback of the other thousand.</item>
///   <item><b>An unknown <c>op</c>.</b> Counted in <see cref="SnapshotSession.UnknownOps"/> and kept
///     in <see cref="SnapshotSession.Records"/>: a newer build may have written ops this build does
///     not act on, but they must not be mistaken for corruption.</item>
/// </list>
/// <para>
/// The file is opened with <see cref="FileShare.ReadWrite"/> | <see cref="FileShare.Delete"/>: an
/// active session is still being appended to by another process, and <c>verify</c> has to be able
/// to read it without blocking the writer (a plain read share would fail with a sharing violation
/// on a FileMode.Append writer that also holds only FileShare.Read).
/// </para>
/// </summary>
public static class SnapshotReader
{
    private static readonly UTF8Encoding Utf8Lenient = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    /// <summary>Reads one session file. Throws only on I/O errors (missing file, no access).</summary>
    public static SnapshotSession Read(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            throw new ArgumentException("file path is required", nameof(filePath));
        }

        var full = Path.GetFullPath(filePath);
        var (lines, endsWithNewline) = ReadLines(full);

        var records = new List<SnapshotRecord>(lines.Count);
        var partial = 0;
        var malformed = 0;
        var unknownOps = 0;
        var lastIndex = lines.Count - 1;

        for (var i = 0; i < lines.Count; i++)
        {
            var isLast = i == lastIndex;
            var text = lines[i].Trim();

            if (isLast && !endsWithNewline)
            {
                // Torn write: the writer never finished this line. Dropping it is the safe and
                // only honest interpretation.
                if (text.Length > 0)
                {
                    partial = 1;
                }

                break;
            }

            if (text.Length == 0)
            {
                continue;
            }

            SnapshotRecord? record;
            try
            {
                record = SnapshotJson.TryDeserializeLine(text);
            }
            catch (JsonException)
            {
                malformed++;
                continue;
            }

            if (record is null || string.IsNullOrWhiteSpace(record.Op))
            {
                malformed++;
                continue;
            }

            if (!IsKnownOp(record.Op))
            {
                unknownOps++;
            }

            records.Add(record);
        }

        var sessionId = Path.GetFileNameWithoutExtension(full);

        // The file name is authoritative (that is what --session resolves), but if the head record
        // disagrees we prefer the head value only for display purposes; the id stays the file stem.
        var open = records.FirstOrDefault(r => r.Op == SnapshotOps.SessionOpen);
        var closed = records.LastOrDefault(r => r.Op == SnapshotOps.SessionClosed);

        return new SnapshotSession
        {
            SessionId = sessionId,
            FilePath = full,
            Trigger = open?.Trigger,
            AppName = open?.App,
            OpenedAtUtc = open?.TsUtc,
            ClosedAtUtc = closed?.TsUtc,
            CloseReason = closed?.Reason,
            HasCloseRecord = closed is not null,
            Records = records,
            PartialLinesDiscarded = partial,
            MalformedLines = malformed,
            UnknownOps = unknownOps,
        };
    }

    /// <summary>Reads one file, returning null with a reason instead of throwing.</summary>
    public static SnapshotSession? TryRead(string filePath, out string? error)
    {
        try
        {
            var session = Read(filePath);
            error = null;
            return session;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    /// <summary>Reads every journal in a directory, oldest name first. Unreadable files are skipped.</summary>
    public static IReadOnlyList<SnapshotSession> ReadAll(string? directory = null)
    {
        var sessions = new List<SnapshotSession>();
        foreach (var file in SnapshotPaths.EnumerateSessionFiles(directory))
        {
            var session = TryRead(file, out _);
            if (session is not null)
            {
                sessions.Add(session);
            }
        }

        return sessions;
    }

    /// <summary>True when <paramref name="op"/> is one of the ops this build understands.</summary>
    public static bool IsKnownOp(string op) =>
        op == SnapshotOps.SessionOpen ||
        op == SnapshotOps.Change ||
        op == SnapshotOps.Skip ||
        op == SnapshotOps.Event ||
        op == SnapshotOps.Restore ||
        op == SnapshotOps.SessionClosed;

    /// <summary>
    /// Reads the raw lines plus whether the file ends with a newline. Shared with the restorer so
    /// that "did the writer finish the last record" has exactly one implementation.
    /// </summary>
    private static (List<string> Lines, bool EndsWithNewline) ReadLines(string filePath)
    {
        var lines = new List<string>();

        using var stream = new FileStream(
            filePath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 4096,
            FileOptions.SequentialScan);

        var endsWithNewline = false;
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            endsWithNewline = stream.ReadByte() == (byte)'\n';
            stream.Seek(0, SeekOrigin.Begin);
        }

        using var reader = new StreamReader(stream, Utf8Lenient, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            lines.Add(line);
        }

        return (lines, endsWithNewline);
    }

    /// <summary>
    /// True when the file's final byte is a newline, i.e. the last record was written completely.
    /// <see cref="Restorer"/> uses it to decide whether it must first terminate a torn last line
    /// before appending its own records (otherwise its JSON would be glued to the garbage).
    /// </summary>
    public static bool EndsWithNewline(string filePath)
    {
        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length == 0)
            {
                return false;
            }

            stream.Seek(-1, SeekOrigin.End);
            return stream.ReadByte() == (byte)'\n';
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Treat an unreadable tail as "not terminated" so the caller stays conservative and
            // writes a separator before appending.
            return false;
        }
    }
}
