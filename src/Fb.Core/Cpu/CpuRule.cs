using System.Globalization;

namespace Fb.Core;

/// <summary>
/// 一条白名单规则：<c>{ 程序, 运行核心, 效率模式 }</c>（用户 2026-12-04 定稿的最终形态）。
///
/// <para>
/// <b>程序标识</b>用**进程名**（不带 <c>.exe</c>、<c>OrdinalIgnoreCase</c>），与既有的
/// 用户白名单（<c>UiSettings.UserWhitelist</c>）逐字一致 —— 两处都用
/// <c>ProcessSnapshot.Name</c>（Toolhelp32 给的名字，本来就不带扩展名），
/// 用一样的口径才不会出现"白名单认得出、规则认不出"这种玄学。
/// </para>
///
/// <para>
/// <b>存逻辑处理器索引而不是掩码</b>：config.json 是给人看的、可手改的。
/// <c>0x3F</c> 没人看得懂，<c>[0,1,2,3,4,5]</c> 谁都看得懂；而且索引在换台机器后
/// 仍然可读（掩码在另一台核数不同的机器上就是错的）。
/// </para>
/// </summary>
public sealed record CpuRule
{
    /// <summary>
    /// 单组亲和性掩码能表达的最大逻辑处理器数（<c>KAFFINITY</c> = <c>ULONG_PTR</c>）。
    /// 超过 64 个逻辑处理器的机器要走处理器组 API（<c>SetThreadGroupAffinity</c>），
    /// 本版不做（见 <see cref="AffinityMask"/> 的说明）。
    /// </summary>
    public const int MaxLogicalProcessors = 64;

    /// <summary>进程名（不带 <c>.exe</c>）。</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>指定的核心集合：**逻辑处理器索引**，升序去重。</summary>
    public IReadOnlyList<int> Cores { get; init; } = Array.Empty<int>();

    /// <summary>
    /// 效率模式（EcoQoS / <c>PowerThrottling</c>）。
    /// <para>
    /// true = 该程序在**后台**时压制、切到**前台自动解除**（用户原话「切到前台就不用运行效率模式」）。
    /// false = 不受效率模式限制：连档位原本要施加的压制也一并解除（自定义规则优先于档位）。
    /// </para>
    /// </summary>
    public bool Eco { get; init; }

    /// <summary>是否指定了核心。</summary>
    public bool HasCores => Cores.Count > 0;

    /// <summary>规则有没有实际内容（既没指定核心、也没开效率模式 = 空规则，不该落地）。</summary>
    public bool IsEmpty => !HasCores && !Eco;

    /// <summary>
    /// 亲和性掩码。
    /// <para>
    /// <b>只要有一个索引越界就返回 0</b> —— 0 不是"没有可用核心"，而是"这个集合表达不出来"，
    /// 由 <see cref="ProcessControl"/> 侧当作 not-supported 拒绝。**绝不静默截断**成一个
    /// 看似合法的子集掩码：那会把用户的"8 个核"悄悄变成"6 个核"，而且读回校验还会显示成功。
    /// </para>
    /// </summary>
    public ulong AffinityMask
    {
        get
        {
            var mask = 0UL;
            foreach (var core in Cores)
            {
                if (core is < 0 or >= MaxLogicalProcessors)
                {
                    return 0UL;
                }

                mask |= 1UL << core;
            }

            return mask;
        }
    }

    /// <summary>校验失败的原因；null = 合法。</summary>
    public string? ValidationError
    {
        get
        {
            if (string.IsNullOrWhiteSpace(Name))
            {
                return "程序名为空";
            }

            if (IsEmpty)
            {
                return "既没指定核心、也没开效率模式，这条规则不会产生任何效果";
            }

            foreach (var core in Cores)
            {
                if (core is < 0 or >= MaxLogicalProcessors)
                {
                    return "核心索引越界：" + core.ToString(CultureInfo.InvariantCulture)
                           + "（本版只支持 0–" + (MaxLogicalProcessors - 1) + "）";
                }
            }

            return null;
        }
    }

    /// <summary>是否合法（见 <see cref="ValidationError"/>）。</summary>
    public bool IsValid => ValidationError is null;

    /// <summary>核心集合的紧凑文本，如 <c>0–5</c>。</summary>
    public string CoresText => HasCores ? CpuCoreLayout.Compact(Cores) : "不限制";

    /// <summary>一行说明，进 UI 与日志。</summary>
    public string Describe() =>
        "「" + Name + "」运行核心 = " + CoresText + "（无条件生效）；效率模式 = "
        + (Eco ? "后台开启、前台自动解除" : "不受限（覆盖档位压制）");

    /// <summary>
    /// 把用户输入的程序名归一化成"不带目录、不带 <c>.exe</c>"的形式。
    /// 用户可能粘贴完整路径、也可能带上扩展名，两者都该认。
    /// </summary>
    public static string NormalizeName(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = raw.Trim().Trim('"');

        // 粘贴的是路径（含目录分隔符）时只取文件名。
        var separator = text.LastIndexOfAny(new[] { '\\', '/' });
        if (separator >= 0 && separator < text.Length - 1)
        {
            text = text[(separator + 1)..];
        }

        if (text.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^4];
        }

        return text.Trim();
    }

    /// <summary>
    /// 规范化构造：名字归一化、核心去重升序、越界索引**保留**（供后续如实报错，不悄悄丢掉）。
    /// 返回 null 表示连名字都没有（<paramref name="error"/> 给出原因）。
    /// </summary>
    public static CpuRule? TryCreate(string? name, IEnumerable<int>? cores, bool eco, out string? error)
    {
        var normalizedName = NormalizeName(name);
        if (string.IsNullOrEmpty(normalizedName))
        {
            error = "程序名不能为空";
            return null;
        }

        var rule = new CpuRule
        {
            Name = normalizedName,
            Cores = NormalizeCores(cores),
            Eco = eco,
        };

        error = rule.ValidationError;
        return error is null ? rule : null;
    }

    /// <summary>去重 + 升序；不做越界过滤（越界是错误，不是可以悄悄扔掉的噪声）。</summary>
    public static IReadOnlyList<int> NormalizeCores(IEnumerable<int>? cores)
    {
        if (cores is null)
        {
            return Array.Empty<int>();
        }

        var set = new SortedSet<int>();
        foreach (var core in cores)
        {
            set.Add(core);
        }

        return set.ToArray();
    }
}
