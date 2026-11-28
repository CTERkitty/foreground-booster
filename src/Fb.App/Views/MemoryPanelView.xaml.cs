using System.Windows;
using System.Windows.Controls;
using Fb.App.ViewModels;

namespace Fb.App.Views;

public partial class MemoryPanelView : UserControl
{
    public MemoryPanelView()
    {
        InitializeComponent();

        // IsVisibleChanged 只会在可见性「变化」时触发；若首帧时 DataContext 还没就绪，
        // 这次通知会被丢掉，之后就一直按默认值 true 采样。Loaded 时按当前实际可见性补同步一次。
        Loaded += (_, _) => ApplyVisibility(IsVisible);
    }

    /// <summary>
    /// 页面被切走时不再采样内存数字（分层窗口下每次刷新都会让整窗重新软件渲染一遍，
    /// 实测约占 1% 单核）。切回来时立刻补采一次，避免看到旧数字。
    /// </summary>
    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        ApplyVisibility(e.NewValue is true);
    }

    private void ApplyVisibility(bool visible)
    {
        if (DataContext is not MemoryPanelViewModel vm)
        {
            return;
        }

        vm.IsVisible = visible;
        if (visible)
        {
            vm.Tick();
        }
    }
}
