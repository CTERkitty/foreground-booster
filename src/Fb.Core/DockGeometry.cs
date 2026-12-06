// ─────────────────────────────────────────────────────────────────────────────
// Dock 悬浮条的**纯几何层**（零 UI 依赖，可单元测试）。
//
// 行为规格的唯一权威来源：docs/DOCK-MIGRATION-SPEC.md
//   · 第 1 章「布局几何」——1.1 常量总表、1.3 _dockLayout 三分支、1.4 _lensRect
//   · 第 5 章「果冻形变」——5.1 六个常量与合成公式
// 上游为 FlClash / prism_ui 的 navigation_dock.dart（GPL-3.0）。本文件按规格中的
// **公式与事实性数值**独立实现，不是上游 Dart 源码的逐行翻译；注释里的上游标识符
// （_barHeight 等）与行号仅用于溯源。
//
// 高度不硬编码：规格的 _barHeight = 62 只作为**默认值常量** BarHeight 保留以与上游
// 对齐；所有几何函数的高度一律由调用方传入（本项目的 Dock 高度为 68 DIP）。
// ─────────────────────────────────────────────────────────────────────────────

namespace Fb.Core;

/// <summary>
/// 轴对齐矩形（纯数据）。左/上 + 宽/高，与 Flutter 的 <c>Rect.fromLTWH</c> 同口径。
/// <para>
/// 刻意**不用** <c>System.Windows.Rect</c>：<c>Fb.Core</c> 是纯逻辑类库，没有
/// <c>UseWPF</c> / WindowsBase 引用（全项目零 <c>System.Windows</c> 依赖）；引入 WPF 类型
/// 会把 WPF 拖进 <c>Fb.Cli</c> 与 <c>tests\Fb.Tests</c> 两个项目。UI 层拿到本结构体后
/// 自己转成 <c>System.Windows.Rect</c> 即可。
/// </para>
/// </summary>
public readonly record struct DockRect(double Left, double Top, double Width, double Height)
{
    /// <summary>右边界（开区间意义上的端点）。</summary>
    public double Right => Left + Width;

    /// <summary>下边界（开区间意义上的端点）。</summary>
    public double Bottom => Top + Height;

    /// <summary>水平中心。</summary>
    public double CenterX => Left + Width / 2.0;

    /// <summary>垂直中心。</summary>
    public double CenterY => Top + Height / 2.0;

    /// <summary>与 <paramref name="other"/> 是否有正面积交集。</summary>
    public bool IntersectsWith(DockRect other) =>
        other.Left < Right && Left < other.Right && other.Top < Bottom && Top < other.Bottom;

    /// <summary>是否包含点（含边界）。</summary>
    public bool Contains(double x, double y) =>
        x >= Left && x <= Right && y >= Top && y <= Bottom;

    /// <summary>四边各外扩 <paramref name="dx"/> / <paramref name="dy"/>（与 WPF <c>Rect.Inflate</c> 同义）。</summary>
    public DockRect Inflate(double dx, double dy) =>
        new(Left - dx, Top - dy, Width + dx * 2.0, Height + dy * 2.0);

    /// <summary>整体平移，尺寸不变。</summary>
    public DockRect Shift(double dx, double dy) =>
        new(Left + dx, Top + dy, Width, Height);
}

/// <summary>
/// <see cref="DockGeometry.DockLayout"/> 的返回值：项间距 <paramref name="Pitch"/>、
/// 静止透镜宽度 <paramref name="Lens"/>、项内缩 <paramref name="Inset"/>。
/// <para>三者都是**条内**坐标系的量（调用点已扣掉 <c>_barPadding*2</c> 的 span）。</para>
/// </summary>
public readonly record struct DockLayoutResult(double Pitch, double Lens, double Inset);

/// <summary>
/// 悬浮 Dock 的布局几何：常量总表、<c>_dockLayout</c> 三分支、<c>_lensRect</c>、
/// 橡胶带 / 软饱和辅助函数，以及果冻形变合成公式。
/// <para>全部为纯函数，不持任何状态，可直接单元测试。</para>
/// </summary>
public static class DockGeometry
{
    // ─────────────────────────────────────────────────────────────────────────
    // 1.1 常量总表（navigation_dock.dart L24–L62）
    // 每个常量都标注上游名与值；注释里的语义照抄规格第 1 章，不是从 Dart 代码推的。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>悬浮条本体高度（逻辑像素，不含系统字体缩放补偿）。上游 <c>_barHeight = 62</c>（L24）。
    /// <para>⚠ 这只是**默认值常量**，用于与上游对齐。几何函数一律接受调用方传入的高度，
    /// 本项目 Dock 的实际高度是 68 DIP，不得把这个 62 硬编码进任何几何计算。</para></summary>
    public const double BarHeight = 62;

    /// <summary>条内边距；同时决定"静止透镜比项宽出多少"（左右各 4）。上游 <c>_barPadding = 4</c>（L25）。</summary>
    public const double BarPadding = 4;

    /// <summary>左右外边距；也是底部边距的下限。上游 <c>_edgeMargin = 21</c>（L26）。</summary>
    public const double EdgeMargin = 21;

    /// <summary>条上方为阴影/溢出预留的空白。上游 <c>_shadowRoom = 8</c>（L27）。</summary>
    public const double ShadowRoom = 8;

    /// <summary>命中测试可超出条边界的像素数。上游 <c>_hitSlop = 8</c>（L28）。</summary>
    public const double HitSlop = 8;

    /// <summary>项数 &lt; 5 时每项的最大宽度，用于限制整条最大宽度。上游 <c>_maxItemExtent = 86</c>（L29）。
    /// <para>宽度上限公式（§1.2）：<c>count &gt;= FullWidthCount ? 无穷 : count * MaxItemExtent + BarPadding*4</c>。</para></summary>
    public const double MaxItemExtent = 86;

    /// <summary>透镜最小宽度；窄屏（分支 C）时透镜固定为此值。上游 <c>_minLensWidth = 84</c>（L30）。</summary>
    public const double MinLensWidth = 84;

    /// <summary>项数 ≥ 此值时整条占满可用宽度。上游 <c>_fullWidthCount = 5</c>（L31）。</summary>
    public const int FullWidthCount = 5;

    /// <summary>图标边长。上游 <c>_iconSize = 28</c>（L32）。</summary>
    public const double IconSize = 28;

    /// <summary>图标与标签之间的间隙。上游 <c>_labelGap = 2</c>（L33）。</summary>
    public const double LabelGap = 2;

    /// <summary>项内左右内边距；同时是标签可用宽度的扣减量与裁剪扩张量。上游 <c>_labelInset = 2</c>（L34）。</summary>
    public const double LabelInset = 2;

    /// <summary>标签字号。上游 <c>_labelSize = 10</c>（L35）。</summary>
    public const double LabelSize = 10;

    /// <summary>标签行高。上游 <c>_labelLeading = 14.5</c>（L36）。
    /// <para>规格 §1.5 标注 <c>leading</c> 的精确语义**未核实**（行高还是字距），此处照值保留。</para></summary>
    public const double LabelLeading = 14.5;

    /// <summary>标签缩放下限字号（→ 最小缩放系数 <c>9/10 = 0.9</c>）。上游 <c>_minLabelSize = 9</c>（L37）。</summary>
    public const double MinLabelSize = 9;

    /// <summary>按压缩放系数（乘以 2 后作为增长率上限）。上游 <c>_pressGrowth = 1/8 = 0.125</c>（L38）。
    /// <para>配合 <c>growthOf = min(PressGrowth*2, MaxPressGrowth/side)</c>（§4.5）。</para></summary>
    public const double PressGrowth = 1.0 / 8.0;

    /// <summary>按压缩放的**绝对像素**上限。上游 <c>_maxPressGrowth = 16</c>（L39）。</summary>
    public const double MaxPressGrowth = 16;

    /// <summary>透镜抬起时**单边**增长量（总增长 = <c>8*2*lift</c>）。上游 <c>_lensGrowth = 8</c>（L40）。</summary>
    public const double LensGrowth = 8;

    /// <summary>透镜内内容的放大系数（<c>1 + 0.16*lift</c>）。上游 <c>_lensMagnify = 0.16</c>（L41）。</summary>
    public const double LensMagnify = 0.16;

    /// <summary>抬起度阈值：低于此值不再"保持抬起"。上游 <c>_liftSnap = 0.975</c>（L42）。</summary>
    public const double LiftSnap = 0.975;

    /// <summary>透镜到位判据（项单位）。上游 <c>_liftRelease = 0.04</c>（L43）。</summary>
    public const double LiftRelease = 0.04;

    /// <summary>悬停磁性强度（项单位偏移系数）。上游 <c>_hoverMagnet = 0.2</c>（L44）。</summary>
    public const double HoverMagnet = 0.2;

    /// <summary>
    /// 悬停视差 / 悬停块收拢的有效半径（项单位）。上游在 0.5 处**硬截断**
    /// （<c>Math.Abs(offset) &gt; 0.5 ? 0 : ...</c>），本实现改为在该半径内平滑衰减，
    /// 理由见 <see cref="SmoothStep01"/>。
    /// </summary>
    public const double HoverReach = 0.5;

    /// <summary>视差系数（与 <c>_hoverMagnet</c> 相乘）。上游 <c>_hoverParallax = 0.5</c>（L45）。</summary>
    public const double HoverParallax = 0.5;

    /// <summary>悬停高亮底色的最大不透明度。上游 <c>_hoverAlpha = 0.08</c>（L46）。</summary>
    public const double HoverAlpha = 0.08;

    /// <summary>悬停时整条条的放大目标（0..1 的 <c>_swell</c> 值）。上游 <c>_hoverSwell = 0.4</c>（L47）。</summary>
    public const double HoverSwell = 0.4;

    /// <summary>果冻：速度归一化分母。上游 <c>_jellySpeed = 3</c>（L48）。</summary>
    public const double JellySpeed = 3;

    /// <summary>果冻：正向拉伸幅度上限。上游 <c>_jellyStretch = 0.2</c>（L49）。</summary>
    public const double JellyStretch = 0.2;

    /// <summary>果冻：减速归一化分母。上游 <c>_jellyBrake = 25</c>（L50）。</summary>
    public const double JellyBrake = 25;

    /// <summary>果冻：负向压缩幅度上限。上游 <c>_jellySquash = 0.15</c>（L51）。</summary>
    public const double JellySquash = 0.15;

    /// <summary>果冻：高度受 stretch 影响的倍数。上游 <c>_jellyAspect = 1.4</c>（L52）。</summary>
    public const double JellyAspect = 1.4;

    /// <summary><c>_jelly</c> 弹簧的静止容差。上游 <c>_jellyRest = 3e-3</c>（L54）。
    /// <para>规格 §2.3：放大到 3e-3 是为了避免果冻值在极小残差上永远微动。
    /// 构造果冻弹簧时用它：<c>new DockSpring(DockSprings.JellySpring, DockGeometry.JellyRest)</c>。</para></summary>
    public const double JellyRest = 3e-3;

    /// <summary>辉光基础半径。上游 <c>_glowReach = 28</c>（L55）。</summary>
    public const double GlowReach = 28;

    /// <summary>辉光扩散倍数（<c>reach *= 1 + 3*spread</c>）。上游 <c>_glowGrowth = 3</c>（L56）。</summary>
    public const double GlowGrowth = 3;

    /// <summary>辉光峰值强度（实际 <c>strength = 0.06*glow²</c>）。上游 <c>_glowPeak = 0.06</c>（L57）。</summary>
    public const double GlowPeak = 0.06;

    /// <summary>辉光"洗过"整条的比例。上游 <c>_glowWash = 0.7</c>（L58）。
    /// <para>规格 §1.1 与 §8 均标注其**着色语义未核实**（由上游 <c>liquid_glass.frag</c> 决定），此处照值保留。</para></summary>
    public const double GlowWash = 0.7;

    /// <summary>拖动越界的橡胶带位移上限（**项单位**）。上游 <c>_overdrag = 0.35</c>（L59）。</summary>
    public const double Overdrag = 0.35;

    /// <summary>橡胶带位移上限系数（相对最短边；像素）。上游 <c>_pullLimit = 7/32 = 0.21875</c>（L60）。</summary>
    public const double PullLimit = 7.0 / 32.0;

    /// <summary>拖动越界时整条的横向拉伸系数。上游 <c>_pullStretch = 0.5</c>（L61）。</summary>
    public const double PullStretch = 0.5;

    /// <summary>甩动预测的时间窗（毫秒）。上游 <c>_flingProjection = 100 ms</c>（L62）。
    /// <para>§3.8 的 <c>lead = velocityX / pitch * direction * 0.1</c> 用它换算成秒。</para></summary>
    public const double FlingProjectionMs = 100;

    // ─────────────────────────────────────────────────────────────────────────
    // 1.3 _dockLayout(span, count) —— 三分支（navigation_dock.dart L135–L149）
    // 入参 span = 条内可用宽度（已扣除 _barPadding*2 = 8）。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 由条内可用宽度与项数算 <c>(pitch, lens, inset)</c>，复刻规格 §1.3 的三个分支。
    /// <para>
    /// <b>分支 A</b>（<paramref name="count"/> &lt;= 1，先行返回，避免分支 C 的 <c>/(count-1)</c> 除零）：
    /// <c>pitch = span - 8</c>、<c>lens = span</c>、<c>inset = 4</c>。
    /// </para>
    /// <para>
    /// <b>分支 B</b>（常规，条件 <c>pitch + 8 &gt;= 84</c>，等价于 <c>pitch &gt;= 76</c>）：
    /// <c>pitch = (span-8)/count</c>、<c>lens = pitch + 8</c>、<c>inset = 4</c>。
    /// </para>
    /// <para>
    /// <b>分支 C</b>（窄屏，<c>pitch &lt; 76</c>）：<c>lens = min(84, span)</c>（固定）、
    /// <c>closed = (span-lens)/(count-1)</c>、<c>pitch = closed</c>、<c>inset = (lens-closed)/2</c>。
    /// 此时 <c>lens &gt; pitch</c>，相邻静止透镜会重叠。
    /// </para>
    /// <para>
    /// 判分支用的 <c>pitch</c> 取的是**分支 B 的公式值** <c>(span-8)/count</c>：分支 C 的 pitch 依赖
    /// lens、lens 又依赖分支选择，是循环定义，所以规格 L142 的条件只能以分支 B 的 pitch 表达。
    /// </para>
    /// <para>
    /// ⚠ <b>规格 §1.3 的内部不一致（已知，本实现以公式为准）</b>：由 L142 的条件
    /// <c>(span-8)/count >= 76</c>，5 项进入分支 B 要求 <c>span >= 388</c>（条宽 396）；但 §1.3
    /// 的临界宽度表与紧随其后的一句散文都写作"5 项需 span 380 / 条宽 388"（即全表统一少了 8，
    /// 恰好等于 <c>_barPadding*2</c>）。本实现按 L142 的公式（任务书亦明确"窄屏触发条件是
    /// <c>pitch &lt; 76</c>"），临界值为 <c>span = 76*count + 8</c>。
    /// </para>
    /// </summary>
    public static DockLayoutResult DockLayout(double span, int count)
    {
        // 分支 A（L139–141）：项数 0 或 1，透镜即整条。
        if (count <= 1)
        {
            return new DockLayoutResult(span - BarPadding * 2.0, span, BarPadding);
        }

        double regularPitch = (span - BarPadding * 2.0) / count;

        // 分支 B（L142–145）：常规；透镜比项宽出 BarPadding*2 = 8，左右不重叠。
        if (regularPitch + BarPadding * 2.0 >= MinLensWidth)
        {
            return new DockLayoutResult(regularPitch, regularPitch + BarPadding * 2.0, BarPadding);
        }

        // 分支 C（L146–148）：窄屏；透镜固定 MinLensWidth，间距按"扣掉一个透镜后平分"算，
        // inset 随之变大 —— 透镜向两侧压到邻居上。
        double narrowLens = Math.Min(MinLensWidth, span);
        double closedPitch = (span - narrowLens) / (count - 1);
        return new DockLayoutResult(closedPitch, narrowLens, (narrowLens - closedPitch) / 2.0);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 1.4 _lensRect(...) —— 透镜矩形公式（navigation_dock.dart L114–L131）
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 透镜矩形。参数与规格 L114–L131 一一对应。
    /// <para><paramref name="position"/>：项单位（0 = 第 0 项中心，可为连续值）；</para>
    /// <para><paramref name="stretch"/>：果冻值（见 <see cref="JellyTarget"/>）；</para>
    /// <para><paramref name="pitch"/>：项间距；<paramref name="width"/>：静止透镜宽度（= layout.lens）；</para>
    /// <para><paramref name="height"/>：条高（**由调用方传入**，本层不写死 62）；</para>
    /// <para><paramref name="lift"/>：0..1 的抬起度。</para>
    /// <para>
    /// 公式：<c>growth = 8*2*lift</c>、<c>lensWidth = (width+growth)*(1+stretch)</c>、
    /// <c>lensHeight = (height+growth)*(1-stretch*1.4)</c>、
    /// <c>left = (position+0.5)*pitch - lensWidth/2</c>、<c>top = (height-lensHeight)/2</c>。
    /// </para>
    /// <para>
    /// 代入可验证（规格 L198）：<c>lift=0, stretch=0</c> 时左边界为
    /// <c>(position+0.5)*pitch - width/2</c>，即静止透镜比它的项**左右各宽出 4**；
    /// <c>lift=1</c> 时四边各增长 8（纵向也增长，<c>top</c> 仍居中 → 这是"透镜必须能溢出 bar 边界"的原因之一）。
    /// </para>
    /// <para>
    /// 返回的是**条内坐标**。规格的 <c>build</c> 调用点还要再 <c>.shift(Offset(layout.inset, 0))</c>，
    /// 本函数不含该平移（由调用方用 <see cref="DockRect.Shift"/> 加）。
    /// </para>
    /// </summary>
    public static DockRect LensRect(
        double position,
        double stretch,
        double pitch,
        double width,
        double height,
        double lift)
    {
        double growth = LensGrowth * 2.0 * lift;
        double lensWidth = (width + growth) * (1.0 + stretch);
        double lensHeight = (height + growth) * (1.0 - stretch * JellyAspect);
        double left = (position + 0.5) * pitch - lensWidth / 2.0;
        double top = (height - lensHeight) / 2.0;
        return new DockRect(left, top, lensWidth, lensHeight);
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 辅助函数（navigation_dock.dart L106–L109、L111）
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 橡胶带：把越界位移压成"趋近但永不达到 <paramref name="limit"/>"的量。
    /// <para>规格 L106–L109：<c>limit * (1 - 1/(|overshoot| * 0.55/limit + 1)) * sign(overshoot)</c>。
    /// 其中 <c>0.55</c> 是规格中的字面系数，上游未给它命名。</para>
    /// <para>
    /// 两处调用（§3.5）：
    /// <c>_positionAt</c> 越界用 <c>limit = Overdrag = 0.35</c>（**项**单位）；
    /// <c>_slide</c> 的 <c>_stretch</c> 用 <c>limit = 条最短边 * PullLimit</c>（像素，条高 62 时 ≈13.6）。
    /// </para>
    /// <para><paramref name="limit"/> &lt;= 0 时返回 0（公式在此处会除零）。</para>
    /// </summary>
    public static double RubberBand(double overshoot, double limit)
    {
        if (limit <= 0.0 || overshoot == 0.0 || double.IsNaN(overshoot))
        {
            return 0.0;
        }

        double magnitude = Math.Abs(overshoot);
        double sign = overshoot < 0.0 ? -1.0 : 1.0;
        return limit * (1.0 - 1.0 / (magnitude * 0.55 / limit + 1.0)) * sign;
    }

    /// <summary>
    /// 软饱和：<c>1 - 2/(e^(2v) + 1)</c>（规格 L111）。
    /// <para>
    /// <b>值域说明（规格此处有一处不精确）</b>：规格 §5.1 写"∈ (0,1)"，但按公式实际值域是
    /// <c>(-1, 1)</c> 且为奇函数（<c>Saturate(-v) = -Saturate(v)</c>、<c>Saturate(0) = 0</c>）——
    /// 这一点与规格同句的"对称且软饱和"自洽，且 §5.2 的算例只用了非负实参。本实现照公式来。
    /// </para>
    /// <para>极大/极小入参不会抛异常：<c>e^(2v)</c> 溢出为 +∞ 时结果趋近 ±1。</para>
    /// </summary>
    public static double Saturate(double value) => 1.0 - 2.0 / (Math.Exp(2.0 * value) + 1.0);

    // ─────────────────────────────────────────────────────────────────────────
    // 悬停磁吸的**连续化**（本实现对上游的一处刻意偏离，理由见各处注释）
    //
    // 上游 _leanAt 的写法是：
    //     nearest = raw.round()                      // ← 阶跃
    //     lean    = nearest + (raw - nearest) * _hoverMagnet
    // 它让悬停块"吸附到最近项、只朝指针方向偏 20%"。问题在于 raw 跨过 n+0.5 时
    // nearest 从 n 跳到 n+1，**lean 瞬间跳变 (1 - _hoverMagnet) 项宽**（本项目
    // pitch≈85 DIP 时约 68 DIP，整整 4/5 个图标的宽度）。鼠标每次跨过两项中线，
    // 弹簧就被要求追一个瞬移过的新目标，视觉上是"猛地跳一下"，而不是滑过去。
    //
    // Flutter 里这个跳变被 Skia 的立即模式 + 更高的组合自由度掩盖得比较好；WPF 的
    // 保留模式 + 分层窗口下它非常刺眼。这里改用**同一个设计意图的 C¹ 连续版本**：
    //     lean = floor(raw) + h(raw - floor(raw))
    //     h(d) = d - A·sin(2πd)/(2π),  A = 1 - _hoverMagnet
    // 性质：h(0)=0、h(1)=1、h'(d)=1-A·cos(2πd) ∈ [1-A, 1+A] 恒非负（A≤1 时单调），
    // 且 h'(0)=h'(1)=0 —— 即"正对项中心时几乎不动（磁吸）"，"跨中线时移动最快"，
    // 与上游的观感一致，但**处处连续、一阶导数也连续**，没有任何瞬移点。
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 指针在条内的连续位置 <paramref name="raw"/>（项单位，0 = 第 0 项中心）→ 悬停块的
    /// **磁吸后**位置（项单位）。连续版本，替代上游 <c>_leanAt</c> 的 <c>round()</c> 阶跃。
    /// <para>
    /// <paramref name="magnet"/> 语义与上游 <see cref="HoverMagnet"/> 一致：
    /// <c>1</c> = 完全跟手（线性）、<c>0</c> = 最强吸附（项中心处导数为 0）。
    /// </para>
    /// <para>
    /// 越界不钳位（与上游一致）：指针在条两端之外时会得到负值或大于末项的值，
    /// 悬停块因此可以略微溢出条边界。
    /// </para>
    /// </summary>
    /// <param name="raw">指针的连续项单位位置。</param>
    /// <param name="magnet">磁吸强度 0..1，默认取 <see cref="HoverMagnet"/>（钳进 [0,1]）。</param>
    public static double HoverLean(double raw, double magnet = HoverMagnet)
    {
        if (!double.IsFinite(raw))
        {
            return 0.0;
        }

        double m = double.IsFinite(magnet) ? Math.Clamp(magnet, 0.0, 1.0) : HoverMagnet;
        double a = 1.0 - m;

        double origin = Math.Floor(raw);
        double d = raw - origin;                       // [0, 1)
        double h = d - a * Math.Sin(2.0 * Math.PI * d) / (2.0 * Math.PI);
        return origin + h;
    }

    /// <summary>
    /// 0..1 的 smoothstep：<c>t²(3-2t)</c>，两端一阶导数为 0（C¹），因此用它做"渐隐窗"
    /// 不会在窗口边界留下折点。
    /// </summary>
    /// <param name="t">归一化输入；≤0 返回 0，≥1 返回 1，非有限值返回 0。</param>
    public static double SmoothStep01(double t)
    {
        if (!double.IsFinite(t) || t <= 0.0)
        {
            return 0.0;
        }

        if (t >= 1.0)
        {
            return 1.0;
        }

        return t * t * (3.0 - 2.0 * t);
    }

    /// <summary>
    /// 悬停视差的权重窗：<paramref name="offset"/> 为 0 时取 1（满强度），
    /// 绝对值达到 <see cref="HoverReach"/> 时平滑降到 0。
    /// <para>
    /// 上游是 <c>Math.Abs(offset) &gt; 0.5 ? 0 : offset * …</c> —— 在 0.5 处权重从 1 直接
    /// 掉到 0，每项视差会**瞬间归零**再瞬间回来。这里换成 C¹ 窗，只为去掉那个折点。
    /// </para>
    /// </summary>
    public static double HoverWeight(double offset) =>
        1.0 - SmoothStep01(Math.Abs(offset) / HoverReach);

    /// <summary>悬停块从"完全隐去"到"完全显示"所跨的间距（项单位）。</summary>
    public const double HoverLensFadeSpan = 0.60;

    /// <summary>
    /// 悬停块与选中透镜同时出现时的**分离度**系数：<paramref name="separation"/> 是两者
    /// 中心的间距（项单位，带符号），返回 0（完全不画悬停块）到 1（满强度）。
    ///
    /// <para><b>为什么需要它</b>：两个高亮的**宽度都是 <c>lensWidth</c>**，所以当中心间距
    /// <c>|Δ| ≤ lensWidth / pitch</c> 时，两个圆角矩形的边缘已经相碰甚至叠在一起 —— 并集
    /// 轮廓不再是一个胶囊，而是一个带凹口的怪形状，且重叠处的 alpha 还会叠加（深色主题下
    /// 15% + 8% = 22%）。用户报告"多个高亮胶囊同时可见"正是此景：相邻两项同时被高亮时
    /// <c>|Δ| = 1</c> 项 <c>&lt; lensWidth/pitch ≈ 1.09</c>（本项目 5 项、条宽 434 时）。</para>
    ///
    /// <para><b>规则</b>：<c>|Δ| ≤ lensWidth / pitch</c>（几何上两个胶囊还会相碰）时悬停块
    /// 完全隐去；往后 <see cref="HoverLensFadeSpan"/> 项内用 C¹ 的 <see cref="SmoothStep01"/>
    /// 淡入到满强度。窗口两端一阶导数为 0，所以鼠标扫过时悬停块是"溶出 / 溶入"透镜，
    /// 不会引入新的跳变。</para>
    /// </summary>
    /// <param name="separation">两高亮中心的间距（项单位，<c>hoverPos - lensPos</c>，可用负值）。</param>
    /// <param name="pitch">项间距（把 <paramref name="lensWidth"/> 换算成项单位的基准）。</param>
    /// <param name="lensWidth">静止透镜宽度（= <see cref="DockLayoutResult.Lens"/>）。</param>
    /// <returns>0..1 的强度系数。</returns>
    public static double HoverLensClearance(double separation, double pitch, double lensWidth)
    {
        // 退化入参（pitch 非正 / 非有限）不下判断：宁可照旧显示悬停块，也不要因为一次
        // 布局异常把唯一的"指针在哪"反馈整个抹掉。
        if (!double.IsFinite(separation) || !double.IsFinite(pitch) || !double.IsFinite(lensWidth) || pitch <= 0.0)
        {
            return 1.0;
        }

        double start = Math.Max(0.0, lensWidth / pitch);   // 两个胶囊边缘相碰的间距（项）
        double span = HoverLensFadeSpan > 0.0 ? HoverLensFadeSpan : 1.0;
        return SmoothStep01((Math.Abs(separation) - start) / span);
    }


    /// <summary>
    /// 果冻形变合成公式（规格 §5.1 的 <c>_wobble()</c>）：由透镜移动速度与加速度算出形变目标。
    /// <para><c>braking = max(0, -acceleration * sign(velocity))</c>（与运动方向相反的加速度分量）</para>
    /// <para><c>target = JellyStretch * Saturate(|velocity| / JellySpeed) - JellySquash * Saturate(braking / JellyBrake)</c></para>
    /// <para>
    /// <paramref name="velocity"/> 单位是**项/秒**（<c>_lens</c> 弹簧的 <c>Velocity</c>），
    /// <paramref name="acceleration"/> 用该弹簧的 <c>Acceleration</c>。
    /// 返回值即传给 <see cref="LensRect"/> 的 <paramref name="stretch"/>：正 → 横向拉伸、
    /// 负 → 横向压缩（纵向变高）。
    /// </para>
    /// <para>
    /// 调用方应只在值变化时重设弹簧目标（<c>if (target != spring.Target) spring.SpringTo(target, ...)</c>）；
    /// 静止时本函数返回 0，而弹簧静止时 <c>Target</c> 读作当前值，所以该判断天然收敛。
    /// </para>
    /// </summary>
    public static double JellyTarget(double velocity, double acceleration)
    {
        double sign = velocity > 0.0 ? 1.0 : velocity < 0.0 ? -1.0 : 0.0;
        double braking = Math.Max(0.0, -acceleration * sign);
        return JellyStretch * Saturate(Math.Abs(velocity) / JellySpeed)
             - JellySquash * Saturate(braking / JellyBrake);
    }
}
