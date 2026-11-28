using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fb.Core.Power;

/// <summary>config.json 里 <c>powerScheme</c> 段的内容（全部可手改、缺字段走默认）。</summary>
public sealed class PowerSchemeConfig
{
    /// <summary>本程序认定/导入的方案 GUID（幂等键：下次直接按它查 /list，命中就不再 import）。</summary>
    public string? InstalledGuid { get; set; }

    /// <summary>该 GUID 对应的显示名（仅用于展示与日志）。</summary>
    public string? InstalledName { get; set; }

    /// <summary>true = 这条方案是**本程序 import** 出来的（恢复时可删）；false = 复用了系统里已存在的同名方案（不许删）。</summary>
    public bool ImportedByUs { get; set; }

    /// <summary>点「安装并启用」之前的活动方案 GUID（「恢复为操作前的方案」用它）。</summary>
    public string? PreviousActiveGuid { get; set; }

    public string? PreviousActiveName { get; set; }

    public string? PreviousActiveCapturedUtc { get; set; }

    public string? LastAppliedUtc { get; set; }

    public string? LastRestoredUtc { get; set; }
}

/// <summary>读 <c>powerScheme</c> 段的结果（读失败不抛，全部记进 Notes）。</summary>
public sealed record PowerSchemeConfigLoadResult(
    PowerSchemeConfig Config,
    bool FileExisted,
    bool SectionPresent,
    bool ParseFailed,
    IReadOnlyList<string> Notes);

/// <summary>
/// <c>%LOCALAPPDATA%\ForegroundBooster\config.json</c> 的**局部**读写器：只碰 <c>powerScheme</c> 这一个对象。
/// 与 <c>MemoryCleanConfigStore</c> 完全同构（T11 已确立的做法）：
/// 整份文件读成 <see cref="JsonNode"/>，只重写自己那段子树，其余字段（包括本模块不认识的
/// <c>otherModule.keepMe=42</c> 之类）原封不动写回；坏 JSON 先备份 <c>config.json.broken-&lt;时间戳&gt;</c> 再重建，
/// 绝不静默吞掉用户手改过的文件。
/// </summary>
public sealed class PowerSchemeConfigStore
{
    public const string SectionName = "powerScheme";

    // 中文方案名要能直接看懂，不写成 \uXXXX（对 JSON 语义无影响；本文件不是 HTML 场景）。
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JsonDefaults.Encoder,
    };

    public PowerSchemeConfigStore(string? filePath = null) =>
        FilePath = string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath : filePath!;

    public static string DefaultDirectory => SnapshotPaths.AppDataDirectory;

    public static string DefaultFilePath => Path.Combine(DefaultDirectory, "config.json");

    public string FilePath { get; }

    public PowerSchemeConfigLoadResult Load()
    {
        var notes = new List<string>();
        var config = new PowerSchemeConfig();

        if (!File.Exists(FilePath))
        {
            notes.Add("config-missing: using defaults");
            return new PowerSchemeConfigLoadResult(config, false, false, false, notes);
        }

        string text;
        try
        {
            text = File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notes.Add("config-unreadable: " + ex.GetType().Name);
            return new PowerSchemeConfigLoadResult(config, true, false, false, notes);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            notes.Add("config-empty: using defaults");
            return new PowerSchemeConfigLoadResult(config, true, false, false, notes);
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text);
        }
        catch (JsonException ex)
        {
            notes.Add("config-invalid-json: " + ex.Message);
            return new PowerSchemeConfigLoadResult(config, true, false, true, notes);
        }

        if (root is not JsonObject obj)
        {
            notes.Add("config-not-an-object: using defaults");
            return new PowerSchemeConfigLoadResult(config, true, false, false, notes);
        }

        if (obj[SectionName] is not JsonObject section)
        {
            notes.Add("powerScheme-section-missing: using defaults");
            return new PowerSchemeConfigLoadResult(config, true, false, false, notes);
        }

        config.InstalledGuid = ReadString(section, "installedGuid", notes)?.ToLowerInvariant();
        config.InstalledName = ReadString(section, "installedName", notes);
        config.ImportedByUs = ReadBool(section, "importedByUs", notes);
        config.PreviousActiveGuid = ReadString(section, "previousActiveGuid", notes)?.ToLowerInvariant();
        config.PreviousActiveName = ReadString(section, "previousActiveName", notes);
        config.PreviousActiveCapturedUtc = ReadString(section, "previousActiveCapturedUtc", notes);
        config.LastAppliedUtc = ReadString(section, "lastAppliedUtc", notes);
        config.LastRestoredUtc = ReadString(section, "lastRestoredUtc", notes);

        return new PowerSchemeConfigLoadResult(config, true, true, false, notes);
    }

    /// <summary>只重写 <c>powerScheme</c> 段；其余顶层/同级字段原样保留。</summary>
    public void Save(PowerSchemeConfig config)
    {
        var obj = ReadRootForWrite();
        var section = obj[SectionName] as JsonObject ?? new JsonObject();
        obj[SectionName] = section;

        WriteString(section, "installedGuid", config.InstalledGuid);
        WriteString(section, "installedName", config.InstalledName);
        section["importedByUs"] = config.ImportedByUs;
        WriteString(section, "previousActiveGuid", config.PreviousActiveGuid);
        WriteString(section, "previousActiveName", config.PreviousActiveName);
        WriteString(section, "previousActiveCapturedUtc", config.PreviousActiveCapturedUtc);
        WriteString(section, "lastAppliedUtc", config.LastAppliedUtc);
        WriteString(section, "lastRestoredUtc", config.LastRestoredUtc);

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath) ?? DefaultDirectory);

        var temp = FilePath + ".tmp";
        File.WriteAllText(temp, obj.ToJsonString(WriteOptions));
        File.Move(temp, FilePath, overwrite: true);
    }

    private JsonObject ReadRootForWrite()
    {
        if (!File.Exists(FilePath)) return new JsonObject();

        try
        {
            var text = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(text)) return new JsonObject();
            return JsonNode.Parse(text) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            var backup = FilePath + ".broken-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            try
            {
                File.Move(FilePath, backup, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 备份失败也不阻断写入：至少让新配置能落盘。
            }

            return new JsonObject();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new JsonObject();
        }
    }

    private static string? ReadString(JsonObject section, string name, List<string> notes)
    {
        if (section[name] is not JsonValue value) return null;
        if (value.TryGetValue<string>(out var text)) return string.IsNullOrWhiteSpace(text) ? null : text.Trim();

        notes.Add(name + ": not-a-string (ignored)");
        return null;
    }

    private static bool ReadBool(JsonObject section, string name, List<string> notes)
    {
        if (section[name] is not JsonValue value) return false;
        if (value.TryGetValue<bool>(out var flag)) return flag;

        // 手改成 "true" 也认。
        if (value.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed))
        {
            notes.Add(name + " \"" + text + "\" -> " + parsed);
            return parsed;
        }

        notes.Add(name + ": not-a-bool (false)");
        return false;
    }

    private static void WriteString(JsonObject section, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) section[name] = null;
        else section[name] = value;
    }
}
