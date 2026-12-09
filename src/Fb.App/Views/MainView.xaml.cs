using System.Windows;
using System.Windows.Controls;
using Fb.App.Controls;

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
}
