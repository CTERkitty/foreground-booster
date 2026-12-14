using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// WP3：<c>sessions\</c> 的**留存保护**测试——崩溃 / 残留会话绝不被清理。
///
/// <para>
/// <b>本文件专门盯住那个"删错就再也拿不回来"的方向。</b>保留策略的判据有四条
/// （已 sealed / 够旧 / 非门禁 / 无未确认残留），前三条已经有 <c>SnapshotRetentionTests</c>
/// 逐条钉住；这里补的是第四条，以及"崩溃会话（没有 close tail）如何被保护、又如何被恢复"。
/// </para>
///
/// <para>
/// <b>为什么残留必须保护。</b>一条 <c>result:"failed"</c> 的 <c>op:"restore"</c> 记录意味着
/// 回滚<b>没有得出确定结论</b>：那个进程字段可能还停在<b>本程序写下的值</b>上。此时会话文件是
/// 唯一能说明"谁在什么时候把哪个字段改成了什么"的证据，删掉它就把一个仍可能生效的改动变成了
/// 无主孤儿。判据因此只看内容，不看"关了多久"。
/// </para>
///
/// <para>
/// <b>全部在自建临时目录里做，绝不碰真实的 <c>%LOCALAPPDATA%\ForegroundBooster\sessions</c>。</b>
/// 与 <c>SnapshotRetentionTests</c> / <c>SessionCapTests</c> 同源的理由：本项目其它测试会往
/// 真实目录写门禁碎片，只有自建目录才说得清"哪个文件该发生什么"。
/// </para>
/// </summary>
internal static class SessionResidualRetentionTests
{
    private static readonly DateTime NowUtc = DateTime.UtcNow;

    private const string Trigger = "user-enabled:ui";

    // ------------------------------------------------------------------
    // 临时目录
    // ------------------------------------------------------------------

    private static string NewTempDirectory()
    {
        // 不用 Path.GetTempPath()：本机 agent 沙箱拒写 %TEMP%，会让写盘测试全部假失败。
        var directory = Path.Combine(AppContext.BaseDirectory, "_restest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // 清理失败不影响结论。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------------------------------
    // 构造 jsonl：直接写文本，才能精确控制"残留记录落在哪个位置"
    // ------------------------------------------------------------------

    private static string WriteSession(string directory, string sessionId, string[] lines, double ageDays)
    {
        var path = Path.Combine(directory, sessionId + ".jsonl");
        File.WriteAllText(path, string.Join("\n", lines) + "\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (ageDays > 0)
        {
            File.SetLastWriteTimeUtc(path, NowUtc.AddDays(-ageDays));
        }

        return path;
    }

    private static string Head(string sessionId) =>
        JsonSerializer.Serialize(
            new SnapshotRecord
            {
                TsUtc = NowUtc.AddDays(-40),
                Op = SnapshotOps.SessionOpen,
                Schema = FileSnapshotJournal.SchemaTag,
                Version = FileSnapshotJournal.SchemaVersion,
                SessionId = sessionId,
                App = "Fb.Tests",
                Trigger = Trigger,
                Pid = 4242,
            },
            SnapshotJson.Options);

    private static string Change(string sessionId, int pid) =>
        JsonSerializer.Serialize(
            new SnapshotRecord
            {
                TsUtc = NowUtc.AddDays(-40),
                Op = SnapshotOps.Change,
                SessionId = sessionId,
                Pid = pid,
                CreationFileTime = 0x1234,
                Field = ProcessField.PriorityClass.Name(),
                Before = "0x20",
                After = "0x80",
            },
            SnapshotJson.Options);

    /// <summary>一条回滚结果记录。<paramref name="result"/> 用 <see cref="RestoreOutcome"/> 的稳定 token。</summary>
    private static string Restore(string sessionId, int pid, RestoreOutcome outcome, string? detail = null) =>
        JsonSerializer.Serialize(
            new SnapshotRecord
            {
                TsUtc = NowUtc.AddDays(-40),
                Op = SnapshotOps.Restore,
                SessionId = sessionId,
                Pid = pid,
                CreationFileTime = 0x1234,
                Field = ProcessField.PriorityClass.Name(),
                Before = "0x20",
                After = "0x80",
                Result = outcome.Token(),
                Detail = detail,
                App = "Fb.Core.Restorer",
            },
            SnapshotJson.Options);

    private static string Closed(string sessionId, string reason = "app-exit") =>
        JsonSerializer.Serialize(
            new SnapshotRecord
            {
                TsUtc = NowUtc.AddDays(-40),
                Op = SnapshotOps.SessionClosed,
                SessionId = sessionId,
                Reason = reason,
            },
            SnapshotJson.Options);

    /// <summary>
    /// 一条**无关**的填充记录，用来把别的记录推出 4 KB 尾窗口。
    /// 必须是合法 JSON 行，且 <c>reason</c> 里刻意不含 <c>restore</c> 这个子串——
    /// 否则逐行扫描的"便宜预筛"会假命中，测到的就不是"能否越过窗口找到残留"了。
    /// </summary>
    private static string Filler(string sessionId, int index) =>
        JsonSerializer.Serialize(
            new SnapshotRecord
            {
                TsUtc = NowUtc.AddDays(-40),
                Op = SnapshotOps.Event,
                SessionId = sessionId,
                Kind = "policy-changed",
                Reason = "filler-" + index.ToString(CultureInfo.InvariantCulture) + "-" + new string('x', 300),
            },
            SnapshotJson.Options);

    private static bool Exists(string path) => File.Exists(path);

    /// <summary>
    /// 返回一个**当前确定不存在**的 pid，供"owner 已死"的崩溃会话 id 使用。
    /// <see cref="StartupRecovery.LooksLive"/> 会用 pid 探活，而 Windows 会循环复用 pid，
    /// 所以不能写死一个数字（历史用例曾因此稳定失败）。
    /// </summary>
    private static int EnsureNoSuchPid()
    {
        for (var candidate = Environment.ProcessId + 1; candidate < Environment.ProcessId + 4096; candidate++)
        {
            if (!IsProcessAlive(candidate))
            {
                return candidate;
            }
        }

        throw new InvalidOperationException("找不到一个未被占用的 pid 来构造『owner 已死』的场景");
    }

    private static bool IsProcessAlive(int pid)
    {
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------
    // 状态矩阵：open / stale / residual 保留，超窗口 closed 删除
    // ------------------------------------------------------------------

    /// <summary>
    /// 断言 1（状态矩阵）：同一个目录里放齐四种状态，只有"已关闭且够旧且无残留"的那一个被删。
    ///
    /// <list type="bullet">
    ///   <item><b>open</b>（只有 session-open，90 天）：未关闭 → 保留。</item>
    ///   <item><b>stale-within-window</b>（有 change、无 close，3 天）：未关闭 → 保留（窗口不是判据，sealed 才是）。</item>
    ///   <item><b>residual</b>（已关闭 30 天，但 restore 是 failed）：有未确认残留 → 保留。</item>
    ///   <item><b>closed-aged</b>（已关闭 30 天，restore 有确定性结论）：→ 删除。</item>
    /// </list>
    /// </summary>
    [Test]
    public static void ResidualRetentionStateMatrixKeepsOpenStaleResidualAndDeletesAgedClosed()
    {
        var dir = NewTempDirectory();
        try
        {
            var open = WriteSession(dir, "20260101-000000-4242-aa000001", new[] { Head("aa000001") }, ageDays: 90);
            var stale = WriteSession(dir, "20260101-000000-4242-aa000002", new[] { Head("aa000002"), Change("aa000002", 4242) }, ageDays: 3);
            var residual = WriteSession(
                dir,
                "20260101-000000-4242-aa000003",
                new[] { Head("aa000003"), Change("aa000003", 4242), Restore("aa000003", 4242, RestoreOutcome.Failed), Closed("aa000003", "recovered-on-start") },
                ageDays: 30);
            var agedClosed = WriteSession(
                dir,
                "20260101-000000-4242-aa000004",
                new[] { Head("aa000004"), Change("aa000004", 4242), Restore("aa000004", 4242, RestoreOutcome.Restored), Closed("aa000004") },
                ageDays: 30);

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(4, result.Scanned, "四个会话都要被看到");
            Assert.Equal(1, result.PlannedCount, "只有『已关闭 + 够旧 + 无残留』那一个可删");
            Assert.Equal(1, result.Deleted);
            Assert.Equal(3, result.Kept);
            Assert.Equal(2, result.KeptUnsealed, "open 与 stale-within-window 都因未 sealed 保留");
            Assert.Equal(1, result.KeptResidual, "带残留的那一个必须计入 kept-residual");
            Assert.Equal(0, result.KeptRecent, "stale 不是『最近』，它是『未关闭』");
            Assert.Equal(0, result.Failed);

            Assert.True(Exists(open), "未关闭（open）的会话无论多旧都要在");
            Assert.True(Exists(stale), "stale 会话是崩溃自愈凭据，必须保留");
            Assert.True(Exists(residual), "带未确认残留的会话是唯一证据，必须保留");
            Assert.False(Exists(agedClosed), "已关闭且结论确定的旧会话应被删除");
            Assert.Equal(1, result.Planned.Count);
            Assert.Equal("20260101-000000-4242-aa000004", result.Planned[0].SessionId);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    // ------------------------------------------------------------------
    // 残留的两种形态：failed 与 failed:invalid-record
    // ------------------------------------------------------------------

    /// <summary>
    /// <c>result:"failed"</c>（权限不足等）属于残留：那个字段<b>可能还停在我们写下的值上</b>，
    /// 会话文件不能删。
    /// </summary>
    [Test]
    public static void ResidualRetentionKeepsClosedSessionWhoseRestoreFailed()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-bb000001";
            var path = WriteSession(
                dir,
                id,
                new[] { Head(id), Change(id, 4242), Restore(id, 4242, RestoreOutcome.Failed, "access denied"), Closed(id, "recovered-on-start") },
                ageDays: 30);

            // 判据本身：4 KB 尾窗口内就该看到残留，且"整份确认"同样为 true。
            var probe = SessionTailProbe.Probe(path);
            Assert.True(probe.Readable);
            Assert.True(probe.IsClosed, "这个文件是已关闭的");
            Assert.True(probe.ResidualSeen, "尾窗口内就有 failed 的 restore 记录");
            Assert.True(SessionTailProbe.HasResidualRestore(path), "HasResidualRestore 必须为 true");

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(0, result.PlannedCount, "带残留的会话不该进『将删除』清单");
            Assert.Equal(0, result.Deleted);
            Assert.Equal(1, result.KeptResidual);
            Assert.True(Exists(path), "文件必须还在");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// <c>result:"failed:invalid-record"</c>（记录本身不可用）同样是残留：
    /// 回滚<b>根本没走到判断现场</b>那一步，等于"我们改过但不知道现在是什么值"。
    /// </summary>
    [Test]
    public static void ResidualRetentionKeepsInvalidRecordResidual()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-bb000002";
            var path = WriteSession(
                dir,
                id,
                new[] { Head(id), Change(id, 4242), Restore(id, 4242, RestoreOutcome.InvalidRecord, "unparsable before"), Closed(id, "recovered-on-start") },
                ageDays: 45);

            var result = SessionRetention.Prune(keepDays: 7, dryRun: true, directory: dir);

            Assert.Equal(0, result.PlannedCount);
            Assert.Equal(1, result.KeptResidual);
            Assert.True(Exists(path));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 反面对照：回滚<b>已经得出结论</b>的那些结果都不是残留，超窗口的已关闭会话照常删除。
    /// 这一条防的是"把 clean 会话永远留住"——那会让保留策略形同废纸。
    /// </summary>
    [Test]
    public static void ResidualRetentionDeletesClosedSessionWithOnlyConclusiveRestores()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-bb000003";
            var path = WriteSession(
                dir,
                id,
                new[]
                {
                    Head(id),
                    Change(id, 4242),
                    Restore(id, 4242, RestoreOutcome.Restored),
                    Restore(id, 4242, RestoreOutcome.SkippedGone),
                    Restore(id, 4242, RestoreOutcome.SkippedChangedByOthers),
                    Restore(id, 4242, RestoreOutcome.SkippedUnrecoverable),
                    Restore(id, 4242, RestoreOutcome.SkippedNoIdentity),
                    Restore(id, 4242, RestoreOutcome.SkippedNotSupported),
                    Closed(id),
                },
                ageDays: 30);

            Assert.False(SessionTailProbe.HasResidualRestore(path), "这些结论都不是残留");

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(1, result.PlannedCount);
            Assert.Equal(1, result.Deleted);
            Assert.Equal(0, result.KeptResidual);
            Assert.False(Exists(path), "结论确定的旧会话应被删除");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    // ------------------------------------------------------------------
    // 窗口边界：残留记录不能在 4 KB 之外"隐身"
    // ------------------------------------------------------------------

    /// <summary>
    /// 残留记录被填充记录推到 4 KB 尾窗口**之外**时，仍然必须判出残留并保留。
    ///
    /// <para>
    /// 这是本条规则最容易坏的地方：<see cref="SessionTailProbe.Probe"/> 只看最后 4 KB，
    /// 一次回滚会为每条 change 追加一条 restore 记录，条数一多残留证据就落到窗口外面。
    /// 如果保留策略直接用 <c>Probe(...).ResidualSeen</c> 下结论，这个文件会被<b>误删</b>。
    /// 用例同时断言"窗口看不见"与"整份确认看得见"，把两个层次的职责分开钉住。
    /// </para>
    /// </summary>
    [Test]
    public static void ResidualRetentionFindsResidualBeyondTheTailWindow()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-cc000001";
            var lines = new List<string> { Head(id), Change(id, 4242), Restore(id, 4242, RestoreOutcome.Failed, "access denied") };

            // 40 条 × 约 400 字节 ≈ 16 KB，足以把残留记录推到 4 KB 窗之外。
            for (var i = 0; i < 40; i++)
            {
                lines.Add(Filler(id, i));
            }

            lines.Add(Closed(id, "recovered-on-start"));

            var path = WriteSession(dir, id, lines.ToArray(), ageDays: 30);

            var info = new FileInfo(path);
            Assert.True(info.Length > 8 * 1024, "文件必须明显大于 4 KB 尾窗口，否则测不到越界情况");

            var probe = SessionTailProbe.Probe(path);
            Assert.True(probe.IsClosed, "尾部窗口应看到 session-closed");
            Assert.False(probe.ResidualSeen, "残留记录在 4 KB 窗之外，窗口本不该看到它");
            Assert.True(SessionTailProbe.HasResidualRestore(path), "整份确认必须找到那条残留记录");

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(0, result.Deleted, "窗口外的残留同样不能被删");
            Assert.Equal(1, result.KeptResidual);
            Assert.True(Exists(path));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    // ------------------------------------------------------------------
    // 上限闸门与时间闸门必须同一套判据
    // ------------------------------------------------------------------

    /// <summary>
    /// <see cref="SessionRetention.PruneByCap"/> 与 <see cref="SessionRetention.Prune"/> 的可删集合
    /// 必须完全相同：目录**超限**也不能成为删残留会话的理由。刻意让残留文件成为目录里**最旧**的一个
    /// （上限闸门按最旧优先删），如果判据漏了，它会是第一个被删的。
    /// </summary>
    [Test]
    public static void ResidualRetentionCapPruneAlsoProtectsResidualSessions()
    {
        var dir = NewTempDirectory();
        try
        {
            var residual = WriteSession(
                dir,
                "20260101-000000-4242-dd000001",
                new[] { Head("dd000001"), Change("dd000001", 4242), Restore("dd000001", 4242, RestoreOutcome.Failed), Closed("dd000001", "recovered-on-start") },
                ageDays: 90);

            var older = WriteSession(dir, "20260101-000000-4242-dd000002", new[] { Head("dd000002"), Closed("dd000002") }, ageDays: 60);
            var newer = WriteSession(dir, "20260101-000000-4242-dd000003", new[] { Head("dd000003"), Closed("dd000003") }, ageDays: 50);

            // 上限 1：三个文件必须删到只剩 1 个，压力足够大。
            var result = SessionRetention.PruneByCap(
                maxFiles: 1,
                maxTotalBytes: SessionRetention.DefaultMaxTotalBytes,
                dryRun: false,
                directory: dir);

            Assert.Equal(3, result.Scanned);
            Assert.Equal(1, result.KeptResidual, "残留会话必须计入 kept-residual");
            Assert.Equal(2, result.Deleted, "只删得掉那两个结论确定的会话");
            Assert.False(
                result.Planned.Any(p => p.SessionId == "20260101-000000-4242-dd000001"),
                "残留会话绝不能出现在『将删除』清单里（它是最旧的一个，按最旧优先它本会被第一个删）");

            Assert.True(Exists(residual), "即使超出上限，残留会话也必须留下");
            Assert.False(Exists(older));
            Assert.False(Exists(newer));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    // ------------------------------------------------------------------
    // 崩溃会话（没有 close tail）：先保护，再恢复
    // ------------------------------------------------------------------

    /// <summary>
    /// 完整走一遍"崩溃 → 保护 → 恢复"：
    /// <list type="number">
    ///   <item><b>崩溃签名</b>：尾部没有 <c>session-closed</c>，整读同样没有。</item>
    ///   <item><b>留存保护</b>：90 天前的崩溃会话也绝不被清理（未 sealed 是第一条红线）。</item>
    ///   <item><b>可恢复</b>：启动自愈把它回滚并把 close tail 补齐——这是"保留"的意义所在。</item>
    ///   <item><b>恢复后不立刻消失</b>：追加记录把 mtime 刷新到当下，于是它此后由 keepDays 决定，
    ///     而不是刚恢复完就被删掉。</item>
    /// </list>
    /// </summary>
    [Test]
    public static void CrashSessionWithoutCloseTailIsProtectedThenRecovered()
    {
        var dir = NewTempDirectory();
        try
        {
            // pid 用"当前确定不存在"的那个：分类会走 Stale（而不是 StaleButLive），恢复才会真的动手。
            var deadPid = EnsureNoSuchPid();
            var id = "20260101-000000-" + deadPid.ToString(CultureInfo.InvariantCulture) + "-ee000001";
            var path = WriteSession(dir, id, new[] { Head(id), Change(id, deadPid) }, ageDays: 90);

            // ① 崩溃签名。
            Assert.False(SessionTailProbe.IsClosed(path), "崩溃会话不该有 close tail");
            var parsed = SnapshotReader.Read(path);
            Assert.False(parsed.HasCloseRecord, "整读同样应确认没有 close tail");
            Assert.Equal(1, parsed.Changes.Count, "有一条待回滚的 change");

            // ② 留存：无论多旧都不动。
            var prune = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);
            Assert.Equal(0, prune.Deleted, "崩溃会话是自愈的唯一凭据，绝不能删");
            Assert.Equal(1, prune.KeptUnsealed);
            Assert.True(Exists(path));

            // ③ 恢复：回滚 + 补写 close tail。
            var recovery = StartupRecovery.RecoverAll(dir);
            Assert.Equal(1, recovery.Reports.Count, "崩溃会话应被恢复");
            var report = recovery.Reports[0];
            Assert.Equal(id, report.SessionId);
            Assert.True(report.CloseAppended, "恢复必须补写 session-closed，否则它会永远被判 stale");
            Assert.Equal(0, report.Residual, "这次回滚没有残留（目标进程已消失，无需写回）");
            Assert.Equal(0, report.Failed);
            Assert.True(Exists(path), "恢复本身不删文件");

            Assert.True(SessionTailProbe.IsClosed(path), "恢复后尾部应有 session-closed");
            Assert.False(SessionTailProbe.HasResidualRestore(path), "补写的记录不含残留");

            // ④ 恢复完成后语义回到"已关闭"：此后按 keepDays 决定，而不是立刻消失。
            var after = SessionRetention.Prune(keepDays: 7, dryRun: true, directory: dir);
            Assert.Equal(1, after.Scanned);
            Assert.Equal(0, after.PlannedCount, "刚恢复的会话 mtime 是当下，不该马上被清理");
            Assert.Equal(1, after.KeptRecent);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }
}
