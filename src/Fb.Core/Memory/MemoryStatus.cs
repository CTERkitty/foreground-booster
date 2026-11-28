namespace Fb.Core;

/// <summary>
/// 一次系统物理内存采样（PLAN §9.4 的 <c>dwMemoryLoad</c> 就是 <see cref="LoadPercent"/>）。
///
/// <para>
/// 设计成 <c>readonly record struct</c> 而不是 class：清理引擎在"清理前/清理后"各采一次，
/// 调度器每秒也可能采一次，值语义 + 不分配正是这里想要的。**不缓存、不订阅性能计数器**——
/// 那些都要额外对象和句柄，而 <c>GlobalMemoryStatusEx</c> 一次调用就够。
/// </para>
/// </summary>
public readonly record struct MemoryStatus(
    bool Ok,
    long TotalBytes,
    long AvailBytes,
    int LoadPercent,
    DateTime SampledAtUtc,
    int Win32Error)
{
    /// <summary>已用物理内存（= Total - Avail，钳到非负）。</summary>
    public long UsedBytes => Ok ? Math.Max(0, TotalBytes - AvailBytes) : 0;

    /// <summary>采样失败时的占位值（Ok = false，全部数字为 0）。</summary>
    public static MemoryStatus Unavailable(int win32Error = 0) =>
        new(false, 0, 0, 0, DateTime.UtcNow, win32Error);

    /// <summary>
    /// 直接问内核要一次采样。失败**不抛异常**，返回 <c>Ok=false</c> 的占位值——
    /// 内存清理不是关键路径，宁可这一轮不清理，也不能让 CLI 崩在诊断命令上。
    /// </summary>
    public static MemoryStatus Sample()
    {
        var native = new MemoryNativeMethods.MEMORYSTATUSEX
        {
            dwLength = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryNativeMethods.MEMORYSTATUSEX>(),
        };

        if (!MemoryNativeMethods.GlobalMemoryStatusEx(ref native))
        {
            return Unavailable(System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }

        return new MemoryStatus(
            Ok: true,
            TotalBytes: (long)native.ullTotalPhys,
            AvailBytes: (long)native.ullAvailPhys,
            LoadPercent: (int)native.dwMemoryLoad,
            SampledAtUtc: DateTime.UtcNow,
            Win32Error: 0);
    }

    /// <summary>人类可读的一行摘要，例如 <c>load=57% avail=18.42GB/31.84GB</c>。</summary>
    public string Describe() => Ok
        ? string.Format(
            System.Globalization.CultureInfo.InvariantCulture,
            "load={0}% avail={1}/{2}",
            LoadPercent,
            FormatGb(AvailBytes),
            FormatGb(TotalBytes))
        : "load=unknown avail=unknown (win32=" + Win32Error + ")";

    /// <summary>字节 → "18.42GB"（一位小数太少，两位能分辨清理前后的差）。</summary>
    public static string FormatGb(long bytes) => string.Format(
        System.Globalization.CultureInfo.InvariantCulture,
        "{0:0.00}GB",
        bytes / 1024.0 / 1024.0 / 1024.0);

    /// <summary>字节 → MB（日志里用整数 MB，grep 方便）。</summary>
    public static long ToMegabytes(long bytes) => bytes / (1024 * 1024);
}
