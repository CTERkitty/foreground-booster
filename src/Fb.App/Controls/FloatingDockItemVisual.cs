using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Fb.Core;

namespace Fb.App.Controls;

/// <summary>
/// 一个 dock 项在"透镜外 / 透镜内"两个裁剪区里的两份实例。
///
/// <para>
/// 规格 §4.4(e)-1 与 §7.2 难点 1：上游每项只有一份 widget，但它在一次 paint 里被画<b>两遍</b> ——
/// 一遍"透镜外"（裁到 reach 减去透镜、按静止矩阵绘制、带视差），一遍"透镜内"（裁到透镜本身、
/// 放大 <c>1 + 0.16 * lift</c>、整体染成主题色）。WPF 的声明式视觉树没办法让同一份内容渲染两次，
/// 所以按规格 §7.1 的推荐 (b) 老老实实实例化两份。
/// </para>
///
/// <para>
/// 结构：<c>Clip</c> 一律设在<b>不带任何 RenderTransform</b> 的外层 Host 上，这样裁剪几何永远在
/// "项局部坐标"里计算，与被变换的内容互不干扰 —— 这正是规格 §4.4(c) 的语义（clip 用静止坐标，
/// 内容按 <c>rest</c> / <c>magnified</c> 矩阵移动）。
/// </para>
///
/// <code>
/// OutsideHost  Clip = (bounds ∪ moved(rest)).inflate(2) 减去透镜
///   └─ _outsideMotion  Translate = 视差 * 项宽
///        └─ RadioButton   可聚焦、有语义、有 ToolTip 的那一份（规格 §6.2）
/// InsideHost   Clip = 透镜胶囊
///   └─ _insideMotion   Scale = 1 + 0.16*lift（围绕本项中心）+ Translate = 视差
///        └─ RadioButton   纯视觉副本，不参与命中 / 焦点 / 无障碍
/// </code>
/// </summary>
internal sealed class FloatingDockItemVisual
{
    /// <summary>焦点环填充的主题资源键（深色 = 10% 白实心；浅色 = 全透明）。</summary>
    private const string FocusRingFillKey = "DockFocusRingFillBrush";

    /// <summary>焦点环描边的主题资源键（深色 = 全透明；浅色 = 不透明强调色）。</summary>
    private const string FocusRingStrokeKey = "DockFocusRingStrokeBrush";

    /// <summary>焦点环描边厚度（DIP）。</summary>
    private const double FocusRingStrokeThickness = 2.0;

    private readonly Grid _outsideMotion = new();
    private readonly Grid _insideMotion = new();
    private readonly TranslateTransform _outsideShift = new();
    private readonly ScaleTransform _insideScale = new();
    private readonly TranslateTransform _insideShift = new();
    private readonly TransformGroup _insideTransform = new();
    private readonly Border _focusRing;
    private readonly RadioButton _outsideButton;
    private readonly RadioButton _insideButton;

    private readonly double _pitch;
    private readonly double _height;
    private readonly double _lensWidth;

    // 上一次构建裁剪几何用的入参：值没变就跳过重建（静止时一帧都不会重建）。
    private bool _hasOutsideClip;
    private double _outPosition = double.NaN;
    private double _outStretch = double.NaN;
    private double _outLift = double.NaN;
    private double _outShift = double.NaN;
    private double _inPosition = double.NaN;
    private double _inStretch = double.NaN;
    private double _inLift = double.NaN;

    /// <summary>"透镜外"那一份的宿主：静态位置 + 每帧更新的裁剪几何。</summary>
    public Grid OutsideHost { get; } = new();

    /// <summary>"透镜内"那一份的宿主。</summary>
    public Grid InsideHost { get; } = new();

    /// <summary>真正可聚焦 / 可被无障碍读到的那一份（规格 §6.2）。</summary>
    public RadioButton OutsideButton => _outsideButton;

    public FloatingDockItemVisual(
        FloatingDockItem item,
        double pitch,
        double height,
        double lensWidth,
        string groupName,
        ControlTemplate? bareTemplate,
        string plainKey,
        string accentKey,
        double fontSize,
        double labelScale,
        double labelGap)
    {
        _pitch = pitch;
        _height = height;
        _lensWidth = lensWidth;

        _outsideButton = BuildButton(item, bareTemplate, groupName, plainKey, fontSize, labelScale, labelGap, _pitch, interactive: true);
        _insideButton = BuildButton(item, bareTemplate, groupName + "__in", accentKey, fontSize, labelScale, labelGap, _pitch, interactive: false);

        // 焦点环（规格 §6.3）：色 = onSurface @ 0.1，没有焦点时透明。
        //
        // T9 修正：原先写死 `Color.FromArgb(26, 255, 255, 255)`（10% 白）——
        // 深色条体上是可见的提亮，但浅色条体（#F3F3F3）上 10% 白叠白底 ≈ 白，
        // **键盘聚焦 Dock 时没有任何可见反馈**（T8 报告 §6.4 记为无障碍实际损失）。
        // 现在改挂主题资源：
        //   深色 = 实心 10% 白填充、描边透明 → 与改前**逐像素等价**（深色零回归）；
        //   浅色 = 填充全透明 + 不透明强调色描边（Thickness=2）→ on 条体 #F3F3F3 对比 5.13。
        //
        // 浅色为什么不沿用"实心块"：焦点环在 _outsideMotion 的 Children 里排在按钮**之后**，
        // 也就是绘制在图标与文字之上。实心不透明块会把选中项的文字整个盖住。
        // 改用描边环只占据外圈 2 DIP，文字与图标完全不受影响 —— 这是"既要可见、又不能遮挡"的解。
        var ringHeight = Math.Max(4, height - 10);
        _focusRing = new Border
        {
            Width = pitch,
            Height = ringHeight,
            CornerRadius = new CornerRadius(ringHeight / 2),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
            Opacity = 0,
        };
        _focusRing.SetResourceReference(Border.BackgroundProperty, FocusRingFillKey);
        _focusRing.SetResourceReference(Border.BorderBrushProperty, FocusRingStrokeKey);
        // 厚度固定 2：深色那边 BorderBrush 是全透明的，画上去不改变任何像素，所以不需要
        // 再为"厚度"单独开一个主题键（少一个键 = 少一处两套字典可能不同步的地方）。
        _focusRing.BorderThickness = new Thickness(FocusRingStrokeThickness);

        // ---- 透镜外 ----
        OutsideHost.Width = pitch;
        OutsideHost.Height = height;
        OutsideHost.IsHitTestVisible = false;
        _outsideMotion.Width = pitch;
        _outsideMotion.Height = height;
        _outsideMotion.IsHitTestVisible = false;
        _outsideMotion.RenderTransform = _outsideShift;
        _outsideMotion.Children.Add(_outsideButton);
        _outsideMotion.Children.Add(_focusRing);
        OutsideHost.Children.Add(_outsideMotion);

        // ---- 透镜内 ----
        InsideHost.Width = pitch;
        InsideHost.Height = height;
        InsideHost.IsHitTestVisible = false;
        _insideMotion.Width = pitch;
        _insideMotion.Height = height;
        _insideMotion.IsHitTestVisible = false;
        // 规格 §4.4(e)-6：放大中心是"本项中心"，不是透镜中心。
        _insideMotion.RenderTransformOrigin = new Point(0.5, 0.5);
        _insideTransform.Children.Add(_insideScale);
        _insideTransform.Children.Add(_insideShift);
        _insideMotion.RenderTransform = _insideTransform;
        _insideMotion.Children.Add(_insideButton);
        InsideHost.Children.Add(_insideMotion);

        _outsideButton.IsKeyboardFocusedChanged += (_, _) =>
            _focusRing.Opacity = _outsideButton.IsKeyboardFocused ? 1d : 0d;
    }

    /// <summary>
    /// 每帧把透镜相对本项的连续位置、果冻形变、抬起量、视差推给两份实例。
    /// </summary>
    /// <param name="position">透镜相对本项的连续位置（<c>_lens.value - index</c>）。</param>
    /// <param name="stretch">果冻形变值（<c>_jelly.value</c>）。</param>
    /// <param name="lift">透镜抬起量（<c>_lift.value</c>，0..1）。</param>
    /// <param name="shift">本项视差（单位 = 项宽）。</param>
    public void Update(double position, double stretch, double lift, double shift)
    {
        var shiftPx = shift * _pitch;
        if (_outsideShift.X != shiftPx)
        {
            _outsideShift.X = shiftPx;
        }

        if (_insideShift.X != shiftPx)
        {
            _insideShift.X = shiftPx;
        }

        // 规格 §4.4(b)：magnified = _motion(1 + _lensMagnify(0.16) * lift)，只驱动"透镜内"那份。
        var magnify = 1 + DockGeometry.LensMagnify * lift;
        if (_insideScale.ScaleX != magnify)
        {
            _insideScale.ScaleX = magnify;
            _insideScale.ScaleY = magnify;
        }

        if (!_hasOutsideClip
            || _outPosition != position || _outStretch != stretch || _outLift != lift || _outShift != shiftPx)
        {
            _hasOutsideClip = true;
            _outPosition = position;
            _outStretch = stretch;
            _outLift = lift;
            _outShift = shiftPx;
            OutsideHost.Clip = BuildOutsideClip(position, stretch, lift, shiftPx);
        }

        if (_inPosition != position || _inStretch != stretch || _inLift != lift)
        {
            _inPosition = position;
            _inStretch = stretch;
            _inLift = lift;
            InsideHost.Clip = BuildLensClip(position, stretch, lift);
        }
    }

    /// <summary>透镜在本项局部坐标里的矩形（规格 §4.4(a)）。</summary>
    private DockRect LensBounds(double position, double stretch, double lift)
        => DockGeometry.LensRect(position, stretch, _pitch, _lensWidth, _height, lift);

    /// <summary>"透镜内"的裁剪区就是透镜本身。</summary>
    private RectangleGeometry BuildLensClip(double position, double stretch, double lift)
    {
        var r = ToRect(LensBounds(position, stretch, lift));
        return new RectangleGeometry(r, r.Height / 2, r.Height / 2);
    }

    /// <summary>
    /// "透镜外"的裁剪区 = <c>[moved(rest) ∪ bounds].inflate(_labelInset)</c> 减去透镜
    /// （规格 §4.4(c)、§4.4(e)-3）。<c>Exclude</c> 就是 evenOdd 的"减去"。
    /// </summary>
    private Geometry BuildOutsideClip(double position, double stretch, double lift, double shiftPx)
    {
        var bounds = new Rect(0, 0, _pitch, _height);
        var moved = new Rect(shiftPx, 0, _pitch, _height);
        var reach = Rect.Union(bounds, moved);
        reach.Inflate(DockGeometry.LabelInset, DockGeometry.LabelInset);

        var lens = ToRect(LensBounds(position, stretch, lift));
        var lensClip = new RectangleGeometry(lens, lens.Height / 2, lens.Height / 2);
        return new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(reach), lensClip);
    }

    /// <summary>半透明的 Gilles 保护：退化尺寸会让圆角几何自交。</summary>
    private static Rect ToRect(DockRect r)
    {
        var w = r.Width > 1 ? r.Width : 1;
        var h = r.Height > 1 ? r.Height : 1;
        return new Rect(r.Left, r.Top, w, h);
    }

    private static RadioButton BuildButton(
        FloatingDockItem item,
        ControlTemplate? bareTemplate,
        string groupName,
        string foregroundKey,
        double fontSize,
        double labelScale,
        double labelGap,
        double width,
        bool interactive)
    {
        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };

        // 图标模板每调用一次 LoadContent 就得到一份新实例 —— 这正是"两份实例"要的。
        if (item.IconTemplate?.LoadContent() is UIElement icon)
        {
            if (icon is FrameworkElement iconElement)
            {
                iconElement.HorizontalAlignment = HorizontalAlignment.Center;
                iconElement.VerticalAlignment = VerticalAlignment.Center;
            }

            stack.Children.Add(icon);
        }

        // 标签始终显示（规格 §1.5）：选中与否只差颜色与透镜填充，不隐藏文字。
        // T8：颜色按资源键挂 SetResourceReference，不缓存 Brush 实例。
        // 这些 RadioButton / TextBlock 都是代码创建的，而 FloatingDock.Build() 只在换项数时跑一次，
        // 用 TryFindResource 取值会把当前字典的 Brush 实例钉死，运行时切换主题时图标与文字不变色
        // （Dock 条体却变了 —— 那是最难查的半截主题）。
        // 图标模板自己通过 {Binding Foreground, RelativeSource AncestorType=RadioButton} 取色，
        // 所以只要 RadioButton.Foreground 能跟随主题，图标与标签就一起跟随。
        var label = new TextBlock
        {
            Text = item.Label,
            FontSize = fontSize * labelScale,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            TextTrimming = TextTrimming.None,
            Margin = new Thickness(0, labelGap, 0, 0),
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, foregroundKey);
        stack.Children.Add(label);

        var button = new RadioButton
        {
            Content = stack,
            GroupName = groupName,
            Width = width,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            // 焦点环由规格 §6.3 的色块表达，不要系统那圈虚线。
            FocusVisualStyle = null,
            // 命中一律由 FloatingDock 自己按"脊吸附"算（规格 §1.2），项不参与命中。
            IsHitTestVisible = false,
        };
        button.SetResourceReference(Control.ForegroundProperty, foregroundKey);

        if (bareTemplate is not null)
        {
            button.Template = bareTemplate;
        }

        if (interactive)
        {
            // 规格 §6.4：只有标签溢出时才挂 Tooltip；这里交给控件决定挂不挂。
            // 规格 §6.2：语义 = 按钮 + 中文 label。
            AutomationProperties.SetName(button, item.Label);
        }
        else
        {
            // 规格 §6.2 的关键边界：透镜内那份不参与焦点、不产生重复语义节点。
            // 注：WPF 没有 WinUI 的 AutomationProperties.AccessibilityView，
            // 靠 Focusable/IsTabStop 关闭 + 清空 Name 已经能让它不进无障碍树。
            button.Focusable = false;
            button.IsTabStop = false;
            AutomationProperties.SetName(button, string.Empty);
        }

        return button;
    }
}
