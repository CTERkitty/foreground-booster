using System.IO;
using System.Threading;
using System.Windows;
using Fb.App.Engine;
using Fb.App.Services;
using Fb.App.ViewModels;
using Fb.Core;
using Fb.Core.Theming;

namespace Fb.App;

public partial class App : Application
{
    private Mutex? _singleInstance;

    /// <summary>
    /// 唤醒通道（2026-12-23 修复「窗口一直打不开」）：用户点关闭只是 <c>Hide()</c> 进托盘，
    /// 进程还活着；之后再双击快捷方式，新进程命中单实例互斥后不能再只是弹框退出——
    /// 否则被隐藏的窗口永远出不来，用户只能整个退出程序再重开。现在第二次启动 <c>Set()</c>
    /// 这条命名事件，运行实例的后台监听线程（<see cref="WakeUiLoop"/>）收到后把主窗口唤回前台。
    /// 事件在互斥判定**之前**打开或创建（<see cref="EventWaitHandle.TryOpenExisting"/> 失败才新建），
    /// 不存在「首实例还没来得及建事件」的竞态；两条进程拿到的是同一个内核事件。
    /// </summary>
    private const string WakeUiEventName = @"Local\ForegroundBooster.WakeUi";

    private EventWaitHandle? _wakeUi;

    private Thread? _wakeUiThread;

    public static new App Current => (App)Application.Current;

    public UiSettingsStore Settings { get; private set; } = null!;

    public EngineHost Engine { get; private set; } = null!;

    public MainViewModel ViewModel { get; private set; } = null!;

    public TrayService? Tray { get; private set; }

    public HotKeyService? HotKey { get; private set; }

    /// <summary>T8 主题服务：读系统主题、跟随运行时变化、换掉色板字典。</summary>
    public ThemeService? Theme { get; private set; }

    public MainWindow? Shell { get; private set; }

    /// <summary>只有"退出并恢复"这条路会把它置 true；窗口关闭按钮永远只是最小化到托盘。</summary>
    public bool RealExit { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // 开机自启时由启动项带 --autostart 进来：只驻留托盘、不弹窗口，
        // 并在启动稳定后按上次记忆恢复引擎（见 AutoResumeAsync）。
        var isAutoStart = false;
        foreach (var arg in e.Args)
        {
            if (string.Equals(arg, "--autostart", StringComparison.OrdinalIgnoreCase))
            {
                isAutoStart = true;
                break;
            }
        }

        // 事件先于互斥体创建：「事件是否存在」被用来判断占着单实例锁的实例是不是
        // 认识唤醒通道的本版本。先建事件再抢锁，两个本版本进程同时冷启动也不会误判。
        var wakeEventExisted = EventWaitHandle.TryOpenExisting(WakeUiEventName, out var existingWake);
        _wakeUi = wakeEventExisted
            ? existingWake
            : new EventWaitHandle(false, EventResetMode.AutoReset, WakeUiEventName);

        _singleInstance = new Mutex(initiallyOwned: true, @"Local\ForegroundBooster.Ui", out var isFirst);

        if (!isFirst)
        {
            // 开机自启时可能有两条启动通道同时拉起来（Run 项 + 启动文件夹），
            // 第二条静默退出，绝不在用户刚登录时弹框、也不弹窗口（本就要驻留托盘）。
            if (!isAutoStart)
            {
                if (wakeEventExisted)
                {
                    // 手动二次启动：通知运行实例把主窗口唤到前台（窗口 popping up 本身就是反馈，
                    // 不再弹「已经在运行」的框）。运行实例若正在退出、来不及响应，用户再点一次
                    // 即可——那时互斥已释放，会走正常首启路径。
                    _wakeUi!.Set();
                }
                else
                {
                    // 没有唤醒事件：占着单实例锁的是**旧版本**实例（例如以前部署留下的备份 exe，
                    // 它不认识唤醒通道）。此时静默退出＝用户双击图标毫无反应，必须明确告诉用户
                    // 是谁在挡路、怎么让路，不能再假装无事发生。
                    MessageBox.Show(
                        "检测到旧版本的前台增效器仍在运行。\n\n"
                        + "请右键任务栏通知区域里的前台增效器图标 →「退出并恢复」，然后再打开本程序。",
                        "前台增效器", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }

            Shutdown();
            return;
        }

        Settings = new UiSettingsStore();
        Settings.Reload();

        // 一次性迁移（v1.2.37 起）：旧 config 没有 autoStartEnabled 键 → 用三处通道反推意图并落盘。
        // 之后设置页开关回显与启动自愈都以这个持久化意图为准；通道被清空也能自愈重建。
        if (!Settings.Current.AutoStartEnabledKeyPresent)
        {
            Settings.Update(s => s with { AutoStartEnabled = ShellServices.IsAutoStartEnabled() });
        }

        // T8：主题要在建窗口**之前**应用好，否则第一帧会先画成 App.xaml 里静态合并的深色，
        // 再被换成浅色（浅色档位下会看到一次明显的黑闪）。
        // 这里传的是"当前档位"的取值委托而不是快照：设置页改了档位之后，同一个服务
        // 再调 Apply() 就会读到新值，不需要重建服务。
        Theme = new ThemeService(this, () => ThemeResolver.ParseMode(Settings.Current.ThemeMode));
        Theme.Apply();
        Theme.StartWatching();

        var level = LogLevels.TryParse(Settings.Current.LogLevel, out var parsed) ? parsed : LogLevel.Warn;
        Log.Initialize(level);
        Log.InstallCrashHandlers();
        Log.Info("event=app-start version=" + AppInfo.Version + " elevated=" + ShellServices.IsElevated
                 + " fbElevated=" + (Environment.GetEnvironmentVariable("FB_ELEVATED") ?? "-")
                 + " logLevel=" + level
                 + " launch=" + (isAutoStart ? "autostart" : "manual"));
        if (isAutoStart)
        {
            // 开机自启是**正常路径**，不是异常，所以这里用 Info 而不是历史遗留的 Warn。
            // （远程机器 v1.2.17/v1.2.21 的证据链里，这条 Warn 让「用户把日志级别设成 Error
            // 就什么都看不到」与「语义上把正常行为报成告警」两件事同时成立，是该修的根因。）
            // 需要取证的用户把 logLevel 调到 Info 即可看到这条「自启铁证」；
            // 即使停留在 Error，自启相关的**真实**问题现在会走设置页的可见警告条
            // （见 SettingsViewModel.AutoStartWarning），不必再去翻日志。
            Log.WriteNow(LogLevel.Info, "event=app-launch launch=autostart version=" + AppInfo.Version);
        }

        // 作用域只解析一次：EngineHost 与 MainViewModel 必须拿到同一个集合，
        // 否则「立即清理」在引擎未开启时会绕过作用域去修剪真实进程。
        var pidScope = ParsePidScope();
        Engine = new EngineHost(Settings, pidScope);
        ViewModel = new MainViewModel(Engine, Settings, pidScope);
        Engine.SyncWhitelist(Settings.Current.UserWhitelist);

        Shell = new Fb.App.MainWindow { DataContext = ViewModel };
        MainWindow = Shell;
        Shell.Show();

        // 唤醒监听线程：等第二次启动的 Set（见 WakeUiEventName 注释）。
        // 后台线程——进程退出时随进程回收，不会拖住 ExitAndRestoreAsync。
        _wakeUiThread = new Thread(WakeUiLoop) { IsBackground = true, Name = "wake-ui" };
        _wakeUiThread.Start();

        // 先把托盘建起来，再决定要不要隐藏窗口。反过来做过一版，结果托盘初始化失败时
        // 用户既看不到窗口也看不到图标 —— 开机自启就变成「完全没反应」。
        Tray = new TrayService(ViewModel, Shell);
        Tray.Initialize();

        if (isAutoStart)
        {
            if (Tray.IsReady)
            {
                // 开机自启：不弹窗，只留托盘（托盘单击可再打开主窗）。
                Shell.Hide();
                Tray.ShowAutoStartHint();
            }
            else
            {
                // 托盘没建起来就绝不隐藏窗口，否则用户没有任何入口。
                Log.WriteNow(LogLevel.Warn, "event=autostart-keep-window reason=tray-not-ready");
            }
        }

        HotKey = new HotKeyService();
        var hotKeyOk = HotKey.TryRegister(Shell, out var hotKeyMessage);
        ViewModel.SetHotKeyStatus(hotKeyMessage, hotKeyOk);
        HotKey.Pressed += (_, _) =>
        {
            Log.Info("event=hotkey-pressed gesture=" + HotKey.GestureText);
            _ = ViewModel.RestoreAllAsync("emergency-hotkey");
        };

        // 便携自愈：按持久化的用户意图（autoStartEnabled + 管理员档）校验三处通道——
        // 换目录后旧启动项指着老路径、或通道被整体清空（重装/升级/外部清理），都在这里重建；
        // 意图关且通道空时不动（自启默认仍然是关的，绝不凭空创建）。
        ShellServices.RepairAutoStartIfNeeded(Settings.Current.AutoStartRunAsAdmin, Settings.Current.AutoStartEnabled);

        // 自愈跑完推一次失效通知：LastRepairFailure 是 VM 构造之后才写的，
        // WPF 不会自己重读绑定——不推这一次，设置页的「自愈失败」警告条会停在空值。
        ViewModel.Settings.InvalidateAutoStartDiagnostics();

        _ = RecoverStaleAsync();
        _ = AutoResumeAsync(isAutoStart);

        // 启动完成的落款：把「此刻引擎是关的、上次记忆要不要开」写进日志。
        // 之后日志里任何一条 engine-start 都能和这行对照，反推是谁打开的。
        Log.Info("event=startup-done engine=" + (Engine.IsRunning ? "running" : "stopped")
                 + " rememberedEnabled=" + Settings.Current.EngineEnabled.ToString().ToLowerInvariant()
                 + " rememberedTier=" + Settings.Current.EngineTier);
    }

    /// <summary>
    /// 「记忆运行总开关」：上次退出时引擎是开着的，这次启动就按上次的档位自动开回来。
    /// 开机自启时多等一会儿（12 秒），避开登录瞬间的开机争抢；手动打开时 3 秒即可。
    /// 走 <see cref="MainViewModel.ResumeFromMemoryAsync"/>，trigger 记为 <c>auto-resume:lastrun</c>，
    /// 与用户手点的 <c>user-click:main</c> 在日志与会话首行里可区分。
    /// </summary>
    private async Task AutoResumeAsync(bool isAutoStart)
    {
        if (!Settings.Current.EngineEnabled)
        {
            Log.Info("event=auto-resume skipped reason=last-run-was-off");
            return;
        }

        var delaySec = isAutoStart ? 12 : 3;
        Log.Info("event=auto-resume scheduled delaySec=" + delaySec + " tier=" + Settings.Current.EngineTier);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(delaySec));
            if (Engine.IsRunning)
            {
                return;
            }

            var ok = await ViewModel.ResumeFromMemoryAsync();
            Log.WriteNow(ok ? LogLevel.Info : LogLevel.Warn, "event=auto-resume result=" + (ok ? "on" : "failed"));
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Warn, "event=auto-resume-failed ex=\"" + Log.Flatten(ex) + "\"");
        }
    }

    private async Task RecoverStaleAsync()
    {
        try
        {
            var summary = await Engine.RecoverStaleSessionsAsync();
            if (summary is null)
            {
                ViewModel.PostStatus("没有发现上次残留的会话：本次启动不做自动恢复。");
            }
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Warn, "event=startup-recovery-failed ex=\"" + Log.Flatten(ex) + "\"");
            ViewModel.PostStatus("启动恢复检查失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 唯一真正的退出路径：先恢复（并把结果摆给用户看），再关窗口、停日志、退出进程。
    /// </summary>
    public async Task ExitAndRestoreAsync()
    {
        try
        {
            // 退出提示框按用户要求（2026-12-23）全部去掉：原来三种提醒——
            // 「没有记录到需要恢复的改动」/「发现未恢复项，仍然退出吗？」/「恢复完成」——
            // 用户反馈没什么用：恢复结果在主窗表格与日志里都查得到，点退出就该安静地退。
            // 恢复失败（下面 catch）仍弹错误框，那种情况需要用户看一眼。
            await ViewModel.ExitAndRestoreAsync();
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=exit-restore-failed ex=\"" + Log.Flatten(ex) + "\"");
            MessageBox.Show("退出前恢复失败：" + ex.Message + "\n\n为安全起见程序仍未退出，请检查后再试。",
                "前台增效器", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        RealExit = true;
        Log.Info("event=app-exit reason=user-exit-and-restore");
        try
        {
            HotKey?.Dispose();
        }
        catch (Exception)
        {
            // 退出路径不抛。
        }

        try
        {
            Tray?.Dispose();
        }
        catch (Exception)
        {
            // 同上。
        }

        try
        {
            // 退订 SystemEvents：它内部会对系统事件线程保持一条引用，不摘掉的话
            // 进程退出阶段可能收到一次回调、撞上正在拆的 Dispatcher。
            Theme?.Dispose();
        }
        catch (Exception)
        {
            // 退出路径不抛。
        }

        Engine.Dispose();
        Log.Shutdown(TimeSpan.FromMilliseconds(800));
        Shell?.Close();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Info("event=app-exited code=" + e.ApplicationExitCode);
        Log.Shutdown(TimeSpan.FromMilliseconds(500));
        _wakeUi?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    /// <summary>
    /// 唤醒监听线程主循环：每当第二次启动 <c>Set()</c> 事件，就把主窗口唤回前台，
    /// 与托盘菜单「显示主窗口」（TrayService.ShowShell）同一套动作。
    /// 事件被 Dispose 时 <c>WaitOne</c> 抛 <see cref="ObjectDisposedException"/>——
    /// 只发生在退出阶段，后台线程直接退出即可。
    /// </summary>
    private void WakeUiLoop()
    {
        try
        {
            while (true)
            {
                _wakeUi!.WaitOne();
                Dispatcher.BeginInvoke(ShowUiFromWake);
            }
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private void ShowUiFromWake()
    {
        // 退出恢复已经开跑（RealExit=true）：窗口马上要关，别再把它弹回来闪一下。
        if (RealExit)
        {
            return;
        }

        var win = Shell;
        if (win is null)
        {
            return;
        }

        if (!win.IsVisible)
        {
            win.Show();
        }

        if (win.WindowState == WindowState.Minimized)
        {
            win.WindowState = WindowState.Normal;
        }

        ForegroundForcer.Force(win);
        Log.Info("event=wake-ui-shown");
    }

    /// <summary>验收辅助：FB_UI_ONLY_PIDS=123,456 时只对这几个进程动手（默认空=按策略全量）。</summary>
    private static IReadOnlySet<int>? ParsePidScope()
    {
        var raw = Environment.GetEnvironmentVariable("FB_UI_ONLY_PIDS");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        var set = new HashSet<int>();
        foreach (var part in raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (int.TryParse(part, out var pid) && pid > 0)
            {
                set.Add(pid);
            }
        }

        // 安全兜底：变量被设置了却解析不出任何 pid 时，返回一个不可能存在的 pid，
        // 而不是 null。null 的语义是"全量"，曾经因为自动化脚本传了空值，
        // 手动清理直接修剪了真实进程的工作集。宁可什么都不做，也不要误伤。
        return set.Count == 0 ? new HashSet<int> { -1 } : set;
    }
}
