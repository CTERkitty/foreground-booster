using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fb.Core;

/// <summary>config.json 里 <c>memClean</c> 段的读取结果。</summary>
/// <param name="Options">清理参数（怎么剪：阈值 / 候选上限 / 门禁阈值）。</param>
/// <param name="LastRunUtc">上次**真实**清理时间（运行状态，三条路径共享）。</param>
/// <param name="Notes">读取过程中的说明（缺字段、坏 JSON 等）。</param>
/// <param name="AfterGame">
/// M5 事件驱动路径的两个时间参数（<c>afterGameDelayMinutes</c> / <c>afterGameMinIntervalMinutes</c>）。
/// 与 <paramref name="Options"/> 分开存：前者是"什么时候清"，后者是"怎么清"。
/// </param>
public sealed record MemoryCleanConfig(
    MemoryCleanOptions Options,
    DateTime? LastRunUtc,
    IReadOnlyList<string> Notes,
    AfterGameCleanSettings AfterGame)
{
    /// <summary>兼容 M5 之前的 3 参构造（事件参数取默认值）。</summary>
    public MemoryCleanConfig(MemoryCleanOptions options, DateTime? lastRunUtc, IReadOnlyList<string> notes)
        : this(options, lastRunUtc, notes, AfterGameCleanSettings.Default)
    {
    }

    public static MemoryCleanConfig Default { get; } =
        new(MemoryCleanOptions.Default, null, Array.Empty<string>(), AfterGameCleanSettings.Default);
}

/// <summary>
/// <c>%LOCALAPPDATA%\ForegroundBooster\config.json</c> 的<b>局部</b>读写器：只碰
/// <c>memClean</c> 这一个对象，文件里其他模块的字段原样保留。
///
/// <para>规则（任务书）：字段名稳定、可手改、缺字段走默认值、**不覆盖其他模块字段**。</para>
///
/// <para>
/// 实现方式：整份文件读成 <see cref="JsonNode"/>，只重写 <c>memClean</c> 子树，其余节点
/// （包括我们不认识的字段）原封不动写回。坏 JSON 不静默丢弃——先备份成
/// <c>config.json.broken-&lt;时间戳&gt;</c> 再写新内容，并把这件事记进 <see cref="MemoryCleanConfig.Notes"/>。
/// </para>
///
/// <para>
/// **冷却期不在这个文件里**：它是 <see cref="MemoryCleanScheduler.CooldownMinutes"/> 常量。
/// 这里出现的 <c>lastRunUtc</c> 是**运行状态**（上次真实清理的时间），不是可配置的冷却期参数；
/// 没有它，两次独立的 CLI 进程之间就不可能共享冷却窗口。
/// </para>
/// </summary>
public sealed class MemoryCleanConfigStore
{
    public const string SectionName = "memClean";

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
    };

    public MemoryCleanConfigStore(string? filePath = null) =>
        FilePath = string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath : filePath!;

    public static string DefaultDirectory => SnapshotPaths.AppDataDirectory;

    public static string DefaultFilePath => Path.Combine(DefaultDirectory, "config.json");

    public string FilePath { get; }

    /// <summary>读配置。永不为"文件不存在"报错——那就是"全默认"。</summary>
    public MemoryCleanConfig Load()
    {
        var notes = new List<string>();

        if (!File.Exists(FilePath))
        {
            notes.Add("config-missing: using defaults");
            return new MemoryCleanConfig(MemoryCleanOptions.Default, null, notes);
        }

        string text;
        try
        {
            text = File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notes.Add("config-unreadable: " + ex.GetType().Name);
            return new MemoryCleanConfig(MemoryCleanOptions.Default, null, notes);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            notes.Add("config-empty: using defaults");
            return new MemoryCleanConfig(MemoryCleanOptions.Default, null, notes);
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            notes.Add("config-invalid-json: " + ex.Message);
            return new MemoryCleanConfig(MemoryCleanOptions.Default, null, notes);
        }

        if (root is not JsonObject obj)
        {
            notes.Add("config-not-an-object: using defaults");
            return new MemoryCleanConfig(MemoryCleanOptions.Default, null, notes);
        }

        if (obj[SectionName] is not JsonObject section)
        {
            notes.Add("memClean-section-missing: using defaults");
            return new MemoryCleanConfig(MemoryCleanOptions.Default, null, notes);
        }

        var options = new MemoryCleanOptions
        {
            ThresholdMb = ReadInt(section, "thresholdMb", MemoryCleanOptions.DefaultThresholdMb, notes),
            IdleMinutes = ReadInt(section, "idleMinutes", MemoryCleanOptions.DefaultIdleMinutes, notes),
            MaxProcesses = ReadInt(section, "maxProcesses", MemoryCleanOptions.DefaultMaxProcesses, notes),
            ThresholdPercent = ReadInt(section, "thresholdPercent", MemoryCleanOptions.DefaultThresholdPercent, notes),
            IntervalMinutes = ReadInt(section, "intervalMinutes", MemoryCleanOptions.DefaultIntervalMinutes, notes),

            // T9 空闲门禁：字段缺失一律走默认值（老配置不用手改就能升级）。
            IdleCpuPercent = ReadInt(section, "idleCpuPercent", MemoryCleanOptions.DefaultIdleCpuPercent, notes),
            IdleInputMinutes = ReadInt(section, "idleInputMinutes", MemoryCleanOptions.DefaultIdleInputMinutes, notes),
        };

        var lastRun = ReadDate(section, "lastRunUtc", notes);

        // M5（事件驱动路径）：两个字段缺失一律走默认值（10 / 30 分钟），老配置不用手改就能升级。
        var afterGame = ReadAfterGame(section, notes);

        return new MemoryCleanConfig(options.Clamped(), lastRun, notes, afterGame);
    }

    /// <summary>读 <c>memClean</c> 段里事件驱动路径的两个时间参数（缺字段 = 默认值）。</summary>
    private static AfterGameCleanSettings ReadAfterGame(JsonObject section, List<string> notes) =>
        new AfterGameCleanSettings
        {
            DelayMinutes = ReadInt(section, "afterGameDelayMinutes", AfterGameCleanSettings.DefaultDelayMinutes, notes),
            MinIntervalMinutes = ReadInt(section, "afterGameMinIntervalMinutes", AfterGameCleanSettings.DefaultMinIntervalMinutes, notes),
        }.Clamped();

    /// <summary>
    /// 只重写 <c>memClean</c> 段：参数 + <paramref name="lastRunUtc"/> + 事件驱动路径的两个时间参数
    /// （后两者为 null 时保留文件里的现值，没有则写默认值）。其他顶层字段与其他 <c>memClean</c> 子字段原样保留。
    /// </summary>
    public void Save(MemoryCleanOptions options, DateTime? lastRunUtc) =>
        Save(options, lastRunUtc, afterGame: null);

    /// <summary>重载：显式给出事件驱动路径的两个时间参数。</summary>
    public void Save(MemoryCleanOptions options, DateTime? lastRunUtc, AfterGameCleanSettings? afterGame)
    {
        var obj = ReadRootForWrite();
        var section = obj[SectionName] as JsonObject ?? new JsonObject();
        obj[SectionName] = section;

        section["thresholdMb"] = options.ThresholdMb;
        section["idleMinutes"] = options.IdleMinutes;
        section["maxProcesses"] = options.MaxProcesses;
        section["thresholdPercent"] = options.ThresholdPercent;
        section["intervalMinutes"] = options.IntervalMinutes;
        section["idleCpuPercent"] = options.IdleCpuPercent;
        section["idleInputMinutes"] = options.IdleInputMinutes;
        section["lastRunUtc"] = lastRunUtc?.ToString("o", CultureInfo.InvariantCulture);

        // afterGame* 总是写：用户要能在 config.json 里看见并手改这两个数，
        // 而"看见"不该依赖他先打开过设置页（写别的字段时顺手把默认值落下去）。
        var after = (afterGame ?? ReadAfterGame(section, new List<string>())).Clamped();
        section["afterGameDelayMinutes"] = after.DelayMinutes;
        section["afterGameMinIntervalMinutes"] = after.MinIntervalMinutes;

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath) ?? DefaultDirectory);

        // 先写临时文件再整体替换：中途崩掉不会留下半份 config.json。
        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, obj.ToJsonString(WriteOptions));
        File.Move(temp, FilePath, overwrite: true);
    }

    /// <summary>只更新 <c>lastRunUtc</c>，保留其他一切。</summary>
    public void SaveLastRunUtc(DateTime? lastRunUtc) => Save(LoadOptionsOrDefault(), lastRunUtc);

    private MemoryCleanOptions LoadOptionsOrDefault() => Load().Options;

    private JsonObject ReadRootForWrite()
    {
        if (!File.Exists(FilePath))
        {
            return new JsonObject();
        }

        try
        {
            var text = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(text))
            {
                return new JsonObject();
            }

            return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            // 坏文件：先备份再重写，绝不静默覆盖用户手改过的内容。
            var backup = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            try
            {
                File.Move(FilePath, backup, overwrite: true);
            }
            catch (IOException)
            {
                // 备份失败也不阻断写入：至少让配置可用。
            }

            return new JsonObject();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new JsonObject();
        }
    }

    private static int ReadInt(JsonObject section, string name, int fallback, List<string> notes)
    {
        if (section[name] is not JsonValue value)
        {
            return fallback;
        }

        if (value.TryGetValue<int>(out var number))
        {
            return number;
        }

        // 手改过的 "78"（字符串）也接受：配置是给人改的，不该因为多了引号就整段回落默认。
        if (value.TryGetValue<string>(out var text) &&
            int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            notes.Add($"{name} \"{text}\" -> {parsed}");
            return parsed;
        }

        notes.Add($"{name} not-an-int: using {fallback}");
        return fallback;
    }

    private static DateTime? ReadDate(JsonObject section, string name, List<string> notes)
    {
        if (section[name] is not JsonValue value)
        {
            return null;
        }

        if (value.TryGetValue<string>(out var text) &&
            DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed))
        {
            return parsed.Kind == DateTimeKind.Utc ? parsed : parsed.ToUniversalTime();
        }

        notes.Add($"{name} not-a-date: ignored");
        return null;
    }
}
