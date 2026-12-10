using System;
using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Fb.App.Controls;

/// <summary>
/// 「咔哒旋钮」—— 逐项照抄设计模板 <c>assets/motion/dial-knob.html</c> 的 <c>data-comp</c>
/// 样式与脚本（模板本身没有「改写自」注释行，故此处不添加）。
///
/// <para>
/// <b>照抄的数值（一个都没改）</b>：
/// </para>
/// <list type="bullet">
///   <item>旋钮直径 <c>118</c>；容器 <c>118+52=170</c>（给刻度留 15px 外扩 + 边距）。</item>
///   <item>角度行程 <c>A0=-135° / A1=135°</c>。</item>
///   <item>刻度 <b>25 根</b>（模板 <c>steps+1 = 24+1</c>）。**固定 25 根，与真实取值范围解耦**，
///         详见 <see cref="TickCount"/> 的注释。</item>
///   <item>刻度几何：宽 2 / 基础高 7 / 当前格高 13 / 圆角 2 / 距中心 <c>dialSize/2 + 15</c>；
///         未点亮 opacity .45。</item>
///   <item>刻度过渡：<c>height .25s cubic-bezier(.3,1.5,.5,1)</c>、<c>background-color .18s</c>、
///         <c>opacity .18s</c>；当前格光晕 <c>0 0 8px</c> 主色 70%。</item>
///   <item>越过一格：旋钮 <c>scale .97</c> 保持 <c>70ms</c>，<c>transition:scale .12s</c>。</item>
///   <item>数字位移动画 <c>.22s cubic-bezier(.2,.8,.2,1)</c>，起点 <c>translateY(±55%)</c> + <c>opacity .2</c>；
///         数字框高 <c>30</c>、字 <c>600 26px</c>、<c>tabular-nums</c>、<c>letter-spacing -.02em</c>；
///         单位 <c>11px/600/.06em</c>；数值块与数字间距 <c>1px</c>。</item>
///   <item>拖动棘轮：<c>ang = raw + (near-raw)*0.35 + (base-raw)*0.3</c>，越界阻尼 8°、系数 <c>0.3</c>。</item>
///   <item>松手弹簧：<c>a = -260*(ang-goal) - 22*v</c>，静止阈值 <c>0.05</c>（角度与速度各一）。</item>
///   <item>焦点环 <c>2px</c> 主色、偏移 <c>4px</c>。</item>
/// </list>
///
/// <para>
/// <b>为什么是自绘 <see cref="FrameworkElement"/></b>：WPF 没有 <c>conic-gradient</c>、
/// 没有 CSS 的 <c>cubic-bezier</c> 缓动 API，也没有「按住拖动 + 角度吸附」的现成控件。
/// 自绘能把模板的几何与数值按像素级还原。
/// </para>
/// </summary>
public sealed class DialKnob : FrameworkElement
{
    // ── 模板数值常量（来自 dial-knob.html 的 <style data-comp> / <script data-comp>）──

    /// <summary>角度行程起点（模板 <c>const A0 = -135</c>）。</summary>
    private const double A0 = -135.0;

    /// <summary>角度行程终点（模板 <c>const A1 = 135</c>）。</summary>
    private const double A1 = 135.0;

    /// <summary>
    /// 视觉刻度数量：**固定 25 根**，等于模板 <c>data-min=16 / data-max=40</c> 时的 <c>steps+1</c>。
    ///
    /// <para>
    /// ⚠ <b>它与真实取值范围是解耦的</b>（用户 2026-12-10 裁决）：UI 是呈现给人的表演，
    /// 不是数据的镜像。所以 60–95（36 个值）和 10–240（230 个值）两个旋钮都用同样 25 根刻度、
    /// 同样的咔哒节奏；真实值仍按真实范围线性映射，精度一点不损失。
    /// 亮起的刻度 = <c>round(已走比例 × 24)</c>，不要求 1:1 对应。
    /// </para>
    /// </summary>
    private const int TickCount = 25;

    /// <summary>最后一根刻度的索引（<c>TickCount-1</c>，即模板的 <c>steps</c>）。</summary>
    private const int LastTick = TickCount - 1;

    /// <summary>刻度距旋钮边缘的距离（模板 <c>translateY(calc(var(--dl-size)/-2 - 15px))</c> 的 15）。</summary>
    private const double TickGap = 15.0;

    /// <summary>刻度基础高度（模板 <c>height:7px</c>）。</summary>
    private const double TickBaseHeight = 7.0;

    /// <summary>当前刻度的加长高度（模板 <c>.cur{height:13px}</c>）。</summary>
    private const double TickCurrentHeight = 13.0;

    /// <summary>刻度宽度（模板 <c>width:2px</c>）。</summary>
    private const double TickWidth = 2.0;

    /// <summary>刻度未点亮时的不透明度（模板 <c>opacity:.45</c>）。</summary>
    private const double TickDimOpacity = 0.45;

    /// <summary>刻度过渡：高度时长的毫秒（模板 <c>height .25s</c>）。</summary>
    private const double TickHeightMs = 250.0;

    /// <summary>刻度过渡：颜色/不透明度时长的毫秒（模板 <c>.18s</c>）。</summary>
    private const double TickFadeMs = 180.0;

    /// <summary>越过一格的按压电平持续毫秒（模板 <c>setTimeout(..., 70)</c>）。</summary>
    private const double PulseHoldMs = 70.0;

    /// <summary>旋钮缩放过渡毫秒（模板 <c>transition:scale .12s</c>）。</summary>
    private const double PulseScaleMs = 120.0;

    /// <summary>刻度按压时的旋钮缩放比（模板 <c>.tick .dl-knob{scale:.97}</c>）。</summary>
    private const double PulseScale = 0.97;

    /// <summary>数字位移动画时长毫秒（模板 <c>animation:dl-up .22s</c>）。</summary>
    private const double NumberSlideMs = 220.0;

    /// <summary>数字框高度（模板 <c>.dl-num{height:30px}</c>）。</summary>
    private const double NumberBoxHeight = 30.0;

    /// <summary>数字字号（模板 <c>26px</c>）。</summary>
    private const double NumberFontSize = 26.0;

    /// <summary>单位字号（模板 <c>.dl-unit{font-size:11px}</c>）。</summary>
    private const double UnitFontSize = 11.0;

    /// <summary>数字与单位之间的间距（模板 <c>gap:1px</c>）。</summary>
    private const double ValueGap = 1.0;

    /// <summary>拖动越界阻尼（模板 <c>Math.max(A0 - 8, Math.min(A1 + 8, ...))</c>）。</summary>
    private const double OverDrag = 8.0;

    /// <summary>拖动棘轮吸附系数（模板 <c>(near - raw) * 0.35</c>）。</summary>
    private const double RatchetPull = 0.35;

    /// <summary>拖动越界回弹系数（模板 <c>(drag.base - raw) * 0.3</c>）。</summary>
    private const double OverDragReturn = 0.3;

    /// <summary>松手弹簧刚度项（模板 <c>const a = -260 * (ang - goal) - 22 * v</c>）。</summary>
    private const double SpringStiffness = 260.0;

    /// <summary>松手弹簧阻尼项（模板同行的 <c>22</c>）。</summary>
    private const double SpringDamping = 22.0;

    /// <summary>弹簧静止阈值（模板 <c>Math.abs(ang - goal) &gt; 0.05 || Math.abs(v) &gt; 0.05</c>）。</summary>
    private const double SpringRest = 0.05;

    /// <summary>
    /// 旋钮外圈留白（模板 <c>width:calc(var(--dl-size) + 52px)</c>）。
    /// <para>
    /// 这 52 是**总留白**，即每边 26。模板的刻度落在 <c>dl-size/2 + 15</c> 处、刻度自身高 7~13，
    /// 所以刻度最外沿在 <c>dl-size/2 + 15 + 6.5 ≈ dl-size/2 + 21.5</c>，26 的每边留白足够容纳。
    /// 之前这里既用了 52 当"每边余量"（实际得到 dl-size-52 的直径），又把 TickGap=15 原样加上，
    /// 于是刻度被推到控件边界外、被裁掉一半，视觉上成了"两圈重影刻度"。
    /// </para>
    /// </summary>
    private const double DialMargin = 52.0;

    /// <summary>每边实际可用的留白（总留白的一半）。刻度定位与直径都要按它来算。</summary>
    private const double DialPadPerSide = DialMargin / 2.0;

    // ── 依赖属性 ──────────────────────────────────────────────────────────

    /// <summary>当前值。<b>TwoWay 可绑</b>。写入会按 <see cref="Step"/> 量化并夹到 [Minimum, Maximum]。</summary>
    public static readonly DependencyProperty ValueProperty = DependencyProperty.Register(
        nameof(Value), typeof(double), typeof(DialKnob),
        new FrameworkPropertyMetadata(
            0.0,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault | FrameworkPropertyMetadataOptions.AffectsRender,
            OnValueChanged,
            CoerceValue));

    /// <summary>下限。</summary>
    public static readonly DependencyProperty MinimumProperty = DependencyProperty.Register(
        nameof(Minimum), typeof(double), typeof(DialKnob),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender, OnRangeChanged));

    /// <summary>上限。</summary>
    public static readonly DependencyProperty MaximumProperty = DependencyProperty.Register(
        nameof(Maximum), typeof(double), typeof(DialKnob),
        new FrameworkPropertyMetadata(100.0, FrameworkPropertyMetadataOptions.AffectsRender, OnRangeChanged));

    /// <summary>值的粒度（吸附步长）。</summary>
    public static readonly DependencyProperty StepProperty = DependencyProperty.Register(
        nameof(Step), typeof(double), typeof(DialKnob),
        new FrameworkPropertyMetadata(1.0, FrameworkPropertyMetadataOptions.AffectsRender, OnRangeChanged));

    /// <summary>单位文字（模板 <c>.dl-unit</c> 的内容，如 <c>°C</c>）。</summary>
    public static readonly DependencyProperty UnitProperty = DependencyProperty.Register(
        nameof(Unit), typeof(string), typeof(DialKnob),
        new FrameworkPropertyMetadata(string.Empty, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>旋钮直径（模板 <c>--dl-size:118px</c>）。</summary>
    public static readonly DependencyProperty DialSizeProperty = DependencyProperty.Register(
        nameof(DialSize), typeof(double), typeof(DialKnob),
        new FrameworkPropertyMetadata(118.0, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>主色（模板 <c>--color-primary</c>，本项目用 <c>AccentBrush</c>）。</summary>
    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(DialKnob),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnBrushChanged));

    /// <summary>旋钮面（模板 <c>--color-surface</c>，本项目用 <c>CardAltBrush</c>）。</summary>
    public static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        nameof(SurfaceBrush), typeof(Brush), typeof(DialKnob),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnBrushChanged));

    /// <summary>文字色（模板 <c>--color-text</c>）。</summary>
    public static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(
        nameof(TextBrush), typeof(Brush), typeof(DialKnob),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnBrushChanged));

    /// <summary>弱化色（刻度未点亮 / 单位文字，模板 <c>--color-muted</c>）。</summary>
    public static readonly DependencyProperty MutedBrushProperty = DependencyProperty.Register(
        nameof(MutedBrush), typeof(Brush), typeof(DialKnob),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnBrushChanged));

    /// <summary>描边色（模板 <c>--color-line</c>）。</summary>
    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(DialKnob),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnBrushChanged));

    /// <summary>
    /// 数字字体。**属性名刻意不叫 <c>FontFamily</c>**：那样在类内部会与
    /// <see cref="System.Windows.Media.FontFamily"/> 这个类型名撞车（编译器报
    /// CS0119「是一个类型，这在给定的上下文中无效」）。
    /// </summary>
    public static readonly DependencyProperty DialFontFamilyProperty = DependencyProperty.Register(
        nameof(DialFontFamily), typeof(FontFamily), typeof(DialKnob),
        new FrameworkPropertyMetadata(
            new FontFamily("Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI"),
            FrameworkPropertyMetadataOptions.AffectsRender));

    // ── 运行时状态 ─────────────────────────────────────────────────────────

    private readonly FramePump _pump;
    private readonly Tween[] _tickHeight = new Tween[TickCount];
    private readonly Tween[] _tickOn = new Tween[TickCount];
    private readonly double[] _tickGlow = new double[TickCount];

    private readonly Tween _scale = Tween.Create(1.0);
    private readonly Tween _numberSlide = Tween.Create(0.0);
    private readonly Tween _numberFade = Tween.Create(1.0);

    private double _angle;          // 当前旋钮角度（度）
    private double _velocity;       // 弹簧速度（度/秒）
    private double _goal;           // 弹簧目标角度
    private bool _springing;

    private bool _dragging;
    private double _dragAnchor;     // 上一帧的指针角（模板 drag.a）
    private double _dragBase;       // 累计的原始角度（模板 drag.base）

    private double _clockMs;        // 单调时钟（毫秒）
    private int _shownTick = -1;    // 上次看到的当前刻度索引（越格时触发按压）
    private double _numberOffset;   // 数字当前纵向偏移（像素）
    private double _numberAnimDir;  // 数字位移方向（+1 = 从下方上移）
    private bool _initialized;

    private Geometry? _bodyTexture;
    private Geometry? _ringTexture;
    private double _cacheSize = -1.0;

    /// <summary>构造。</summary>
    public DialKnob()
    {
        Focusable = true;
        FocusVisualStyle = null;      // 模板的焦点环是画在旋钮上的，不要 WPF 那个虚线框
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = false;
        _pump = new FramePump(OnFrame);

        for (var i = 0; i < TickCount; i++)
        {
            _tickHeight[i] = Tween.Create(TickBaseHeight);
            _tickOn[i] = Tween.Create(0.0);
        }
    }

    // ── CLR 包装 ──────────────────────────────────────────────────────────

    /// <summary>当前值。</summary>
    public double Value
    {
        get => (double)GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    /// <summary>下限。</summary>
    public double Minimum
    {
        get => (double)GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    /// <summary>上限。</summary>
    public double Maximum
    {
        get => (double)GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    /// <summary>粒度。</summary>
    public double Step
    {
        get => (double)GetValue(StepProperty);
        set => SetValue(StepProperty, value);
    }

    /// <summary>单位文字。</summary>
    public string Unit
    {
        get => (string)GetValue(UnitProperty);
        set => SetValue(UnitProperty, value);
    }

    /// <summary>旋钮直径。</summary>
    public double DialSize
    {
        get => (double)GetValue(DialSizeProperty);
        set => SetValue(DialSizeProperty, value);
    }

    /// <summary>数字字体。</summary>
    public FontFamily DialFontFamily
    {
        get => (FontFamily)GetValue(DialFontFamilyProperty);
        set => SetValue(DialFontFamilyProperty, value);
    }

    /// <summary>主色。</summary>
    public Brush? AccentBrush
    {
        get => (Brush?)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    /// <summary>旋钮面。</summary>
    public Brush? SurfaceBrush
    {
        get => (Brush?)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }

    /// <summary>文字色。</summary>
    public Brush? TextBrush
    {
        get => (Brush?)GetValue(TextBrushProperty);
        set => SetValue(TextBrushProperty, value);
    }

    /// <summary>弱化色。</summary>
    public Brush? MutedBrush
    {
        get => (Brush?)GetValue(MutedBrushProperty);
        set => SetValue(MutedBrushProperty, value);
    }

    /// <summary>描边色。</summary>
    public Brush? LineBrush
    {
        get => (Brush?)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    // ── 值 ↔ 角度 ─────────────────────────────────────────────────────────

    /// <summary>一个「量化格」对应的真实值跨度（真实值域 ÷ 粒度）。</summary>
    private double TotalSteps
    {
        get
        {
            var span = Maximum - Minimum;
            var step = Step > 0 ? Step : 1.0;
            var steps = span / step;
            return steps > 0 ? steps : 1.0;
        }
    }

    /// <summary>角度 → 量化后的真实值（模板 <c>toVal</c>）。</summary>
    private double ValueAtAngle(double angle)
    {
        var ratio = (angle - A0) / (A1 - A0);
        var raw = Minimum + (Math.Round(ratio * TotalSteps) * (Step > 0 ? Step : 1.0));
        return ClampValue(raw);
    }

    /// <summary>真实值 → 角度（模板 <c>toAng</c>）。</summary>
    private double AngleOfValue(double value)
    {
        var ratio = TotalSteps <= 0 ? 0.0 : (value - Minimum) / (Maximum - Minimum);
        return A0 + ((A1 - A0) * Math.Clamp(ratio, 0.0, 1.0));
    }

    private double ClampValue(double value)
    {
        var step = Step > 0 ? Step : 1.0;
        var snapped = Minimum + (Math.Round((value - Minimum) / step) * step);
        return Math.Clamp(snapped, Minimum, Maximum);
    }

    /// <summary>
    /// 当前刻度索引 = <c>round(已走比例 × 24)</c>。
    /// <para>
    /// 这是「25 根装饰刻度」与「真实值域」之间的唯一换算点：比例取自真实值，索引落进 0..24。
    /// 模板是 <c>val - min</c>（1:1），这里换成比例 —— 这是用户裁决的解耦方案 A。
    /// </para>
    /// </summary>
    private int CurrentTickIndex()
    {
        var span = Maximum - Minimum;
        var ratio = span <= 0 ? 0.0 : (Value - Minimum) / span;
        return (int)Math.Clamp(Math.Round(ratio * LastTick), 0, LastTick);
    }

    // ── 依赖属性回调 ──────────────────────────────────────────────────────

    private static object CoerceValue(DependencyObject d, object baseValue)
    {
        var knob = (DialKnob)d;
        var raw = baseValue is double v ? v : 0.0;
        if (double.IsNaN(raw) || double.IsInfinity(raw))
        {
            return knob.Minimum;
        }

        return knob.ClampValue(raw);
    }

    private static void OnRangeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var knob = (DialKnob)d;
        knob.CoerceValue(ValueProperty);
        if (!knob._initialized)
        {
            return;
        }

        // 范围变了就重新算目标角度；不打断拖动中的手感。
        if (!knob._dragging)
        {
            knob.SpringToValue();
        }
    }

    private static void OnBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((DialKnob)d).InvalidateTexureCache();

    private static void OnValueChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var knob = (DialKnob)d;
        var value = (double)e.NewValue;

        if (!knob._initialized)
        {
            // 首帧：直接就位，不要从 0 飞过来。
            knob._angle = knob.AngleOfValue(value);
            knob._goal = knob._angle;
            return;
        }

        knob.AnimateNumber(value, (double)e.OldValue);

        if (knob._dragging)
        {
            // 拖动中：角度由指针决定，值只是结果，不能反过来推角度。
            return;
        }

        knob.SpringToValue();
    }

    // ── 动画驱动 ──────────────────────────────────────────────────────────

    private void SpringToValue()
    {
        _goal = AngleOfValue(Value);
        if (Math.Abs(_angle - _goal) <= SpringRest && Math.Abs(_velocity) <= SpringRest)
        {
            _angle = _goal;
            _velocity = 0.0;
            InvalidateVisual();
            return;
        }

        _springing = true;
        _pump.Run();
    }

    private void AnimateNumber(double value, double oldValue)
    {
        var delta = value - oldValue;
        if (Math.Abs(delta) < 1e-9)
        {
            return;
        }

        // 模板：nv > val → 'up'（从下方 55% 处滑上来）；nv < val → 'down'（从上方滑下来）。
        _numberAnimDir = delta > 0 ? 1.0 : -1.0;
        _numberSlide.Jump(_numberAnimDir * NumberBoxHeight * 0.55);
        _numberFade.Jump(0.2);
        _numberSlide.Retarget(0.0, NumberSlideMs, NumberEase, _clockMs);
        _numberFade.Retarget(1.0, NumberSlideMs, NumberEase, _clockMs);
        _pump.Run();
    }

    /// <summary>模板数字位移的 <c>cubic-bezier(.2,.8,.2,1)</c>。</summary>
    private static double NumberEase(double t) => CssEase.Bezier(0.2, 0.8, 0.2, 1.0, t);

    /// <summary>模板刻度高度的 <c>cubic-bezier(.3,1.5,.5,1)</c>（1.5 会先冲过头再回落）。</summary>
    private static double TickEase(double t) => CssEase.Bezier(0.3, 1.5, 0.5, 1.0, t);

    private void OnFrame(double dtMs)
    {
        _clockMs += dtMs;
        var busy = false;

        // ① 松手弹簧（模板 spring()：a = -260*(ang-goal) - 22*v，按 1/60s 步长积分）
        if (_springing)
        {
            var dt = dtMs > 0 ? dtMs / 1000.0 : 1.0 / 60.0;
            var accel = (-SpringStiffness * (_angle - _goal)) - (SpringDamping * _velocity);
            _velocity += accel * dt;
            _angle += _velocity * dt;

            if (Math.Abs(_angle - _goal) <= SpringRest && Math.Abs(_velocity) <= SpringRest)
            {
                _angle = _goal;
                _velocity = 0.0;
                _springing = false;
            }
            else
            {
                busy = true;
            }
        }

        // ② 刻度（高度 + 点亮）
        var current = CurrentTickIndex();
        for (var i = 0; i < TickCount; i++)
        {
            var heightTarget = i == current ? TickCurrentHeight : TickBaseHeight;
            var onTarget = i <= current ? 1.0 : 0.0;
            if (!_tickHeight[i].IsActive(_clockMs) && Math.Abs(_tickHeight[i].To - heightTarget) > 1e-9)
            {
                _tickHeight[i].Retarget(heightTarget, TickHeightMs, TickEase, _clockMs);
            }

            if (!_tickOn[i].IsActive(_clockMs) && Math.Abs(_tickOn[i].To - onTarget) > 1e-9)
            {
                _tickOn[i].Retarget(onTarget, TickFadeMs, Linear, _clockMs);
            }

            if (_tickHeight[i].IsActive(_clockMs) || _tickOn[i].IsActive(_clockMs))
            {
                busy = true;
            }

            _tickGlow[i] = Math.Max(0.0, Math.Min(1.0, (_tickHeight[i].Value(_clockMs) - TickBaseHeight) / (TickCurrentHeight - TickBaseHeight)));
        }

        // ③ 越格按压（模板 .tick 类保持 70ms，scale .97 / 过渡 .12s）
        if (current != _shownTick)
        {
            _shownTick = current;
            _scale.Retarget(PulseScale, PulseScaleMs, Linear, _clockMs);
            _scale.Retarget(1.0, PulseScaleMs, Linear, _clockMs + PulseHoldMs);
        }

        if (_scale.IsActive(_clockMs))
        {
            busy = true;
        }

        // ④ 数字位移
        if (_numberSlide.IsActive(_clockMs) || _numberFade.IsActive(_clockMs))
        {
            busy = true;
        }

        _numberOffset = _numberSlide.Value(_clockMs);
        InvalidateVisual();

        if (!busy)
        {
            _pump.Stop();
        }
    }

    /// <summary>模板里的 linear 缓动（用于没有指定 cubic-bezier 的过渡）。</summary>
    private static double Linear(double t) => t;

    // ── 输入：拖动 / 键盘（触摸会被提升为鼠标事件，走同一条路）──────────────

    /// <summary>指针相对控件中心的角度（模板 <c>angleAt</c>：<c>atan2(dx, -dy)</c>）。</summary>
    private double AngleAt(Point point)
    {
        var dx = point.X - (ActualWidth / 2.0);
        var dy = point.Y - (ActualHeight / 2.0);
        return Math.Atan2(dx, -dy) * 180.0 / Math.PI;
    }

    // ── 触摸支持（T41）────────────────────────────────────────────────────
    //
    // 为什么必须单独写：WPF 会把 Touch 提升成鼠标事件，但那**只在元素没有显式处理触摸时**才发生。
    // 一旦父级有 ScrollViewer 的 PanningMode（本项目的页面正为此设了 VerticalOnly），触摸手指的
    // 移动会被滚动容器当作"pan 手势"吃掉，本控件就收不到 MouseMove → 旋钮拖不动。
    // 这里显式接管 Touch 并标记 e.Handled，把触摸流从滚动手势里抢过来；
    // 鼠标路径保持原样不动（桌面用户仍走 OnMouseXxx）。

    /// <inheritdoc/>
    protected override void OnTouchDown(TouchEventArgs e)
    {
        base.OnTouchDown(e);
        if (!_dragging)
        {
            BeginDrag(e.GetTouchPoint(this).Position);
            CaptureTouch(e.TouchDevice);
        }

        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnTouchMove(TouchEventArgs e)
    {
        base.OnTouchMove(e);
        if (_dragging)
        {
            ApplyDrag(e.GetTouchPoint(this).Position);
        }

        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnTouchUp(TouchEventArgs e)
    {
        base.OnTouchUp(e);
        if (_dragging)
        {
            EndDrag();
        }

        ReleaseTouchCapture(e.TouchDevice);
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnLostTouchCapture(TouchEventArgs e)
    {
        base.OnLostTouchCapture(e);
        EndDrag();
    }

    /// <summary>开始一次拖动（鼠标与触摸共用）。<paramref name="point"/> 是控件内坐标。</summary>
    private void BeginDrag(Point point)
    {
        Focus();
        _pump.Stop();          // 模板 cancelAnimationFrame(raf)：按下立刻掐断弹簧
        _springing = false;
        _velocity = 0.0;
        _dragging = true;
        _dragAnchor = AngleAt(point);
        _dragBase = _angle;
        _scale.Jump(1.0);
        Cursor = Cursors.SizeAll;
    }

    /// <summary>把拖动位置应用到角度与值（鼠标与触摸共用）。</summary>
    private void ApplyDrag(Point point)
    {
        var current = AngleAt(point);
        var delta = current - _dragAnchor;
        if (delta > 180.0)
        {
            delta -= 360.0;
        }
        else if (delta < -180.0)
        {
            delta += 360.0;
        }

        _dragAnchor += delta;
        _dragBase = Math.Clamp(_dragBase + delta, A0 - OverDrag, A1 + OverDrag);

        // 越界有阻尼；格子之间轻微吸附，手感像有棘轮（模板逐字）。
        var raw = Math.Clamp(_dragBase, A0, A1);
        var near = AngleOfValue(ValueAtAngle(raw));
        _angle = raw + ((near - raw) * RatchetPull) + ((_dragBase - raw) * OverDragReturn);

        // 值由角度决定（不是反过来）：这保证"按实际粒度吸附"与视觉位置永远一致。
        Value = ValueAtAngle(_angle);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);

        // 触摸被提升成鼠标事件时不要重复开始一次拖动（Touch 路径已接管）。
        if (_dragging)
        {
            e.Handled = true;
            return;
        }

        BeginDrag(e.GetPosition(this));
        CaptureMouse();
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging)
        {
            return;
        }

        ApplyDrag(e.GetPosition(this));
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        EndDrag();
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        EndDrag();
    }

    private void EndDrag()
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        Cursor = Cursors.Hand;
        if (IsMouseCaptured)
        {
            ReleaseMouseCapture();
        }

        // 模板：goal = toAng(最近的格) → 弹簧落位。
        _goal = AngleOfValue(Value);
        _springing = true;
        _pump.Run();
    }

    /// <inheritdoc/>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        // 模板 keydown：{ ArrowRight: 1, ArrowUp: 1, ArrowLeft: -1, ArrowDown: -1 }
        var dir = e.Key switch
        {
            Key.Right => 1.0,
            Key.Up => 1.0,
            Key.Left => -1.0,
            Key.Down => -1.0,
            _ => 0.0,
        };

        if (dir == 0.0)
        {
            return;
        }

        e.Handled = true;
        var step = Step > 0 ? Step : 1.0;
        var next = ClampValue(Value + (dir * step));
        _goal = AngleOfValue(next);
        _springing = true;
        _pump.Run();

        // 键盘调值时值立即生效（松手弹簧只负责把角度追上去）。
        Value = next;
        InvalidateVisual();
    }

    // ── 布局 ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size availableSize)
    {
        // 固有尺寸 = 旋钮直径 + 每边留白 × 2。
        // 每边留白必须容纳刻度：刻度中心在 radius+TickGap(=15)，刻度自身半高最大 6.5，
        // 所以至少需要 15+7=22；DialPadPerSide=26 已覆盖并留 4 的余量。
        var side = DialSize + (DialPadPerSide * 2.0);
        return new Size(
            Math.Min(side, double.IsInfinity(availableSize.Width) ? side : availableSize.Width),
            Math.Min(side, double.IsInfinity(availableSize.Height) ? side : availableSize.Height));
    }

    /// <inheritdoc/>
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        InvalidateTexureCache();
        if (!_initialized && ActualWidth > 1)
        {
            _initialized = true;
            _angle = AngleOfValue(Value);
            _goal = _angle;
            _shownTick = CurrentTickIndex();
        }
    }

    // ── 绘制 ─────────────────────────────────────────────────────────────

    private void InvalidateTexureCache()
    {
        _bodyTexture = null;
        _ringTexture = null;
        _cacheSize = -1.0;
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext dc)
    {
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 8 || height < 8)
        {
            return;
        }

        // 透明底：让整个 170×170 都是可点区域（模板的 cursor:grab 覆盖整块）。
        dc.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        var center = new Point(width / 2.0, height / 2.0);
        // 直径：控件短边扣掉每边留白（不是扣掉总留白 52，那会把旋钮缩掉一半）
        var dialSize = Math.Min(DialSize, Math.Min(width, height) - (DialPadPerSide * 2.0));
        if (dialSize < 24)
        {
            return;
        }

        var radius = dialSize / 2.0;

        var accent = ResolveColor(AccentBrush, Color.FromRgb(0x4C, 0x8D, 0xFF));
        var surface = ResolveColor(SurfaceBrush, Color.FromRgb(0x33, 0x36, 0x3B));
        var text = ResolveColor(TextBrush, Color.FromRgb(0xE8, 0xEA, 0xED));
        var muted = ResolveColor(MutedBrush, Color.FromRgb(0x9A, 0xA0, 0xA6));
        var line = ResolveColor(LineBrush, Color.FromRgb(0x4A, 0x4D, 0x55));

        DrawTicks(dc, center, radius, accent, muted);

        // 旋钮（模板 .dl-knob{transform:rotate(var(--r)) scale(var(--s))}）：
        // 旋转包住整颗旋钮 —— 包括偏心的高光与指示点，这是模板本来的行为。
        var scale = _scale.Value(_clockMs);
        dc.PushTransform(new RotateTransform(_angle, center.X, center.Y));
        var scaleTransform = new ScaleTransform(scale, scale, center.X, center.Y);
        dc.PushTransform(scaleTransform);
        DrawKnobBody(dc, center, radius, surface, text, line, accent);
        dc.Pop();
        dc.Pop();

        DrawValue(dc, center, radius, text, muted);
        DrawFocusRing(dc, center, radius, accent);
    }

    /// <summary>25 根刻度（模板 <c>.dl-ticks i</c>）。</summary>
    private void DrawTicks(DrawingContext dc, Point center, double radius, Color accent, Color muted)
    {
        var tickRadius = radius + TickGap;
        var stepAngle = (A1 - A0) / LastTick;

        for (var i = 0; i < TickCount; i++)
        {
            var angle = A0 + (stepAngle * i);
            var radians = angle * Math.PI / 180.0;
            var tickCenter = new Point(
                center.X + (tickRadius * Math.Sin(radians)),
                center.Y - (tickRadius * Math.Cos(radians)));

            var heightValue = _tickHeight[i].Value(_clockMs);
            var on = _tickOn[i].Value(_clockMs);
            var glow = _tickGlow[i];

            // on：主色 + opacity 1；off：弱化色 + opacity .45（模板 .on / 基础态）
            var color = Lerp(muted, accent, on);
            var alpha = Lerp(TickDimOpacity, 1.0, on);

            if (glow > 0.01)
            {
                // 模板 .cur{box-shadow:0 0 8px accent 70%}：用一圈径向渐变的柔光近似。
                var glowRadius = 8.0 * glow;
                var glowBrush = new RadialGradientBrush(
                    Color.FromArgb((byte)(Math.Clamp(0.7 * glow, 0, 1) * 200), accent.R, accent.G, accent.B),
                    Color.FromArgb(0, accent.R, accent.G, accent.B))
                {
                    MappingMode = BrushMappingMode.Absolute,
                    Center = tickCenter,
                    GradientOrigin = tickCenter,
                    RadiusX = glowRadius,
                    RadiusY = glowRadius,
                };
                glowBrush.Freeze();
                dc.DrawEllipse(glowBrush, null, tickCenter, glowRadius, glowRadius);
            }

            var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)Math.Clamp(alpha * 255.0, 0, 255), color.R, color.G, color.B)), TickWidth);
            var tickRect = new Rect(tickCenter.X - (TickWidth / 2.0), tickCenter.Y - (heightValue / 2.0), TickWidth, heightValue);
            dc.PushTransform(new RotateTransform(angle, tickCenter.X, tickCenter.Y));
            dc.DrawRoundedRectangle(pen.Brush, null, tickRect, 1.0, 1.0);
            dc.Pop();
        }
    }

    /// <summary>旋钮本体：径向渐变面 + 两套细纹理 + 内外阴影 + 边缘线 + 指示点。</summary>
    private void DrawKnobBody(DrawingContext dc, Point center, double radius, Color surface, Color text, Color line, Color accent)
    {
        // ① 外投影（模板 0 3px 6px rgba(0,0,0,.08) + 0 18px 36px -12px rgba(0,0,0,.35)）
        DrawSoftShadow(dc, new Point(center.X, center.Y + 3.0), radius + 1.0, 6.0, 0.08);
        DrawSoftShadow(dc, new Point(center.X, center.Y + 10.0), radius + 6.0, 22.0, 0.35);

        // ② 面：radial-gradient(circle at 50% 30%, color-mix(surface,#fff 30%), surface 60%)
        var highlight = Mix(surface, Colors.White, 30.0 / 130.0);
        var faceBrush = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = new Point(center.X, center.Y - (radius * 0.2)), // 50%/30% → 圆心上方 20%R
            GradientOrigin = new Point(center.X, center.Y - (radius * 0.2)),
            RadiusX = radius * 0.86,
            RadiusY = radius * 0.86,
        };
        faceBrush.GradientStops.Add(new GradientStop(highlight, 0.0));
        faceBrush.GradientStops.Add(new GradientStop(surface, 0.6));
        faceBrush.Freeze();
        dc.DrawEllipse(faceBrush, null, center, radius, radius);

        // ③ 细纹理（两套 conic 重复渐变 → 各自合并成一个几何，一次填充）
        //    ⚠ 关键：GetTextures 生成的几何是**以原点 (0,0) 为圆心**的（PieWedge/AnnularSector 都按
        //    radius 从原点量角）。若不先把画笔原点平移到旋钮中心，整块纹理会被画到控件左上角外侧，
        //    看起来就是"旁边多出一圈密刻度"——这正是之前反复出现的重影。
        var texture = GetTextures(radius);
        dc.PushTransform(new TranslateTransform(center.X, center.Y));
        if (texture.Body is { } body)
        {
            var bodyBrush = new SolidColorBrush(Color.FromArgb((byte)(255 * 0.025), 0, 0, 0));
            bodyBrush.Freeze();
            dc.DrawGeometry(bodyBrush, null, body);
        }

        if (texture.Ring is { } ring)
        {
            // color-mix(in srgb, text 6%, transparent)
            var ringColor = Color.FromArgb((byte)(255 * 0.06), text.R, text.G, text.B);
            var ringBrush = new SolidColorBrush(ringColor);
            ringBrush.Freeze();
            dc.DrawGeometry(ringBrush, null, ring);
        }

        dc.Pop();

        // ④ 内阴影：inset 0 -2px 4px rgba(0,0,0,.08)（底部暗）
        //    T41：顶部高光（inset 0 1px 1px rgba(255,255,255,.7)）按用户要求去掉 ——
        //    它让旋钮看起来像有光源照射的实体按钮，与「纯净圆盘」的观感不符。
        var bottomShade = new LinearGradientBrush(
            Color.FromArgb(0, 0, 0, 0),
            Color.FromArgb(20, 0, 0, 0),
            new Point(0.5, 0.6), new Point(0.5, 1.0));
        bottomShade.Freeze();
        dc.DrawEllipse(null, new Pen(bottomShade, 2.4), center, radius - 2.2, radius - 2.2);

        // ⑤ 边缘线（模板 0 0 0 .5px var(--color-line)）
        dc.DrawEllipse(null, new Pen(new SolidColorBrush(line), 1.0), center, radius - 0.4, radius - 0.4);

        // ⑥ 指示点（模板 .dl-knob::after：left 50% top 12px，6×6，外圈 2px 22% 主色晕）
        var dotCenter = new Point(center.X, center.Y - (radius - 15.0));
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb((byte)(255 * 0.22), accent.R, accent.G, accent.B)), null, dotCenter, 5.0, 5.0);
        dc.DrawEllipse(new SolidColorBrush(accent), null, dotCenter, 3.0, 3.0);
    }

    /// <summary>柔光外投影：中心 opaque → 边缘透明的径向渐变椭圆。</summary>
    private static void DrawSoftShadow(DrawingContext dc, Point center, double radius, double blur, double alpha)
    {
        var brush = new RadialGradientBrush(
            Color.FromArgb((byte)Math.Clamp(alpha * 255.0, 0, 255), 0, 0, 0),
            Color.FromArgb(0, 0, 0, 0))
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = center,
            GradientOrigin = center,
            RadiusX = radius + blur,
            RadiusY = radius + blur,
        };
        brush.Freeze();
        dc.DrawEllipse(brush, null, center, radius + blur, radius + blur);
    }

    /// <summary>数字 + 单位（模板 <c>.dl-val / .dl-num / .dl-unit</c>），整块垂直水平居中。</summary>
    private void DrawValue(DrawingContext dc, Point center, double radius, Color text, Color muted)
    {
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var family = DialFontFamily;

        var number = new FormattedText(
            FormatNumber(Value),
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            NumberFontSize,
            new SolidColorBrush(text),
            dpi);

        var unit = new FormattedText(
            Unit ?? string.Empty,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            new Typeface(family, FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
            UnitFontSize,
            new SolidColorBrush(muted),
            dpi);

        var blockHeight = NumberBoxHeight + ValueGap + unit.Height;
        var blockTop = center.Y - (blockHeight / 2.0);

        // 数字框（overflow:hidden）：动画中的数字从框外滑进来，必须在框边裁掉。
        var numberBox = new Rect(
            center.X - (number.Width / 2.0),
            blockTop,
            number.Width,
            NumberBoxHeight);

        var opacity = Math.Clamp(_numberFade.Value(_clockMs), 0.0, 1.0);
        dc.PushOpacity(opacity);
        dc.PushClip(new RectangleGeometry(numberBox));
        dc.DrawText(number, new Point(
            center.X - (number.Width / 2.0),
            blockTop + ((NumberBoxHeight - number.Height) / 2.0) + _numberOffset));
        dc.Pop();
        dc.Pop();

        // 单位（模板 letter-spacing:.06em → WPF 无对应属性；字号/字重/颜色照抄）
        dc.DrawText(unit, new Point(
            center.X - (unit.Width / 2.0),
            blockTop + NumberBoxHeight + ValueGap));
    }

    /// <summary>焦点环（模板 <c>:focus-visible .dl-knob{outline:2px solid accent; offset 4px}</c>）。</summary>
    private void DrawFocusRing(DrawingContext dc, Point center, double radius, Color accent)
    {
        if (!IsKeyboardFocusWithin)
        {
            return;
        }

        var pen = new Pen(new SolidColorBrush(accent), 2.0);
        dc.DrawEllipse(null, pen, center, radius + 4.0, radius + 4.0);
    }

    private static string FormatNumber(double value) =>
        Math.Abs(value - Math.Round(value)) < 1e-9
            ? Math.Round(value).ToString(CultureInfo.InvariantCulture)
            : value.ToString("0.#", CultureInfo.InvariantCulture);

    // ── 纹理几何缓存 ──────────────────────────────────────────────────────

    private (Geometry? Body, Geometry? Ring) GetTextures(double radius)
    {
        if (_bodyTexture is not null && Math.Abs(_cacheSize - radius) < 0.01)
        {
            return (_bodyTexture, _ringTexture);
        }

        // ① 面纹理：repeating-conic-gradient(from 0deg, rgba(0,0,0,.025) 0 2deg, transparent 2deg 4deg)
        //    → 360/4 = 90 个 2° 扇形（同一颜色，合并成一个几何，一次填充）。
        var body = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (var i = 0; i < 90; i++)
        {
            body.Children.Add(PieWedge(0.0, i * 4.0, (i * 4.0) + 2.0, radius));
        }

        body.Freeze();

        // ② 内圈纹理：::before{inset:9px} + repeating-conic-gradient(..., 0 1.5deg, transparent 1.5 6deg)
        //    再用 radial-gradient(circle, transparent 62%, #000 63%) 遮成 62%~100% 的环带。
        var inner = Math.Max(0.0, radius - 9.0);
        var ring = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (var i = 0; i < 60; i++)
        {
            var start = i * 6.0;
            ring.Children.Add(AnnularSector(inner * 0.62, inner, start, start + 1.5));
        }

        ring.Freeze();

        _bodyTexture = body;
        _ringTexture = ring;
        _cacheSize = radius;
        return (body, ring);
    }

    /// <summary>从圆心起的扇形（角度以度计，0° = 正上方，顺时针为正）。</summary>
    private static Geometry PieWedge(double radiusFrom, double startDeg, double endDeg, double radiusTo)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(new Point(0, 0), isFilled: true, isClosed: true);
            ctx.LineTo(PointOn(startDeg, radiusTo), isStroked: false, isSmoothJoin: false);
            ctx.ArcTo(PointOn(endDeg, radiusTo), new Size(radiusTo, radiusTo), 0,
                endDeg - startDeg >= 180.0, SweepDirection.Clockwise, isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>环形扇区（内半径 → 外半径）。</summary>
    private static Geometry AnnularSector(double radiusFrom, double radiusTo, double startDeg, double endDeg)
    {
        var geometry = new StreamGeometry();
        using (var ctx = geometry.Open())
        {
            ctx.BeginFigure(PointOn(startDeg, radiusTo), isFilled: true, isClosed: true);
            ctx.ArcTo(PointOn(endDeg, radiusTo), new Size(radiusTo, radiusTo), 0,
                false, SweepDirection.Clockwise, isStroked: false, isSmoothJoin: false);
            ctx.LineTo(PointOn(endDeg, radiusFrom), isStroked: false, isSmoothJoin: false);
            ctx.ArcTo(PointOn(startDeg, radiusFrom), new Size(radiusFrom, radiusFrom), 0,
                false, SweepDirection.Counterclockwise, isStroked: false, isSmoothJoin: false);
        }

        geometry.Freeze();
        return geometry;
    }

    /// <summary>角度（0° = 正上方，顺时针）→ 以原点为圆心的点。</summary>
    private static Point PointOn(double degrees, double radius)
    {
        var radians = degrees * Math.PI / 180.0;
        return new Point(radius * Math.Sin(radians), -radius * Math.Cos(radians));
    }

    // ── 颜色工具 ──────────────────────────────────────────────────────────

    private static Color ResolveColor(Brush? brush, Color fallback) =>
        brush is SolidColorBrush solid ? solid.Color : fallback;

    private static Color Mix(Color a, Color b, double bWeight)
    {
        var w = Math.Clamp(bWeight, 0.0, 1.0);
        return Color.FromArgb(
            (byte)Math.Round((a.A * (1.0 - w)) + (b.A * w)),
            (byte)Math.Round((a.R * (1.0 - w)) + (b.R * w)),
            (byte)Math.Round((a.G * (1.0 - w)) + (b.G * w)),
            (byte)Math.Round((a.B * (1.0 - w)) + (b.B * w)));
    }

    private static Color Lerp(Color a, Color b, double t)
    {
        var w = Math.Clamp(t, 0.0, 1.0);
        return Color.FromArgb(
            (byte)Math.Round((a.A * (1.0 - w)) + (b.A * w)),
            (byte)Math.Round((a.R * (1.0 - w)) + (b.R * w)),
            (byte)Math.Round((a.G * (1.0 - w)) + (b.G * w)),
            (byte)Math.Round((a.B * (1.0 - w)) + (b.B * w)));
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * Math.Clamp(t, 0.0, 1.0));
}