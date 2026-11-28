using System.Text.RegularExpressions;

namespace Fb.Core.Power;

/// <summary>一个电源计划：GUID（小写）+ 显示名。</summary>
public sealed record PowerScheme(string Guid, string Name)
{
    public bool IsBuiltIn => string.Equals(Name, PowerSchemeKnownNames.BuiltIn, StringComparison.Ordinal);

    public override string ToString() => Name + " (" + Guid + ")";
}

/// <summary>本模块认识的名字：内嵌方案在系统里的显示名（来自 .pow 内部，实测）。</summary>
public static class PowerSchemeKnownNames
{
    public const string BuiltIn = "也许可能非常好用";
}

/// <summary>powercfg /getactivescheme 的解析结果。</summary>
public sealed record ActiveSchemeResult(bool Ok, PowerScheme? Active, PowerCfgResult Raw)
{
    public string? Guid => Active?.Guid;

    public string? Name => Active?.Name;
}

/// <summary>powercfg /list 的解析结果。</summary>
public sealed record SchemeListResult(bool Ok, IReadOnlyList<PowerScheme> Schemes, PowerCfgResult Raw)
{
    public PowerScheme? Find(string? guid)
    {
        if (string.IsNullOrWhiteSpace(guid)) return null;
        foreach (var scheme in Schemes)
        {
            if (string.Equals(scheme.Guid, guid, StringComparison.OrdinalIgnoreCase)) return scheme;
        }

        return null;
    }

    public IReadOnlyList<PowerScheme> FindByName(string name)
    {
        var hits = new List<PowerScheme>();
        foreach (var scheme in Schemes)
        {
            if (string.Equals(scheme.Name, name, StringComparison.Ordinal)) hits.Add(scheme);
        }

        return hits;
    }

    public int CountByName(string name) => FindByName(name).Count;
}

/// <summary>
/// 电源计划状态查询（只读）：解析 powercfg /getactivescheme 与 powercfg /list 的文本。
/// 解析规则来自本机实测输出：
///   "电源方案 GUID: &lt;guid&gt;  (&lt;名称&gt;)"，活动项行尾带 " *"。
/// </summary>
public static class PowerSchemeState
{
    private static readonly Regex GuidPattern = new(
        "[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>当前活动电源计划（只读，不写系统设置）。</summary>
    public static ActiveSchemeResult GetActiveScheme()
    {
        var raw = PowerCfgRunner.Run("/getactivescheme");
        if (!raw.Ok) return new ActiveSchemeResult(false, null, raw);

        var parsed = ParseActive(raw.StdOut);
        return new ActiveSchemeResult(parsed is not null, parsed, raw);
    }

    /// <summary>全部电源计划列表（只读）。</summary>
    public static SchemeListResult ListSchemes()
    {
        var raw = PowerCfgRunner.Run("/list");
        if (!raw.Ok) return new SchemeListResult(false, Array.Empty<PowerScheme>(), raw);

        return new SchemeListResult(true, ParseList(raw.StdOut), raw);
    }

    /// <summary>解析 /getactivescheme 输出的第一行（含 GUID）。</summary>
    public static PowerScheme? ParseActive(string text)
    {
        foreach (var line in SplitLines(text))
        {
            var match = GuidPattern.Match(line);
            if (!match.Success) continue;

            var name = ParseName(line, match.Index + match.Length);
            return new PowerScheme(match.Value.ToLowerInvariant(), name);
        }

        return null;
    }

    /// <summary>解析 /list 输出（按行，GUID 去重，保留出现顺序）。</summary>
    public static IReadOnlyList<PowerScheme> ParseList(string text)
    {
        var schemes = new List<PowerScheme>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in SplitLines(text))
        {
            var match = GuidPattern.Match(line);
            if (!match.Success) continue;

            var guid = match.Value.ToLowerInvariant();
            if (!seen.Add(guid)) continue;

            schemes.Add(new PowerScheme(guid, ParseName(line, match.Index + match.Length)));
        }

        return schemes;
    }

    /// <summary>取文本里第一个 GUID（小写），没有则 null。</summary>
    public static string? TryGetGuid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var match = GuidPattern.Match(text);
        return match.Success ? match.Value.ToLowerInvariant() : null;
    }

    private static IEnumerable<string> SplitLines(string text)
    {
        if (string.IsNullOrEmpty(text)) yield break;
        foreach (var rawLine in text.Split('\n'))
        {
            yield return rawLine.TrimEnd('\r');
        }
    }

    /// <summary>
    /// 从 GUID 之后的那段文本里取名称：去掉行尾活动标记 "*"，再取最后一个 "(...)" 的内层。
    /// 名称本身含括号时按最外层括号取（首 '(' 到末 ')'），不常见但不会崩。
    /// </summary>
    private static string ParseName(string line, int from)
    {
        if (from < 0 || from >= line.Length) return string.Empty;

        var rest = line[from..].Trim();
        rest = rest.TrimEnd('*').Trim();

        var open = rest.IndexOf('(');
        var close = rest.LastIndexOf(')');
        if (open >= 0 && close > open)
        {
            return rest.Substring(open + 1, close - open - 1).Trim();
        }

        return rest;
    }
}
