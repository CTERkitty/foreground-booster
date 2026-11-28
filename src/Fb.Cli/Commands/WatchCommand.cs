using System.Globalization;
using Fb.Core;

namespace Fb.Cli.Commands;

/// <summary>
/// <c>Fb.Cli watch [--verbose] [--interval &lt;ms&gt;] [--apply] [--only-pids 123,456] [--dry-run]</c>
///
/// 默认 **dry-run**：只读当前值、打印决策，绝不写进程。
/// 只有显式 <c>--apply</c> 才真实写入；<c>--only-pids</c> 再把可写范围收窄到指定 pid。
/// Ctrl+C 会走 finally：Close("clean-exit") + Dispose，保证 jsonl 有尾记录。
/// </summary>
public static class WatchCommand
{
    private const int DefaultIntervalMs = 1000;
    private const int MinIntervalMs = 100;
    private const int MaxIntervalMs = 60000;

    private static readonly ManualResetEventSlim Wake = new(false);
    private static volatile bool _stop;

    public static int Run(string[] args)
    {
        _stop = false;

        Options options;
        try
        {
            var parsed = Parse(args);
            if (parsed is null)
            {
                PrintUsage();
                return 0;
            }

            options = parsed;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine("watch: " + ex.Message);
            Console.Error.WriteLine("run 'Fb.Cli watch --help' for usage.");
            return 2;
        }

        return RunWatch(options);
    }

    private static int RunWatch(Options options)
    {
        var apply = options.Apply && !options.DryRun;
        var profile = options.Profile is { } tier ? PolicyProfile.ForTier(tier) : PolicyProfile.Default;

        WriteThroughJournal? journal = null;
        ForegroundTracker? tracker = null;

        void OnCancel(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true; // 自己决定退出时机，保证 close 记录写完
            _stop = true;
            Wake.Set();
        }

        Console.CancelKeyPress += OnCancel;

        try
        {
            var engine = new PolicyEngine(profile);

            if (apply)
            {
                journal = WriteThroughJournal.Create(options.JournalDirectory);
                journal.Begin("cli-watch");
                Console.WriteLine("journal: " + journal.FilePath);
            }

            var applier = new ActionApplier(
                ProcessControl.Default,
                journal,
                new ActionApplierOptions
                {
                    DryRun = !apply,
                    OnlyPids = options.OnlyPids,
                    VerifyAfterApply = true,
                });

            tracker = new ForegroundTracker(new ForegroundTrackerOptions
            {
                PollIntervalMs = options.IntervalMs,
                ResolveSnapshot = true,
            });
            tracker.Changed += (_, _) => Wake.Set();
            tracker.Start();

            Console.WriteLine(
                $"watch mode: {(apply ? "APPLY" : "DRY-RUN")} tier={profile.Tier} interval={options.IntervalMs}ms " +
                $"only-pids={(options.OnlyPids is null ? "all" : string.Join(',', options.OnlyPids))} " +
                $"lock-pid={(options.LockPid is { } lockPid ? lockPid.ToString(CultureInfo.InvariantCulture) : "none")} " +
                $"hook={(tracker.HookRegistered ? "win-event" : "poll-only")}");

            var deadline = options.DurationSeconds is { } seconds
                ? Environment.TickCount64 + (seconds * 1000L)
                : long.MaxValue;

            var lastForegroundPid = -1;
            var lastForegroundKey = string.Empty;
            var lastRosterKey = string.Empty;
            var nextRosterScan = 0L;
            var nextRefresh = 0L;
            var iterations = 0;
            var writeCount = 0;
            var mismatchCount = 0;
            var fieldSkipCount = 0;
            var startTick = Environment.TickCount64;

            while (!_stop && Environment.TickCount64 < deadline)
            {
                var now = Environment.TickCount64;
                var hasForeground = tracker.TryGetCurrent(out var current);
                var foregroundPid = options.LockPid ?? (hasForeground ? current.Pid : 0);

                // --lock-pid（PLAN §3.5「手动锁定前台进程」）：目标固定，但 --apply 下每 2s 重放一次，
                // 万一被别的软件改回去能拉回来；dry-run 不重放，避免日志刷屏。
                var refreshDue = apply && now >= nextRefresh;
                var needForeground = foregroundPid > 0 && (foregroundPid != lastForegroundPid || refreshDue);
                var needRoster = options.Verbose && (needForeground || now >= nextRosterScan);

                if (needForeground || needRoster)
                {
                    var all = ProcessEnumerator.EnumerateAll();
                    iterations++;

                    if (needRoster)
                    {
                        nextRosterScan = now + options.IntervalMs;
                        // 巡检只读：把全机进程都过一遍决策，才能证明白名单真的被 skip（而不是被漏掉）。
                        var roster = engine.DecideAll(
                            all,
                            foregroundPid,
                            options.OnlyPids,
                            includeBackground: true);
                        var rosterKey = BuildRosterKey(roster);
                        if (rosterKey != lastRosterKey)
                        {
                            PrintRoster(roster, options.ShowAll);
                            lastRosterKey = rosterKey;
                        }
                    }

                    if (needForeground)
                    {
                        lastForegroundPid = foregroundPid;
                        nextRefresh = now + 2000;
                        var snapshot = FindSnapshot(all, foregroundPid) ?? ProcessEnumerator.ReadOne(foregroundPid);
                        var byPid = all.ToDictionary(process => process.Pid);
                        var decision = engine.DecideForeground(snapshot, byPid);
                        var decisionKey = DescribeDecisionKey(decision);
                        if (options.Verbose || decisionKey != lastForegroundKey)
                        {
                            PrintDecision(decision);
                            lastForegroundKey = decisionKey;
                        }

                        var outcome = applier.Apply(decision);
                        writeCount += outcome.AppliedCount;
                        mismatchCount += outcome.MismatchCount;
                        fieldSkipCount += outcome.SkippedCount;

                        if (options.Verbose || outcome.AnyWrite || outcome.WouldApplyCount > 0)
                        {
                            PrintOutcome(outcome);
                        }
                    }
                }

                Wake.Wait(150);
                Wake.Reset();
            }

            var elapsed = (Environment.TickCount64 - startTick) / 1000.0;
            Console.WriteLine(
                $"summary: events={tracker.EventCount} polls={tracker.PollCount} iterations={iterations} " +
                $"writes={writeCount} verify-mismatch={mismatchCount} field-skips={fieldSkipCount} " +
                $"ignored-hosts={tracker.IgnoredHostCount} resolve-failures={tracker.ResolveFailureCount} " +
                $"elapsed={elapsed.ToString("0.0", CultureInfo.InvariantCulture)}s");

            if (tracker.LastError is { } error)
            {
                Console.WriteLine("last-error: " + error);
            }

            if (apply && options.LockPid is { } lockedPid)
            {
                PrintFinalReadback(lockedPid);
            }

            return 0;
        }
        finally
        {
            Console.CancelKeyPress -= OnCancel;
            tracker?.Dispose();

            if (journal is not null)
            {
                try
                {
                    journal.Close("clean-exit");
                }
                finally
                {
                    journal.Dispose();
                    Console.WriteLine("journal closed: " + journal.FilePath);
                }
            }
        }
    }

    /// <summary>退出前对锁定进程做一次只读复核（--apply 验收用：证明写入真的留在进程上）。</summary>
    private static void PrintFinalReadback(int pid)
    {
        var target = ProcessTarget.FromPid(pid);
        var control = ProcessControl.Default;
        var builder = new System.Text.StringBuilder(96);
        foreach (var field in new[] { ProcessField.PriorityClass, ProcessField.PowerThrottling, ProcessField.MemoryPriority })
        {
            var read = control.Read(target, field);
            builder.Append(field.Name()).Append('=')
                .Append(read.Ok ? FieldValueText.Describe(read.Value) : "read-failed/" + read.Error.Token())
                .Append(' ');
        }

        Console.WriteLine($"readback pid={pid}: {builder.ToString().TrimEnd()}");
    }

    private static void PrintDecision(PolicyDecision decision)
    {
        var role = decision.Role == PolicyRole.Foreground ? "foreground" : "background";
        if (decision.IsSkipped)
        {
            Console.WriteLine(
                $"[{Now()}] {role} pid={decision.Pid} name={NameOf(decision)} skip={decision.SkipToken} detail={decision.SkipDetail}");
            return;
        }

        Console.WriteLine(
            $"[{Now()}] {role} pid={decision.Pid} name={NameOf(decision)} tier={decision.Tier} " +
            $"class={decision.Classification} actions={decision.Actions.Count}");
    }

    private static void PrintOutcome(ApplyOutcome outcome)
    {
        if (outcome.Fields.Count > 0)
        {
            Console.WriteLine("    " + outcome.Describe());
        }
    }

    private static void PrintRoster(IReadOnlyList<PolicyDecision> roster, bool showAll)
    {
        var skipped = roster.Where(decision => decision.IsSkipped).ToList();
        var adjustable = roster.Where(decision => !decision.IsSkipped).ToList();

        Console.WriteLine(
            $"[{Now()}] roster: total={roster.Count} adjustable={adjustable.Count} protected={skipped.Count}");

        foreach (var group in skipped.GroupBy(decision => decision.SkipToken).OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            var members = group.Select(decision => $"{NameOf(decision)}({decision.Pid})").Distinct().Take(14);
            Console.WriteLine($"    skip {group.Key,-14} {group.Count(),3}: {string.Join(' ', members)}");
        }

        if (showAll)
        {
            foreach (var decision in adjustable.Take(40))
            {
                Console.WriteLine(
                    $"    adjustable pid={decision.Pid,-6} {NameOf(decision),-24} tier={decision.Tier} actions={decision.Actions.Count}");
            }
        }
    }

    private static string BuildRosterKey(IReadOnlyList<PolicyDecision> roster)
    {
        // 只在"保护名单的构成"变化时重印，避免刷屏。
        return string.Join(
            ';',
            roster
                .Where(decision => decision.IsSkipped)
                .Select(decision => decision.Pid + ":" + decision.SkipToken)
                .OrderBy(text => text, StringComparer.Ordinal));
    }

    private static string DescribeDecisionKey(PolicyDecision decision)
    {
        var fields = string.Join(',', decision.Actions.Select(rule => rule.Field + "=" + FieldValueText.Serialize(rule.Value)));
        return $"{decision.Role}|{decision.Tier}|{decision.SkipToken}|{decision.Classification}|{fields}";
    }

    private static string NameOf(PolicyDecision decision) =>
        string.IsNullOrEmpty(decision.Name) ? "?" : decision.Name;

    private static string Now() =>
        DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static ProcessSnapshot? FindSnapshot(IReadOnlyList<ProcessSnapshot> all, int pid)
    {
        foreach (var snapshot in all)
        {
            if (snapshot.Pid == pid)
            {
                return snapshot;
            }
        }

        return null;
    }

    private sealed class Options
    {
        public bool Verbose { get; init; }

        public bool Apply { get; init; }

        public bool DryRun { get; init; }

        public bool ShowAll { get; init; }

        public int IntervalMs { get; init; } = DefaultIntervalMs;

        public IReadOnlySet<int>? OnlyPids { get; init; }

        /// <summary>手动锁定前台目标（PLAN §3.5）；null = 跟随真实前台。</summary>
        public int? LockPid { get; init; }

        public PolicyTier? Profile { get; init; }

        public int? DurationSeconds { get; init; }

        public string? JournalDirectory { get; init; }
    }

    private static Options? Parse(string[] args)
    {
        var verbose = false;
        var apply = false;
        var dryRun = false;
        var showAll = false;
        var interval = DefaultIntervalMs;
        HashSet<int>? onlyPids = null;
        int? lockPid = null;
        PolicyTier? profile = null;
        int? duration = null;
        string? journalDir = null;

        // Program.Main 把整条 argv 传进来，第一个是子命令名。
        var index = args.Length > 0 && string.Equals(args[0], "watch", StringComparison.OrdinalIgnoreCase) ? 1 : 0;

        for (; index < args.Length; index++)
        {
            var arg = args[index];
            switch (arg)
            {
                case "--verbose":
                case "-v":
                    verbose = true;
                    break;
                case "--apply":
                    apply = true;
                    break;
                case "--dry-run":
                    dryRun = true;
                    break;
                case "--all":
                    showAll = true;
                    break;
                case "--help":
                case "-h":
                    return null;
                case "--interval":
                    interval = ParseInt(Next(args, ref index, arg), arg);
                    break;
                case "--duration":
                    duration = ParseInt(Next(args, ref index, arg), arg);
                    break;
                case "--only-pids":
                    onlyPids = ParsePids(Next(args, ref index, arg), arg);
                    break;
                case "--lock-pid":
                    lockPid = ParseInt(Next(args, ref index, arg), arg);
                    if (lockPid <= 0)
                    {
                        throw new ArgumentException("--lock-pid expects a positive pid");
                    }

                    break;
                case "--tier":
                {
                    var text = Next(args, ref index, arg);
                    if (!PolicyProfile.TryParse(text, out var parsedTier))
                    {
                        throw new ArgumentException($"unknown tier '{text}' (expected light|standard|extreme)");
                    }

                    profile = parsedTier;
                    break;
                }
                case "--journal-dir":
                    journalDir = Next(args, ref index, arg);
                    break;
                default:
                    throw new ArgumentException($"unknown argument '{arg}'");
            }
        }

        if (interval < MinIntervalMs || interval > MaxIntervalMs)
        {
            throw new ArgumentException($"--interval must be {MinIntervalMs}..{MaxIntervalMs}");
        }

        if (apply && onlyPids is null)
        {
            // 不是硬性拦截，但必须非常醒目：用户主力机上不该有"无范围 apply"。
            Console.Error.WriteLine(
                "watch: WARNING --apply without --only-pids will write every adjustable process on this machine.");
        }

        return new Options
        {
            Verbose = verbose,
            Apply = apply,
            DryRun = dryRun,
            ShowAll = showAll,
            IntervalMs = interval,
            OnlyPids = onlyPids,
            LockPid = lockPid,
            Profile = profile,
            DurationSeconds = duration,
            JournalDirectory = journalDir,
        };
    }

    private static string Next(string[] args, ref int index, string flag)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException($"{flag} requires a value");
        }

        return args[++index];
    }

    private static int ParseInt(string text, string flag)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw new ArgumentException($"{flag} expects an integer, got '{text}'");
        }

        return value;
    }

    private static HashSet<int> ParsePids(string text, string flag)
    {
        var set = new HashSet<int>();
        foreach (var part in text.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid) || pid <= 0)
            {
                throw new ArgumentException($"{flag} expects comma separated pids, got '{part}'");
            }

            set.Add(pid);
        }

        if (set.Count == 0)
        {
            throw new ArgumentException($"{flag} needs at least one pid");
        }

        return set;
    }

    private static void PrintUsage()
    {
        Console.WriteLine("usage: Fb.Cli watch [options]");
        Console.WriteLine();
        Console.WriteLine("  --verbose, -v     print every decision (including the protected-process roster)");
        Console.WriteLine("  --dry-run         print decisions only, never write (DEFAULT)");
        Console.WriteLine("  --apply           actually write priority / power-throttling / memory-priority");
        Console.WriteLine("  --only-pids LIST  restrict writable pids, e.g. --only-pids 1234,5678");
        Console.WriteLine("  --lock-pid PID    pin this pid as the foreground target (PLAN 3.5 manual lock)");
        Console.WriteLine("  --interval MS     foreground poll fallback interval (default 1000)");
        Console.WriteLine("  --tier TIER       light | standard | extreme (default standard)");
        Console.WriteLine("  --duration SEC    stop after N seconds (handy for scripts)");
        Console.WriteLine("  --journal-dir DIR session jsonl directory (default %LOCALAPPDATA%\\ForegroundBooster\\sessions)");
        Console.WriteLine("  --all             with --verbose, also list adjustable processes");
        Console.WriteLine("  --help, -h        this text");
    }
}
