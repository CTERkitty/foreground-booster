namespace Fb.Core;

/// <summary>
/// 一份规则集：程序名（<c>OrdinalIgnoreCase</c>）→ <see cref="CpuRule"/>。
///
/// <para>
/// <b>空规则集必须让全系统行为与"没有这个功能"逐字一致</b>（用户裁决里的"不做开关、
/// 只做白名单"：白名单本身就是开关，清空即停用）。所以 <see cref="PolicyEngine.Decide"/>
/// 在 <see cref="IsEmpty"/> 时走的是改造前那条一模一样的代码路径。
/// </para>
/// </summary>
public sealed class CpuRuleSet
{
    private readonly Dictionary<string, CpuRule> _byName;

    /// <summary>空规则集（默认值，也是关掉整个功能的唯一方式）。</summary>
    public static CpuRuleSet Empty { get; } = new(Array.Empty<CpuRule>());

    public CpuRuleSet(IReadOnlyList<CpuRule>? rules)
    {
        _byName = new Dictionary<string, CpuRule>(StringComparer.OrdinalIgnoreCase);
        var list = new List<CpuRule>(rules?.Count ?? 0);

        foreach (var rule in rules ?? Array.Empty<CpuRule>())
        {
            if (rule is null)
            {
                continue;
            }

            var name = CpuRule.NormalizeName(rule.Name);
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            // 重名先到者胜：不覆盖、也不抛异常 —— config.json 是人手改的，
            // 手改出重名时"第一条算数、其余忽略"最好解释，且不会让整份配置失效。
            if (_byName.ContainsKey(name))
            {
                continue;
            }

            var normalized = rule with { Name = name, Cores = CpuRule.NormalizeCores(rule.Cores) };
            _byName[name] = normalized;
            list.Add(normalized);
        }

        Rules = list;
    }

    /// <summary>规则表，保持文件里/写入时的顺序（UI 与报告都按它显示）。</summary>
    public IReadOnlyList<CpuRule> Rules { get; }

    /// <summary>按序号取规则（顺序与 <see cref="Rules"/> 一致）。</summary>
    public CpuRule this[int index] => Rules[index];

    public int Count => Rules.Count;

    public bool IsEmpty => Rules.Count == 0;

    /// <summary>是否已有这个程序的规则（名字口径与匹配一致）。</summary>
    public bool Contains(string? name) =>
        _byName.ContainsKey(CpuRule.NormalizeName(name));

    /// <summary>按进程名取规则；没有则 null。名字按 <c>OrdinalIgnoreCase</c> 比（与用户白名单逐字一致）。</summary>
    public CpuRule? Match(string? processName)
    {
        var name = CpuRule.NormalizeName(processName);
        if (string.IsNullOrEmpty(name))
        {
            return null;
        }

        return _byName.TryGetValue(name, out var rule) ? rule : null;
    }

    /// <summary>整体说明，进日志/报告。</summary>
    public string Describe() => IsEmpty
        ? "无自定义规则（自定义规则集为空时，行为与未引入本功能时逐字一致）"
        : Count + " 条自定义规则：" + string.Join("；", Rules.Select(r => r.Describe()));
}
