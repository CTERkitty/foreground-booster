namespace Fb.Core;

/// <summary>
/// 「手动清理过于频繁」提醒的判据参数（T13）。
///
/// <para>
/// <b>为什么是这四个数</b>（每一条都对应一次真实的取舍）：
/// <list type="number">
///   <item><see cref="Window"/> = 10 分钟、<see cref="CountThreshold"/> = 3 次：判据是
///   <b>"短窗口内多次"</b>而不是"每次清理都提"，也不是"间隔过短"。用户对本产品的
///   手动激进档做了大幅增强（单次实测可释放 8 GB），一次两次正是他想要的效果，
///   在那种时候说教是噪音；但"10 分钟内清到第 3 次"已经不是尝鲜，而是"每次觉得卡就点一下"
///   的行为模式——那正是这条提醒要说话的时候。2 次不提示是刻意的：手滑点两下属于正常试用。</item>
///   <item><see cref="MinReleasedBytes"/> = 256 MB：只有**这次确实换出了可观内存**时才提。
///   这个提醒讲的是代价（清掉的缓存页下次要重新读盘），而这次没清出东西就意味着
///   本次几乎没有产生这个代价，此时开口只是叠加说教。</item>
///   <item><see cref="HoldAfterRemind"/> = 30 分钟：提醒一旦出现就<b>保持这么久的显示状态</b>，
///   期间再清理（哪怕单次释放量不够）不会把它抖没（避免"显示—消失—再显示"的闪烁），
///   而这段时间内也不再重新触发一遍。超过它且没有新的频繁清理，提醒自行消失
///   ——这是"不常驻"的落地方式：面板上的这块版面由行为决定，不由配置决定。</item>
/// </list>
/// </para>
///
/// <para>
/// <b>为什么不进 config.json</b>：本项目有"固定、不可调的产品策略常量"这一先例
/// （冷却期见 <see cref="MemoryCleanScheduler.CooldownMinutes"/>，UI 里明确写"固定，不可调"）。
/// 这条提醒属于同一类：它是一次性行为提示，不是需要长期调参的功能；每加一个配置键就多一份
/// 旧配置兼容面与文档负担。要改阈值时改这里的常量即可（判据全部集中在此类型，UI 不持有阈值）。
/// </para>
/// </summary>
public sealed record ManualCleanReminderOptions
{
    /// <summary>窗口：最近这么多分钟内的手动清理一起计数。</summary>
    public const int DefaultWindowMinutes = 10;

    /// <summary>窗口内手动清理达到这个次数（含本次）才算"频繁"。</summary>
    public const int DefaultCountThreshold = 3;

    /// <summary>本次至少释放这么多 MB 才认为"代价真的发生了"。</summary>
    public const int DefaultMinReleasedMb = 256;

    /// <summary>提醒出现后保持显示的时长。</summary>
    public const int DefaultHoldMinutes = 30;

    public static ManualCleanReminderOptions Default { get; } = new();

    public TimeSpan Window { get; init; } = TimeSpan.FromMinutes(DefaultWindowMinutes);

    public int CountThreshold { get; init; } = DefaultCountThreshold;

    public long MinReleasedBytes { get; init; } = DefaultMinReleasedMb * 1024L * 1024L;

    public TimeSpan HoldAfterRemind { get; init; } = TimeSpan.FromMinutes(DefaultHoldMinutes);
}

/// <summary>
/// 一次判定的完整结果。分成三个布尔项而不是只给一个 <c>Show</c>：测试与"事后问为什么提/不提"
/// 都能直接看到是窗口这一条没过还是释放量那一条没过。
/// </summary>
/// <param name="Show">本次判定完成后，提醒是否应当出现在界面上。</param>
/// <param name="CountInWindow">窗口内（含本次）的手动清理次数。</param>
/// <param name="WindowSatisfied">窗口内的次数达到阈值。</param>
/// <param name="ReleasedSatisfied">本次释放量达到门槛。</param>
/// <param name="HeldFromEarlierRemind">本次是靠"上一次提醒的保持期"显示的（不是本次新触发）。</param>
public readonly record struct ManualCleanReminderDecision(
    bool Show,
    int CountInWindow,
    bool WindowSatisfied,
    bool ReleasedSatisfied,
    bool HeldFromEarlierRemind);

/// <summary>
/// 「频繁手动清理」提醒的判据（T13）。
///
/// <para>
/// <b>只吃两个输入</b>：手动清理发生的时刻、以及这一次的释放量（
/// <see cref="MemoryCleanResult.TotalReleasedBytes"/>，即用户在结果里看到的那一个数）。
/// 自动清理（阈值 / 定时 / 退出游戏后）**不参与**计数——本条提醒针对的是用户反复手动的行为，
/// 自动路径的频率由门禁与冷却期（见 <see cref="MemoryCleanScheduler.CooldownMinutes"/>）决定，与他无关。
/// </para>
///
/// <para>
/// <b>文案为什么在这个类型里</b>：<see cref="Text"/> 是用户逐字指定的原文，必须与需求一字不差。
/// Fb.Tests 只引用 Fb.Core，所以字面量放在这里，测试才能对它做逐字断言；
/// 呈现层（<c>Fb.App.Engine.UiText</c>）**转发**同一个常量，全项目只有这一份字面量
/// （与 <c>MemoryCleanJournal.SchemaTag</c> 引用 <c>FileSnapshotJournal.SchemaTag</c> 同一个道理）。
/// </para>
///
/// <para>
/// <b>线程安全</b>：判据状态用一把锁护住。当前唯一调用方是 UI 线程（内存面板），
/// 但判据本身没有理由绑死在某个线程上。
/// </para>
/// </summary>
public sealed class ManualCleanReminder
{
    /// <summary>
    /// 触发频繁清理提醒时给用户看的原文。
    /// <b>这一行是需求原文，逐字使用：不得改写、不得润色、不得调整标点、不得加"温馨提示"之类的包装。</b>
    /// </summary>
    public const string Text = "频繁的手动清理内存并不一定提升流畅度，反而因为要回写重读导致系统卡顿";

    /// <summary>时间戳队列的上限（防御时钟回拨等异常输入把队列撑大）。</summary>
    private const int MaxTrackedCleans = 64;

    private readonly object _gate = new();
    private readonly ManualCleanReminderOptions _options;
    private readonly List<DateTime> _manualCleans = new();
    private DateTime? _lastRemindUtc;

    public ManualCleanReminder(ManualCleanReminderOptions? options = null)
        => _options = options ?? ManualCleanReminderOptions.Default;

    public ManualCleanReminderOptions Options => _options;

    /// <summary>
    /// 记录一次**手动**清理并给出本次判定。参数全部由调用方传入（本类型不读时钟），
    /// 所以判据可以用固定时刻测到边界上。
    /// </summary>
    public ManualCleanReminderDecision Observe(DateTime nowUtc, long releasedBytes)
    {
        lock (_gate)
        {
            _manualCleans.Add(nowUtc);
            TrimWindow(nowUtc);

            var count = _manualCleans.Count;
            var windowOk = count >= _options.CountThreshold;
            var releasedOk = releasedBytes >= _options.MinReleasedBytes;

            if (windowOk && releasedOk)
            {
                _lastRemindUtc = nowUtc;
                return new ManualCleanReminderDecision(true, count, windowOk, releasedOk, HeldFromEarlierRemind: false);
            }

            // 没到触发条件：如果上一次提醒还在保持期内，继续显示（否则用户会看到提示闪一下又没了）。
            var held = IsHolding(nowUtc);
            return new ManualCleanReminderDecision(held, count, windowOk, releasedOk, HeldFromEarlierRemind: held);
        }
    }

    /// <summary>
    /// 只读判定：此刻是否仍应显示提醒。给呈现层的**每秒刷新**用——
    /// 长时间没有再手动清理时，提示自行消失（"不常驻"靠它落地）。
    /// </summary>
    public bool ShouldShow(DateTime nowUtc)
    {
        lock (_gate)
        {
            return IsHolding(nowUtc);
        }
    }

    private bool IsHolding(DateTime nowUtc)
        => _lastRemindUtc is { } last && nowUtc - last < _options.HoldAfterRemind;

    /// <summary>丢掉窗口外的时间戳；顺带压住队列长度上限（时钟回拨时窗口比较会全部保留）。</summary>
    private void TrimWindow(DateTime nowUtc)
    {
        var cutoff = nowUtc - _options.Window;
        _manualCleans.RemoveAll(token => token < cutoff);

        if (_manualCleans.Count > MaxTrackedCleans)
        {
            _manualCleans.RemoveRange(0, _manualCleans.Count - MaxTrackedCleans);
        }
    }
}
