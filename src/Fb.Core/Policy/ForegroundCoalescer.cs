namespace Fb.Core;

/// <summary>
/// 前台抖动抑制参数（PLAN §3.5）。全部时间以调用方传入的单调毫秒为基准，
/// 这样本类是**纯逻辑**、可单测，不需要真实计时器。
/// </summary>
public sealed class ForegroundCoalescerOptions
{
    /// <summary>去抖窗口：前台事件静止这么久才认为切换稳定（PLAN §3.5：250 ms）。</summary>
    public int DebounceMs { get; init; } = 250;

    /// <summary>最小驻留：两次生效切换之间的最短间隔（PLAN §3.5：1.5 s）。</summary>
    public int MinDwellMs { get; init; } = 1500;

    /// <summary>flapping 观察窗口（PLAN §3.5：10 s）。</summary>
    public int FlappingWindowMs { get; init; } = 10_000;

    /// <summary>窗口内切换次数达到该值且目标在多个 pid 间交替，判为 flapping。</summary>
    public int FlappingThreshold { get; init; } = 3;
}

/// <summary>
/// <see cref="ForegroundCoalescer.Tick"/> 的结果。未生效时 <see cref="Emit"/> 为 false，
/// <see cref="SuppressedReason"/> 给出稳定 token（debounce / min-dwell / flapping）。
/// </summary>
public readonly record struct CoalesceStep(bool Emit, int Pid, string? SuppressedReason)
{
    /// <summary>什么都没发生（无 pending，或 pending 与已生效目标相同）。</summary>
    public static readonly CoalesceStep None = new(false, 0, null);

    /// <summary>构造一个"被抑制"的结果。</summary>
    public static CoalesceStep Suppressed(int pid, string reason) => new(false, pid, reason);
}

/// <summary>
/// 前台切换的去抖 + 最小驻留 + flapping 检测（PLAN §3.5）。
///
/// 用法：每次收到 WinEvent / 轮询发现新前台，调 <see cref="Observe"/>；
/// 每次循环（建议 25 ms 一次）调 <see cref="Tick"/>，<c>Emit=true</c> 时才真正把前台目标交给策略层。
/// </summary>
public sealed class ForegroundCoalescer
{
    private readonly ForegroundCoalescerOptions _options;
    private readonly Queue<(int Pid, long AtMs)> _recentEmits = new();

    private int _pendingPid = -1;
    private long _pendingSinceMs;
    private int _lastEmittedPid = -1;
    private long _lastEmitAtMs = long.MinValue / 4;

    public ForegroundCoalescer(ForegroundCoalescerOptions? options = null)
    {
        _options = options ?? new ForegroundCoalescerOptions();
    }

    /// <summary>已生效的切换次数。</summary>
    public int EmitCount { get; private set; }

    /// <summary>被抑制的次数（debounce / min-dwell / flapping 合计）。</summary>
    public int SuppressedCount { get; private set; }

    /// <summary>当前是否处于 flapping 状态（暂停自动调节）。</summary>
    public bool IsFlapping { get; private set; }

    /// <summary>最近一次生效的 pid（-1 表示还没有）。</summary>
    public int LastEmittedPid => _lastEmittedPid;

    /// <summary>投递一个原始前台观察（WinEvent 回调或轮询发现）。pid &lt;= 0 视为无效，忽略。</summary>
    public void Observe(int pid, long nowMs)
    {
        if (pid <= 0)
        {
            return;
        }

        if (pid == _pendingPid)
        {
            return;
        }

        _pendingPid = pid;
        _pendingSinceMs = nowMs;
    }

    /// <summary>推进时钟；返回本次是否可以生效切换。</summary>
    public CoalesceStep Tick(long nowMs)
    {
        PruneRecent(nowMs);
        IsFlapping = _recentEmits.Count >= _options.FlappingThreshold && HasAlternatingTargets();

        if (_pendingPid <= 0)
        {
            return CoalesceStep.None;
        }

        if (_pendingPid == _lastEmittedPid)
        {
            // 又切回已经在生效的目标，不需要通知任何人。
            _pendingPid = -1;
            return CoalesceStep.None;
        }

        if (nowMs - _pendingSinceMs < _options.DebounceMs)
        {
            SuppressedCount++;
            return CoalesceStep.Suppressed(_pendingPid, "debounce");
        }

        if (_lastEmittedPid > 0 && nowMs - _lastEmitAtMs < _options.MinDwellMs)
        {
            SuppressedCount++;
            return CoalesceStep.Suppressed(_pendingPid, "min-dwell");
        }

        if (IsFlapping)
        {
            SuppressedCount++;
            return CoalesceStep.Suppressed(_pendingPid, "flapping");
        }

        var pid = _pendingPid;
        _pendingPid = -1;
        _lastEmittedPid = pid;
        _lastEmitAtMs = nowMs;
        _recentEmits.Enqueue((pid, nowMs));
        EmitCount++;
        return new CoalesceStep(true, pid, null);
    }

    /// <summary>清空内部状态（例如手动锁定前台后重新开始统计）。</summary>
    public void Reset()
    {
        _recentEmits.Clear();
        _pendingPid = -1;
        _lastEmittedPid = -1;
        _lastEmitAtMs = long.MinValue / 4;
        IsFlapping = false;
    }

    private void PruneRecent(long nowMs)
    {
        while (_recentEmits.Count > 0 && nowMs - _recentEmits.Peek().AtMs >= _options.FlappingWindowMs)
        {
            _recentEmits.Dequeue();
        }
    }

    private bool HasAlternatingTargets()
    {
        var previous = int.MinValue;
        foreach (var (pid, _) in _recentEmits)
        {
            if (previous != int.MinValue && pid != previous)
            {
                return true;
            }

            previous = pid;
        }

        return false;
    }
}
