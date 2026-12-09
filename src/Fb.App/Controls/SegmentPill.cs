using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Fb.App.Controls;

/// <summary>
/// 「分段控件的共享滑块」定位与弹性位移（T35）。
///
/// <para>
/// 复刻设计模板 <c>text-effect.html</c> 里 <c>.te-tabs / .te-pill</c> 的手感：容器是一只胶囊，
/// 段底下有一块独立滑块，随选中项滑过去，缓动带轻微过冲（模板是
/// <c>cubic-bezier(.34,1.3,.5,1)</c>，这里用 <see cref="BackEase"/> EaseOut + 小幅度近似）。
/// </para>
///
/// <para>
/// <b>为什么用代码而不是纯 XAML</b>：滑块位置取决于容器实时宽度（窗口可缩放），而 WPF 的
/// Storyboard <c>To</c> 不能绑定——纯 XAML 只能写死像素（缩放后必错）或上多值转换器
/// （做不出弹性缓动）。这里每次现算「容器内宽 ÷ 段数」。
/// </para>
///
/// <para>
/// 本类被两处复用：主控制页的档位分段、设置页的外观分段。两处的 XAML 结构相同——
/// 容器 Border（带 Padding）里一个 Grid，滑块 Border 在最底、等分 <see cref="UniformGrid"/> 在上。
/// </para>
/// </summary>
public static class SegmentPill
{
    /// <summary>滑块位移时长（模板 .te-pill 的 .5s）。</summary>
    public const int SlideMs = 500;

    /// <summary>
    /// 相邻胶囊之间的半间距（DIP）。**只作用在胶囊与胶囊之间**：首段贴左、末段贴右，
    /// 所以胶囊与容器边缘的留白始终等于容器自身的 Padding（用户 2026-12-09 要求
    /// "左右留空和上下对齐"——上一版一刀切左右各缩 4px，边缘段总边距就成了 8px，比上下宽)。
    /// </summary>
    private const double PillGap = 4.0;

    private static readonly DependencyProperty TranslateXProperty = TranslateTransform.XProperty;

    /// <summary>可放置胶囊的内容宽度（已扣掉 Padding **与** 边框厚度——漏掉边框会让末段胶囊贴边）。</summary>
    private static double InnerWidth(Border bar) =>
        bar.ActualWidth
        - bar.Padding.Left - bar.Padding.Right
        - bar.BorderThickness.Left - bar.BorderThickness.Right;

    /// <summary>算出某一段上胶囊的左边距与宽度：首段/末段贴容器边，中间段两侧各让 <see cref="PillGap"/>。</summary>
    private static (double Left, double Width) PillBox(double segWidth, int index, int segmentCount)
    {
        var isFirst = index <= 0;
        var isLast = index >= segmentCount - 1;
        var left = (segWidth * index) + (isFirst ? 0.0 : PillGap);
        var right = (segWidth * (index + 1)) - (isLast ? 0.0 : PillGap);
        return (left, Math.Max(1.0, right - left));
    }

    /// <summary>
    /// 按当前选中项重算滑块的位置与宽度。
    /// <paramref name="animate"/> = false 时直接就位（首帧与窗口缩放用，避免"飞过来"的怪相）。
    /// </summary>
    public static void Update(Border? bar, Border? pill, TranslateTransform? shift, int segmentCount, bool animate)
    {
        if (bar is null || pill is null || shift is null || segmentCount <= 0)
        {
            return;
        }

        var inner = InnerWidth(bar);
        if (inner <= 0 || double.IsNaN(inner) || double.IsInfinity(inner))
        {
            return;
        }

        var segWidth = inner / segmentCount;
        var index = Math.Clamp(SelectedIndex(bar, segmentCount), 0, segmentCount - 1);
        var (left, width) = PillBox(segWidth, index, segmentCount);
        pill.Width = width;
        var targetX = left;

        if (!animate)
        {
            shift.BeginAnimation(TranslateXProperty, null);
            shift.X = targetX;
            return;
        }

        var animation = new DoubleAnimation(targetX, TimeSpan.FromMilliseconds(SlideMs))
        {
            EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.35 },
            FillBehavior = FillBehavior.HoldEnd,
        };
        shift.BeginAnimation(TranslateXProperty, animation);
    }

    /// <summary>
    /// 鼠标悬停时把浅灰胶囊挪到指针对应的那一段（T35）。
    /// <para>
    /// 这一层放在**蓝色滑块之下**、段之上：悬停未选中段时你能同时看到浅灰（悬停）和蓝色（选中），
    /// 悬停选中段时蓝色把它盖住——符合"悬停反馈是背景态、选中态更重"的层级。
    /// 所以不能沿用段模板自带的 hover 背景（那会盖在滑块上面）。
    /// </para>
    /// </summary>
    public static void UpdateHover(Border? bar, Border? hoverPill, TranslateTransform? shift, int segmentCount, double mouseX, bool visible)
    {
        if (bar is null || hoverPill is null || shift is null || segmentCount <= 0)
        {
            return;
        }

        if (!visible)
        {
            hoverPill.Visibility = Visibility.Collapsed;
            return;
        }

        var inner = InnerWidth(bar);
        if (inner <= 0 || double.IsNaN(inner))
        {
            return;
        }

        var segWidth = inner / segmentCount;
        var relative = mouseX - bar.Padding.Left - bar.BorderThickness.Left;
        if (relative < 0 || relative > inner)
        {
            hoverPill.Visibility = Visibility.Collapsed;
            return;
        }

        var index = Math.Clamp((int)Math.Floor(relative / segWidth), 0, segmentCount - 1);
        var (left, width) = PillBox(segWidth, index, segmentCount);
        hoverPill.Width = width;
        hoverPill.Visibility = Visibility.Visible;
        shift.BeginAnimation(TranslateXProperty, null);
        shift.X = left;
    }

    /// <summary>在容器里的等分网格中找出当前选中的段索引；一个都没选中时回落到 0。</summary>
    public static int SelectedIndex(Border? bar, int segmentCount)
    {
        if (bar is null)
        {
            return 0;
        }

        foreach (var gridChild in LogicalTreeHelper.GetChildren(bar))
        {
            if (gridChild is not Panel panel)
            {
                continue;
            }

            foreach (var candidate in panel.Children)
            {
                if (candidate is not UniformGrid uniform)
                {
                    continue;
                }

                for (var i = 0; i < uniform.Children.Count; i++)
                {
                    if (uniform.Children[i] is RadioButton { IsChecked: true })
                    {
                        return i;
                    }
                }
            }
        }

        return 0;
    }
}
