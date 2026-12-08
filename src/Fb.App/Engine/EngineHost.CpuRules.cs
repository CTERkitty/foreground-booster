using System.Globalization;
using Fb.Core;

namespace Fb.App.Engine;

/// <summary>
/// EngineHost 的「自定义规则」接线（T14）：白名单项 = <c>{ 程序, 运行核心, 效率模式 }</c>。
///
/// <para><b>生命周期（阶段①设计定稿，不是实施时自选）</b></para>
/// <list type="number">
///   <item>
///     <b>设</b> = 引擎 Start 的全量落地（<c>DecideAll</c>，命中规则的进程自动带上
///     <see cref="ProcessField.AffinityMask"/> 规则）+ 本文件这个 60 秒兜底定时器补"首次出现"
///     （引擎运行期间新启动、命中规则、但从不进前台的进程，全量落地那一轮看不见它们）。
///   </item>
///   <item>
///     <b>落地顺序</b>逐字复用既有的铁律：读原值 → <c>journal.RecordChange</c>（先落盘）→
///     Apply → 读回校验。本文件一行都没有绕过它 —— 它是把决策交给同一个
///     <see cref="ActionApplier"/>。
///   </item>
///   <item>
///     <b>恢复</b> = 复用既有的 <c>StopAndRestore</c> + <see cref="Restorer"/>，**一个字都没新写**：
///     亲和性就是一个可读可写的字段，恢复链本来就是按通用字段协议工作的。
///     所以"正常退出时恢复"自动成立（不另造机制）。
///   </item>
///   <item>
///     <b>不设独立总开关</b>：白名单本身就是开关（用户裁决）。清空规则集 = 整块功能关闭，
///     且决策路径上与引入前逐字一致。
///   </item>
/// </list>
///
/// <para>
/// <b>⛔ 约束 A —— 「不做维持」的边界（用户明确裁决，实施时不许越界）</b>
/// </para>
/// <para>
/// 60 秒兜底定时器**只对"首次出现"设一次**：某个进程实例在本会话第一次被看见时设一次核心，
/// 之后**永不重设**。程序自己把亲和性改回去、或第三方把它改掉，我们**都不追** ——
/// 否则这个定时器就变成了变相的"维持"（反复抢），而用户明确厌恶那个模式
/// （草案第 355 行：「真正被砍掉的是维持」，以及 L17 的裁决）。
/// </para>
/// <para>
/// 记录键是 <c>(pid, creationFileTime)</c> 而不是裸 pid：pid 会被复用，用裸 pid 会把
/// "新进程第一次出现"误判成"老进程已经设过"从而整段漏掉。
/// </para>
/// <para>
/// 唯一的例外是**用户自己改了配置**（<see cref="SaveCpuRules"/> 会清空记录）：
/// 那是用户的显式意图"让新规则生效"，重设一次正是他要的；这与"追着程序反复设"是两回事。
/// </para>
///
/// <para>
/// <b>⛔ 约束 C —— 效率模式「仅后台」是事件驱动，不是轮询</b>
/// </para>
/// <para>
/// 前后台判定完全复用既有的 <see cref="ForegroundTracker"/> 与 <c>OnForegroundChanged</c>：
/// 进程切到前台时 <see cref="PolicyEngine.Decide"/> 以 <see cref="PolicyRole.Foreground"/> 出决策，
/// <see cref="CpuRuleApplier.Rewrite"/> 把 EcoQoS 改写成"解除"；旧前台降回后台时以
/// <see cref="PolicyRole.Background"/> 出决策，改写成"压制"。**只有前后台真的变了才会算这一遍**。
/// </para>
/// <para>
/// 本文件的 60 秒定时器**不参与前后台判定**：它只在"首次出现"那一刻读一次当前角色，
/// 用于决定"这个新进程进来时该不该带效率模式"，之后就再也不看它了（见约束 A）。
/// </para>
/// </summary>
public sealed partial class EngineHost : IDisposable
{
    /// <summary>
    /// 兜底定时器的周期（秒）。T31 起 30 → 60：首见覆盖是"开机后陆续启动"的场景，60 秒粒度
    /// 完全够用；一次全机枚举约几十毫秒，减半频率等于省一半枚举开销。
    /// </summary>
    private const int CpuRuleTimerSeconds = 60;

    private readonly CpuRuleConfigStore _cpuRuleStore = new();

    /// <summary>
    /// 本会话已经为哪些**进程实例**设过运行核心。键 = <c>pid|creationFileTime</c>。
    /// 它存在的唯一理由就是约束 A：进去过就不再重设。
    /// </summary>
    private readonly HashSet<string> _cpuRuleApplied = new(StringComparer.Ordinal);

    private CpuRuleSet _cpuRules = CpuRuleSet.Empty;
    private Timer? _cpuRuleTimer;
    private int _cpuRuleRoundRunning;

    /// <summary>当前生效的自定义规则集（UI 与验收报告读它）。</summary>
    public CpuRuleSet CpuRules => Volatile.Read(ref _cpuRules);

    /// <summary>规则在磁盘上的位置（UI 的「打开配置文件」与报告都会打印它）。</summary>
    public string CpuRuleConfigPath => _cpuRuleStore.FilePath;

    /// <summary>
    /// 从 config.json 重新读规则。构造时调一次，UI 保存后不必再调（保存路径自己会更新内存值）。
    /// 读失败按空规则集处理，并落一条日志 —— 配置问题绝不让引擎起不来。
    /// </summary>
    private CpuRuleSet LoadCpuRules()
    {
        try
        {
            var result = _cpuRuleStore.Load();
            foreach (var note in result.Notes)
            {
                Log.Debug("event=cpu-rules-load-note " + note);
            }

            return result.RuleSet;
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Warn, "event=cpu-rules-load-failed ex=\"" + Log.Flatten(ex) + "\"");
            return CpuRuleSet.Empty;
        }
    }

    /// <summary>
    /// 保存规则：先落盘，成功后才换内存值并注入运行中的策略引擎。
    /// 写盘失败返回 false（UI 据此显示原因），且**内存值不变** —— 不让界面与配置文件不一致
    /// （与 <c>SettingsViewModel.ApplyThemeMode</c> 的既有口径一致）。
    /// </summary>
    public bool SaveCpuRules(IReadOnlyList<CpuRule>? rules)
    {
        var set = new CpuRuleSet(rules);
        if (!_cpuRuleStore.Save(set.Rules))
        {
            Log.WriteNow(LogLevel.Warn, "event=cpu-rules-save-failed path=" + _cpuRuleStore.FilePath);
            return false;
        }

        Volatile.Write(ref _cpuRules, set);
        lock (_gate)
        {
            _policy.CpuRules = set;
            // 规则变了 = 用户的显式意图"让新规则生效"：清掉"已设过"的记录，
            // 下一次兜底会把命中规则的进程重新按新规则设一遍。
            // 注意这不违反约束 A —— 约束 A 禁的是"程序自己改回去后我们追着重设"，
            // 而这里是用户改了配置，重设正是他要的。
            _cpuRuleApplied.Clear();
        }

        Log.Info("event=cpu-rules-saved count=" + set.Count + " " + set.Describe());
        return true;
    }

    private void StartCpuRuleTimer()
    {
        lock (_gate)
        {
            if (_cpuRuleTimer is not null)
            {
                return;
            }

            // 新一轮运行期：把"已设过"的记录清掉（上一轮的进程多半已经不在了，
            // 而清理依据是"本会话第一次看见"，会话重新开始就该重新记）。
            _cpuRuleApplied.Clear();
            _cpuRuleTimer = new Timer(
                _ => TryApplyCpuRulesFirstSight(),
                null,
                TimeSpan.FromSeconds(CpuRuleTimerSeconds),
                TimeSpan.FromSeconds(CpuRuleTimerSeconds));
        }
    }

    private void StopCpuRuleTimer()
    {
        Timer? timer;
        lock (_gate)
        {
            timer = _cpuRuleTimer;
            _cpuRuleTimer = null;
        }

        timer?.Dispose();
    }

    /// <summary>
    /// Start 全量落地之后，把"已经为本规则设过"的进程实例登记下来，
    /// 免得 60 秒兜底对同一批进程再读一遍（读回相同 → Unchanged → 不写，无害，但没必要）。
    /// </summary>
    private void MarkCpuRulesApplied(IReadOnlyList<PolicyDecision> decisions)
    {
        lock (_gate)
        {
            foreach (var decision in decisions)
            {
                if (decision.CpuRule is not null && !decision.IsSkipped)
                {
                    _cpuRuleApplied.Add(InstanceKey(decision.Pid, decision.Target.CreationFileTime));
                }
            }
        }
    }

    /// <summary>
    /// 兜底一拍：为"本会话第一次看见的、命中自定义规则的"进程实例做一次初始化。
    ///
    /// <para>
    /// **只做这一次**（约束 A）。用一个 <see cref="Interlocked"/> 单飞标记保证一轮没跑完时
    /// 下一拍直接让路（枚举 + 落地可能超过 60 秒，尤其在机器繁忙时）。
    /// </para>
    /// </summary>
    private void TryApplyCpuRulesFirstSight()
    {
        if (_disposed)
        {
            return;
        }

        var rules = CpuRules;
        if (rules.IsEmpty)
        {
            // 没规则就什么都不做：连进程枚举都不做（空规则集 = 功能关闭）。
            return;
        }

        ActionApplier? applier;
        IReadOnlySet<int>? onlyPids;
        PolicyEngine policy;
        ForegroundTracker? tracker;
        lock (_gate)
        {
            if (_state != EngineState.Running)
            {
                return;
            }

            applier = _applier;
            onlyPids = _onlyPids;
            policy = _policy;
            tracker = _tracker;
        }

        if (applier is null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _cpuRuleRoundRunning, 1) == 1)
        {
            return;
        }

        try
        {
            IReadOnlyList<ProcessSnapshot> all;
            try
            {
                all = ProcessEnumerator.EnumerateAll();
            }
            catch (Exception ex)
            {
                Log.WriteNow(LogLevel.Warn, "event=cpu-rules-enumerate-failed ex=\"" + Log.Flatten(ex) + "\"");
                return;
            }

            var foregroundPid = tracker?.Current?.Pid ?? 0;
            var applied = 0;
            var touched = 0;

            foreach (var snapshot in all)
            {
                if (State != EngineState.Running)
                {
                    break;
                }

                if (snapshot.Pid == Environment.ProcessId || !snapshot.Usable)
                {
                    continue;
                }

                // 验收作用域（--only-pids / FB_UI_ONLY_PIDS）必须被尊重：
                // 这条路径同样会写真实进程，作用域之外一律不碰（与自动清理同一口径）。
                if (onlyPids is { } scope && !scope.Contains(snapshot.Pid))
                {
                    continue;
                }

                var rule = rules.Match(snapshot.Name);
                if (rule is null)
                {
                    continue;
                }

                var key = InstanceKey(snapshot.Pid, snapshot.CreationFileTime);
                lock (_gate)
                {
                    if (!_cpuRuleApplied.Add(key))
                    {
                        continue; // 已设过 → 永不重设（约束 A）
                    }
                }

                var role = foregroundPid > 0 && snapshot.Pid == foregroundPid
                    ? PolicyRole.Foreground
                    : PolicyRole.Background;

                // 门禁照走：命中硬白名单（系统 / 反作弊 / 共存工具）、暂停中、作用域外一律跳过。
                // 这里复用 Decide 而不是自己判，是为了让"谁能被碰"只有**一处**定义。
                var decision = policy.Decide(snapshot, role, byPid: null, onlyPids: onlyPids);
                if (decision.IsSkipped || decision.CpuRule is null)
                {
                    continue;
                }

                // 只落地"自定义规则产出的"那几条：新进程还没被档位压制过，
                // 在这里顺手补一遍档位字段没有意义，也会让这条路径的职责变模糊。
                var owned = decision.Actions.Where(CpuRuleApplier.IsCustomRuleAction).ToArray();
                if (owned.Length == 0)
                {
                    continue;
                }

                var scoped = decision with { Actions = owned };
                var outcome = applier.Apply(scoped);
                applied += outcome.AppliedCount;
                touched++;
            }

            if (touched > 0)
            {
                Log.Info("event=cpu-rules-first-sight processes=" + touched + " applied=" + applied
                         + " rules=" + rules.Count + " scope=" + (onlyPids is null ? "all" : onlyPids.Count + "pids"));
            }
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=cpu-rules-first-sight-failed ex=\"" + Log.Flatten(ex) + "\"");
        }
        finally
        {
            Interlocked.Exchange(ref _cpuRuleRoundRunning, 0);
        }
    }

    /// <summary>进程实例的稳定键：pid 会被系统复用，所以必须带上创建时间。</summary>
    private static string InstanceKey(int pid, long creationFileTime) =>
        pid.ToString(CultureInfo.InvariantCulture) + "|" + creationFileTime.ToString(CultureInfo.InvariantCulture);
}
