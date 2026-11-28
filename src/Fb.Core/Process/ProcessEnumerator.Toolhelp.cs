using System.Runtime.InteropServices;
using System.Text;

namespace Fb.Core;

/// <summary>ProcessEnumerator 的 Toolhelp32 底座（设备映射 / 条目读取 / 主线程表 / 错误文案）。T12 从 ProcessEnumerator.cs 逐字搬迁，无逻辑改动。</summary>
public static partial class ProcessEnumerator
{
    private static IReadOnlyDictionary<string, string> BuildDeviceMap()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var buffer = new StringBuilder(1024);
        for (var c = 'A'; c <= 'Z'; c++)
        {
            var drive = $"{c}:";
            buffer.Clear();
            if (NativeMethods.QueryDosDeviceW(drive, buffer, (uint)buffer.Capacity) == 0)
            {
                continue;
            }

            var target = buffer.ToString();
            if (target.Length > 0 && !map.ContainsKey(target))
            {
                map[target] = drive;
            }
        }

        return map;
    }

    /// <summary>
    /// Toolhelp32 process list. A snapshot can transiently fail with ERROR_BAD_LENGTH while
    /// the list mutates, so it is retried a few times before giving up.
    /// </summary>
    private static List<ToolhelpEntry> ReadToolhelpEntries()
    {
        for (var attempt = 0; attempt < SnapshotAttempts; attempt++)
        {
            using var snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            if (!snapshot.IsValid)
            {
                if (attempt == SnapshotAttempts - 1)
                {
                    throw new InvalidOperationException(
                        $"CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS) failed: {Describe(Marshal.GetLastWin32Error())}");
                }

                Thread.Sleep(SnapshotRetryDelayMs);
                continue;
            }

            var entries = new List<ToolhelpEntry>(320);
            var entry = new NativeMethods.PROCESSENTRY32W
            {
                dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>(),
                szExeFile = string.Empty,
            };

            if (!NativeMethods.Process32FirstW(snapshot, ref entry))
            {
                if (attempt == SnapshotAttempts - 1)
                {
                    throw new InvalidOperationException(
                        $"Process32FirstW failed: {Describe(Marshal.GetLastWin32Error())}");
                }

                Thread.Sleep(SnapshotRetryDelayMs);
                continue;
            }

            do
            {
                entries.Add(new ToolhelpEntry(
                    (int)entry.th32ProcessID,
                    (int)entry.th32ParentProcessID,
                    entry.szExeFile ?? string.Empty));
                entry.dwSize = (uint)Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>();
            }
            while (NativeMethods.Process32NextW(snapshot, ref entry));

            var lastError = Marshal.GetLastWin32Error();
            LastToolhelpEntryCount = entries.Count;
            LastToolhelpLastError = lastError;
            LastToolhelpStructSize = Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>();
            LastToolhelpAttempt = attempt + 1;
            if (lastError != NativeMethods.ERROR_NO_MORE_FILES && lastError != 0)
            {
                // Partial list is still usable, but the truncation must be visible upstream.
                // (Reported by a call to EnumerateAll: the caller sees fewer processes, which
                // the CLI prints as a warning; we do not fabricate entries.)
                return entries;
            }

            return entries;
        }

        throw new InvalidOperationException("Toolhelp32 process snapshot could not be created after retries.");
    }

    /// <summary>pid 鈫?lowest thread id, from one TH32CS_SNAPTHREAD pass.</summary>
    private static Dictionary<int, int> ReadMainThreadIds()
    {
        var map = new Dictionary<int, int>(320);
        using var snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPTHREAD, 0);
        if (!snapshot.IsValid)
        {
            return map;
        }

        var entry = new NativeMethods.THREADENTRY32
        {
            dwSize = (uint)Marshal.SizeOf<NativeMethods.THREADENTRY32>(),
        };

        if (!NativeMethods.Thread32First(snapshot, ref entry))
        {
            return map;
        }

        do
        {
            var pid = (int)entry.th32OwnerProcessID;
            var tid = (int)entry.th32ThreadID;
            if (!map.TryGetValue(pid, out var current) || tid < current)
            {
                map[pid] = tid;
            }

            entry.dwSize = (uint)Marshal.SizeOf<NativeMethods.THREADENTRY32>();
        }
        while (NativeMethods.Thread32Next(snapshot, ref entry));

        return map;
    }

    /// <summary>Strip the .exe suffix and lower-case: the form used by the whitelist tables.</summary>
    internal static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var trimmed = name.Trim();
        if (trimmed.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[..^4];
        }

        return trimmed.ToLowerInvariant();
    }

    /// <summary>Win32 error code 鈫?the short token used in ReadErrors ("access-denied", ...).</summary>
    internal static string Describe(int win32Error) => win32Error switch
    {
        0 => "unknown",
        NativeMethods.ERROR_ACCESS_DENIED => "access-denied",
        NativeMethods.ERROR_INVALID_PARAMETER => "invalid-parameter",
        NativeMethods.ERROR_INVALID_HANDLE => "invalid-handle",
        NativeMethods.ERROR_PARTIAL_COPY => "partial-copy",
        NativeMethods.ERROR_NOT_ALL_ASSIGNED => "privilege-not-held",
        _ => $"win32-{win32Error}",
    };

    private readonly record struct ToolhelpEntry(int Pid, int ParentPid, string Name);
}
