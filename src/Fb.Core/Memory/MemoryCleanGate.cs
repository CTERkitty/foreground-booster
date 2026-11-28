using System.Globalization;
using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>一次整机 CPU 空闲率采样结果。失败时 <see cref="Ok"/> 为 false，<see cref="IdlePercent"/> 为 -1。</summary>
public readonly record struct CpuIdleSample(bool Ok, double IdlePercent, int SampleMs, string Detail)
{
    public static CpuIdleSample Unavailable(string detail, int sampleMs) => new(false, -1, sampleMs, detail);
}

/// <summary>
/// 整机 CPU 空闲率探针：<c>GetSystemTimes</c> 双采样，间隔默认 1 秒。
///
/// <para>
/// 两个必须写死的细节（不写就是错的）：
/// </para>
/// <list type="number">
///   <item><c>GetSystemTimes</c> 返回的是**累计** tick，单次调用毫无意义，必须两次求差
///   （所以这里天然要等 <c>sampleMs</c> 这么久）。</item>
///   <item><c>lpKernelTime</c> **已经包含** <c>lpIdleTime</c>，所以分母是
///   <c>kernelDelta + userDelta</c> 而**不是** <c>idle + kernel + user</c>；
///   后者会把空闲重复计入两次，空闲率被人为抬高（分母变大 → 更"空闲" → 门禁放水）。</item>
/// </list>
///
/// <para>
/// 采样本身是阻塞的（<c>Thread.Sleep</c>），所以**调用方一律走
/// <see cref="CaptureAsync"/>**，由线程池承担这 1 秒，绝不占用 UI/dispatcher 线程。
/// </para>
/// </summary>
public static class CpuIdleProbe
{
    /// <summary>双采样间隔（毫秒）。取 1 秒：短于它抖动大，长于它开始拖慢一轮门禁。</summary>
    public const int DefaultSampleMs = 1000;

    /// <summary>同步采样（会阻塞 <paramref name="sampleMs"/> 毫秒，仅测试与后台任务直接调用）。</summary>
    public static CpuIdleSample Capture(int sampleMs = DefaultSampleMs)
    {
        var ms = sampleMs < 0 ? 0 : sampleMs;

        if (!TryRead(out var idle0, out var kernel0, out var user0, out var err0))
        {
            return CpuIdleSample.Unavailable("sample1:" + err0, ms);
        }

        if (ms > 0)
        {
            Thread.Sleep(ms);
        }

        if (!TryRead(out var idle1, out var kernel1, out var user1, out var err1))
        {
            return CpuIdleSample.Unavailable("sample2:" + err1, ms);
        }

        if (idle1 < idle0 || kernel1 < kernel0 || user1 < user0)
        {
            // 计数器回退（极罕见，理论上只有时间源被改时才可能）：宁可判不可用也不猜。
            return CpuIdleSample.Unavailable("counter-reset", ms);
        }

        var idle = idle1 - idle0;
        var total = (kernel1 - kernel0) + (user1 - user0);

        if (total == 0)
        {
            // 两次采样之间系统没有消耗任何 tick（虚拟机被挂起、或 sampleMs=0 且瞬时无进展）。
            return CpuIdleSample.Unavailable("no-tick", ms);
        }

        if (idle > total)
        {
            idle = total;
        }

        var percent = Math.Round(100.0 * idle / total, 1, MidpointRounding.AwayFromZero);
        return new CpuIdleSample(
            true,
            percent,
            ms,
            string.Format(CultureInfo.InvariantCulture, "idleTicks={0} totalTicks={1}", idle, total));
    }

    /// <summary>后台采样：线程池承担这 1 秒，调用方（UI 线程）不阻塞。</summary>
    public static Task<CpuIdleSample> CaptureAsync(
        int sampleMs = DefaultSampleMs,
        CancellationToken cancellationToken = default) =>
        Task.Run(() => Capture(sampleMs), cancellationToken);

    private static bool TryRead(out ulong idle, out ulong kernel, out ulong user, out string error)
    {
        if (!MemoryNativeMethods.GetSystemTimes(out var idleFt, out var kernelFt, out var userFt))
        {
            idle = kernel = user = 0;
            error = MemoryNativeMethods.DescribeWin32(Marshal.GetLastWin32Error());
            return false;
        }

        idle = idleFt.ToUInt64();
        kernel = kernelFt.ToUInt64();
        user = userFt.ToUInt64();
        error = "ok";
        return true;
    }
}

/// <summary>
/// 一次"空闲门禁"的完整实测值与判定（T9）。
/// <para>
/// 判定 = 三门禁**全部**满足：CPU 空闲率 ≥ 阈值、键鼠空闲 ≥ 阈值、前台不是全屏。
/// 任何一门"测不出来"都按**不满足**处理（fail-closed）：未知不等于安全，
/// 一次打在游戏里的清理换来的是几秒卡顿，而一次多等的代价只是 60 分钟。
/// </para>
/// </summary>
public sealed record MemoryCleanGateResult(
    bool Decision,
    string Reason,
    double CpuIdlePercent,
    bool CpuOk,
    int CpuSampleMs,
    double InputIdleMinutes,
    bool InputOk,
    bool Fullscreen,
    bool FullscreenKnown,
    int CpuThresholdPercent,
    int InputThresholdMinutes,
    IReadOnlyList<string> Failures,
    string ForegroundDetail,
    DateTime SampledAtUtc)
{
    /// <summary>判定 token：<c>run</c> 或 <c>skip</c>。</summary>
    public string DecisionToken => Decision ? MemoryCleanGate.DecisionRun : MemoryCleanGate.DecisionSkip;

    /// <summary>被挡下时与调度器同形的 token（<c>skipped:&lt;reason&gt;</c>）；通过时为 null。</summary>
    public string? SkipToken => Decision ? null : "skipped:" + Reason;

    /// <summary>CPU 空闲率的可读形式；不可用时是 <c>unavailable</c>（不写 0，避免被当成"很忙"）。</summary>
    public string CpuIdleText =>
        CpuOk ? CpuIdlePercent.ToString("0.0", CultureInfo.InvariantCulture) : MemoryCleanGate.UnavailableText;

    /// <summary>键鼠空闲分钟数的可读形式。</summary>
    public string InputIdleText =>
        InputOk ? InputIdleMinutes.ToString("0.0", CultureInfo.InvariantCulture) : MemoryCleanGate.UnavailableText;

    /// <summary>全屏的可读形式：<c>true</c> / <c>false</c> / <c>unknown</c>（降级路径）。</summary>
    public string FullscreenText =>
        FullscreenKnown
            ? (Fullscreen ? "true" : "false")
            : MemoryCleanGate.UnknownText;

    /// <summary>
    /// 日志回显原文：<c>cpuIdle=93.4 inputIdle=12.5 fullscreen=false decision=run reason=idle</c>。
    /// 字段顺序即任务书要求的顺序，jq/正则都能直接切。
    /// </summary>
    public string Describe() => string.Format(
        CultureInfo.InvariantCulture,
        "cpuIdle={0} inputIdle={1} fullscreen={2} decision={3} reason={4}",
        CpuIdleText,
        InputIdleText,
        FullscreenText,
        DecisionToken,
        Reason);

    /// <summary>被挡下的明细（可能多条；容器只取第一条作为 <see cref="Reason"/>）。</summary>
    public string FailuresText => Failures.Count == 0 ? "none" : string.Join(",", Failures);
}

/// <summary>
/// T9 空闲门禁：三门禁（CPU / 键鼠 / 全屏）的**唯一**判定入口。
///
/// <para>
/// 设计约束（任务书红线，改动前先读）：
/// </para>
/// <list type="bullet">
///   <item>CPU 采样**必须在后台**：<see cref="EvaluateAsync"/> 把 1 秒的双采样丢给线程池，
///   UI 线程只 await，不会卡住。</item>
///   <item>全屏判定**只复用** T3 的 <c>ForegroundTracker.IsFullscreenWindow</c>（经
///   <see cref="ForegroundSample.IsFullscreen"/> 透传）。本文件里没有任何一处重新实现
///   "窗口矩形 vs 显示器矩形"的判定——两套判定迟早会打架。</item>
///   <item>键鼠空闲复用 T7 的 <c>UserIdleProbe</c>（<c>GetLastInputInfo</c> + 正确的
///   <c>cbSize</c> 初始化，32 位 TickCount 回绕用无符号减法处理）。</item>
/// </list>
///
/// <para>
/// reason token 集合（写进日志 / jsonl / CLI JSON，改动即破坏下游断言）：
/// <c>idle</c>（通过）、<c>cpu-busy</c>、<c>input-active</c>、<c>fullscreen</c>、
/// <c>cpu-unavailable</c>、<c>input-unavailable</c>、<c>foreground-unknown</c>。
/// 顺序即优先级：CPU → 键鼠 → 全屏，第一条不满足的作为 <see cref="MemoryCleanGateResult.Reason"/>，
/// 全部不满足项都进 <see cref="MemoryCleanGateResult.Failures"/>。
/// </para>
/// </summary>
public static class MemoryCleanGate
{
    /// <summary>通过。</summary>
    public const string RunReason = "idle";

    /// <summary>CPU 太忙：空闲率低于阈值。</summary>
    public const string CpuBusyReason = "cpu-busy";

    /// <summary>CPU 空闲率测不出来（<c>GetSystemTimes</c> 连败 / 计数器回退）。</summary>
    public const string CpuUnavailableReason = "cpu-unavailable";

    /// <summary>键鼠还在动：距上次输入小于阈值。</summary>
    public const string InputActiveReason = "input-active";

    /// <summary>键鼠空闲测不出来（<c>GetLastInputInfo</c> 失败）。</summary>
    public const string InputUnavailableReason = "input-unavailable";

    /// <summary>前台是全屏窗口（大概率是游戏）。</summary>
    public const string FullscreenReason = "fullscreen";

    /// <summary>前台全屏状态未知（降级到 raw Win32 的路径），按不满足处理。</summary>
    public const string ForegroundUnknownReason = "foreground-unknown";

    /// <summary>判定 token：执行。</summary>
    public const string DecisionRun = "run";

    /// <summary>判定 token：跳过。</summary>
    public const string DecisionSkip = "skip";

    /// <summary>实测值缺失时的统一写法：<c>unknown</c>。</summary>
    public const string UnknownText = "unknown";

    /// <summary>实测值不可用时的统一写法：<c>unavailable</c>。</summary>
    public const string UnavailableText = "unavailable";

    /// <summary>
    /// 异步评估（UI/后台都该用这个）：CPU 双采样在线程池里跑，本方法只 await。
    /// 三个探头都可注入（测试用固定值，生产用默认 Win32 实现）。
    /// </summary>
    public static async Task<MemoryCleanGateResult> EvaluateAsync(
        MemoryCleanOptions? options = null,
        Func<ForegroundSample>? foregroundProbe = null,
        Func<IdleSample>? idleProbe = null,
        Func<int, CpuIdleSample>? cpuProbe = null,
        int cpuSampleMs = CpuIdleProbe.DefaultSampleMs,
        CancellationToken cancellationToken = default)
    {
        var opts = (options ?? MemoryCleanOptions.Default).Clamped();

        // 先把 1 秒的 CPU 采样丢出去，再取两个"立刻就有"的探头：总耗时 ≈ cpuSampleMs，不是 2 倍。
        var cpuTask = Task.Run(() =>
        {
            try
            {
                return (cpuProbe ?? CpuIdleProbe.Capture)(cpuSampleMs);
            }
            catch (Exception ex)
            {
                return CpuIdleSample.Unavailable("probe-threw:" + ex.GetType().Name, cpuSampleMs);
            }
        }, cancellationToken);

        var foreground = CaptureForeground(foregroundProbe);
        var idle = CaptureIdle(idleProbe);
        var cpu = await cpuTask.ConfigureAwait(false);

        return Combine(opts, foreground, idle, cpu);
    }

    /// <summary>
    /// 同步评估：等价于 <c>EvaluateAsync(...).GetAwaiter().GetResult()</c>，
    /// 会阻塞 <c>cpuSampleMs</c>。只给 CLI / 测试这类本来就没有 UI 线程的宿主用。
    /// </summary>
    public static MemoryCleanGateResult Evaluate(
        MemoryCleanOptions? options = null,
        Func<ForegroundSample>? foregroundProbe = null,
        Func<IdleSample>? idleProbe = null,
        Func<int, CpuIdleSample>? cpuProbe = null,
        int cpuSampleMs = CpuIdleProbe.DefaultSampleMs,
        CancellationToken cancellationToken = default) =>
        EvaluateAsync(options, foregroundProbe, idleProbe, cpuProbe, cpuSampleMs, cancellationToken)
            .GetAwaiter()
            .GetResult();

    /// <summary>纯判定（不采样）：把已有实测值合成一个 <see cref="MemoryCleanGateResult"/>。测试直接用这个。</summary>
    public static MemoryCleanGateResult Combine(
        MemoryCleanOptions options,
        ForegroundSample foreground,
        IdleSample idle,
        CpuIdleSample cpu)
    {
        var opts = (options ?? MemoryCleanOptions.Default).Clamped();
        var failures = new List<string>(3);
        string? reason = null;

        // ① CPU 空闲率
        if (!cpu.Ok)
        {
            reason ??= CpuUnavailableReason;
            failures.Add(CpuUnavailableReason + "(" + cpu.Detail + ")");
        }
        else if (cpu.IdlePercent < opts.IdleCpuPercent)
        {
            reason ??= CpuBusyReason;
            failures.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0}({1:0.0}<{2})",
                CpuBusyReason,
                cpu.IdlePercent,
                opts.IdleCpuPercent));
        }

        // ② 键鼠空闲
        if (!idle.Ok)
        {
            reason ??= InputUnavailableReason;
            failures.Add(InputUnavailableReason + "(" + idle.Detail + ")");
        }
        else if (idle.Minutes < opts.IdleInputMinutes)
        {
            reason ??= InputActiveReason;
            failures.Add(string.Format(
                CultureInfo.InvariantCulture,
                "{0}({1:0.0}m<{2}m)",
                InputActiveReason,
                idle.Minutes,
                opts.IdleInputMinutes));
        }

        // ③ 前台不是全屏（未知按不满足处理）
        if (!foreground.FullscreenKnown)
        {
            reason ??= ForegroundUnknownReason;
            failures.Add(ForegroundUnknownReason + "(" + foreground.Detail + ")");
        }
        else if (foreground.IsFullscreen)
        {
            reason ??= FullscreenReason;
            failures.Add(FullscreenReason + "(pid=" + (foreground.Pid?.ToString(CultureInfo.InvariantCulture) ?? "?") + ")");
        }

        var decision = reason is null;

        return new MemoryCleanGateResult(
            Decision: decision,
            Reason: reason ?? RunReason,
            CpuIdlePercent: cpu.Ok ? cpu.IdlePercent : -1,
            CpuOk: cpu.Ok,
            CpuSampleMs: cpu.SampleMs,
            InputIdleMinutes: idle.Ok ? Math.Round(idle.Minutes, 1, MidpointRounding.AwayFromZero) : -1,
            InputOk: idle.Ok,
            Fullscreen: foreground.FullscreenKnown && foreground.IsFullscreen,
            FullscreenKnown: foreground.FullscreenKnown,
            CpuThresholdPercent: opts.IdleCpuPercent,
            InputThresholdMinutes: opts.IdleInputMinutes,
            Failures: failures,
            ForegroundDetail: foreground.Detail,
            SampledAtUtc: DateTime.UtcNow);
    }

    private static ForegroundSample CaptureForeground(Func<ForegroundSample>? probe)
    {
        try
        {
            return (probe ?? ForegroundProbe.Capture)();
        }
        catch (Exception ex)
        {
            return ForegroundSample.None("foreground-probe-threw:" + ex.GetType().Name);
        }
    }

    private static IdleSample CaptureIdle(Func<IdleSample>? probe)
    {
        try
        {
            return (probe ?? UserIdleProbe.Capture)();
        }
        catch (Exception ex)
        {
            return new IdleSample(false, 0, "idle-probe-threw:" + ex.GetType().Name);
        }
    }
}
