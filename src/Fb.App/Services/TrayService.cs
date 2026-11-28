using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Fb.App.ViewModels;
using Fb.Core;
using WinForms = System.Windows.Forms;

namespace Fb.App.Services;

/// <summary>
/// 托盘图标 + 右键菜单。图标用 WPF 几何现场画出来（不引任何图标库），
/// 关闭窗口只是隐藏到托盘，只有菜单里的"退出并恢复"才走真正的退出。
/// </summary>
public sealed class TrayService : IDisposable
{
    private readonly MainViewModel _viewModel;
    private readonly Window _window;

    private WinForms.NotifyIcon? _icon;
    private bool _hintShown;

    public TrayService(MainViewModel viewModel, Window window)
    {
        _viewModel = viewModel;
        _window = window;
    }

    public void Initialize()
    {
        var menu = new WinForms.ContextMenuStrip { ShowImageMargin = false };

        var toggleOn = new WinForms.ToolStripMenuItem("开启（压制后台优先级）");
        toggleOn.Click += (_, _) => OnUi(() => _viewModel.ToggleFromTray(true));

        var toggleOff = new WinForms.ToolStripMenuItem("关闭并恢复全部");
        toggleOff.Click += (_, _) => OnUi(() => _ = _viewModel.RestoreAllAsync("tray-disabled"));

        var pause = new WinForms.ToolStripMenuItem("暂停 30 分钟");
        pause.Click += (_, _) => OnUi(() => _viewModel.PauseFromTray());

        var resume = new WinForms.ToolStripMenuItem("立即恢复运行");
        resume.Click += (_, _) => OnUi(() => _viewModel.ToggleFromTray(true));

        var openShell = new WinForms.ToolStripMenuItem("显示主窗口");
        openShell.Click += (_, _) => OnUi(ShowShell);

        var openLogs = new WinForms.ToolStripMenuItem("打开日志目录");
        openLogs.Click += (_, _) => OnUi(() => ShellServices.OpenFolder(ShellServices.LogDirectory));

        var openSnapshots = new WinForms.ToolStripMenuItem("打开快照目录");
        openSnapshots.Click += (_, _) => OnUi(() => ShellServices.OpenFolder(ShellServices.SessionsDirectory));

        var exit = new WinForms.ToolStripMenuItem("退出并恢复");
        exit.Font = new System.Drawing.Font(exit.Font, System.Drawing.FontStyle.Bold);
        exit.Click += (_, _) => OnUi(() =>
        {
            if (Application.Current is App app)
            {
                _ = app.ExitAndRestoreAsync();
            }
        });

        menu.Items.AddRange(new WinForms.ToolStripItem[]
        {
            openShell,
            new WinForms.ToolStripSeparator(),
            toggleOn,
            toggleOff,
            new WinForms.ToolStripSeparator(),
            pause,
            resume,
            new WinForms.ToolStripSeparator(),
            openLogs,
            openSnapshots,
            new WinForms.ToolStripSeparator(),
            exit,
        });

        menu.Opening += (_, _) =>
        {
            var running = _viewModel.IsEngineOn;
            toggleOn.Enabled = !running;
            toggleOff.Enabled = running;
            pause.Enabled = running;
            resume.Enabled = _viewModel.IsPaused;
        };

        try
        {
            _icon = new WinForms.NotifyIcon
            {
                Icon = BuildIcon(),
                Text = "前台增效器",
                Visible = true,
                ContextMenuStrip = menu,
            };
            _icon.DoubleClick += (_, _) => OnUi(ShowShell);
            Log.Info("event=tray-ready");
        }
        catch (Exception ex)
        {
            // 托盘图标失败不该带走整个 UI：记录后继续，用户仍可用主窗口。
            _icon?.Dispose();
            _icon = null;
            Log.Error($"event=tray-init-failed {Log.Flatten(ex)}");
        }
    }

    /// <summary>托盘图标是否已成功创建。开机自启时用来决定「能不能安全地隐藏主窗口」。</summary>
    public bool IsReady => _icon is not null;

    public void ShowMinimizeHint()
    {
        if (_hintShown || _icon is null)
        {
            return;
        }

        _hintShown = true;
        _icon.BalloonTipTitle = "前台增效器仍在运行";
        _icon.BalloonTipText = "窗口已最小化到托盘。要真正退出（并把所有改动恢复）请右键托盘图标 → 退出并恢复。";
        _icon.ShowBalloonTip(4000);
    }

    /// <summary>
    /// 开机自启驻留托盘时提示一次。没有这条提示，用户看到的是「开机后什么都没发生」，
    /// 而 Windows 11 又把新图标默认折叠进溢出区，很容易误判成没启动。
    /// </summary>
    public void ShowAutoStartHint()
    {
        if (_hintShown || _icon is null)
        {
            return;
        }

        _hintShown = true;
        _icon.BalloonTipTitle = "前台增效器已在后台运行";
        _icon.BalloonTipText = "这是开机自启。图标在任务栏右下角；如果没看到，点一下 ^ 展开溢出区，"
            + "把图标拖到任务栏就会一直显示。右键图标 → 退出并恢复。";
        _icon.ShowBalloonTip(6000);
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

        _window.Activate();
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

    /// <summary>用 WPF 画一枚 32×32 的图标：蓝底圆角方块 + 白色上行箭头（"把前台往上抬"）。</summary>
    private static System.Drawing.Icon BuildIcon()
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

        // .NET 的 Icon(Stream) 只接受 ICO 容器（PNG 直接传会抛
        // "Argument 'picture' must be a picture that can be used as a Icon"）。
        // Vista 之后的 ICO 允许内嵌 PNG，所以手工套一层 ICONDIR + ICONDIRENTRY。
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

        ico.Position = 0;
        return new System.Drawing.Icon(ico);
    }

    public void Dispose()
    {
        if (_icon is null)
        {
            return;
        }

        _icon.Visible = false;
        _icon.Dispose();
        _icon = null;
    }
}
