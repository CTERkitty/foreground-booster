using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;

namespace Fb.Core.Power;

/// <summary>内嵌 .pow 的打开结果。</summary>
public sealed record PowSource(Stream? Stream, string Label, string? Error);

/// <summary>把 .pow 落到缓存目录的结果（含大小与 SHA256，用于"换机可用"举证）。</summary>
public sealed record PowExtractResult(
    bool Ok,
    string Path,
    long Bytes,
    string? Sha256,
    bool Reused,
    string Source,
    string? Error,
    IReadOnlyList<string> Notes)
{
    public string RawText => Error ?? ("path=" + Path + " bytes=" + Bytes + " sha256=" + Sha256 + " reused=" + Reused);
}

/// <summary>本次「安装并启用」准备走哪条路。</summary>
public enum PowerSchemePlanKind
{
    /// <summary>配置里记过 GUID 且系统里还在 → 直接 setactive，不 import。</summary>
    ActivateRemembered,

    /// <summary>系统里已有同名方案（用户手工导入过）→ 复用它，不 import（首装冲突策略）。</summary>
    ReuseExisting,

    /// <summary>系统里没有 → 需要 import 一次（管理员）。</summary>
    ImportNew,
}

/// <summary>计划（纯计算，不写系统设置）。</summary>
public sealed record PowerSchemePlan(
    PowerSchemePlanKind Kind,
    string? Guid,
    string? Name,
    bool RequiresImport,
    bool RequiresAdmin,
    string Explanation,
    string? ConflictNote);

/// <summary>「安装并启用」的结构化结果。失败也是结果，不抛异常。</summary>
public sealed record PowerSchemeApplyOutcome
{
    public string Code { get; init; } = "unknown";
    public bool Ok { get; init; }
    public string Message { get; init; } = string.Empty;
    public PowerSchemePlan? Plan { get; init; }
    public PowerScheme? ActiveBefore { get; init; }
    public PowerScheme? ActiveAfter { get; init; }
    public int SameNameCountBefore { get; init; }
    public int SameNameCountAfter { get; init; }
    public string? InstalledGuid { get; init; }
    public bool ImportedNow { get; init; }
    public bool UsedElevation { get; init; }
    public bool PowExtracted { get; init; }
    public string? PowPath { get; init; }
    public string? PowSha256 { get; init; }
    public string? ElevationLog { get; init; }
    public IReadOnlyList<string> Steps { get; init; } = Array.Empty<string>();
    public IReadOnlyList<PowerCfgResult> Calls { get; init; } = Array.Empty<PowerCfgResult>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    /// <summary>所有 powercfg 调用的原文（含提权日志），供报告直接引用。</summary>
    public string RawText
    {
        get
        {
            var parts = new List<string>();
            foreach (var call in Calls)
            {
                var raw = call.Raw;
                if (!string.IsNullOrWhiteSpace(raw)) parts.Add(raw);
            }

            if (!string.IsNullOrWhiteSpace(ElevationLog)) parts.Add("[elevated] " + ElevationLog.Trim());
            return string.Join("\n---\n", parts);
        }
    }
}

/// <summary>「恢复为操作前的方案」的结构化结果。</summary>
public sealed record PowerSchemeRestoreOutcome
{
    public string Code { get; init; } = "unknown";
    public bool Ok { get; init; }
    public string Message { get; init; } = string.Empty;
    public PowerScheme? ActiveBefore { get; init; }
    public PowerScheme? ActiveAfter { get; init; }
    public string? PreviousGuid { get; init; }
    public string? PreviousName { get; init; }
    public bool RemovedInstalled { get; init; }
    public string? RemovedGuid { get; init; }
    public IReadOnlyList<string> Steps { get; init; } = Array.Empty<string>();
    public IReadOnlyList<PowerCfgResult> Calls { get; init; } = Array.Empty<PowerCfgResult>();
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();

    public string RawText => string.Join("\n---\n",
        Calls.Select(c => c.Raw).Where(s => !string.IsNullOrWhiteSpace(s)));
}

/// <summary>删方案的结构化结果（只允许删非活动且属于本程序记录的 GUID / 与内嵌方案同名者）。</summary>
public sealed record PowerSchemeRemoveOutcome(
    string Code,
    bool Ok,
    string Message,
    string? Guid,
    PowerCfgResult? Call,
    IReadOnlyList<string> Notes)
{
    public string RawText => Call?.Raw ?? string.Empty;
}

/// <summary>当前状态快照（UI 与 CLI status 共用，全程只读）。</summary>
public sealed record PowerSchemeSnapshot(
    ActiveSchemeResult Active,
    SchemeListResult List,
    PowerSchemeConfig Config,
    PowerSchemePlan Plan,
    bool IsAdmin,
    bool ElevationRefused,
    string CachedPowPath,
    bool CachedPowExists,
    long CachedPowBytes,
    string? CachedPowSha256,
    int SameNameCount,
    IReadOnlyList<string> Notes);

/// <summary>
/// 电源计划模块的唯一业务入口：
/// 提取内嵌 .pow → powercfg /import → powercfg /setactive；以及只读查询与"恢复/删除"。
///
/// <para>**不自动切换**：本类没有任何计时器/启动钩子；<c>/setactive</c> 只在用户点了按钮的
/// <see cref="Apply"/> / <see cref="Restore"/> 路径里出现。</para>
/// </summary>
public sealed partial class PowerSchemeService
{
    /// <summary>内嵌方案在系统里的名字（来自 .pow 内部，实测）。</summary>
    public const string BuiltInSchemeName = PowerSchemeKnownNames.BuiltIn;

    /// <summary>C:\powercfg.pow 的大小（举证"内嵌的就是这一份"）。</summary>
    public const long ExpectedPowBytes = 45056;

    private const long MaxPowBytes = 8L * 1024 * 1024;

    private readonly PowerSchemeConfigStore _store;

    public PowerSchemeService(PowerSchemeConfigStore? store = null) => _store = store ?? new PowerSchemeConfigStore();

    /// <summary>缓存目录（与 config.json 同目录）。</summary>
    public static string CacheDirectory => PowerSchemeConfigStore.DefaultDirectory;

    /// <summary>内嵌 .pow 落盘后的路径。</summary>
    public static string CachedPowPath => Path.Combine(CacheDirectory, "powercfg.pow");

    // ~~~~~~~~~~~~~ 内嵌资源 / .pow 落盘 ~~~~~~~~~~~~~

    public static PowerSchemePlan Plan(IReadOnlyList<PowerScheme> schemes, string? rememberedGuid)
    {
        if (!string.IsNullOrWhiteSpace(rememberedGuid))
        {
            var remembered = schemes.FirstOrDefault(s =>
                string.Equals(s.Guid, rememberedGuid, StringComparison.OrdinalIgnoreCase));
            if (remembered is not null)
            {
                return new PowerSchemePlan(
                    PowerSchemePlanKind.ActivateRemembered,
                    remembered.Guid,
                    remembered.Name,
                    RequiresImport: false,
                    RequiresAdmin: false,
                    Explanation: "配置里已记录方案「" + remembered.Name + "」（" + remembered.Guid + "），直接切换，不重复导入。",
                    ConflictNote: null);
            }
        }

        var sameName = schemes.Where(s => string.Equals(s.Name, BuiltInSchemeName, StringComparison.Ordinal)).ToList();
        if (sameName.Count > 0)
        {
            var pick = sameName[0];
            return new PowerSchemePlan(
                PowerSchemePlanKind.ReuseExisting,
                pick.Guid,
                pick.Name,
                RequiresImport: false,
                RequiresAdmin: false,
                Explanation: "系统里已有同名方案「" + pick.Name + "」（" + pick.Guid + "），直接使用它，不再导入。",
                ConflictNote: "已存在，直接使用");
        }

        return new PowerSchemePlan(
            PowerSchemePlanKind.ImportNew,
            null,
            BuiltInSchemeName,
            RequiresImport: true,
            RequiresAdmin: true,
            Explanation: "系统里还没有内嵌方案，需要导入一次（powercfg /import 需要管理员权限）。",
            ConflictNote: null);
    }

    /// <summary>只读快照：活动方案 + 列表 + 配置 + 计划 + 权限 + 缓存 .pow 状态。</summary>
    public PowerSchemeSnapshot GetSnapshot()
    {
        var active = PowerSchemeState.GetActiveScheme();
        var list = PowerSchemeState.ListSchemes();
        var load = _store.Load();
        var notes = new List<string>(load.Notes);

        var plan = list.Ok
            ? Plan(list.Schemes, load.Config.InstalledGuid)
            : new PowerSchemePlan(PowerSchemePlanKind.ImportNew, null, BuiltInSchemeName, true, true,
                "powercfg /list 失败，无法判定计划：" + list.Raw.Raw, null);

        var cached = DescribeCachedPow();
        if (!list.Ok) notes.Add("list-failed: " + list.Raw.Raw);
        if (!active.Ok) notes.Add("active-failed: " + active.Raw.Raw);

        return new PowerSchemeSnapshot(
            active,
            list,
            load.Config,
            plan,
            PowerElevation.IsCurrentProcessElevated(),
            PowerElevation.ShouldRefuseElevation(),
            CachedPowPath,
            cached.Exists,
            cached.Bytes,
            cached.Sha256,
            list.Ok ? list.CountByName(BuiltInSchemeName) : -1,
            notes);
    }

    // ~~~~~~~~~~~~~ 安装并启用 ~~~~~~~~~~~~~


    public PowerSchemeRemoveOutcome RemoveScheme(string guid)
    {
        var notes = new List<string>();

        if (string.IsNullOrWhiteSpace(guid) || PowerSchemeState.TryGetGuid(guid) is null)
        {
            return new PowerSchemeRemoveOutcome("invalid-guid", false, "GUID 不合法：" + guid, guid, null, notes);
        }

        var normalized = guid.Trim().ToLowerInvariant();

        var active = PowerSchemeState.GetActiveScheme();
        if (string.Equals(active.Guid, normalized, StringComparison.OrdinalIgnoreCase))
        {
            notes.Add("活动方案：" + (active.Name ?? "?"));
            return new PowerSchemeRemoveOutcome("refuse-active", false,
                "「" + (active.Name ?? normalized) + "」是当前活动的电源计划，不允许删除。", normalized, active.Raw, notes);
        }

        var list = PowerSchemeState.ListSchemes();
        if (!list.Ok)
        {
            return new PowerSchemeRemoveOutcome("list-failed", false, "powercfg /list 失败：" + list.Raw.Raw, normalized, list.Raw, notes);
        }

        var scheme = list.Find(normalized);
        if (scheme is null)
        {
            return new PowerSchemeRemoveOutcome("not-found", false, "系统里没有这个电源计划：" + normalized, normalized, list.Raw, notes);
        }

        var config = _store.Load().Config;
        var recordedByUs = !string.IsNullOrWhiteSpace(config.InstalledGuid)
            && string.Equals(config.InstalledGuid, normalized, StringComparison.OrdinalIgnoreCase);
        var sameName = string.Equals(scheme.Name, BuiltInSchemeName, StringComparison.Ordinal);

        if (!recordedByUs && !sameName)
        {
            notes.Add("仅允许删除本程序记录的 GUID 或与内嵌方案同名者");
            return new PowerSchemeRemoveOutcome("refuse-not-ours", false,
                "「" + scheme.Name + "」不是本程序创建的方案，拒绝删除。", normalized, null, notes);
        }

        var delete = PowerCfgRunner.Run("/delete", normalized);
        if (!delete.Ok)
        {
            return new PowerSchemeRemoveOutcome("delete-failed", false, "delete 失败：" + delete.Raw, normalized, delete, notes);
        }

        notes.Add(recordedByUs ? "deleted: 本程序记录的方案" : "deleted: 与内嵌方案同名（用户手工导入）");
        return new PowerSchemeRemoveOutcome("removed", true, "已删除「" + scheme.Name + "」。", normalized, delete, notes);
    }

    // ~~~~~~~~~~~~~ 私有帮手 ~~~~~~~~~~~~~

    private PowExtractResult EnsurePowCached(Func<Stream?>? powSourceFactory, List<string> steps, List<string> notes)
    {
        steps.Add("pow-source");

        if (powSourceFactory is not null)
        {
            Stream? stream = null;
            try
            {
                stream = powSourceFactory();
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
            {
                notes.Add("pow-factory-failed: " + ex.GetType().Name + ": " + ex.Message);
            }

            if (stream is not null)
            {
                using (stream)
                {
                    var fromFactory = ExtractPow(stream, "factory");
                    notes.AddRange(fromFactory.Notes);
                    if (fromFactory.Ok) return fromFactory;
                    notes.Add("factory-pow-failed: " + (fromFactory.Error ?? "?"));
                }
            }
        }

        // 退回已缓存的那份（GUI 之前跑过一次就会在；CLI 也走这里）。
        if (File.Exists(CachedPowPath))
        {
            var cached = DescribeCachedPow();
            notes.Add("pow-cache-fallback: " + CachedPowPath);
            steps.Add("pow-cache: " + cached.Bytes + " bytes");
            return new PowExtractResult(true, CachedPowPath, cached.Bytes, cached.Sha256, true, "cache", null,
                new[] { "cache-fallback" });
        }

        var embedded = TryOpenEmbeddedPow();
        if (embedded.Stream is not null)
        {
            using (embedded.Stream)
            {
                var extracted = ExtractPow(embedded.Stream, embedded.Label);
                notes.AddRange(extracted.Notes);
                return extracted;
            }
        }

        notes.Add(embedded.Error ?? "embedded-pow-not-found");
        return new PowExtractResult(false, CachedPowPath, 0, null, false, "none",
            "pow-not-available: 没有可用的 .pow（内嵌资源找不到、缓存也没有；CLI 请用 --pow <path>）",
            Array.Empty<string>());
    }

    private void RecordApplied(PowerSchemeConfig config, PowerScheme? activeBefore, PowerSchemePlan plan, bool importedByUs, List<string> notes)
    {
        var target = plan.Guid;
        if (string.IsNullOrWhiteSpace(target)) return;

        if (activeBefore is not null && !string.Equals(activeBefore.Guid, target, StringComparison.OrdinalIgnoreCase))
        {
            config.PreviousActiveGuid = activeBefore.Guid;
            config.PreviousActiveName = activeBefore.Name;
            config.PreviousActiveCapturedUtc = NowIso();
        }

        config.InstalledGuid = target;
        config.InstalledName = plan.Name;
        config.ImportedByUs = importedByUs;
        config.LastAppliedUtc = NowIso();
        SaveConfigQuietly(config, notes);
    }

    private void RecordApplied(PowerSchemeConfig config, PowerScheme? activeBefore, PowerScheme target, bool importedByUs, List<string> notes)
    {
        if (activeBefore is not null && !string.Equals(activeBefore.Guid, target.Guid, StringComparison.OrdinalIgnoreCase))
        {
            config.PreviousActiveGuid = activeBefore.Guid;
            config.PreviousActiveName = activeBefore.Name;
            config.PreviousActiveCapturedUtc = NowIso();
        }

        config.InstalledGuid = target.Guid;
        config.InstalledName = target.Name;
        config.ImportedByUs = importedByUs;
        config.LastAppliedUtc = NowIso();
        SaveConfigQuietly(config, notes);
    }

    private void SaveConfigQuietly(PowerSchemeConfig config, List<string> notes)
    {
        try
        {
            _store.Save(config);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 记进 notes，但系统状态已经改了：不把整体结果翻成失败。
            var frame = ex.StackTrace?.Split('\n').FirstOrDefault()?.Trim();
            notes.Add("config-save-failed: " + ex.GetType().Name + ": " + ex.Message
                + " [path=" + _store.FilePath
                + ", dirExists=" + Directory.Exists(Path.GetDirectoryName(_store.FilePath) ?? string.Empty)
                + ", hresult=0x" + ex.HResult.ToString("X8", CultureInfo.InvariantCulture)
                + (frame is null ? string.Empty : ", at=" + frame) + "]");
        }
    }

    private static IEnumerable<Assembly> CandidateAssemblies()
    {
        var seen = new List<Assembly>();
        var entry = Assembly.GetEntryAssembly();
        if (entry is not null) seen.Add(entry);

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (assembly.IsDynamic) continue;
            if (seen.Contains(assembly)) continue;
            seen.Add(assembly);
        }

        return seen;
    }

    private static string NowIso() => DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture);

    public static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    public static string? Sha256File(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
