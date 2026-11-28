namespace Fb.Core;

/// <summary>
/// 「前台抖动进程」自动识别参数。所有时间都是调用方传入的单调毫秒（<see cref="Environment.TickCount64"/>），
/// 本类不含计时器、不读系统状态，纯逻辑可单测。
/// </summary>
/// <remarks>
/// 为什么需要这套规则：有些常驻程序会每隔几秒把自己顶成前台再退回去（互联工具、远程桌面、
/// 带隐藏窗口的 Electron 应用……）。每顶一次，引擎就要把新前台压上去、把旧前台降回来，
/// 一次切换写 6 条记录、每条都 FlushFileBuffers。这类进程既不是用户在用的东西，也不值得
/// 为它来回改属性，所以按「行为」而不是按「进程名」把它认出来，认出来之后整段跳过。
/// <para>按行为识别的好处是**不绑定具体软件**：换台电脑、换成别的同类工具，规则一样生效。</para>
/// </remarks>
public sealed class ForegroundJitterOptions
{
    /// <summary>观察窗口：只统计这么久之内的「进入前台」记录。</summary>
    public int WindowMs { get; init; } = 60_000;

    /// <summary>窗口内进入前台达到这么多次，才可能是抖动源。</summary>
    /// <remarks>取 5 而不是 3：正常的 Alt+Tab 来回切几次不该被误判。</remarks>
    public int HitsToFlag { get; init; } = 5;

    /// <summary>平均停留时长短于这个值，才算「一闪而过」。</summary>
    /// <remarks>取 6 秒：真人把一个窗口切到前台通常要看更久；抖动源往往 1~5 秒就被顶掉。</remarks>
    public int ShortDwellMs { get; init; } = 6_000;

    /// <summary>判定为抖动源之后，跳过它多久（到期自动解除，不持久化）。</summary>
    public int BanMs { get; init; } = 300_000;

    /// <summary>同时跟踪的 pid 上限，超过就整体清空（防止长时间运行时字典无限长）。</summary>
    public int TrackCapacity { get; init; } = 512;
}

/// <summary>一次「某 pid 停留在前台」的结算结果。</summary>
public readonly record struct JitterVerdict(bool Skip, string? Reason)
{
    /// <summary>正常处理。</summary>
    public static readonly JitterVerdict Pass = new(false, null);
}

/// <summary>
/// 前台抖动源的自动识别与临时跳过（见 <see cref="ForegroundJitterOptions"/> 的说明）。
///
/// 用法：每次收到前台变化事件，先调 <see cref="Observe"/>；返回 <c>Skip=true</c> 表示
/// 「这一趟什么都别做」——不压制它、也不为它降回旧前台。
/// </summary>
public sealed class ForegroundJitterGuard
{
    private readonly ForegroundJitterOptions _options;

    /// <summary>每个 pid 最近的「进入前台」记录（含该次停留时长，结算时才知道）。</summary>
    private readonly Dictionary<int, List<Visit>> _visits = new();

    /// <summary>被判定为抖动源、且仍在跳过期内的 pid → 到期时刻。</summary>
    private readonly Dictionary<int, long> _suppressedUntil = new();

    private int _currentPid = -1;
    private long _currentSinceMs;

    public ForegroundJitterGuard(ForegroundJitterOptions? options = null)
    {
        _options = options ?? new ForegroundJitterOptions();
    }

    /// <summary>累计判定出的抖动源个数（同一个 pid 每次重新判定都会 +1，用于日志与自检）。</summary>
    public int FlaggedCount { get; private set; }

    /// <summary>观察一次前台变化，返回这一趟该不该整体跳过。</summary>
    /// <param name="pid">新的前台进程 pid（&lt;= 0 表示没有前台）。</param>
    /// <param name="nowMs">单调毫秒（<see cref="Environment.TickCount64"/>）。</param>
    /// <param name="userActive">最近几秒内是否有人按键/点鼠标。为 true 时不判定 —— 用户自己在切换，不算抖动。</param>
    public JitterVerdict Observe(int pid, long nowMs, bool userActive)
    {
        SettlePrevious(nowMs);

        _currentPid = pid > 0 ? pid : -1;
        _currentSinceMs = nowMs;

        if (pid <= 0)
        {
            return JitterVerdict.Pass;
        }

        if (IsSuppressed(pid, nowMs))
        {
            return new JitterVerdict(true, "already-flagged");
        }

        if (userActive)
        {
            // 有键鼠输入：这是用户自己在切，不判抖动，并把该 pid 的历史清掉，
            // 免得「用户切换」的样本把真正的抖动源特征稀释掉（反之亦然）。
            return JitterVerdict.Pass;
        }

        if (!IsJittery(pid, nowMs))
        {
            return JitterVerdict.Pass;
        }

        _suppressedUntil[pid] = nowMs + _options.BanMs;
        FlaggedCount++;
        return new JitterVerdict(true, "flagged");
    }

    /// <summary>该 pid 现在是否在跳过期内。</summary>
    public bool IsSuppressed(int pid, long nowMs)
    {
        if (!_suppressedUntil.TryGetValue(pid, out var until))
        {
            return false;
        }

        if (nowMs < until)
        {
            return true;
        }

        _suppressedUntil.Remove(pid);
        return false;
    }

    /// <summary>当前仍在跳过期内的 pid 列表（供界面/日志展示）。</summary>
    public IReadOnlyList<int> SuppressedPids(long nowMs)
    {
        var result = new List<int>(_suppressedUntil.Count);
        foreach (var pair in _suppressedUntil)
        {
            if (nowMs < pair.Value)
            {
                result.Add(pair.Key);
            }
        }

        return result;
    }

    /// <summary>清空所有统计与跳过记录（引擎重启、用户改白名单后调用）。</summary>
    public void Reset()
    {
        _visits.Clear();
        _suppressedUntil.Clear();
        _currentPid = -1;
        _currentSinceMs = 0;
        FlaggedCount = 0;
    }

    private void SettlePrevious(long nowMs)
    {
        if (_currentPid <= 0 || nowMs <= _currentSinceMs)
        {
            return;
        }

        if (_visits.Count >= _options.TrackCapacity)
        {
            _visits.Clear();
        }

        if (!_visits.TryGetValue(_currentPid, out var list))
        {
            list = new List<Visit>(8);
            _visits[_currentPid] = list;
        }

        list.Add(new Visit(_currentSinceMs, nowMs - _currentSinceMs));
        Prune(list, nowMs);
    }

    private void Prune(List<Visit> list, long nowMs)
    {
        var cut = nowMs - _options.WindowMs;
        var drop = 0;
        while (drop < list.Count && list[drop].EnterMs < cut)
        {
            drop++;
        }

        if (drop > 0)
        {
            list.RemoveRange(0, drop);
        }
    }

    private bool IsJittery(int pid, long nowMs)
    {
        if (!_visits.TryGetValue(pid, out var list) || list.Count == 0)
        {
            return false;
        }

        Prune(list, nowMs);

        // 当前这一次还停在它上面（尚未结算停留时长），按「一次进行中」计入次数。
        if (list.Count + 1 < _options.HitsToFlag)
        {
            return false;
        }

        long sum = 0;
        foreach (var visit in list)
        {
            sum += visit.DwellMs;
        }

        return sum / list.Count < _options.ShortDwellMs;
    }

    private readonly record struct Visit(long EnterMs, long DwellMs);
}
