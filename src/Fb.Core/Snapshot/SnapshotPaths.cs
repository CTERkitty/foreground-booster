using System.Globalization;

namespace Fb.Core;

/// <summary>
/// Session file layout (PLAN 4.2):
/// <c>%LOCALAPPDATA%\ForegroundBooster\sessions\&lt;yyyyMMdd-HHmmss&gt;-&lt;pid&gt;-&lt;guid8&gt;.jsonl</c>.
/// <para>
/// The file-name stem <b>is</b> the session id: <c>Fb.Cli verify --session &lt;id&gt;</c> resolves the
/// id to a file by name, so the name has to be unique without opening the file. The local-time
/// stamp sorts lexicographically in chronological order, which is what StartupRecovery relies on
/// to replay an older session before a newer one.
/// </para>
/// </summary>
public static class SnapshotPaths
{
    public const string AppFolderName = "ForegroundBooster";
    public const string SessionsFolderName = "sessions";
    public const string FileExtension = ".jsonl";

    /// <summary>
    /// <c>%LOCALAPPDATA%\&lt;AppFolderName&gt;</c> — the per-user data root shared by the log, config
    /// and journal stores. Deliberately <b>no</b> temp fallback: the stores that use it treat an
    /// empty LOCALAPPDATA as a hard error, and silently relocating user data would be worse.
    /// </summary>
    internal static string AppDataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        AppFolderName);

    /// <summary>Directory holding every session journal (PLAN 4.2).</summary>
    public static string DefaultDirectory { get; } = ResolveDefaultDirectory();

    private static string ResolveDefaultDirectory()
    {
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
        {
            // Headless / service-like contexts do not always expose LOCALAPPDATA. Falling back to
            // the temp path keeps the store usable instead of throwing at type-initialisation time.
            localAppData = Path.GetTempPath();
        }

        return Path.Combine(localAppData, AppFolderName, SessionsFolderName);
    }

    /// <summary>Builds <c>yyyyMMdd-HHmmss-&lt;pid&gt;-&lt;guid8&gt;</c> (local time, as in the PLAN example).</summary>
    public static string CreateSessionId(int pid, DateTime? localTime = null)
    {
        var stamp = (localTime ?? DateTime.Now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var guid8 = Guid.NewGuid().ToString("N").Substring(0, 8);
        return $"{stamp}-{pid.ToString(CultureInfo.InvariantCulture)}-{guid8}";
    }

    public static string ComposeFileName(string sessionId) =>
        sessionId.EndsWith(FileExtension, StringComparison.OrdinalIgnoreCase)
            ? sessionId
            : sessionId + FileExtension;

    public static string ComposeFilePath(string directory, string sessionId) =>
        Path.Combine(directory, ComposeFileName(sessionId));

    /// <summary>
    /// The pid embedded in a session id, or 0 when the name does not follow the convention.
    /// StartupRecovery uses it only as a hint for "is that session's owner still alive".
    /// </summary>
    public static int ParsePid(string sessionId)
    {
        var stem = Path.GetFileNameWithoutExtension(sessionId);
        var parts = stem.Split('-');
        if (parts.Length >= 3 && int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid))
        {
            return pid;
        }

        return 0;
    }

    /// <summary>
    /// Resolves what a user typed after <c>--session</c> to an existing file. Accepts a full path,
    /// a bare file name, a bare session id, or an unambiguous prefix of a session id.
    /// </summary>
    public static bool TryResolveSessionFile(string session, string? directory, out string filePath, out string? error)
    {
        filePath = string.Empty;
        error = null;

        if (string.IsNullOrWhiteSpace(session))
        {
            error = "empty session id";
            return false;
        }

        var trimmed = session.Trim().Trim('"');
        var dir = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory!;

        if (File.Exists(trimmed))
        {
            filePath = Path.GetFullPath(trimmed);
            return true;
        }

        if (trimmed.Contains(Path.DirectorySeparatorChar) || trimmed.Contains(Path.AltDirectorySeparatorChar))
        {
            var asPath = Path.GetFullPath(trimmed);
            if (File.Exists(asPath))
            {
                filePath = asPath;
                return true;
            }

            if (File.Exists(asPath + FileExtension))
            {
                filePath = asPath + FileExtension;
                return true;
            }

            error = $"session file not found: {asPath}";
            return false;
        }

        var exact = Path.Combine(dir, ComposeFileName(trimmed));
        if (File.Exists(exact))
        {
            filePath = Path.GetFullPath(exact);
            return true;
        }

        if (!Directory.Exists(dir))
        {
            error = $"session directory does not exist: {dir}";
            return false;
        }

        var matches = Directory
            .EnumerateFiles(dir, "*.jsonl", SearchOption.TopDirectoryOnly)
            .Where(f => Path.GetFileName(f).StartsWith(trimmed, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 1)
        {
            filePath = Path.GetFullPath(matches[0]);
            return true;
        }

        if (matches.Count == 0)
        {
            error = $"no session matches '{trimmed}' in {dir}";
            return false;
        }

        error = $"session id prefix '{trimmed}' is ambiguous: " +
                string.Join(", ", matches.Select(m => Path.GetFileNameWithoutExtension(m)));
        return false;
    }

    /// <summary>Every session journal, oldest name first (the timestamp prefix sorts correctly).</summary>
    public static IReadOnlyList<string> EnumerateSessionFiles(string? directory = null)
    {
        var dir = string.IsNullOrWhiteSpace(directory) ? DefaultDirectory : directory!;
        if (!Directory.Exists(dir))
        {
            return Array.Empty<string>();
        }

        return Directory
            .EnumerateFiles(dir, "*" + FileExtension, SearchOption.TopDirectoryOnly)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
