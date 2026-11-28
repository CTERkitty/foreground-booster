using System.Globalization;
using System.Text;
using System.Text.Json;
using Fb.Core;

namespace Fb.Cli.Commands;

/// <summary>MemCleanCommand 的 JSON / 人类摘要输出。T12 从 MemCleanCommand.cs 逐字搬迁，字段名与文案逐字未改。</summary>
public static partial class MemCleanCommand
{
    private static Dictionary<string, object?> BuildJson(
        MemoryCleanResult result,
        MemoryCleanOptions options,
        string configPath,
        IReadOnlyList<string> configNotes,
        IReadOnlyList<int> onlyPids,
        bool requireUserIdle) =>
        new(StringComparer.Ordinal)
        {
            ["tool"] = "memclean",
            ["schema"] = "fb.memclean/1",
            ["dryRun"] = result.DryRun,
            ["trigger"] = result.Trigger,
            ["startedUtc"] = result.StartedAtUtc.ToString("o", CultureInfo.InvariantCulture),
            ["durationMs"] = Math.Round(result.DurationMs, 1),
            ["options"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["thresholdMb"] = options.ThresholdMb,
                ["idleMinutes"] = options.IdleMinutes,
                ["maxProcesses"] = options.MaxProcesses,
                ["thresholdPercent"] = options.ThresholdPercent,
                ["intervalMinutes"] = options.IntervalMinutes,
                // T9 门禁阈值 + 固定节奏（节奏不可配置，这里只回显以便验收对账）。
                ["idleCpuPercent"] = options.IdleCpuPercent,
                ["idleInputMinutes"] = options.IdleInputMinutes,
                ["scheduledIntervalMinutes"] = MemoryCleanScheduler.ScheduledIntervalMinutes,
                ["cooldownMinutes"] = MemoryCleanScheduler.CooldownMinutes,
                ["configPath"] = configPath,
                ["clampNotes"] = options.ClampNotes,
                ["configNotes"] = configNotes,
            },
            ["memory"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["before"] = DescribeMemory(result.Before),
                ["after"] = DescribeMemory(result.After),
                ["processReleasedBytes"] = result.ProcessReleasedBytes,
                ["processReleasedMb"] = result.ProcessReleasedMb,
                ["systemDeltaBytes"] = result.SystemDeltaBytes,
                ["releasedSource"] = result.ReleasedSource,
            },
            ["scannedProcesses"] = result.ScannedProcesses,
            ["candidateCount"] = result.CandidateCount,
            ["trimmedCount"] = result.TrimmedCount,
            ["skippedCount"] = result.SkippedCount,
            ["truncatedByLimit"] = result.TruncatedByLimit,
            ["foregroundPid"] = result.ForegroundPid,
            ["userIdleMinutes"] = result.UserIdleMinutes,
            ["userActive"] = result.UserActive,
            // 门槛是否生效：false = 手动触发（userActive 只作展示/提示），true = 自动触发（真的挡）。
            ["requireUserIdle"] = requireUserIdle,
            // T9：空闲门禁实测值 + 判定。非 --scheduled 时为 null（那些路径不过门禁）。
            ["gate"] = result.Gate is null ? null : DescribeGate(result.Gate),
            ["blockedBy"] = result.BlockedBy,
            ["onlyPids"] = onlyPids.Count == 0 ? null : onlyPids.ToArray(),
            ["blockedSkipToken"] = result.LastBlockedSkipToken,
            ["cooldownRemainingSeconds"] = result.CooldownRemainingSeconds is { } seconds ? Math.Round(seconds, 1) : null,
            ["journalPath"] = result.JournalPath,
            ["excluded"] = result.ExcludedCounts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            ["skipCounts"] = result.SkipCounts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal),
            ["candidates"] = result.Candidates.Select(candidate => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["pid"] = candidate.Pid,
                ["name"] = candidate.Name,
                ["path"] = candidate.Path,
                ["workingSetMb"] = candidate.WorkingSetMb,
                ["createTimeUtc"] = candidate.CreateTimeUtc?.ToString("o", CultureInfo.InvariantCulture),
                ["creationFileTime"] = candidate.CreationFileTime,
            }).ToList(),
            ["processes"] = result.Processes.Select(process => new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["pid"] = process.Pid,
                ["name"] = process.Name,
                ["path"] = process.Path,
                ["createTimeUtc"] = process.CreateTimeUtc?.ToString("o", CultureInfo.InvariantCulture),
                ["beforeBytes"] = process.BeforeBytes,
                ["afterBytes"] = process.AfterBytes,
                ["releasedBytes"] = process.ReleasedBytes,
                ["beforeMb"] = process.BeforeMb,
                ["afterMb"] = process.AfterMb,
                ["releasedKb"] = process.ReleasedKb,
                ["result"] = process.Result,
                ["reason"] = process.Reason,
                ["detail"] = process.Detail,
            }).ToList(),
            ["standby"] = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["outcome"] = result.Standby.Outcome.ToString(),
                ["token"] = result.Standby.Token,
                ["ntStatus"] = "0x" + unchecked((uint)result.Standby.NtStatus).ToString("X8", CultureInfo.InvariantCulture),
                ["detail"] = result.Standby.Detail,
            },
        };

    private static Dictionary<string, object?> DescribeMemory(MemoryStatus status) =>
        new(StringComparer.Ordinal)
        {
            ["ok"] = status.Ok,
            ["totalBytes"] = status.TotalBytes,
            ["availBytes"] = status.AvailBytes,
            ["usedBytes"] = status.UsedBytes,
            ["loadPercent"] = status.LoadPercent,
            ["availGb"] = Math.Round(status.AvailBytes / 1024.0 / 1024.0 / 1024.0, 2),
            ["totalGb"] = Math.Round(status.TotalBytes / 1024.0 / 1024.0 / 1024.0, 2),
            ["sampledAtUtc"] = status.SampledAtUtc.ToString("o", CultureInfo.InvariantCulture),
        };

    /// <summary>门禁块的 JSON 形状：实测值与判定分开存，测不出来的项是 <c>null</c>（不是 0）。</summary>
    private static Dictionary<string, object?> DescribeGate(MemoryCleanGateResult gate) =>
        new(StringComparer.Ordinal)
        {
            ["cpuIdlePercent"] = gate.CpuOk ? Math.Round(gate.CpuIdlePercent, 1) : null,
            ["cpuOk"] = gate.CpuOk,
            ["cpuSampleMs"] = gate.CpuSampleMs,
            ["cpuThresholdPercent"] = gate.CpuThresholdPercent,
            ["inputIdleMinutes"] = gate.InputOk ? Math.Round(gate.InputIdleMinutes, 1) : null,
            ["inputOk"] = gate.InputOk,
            ["inputThresholdMinutes"] = gate.InputThresholdMinutes,
            ["fullscreen"] = gate.FullscreenKnown ? gate.Fullscreen : null,
            ["fullscreenKnown"] = gate.FullscreenKnown,
            ["decision"] = gate.DecisionToken,
            ["reason"] = gate.Reason,
            ["failures"] = gate.Failures.ToArray(),
            ["foregroundDetail"] = gate.ForegroundDetail,
            ["sampledAtUtc"] = gate.SampledAtUtc.ToString("o", CultureInfo.InvariantCulture),
            ["describe"] = gate.Describe(),
        };

    private static void WriteHumanSummary(
        TextWriter writer,
        MemoryCleanResult result,
        MemoryCleanOptions options,
        string configPath,
        IReadOnlyList<string> configNotes,
        bool requireUserIdle)
    {
        var text = new StringBuilder();

        text.AppendLine("memclean - 后台进程工作集修剪（不可回滚，无需管理员）");
        text.AppendLine("mode      : " + (result.DryRun ? "dry-run（不动作）" : "execute") + "  trigger=" + result.Trigger);
        text.AppendLine("config    : " + configPath);
        text.AppendLine("options   : " + options.Describe());
        text.AppendLine("cooldown  : " + MemoryCleanScheduler.CooldownMinutes + " 分钟（固定常量，不可配置）");

        if (result.Gate is { } gate)
        {
            text.AppendLine("gate      : " + gate.Describe()
                            + "（阈值 cpu>=" + gate.CpuThresholdPercent + "% input>=" + gate.InputThresholdMinutes + " 分钟）");
            if (gate.Failures.Count > 0)
            {
                text.AppendLine("gate-fail : " + gate.FailuresText);
            }
        }

        foreach (var note in configNotes)
        {
            text.AppendLine("config-note: " + note);
        }

        foreach (var note in options.ClampNotes)
        {
            text.AppendLine("clamp-note : " + note);
        }

        if (result.Before.Ok)
        {
            text.AppendLine("memory    : " + result.Before.Describe() + " -> " + result.After.Describe());
        }
        else
        {
            text.AppendLine("memory    : 采样失败（win32=" + result.Before.Win32Error + "）");
        }

        text.AppendLine("scanned   : " + result.ScannedProcesses + " 个进程，候选 " + result.CandidateCount +
                        " 个，截断 " + result.TruncatedByLimit + " 个");
        // 这句只在 userActive 时给说明：手动触发时门槛不生效，要说清楚"为什么还照剪"；
        // 自动触发时保持原本文案（用户正在使用，本轮不修剪）。
        var userNote = !result.UserActive
            ? string.Empty
            : requireUserIdle
                ? "（用户正在使用，本轮不修剪）"
                : "（手动清理，不受空闲门槛限制）";

        text.AppendLine("user      : 空闲 " + result.UserIdleMinutes + " 分钟" + userNote);
        text.AppendLine("foreground: pid=" + (result.ForegroundPid?.ToString(CultureInfo.InvariantCulture) ?? "none"));

        if (result.ExcludedCounts.Count > 0)
        {
            var excluded = result.ExcludedCounts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => pair.Key + "=" + pair.Value);
            text.AppendLine("excluded  : " + string.Join(", ", excluded));
        }

        if (result.BlockedBy is { } blocked)
        {
            text.AppendLine("blocked   : " + result.LastBlockedSkipToken +
                            (result.CooldownRemainingSeconds is { } remaining
                                ? "（剩余 " + Math.Round(remaining, 0) + " 秒）"
                                : string.Empty));
            writer.Write(text.ToString());
            return;
        }

        if (result.Candidates.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("候选（按工作集降序）：");
            foreach (var candidate in result.Candidates)
            {
                text.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "  pid {0,-6} {1,-28} {2,7} MB  {3}",
                    candidate.Pid,
                    Truncate(candidate.Name, 28),
                    candidate.WorkingSetMb,
                    candidate.Path ?? "(no-path)"));
            }
        }

        if (result.Processes.Count > 0)
        {
            text.AppendLine();
            text.AppendLine("逐进程结果：");
            foreach (var process in result.Processes)
            {
                text.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "  pid {0,-6} {1,-28} before={2}MB after={3} released={4} {5}{6}",
                    process.Pid,
                    Truncate(process.Name, 28),
                    process.BeforeMb,
                    process.AfterMb?.ToString(CultureInfo.InvariantCulture) ?? "n/a",
                    process.ReleasedKb is { } kb ? kb + "KB" : "n/a",
                    process.Result,
                    process.Reason is null ? string.Empty : " (" + process.Reason + ")"));
            }
        }

        text.AppendLine();
        text.AppendLine("process-level released : " + result.ProcessReleasedMb + " MB（主口径，逐进程 Σ before-after）");
        text.AppendLine("system avail delta     : " + MemoryStatus.ToMegabytes(result.SystemDeltaBytes) +
                        " MB（整机对照，会被其他进程活动污染）");
        text.AppendLine("standby purge          : " + result.Standby);

        if (result.SkipCounts.Count > 0)
        {
            var skips = result.SkipCounts
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => "skipped:" + pair.Key + "=" + pair.Value);
            text.AppendLine("skip                   : " + string.Join(", ", skips));
        }

        if (result.JournalPath is { } journal)
        {
            text.AppendLine("journal                : " + journal);
        }

        text.AppendLine();
        text.AppendLine("说明：本机可用内存通常充足，释放量小是预期结果；工作集修剪不减少总内存占用，只是把页换出、按需重读。");

        writer.Write(text.ToString());
    }

    private static string Truncate(string text, int max) =>
        text.Length <= max ? text : text[..(max - 1)] + "…";
}
