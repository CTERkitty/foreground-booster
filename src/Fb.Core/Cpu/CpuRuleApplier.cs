namespace Fb.Core;

/// <summary>
/// 把「自定义规则」叠加到档位规则上（T14 的"自定义优先"就实现在这里）。
///
/// <para>
/// <b>为什么是"改写"而不是"追加"。</b>一个进程的 <c>PolicyDecision.Actions</c> 是
/// <see cref="ActionApplier"/> 会**逐条落地**的清单：档位说"后台压制 EcoQoS"、
/// 自定义规则说"这个程序不该被压制"，如果两条都留在清单里，落地器就会先压制、
/// 再解除，中间那一瞬间进程真的被限速过，而且第一条的读回校验还会报 mismatch。
/// 所以命中自定义规则时，档位那条 <see cref="ProcessField.PowerThrottling"/> 被**替换**掉，
/// 不是再补一条。
/// </para>
///
/// <para>
/// <b>因此"切档位不冲掉用户规则"是结构性成立的</b>：任何档位的落地都必须经过
/// <see cref="PolicyEngine.Decide"/>，而 <c>Decide</c> 在命中规则时统一走这里改写。
/// 不存在"某条档位路径绕过了改写"的可能 —— 除非它不走 <c>Decide</c>，那它本来也拿不到规则。
/// </para>
///
/// <para>
/// <b>两条生效范围的区别（用户 2026-12-04 的分项裁决）：</b>
/// <list type="bullet">
///   <item>运行核心（亲和性）：**无条件生效**，不分前后台。这正是"给指定程序固定核心"的意义所在。</item>
///   <item>效率模式（EcoQoS）：**仅后台生效**，切到前台**自动解除**（用户原话「切到前台就不用运行效率模式」）。</item>
/// </list>
/// 这里的 <paramref name="role"/> 就是"这个进程现在是前台还是后台"，由
/// <see cref="PolicyEngine.Decide"/> 的调用方（前台切换事件 / 全量决策）给出，
/// 所以"仅后台生效"是**事件驱动**的：只有前后台真的变了才会重新算一遍，没有轮询。
/// </para>
/// </summary>
public static class CpuRuleApplier
{
    /// <summary>自定义规则产出的规则，其 <c>Reason</c> 一律带这个前缀（便于日志与 UI 区分来源）。</summary>
    public const string ReasonPrefix = "cpu-rule:";

    /// <summary>这条规则是不是自定义规则产出的（而不是档位规则）。</summary>
    public static bool IsCustomRuleAction(PolicyFieldRule rule) =>
        rule.Reason.StartsWith(ReasonPrefix, StringComparison.Ordinal);

    /// <summary>
    /// 完整改写：档位规则 + 自定义规则 → 真正要落地的规则表。
    /// <paramref name="rule"/> 为 null 时**逐字返回** <paramref name="baseRules"/>（同一引用），
    /// 保证"没有命中规则"的进程走的是与改造前完全相同的路径。
    /// </summary>
    public static IReadOnlyList<PolicyFieldRule> Rewrite(
        CpuRule? rule,
        PolicyRole role,
        IReadOnlyList<PolicyFieldRule> baseRules)
    {
        ArgumentNullException.ThrowIfNull(baseRules);

        if (rule is null)
        {
            return baseRules;
        }

        var tierPowerRule = FindPowerThrottlingRule(baseRules);

        // 注意写法：不能写 `tierPowerRule?.Value.ThrottlingStateMask != 0` ——
        // 那在"档位根本没有 EcoQoS 规则"时是 `null != (uint?)0`，结果是 **true**，
        // 于是会无中生有地给轻档后台补一条"解除"，把本来不动的字段动了一遍。
        var tierWantsThrottle = tierPowerRule is { } tierPower
                                && tierPower.Value.ThrottlingStateMask != 0;

        // 自定义规则对 EcoQoS 的目标值：
        //   · 开了效率模式 → 后台压制 / 前台解除（两项都由规则说话，不再看档位）
        //   · 没开效率模式 → 只有档位本来就想压制时才改写为"解除"；
        //     档位本来就不动 EcoQoS 时**不无中生有**（比如轻档后台只有一条降优先级规则，
        //     我们不该因为用户配了核心就把它的 EcoQoS 也动一遍）。
        FieldValue? ecoValue = null;
        string? ecoReason = null;

        if (rule.Eco)
        {
            ecoValue = role == PolicyRole.Background
                ? FieldValue.FromPowerThrottling(PolicyProfile.EcoQosStateMask, 1u)
                : FieldValue.FromPowerThrottling(0u, 0u);
            ecoReason = role == PolicyRole.Background
                ? Reason(rule, "eco=on", "自定义规则·后台开启效率模式")
                : Reason(rule, "eco=released", "自定义规则·前台自动解除效率模式");
        }
        else if (tierWantsThrottle)
        {
            ecoValue = FieldValue.FromPowerThrottling(0u, 0u);
            ecoReason = Reason(rule, "eco=off-wins", "自定义规则优先：该程序不受效率模式限制，覆盖档位压制");
        }

        var result = new List<PolicyFieldRule>(baseRules.Count + 2);

        foreach (var baseRule in baseRules)
        {
            if (baseRule.Field == ProcessField.PowerThrottling)
            {
                // 只在**原位置**替换，保持规则表顺序稳定（落地顺序与日志顺序都跟着稳定）。
                result.Add(ecoValue is { } replaced
                    ? new PolicyFieldRule(ProcessField.PowerThrottling, replaced, ecoReason!)
                    : baseRule);
                continue;
            }

            result.Add(baseRule);
        }

        if (ecoValue is { } appended && tierPowerRule is null)
        {
            // 档位本来没有 EcoQoS 规则，但自定义规则明确要求（例如轻档 + 后台要效率模式）。
            result.Add(new PolicyFieldRule(ProcessField.PowerThrottling, appended, ecoReason!));
        }

        // ---- 运行核心：无条件生效，永远排在最后 ----
        if (rule.HasCores)
        {
            result.Add(new PolicyFieldRule(
                ProcessField.AffinityMask,
                FieldValue.FromAffinityMask(rule.AffinityMask),
                Reason(rule, "affinity=0x" + rule.AffinityMask.ToString("X"), "自定义规则·运行核心（无条件生效，不分前后台）")));
        }

        return result;
    }

    /// <summary>命中规则时的决策说明（进 UI 的"为什么这么改"与 journal 的 context）。</summary>
    public static string Describe(CpuRule rule, PolicyRole role)
    {
        string eco;
        if (!rule.Eco)
        {
            eco = "不受效率模式限制（覆盖档位压制）";
        }
        else
        {
            eco = role == PolicyRole.Background ? "后台开启效率模式" : "前台自动解除效率模式";
        }

        return "自定义规则「" + rule.Name + "」优先：运行核心 = " + rule.CoresText
               + "（无条件生效）；效率模式 = " + eco;
    }

    private static PolicyFieldRule? FindPowerThrottlingRule(IReadOnlyList<PolicyFieldRule> rules)
    {
        foreach (var rule in rules)
        {
            if (rule.Field == ProcessField.PowerThrottling)
            {
                return rule;
            }
        }

        return null;
    }

    private static string Reason(CpuRule rule, string token, string text) =>
        ReasonPrefix + rule.Name + ":" + token + " (" + text + ")";
}
