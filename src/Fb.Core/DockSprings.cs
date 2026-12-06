// ─────────────────────────────────────────────────────────────────────────────
// Dock 悬浮条的**纯物理层**：弹簧积分器 + 规格 §2.2 的弹簧参数组。
//
// 行为规格的唯一权威来源：docs/DOCK-MIGRATION-SPEC.md 第 2 章「物理弹簧」。
// 上游为 FlClash / prism_ui 的 navigation_dock.dart（GPL-3.0）。本文件按规格的
// **公式与事实性数值**独立实现，不是上游 Dart 源码的逐行翻译。
//
// ⚠ 本类的存在理由（规格 L283–L289、§7.3 陷阱 3）：
//   Flutter 的 AnimationController.animateWith 每次调用都会**重启 ticker**，而新 ticker
//   的第一帧读到的 elapsed 为 0 → 「手指每帧移动、每帧重设目标」时模拟被反复重置到 t=0，
//   值被钉在原地，拖动"跟不上手"。WPF 的 DoubleAnimation 有**完全相同的缺陷**
//   （每次 BeginAnimation 都从当前值重启，且**不继承速度**）。
//   所以必须自建「持有 (value, velocity) 的积分器」，重设目标时**保留速度**。
// ─────────────────────────────────────────────────────────────────────────────

namespace Fb.Core;

/// <summary>
/// 弹簧描述：质量 / 刚度 / 阻尼，可由「自然频率 + 阻尼比」或「时长 + 回弹」两种方式表达。
/// <para>
/// 直接构造用 <c>(mass, stiffness, ratio)</c>（对应上游 <c>SpringDescription</c>）；
/// 由时长推导用 <see cref="WithDurationAndBounce(TimeSpan, double, double)"/>（对应上游
/// <c>SpringDescription.withDurationAndBounce</c>）。
/// </para>
/// </summary>
public readonly struct DockSpringDescription : IEquatable<DockSpringDescription>
{
    /// <summary>构造一个弹簧描述。</summary>
    /// <param name="mass">质量（上游一律传 1）。必须 &gt; 0 且有限。</param>
    /// <param name="stiffness">刚度 k。必须 &gt;= 0 且有限。</param>
    /// <param name="ratio">阻尼比 ζ（规格 §2.2：<c>ratio = 1 - bounce</c>）。必须 &gt;= 0 且有限。</param>
    /// <exception cref="ArgumentOutOfRangeException">任一参数非正/非有限时抛出。</exception>
    public DockSpringDescription(double mass, double stiffness, double ratio)
    {
        if (!double.IsFinite(mass) || mass <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(mass), mass, "Mass must be a finite positive number.");
        }

        if (!double.IsFinite(stiffness) || stiffness < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(stiffness), stiffness, "Stiffness must be a finite non-negative number.");
        }

        if (!double.IsFinite(ratio) || ratio < 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(ratio), ratio, "Damping ratio must be a finite non-negative number.");
        }

        Mass = mass;
        Stiffness = stiffness;
        DampingRatio = ratio;
    }

    /// <summary>质量 m。</summary>
    public double Mass { get; }

    /// <summary>刚度 k。</summary>
    public double Stiffness { get; }

    /// <summary>阻尼比 ζ（<c>1</c> = 临界阻尼、无过冲；<c>&lt; 1</c> = 欠阻尼、会过冲回弹）。</summary>
    public double DampingRatio { get; }

    /// <summary>粘性阻尼系数 <c>c = 2·ζ·√(k·m)</c>（与上游 <c>SpringDescription.damping</c> 同义）。</summary>
    public double Damping => 2.0 * DampingRatio * Math.Sqrt(Stiffness * Mass);

    /// <summary>无阻尼自然角频率 <c>ω = √(k/m)</c>（弧度/秒）。</summary>
    public double AngularFrequency => Math.Sqrt(Stiffness / Mass);

    /// <summary>
    /// 由「时长 + 回弹」推导弹簧描述（上游 <c>SpringDescription.withDurationAndBounce</c>）。
    ///
    /// <para><b>换算推导</b>（规格 §2.3 给出可用关系）：</para>
    /// <list type="number">
    ///   <item>时长 <c>duration</c> 被当作**无阻尼振荡周期**的近似 —— 规格 L313「Flutter 由 duration 推 ω（约 <c>2π/duration</c>）」：
    ///         <c>ω ≈ 2π / duration</c>（弧度/秒）。</item>
    ///   <item>由 <c>ω = √(k/m)</c> 反解刚度：<c>k = ω²·m</c>。</item>
    ///   <item>规格 §2.2 明确 <c>ratio = 1 - bounce</c>（bounce 0 = 无回弹 = 临界阻尼）。</item>
    ///   <item>由阻尼比定义 <c>ζ = c / (2√(k·m))</c> 反解阻尼：<c>c = 2·ratio·√(k·m)</c>；
    ///         代入 <c>√(k·m) = ω·m</c> 可化简为 <c>c = 2·ratio·ω·m</c>（两种写法等价）。</item>
    /// </list>
    /// <para>
    /// ⚠ 第 1 步的 <c>ω ≈ 2π/duration</c> 是规格标注的**近似**（"约"）：上游 Flutter 的
    /// <c>withDurationAndBounce</c> 内部实为数值拟合，本机无法核实其精确口径，故此处按规格
    /// 给出的字面关系实现。这一近似的含义是"恰好一个周期走完 duration 秒"。
    /// </para>
    /// </summary>
    /// <param name="duration">时长（一个振荡周期的近似）。必须 &gt; 0。</param>
    /// <param name="bounce">回弹量；<c>0</c> = 无过冲（ratio 1），<c>1</c> = 完全无阻尼（ratio 0）。</param>
    /// <param name="mass">质量，默认 1（与上游全部弹簧一致）。</param>
    /// <exception cref="ArgumentOutOfRangeException">duration &lt;= 0 或 bounce 超出 [0,1] 时抛出。</exception>
    public static DockSpringDescription WithDurationAndBounce(TimeSpan duration, double bounce, double mass = 1.0)
    {
        if (duration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(duration), duration, "Duration must be positive.");
        }

        return WithDurationAndBounce(duration.TotalSeconds, bounce, mass);
    }

    /// <summary>
    /// <see cref="WithDurationAndBounce(TimeSpan, double, double)"/> 的秒制重载
    /// （便于从规格里 "duration 120 ms" 这类数值直接对照）。
    /// </summary>
    /// <param name="durationSeconds">时长（秒）。必须 &gt; 0。</param>
    /// <param name="bounce">回弹量，取值 [0, 1]。</param>
    /// <param name="mass">质量，默认 1。</param>
    public static DockSpringDescription WithDurationAndBounce(double durationSeconds, double bounce, double mass = 1.0)
    {
        if (!double.IsFinite(durationSeconds) || durationSeconds <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(durationSeconds), durationSeconds, "Duration must be a finite positive number.");
        }

        if (!double.IsFinite(bounce) || bounce < 0.0 || bounce > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(bounce), bounce, "Bounce must be within [0, 1].");
        }

        double omega = 2.0 * Math.PI / durationSeconds; // ω ≈ 2π/duration
        double stiffness = omega * omega * mass;        // k = ω²·m
        double ratio = 1.0 - bounce;                    // 规格 §2.2；等价 c = 2·ratio·√(k·m)
        return new DockSpringDescription(mass, stiffness, ratio);
    }

    /// <inheritdoc/>
    public bool Equals(DockSpringDescription other) =>
        Mass.Equals(other.Mass) && Stiffness.Equals(other.Stiffness) && DampingRatio.Equals(other.DampingRatio);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is DockSpringDescription other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Mass, Stiffness, DampingRatio);

    /// <summary>值相等运算符。</summary>
    public static bool operator ==(DockSpringDescription left, DockSpringDescription right) => left.Equals(right);

    /// <summary>值不等运算符。</summary>
    public static bool operator !=(DockSpringDescription left, DockSpringDescription right) => !left.Equals(right);

    /// <inheritdoc/>
    public override string ToString() =>
        $"m={Mass:0.###}, k={Stiffness:0.###}, ζ={DampingRatio:0.###}, c={Damping:0.###}, ω={AngularFrequency:0.###}";
}

/// <summary>
/// 持速弹簧积分器 —— 复刻规格 §2.1 的 <c>_Spring</c> 语义，但用**半隐式（辛）欧拉**步进，
/// 而不是上游的解析解 <c>SpringSimulation</c>。
///
/// <para><b>与 <c>DoubleAnimation</c> 的根本区别</b>：本类持有并保留速度。重设目标时
/// <b>不重置速度</b>、<b>不重置位置</b>，只换目标（与可选的新弹簧参数）。因此"手指每帧移动、
/// 每帧重设目标"时值会连续跟随，不会像 <c>DoubleAnimation.BeginAnimation</c> 那样被钉住。</para>
///
/// <para><b>积分方式</b>（半隐式欧拉，先速度后位置）：</para>
/// <code>
/// a = (k·(target - x) - c·v) / m
/// v += a · h
/// x += v · h
/// </code>
/// <para>
/// <c>dt</c> 先钳位到 <see cref="MaxStepSeconds"/>（1/30 s）：卡顿/断点后一次性给出很大的 dt
/// 会让显式家族积分器发散（"爆炸"），钳位后最坏情况只是动画略微变慢。
/// </para>
/// <para>
/// <b>为什么要再分子步（<c>h = dt / n</c>）</b>：钳位到 1/30 s 并不足以保证稳定 ——
/// 稳定性取决于 <c>h·ω</c>。上游最硬的弹簧 <c>_trackSpring</c>（<c>ω = 2π/0.12 ≈ 52.4</c>）
/// 在 <c>h = 1/60 s</c> 时 <c>h·ω ≈ 0.87</c>、阻尼项 <c>h·c/m ≈ 1.75 &gt; 1</c>，
/// 显式处理阻尼会让速度符号逐帧翻转并**发散**（实测临界阻尼的 <c>_trackSpring</c> 会冲到 1e246）。
/// 因此 <see cref="Step"/> 内部按 <c>h·ω ≤ <see cref="MaxSubstepPhase"/></c>、
/// <c>h·c/m ≤ <see cref="MaxSubstepDamping"/></c> 自动切分，每帧至多
/// <see cref="MaxSubsteps"/> 个子步（1/60 s 帧下最硬的弹簧只需 4 步）。
/// 子步只是把同一条半隐式欧拉公式走得更细，不改变积分格式。
/// </para>
///
/// <para><b>静止语义</b>（规格 §2.3 的 <c>Tolerance</c>）：距离容差 = rest，速度容差 =
/// <c>rest·√(k/m)</c>。两者同时满足即判定静止：把值吸附到目标、速度清零，此后
/// <see cref="Target"/> <b>读作当前值</b>（规格 §2.1：<c>_simulation == null ? _value : _target</c>），
/// 因此调用点 <c>if (target != spring.Target)</c> 那类"只在变化时重设"的判断会天然收敛。</para>
/// </summary>
public sealed class DockSpring
{
    /// <summary>单帧 <c>dt</c> 的上限（秒）：1/30。防止卡顿/断点后的一记大 dt 让积分发散。</summary>
    public const double MaxStepSeconds = 1.0 / 30.0;

    /// <summary>单个子步允许的最大相位推进量 <c>h·ω</c>（无量纲）。取 0.25 时半隐式欧拉非常稳。
    /// <para>上游最硬的 <c>_trackSpring</c>（<c>ω ≈ 52.4</c>）在 1/60 s 帧下需要 4 个子步。</para></summary>
    public const double MaxSubstepPhase = 0.25;

    /// <summary>单个子步允许的最大阻尼推进量 <c>h·c/m</c>（无量纲）。超过 1 会让速度符号逐帧翻转。
    /// <para>上游 <c>_trackSpring</c> 的 <c>c/m ≈ 104.7</c>，在 1/60 s 帧下同样需要 4 个子步。</para></summary>
    public const double MaxSubstepDamping = 0.25;

    /// <summary>每帧允许的最大子步数；超出则按此上限取子步长（宁可略微不稳也不卡死）。</summary>
    public const int MaxSubsteps = 16;

    /// <summary>默认静止距离容差（对应上游 <c>_Spring</c> 的 <c>rest = 1e-3</c>）。</summary>
    public const double DefaultRestTolerance = 1e-3;

    private DockSpringDescription _description;
    private double _value;
    private double _velocity;
    private double _target;
    private bool _resting;

    /// <summary>构造一个已静止在 <paramref name="initialValue"/> 的弹簧。</summary>
    /// <param name="description">弹簧参数。</param>
    /// <param name="initialValue">初始值，默认 0。</param>
    /// <param name="restTolerance">
    /// 静止距离容差，默认 <see cref="DefaultRestTolerance"/>。
    /// 果冻弹簧应传 <see cref="DockGeometry.JellyRest"/>（3e-3）：规格 §2.3 说明这是为了避免
    /// 果冻值在极小残差上永远微动、触发无谓重绘。
    /// 用法：<c>new DockSpring(DockSprings.JellySpring, restTolerance: DockGeometry.JellyRest)</c>。
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">restTolerance &lt;= 0 或非有限时抛出。</exception>
    public DockSpring(
        DockSpringDescription description,
        double initialValue = 0.0,
        double restTolerance = DefaultRestTolerance)
    {
        if (!double.IsFinite(restTolerance) || restTolerance <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(restTolerance), restTolerance, "Rest tolerance must be a finite positive number.");
        }

        _description = description;
        _value = initialValue;
        _velocity = 0.0;
        _target = initialValue;
        _resting = true;
        RestTolerance = restTolerance;
    }

    /// <summary>静止距离容差（规格 §2.1 的 <c>rest</c>）。</summary>
    public double RestTolerance { get; }

    /// <summary>当前弹簧参数。重设目标时可顺带替换（规格的 <c>springTo(target, spring)</c>）。</summary>
    public DockSpringDescription Description => _description;

    /// <summary>当前值。</summary>
    public double Value => _value;

    /// <summary>当前速度（单位/秒）。静止时为 0。</summary>
    public double Velocity => _resting ? 0.0 : _velocity;

    /// <summary>
    /// 当前目标值。<b>静止时读作当前值</b>（规格 §2.1 的 <c>target</c> getter），
    /// 所以在静止态调用 <c>JumpTo</c> 之后，这里不会再吐出一个过时的旧目标。
    /// </summary>
    public double Target => _resting ? _value : _target;

    /// <summary>是否已静止（规格的 <c>_simulation == null</c>）。</summary>
    public bool IsResting => _resting;

    /// <summary>
    /// 当前加速度 <c>a = (k·(target - value) - c·velocity) / m</c>（规格 §2.1 的 <c>acceleration</c> getter）。
    /// <para>果冻形变的刹车项需要它：见 <see cref="DockGeometry.JellyTarget"/>。</para>
    /// </summary>
    public double Acceleration =>
        (_description.Stiffness * (_target - _value) - _description.Damping * _velocity) / _description.Mass;

    /// <summary>速度静止容差 <c>rest·√(k/m)</c>（规格 §2.3 的 <c>Tolerance</c>）。</summary>
    public double RestVelocityTolerance => RestTolerance * _description.AngularFrequency;

    /// <summary>
    /// 设定新目标，保留当前值与速度（规格 §2.1 的 <c>springTo</c>）。
    /// <para>这是本类存在的核心：<b>速度不归零</b>，所以连续重设目标时不会每帧顿挫。</para>
    /// </summary>
    /// <param name="target">新目标值。</param>
    public void SpringTo(double target)
    {
        _target = target;
        _resting = false;
    }

    /// <summary>
    /// 设定新目标并同时替换弹簧参数（规格的 <c>springTo(target, spring)</c>）。
    /// 同样保留速度。
    /// </summary>
    /// <param name="target">新目标值。</param>
    /// <param name="description">新弹簧参数。</param>
    public void SpringTo(double target, DockSpringDescription description)
    {
        _description = description;
        _target = target;
        _resting = false;
    }

    /// <summary>
    /// 设定新目标，并在<b>目标方向与当前速度相反</b>时按 <paramref name="reverseKeep"/> 衰减速度。
    /// </summary>
    /// <remarks>
    /// <para><b>为什么需要它（T25 第三轮）</b>：本类的核心语义是"重设目标不动速度"
    /// （<see cref="SpringTo(double, DockSpringDescription)"/>，规格 §2.1 的 <c>springTo</c>）——
    /// 这对"手指每帧推进目标"是必须的。但**点击**是另一回事：用户快速连点不同项时，每次按下
    /// 都把目标换到另一项；若此时速度仍指向旧目标，弹簧必须先"刹车"再倒车，透镜于是先朝旧
    /// 方向多走一段再折返。离屏实测（真实 WPF、逐帧采样 _lensPos）：100 ms 间隔、跨全条
    /// 0↔4 来回时，反方向累积位移 40.6 px、单帧最大位移 19.5 px、速度反号 5 次；而 600 ms
    /// 从容点击同样来回只有 2.3 px、0 次反号。清掉这段反向动量后，透镜从当前点直接朝新目标加速。
    /// </para>
    /// <para><b>与规格的关系</b>：上游 Flutter 规格未定义"点击重定向"这一场景的速度处理
    /// （其 <c>springTo</c> 一律保留速度），所以这不是改写规格参数，而是规格未覆盖处的补充；
    /// <see cref="DockSprings.TravelSpring"/> 的 duration/bounce 一律不动。
    /// </para>
    /// <para>只影响"反向重定向"这一刻：目标方向与速度同向（含速度为 0）时，行为与
    /// <see cref="SpringTo(double, DockSpringDescription)"/> 逐位一致。</para>
    /// </remarks>
    /// <param name="target">新目标值。</param>
    /// <param name="description">新弹簧参数。</param>
    /// <param name="reverseKeep">反向速度保留比例：0 = 清零（默认），1 = 等价于保留（即 <see cref="SpringTo(double, DockSpringDescription)"/>）。</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="reverseKeep"/> 超出 [0,1] 时抛出。</exception>
    public void SpringToRetarget(double target, DockSpringDescription description, double reverseKeep = 0.0)
    {
        if (!double.IsFinite(reverseKeep) || reverseKeep < 0.0 || reverseKeep > 1.0)
        {
            throw new ArgumentOutOfRangeException(nameof(reverseKeep), reverseKeep, "Reverse keep must be within [0, 1].");
        }

        double direction = target - _value;
        if (direction * _velocity < 0.0)
        {
            _velocity *= reverseKeep;
        }

        _description = description;
        _target = target;
        _resting = false;
    }

    /// <summary>
    /// 立刻跳到位（规格 §2.1 的 <c>jumpTo</c>）：值直接赋值、速度清零、状态变为静止。
    /// <para>上游用途：悬停首帧直接到位（避免从 0 滑入）、<c>_glowSpread.jumpTo(0)</c>。</para>
    /// </summary>
    /// <param name="value">要跳到的值。</param>
    public void JumpTo(double value)
    {
        _value = value;
        _velocity = 0.0;
        _target = value;
        _resting = true;
    }

    /// <summary>
    /// 推进一步。若已静止则原样返回 <c>false</c>（不产生任何变化）。
    /// </summary>
    /// <param name="dt">本帧时长（秒）。内部钳位到 [0, <see cref="MaxStepSeconds"/>]；NaN/∞ 视为 0。</param>
    /// <returns>步进后是否仍在运动（<c>false</c> = 已静止）。</returns>
    public bool Step(double dt)
    {
        if (_resting)
        {
            return false;
        }

        if (double.IsNaN(dt) || dt <= 0.0)
        {
            return true; // dt 无效：本帧不推进，但仍处于运动中。
        }

        if (dt > MaxStepSeconds)
        {
            dt = MaxStepSeconds;
        }

        // 子步切分：稳定性要求 h·ω 与 h·c/m 都足够小（见类注释）。
        double omega = _description.AngularFrequency;
        double dampingRate = _description.Damping > 0.0 ? _description.Damping / _description.Mass : 0.0;

        int substeps = 1;
        if (omega > 0.0)
        {
            substeps = Math.Max(substeps, (int)Math.Ceiling(dt * omega / MaxSubstepPhase));
        }

        if (dampingRate > 0.0)
        {
            substeps = Math.Max(substeps, (int)Math.Ceiling(dt * dampingRate / MaxSubstepDamping));
        }

        if (substeps > MaxSubsteps)
        {
            substeps = MaxSubsteps;
        }

        double h = dt / substeps;

        for (int i = 0; i < substeps; i++)
        {
            // 半隐式欧拉：先更新速度，再用**新**速度更新位置（辛积分，能量行为优于显式欧拉）。
            double acceleration = Acceleration;
            _velocity += acceleration * h;
            _value += _velocity * h;

            // 静止判定：距离与速度同时进入容差（对应规格 Tolerance(distance: rest, velocity: rest·√(k/m))）。
            if (Math.Abs(_target - _value) < RestTolerance && Math.Abs(_velocity) < RestVelocityTolerance)
            {
                _value = _target;
                _velocity = 0.0;
                _resting = true;
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public override string ToString() =>
        $"{(IsResting ? "rest" : "move")} value={Value:0.####} target={Target:0.####} velocity={Velocity:0.####}";
}

/// <summary>
/// 规格 §2.2 的弹簧参数组（navigation_dock.dart L63–L104）。
///
/// <para>
/// ⚠ <b>命名说明</b>：上游常量名形如 <c>_trackSpring</c>。本类把公共字段命名为 PascalCase
/// （<see cref="TrackSpring"/> 等）以符合 C# 约定，**上游名与源码行号写在每个字段的注释里**。
/// </para>
///
/// <para>
/// ⚠ <b>关于"十二组"</b>：规格 §2.2 标题写"十二组弹簧"，但表格实际只列出 <b>11 组</b>
/// （<c>_trackSpring</c> … <c>_glowOutSpring</c>）。本类按表格列出这 11 组；规格中不存在第 12 组。
/// 规格 §2.2 末尾的补充说明另提到 <c>_ElasticPressState</c> 内部的 4 条弹簧
/// （<c>_lift</c> / <c>_hover</c> / <c>_pullX</c> / <c>_pullY</c>），但它们**不是独立参数组** ——
/// 复用的是下表的 <see cref="PressSpring"/> / <see cref="SettleSpring"/> / <see cref="TrackSpring"/>。
/// 规格 §7.1 另提到 <c>bar_item_presence.dart</c> 的 <c>_presenceSpring</c>（416 ms, bounce 0.25），
/// 它属于**另一个文件**、不在 §2.2 的弹簧组内，为完整性在此一并给出（见 <see cref="PresenceSpring"/>）。
/// </para>
/// </summary>
public static class DockSprings
{
    // ─────────────────────────────────────────────────────────────────────────
    // §2.2 表格：11 组弹簧，逐个标注上游常量、定义写法与驱动的量。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// ① <c>_trackSpring</c>（L63–L65）：<c>duration 120 ms</c> → <c>ratio = 1</c>（临界阻尼、无过冲），
    /// <c>ω = 2π/0.12 ≈ 52.4</c>、<c>damping ≈ 104.7</c>。
    /// <para><b>驱动的量</b>：<c>_ElasticPressState</c> 的 <c>_pullX</c> / <c>_pullY</c>（L583–584）；
    /// 以及本条条的 <c>_stretch</c> 拖动越界（L1195–1198）。</para>
    /// <para>规格 §3.10 提醒：它同时管"越界拉伸"（拖动中每帧重设）与"气球回弹"，是"快跟手、慢回弹"的来源。</para>
    /// </summary>
    public static readonly DockSpringDescription TrackSpring =
        DockSpringDescription.WithDurationAndBounce(0.120, 0.0);

    /// <summary>
    /// ② <c>_pressSpring</c>（L66–L70）：<c>(mass 1, stiffness 311, ratio 0.593)</c> →
    /// <c>ω ≈ 17.63</c>、<c>damping ≈ 20.91</c>。
    /// <para><b>驱动的量</b>：<c>_ElasticPressState._lift</c> 的按下（L550）与释放（L596–597、L609）；
    /// 本条条的 <c>_swell</c> 按下（L1132）、释放收敛（L1166）、<c>_stretch</c> 归零（L1161）。</para>
    /// </summary>
    public static readonly DockSpringDescription PressSpring = new(1.0, 311.0, 0.593);

    /// <summary>
    /// ③ <c>_followSpring</c>（L71–L75）：<c>(mass 1, stiffness 1024, ratio 0.9)</c> →
    /// <c>ω = 32</c>、<c>damping = 57.6</c>。
    /// <para><b>驱动的量</b>：拖动时透镜跟手位置 <c>_lens</c>（L1200）——**跟手要快，所以刚度远大于其它弹簧**。</para>
    /// </summary>
    public static readonly DockSpringDescription FollowSpring = new(1.0, 1024.0, 0.9);

    /// <summary>
    /// ④ <c>_liftSpring</c>（L76–L78）：<c>duration 250 ms</c> → <c>ratio = 1</c>。
    /// <para><b>驱动的量</b>：透镜的抬起 <c>_lift → 1</c>（L1178）与脱落 <c>_lift → 0</c>（L1035）。</para>
    /// </summary>
    public static readonly DockSpringDescription LiftSpring =
        DockSpringDescription.WithDurationAndBounce(0.250, 0.0);

    /// <summary>
    /// ⑤ <c>_travelSpring</c>（L79–L82）：<c>duration 400 ms, bounce 0.15</c> → <c>ratio = 0.85</c>、
    /// <c>ω ≈ 15.7</c>、<c>damping ≈ 26.7</c>。
    /// <para><b>驱动的量</b>：换项时透镜的跨项移动（L1179、L1241、L950、L1076 —— 注：L1076 调用点用的是
    /// <c>_hoverSpring</c>，规格原文如此）。</para>
    /// </summary>
    public static readonly DockSpringDescription TravelSpring =
        DockSpringDescription.WithDurationAndBounce(0.400, 0.15);

    /// <summary>
    /// ⑥ <c>_jellySpring</c>（L83–L87）：<c>(mass 1, stiffness 100, ratio 0.4)</c> →
    /// <c>ω = 10</c>、<c>damping = 8</c>（**欠阻尼，会明显回弹**）。
    /// <para><b>驱动的量</b>：果冻 <c>_jelly</c> 的形变值（L980），目标由
    /// <see cref="DockGeometry.JellyTarget"/> 给出。</para>
    /// <para>构造对应的弹簧时应传 <c>restTolerance: DockGeometry.JellyRest</c>（3e-3）。</para>
    /// </summary>
    public static readonly DockSpringDescription JellySpring = new(1.0, 100.0, 0.4);

    /// <summary>
    /// ⑦ <c>_settleSpring</c>（L88–L91）：<c>duration 500 ms, bounce 0.32</c> → <c>ratio = 0.68</c>。
    /// <para><b>驱动的量</b>：悬停时 <c>_swell</c> 的目标（L1112、L1120）；<c>_ElasticPressState._hover</c>（L638）。</para>
    /// </summary>
    public static readonly DockSpringDescription SettleSpring =
        DockSpringDescription.WithDurationAndBounce(0.500, 0.32);

    /// <summary>
    /// ⑧ <c>_hoverSpring</c>（L92–L95）：<c>duration 260 ms, bounce 0.18</c> → <c>ratio = 0.82</c>。
    /// <para><b>驱动的量</b>：悬停透镜位置 <c>_hover</c>（L1091、L1076）与每项视差 <c>_parallax[i]</c>（L1014）。</para>
    /// </summary>
    public static readonly DockSpringDescription HoverSpring =
        DockSpringDescription.WithDurationAndBounce(0.260, 0.18);

    /// <summary>
    /// ⑨ <c>_fadeSpring</c>（L96–L98）：<c>duration 200 ms</c> → <c>ratio = 1</c>。
    /// <para><b>驱动的量</b>：<c>_hoverShow</c> 的 0↔1 淡入淡出（L1093、L1117、L1130）。</para>
    /// </summary>
    public static readonly DockSpringDescription FadeSpring =
        DockSpringDescription.WithDurationAndBounce(0.200, 0.0);

    /// <summary>
    /// ⑩ <c>_glowInSpring</c>（L99–L101）：<c>duration 100 ms</c> → <c>ratio = 1</c>。
    /// <para><b>驱动的量</b>：辉光值 <c>_glow → 1</c>（L1135）——**亮起很快**。</para>
    /// </summary>
    public static readonly DockSpringDescription GlowInSpring =
        DockSpringDescription.WithDurationAndBounce(0.100, 0.0);

    /// <summary>
    /// ⑪ <c>_glowOutSpring</c>（L102–L104）：<c>duration 500 ms</c> → <c>ratio = 1</c>。
    /// <para><b>驱动的量</b>：<c>_glow → 0</c> 与 <c>_glowSpread → 1</c>（L1159–L1160）：
    /// **慢速衰减 + 扩散，形成"光晕散开"**。</para>
    /// </summary>
    public static readonly DockSpringDescription GlowOutSpring =
        DockSpringDescription.WithDurationAndBounce(0.500, 0.0);

    // ─────────────────────────────────────────────────────────────────────────
    // 附加：规格 §7.1 提到的 bar_item_presence.dart 弹簧。
    // ⚠ 它**不属于** §2.2 的弹簧组（属于另一个上游文件），仅为完整性附在这里。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 附：<c>_presenceSpring</c>（<c>bar_item_presence.dart</c>，规格 §7.1 表格）：
    /// <c>416 ms, bounce 0.25</c> → <c>ratio = 0.75</c>。
    /// <para><b>驱动的量</b>：页面过渡时的"填充/缺席"边界（<c>BarItemPresence</c>）。
    /// 同节还给出 <c>_absentScale 1.2</c>、<c>_absentBlur 10</c>（那两项不是弹簧，未在此定义）。</para>
    /// <para>⚠ 该弹簧来自 §7.1，**不在 §2.2 的 11 组之内**；列出仅为避免它在迁移时被遗漏。</para>
    /// </summary>
    public static readonly DockSpringDescription PresenceSpring =
        DockSpringDescription.WithDurationAndBounce(0.416, 0.25);
}
