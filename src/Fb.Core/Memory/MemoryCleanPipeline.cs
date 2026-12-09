using System.Diagnostics;

namespace Fb.Core;

/// <summary>
/// 一个步骤的"用例回调"返回值：原始状态码 + 可选说明 + 可选的状态覆盖。
///
/// <para>
/// <see cref="Override"/> 只给两种情况用：一个是"没候选可剪"（不是 native 结局，
/// 硬塞一个假状态码就变成编数字），另一个是调用方明确知道该记 <c>Skipped</c>。
/// 其余一律由 <see cref="MemoryStepClassifier"/> 按 <see cref="Status"/> 判定。
/// </para>
/// </summary>
internal readonly record struct MemoryStepExecution(
    int Status,
    string? Detail = null,
    MemoryStepState? Override = null)
{
    public static MemoryStepExecution Ok(string? detail = null) => new(0, detail);

    public static MemoryStepExecution Of(int status, string? detail = null) => new(status, detail);

    public static MemoryStepExecution Skipped(string detail) => new(0, detail, MemoryStepState.Skipped);

    public static MemoryStepExecution Cancelled(string detail) => new(0, detail, MemoryStepState.Cancelled);
}

/// <summary>一次流水线运行的完整账目。</summary>
internal sealed record MemoryCleanPipelineReport(
    IReadOnlyList<MemoryStepResult> Steps,
    bool GameProtected,
    bool EscalatedToGameProtection,
    int PlannedSteps,
    int ExpectedSteps,
    bool Cancelled);

/// <summary>
/// 清理流水线：**顺序**的唯一定义处。
///
/// <para><b>顺序（standby 必须最后，这条不能动）</b>：</para>
/// <code>
///   ① CombinePages     合并物理页
///   ② WorkingSets      清工作集（保守档逐个进程 TrimWorkingSet；激进档先一条全局命令）
///   ③ FileCache        系统文件缓存
///   ④ RegistryCache    注册表缓存            ← 只有激进档的计划有这一步（M8）
///   ⑤ ModifiedPages    脏页刷写
///   ⑥ StandbyLists     standby 清理  ← 永远最后
/// </code>
///
/// <list type="number">
///   <item>为什么 standby 最后：standby list 装的是"被读过、但当前没人用"的文件页。
///   前面任何一步（清工作集、清文件缓存、刷脏页）都会**产生新的** standby 页。
///   如果先清 standby，后面几步造出来的那些就全留下了——前面的工作白做。
///   放到最后，前面所有步骤的产出才累积到同一次清空里。</item>
///   <item>这也顺手修掉了旧实现的顺序错误：那时 standby 清理写在"采完 after 读数"**之后**，
///   于是结果里的 <c>After</c> / <c>SystemDeltaBytes</c> 从头到尾都没反映过 standby 的效果。</item>
///   <item>每步 <b>失败/不支持/无权限都不中断整轮</b>——一个动作做不了，其它动作照样做，
///   而且每步的结局逐个记录，不笼统报"清理完成"。</item>
/// </list>
///
/// <para><b>全屏（游戏）降级</b>：每一步执行前都重新问一次"现在前台是不是全屏"。
/// 一旦是，整份计划立刻替换成 <see cref="MemoryCleanStep.ManagedHeap"/> 一步
/// （只回收本进程托管堆），<b>绝不再做任何全局清理</b>。已经执行过的步骤如实保留在
/// <see cref="MemoryCleanPipelineReport.Steps"/> 里，并用
/// <see cref="MemoryCleanPipelineReport.EscalatedToGameProtection"/> 标记"中途降级的"。
/// 于是结果里能看出"原本计划 5 步，因检测到游戏降级为 1 步"
/// （<see cref="MemoryCleanPipelineReport.PlannedSteps"/> vs
/// <see cref="MemoryCleanPipelineReport.ExpectedSteps"/>）。</para>
///
/// <para><b>等待</b>：<see cref="MemoryCleanStep.ModifiedPages"/> 成功后单独等
/// <see cref="ModifiedPagesSettleMs"/>（脏页写盘要时间）；全部步骤结束后等
/// <see cref="FinalSettleMs"/> 再采样。等待是可取消的——带 <see cref="CancellationToken"/> 时
/// 用 <c>WaitHandle.WaitOne</c>，取消信号会立刻唤醒，而不是傻等满整段。</para>
///
/// <para><b>dry-run</b>：不执行任何回调、不等待、不探测、不落盘，只按**本次计划**逐个产出
/// <c>Skipped("dry-run")</c> 的步骤记录（保守档 5 条、激进档 6 条）。</para>
/// </summary>
internal sealed class MemoryCleanPipeline
{
    /// <summary>
    /// **默认（保守档）**计划。<b>standby 排在最后的原因见类型注释。</b>
    ///
    /// <para>
    /// <b>激进档不用这一份</b>：用 <see cref="AggressiveSteps"/>（多一步
    /// <see cref="MemoryCleanStep.RegistryCache"/>）。两条路径由
    /// <see cref="PlanFor"/> 唯一映射，调用方不许自己拼计划。
    /// </para>
    /// </summary>
    public static readonly IReadOnlyList<MemoryCleanStep> OrderedSteps = new[]
    {
        MemoryCleanStep.CombinePages,
        MemoryCleanStep.WorkingSets,
        MemoryCleanStep.FileCache,
        MemoryCleanStep.ModifiedPages,
        MemoryCleanStep.StandbyLists,
    };

    /// <summary>
    /// **激进档（只给手动路径）**计划：在 <see cref="MemoryCleanStep.FileCache"/> 与
    /// <see cref="MemoryCleanStep.ModifiedPages"/> 之间多一步
    /// <see cref="MemoryCleanStep.RegistryCache"/>（M8，2026-11）。
    ///
    /// <list type="number">
    ///   <item><b>为什么插在这个位置</b>：与竞品六步流水线的顺序一致——先把"各类缓存"清完
    ///   （文件缓存 → 注册表缓存），再刷脏页（脏页刷写会产生新的待命页），最后清待命列表。
    ///   待命列表仍必须最后，理由与保守档相同（前面每一步都会产生新的待命页）。</item>
    ///   <item><b>为什么只有它多这一步</b>：注册表缓存那一步的实际释放路径没有权威文档，
    ///   收益不可预估，而它同样需要特权、同样可能失败。<b>自动路径不该承担这种不确定性</b>——
    ///   用户没在场时"多做一步可能没效果的动作"只会多一个失败项。</item>
    ///   <item>注意 <see cref="MemoryCleanStep.WorkingSets"/> 也在这份计划里，但它在两档下的**实现不同**
    ///   （激进档先走全局 <c>cmd=2</c>），那由 <see cref="MemoryCleaner"/> 的调用点决定，不在这里表达。</item>
    /// </list>
    /// </summary>
    public static readonly IReadOnlyList<MemoryCleanStep> AggressiveSteps = new[]
    {
        MemoryCleanStep.CombinePages,
        MemoryCleanStep.WorkingSets,
        MemoryCleanStep.FileCache,
        MemoryCleanStep.RegistryCache,
        MemoryCleanStep.ModifiedPages,
        MemoryCleanStep.StandbyLists,
    };

    /// <summary>
    /// 档位 → 计划（**唯一**映射）。保守档（含一切没显式传档位的既有调用方）得到 5 步，
    /// 激进档得到 6 步（多一步注册表缓存）。
    /// </summary>
    public static IReadOnlyList<MemoryCleanStep> PlanFor(MemoryCleanProfile profile) => profile switch
    {
        MemoryCleanProfile.Aggressive => AggressiveSteps,
        // T38：仅待命页档只跑 standby 一步 —— 一个进程都不碰，也不碰文件缓存/注册表缓存/脏页。
        MemoryCleanProfile.StandbyOnly => StandbyOnlySteps,
        _ => OrderedSteps,
    };

    /// <summary>仅待命页档的计划：只有 standby 一步（T38）。</summary>
    public static readonly IReadOnlyList<MemoryCleanStep> StandbyOnlySteps = new[]
    {
        MemoryCleanStep.StandbyLists,
    };

    /// <summary>脏页刷写成功后单独等待的毫秒数（写盘要时间）。</summary>
    public const int ModifiedPagesSettleMs = 500;

    /// <summary>全部步骤结束后、采集"清理后"读数之前等待的毫秒数。</summary>
    public const int FinalSettleMs = 400;

    private static readonly IReadOnlyList<MemoryCleanStep> ManagedHeapOnly = new[] { MemoryCleanStep.ManagedHeap };

    private readonly Func<MemoryCleanStep, MemoryStepExecution> _execute;
    private readonly Func<bool> _gamePresent;
    private readonly Action<int> _wait;
    private readonly CancellationToken _cancellation;
    private readonly Action<MemoryCleanStep>? _onIntent;
    private readonly Action<MemoryStepResult>? _onStepResult;
    private readonly IReadOnlyList<MemoryCleanStep> _plannedSteps;

    /// <param name="execute">真正执行一步；由 <see cref="MemoryCleaner"/> 提供（它才知道候选与 journal）。</param>
    /// <param name="gamePresent">"现在前台是不是全屏"。默认复用 <see cref="ForegroundProbe.IsForegroundFullscreen"/>。</param>
    /// <param name="wait">等待实现（测试注入零等待）。</param>
    /// <param name="cancellationToken">取消令牌；等待会响应它。</param>
    /// <param name="onIntent">执行前的意图落盘钩子（dry-run 不调用）。</param>
    /// <param name="onStepResult">每步出结果后的落盘钩子（dry-run 不调用）。</param>
    /// <param name="steps">
    /// 这次要跑的计划，默认 <see cref="OrderedSteps"/>（保守档）。
    /// <see cref="MemoryCleaner.Clean"/> 按档位传 <see cref="PlanFor"/> 的结果；
    /// 默认值保持 5 步，于是"忘了传"的调用方拿到的仍然是最保守的那一份。
    /// </param>
    public MemoryCleanPipeline(
        Func<MemoryCleanStep, MemoryStepExecution> execute,
        Func<bool>? gamePresent = null,
        Action<int>? wait = null,
        CancellationToken cancellationToken = default,
        Action<MemoryCleanStep>? onIntent = null,
        Action<MemoryStepResult>? onStepResult = null,
        IReadOnlyList<MemoryCleanStep>? steps = null)
    {
        _execute = execute;
        _gamePresent = gamePresent ?? ForegroundProbe.IsForegroundFullscreen;
        _wait = wait ?? (static ms => Thread.Sleep(ms));
        _cancellation = cancellationToken;
        _onIntent = onIntent;
        _onStepResult = onStepResult;
        _plannedSteps = steps ?? OrderedSteps;
    }

    public MemoryCleanPipelineReport Run(bool dryRun = false)
    {
        var steps = new List<MemoryStepResult>(_plannedSteps.Count);

        if (dryRun)
        {
            // dry-run 绝无副作用：不执行、不等待、不探测、不落盘。
            foreach (var step in _plannedSteps)
            {
                steps.Add(new MemoryStepResult(
                    MemoryStepResult.NameOf(step),
                    MemoryStepState.Skipped,
                    0,
                    0,
                    "dry-run"));
            }

            return new MemoryCleanPipelineReport(steps, false, false, _plannedSteps.Count, _plannedSteps.Count, false);
        }

        var planned = _plannedSteps.Count;
        var expected = planned;
        var plan = _plannedSteps;
        var gameProtected = false;
        var escalated = false;
        var cancelled = false;

        for (var index = 0; index < plan.Count; index++)
        {
            if (!MayContinue())
            {
                cancelled = true;
                break;
            }

            // 每一步执行前重新检查：用户可能在上一秒把游戏启动起来。
            if (!gameProtected && GamePresent())
            {
                gameProtected = true;
                escalated = steps.Count > 0;
                plan = ManagedHeapOnly;
                expected = ManagedHeapOnly.Count;
                index = -1;
                continue;
            }

            var step = plan[index];

            // 先落盘"我打算做什么"，再执行（崩溃时文件里留下意图）。
            Notify(_onIntent, step);

            if (!MayContinue())
            {
                cancelled = true;
                break;
            }

            var watch = Stopwatch.StartNew();
            MemoryStepExecution execution;
            try
            {
                execution = _execute(step);
            }
            catch (Exception ex)
            {
                // 一个步骤抛异常不中断整轮——与进程级"一个进程失败不中断整轮"同一条铁律。
                execution = new MemoryStepExecution(
                    MemoryNativeMethods.StatusInvalidDeviceRequest,
                    "threw:" + ex.GetType().Name);
            }

            watch.Stop();

            var state = execution.Override ?? MemoryStepClassifier.Classify(execution.Status);
            var result = new MemoryStepResult(
                MemoryStepResult.NameOf(step),
                state,
                execution.Status,
                watch.ElapsedMilliseconds,
                execution.Detail ?? DefaultDetail(state, execution.Status));

            steps.Add(result);
            Notify(_onStepResult, result);

            // 这一步执行期间游戏起来了：立刻切降级，不做剩下的全局动作。
            if (!gameProtected && GamePresent())
            {
                gameProtected = true;
                escalated = true;
                plan = ManagedHeapOnly;
                expected = ManagedHeapOnly.Count;
                index = -1;
                continue;
            }

            if (step == MemoryCleanStep.ModifiedPages && result.Ok && !Pause(ModifiedPagesSettleMs))
            {
                cancelled = true;
                break;
            }
        }

        if (!cancelled && !Pause(FinalSettleMs))
        {
            cancelled = true;
        }

        return new MemoryCleanPipelineReport(steps, gameProtected, escalated, planned, expected, cancelled);
    }

    /// <summary>"现在前台是不是全屏"。谓词抛异常时按**在游戏中**处理（保守：宁可少清理）。</summary>
    private bool GamePresent()
    {
        try
        {
            return _gamePresent();
        }
        catch (Exception)
        {
            return true;
        }
    }

    private bool MayContinue() => !_cancellation.IsCancellationRequested;

    /// <summary>
    /// 可取消等待。带取消令牌时用 <c>WaitHandle.WaitOne</c>，取消会立刻唤醒而不是等满整段。
    ///
    /// <para>
    /// <b>令牌源可能已经被释放</b>（2026-11 修复 I3）：<c>EngineHost.StopAutoCleanTimer</c>
    /// 先 <c>Cancel</c> 再 <c>Dispose</c>，而访问已 <c>Dispose</c> 的
    /// <see cref="CancellationTokenSource.WaitHandle"/>（或在其上 <c>WaitOne</c>）会抛
    /// <see cref="ObjectDisposedException"/>——异常会沿 <c>Run</c>/<c>Clean</c> 上抛到 UI，
    /// 把一次"被正常中断的清理"显示成"清理失败"。这里一律不上抛：<see cref="ObjectDisposedException"/>
    /// 被就地吞掉，随后由 <c>MayContinue()</c> 按令牌源<b>当前的真实取消状态</b>决定继续还是中断
    /// （<c>Dispose</c> ≠ <c>Cancel</c>：只释放未取消的令牌源仍然是"继续执行"）。
    /// </para>
    /// </summary>
    private bool Pause(int milliseconds)
    {
        if (milliseconds <= 0)
        {
            return MayContinue();
        }

        if (!MayContinue())
        {
            return false;
        }

        if (_cancellation.CanBeCanceled)
        {
            // WaitOne 返回 true = 等到了取消信号。
            try
            {
                _cancellation.WaitHandle.WaitOne(milliseconds);
            }
            catch (ObjectDisposedException)
            {
                // 令牌源已经被释放：不在这里下结论、也不上抛，交给下面的 MayContinue() 按当前
                // 取消状态判定（Dispose ≠ Cancel：只释放而未取消的令牌源仍然要继续跑完，见 I3）。
            }

            return MayContinue();
        }

        _wait(milliseconds);
        return MayContinue();
    }

    private static string DefaultDetail(MemoryStepState state, int status) => state switch
    {
        MemoryStepState.Succeeded => "ok",
        MemoryStepState.Unsupported => "unsupported:" + MemoryNativeMethods.DescribeNtStatus(status),
        MemoryStepState.PermissionDenied => "permission-denied:" + MemoryNativeMethods.DescribeNtStatus(status),
        MemoryStepState.Skipped => "skipped",
        MemoryStepState.Cancelled => "cancelled",
        _ => "failed:" + MemoryNativeMethods.DescribeNtStatus(status),
    };

    private static void Notify<T>(Action<T>? sink, T value)
    {
        if (sink is null)
        {
            return;
        }

        try
        {
            sink(value);
        }
        catch (Exception)
        {
            // 落盘钩子失败不能把整轮清理变成异常。
        }
    }
}
