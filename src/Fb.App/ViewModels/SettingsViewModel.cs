using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Fb.App.Engine;
using Fb.App.Services;
using Fb.Core;
using Fb.Core.Mvvm;
using Fb.Core.Theming;

namespace Fb.App.ViewModels;

/// <summary>
/// 设置页。所有会影响系统的开关默认关闭，且只有用户显式点击才写。
/// 用户白名单在 UI 侧过滤（Core 的 PolicyClassifier 只有硬编码三层，没有用户层入口）。
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly EngineHost _engine;
    private readonly UiSettingsStore _settings;

    private string _newWhitelistEntry = string.Empty;
    private string? _selectedWhitelistEntry;
    private string _whitelistStatus = string.Empty;

    private bool _autoStartEnabled;
    private bool _scheduledTaskEnabled;
    private string _scheduleStatus = string.Empty;
    private string _logLevelName = nameof(Fb.Core.LogLevel.Warn);
    private string _logStatus = string.Empty;
    private string _elevationStatus = string.Empty;
    private bool _autoStartRunAsAdmin;
    private string _autoStartStatus = string.Empty;
    private bool _autoSkipJitter;
    private string _resetDefaultsStatus = string.Empty;
    private ThemeMode _themeMode;
    private string _themeStatus = string.Empty;

    public SettingsViewModel(EngineHost engine, UiSettingsStore settings)
    {
        _engine = engine;
        _settings = settings;

        Whitelist = new ObservableCollection<string>(settings.Current.UserWhitelist);
        AddWhitelistCommand = new RelayCommand(AddWhitelist, () => !string.IsNullOrWhiteSpace(NewWhitelistEntry));
        RemoveWhitelistCommand = new RelayCommand(RemoveWhitelist, () => SelectedWhitelistEntry is not null);
        RestartElevatedCommand = new RelayCommand(RestartElevated, () => !ShellServices.IsElevated);
        ToggleScheduledTaskCommand = new RelayCommand(ToggleScheduledTask, () => !_scheduledTaskBusy);
        FlushLogCommand = new RelayCommand(FlushLog);
        OpenConfigCommand = new RelayCommand(() => ShellServices.OpenContainingFile(ShellServices.ConfigFilePath));
        OpenSessionsCommand = new RelayCommand(() => ShellServices.OpenFolder(ShellServices.SessionsDirectory));
        OpenLogsCommand = new RelayCommand(() => ShellServices.OpenFolder(ShellServices.LogDirectory));
        ResetDefaultsCommand = new RelayCommand(ResetDefaults);

        // 开关回显用持久化的用户意图（v1.2.37 起），不再由三处通道反推：
        // 通道被清空时界面仍显示用户开过的状态，启动自愈负责把通道补回来。
        _autoStartEnabled = settings.Current.AutoStartEnabled;
        _autoStartRunAsAdmin = settings.Current.AutoStartRunAsAdmin;
        _autoSkipJitter = settings.Current.AutoSkipJitter;
        _logLevelName = settings.Current.LogLevel;
        _themeMode = ThemeResolver.ParseMode(settings.Current.ThemeMode);

        Layer1Text = DescribeLayer("第 1 层：系统 / 音频 / 合成器（只读）", ProcessClassifier.Layer1SystemAudioCompositor);
        Layer2Text = DescribeLayer("第 2 层：反作弊（只读）", ProcessClassifier.Layer2Anticheat);
        Layer3Text = DescribeLayer("第 3 层：必须共存的常驻程序（只读）", ProcessClassifier.Layer3Coexistence);
    }

    public event EventHandler<IReadOnlyList<string>>? WhitelistChanged;

    public ObservableCollection<string> Whitelist { get; }

    public RelayCommand AddWhitelistCommand { get; }
    public RelayCommand RemoveWhitelistCommand { get; }
    public RelayCommand RestartElevatedCommand { get; }
    public RelayCommand ToggleScheduledTaskCommand { get; }
    public RelayCommand FlushLogCommand { get; }
    public RelayCommand OpenConfigCommand { get; }
    public RelayCommand OpenSessionsCommand { get; }
    public RelayCommand OpenLogsCommand { get; }
    public RelayCommand ResetDefaultsCommand { get; }

    public string NewWhitelistEntry
    {
        get => _newWhitelistEntry;
        set
        {
            if (SetProperty(ref _newWhitelistEntry, value))
            {
                AddWhitelistCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string? SelectedWhitelistEntry
    {
        get => _selectedWhitelistEntry;
        set
        {
            if (SetProperty(ref _selectedWhitelistEntry, value))
            {
                RemoveWhitelistCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string WhitelistStatus
    {
        get => _whitelistStatus;
        private set => SetProperty(ref _whitelistStatus, value);
    }

    public string WhitelistHint =>
        "这里只影响本程序自己的判断。下面三层是硬编码白名单，不可删除、只读展示。";

    public string Layer1Text { get; }
    public string Layer2Text { get; }
    public string Layer3Text { get; }

    /// <summary>
    /// 自动跳过「反复抢前台」的程序。
    /// <para>
    /// 有些常驻程序（互联助手、远程桌面、壁纸、输入法面板…）会每隔几秒把自己顶成前台再退回去。
    /// 每顶一次，引擎就要压制新前台 + 降回旧前台，一次 6 条 FlushFileBuffers 记录。识别方式不写死进程名：
    /// 60 秒内进入前台 ≥5 次、且平均停留不足 6 秒，就判为抖动源并跳过它 5 分钟。有键鼠输入时不判定。
    /// </para>
    /// </summary>
    public bool AutoSkipJitter
    {
        get => _autoSkipJitter;
        set
        {
            if (!SetProperty(ref _autoSkipJitter, value))
            {
                return;
            }

            _settings.Update(s => s with { AutoSkipJitter = value });
            OnPropertyChanged(nameof(JitterHint));
        }
    }

    public string JitterHint => _autoSkipJitter
        ? "已开启：某程序 60 秒内反复抢前台、每次停留不足 6 秒，就跳过它不压制（5 分钟后自动重判）。你有键鼠输入时不判定，不影响自己切窗口。"
        : "已关闭：所有前台切换都照常压制。若空闲占用偏高、日志刷出大量记录，建议打开。";

    // ---------------- 开机自启 ----------------

    public bool AutoStartEnabled
    {
        get => _autoStartEnabled;
        set
        {
            var previous = _autoStartEnabled;
            if (!SetProperty(ref _autoStartEnabled, value))
            {
                return;
            }

            if (ShellServices.TrySetAutoStart(value, out var message, _autoStartRunAsAdmin))
            {
                // 成功：意图落盘，之后即使通道被清空，启动自愈也能按意图重建。
                _settings.Update(s => s with { AutoStartEnabled = value });
                AutoStartStatus = message;
                InvalidateAutoStartDiagnostics();
                return;
            }

            // 失败分两种处理：
            //  a) 管理员档 + 打开：失败原因几乎总是「当前权限建不了最高权限的计划任务」。
            //     意图保留（开关停在开、落盘），用户点「以管理员重新启动」后，下次启动的
            //     自愈会自动补建任务，不需要再回来拨一次开关。
            //  b) 其余：回滚到上一个意图，不让界面显示一个不存在的状态。
            if (value && _autoStartRunAsAdmin)
            {
                _settings.Update(s => s with { AutoStartEnabled = true });
            }
            else
            {
                _autoStartEnabled = previous;
                OnPropertyChanged(nameof(AutoStartEnabled));
            }

            AutoStartStatus = message;
            InvalidateAutoStartDiagnostics();
        }
    }

    /// <summary>
    /// 开机自启是否走「管理员权限」档。切换时按新档位重建通道：
    /// 管理员档只写登录计划任务（最高权限），普通档写三处。
    /// </summary>
    public bool AutoStartRunAsAdmin
    {
        get => _autoStartRunAsAdmin;
        set
        {
            if (!SetProperty(ref _autoStartRunAsAdmin, value))
            {
                return;
            }

            _settings.Update(s => s with { AutoStartRunAsAdmin = value });
            OnPropertyChanged(nameof(AutoStartAdminHint));

            // 自启没开时只记档位，等用户打开开关时才真正重建。
            if (!_autoStartEnabled)
            {
                AutoStartStatus = value
                    ? "已记住「管理员权限自启」档位，打开上面的开关后生效。"
                    : "已记住「普通权限自启」档位，打开上面的开关后生效。";
                InvalidateAutoStartDiagnostics();
                return;
            }

            if (ShellServices.TrySetAutoStart(true, out var message, value))
            {
                AutoStartStatus = message;
                _autoStartEnabled = ShellServices.IsAutoStartEnabled();
                OnPropertyChanged(nameof(AutoStartEnabled));
                InvalidateAutoStartDiagnostics();
                return;
            }

            // 重建失败（多半是当前不是管理员，建不了最高权限的计划任务）：档位退回，
            // 别让界面显示一个没生效的设定。原来的自启状态保持不动。
            _autoStartRunAsAdmin = !value;
            OnPropertyChanged(nameof(AutoStartRunAsAdmin));
            _settings.Update(s => s with { AutoStartRunAsAdmin = _autoStartRunAsAdmin });
            AutoStartStatus = message;
            InvalidateAutoStartDiagnostics();
        }
    }

    /// <summary>自启三通道最近一次操作的结果，显示在「启动与权限」卡里。</summary>
    public string AutoStartStatus
    {
        get => _autoStartStatus;
        private set => SetProperty(ref _autoStartStatus, value);
    }

    public string AutoStartAdminHint =>
        ShellServices.IsElevated
            ? "当前已是管理员：勾选后改用最高权限的登录计划任务自启，登录时静默提权、不弹 UAC。"
            : "当前是普通权限：勾选后要先点下面的「以管理员重新启动」，再回来把这个开关关一次开一次，才能建好最高权限的登录计划任务。";

    public string AutoStartHint =>
        "三处同时写，任一成功即可开机自启：注册表 Run 项、启动文件夹快捷方式、登录计划任务。"
        + "全部只作用于当前用户、不需要管理员；记录的是程序当前所在位置，换目录或换电脑后第一次运行时自动更新。"
        + "默认关闭，绝不自动开启。";

    // ---------------- 计划任务 ----------------

    private bool _scheduledTaskBusy;

    public bool ScheduledTaskEnabled
    {
        get => _scheduledTaskEnabled;
        private set => SetProperty(ref _scheduledTaskEnabled, value);
    }

    public string ScheduleStatus
    {
        get => _scheduleStatus;
        private set => SetProperty(ref _scheduleStatus, value);
    }

    public string ScheduleHint =>
        "崩溃兜底计划任务：勾选后会调用 Fb.Cli schedule install（写系统计划任务），取消则 uninstall。默认关闭。";

    private void ToggleScheduledTask()
    {
        var install = !_scheduledTaskEnabled;
        var prompt = install
            ? "这会注册一个 Windows 计划任务（Fb.Cli schedule install），用于崩溃后兜底恢复。\n\n确定继续吗？"
            : "这会删除之前注册的计划任务（Fb.Cli schedule uninstall）。\n\n确定继续吗？";

        if (!ShellServices.AskYesNo(prompt, "崩溃兜底计划任务"))
        {
            return;
        }

        _scheduledTaskBusy = true;
        ToggleScheduledTaskCommand.RaiseCanExecuteChanged();
        try
        {
            var ok = ShellServices.TryRunSchedule(install ? "install" : "uninstall", out var message);
            if (ok)
            {
                ScheduledTaskEnabled = install;
            }

            ScheduleStatus = message;
        }
        finally
        {
            _scheduledTaskBusy = false;
            ToggleScheduledTaskCommand.RaiseCanExecuteChanged();
        }
    }

    // ---------------- 诊断日志 ----------------

    public IReadOnlyList<string> LogLevelNames { get; } = new[] { "Off", "Error", "Warn", "Info", "Debug", "Trace" };

    public string LogLevelName
    {
        get => _logLevelName;
        set
        {
            if (!SetProperty(ref _logLevelName, value))
            {
                return;
            }

            if (LogLevels.TryParse(value, out var level))
            {
                Log.Level = level;
                _settings.Update(s => s with { LogLevel = value });
                LogStatus = "日志级别已改为 " + value + "（运行期立即生效）。";
            }
            else
            {
                LogStatus = "无法识别的日志级别：" + value;
            }
        }
    }

    public string LogStatus
    {
        get => _logStatus;
        private set => SetProperty(ref _logStatus, value);
    }

    public string LogPathText => Log.CurrentFilePath ?? "(日志文件尚未创建)";

    private void FlushLog()
    {
        // Core 的 LogWriter 没有公开 Flush：这里用 WriteImmediate 写一条标记行（同步 flush 到盘），
        // 再把丢包计数显示出来。报告记「需要 Core 侧扩展 LogWriter.Flush()」。
        try
        {
            Log.WriteNow(LogLevel.Info, "event=manual-flush requested-by=ui dropped=" + Log.DroppedCount);
            OnPropertyChanged(nameof(LogPathText));
            LogStatus = "已同步写入一条标记行（同步刷到盘；附当前丢包计数）。当前级别：" + _logLevelName
                        + "；丢包 " + Log.DroppedCount + " 条。";
        }
        catch (Exception ex)
        {
            LogStatus = "刷出失败：" + ex.Message;
        }
    }

    // ---------------- 提权 ----------------

    public bool IsElevated => ShellServices.IsElevated;

    public string ElevationText => IsElevated ? "当前：管理员" : "当前：普通用户";

    public string ElevationStatus
    {
        get => _elevationStatus;
        private set => SetProperty(ref _elevationStatus, value);
    }

    public string ResetDefaultsStatus
    {
        get => _resetDefaultsStatus;
        private set => SetProperty(ref _resetDefaultsStatus, value);
    }

    /// <summary>
    /// 把「可调」的选项恢复出厂默认。只碰设置项，不动白名单 / 开机自启 / 记忆档位 / 电源方案。
    /// 内存清理那部分走 Core 的 MemoryCleanConfigStore —— 它和 UiSettingsStore 读写同一个 config.json
    /// 的不同段（memClean / ui），各自 Save 不会覆盖对方。
    /// </summary>
    private void ResetDefaults()
    {
        var confirm = MessageBox.Show(
            "把所有可调选项恢复成默认值？\n\n" +
            "· 内存清理：阈值 95%、固定间隔 240 分钟、工作集阈值 300MB、" +
            "空闲判定 60% CPU 且 5 分钟无输入、单次最多 30 个进程，相关开关全部打开\n" +
            "· 诊断日志级别：Info\n\n" +
            "不会改动：你的白名单、开机自启设置、记忆的运行档位、电源方案。",
            "恢复默认选项", MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (confirm != MessageBoxResult.OK)
        {
            ResetDefaultsStatus = "已取消，什么都没改。";
            return;
        }

        try
        {
            _engine.MemoryStore.Save(MemoryCleanOptions.Default, lastRunUtc: null);
            _settings.Update(s => s with
            {
                ThresholdEnabled = true,
                ThresholdPercent = MemoryCleanOptions.DefaultThresholdPercent,
                IntervalEnabled = true,
                IntervalMinutes = MemoryCleanOptions.DefaultIntervalMinutes,
                PurgeLowPriorityStandby = true
            });
            // LogLevelName 的 setter 自己会写盘并切级别，故不在上面的 with 里重复写 LogLevel。
            LogLevelName = nameof(Fb.Core.LogLevel.Info);
            ResetDefaultsStatus = "已恢复默认值（写回 config.json）。正在运行的清理会在下一轮按新参数执行。";
            Log.Info("event=settings-reset-defaults");
        }
        catch (Exception ex)
        {
            ResetDefaultsStatus = "恢复失败：" + ex.Message;
            Log.Warn("event=settings-reset-defaults-failed ex=" + Log.Flatten(ex));
        }
    }

    private void RestartElevated()
    {
        if (ShellServices.TryRestartElevated(out var message))
        {
            ElevationStatus = message;
            MessageBox.Show(message, "以管理员重新启动", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        ElevationStatus = message;
    }

    // ---------------- 工作集修剪 ----------------

    /// <summary>
    /// v1 不可用：Core 的 <see cref="PolicyProfile.WorkingSetTrimEnabled"/> 恒为 false，
    /// 没有开启它的写入路径（而且它不可逆）。这里如实禁用，不摆假开关。
    /// </summary>
    public bool WorkingSetTrimAvailable => PolicyProfile.Standard.WorkingSetTrimEnabled;

    public bool WorkingSetTrimEnabled
    {
        get => false;
        set => OnPropertyChanged();
    }

    public string WorkingSetTrimHint => WorkingSetTrimAvailable
        ? "开启后会把进程工作集修剪到最小（unrecoverable:working-set，不可逆）。"
        : "本版本不提供：Core 的策略档案把工作集修剪固定为关闭（不可逆的写入没有把握，就不接线）。";

    public string WorkingSetTrimTag => "unrecoverable:working-set";

    // ---------------- 安装位置 ----------------

    /// <summary>当前 exe 所在目录。换目录、换电脑后这里跟着变（程序不绑死任何固定路径）。</summary>
    public string InstallDirText
    {
        get
        {
            var exe = Environment.ProcessPath;
            return string.IsNullOrWhiteSpace(exe) ? "(未知)" : (Path.GetDirectoryName(exe) ?? "(未知)");
        }
    }

    /// <summary>
    /// 路径里是否含中文/全角字符。
    /// 为什么专门检测：登录计划任务和启动文件夹快捷方式由系统按 ANSI 代码页解析路径，
    /// 中文目录会让它们找不到 exe（本机实测计划任务 LastResult=0x80070002），
    /// 而注册表 Run 项反而不受影响 —— 于是表现为「时好时坏、有的机器能自启有的不能」。
    /// </summary>
    public bool HasInstallPathWarning => InstallDirText.Any(c => c > 0x7F);

    public string InstallPathWarning => HasInstallPathWarning
        ? "当前目录含中文或全角字符。开机自启的登录计划任务与启动文件夹快捷方式由系统按 ANSI 代码页解析路径，中文目录会导致它们找不到本程序（本机实测计划任务返回 0x80070002）。建议整个文件夹改成纯英文、无空格，例如 D:\\MyAPP\\ForegroundBooster；挪过去后运行一次，自启的三处路径会自动跟着更新。"
        : string.Empty;

    // ---------------- 计划任务通道 ----------------

    private string? _autoStartTaskHint;

    /// <summary>
    /// 登录计划任务若还指着旧路径，在设置页直接说清怎么办。
    /// 与 <see cref="AutoStartWarning"/> 共用同一份"代数"缓存：自愈改过自启之后要重算。
    /// </summary>
    public string AutoStartTaskHint
    {
        get
        {
            if (_autoStartTaskHint is null || _autoStartWarningVersion != ShellServices.AutostartStateVersion)
            {
                var current = ShellServices.AutostartStateVersion;
                _autoStartTaskHint = ComputeAutoStartTaskHint();
                _autoStartWarningVersion = current;
                _autoStartWarning = null;
            }

            return _autoStartTaskHint;
        }
    }

    /// <summary>
    /// 「配置 vs 实况」不一致时的显式警告条（P1 的核心改动）。
    /// <para>
    /// <b>为什么不能只写日志。</b>远程机器 <c>config.json</c> 里 <c>logLevel="Error"</c>，
    /// 而这条不一致过去只以 <c>WARN</c> 落盘 —— 用户既看不到、也改不动，就成了永久的
    /// 「设置里关着、实际却以管理员身份开机自启」。现在它在设置页第一屏就能看到，
    /// 并且给出照着做就能修好的步骤。
    /// </para>
    /// <para>
    /// 惰性计算 + 缓存：要读计划任务（COM）与两个 exe 的版本资源，不该在每次属性通知时重做。
    /// 读取整体失败时返回空串（不报警），与 <see cref="Fb.Core.AutostartAudit"/> 的保守口径一致。
    /// </para>
    /// </summary>
    public string AutoStartWarning
    {
        get
        {
            // 代数比对：自愈/开关/档位重建都可能改掉自启实况，而它们发生在
            // 本 VM 构造之后（App.OnStartup 的顺序）。代数一变就重算，
            // 否则界面会一直挂着"自愈之前"的旧结论（本机实测复现过）。
            if (_autoStartWarning is null || _autoStartWarningVersion != ShellServices.AutostartStateVersion)
            {
                _autoStartTaskHint = null;
                _autoStartWarningVersion = ShellServices.AutostartStateVersion;
                _autoStartWarning = ComputeAutoStartWarning();
            }

            return _autoStartWarning;
        }
    }

    /// <summary>缓存这份判定时所对应的自启代数（见 <see cref="ShellServices.AutostartStateVersion"/>）。</summary>
    private int _autoStartWarningVersion = -1;

    private string ComputeAutoStartWarning()
    {
        try
        {
            var facts = ShellServices.ReadAutostartFacts(_autoStartRunAsAdmin);
            var audit = AutostartAudit.Diagnose(facts);
            if (audit.NeedsAttention && Log.IsEnabled(LogLevel.Info))
            {
                // 同时留痕：级别用 Info，不再用 Warn —— 这是**状态陈述**，不是本次运行的告警。
                Log.Info("event=autostart-audit issues=" + audit.Kinds
                         + " configured=" + (facts.ConfiguredRunAsAdmin ? "admin" : "normal")
                         + " taskRunLevel=" + (facts.TaskRunLevel?.ToString() ?? "<none>")
                         + " taskVersion=" + (facts.TaskExeVersion ?? "<none>")
                         + " currentVersion=" + (facts.CurrentVersion ?? "<none>"));
            }

            return audit.Text;
        }
        catch (Exception ex)
        {
            if (Log.IsEnabled(LogLevel.Debug))
            {
                Log.Debug("event=autostart-audit-failed " + Log.Flatten(ex));
            }

            return string.Empty;
        }
    }

    /// <summary>
    /// 把缓存的自启判定作废，下次读属性时重算。
    /// 用户改档位/开关之后，以及<b>启动自愈跑完之后</b>（<c>App.OnStartup</c> 调这里）都要调：
    /// 自愈在 VM 构造之后才写 <c>LastRepairFailure</c>，WPF 不会自己重读绑定，
    /// 不推这一次，「自愈失败」警告条会一直停在自愈之前的空值（2026-12-29 实测复现）。
    /// </summary>
    public void InvalidateAutoStartDiagnostics()
    {
        _autoStartTaskHint = null;
        _autoStartWarning = null;
        _autoStartWarningVersion = -1;
        OnPropertyChanged(nameof(AutoStartTaskHint));
        OnPropertyChanged(nameof(AutoStartWarning));
    }

    /// <summary>把自启判定结果缓存起来（null 表示"还没算过"）。</summary>
    private string? _autoStartWarning;

    private static string ComputeAutoStartTaskHint()
    {
        try
        {
            var taskExe = ShellServices.QueryLogonTaskExe();
            if (string.IsNullOrWhiteSpace(taskExe))
            {
                return string.Empty;
            }

            var exe = Environment.ProcessPath;
            if (!string.IsNullOrWhiteSpace(exe) &&
                string.Equals(taskExe, exe, StringComparison.OrdinalIgnoreCase))
            {
                return string.Empty;
            }

            return "登录计划任务仍指向旧路径：" + taskExe
                + "。该任务由管理员权限创建，普通权限改不掉；点下面的「以管理员重新启动」，"
                + "再打开本页一次即可永久修好。Run 项与启动文件夹快捷方式已指向正确位置，开机自启不受影响。";
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    // ---------------- 主题 ----------------

    /// <summary>
    /// 主题档位：跟随系统 / 固定深色 / 固定浅色。三个 <c>IsTheme*</c> 属性是它的三个视图面。
    /// </summary>
    /// <remarks>
    /// 用「一个枚举 + 三个 bool 计算属性」而不是三个独立的 bool 字段：三档是互斥的，
    /// 三个独立字段会出现"两个都 true"的非法状态（分组 RadioButton 在绑定到
    /// Mode=TwoWay 的 bool 上时，取消选中那一下会先把对方置 true 再置自己 false，
    /// 顺序一旦颠倒就留下两个 true）。枚举只有一个真值来源，物理上不可能非法。
    /// </remarks>
    public ThemeMode ThemeMode
    {
        get => _themeMode;
        set
        {
            if (!SetProperty(ref _themeMode, value))
            {
                return;
            }

            // 三个视图面都要通知，否则被取消选中的那个 RadioButton 不会自己取消。
            OnPropertyChanged(nameof(IsThemeSystem));
            OnPropertyChanged(nameof(IsThemeDark));
            OnPropertyChanged(nameof(IsThemeLight));
            ApplyThemeMode(value);
        }
    }

    public bool IsThemeSystem
    {
        get => _themeMode == ThemeMode.System;
        set { if (value) { ThemeMode = ThemeMode.System; } }
    }

    public bool IsThemeDark
    {
        get => _themeMode == ThemeMode.Dark;
        set { if (value) { ThemeMode = ThemeMode.Dark; } }
    }

    public bool IsThemeLight
    {
        get => _themeMode == ThemeMode.Light;
        set { if (value) { ThemeMode = ThemeMode.Light; } }
    }

    public string ThemeStatus
    {
        get => _themeStatus;
        private set => SetProperty(ref _themeStatus, value);
    }

    public string ThemeHint =>
        "「跟随系统」读的是 Windows 的「应用」浅色/深色开关（设置 → 个性化 → 颜色），"
        + "系统切换时会立刻跟着变；固定档位则忽略系统值。";

    /// <summary>
    /// 落盘 + 立刻换肤。
    /// </summary>
    /// <remarks>
    /// 顺序是先写配置再换肤：写失败时<b>不</b>换肤，让界面与配置文件保持一致 ——
    /// 否则用户会看到"界面变了、重启后又变回去"的怪现象，比单纯写失败更难排查。
    /// </remarks>
    private void ApplyThemeMode(ThemeMode mode)
    {
        var ok = _settings.Update(s => s with { ThemeMode = mode.ToString() });
        if (!ok)
        {
            ThemeStatus = "主题档位写入 config.json 失败（文件被占用或没有写权限）。本次改动没有生效。";
            Log.Warn("event=theme-mode-write-failed mode=" + mode);
            return;
        }

        // ThemeService 读的是 _settings.Current.ThemeMode，Update 成功后它已经是最新值。
        var theme = Application.Current is App app ? app.Theme : null;
        var changed = theme is not null && theme.Apply();

        ThemeStatus = mode switch
        {
            ThemeMode.Dark => "已固定为深色主题。",
            ThemeMode.Light => "已固定为浅色主题。",
            _ => theme is null
                ? "已跟随系统主题。"
                : "已跟随系统主题（当前系统是" + (theme.Current == AppTheme.Light ? "浅色" : "深色") + "）。",
        };

        Log.Info("event=theme-mode-changed mode=" + mode + " applied=" + changed);
    }

    // ---------------- 关于 ----------------

    public string AppNameText => AppInfo.DisplayName;

    public string AppVersionText => "版本 " + AppInfo.Version;

    /// <summary>数据目录：config.json、sessions\、logs\ 都在它下面（%LOCALAPPDATA%\ForegroundBooster）。</summary>
    public string DataDirText => Path.GetDirectoryName(ShellServices.ConfigFilePath) ?? "(未确定)";

    public string LogsDirText => ShellServices.LogDirectory ?? "(日志已关闭：级别为 Off 时不创建日志目录)";

    // ---------------- 白名单操作 ----------------

    private void AddWhitelist()
    {
        var name = NewWhitelistEntry?.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (Whitelist.Any(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)))
        {
            WhitelistStatus = "已经在白名单里：" + name;
            return;
        }

        Whitelist.Add(name);
        NewWhitelistEntry = string.Empty;
        OnWhitelistChanged();
    }

    private void RemoveWhitelist()
    {
        if (SelectedWhitelistEntry is not { } name)
        {
            return;
        }

        Whitelist.Remove(name);
        SelectedWhitelistEntry = null;
        OnWhitelistChanged();
    }

    private void OnWhitelistChanged()
    {
        var names = Whitelist.ToArray();
        WhitelistChanged?.Invoke(this, names);
        WhitelistStatus = "用户白名单：" + names.Length + " 项。不会删除硬编码的三层。";
    }

    public void FlushSettings()
    {
        _settings.Update(s => s with { UserWhitelist = Whitelist.ToArray() });
    }

    private static string DescribeLayer(string title, IReadOnlyCollection<string> names)
    {
        var sample = names.Count <= 40
            ? string.Join("、", names)
            : string.Join("、", names.Take(40)) + "……（共 " + names.Count + " 项）";
        return title + "：" + sample;
    }
}
