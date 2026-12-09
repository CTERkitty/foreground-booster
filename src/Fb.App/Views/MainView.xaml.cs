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
}
