using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fb.Core;

namespace Fb.App.Engine;

/// <summary>UI 自己那一份偏好（只写 config.json 的 <c>ui</c> 段，不碰 <c>memClean</c> / 其他模块）。</summary>
/// <remarks>
/// 默认值经用户 2026-11-24 明确要求「默认初始设置就是我这样拉满」：
/// 阈值清理开、阈值取上限 95%、固定间隔清理开、间隔取上限 240 分钟、低优先级待命页清理开。
/// 这些默认值只在**配置文件里没有对应键**时生效；已经有 config.json 的机器读的是文件里的值。
/// </remarks>
public sealed record UiSettings
{
    public IReadOnlyList<string> UserWhitelist { get; init; } = Array.Empty<string>();
    public bool ThresholdEnabled { get; init; } = true;
    public int ThresholdPercent { get; init; } = MemoryCleanOptions.DefaultThresholdPercent;
    public bool IntervalEnabled { get; init; } = true;
    public int IntervalMinutes { get; init; } = MemoryCleanOptions.DefaultIntervalMinutes;
    public bool PurgeLowPriorityStandby { get; init; } = true;
    public string LogLevel { get; init; } = nameof(Fb.Core.LogLevel.Info);

    /// <summary>上次退出时引擎是否开着 —— 用户要求的「记忆运行总开关」。</summary>
    /// <remarks>
    /// 这里记的是**用户的意图**，不是物理状态：退出程序时照旧会把所有改动恢复原状，
    /// 但这个值保持 true，于是下次启动（包括开机自启）会按上次的档位自动重新开启。
    /// 只有用户在主窗口点「关闭并恢复」才算明确表示「我不要了」，那时才置 false。
    /// </remarks>
    public bool EngineEnabled { get; init; }

    /// <summary>上次使用的档位（<c>Light</c> / <c>Standard</c> / <c>Extreme</c>），自动恢复时用。</summary>
    public string EngineTier { get; init; } = "Standard";

    /// <summary>开机自启开关的用户意图（是否开着）。持久化，供设置页回显与启动自愈使用。</summary>
    /// <remarks>
    /// <b>为什么必须持久化。</b>v1.2.36 及更早的版本，开关状态不落盘，只由三处通道反推
    /// （<c>IsAutoStartEnabled()</c>）。通道被整体清空（重装/升级时卸载器删除、或外部清理）后，
    /// 程序就把自启当成"关着"，自愈不再重建，用户的开机自启静默失效——2026-12-29 本机实测如此。
    /// 现在意图单独落盘：<c>AutoStartEnabledKeyPresent</c> 为 false 表示旧 config（还没有这个键），
    /// 启动时由 <c>App.OnStartup</c> 用通道反推一次并落盘（一次性迁移），之后意图为准。
    /// </remarks>
    public bool AutoStartEnabled { get; init; }

    /// <summary>config 里是否真的写了 <c>autoStartEnabled</c> 键。false = 旧版本配置，需要一次性迁移。</summary>
    public bool AutoStartEnabledKeyPresent { get; init; }

    /// <summary>
    /// 开机自启是否走「管理员权限」档：true 时只写登录计划任务、且任务用
    /// <c>TASK_RUNLEVEL_HIGHEST</c>（登录时静默提权，不弹 UAC）；false 时写三处通道、任务用最低权限。
    /// </summary>
    /// <remarks>
    /// 为什么需要这一档：exe 一旦被勾上「以管理员身份运行」（注册表
    /// <c>HKCU\...\AppCompatFlags\Layers</c> 里的 <c>~ RUNASADMIN</c>），explorer 拉起 Run 项和
    /// 启动文件夹快捷方式时都要提权，登录时没人点 UAC 就等于没自启；而计划任务用最高权限运行时
    /// 由 Task Scheduler 直接发高权限令牌，全程不弹框。
    /// </remarks>
    public bool AutoStartRunAsAdmin { get; init; }

    /// <summary>
    /// 是否自动跳过「前台抖动源」（v1.2.21，默认开）。
    /// </summary>
    /// <remarks>
    /// 有些常驻程序每隔几秒把自己顶成前台又退回去（互联工具、远程桌面、带隐藏窗口的 Electron 应用）。
    /// 每顶一次，引擎就要压制新前台、降回旧前台，一次切换写 6 条 FlushFileBuffers 记录。
    /// 开启后按**行为**（不是进程名）把它们认出来并整段跳过，换台电脑、换成别的同类软件一样生效。
    /// 有键鼠输入时不判定，避免把用户自己 Alt+Tab 误判成抖动。
    /// </remarks>
    public bool AutoSkipJitter { get; init; } = true;

    /// <summary>
    /// 主题档位：<c>"System"</c>（默认，跟随系统）/ <c>"Dark"</c> / <c>"Light"</c>。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 存字符串而不是枚举，与隔壁 <see cref="EngineTier"/> 的既有风格一致（那个也存
    /// <c>"Light"</c>/<c>"Standard"</c>/<c>"Extreme"</c>）。字符串在 config.json 里肉眼可读、可手改，
    /// 也避免了"加一个新枚举值就把旧文件读崩"的风险。
    /// </para>
    /// <para>
    /// <b>向后兼容</b>：这个键在旧 config.json 里不存在。<see cref="UiSettingsStore.ReadFromDisk"/>
    /// 用 <c>ReadString(ui, "themeMode", "System")</c> 读 —— 缺键时取默认值 <c>"System"</c>，
    /// 不会抛异常、也不会顺手把用户其它设置重置掉。写入侧只在 <c>Update</c> 真正被调用时才整段重写
    /// <c>ui</c>，因此"只是打开程序看一眼"不会给配置文件添乱。
    /// </para>
    /// </remarks>
    public string ThemeMode { get; init; } = nameof(Fb.Core.Theming.ThemeMode.System);

    public AutoCleanSettings ToAutoClean() => new(
        ThresholdEnabled,
        Math.Clamp(ThresholdPercent, MemoryCleanOptions.MinThresholdPercent, MemoryCleanOptions.MaxThresholdPercent),
        IntervalEnabled,
        Math.Clamp(IntervalMinutes, MemoryCleanOptions.MinIntervalMinutes, MemoryCleanOptions.MaxIntervalMinutes),
        PurgeLowPriorityStandby);
}

/// <summary>
/// 读写 <c>%LOCALAPPDATA%\ForegroundBooster\config.json</c> 的 <c>ui</c> 段。
/// 与 <see cref="MemoryCleanConfigStore"/> 共用同一个文件，但只改自己那一段（T7 §5.4 的约定）。
/// </summary>
public sealed class UiSettingsStore
{
    public const string SectionName = "ui";

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    private readonly object _gate = new();
    private readonly string _filePath;
    private UiSettings _current = new();

    public UiSettingsStore(string? filePath = null) => _filePath = filePath ?? MemoryCleanConfigStore.DefaultFilePath;

    public string FilePath => _filePath;

    /// <summary>线程安全快照（自动清理定时器会从后台线程读）。</summary>
    public UiSettings Current => Volatile.Read(ref _current);

    public UiSettings Reload()
    {
        var loaded = ReadFromDisk();
        Volatile.Write(ref _current, loaded);
        return loaded;
    }

    /// <summary>改一段再落盘；写失败不抛到 UI，返回 false 让调用方提示。</summary>
    public bool Update(Func<UiSettings, UiSettings> mutate)
    {
        lock (_gate)
        {
            var next = mutate(Current);
            if (!WriteToDisk(next))
            {
                return false;
            }

            Volatile.Write(ref _current, next);
            return true;
        }
    }

    private UiSettings ReadFromDisk()
    {
        try
        {
            if (!File.Exists(_filePath))
            {
                return new UiSettings();
            }

            var text = File.ReadAllText(_filePath);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new UiSettings();
            }

            var root = JsonNode.Parse(text, nodeOptions: null, documentOptions: ReadOptions) as JsonObject;
            if (root?[SectionName] is not JsonObject ui)
            {
                return new UiSettings();
            }

            return new UiSettings
            {
                UserWhitelist = ReadStringArray(ui, "userWhitelist"),
                ThresholdEnabled = ReadBool(ui, "thresholdEnabled", fallback: true),
                ThresholdPercent = ReadInt(ui, "thresholdPercent", MemoryCleanOptions.DefaultThresholdPercent),
                IntervalEnabled = ReadBool(ui, "intervalEnabled", fallback: true),
                IntervalMinutes = ReadInt(ui, "intervalMinutes", MemoryCleanOptions.DefaultIntervalMinutes),
                // T38：固定启用（用户要求"去掉这个选项、默认启用"）——不再回读旧配置，
                // 所以以前把它关掉的机器这次也会一并启用；写入侧仍会写这个键（兼容旧版本读回）。
                PurgeLowPriorityStandby = true,
                LogLevel = ReadString(ui, "logLevel", nameof(Fb.Core.LogLevel.Info)),
                EngineEnabled = ReadBool(ui, "engineEnabled"),
                EngineTier = ReadString(ui, "engineTier", "Standard"),
                AutoStartRunAsAdmin = ReadBool(ui, "autoStartRunAsAdmin"),
                AutoStartEnabled = ReadBool(ui, "autoStartEnabled"),
                AutoStartEnabledKeyPresent = ui["autoStartEnabled"] is not null,
                AutoSkipJitter = ReadBool(ui, "autoSkipJitter", fallback: true),
                // T8：旧 config.json 没有这个键时取默认值 "System"（跟随系统）。
                ThemeMode = ReadString(ui, "themeMode", nameof(Fb.Core.Theming.ThemeMode.System)),
            };
        }
        catch (Exception)
        {
            // 配置坏了就用默认值，不让 UI 起不来。
            return new UiSettings();
        }
    }

    private bool WriteToDisk(UiSettings settings)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                JsonObject root;
                if (File.Exists(_filePath))
                {
                    var text = File.ReadAllText(_filePath);
                    root = string.IsNullOrWhiteSpace(text)
                        ? new JsonObject()
                        : JsonNode.Parse(text, nodeOptions: null, documentOptions: ReadOptions) as JsonObject ?? new JsonObject();
                }
                else
                {
                    var dir = Path.GetDirectoryName(_filePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    root = new JsonObject();
                }

                var ui = new JsonObject
                {
                    ["userWhitelist"] = new JsonArray(settings.UserWhitelist
                        .Select(static name => (JsonNode?)JsonValue.Create(name))
                        .ToArray()),
                    ["thresholdEnabled"] = settings.ThresholdEnabled,
                    ["thresholdPercent"] = settings.ThresholdPercent,
                    ["intervalEnabled"] = settings.IntervalEnabled,
                    ["intervalMinutes"] = settings.IntervalMinutes,
                    ["purgeLowPriorityStandby"] = settings.PurgeLowPriorityStandby,
                    ["logLevel"] = settings.LogLevel,
                    ["engineEnabled"] = settings.EngineEnabled,
                    ["engineTier"] = settings.EngineTier,
                    ["autoStartRunAsAdmin"] = settings.AutoStartRunAsAdmin,
                    ["autoStartEnabled"] = settings.AutoStartEnabled,
                    ["autoSkipJitter"] = settings.AutoSkipJitter,
                    ["themeMode"] = settings.ThemeMode,
                };

                root[SectionName] = ui;

                var temp = _filePath + ".tmp";
                File.WriteAllText(temp, root.ToJsonString(WriteOptions));
                File.Move(temp, _filePath, overwrite: true);
                return true;
            }
            catch (IOException)
            {
                Thread.Sleep(40);
            }
            catch (UnauthorizedAccessException)
            {
                return false;
            }
        }

        return false;
    }

    private static IReadOnlyList<string> ReadStringArray(JsonObject obj, string name)
    {
        if (obj[name] is not JsonArray array)
        {
            return Array.Empty<string>();
        }

        var list = new List<string>(array.Count);
        foreach (var item in array)
        {
            var value = item?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(value))
            {
                list.Add(value.Trim());
            }
        }

        return list;
    }

    private static bool ReadBool(JsonObject obj, string name) => ReadBool(obj, name, fallback: false);

    private static bool ReadBool(JsonObject obj, string name, bool fallback)
        => obj[name]?.GetValue<bool>() ?? fallback;

    private static int ReadInt(JsonObject obj, string name, int fallback)
        => obj[name]?.GetValue<int>() ?? fallback;

    private static string ReadString(JsonObject obj, string name, string fallback)
        => obj[name]?.GetValue<string>() ?? fallback;
}
