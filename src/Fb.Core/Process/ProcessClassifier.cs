namespace Fb.Core;

/// <summary>
/// Classifies a process into one of four buckets. This is the single source of truth for
/// "may this process be touched?" — every consumer (T3 policy engine, T4 restorer, T7 memory
/// cleaner) must call this instead of keeping its own name lists.
///
/// <para>
/// The three whitelist layers are transcribed verbatim from PLAN 3.4. Nothing was dropped.
/// Where PLAN names a *product* instead of an executable, the known executable name(s) are
/// listed as well (Wallpaper Engine ships wallpaper32.exe / wallpaper64.exe); the product
/// name itself is kept so the table still reads like PLAN 3.4.
/// </para>
///
/// <para>Decision order (first match wins):</para>
/// <list type="number">
///   <item>anti-cheat by own name,</item>
///   <item>anti-cheat by ancestor chain (PLAN 3.4 layer 2: "and all descendants").</item>
///   <item>session 0 (services session) => system,</item>
///   <item>IsProcessCritical => system,</item>
///   <item>layer 1 system / audio / compositor names => whitelist,</item>
///   <item>layer 3 coexistence tools => whitelist,</item>
///   <item>core component under %SystemRoot%\System32 => system,</item>
///   <item>otherwise normal.</item>
/// </list>
/// Session 0 and IsProcessCritical are checked before the layer-1 table on purpose: an
/// audiodg living in session 0 is reported as system (also a never-touch class), which is
/// what PLAN 3.4's "system process supplement" asks for.
/// </summary>
public static class ProcessClassifier
{
    /// <summary>PLAN 3.4 layer 1 — system, audio, compositor, Defender, GPU driver layer.</summary>
    public static readonly IReadOnlySet<string> Layer1SystemAudioCompositor = new HashSet<string>(StringComparer.Ordinal)
    {
        // Kernel pseudo-processes (Toolhelp32 reports them with these names).
        "system",
        "idle",
        "registry",
        // Session-critical Windows components.
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "winlogon",
        "logonui",
        "sihost",
        // Desktop compositor: throttling it means dropped frames on every fullscreen app.
        "dwm",
        // Audio engine: throttling it means crackling/dropouts.
        "audiodg",
        // Shell: PLAN says "optional light tier, untouched by default".
        "explorer",
        // Defender: throttling it causes false positives and self-recovery churn.
        "msmpeng",
        "securityhealthservice",
        // GPU driver containers (NVIDIA).
        "nvcontainer",
        "nvdisplay.container",
    };

    /// <summary>PLAN 3.4 layer 2 — anti-cheat / DRM: touching these means a ban or a BSOD.</summary>
    public static readonly IReadOnlySet<string> Layer2Anticheat = new HashSet<string>(StringComparer.Ordinal)
    {
        // Riot Vanguard
        "vgc",
        "vgk",
        // Easy Anti-Cheat
        "easyanticheat",
        "easyanticheat_eos",
        // BattlEye
        "beservice",
        "bedaisy",
    };

    /// <summary>Prefix matches for anti-cheat drivers/processes whose names carry a suffix (mhyprot2, mhyprot3...).</summary>
    public static readonly IReadOnlyList<string> Layer2AnticheatPrefixes = new[]
    {
        "mhyprot",
    };

    /// <summary>PLAN 3.4 layer 3 — coexistence tools that already run their own policy.</summary>
    /// <remarks>
    /// T31 起新增两组（用户 2026-12-09 要求）：远程控制 / 串流类与游戏加速器类——
    /// 它们都是对延迟极敏感的实时工具，被压制/剪工作集会直接破坏体验；
    /// 进程名一律小写、不带 .exe（与既有条目同格式）。**宁可少加不可错加**：
    /// 误加会让一个正常软件永远失去优化资格，所以只有进程名有把握的才进清单
    /// （如 "thunder" 是迅雷而不是雷神加速器，雷神实际进程名是 leigod 系，故不收 thunder）。
    /// </remarks>
    public static readonly IReadOnlySet<string> Layer3Coexistence = new HashSet<string>(StringComparer.Ordinal)
    {
        // Process Lasso: double-writing process rules makes both tools look broken.
        "processlasso",
        // Wallpaper Engine: has its own performance policy; PLAN asks for light tier only.
        "wallpaperengine",
        "wallpaper32",
        "wallpaper64",
        // Everything: indexing is throughput sensitive.
        "everything",

        // ---- 远程控制 / 远程协助 / 串流（T31）----
        "todesk",              // ToDesk 主程序
        "todesk_service",      // ToDesk 服务
        "sunloginclient",      // 向日葵远程
        "anydesk",
        "teamviewer",
        "teamviewer_service",
        "rustdesk",
        "parsec",              // Parsec 串流
        "moonlight",           // Moonlight 串流客户端
        "sunshine",            // Sunshine 串流服务端

        // ---- 游戏加速器（T31）----
        "uu",                  // 网易 UU 加速器主程序
        "uupro",               // UU Pro
        "leigod",              // 迅游 / 雷神加速器主程序（LeiGod 品牌）
        "leigod_service",
        "qiyou",               // 奇游加速器
    };

    /// <summary>
    /// Core System32 components treated as system when they live under %SystemRoot%\System32.
    /// PLAN 3.4 additionally requires a "Microsoft Windows" signer; the signature is not
    /// verified here (no WinVerifyTrust in T2 scope), so the list is kept to executables that
    /// cannot be replaced by a non-Microsoft binary in practice. See T2-REPORT.md.
    /// </summary>
    public static readonly IReadOnlySet<string> CoreSystem32Components = new HashSet<string>(StringComparer.Ordinal)
    {
        "system",
        "idle",
        "registry",
        "smss",
        "csrss",
        "wininit",
        "services",
        "lsass",
        "winlogon",
        "lsaiso",
        "svchost",
        "fontdrvhost",
        "dwm",
        "sihost",
        "logonui",
    };

    private static readonly string System32Prefix =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32") + Path.DirectorySeparatorChar;

    /// <summary>Classify every process in place. Needs the whole list to resolve ancestry.</summary>
    public static void ClassifyAll(IReadOnlyList<ProcessSnapshot> processes)
    {
        var byPid = new Dictionary<int, ProcessSnapshot>(processes.Count);
        foreach (var process in processes)
        {
            byPid[process.Pid] = process;
        }

        foreach (var process in processes)
        {
            var result = Classify(process, byPid);
            process.Classification = result.Classification;
            process.ClassifyReasons = result.Reasons;
        }
    }

    /// <summary>Classify a single process; <paramref name="byPid"/> may be null when ancestry is irrelevant.</summary>
    public static ClassificationResult Classify(
        ProcessSnapshot process,
        IReadOnlyDictionary<int, ProcessSnapshot>? byPid)
    {
        var reasons = new List<string>(2);
        var name = process.Name;

        if (IsAnticheatName(name))
        {
            reasons.Add($"name:{name}");
            return new ClassificationResult(ProcessClassification.Anticheat, reasons);
        }

        if (byPid is not null && FindAnticheatAncestor(process, byPid) is { } ancestor)
        {
            reasons.Add($"ancestor:{ancestor}");
            return new ClassificationResult(ProcessClassification.Anticheat, reasons);
        }

        // Read failure leaves SessionId at -1, which must never be treated as "session 0".
        if (process.SessionId == 0)
        {
            reasons.Add("session0");
            return new ClassificationResult(ProcessClassification.System, reasons);
        }

        if (process.IsCritical == true)
        {
            reasons.Add("critical");
            return new ClassificationResult(ProcessClassification.System, reasons);
        }

        if (Layer1SystemAudioCompositor.Contains(name))
        {
            reasons.Add($"layer1:{name}");
            if (string.Equals(name, "explorer", StringComparison.Ordinal))
            {
                reasons.Add("default-light-only");
            }

            return new ClassificationResult(ProcessClassification.Whitelist, reasons);
        }

        if (Layer3Coexistence.Contains(name))
        {
            reasons.Add($"layer3:{name}");
            return new ClassificationResult(ProcessClassification.Whitelist, reasons);
        }

        if (IsCoreSystem32Component(process))
        {
            reasons.Add($"system32-core:{name}");
            return new ClassificationResult(ProcessClassification.System, reasons);
        }

        return new ClassificationResult(ProcessClassification.Normal, reasons);
    }

    /// <summary>Only <see cref="ProcessClassification.Normal"/> processes may be modified.</summary>
    public static bool IsModifiable(ProcessClassification classification) =>
        classification == ProcessClassification.Normal;

    /// <summary>True for every class that must be skipped (whitelist / anti-cheat / system).</summary>
    public static bool IsProtected(ProcessClassification classification) => classification != ProcessClassification.Normal;

    /// <summary>Anti-cheat match on a Toolhelp32 name (already lower-cased, no ".exe").</summary>
    public static bool IsAnticheatName(string normalizedName)
    {
        if (string.IsNullOrEmpty(normalizedName))
        {
            return false;
        }

        if (Layer2Anticheat.Contains(normalizedName))
        {
            return true;
        }

        foreach (var prefix in Layer2AnticheatPrefixes)
        {
            if (normalizedName.StartsWith(prefix, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Walk the parent chain (max 8 hops, cycle-safe) looking for an anti-cheat ancestor.
    /// Parent pids can point at a reused pid, so a hit is trusted only together with the
    /// name match; a wrong "anticheat" verdict merely means "never touch", which is safe.
    /// </summary>
    private static string? FindAnticheatAncestor(ProcessSnapshot process, IReadOnlyDictionary<int, ProcessSnapshot> byPid)
    {
        var visited = new HashSet<int>();
        var pid = process.ParentPid;
        for (var depth = 0; depth < 8 && pid > 0; depth++)
        {
            if (!visited.Add(pid) || !byPid.TryGetValue(pid, out var parent))
            {
                return null;
            }

            if (IsAnticheatName(parent.Name))
            {
                return parent.Name;
            }

            pid = parent.ParentPid;
        }

        return null;
    }

    private static bool IsCoreSystem32Component(ProcessSnapshot process)
    {
        if (!CoreSystem32Components.Contains(process.Name))
        {
            return false;
        }

        // Without a path we cannot prove the binary lives in System32; fall back to "not
        // system" and let the session-0 / critical checks do their job.
        return process.Path is { Length: > 0 } path &&
               path.StartsWith(System32Prefix, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Classification plus the reasons behind it (serialised into the snapshot for audit).</summary>
public readonly record struct ClassificationResult(
    ProcessClassification Classification,
    IReadOnlyList<string> Reasons);
