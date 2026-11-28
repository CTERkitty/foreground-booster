using System.Runtime.InteropServices;
using System.Security.Principal;

namespace Fb.Core;

/// <summary>Result of probing one optional capability.</summary>
public enum CapabilityStatus
{
    /// <summary>The OS/build accepts the API and this process may call it.</summary>
    Supported = 0,

    /// <summary>The OS/build does not implement it, or it returns ERROR_INVALID_PARAMETER.</summary>
    Unsupported = 1,

    /// <summary>The probe itself was inconclusive.</summary>
    Unknown = 2,

    /// <summary>The API exists but this process lacks the rights it needs.</summary>
    PermissionRequired = 3,
}

public static class CapabilityStatusExtensions
{
    public static string Token(this CapabilityStatus status) => status switch
    {
        CapabilityStatus.Supported => "supported",
        CapabilityStatus.Unsupported => "unsupported",
        CapabilityStatus.Unknown => "unknown",
        CapabilityStatus.PermissionRequired => "permission-required",
        _ => "unknown",
    };
}

/// <summary>One probed capability, with the reason so the UI can explain a degraded mode (PLAN R6).</summary>
public sealed class CapabilityItem
{
    [System.Text.Json.Serialization.JsonPropertyName("name")]
    public string Name { get; init; } = string.Empty;

    [System.Text.Json.Serialization.JsonPropertyName("status")]
    public CapabilityStatus Status { get; init; }

    /// <summary>Free-form explanation ("query-ok", "error-invalid-parameter", "open-self-denied", ...).</summary>
    [System.Text.Json.Serialization.JsonPropertyName("detail")]
    public string Detail { get; init; } = string.Empty;

    [System.Text.Json.Serialization.JsonPropertyName("win32Error")]
    public int Win32Error { get; init; }

    public override string ToString() => $"{Name}={Status.Token()} ({Detail})";
}

/// <summary>
/// Result of <see cref="CapabilityProbe.Probe"/>. Reported in every snapshot document and
/// intended for the UI's degradation banner: if EcoQoS / memory priority are unsupported the
/// app degrades to "PriorityClass only" instead of failing (PLAN R6).
/// </summary>
public sealed class CapabilityReport
{
    [System.Text.Json.Serialization.JsonPropertyName("osVersion")]
    public string OsVersion { get; init; } = string.Empty;

    [System.Text.Json.Serialization.JsonPropertyName("osBuild")]
    public int OsBuild { get; init; }

    [System.Text.Json.Serialization.JsonPropertyName("probedAtUtc")]
    public DateTime ProbedAtUtc { get; init; }

    [System.Text.Json.Serialization.JsonPropertyName("isElevated")]
    public bool? IsElevated { get; init; }

    [System.Text.Json.Serialization.JsonPropertyName("probePid")]
    public int ProbePid { get; init; }

    [System.Text.Json.Serialization.JsonPropertyName("priorityClass")]
    public CapabilityItem PriorityClass { get; init; } = new();

    [System.Text.Json.Serialization.JsonPropertyName("powerThrottling")]
    public CapabilityItem PowerThrottling { get; init; } = new();

    [System.Text.Json.Serialization.JsonPropertyName("memoryPriority")]
    public CapabilityItem MemoryPriority { get; init; } = new();

    [System.Text.Json.Serialization.JsonPropertyName("ioPriority")]
    public CapabilityItem IoPriority { get; init; } = new();

    [System.Text.Json.Serialization.JsonPropertyName("workingSetTrim")]
    public CapabilityItem WorkingSetTrim { get; init; } = new();

    /// <summary>True when every capability the policy engine wants to use is available.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("allSupported")]
    public bool AllSupported =>
        PriorityClass.Status == CapabilityStatus.Supported &&
        PowerThrottling.Status == CapabilityStatus.Supported &&
        MemoryPriority.Status == CapabilityStatus.Supported &&
        IoPriority.Status == CapabilityStatus.Supported;

    /// <summary>Tokens for the UI banner, e.g. ["power-throttling:unsupported"].</summary>
    [System.Text.Json.Serialization.JsonPropertyName("degradedReasons")]
    public IReadOnlyList<string> DegradedReasons
    {
        get
        {
            var reasons = new List<string>(4);
            if (PowerThrottling.Status != CapabilityStatus.Supported)
            {
                reasons.Add($"power-throttling:{PowerThrottling.Status.Token()}");
            }

            if (MemoryPriority.Status != CapabilityStatus.Supported)
            {
                reasons.Add($"memory-priority:{MemoryPriority.Status.Token()}");
            }

            if (IoPriority.Status != CapabilityStatus.Supported)
            {
                reasons.Add($"io-priority:{IoPriority.Status.Token()}");
            }

            return reasons;
        }
    }
}

/// <summary>
/// Probes the optional scheduling APIs once at startup. The probe always targets the *current*
/// process: it never touches another process, so it is safe to run on a machine in use.
/// </summary>
public static class CapabilityProbe
{
    private static readonly Lazy<CapabilityReport> LazyReport =
        new(Probe, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Probe result cached for the process lifetime.</summary>
    public static CapabilityReport Current => LazyReport.Value;

    /// <summary>Run the probe (fresh) and return the report. Never throws for a Win32 failure.</summary>
    public static CapabilityReport Probe()
    {
        var pid = (int)NativeMethods.GetCurrentProcessId();
        var osVersion = "unknown";
        var osBuild = 0;
        try
        {
            var version = new NativeMethods.OSVERSIONINFOW
            {
                dwOSVersionInfoSize = (uint)Marshal.SizeOf<NativeMethods.OSVERSIONINFOW>(),
                szCSDVersion = string.Empty,
            };
            if (NativeMethods.RtlGetVersion(ref version) == 0)
            {
                osVersion = $"{version.dwMajorVersion}.{version.dwMinorVersion}.{version.dwBuildNumber}";
                osBuild = (int)version.dwBuildNumber;
            }
        }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException)
        {
            // RtlGetVersion is present on every NT kernel; treat its absence as unknown only.
            osVersion = $"env:{Environment.OSVersion.Version}";
            osBuild = Environment.OSVersion.Version.Build;
        }

        return new CapabilityReport
        {
            OsVersion = osVersion,
            OsBuild = osBuild,
            ProbedAtUtc = DateTime.UtcNow,
            IsElevated = ProbeElevation(),
            ProbePid = pid,
            PriorityClass = ProbePriorityClass(pid),
            PowerThrottling = ProbeProcessInformation(pid, NativeMethods.ProcessPowerThrottling, "power-throttling"),
            MemoryPriority = ProbeProcessInformation(pid, NativeMethods.ProcessMemoryPriority, "memory-priority"),
            IoPriority = ProbeIoPriority(pid),
            WorkingSetTrim = ProbeWorkingSetTrim(pid),
        };
    }

    private static CapabilityItem ProbePriorityClass(int pid)
    {
        using var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return new CapabilityItem
            {
                Name = "PriorityClass",
                Status = err == NativeMethods.ERROR_ACCESS_DENIED ? CapabilityStatus.PermissionRequired : CapabilityStatus.Unknown,
                Detail = $"open-self:{ProcessEnumerator.Describe(err)}",
                Win32Error = err,
            };
        }

        var priorityClass = NativeMethods.GetPriorityClass(handle);
        if (priorityClass == 0)
        {
            var err = Marshal.GetLastWin32Error();
            return new CapabilityItem
            {
                Name = "PriorityClass",
                Status = CapabilityStatus.Unsupported,
                Detail = "get-priority-class-failed",
                Win32Error = err,
            };
        }

        return new CapabilityItem
        {
            Name = "PriorityClass",
            Status = CapabilityStatus.Supported,
            Detail = $"query-ok:{ProcessSnapshot.DescribePriorityClass(priorityClass)}",
        };
    }

    private static CapabilityItem ProbeProcessInformation(int pid, int informationClass, string name)
    {
        using var handle = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, (uint)pid);
        if (!handle.IsValid)
        {
            var err = Marshal.GetLastWin32Error();
            return new CapabilityItem
            {
                Name = name,
                Status = err == NativeMethods.ERROR_ACCESS_DENIED ? CapabilityStatus.PermissionRequired : CapabilityStatus.Unknown,
                Detail = $"open-self:{ProcessEnumerator.Describe(err)}",
                Win32Error = err,
            };
        }

        bool ok;
        if (informationClass == NativeMethods.ProcessPowerThrottling)
        {
            var state = new NativeMethods.PROCESS_POWER_THROTTLING_STATE
            {
                Version = NativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            };
            ok = NativeMethods.GetProcessInformation(
                handle,
                informationClass,
                ref state,
                (uint)Marshal.SizeOf<NativeMethods.PROCESS_POWER_THROTTLING_STATE>());
        }
        else
        {
            uint memoryPriority = 0;
            ok = NativeMethods.GetProcessInformation(handle, informationClass, ref memoryPriority, sizeof(uint));
        }

        if (ok)
        {
            return new CapabilityItem
            {
                Name = name,
                Status = CapabilityStatus.Supported,
                Detail = "query-ok",
            };
        }

        var error = Marshal.GetLastWin32Error();
        // ERROR_INVALID_PARAMETER on the information class is exactly how pre-1809 builds and
        // some virtualised environments report "this class does not exist" (PLAN R6).
        var status = error == NativeMethods.ERROR_INVALID_PARAMETER
            ? CapabilityStatus.Unsupported
            : error == NativeMethods.ERROR_ACCESS_DENIED
                ? CapabilityStatus.PermissionRequired
                : CapabilityStatus.Unknown;

        return new CapabilityItem
        {
            Name = name,
            Status = status,
            Detail = $"get-process-information:{ProcessEnumerator.Describe(error)}",
            Win32Error = error,
        };
    }

    private static CapabilityItem ProbeIoPriority(int pid)
    {
        if (ProcessEnumerator.TryReadIoPriority(pid, mainThreads: null, out var ioPriority, out var detail))
        {
            return new CapabilityItem
            {
                Name = "IoPriority",
                Status = CapabilityStatus.Supported,
                Detail = $"query-ok:{ioPriority}",
            };
        }

        var status = detail switch
        {
            "not-supported" => CapabilityStatus.Unsupported,
            "access-denied" => CapabilityStatus.PermissionRequired,
            _ => CapabilityStatus.Unknown,
        };

        return new CapabilityItem
        {
            Name = "IoPriority",
            Status = status,
            Detail = $"thread-io-priority:{detail}",
        };
    }

    /// <summary>
    /// Permission-only probe: opening our own process with PROCESS_SET_QUOTA tells us whether a
    /// working-set trim could work, without actually performing an irreversible trim.
    /// </summary>
    private static CapabilityItem ProbeWorkingSetTrim(int pid)
    {
        using var handle = NativeMethods.OpenProcess(NativeMethods.TrimWorkingSetAccess, false, (uint)pid);
        if (handle.IsValid)
        {
            return new CapabilityItem
            {
                Name = "WorkingSetTrim",
                Status = CapabilityStatus.Supported,
                Detail = "permission-probe-only:no-trim-performed",
            };
        }

        var err = Marshal.GetLastWin32Error();
        return new CapabilityItem
        {
            Name = "WorkingSetTrim",
            Status = err == NativeMethods.ERROR_ACCESS_DENIED ? CapabilityStatus.PermissionRequired : CapabilityStatus.Unknown,
            Detail = $"permission-probe-only:{ProcessEnumerator.Describe(err)}",
            Win32Error = err,
        };
    }

    private static bool? ProbeElevation()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or PlatformNotSupportedException)
        {
            // Elevation detection is informational; an unknown result is reported as null.
            return null;
        }
    }
}
