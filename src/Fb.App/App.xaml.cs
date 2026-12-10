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

        _singleInstance = new Mutex(initiallyOwned: true, @"Local\ForegroundBooster.Ui", out var isFirst);
        if (!isFirst)
        {
            // 开机自启时可能有两条启动通道同时拉起来（Run 项 + 启动文件夹），
            // 第二条静默退出，绝不在用户刚登录时弹框。
            if (!isAutoStart)
            {
                MessageBox.Show("前台增效器已经在运行（看系统托盘图标）。\n\n这次启动不再打开第二个窗口。",
                    "前台增效器", MessageBoxButton.OK, MessageBoxImage.Information);
            }

            Shutdown();
            return;
        }

        Settings = new UiSettingsStore();
        Settings.Reload();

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

        // 便携自愈：程序被拷到别的目录、或换台电脑拷过来之后，旧的启动项还指着老路径，
        // 开机就会启动失败。这里只在「自启已开启且记录的路径与当前 exe 不符」时重写三条通道，
        // 绝不会凭空创建启动项（自启默认仍是关的）。
        ShellServices.RepairAutoStartIfNeeded(Settings.Current.AutoStartRunAsAdmin);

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
            var summary = await ViewModel.ExitAndRestoreAsync();
            if (summary is null)
            {
                MessageBox.Show("没有记录到需要恢复的改动。程序将退出。", "前台增效器",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (summary.HasResidual)
            {
                var lines = summary.Rows
                    .Where(r => r.Status.StartsWith("跳过", StringComparison.Ordinal))
                    .Select(r => "· " + r.Name + " (" + r.Pid + ") " + r.Field + "：" + r.Status)
                    .Take(12)
                    .ToArray();
                var text = "有 " + (summary.Residual + summary.Failed) + " 项没能自动恢复：\n\n"
                           + string.Join("\n", lines)
                           + "\n\n原因见主窗表格与日志。仍然退出吗？";
                if (!ShellServices.AskYesNo(text, "退出前发现未恢复项"))
                {
                    ViewModel.PostStatus("已取消退出：请在主窗检查未恢复项后再决定。");
                    return;
                }
            }
            else
            {
                MessageBox.Show("恢复完成：" + summary.Summary + "\n\n程序将退出。", "前台增效器",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }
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
        _singleInstance?.Dispose();
        base.OnExit(e);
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
