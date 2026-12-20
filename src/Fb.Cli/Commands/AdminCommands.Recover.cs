using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Fb.Core;

namespace Fb.Cli.Commands;

/// <summary>AdminCommands 的 recover / verify 报告输出。T12 从 AdminCommands.cs 逐字搬迁，无逻辑改动。</summary>
public static partial class AdminCommands
{
    private static int RunRecover(string[] args)
    {
        string? sessionArg = null;
        string? directory = null;
        var stale = false;
        var force = false;
        var asJson = false;

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--session":
                    if (i + 1 >= args.Length)
                    {
                        return BadUsage("--session requires a session id");
                    }

                    sessionArg = args[++i];
                    break;

                case "--dir":
                    if (i + 1 >= args.Length)
                    {
                        return BadUsage("--dir requires a directory");
                    }

                    directory = Path.GetFullPath(args[++i]);
                    break;

                case "--stale":
                    stale = true;
                    break;

                case "--force":
                    force = true;
                    break;

                case "--json":
                    asJson = true;
                    break;

                default:
                    return BadUsage($"unknown recover option: {args[i]}");
            }
        }

        if (sessionArg is not null)
        {
            var report = StartupRecovery.RecoverSession(sessionArg, directory, "recovered-manual", out var error);
            if (report is null)
            {
                Console.Error.WriteLine($"[recover] {error}");
                return 2;
            }

            PrintReport(report, asJson);
            return report.Failed == 0 ? 0 : 1;
        }

        // No --session: `--stale` is the explicit spelling, but a bare `recover` means the same
        // thing, because that is the form baked into the scheduled task and the docs.
        _ = stale;

        // 幂等治理：扫描前把 sessions/ 顶层的历史门禁碎片文件搬进聚合文件（失败不阻塞 recover）。
        try
        {
            GateJournal.MigrateLegacyFragments(directory);
        }
        catch
        {
            // 门禁记录只是审计数据，迁移失败不影响会话恢复主流程。
        }

        var result = StartupRecovery.RecoverAll(directory, force, "recovered-on-start");

        if (asJson)
        {
            var document = new
            {
                staleSessions = result.StaleCount,
                recoveredSessions = result.Reports.Count,
                skippedLive = result.SkippedLive,
                unreadable = result.Unreadable,
                restored = result.RestoredTotal,
                skippedChanged = result.SkippedChangedTotal,
                skippedGone = result.SkippedGoneTotal,
                failed = result.FailedTotal,
                sessions = result.Reports.Select(r => new
                {
                    session = r.SessionId,
                    file = r.FilePath,
                    records = r.Total,
                    r.Restored,
                    r.SkippedChanged,
                    r.SkippedGone,
                    r.SkippedOther,
                    r.Failed,
                    r.Residual,
                    closeAppended = r.CloseAppended,
                    appendError = r.AppendError,
                }),
            };
            Console.Out.WriteLine(JsonSerializer.Serialize(document, FbJson.Options));
        }
        else
        {
            Console.Out.WriteLine(
                $"[recover] scanned sessions={result.Candidates.Count} stale={result.StaleCount} " +
                $"recovered={result.Reports.Count} skippedLive={result.SkippedLive.Count} " +
                $"unreadable={result.Unreadable.Count}");

            foreach (var id in result.SkippedLive)
            {
                Console.Out.WriteLine($"[recover] skip {id}: owner still looks alive (use --force to override)");
            }

            foreach (var problem in result.Unreadable)
            {
                Console.Out.WriteLine($"[recover] unreadable {problem}");
            }

            foreach (var report in result.Reports)
            {
                PrintReport(report, asJson: false);
            }

            Console.Out.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[recover] total restored {result.RestoredTotal}, " +
                    $"skipped-changed {result.SkippedChangedTotal}, skipped-gone {result.SkippedGoneTotal}, " +
                    $"failed {result.FailedTotal}"));
        }

        return result.FailedTotal == 0 ? 0 : 1;
    }

    private static void PrintReport(SessionRestoreReport report, bool asJson)
    {
        if (asJson)
        {
            var document = new
            {
                session = report.SessionId,
                file = report.FilePath,
                records = report.Total,
                report.Restored,
                report.SkippedChanged,
                report.SkippedGone,
                report.SkippedOther,
                report.Failed,
                report.Residual,
                closeAppended = report.CloseAppended,
                appendError = report.AppendError,
                entries = report.Entries.Select(e => new
                {
                    session = report.SessionId,
                    pid = e.Pid,
                    field = e.Field.Name(),
                    before = e.Before,
                    after = e.After,
                    result = e.Token,
                    token = e.Token,
                    error = e.Error.Token(),
                    detail = e.Detail,
                }),
            };
            Console.Out.WriteLine(JsonSerializer.Serialize(document, FbJson.Options));
            return;
        }

        Console.Out.WriteLine($"[recover] session {report.SessionId}: {report.Summary}");

        foreach (var entry in report.Entries)
        {
            Console.Out.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                     $"[recover]   session={report.SessionId} pid={entry.Pid} field={entry.Field.Name()} token={entry.Token} error={entry.Error.Token()} before={entry.Before ?? "-"} after={entry.After ?? "-"}{(entry.Detail is null ? string.Empty : $" detail=({entry.Detail})")}"));
        }

        if (report.CloseAppended)
        {
            Console.Out.WriteLine($"[recover] session {report.SessionId}: appended session-closed");
        }

        if (report.AppendError is not null)
        {
            Console.Error.WriteLine($"[recover] session {report.SessionId}: could not append close record: {report.AppendError}");
        }
    }
}
