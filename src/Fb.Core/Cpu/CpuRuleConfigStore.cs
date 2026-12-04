using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Fb.Core;

/// <summary>读取结果：规则集 + 读取过程中的说明（缺段、坏值等，照 <c>MemoryCleanConfig</c> 的既有风格）。</summary>
public sealed record CpuRuleLoadResult(CpuRuleSet RuleSet, IReadOnlyList<string> Notes);

/// <summary>
/// <c>%LOCALAPPDATA%\ForegroundBooster\config.json</c> 顶层 <c>cpuRules</c> 段的**局部**读写器。
///
/// <para>
/// 与 <see cref="MemoryCleanConfigStore"/>（<c>memClean</c> 段）和 <see cref="UiSettingsStore"/>
/// （<c>ui</c> 段）共用同一个文件，但**只重写自己那一段**：整份文件读成 <see cref="JsonNode"/>，
/// 只替换 <c>cpuRules</c> 子树，其余节点（包括我们不认识的段）原封不动写回。
/// 所以"旧 config.json 里没有 <c>cpuRules</c> 段"必须能正常加载（得到空规则集），
/// 且写回时不会动 <c>ui</c> / <c>memClean</c> 一个字节 —— 这是本文件的硬约束，有测试盯着。
/// </para>
///
/// <para>
/// 磁盘格式（顶层键，version 便于以后换格式）：
/// <code>
/// "cpuRules": {
///   "version": 1,
///   "rules": [ { "name": "notepad", "cores": [0,1,2,3], "eco": true } ]
/// }
/// </code>
/// 读取时也接受 <c>"cpuRules"</c> 直接就是数组的写法（手改退化版），少一种让人踩的坑。
/// </para>
/// </summary>
public sealed class CpuRuleConfigStore
{
    /// <summary>顶层段名。</summary>
    public const string SectionName = "cpuRules";

    private const int CurrentVersion = 1;

    private static readonly JsonDocumentOptions ReadOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        // 显式给一个 resolver：.NET 8 的 JsonNode.ToJsonString(options) 会在写出前把 options
        // 标记为只读，而只读之后再去取 resolver 会比这个字段为 null 时抛
        // InvalidOperationException（"must specify a TypeInfoResolver setting before being
        // marked as read-only"）。显式指定之后这条路径不再依赖"谁先用到它"这种时序，
        // 也就不会出现"同一个文件在不同调用顺序下有时写得出来、有时写不出来"的怪现象。
        TypeInfoResolver = new DefaultJsonTypeInfoResolver(),
    };

    private readonly object _gate = new();

    public CpuRuleConfigStore(string? filePath = null) =>
        FilePath = string.IsNullOrWhiteSpace(filePath) ? DefaultFilePath : filePath!;

    /// <summary>与内存清理、UI 设置同一个文件（三处各管一段）。</summary>
    public static string DefaultFilePath => MemoryCleanConfigStore.DefaultFilePath;

    public string FilePath { get; }

    /// <summary>
    /// 读规则。缺段 / 空文件 / 坏 JSON 一律**降级成空规则集**并把原因放进 Notes，
    /// 永不抛异常、永不因此让程序起不来。
    /// </summary>
    public CpuRuleLoadResult Load()
    {
        var notes = new List<string>();

        if (!File.Exists(FilePath))
        {
            notes.Add("config-missing: cpuRules 按空规则集处理");
            return new CpuRuleLoadResult(CpuRuleSet.Empty, notes);
        }

        string text;
        try
        {
            text = File.ReadAllText(FilePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            notes.Add("config-unreadable(" + ex.GetType().Name + "): cpuRules 按空规则集处理");
            return new CpuRuleLoadResult(CpuRuleSet.Empty, notes);
        }

        if (string.IsNullOrWhiteSpace(text))
        {
            notes.Add("config-empty: cpuRules 按空规则集处理");
            return new CpuRuleLoadResult(CpuRuleSet.Empty, notes);
        }

        JsonNode? root;
        try
        {
            root = JsonNode.Parse(text, nodeOptions: null, documentOptions: ReadOptions);
        }
        catch (JsonException ex)
        {
            notes.Add("config-invalid-json(" + ex.Message + "): cpuRules 按空规则集处理");
            return new CpuRuleLoadResult(CpuRuleSet.Empty, notes);
        }

        if (root is not JsonObject obj)
        {
            notes.Add("config-not-an-object: cpuRules 按空规则集处理");
            return new CpuRuleLoadResult(CpuRuleSet.Empty, notes);
        }

        if (obj[SectionName] is null)
        {
            // 老配置的正常路径：段不存在 = 没有自定义规则 = 功能关闭。
            notes.Add("cpuRules-section-missing: 按空规则集处理（未改动 config.json 的其它段）");
            return new CpuRuleLoadResult(CpuRuleSet.Empty, notes);
        }

        var array = obj[SectionName] switch
        {
            JsonArray direct => direct,
            JsonObject section => section["rules"] as JsonArray,
            _ => null,
        };

        if (array is null)
        {
            notes.Add("cpuRules-section-unrecognized: 期望对象（含 rules 数组）或数组，按空规则集处理");
            return new CpuRuleLoadResult(CpuRuleSet.Empty, notes);
        }

        var rules = new List<CpuRule>(array.Count);
        for (var i = 0; i < array.Count; i++)
        {
            var rule = ReadRule(array[i], i, notes);
            if (rule is not null)
            {
                rules.Add(rule);
            }
        }

        var set = new CpuRuleSet(rules);

        // 越界索引**保留**（不静默截断）：如实告诉用户哪一条不合法，让他在 UI 上改掉；
        // 真正落地时 ProcessControl 会把它拒成 skipped:not-supported。
        foreach (var rule in set.Rules)
        {
            if (rule.ValidationError is { } error)
            {
                notes.Add("rule \"" + rule.Name + "\" 不合法：" + error);
            }
        }

        if (set.Count == 0 && array.Count > 0)
        {
            notes.Add("cpuRules 段里 " + array.Count + " 条全部无法解析，按空规则集处理");
        }

        return new CpuRuleLoadResult(set, notes);
    }

    /// <summary>
    /// 只重写顶层 <c>cpuRules</c> 段（<c>ui</c> / <c>memClean</c> / 我们不认识的段原样保留）。
    /// 写失败返回 false，不抛到 UI（与 <see cref="UiSettingsStore.Update"/> 的口径一致）。
    /// </summary>
    public bool Save(IReadOnlyList<CpuRule>? rules)
    {
        lock (_gate)
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                try
                {
                    var root = ReadRootForWrite();

                    var list = new JsonArray();
                    foreach (var rule in rules ?? Array.Empty<CpuRule>())
                    {
                        var cores = new JsonArray();
                        foreach (var core in CpuRule.NormalizeCores(rule.Cores))
                        {
                            cores.Add(core);
                        }

                        list.Add(new JsonObject
                        {
                            ["name"] = CpuRule.NormalizeName(rule.Name),
                            ["cores"] = cores,
                            ["eco"] = rule.Eco,
                        });
                    }

                    root[SectionName] = new JsonObject
                    {
                        ["version"] = CurrentVersion,
                        ["rules"] = list,
                    };

                    var dir = Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrEmpty(dir))
                    {
                        Directory.CreateDirectory(dir);
                    }

                    // 先写临时文件再整体替换：中途崩掉不会留下半份 config.json。
                    var temp = FilePath + ".tmp";
                    File.WriteAllText(temp, root.ToJsonString(WriteOptions));
                    File.Move(temp, FilePath, overwrite: true);
                    return true;
                }
                catch (IOException)
                {
                    Thread.Sleep(40);
                }
                catch (Exception ex) when (ex is UnauthorizedAccessException or NotSupportedException)
                {
                    return false;
                }
            }

            return false;
        }
    }

    private CpuRule? ReadRule(JsonNode? node, int index, List<string> notes)
    {
        if (node is not JsonObject obj)
        {
            notes.Add("rule[" + index.ToString(CultureInfo.InvariantCulture) + "]: 不是对象，已忽略");
            return null;
        }

        var rawName = obj["name"] is JsonValue nameValue && nameValue.TryGetValue<string>(out var name) ? name : null;
        var normalized = CpuRule.NormalizeName(rawName);
        if (string.IsNullOrEmpty(normalized))
        {
            notes.Add("rule[" + index.ToString(CultureInfo.InvariantCulture) + "]: name 缺失或为空，已忽略");
            return null;
        }

        return new CpuRule
        {
            Name = normalized,
            Cores = ReadCores(obj["cores"], index, notes),
            Eco = ReadBool(obj["eco"], fallback: false),
        };
    }

    private static IReadOnlyList<int> ReadCores(JsonNode? node, int index, List<string> notes)
    {
        if (node is null)
        {
            return Array.Empty<int>();
        }

        if (node is not JsonArray array)
        {
            notes.Add("rule[" + index.ToString(CultureInfo.InvariantCulture) + "].cores: 不是数组，按「未指定核心」处理");
            return Array.Empty<int>();
        }

        var list = new List<int>(array.Count);
        foreach (var item in array)
        {
            if (item is not JsonValue value)
            {
                notes.Add("rule[" + index.ToString(CultureInfo.InvariantCulture) + "].cores: 忽略非标量元素");
                continue;
            }

            if (value.TryGetValue<int>(out var number))
            {
                list.Add(number);
                continue;
            }

            // 手改过的 "3"（字符串）也认：配置是给人改的，不该因为多了引号就整条失效。
            if (value.TryGetValue<string>(out var text) &&
                int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            {
                list.Add(parsed);
                continue;
            }

            notes.Add("rule[" + index.ToString(CultureInfo.InvariantCulture) + "].cores: 忽略无法解析的元素");
        }

        return CpuRule.NormalizeCores(list);
    }

    private static bool ReadBool(JsonNode? node, bool fallback)
    {
        if (node is not JsonValue value)
        {
            return fallback;
        }

        if (value.TryGetValue<bool>(out var boolean))
        {
            return boolean;
        }

        if (value.TryGetValue<string>(out var text) && bool.TryParse(text, out var parsed))
        {
            return parsed;
        }

        return value.TryGetValue<int>(out var number) ? number != 0 : fallback;
    }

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

            return JsonNode.Parse(text, nodeOptions: null, documentOptions: ReadOptions) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            // 坏文件先备份再重写 —— 绝不静默覆盖用户手改过的内容（照 MemoryCleanConfigStore）。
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
}
