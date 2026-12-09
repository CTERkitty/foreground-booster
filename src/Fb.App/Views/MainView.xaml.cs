using System;
using System.Windows;
using System.Windows.Controls;
using Fb.App.Controls;
using Fb.App.ViewModels;

namespace Fb.App.Views;

/// <summary>
/// 主控制页。T35：档位分段的「共享滑块」在这里驱动 —— 逻辑在
/// <see cref="SegmentPill"/>（与设置页外观分段共用同一套实现）。
/// </summary>
public partial class MainView : UserControl
{
    /// <summary>段数（轻度 / 标准 / 重任务；T35 起「自定义」已移除）。</summary>
    private const int TierSegmentCount = 3;

    public MainView()
    {
        InitializeComponent();
    }

    private void OnTierBarLoaded(object sender, RoutedEventArgs e)
        => SegmentPill.Update(TierBar, TierPill, TierPillShift, TierSegmentCount, animate: false);

    private void OnTierBarSizeChanged(object sender, SizeChangedEventArgs e)
        => SegmentPill.Update(TierBar, TierPill, TierPillShift, TierSegmentCount, animate: false);

    private void OnTierChecked(object sender, RoutedEventArgs e)
        => SegmentPill.Update(TierBar, TierPill, TierPillShift, TierSegmentCount, animate: true);

    // T35：浅灰悬停胶囊跟随指针（无动画，直接跟手；离开即隐藏）。
    private void OnTierBarMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        => SegmentPill.UpdateHover(TierBar, TierHoverPill, TierHoverShift, TierSegmentCount,
                                   e.GetPosition(TierBar).X, visible: true);

    private void OnTierBarMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        => SegmentPill.UpdateHover(TierBar, TierHoverPill, TierHoverShift, TierSegmentCount, 0, visible: false);

    // ── T36：数据表格（被调整的进程）────────────────────────────────────────

    /// <summary>状态筛选胶囊：把 Tag 里的模式号写回 VM（0=全部 / 1=已调整 / 2=跳过）。</summary>
    private void OnRowFilterChecked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag }
            && int.TryParse(tag, out var mode)
            && DataContext is MainViewModel vm)
        {
            vm.RowFilterMode = mode;
        }
    }

    /// <summary>行勾选变化：行上的 IsSelected 不发通知（见 AppliedRow 注释），这里主动让 VM 重算汇总。</summary>
    private void OnRowCheckChanged(object sender, RoutedEventArgs e)
        => (DataContext as MainViewModel)?.OnRowSelectionChanged();

    // ── T36：嵌套滚动的"链式"处理 ─────────────────────────────────────────
    //
    // 问题：表格自己有一套滚动条，页面（外层 ScrollViewer）也有一套。WPF 默认**不做链式传递**：
    // 滚轮落进表格就只滚表格，到了底/顶再滚就不动了；触摸拖动同理（内层吃掉手势）。
    // 用户要的是：列表滚到顶/底之后，继续滚/拖动应当是**整个页面**跟着动。
    //
    // 滚轮：走 PreviewMouseWheel —— 先看内层是否已到边界，是就把这一格转成外层滚动。
    // 触摸：内层 ScrollViewer 的 PanningMode 关掉（见 OnAppliedGridLoaded），改由本页在
    //       ManipulationDelta 里手动分配：先滚表格，滚不动的那部分量转给页面。

    private ScrollViewer? _gridScroll;

    /// <summary>表格加载后关掉内层自带的手势滚动，交给下面的 ManipulationDelta 统一分配。</summary>
    private void OnAppliedGridLoaded(object sender, RoutedEventArgs e)
    {
        _gridScroll = FindChildScrollViewer(AppliedGrid);
        if (_gridScroll is not null)
        {
            ScrollViewer.SetPanningMode(_gridScroll, PanningMode.None);
        }
    }

    /// <summary>滚轮：内层到边界时转给页面。</summary>
    private void OnGridPreviewMouseWheel(object sender, System.Windows.Input.MouseWheelEventArgs e)
    {
        var inner = _gridScroll ?? FindChildScrollViewer(AppliedGrid);
        if (inner is null || PageScroll is null)
        {
            return;
        }

        var atTop = inner.VerticalOffset <= 0.5;
        var atBottom = inner.VerticalOffset >= inner.ScrollableHeight - 0.5;
        if ((e.Delta > 0 && atTop) || (e.Delta < 0 && atBottom))
        {
            // 一格滚轮 = 120；换算成 48 DIP 的外层位移，手感与普通页面滚动接近。
            PageScroll.ScrollToVerticalOffset(PageScroll.VerticalOffset - (e.Delta / 2.5));
            e.Handled = true;
        }
    }

    /// <summary>触摸：先滚表格，到边界的余量转给页面（链式）。</summary>
    private void OnGridManipulationDelta(object sender, System.Windows.Input.ManipulationDeltaEventArgs e)
    {
        var inner = _gridScroll ?? FindChildScrollViewer(AppliedGrid);
        if (inner is null)
        {
            return;
        }

        // 手指下拖（Translation.Y 为正）→ 内容跟随下移 → 视口 offset 减小。
        var wanted = inner.VerticalOffset - e.DeltaManipulation.Translation.Y;
        var clamped = Math.Clamp(wanted, 0, inner.ScrollableHeight);
        var overflow = wanted - clamped;

        if (Math.Abs(clamped - inner.VerticalOffset) > 0.01)
        {
            inner.ScrollToVerticalOffset(clamped);
        }

        if (Math.Abs(overflow) > 0.01 && PageScroll is not null)
        {
            PageScroll.ScrollToVerticalOffset(
                Math.Clamp(PageScroll.VerticalOffset + overflow, 0, PageScroll.ScrollableHeight));
        }

        e.Handled = true;
    }

    /// <summary>在可视树里找第一个 ScrollViewer（DataGrid 内部那个叫 DG_ScrollViewer）。</summary>
    private static ScrollViewer? FindChildScrollViewer(DependencyObject? root)
    {
        if (root is null)
        {
            return null;
        }

        if (root is ScrollViewer found)
        {
            return found;
        }

        var count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            var hit = FindChildScrollViewer(child);
            if (hit is not null)
            {
                return hit;
            }
        }

        return null;
    }
}
