using System.Windows;
using System.Windows.Controls;
using Fb.App.Controls;

namespace Fb.App.Views;

/// <summary>
/// 设置页。T35：外观分段的「共享滑块」在这里驱动，与主控制页档位分段共用
/// <see cref="SegmentPill"/> 的实现（同样的胶囊 + 弹性位移手感）。
/// </summary>
public partial class SettingsView : UserControl
{
    /// <summary>段数（跟随系统 / 固定深色 / 固定浅色）。</summary>
    private const int ThemeSegmentCount = 3;

    public SettingsView()
    {
        InitializeComponent();
    }

    private void OnThemeBarLoaded(object sender, RoutedEventArgs e)
        => SegmentPill.Update(ThemeBar, ThemePill, ThemePillShift, ThemeSegmentCount, animate: false);

    private void OnThemeBarSizeChanged(object sender, SizeChangedEventArgs e)
        => SegmentPill.Update(ThemeBar, ThemePill, ThemePillShift, ThemeSegmentCount, animate: false);

    private void OnThemeChecked(object sender, RoutedEventArgs e)
        => SegmentPill.Update(ThemeBar, ThemePill, ThemePillShift, ThemeSegmentCount, animate: true);

    // T35：浅灰悬停胶囊跟随指针（与主控页档位同一套行为）。
    private void OnThemeBarMouseMove(object sender, System.Windows.Input.MouseEventArgs e)
        => SegmentPill.UpdateHover(ThemeBar, ThemeHoverPill, ThemeHoverShift, ThemeSegmentCount,
                                   e.GetPosition(ThemeBar).X, visible: true);

    private void OnThemeBarMouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
        => SegmentPill.UpdateHover(ThemeBar, ThemeHoverPill, ThemeHoverShift, ThemeSegmentCount, 0, visible: false);
}
