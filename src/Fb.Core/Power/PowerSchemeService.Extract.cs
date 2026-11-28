using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;

namespace Fb.Core.Power;

/// <summary>PowerSchemeService 的 .pow 提取与缓存举证（内嵌资源 / 字节流 / 文件 / 缓存描述）。T12 从 PowerSchemeService.cs 逐字搬迁，无逻辑改动。</summary>
public sealed partial class PowerSchemeService
{
    /// <summary>
    /// 在已加载程序集里找名为 <c>powercfg.pow</c> 的内嵌资源。
    /// Fb.App 的 RootNamespace 是 Fb.App，资源清单名落地为 <c>Fb.App.Assets.powercfg.pow</c>，
    /// 这里按后缀匹配而不写死，避免改项目结构就断。
    /// </summary>
    public static PowSource TryOpenEmbeddedPow()
    {
        foreach (var assembly in CandidateAssemblies())
        {
            try
            {
                var resourceName = assembly.GetManifestResourceNames()
                    .FirstOrDefault(n => n.EndsWith("powercfg.pow", StringComparison.OrdinalIgnoreCase));
                if (resourceName is null) continue;

                var stream = assembly.GetManifestResourceStream(resourceName);
                if (stream is null) continue;

                var label = (assembly.GetName().Name ?? "?") + "!" + resourceName;
                return new PowSource(stream, label, null);
            }
            catch (Exception ex) when (ex is IOException or NotSupportedException or System.Security.SecurityException)
            {
                // 换下一个程序集。
            }
        }

        return new PowSource(null, string.Empty,
            "embedded-pow-not-found: 已加载程序集里没有 powercfg.pow 资源（CLI 属于正常情况，用 --pow 或先跑一次 GUI）");
    }

    /// <summary>把内嵌 .pow 落到缓存目录（哈希一致则复用，不重写）。</summary>
    public PowExtractResult ExtractEmbeddedPow()
    {
        var source = TryOpenEmbeddedPow();
        if (source.Stream is null)
        {
            return new PowExtractResult(false, CachedPowPath, 0, null, false, "embedded",
                source.Error, new[] { source.Error ?? "embedded-pow-not-found" });
        }

        using (source.Stream)
        {
            return ExtractPow(source.Stream, source.Label);
        }
    }

    /// <summary>
    /// 把给定流写成 <see cref="CachedPowPath"/>。已存在且 SHA256 相同 → 直接复用（Reused=true），不重写。
    /// 写入用 临时文件 + File.Move(overwrite) 原子替换，中途崩掉不会留下半份 .pow。
    /// </summary>
    public PowExtractResult ExtractPow(Stream source, string sourceLabel)
    {
        var notes = new List<string>();

        byte[] bytes;
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            while (true)
            {
                var read = source.Read(chunk, 0, chunk.Length);
                if (read <= 0) break;
                buffer.Write(chunk, 0, read);
                if (buffer.Length > MaxPowBytes)
                {
                    return new PowExtractResult(false, CachedPowPath, 0, null, false, sourceLabel,
                        "pow-too-large: 超过 " + MaxPowBytes + " 字节，拒绝落盘", notes);
                }
            }

            bytes = buffer.ToArray();
        }
        catch (Exception ex) when (ex is IOException or NotSupportedException or ObjectDisposedException)
        {
            return new PowExtractResult(false, CachedPowPath, 0, null, false, sourceLabel,
                "pow-read-failed: " + ex.GetType().Name + ": " + ex.Message, notes);
        }

        if (bytes.Length == 0)
        {
            return new PowExtractResult(false, CachedPowPath, 0, null, false, sourceLabel, "pow-empty", notes);
        }

        var sha = Sha256Hex(bytes);

        try
        {
            if (File.Exists(CachedPowPath))
            {
                var existingSha = Sha256File(CachedPowPath);
                if (string.Equals(existingSha, sha, StringComparison.OrdinalIgnoreCase))
                {
                    notes.Add("cache-reused: 现成缓存哈希一致，未重写");
                    return new PowExtractResult(true, CachedPowPath, bytes.Length, sha, true, sourceLabel, null, notes);
                }

                notes.Add("cache-stale: 现成缓存哈希不一致，覆盖");
            }

            Directory.CreateDirectory(CacheDirectory);
            var temp = CachedPowPath + ".tmp";
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, CachedPowPath, overwrite: true);

            var writtenBytes = new FileInfo(CachedPowPath).Length;
            var writtenSha = Sha256File(CachedPowPath);
            if (!string.Equals(writtenSha, sha, StringComparison.OrdinalIgnoreCase))
            {
                return new PowExtractResult(false, CachedPowPath, writtenBytes, writtenSha, false, sourceLabel,
                    "pow-verify-failed: 落盘后哈希不一致", notes);
            }

            notes.Add("cache-written: " + writtenBytes + " 字节");
            return new PowExtractResult(true, CachedPowPath, writtenBytes, writtenSha, false, sourceLabel, null, notes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new PowExtractResult(false, CachedPowPath, 0, null, false, sourceLabel,
                "pow-write-failed: " + ex.GetType().Name + ": " + ex.Message, notes);
        }
    }

    /// <summary>把 .pow 文件复制进缓存（CLI 的 <c>--pow &lt;path&gt;</c> 用）。</summary>
    public PowExtractResult ExtractPowFile(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            return ExtractPow(stream, "file:" + path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new PowExtractResult(false, CachedPowPath, 0, null, false, "file:" + path,
                "pow-open-failed: " + ex.GetType().Name + ": " + ex.Message, Array.Empty<string>());
        }
    }

    /// <summary>缓存目录里的 .pow 现状（只读）。</summary>
    public static (bool Exists, long Bytes, string? Sha256) DescribeCachedPow()
    {
        try
        {
            if (!File.Exists(CachedPowPath)) return (false, 0, null);
            var info = new FileInfo(CachedPowPath);
            return (true, info.Length, Sha256File(CachedPowPath));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (false, 0, null);
        }
    }

    // ~~~~~~~~~~~~~ 计划 / 快照 ~~~~~~~~~~~~~

    /// <summary>
    /// 纯计算：只会读列表，不写任何系统设置。三条优先级：
    /// 1) 配置里的 installedGuid 在系统里还在 → 直接激活（幂等键）；
    /// 2) 系统里已有同名方案（用户手工导入过）→ 复用，不重复导入（首装冲突）；
    /// 3) 都没有 → 需要 import（要管理员）。
    /// </summary>
}
