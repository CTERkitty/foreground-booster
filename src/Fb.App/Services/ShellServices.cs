using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Principal;
using System.Windows;
using Fb.Core;
using Microsoft.Win32;

namespace Fb.App.Services;

/// <summary>
/// 所有"动系统"的动作集中在这里，方便审计：开目录、自启注册表、提权重启、调 Fb.Cli。
/// 默认值一律"关闭"——只有用户显式点击才写。
/// </summary>
public static class ShellServices
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "ForegroundBooster";

    /// <summary>第三通道（登录计划任务）的任务名。动作路径永远指向「当前运行的 exe」，所以换目录、换电脑都能跟上。</summary>
    private const string LogonTaskName = "ForegroundBooster-AutoStart";

    public static bool IsElevated
    {
        get
        {
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public static string? LogDirectory => Log.Writer is null ? null : Path.GetDirectoryName(Log.CurrentFilePath ?? string.Empty);

    public static string SessionsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ForegroundBooster", "sessions");

    public static string ConfigFilePath => MemoryCleanConfigStore.DefaultFilePath;

    public static void OpenFolder(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Directory.Exists(path))
        {
            MessageBox.Show("目录还不存在：\n" + (path ?? "(空)"), "前台增效器", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
    }

    public static void OpenContainingFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            MessageBox.Show("文件还不存在：\n" + (filePath ?? "(空)"), "前台增效器", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + filePath + "\"") { UseShellExecute = true });
    }

    public static bool AskYesNo(string message, string title, bool defaultNo = true)
    {
        var result = MessageBox.Show(message, title, MessageBoxButton.YesNo,
            MessageBoxImage.Warning, defaultNo ? MessageBoxResult.No : MessageBoxResult.Yes);
        return result == MessageBoxResult.Yes;
    }

    // ------------------------------------------------------------------
    // 开机自启（HKCU Run，默认关闭）
    // ------------------------------------------------------------------

    public static bool IsAutoStartEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            if (key?.GetValue(RunValueName) is string value && !string.IsNullOrWhiteSpace(value))
            {
                return true;
            }

            // 注册表项可能被别人删掉，但启动文件夹快捷方式还在；两处任一存在即视为已开启。
            if (File.Exists(StartupShortcutPath))
            {
                return true;
            }

            // 第三通道：登录计划任务。Windows 有时会整类跳过一个都不跑（本机遇到过一次：
            // Run 项在、审批状态也是启用，开机后一条启动项都没执行），而计划任务由
            // Task Scheduler 服务拉起，不经过 explorer 的启动项管理，最不容易被拦。
            return IsLogonTaskInstalled();
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>启动文件夹里的快捷方式路径（第二通道）。</summary>
    public static string StartupShortcutPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.Startup), "前台增效器.lnk");

    public static bool TrySetAutoStart(bool enabled, out string message, bool runAsAdmin = false)
    {
        // 无论成功失败，自启的实况都可能变了（成功=改了，失败=可能部分通道动过），
        // 所以代数一律 +1：让设置页里缓存的自启判定失效，下次读属性时重新判定。
        BumpAutostartStateVersion();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true);
            if (key is null)
            {
                message = "打不开 HKCU\\...\\Run 注册表项，开机自启未修改。";
                return false;
            }

            if (enabled)
            {
                var exe = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exe))
                {
                    message = "拿不到本程序路径，开机自启未修改。";
                    return false;
                }

                if (runAsAdmin)
                {
                    // 顺序很关键：**先**建最高权限任务，成功了才去删另外两条。
                    // 反过来的话，一旦建任务失败（典型：当前不是管理员 → 0x80070005），
                    // Run 项和快捷方式已经被删掉，用户的自启就凭空没了。
                    if (!TryInstallLogonTask(exe, runAsAdmin: true, out var adminDetail))
                    {
                        message = "当前权限建不了最高权限的自启任务：" + adminDetail
                            + "。已记住「以管理员权限自启」；点「以管理员重新启动」后，"
                            + "下次启动会自动补建，不用再回来拨开关。原来的自启通道没有改动。";
                        return false;
                    }

                    // 任务建好了，再清掉由 explorer 拉起的那两条。
                    //
                    // 原因（本机实测）：exe 一旦被勾上「以管理员身份运行」（写进
                    // HKCU\...\AppCompatFlags\Layers 的 ~ RUNASADMIN），explorer 拉起它时
                    // 会要求提权——登录时人不在电脑前，UAC 没人点，等于没自启。
                    // 计划任务由 Task Scheduler 服务拉起，用 RunLevel=Highest 直接拿高权限令牌，
                    // 全程不弹框，所以管理员档只保留这一条通道。
                    if (key.GetValue(RunValueName) is not null)
                    {
                        key.DeleteValue(RunValueName, throwOnMissingValue: false);
                    }

                    RemoveStartupShortcut();

                    message = "已设为「以管理员权限自启」（路径：" + exe
                        + "）：登录计划任务 ✓（最高权限、不弹 UAC）；"
                        + "已移除注册表 Run 项与启动文件夹快捷方式，避免它们在登录时弹 UAC。";
                    return true;
                }

                // 通道一：HKCU Run 项。最标准，但可能被「设置 → 应用 → 启动」列表
                // 或管家类软件单独关掉——本机就遇到过「注册表项在、开机却没起来」。
                key.SetValue(RunValueName, "\"" + exe + "\" --autostart", RegistryValueKind.String);

                // 通道二：启动文件夹快捷方式。走 explorer 的启动流程，与 Run 项互不干扰。
                // 三条同时生效时会拉起多个进程，第二个命中单实例互斥后静默退出（见 App.OnStartup），
                // 所以多写几条只是提高成功率，不会重复开。
                var shortcutOk = TryWriteStartupShortcut(exe, out var shortcutDetail);

                // 通道三：登录计划任务。
                var taskOk = TryInstallLogonTask(exe, runAsAdmin: false, out var taskDetail);

                message = "已写入开机自启（路径：" + exe + "）：注册表 Run 项 ✓；启动文件夹快捷方式 "
                    + (shortcutOk ? "✓" : "✗ " + shortcutDetail)
                    + "；登录计划任务 " + (taskOk ? "✓" : "✗ " + taskDetail);
                return true;
            }

            if (key.GetValue(RunValueName) is not null)
            {
                key.DeleteValue(RunValueName, throwOnMissingValue: false);
            }

            RemoveStartupShortcut();
            var taskRemoved = TryRemoveLogonTask(out var removeDetail);
            message = "已删除开机自启：注册表 Run 项 ✓、启动文件夹快捷方式 ✓、登录计划任务 "
                + (taskRemoved ? "✓" : "✗ " + removeDetail);
            return true;
        }
        catch (Exception ex)
        {
            message = "修改开机自启失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 用 WScript.Shell 往启动文件夹写一个 .lnk。纯反射调 COM，不引任何包；
    /// 失败时把原因带回去，绝不抛。
    /// </summary>
    private static bool TryWriteStartupShortcut(string exe, out string detail)
    {
        detail = string.Empty;
        try
        {
            var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            if (string.IsNullOrWhiteSpace(folder))
            {
                detail = "拿不到启动文件夹路径";
                return false;
            }

            Directory.CreateDirectory(folder);
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                detail = "系统没有 WScript.Shell（COM 不可用）";
                return false;
            }

            var shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                detail = "WScript.Shell 实例创建失败";
                return false;
            }

            var link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                new object[] { StartupShortcutPath });
            if (link is null)
            {
                detail = "CreateShortcut 返回空";
                return false;
            }

            var linkType = link.GetType();
            void Set(string name, string value)
                => linkType.InvokeMember(name, BindingFlags.SetProperty, null, link, new object[] { value });

            Set("TargetPath", exe);
            Set("Arguments", "--autostart");
            Set("WorkingDirectory", Path.GetDirectoryName(exe) ?? string.Empty);
            Set("Description", "前台增效器（开机自启）");
            linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            return File.Exists(StartupShortcutPath);
        }
        catch (Exception ex)
        {
            detail = ex.Message;
            return false;
        }
    }

    private static void RemoveStartupShortcut()
    {
        try
        {
            if (File.Exists(StartupShortcutPath))
            {
                File.Delete(StartupShortcutPath);
            }
        }
        catch (Exception)
        {
            // 删不掉就算了：Run 项已删，IsAutoStartEnabled 仍会读到快捷方式，界面会显示「已开启」，
            // 用户可以手动删，也不会因此崩。
        }
    }

    // ------------------------------------------------------------------
    // 开机自启第三通道：登录计划任务（Task Scheduler）
    // 为什么要第三条：本机遇到过「Run 项在、审批状态启用，开机后整类启动项一条都没跑」，
    // 计划任务由系统服务拉起，不走 explorer 的启动项管理，是最硬的通道。
    // 为什么不用 schtasks.exe：非管理员跑 /sc onlogon 会报 Access denied，COM 可以。
    // ------------------------------------------------------------------

    /// <summary>计划任务里的任务路径（从根文件夹算的全路径）。</summary>
    public static string LogonTaskPath => @"\" + LogonTaskName;

    /// <summary>纯反射拿 Task Scheduler 的根文件夹；拿不到返回 null（任何异常都不抛）。</summary>
    private static object? ConnectTaskRoot()
    {
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null)
            {
                return null;
            }

            var service = Activator.CreateInstance(serviceType);
            if (service is null)
            {
                return null;
            }

            serviceType.InvokeMember("Connect", BindingFlags.InvokeMethod, null, service, null);
            return serviceType.InvokeMember("GetFolder", BindingFlags.InvokeMethod, null, service, new object[] { @"\" });
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static bool IsLogonTaskInstalled()
    {
        try
        {
            var root = ConnectTaskRoot();
            if (root is null)
            {
                return false;
            }

            var task = root.GetType().InvokeMember("GetTask", BindingFlags.InvokeMethod, null, root,
                new object[] { LogonTaskPath });
            return task is not null;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 读登录计划任务的「空闲结束即停」开关（<c>IdleSettings.StopOnIdleEnd</c>）；
    /// 任务不在或读不到返回 null。2026-12-30 起新建/重建的任务显式关掉它；
    /// 自愈用它发现旧任务带系统默认的空闲终结条件并按档位重建。
    /// </summary>
    private static bool? QueryLogonTaskIdleStopEnabled()
    {
        try
        {
            var root = ConnectTaskRoot();
            if (root is null)
            {
                return null;
            }

            var task = root.GetType().InvokeMember("GetTask", BindingFlags.InvokeMethod, null, root,
                new object[] { LogonTaskPath });
            if (task is null)
            {
                return null;
            }

            var definition = task.GetType().InvokeMember("Definition", BindingFlags.GetProperty, null, task, null);
            if (definition is null)
            {
                return null;
            }

            var settings = definition.GetType().InvokeMember("Settings", BindingFlags.GetProperty, null, definition, null);
            if (settings is null)
            {
                return null;
            }

            var idle = settings.GetType().InvokeMember("IdleSettings", BindingFlags.GetProperty, null, settings, null);
            if (idle is null)
            {
                return null;
            }

            var value = idle.GetType().InvokeMember("StopOnIdleEnd", BindingFlags.GetProperty, null, idle, null);
            return value is bool b ? b : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 读计划任务动作里记着的 exe 路径；任务不存在或读不到返回 null。
    /// 用来发现「用户把程序挪到别的目录后，旧任务还指着老路径」。
    /// </summary>
    public static string? QueryLogonTaskExe()
    {
        try
        {
            var root = ConnectTaskRoot();
            if (root is null)
            {
                return null;
            }

            var task = root.GetType().InvokeMember("GetTask", BindingFlags.InvokeMethod, null, root,
                new object[] { LogonTaskPath });
            if (task is null)
            {
                return null;
            }

            var definition = task.GetType().InvokeMember("Definition", BindingFlags.GetProperty, null, task, null);
            if (definition is null)
            {
                return null;
            }

            var actions = definition.GetType().InvokeMember("Actions", BindingFlags.GetProperty, null, definition, null);
            if (actions is null)
            {
                return null;
            }

            var action = actions.GetType().InvokeMember("Item", BindingFlags.GetProperty, null, actions, new object[] { 1 });
            return action?.GetType().InvokeMember("Path", BindingFlags.GetProperty, null, action, null) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 读启动文件夹快捷方式指向的 exe；文件不存在或读不到返回 null。
    /// 与 <see cref="QueryLogonTaskExe"/> 配合，用来发现「快捷方式还指着老路径」。
    /// </summary>
    public static string? QueryStartupShortcutTarget()
    {
        try
        {
            if (!File.Exists(StartupShortcutPath))
            {
                return null;
            }

            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null)
            {
                return null;
            }

            var shell = Activator.CreateInstance(shellType);
            if (shell is null)
            {
                return null;
            }

            var link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell,
                new object[] { StartupShortcutPath });
            var target = link?.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, link, null) as string;
            return string.IsNullOrWhiteSpace(target) ? null : target;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 读登录计划任务的运行级别：0 = 最低权限，1 = 最高可用权限。读不到返回 null。
    /// 用来发现「用户把档位改成管理员，但任务还是旧的普通权限」这种漂移。
    /// </summary>
    public static int? QueryLogonTaskRunLevel()
    {
        var root = ConnectTaskRoot();
        if (root is null)
        {
            return null;
        }

        try
        {
            dynamic folder = root;
            dynamic task = folder.GetTask(LogonTaskPath);
            dynamic definition = task.Definition;
            dynamic principal = definition.Principal;
            return (int)principal.RunLevel;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// 用 COM（Schedule.Service）新建/覆盖登录计划任务。
    /// 动作路径取调用方传进来的 exe（就是 Environment.ProcessPath），因此程序被拷到任何目录、
    /// 任何一台电脑，只要用户在新位置打开一次开关，任务就跟着指到新位置——不绑死任何固定目录。
    /// </summary>
    private static bool TryInstallLogonTask(string exe, bool runAsAdmin, out string detail)
    {
        detail = string.Empty;
        try
        {
            var serviceType = Type.GetTypeFromProgID("Schedule.Service");
            if (serviceType is null)
            {
                detail = "系统没有 Task Scheduler COM（Schedule.Service 不可用）";
                return false;
            }

            var service = Activator.CreateInstance(serviceType);
            if (service is null)
            {
                detail = "Schedule.Service 实例创建失败";
                return false;
            }

            // 这里必须走 dynamic，不能走 InvokeMember：
            // NewTask / Triggers.Create / Actions.Create 的第一个参数都是枚举
            // （TASK_CREATION / TASK_TRIGGER_TYPE / TASK_ACTION_TYPE），
            // InvokeMember 传 boxed int 时 IDispatch 不做 int→枚举转换，会抛 TargetInvocationException
            // （日志里表现为 "Exception has been thrown by the target of an invocation."）。
            // dynamic 走 C# 运行时绑定器，会按目标签名做转换。
            dynamic svc = service;
            svc.Connect();
            dynamic root = svc.GetFolder(@"\");
            dynamic definition = svc.NewTask(0);   // 0 = TASK_CREATE

            object? Get(object target, string name) => target.GetType()
                .InvokeMember(name, BindingFlags.GetProperty, null, target, null);

            void Set(object target, string name, object value) => target.GetType()
                .InvokeMember(name, BindingFlags.SetProperty, null, target, new object[] { value });

            var registrationInfo = Get(definition, "RegistrationInfo");
            if (registrationInfo is not null)
            {
                Set(registrationInfo, "Description", "前台增效器开机自启（登录后静默驻留托盘）");
            }

            var settings = Get(definition, "Settings");
            if (settings is not null)
            {
                Set(settings, "StartWhenAvailable", true);
                Set(settings, "ExecutionTimeLimit", "PT0S");
                Set(settings, "DisallowStartIfOnBatteries", false);
                Set(settings, "StopIfGoingOnBatteries", false);

                // 空闲条件必须显式关掉「空闲结束即停」：系统默认模板是 StopOnIdleEnd=true，
                // 用户从空闲回到座位时 Task Scheduler 会把常驻实例杀掉（2026-12-29 实机：
                // 会话无退出日志地消失，直到下次登录才回来）。前台增效器要一直驻留托盘，
                // 空闲期还要做待命页清理，不能被空闲条件终结。
                var idle = Get(settings, "IdleSettings");
                if (idle is not null)
                {
                    Set(idle, "StopOnIdleEnd", false);
                    Set(idle, "RestartOnIdle", false);
                }
            }

            dynamic trigger = definition.Triggers.Create(9);   // 9 = TASK_TRIGGER_LOGON
            trigger.UserId = Environment.UserDomainName + "\\" + Environment.UserName;
            trigger.Delay = "PT20S";

            dynamic action = definition.Actions.Create(0);     // 0 = TASK_ACTION_EXEC
            action.Path = exe;
            action.Arguments = "--autostart";
            action.WorkingDirectory = Path.GetDirectoryName(exe) ?? string.Empty;

            definition.Principal.LogonType = 3;   // 3 = TASK_LOGON_INTERACTIVE_TOKEN

            // 0 = TASK_RUNLEVEL_LUA     最低权限，不弹 UAC
            // 1 = TASK_RUNLEVEL_HIGHEST 最高可用权限，登录时直接拿高权限令牌，同样不弹 UAC。
            // 注意：要创建最高权限的任务，这一次创建本身必须由管理员完成，否则会 0x80070005。
            definition.Principal.RunLevel = runAsAdmin ? 1 : 0;

            // flags 6 = TASK_CREATE_OR_UPDATE；sddl 显式把完全控制权交回当前用户
            // （默认 ACL 属于创建者：一旦某次是提权创建的，之后普通权限就改不了，本机实测 0x80070005）
            root.RegisterTaskDefinition(LogonTaskPath, definition, 6, null, null, 3, BuildTaskSddl());

            if (IsLogonTaskInstalled())
            {
                return true;
            }

            detail = "注册成功但查不到任务";
            return false;
        }
        catch (Exception ex)
        {
            // TargetInvocationException 的 Message 只有一句废话，真正原因在 InnerException 里。
            var inner = ex.InnerException;
            var text = inner is null ? ex.Message : ex.Message + " ← " + inner.Message;

            // 已经存在一条由管理员创建的同名任务时，普通权限连覆盖都会被拒。
            // 这条提示要能直接照着做，所以点明解法。
            if (text.IndexOf("0x80070005", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("E_ACCESSDENIED", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("拒绝访问", StringComparison.Ordinal) >= 0)
            {
                // 同样报 0x80070005 的两种情形，修法不同，文案要分开：
                //  a) 任务本来就在（多半由管理员创建）：当前权限连改都改不了；
                //  b) 任务不在、当前权限建不了最高权限的新任务：提权后下次启动自愈会补建。
                detail = IsLogonTaskInstalled()
                    ? "已有同名计划任务由管理员创建，当前权限改不了。"
                        + "用「以管理员重新启动」再打开一次设置页开关即可永久修好"
                        + "（重建时会把控制权交回当前用户）。原始错误：" + text
                    : "当前权限建不了最高权限的登录计划任务。"
                        + "点「以管理员重新启动」后，下次启动会自动补建，不用再拨开关。原始错误：" + text;
                return false;
            }

            detail = text;
            return false;
        }
    }

    /// <summary>
    /// 任务安全描述符：当前用户 + Administrators + SYSTEM 全部完全控制。
    /// 为什么要显式给：不传 sddl 时 ACL 归「创建者」——本机就因为有一次是提权创建的，
    /// 任务文件属主变成 BUILTIN\Administrators、普通用户只剩 Read，
    /// 之后换目录想改就 0x80070005 拒绝访问，只能再提权一次才能修。
    /// 显式写死后，普通权限今后也能自愈。
    /// </summary>
    private static string BuildTaskSddl()
    {
        string sid;
        try
        {
            sid = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "AU";
        }
        catch (Exception)
        {
            sid = "AU";   // Authenticated Users，兜底
        }

        return "D:(A;;FA;;;" + sid + ")(A;;FA;;;BA)(A;;FA;;;SY)";
    }

    private static bool TryRemoveLogonTask(out string detail)
    {
        detail = string.Empty;
        try
        {
            var root = ConnectTaskRoot();
            if (root is null)
            {
                detail = "Task Scheduler 不可用";
                return false;
            }

            if (!IsLogonTaskInstalled())
            {
                return true;
            }

            root.GetType().InvokeMember("DeleteTask", BindingFlags.InvokeMethod, null, root,
                new object[] { LogonTaskPath, 0 });
            return !IsLogonTaskInstalled();
        }
        catch (Exception ex)
        {
            detail = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// 自启状态的"代数"：任何会改变自启实况的操作（自愈、开关、档位重建）都把它 +1。
    /// <para>
    /// <b>为什么需要它。</b>设置页把自启判定结果缓存起来了（要读计划任务 COM + 两个 exe 的版本资源，
    /// 不该在每次属性通知时重做）。但 <c>SettingsViewModel</c> 是在
    /// <see cref="RepairAutoStartIfNeeded"/> **之前**构造的（见 <c>App.OnStartup</c> 的顺序），
    /// 于是首次读取会缓存到"自愈还没跑"的旧结论 —— 本机实测就复现了：
    /// <c>event=autostart-audit issues=PathMismatch</c> 打在 <c>event=autostart-task-repaired</c> 之前，
    /// 自愈明明把任务改对了，界面却仍然挂着一条"路径不符"。
    /// 用代数而不是"构造时预先算一次"：调用方不需要知道谁在什么时候改了自启，
    /// 缓存自己会在下次读到新代数时失效。
    /// </para>
    /// </summary>
    public static int AutostartStateVersion => _autostartStateVersion;

    private static int _autostartStateVersion;

    private static void BumpAutostartStateVersion() => Interlocked.Increment(ref _autostartStateVersion);

    /// <summary>
    /// 本次启动的自愈为什么没修好（已修好或没跑为 null）。
    /// <para>
    /// <b>为什么要留这个字段。</b>过去自愈失败只写一条 <c>WARN</c> 日志，
    /// 而远程机器的 <c>config.json</c> 里 <c>logLevel="Error"</c> —— 用户永远看不到它。
    /// 现在把它交给设置页，变成一条看得见的警告条（见 <c>SettingsViewModel.AutoStartWarning</c>）。
    /// </para>
    /// </summary>
    public static string? LastRepairFailure { get; private set; }

    /// <summary>
    /// 读一份「自启实况」交给 <see cref="AutostartAudit.Diagnose"/> 判定。
    /// 全部读取都是只读、且各自失败时降级为 null（= 无法判定），绝不抛。
    /// </summary>
    public static AutostartFacts ReadAutostartFacts(bool configuredRunAsAdmin)
    {
        var taskExe = QueryLogonTaskExe();
        var currentExe = Environment.ProcessPath;

        return new AutostartFacts(
            ConfiguredRunAsAdmin: configuredRunAsAdmin,
            AutoStartEnabled: IsAutoStartEnabled(),
            TaskInstalled: IsLogonTaskInstalled(),
            TaskExe: taskExe,
            TaskRunLevel: QueryLogonTaskRunLevel(),
            CurrentExe: currentExe,
            CurrentVersion: Fb.App.Engine.AppInfo.Version,
            TaskExeVersion: ReadFileVersion(taskExe),
            RepairFailure: LastRepairFailure);
    }

    /// <summary>
    /// 读某个 exe 的文件版本串；文件不存在、被占用、没有版本资源时返回 null（= 无法判定）。
    /// </summary>
    private static string? ReadFileVersion(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            var info = FileVersionInfo.GetVersionInfo(path);
            var text = info.FileVersion ?? info.ProductVersion;
            return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    /// <summary>
    /// 启动时自愈：按**持久化的用户意图**（config 的 <c>autoStartEnabled</c> + 管理员档）决定修不修通道。
    ///
    /// <para>
    /// 门槛是意图而不是「通道还在不在」：通道被整体清空（重装/升级时卸载器删除、外部清理工具）后，
    /// 旧版会把自启当成关着、自愈直接返回，用户开过的自启就这么静默丢失（2026-12-29 本机实测：
    /// 三处全空、config 只记着管理员档意图，开机自然什么都不会发生）。现在：意图在、通道缺就重建；
    /// 意图关、通道在就清掉；都一致就不动。
    /// </para>
    /// <para>
    /// 管理员档重建最高权限计划任务需要本次进程是管理员；不是时把原因记进
    /// <see cref="LastRepairFailure"/>，设置页的警告条会显示出来（<c>AutostartAudit</c>），
    /// 用户点一次「以管理员重新启动」，下次启动的自愈就自动补建。
    /// </para>
    /// </summary>
    public static void RepairAutoStartIfNeeded(bool runAsAdmin, bool intentEnabled)
    {
        // 自愈是这个类里唯一"可能悄悄改动自启实况"的启动期动作，且它跑在
        // SettingsViewModel 构造之后（见 App.OnStartup），所以必须推进代数，
        // 否则界面会一直挂着自愈之前的旧结论。
        LastRepairFailure = null;
        BumpAutostartStateVersion();
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                return;
            }

            var taskExe = QueryLogonTaskExe();
            var taskLevel = QueryLogonTaskRunLevel();
            var shortcutTarget = QueryStartupShortcutTarget();
            var runValue = ReadRunValue();

            var action = AutostartRepair.Decide(
                intentEnabled, runAsAdmin, IsAutoStartEnabled(),
                taskExe, taskLevel, shortcutTarget, runValue, exe);

            // 空闲终结检查：旧任务（2026-12-30 之前注册的）带系统默认 StopOnIdleEnd=true，
            // 用户从空闲回到座位时常驻实例会被 Task Scheduler 杀掉。其余都对、只差这一项时
            // 按档位重建一次（RegisterTaskDefinition 的 CREATE_OR_UPDATE 会顺带刷新其余设置）。
            if (action == AutostartRepairAction.None && intentEnabled && taskExe is not null
                && QueryLogonTaskIdleStopEnabled() == true)
            {
                action = runAsAdmin ? AutostartRepairAction.RebuildAdminTask : AutostartRepairAction.RebuildTaskOnly;
                Log.Debug("event=autostart-idle-stop-mismatch action=" + action);
            }

            Log.Debug("event=autostart-check intent=" + (intentEnabled ? "on" : "off")
                + " tier=" + (runAsAdmin ? "admin" : "normal")
                + " exe=" + exe
                + " task=" + (taskExe ?? "<none>")
                + " runLevel=" + (taskLevel?.ToString() ?? "<none>")
                + " lnk=" + (shortcutTarget ?? "<none>")
                + " run=" + (runValue ?? "<none>")
                + " action=" + action);

            switch (action)
            {
                case AutostartRepairAction.None:
                    return;

                case AutostartRepairAction.RemoveAll:
                    if (TrySetAutoStart(false, out var removeMessage))
                    {
                        Log.Info("event=autostart-removed-to-match-intent exe=" + exe + " | " + removeMessage);
                    }
                    else
                    {
                        LastRepairFailure = removeMessage;
                        Log.Warn("event=autostart-remove-failed exe=" + exe + " | " + removeMessage);
                    }

                    return;

                case AutostartRepairAction.RebuildAll:
                    if (TrySetAutoStart(true, out var rebuildMessage))
                    {
                        Log.Info("event=autostart-repaired exe=" + exe + " | " + rebuildMessage);
                    }
                    else
                    {
                        LastRepairFailure = rebuildMessage;
                        Log.Warn("event=autostart-repair-failed exe=" + exe + " | " + rebuildMessage);
                    }

                    return;

                case AutostartRepairAction.RebuildTaskOnly:
                    if (TryInstallLogonTask(exe, runAsAdmin: false, out var taskMessage))
                    {
                        Log.Info("event=autostart-task-repaired exe=" + exe);
                    }
                    else
                    {
                        LastRepairFailure = taskMessage;
                        Log.Warn("event=autostart-task-repair-failed exe=" + exe + " | " + taskMessage);
                    }

                    return;

                case AutostartRepairAction.RebuildAdminTask:
                    if (TryInstallLogonTask(exe, runAsAdmin: true, out var adminMessage))
                    {
                        Log.Info("event=autostart-task-repaired scope=admin exe=" + exe);
                    }
                    else
                    {
                        LastRepairFailure = adminMessage;
                        Log.Warn("event=autostart-task-repair-failed scope=admin exe=" + exe + " | " + adminMessage);
                    }

                    return;
            }
        }
        catch (Exception ex)
        {
            Log.Debug("event=autostart-repair-error " + Log.Flatten(ex));
        }
    }

    /// <summary>读注册表 Run 项里记着的值；不存在或读不到返回 null。</summary>
    private static string? ReadRunValue()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(RunValueName) as string;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ------------------------------------------------------------------
    // 提权重启（FB_ELEVATED=1 防止循环提权）
    // ------------------------------------------------------------------

    public static bool TryRestartElevated(out string message)
    {
        if (IsElevated)
        {
            message = "当前已经是管理员权限，无需提权。";
            return false;
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                message = "拿不到本程序路径，无法提权重启。";
                return false;
            }

            var start = new ProcessStartInfo(exe) { UseShellExecute = true, Verb = "runas" };
            start.Environment["FB_ELEVATED"] = "1";
            Process.Start(start);
            message = "已请求以管理员身份启动新实例。请在旧窗口点「退出并恢复」后关掉它。";
            return true;
        }
        catch (Exception ex)
        {
            // 用户在 UAC 点了"否"也走这里：如实说明，不反复弹。
            message = "提权重启未完成（可能取消了 UAC）：" + ex.Message;
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 计划任务开关：只调用 Fb.Cli schedule，绝不自己注册
    // ------------------------------------------------------------------

    public static bool TryRunSchedule(string command, out string message)
    {
        var cli = ResolveFbCli();
        if (cli is null)
        {
            message = "没找到 Fb.Cli（先构建 src\\Fb.Cli），计划任务未修改。";
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo(cli.Value.FileName)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(cli.Value.DllPath);
            psi.ArgumentList.Add("schedule");
            psi.ArgumentList.Add(command);

            using var process = Process.Start(psi);
            if (process is null)
            {
                message = "启动 Fb.Cli 失败，计划任务未修改。";
                return false;
            }

            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            process.WaitForExit(20000);
            var ok = process.ExitCode == 0;
            message = ok
                ? "schedule " + command + " 已执行（exit=0）。\n" + Trim(stdout, 300)
                : "schedule " + command + " 失败（exit=" + process.ExitCode + "）。\n" + Trim(stdout + "\n" + stderr, 400);
            Log.Info("event=schedule-cli command=" + command + " exit=" + process.ExitCode);
            return ok;
        }
        catch (Exception ex)
        {
            message = "调用 Fb.Cli schedule 失败：" + ex.Message;
            return false;
        }
    }

    private static (string FileName, string DllPath)? ResolveFbCli()
    {
        var root = FindRepoRoot();
        if (root is null)
        {
            return null;
        }

        foreach (var config in new[] { "Release", "Debug" })
        {
            var dll = Path.Combine(root, "src", "Fb.Cli", "bin", config, "net8.0", "Fb.Cli.dll");
            if (File.Exists(dll))
            {
                return (ResolveDotnet(), dll);
            }
        }

        return null;
    }

    private static string? FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ForegroundBooster.sln")))
            {
                return dir.FullName;
            }
        }

        return null;
    }

    private static string ResolveDotnet()
    {
        var perUser = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "dotnet", "dotnet.exe");
        return File.Exists(perUser) ? perUser : "dotnet";
    }

    private static string Trim(string text, int max)
    {
        text = (text ?? string.Empty).Trim();
        return text.Length <= max ? text : text[..max] + "…";
    }
}
