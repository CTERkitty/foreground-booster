using Fb.Core;

namespace Fb.App.Engine;

/// <summary>EngineHost 的前台落地与结果上报（Apply 批次 / 恢复摘要 / 事件 Raise）。T12 从 EngineHost.cs 逐字搬迁，方法体与状态机语义逐字未改。</summary>
public sealed partial class EngineHost : IDisposable
{
    private async Task ApplyInitialBackgroundAsync()
    {
        try
        {
            IReadOnlyList<ProcessSnapshot> all;
            try
            {
                all = await Task.Run(() => ProcessEnumerator.EnumerateAll()).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.WriteNow(LogLevel.Error, "event=enumerate-failed ex=\"" + Log.Flatten(ex) + "\"");
                RaiseNotice("枚举进程失败：" + ex.Message, isError: true);
                return;
            }

            if (State != EngineState.Running)
            {
                return;
            }

            var foregroundPid = _tracker?.Current?.Pid ?? 0;
            IReadOnlyList<PolicyDecision> decisions;
            try
            {
                decisions = _policy.DecideAll(all, foregroundPid, _onlyPids);
            }
            catch (Exception ex)
            {
                Log.WriteNow(LogLevel.Error, "event=decide-all-failed ex=\"" + Log.Flatten(ex) + "\"");
                return;
            }

            var rows = new List<AppliedRow>(64);
            var skippedRows = 0;

            await _applyGate.WaitAsync().ConfigureAwait(false);
            try
            {
                foreach (var decision in decisions)
                {
                    if (State != EngineState.Running)
                    {
                        break;
                    }

                    if (decision.IsSkipped)
                    {
                        // 只要少量 skip 行给用户看"为什么没管它"，不把 300 个进程刷满表格。
                        if (skippedRows < 40 && decision.Pid != Environment.ProcessId)
                        {
                            rows.Add(SkipRow(decision));
                            skippedRows++;
                        }

                        continue;
                    }

                    if (!decision.HasWork)
                    {
                        continue;
                    }

                    ApplyOne(decision, rows);
                }
            }
            finally
            {
                _applyGate.Release();
            }

            if (rows.Count > 0)
            {
                RaiseApplied(rows);
            }

            // T14：Start 全量已经把命中自定义规则的进程设过一遍了，把它们登记成"已设过"，
            // 免得 30 秒兜底再读一遍（读回相同 → Unchanged → 不写，无害，但没必要）。
            // 关键是"登记"这件事本身：兜底只为首次出现的进程设一次，登记过就不再重设（约束 A）。
            MarkCpuRulesApplied(decisions);

            Log.Info("event=engine-initial-apply rows=" + rows.Count + " decisions=" + decisions.Count);
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=initial-apply-failed ex=\"" + Log.Flatten(ex) + "\"");
        }
    }

    private void OnForegroundChanged(object? sender, ForegroundChangedEventArgs e)
    {
        // 抖动源识别必须在切线程之前同步跑：它只维护一个小状态机，几微秒的事，
        // 但要保证「谁先到谁先入账」的顺序，否则窗口内的次数统计会乱。
        long nowMs = Environment.TickCount64;
        var verdict = _jitter.Observe(e.Info.Pid, nowMs, UserActivity.ActiveWithin(JitterUserActiveSeconds));
        if (verdict.Skip && _settings.Current.AutoSkipJitter)
        {
            if (verdict.Reason == "flagged")
            {
                // 只在新判定出来的那一次记一行，避免每 3 秒刷一条日志。
                Log.Info("event=jitter-skip pid=" + e.Info.Pid
                    + " name=\"" + (e.Info.Name ?? "?") + "\""
                    + " title=\"" + (e.Info.WindowTitle ?? "") + "\"");
            }

            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await _applyGate.WaitAsync().ConfigureAwait(false);
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            try
            {
                if (State != EngineState.Running)
                {
                    return;
                }

                var info = e.Info;
                var rows = new List<AppliedRow>(6);
                string? note = null;

                var snapshot = TryReadOne(info.Pid);
                if (snapshot is null)
                {
                    RaiseForeground(info, rows, "读不到该进程信息（可能已退出）");
                    return;
                }

                if (IsUserWhitelisted(snapshot.Name))
                {
                    RaiseForeground(info, rows, "在您的用户白名单中，未调整");
                    return;
                }

                var decision = _policy.Decide(snapshot, PolicyRole.Foreground, byPid: null, onlyPids: _onlyPids);
                if (decision.IsSkipped)
                {
                    note = UiText.HumanizeSkip(decision.SkipToken);
                }
                else
                {
                    ApplyOne(decision, rows);
                }

                // 旧前台降回后台：不这么做的话，切换几次之后全机都是"前台档"。
                // 但如果旧前台正是被抖动规则跳过的进程，我们从没压制过它，也就不该降回它。
                if (e.Previous is { Pid: > 0 } previous && previous.Pid != info.Pid && !IsJitterSkipped(previous.Pid))
                {
                    var previousSnapshot = TryReadOne(previous.Pid);
                    if (previousSnapshot is not null && !IsUserWhitelisted(previousSnapshot.Name))
                    {
                        var back = _policy.Decide(previousSnapshot, PolicyRole.Background, byPid: null, onlyPids: _onlyPids);
                        if (!back.IsSkipped && back.HasWork)
                        {
                            ApplyOne(back, rows);
                        }
                    }
                }

                if (rows.Count > 0)
                {
                    RaiseApplied(rows);
                }

                RaiseForeground(info, rows, note);
            }
            catch (Exception ex)
            {
                Log.WriteNow(LogLevel.Error, "event=foreground-apply-failed ex=\"" + Log.Flatten(ex) + "\"");
            }
            finally
            {
                _applyGate.Release();
            }
        });
    }

    /// <summary>该 pid 是否正被抖动规则跳过（从没压制过它，也就不需要降回）。</summary>
    private bool IsJitterSkipped(int pid)
        => _settings.Current.AutoSkipJitter && _jitter.IsSuppressed(pid, Environment.TickCount64);

    private void ApplyOne(PolicyDecision decision, List<AppliedRow> rows)
    {
        var applier = _applier;
        if (applier is null)
        {
            return;
        }

        ApplyOutcome outcome;
        try
        {
            outcome = applier.Apply(decision);
        }
        catch (Exception ex)
        {
            Log.WriteNow(LogLevel.Error, "event=apply-exception pid=" + decision.Pid + " ex=\"" + Log.Flatten(ex) + "\"");
            rows.Add(new AppliedRow(DateTime.UtcNow, decision.Pid, decision.Name ?? "?", "", "", "", "失败",
                ex.GetType().Name + ": " + ex.Message));
            return;
        }

        var role = decision.Role == PolicyRole.Foreground ? "前台" : "后台";
        foreach (var field in outcome.Fields)
        {
            var status = field.Status switch
            {
                ApplyFieldStatus.Applied => decision.Role == PolicyRole.Foreground ? "已提升" : "已压制",
                ApplyFieldStatus.Unchanged => "已是目标值",
                ApplyFieldStatus.VerifyMismatch => "读回不一致",
                ApplyFieldStatus.WouldApply => "试运行",
                _ => "跳过：" + UiText.HumanizeSkip(field.Reason ?? field.Error.Token()),
            };

            var before = field.Before is { } b ? FieldValueText.Describe(b) : "?";
            var after = field.Status == ApplyFieldStatus.Applied
                ? (field.ReadBack is { } rb ? FieldValueText.Describe(rb) : (field.After is { } a ? FieldValueText.Describe(a) : "?"))
                : (field.After is { } a2 ? FieldValueText.Describe(a2) : (field.ReadBack is { } rb2 ? FieldValueText.Describe(rb2) : "-"));

            rows.Add(new AppliedRow(
                DateTime.UtcNow,
                decision.Pid,
                decision.Name ?? "?",
                field.Field.Name(),
                before,
                after,
                status,
                decision.Role == PolicyRole.Foreground ? role + "·" + decision.Explanation : role));
        }
    }

    private static AppliedRow SkipRow(PolicyDecision decision) => new(
        DateTime.UtcNow,
        decision.Pid,
        decision.Name ?? "?",
        "",
        "",
        "",
        "跳过：" + UiText.HumanizeSkip(decision.SkipToken),
        decision.DescribeReason());

    private static ProcessSnapshot? TryReadOne(int pid)
    {
        if (pid <= 0)
        {
            return null;
        }

        try
        {
            var snapshot = ProcessEnumerator.ReadOne(pid);
            return snapshot.Usable ? snapshot : null;
        }
        catch (Exception ex)
        {
            Log.Debug("event=read-one-failed pid=" + pid + " ex=" + ex.GetType().Name);
            return null;
        }
    }

    // ------------------------------------------------------------------
    // 恢复结果 → UI 行
    // ------------------------------------------------------------------

    private static RecoverySummaryEventArgs BuildRecovery(SessionRestoreReport? report, string reason, bool fromStartupRecovery)
    {
        if (report is null)
        {
            return new RecoverySummaryEventArgs
            {
                Kind = reason,
                Summary = "没有需要恢复的改动",
                FromStartupRecovery = fromStartupRecovery,
            };
        }

        return new RecoverySummaryEventArgs
        {
            Kind = reason,
            Restored = report.Restored,
            SkippedChanged = report.SkippedChanged,
            SkippedGone = report.SkippedGone,
            SkippedOther = report.SkippedOther,
            Failed = report.Failed,
            Total = report.Total,
            Residual = report.Residual,
            Rows = MapRestoreRows(report, reason),
            FromStartupRecovery = fromStartupRecovery,
            Summary = BuildRestoreSummary(report),
        };
    }

    private static string BuildRestoreSummary(SessionRestoreReport report)
    {
        if (report.Total == 0)
        {
            return "没有需要恢复的改动";
        }

        var text = "恢复 " + report.Restored + " / " + report.Total + " 项；跳过 "
                   + (report.SkippedChanged + report.SkippedGone + report.SkippedOther) + " 项；失败 " + report.Failed + " 项";

        // 这一类"跳过"不是"已经没问题了"：字段仍停在压制后的值，只是本机没有回滚路径。
        // 用户有权利知道，所以单独点出来，而不是混在跳过计数里。
        var notSupported = report.Entries.Count(e => e.Outcome == RestoreOutcome.SkippedNotSupported);
        if (notSupported > 0)
        {
            text += "。其中 " + notSupported + " 项字段本机不支持写回（进程重启后会回到默认值）。";
        }

        return text;
    }

    private static string BuildStartupSummary(StartupRecoveryResult result)
    {
        var skipped = result.SkippedChangedTotal + result.SkippedGoneTotal + result.Reports.Sum(r => r.SkippedOther);
        var notSupported = result.Reports.Sum(r => r.Entries.Count(e => e.Outcome == RestoreOutcome.SkippedNotSupported));

        var text = "发现 " + result.StaleCount + " 个待恢复会话：恢复 " + result.RestoredTotal
                   + " 项，跳过 " + skipped + " 项，失败 " + result.FailedTotal + " 项";

        if (notSupported > 0)
        {
            text += "。其中 " + notSupported + " 项字段本机不支持写回（进程重启后会回到默认值）";
        }

        return text;
    }

    private static IReadOnlyList<AppliedRow> MapRestoreRows(SessionRestoreReport report, string kind)
    {
        var rows = new List<AppliedRow>(report.Entries.Count);
        foreach (var entry in report.Entries)
        {
            var status = UiText.HumanizeRestoreToken(entry.Token);

            var name = string.IsNullOrWhiteSpace(entry.Record.Path)
                ? "#" + entry.Pid
                : System.IO.Path.GetFileName(entry.Record.Path!);

            // 恢复行的方向与压制行相反：Record.After 是我们当初写进去的值（= 恢复前的当前值），
            // Record.Before 才是要恢复回去的原始值。表头「原始值 / 当前值」沿用压制行的语义，
            // 所以这里写「恢复前 / 恢复目标」，避免用户看到 "3 -> 0" 误以为没恢复。
            rows.Add(new AppliedRow(
                DateTime.UtcNow,
                entry.Pid,
                name,
                entry.Field.Name(),
                entry.Record.After ?? "?",
                entry.Record.Before ?? "?",
                status,
                kind + "·" + (entry.Detail ?? entry.Error.Token())));
        }

        return rows;
    }

    // ------------------------------------------------------------------
    // 事件
    // ------------------------------------------------------------------

    private void RaiseStatus(string message)
    {
        LastStatusMessage = message;
        var args = new EngineStatusEventArgs
        {
            State = State,
            SessionId = SessionId,
            JournalPath = JournalPath,
            Tier = Tier,
            Message = message,
            PausedUntilUtc = PausedUntilUtc,
        };

        StatusChanged?.Invoke(this, args);
    }

    private void RaiseApplied(IReadOnlyList<AppliedRow> rows)
        => Applied?.Invoke(this, new AppliedBatchEventArgs { Rows = rows });

    private void RaiseForeground(ForegroundInfo? info, IReadOnlyList<AppliedRow> rows, string? note)
        => ForegroundObserved?.Invoke(this, new ForegroundEventArgs { Info = info, Rows = rows, Note = note });

    private void RaiseRecovery(RecoverySummaryEventArgs summary)
        => RecoveryCompleted?.Invoke(this, summary);

    private void RaiseMemoryCleaned(MemoryCleanResult result, string trigger)
        => MemoryCleaned?.Invoke(this, new MemoryCleanedEventArgs { Result = result, Trigger = trigger });

    private void RaiseNotice(string message, bool isError)
        => Notice?.Invoke(this, new NoticeEventArgs { Message = message, IsError = isError });
}
