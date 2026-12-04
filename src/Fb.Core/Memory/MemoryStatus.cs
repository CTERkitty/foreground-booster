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

    /// <summary>
    /// 采样为什么不可用（<see cref="CaptureMedian"/> 拒绝时的可读原因）。
    /// 单次 <see cref="Sample"/> 成功时为 null。
    /// </summary>
    public string? SamplingDetail { get; init; }

    /// <summary>采样失败时的占位值（Ok = false，全部数字为 0）。</summary>
    public static MemoryStatus Unavailable(int win32Error = 0, string? detail = null) =>
        new(false, 0, 0, 0, DateTime.UtcNow, win32Error) { SamplingDetail = detail };

    // ------------------------------------------------------------------
    // 三次采样取中位数（对齐 Pavise ManualMemoryCleaner.Sample）
    // ------------------------------------------------------------------

    /// <summary>连续采样次数。</summary>
    public const int SamplerCount = 3;

    /// <summary>两次采样之间的间隔（毫秒）。</summary>
    public const int SamplerIntervalMs = 100;

    /// <summary>少于这个数量的有效采样就视为"采样不可用"。</summary>
    public const int SamplerMinimumValid = 2;

    /// <summary>
    /// 连采 <see cref="SamplerCount"/> 次（间隔 <see cref="SamplerIntervalMs"/>），校验一致性后取**中位数**。
    ///
    /// <para>
    /// <b>为什么不直接用单次 <see cref="Sample"/></b>：清理前后的差值是本模块的门面数字，
    /// 而单次读数会被三件事污染——采样本身耗时、别的进程同时在分配/释放、以及
    /// <c>TotalBytes</c> 变了（说明系统配置在采样窗口里动过，前后两个读数根本不可比）。
    /// </para>
    ///
    /// <list type="bullet">
    ///   <item>连采 3 次、间隔 100ms：给读数一个稳定的窗口，而不是抓一个瞬间。</item>
    ///   <item><b>TotalBytes 必须三次一致</b>：不一致说明采样期间系统配置变了（热插拔内存、
    ///   虚拟机内存气球），直接判定"采样不可用"，而不是拿两个不可比的数去算差值。</item>
    ///   <item>至少 <see cref="SamplerMinimumValid"/> 次有效：一次是噪声，两次才有中位数可言。</item>
    ///   <item>按 <see cref="AvailBytes"/> 排序取中位数：中位数天然剔除单点尖峰，
    ///   **不用平均数**——平均数会被那一次异常读数整段带偏，而中位数不会。</item>
    /// </list>
    ///
    /// <para>
    /// 采样、等待、取消三个动作都可注入（测试用假数据与零等待，生产走默认）。
    /// 任何一次底层采样抛异常都只让那一次作废，不影响其它次。
    /// </para>
    /// </summary>
    public static MemoryStatus CaptureMedian(
        Func<MemoryStatus>? sampler = null,
        Action<int>? wait = null,
        Func<bool>? mayContinue = null)
    {
        var take = sampler ?? Sample;
        var sleep = wait ?? (static ms => Thread.Sleep(ms));

        var samples = new List<MemoryStatus>(SamplerCount);

        for (var index = 0; index < SamplerCount; index++)
        {
            if (mayContinue is { } predicate && !SafeContinue(predicate))
            {
                break;
            }

            try
            {
                var sample = take();
                if (sample.Ok)
                {
                    samples.Add(sample);
                }
            }
            catch (Exception)
            {
                // 单次采样抛异常只作废这一次。
            }

            if (index < SamplerCount - 1 && !SafeSleep(sleep, SamplerIntervalMs, mayContinue))
            {
                break;
            }
        }

        if (samples.Count < SamplerMinimumValid)
        {
            return Unavailable(0, "insufficient-samples:" + samples.Count.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        var totalBytes = samples[0].TotalBytes;
        foreach (var sample in samples)
        {
            if (sample.TotalBytes != totalBytes)
            {
                // 采样窗口里整机物理内存变了：前后读数不可比，如实说不可用。
                return Unavailable(0, "total-bytes-changed");
            }
        }

        samples.Sort(static (left, right) => left.AvailBytes.CompareTo(right.AvailBytes));
        return samples[samples.Count / 2];
    }

    private static bool SafeContinue(Func<bool> predicate)
    {
        try
        {
            return predicate();
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SafeSleep(Action<int> sleep, int milliseconds, Func<bool>? mayContinue)
    {
        if (mayContinue is { } predicate && !SafeContinue(predicate))
        {
            return false;
        }

        try
        {
            sleep(milliseconds);
        }
        catch (Exception)
        {
            return false;
        }

        return mayContinue is not { } after || SafeContinue(after);
    }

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
