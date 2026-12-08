using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;

namespace Fb.Core;

/// <summary>前台跟踪选项。默认值与 PLAN §3.5 对齐（去抖 250 ms、最小驻留 1.5 s、10 s flapping 窗口）。</summary>
public sealed class ForegroundTrackerOptions
{
    /// <summary>
    /// WinEvent hook 不可用时的兜底轮询间隔（T3 任务书：500 ms）。
    /// <para>T31 起 hook 注册成功后实际使用 <c>max(本值, 3000)</c>——hook 正常时兜底轮询只是漏事件
    /// 的保险，3 秒足够；降级（纯轮询）时钳回 <c>min(本值, 700)</c>，因为那时它是唯一感知路径。</para>
    /// </summary>
    public int PollIntervalMs { get; init; } = 500;

    /// <summary>
    /// worker 线程空闲时的等待粒度。T31 起 hook 事件会通过 <c>_wake</c> 信号**立即唤醒** worker
    /// （<see cref="OnWinEvent"/> 入队后 Set），本值只是"没有任何事件时的最长睡眠"，因此可以放大到
    /// 1 秒——空闲唤醒从每秒 40 次降到 1 次，事件响应路径不受影响。
    /// </summary>
    public int PumpTickMs { get; init; } = 1000;

    /// <summary>是否尝试 SetWinEventHook；false 表示纯轮询模式（用于诊断）。</summary>
    public bool UseWinEventHook { get; init; } = true;

    /// <summary>生效时是否额外用 ReadOne 取 name/path/sessionId（关掉则只有 pid + 创建时间）。</summary>
    public bool ResolveSnapshot { get; init; } = true;

    /// <summary>去抖 / 驻留 / flapping 参数。</summary>
    public ForegroundCoalescerOptions Coalescer { get; init; } = new();

    /// <summary>承载 UWP 应用的宿主进程名（PLAN §3.4：需要向下找真实应用子进程）。</summary>
    public string ApplicationFrameHostName { get; init; } = "applicationframehost";

    /// <summary>
    /// PLAN §3.4：GameBar / ShellExperienceHost 在前台时视为「无前台」，回落到上一次有效目标。
    /// 名字按 T2 约定：小写、不带 .exe。
    /// </summary>
    public IReadOnlySet<string> IgnoredHosts { get; init; } = DefaultIgnoredHosts;

    private static readonly IReadOnlySet<string> DefaultIgnoredHosts =
        new HashSet<string>(StringComparer.Ordinal) { "gamebar", "shellexperiencehost" };
}

/// <summary>
/// 一次"生效"的前台快照。<see cref="Target"/> 就是策略层要用的 <see cref="ProcessTarget"/>。
/// </summary>
public sealed class ForegroundInfo
{
    public int Pid { get; init; }

    /// <summary>进程创建时间（100 ns tick since 1601）；0 表示未能读到（不校验身份）。</summary>
    public long CreationFileTime { get; init; }

    /// <summary>小写、不带 .exe（T2 约定）；读不到时为 null。</summary>
    public string? Name { get; init; }

    public string? Path { get; init; }

    public int SessionId { get; init; } = -1;

    public IntPtr WindowHandle { get; init; }

    public string? WindowTitle { get; init; }

    /// <summary>窗口矩形覆盖所在监视器（容差见 <see cref="ForegroundInterop.FullscreenTolerancePx"/>）——PLAN §3.3 全屏启发式。</summary>
    public bool IsFullscreen { get; init; }

    /// <summary>前台窗口属于 ApplicationFrameHost 承载的 UWP，本记录已归到真实应用子进程。</summary>
    public bool IsUwpHostAttributed { get; init; }

    /// <summary>UWP 宿主 pid（仅 <see cref="IsUwpHostAttributed"/> 时有意义）。</summary>
    public int HostPid { get; init; }

    public DateTime SampledAtUtc { get; init; }

    /// <summary>策略层使用的目标（pid + 创建时间，用于 PID 复用防护）。</summary>
    public ProcessTarget Target => new(Pid, CreationFileTime);

    public string DisplayName => Name ?? "?";

    public override string ToString()
    {
        var builder = new StringBuilder(96);
        builder.Append("pid=").Append(Pid).Append(" name=").Append(DisplayName);
        if (SessionId >= 0)
        {
            builder.Append(" session=").Append(SessionId);
        }

        if (IsFullscreen)
        {
            builder.Append(" fullscreen");
        }

        if (IsUwpHostAttributed)
        {
            builder.Append(" uwp-host=").Append(HostPid);
        }

        if (!string.IsNullOrEmpty(WindowTitle))
        {
            builder.Append(" title=\"").Append(WindowTitle).Append('"');
        }

        return builder.ToString();
    }
}

/// <summary>前台切换事件参数。</summary>
public sealed class ForegroundChangedEventArgs : EventArgs
{
    public ForegroundChangedEventArgs(ForegroundInfo info, ForegroundInfo? previous)
    {
        Info = info;
        Previous = previous;
    }

    public ForegroundInfo Info { get; }

    public ForegroundInfo? Previous { get; }
}

/// <summary>
/// 前台进程跟踪器（T3）。
///
/// 结构：
/// * **pump 线程**（仅 hook 可用时）：在本线程注册 <c>SetWinEventHook(EVENT_SYSTEM_FOREGROUND)</c> 与
///   <c>EVENT_SYSTEM_MINIMIZESTART..MINIMIZEEND</c>，然后跑 <c>PeekMessageW</c> + <c>MsgWaitForMultipleObjectsEx</c>
///   的消息泵。<c>WINEVENT_OUTOFCONTEXT</c> 的回调由该线程的 <c>DispatchMessage</c> 触发，
///   回调里**只入队**（<see cref="ConcurrentQueue{T}"/>），绝不解析、不阻塞消息泵。
/// * **worker 线程**：消费事件队列、做 500 ms 兜底轮询、跑 <see cref="ForegroundCoalescer"/> 去抖，
///   生效时才 <c>ReadOne</c> 取快照并触发 <see cref="Changed"/>。
/// * hook 注册失败 → <see cref="HookRegistered"/> = false，pump 线程直接退出，worker 的轮询成为唯一路径
///   （降级方案，验收要求）。
///
/// <see cref="Changed"/> 在 worker 线程上同步触发：处理器必须快速返回（入队），不要在里面做写入。
/// </summary>
public sealed partial class ForegroundTracker : IDisposable
{
    private readonly ForegroundTrackerOptions _options;
    private readonly ForegroundCoalescer _coalescer;
    private readonly ConcurrentQueue<IntPtr> _rawEvents = new();
    private readonly ManualResetEventSlim _stop = new(false);
    private readonly ManualResetEventSlim _hookReady = new(false);

    /// <summary>
    /// WinEvent 回调入队后的"立即唤醒"信号（T31）：worker 的等待不再是纯超时——事件一到就返回，
    /// 消除「事件入队后还要等满一拍才被处理」的附加延迟。
    /// </summary>
    private readonly AutoResetEvent _wake = new(false);
    private readonly object _gate = new();

    /// <summary>当前生效的兜底轮询间隔（worker 读 / pump 写，T31 起 hook 成功后动态提升）。</summary>
    private long _pollIntervalMs;

    private Thread? _pumpThread;
    private Thread? _workerThread;
    private NativeMethods.WinEventDelegate? _callback; // 必须保活：GC 回收会让原生侧调进已释放内存
    private IntPtr _hookForeground;
    private IntPtr _hookMinimize;
    private volatile ForegroundInfo? _current;
    private volatile bool _disposed;

    private IntPtr _pendingWindow;
    private int _pendingUwpHostPid;
    private long _lastPollMs = long.MinValue / 4;

    private int _eventCount;
    private int _pollCount;
    private int _ignoredHostCount;
    private int _resolveFailures;
    private string? _lastError;

    public ForegroundTracker(ForegroundTrackerOptions? options = null)
    {
        _options = options ?? new ForegroundTrackerOptions();
        _coalescer = new ForegroundCoalescer(_options.Coalescer);
        _pollIntervalMs = _options.PollIntervalMs;
    }

    /// <summary>前台切换（已去抖）事件。</summary>
    public event EventHandler<ForegroundChangedEventArgs>? Changed;

    /// <summary>SetWinEventHook 是否注册成功；false 表示当前是轮询降级模式。</summary>
    public bool HookRegistered { get; private set; }

    /// <summary>最近一次生效的前台；尚未有有效前台时为 null。</summary>
    public ForegroundInfo? Current => _current;

    /// <summary>收到的原始 WinEvent 数量。</summary>
    public int EventCount => Volatile.Read(ref _eventCount);

    /// <summary>兜底轮询次数。</summary>
    public int PollCount => Volatile.Read(ref _pollCount);

    /// <summary>被 PLAN §3.4 忽略的宿主（GameBar / ShellExperienceHost）或本进程自身的次数。</summary>
    public int IgnoredHostCount => Volatile.Read(ref _ignoredHostCount);

    /// <summary>快照读取失败次数（不影响 pid 级别的跟踪）。</summary>
    public int ResolveFailureCount => Volatile.Read(ref _resolveFailures);

    /// <summary>去抖统计。</summary>
    public ForegroundCoalescer Coalescer => _coalescer;

    /// <summary>最近一次内部错误（诊断用，不影响主流程）。</summary>
    public string? LastError => _lastError;

    /// <summary>启动跟踪。幂等。</summary>
    public void Start()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_workerThread is not null)
            {
                return;
            }

            _workerThread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "fb-foreground-worker",
            };
            _workerThread.Start();

            if (_options.UseWinEventHook)
            {
                _pumpThread = new Thread(PumpLoop)
                {
                    IsBackground = true,
                    Name = "fb-foreground-pump",
                };
                _pumpThread.Start();
                _hookReady.Wait(2000);
            }
            else
            {
                _hookReady.Set();
            }
        }
    }

    /// <summary>停止跟踪（幂等）：唤醒两个线程并等它们退出，然后反注册 hook。</summary>
    public void Stop()
    {
        _stop.Set();
        var pump = _pumpThread;
        var worker = _workerThread;
        if (pump is not null && pump != Thread.CurrentThread)
        {
            pump.Join(2000);
        }

        if (worker is not null && worker != Thread.CurrentThread)
        {
            worker.Join(2000);
        }

        UnhookAll();
    }

    /// <summary>取当前前台目标；还没有有效前台时返回 false。</summary>
    public bool TryGetCurrent(out ForegroundInfo info)
    {
        var current = _current;
        if (current is null)
        {
            info = null!;
            return false;
        }

        info = current;
        return true;
    }

    /// <summary>立刻重新采样一次前台（测试与「手动刷新」用）。</summary>
    public void PollNow()
    {
        var hwnd = NativeMethods.GetForegroundWindow();
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        ResolveAndObserve(hwnd, Environment.TickCount64);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Stop();
        _stop.Dispose();
        _hookReady.Dispose();
        _wake.Dispose();
    }

    // ---------------------------------------------------------------- pump 线程

    private void PumpLoop()
    {
        try
        {
            _callback = OnWinEvent;
            const uint Flags = NativeMethods.WINEVENT_OUTOFCONTEXT | NativeMethods.WINEVENT_SKIPOWNPROCESS;
            _hookForeground = NativeMethods.SetWinEventHook(
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                NativeMethods.EVENT_SYSTEM_FOREGROUND,
                IntPtr.Zero,
                _callback,
                0,
                0,
                Flags);
            // 一个范围 hook 同时覆盖 MINIMIZESTART(0x16) 与 MINIMIZEEND(0x17)。
            _hookMinimize = NativeMethods.SetWinEventHook(
                ForegroundInterop.EVENT_SYSTEM_MINIMIZESTART,
                ForegroundInterop.EVENT_SYSTEM_MINIMIZEEND,
                IntPtr.Zero,
                _callback,
                0,
                0,
                Flags);

            HookRegistered = _hookForeground != IntPtr.Zero;
            if (HookRegistered)
            {
                // T31：hook 正常时兜底轮询只是漏事件保险，放宽到 ≥3s（worker 每 tick 都会查一次 _pollIntervalMs）。
                Volatile.Write(ref _pollIntervalMs, Math.Max(_options.PollIntervalMs, 3000));
            }
            else
            {
                _lastError = $"SetWinEventHook(EVENT_SYSTEM_FOREGROUND) failed: win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()}; 降级为 {_options.PollIntervalMs} ms 轮询";
                Volatile.Write(ref _pollIntervalMs, Math.Min(_options.PollIntervalMs, 700));
            }
        }
        catch (Exception ex)
        {
            _lastError = $"hook registration threw {ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            _hookReady.Set();
        }

        if (!HookRegistered)
        {
            return; // 轮询在 worker 上兜底，pump 线程无事可做
        }

        // 消息泵：WINEVENT_OUTOFCONTEXT 的事件只会在本线程 DispatchMessage 时送达。
        var handles = new[] { _stop.WaitHandle.SafeWaitHandle.DangerousGetHandle() };
        try
        {
            while (!_stop.IsSet)
            {
                DrainMessageQueue();
                ForegroundInterop.MsgWaitForMultipleObjectsEx(
                    1,
                    handles,
                    (uint)_options.PumpTickMs,
                    ForegroundInterop.QS_ALLINPUT,
                    ForegroundInterop.MWMO_INPUTAVAILABLE);
            }
        }
        catch (Exception ex)
        {
            // 消息泵坏掉绝不能带走整个进程：记下来、摘掉 hook，让 worker 的轮询成为唯一路径。
            HookRegistered = false;
            Volatile.Write(ref _pollIntervalMs, Math.Min(_options.PollIntervalMs, 700));
            _lastError = $"message pump failed ({ex.GetType().Name}: {ex.Message}); 降级为 {_options.PollIntervalMs} ms 轮询";
        }
        finally
        {
            UnhookAll();
        }
    }

    private void DrainMessageQueue()
    {
        // 单次预算：高事件率下也要定期回到 while 检查 _stop / 让出 CPU。
        var budget = 512;
        while (budget-- > 0 && ForegroundInterop.PeekMessageW(out var msg, IntPtr.Zero, 0, 0, ForegroundInterop.PM_REMOVE))
        {
            ForegroundInterop.TranslateMessage(ref msg);
            ForegroundInterop.DispatchMessageW(ref msg);
        }
    }

    /// <summary>WinEvent 回调：只入队 + 唤醒 worker（T31）。任何解析都在 worker 上做，保证消息泵不被拖住。</summary>
    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        Interlocked.Increment(ref _eventCount);
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        _rawEvents.Enqueue(hwnd);
        _wake.Set(); // T31：事件到达立即唤醒 worker，不再等满一拍
    }

    // -------------------------------------------------------------- worker 线程

    private void WorkerLoop()
    {
        _hookReady.Wait(3000);
        // T31：等待改为「_stop / _wake / 超时」三者任一——hook 事件（_wake.Set）会立即唤醒，
        // 空闲时仍按 PumpTickMs 睡眠。事件处理本身在每轮开头的 Step 里做。
        var waitHandles = new WaitHandle[] { _stop.WaitHandle, _wake };
        while (!_stop.IsSet)
        {
            var now = Environment.TickCount64;
            try
            {
                Step(now);
            }
            catch (Exception ex)
            {
                _lastError = $"{ex.GetType().Name}: {ex.Message}";
            }

            WaitHandle.WaitAny(waitHandles, _options.PumpTickMs);
        }
    }

    private void Step(long now)
    {
        // 1) 排空原始事件，只保留最后一个窗口。
        var latest = IntPtr.Zero;
        while (_rawEvents.TryDequeue(out var hwnd))
        {
            latest = hwnd;
        }

        if (latest != IntPtr.Zero)
        {
            ResolveAndObserve(latest, now);
        }

        // 2) 兜底轮询：hook 失效或漏事件时也能拿到正确前台。
        //    T31：间隔动态化——hook 成功 ≥3s（保险），降级 ≤700ms（唯一感知路径）。
        if (now - _lastPollMs >= Volatile.Read(ref _pollIntervalMs))
        {
            _lastPollMs = now;
            Interlocked.Increment(ref _pollCount);
            var foreground = NativeMethods.GetForegroundWindow();
            if (foreground != IntPtr.Zero)
            {
                ResolveAndObserve(foreground, now);
            }
        }

        // 3) 去抖 / 最小驻留 / flapping。
        var step = _coalescer.Tick(now);
        if (step.Emit)
        {
            Emit(step.Pid);
        }
    }

    private void ResolveAndObserve(IntPtr hwnd, long now)
    {
        if (!ForegroundInterop.IsWindow(hwnd))
        {
            return;
        }

        NativeMethods.GetWindowThreadProcessId(hwnd, out var hostPidRaw);
        if (hostPidRaw == 0)
        {
            return;
        }

        var hostPid = (int)hostPidRaw;
        var hostName = GetProcessName(hostPid);
        var pid = hostPid;
        var uwpHost = 0;

        if (string.Equals(hostName, _options.ApplicationFrameHostName, StringComparison.Ordinal))
        {
            // PLAN §3.4：ApplicationFrameHost 只是外壳，真实应用在子窗口的进程里。
            var child = FindUwpChildPid(hwnd, hostPid);
            if (child > 0)
            {
                uwpHost = hostPid;
                pid = child;
            }
        }

        var effectiveName = pid == hostPid ? hostName : GetProcessName(pid);

        if (pid == Environment.ProcessId)
        {
            Interlocked.Increment(ref _ignoredHostCount); // 自己（CLI 控制台窗口）不参与
            return;
        }

        if (effectiveName is not null && _options.IgnoredHosts.Contains(effectiveName))
        {
            // PLAN §3.4：GameBar / ShellExperienceHost 视为「无前台」，保留上一次有效目标。
            Interlocked.Increment(ref _ignoredHostCount);
            return;
        }

        _pendingWindow = hwnd;
        _pendingUwpHostPid = uwpHost;
        _coalescer.Observe(pid, now);
    }

    private void Emit(int pid)
    {
        var info = BuildInfo(pid, _pendingWindow, _pendingUwpHostPid);
        var previous = _current;
        _current = info;
        try
        {
            Changed?.Invoke(this, new ForegroundChangedEventArgs(info, previous));
        }
        catch (Exception ex)
        {
            // 订阅方异常不能打断跟踪线程。
            _lastError = $"Changed handler threw {ex.GetType().Name}: {ex.Message}";
        }
    }

    private ForegroundInfo BuildInfo(int pid, IntPtr hwnd, int uwpHostPid)
    {
        string? name = null;
        string? path = null;
        var sessionId = -1;
        long creationFileTime = 0;

        if (_options.ResolveSnapshot)
        {
            try
            {
                var snapshot = ProcessEnumerator.ReadOne(pid, includeIoPriority: false);
                name = string.IsNullOrEmpty(snapshot.Name) ? null : snapshot.Name;
                path = snapshot.Path;
                sessionId = snapshot.SessionId;
                creationFileTime = snapshot.CreationFileTime;
            }
            catch (Exception ex)
            {
                Interlocked.Increment(ref _resolveFailures);
                _lastError = $"ReadOne({pid}) threw {ex.GetType().Name}: {ex.Message}";
            }
        }

        if (string.IsNullOrEmpty(name))
        {
            name = GetProcessName(pid);
        }

        if (creationFileTime == 0 &&
            ProcessEnumerator.TryGetCreationTimeUtc(pid, out _, out var fileTime, out _))
        {
            creationFileTime = fileTime;
        }

        return new ForegroundInfo
        {
            Pid = pid,
            CreationFileTime = creationFileTime,
            Name = name,
            Path = path,
            SessionId = sessionId,
            WindowHandle = hwnd,
            WindowTitle = GetWindowTitle(hwnd),
            IsFullscreen = IsFullscreenWindow(hwnd),
            IsUwpHostAttributed = uwpHostPid > 0,
            HostPid = uwpHostPid,
            SampledAtUtc = DateTime.UtcNow,
        };
    }

    // ------------------------------------------------------------------ 小工具


    private void UnhookAll()
    {
        if (_hookForeground != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hookForeground);
            _hookForeground = IntPtr.Zero;
        }

        if (_hookMinimize != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hookMinimize);
            _hookMinimize = IntPtr.Zero;
        }
    }
}
