using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Fb.Core;

namespace Fb.Cli;

/// <summary>
/// ForegroundBooster command line helper.
/// T2 scope: <c>snapshot</c> is a real implementation (full process/priority/EcoQoS/memory
/// snapshot as JSON) plus a diagnostics command used for acceptance (<c>selftest roundtrip</c>).
/// <c>recover</c> / <c>verify</c> still belong to T4.
/// Exit codes: 0 = success / no residue, 1 = residual changes or not implemented, 2 = bad usage.
/// </summary>
internal static class Program
{
    /// <summary>
    /// 版本号从程序集元数据读，不在代码里写死：唯一来源是 <c>Fb.Cli.csproj</c> 的 <c>&lt;Version&gt;</c>。
    /// 历史坑：这里曾是 <c>0.2.0-t2-interop</c>，GUI 启动日志写 <c>0.5.0</c>、csproj 写 <c>0.5.0.0</c>，
    /// 三处各说各话，用户看日志时无法确认自己跑的是哪个版本。
    /// </summary>
    private static string CliVersion
    {
        get
        {
            var info = typeof(Program).Assembly
                .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;

            if (string.IsNullOrWhiteSpace(info))
            {
                return "0.0.0";
            }

            // 有 git 提交时 SDK 会追加 "+<sha>"，本仓库不是 git 仓库，仍按契约裁掉。
            var plus = info.IndexOf('+');
            return plus > 0 ? info[..plus] : info;
        }
    }

    private static readonly string[] HelpLines =
    {
        "ForegroundBooster CLI (Fb.Cli)",
        "",
        "Usage: Fb.Cli <command> [options]",
        "",
        "Commands:",
        "  snapshot    Capture pid / createTimeUtc / path / sessionId / priorityClass /",
        "              powerThrottling{stateMask,executionSpeed} / memoryPriority / ioPriority",
        "              plus the security classification of every process.",
        "              Options: --out <file.json>     write the JSON document to a file",
        "                       --json               also print the full JSON to stdout",
        "                       --no-io-priority     skip the per-thread IO priority read (faster)",
        "                       --quiet              no summary line on stderr",
        "              Default (no --out, no --json): JSON document to stdout.",
        "",
        "  recover     Roll back a recorded session to the values captured before applying. (T4)",
        "              Options: --session <id>   restore one session",
        "                       --stale         restore every session without a clean close",
        "",
        "  verify      Read the current values back and compare them with the recorded",
        "              before values. Prints 'restored N / total M, residual 0'. (T4)",
        "              Options: --session <id>",
        "              Exit code 0 = residual 0, 1 = residual changes remain.",
        "",
        "  selftest    Diagnostics used during T2 acceptance (never part of the product flow).",
        "              selftest roundtrip --count <n> [--exe <path>]",
        "                 Starts n helper processes it owns, then for each one:",
        "                 read priority -> write HIGH -> read back -> restore original -> read back.",
        "                 Only ever touches processes it started itself.",
        "",
        "  memclean    Trim the working set of background processes (T7, irreversible).",
        "              Options: --dry-run          list candidates only, touch nothing",
        "                       --threshold-mb N   candidate working-set floor (default 300, 50-2000)",
        "                       --json             JSON on stdout, human summary on stderr",
        "                       --purge-standby    request low-priority standby purge (needs admin)",
        "              Cooldown is a fixed 10 minutes and cannot be configured.",
        "",
        "Common options:",
        "  --help, -h, -?   Show this help and exit with code 0.",
        "  --version        Print the CLI version and exit with code 0.",
        "",
        "Exit codes: 0 = success / no residue, 1 = residue or not implemented, 2 = bad usage.",
    };

    private static int Main(string[] args)
    {
        // 诊断日志：默认 Warn，平时零开销。CLI 出错时用户可以把级别调高再复现。
        // 崩溃钩子在这里同样要装 —— CLI 是最容易被挂到计划任务/脚本里无人守着跑的形态。
        Log.Initialize(LogLevel.Warn);
        Log.InstallCrashHandlers();

        try
        {
            return RunCore(args);
        }
        finally
        {
            Log.Shutdown(TimeSpan.FromMilliseconds(500));
        }
    }

    private static int RunCore(string[] args)
    {
        if (Log.IsEnabled(LogLevel.Debug))
        {
            Log.Debug("event=cli-start args=\"" + string.Join(' ', args) + "\"");
        }

        if (args.Length == 0)
        {
            PrintHelp();
            return 0;
        }

        foreach (var raw in args)
        {
            var a = raw.ToLowerInvariant();
            if (a is "--help" or "-h" or "-?" or "/?" or "help")
            {
                PrintHelp();
                return 0;
            }

            if (a is "--version" or "-v")
            {
                Console.WriteLine($"Fb.Cli {CliVersion}");
                return 0;
            }
        }

        switch (args[0].ToLowerInvariant())
        {
            case "snapshot":
                return RunSnapshot(args);

            case "selftest":
                return RunSelfTest(args);

            // ===== T3 委托点 ===== 实现在 Commands/WatchCommand.cs（T3 独占写域）
            case "watch":
                return Fb.Cli.Commands.WatchCommand.Run(args);

            // ===== T4 委托点 ===== 实现在 Commands/AdminCommands.cs（T4 独占写域）
            case "verify":
            case "recover":
            case "schedule":
                return Fb.Cli.Commands.AdminCommands.Run(args);

            // ===== T7 委托点 ===== 实现在 Commands/MemCleanCommand.cs（T7 独占写域）
            case "memclean":
                return Fb.Cli.Commands.MemCleanCommand.Run(args);

            // ===== T10 委托点 ===== 实现在 Commands/PowerCommand.cs（T10 独占写域）
            case "power":
                return Fb.Cli.Commands.PowerCommand.Run(args);

            default:
                Console.Error.WriteLine($"Unknown command: {args[0]}");
                PrintHelp();
                return 2;
        }
    }

    // ------------------------------------------------------------------
    // snapshot
    // ------------------------------------------------------------------

    private static int RunSnapshot(string[] args)
    {
        string? outPath = null;
        var printJson = false;
        var quiet = false;
        var includeIoPriority = true;

        for (var i = 1; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--out":
                    if (i + 1 >= args.Length)
                    {
                        return BadUsage("--out requires a file path");
                    }

                    outPath = Path.GetFullPath(args[++i]);
                    break;

                case "--json":
                    printJson = true;
                    break;

                case "--quiet":
                    quiet = true;
                    break;

                case "--no-io-priority":
                    includeIoPriority = false;
                    break;

                default:
                    return BadUsage($"unknown snapshot option: {args[i]}");
            }
        }

        var stopwatch = Stopwatch.StartNew();
        IReadOnlyList<ProcessSnapshot> processes;
        try
        {
            processes = ProcessEnumerator.EnumerateAll(includeIoPriority);
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine($"[snapshot] enumeration failed: {ex.Message}");
            return 1;
        }

        stopwatch.Stop();

        var capabilities = CapabilityProbe.Current;
        var document = new ProcessSnapshotDocument
        {
            CapturedAtUtc = DateTime.UtcNow,
            MachineName = Environment.MachineName,
            OsVersion = capabilities.OsVersion,
            Count = processes.Count,
            Capabilities = capabilities,
            Processes = processes,
        };

        var json = JsonSerializer.Serialize(document, FbJson.Options);

        if (outPath is not null)
        {
            try
            {
                File.WriteAllText(outPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
            {
                Console.Error.WriteLine($"[snapshot] cannot write '{outPath}': {ex.Message}");
                return 1;
            }
        }

        if (printJson || outPath is null)
        {
            Console.Out.WriteLine(json);
        }

        if (!quiet)
        {
            var unreadable = processes.Count(p => !p.Usable);
            var byClass = processes
                .GroupBy(p => p.Classification)
                .OrderBy(g => g.Key)
                .Select(g => $"{g.Key}={g.Count()}");
            var errorTokens = processes
                .SelectMany(p => p.ReadErrors)
                .GroupBy(e => e.Split(':', 2)[0])
                .OrderByDescending(g => g.Count())
                .Select(g => $"{g.Key}={g.Count()}");

            Console.Error.WriteLine(
                $"[snapshot] {processes.Count} processes in {stopwatch.ElapsedMilliseconds} ms" +
                (outPath is null ? string.Empty : $" -> {outPath}"));
            Console.Error.WriteLine($"[snapshot] classes: {string.Join(", ", byClass)}");
            Console.Error.WriteLine(
                $"[snapshot] toolhelp: entries={ProcessEnumerator.LastToolhelpEntryCount} " +
                $"lastError={ProcessEnumerator.LastToolhelpLastError} " +
                $"structSize={ProcessEnumerator.LastToolhelpStructSize} " +
                $"attempt={ProcessEnumerator.LastToolhelpAttempt}");
            Console.Error.WriteLine($"[snapshot] unreadable-processes: {unreadable}");
            Console.Error.WriteLine($"[snapshot] field-errors: {string.Join(", ", errorTokens)}");
            Console.Error.WriteLine(
                $"[snapshot] capabilities: {capabilities.OsVersion} " +
                $"powerThrottling={capabilities.PowerThrottling.Status.Token()} " +
                $"memoryPriority={capabilities.MemoryPriority.Status.Token()} " +
                $"ioPriority={capabilities.IoPriority.Status.Token()} " +
                $"elevated={capabilities.IsElevated?.ToString() ?? "unknown"}");
        }

        return 0;
    }

    // ------------------------------------------------------------------
    // selftest roundtrip
    // ------------------------------------------------------------------

    private static int RunSelfTest(string[] args)
    {
        if (args.Length >= 2 && string.Equals(args[1], "toolhelp", StringComparison.OrdinalIgnoreCase))
        {
            return RunToolhelpProbe();
        }

        if (args.Length < 2 || !string.Equals(args[1], "roundtrip", StringComparison.OrdinalIgnoreCase))
        {
            return BadUsage("expected: selftest roundtrip --count <n> [--exe <path>] | selftest toolhelp");
        }

        var count = 3;
        var exe = "notepad.exe";
        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i].ToLowerInvariant())
            {
                case "--count":
                    if (i + 1 >= args.Length || !int.TryParse(args[++i], out count) || count < 1 || count > 10)
                    {
                        return BadUsage("--count requires an integer between 1 and 10");
                    }

                    break;

                case "--exe":
                    if (i + 1 >= args.Length)
                    {
                        return BadUsage("--exe requires a path");
                    }

                    exe = args[++i];
                    break;

                default:
                    return BadUsage($"unknown selftest option: {args[i]}");
            }
        }

        return RunRoundtrip(count, exe);
    }

    /// <summary>
    /// Diagnostic: compare the contract enumerator against a raw IntPtr Toolhelp pass in the
    /// same process, to tell an implementation bug apart from an environment restriction.
    /// </summary>
    private static int RunToolhelpProbe()
    {
        Console.WriteLine(
            $"[toolhelp] before-any-pinvoke: GetProcesses()={System.Diagnostics.Process.GetProcesses().Length}, " +
            $"identity={System.Security.Principal.WindowsIdentity.GetCurrent().Name}, " +
            $"image32={Environment.Is64BitProcess == false}, pid={Environment.ProcessId}");

        var all = ProcessEnumerator.EnumerateAll(includeIoPriority: false);
        Console.WriteLine(
            $"[toolhelp] contract-path: {all.Count} snapshots, toolhelp entries=" +
            $"{ProcessEnumerator.LastToolhelpEntryCount}, lastError={ProcessEnumerator.LastToolhelpLastError}, " +
            $"structSize={ProcessEnumerator.LastToolhelpStructSize}, attempt={ProcessEnumerator.LastToolhelpAttempt}");

        var raw = RawToolhelpCount(out var rawError, out var rawSize, out var rawRetries);
        Console.WriteLine($"[toolhelp] raw-intptr: entries={raw}, lastError={rawError}, structSize={rawSize}, attempts={rawRetries}");

        Console.WriteLine($"[toolhelp] after: GetProcesses()={System.Diagnostics.Process.GetProcesses().Length}");

        // A child process gives a second opinion: if cmd.exe (started from here) sees the full
        // table while this process does not, the restriction is on this image, not on the tree.
        try
        {
            using var child = Process.Start(new ProcessStartInfo("cmd.exe", "/c tasklist /fo csv /nh")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true,
            });
            if (child is not null)
            {
                var text = child.StandardOutput.ReadToEnd();
                child.WaitForExit(10000);
                var rows = text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
                Console.WriteLine($"[toolhelp] child cmd tasklist rows={rows}");
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[toolhelp] child cmd failed: {ex.GetType().Name}: {ex.Message}");
        }

        return 0;
    }

    private static int RawToolhelpCount(out int lastError, out int structSize, out int attempts)
    {
        structSize = Marshal.SizeOf<NativeMethods.PROCESSENTRY32W>();
        lastError = 0;
        attempts = 0;
        for (var attempt = 0; attempt < 2; attempt++)
        {
            attempts = attempt + 1;
            var handle = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
            if (!handle.IsValid)
            {
                lastError = Marshal.GetLastWin32Error();
                continue;
            }

            var entry = new NativeMethods.PROCESSENTRY32W { dwSize = (uint)structSize, szExeFile = string.Empty };
            var count = 0;
            if (NativeMethods.Process32FirstW(handle, ref entry))
            {
                do
                {
                    count++;
                    entry.dwSize = (uint)structSize;
                }
                while (NativeMethods.Process32NextW(handle, ref entry));
            }

            lastError = Marshal.GetLastWin32Error();
            handle.Dispose();
            return count;
        }

        return 0;
    }

    /// <summary>
    /// Acceptance helper: only processes started by this method are ever opened for writing,
    /// and every write is reverted before the process is killed.
    /// </summary>
    private static int RunRoundtrip(int count, string exe)
    {
        var control = ProcessControl.Default;
        var failures = 0;
        var started = new List<Process>(count);

        Console.WriteLine($"[roundtrip] starting {count} x {exe} (owned by this test run)");
        try
        {
            for (var i = 0; i < count; i++)
            {
                var process = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                if (process is null)
                {
                    Console.WriteLine($"[roundtrip] {i + 1}/{count} FAIL could not start {exe}");
                    failures++;
                    continue;
                }

                started.Add(process);
                Thread.Sleep(500);
            }

            foreach (var process in started)
            {
                if (!RunOneRoundtrip(control, process, out var detail))
                {
                    failures++;
                    Console.WriteLine($"[roundtrip] pid={SafePid(process)} FAIL {detail}");
                    continue;
                }

                Console.WriteLine($"[roundtrip] pid={SafePid(process)} PASS {detail}");
            }
        }
        finally
        {
            foreach (var process in started)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                        process.WaitForExit(2000);
                    }
                }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
                {
                    Console.WriteLine($"[roundtrip] cleanup warning for pid={SafePid(process)}: {ex.Message}");
                }
                finally
                {
                    process.Dispose();
                }
            }
        }

        Console.WriteLine($"[roundtrip] result: {started.Count - failures}/{started.Count} passed, failures={failures}");
        return failures == 0 ? 0 : 1;
    }

    private static bool RunOneRoundtrip(ProcessControl control, Process process, out string detail)
    {
        detail = string.Empty;
        int pid;
        try
        {
            pid = process.Id;
        }
        catch (InvalidOperationException)
        {
            detail = "process exited before it could be inspected";
            return false;
        }

        var snapshot = ProcessEnumerator.ReadOne(pid);
        if (!snapshot.Usable)
        {
            detail = $"identity unreadable ({string.Join(",", snapshot.ReadErrors)})";
            return false;
        }

        var target = ProcessTarget.FromSnapshot(snapshot);
        var originalClass = snapshot.PriorityClass;
        var writeValue = originalClass == NativeMethods.HIGH_PRIORITY_CLASS
            ? NativeMethods.NORMAL_PRIORITY_CLASS
            : NativeMethods.HIGH_PRIORITY_CLASS;

        var applied = control.Apply(target, ProcessField.PriorityClass, FieldValue.FromPriorityClass(writeValue));
        if (!applied.Ok)
        {
            detail = $"apply failed: {applied.Error.Token()} ({applied.Detail})";
            return false;
        }

        var readBack = control.Read(target, ProcessField.PriorityClass);
        if (!readBack.Ok)
        {
            detail = $"read-back failed: {readBack.Error.Token()} ({readBack.Detail})";
            return false;
        }

        if (readBack.Value.PriorityClass != writeValue)
        {
            detail = $"read-back mismatch: wrote {writeValue}, read {readBack.Value.PriorityClass}";
            return false;
        }

        var restored = control.Restore(target, ProcessField.PriorityClass, FieldValue.FromPriorityClass(originalClass), readBack.Value);
        if (!restored.Ok)
        {
            detail = $"restore failed: {restored.Error.Token()} ({restored.Detail})";
            return false;
        }

        var afterRestore = control.Read(target, ProcessField.PriorityClass);
        if (!afterRestore.Ok)
        {
            detail = $"post-restore read failed: {afterRestore.Error.Token()} ({afterRestore.Detail})";
            return false;
        }

        if (afterRestore.Value.PriorityClass != originalClass)
        {
            detail = $"restore mismatch: expected {originalClass}, got {afterRestore.Value.PriorityClass}";
            return false;
        }

        var name = snapshot.Name.Length == 0 ? "?" : snapshot.Name;
        var throttled = snapshot.PowerThrottling?.ExecutionSpeed.ToString() ?? "n/a";
        detail =
            $"{name} original={ProcessSnapshot.DescribePriorityClass(originalClass)}({originalClass}) " +
            $"wrote={ProcessSnapshot.DescribePriorityClass(writeValue)}({writeValue}) " +
            $"readback={ProcessSnapshot.DescribePriorityClass(readBack.Value.PriorityClass)}({readBack.Value.PriorityClass}) " +
            $"restored={ProcessSnapshot.DescribePriorityClass(afterRestore.Value.PriorityClass)}({afterRestore.Value.PriorityClass}) " +
            $"memoryPriority={snapshot.MemoryPriority?.ToString() ?? "n/a"} ioPriority={snapshot.IoPriority?.ToString() ?? "n/a"} " +
            $"powerThrottling.executionSpeed={throttled}";
        return true;
    }

    private static int SafePid(Process process)
    {
        try
        {
            return process.Id;
        }
        catch (InvalidOperationException)
        {
            return -1;
        }
    }

    // ------------------------------------------------------------------
    // helpers
    // ------------------------------------------------------------------

    private static int BadUsage(string message)
    {
        Console.Error.WriteLine(message);
        PrintHelp();
        return 2;
    }

    private static void PrintHelp()
    {
        foreach (var line in HelpLines)
        {
            Console.WriteLine(line);
        }
    }
}
