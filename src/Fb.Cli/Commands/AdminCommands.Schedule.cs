using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Fb.Core;

namespace Fb.Cli.Commands;

/// <summary>AdminCommands 的计划任务子命令（install / uninstall / status）。T12 从 AdminCommands.cs 逐字搬迁：任务名与 XML 字符串逐字未改。</summary>
public static partial class AdminCommands
{
    // ------------------------------------------------------------------
    // schedule
    // ------------------------------------------------------------------

    /// <summary>
    /// PLAN 4.3's optional scheduled task. <c>install</c> is deliberately a two-step operation: by
    /// default it only prints the exact <c>schtasks</c> command lines it would run, and actually
    /// creates the tasks only when <c>--yes</c> is present. A tool that silently modifies the login
    /// behaviour of the user's primary machine is not acceptable, and during development nobody
    /// should be able to install it by a typo.
    /// </summary>
    private static int RunSchedule(string[] args)
    {
        if (args.Length < 2)
        {
            return BadUsage("expected: schedule install|uninstall|status [--yes]");
        }

        var confirm = args.Skip(2).Any(a => a.Equals("--yes", StringComparison.OrdinalIgnoreCase));

        switch (args[1].ToLowerInvariant())
        {
            case "status":
                return ScheduleStatus();

            case "install":
                return ScheduleInstall(confirm);

            case "uninstall":
                return ScheduleUninstall(confirm);

            default:
                return BadUsage($"unknown schedule action: {args[1]}");
        }
    }

    private static int ScheduleStatus()
    {
        Console.Out.WriteLine("[schedule] read-only query (nothing is created or removed)");

        var missing = 0;
        foreach (var name in new[] { OnLogonTaskName, IntervalTaskName })
        {
            var (exitCode, output) = RunSchtasks($"/Query /TN \"{name}\" /FO LIST");
            if (exitCode == 0)
            {
                Console.Out.WriteLine($"[schedule] {name}: installed");
                foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    Console.Out.WriteLine($"[schedule]   {line}");
                }
            }
            else
            {
                missing++;
                Console.Out.WriteLine($"[schedule] {name}: not installed (schtasks exit {exitCode})");
            }
        }

        Console.Out.WriteLine($"[schedule] installed={2 - missing}/2");
        return 0;
    }

    private static int ScheduleInstall(bool confirm)
    {
        var commandLine = BuildRecoverCommandLine();
        var tasks = new[]
        {
            (Name: OnLogonTaskName, Extra: "/SC ONLOGON", Why: "runs recover --stale once per logon"),
            (Name: IntervalTaskName, Extra: "/SC MINUTE /MO 15", Why: "runs recover --stale every 15 minutes"),
        };

        Console.Out.WriteLine("[schedule] the following user-level tasks would be created:");
        Console.Out.WriteLine($"[schedule]   command: {commandLine}");
        foreach (var task in tasks)
        {
            Console.Out.WriteLine($"[schedule]   {task.Name}  {task.Extra}  (/RL LIMITED, no admin required) - {task.Why}");
        }

        if (!confirm)
        {
            Console.Out.WriteLine("[schedule] dry run: nothing was created. Re-run with --yes to install.");
            Console.Out.WriteLine("[schedule] (equivalent commands)");
            foreach (var task in tasks)
            {
                Console.Out.WriteLine(
                    $"[schedule]   schtasks /Create /F /TN \"{task.Name}\" /TR \"{commandLine}\" {task.Extra} /RL LIMITED");
            }

            return 0;
        }

        var failures = 0;
        foreach (var task in tasks)
        {
            var (exitCode, output) = RunSchtasks(
                $"/Create /F /TN \"{task.Name}\" /TR \"{commandLine}\" {task.Extra} /RL LIMITED");
            if (exitCode == 0)
            {
                Console.Out.WriteLine($"[schedule] created {task.Name}");
            }
            else
            {
                failures++;
                Console.Error.WriteLine($"[schedule] failed to create {task.Name} (exit {exitCode}): {output.Trim()}");
            }
        }

        return failures == 0 ? 0 : 1;
    }

    private static int ScheduleUninstall(bool confirm)
    {
        foreach (var name in new[] { OnLogonTaskName, IntervalTaskName })
        {
            Console.Out.WriteLine($"[schedule] would delete task {name}");
        }

        if (!confirm)
        {
            Console.Out.WriteLine("[schedule] dry run: nothing was deleted. Re-run with --yes to delete.");
            return 0;
        }

        var failures = 0;
        foreach (var name in new[] { OnLogonTaskName, IntervalTaskName })
        {
            var (exitCode, output) = RunSchtasks($"/Delete /F /TN \"{name}\"");
            if (exitCode == 0)
            {
                Console.Out.WriteLine($"[schedule] deleted {name}");
            }
            else
            {
                // Deleting a task that is not there is not a failure.
                Console.Out.WriteLine($"[schedule] {name}: nothing to delete (schtasks exit {exitCode})");
                _ = output;
            }
        }

        return failures == 0 ? 0 : 1;
    }

    /// <summary>
    /// The exact command line a scheduled task must run. Prefers the apphost next to this assembly
    /// (Fb.Cli.exe) and falls back to "dotnet Fb.Cli.dll" when the CLI was started through the host.
    /// </summary>
    private static string BuildRecoverCommandLine()
    {
        var processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath) &&
            Path.GetFileNameWithoutExtension(processPath).Equals("Fb.Cli", StringComparison.OrdinalIgnoreCase))
        {
            return $"\"{processPath}\" recover --stale";
        }

        var assemblyPath = typeof(AdminCommands).Assembly.Location;
        var host = string.IsNullOrEmpty(processPath) ? "dotnet" : processPath;
        return $"\"{host}\" \"{assemblyPath}\" recover --stale";
    }
}
