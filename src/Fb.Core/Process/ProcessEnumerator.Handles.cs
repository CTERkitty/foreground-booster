using System.Runtime.InteropServices;
using System.Text;

namespace Fb.Core;

/// <summary>ProcessEnumerator 的句柄打开与路径规范化辅助。T12 从 ProcessEnumerator.cs 逐字搬迁，无逻辑改动。</summary>
public static partial class ProcessEnumerator
{
    /// <summary>Open a thread for queries: limited info first, full query only if that is denied.</summary>
    internal static SafeThreadHandle? OpenThreadForQuery(int tid, out int win32Error)
    {
        win32Error = 0;
        var handle = NativeMethods.OpenThread(NativeMethods.THREAD_QUERY_LIMITED_INFORMATION, false, (uint)tid);
        if (handle.IsValid)
        {
            return handle;
        }

        win32Error = Marshal.GetLastWin32Error();
        handle.Dispose();

        handle = NativeMethods.OpenThread(
            NativeMethods.THREAD_QUERY_LIMITED_INFORMATION | NativeMethods.THREAD_QUERY_INFORMATION,
            false,
            (uint)tid);
        if (handle.IsValid)
        {
            win32Error = 0;
            return handle;
        }

        win32Error = Marshal.GetLastWin32Error();
        handle.Dispose();
        return null;
    }

    private static bool IsStatus(int status, uint wanted) => unchecked((uint)status) == wanted;

    /// <summary>
    /// QueryFullProcessImageNameW into a 32 KiB buffer (long paths exist), then normalise a
    /// \Device\HarddiskVolumeN prefix back to the DOS drive when possible.
    /// </summary>
    private static bool TryQueryImagePath(SafeProcessHandle handle, out string path, out string error)
    {
        path = string.Empty;
        error = string.Empty;

        const int capacity = 32768;
        var buffer = new StringBuilder(capacity);
        uint size = capacity;
        if (!NativeMethods.QueryFullProcessImageNameW(handle, 0, buffer, ref size))
        {
            error = Describe(Marshal.GetLastWin32Error());
            return false;
        }

        var raw = buffer.ToString(0, (int)Math.Min(size, (uint)buffer.Length));
        if (raw.Length == 0)
        {
            error = "empty";
            return false;
        }

        path = NormalizeDevicePath(raw);
        return true;
    }

    /// <summary>Map \Device\HarddiskVolume3\x to C:\x using QueryDosDevice once per process.</summary>
    internal static string NormalizeDevicePath(string path)
    {
        if (!path.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        foreach (var pair in DeviceMap.Value)
        {
            if (path.StartsWith(pair.Key, StringComparison.OrdinalIgnoreCase))
            {
                return pair.Value + path[pair.Key.Length..];
            }
        }

        return path;
    }
}
