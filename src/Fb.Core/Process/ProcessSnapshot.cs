using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fb.Core;

/// <summary>
/// Coarse security class of a process. The order matters for the policy engine:
/// only <see cref="Normal"/> processes may ever be modified (PLAN 3.4 / 3.5).
/// </summary>
public enum ProcessClassification
{
    /// <summary>Ordinary user process: the only class the app is allowed to touch.</summary>
    Normal = 0,

    /// <summary>System / audio / compositor / Defender / driver layer: never modified.</summary>
    Whitelist = 1,

    /// <summary>Anti-cheat or DRM protected: never modified (ban or BSOD risk).</summary>
    Anticheat = 2,

    /// <summary>Session 0, IsProcessCritical, or a core System32 component: never touched.</summary>
    System = 3,
}

/// <summary>
/// EcoQoS (power throttling) state of a process as reported by
/// GetProcessInformation(ProcessPowerThrottling).
/// <para>
/// For a normal process: <c>stateMask</c> has the EXECUTION_SPEED bit clear (0) and
/// <c>executionSpeed</c> is 0. A throttled process reports <c>executionSpeed = 1</c>
/// (low) and <c>stateMask</c> with bit 0 set.
/// </para>
/// </summary>
public sealed class PowerThrottlingState
{
    /// <summary>Bits the process is currently throttled on (bit 0 = EXECUTION_SPEED).</summary>
    [JsonPropertyName("stateMask")]
    public uint StateMask { get; init; }

    /// <summary>Execution speed hint: 0 = full speed, 1 = low speed (EcoQoS).</summary>
    [JsonPropertyName("executionSpeed")]
    public uint ExecutionSpeed { get; init; }

    /// <summary>
    /// ControlMask as reported by the kernel. Not part of the PLAN 4.1 contract; carried
    /// for auditing so a restore can reproduce the exact ControlMask that was observed.
    /// </summary>
    [JsonPropertyName("controlMask")]
    public uint ControlMask { get; init; }

    [JsonIgnore]
    public bool ExecutionSpeedThrottled =>
        (StateMask & NativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED) != 0;

    public override string ToString() =>
        $"stateMask=0x{StateMask:X} executionSpeed={ExecutionSpeed} controlMask=0x{ControlMask:X}";
}

/// <summary>
/// Per-process snapshot record. Field names follow PLAN 4.1 so T4 can serialise one record
/// per changed field straight into the session jsonl:
/// <c>pid, createTimeUtc, path, sessionId, priorityClass, powerThrottling{stateMask,
/// executionSpeed}, memoryPriority, ioPriority</c>.
/// <para>
/// <c>createTimeUtc</c> (and the raw <c>creationFileTime</c>) is the PID-reuse
/// discriminator: a rollback must only touch a process whose creation time still matches
/// the recorded one (PLAN 4.1 / R9).
/// </para>
/// <para>
/// Any value that could not be read is null AND a matching token is appended to
/// <see cref="ReadErrors"/> (for example <c>priority-class:access-denied</c>), so a null
/// never means "the value was zero" and never crashes a serialiser.
/// </para>
/// </summary>
public sealed class ProcessSnapshot
{
    [JsonPropertyName("pid")]
    public int Pid { get; init; }

    /// <summary>Parent pid from Toolhelp32. Not an identity: the parent may already be gone.</summary>
    [JsonPropertyName("parentPid")]
    public int ParentPid { get; init; }

    /// <summary>Executable name without directory, as reported by Toolhelp32 (e.g. "dwm").</summary>
    [JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    /// <summary>Full image path, or null when the process is protected/exited (see ReadErrors).</summary>
    [JsonPropertyName("path")]
    public string? Path { get; init; }

    /// <summary>Terminal-services session id; 0 means the services session (never modified).</summary>
    [JsonPropertyName("sessionId")]
    public int SessionId { get; init; }

    /// <summary>Creation time, UTC, at 100-ns resolution (exactly the kernel FILETIME).</summary>
    [JsonPropertyName("createTimeUtc")]
    public DateTime CreateTimeUtc { get; init; }

    /// <summary>Raw 100-ns FILETIME ticks since 1601-01-01 UTC: exact identity value.</summary>
    [JsonPropertyName("creationFileTime")]
    public long CreationFileTime { get; init; }

    /// <summary>GetPriorityClass value (e.g. 32 NORMAL, 128 HIGH, 64 IDLE, 16384 BELOW_NORMAL).</summary>
    [JsonPropertyName("priorityClass")]
    public uint PriorityClass { get; init; }

    /// <summary>Readable name of <see cref="PriorityClass"/> ("Idle", "BelowNormal", ...).</summary>
    [JsonPropertyName("priorityClassName")]
    public string PriorityClassName { get; init; } = string.Empty;

    [JsonPropertyName("powerThrottling")]
    public PowerThrottlingState? PowerThrottling { get; init; }

    /// <summary>MEMORY_PRIORITY_* (1 = VERY_LOW ... 5 = NORMAL); null when unreadable.</summary>
    [JsonPropertyName("memoryPriority")]
    public uint? MemoryPriority { get; init; }

    /// <summary>IO_PRIORITY_HINT of the main thread (0..4); null when unreadable/unsupported.</summary>
    [JsonPropertyName("ioPriority")]
    public uint? IoPriority { get; init; }

    [JsonPropertyName("handleCount")]
    public uint? HandleCount { get; init; }

    /// <summary>IsProcessCritical result; true means the kernel forbids terminating it.</summary>
    [JsonPropertyName("isCritical")]
    public bool? IsCritical { get; init; }

    /// <summary>Filled by <see cref="ProcessClassifier"/>.</summary>
    [JsonPropertyName("classification")]
    public ProcessClassification Classification { get; set; }

    /// <summary>Human readable reasons, e.g. "session0", "name:audiodg", "ancestor:easyanticheat".</summary>
    [JsonPropertyName("classifyReasons")]
    public IReadOnlyList<string> ClassifyReasons { get; set; } = Array.Empty<string>();

    /// <summary>Tokens of the form "&lt;field&gt;:&lt;reason&gt;" for every value that could not be read.</summary>
    [JsonPropertyName("readErrors")]
    public IReadOnlyList<string> ReadErrors { get; init; } = Array.Empty<string>();

    /// <summary>False when even the basic identity (creation time) could not be obtained.</summary>
    [JsonPropertyName("usable")]
    public bool Usable { get; init; } = true;

    public bool HasReadError(string token) =>
        ReadErrors.Any(e => string.Equals(e, token, StringComparison.OrdinalIgnoreCase));

    public static string DescribePriorityClass(uint priorityClass) => priorityClass switch
    {
        0 => "Unknown",
        NativeMethods.IDLE_PRIORITY_CLASS => "Idle",
        NativeMethods.BELOW_NORMAL_PRIORITY_CLASS => "BelowNormal",
        NativeMethods.NORMAL_PRIORITY_CLASS => "Normal",
        NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS => "AboveNormal",
        NativeMethods.HIGH_PRIORITY_CLASS => "High",
        NativeMethods.REALTIME_PRIORITY_CLASS => "Realtime",
        _ => $"0x{priorityClass:X}",
    };

    public override string ToString() =>
        $"{Name}({Pid}) cls={Classification} prio={PriorityClassName} path={Path}";
}

/// <summary>
/// Top-level document written by <c>Fb.Cli snapshot</c> (schema fb.snapshot/1).
/// </summary>
public sealed class ProcessSnapshotDocument
{
    [JsonPropertyName("schema")]
    public string Schema { get; init; } = "fb.snapshot/1";

    [JsonPropertyName("capturedAtUtc")]
    public DateTime CapturedAtUtc { get; init; }

    [JsonPropertyName("machineName")]
    public string MachineName { get; init; } = string.Empty;

    [JsonPropertyName("osVersion")]
    public string OsVersion { get; init; } = string.Empty;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; init; } = 1;

    [JsonPropertyName("count")]
    public int Count { get; init; }

    [JsonPropertyName("capabilities")]
    public CapabilityReport? Capabilities { get; init; }

    [JsonPropertyName("processes")]
    public IReadOnlyList<ProcessSnapshot> Processes { get; init; } = Array.Empty<ProcessSnapshot>();
}

/// <summary>
/// Shared JSON options: camelCase, relaxed escaping (so Chinese paths stay readable),
/// enums as kebab-case strings. Used by the CLI and (later) by the T4 session writer.
/// </summary>
public static class FbJson
{
    public static readonly JsonSerializerOptions Options = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            Encoder = JsonDefaults.Encoder,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: true));
        return options;
    }
}
