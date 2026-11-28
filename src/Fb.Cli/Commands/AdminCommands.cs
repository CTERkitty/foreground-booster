using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Fb.Core;

namespace Fb.Cli.Commands;

/// <summary>
/// T4 独占写域。快照与回滚的管理命令入口：
///   `Fb.Cli verify --session &lt;id&gt;`  逐条读回比对，残留 0 时退出码 0
///   `Fb.Cli recover [--stale] [--session &lt;id&gt;]`  回滚无 closed 标记的会话
///   `Fb.Cli schedule install|uninstall|status`  计划任务（默认不自动安装）
///
/// 这个文件由编排者建的占位骨架，T4 负责实现。其他人不要改本文件。
///
/// <para>
/// Exit codes follow the CLI-wide convention documented in Program.cs:
/// 0 = success / no residue, 1 = residue or a failed rollback, 2 = bad usage.
/// All output is English on purpose: this tool runs on machines with arbitrary console code pages
/// and its output is parsed by acceptance scripts, so the tokens have to be stable.
/// </para>
/// </summary>
public static partial class AdminCommands
{
    /// <summary>Scheduled task that runs <c>recover --stale</c> at logon (PLAN 4.3).</summary>
    public const string OnLogonTaskName = "ForegroundBooster-Recover-OnLogon";

    /// <summary>Scheduled task that runs <c>recover --stale</c> every 15 minutes (PLAN 4.3).</summary>
    public const string IntervalTaskName = "ForegroundBooster-Recover-Every15Min";

    public static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            return BadUsage("expected: verify|recover|schedule");
        }

        return args[0].ToLowerInvariant() switch
        {
            "verify" => RunVerify(args),
            "recover" => RunRecover(args),
            "schedule" => RunSchedule(args),
            _ => BadUsage($"unknown admin command: {args[0]}"),
        };
    }

    // ------------------------------------------------------------------
    // verify
    // ------------------------------------------------------------------

    /// <summary>
    /// PLAN 4.5 evidence command: re-read every recorded field and report whether the value this app
    /// wrote is still in place. "Residual" means exactly that — the current value still equals the
    /// journal's <c>after</c>, so our change is still in effect. A value somebody else changed
    /// afterwards is <i>not</i> residual (we are no longer responsible for it), which is why it is
    /// reported separately instead of inflating the exit code.
    /// </summary>
    private static int RunVerify(string[] args)
    {
        string? sessionArg = null;
        string? directory = null;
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

                case "--json":
                    asJson = true;
                    break;

                default:
                    return BadUsage($"unknown verify option: {args[i]}");
            }
        }

        if (sessionArg is null)
        {
            return BadUsage("verify requires --session <id>");
        }

        if (!SnapshotPaths.TryResolveSessionFile(sessionArg, directory, out var filePath, out var resolveError))
        {
            Console.Error.WriteLine($"[verify] {resolveError}");
            return 2;
        }

        var session = SnapshotReader.TryRead(filePath, out var readError);
        if (session is null)
        {
            Console.Error.WriteLine($"[verify] cannot read {filePath}: {readError}");
            return 2;
        }

        var control = ProcessControl.Default;
        var rows = new List<VerifyRow>();
        var restored = 0;
        var residual = 0;
        var skippedChanged = 0;
        var skippedGone = 0;
        var skippedOther = 0;
        var unusable = 0;

        foreach (var record in session.Changes)
        {
            var row = VerifyOne(control, record);
            rows.Add(row);

            switch (row.Verdict)
            {
                case "restored":
                    restored++;
                    break;
                case "residual":
                    residual++;
                    break;
                case "skipped-changed-by-others":
                    skippedChanged++;
                    break;
                case "skipped-gone":
                    skippedGone++;
                    break;
                case "skipped-other":
                    skippedOther++;
                    break;
                default:
                    unusable++;
                    break;
            }
        }

        var total = session.Changes.Count;

        if (asJson)
        {
            var document = new
            {
                session = session.SessionId,
                file = session.FilePath,
                hasCloseRecord = session.HasCloseRecord,
                closeReason = session.CloseReason,
                partialLinesDiscarded = session.PartialLinesDiscarded,
                malformedLines = session.MalformedLines,
                unknownOps = session.UnknownOps,
                total,
                restored,
                residual,
                skippedChanged,
                skippedGone,
                skippedOther,
                unusable,
                changes = rows,
            };
            Console.Out.WriteLine(JsonSerializer.Serialize(document, FbJson.Options));
        }
        else
        {
            Console.Out.WriteLine($"[verify] session={session.SessionId}");
            Console.Out.WriteLine($"[verify] file={session.FilePath}");
            Console.Out.WriteLine(
                $"[verify] closed={session.HasCloseRecord.ToString().ToLowerInvariant()} " +
                $"closeReason={session.CloseReason ?? "none"} " +
                $"partialLinesDiscarded={session.PartialLinesDiscarded} " +
                $"malformedLines={session.MalformedLines}") ;

            var index = 0;
            foreach (var row in rows)
            {
                index++;
                Console.Out.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"[verify] #{index} pid={row.Pid} field={row.Field} before={row.Before ?? "-"} after={row.After ?? "-"} -> {row.Verdict}{(row.Current is null ? string.Empty : $" (current {row.Current})")}{(row.Detail is null ? string.Empty : $" {row.Detail}")}"));
            }

            // PLAN 4.5 wording: restored N / total M, residual X, skipped ... with reasons.
            Console.Out.WriteLine(
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"[verify] restored {restored} / total {total}, residual {residual}, " +
                    $"skipped {skippedChanged + skippedGone + skippedOther + unusable}" +
                    $"(changed-by-others={skippedChanged}, gone={skippedGone}, other={skippedOther + unusable})"));

            foreach (var row in rows.Where(r => r.Verdict == "residual"))
            {
                Console.Out.WriteLine(
                    string.Create(
                        CultureInfo.InvariantCulture,
                        $"[verify] RESIDUAL pid={row.Pid} field={row.Field} expected={row.After} current={row.Current}"));
            }
        }

        // Unusable records mean "cannot prove the value is clean", so they must not yield exit 0.
        return residual == 0 && unusable == 0 ? 0 : 1;
    }

    private static VerifyRow VerifyOne(IProcessControl control, SnapshotRecord record)
    {
        if (!ProcessFieldValueCodec.TryParseFieldName(record.Field, out var field))
        {
            return new VerifyRow
            {
                Pid = record.Pid ?? 0,
                Field = record.Field ?? "?",
                Before = record.Before,
                After = record.After,
                Verdict = "skipped-other",
                Detail = "unknown-field",
            };
        }

        var target = record.ToTarget();

        if (field == ProcessField.WorkingSetTrimmed)
        {
            return new VerifyRow
            {
                Pid = target.Pid,
                Field = field.Name(),
                Before = record.Before,
                After = record.After,
                Verdict = "skipped-other",
                Detail = "unrecoverable:working-set",
            };
        }

        if (!target.HasIdentity)
        {
            return new VerifyRow
            {
                Pid = target.Pid,
                Field = field.Name(),
                Before = record.Before,
                After = record.After,
                Verdict = "skipped-other",
                Detail = "no-identity",
            };
        }

        if (!ProcessFieldValueCodec.TryParse(field, record.After, out var after) ||
            !ProcessFieldValueCodec.TryParse(field, record.Before, out var before))
        {
            return new VerifyRow
            {
                Pid = target.Pid,
                Field = field.Name(),
                Before = record.Before,
                After = record.After,
                Verdict = "skipped-other",
                Detail = "unparsable-values",
            };
        }

        var read = control.Read(target, field);
        if (!read.Ok)
        {
            return new VerifyRow
            {
                Pid = target.Pid,
                Field = field.Name(),
                Before = record.Before,
                After = record.After,
                Verdict = read.Error == ProcessControlError.Gone ? "skipped-gone" : "skipped-other",
                Detail = read.Error.Token(),
            };
        }

        var current = ProcessFieldValueCodec.Format(read.Value);

        // Order matters. A record whose before equals after (the app "wrote" the value the process
        // already had) cannot be told apart from an already-recovered one, and "the intended state
        // holds" is the honest verdict there. For before != after the two branches are exclusive,
        // so the resumed order changes nothing else.
        if (read.Value.Equals(before))
        {
            return new VerifyRow
            {
                Pid = target.Pid,
                Field = field.Name(),
                Before = record.Before,
                After = record.After,
                Current = current,
                Verdict = "restored",
            };
        }

        if (read.Value.Equals(after))
        {
            return new VerifyRow
            {
                Pid = target.Pid,
                Field = field.Name(),
                Before = record.Before,
                After = record.After,
                Current = current,
                Verdict = "residual",
            };
        }

        return new VerifyRow
        {
            Pid = target.Pid,
            Field = field.Name(),
            Before = record.Before,
            After = record.After,
            Current = current,
            Verdict = "skipped-changed-by-others",
        };
    }

    private sealed class VerifyRow
    {
        public int Pid { get; init; }

        public string Field { get; init; } = string.Empty;

        public string? Before { get; init; }

        public string? After { get; init; }

        public string? Current { get; init; }

        public string Verdict { get; init; } = string.Empty;

        public string? Detail { get; init; }
    }

    // ------------------------------------------------------------------
    // recover
    // ------------------------------------------------------------------



    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        try
        {
            var startInfo = new ProcessStartInfo("schtasks.exe", arguments)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (1, "schtasks could not be started");
            }

            var stdout = process.StandardOutput.ReadToEnd();
            var stderr = process.StandardError.ReadToEnd();
            if (!process.WaitForExit(15000))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    // ignore: the timeout result is what matters
                }

                return (1, "schtasks timed out");
            }

            return (process.ExitCode, string.IsNullOrWhiteSpace(stderr) ? stdout : stdout + stderr);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException)
        {
            return (1, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static int BadUsage(string message)
    {
        Console.Error.WriteLine($"[admin] {message}");
        Console.Error.WriteLine("[admin] usage: Fb.Cli verify --session <id> [--json]");
        Console.Error.WriteLine("[admin]        Fb.Cli recover [--stale] [--session <id>] [--force] [--json]");
        Console.Error.WriteLine("[admin]        Fb.Cli schedule install|uninstall|status [--yes]");
        return 2;
    }
}
