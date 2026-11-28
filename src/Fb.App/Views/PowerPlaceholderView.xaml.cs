using System;
using System.Windows;
using System.Windows.Controls;
using Fb.App.ViewModels;

namespace Fb.App.Views;

/// <summary>
/// 电源页（T10）。视图自己持有一个 <see cref="PowerViewModel"/>：
/// MainWindow.xaml 会把它的 DataContext 压到这个视图上，所以在不改 MainWindow 的前提下，
/// 视图内部统一用 <c>ElementName=Root</c> 绑到自己的 VM（见 XAML 顶部注释）。
///
/// <para>本视图只做三件事：显示当前电源计划、提供两个显式按钮、展示上次操作结果。
/// 启动/可见/退出三个时点各做一次只读观测，任何路径都不会自动切换电源计划。</para>
/// </summary>
public partial class PowerPlaceholderView : UserControl
{
    public PowerPlaceholderView()
    {
        InitializeComponent();

        // 时点 3/3（退出）：只查一次用于日志对照，不写任何电源设置。
        if (Application.Current is not null)
        {
            Application.Current.Exit += OnAppExit;
        }

        Loaded += OnLoaded;
    }

    /// <summary>本页的 ViewModel（XAML 里通过 ElementName=Root 访问）。</summary>
    public PowerViewModel Vm { get; } = new();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // 页面可见时再观测一次（时点 2/3 的首次触发），只读。
        Vm.Refresh();
        Loaded -= OnLoaded;
    }

    private void OnAppExit(object? sender, ExitEventArgs e) => Vm.ObserveExit();
}
