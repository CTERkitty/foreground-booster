using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Fb.Core;

namespace Fb.App.Controls;

/// <summary>
/// FlClash（prism_ui <c>navigation_dock.dart</c>）悬浮 Dock 的 WPF 版。
///
/// <para>
/// 行为依据：<c>docs/DOCK-MIGRATION-SPEC.md</c>。几何与弹簧来自 <see cref="DockGeometry"/> /
/// <see cref="DockSprings"/>（已单测）；本类只负责把它们的值落到视觉树上。
/// </para>
///
/// <para>
/// <b>三条不可违反的约束（规格 §7.3）</b>：
/// ① 绝不设 <c>ClipToBounds</c> —— 透镜抬起时四边各长 8，要能溢出条边界；
/// ② 每帧只推 <c>RenderTransform</c>，不改 <c>Width/Height/Canvas.Left</c>（改布局属性会触发布局，本机 v1.2.7 翻车过）；
/// ③ 弹簧必须用 <see cref="DockSpring"/>（持有 value+velocity），不能用 <c>DoubleAnimation</c>。
/// </para>
///
/// <para>
/// <b>尺寸</b>：条本体 68 DIP（本项目要求，上游是 62）；控件整体高 84 = 条高 + 上下各 8 的
/// <see cref="DockGeometry.ShadowRoom"/>，那 8 像素既是阴影余量也是命中余量（指针略高于条也能按到）。
/// </para>
/// </summary>
public sealed class FloatingDock : Canvas
{
    // ── 尺寸常量 ──────────────────────────────────────────────────────────
    private const double BarHeight = 68.0;                 // 条本体高（本项目 68，不用上游 62）
    private const double BarTop = DockGeometry.ShadowRoom; // 条在控件内的顶边 = 8
    private const double SlabHeight = BarHeight + BarTop * 2; // 控件整体高 = 84
    private const double LabelFontSize = 11.5;
    private const double LabelGapPx = 4.0;
    private const double DragSlopPx = 18.0;                // 规格 §3.12 的 kTouchSlop
    private const double GlowMaxRadius = DockGeometry.GlowReach * (1.0 + DockGeometry.GlowGrowth); // 28*4 = 112
    /// <summary>
    /// 选中透镜 / 悬停高亮块的<b>强度调制系数</b>（不再是"白色画刷的 alpha"）。
    /// </summary>
    /// <remarks>
    /// T9 起颜色由主题资源 <c>DockLensFillBrush</c> / <c>DockHoverFillBrush</c> 提供，
    /// 这里的系数只负责"主题色 × 系数"的动画调制：
    /// <list type="bullet">
    /// <item>透镜：恒为 1.0 —— 深色 <c>#26FFFFFF</c>(A=38) × 1.0 = 38/255 ≈ 15%（与改前 LensAlpha 一致）。</item>
    /// <item>悬停：传 <c>_hoverShow.Value</c> —— 深色 <c>#14FFFFFF</c>(A=20) × hoverShow，
    /// 与改前 <c>HoverAlpha(0.08)*255*hoverShow</c> 一致（20 vs 20.4，差 0.4/255，不可辨）。</item>
    /// </list>
    /// 所以"透镜 15% 白、悬停 8% 白"这两个既有量级没有变，只是基准色跟上了主题。
    /// </remarks>
    private const double LensIntensity = 1.0;

    /// <summary>选中透镜的描边厚度（DIP）。深色下描边画刷是全透明的，等于不描边。</summary>
    private const double LensStrokeThickness = 1.5;

    // ── 视觉元素 ──────────────────────────────────────────────────────────
    private readonly Border _bar = new();
    private readonly ScaleTransform _barScale = new(1.0, 1.0);
    private readonly DockLensElement _lensElement = new();
    private readonly DockLensElement _hoverElement = new();
    private readonly Ellipse _glowElement = new();
    private readonly ScaleTransform _glowScale = new(1.0, 1.0);
    private readonly TranslateTransform _glowShift = new(0.0, 0.0);
    private readonly List<FloatingDockItemVisual> _visuals = new();

    // ── 数据 ──────────────────────────────────────────────────────────────
    private readonly List<FloatingDockItem> _items = new();
    private ControlTemplate? _bareTemplate;

    /// <summary>
    /// T8：Dock 项的颜色改用资源**键**而不是 Brush 实例。
    /// <para>
    /// 原先这里是 <c>private Brush _plainBrush = Brushes.Gainsboro;</c>，在构造函数里用
    /// <c>TryFindResource</c> 读一次就永久缓存。问题在于项的 RadioButton / TextBlock 是代码创建的，
    /// 而 <see cref="Build"/> 只在换项数时跑一次 —— 缓存下来的 Brush 属于**当时**那套主题字典，
    /// 运行时切换主题后会留下"条体变色了、图标和文字还是旧色"的半截主题。
    /// </para>
    /// <para>
    /// 改成键之后，<see cref="FloatingDockItemVisual"/> 用 <c>SetResourceReference</c> 挂动态引用，
    /// 主题一变图标与标签就跟着刷新。两个键都不随主题改变是否存在，所以丢掉内置兜底色是安全的。
    /// </para>
    /// </summary>
    private const string PlainBrushKey = "TextDimBrush";

    private const string AccentBrushKey = "AccentBrush";

    private const string DockBrushKey = "DockBrush";

    /// <summary>
    /// T9：Dock 上三处"纯白"视觉（辉光 / 透镜 / 悬停高亮）改成主题资源键。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 这三处原先在代码里 <c>new</c> 出纯白画刷：深色条体（#2B2D30）上它们是"加白提亮"，
    /// 浅色条体（#F3F3F3）上白 = 不可见，等于该反馈整个失效。
    /// </para>
    /// <para>
    /// <b>为什么用 <c>SetResourceReference</c> 就够了，不必订阅 <c>ThemeService</c></b>：
    /// 上一轮担心的"代码里 new 的画刷不会跟随主题"是对的，但症结不在 <c>new</c>，而在
    /// <b>一次取值后就钉死引用</b>。<c>SetResourceReference</c> 挂的是 WPF 的 DynamicResource
    /// 语义：资源字典一变，属性在本轮内自动重新求值，<b>连 Freezable（渐变/画刷）都会被整体换成
    /// 新字典里的那个实例</b>。半透明的焦点环、三段色标的径向渐变全都是 Freezable，一样适用。
    /// 所以不需要引入"主题变更事件 + 手工重建 Brush"这条更重的路径，
    /// 也就避免了 <c>SettingsViewModel.ApplyThemeMode</c> 里那条隐患 ——
    /// 它调 <c>ThemeService.Apply()</c> 而<b>不</b>触发 <c>ThemeChanged</c>（该事件全项目零订阅），
    /// 靠事件重建的实现会在"用户在设置页手动换档"这条最常见的路径上静默失效。
    /// </para>
    /// <para>
    /// <b>为什么用 <c>SetResourceReference</c> 而不是 <c>OnRender</c> 里 <c>TryFindResource</c></b>：
    /// <see cref="DockLensElement"/> 每帧都会重画，若在那里查表就等于每帧做一次资源查找 + 建画刷，
    /// 是滚动/动画期的无谓开销。改为把画刷当属性传给绘制元素，只在主题变更时才刷新。
    /// </para>
    /// </remarks>
    private const string GlowBrushKey = "DockGlowBrush";

    private const string LensFillBrushKey = "DockLensFillBrush";

    private const string HoverFillBrushKey = "DockHoverFillBrush";

    private const string LensStrokeBrushKey = "DockLensStrokeBrush";

    private DockLayoutResult _layout;
    private double _span;
    private bool _built;

    // ── 11 组弹簧（规格 §2.2）────────────────────────────────────────────
    private readonly DockSpring _lensPos = new(DockSprings.TravelSpring);      // ⑤ 透镜跨项位置（项单位）
    private readonly DockSpring _followPos = new(DockSprings.FollowSpring);    // ③ 拖动跟手位置（项单位）
    private readonly DockSpring _hoverPos = new(DockSprings.HoverSpring);      // ⑧ 悬停透镜位置（项单位）
    private readonly DockSpring _hoverShow = new(DockSprings.FadeSpring);       // ⑨ 高亮块透明度 0..1
    private readonly DockSpring _lift = new(DockSprings.LiftSpring);            // ④ 抬起 0..1
    private readonly DockSpring _jelly = new(DockSprings.JellySpring, 0.0, DockGeometry.JellyRest); // ⑥ 果冻形变
    private readonly DockSpring _swell = new(DockSprings.SettleSpring);         // ⑦ 条放大 0..0.4
    private readonly DockSpring _stretch = new(DockSprings.TrackSpring);        // ① 越界横向拉伸（像素）
    private readonly DockSpring _glow = new(DockSprings.GlowInSpring);          // ⑩ 辉光 0..1
    private readonly DockSpring _glowSpread = new(DockSprings.GlowOutSpring);   // ⑪ 辉光扩散 0..1
    private readonly List<DockSpring> _parallax = new();                        // ⑧ 每项视差（项宽为单位）

    // ── 交互状态（规格 §3.11）────────────────────────────────────────────
    private int _selectedIndex;
    private int _pressedIndex = -1;
    private bool _dragging;
    private bool _dropping;
    private bool _pointerDown;
    private Point _pressPoint;
    private Point? _cursor;
    private double _glowAt;

    // ── 时钟 ──────────────────────────────────────────────────────────────
    private long _lastTick;
    private bool _running;

    public FloatingDock()
    {
        Background = Brushes.Transparent;   // Canvas 需要非 null 背景才接得住命中
        ClipToBounds = false;               // 约束 ①
        Focusable = true;
        SnapsToDevicePixels = false;
        UseLayoutRounding = false;

        _bareTemplate = BuildBareTemplate();

        // T8：颜色不再在这里读一次缓存（见 PlainBrushKey 的说明）。
        // 项的颜色由 FloatingDockItemVisual 用资源键挂动态引用，让它在运行时跟随主题切换。
    }

    /// <summary>选中项变化（参数是新索引）。</summary>
    public event EventHandler<int>? SelectedIndexChanged;

    /// <summary>要显示的项（页）。加完后调用 <see cref="Build"/>。</summary>
    public IList<FloatingDockItem> Items => _items;

    /// <summary>当前选中项索引。</summary>
    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (_items.Count == 0 || value < 0 || value >= _items.Count || value == _selectedIndex)
            {
                return;
            }

            _selectedIndex = value;
            _lensPos.SpringToRetarget(value, DockSprings.TravelSpring);
            SelectedIndexChanged?.Invoke(this, value);
            EnsureRunning();
        }
    }

    /// <summary>项数。</summary>
    public int Count => _items.Count;

    // ══════════════════════════════════════════════════════════════════════
    // 构建
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// 按当前 <see cref="Items"/> 与宽度重建整棵树。宽度取 <c>Width</c>，未设则用 434。
    /// </summary>
    public void Build()
    {
        Children.Clear();
        _visuals.Clear();
        _parallax.Clear();
        _built = false;

        double width = !double.IsNaN(Width) && Width > 0 ? Width : 434.0;
        Height = SlabHeight;

        // span 是"条内可用宽度"，已扣掉左右各 BarPadding：规格 §1.3 的入参口径。
        _span = width - DockGeometry.BarPadding * 2.0;
        _layout = DockGeometry.DockLayout(width, _items.Count);

        // ── 条本体 ──
        _bar.Width = width;
        _bar.Height = BarHeight;
        _bar.CornerRadius = new CornerRadius(BarHeight / 2.0);
        // T8：用 SetResourceReference 而不是 TryFindResource。
        // 原因（实测过）：Build() 只在换项数时调一次，TryFindResource 取到的是**当前**字典里那个
        // Brush 实例，赋值即把对象引用钉死在 _bar 上；之后运行时切换主题只换资源字典，
        // _bar.Background 仍指着旧字典的旧画刷，Dock 条体纹丝不动。
        // SetResourceReference 挂的是 DynamicResource 语义（每次资源变更重新解析），跟随主题自动刷新。
        //
        // 这里**故意不做** null 兜底：此刻 _bar 还没加进 Children（在下面才 Add），
        // 未入树的 DynamicResource 尚未解析，Background 必然是 null；这时若给它赋一个本地
        // 硬编码画刷，等于把刚挂上的动态资源表达式整个替换掉，主题反而永远不跟随了。
        // 键缺失的真实后果是回退到属性的默认值（Border.Background 默认 null），
        // 而两套主题字典都由 App.xaml 静态合并，键不存在会在启动解析 XAML 时就报错，不会静默发生。
        _bar.SetResourceReference(Border.BackgroundProperty, DockBrushKey);
        _bar.IsHitTestVisible = false;
        _bar.RenderTransformOrigin = new Point(0.5, 1.0);
        _bar.RenderTransform = _barScale;
        _bar.Effect = new System.Windows.Media.Effects.DropShadowEffect
        {
            Color = Colors.Black,
            BlurRadius = 32,
            ShadowDepth = 10,
            Direction = 270,
            Opacity = 0.55,
        };
        SetLeft(_bar, 0);
        SetTop(_bar, BarTop);

        // ── 辉光（规格 §4.7 的视觉近似：径向渐变圆，半径 28*(1+3*spread)）──
        _glowElement.Width = GlowMaxRadius * 2;
        _glowElement.Height = GlowMaxRadius * 2;
        // T9：整支渐变由主题给（深色=纯白三色标，浅色=强调蓝三色标）。
        // 与 _bar.Background 同理，此刻 _glowElement 还没入树，不能在这里读值兜底。
        _glowElement.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, GlowBrushKey);
        _glowElement.IsHitTestVisible = false;
        _glowElement.Opacity = 0;
        var glowGroup = new TransformGroup();
        glowGroup.Children.Add(_glowScale);
        glowGroup.Children.Add(_glowShift);
        _glowElement.RenderTransform = glowGroup;
        _glowElement.RenderTransformOrigin = new Point(0.5, 0.5);
        SetLeft(_glowElement, 0);
        SetTop(_glowElement, 0);

        // ── 悬停高亮块（规格 §3.9：8% 白）与选中透镜（15% 白）──
        // T9：颜色改由主题给（深色=白系，浅色=黑系/强调蓝系，否则浅色下二者都看不见）。
        // 同样在入树前挂 SetResourceReference，不做本地兜底（理由见 _bar.SetResourceReference 处）。
        _hoverElement.IsHitTestVisible = false;
        _lensElement.IsHitTestVisible = false;
        _hoverElement.SetResourceReference(DockLensElement.FillBrushProperty, HoverFillBrushKey);
        _lensElement.SetResourceReference(DockLensElement.FillBrushProperty, LensFillBrushKey);
        // 透镜描边：只在浅色下有内容（深色是"全透明描边"，画上去等于没画，与改前不描边等价）。
        // 用它勾出胶囊边界，避免浅色下靠"压暗整块"表达选中而牺牲选中文字的对比度
        // —— 见 Light.xaml 的 DockLensFillBrush 注释里那组实测数字（压 15% 黑会把文字
        // 对比度从 5.13 打到 3.66，低于 AA 4.5）。
        // 厚度不做成资源：深色已经由"透明画刷"表达禁用态，厚度恒定 1.5 不会改变深色像素，
        // 少一个键就少一处两套字典不同步的机会。
        _lensElement.StrokeThickness = LensStrokeThickness;
        _lensElement.SetResourceReference(DockLensElement.StrokeBrushProperty, LensStrokeBrushKey);
        SetLeft(_hoverElement, 0);
        SetTop(_hoverElement, 0);
        SetLeft(_lensElement, 0);
        SetTop(_lensElement, 0);

        Children.Add(_bar);
        Children.Add(_glowElement);
        Children.Add(_hoverElement);
        Children.Add(_lensElement);

        // ── 每项两份实例（规格 §7.1 推荐 (b)）──
        for (int i = 0; i < _items.Count; i++)
        {
            var visual = new FloatingDockItemVisual(
                _items[i],
                _layout.Pitch,
                BarHeight,
                _layout.Lens,
                $"FloatingDock{i}",
                _bareTemplate,
                PlainBrushKey,
                AccentBrushKey,
                LabelFontSize,
                1.0,
                LabelGapPx);

            double left = _layout.Inset + i * _layout.Pitch;
            SetLeft(visual.OutsideHost, left);
            SetTop(visual.OutsideHost, BarTop);
            SetLeft(visual.InsideHost, left);
            SetTop(visual.InsideHost, BarTop);

            Children.Add(visual.OutsideHost);
            Children.Add(visual.InsideHost);
            _visuals.Add(visual);

            // 点击 / 键盘激活：只有"透镜外"那份是交互件（规格 §6.2）。
            int captured = i;
            // 不订阅 Click：项的按钮 IsHitTestVisible=false，命中一律由 HitTestCore 的中线吸附算（规格 §1.2），
            // 提交发生在 OnMouseLeftButtonUp 里。
            _ = captured;

            _parallax.Add(new DockSpring(DockSprings.HoverSpring));
        }

        // 静止态初值
        _selectedIndex = Math.Clamp(_selectedIndex, 0, Math.Max(0, _items.Count - 1));
        _lensPos.JumpTo(_selectedIndex);
        _followPos.JumpTo(_selectedIndex);
        _hoverPos.JumpTo(_selectedIndex);
        _jelly.JumpTo(0);
        _lift.JumpTo(0);
        _swell.JumpTo(0);
        _stretch.JumpTo(0);
        _hoverShow.JumpTo(0);
        _glow.JumpTo(0);
        _glowSpread.JumpTo(0);

        _built = true;
        Apply();
    }

    /// <summary>RadioButton 的极简模板：只要 ContentPresenter，所有视觉由本控件负责。</summary>
    private static ControlTemplate BuildBareTemplate()
    {
        var template = new ControlTemplate(typeof(RadioButton));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        // ContentPresenter 没有 HorizontalContentAlignment 属性；模板里惯用的写法是把控件自己的
        // HorizontalContentAlignment 绑到 presenter 的 HorizontalAlignment 上，让它按内容尺寸收窄再居中。
        // 之前给的是 Stretch/未设，presenter 铺满整项、内容贴左 → 图标与标签比透镜中心偏左约 9 DIP，看着"歪"。
        presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        template.VisualTree = presenter;
        return template;
    }

    // ══════════════════════════════════════════════════════════════════════
    // 几何辅助
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>条内 x → 连续项位置（0 = 第 0 项中心），越界走橡胶带（规格 §3.5）。</summary>
    private double PositionAt(double x)
    {
        if (_items.Count == 0 || _layout.Pitch <= 0)
        {
            return 0;
        }

        double raw = (x - _layout.Inset) / _layout.Pitch - 0.5;
        double last = _items.Count - 1;
        if (raw < 0)
        {
            return DockGeometry.RubberBand(raw, DockGeometry.Overdrag);
        }

        if (raw > last)
        {
            return last + DockGeometry.RubberBand(raw - last, DockGeometry.Overdrag);
        }

        return raw;
    }

    /// <summary>条内 x → 最近的项索引。</summary>
    private int IndexAt(double x)
    {
        if (_items.Count == 0 || _layout.Pitch <= 0)
        {
            return 0;
        }

        double raw = (x - _layout.Inset) / _layout.Pitch - 0.5;
        return (int)Math.Clamp(Math.Round(raw, MidpointRounding.AwayFromZero), 0, _items.Count - 1);
    }

    /// <summary>规格 §3.9 的 <c>_leanAt</c>：吸到最近项后再向指针方向偏一点。</summary>
    /// <remarks>
    /// T25：上游这里用 <c>Math.Round</c> 做磁吸，鼠标跨过两项中线时目标值会**瞬移
    /// (1 - HoverMagnet) 项宽**（本项目 pitch≈85 DIP 时约 68 DIP）。弹簧被要求追一个
    /// 跳变过的新目标，视觉上就是"高亮猛地跳一下"。
    /// 现改为 <see cref="DockGeometry.HoverLean"/> —— 同样的磁吸意图（正对项中心时
    /// 几乎不动、跨中线时移动最快），但处处 C¹ 连续，没有瞬移点。
    /// </remarks>
    private double LeanAt(double x)
    {
        if (_items.Count == 0 || _layout.Pitch <= 0)
        {
            return 0;
        }

        double raw = (x - _layout.Inset) / _layout.Pitch - 0.5;
        return DockGeometry.HoverLean(raw);
    }

    /// <summary>指针是否算"在条上"（含 8 像素余量）。</summary>
    private bool IsOverBar(Point p) =>
        p.X >= -DockGeometry.HitSlop && p.X <= Width + DockGeometry.HitSlop
        && p.Y >= -DockGeometry.HitSlop && p.Y <= BarTop + BarHeight + DockGeometry.HitSlop;

    // ══════════════════════════════════════════════════════════════════════
    // 命中测试：中线吸附（规格 §1.2 的 _onSpine）
    // ══════════════════════════════════════════════════════════════════════

    /// <summary>
    /// 把命中点投影到条的脊线上再判定，这样"指针略高于条"（比如图标已经放大冒出来）也算按到条上。
    /// 只有落进条横向范围 + 上下各 <see cref="DockGeometry.HitSlop"/> 才算命中。
    /// </summary>
    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
    {
        var p = hitTestParameters.HitPoint;
        if (!IsOverBar(p))
        {
            return null;
        }

        // 吸附到脊线：y 取条中线，x 钳进条内。
        double radius = BarHeight / 2.0;
        double spineX = Math.Clamp(p.X, radius, Math.Max(radius, Width - radius));
        return new PointHitTestResult(this, new Point(spineX, BarTop + BarHeight / 2.0));
    }

    // ══════════════════════════════════════════════════════════════════════
    // 鼠标
    // ══════════════════════════════════════════════════════════════════════

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!_built || _items.Count == 0)
        {
            return;
        }

        HandlePointerDown(e.GetPosition(this));
        e.Handled = true;
    }

    /// <summary>
    /// 按下处理（真实鼠标事件与离屏仿真共用同一条路径）。
    /// </summary>
    /// <remarks>
    /// T25：原先是 <see cref="OnMouseLeftButtonDown"/> 的方法体。抽出理由与
    /// <see cref="HandlePointerMove"/> 相同 —— 让离屏宿主能用 <see cref="SimulatePointerDown"/> /
    /// <see cref="SimulatePointerUp"/> 复现"频繁快速点击"下的透镜逐帧轨迹。
    /// 产品路径逐行等价：唯一差别是入参由 <c>e.GetPosition(this)</c> 变成形参，
    /// <c>e.Handled = true</c> 留在事件层。
    /// </remarks>
    /// <param name="p">控件局部坐标下的按下点。</param>
    /// <param name="capturePointer">
    /// 是否把指针捕获到本控件。产品路径恒为 <c>true</c>（事件层不传该参）；离屏仿真传 <c>false</c>。
    /// 原因：离屏窗口在屏幕外，一旦捕获成功，WPF 会把**真实鼠标的屏幕坐标**合成成该窗口内的
    /// MouseMove（<c>e.GetPosition</c> 给出数千像素的 x），被 <see cref="HandlePointerMove"/> 判成拖动、
    /// 走 <c>_lensPos.JumpTo(_followPos.Value)</c> 分支，污染被测轨迹。捕获只决定"输入从哪来"，
    /// 不影响本方法里任何弹簧状态。
    /// </param>
    private void HandlePointerDown(Point p, bool capturePointer = true)
    {
        _pointerDown = true;
        _dragging = false;
        _dropping = false;
        _pressPoint = p;
        _cursor = p;
        _glowAt = p.X;
        _pressedIndex = IndexAt(p.X);

        // 按下：高亮立刻收起、条放大到顶、透镜跑到按下的项（规格 §3.11 的 PointerDown 行）。
        _hoverShow.JumpTo(0);
        _glowSpread.JumpTo(0);
        _glow.SpringTo(1, DockSprings.GlowInSpring);
        _swell.SpringTo(1, DockSprings.PressSpring);
        _lift.SpringTo(1, DockSprings.LiftSpring);

        // T25 第三轮：透镜改用 SpringToRetarget —— 若这次按下的方向与透镜当前速度相反
        // （频繁连点不同项的典型情形），先清掉反向动量再走，否则弹簧要先"刹车"再倒车，
        // 透镜会朝旧方向多走一段再折返（离屏实测反向位移 40.6 px、单帧 19.5 px）。
        _lensPos.SpringToRetarget(_pressedIndex, DockSprings.TravelSpring);

        if (capturePointer)
        {
            CaptureMouse();
            Focus();
        }

        EnsureRunning();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        HandlePointerMove(e.GetPosition(this));
    }

    /// <summary>
    /// 指针移动的全部处理逻辑（真实鼠标事件与离屏仿真共用同一条路径）。
    /// </summary>
    /// <remarks>
    /// T25：原先是 <see cref="OnMouseMove"/> 的方法体。抽出来只为一件事 —— 让离屏仿真宿主
    /// 能用 <see cref="SimulatePointerMove"/> 注入合成轨迹。量化"动画是否自然"必须在**真实框架、
    /// 真实渲染**下逐帧采样（弹簧轨迹、裁剪几何重建、文字光栅化都要计入），纯数学复刻测不到这些。
    /// 产品路径的行为与抽取前**逐行等价**：唯一的差别是入参由 <c>e.GetPosition(this)</c> 变成形参。
    /// </remarks>
    private void HandlePointerMove(Point p)
    {
        if (!_built || _items.Count == 0)
        {
            return;
        }

        if (_pointerDown)
        {
            _glowAt = p.X;
            double dx = p.X - _pressPoint.X;
            if (!_dragging && Math.Abs(dx) >= DragSlopPx)
            {
                _dragging = true;
            }

            if (_dragging)
            {
                // 拖动：透镜跟手（_followSpring），越界走橡胶带并把整条横向拉长。
                double target = PositionAt(p.X);
                _followPos.SpringTo(target, DockSprings.FollowSpring);
                _lensPos.JumpTo(_followPos.Value);

                int idx = IndexAt(p.X);
                if (idx != _pressedIndex)
                {
                    _pressedIndex = idx;
                }

                double raw = (p.X - _layout.Inset) / _layout.Pitch - 0.5;
                double last = _items.Count - 1;
                double over = 0;
                if (raw < 0)
                {
                    over = raw * _layout.Pitch;
                }
                else if (raw > last)
                {
                    over = (raw - last) * _layout.Pitch;
                }

                double limit = BarHeight * DockGeometry.PullLimit;
                double stretched = DockGeometry.RubberBand(over, limit) * DockGeometry.PullStretch;
                if (_stretch.Target != stretched)
                {
                    _stretch.SpringTo(stretched, DockSprings.TrackSpring);
                }
            }

            EnsureRunning();
            return;
        }

        // 未按下：悬停
        if (IsOverBar(p))
        {
            bool wasOutside = _cursor is null;
            _cursor = p;
            _glowAt = p.X;

            double lean = LeanAt(p.X);
            if (wasOutside && _hoverShow.Value == 0 && _hoverShow.Target == 0)
            {
                // 首帧直接跳到位，不从 0 滑进来（规格 §3.9 的"淡入首帧"）。
                _hoverPos.JumpTo(lean);
            }
            else
            {
                _hoverPos.SpringTo(lean, DockSprings.HoverSpring);
            }

            _hoverShow.SpringTo(1, DockSprings.FadeSpring);
            if (!_pointerDown)
            {
                _swell.SpringTo(DockGeometry.HoverSwell, DockSprings.SettleSpring);
            }

            EnsureRunning();
        }
        else if (_cursor is not null)
        {
            _cursor = null;
            _hoverShow.SpringTo(0, DockSprings.FadeSpring);
            _swell.SpringTo(0, DockSprings.SettleSpring);
            EnsureRunning();
        }
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_pointerDown)
        {
            return;
        }

        HandlePointerUp(e.GetPosition(this));
        e.Handled = true;
    }

    /// <summary>
    /// 松开处理（真实鼠标事件与离屏仿真共用同一条路径）。
    /// </summary>
    /// <remarks>
    /// T25：原先是 <see cref="OnMouseLeftButtonUp"/> 的方法体，抽出理由同
    /// <see cref="HandlePointerDown"/>。产品路径逐行等价（入参由 <c>e.GetPosition(this)</c> 变成形参）。
    /// </remarks>
    private void HandlePointerUp(Point p)
    {
        ReleaseMouseCapture();

        int pressed = _pressedIndex;
        _pointerDown = false;
        _dragging = false;
        _pressedIndex = -1;

        // commit 语义（规格 §3.6）：只有真正的 Up 才提交选中项。
        bool commit = pressed >= 0 && pressed != _selectedIndex;
        double travelTarget = pressed >= 0 ? pressed : _selectedIndex;
        _lensPos.SpringToRetarget(travelTarget, DockSprings.TravelSpring);
        _dropping = true;

        if (commit)
        {
            _selectedIndex = pressed;
            SelectedIndexChanged?.Invoke(this, pressed);
        }

        // 释放序列（顺序即语义，规格 §3.6）
        _glow.SpringTo(0, DockSprings.GlowOutSpring);
        _glowSpread.SpringTo(1, DockSprings.GlowOutSpring);
        _stretch.SpringTo(0, DockSprings.PressSpring);

        if (IsOverBar(p))
        {
            _cursor = p;
            _hoverPos.SpringTo(LeanAt(p.X), DockSprings.HoverSpring);
            _hoverShow.SpringTo(1, DockSprings.FadeSpring);
            _swell.SpringTo(DockGeometry.HoverSwell, DockSprings.SettleSpring);
        }
        else
        {
            _cursor = null;
            _hoverShow.SpringTo(0, DockSprings.FadeSpring);
            _swell.SpringTo(0, DockSprings.SettleSpring);
        }

        EnsureRunning();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        SimulatePointerLeave();
    }

    /// <summary>离屏仿真入口（T25 量化专用）：等价于一次真实的指针移动。</summary>
    /// <param name="p">控件局部坐标下的指针位置。</param>
    internal void SimulatePointerMove(Point p) => HandlePointerMove(p);

    /// <summary>离屏仿真入口（T25 量化专用）：等价于一次真实按下，但**不向真实输入系统捕获指针**。</summary>
    /// <param name="p">控件局部坐标下的指针位置。</param>
    internal void SimulatePointerDown(Point p)
    {
        if (!_built || _items.Count == 0)
        {
            return;
        }

        HandlePointerDown(p, capturePointer: false);
    }

    /// <summary>离屏仿真入口（T25 量化专用）：等价于一次真实松开；未按下时与真实事件一样是空操作。</summary>
    /// <param name="p">控件局部坐标下的指针位置。</param>
    internal void SimulatePointerUp(Point p)
    {
        if (!_pointerDown)
        {
            return;
        }

        HandlePointerUp(p);
    }

    /// <summary>离屏仿真入口（T25 量化专用）：同一帧内的按下 + 松开。</summary>
    /// <param name="p">控件局部坐标下的指针位置。</param>
    internal void SimulatePointerClick(Point p)
    {
        SimulatePointerDown(p);
        SimulatePointerUp(p);
    }

    /// <summary>指针离开本条的处理；<see cref="OnMouseLeave"/> 与离屏仿真共用。</summary>
    internal void SimulatePointerLeave()
    {
        if (_pointerDown || _built == false)
        {
            return;
        }

        _cursor = null;
        _hoverShow.SpringTo(0, DockSprings.FadeSpring);
        _swell.SpringTo(0, DockSprings.SettleSpring);
        EnsureRunning();
    }

    // ══════════════════════════════════════════════════════════════════════
    // 键盘（规格第 6 章）
    // ══════════════════════════════════════════════════════════════════════

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!_built || _items.Count == 0)
        {
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
                SelectedIndex = Math.Max(0, _selectedIndex - 1);
                e.Handled = true;
                break;
            case Key.Right:
                SelectedIndex = Math.Min(_items.Count - 1, _selectedIndex + 1);
                e.Handled = true;
                break;
            case Key.Home:
                SelectedIndex = 0;
                e.Handled = true;
                break;
            case Key.End:
                SelectedIndex = _items.Count - 1;
                e.Handled = true;
                break;
        }
    }

    // ══════════════════════════════════════════════════════════════════════
    // 时钟与步进
    // ══════════════════════════════════════════════════════════════════════

    private void EnsureRunning()
    {
        if (_running)
        {
            return;
        }

        _running = true;
        _lastTick = 0;
        CompositionTarget.Rendering += OnFrame;
    }

    private void StopClock()
    {
        if (!_running)
        {
            return;
        }

        _running = false;
        CompositionTarget.Rendering -= OnFrame;
    }

    private void OnFrame(object? sender, EventArgs e)
    {
        long now = Stopwatch.GetTimestamp();
        double dt;
        if (_lastTick == 0)
        {
            dt = 1.0 / 60.0;
        }
        else
        {
            dt = (now - _lastTick) / (double)Stopwatch.Frequency;
        }

        _lastTick = now;

        if (!double.IsFinite(dt) || dt <= 0)
        {
            dt = 1.0 / 60.0;
        }

        // 一帧最多推进 1/30 s；更长的间隔说明窗口被挂起，直接按 1/30 算，避免弹簧跳变。
        if (dt > 1.0 / 30.0)
        {
            dt = 1.0 / 30.0;
        }

        bool moving = Tick(dt);
        Apply();

        // 全都静止且手指没按着 → 停掉渲染回调（分层窗口下空转会白烧 CPU）。
        if (!moving && !_pointerDown)
        {
            StopClock();
        }
    }

    /// <summary>推进一帧。返回是否还有弹簧在动。</summary>
    private bool Tick(double dt)
    {
        if (!_built)
        {
            return false;
        }

        // 果冻：由透镜速度与加速度合成（规格 §5.1）。
        double jellyTarget = DockGeometry.JellyTarget(_lensPos.Velocity, _lensPos.Acceleration);
        if (Math.Abs(jellyTarget - _jelly.Target) > 1e-9)
        {
            _jelly.SpringTo(jellyTarget, DockSprings.JellySpring);
        }

        // 每项视差：只对离透镜半项以内的项生效（规格 §3.9）。
        // T25：上游用 `Math.Abs(offset) > 0.5 ? 0 : …` 在 0.5 处硬截断，权重从 1 直接掉到 0，
        // 每项视差会瞬间归零再瞬间复原。改成 HoverWeight 的 C¹ 窗，幅值不变、去掉折点。
        for (int i = 0; i < _parallax.Count; i++)
        {
            double offset = _hoverPos.Value - i;
            double target = offset
                            * DockGeometry.HoverMagnet
                            * DockGeometry.HoverParallax
                            * DockGeometry.HoverWeight(offset);
            if (Math.Abs(target - _parallax[i].Target) > 1e-9)
            {
                _parallax[i].SpringTo(target, DockSprings.HoverSpring);
            }
        }

        bool moving = false;
        moving |= _lensPos.Step(dt);
        moving |= _followPos.Step(dt);
        moving |= _hoverPos.Step(dt);
        moving |= _hoverShow.Step(dt);
        moving |= _lift.Step(dt);
        moving |= _jelly.Step(dt);
        moving |= _swell.Step(dt);
        moving |= _stretch.Step(dt);
        moving |= _glow.Step(dt);
        moving |= _glowSpread.Step(dt);
        for (int i = 0; i < _parallax.Count; i++)
        {
            moving |= _parallax[i].Step(dt);
        }

        // 抬升一旦到顶且透镜已经就位，就开始掉落（规格 §3.7 的 _dropLift）。
        if (_dropping && !_pointerDown && _lift.Value >= DockGeometry.LiftSnap)
        {
            double remaining = Math.Abs(_lensPos.Target - _lensPos.Value);
            if (remaining <= DockGeometry.LiftRelease)
            {
                _dropping = false;
                _lift.SpringTo(0, DockSprings.LiftSpring);
                moving = true;
            }
        }

        return moving;
    }

    // ══════════════════════════════════════════════════════════════════════
    // 落地到视觉树
    // ══════════════════════════════════════════════════════════════════════

    private void Apply()
    {
        if (!_built)
        {
            return;
        }

        // 1) 选中透镜（规格 §1.4）
        var lens = DockGeometry.LensRect(
            _lensPos.Value,
            _jelly.Value,
            _layout.Pitch,
            _layout.Lens,
            BarHeight,
            _lift.Value).Shift(_layout.Inset, 0);
        _lensElement.SetShape(lens, BarTop, LensIntensity);

        // 2) 悬停高亮块（规格 §3.9）：宽 = 静止透镜宽，透明度 = 主题色的 8% × 淡入值
        //
        // T25 修了两处：
        // ① **强度这里不再乘 HoverAlpha**。DockHoverFillBrush 本身就是 #14FFFFFF（A=20 = 8%），
        //    再乘一次 0.08 会得到 A=1.6（0.6%），等于悬停反馈彻底看不见 —— 与本类
        //    LensIntensity 上方那段注释（"传 _hoverShow.Value"）以及 DockLensElement 上的
        //    说明都矛盾，是 T9 把白色画刷换成主题画刷时漏删的旧系数。
        // ② **淡出窗从"重叠时淡出"改成"几何上分开了才显示"**。
        //    上一版把 HoverReach(0.5 项) 当分母 —— 太窄。两个胶囊的宽度都是 _layout.Lens(93.2)，
        //    中心相距 lens/pitch ≈ 1.09 项时边缘才刚好分开，而 |Δ|=0.5 项时窗口已饱和到 1.0、
        //    |Δ|=0.41 项时仍有 0.92 —— 也就是"几乎叠在一起的两个胶囊都按满强度画"，
        //    并集轮廓成了一个带凹口的宽胶囊。实测（离屏宿主九姿态渲染 + 逐帧采样）：每个
        //    场景都存在两高亮同时满强度的帧（dual 场景 298/383 帧）；相邻两项同时高亮
        //    （|Δ|=1 项 → 满强度）正是用户视频里"CPU拓扑与电源同时亮"。
        //    现交给 DockGeometry.HoverLensClearance：相交点（|Δ| = lens/pitch ≈ 1.094 项）以内
        //    完全隐去，之后跨 0.60 项淡入 —— 即 |Δ| ≤ 1.094 项不画、|Δ| ≥ 1.694 项满强度。
        if (_hoverShow.Value > 0.005)
        {
            var hover = new DockRect(
                (_hoverPos.Value + 0.5) * _layout.Pitch - _layout.Lens / 2.0,
                0,
                _layout.Lens,
                BarHeight).Shift(_layout.Inset, 0);

            double clearance = DockGeometry.HoverLensClearance(
                _hoverPos.Value - _lensPos.Value,
                _layout.Pitch,
                _layout.Lens);
            double intensity = Math.Clamp(_hoverShow.Value, 0.0, 1.0) * clearance;
            _hoverElement.SetShape(hover, BarTop, intensity);
        }
        else
        {
            _hoverElement.SetShape(default, BarTop, 0);
        }

        // 3) 每项两份实例
        for (int i = 0; i < _visuals.Count; i++)
        {
            _visuals[i].Update(
                _lensPos.Value - i,
                _jelly.Value,
                _lift.Value,
                _parallax[i].Value);
        }

        // 4) 条整体放大 + 越界横向拉伸（规格 §4.5）
        double growPx = Math.Min(_span * DockGeometry.PressGrowth * 2.0, DockGeometry.MaxPressGrowth);
        double growScale = 1.0 + (_swell.Value * growPx * 2.0 / Math.Max(1.0, _span));
        double pullScale = 1.0 + (_stretch.Value / Math.Max(1.0, _span));
        _barScale.ScaleX = growScale * pullScale;
        _barScale.ScaleY = growScale;

        // 5) 辉光（规格 §4.7）
        double reach = DockGeometry.GlowReach * (1.0 + DockGeometry.GlowGrowth * _glowSpread.Value);
        double glowScale = reach / GlowMaxRadius;
        _glowScale.ScaleX = glowScale;
        _glowScale.ScaleY = glowScale;
        _glowShift.X = _glowAt - GlowMaxRadius;
        _glowShift.Y = BarTop + BarHeight / 2.0 - GlowMaxRadius;
        _glowElement.Opacity = DockGeometry.GlowPeak * _glow.Value * _glow.Value;
    }

    /// <summary>尺寸变了要重算 pitch / lens / inset。</summary>
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
    }
}

/// <summary>
/// 一块纯绘制的圆角胶囊。用它替代"改 Width/Height 的 Border"，这样尺寸每帧变化也不触发布局。
/// </summary>
/// <remarks>
/// <para>
/// T9：原先 <see cref="OnRender"/> 里写死 <c>Color.FromArgb(alpha, 255,255,255)</c>，也就是
/// "永远画白色"—— 深色条体上是提亮，浅色条体上完全看不见。
/// 现在颜色来自 <see cref="FillBrush"/> / <see cref="StrokeBrush"/> 两个依赖属性，
/// 由 <see cref="FloatingDock.Build"/> 用 <c>SetResourceReference</c> 挂到主题资源上。
/// </para>
/// <para>
/// <b>为什么用依赖属性而不是"绘制时 TryFindResource"</b>：这个元素每帧都会
/// <see cref="OnRender"/>（透镜跟着指针跑），在里面查资源表等于每帧一次资源查找；
/// 挂成 DP 之后只在主题真正变化时刷新一次，且 <c>AffectsRender</c> 会自动触发重绘。
/// </para>
/// <para>
/// <b>alpha 的合成规则</b>：最终 alpha = <c>FillBrush.Color.A × intensity</c>。
/// 这样"主题给出满强度颜色，动画只给 0..1 的调制系数"，两个主题都能正确表达：
/// 深色的 <c>#26FFFFFF</c>（A=38）配 intensity=1.0 得到 38/255 ≈ 15%，与改前
/// <c>LensAlpha</c> 写死的 15% 一致；悬停块的 <c>#14FFFFFF</c>（A=20）配 intensity=hoverShow
/// 得到 20×hoverShow，与改前 <c>HoverAlpha(0.08)×255×hoverShow</c> 一致（差 0.4/255，不可辨）。
/// </para>
/// </remarks>
internal sealed class DockLensElement : FrameworkElement
{
    /// <summary>填充画刷。主题资源，换主题时由 <c>SetResourceReference</c> 自动替换。</summary>
    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush),
        typeof(Brush),
        typeof(DockLensElement),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>描边画刷。深色下是"全透明 + 厚度 0"（= 不描边，与改前等价）。</summary>
    public static readonly DependencyProperty StrokeBrushProperty = DependencyProperty.Register(
        nameof(StrokeBrush),
        typeof(Brush),
        typeof(DockLensElement),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>描边厚度（DIP）。</summary>
    public static readonly DependencyProperty StrokeThicknessProperty = DependencyProperty.Register(
        nameof(StrokeThickness),
        typeof(double),
        typeof(DockLensElement),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public Brush? FillBrush
    {
        get => (Brush?)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public Brush? StrokeBrush
    {
        get => (Brush?)GetValue(StrokeBrushProperty);
        set => SetValue(StrokeBrushProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    private DockRect _rect;
    private double _barTop;
    private double _alpha;
    private bool _hasRect;

    /// <param name="intensity">强度调制系数（0..1），乘在主题画刷自身的 alpha 上。</param>
    public void SetShape(DockRect rect, double barTop, double intensity)
    {
        if (_hasRect
            && Math.Abs(_rect.Left - rect.Left) < 0.01
            && Math.Abs(_rect.Top - rect.Top) < 0.01
            && Math.Abs(_rect.Width - rect.Width) < 0.01
            && Math.Abs(_rect.Height - rect.Height) < 0.01
            && Math.Abs(_barTop - barTop) < 0.01
            && Math.Abs(_alpha - intensity) < 0.002)
        {
            return;
        }

        _rect = rect;
        _barTop = barTop;
        _alpha = intensity;
        _hasRect = rect.Width > 0 && rect.Height > 0 && intensity > 0.001;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        if (!_hasRect || _alpha <= 0.001)
        {
            return;
        }

        var r = new Rect(
            _rect.Left,
            _barTop + _rect.Top,
            Math.Max(1.0, _rect.Width),
            Math.Max(1.0, _rect.Height));
        double radius = Math.Min(r.Height / 2.0, r.Width / 2.0);
        // 主题给了满强度颜色，这里只做 0..1 的调制：按主题画刷自身的 alpha 等比缩放。
        // 画刷为 null（主题键缺失，理论上不会发生 —— 两套字典由 App.xaml 静态合并，
        // 缺键会在启动解析 XAML 时就报错）时退化成"不画"，绝不悄悄回落到白色：
        // 那正是浅色下"看不见"这个缺陷本身。
        var fill = modulate(FillBrush, _alpha);
        if (fill is null)
        {
            return;
        }

        Pen? pen = null;
        if (StrokeThickness > 0 && modulate(StrokeBrush, _alpha) is { } stroke)
        {
            pen = new Pen(stroke, StrokeThickness);
            pen.Freeze();
        }

        drawingContext.DrawRoundedRectangle(fill, pen, r, radius, radius);
    }

    /// <summary>把画刷按 <paramref name="intensity"/> 等比调暗；结果已 Freeze，可直接用于绘制。</summary>
    private static SolidColorBrush? modulate(Brush? source, double intensity)
    {
        if (source is not SolidColorBrush solid || solid.Color.A == 0)
        {
            return null;
        }

        var a = (byte)Math.Clamp(solid.Color.A * intensity, 0, 255);
        if (a == 0)
        {
            return null;
        }

        var brush = new SolidColorBrush(Color.FromArgb(a, solid.Color.R, solid.Color.G, solid.Color.B));
        brush.Freeze();
        return brush;
    }
}
