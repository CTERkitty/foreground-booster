using System.Text;

namespace Fb.Core;

/// <summary>决策角色：这个进程是「当前前台」还是「后台」。</summary>
public enum PolicyRole
{
    Foreground = 0,
    Background = 1,
}

/// <summary>
/// 一条可解释的决策（T3 交付的核心数据结构，UI 与 jsonl 都从这里取文本）。
///
/// 三种状态：
/// * <see cref="HasWork"/> = true：有字段要写（<see cref="Actions"/> 非空且未 skip）。
/// * <see cref="IsSkipped"/> = true：不动这个进程，<see cref="SkipToken"/> 是稳定 token
///   （whitelist / system / anticheat / access-denied / out-of-scope / paused / self），
///   <see cref="SkipDetail"/> 是分类器给出的具体原因（如 "layer1:audiodg"、"session0"），
///   可直接作为 ISnapshotJournal.RecordSkip 的 reason 与 context。
/// * 两者都是 false：进程既不需要改也不是被禁（理论上只在规则表为空时出现）。
/// </summary>
public sealed record PolicyDecision
{
    /// <summary>策略作用对象（pid + 创建时间，防 PID 复用）。</summary>
    public ProcessTarget Target { get; init; }

    public int Pid => Target.Pid;

    public string? Name { get; init; }

    public string? Path { get; init; }

    public PolicyRole Role { get; init; }

    public PolicyTier Tier { get; init; }

    public ProcessClassification Classification { get; init; }

    /// <summary>分类器给出的 reason token（name:xxx / layer1:xxx / session0 ...）。</summary>
    public IReadOnlyList<string> ClassificationReasons { get; init; } = Array.Empty<string>();

    /// <summary>要写入的字段规则（已按档位展开，并在命中自定义规则时被改写）。</summary>
    public IReadOnlyList<PolicyFieldRule> Actions { get; init; } = Array.Empty<PolicyFieldRule>();

    /// <summary>
    /// 命中的自定义规则名（T14）；null = 没命中，这条决策走的是**纯档位路径**。
    /// <para>
    /// 给 UI 与日志一个"这条为什么被改写了"的锚点，也方便验收断言"空闲规则集时不出现"。
    /// </para>
    /// </summary>
    public string? CpuRule { get; init; }

    /// <summary>skip 的稳定 token；null 表示不 skip。</summary>
    public string? SkipToken { get; init; }

    /// <summary>skip 的具体原因（分类器 token / readErrors / 门控说明）。</summary>
    public string? SkipDetail { get; init; }

    /// <summary>人类可读的「为什么改 / 为什么不动」。</summary>
    public string Explanation { get; init; } = string.Empty;

    public bool IsSkipped => SkipToken is not null;

    /// <summary>还有活要干：需要写入的字段不为空，且没有被 skip。</summary>
    public bool HasWork => !IsSkipped && Actions.Count > 0;

    /// <summary>稳重的单行渲染，用于 watch 输出与日志。</summary>
    public string Describe()
    {
        var builder = new StringBuilder(160);
        builder.Append("pid=").Append(Pid);
        if (!string.IsNullOrEmpty(Name))
        {
            builder.Append(' ').Append(Name);
        }

        builder.Append(Role == PolicyRole.Foreground ? " [foreground]" : " [background]");

        if (IsSkipped)
        {
            builder.Append(" -> skip reason=").Append(SkipToken);
            if (!string.IsNullOrEmpty(SkipDetail))
            {
                builder.Append(" detail=").Append(SkipDetail);
            }

            return builder.ToString();
        }

        if (Actions.Count == 0)
        {
            builder.Append(" -> no-op（该档位无后台动作）");
            return builder.ToString();
        }

        builder.Append(" -> apply ");
        for (var i = 0; i < Actions.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(", ");
            }

            var rule = Actions[i];
            builder.Append(rule.Field.Name()).Append('=').Append(FieldValueText.Serialize(rule.Value));
        }

        return builder.ToString();
    }

    /// <summary>决策依据（写进 journal 的 context / verbose 行）。</summary>
    public string DescribeReason()
    {
        if (IsSkipped)
        {
            return $"skip:{SkipToken}" + (string.IsNullOrEmpty(SkipDetail) ? string.Empty : $"({SkipDetail})") + " — " + Explanation;
        }

        return Explanation;
    }
}
