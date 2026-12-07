using Fb.Core;

namespace Fb.App.Engine;

/// <summary>EngineHost 的自动清理调度（间隔判定 / 门禁 / 单轮执行）。T12 从 EngineHost.cs 逐字搬迁，方法体与状态机语义逐字未改。</summary>
public sealed partial class EngineHost : IDisposable
{
    /// <summary>
    /// 门禁被挡下之后，宿主多久再试一次（分钟）。
    /// Timer 每 10 分钟检查一次。正常节拍下不会触发 3 分钟节流，保留该节流作为护栏。
    /// </summary>
    public const int AutoGateRetryMinutes = 3;

    /// <summary>自动清理定时检查间隔（分钟）。UI 和 CLI 涉及此间隔的文案一律引用此常量。</summary>
    public const int AutoCheckMinutes = 10;

    /// <summary>
    /// 最近一轮「定时清理检查」的快照（T9b）。null = 引擎开启后还没检查过。
    /// UI 每秒读一次，读不到写一半的状态（整体替换不可变 record）。
    /// </summary>
    public MemoryGateStatus? LastGateStatus => Volatile.Read(ref _lastGateStatus);

    private void StartAutoCleanTimer()
    {
        lock (_gate)
        {
            if (_autoTimer is not null)
            {
                return;
            }

            _nextAutoCheckUtc = null; // 新开一段运行期：第一次检查不必等节流点
            _autoCts = new CancellationTokenSource();
            _autoTimer = new Timer(_ => TryAutoClean(), null, TimeSpan.FromMinutes(AutoCheckMinutes), TimeSpan.FromMinutes(AutoCheckMinutes));
        }
    }

    private void StopAutoCleanTimer()
    {
        Timer? timer;
        CancellationTokenSource? cts;
        lock (_gate)
        {
            timer = _autoTimer;
            _autoTimer = null;
            cts = _autoCts;
            _autoCts = null;
        }

        timer?.Dispose();

        // 停引擎/退出时必须掐掉在途的一轮：门禁采样要 1 秒，期间用户可能已经点了"关闭并恢复"，
        // 恢复之后再修剪工作集没有意义（也不该动）。
        try { cts?.Cancel(); } catch (Exception) { /* 退出路径不抛 */ }
        cts?.Dispose();
    }

    /// <summary>
    /// 自动清理的一个 tick（Timer 回调 → 线程池，**不在 UI 线程**）。
    ///
    /// <para>T9b 起判定全部交给 Core：先 <see cref="MemoryCleanGate"/> 判
    /// "CPU 空闲 / 键鼠空闲 / 前台不是全屏游戏"，通过才由
    /// <see cref="MemoryCleanScheduler.RunScheduledAsync"/> 走"门禁 → 冷却 → 清理"。
    /// 这里只剩两件宿主责任：① 决定"这一拍该不该查"（阈值 / 间隔 / 节流）② 单飞。</para>
    /// </summary>
    private void TryAutoClean()
    {
        if (_disposed)
        {
            return;
        }

        AutoCleanSettings settings;
        try
        {
            settings = _settings.Current.ToAutoClean();
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=memclean-auto-settings-failed ex=\"" + Log.Flatten(ex) + "\"");
            return;
        }

        if (!settings.AnyEnabled)
        {
            return;
        }

        if (Interlocked.Exchange(ref _autoRoundRunning, 1) == 1)
        {
            // 上一轮还没跑完（门禁采样 + 清理），这次 tick 直接让路。
            return;
        }

        _ = Task.Run(() => RunAutoRoundAsync(settings));
    }

    private async Task RunAutoRoundAsync(AutoCleanSettings settings)
    {
        try
        {
            await AutoCleanOnceAsync(settings).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=memclean-auto-failed ex=\"" + Log.Flatten(ex) + "\"");
        }
        finally
        {
            Interlocked.Exchange(ref _autoRoundRunning, 0);
        }
    }

    /// <summary>一轮完整的定时清理检查：触发时机 → 门禁 → 冷却 → 清理。全程后台线程。</summary>
    private async Task AutoCleanOnceAsync(AutoCleanSettings settings)
    {
        var now = DateTime.UtcNow;

        if (_nextAutoCheckUtc is { } nextAllowed && now < nextAllowed)
        {
            return;
        }

        DateTime? last = _lastAutoCleanUtc;
        if (last is null)
        {
            try { last = _memStore.Load().LastRunUtc; } catch { last = null; }
        }

        // 触发时机（阈值 / 间隔）留在宿主：这是产品策略。
        // 冷却期不在这里判 —— T9 定的是「门禁 → 冷却 → 清理」，调用方再判一次冷却会让门禁永远轮不到。
        var sample = MemoryStatus.Sample();
        var thresholdDue = settings.ThresholdEnabled && sample.Ok && sample.LoadPercent >= settings.ThresholdPercent;
        var intervalDue = settings.IntervalEnabled
                          && (last is null || now - last.Value >= TimeSpan.FromMinutes(settings.IntervalMinutes));

        if (!thresholdDue && !intervalDue)
        {
            // 两个触发都没到（典型：间隔 240 分钟、刚清理过不到 4 小时）。
            // 这里**不跑门禁**——CPU 空闲率要 1 秒双采样，为"还没到点"付这个代价不值得。
            // 但必须落一条状态，否则 UI 会一直显示"还没有检查过"，用户以为功能没生效。
            DateTime? nextDue = null;
            if (settings.IntervalEnabled)
            {
                nextDue = (last ?? now).AddMinutes(settings.IntervalMinutes);
                if (nextDue <= now)
                {
                    nextDue = now;
                }
            }

            Volatile.Write(ref _lastGateStatus, new MemoryGateStatus(
                CheckedAtUtc: now,
                Executed: false,
                SkipReason: MemoryCleanScheduler.NotDueReason,
                Gate: null,
                NextCheckUtc: nextDue));
            return;
        }

        var triggerToken = thresholdDue ? MemoryCleanScheduler.ThresholdTrigger : MemoryCleanScheduler.IntervalTrigger;

        var config = _memStore.Load();
        var options = config.Options with
        {
            ThresholdPercent = settings.ThresholdPercent,
            IntervalMinutes = settings.IntervalMinutes,
        };

        var ct = _autoCts?.Token ?? CancellationToken.None;

        // 门禁：1 秒 CPU 双采样在 EvaluateAsync 内部丢给线程池；本方法已经在线程池上，
        // UI 线程自始至终不参与（任务书硬要求）。
        var gate = await MemoryCleanGate.EvaluateAsync(options, cancellationToken: ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested)
        {
            return;
        }

        // 会话日志只在"门禁已通过"时才建：被门禁挡下的轮次不该在「清理历史」里留一条空记录。
        var journal = gate.Decision
            ? MemoryCleanJournal.Create(appName: SnapshotPaths.AppFolderName, trigger: "ui-auto-" + triggerToken)
            : null;

        MemoryCleanResult result;
        try
        {
            // 把 gate 传进去：① 不重复采样 ② mem-clean-gate 的 jsonl 由 Core 自己写（字段不变）。
            var scheduler = new MemoryCleanScheduler(options, _memStore, _cleaner, lastRunUtc: last);
            result = await scheduler.RunScheduledAsync(
                dryRun: false,
                requestStandbyPurge: settings.PurgeLowPriorityStandby,
                journal: journal,
                onlyPids: _onlyPids,
                gate: gate,
                cancellationToken: ct).ConfigureAwait(false);
        }
        finally
        {
            if (journal is { IsClosed: false })
            {
                journal.Close("no-candidates");
            }
        }

        var executed = result.BlockedBy is null;
        if (executed)
        {
            // 冷却从这一刻重新起算。被挡下的轮次不碰 lastRunUtc（Core 已经不写，这里也别写）。
            _lastAutoCleanUtc = now;
        }

        _nextAutoCheckUtc = ComputeNextCheckUtc(now, settings, executed);
        Volatile.Write(ref _lastGateStatus, new MemoryGateStatus(
            CheckedAtUtc: now,
            Executed: executed,
            SkipReason: executed ? null : result.BlockedBy,
            Gate: gate,
            NextCheckUtc: _nextAutoCheckUtc));

        if (executed)
        {
            Log.Info("event=memclean-auto trigger=" + triggerToken
                     + " candidates=" + result.CandidateCount + " trimmed=" + result.TrimmedCount
                     + " userActive=" + result.UserActive + " " + gate.Describe());
            RaiseMemoryCleaned(result, triggerToken);
        }
        else
        {
            Log.Info("event=memclean-auto-skipped trigger=" + triggerToken
                     + " skipToken=" + (result.LastBlockedSkipToken ?? "?")
                     + " nextCheckUtc=" + (_nextAutoCheckUtc?.ToString("o") ?? "-")
                     + " " + gate.Describe());
        }
    }

    /// <summary>
    /// 下一次检查时间：被挡 / 冷却中 → 3 分钟后重试；执行过 → 定时模式下就是"间隔之后"；
    /// 纯阈值模式 → null（什么时候查取决于内存压力，不按钟点）。
    /// </summary>
    private static DateTime? ComputeNextCheckUtc(DateTime nowUtc, AutoCleanSettings settings, bool executed)
    {
        if (!executed)
        {
            return nowUtc.AddMinutes(AutoGateRetryMinutes);
        }

        return settings.IntervalEnabled ? nowUtc.AddMinutes(settings.IntervalMinutes) : null;
    }

    // ------------------------------------------------------------------
    // 启动兜底恢复（T4）
    // ------------------------------------------------------------------

    /// <summary>扫描默认目录里"没写完"的会话并回滚。App 启动时后台调用。</summary>

    // ------------------------------------------------------------------
    // M5（2026-11）：事件驱动的「游戏/全屏结束后清理一次」
    // ------------------------------------------------------------------

    /// <summary>
    /// 前台事件 → 事件驱动清理协调器（见 <see cref="AfterGameCleanCoordinator"/>）。
    /// 引擎未运行时为 null —— 这条路径与自动清理一样，只在引擎开启期间存在
    /// （前台跟踪器本身就是引擎的一部分，引擎关掉就没有"全屏事件"可听了）。
    /// </summary>
    private AfterGameCleanCoordinator? _afterGame;

    /// <summary>
    /// 接线：把 tracker 的前台事件喂给协调器。**只订阅、不采样**——全屏判定完全复用
    /// <see cref="ForegroundInfo.IsFullscreen"/>（它的唯一来源是 <c>ForegroundTracker.IsFullscreenWindow</c>），
    /// 本方法里没有任何窗口矩形比较。
    /// </summary>
    private void StartAfterGameWatch(ForegroundTracker tracker)
    {
        AfterGameCleanCoordinator coordinator;
        MemoryCleanConfig config;
        AutoCleanSettings settings;

        try
        {
            config = LoadMemoryConfig();
            settings = _settings.Current.ToAutoClean();
        }
        catch (Exception ex)
        {
            // 配置读不出来就不接线：这条路径是"锦上添花"，不该影响引擎启动。
            Log.WriteNow(LogLevel.Warn, "event=memclean-after-game-watch-failed ex=\"" + Log.Flatten(ex) + "\"");
            return;
        }

        lock (_gate)
        {
            if (_afterGame is not null)
            {
                return;
            }

            coordinator = new AfterGameCleanCoordinator(
                settings: config.AfterGame,
                // 保守档 = 自动档参数（thresholdMb=300 / maxProcesses=30）；激进档只留给手动路径。
                cleanOptions: config.Options,
                cleaner: _cleaner,
                // lastRunUtc 与自动/手动路径共用同一份：三条路径都算"一次真实清理"，
                // 否则 30 分钟最小间隔挡不住"手动清完 1 分钟后事件路径又来一次"。
                store: _memStore,
                onlyPids: _onlyPids,
                purgeStandby: settings.PurgeLowPriorityStandby,
                journalFactory: () => MemoryCleanJournal.Create(
                    appName: SnapshotPaths.AppFolderName,
                    trigger: "ui-" + AfterGameCleanStatus.TriggerToken),
                onOutcome: OnAfterGameOutcome);

            _afterGame = coordinator;
        }

        tracker.Changed += OnForegroundForAfterGame;

        Log.Info("event=memclean-after-game-watch state=on " + config.AfterGame.Describe()
                 + " profile=" + AfterGameCleanCoordinator.ConservativeProfileToken
                 + " standby=" + (settings.PurgeLowPriorityStandby ? "low-priority" : "off"));
    }

    /// <summary>停止接线：解绑事件、取消在途延迟。幂等（重复调用不会重复 Dispose）。</summary>
    private void StopAfterGameWatch(ForegroundTracker? tracker = null)
    {
        AfterGameCleanCoordinator? coordinator;
        lock (_gate)
        {
            coordinator = _afterGame;
            _afterGame = null;
        }

        if (tracker is not null)
        {
            try
            {
                tracker.Changed -= OnForegroundForAfterGame;
            }
            catch (Exception)
            {
                // 解绑失败不阻断停机路径。
            }
        }

        coordinator?.Dispose();
    }

    /// <summary>
    /// 前台事件 → 协调器。事件在 tracker 的 worker 线程上同步触发，这里必须极快返回
    /// （<see cref="AfterGameCleanCoordinator.Observe"/> 只做状态机，延迟与清理都在线程池上）。
    /// </summary>
    private void OnForegroundForAfterGame(object? sender, ForegroundChangedEventArgs e)
    {
        var coordinator = Volatile.Read(ref _afterGame);
        if (coordinator is null)
        {
            return;
        }

        var info = e.Info;
        coordinator.Observe(new ForegroundSample(
            Ok: true,
            Pid: info.Pid > 0 ? info.Pid : null,
            HostPid: info.HostPid > 0 ? info.HostPid : null,
            Detail: "tracker",
            IsFullscreen: info.IsFullscreen,
            FullscreenKnown: true));
    }

    /// <summary>协调器的每次结局回调：只有真清理了才抛 UI 事件，其余结局已经在 Core 的日志里留痕。</summary>
    private void OnAfterGameOutcome(AfterGameCleanStatus status)
    {
        if (status.Outcome != AfterGameCleanStatus.OutcomeCleaned || status.Result is null)
        {
            return;
        }

        RaiseMemoryCleaned(status.Result, AfterGameCleanStatus.TriggerToken);
    }
}
