using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Fb.App.ViewModels;
using Fb.Core;

namespace Fb.App.Services;

/// <summary>
/// 托盘图标 + 右键菜单。图标用 WPF 几何现场画出来（不引任何图标库），
/// 关闭窗口只是隐藏到托盘，只有菜单里的"退出并恢复"才走真正的退出。
///
/// <para>
/// 全程只用 <c>Shell_NotifyIconW</c>，**不再引用 System.Windows.Forms**：
/// 之前用 WinForms 的 NotifyIcon / ContextMenuStrip，为了一个托盘图标把整个 WinForms
/// 程序集拖进发布产物（约 21 MB）。菜单改成 WPF 的 <see cref="ContextMenu"/>。
/// </para>
///
/// <para>
/// 回调走 legacy 语义（不调 NIM_SETVERSION）：托盘把**鼠标消息本身**作为 lParam
/// 投递到 <c>TrayCallbackMessage</c>，wParam 是图标 uID。比 v4 语义少一层解包，
/// 行为与原来的 NotifyIcon 一致。
/// </para>
/// </summary>
public sealed class TrayService : IDisposable
{
    /// <summary>托盘把鼠标事件投递到这条自定义消息（WM_APP + 1）。</summary>
    private const int TrayCallbackMessage = NativeMethods.WM_APP + 1;

    /// <summary>图标 uID。单实例只需要一个图标，取 1。</summary>
    private const uint TrayIconId = 1;

    /// <summary>CreateIconFromResourceEx 要求的版本号（ICONIMAGE 格式版本 3.0）。</summary>
    private const uint IconResourceVersion = 0x00030000u;

    private readonly MainViewModel _viewModel;
    private readonly Window _window;

    /// <summary>
    /// 隐藏的消息窗口：只收托盘回调，从不显示。必须是**顶层**窗口——SetForegroundWindow
    /// 对子窗口 / message-only 窗口会失败，而弹出菜单前不抢到前台，菜单点别处就不会关闭。
    /// WinForms 的 NotifyIcon 内部同样用一个隐藏的顶层窗口。
    /// </summary>
    private HwndSource? _sink;

    /// <summary>AddHook 传进去的委托实例，Dispose 时要按同一个实例摘钩子。</summary>
    private HwndSourceHook? _hook;

    /// <summary>当前图标句柄。CreateIconFromResourceEx 造的，归本类所有。</summary>
    private IntPtr _hicon;

    private ContextMenu? _menu;
    private MenuItem? _toggleOn;
    private MenuItem? _toggleOff;
    private MenuItem? _pause;
    private MenuItem? _resume;

    /// <summary>"TaskbarCreated" 的注册消息号：explorer.exe 重启后靠它重建图标。</summary>
    private uint _taskbarCreatedMessage;

    /// <summary>NIM_ADD 是否成功。失败时不能算「托盘可用」，否则会隐藏主窗口却看不到图标。</summary>
    private bool _added;

    private bool _hintShown;

    public TrayService(MainViewModel viewModel, Window window)
    {
        _viewModel = viewModel;
        _window = window;
    }

    public void Initialize()
    {
        try
        {
            _menu = BuildMenu();

            // 隐藏的顶层消息窗口：style/exStyle 全 0 = 不可见、无边框、不进任务栏。
            // 不调 ShowWindow，它永远不可见，只负责把托盘回调送到 WndProc。
            _sink = new HwndSource(0, 0, 0, 0, 0, "FbTraySink", IntPtr.Zero);
            _hook = WndProc;
            _sink.AddHook(_hook);

            _taskbarCreatedMessage = NativeMethods.RegisterWindowMessageW("TaskbarCreated");

            _hicon = CreateHIcon(BuildIconBytes());
            if (_hicon == IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    "CreateIconFromResourceEx 返回 NULL，err=" + Marshal.GetLastWin32Error());
            }

            AddIcon();
            Log.Info("event=tray-ready");
        }
        catch (Exception ex)
        {
            // 托盘图标失败不该带走整个 UI：记录后继续，用户仍可用主窗口。
            ReleaseIcon();
            Log.Error($"event=tray-init-failed {Log.Flatten(ex)}");
        }
    }

    /// <summary>托盘图标是否已成功创建并加进通知区。开机自启时用来决定「能不能安全地隐藏主窗口」。</summary>
    public bool IsReady => _added && _hicon != IntPtr.Zero;

    public void ShowMinimizeHint()
    {
        if (_hintShown || !IsReady)
        {
            return;
        }

        _hintShown = true;
        ShowBalloon(
            "前台增效器仍在运行",
            "窗口已最小化到托盘。要真正退出（并把所有改动恢复）请右键托盘图标 → 退出并恢复。",
            4000);
    }

    /// <summary>
    /// 开机自启驻留托盘时提示一次。没有这条提示，用户看到的是「开机后什么都没发生」，
    /// 而 Windows 11 又把新图标默认折叠进溢出区，很容易误判成没启动。
    /// </summary>
    public void ShowAutoStartHint()
    {
        if (_hintShown || !IsReady)
        {
            return;
        }

        _hintShown = true;
        ShowBalloon(
            "前台增效器已在后台运行",
            "这是开机自启。图标在任务栏右下角；如果没看到，点一下 ^ 展开溢出区，"
            + "把图标拖到任务栏就会一直显示。右键图标 → 退出并恢复。",
            6000);
    }

    // -----------------------------------------------------------------
    // 菜单
    // -----------------------------------------------------------------

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu { Placement = PlacementMode.MousePoint };

        _toggleOn = Item("开启（压制后台优先级）", () => _viewModel.ToggleFromTray(true));
        _toggleOff = Item("关闭并恢复全部", () => _ = _viewModel.RestoreAllAsync("tray-disabled"));
        _pause = Item("暂停 30 分钟", _viewModel.PauseFromTray);
        _resume = Item("立即恢复运行", () => _viewModel.ToggleFromTray(true));

        var openShell = Item("显示主窗口", ShowShell);
        var openLogs = Item("打开日志目录", () => ShellServices.OpenFolder(ShellServices.LogDirectory));
        var openSnapshots = Item("打开快照目录", () => ShellServices.OpenFolder(ShellServices.SessionsDirectory));

        var exit = Item("退出并恢复", () =>
        {
            if (Application.Current is App app)
            {
                _ = app.ExitAndRestoreAsync();
            }
        });
        exit.FontWeight = FontWeights.Bold;

        // 顺序与原来的 WinForms ContextMenuStrip 完全一致。
        menu.Items.Add(openShell);
        menu.Items.Add(new Separator());
        menu.Items.Add(_toggleOn);
        menu.Items.Add(_toggleOff);
        menu.Items.Add(new Separator());
        menu.Items.Add(_pause);
        menu.Items.Add(_resume);
        menu.Items.Add(new Separator());
        menu.Items.Add(openLogs);
        menu.Items.Add(openSnapshots);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);

        // 原来的 menu.Opening 在这里对应 ContextMenu.Opened：每次弹出前刷新可用状态。
        menu.Opened += (_, _) => UpdateMenuState();

        menu.Closed += (_, _) =>
        {
            // 菜单收起后补投一条 WM_NULL：不补的话前台状态残留，下次点托盘要连点两次
            // 菜单才会响应（Win32 弹出菜单的经典 workaround，WinForms 内部也这么做）。
            if (_sink is not null)
            {
                NativeMethods.PostMessageW(_sink.Handle, NativeMethods.WM_NULL, IntPtr.Zero, IntPtr.Zero);
            }
        };

        return menu;
    }

    private static MenuItem Item(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void UpdateMenuState()
    {
        var running = _viewModel.IsEngineOn;

        if (_toggleOn is not null)
        {
            _toggleOn.IsEnabled = !running;
        }

        if (_toggleOff is not null)
        {
            _toggleOff.IsEnabled = running;
        }

        if (_pause is not null)
        {
            _pause.IsEnabled = running;
        }

        if (_resume is not null)
        {
            _resume.IsEnabled = _viewModel.IsPaused;
        }
    }

    private void ShowMenu()
    {
        if (_menu is null || _sink is null)
        {
            return;
        }

        UpdateMenuState();

        // 不抢前台的话菜单点别处不会关闭。失败也无所谓，只是少一个自动关闭的便利。
        NativeMethods.SetForegroundWindow(_sink.Handle);
        _menu.Placement = PlacementMode.MousePoint;
        _menu.IsOpen = true;
    }

    private void ShowShell()
    {
        if (!_window.IsVisible)
        {
            _window.Show();
        }

        if (_window.WindowState == WindowState.Minimized)
        {
            _window.WindowState = WindowState.Normal;
        }

        ForegroundForcer.Force(_window);
    }

    private static void OnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            return;
        }

        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    // -----------------------------------------------------------------
    // 消息窗口
    // -----------------------------------------------------------------

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // explorer.exe 重启会把通知区整体重建，已注册的图标全部丢失。shell 通过广播
        // "TaskbarCreated" 通知我们重新 NIM_ADD —— 不处理的话图标会永久消失。
        if (_taskbarCreatedMessage != 0 && (uint)msg == _taskbarCreatedMessage)
        {
            _added = false;
            AddIcon();
            handled = true;
            return IntPtr.Zero;
        }

        if (msg != TrayCallbackMessage)
        {
            return IntPtr.Zero;
        }

        // legacy 回调：lParam 低位是鼠标消息，wParam 是图标 uID。
        var mouse = (int)(lParam.ToInt64() & 0xFFFF);
        switch (mouse)
        {
            case NativeMethods.WM_LBUTTONDBLCLK:
                OnUi(ShowShell);
                handled = true;
                break;

            case NativeMethods.WM_RBUTTONUP:
            case NativeMethods.WM_CONTEXTMENU:
                OnUi(ShowMenu);
                handled = true;
                break;

            case NativeMethods.WM_LBUTTONUP:
                // 单击不做任何事（与原来的 NotifyIcon 行为一致：只有双击才开窗口）。
                handled = true;
                break;
        }

        return IntPtr.Zero;
    }

    // -----------------------------------------------------------------
    // Shell_NotifyIcon
    // -----------------------------------------------------------------

    /// <summary>NIM_ADD：把图标加进通知区。</summary>
    private bool AddIcon()
    {
        if (_sink is null || _hicon == IntPtr.Zero)
        {
            return false;
        }

        var data = NativeMethods.NOTIFYICONDATAW.Create();
        data.hWnd = _sink.Handle;
        data.uID = TrayIconId;
        data.uFlags = NativeMethods.NIF_MESSAGE | NativeMethods.NIF_ICON | NativeMethods.NIF_TIP;
        data.uCallbackMessage = (uint)TrayCallbackMessage;
        data.hIcon = _hicon;
        data.szTip = "前台增效器";

        _added = NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_ADD, ref data);
        if (!_added)
        {
            Log.Error($"event=tray-add-failed err={Marshal.GetLastWin32Error()}");
        }

        return _added;
    }

    /// <summary>NIM_MODIFY + NIF_INFO：弹一条气泡提示。</summary>
    private void ShowBalloon(string title, string text, uint timeoutMs)
    {
        if (_sink is null)
        {
            return;
        }

        var data = NativeMethods.NOTIFYICONDATAW.Create();
        data.hWnd = _sink.Handle;
        data.uID = TrayIconId;
        data.uFlags = NativeMethods.NIF_INFO;
        data.szInfoTitle = title;
        data.szInfo = text;
        data.dwInfoFlags = NativeMethods.NIIF_INFO;
        data.uTimeout = timeoutMs;

        if (!NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_MODIFY, ref data))
        {
            // 通知被系统静音/专注助手拦掉也会返回 FALSE，不算致命：记一笔继续。
            Log.Error($"event=tray-balloon-failed err={Marshal.GetLastWin32Error()}");
        }
    }

    // -----------------------------------------------------------------
    // 图标
    // -----------------------------------------------------------------

    /// <summary>
    /// 用 WPF 画一枚 32×32 的图标（蓝底圆角方块 + 白色上行箭头，"把前台往上抬"），
    /// 编码成内存里的 ICO 字节。
    /// </summary>
    private static byte[] BuildIconBytes()
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var background = new SolidColorBrush(System.Windows.Media.Color.FromRgb(0x4C, 0x8D, 0xFF));
            dc.DrawRoundedRectangle(background, null, new Rect(0, 0, 32, 32), 7, 7);

            var pen = new Pen(System.Windows.Media.Brushes.White, 3.2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round,
            };

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(new Point(16, 24), false, false);
                ctx.LineTo(new Point(16, 9), true, true);
                ctx.BeginFigure(new Point(9.5, 15.5), false, false);
                ctx.LineTo(new Point(16, 9), true, true);
                ctx.LineTo(new Point(22.5, 15.5), true, true);
            }

            geometry.Freeze();
            dc.DrawGeometry(null, pen, geometry);
        }

        var bitmap = new RenderTargetBitmap(32, 32, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var png = new MemoryStream();
        encoder.Save(png);
        var pngBytes = png.ToArray();

        // Vista 之后的 ICO 允许直接内嵌 PNG，所以手工套一层 ICONDIR + ICONDIRENTRY。
        // （以前这层是给 System.Drawing.Icon 用的；现在给 CreateIconFromResourceEx 用，
        //   两步都要先有 ICO 目录才能定位到图像数据。）
        using var ico = new MemoryStream();
        using (var writer = new BinaryWriter(ico, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write((ushort)0);       // reserved
            writer.Write((ushort)1);       // type: 1 = icon
            writer.Write((ushort)1);       // image count
            writer.Write((byte)32);        // width
            writer.Write((byte)32);        // height
            writer.Write((byte)0);         // palette size
            writer.Write((byte)0);         // reserved
            writer.Write((ushort)1);       // color planes
            writer.Write((ushort)32);      // bits per pixel
            writer.Write(pngBytes.Length); // bytes in resource
            writer.Write(22);              // image offset (6 + 16)
            writer.Write(pngBytes);
        }

        return ico.ToArray();
    }

    /// <summary>
    /// ICO 字节 → HICON。两步法是文档给的做法：<c>LookupIconIdFromDirectoryEx</c> 在
    /// ICO 目录里挑一帧、返回它在 blob 里的**字节偏移**，再把从该偏移开始的数据当
    /// RT_ICON 图像交给 <c>CreateIconFromResourceEx</c>。
    /// 返回的 HICON 归调用方所有，必须 DestroyIcon（由 <see cref="ReleaseIcon"/> 负责）。
    /// </summary>
    private static IntPtr CreateHIcon(byte[] ico)
    {
        var offset = NativeMethods.LookupIconIdFromDirectoryEx(ico, true, 32, 32, 0);
        if (offset < 0 || offset >= ico.Length)
        {
            return IntPtr.Zero;
        }

        var image = new byte[ico.Length - offset];
        Buffer.BlockCopy(ico, offset, image, 0, image.Length);

        return NativeMethods.CreateIconFromResourceEx(
            image, (uint)image.Length, true, IconResourceVersion, 32, 32, 0);
    }

    private void ReleaseIcon()
    {
        if (_hicon == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.DestroyIcon(_hicon);
        _hicon = IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_menu is not null)
        {
            _menu.IsOpen = false;
            _menu = null;
        }

        if (_sink is not null)
        {
            if (_added)
            {
                var data = NativeMethods.NOTIFYICONDATAW.Create();
                data.hWnd = _sink.Handle;
                data.uID = TrayIconId;
                NativeMethods.Shell_NotifyIconW(NativeMethods.NIM_DELETE, ref data);
                _added = false;
            }

            if (_hook is not null)
            {
                _sink.RemoveHook(_hook);
                _hook = null;
            }

            _sink.Dispose();
            _sink = null;
        }

        ReleaseIcon();
    }
}
