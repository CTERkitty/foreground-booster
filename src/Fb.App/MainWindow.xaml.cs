using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Fb.App.Controls;
using Fb.App.Services;
using Fb.App.ViewModels;
using Fb.Core;

namespace Fb.App;

/// <summary>
/// 主窗口壳：自绘标题栏 + 页面宿主 + 底部悬浮 Dock。
/// 页面切换只用本地依赖属性 PageIndex，不动 MainViewModel（业务层不感知 UI 结构）。
/// </summary>
public partial class MainWindow : Window
{
    public static readonly DependencyProperty PageIndexProperty = DependencyProperty.Register(
        nameof(PageIndex), typeof(int), typeof(MainWindow), new PropertyMetadata(0));

    /// <summary>当前页索引：0 主控制 / 1 内存清理 / 2 CPU 拓扑 / 3 电源（占位） / 4 设置。</summary>
    public int PageIndex
    {
        get => (int)GetValue(PageIndexProperty);
        set => SetValue(PageIndexProperty, value);
    }

    /// <summary>最大化前的窗口矩形，用于还原（自绘标题栏不走 WindowState.Maximized，避免无边框窗口溢出屏幕）。</summary>
    private Rect? _restoreRect;

    /// <summary>防止 Dock 勾选与 SetPage 互相递归。</summary>
    private bool _syncingNav;

    /// <summary>当前显示器工作区（DIP，已按 DPI 比例从物理像素换算）。</summary>
    private Rect _dipWork = new Rect(0, 0, 1200, 800);

    /// <summary>当前显示器 DPI 比例（1.0 = 100%）。</summary>
    private double _dpiScale = 1.0;

    /// <summary>页面切换时横向滑动的幅度（占内容区宽度的比例）。</summary>
    private const double PageSlideRatio = 0.16;

    public MainWindow()
    {
        InitializeComponent();

        BuildDock();
        SetPage(ReadStartPage());

        Loaded += (_, _) =>
        {
            WindowShape.Apply(this, WindowCornerRadiusDip);
            // 首次布局完成后 ActualWidth/Height 才有值，这之前算不出裁剪几何。
            UpdateShellClip();
        };

        // 外框圆角跟页面里的卡片走（App.xaml 的 Card 样式是 20）。系统默认那个半径既小又改不了。
        SizeChanged += (_, _) => WindowShape.Apply(this, WindowCornerRadiusDip);

        // 圆角裁剪要跟着壳的尺寸重算：窗口缩放时只有 ShellRoot 的 ActualWidth/Height 是对的。
        ShellRoot.SizeChanged += (_, _) => UpdateShellClip();
        StateChanged += (_, _) =>
        {
            // 分层窗口的圆角是 ShellRoot 这层 Border 画的：最大化时归零，否则四角会透出桌面。
            ShellRoot.CornerRadius = WindowState == WindowState.Maximized
                ? new CornerRadius(0)
                : new CornerRadius(WindowCornerRadiusDip);
            WindowShape.Apply(this, WindowCornerRadiusDip);
            // 半径变了但尺寸往往没变（不会触发 SizeChanged），这里必须重算，
            // 否则最大化后仍按 20 的旧几何裁剪、还原后又剩下不裁的直角。
            UpdateShellClip();
            // T31：UI 主时钟可见性门控——最小化（含进托盘）后状态/内存数字不需要秒级刷新，
            // 降到 5 秒一拍；还原即恢复 1 秒。定时器本身不停（ResumeIfExpired 依赖周期 tick）。
            (DataContext as MainViewModel)?.SetUiTickSlow(WindowState == WindowState.Minimized);
        };
    }

    /// <summary>
    /// 建 Dock：五项（标签 + 图标模板）与「选中项变化 → 切页面」的接线。
    /// 图标模板来自 MainWindow.xaml 的资源（DockIcon0..4）；模板每 LoadContent 一次得到一份独立实例。
    /// </summary>
    private void BuildDock()
    {
        Dock.Items.Clear();
        AddDockItem("主控制", "DockIcon0");
        AddDockItem("内存清理", "DockIcon1");
        AddDockItem("CPU 拓扑", "DockIcon2");
        AddDockItem("电源", "DockIcon3");
        AddDockItem("设置", "DockIcon4");

        Dock.Build();
        // 先定位选中项再订阅事件，避免这里触发一次 SetPage 递归。
        Dock.SelectedIndex = PageIndex;
        Dock.SelectedIndexChanged += (_, index) =>
        {
            if (_syncingNav) return;
            SetPage(index);
        };
    }

    private void AddDockItem(string label, string iconKey) =>
        Dock.Items.Add(new FloatingDockItem
        {
            Label = label,
            IconTemplate = (DataTemplate)FindResource(iconKey),
        });


    /// <summary>与 <c>App.xaml</c> 里 <c>Card</c> 样式的 CornerRadius 保持一致；改一处要改两处。</summary>
    private const double WindowCornerRadiusDip = 20;

    /// <summary>
    /// 给 <c>ShellRoot</c> 挂上按圆角的裁剪几何。
    ///
    /// <c>Border.ClipToBounds</c> 只做 bounding box 的矩形裁剪，不认 <c>CornerRadius</c>：
    /// 顶部圆角之所以看起来正常，是因为标题栏那层 <c>Grid</c> 没有背景，露出来的是 ShellRoot
    /// 自己按圆角绘制的 Background；而底部渐变遮罩（最末色标 <c>#FF07080A</c> 完全不透明）
    /// 铺满整宽并贴到窗口底边，把底下两角的直角区域重新填成了不透明像素。
    /// 所以整棵子树必须由一层显式的 <see cref="RectangleGeometry"/> 裁掉。
    /// </summary>
    private void UpdateShellClip()
    {
        var w = ShellRoot.ActualWidth;
        var h = ShellRoot.ActualHeight;
        if (w <= 0 || h <= 0)
        {
            // 尚未布局：不裁，让 Border 自己按圆角画（首帧不会出现直角闪烁）。
            ShellRoot.Clip = null;
            return;
        }

        var r = ShellRoot.CornerRadius.TopLeft;
        if (r <= 0)
        {
            // 最大化时 CornerRadius 被归零，此时不能裁，否则四角会缺一块。
            ShellRoot.Clip = null;
            return;
        }

        // 半径超过短边一半时几何会自交，夹到一半（MinWidth=780 下实际不会触发，仅作保护）。
        r = Math.Min(r, Math.Min(w, h) / 2);
        ShellRoot.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
    }

    /// <summary>窗口初次显示前按真实工作区（换算成 DIP）定尺寸：某些非标 DPI 环境下
    /// SystemParameters.WorkArea 给的是物理像素，直接用会把窗口撑到屏幕外。</summary>
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);

        MeasureDesktop();
        // 1080p + 175% 时工作区只有约 1097 × 585 DIP：最小尺寸必须向工作区低头，
        // 否则 WPF 会把 Height 顶回 MinHeight（旧值 660 DIP = 1155 物理像素），窗口必然出屏。
        // 具体策略与回归用例见 Fb.Core.WindowFit。
        var fit = WindowFit.Fit(_dipWork.Left, _dipWork.Top, _dipWork.Width, _dipWork.Height);
        MinWidth = fit.MinWidth;
        MinHeight = fit.MinHeight;
        Width = fit.Width;
        Height = fit.Height;
        Left = fit.Left;
        Top = fit.Top;
        LogLayout("source-init");
    }

    /// <summary>
    /// 跨显示器拖动导致 DPI 改变时，工作区（DIP）会跟着变。等 WPF 完成本次 DPI 调整后，
    /// 再把最小尺寸与当前矩形收进新工作区：只在新屏幕装不下时缩边/挪位，不改用户调好的大小。
    /// </summary>
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            MeasureDesktop();
            MinWidth = Math.Min(WindowFit.MinWidthLimit, _dipWork.Width);
            MinHeight = Math.Min(WindowFit.MinHeightLimit, _dipWork.Height);
            if (Width > _dipWork.Width) Width = _dipWork.Width;
            if (Height > _dipWork.Height) Height = _dipWork.Height;
            if (Left < _dipWork.Left) Left = _dipWork.Left;
            if (Top < _dipWork.Top) Top = _dipWork.Top;
            if (Left + Width > _dipWork.Right) Left = Math.Max(_dipWork.Left, _dipWork.Right - Width);
            if (Top + Height > _dipWork.Bottom) Top = Math.Max(_dipWork.Top, _dipWork.Bottom - Height);
            LogLayout($"dpi-changed {oldDpi.DpiScaleX:F3}->{newDpi.DpiScaleX:F3}");
        }));
    }

    private void LogLayout(string phase)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            Log.Info($"event=window-layout phase={phase} scale={dpi.DpiScaleX:F3} "
                     + $"work={_dipWork.X:F1},{_dipWork.Y:F1},{_dipWork.Width:F1},{_dipWork.Height:F1} "
                     + $"min={MinWidth:F1}x{MinHeight:F1} size={Width:F1}x{Height:F1} "
                     + $"actual={ActualWidth:F1}x{ActualHeight:F1} pos={Left:F1},{Top:F1} state={WindowState}");
        }
        catch
        {
        }
    }

    /// <summary>
    /// 把当前显示器工作区从物理像素换算成 WPF 的 DIP，存进 _dipWork。
    ///
    /// <para>
    /// 走原生 <c>MonitorFromWindow</c> + <c>GetMonitorInfoW</c>，而不是
    /// <c>System.Windows.Forms.Screen.FromHandle</c>：后者为了一个工作区矩形把整个
    /// WinForms 程序集（约 21 MB）拖进发布产物。<c>rcWork</c> 是**物理像素**且不做 DPI
    /// 虚拟化，所以仍然要除以 _dpiScale —— _dipWork 的既有语义（Left/Top/Width/Height
    /// 全是 DIP，窗口定位直接拿它算）在这里必须原样保持。
    /// </para>
    /// </summary>
    private void MeasureDesktop()
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            _dpiScale = dpi.DpiScaleX > 0.1 ? dpi.DpiScaleX : 1.0;

            var handle = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            var monitor = NativeMethods.MonitorFromWindow(handle, NativeMethods.MONITOR_DEFAULTTONEAREST);
            var info = new NativeMethods.MONITORINFO
            {
                cbSize = System.Runtime.InteropServices.Marshal.SizeOf<NativeMethods.MONITORINFO>(),
            };

            if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfoW(monitor, ref info))
            {
                _dipWork = SystemParameters.WorkArea;
            }
            else
            {
                var wa = info.rcWork;
                _dipWork = new Rect(wa.Left / _dpiScale, wa.Top / _dpiScale, wa.Width / _dpiScale, wa.Height / _dpiScale);
            }
        }
        catch
        {
            _dipWork = SystemParameters.WorkArea;
        }

        if (_dipWork.Width < 200 || _dipWork.Height < 200)
        {
            _dipWork = SystemParameters.WorkArea;
        }
    }

    /// <summary>环境变量 FB_UI_START_TAB / FB_UI_START_PAGE = 0..4，便于截图脚本直接落到指定页；非法值回落到 0。</summary>
    private static int ReadStartPage()
    {
        var raw = Environment.GetEnvironmentVariable("FB_UI_START_TAB")
                  ?? Environment.GetEnvironmentVariable("FB_UI_START_PAGE");
        return int.TryParse(raw, out var page) && page >= 0 && page <= 4 ? page : 0;
    }

    private void SetPage(int page)
    {
        if (page < 0 || page > 4) page = 0;

        var previous = PageIndex;
        PageIndex = page;

        // Dock 自己管透镜动画；这里只把选中项同步过去。
        // _syncingNav 挡住「选中项变化 → SetPage → 又改选中项」的递归（事件是同步派发的）。
        _syncingNav = true;
        try
        {
            if (Dock.SelectedIndex != page)
            {
                Dock.SelectedIndex = page;
            }
        }
        finally
        {
            _syncingNav = false;
        }

        SlidePage(previous, page);
    }

    /// <summary>
    /// 页面切换：旧页朝反方向滑出并淡出，新页从侧边滑入（FlClash / iOS 那种分页滑动，不是淡入淡出）。
    /// 幅度取内容区宽度的 16%，滑动与淡出同时进行。只动 Opacity 与 RenderTransform，不碰布局。
    /// </summary>
    private void SlidePage(int from, int to)
    {
        if (PageHost.Content is not Panel panel || panel.Children.Count < 5)
        {
            ShowOnlyPage(to);
            return;
        }

        if (!IsLoaded || from == to)
        {
            ShowOnlyPage(to);
            return;
        }

        var direction = to > from ? 1 : -1;
        var width = PageHost.ActualWidth > 1 ? PageHost.ActualWidth : 800;
        var travel = width * PageSlideRatio;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };

        var oldView = (UIElement)panel.Children[from];
        var newView = (UIElement)panel.Children[to];

        // 新页：从侧面滑到原位
        var newShift = ShiftOf(newView);
        newView.Visibility = Visibility.Visible;
        newShift.BeginAnimation(TranslateTransform.XProperty, null);
        newShift.X = direction * travel;
        newView.BeginAnimation(OpacityProperty, null);
        newView.Opacity = 0.15;
        newShift.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(direction * travel, 0, TimeSpan.FromMilliseconds(280)) { EasingFunction = ease });
        newView.BeginAnimation(
            OpacityProperty,
            new DoubleAnimation(0.15, 1, TimeSpan.FromMilliseconds(200)));

        // 旧页：往反方向滑出后隐藏
        var oldShift = ShiftOf(oldView);
        oldShift.BeginAnimation(TranslateTransform.XProperty, null);
        oldShift.X = 0;
        oldView.BeginAnimation(OpacityProperty, null);
        oldView.Opacity = 1;
        oldShift.BeginAnimation(
            TranslateTransform.XProperty,
            new DoubleAnimation(0, -direction * travel * 0.5, TimeSpan.FromMilliseconds(240)) { EasingFunction = ease });

        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = ease };
        fade.Completed += (_, _) =>
        {
            oldView.Visibility = Visibility.Collapsed;
            oldView.BeginAnimation(OpacityProperty, null);
            oldView.Opacity = 1;
            oldShift.BeginAnimation(TranslateTransform.XProperty, null);
            oldShift.X = 0;
        };
        oldView.BeginAnimation(OpacityProperty, fade);
    }

    /// <summary>不做动画时（首次布局 / 同页）直接把目标页摆出来，其余收掉。</summary>
    private void ShowOnlyPage(int page)
    {
        if (PageHost.Content is not Panel panel)
        {
            return;
        }

        for (var i = 0; i < panel.Children.Count; i++)
        {
            if (panel.Children[i] is not UIElement view)
            {
                continue;
            }

            view.BeginAnimation(OpacityProperty, null);
            view.Opacity = 1;
            var shift = ShiftOf(view);
            shift.BeginAnimation(TranslateTransform.XProperty, null);
            shift.X = 0;
            view.Visibility = i == page ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    /// <summary>页面视图的水平位移变换（每页一份，只建一次）。</summary>
    private static TranslateTransform ShiftOf(UIElement view)
    {
        if (view.RenderTransform is TranslateTransform existing)
        {
            return existing;
        }

        var shift = new TranslateTransform();
        view.RenderTransform = shift;
        return shift;
    }

    // ---- 自绘 mac 三点：红=关闭（最小化到托盘）、黄=最小化、绿=最大化/还原 ----

    /// <summary>关闭动画进行中标志：动画期间忽略重复点击，完成后复位。</summary>
    private bool _closeAnimRunning;

    /// <summary>
    /// 红点关闭：动画优先（用户要求 2026-12-23）——先播「缩小 + 淡出」关闭动画（~260ms），
    /// 播完才执行真正的关闭动作（<c>Close()</c> → <see cref="OnClosing"/> 拦截 → 隐藏进托盘）。
    /// 缩放挂在 ShellRoot（分层窗口的可见外形）上：RenderTransform 在裁剪之后生效，
    /// 圆角随整体等比缩、不会变形；完成后复位不透明度与变换，托盘再唤出时窗口如常。
    /// </summary>
    private void OnCloseDot(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_closeAnimRunning)
        {
            return;
        }

        _closeAnimRunning = true;

        var scale = new ScaleTransform(1.0, 1.0);
        ShellRoot.RenderTransform = scale;
        ShellRoot.RenderTransformOrigin = new Point(0.5, 0.5);

        var easing = new CubicEase { EasingMode = EasingMode.EaseIn };
        var duration = new Duration(TimeSpan.FromMilliseconds(260));
        var storyboard = new Storyboard();

        var fade = new DoubleAnimation(1.0, 0.0, duration) { EasingFunction = easing };
        Storyboard.SetTarget(fade, ShellRoot);
        Storyboard.SetTargetProperty(fade, new PropertyPath(UIElement.OpacityProperty));
        storyboard.Children.Add(fade);

        var shrinkX = new DoubleAnimation(1.0, 0.9, duration) { EasingFunction = easing };
        Storyboard.SetTarget(shrinkX, scale);
        Storyboard.SetTargetProperty(shrinkX, new PropertyPath(ScaleTransform.ScaleXProperty));
        storyboard.Children.Add(shrinkX);

        var shrinkY = new DoubleAnimation(1.0, 0.9, duration) { EasingFunction = easing };
        Storyboard.SetTarget(shrinkY, scale);
        Storyboard.SetTargetProperty(shrinkY, new PropertyPath(ScaleTransform.ScaleYProperty));
        storyboard.Children.Add(shrinkY);

        storyboard.Completed += (_, _) =>
        {
            // 必须先把动画清掉再复位：storyboard 播完后动画值仍**保持**在目标属性上
            //（默认 HoldEnd），只赋 ShellRoot.Opacity = 1 是局部值，压不过动画值，
            // 窗口会以「可见但全透明」的样子回到用户面前——看起来就是「关进托盘后再也打不开」。
            ShellRoot.BeginAnimation(UIElement.OpacityProperty, null);
            ShellRoot.Opacity = 1.0;
            ShellRoot.RenderTransform = null;
            _closeAnimRunning = false;
            Close();
        };

        storyboard.Begin();
    }

    private void OnMinimizeDot(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => WindowState = WindowState.Minimized;

    private void OnMaximizeDot(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (_restoreRect is { } restore)
        {
            Left = restore.Left;
            Top = restore.Top;
            Width = restore.Width;
            Height = restore.Height;
            _restoreRect = null;
        }
        else
        {
            // 最大化前重新量一次当前显示器：把窗口拖到另一台显示器后 _dipWork 可能已过期。
            MeasureDesktop();
            _restoreRect = new Rect(Left, Top, Width, Height);
            var work = _dipWork.Width > 200 ? _dipWork : SystemParameters.WorkArea;
            Left = work.Left;
            Top = work.Top;
            Width = work.Width;
            Height = work.Height;
        }
    }

    /// <summary>用户点 X 时只隐藏窗口（托盘常驻、引擎继续跑）；真正退出走 App.ExitAndRestoreAsync。</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (Application.Current is App app && !app.RealExit)
        {
            e.Cancel = true;
            Hide();
            app.Tray?.ShowMinimizeHint();
            return;
        }

        base.OnClosing(e);
    }
}
