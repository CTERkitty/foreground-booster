using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Fb.App.Controls;

/// <summary>
/// 「墨滴开关」—— 逐项照抄设计模板 <c>assets/motion/um-ink-switch.html</c> 的 <c>data-comp</c>
/// 样式与脚本。
///
/// <para>
/// <b>「改写自」注释（模板原样保留）</b>：墨滴开关改写自 UI Moments（MIT，© 2026 guanmo-ai，
/// https://github.com/guanmo-ai/ui-moments）的 gallery/originals/index.html（#ink-switch）；
/// 保留 84×46 尺寸、clip-path 圆形扩散、三颗墨点飞溅与滑钮形变数值，改接本项目主题键。
/// </para>
///
/// <para>
/// <b>照抄的数值（一个都没改）</b>：
/// </para>
/// <list type="bullet">
///   <item>轨道 <c>84×46</c>、圆角 <c>23</c>、滑钮 <c>36×36</c>（圆角 18）、内缩 <c>5px</c>、滑距 <c>38px</c>。</item>
///   <item>滑钮横移 <c>translate .52s cubic-bezier(.3,1.45,.5,1)</c>。</item>
///   <item>滑钮挤压 <c>520ms</c>，关键帧 <c>scale 1 → 1.3/.84 @32% → .94/1.06 @68% → 1</c>，
///         缓动 <c>cubic-bezier(.3,.7,.4,1)</c>。</item>
///   <item>墨面扩散（开启）<c>circle(0 → 14px @18% → 80px)</c>，<c>640ms
///         cubic-bezier(.2,.75,.25,1)</c>，圆心 <c>23px 50%</c>。</item>
///   <item>墨面收拢（关闭）<c>circle(80px → 18px @70% → 0)</c>，<c>460ms
///         cubic-bezier(.5,0,.3,1)</c>，圆心 <c>61px 50%</c>。</item>
///   <item>三颗墨点 <c>5px</c>，方向 <c>-60°/0°/+60°</c>，位移 <c>(cos·(22+i·4), sin·14)</c>，
///         <c>460ms cubic-bezier(.2,.8,.3,1)</c>，延迟 <c>40+i·30ms</c>，
///         关键帧 <c>translate 0 → 全量 @55% → 全量×1.25</c>、<c>opacity 1 → 1 @55% → 0</c>、
///         <c>scale 1 → .9 @55% → 0</c>。</item>
///   <item>水滴墨点 <c>inset 12px</c>（12×12）、圆角 <c>50%/58% 58% 42% 42%</c>；
///         开启 <c>scale 0 · 222ms · 无延迟</c>，关闭 <c>scale 1 · 420ms · 延迟 260ms</c>。</item>
///   <item>按压 <c>scale .92</c>、悬停外圈 <c>4px</c> 主色 16%、轨道底色 <c>text 13%</c>、
///         内阴影 <c>inset 0 1px 3px rgba(0,0,0,.08)</c>、滑钮 <c>inset 0 1px 0 rgba(255,255,255,.2)</c>。</item>
///   <item>焦点环 <c>2px</c> 主色、偏移 <c>4px</c>。</item>
/// </list>
///
/// <para>
/// <b>为什么继承 <see cref="ToggleButton"/></b>：它自带 <c>IsChecked</c>（TwoWay 可绑）、
/// 点击 / 空格 / 回车 / 无障碍语义。绘制与动画全部自绘、不套模板，视觉上等同模板，
/// 数据上仍是标准开关。
/// </para>
/// </summary>
public sealed class InkSwitch : ToggleButton
{
    // ── 模板数值（um-ink-switch.html）─────────────────────────────────────

    /// <summary>轨道宽度（模板 <c>width:84px</c>）。</summary>
    private const double TrackWidth = 84.0;

    /// <summary>轨道高度（模板 <c>height:46px</c>）。</summary>
    private const double TrackHeight = 46.0;

    /// <summary>轨道圆角（模板 <c>border-radius:23px</c>）。</summary>
    private const double TrackRadius = 23.0;

    /// <summary>滑钮直径（模板 <c>.is-knob{width:36px;height:36px}</c>）。</summary>
    private const double KnobSize = 36.0;

    /// <summary>滑钮内缩（模板 <c>top:5px;left:5px</c>）。</summary>
    private const double KnobInset = 5.0;

    /// <summary>滑钮滑距（模板 <c>[aria-checked=true] .is-knob{translate:38px 0}</c>）。</summary>
    private const double KnobTravel = 38.0;

    /// <summary>墨面圆心（关闭态，模板 <c>at 23px 50%</c>；23 = 5 + 36/2）。</summary>
    private const double FillOriginOffX = 23.0;

    /// <summary>墨面圆心（开启态，模板 <c>at 61px 50%</c>；61 = 84 − 23）。</summary>
    private const double FillOriginOnX = 61.0;

    /// <summary>开启扩散终半径（<c>circle(80px …)</c>）。</summary>
    private const double FillMaxRadius = 80.0;

    /// <summary>开启扩散 18% 处半径（<c>circle(14px …)</c>）。</summary>
    private const double FillInMidRadius = 14.0;

    /// <summary>关闭收拢 70% 处半径（<c>circle(18px …)</c>）。</summary>
    private const double FillOutMidRadius = 18.0;

    /// <summary>开启扩散时长 <c>640ms</c>。</summary>
    private const double FillInMs = 640.0;

    /// <summary>关闭收拢时长 <c>460ms</c>。</summary>
    private const double FillOutMs = 460.0;

    /// <summary>滑钮挤压时长 <c>520ms</c>。</summary>
    private const double SqueezeMs = 520.0;

    /// <summary>滑钮横移时长 <c>.52s</c>。</summary>
    private const double KnobSlideMs = 520.0;

    /// <summary>墨点飞溅时长 <c>460ms</c>。</summary>
    private const double SplashMs = 460.0;

    /// <summary>墨点延迟基数 <c>40ms</c>。</summary>
    private const double SplashDelayMs = 40.0;

    /// <summary>墨点延迟步长 <c>i·30ms</c>。</summary>
    private const double SplashDelayStepMs = 30.0;

    /// <summary>墨点横向基准 <c>22 + i·4</c> 的 22。</summary>
    private const double SplashReachX = 22.0;

    /// <summary>墨点横向递增 <c>4</c>。</summary>
    private const double SplashReachStepX = 4.0;

    /// <summary>墨点纵向基准 <c>14</c>。</summary>
    private const double SplashReachY = 14.0;

    /// <summary>墨点终点再走 <c>×1.25</c>。</summary>
    private const double SplashOverShoot = 1.25;

    /// <summary>水滴墨点尺寸（<c>::after{inset:12px}</c> → 36 − 24 = 12）。</summary>
    private const double TeardropSize = 12.0;

    /// <summary>水滴收起时长（开启，<c>.22s</c>）。</summary>
    private const double TeardropHideMs = 220.0;

    /// <summary>水滴展开时长（关闭，<c>.42s</c>）。</summary>
    private const double TeardropShowMs = 420.0;

    /// <summary>水滴展开延迟（关闭，<c>transition-delay:.26s</c>）。</summary>
    private const double TeardropShowDelayMs = 260.0;

    /// <summary>按压缩放（<c>:active scale .92</c>）。</summary>
    private const double PressScale = 0.92;

    /// <summary>按压缩放过渡时长（模板 <c>transition:… scale .12s</c> 的 .12s）。</summary>
    private const double PressMs = 120.0;

    /// <summary>轨道底色比例（<c>color-mix(--color-text 13%, transparent)</c>）。</summary>
    private const double RailMix = 0.13;

    /// <summary>焦点环留白（绘制在轨道外侧 4px + 2px 线宽，布局里预先留出，避免被父级裁掉）。</summary>
    private const double RingPad = 7.0;

    /// <summary>墨点关键帧偏移。</summary>
    private static readonly double[] SplashOffsets = { 0.0, 0.55, 1.0 };

    /// <summary>墨点不透明度关键帧。</summary>
    private static readonly double[] SplashOpacityKeys = { 1.0, 1.0, 0.0 };

    /// <summary>墨点缩放关键帧。</summary>
    private static readonly double[] SplashScaleKeys = { 1.0, 0.9, 0.0 };

    /// <summary>开启扩散半径关键帧偏移。</summary>
    private static readonly double[] FillInOffsets = { 0.0, 0.18, 1.0 };

    /// <summary>开启扩散半径关键帧。</summary>
    private static readonly double[] FillInKeys = { 0.0, FillInMidRadius, FillMaxRadius };

    /// <summary>关闭收拢半径关键帧偏移。</summary>
    private static readonly double[] FillOutOffsets = { 0.0, 0.7, 1.0 };

    /// <summary>关闭收拢半径关键帧。</summary>
    private static readonly double[] FillOutKeys = { FillMaxRadius, FillOutMidRadius, 0.0 };

    /// <summary>挤压关键帧偏移。</summary>
    private static readonly double[] SqueezeOffsets = { 0.0, 0.32, 0.68, 1.0 };

    /// <summary>挤压 X 关键帧。</summary>
    private static readonly double[] SqueezeXKeys = { 1.0, 1.3, 0.94, 1.0 };

    /// <summary>挤压 Y 关键帧。</summary>
    private static readonly double[] SqueezeYKeys = { 1.0, 0.84, 1.06, 1.0 };

    // ── 依赖属性 ──────────────────────────────────────────────────────────

    /// <summary>主色（模板 <c>--color-primary</c>）。</summary>
    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(InkSwitch),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>滑块面（模板 <c>--color-surface</c>）。</summary>
    public static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        nameof(SurfaceBrush), typeof(Brush), typeof(InkSwitch),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>轨道底色基准（模板 <c>--color-text</c>，只用来算 13% 的轨道色）。</summary>
    public static readonly DependencyProperty RailSourceBrushProperty = DependencyProperty.Register(
        nameof(RailSourceBrush), typeof(Brush), typeof(InkSwitch),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>描边色（模板 <c>--color-line</c>）。</summary>
    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(
        nameof(LineBrush), typeof(Brush), typeof(InkSwitch),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    // ── 运行时状态 ─────────────────────────────────────────────────────────

    private readonly FramePump _pump;
    private readonly Tween _knobX = Tween.Create(0.0);
    private readonly Tween _squeeze = Tween.Create(0.0);
    private readonly Tween _fill = Tween.Create(0.0);
    private readonly Tween _teardrop = Tween.Create(1.0);
    private readonly Tween _press = Tween.Create(1.0);
    private readonly Tween[] _splash = new Tween[3];

    private bool _fillOn;          // 当前扩散是"开启方向"还是"关闭方向"
    private double _clockMs;
    private bool _initialized;

    /// <summary>构造。</summary>
    public InkSwitch()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = Cursors.Hand;
        SnapsToDevicePixels = false;
        _pump = new FramePump(OnFrame);
        for (var i = 0; i < _splash.Length; i++)
        {
            _splash[i] = Tween.Create(1.0);
        }

        // T41：绑定回填 IsChecked 时不会走 OnChecked/OnUnchecked（那两个只在用户交互时触发），
        // 首帧 SyncInstant() 读到默认 false 后就再不更新 → 表现为"开关是开着的蓝色，
        // 但白色滑钮一直停在左边不动"。这里补一条 DP 变更回调，任何来源的 IsChecked 变化都重绘。
        IsCheckedProperty.OverrideMetadata(
            typeof(InkSwitch),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.None, OnIsCheckedChanged));
    }

    private static void OnIsCheckedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is InkSwitch sw)
        {
            sw._initialized = false;   // 让下一次 OnRender 重新 SyncInstant 到新状态
            sw.InvalidateVisual();
        }
    }

    // ── CLR 包装 ──────────────────────────────────────────────────────────

    /// <summary>主色。</summary>
    public Brush? AccentBrush
    {
        get => (Brush?)GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    /// <summary>滑块面。</summary>
    public Brush? SurfaceBrush
    {
        get => (Brush?)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }

    /// <summary>轨道底色基准。</summary>
    public Brush? RailSourceBrush
    {
        get => (Brush?)GetValue(RailSourceBrushProperty);
        set => SetValue(RailSourceBrushProperty, value);
    }

    /// <summary>描边色。</summary>
    public Brush? LineBrush
    {
        get => (Brush?)GetValue(LineBrushProperty);
        set => SetValue(LineBrushProperty, value);
    }

    // ── 模板缓动 ──────────────────────────────────────────────────────────

    /// <summary>模板 <c>--is-sp: cubic-bezier(.3,1.45,.5,1)</c>。</summary>
    private static double SpringyEase(double t) => CssEase.Bezier(0.3, 1.45, 0.5, 1.0, t);

    /// <summary>挤压 <c>cubic-bezier(.3,.7,.4,1)</c>。</summary>
    private static double SqueezeEase(double t) => CssEase.Bezier(0.3, 0.7, 0.4, 1.0, t);

    /// <summary>开启扩散 <c>cubic-bezier(.2,.75,.25,1)</c>。</summary>
    private static double FillInEase(double t) => CssEase.Bezier(0.2, 0.75, 0.25, 1.0, t);

    /// <summary>关闭收拢 <c>cubic-bezier(.5,0,.3,1)</c>。</summary>
    private static double FillOutEase(double t) => CssEase.Bezier(0.5, 0.0, 0.3, 1.0, t);

    /// <summary>墨点飞溅 <c>cubic-bezier(.2,.8,.3,1)</c>。</summary>
    private static double SplashEase(double t) => CssEase.Bezier(0.2, 0.8, 0.3, 1.0, t);

    /// <summary>线性。</summary>
    private static double Linear(double t) => t;

    // ── 状态切换 ──────────────────────────────────────────────────────────

    /// <inheritdoc/>
    protected override void OnChecked(RoutedEventArgs e)
    {
        base.OnChecked(e);
        AnimateTo(true);
    }

    /// <inheritdoc/>
    protected override void OnUnchecked(RoutedEventArgs e)
    {
        base.OnUnchecked(e);
        AnimateTo(false);
    }

    // 按压缩放由鼠标/捕获变化驱动帧泵（IsPressed 是只读 DP，没有可 override 的实例回调）。
    /// <inheritdoc/>
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        _pump.Run();
    }

    /// <inheritdoc/>
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        _pump.Run();
    }

    // ── 触摸支持（T41）────────────────────────────────────────────────────
    //
    // 为什么必须显式写：所在页面的 ScrollViewer 设了 PanningMode=VerticalOnly（for 触摸滚动），
    // 触摸操作会被它当成 pan 手势优先消费。把 TouchDown 标记 Handled 后，手势不再向上冒泡到
    // 滚动容器，本控件能拿到完整的按下/抬起。然后主动切换一次 IsChecked ——
    // ToggleButton 自带的触摸→点击提升在 pan 竞争下不保证触发。

    /// <inheritdoc/>
    protected override void OnTouchDown(TouchEventArgs e)
    {
        base.OnTouchDown(e);
        CaptureTouch(e.TouchDevice);
        _pump.Run();
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnTouchUp(TouchEventArgs e)
    {
        base.OnTouchUp(e);
        ReleaseTouchCapture(e.TouchDevice);

        // 只有手指仍在控件范围内时才认作一次点击，避免"滑走时误切"。
        var point = e.GetTouchPoint(this).Position;
        if (point.X >= 0 && point.Y >= 0 && point.X <= ActualWidth && point.Y <= ActualHeight)
        {
            IsChecked = IsChecked != true;
        }

        _pump.Run();
        e.Handled = true;
    }

    /// <inheritdoc/>
    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        _pump.Run();
    }

    /// <inheritdoc/>
    protected override void OnMouseEnter(MouseEventArgs e)
    {
        base.OnMouseEnter(e);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _pump.Run();
    }

    /// <inheritdoc/>
    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnGotKeyboardFocus(e);
        InvalidateVisual();
    }

    /// <inheritdoc/>
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e)
    {
        base.OnLostKeyboardFocus(e);
        InvalidateVisual();
    }

    /// <summary>按目标状态把每个过渡排进时间线（模板 <c>el.isSet(on, anim)</c>）。</summary>
    private void AnimateTo(bool on)
    {
        _pump.Run();
        var now = _clockMs;

        // ① 滑钮横移：transition:translate .52s var(--is-sp)
        _knobX.Retarget(on ? KnobTravel : 0.0, KnobSlideMs, SpringyEase, now);

        // ② 挤压：关键帧 scale 1 → 1.3/.84 @32% → .94/1.06 @68% → 1（520ms，两态都播）
        _squeeze.Jump(0.0);
        _squeeze.Retarget(1.0, SqueezeMs, SqueezeEase, now);

        // ③ 水滴墨点：开启 scale 0（222ms 无延迟）；关闭 scale 1（420ms 延迟 260ms）
        if (on)
        {
            _teardrop.Retarget(0.0, TeardropHideMs, SpringyEase, now);
        }
        else
        {
            _teardrop.Retarget(1.0, TeardropShowMs, SpringyEase, now, TeardropShowDelayMs);
        }

        // ④ 墨面：方向决定关键帧表与时长（圆心也跟着换，逐字照抄模板的两个 clip-path 圆）
        _fillOn = on;
        _fill.Jump(0.0);
        _fill.Retarget(1.0, on ? FillInMs : FillOutMs, on ? FillInEase : FillOutEase, now);

        // ⑤ 三颗墨点：只在开启时飞溅
        for (var i = 0; i < _splash.Length; i++)
        {
            if (on)
            {
                _splash[i].Jump(0.0);
                _splash[i].Retarget(1.0, SplashMs, SplashEase, now,
                    SplashDelayMs + (i * SplashDelayStepMs));
            }
            else
            {
                _splash[i].Jump(1.0);
            }
        }
    }

    private void OnFrame(double dtMs)
    {
        _clockMs += dtMs;
        var busy = false;

        // 按压 scale .92（:active）：IsPressed 是只读 DP，这里逐帧跟随。
        var pressTarget = IsPressed ? PressScale : 1.0;
        if (Math.Abs(_press.To - pressTarget) > 1e-9)
        {
            _press.Retarget(pressTarget, PressMs, Linear, _clockMs);
        }

        if (_knobX.IsActive(_clockMs) || _squeeze.IsActive(_clockMs) || _fill.IsActive(_clockMs) ||
            _teardrop.IsActive(_clockMs) || _press.IsActive(_clockMs) ||
            _splash[0].IsActive(_clockMs) || _splash[1].IsActive(_clockMs) || _splash[2].IsActive(_clockMs))
        {
            busy = true;
        }

        InvalidateVisual();
        if (!busy)
        {
            _pump.Stop();
        }
    }

    // ── 布局 ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    protected override Size MeasureOverride(Size constraint) =>
        new(TrackWidth + (RingPad * 2.0), TrackHeight + (RingPad * 2.0));

    /// <summary>
    /// 强制保留 MeasureOverride 求出的固有尺寸。
    /// <para>
    /// <b>为什么必须有这一段</b>：本控件的绘制坐标（<c>padX/padY</c>）是按"轨道在自绘区域里居中"
    /// 算出来的。若交给 WPF 默认的 Stretch 行为，父容器（StackPanel / Grid 的 Auto 行）会把控件
    /// 拉成容器大小（实测被拉成 98×170），于是 padY 变成 62，轨道与滑钮全画到偏下的位置——
    /// 表现就是"整个开关变成一个纯色矩形、看不到轨道"。
    /// </para>
    /// <para>
    /// 返回 desiredSize 后控件保持 98×60；外层若想居中，用 HorizontalAlignment/VerticalAlignment。
    /// </para>
    /// </summary>
    protected override Size ArrangeOverride(Size finalSize)
    {
        var desired = new Size(TrackWidth + (RingPad * 2.0), TrackHeight + (RingPad * 2.0));

        // 父给的尺寸小于固有尺寸时（例如极窄容器）退回父尺寸，避免绘制被裁掉一半还算出负数 padding。
        return new Size(
            Math.Min(finalSize.Width, desired.Width),
            Math.Min(finalSize.Height, desired.Height));
    }

    // ── 绘制 ─────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    protected override void OnRender(DrawingContext dc)
    {
        if (!_initialized)
        {
            _initialized = true;
            SyncInstant();
        }

        var width = ActualWidth > 0 ? ActualWidth : TrackWidth + (RingPad * 2.0);
        var height = ActualHeight > 0 ? ActualHeight : TrackHeight + (RingPad * 2.0);
        var padX = Math.Max(0.0, (width - TrackWidth) / 2.0);
        var padY = Math.Max(0.0, (height - TrackHeight) / 2.0);

        var accent = ResolveColor(AccentBrush, Color.FromRgb(0x4C, 0x8D, 0xFF));
        var surface = ResolveColor(SurfaceBrush, Colors.White);
        var railSource = ResolveColor(RailSourceBrush, Color.FromRgb(0xE8, 0xEA, 0xED));
        var line = ResolveColor(LineBrush, Color.FromRgb(0x4A, 0x4D, 0x55));

        var track = new Rect(padX, padY, TrackWidth, TrackHeight);
        var trackClip = new RectangleGeometry(track, TrackRadius, TrackRadius);

        // ① 轨道底色：--is-rail = text 13% 透明
        var rail = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Round(255.0 * RailMix * (railSource.A / 255.0)), railSource.R, railSource.G, railSource.B));
        rail.Freeze();
        dc.DrawRoundedRectangle(rail, null, track, TrackRadius, TrackRadius);

        // ② 轨道内阴影：inset 0 1px 3px rgba(0,0,0,.08)
        dc.PushClip(trackClip);
        dc.DrawRectangle(new LinearGradientBrush(
            Color.FromArgb(20, 0, 0, 0), Color.FromArgb(0, 0, 0, 0),
            new Point(0.5, 0.0), new Point(0.5, 0.34)), null,
            new Rect(padX, padY, TrackWidth, TrackHeight * 0.34));
        dc.Pop();

        // ③ 墨面：clip-path circle(R at X 50%) —— 椭圆 + 轨道裁剪（模板的 overflow:hidden）
        var fillProgress = Math.Clamp(_fill.Value(_clockMs), 0.0, 1.0);
        var fillRadius = _fillOn
            ? KeyFrames.Sample(FillInOffsets, FillInKeys, fillProgress)
            : KeyFrames.Sample(FillOutOffsets, FillOutKeys, fillProgress);
        if (fillRadius > 0.4)
        {
            var originX = padX + (_fillOn ? FillOriginOffX : FillOriginOnX);
            var originY = padY + (TrackHeight / 2.0);
            dc.PushClip(trackClip);
            var fillBrush = new SolidColorBrush(accent);
            fillBrush.Freeze();
            dc.DrawEllipse(fillBrush, null, new Point(originX, originY), fillRadius, fillRadius);
            dc.Pop();
        }

        // ④ 三颗墨点：5px 圆，从轨道 23px 处飞溅（模板 .is-splash i{left:23px;top:50%}）
        var dotOriginX = padX + FillOriginOffX;
        var dotOriginY = padY + (TrackHeight / 2.0);
        for (var i = 0; i < _splash.Length; i++)
        {
            var p = Math.Clamp(_splash[i].Value(_clockMs), 0.0, 1.0);
            if (p >= 1.0)
            {
                continue;
            }

            var angle = (-60.0 + (i * 60.0)) * Math.PI / 180.0;
            var reachX = Math.Cos(angle) * (SplashReachX + (i * SplashReachStepX));
            var reachY = Math.Sin(angle) * SplashReachY;

            double[] xKeys = { 0.0, reachX, reachX * SplashOverShoot };
            double[] yKeys = { 0.0, reachY, reachY * SplashOverShoot };

            var opacity = KeyFrames.Sample(SplashOffsets, SplashOpacityKeys, p);
            var scale = KeyFrames.Sample(SplashOffsets, SplashScaleKeys, p);
            if (opacity <= 0.01 || scale <= 0.01)
            {
                continue;
            }

            var dotBrush = new SolidColorBrush(Color.FromArgb(
                (byte)Math.Clamp(opacity * 255.0, 0, 255), accent.R, accent.G, accent.B));
            dotBrush.Freeze();

            dc.PushTransform(new TranslateTransform(
                KeyFrames.Sample(SplashOffsets, xKeys, p),
                KeyFrames.Sample(SplashOffsets, yKeys, p)));
            var dotRadius = 2.5 * scale;
            dc.DrawEllipse(dotBrush, null, new Point(dotOriginX, dotOriginY), dotRadius, dotRadius);
            dc.Pop();
        }

        // ⑤ 轨道描边：inset 0 0 0 .5px var(--color-line)
        var lineBrush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * 0.4), line.R, line.G, line.B));
        lineBrush.Freeze();
        dc.DrawRoundedRectangle(null, new Pen(lineBrush, 1.0), track, TrackRadius, TrackRadius);

        // ⑥ 滑钮
        var squeezeProgress = Math.Clamp(_squeeze.Value(_clockMs), 0.0, 1.0);
        var squeezeX = KeyFrames.Sample(SqueezeOffsets, SqueezeXKeys, squeezeProgress);
        var squeezeY = KeyFrames.Sample(SqueezeOffsets, SqueezeYKeys, squeezeProgress);
        DrawKnob(dc, track, surface, accent, line, squeezeX, squeezeY);

        // ⑦ 焦点环：:focus-visible 2px 主色 + offset 4px
        if (IsKeyboardFocusWithin)
        {
            dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(accent), 2.0),
                new Rect(track.X - 4.0, track.Y - 4.0, track.Width + 8.0, track.Height + 8.0),
                TrackRadius + 4.0, TrackRadius + 4.0);
        }
    }

    private void DrawKnob(DrawingContext dc, Rect track, Color surface, Color accent, Color line,
        double squeezeX, double squeezeY)
    {
        var x = track.X + KnobInset + _knobX.Value(_clockMs);
        var y = track.Y + KnobInset;
        var centerX = x + (KnobSize / 2.0);
        var centerY = y + (KnobSize / 2.0);
        var press = _press.Value(_clockMs);

        // 外投影：0 6px 18px rgba(0,0,0,.12)（柔光椭圆近似 box-shadow 的模糊扩散）
        var shadow = new RadialGradientBrush(
            Color.FromArgb(31, 0, 0, 0), Color.FromArgb(0, 0, 0, 0))
        {
            MappingMode = BrushMappingMode.Absolute,
            Center = new Point(centerX, centerY + 2.0),
            GradientOrigin = new Point(centerX, centerY + 2.0),
            RadiusX = (KnobSize / 2.0) + 11.0,
            RadiusY = (KnobSize / 2.0) + 11.0,
        };
        shadow.Freeze();
        dc.DrawEllipse(shadow, null, new Point(centerX, centerY + 2.0),
            (KnobSize / 2.0) + 11.0, (KnobSize / 2.0) + 11.0);

        // 悬停外圈：0 0 0 4px accent 16%
        if (IsMouseOver && !IsPressed)
        {
            var halo = new RadialGradientBrush(
                Color.FromArgb((byte)Math.Round(255 * 0.16 * 0.6), accent.R, accent.G, accent.B),
                Color.FromArgb(0, accent.R, accent.G, accent.B))
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(centerX, centerY),
                GradientOrigin = new Point(centerX, centerY),
                RadiusX = (KnobSize / 2.0) + 5.0,
                RadiusY = (KnobSize / 2.0) + 5.0,
            };
            halo.Freeze();
            dc.DrawEllipse(halo, null, new Point(centerX, centerY),
                (KnobSize / 2.0) + 5.0, (KnobSize / 2.0) + 5.0);
        }

        // 挤压 + 按压：两者相乘，都绕滑钮中心
        dc.PushTransform(new ScaleTransform(squeezeX * press, squeezeY * press, centerX, centerY));

        var knobRect = new Rect(x, y, KnobSize, KnobSize);
        var knobBrush = new SolidColorBrush(surface);
        knobBrush.Freeze();
        dc.DrawRoundedRectangle(knobBrush, null, knobRect, KnobSize / 2.0, KnobSize / 2.0);

        // inset 0 1px 0 rgba(255,255,255,.2)
        var glossPen = new Pen(new LinearGradientBrush(
            Color.FromArgb(51, 255, 255, 255), Color.FromArgb(0, 255, 255, 255),
            new Point(0.5, 0.0), new Point(0.5, 0.4)), 1.0);
        dc.DrawRoundedRectangle(null, glossPen,
            new Rect(x + 0.5, y + 0.5, KnobSize - 1.0, KnobSize - 1.0),
            (KnobSize - 1.0) / 2.0, (KnobSize - 1.0) / 2.0);

        // 0 0 0 .5px var(--color-line)
        var edge = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * 0.4), line.R, line.G, line.B));
        edge.Freeze();
        dc.DrawRoundedRectangle(null, new Pen(edge, 1.0), knobRect, KnobSize / 2.0, KnobSize / 2.0);

        // 水滴墨点：inset 12px → 12×12，圆角 50%/58% 58% 42% 42%
        var drop = Math.Clamp(_teardrop.Value(_clockMs), 0.0, 1.0);
        if (drop > 0.01)
        {
            var size = TeardropSize * drop;
            var dropBrush = new SolidColorBrush(accent);
            dropBrush.Freeze();
            dc.DrawRoundedRectangle(dropBrush, null,
                new Rect(centerX - (size / 2.0), centerY - (size / 2.0), size, size),
                size * 0.5, size * 0.42);
        }

        dc.Pop();
    }

    /// <summary>首帧直接就位（模板 <c>isSet(state, false)</c>）；动画数值一律不动。</summary>
    private void SyncInstant()
    {
        var on = IsChecked == true;
        _knobX.Jump(on ? KnobTravel : 0.0);
        _squeeze.Jump(1.0);
        _teardrop.Jump(on ? 0.0 : 1.0);
        _fillOn = on;
        _fill.Jump(1.0);
        _press.Jump(1.0);
        for (var i = 0; i < _splash.Length; i++)
        {
            _splash[i].Jump(1.0);
        }
    }

    private static Color ResolveColor(Brush? brush, Color fallback) =>
        brush is SolidColorBrush solid ? solid.Color : fallback;
}