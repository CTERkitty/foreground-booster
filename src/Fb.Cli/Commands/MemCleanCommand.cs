using System.Globalization;
using System.Text;
using System.Text.Json;
using Fb.Core;

namespace Fb.Cli.Commands;

/// <summary>
/// <c>Fb.Cli memclean [--dry-run] [--threshold-mb N] [--json]</c>
///
/// <para>任务书要求的三件套之外，为了能让"冷却期"和"普通权限下 standby 必然 not-admin"两条
/// 验收真实可跑，额外提供了几个**默认不改变行为**的可选开关：</para>
/// <list type="bullet">
///   <item><c>--idle-minutes N</c> / <c>--interval-minutes N</c> / <c>--max-processes N</c> /
///   <c>--threshold-percent N</c>：与本轮 CLI 的配置覆盖（不写盘，除 <c>--save</c>）。</item>
///   <item><c>--save</c>：把本轮生效的参数写回 config.json 的 <c>memClean</c> 段（其他段不动）。</item>
///   <item><c>--purge-standby</c>：**显式请求**一次低优先级 standby 清理（PLAN §9.2 动作 B）。
///   默认不请求；普通权限下它会返回 <c>not-admin</c>，这是预期结果而不是错误。</item>
///   <item><c>--config &lt;path&gt;</c>：换一份 config.json（测试用）。</item>
///   <item><c>--aggressive</c> / <c>--conservative</c>（M6）：力度档。**手动路径默认激进**
///   （standby 用 <c>cmd=4</c> 清**全部**待命页 + 候选不设数量上限、工作集门槛 1MB），
///   与用户点「立即清理」完全同一条路径；<c>--scheduled</c>（自动路径）**恒保守**，
///   两者同时给会被拒绝。</item>
/// </list>
///
/// <para>
/// <c>--json</c> 时 stdout 只有一份 JSON（人类摘要改走 stderr），脚本可以直接管道。
/// 退出码：0 = 跑完或按规则被挡下；2 = 用法错误。
/// </para>
///
/// <para>
/// 文案纪律（PLAN §9.5）：**不写"已优化 X GB"**。本机可用内存约 18GB 且并不紧张，
/// 释放量小是预期结果，输出只报实测数字与口径。
/// </para>
/// </summary>
public static partial class MemCleanCommand
{
    public const int ExitOk = 0;
    public const int ExitUsage = 2;

    private static readonly JsonSerializerOptions JsonOut = new()
    {
        WriteIndented = true,
    };

    public static int Run(string[] args)
    {
        Options options;
        try
        {
            var parsed = Parse(args);
            if (parsed is null)
            {
                PrintUsage(Console.Out);
                return ExitOk;
            }

            options = parsed;
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine("memclean: " + ex.Message);
            Console.Error.WriteLine("run 'Fb.Cli memclean --help' for usage.");
            return ExitUsage;
        }

        try
        {
            return Execute(options);
        }
        catch (Exception ex)
        {
            // CLI 的最后一层兜底：宁可给一行可读的原因，也不要抛栈给用户。
            Console.Error.WriteLine("memclean: failed: " + ex.GetType().Name + ": " + ex.Message);
            return ExitUsage;
        }
    }

    private static int Execute(Options cli)
    {
        var store = new MemoryCleanConfigStore(cli.ConfigPath);
        var config = store.Load();

        var effective = (config.Options with
        {
            ThresholdMb = cli.ThresholdMb ?? config.Options.ThresholdMb,
            IdleMinutes = cli.IdleMinutes ?? config.Options.IdleMinutes,
            MaxProcesses = cli.MaxProcesses ?? config.Options.MaxProcesses,
            ThresholdPercent = cli.ThresholdPercent ?? config.Options.ThresholdPercent,
            IntervalMinutes = cli.IntervalMinutes ?? config.Options.IntervalMinutes,

            // T9 门禁阈值：命令行覆盖 > config.json > 默认值（缺失一律走默认）。
            IdleCpuPercent = cli.IdleCpuPercent ?? config.Options.IdleCpuPercent,
            IdleInputMinutes = cli.IdleInputMinutes ?? config.Options.IdleInputMinutes,
        }).Clamped();

        if (cli.Save)
        {
            store.Save(effective, config.LastRunUtc);
        }

        MemoryCleanResult result;

        // 触发来源决定 userActive 门槛是否生效：手动（默认）= 用户明确表达意图，不受限；
        // --scheduled = 自动触发（定时/阈值），用户正在用电脑就不动手。
        var requireUserIdle = cli.Scheduled;

        // 力度档（M6）：**手动默认激进**（用户要的是立竿见影），--scheduled 恒保守。
        // 这两条合起来就是需求原话——"激进只给手动，自动清理保持低频保守"。
        var profile = cli.Scheduled
            ? MemoryCleanProfile.Conservative
            : cli.Profile ?? MemoryCleanProfile.Aggressive;

        if (cli.Scheduled)
        {
            // T9：--scheduled 一律走"空闲门禁"路线（到点 → 三门禁 → 通过才清理），不再看阈值/间隔。
            // 门禁实测值与判定无论如何都会回显（JSON 的 gate 块 / 人类摘要的 gate 行），
            // 这正是验收要断言的东西。
            if (cli.DryRun)
            {
                var gate = MemoryCleanGate.Evaluate(effective);

                var dry = MemoryCleaner.Default.Clean(
                    effective,
                    dryRun: true,
                    journal: null,
                    requestStandbyPurge: false,
                    onlyPids: cli.OnlyPids,
                    requireUserIdle: true);

                result = gate.Decision
                    ? dry with { Gate = gate }
                    : dry with
                    {
                        Trigger = MemoryCleanScheduler.BlockedTrigger,
                        BlockedBy = gate.Reason,
                        LastBlockedSkipToken = gate.SkipToken,
                        Gate = gate,
                    };
            }
            else
            {
                var scheduler = new MemoryCleanScheduler(effective, store, lastRunUtc: config.LastRunUtc);
                result = scheduler
                    .RunScheduledAsync(
                        dryRun: false,
                        requestStandbyPurge: cli.PurgeStandby,
                        onlyPids: cli.OnlyPids)
                    .GetAwaiter()
                    .GetResult();
            }
        }
        else if (cli.DryRun)
        {
            // dry-run 只看不动作：不动进程、不写日志、不受冷却期限制（否则没法反复核对候选）。
            // 档位照传：dry-run 的意义正是"假如真跑会清谁"，用保守档去预览激进档会少列一大截候选。
            result = MemoryCleaner.Default.Clean(
                effective,
                dryRun: true,
                journal: null,
                requestStandbyPurge: false,
                onlyPids: cli.OnlyPids,
                requireUserIdle: requireUserIdle,
                profile: profile);
        }
        else
        {
            var scheduler = new MemoryCleanScheduler(effective, store, lastRunUtc: config.LastRunUtc);
            result = scheduler.RunIfDue(
                dryRun: false,
                requestStandbyPurge: cli.PurgeStandby,
                onlyPids: cli.OnlyPids,
                requireUserIdle: requireUserIdle,
                profile: profile);
        }

        if (cli.Json)
        {
            var payload = BuildJson(result, effective, store.FilePath, config.Notes, cli.OnlyPids, requireUserIdle);
            Console.Out.WriteLine(JsonSerializer.Serialize(payload, JsonOut));
            WriteHumanSummary(Console.Error, result, effective, store.FilePath, config.Notes, requireUserIdle);
        }
        else
        {
            WriteHumanSummary(Console.Out, result, effective, store.FilePath, config.Notes, requireUserIdle);
        }

        return ExitOk;
    }

    // ------------------------------------------------------------------
    // 输出
    // ------------------------------------------------------------------


    // ------------------------------------------------------------------
    // 参数
    // ------------------------------------------------------------------

    private sealed record Options
    {
        public bool DryRun { get; init; }

        public bool Json { get; init; }

        public bool Save { get; init; }

        public bool PurgeStandby { get; init; }

        public int? ThresholdMb { get; init; }

        public int? IdleMinutes { get; init; }

        public int? MaxProcesses { get; init; }

        public int? ThresholdPercent { get; init; }

        public int? IntervalMinutes { get; init; }

        public string? ConfigPath { get; init; }

        /// <summary>验收/调试用：把候选收窄到这些 pid（空 = 不设限）。</summary>
        public IReadOnlyList<int> OnlyPids { get; init; } = Array.Empty<int>();

        /// <summary>T9 门禁：CPU 空闲率下限（默认取 config.json / 80，范围 50-99）。</summary>
        public int? IdleCpuPercent { get; init; }

        /// <summary>T9 门禁：键鼠空闲下限分钟数（默认取 config.json / 5，范围 1-60）。</summary>
        public int? IdleInputMinutes { get; init; }

        /// <summary>
        /// 自动触发（定时/阈值）的调用方标记：为真时保留"用户活跃不剪"门槛。
        /// 默认 false = 手动触发，用户点了「立即清理」或显式跑 CLI 就照其余条件执行。
        /// </summary>
        public bool Scheduled { get; init; }

        /// <summary>
        /// 力度档（M6）。<c>null</c> = 按触发来源自动决定：手动 → 激进档、自动（<c>--scheduled</c>）→ 保守档。
        /// 显式 <c>--aggressive</c> / <c>--conservative</c> 优先（但 <c>--scheduled</c> 下不许激进，见 Parse 的校验）。
        /// </summary>
        public MemoryCleanProfile? Profile { get; init; }
    }

    /// <summary>返回 null 表示用户要的是用法说明（<c>--help</c>）。</summary>
    private static Options? Parse(string[] args)
    {
        var options = new Options();

        for (var i = 1; i < args.Length; i++)
        {
            var arg = args[i];

            switch (arg.ToLowerInvariant())
            {
                case "--dry-run":
                    options = options with { DryRun = true };
                    break;

                case "--json":
                    options = options with { Json = true };
                    break;

                case "--save":
                    options = options with { Save = true };
                    break;

                case "--purge-standby":
                    options = options with { PurgeStandby = true };
                    break;

                case "--help":
                case "-h":
                    return null;

                case "--threshold-mb":
                    options = options with { ThresholdMb = TakeInt(args, ref i, arg) };
                    break;

                case "--idle-minutes":
                    options = options with { IdleMinutes = TakeInt(args, ref i, arg) };
                    break;

                case "--max-processes":
                    options = options with { MaxProcesses = TakeInt(args, ref i, arg) };
                    break;

                case "--threshold-percent":
                    options = options with { ThresholdPercent = TakeInt(args, ref i, arg) };
                    break;

                case "--interval-minutes":
                    options = options with { IntervalMinutes = TakeInt(args, ref i, arg) };
                    break;

                case "--idle-cpu-percent":
                    options = options with { IdleCpuPercent = TakeInt(args, ref i, arg) };
                    break;

                case "--idle-input-minutes":
                    options = options with { IdleInputMinutes = TakeInt(args, ref i, arg) };
                    break;

                case "--config":
                    options = options with { ConfigPath = TakeString(args, ref i, arg) };
                    break;

                case "--only-pid":
                    options = options with { OnlyPids = [.. options.OnlyPids, TakeInt(args, ref i, arg)] };
                    break;

                case "--scheduled":
                    options = options with { Scheduled = true };
                    break;

                case "--aggressive":
                    options = options with { Profile = MemoryCleanProfile.Aggressive };
                    break;

                case "--conservative":
                    options = options with { Profile = MemoryCleanProfile.Conservative };
                    break;

                default:
                    throw new ArgumentException("unknown argument '" + arg + "'");
            }
        }

        // --dry-run 与 --purge-standby 同时给没有意义：dry-run 承诺"不动作"。
        if (options.DryRun && options.PurgeStandby)
        {
            throw new ArgumentException("--dry-run 与 --purge-standby 不能同时使用（dry-run 不动作）");
        }

        // 自动路径只用保守档（M6 红线）：清全部 standby + 不设候选上限只给手动。
        // 这里直接拒绝而不是"悄悄降级"——静默降级会让脚本以为它要的档位生效了。
        if (options.Scheduled && options.Profile == MemoryCleanProfile.Aggressive)
        {
            throw new ArgumentException("--aggressive 与 --scheduled 不能同时使用：自动路径只用保守档（cmd=5、候选受限）");
        }

        return options;
    }

    private static int TakeInt(string[] args, ref int index, string name)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException(name + " needs a value");
        }

        var text = args[++index];
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
        {
            throw new ArgumentException(name + " expects an integer, got '" + text + "'");
        }

        return value;
    }

    private static string TakeString(string[] args, ref int index, string name)
    {
        if (index + 1 >= args.Length)
        {
            throw new ArgumentException(name + " needs a value");
        }

        return args[++index];
    }

    private static void PrintUsage(TextWriter writer)
    {
        writer.WriteLine("Fb.Cli memclean [--dry-run] [--threshold-mb N] [--json]");
        writer.WriteLine();
        writer.WriteLine("后台进程工作集修剪（PLAN §9）。不可回滚，无需管理员。");
        writer.WriteLine();
        writer.WriteLine("  --dry-run              只列候选，不动任何进程、不写日志");
        writer.WriteLine("  --threshold-mb N       候选工作集下限（默认 300，范围 50-2000）");
        writer.WriteLine("  --json                 stdout 只输出 JSON，人类摘要走 stderr");
        writer.WriteLine();
        writer.WriteLine("可选：");
        writer.WriteLine("  --idle-minutes N       本轮要求的用户空闲分钟数（默认 5，范围 1-30）");
        writer.WriteLine("  --max-processes N      单次修剪上限（默认 30，范围 5-100）");
        writer.WriteLine("  --threshold-percent N  阈值触发百分比（默认 85，范围 60-95）");
        writer.WriteLine($"  --interval-minutes N   定时触发间隔，0=关闭（默认 0，范围 {MemoryCleanOptions.MinIntervalMinutes}-{MemoryCleanOptions.MaxIntervalMinutes}）");
        writer.WriteLine("  --save                 把本轮生效参数写回 config.json 的 memClean 段");
        writer.WriteLine("  --purge-standby        显式请求低优先级 standby 清理（普通权限会返回 not-admin）");
        writer.WriteLine("                         保守档才需要它；激进档（手动默认）一律清全部待命页");
        writer.WriteLine("  --config <path>        指定 config.json（默认 %LOCALAPPDATA%\\ForegroundBooster\\config.json）");
        writer.WriteLine("  --only-pid <pid>       把候选收窄到指定 pid（可重复；验收/调试用，默认不设限）");
        writer.WriteLine("  --scheduled            以自动触发（定时/阈值）语义运行：用户活跃时不修剪；");
        writer.WriteLine("                         不加此开关 = 手动触发，不受用户空闲门槛限制");
        writer.WriteLine();
        writer.WriteLine("力度档（M6）：");
        writer.WriteLine("  --aggressive           手动激进档（**手动默认**）：standby 用 cmd=4 清全部待命页，");
        writer.WriteLine("                         候选不设数量上限、工作集门槛降到 1MB。用户点「立即清理」同此档。");
        writer.WriteLine("                         非管理员时清全部那一步会如实报 permission-denied（不假装成功）。");
        writer.WriteLine("  --conservative         手动保守档：只清低优先级待命页（cmd=5），候选按配置限制。");
        writer.WriteLine("                         自动路径（--scheduled）恒用这一档，不接受 --aggressive。");
        writer.WriteLine();
        writer.WriteLine("T9 空闲门禁（--scheduled 时生效，三门禁全部满足才动手）：");
        writer.WriteLine("  --idle-cpu-percent N   整机 CPU 空闲率下限（默认 80，范围 50-99，GetSystemTimes 双采样 1 秒）");
        writer.WriteLine("  --idle-input-minutes N 距上次键鼠输入的分钟数下限（默认 5，范围 1-60，GetLastInputInfo）");
        writer.WriteLine("                         第三门是「前台不是全屏」（复用 T3 的全屏判定，无开关）。");
        writer.WriteLine("                         任一不满足 → skipped:<reason>，且不消耗 30 分钟冷却期。");
        writer.WriteLine("                         定时节奏固定 60 分钟，不可配置。");
        writer.WriteLine();
        writer.WriteLine("冷却期固定 30 分钟，不可配置：冷却内的调用返回 skipped:cooling 且不动作。");
    }
}
