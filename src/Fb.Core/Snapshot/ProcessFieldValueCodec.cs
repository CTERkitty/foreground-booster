using System.Globalization;

namespace Fb.Core;

/// <summary>
/// The bridge between <see cref="FieldValue"/> (the typed contract value) and the invariant text
/// stored in the session journal (<see cref="ISnapshotJournal.RecordChange"/> takes strings).
/// <para>
/// Why text and not JSON numbers: PLAN 4.1 mixes scalars (<c>128</c>), hex bit masks and composite
/// states (<c>{stateMask,executionSpeed}</c>) in the same <c>before</c>/<c>after</c> slots, and the
/// journal has to stay greppable by a human on a crashed machine. The text form is therefore
/// canonical on write and parsed leniently on read (hex, decimal and the friendly priority-class
/// names are all accepted), so a hand-edited or hand-typed value can still be restored.
/// </para>
/// <para>
/// Canonical forms produced by <see cref="Format"/>:
/// <list type="bullet">
///   <item><c>PriorityClass</c> -> <c>0x80</c></item>
///   <item><c>PowerThrottling</c> -> <c>stateMask=1,executionSpeed=1</c> (decimal, as in the contract comment)</item>
///   <item><c>MemoryPriority</c> / <c>IoPriority</c> -> <c>5</c>, <c>0</c></item>
///   <item><c>AffinityMask</c> -> <c>0x3FF</c></item>
///   <item><c>WorkingSetTrimmed</c> -> <c>trimmed</c> (write-only, never parsed back)</item>
/// </list>
/// </para>
/// </summary>
public static class ProcessFieldValueCodec
{
    /// <summary>Canonical, culture-invariant text for one value.</summary>
    public static string Format(FieldValue value) => value.Field switch
    {
        ProcessField.PriorityClass =>
            "0x" + value.PriorityClass.ToString("X", CultureInfo.InvariantCulture),

        ProcessField.PowerThrottling =>
            "stateMask=" + value.ThrottlingStateMask.ToString(CultureInfo.InvariantCulture) +
            ",executionSpeed=" + value.ThrottlingExecutionSpeed.ToString(CultureInfo.InvariantCulture),

        ProcessField.MemoryPriority =>
            value.MemoryPriority.ToString(CultureInfo.InvariantCulture),

        ProcessField.IoPriority =>
            value.IoPriority.ToString(CultureInfo.InvariantCulture),

        ProcessField.AffinityMask =>
            "0x" + value.AffinityMask.ToString("X", CultureInfo.InvariantCulture),

        ProcessField.WorkingSetTrimmed => WorkingSetToken,

        _ => string.Empty,
    };

    /// <summary>Text form of the irreversible pseudo-field (PLAN 4.4).</summary>
    public const string WorkingSetToken = "trimmed";

    /// <summary>
    /// Lenient inverse of <see cref="Format"/>. Returns false instead of throwing: a corrupted
    /// journal line must degrade to "skipped" for that record, never abort a whole rollback.
    /// </summary>
    public static bool TryParse(ProcessField field, string? text, out FieldValue value)
    {
        value = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var s = text.Trim();

        switch (field)
        {
            case ProcessField.PriorityClass:
                if (TryParsePriorityClassName(s, out var byName))
                {
                    value = FieldValue.FromPriorityClass(byName);
                    return true;
                }

                if (!TryParseUInt(s, out var priority))
                {
                    return false;
                }

                value = FieldValue.FromPriorityClass(priority);
                return true;

            case ProcessField.PowerThrottling:
            {
                // Accept "{stateMask=1,executionSpeed=1}" as well as "stateMask=1, executionSpeed=1".
                var body = s;
                if (body.StartsWith('{') && body.EndsWith('}'))
                {
                    body = body[1..^1];
                }

                uint? mask = null;
                uint? speed = null;
                foreach (var part in body.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var kv = part.Split('=', 2);
                    if (kv.Length != 2)
                    {
                        continue;
                    }

                    var key = kv[0].Trim();
                    if (key.Equals("stateMask", StringComparison.OrdinalIgnoreCase) &&
                        TryParseUInt(kv[1], out var parsedMask))
                    {
                        mask = parsedMask;
                    }
                    else if (key.Equals("executionSpeed", StringComparison.OrdinalIgnoreCase) &&
                             TryParseUInt(kv[1], out var parsedSpeed))
                    {
                        speed = parsedSpeed;
                    }
                }

                if (mask is null || speed is null)
                {
                    return false;
                }

                value = FieldValue.FromPowerThrottling(mask.Value, speed.Value);
                return true;
            }

            case ProcessField.MemoryPriority:
                if (!TryParseUInt(s, out var memoryPriority))
                {
                    return false;
                }

                value = FieldValue.FromMemoryPriority(memoryPriority);
                return true;

            case ProcessField.IoPriority:
                if (!TryParseUInt(s, out var ioPriority))
                {
                    return false;
                }

                value = FieldValue.FromIoPriority(ioPriority);
                return true;

            case ProcessField.AffinityMask:
                if (!TryParseUInt64(s, out var affinity))
                {
                    return false;
                }

                value = FieldValue.FromAffinityMask(affinity);
                return true;

            case ProcessField.WorkingSetTrimmed:
                // Irreversible by design: the evicted pages cannot be written back (PLAN 4.4).
                return false;

            default:
                return false;
        }
    }

    /// <summary>Parses a hex (<c>0x...</c>) or decimal unsigned 32-bit value.</summary>
    public static bool TryParseUInt(string? text, out uint value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return uint.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        return uint.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseUInt64(string? text, out ulong value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            return ulong.TryParse(s[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
        }

        return ulong.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    /// <summary>Reverse of <see cref="ProcessSnapshot.DescribePriorityClass"/> (case-insensitive).</summary>
    private static bool TryParsePriorityClassName(string text, out uint priorityClass)
    {
        priorityClass = 0;
        if (text.Equals("Idle", StringComparison.OrdinalIgnoreCase))
        {
            priorityClass = NativeMethods.IDLE_PRIORITY_CLASS;
        }
        else if (text.Equals("BelowNormal", StringComparison.OrdinalIgnoreCase))
        {
            priorityClass = NativeMethods.BELOW_NORMAL_PRIORITY_CLASS;
        }
        else if (text.Equals("Normal", StringComparison.OrdinalIgnoreCase))
        {
            priorityClass = NativeMethods.NORMAL_PRIORITY_CLASS;
        }
        else if (text.Equals("AboveNormal", StringComparison.OrdinalIgnoreCase))
        {
            priorityClass = NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS;
        }
        else if (text.Equals("High", StringComparison.OrdinalIgnoreCase))
        {
            priorityClass = NativeMethods.HIGH_PRIORITY_CLASS;
        }
        else if (text.Equals("Realtime", StringComparison.OrdinalIgnoreCase))
        {
            // Recorded values only: this app never *writes* REALTIME (PLAN 3.1), but if a user
            // externally set a process to REALTIME we must still be able to name it.
            priorityClass = NativeMethods.REALTIME_PRIORITY_CLASS;
        }
        else
        {
            return false;
        }

        return true;
    }

    /// <summary>Parses the PLAN 4.1 <c>field</c> text back to the enum (null/false: unknown token).</summary>
    public static bool TryParseFieldName(string? name, out ProcessField field)
    {
        field = ProcessField.PriorityClass;
        if (string.IsNullOrWhiteSpace(name))
        {
            return false;
        }

        foreach (var candidate in Enum.GetValues<ProcessField>())
        {
            if (candidate.Name().Equals(name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                field = candidate;
                return true;
            }
        }

        return false;
    }
}
