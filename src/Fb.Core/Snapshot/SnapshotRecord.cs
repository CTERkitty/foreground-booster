using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fb.Core;

/// <summary>
/// The <c>op</c> values of a session journal line (PLAN 4.2). Stable strings: they are the
/// contract between the writer (T3/T4) and the reader (verify / recover), and they are grepped
/// by the acceptance scripts, so they must never be localised.
/// </summary>
public static class SnapshotOps
{
    /// <summary>Head record. Exactly one per file, always first.</summary>
    public const string SessionOpen = "session-open";

    /// <summary>An intent to change one field: carries before/after and therefore a rollback duty.</summary>
    public const string Change = "change";

    /// <summary>Evaluated but deliberately not touched (whitelist, access-denied, flapping, ...).</summary>
    public const string Skip = "skip";

    /// <summary>Free-form event ("flapping", "policy-changed", "coexistence-mode-on", ...).</summary>
    public const string Event = "event";

    /// <summary>T4 only: the outcome of one rollback attempt, appended by <see cref="Restorer"/>.</summary>
    public const string Restore = "restore";

    /// <summary>Tail record. Its absence means "this session did not end normally" (PLAN 4.3).</summary>
    public const string SessionClosed = "session-closed";
}

/// <summary>
/// One jsonl line. A single shape covers every <c>op</c> so the reader never has to guess the
/// schema of a line it has not seen before; unused members stay null and are omitted on write.
/// Property names follow PLAN 4.1 exactly (<c>ts</c>, <c>op</c>, <c>field</c>, <c>pid</c>,
/// <c>createTimeUtc</c>, <c>path</c>, <c>before</c>, <c>after</c>).
/// </summary>
public sealed class SnapshotRecord
{
    /// <summary>UTC timestamp; serialised as ISO-8601 with a trailing Z (PLAN 4.1 example).</summary>
    [JsonPropertyName("ts")]
    public DateTime TsUtc { get; init; }

    [JsonPropertyName("op")]
    public string Op { get; init; } = string.Empty;

    /// <summary>Schema tag, only on the head record ("fb.session/1").</summary>
    [JsonPropertyName("schema")]
    public string? Schema { get; init; }

    /// <summary>Format version of this file, only on the head record.</summary>
    [JsonPropertyName("version")]
    public int? Version { get; init; }

    [JsonPropertyName("sessionId")]
    public string? SessionId { get; init; }

    /// <summary>Which executable wrote the file ("Fb.App", "Fb.Cli"), for triage.</summary>
    [JsonPropertyName("app")]
    public string? App { get; init; }

    [JsonPropertyName("machine")]
    public string? Machine { get; init; }

    /// <summary>How the session started ("user-enabled", "startup-recovery", ...).</summary>
    [JsonPropertyName("trigger")]
    public string? Trigger { get; init; }

    [JsonPropertyName("pid")]
    public int? Pid { get; init; }

    /// <summary>UTC creation time of the target process (human readable companion of creationFileTime).</summary>
    [JsonPropertyName("createTimeUtc")]
    public DateTime? CreateTimeUtc { get; init; }

    /// <summary>
    /// Raw kernel creation FILETIME (100-ns ticks since 1601). This is the identity key: a
    /// rollback must refuse a pid whose creation time no longer matches (PLAN 4.1 / R9).
    /// </summary>
    [JsonPropertyName("creationFileTime")]
    public long? CreationFileTime { get; init; }

    [JsonPropertyName("path")]
    public string? Path { get; init; }

    /// <summary>PLAN 4.1 field name, e.g. "PriorityClass" (see <see cref="ProcessFields.Name"/>).</summary>
    [JsonPropertyName("field")]
    public string? Field { get; init; }

    /// <summary>Original value, invariant text form (see <see cref="ProcessFieldValueCodec"/>).</summary>
    [JsonPropertyName("before")]
    public string? Before { get; init; }

    /// <summary>Value this app wrote. The rollback only fires while the current value still equals it.</summary>
    [JsonPropertyName("after")]
    public string? After { get; init; }

    /// <summary>Human readable context ("foreground: chrome.exe"), never used for decisions.</summary>
    [JsonPropertyName("context")]
    public string? Context { get; init; }

    /// <summary>Event kind for <c>op:"event"</c>.</summary>
    [JsonPropertyName("kind")]
    public string? Kind { get; init; }

    /// <summary>Reason token for <c>op:"skip"</c> / <c>op:"session-closed"</c>.</summary>
    [JsonPropertyName("reason")]
    public string? Reason { get; init; }

    /// <summary>Outcome token of a rollback attempt (restored / changed-by-others / gone / failed:...).</summary>
    [JsonPropertyName("result")]
    public string? Result { get; init; }

    /// <summary>Extra explanation, e.g. "current 0x20 != expected 0x80".</summary>
    [JsonPropertyName("detail")]
    public string? Detail { get; init; }

    public ProcessTarget ToTarget() => new(Pid ?? 0, CreationFileTime ?? 0);
}

/// <summary>
/// Serialiser settings for the journal. One line per record, no indentation (jsonl), relaxed
/// escaping so Chinese paths stay readable, null members omitted.
/// </summary>
public static class SnapshotJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = false,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JsonDefaults.Encoder,
        };
        return options;
    }

    /// <summary>
    /// One record -> the exact bytes to append. The trailing <c>\n</c> is part of the framing
    /// contract: <see cref="SnapshotReader"/> treats a final line without it as a torn write.
    /// </summary>
    internal static byte[] SerializeLine(SnapshotRecord record)
    {
        var json = JsonSerializer.Serialize(record, Options);
        return Encoding.UTF8.GetBytes(json + "\n");
    }

    internal static SnapshotRecord? TryDeserializeLine(string text) =>
        JsonSerializer.Deserialize<SnapshotRecord>(text, Options);
}

/// <summary>
/// A parsed session journal. Produced by <see cref="SnapshotReader"/>; read-only afterwards.
/// </summary>
public sealed class SnapshotSession
{
    public required string SessionId { get; init; }

    public required string FilePath { get; init; }

    public string? Trigger { get; init; }

    public string? AppName { get; init; }

    /// <summary>Reason of the last <c>session-closed</c> record, if any.</summary>
    public string? CloseReason { get; init; }

    public DateTime? OpenedAtUtc { get; init; }

    public DateTime? ClosedAtUtc { get; init; }

    /// <summary>False means the session did not end normally and is a self-heal candidate (PLAN 4.3).</summary>
    public bool HasCloseRecord { get; init; }

    public IReadOnlyList<SnapshotRecord> Records { get; init; } = Array.Empty<SnapshotRecord>();

    /// <summary>Trailing bytes discarded because the file ends without a newline (killed mid-write).</summary>
    public int PartialLinesDiscarded { get; init; }

    /// <summary>Complete lines that were not valid JSON; ignored rather than fatal.</summary>
    public int MalformedLines { get; init; }

    /// <summary>Records whose <c>op</c> this build does not know (forward compatibility).</summary>
    public int UnknownOps { get; init; }

    /// <summary>Change records in file order (oldest first).</summary>
    public IReadOnlyList<SnapshotRecord> Changes =>
        Records.Where(r => string.Equals(r.Op, SnapshotOps.Change, StringComparison.Ordinal)).ToList();

    /// <summary>True when the session has rollback work and never recorded a clean close.</summary>
    public bool IsStale =>
        !HasCloseRecord &&
        Records.Any(r => string.Equals(r.Op, SnapshotOps.Change, StringComparison.Ordinal));

    public string FileName => System.IO.Path.GetFileName(FilePath);
}
