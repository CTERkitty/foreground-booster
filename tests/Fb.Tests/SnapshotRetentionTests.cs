using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T2（sessions 保留策略 + 扫描浅判）测试。
///
/// <para>
/// <b>全部在临时目录里做，绝不碰 <c>%LOCALAPPDATA%\ForegroundBooster\sessions</c>。</b>
/// 这不只是洁癖：本项目的测试会往**真实** sessions 目录写门禁碎片（缺陷 F10，归 T4），
/// 所以"跑完测试后真实目录文件数不变"这种断言本身就是不可靠的——只有自建临时目录才说得清。
/// </para>
///
/// <para>
/// 断言的重心与实现一致：<b>"不误删"在前，"省空间"在后</b>。所以"未 sealed 无论多旧都保留"
/// 和"门禁文件按内容判定必须保留"占了最大的篇幅，而它们各自的失败模式都被单独拎出来测。
/// </para>
/// </summary>
internal static class SnapshotRetentionTests
{
    private static readonly DateTime NowUtc = DateTime.UtcNow;

    // ------------------------------------------------------------------
    // 临时目录
    // ------------------------------------------------------------------

    private static string NewTempDirectory()
    {
        // 不用 Path.GetTempPath()：本机 agent 沙箱拒写 %TEMP%，会让写盘测试全部假失败。
        // 落在测试程序集自己的 bin 目录下，属于工作区，真实可写。
        var directory = Path.Combine(AppContext.BaseDirectory, "_rettest-" + Guid.NewGuid().ToString("N"));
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
            // 测试清理失败不影响结论（被占用的文件会让递归删除失败，这正是本文件在测的行为之一）。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    // ------------------------------------------------------------------
    // 构造 jsonl：直接写文本，才能精确控制"半行截断"这种字节级形态
    // ------------------------------------------------------------------

    /// <summary>写一个新会话文件。<paramref name="ageDays"/> 天前修改（mtime 判定看的就是它）。</summary>
    private static string WriteSession(
        string directory,
        string sessionId,
        string trigger,
        string[] lines,
        double ageDays,
        bool tornTail = false)
    {
        var path = Path.Combine(directory, sessionId + ".jsonl");
        var text = string.Join("\n", lines) + "\n";
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (tornTail)
        {
            // 半行：没有结尾换行，模拟进程在 Write 与 FlushFileBuffers 之间被强杀。
            var bytes = Encoding.UTF8.GetBytes("{\"ts\":\"2026-01-01T00:00:00Z\",\"op\":\"sess");
            using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None);
            stream.Write(bytes, 0, bytes.Length);
        }

        if (ageDays > 0)
        {
            File.SetLastWriteTimeUtc(path, NowUtc.AddDays(-ageDays));
        }

        return path;
    }

    private static string Head(string sessionId, string trigger)
    {
        var record = new SnapshotRecord
        {
            TsUtc = NowUtc.AddDays(-40),
            Op = SnapshotOps.SessionOpen,
            Schema = FileSnapshotJournal.SchemaTag,
            Version = FileSnapshotJournal.SchemaVersion,
            SessionId = sessionId,
            App = "Fb.Tests",
            Trigger = trigger,
            Pid = 4242,
        };

        return JsonSerializer.Serialize(record, SnapshotJson.Options);
    }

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

    /// <summary>门禁会话：头部 <c>trigger="scheduled-gate"</c>，尾部一条 <c>op:"mem-clean-gate"</c>，再闭合。</summary>
    private static string[] GateLines(string sessionId, bool includeGateMarker = true, bool includeClose = true)
    {
        var lines = new List<string> { Head(sessionId, SessionRetention.GateTrigger) };
        if (includeGateMarker)
        {
            lines.Add(
                JsonSerializer.Serialize(
                    new MemoryCleanRecord
                    {
                        TsUtc = NowUtc.AddDays(-40),
                        Op = MemoryCleanJournal.GateOp,
                        SessionId = sessionId,
                        Pid = 4242,
                        Result = "skipped",
                        Reason = "cpu-busy",
                        Decision = "skip",
                    },
                    SnapshotJson.Options));
        }

        if (includeClose)
        {
            // 真机实测：607 个门禁文件的尾部**每一个**都写着 session-closed
            // （MemoryCleanJournal.Close("gate") 写的），所以"尾部 sealed"根本区分不出门禁文件。
            lines.Add(Closed(sessionId, "gate"));
        }

        return lines.ToArray();
    }

    private static bool Exists(string path) => File.Exists(path);

    /// <summary>
    /// 返回一个**当前确定不存在**的 pid，供「owner 已死」的会话 id 使用。
    ///
    /// <para>
    /// 为什么不能写死一个数字：StartupRecovery.LooksLive 会用 Process.GetProcessById
    /// 查会话 id 里的 pid，而 Windows 会**循环复用** pid —— 一个写死的 pid（比如 4242）
    /// 在别的机器、别的时刻完全可能正被某个进程占用，那时崩溃会话会被正确地判成
    /// StaleButLive，断言「必为 Stale」就失败。本用例曾因此稳定失败。
    /// </para>
    ///
    /// <para>
    /// 这里从当前 pid 往上找一个没人用的：**用法只要求"此刻不存在"**，
    /// 而断言在同一个进程、同一毫秒内执行，中间不会被别人抢走（pid 复用有窗口期，
    /// 但这段窗口远小于本用例的执行时间；且即便极端情况下被抢，行为仍是
    /// StaleButLive —— 那说明断言仍然正确地反映了语义）。
    /// </para>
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

    /// <summary>pid 是否指向一个活着的进程（与产品侧 LooksLive 的判据一致）。</summary>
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
    // 断言 1–4：Prune 的判定规则
    // ------------------------------------------------------------------

    /// <summary>断言 1：已 sealed + 8 天前（mtime）→ 被删。</summary>
    [Test]
    public static void SessionRetentionDeletesSealedFileOlderThanKeepDays()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-aaaa0001";
            var path = WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Change(id, 4242), Closed(id) }, ageDays: 8);

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(1, result.Scanned, "只应有 1 个会话文件");
            Assert.Equal(1, result.PlannedCount, "sealed 且 8 天前应被判为可删");
            Assert.Equal(1, result.Deleted, "应真的删掉");
            Assert.Equal(0, result.Failed, "不该有失败");
            Assert.False(Exists(path), "文件应已不存在");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>断言 2：已 sealed + 3 天前 → 保留。</summary>
    [Test]
    public static void SessionRetentionKeepsSealedFileInsideKeepDays()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-aaaa0002";
            var path = WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Closed(id) }, ageDays: 3);

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(1, result.Scanned);
            Assert.Equal(0, result.Deleted, "3 天前不该被删");
            Assert.Equal(1, result.KeptRecent, "应计入 kept-recent");
            Assert.True(Exists(path), "文件必须还在");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>断言 3：未 sealed + 60 天前 → 必须保留。这是"崩溃回滚凭据"的那条红线。</summary>
    [Test]
    public static void SessionRetentionKeepsUnsealedFileNoMatterHowOld()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-aaaa0003";
            var path = WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Change(id, 4242) }, ageDays: 60);

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(1, result.Scanned);
            Assert.Equal(0, result.Deleted, "未 sealed 的文件无论多旧都不能删——它是回滚的依据");
            Assert.Equal(1, result.KeptUnsealed, "应计入 kept-unsealed");
            Assert.True(Exists(path), "文件必须还在");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 断言 4（最关键）：<c>trigger=scheduled-gate</c> 的门禁文件 + 30 天前 → 必须保留。
    /// 这条证明"按内容判定"真的生效：它尾部 sealed、mtime 很旧，两个"可删"条件都满足，
    /// 唯一拦住它的就是头部 trigger 的内容。
    /// </summary>
    [Test]
    public static void SessionRetentionKeepsGateFileByContentNotByName()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-aaaa0004";
            var path = WriteSession(dir, id, "placeholder", GateLines(id), ageDays: 30);

            var probe = SessionTailProbe.Probe(path);
            Assert.True(probe.IsClosed, "门禁文件的尾部确实有 session-closed（真机 607 个文件都是这样）");
            Assert.True(probe.GateMarkerSeen, "尾部窗口里能看到 op=mem-clean-gate");
            Assert.Equal(SessionRetention.GateTrigger, SessionTailProbe.ReadHeadTrigger(path), "头部 trigger 应是 scheduled-gate");

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(1, result.Scanned);
            Assert.Equal(0, result.Deleted, "门禁文件一律不删（它按自己的聚合策略管理，那是 T4 的事）");
            Assert.Equal(1, result.KeptGate, "应计入 kept-gate");
            Assert.True(Exists(path), "门禁文件必须还在");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 冗余保险：头部 trigger 认不出来（这里写成普通会话），但尾部窗口里出现过
    /// <c>op:"mem-clean-gate"</c> → 同样保留。
    /// </summary>
    [Test]
    public static void SessionRetentionAlsoKeepsGateFileWithUnrecognisedTrigger()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-aaaa0005";
            var lines = GateLines(id);
            lines[0] = Head(id, "cli-memclean");
            var path = WriteSession(dir, id, "cli-memclean", lines, ageDays: 30);

            Assert.True(SessionTailProbe.Probe(path).GateMarkerSeen, "尾部应有门禁记录标记");

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(0, result.Deleted, "认出 mem-clean-gate 记录就必须保留");
            Assert.Equal(1, result.KeptGate);
            Assert.True(Exists(path));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 内容读不出来时归到保留一侧：头部第一条记录超过 4 KB 且这一行很长，头部窗口里连一个换行
    /// 都切不到，<see cref="SessionTailProbe.ReadHeadTrigger"/> 因此拿不到 <c>trigger</c>，
    /// 而尾部窗口里确实有一条完整的 <c>session-closed</c>——"sealed + 够旧"成立、门禁身份无法判定。
    /// 保守处理是留下它，不是删掉它。
    /// </summary>
    [Test]
    public static void SessionRetentionKeepsFileWhoseContentCannotBeJudged()
    {
        var dir = NewTempDirectory();
        try
        {
            var path = Path.Combine(dir, "20260101-000000-4242-aaaa0006.jsonl");
            var id = "20260101-000000-4242-aaaa0006";
            File.WriteAllText(
                path,
                Head(id, "user-enabled:ui") + "," + new string(' ', SessionTailProbe.HeadWindowBytes * 2) + "\n" + Closed(id) + "\n",
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.SetLastWriteTimeUtc(path, NowUtc.AddDays(-30));

            Assert.True(SessionTailProbe.Probe(path).IsClosed, "尾部窗口里有完整的 session-closed");
            Assert.True(SessionTailProbe.ReadHeadTrigger(path) is null, "头部窗口里切不到完整首行，trigger 读不出来");

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(0, result.Deleted, "无法判定是不是门禁文件时，必须保留");
            Assert.Equal(1, result.KeptUnknown, "应计入 kept-unknown");
            Assert.True(Exists(path));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    // ------------------------------------------------------------------
    // 断言 5：dryRun
    // ------------------------------------------------------------------

    /// <summary>断言 5：<c>dryRun=true</c> → 一个文件都没删，且"将删除"清单正确。</summary>
    [Test]
    public static void SessionRetentionDryRunDeletesNothingAndListsExactCandidates()
    {
        var dir = NewTempDirectory();
        try
        {
            var deletable = WriteSession(dir, "20260101-000000-4242-bbbb0001", "user-enabled:ui", new[] { Head("s1", "user-enabled:ui"), Closed("s1") }, ageDays: 8);
            var recent = WriteSession(dir, "20260101-000000-4242-bbbb0002", "user-enabled:ui", new[] { Head("s2", "user-enabled:ui"), Closed("s2") }, ageDays: 3);
            var unsealed = WriteSession(dir, "20260101-000000-4242-bbbb0003", "user-enabled:ui", new[] { Head("s3", "user-enabled:ui"), Change("s3", 1) }, ageDays: 60);
            var gate = WriteSession(dir, "20260101-000000-4242-bbbb0004", "placeholder", GateLines("s4"), ageDays: 30);

            var before = Directory.GetFiles(dir).Length;

            var result = SessionRetention.Prune(keepDays: 7, dryRun: true, directory: dir);

            Assert.True(result.DryRun, "结果应标记 dryRun");
            Assert.Equal(4, result.Scanned);
            Assert.Equal(0, result.Deleted, "dryRun 绝不能删任何东西");
            Assert.Equal(before, Directory.GetFiles(dir).Length, "目录文件数必须一个不少");
            Assert.True(Exists(deletable) && Exists(recent) && Exists(unsealed) && Exists(gate), "四个文件都必须还在");

            // "将删除"清单：恰好一条，且就是那个 sealed+8 天的普通会话。
            Assert.Equal(1, result.PlannedCount, "只有 sealed+8 天的那一个是候选");
            Assert.Equal(1, result.Planned.Count);
            var planned = result.Planned[0];
            Assert.Equal(Path.GetFullPath(deletable), planned.FilePath);
            Assert.Equal("20260101-000000-4242-bbbb0001", planned.SessionId);
            Assert.Equal("user-enabled:ui", planned.HeadTrigger, "走到这一步的文件 head trigger 一定不是 scheduled-gate");
            Assert.Equal(SnapshotOps.SessionClosed, planned.LastOp);
            Assert.True(planned.LastWriteUtc < result.CutoffUtc, "候选的 mtime 必须早于 cutoff");
            Assert.True(planned.Length > 0);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>dryRun 之外的一组计数：保留项按原因分开计，方便人工核对"为什么它没被删"。</summary>
    [Test]
    public static void SessionRetentionResultCountsEachKeepReasonSeparately()
    {
        var dir = NewTempDirectory();
        try
        {
            WriteSession(dir, "20260101-000000-4242-cccc0001", "user-enabled:ui", new[] { Head("c1", "user-enabled:ui"), Closed("c1") }, ageDays: 9);   // 删
            WriteSession(dir, "20260101-000000-4242-cccc0002", "user-enabled:ui", new[] { Head("c2", "user-enabled:ui"), Closed("c2") }, ageDays: 1);   // kept-recent
            WriteSession(dir, "20260101-000000-4242-cccc0003", "user-enabled:ui", new[] { Head("c3", "user-enabled:ui"), Change("c3", 7) }, ageDays: 90); // kept-unsealed
            WriteSession(dir, "20260101-000000-4242-cccc0004", "placeholder", GateLines("c4"), ageDays: 90);                                             // kept-gate

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(4, result.Scanned);
            Assert.Equal(1, result.Deleted);
            Assert.Equal(3, result.Kept);
            Assert.Equal(1, result.KeptRecent);
            Assert.Equal(1, result.KeptUnsealed);
            Assert.Equal(1, result.KeptGate);
            Assert.Equal(0, result.KeptUnknown);
            Assert.Equal(0, result.Failed);
            Assert.Equal(result.Scanned, result.Deleted + result.Kept, "扫描数 = 删除数 + 保留数");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>keepDays 是从参数来的，不是写死的 7：窗口调到 100 天时同一个文件就不该被删。</summary>
    [Test]
    public static void SessionRetentionHonoursKeepDaysParameter()
    {
        var dir = NewTempDirectory();
        try
        {
            var path = WriteSession(dir, "20260101-000000-4242-dddd0001", "user-enabled:ui", new[] { Head("d1", "user-enabled:ui"), Closed("d1") }, ageDays: 30);

            var narrow = SessionRetention.Prune(keepDays: 7, dryRun: true, directory: dir);
            Assert.Equal(1, narrow.PlannedCount, "7 天窗口下 30 天前的 sealed 文件是候选");

            var wide = SessionRetention.Prune(keepDays: 100, dryRun: true, directory: dir);
            Assert.Equal(0, wide.PlannedCount, "100 天窗口下它还没到龄");
            Assert.True(Exists(path));
            Assert.Equal(1, wide.KeptRecent);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>keepDays &lt; 1 直接拒绝：保留 0 天会一轮删光整个目录，不可逆，不接受隐式语义。</summary>
    [Test]
    public static void SessionRetentionRejectsNonPositiveKeepDays()
    {
        var dir = NewTempDirectory();
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SessionRetention.Prune(keepDays: 0, directory: dir));
            Assert.Throws<ArgumentOutOfRangeException>(() => SessionRetention.Prune(keepDays: -1, directory: dir));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>目录不存在 / 空目录：安静地返回 0，不抛（启动路径上的调用不该多一个失败模式）。</summary>
    [Test]
    public static void SessionRetentionToleratesMissingDirectory()
    {
        var missing = Path.Combine(AppContext.BaseDirectory, "_rettest-missing-" + Guid.NewGuid().ToString("N"));
        var result = SessionRetention.Prune(keepDays: 7, dryRun: true, directory: missing);
        Assert.Equal(0, result.Scanned);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(0, result.Failed);
    }

    /// <summary>只认 <c>*.jsonl</c>：节流状态文件与其它杂项文件既不参与判定也不被删。</summary>
    [Test]
    public static void SessionRetentionIgnoresNonSessionFiles()
    {
        var dir = NewTempDirectory();
        try
        {
            var statePath = Path.Combine(dir, SessionRetention.ThrottleStateFileName);
            File.WriteAllText(statePath, NowUtc.AddDays(-400).ToString("o"));
            File.SetLastWriteTimeUtc(statePath, NowUtc.AddDays(-400));

            var other = Path.Combine(dir, "notes.txt");
            File.WriteAllText(other, "not a session");
            File.SetLastWriteTimeUtc(other, NowUtc.AddDays(-400));

            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

            Assert.Equal(0, result.Scanned, "非 .jsonl 文件不该进扫描");
            Assert.True(Exists(statePath), "节流状态文件不能被删");
            Assert.True(Exists(other), "无关文件不能被删");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 正在被写的会话删不掉（<see cref="FileSnapshotJournal.OpenAppend"/> 用的是 FileShare.Read，
    /// 不含 Delete）→ 必须静默跳过并计数，绝不中断整轮。
    /// </summary>
    [Test]
    public static void SessionRetentionCountsLockedFileAsFailureAndKeepsGoing()
    {
        var dir = NewTempDirectory();
        try
        {
            var lockedId = "20260101-000000-4242-eeee0001";
            var locked = WriteSession(dir, lockedId, "user-enabled:ui", new[] { Head("e1", "user-enabled:ui"), Closed("e1") }, ageDays: 8);
            var freeId = "20260101-000000-4242-eeee0002";
            var free = WriteSession(dir, freeId, "user-enabled:ui", new[] { Head("e2", "user-enabled:ui"), Closed("e2") }, ageDays: 8);

            // 用与会话写入器完全相同的共享模式占住它：别的进程删不掉，但读得到。
            using (var held = FileSnapshotJournal.OpenAppend(locked))
            {
                var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);

                Assert.Equal(2, result.Scanned);
                Assert.Equal(2, result.PlannedCount, "两个都是候选");
                Assert.Equal(1, result.Deleted, "只有没被占用的那个删得掉");
                Assert.Equal(1, result.Failed, "被占用的那个计入失败");
                Assert.Equal(1, result.Failures.Count);
                Assert.True(result.Failures[0].StartsWith(Path.GetFileName(locked), StringComparison.Ordinal), result.Failures[0]);
                Assert.True(Exists(locked), "被占用的文件必须还在");
                Assert.False(Exists(free), "另一个文件仍应照删——一次失败不能中断整轮");
            }
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    // ------------------------------------------------------------------
    // 节流
    // ------------------------------------------------------------------

    /// <summary>24 小时内的第二轮直接被节流跳过，不做任何判定，也不推进时间戳。</summary>
    [Test]
    public static void SessionRetentionThrottleSkipsSecondRunWithinInterval()
    {
        var dir = NewTempDirectory();
        try
        {
            WriteSession(dir, "20260101-000000-4242-ffff0001", "user-enabled:ui", new[] { Head("f1", "user-enabled:ui"), Closed("f1") }, ageDays: 8);

            var first = SessionRetention.PruneIfDue(minInterval: TimeSpan.FromHours(24), keepDays: 7, dryRun: false, directory: dir);
            Assert.False(first.Throttled, "第一次应真跑");
            Assert.Equal(1, first.Deleted);
            Assert.NotNull(SessionRetention.ReadLastPruneUtc(dir), "真跑后应写下时间戳");

            var second = SessionRetention.PruneIfDue(minInterval: TimeSpan.FromHours(24), keepDays: 7, dryRun: false, directory: dir);
            Assert.True(second.Throttled, "24 小时内的第二轮应被节流");
            Assert.Equal(0, second.Scanned, "被节流时不应有任何判定");

            // 把时间戳推到 25 小时前，下一轮就该重新真跑。
            var stale = SessionRetention.ReadLastPruneUtc(dir)!.Value.AddHours(-25);
            Assert.True(SessionRetention.WriteLastPruneUtc(dir, stale));
            var third = SessionRetention.PruneIfDue(minInterval: TimeSpan.FromHours(24), keepDays: 7, dryRun: false, directory: dir);
            Assert.False(third.Throttled, "超过间隔后应重新真跑");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>dryRun 不读也不写节流状态：人工核对不该消耗掉今天的配额。</summary>
    [Test]
    public static void SessionRetentionDryRunDoesNotConsumeThrottleBudget()
    {
        var dir = NewTempDirectory();
        try
        {
            WriteSession(dir, "20260101-000000-4242-ffff0002", "user-enabled:ui", new[] { Head("f2", "user-enabled:ui"), Closed("f2") }, ageDays: 8);

            var dry = SessionRetention.PruneIfDue(minInterval: TimeSpan.FromHours(24), keepDays: 7, dryRun: true, directory: dir);
            Assert.Equal(1, dry.PlannedCount, "dryRun 仍要给出清单");
            Assert.Equal(0, dry.Deleted);
            Assert.True(SessionRetention.ReadLastPruneUtc(dir) is null, "dryRun 不该写节流状态");

            var real = SessionRetention.PruneIfDue(minInterval: TimeSpan.FromHours(24), keepDays: 7, dryRun: false, directory: dir);
            Assert.False(real.Throttled, "dryRun 之后真跑仍应执行");
            Assert.Equal(1, real.Deleted);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>节流状态文件坏掉时按"从未跑过"处理，不抛。</summary>
    [Test]
    public static void SessionRetentionToleratesCorruptThrottleState()
    {
        var dir = NewTempDirectory();
        try
        {
            File.WriteAllText(Path.Combine(dir, SessionRetention.ThrottleStateFileName), "not-a-timestamp");
            Assert.True(SessionRetention.ReadLastPruneUtc(dir) is null);

            var result = SessionRetention.PruneIfDue(minInterval: TimeSpan.FromHours(24), keepDays: 7, dryRun: false, directory: dir);
            Assert.False(result.Throttled, "读不出来的时间戳应按从未跑过处理");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    // ------------------------------------------------------------------
    // 断言 6–7：SessionTailProbe
    // ------------------------------------------------------------------

    /// <summary>
    /// 断言 6：尾部有半行截断（模拟崩溃）时仍能正确判定。
    /// 半行拼出来的 <c>{"op":"sess</c> 连 JSON 都不是，必须被整行丢弃；
    /// 它前面那条完整的 <c>session-closed</c> 才是证据。
    /// </summary>
    [Test]
    public static void SessionTailProbeIgnoresTornTailLineAndStillSeesClose()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-99990001";
            var path = WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Change(id, 5), Closed(id) }, ageDays: 0, tornTail: true);

            // 半行确实在文件尾：最后一个字节不是换行。
            Assert.False(SnapshotReader.EndsWithNewline(path), "文件应以半行结尾");
            Assert.True(SessionTailProbe.IsClosed(path), "半行之前有完整的 session-closed，应判为已关闭");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 断言 6 的反面（最危险的那个方向）：尾部的半行<b>看起来像</b>关闭证据，
    /// 但它就是唯一证据 → 必须判为<b>未</b>关闭。
    /// 若把半行当成关闭证据，一个崩溃会话的回滚凭据就会被保留策略删掉。
    /// </summary>
    [Test]
    public static void SessionTailProbeNeverTrustsTornLineAsCloseEvidence()
    {
        var dir = NewTempDirectory();
        try
        {
            var id = "20260101-000000-4242-99990002";
            var path = WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Change(id, 6) }, ageDays: 0);

            // 追加一条"几乎完整"的关闭记录，但最后一个字节被吃掉：JSON 已经合法可解析，
            // 只是没有结尾换行 —— 这正是被强杀时最常见的形态。
            var close = Encoding.UTF8.GetBytes(Closed(id, "app-exit"));
            using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.None))
            {
                stream.Write(close, 0, close.Length); // 不加 '\n'
            }

            Assert.True(JsonSerializer.Deserialize<SnapshotRecord>(File.ReadAllLines(path).Last(), SnapshotJson.Options) is not null,
                "这行本身是合法 JSON（所以只靠'能不能解析'是不够的）");
            Assert.False(SnapshotReader.EndsWithNewline(path));
            Assert.False(SessionTailProbe.IsClosed(path), "没写完的行不算关闭证据");

            // 而且它确实因此被保留了下来。
            File.SetLastWriteTimeUtc(path, NowUtc.AddDays(-30));
            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);
            Assert.Equal(0, result.Deleted);
            Assert.Equal(1, result.KeptUnsealed);
            Assert.True(Exists(path));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>断言 7：空文件、只有 <c>session-open</c> 的文件 → 判为未 closed。</summary>
    [Test]
    public static void SessionTailProbeTreatsEmptyAndOpenOnlyFilesAsUnclosed()
    {
        var dir = NewTempDirectory();
        try
        {
            var empty = Path.Combine(dir, "20260101-000000-4242-88880001.jsonl");
            File.WriteAllBytes(empty, Array.Empty<byte>());

            var openOnlyId = "20260101-000000-4242-88880002";
            var openOnly = WriteSession(dir, openOnlyId, "user-enabled:ui", new[] { Head(openOnlyId, "user-enabled:ui") }, ageDays: 0);

            // 还有"只有换行"这种更刁钻的形态。
            var blankId = "20260101-000000-4242-88880003";
            var blank = WriteSession(dir, blankId, "user-enabled:ui", new[] { string.Empty }, ageDays: 0);

            Assert.False(SessionTailProbe.IsClosed(empty), "空文件没有任何关闭证据");
            Assert.True(SessionTailProbe.Probe(empty).Readable, "空文件是读得到的");
            Assert.True(SessionTailProbe.Probe(empty).LastOp is null, "空文件没有最后一条记录");

            Assert.False(SessionTailProbe.IsClosed(openOnly), "只有 session-open 不算关闭");
            Assert.Equal(SnapshotOps.SessionOpen, SessionTailProbe.Probe(openOnly).LastOp);

            Assert.False(SessionTailProbe.IsClosed(blank), "只有空行的文件不算关闭");

            // 三个都必须被保留（前两个很旧）。
            File.SetLastWriteTimeUtc(empty, NowUtc.AddDays(-99));
            File.SetLastWriteTimeUtc(openOnly, NowUtc.AddDays(-99));
            File.SetLastWriteTimeUtc(blank, NowUtc.AddDays(-99));
            var result = SessionRetention.Prune(keepDays: 7, dryRun: false, directory: dir);
            Assert.Equal(0, result.Deleted, "空文件/只有 open 的文件无论多旧都不能删");
            Assert.Equal(3, result.KeptUnsealed);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>不存在的路径：Readable=false + Error 有内容，不抛。</summary>
    [Test]
    public static void SessionTailProbeReportsUnreadablePathWithoutThrowing()
    {
        var missing = Path.Combine(AppContext.BaseDirectory, "_rettest-" + Guid.NewGuid().ToString("N") + ".jsonl");
        var probe = SessionTailProbe.Probe(missing);
        Assert.False(probe.Readable);
        Assert.False(probe.IsClosed);
        Assert.NotNull(probe.Error);
        Assert.False(SessionTailProbe.IsClosed(missing));
        Assert.True(SessionTailProbe.ReadHeadTrigger(missing) is null);
    }

    /// <summary>
    /// 与 <see cref="SnapshotReader"/> 的闭环：真实写入器写的文件，浅判必须得出与整读相同的结论。
    /// 这是"两处判定不会漂移"的机器证据——探针一旦与整读口径不一致，保留策略就会删错东西。
    /// </summary>
    [Test]
    public static void SessionTailProbeAgreesWithSnapshotReaderOnRealJournal()
    {
        var dir = NewTempDirectory();
        try
        {
            // ① 正常关闭的会话。
            var closedId = "20260101-000000-4242-77770001";
            using (var journal = new FileSnapshotJournal(dir, closedId, "Fb.Tests"))
            {
                journal.Begin("user-enabled:ui");
                journal.RecordChange(new ProcessTarget(4242, 0x1234), ProcessField.PriorityClass, "0x20", "0x80");
                journal.Close("app-exit");
            }

            // ② 崩溃的会话：Dispose 不写尾记录（正是崩溃签名）。
            //
            // ⚠️ pid 段必须用**当前确定不存在**的 pid（见下方 EnsureNoSuchPid），
            // 不能沿用任意写死的数字：StartupRecovery.LooksLive 会用
            // Process.GetProcessById 查这个 pid，Windows 又会循环复用 pid，
            // 于是「这个 pid 恰好不存在」这个前提在别的机器/别的时刻就不成立，
            // 分类会变成 StaleButLive —— 本用例曾因此稳定失败（时序 flaky）。
            var deadPid = EnsureNoSuchPid();
            var crashedId = "20260101-000000-" + deadPid.ToString(CultureInfo.InvariantCulture) + "-77770002";
            using (var journal = new FileSnapshotJournal(dir, crashedId, "Fb.Tests"))
            {
                journal.Begin("user-enabled:ui");
                journal.RecordChange(new ProcessTarget(deadPid, 0x1234), ProcessField.PriorityClass, "0x20", "0x80");
            }

            var closedPath = SnapshotPaths.ComposeFilePath(dir, closedId);
            var crashedPath = SnapshotPaths.ComposeFilePath(dir, crashedId);

            var closedFull = SnapshotReader.Read(closedPath);
            var crashedFull = SnapshotReader.Read(crashedPath);

            Assert.True(closedFull.HasCloseRecord, "整读：正常关闭的会话应有尾记录");
            Assert.False(crashedFull.HasCloseRecord, "整读：崩溃会话没有尾记录");
            Assert.Equal(closedFull.HasCloseRecord, SessionTailProbe.IsClosed(closedPath));
            Assert.Equal(crashedFull.HasCloseRecord, SessionTailProbe.IsClosed(crashedPath));

            // ③ 浅判的结果还要能解释 StartupRecovery 的分类：崩溃的必须是 stale 候选。
            var scan = StartupRecovery.Scan(dir, includeClosed: false);
            Assert.Equal(1, scan.Candidates.Count, "只应有崩溃会话这一个候选");
            Assert.Equal(crashedId, scan.Candidates[0].SessionId);
            Assert.Equal(SessionState.Stale, scan.Candidates[0].State);

            // ④ 同一支的另一半：**owner 还活着**时，崩溃会话必须被标成 StaleButLive
            // （而不是 Stale）——恢复流程据此跳过它，避免回滚一个正在运行的实例的改动。
            //
            // 这一支原先**根本没被测**，于是「pid 存活」这一支的语义随时可能悄悄坏掉而无人察觉。
            // 现在用一个**确实活着**的进程（当前测试自己）来构造这个场景。
            var livePid = Environment.ProcessId;
            var liveId = "20260101-000000-" + livePid.ToString(CultureInfo.InvariantCulture) + "-77770003";
            using (var liveJournal = new FileSnapshotJournal(dir, liveId, "Fb.Tests"))
            {
                liveJournal.Begin("user-enabled:ui");
                liveJournal.RecordChange(new ProcessTarget(livePid, 0x1234), ProcessField.PriorityClass, "0x20", "0x80");
            }

            var livePath = SnapshotPaths.ComposeFilePath(dir, liveId);
            var liveFull = SnapshotReader.Read(livePath);
            Assert.False(liveFull.HasCloseRecord, "整读：这个会话没有尾记录");
            Assert.Equal(liveFull.HasCloseRecord, SessionTailProbe.IsClosed(livePath));

            var liveScan = StartupRecovery.Scan(dir, includeClosed: false);
            var liveCandidate = liveScan.Candidates.FirstOrDefault(c => c.SessionId == liveId);
            Assert.True(liveCandidate is not null, "owner 仍存活的崩溃会话也应出现在候选里");
            Assert.Equal(
                SessionState.StaleButLive,
                liveCandidate!.State,
                "owner 还活着 → 必须判 StaleButLive（恢复时要跳过它，不能回滚正在运行的实例）");

            // ⑤ 探针本身的口径也必须与整读一致——这才是本用例的原意：
            //    「浅判与整读不会漂移」。上面两支合起来覆盖了 closed / 崩溃 / 崩溃但owner存活。
            Assert.True(
                StartupRecovery.LooksLive(liveCandidate),
                "LooksLive：owner 存活且文件很新 → 应为 true");
            Assert.False(
                StartupRecovery.LooksLive(
                    StartupRecovery.Scan(dir, includeClosed: false).Candidates.First(c => c.SessionId == crashedId)),
                "LooksLive：owner 已不存在 → 应为 false");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    // ------------------------------------------------------------------
    // StartupRecovery.Scan 浅判：语义不变 + 真的变快
    // ------------------------------------------------------------------

    /// <summary>
    /// 浅判确实跳过了 closed 文件（计数可查），且 closed 的既有语义没有变——
    /// 未关闭的会话仍然照旧被找出来。
    /// </summary>
    [Test]
    public static void StartupRecoveryScanSkipsClosedFilesButStillFindsStaleOnes()
    {
        var dir = NewTempDirectory();
        try
        {
            // 30 个已关闭的会话（浅判应全部跳过）……
            for (var i = 0; i < 30; i++)
            {
                var id = "20260101-0000" + i.ToString("D2") + "-4242-6666" + i.ToString("D4");
                WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Closed(id) }, ageDays: 8);
            }

            // ……外加 1 个崩溃会话（必须被解析并报为 stale）。
            var staleId = "20260101-000099-4242-66669999";
            WriteSession(dir, staleId, "user-enabled:ui", new[] { Head(staleId, "user-enabled:ui"), Change(staleId, 4242) }, ageDays: 8);

            var scan = StartupRecovery.Scan(dir, includeClosed: false);

            Assert.Equal(31, scan.FilesSeen, "文件都要被看到");
            Assert.Equal(30, scan.ClosedSkipped, "30 个已关闭的应被浅判跳过（不整读）");
            Assert.Equal(1, scan.ParsedFiles, "只有未关闭的那一个需要整读");
            Assert.True(scan.ClosedSkipped > scan.ParsedFiles, "closed-skipped 必须远大于 parsed");
            Assert.Equal(1, scan.Candidates.Count);
            Assert.Equal(staleId, scan.Candidates[0].SessionId);
            Assert.Equal(SessionState.Stale, scan.Candidates[0].State);
            Assert.Equal(1, scan.StaleCount);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// <c>includeClosed: true</c> 的既有行为不能被破坏：调用方要看到 closed 候选，
    /// 此时浅判不做任何跳过（浅判只给一个布尔值，凑不出候选条目）。
    /// </summary>
    [Test]
    public static void StartupRecoveryScanIncludeClosedStillReturnsClosedCandidates()
    {
        var dir = NewTempDirectory();
        try
        {
            var closedId = "20260101-000000-4242-55550001";
            WriteSession(dir, closedId, "user-enabled:ui", new[] { Head(closedId, "user-enabled:ui"), Closed(closedId, "app-exit") }, ageDays: 8);
            var staleId = "20260101-000000-4242-55550002";
            WriteSession(dir, staleId, "user-enabled:ui", new[] { Head(staleId, "user-enabled:ui"), Change(staleId, 4242) }, ageDays: 8);

            var withClosed = StartupRecovery.Scan(dir, includeClosed: true);
            Assert.Equal(2, withClosed.Candidates.Count, "includeClosed=true 时 closed 候选也要在");
            Assert.Equal(0, withClosed.ClosedSkipped, "includeClosed=true 时不做浅判跳过");
            Assert.Equal(2, withClosed.ParsedFiles);
            Assert.True(withClosed.Candidates.Any(c => c.State == SessionState.Closed && c.SessionId == closedId));

            var withoutClosed = StartupRecovery.Scan(dir, includeClosed: false);
            Assert.Equal(1, withoutClosed.Candidates.Count, "includeClosed=false 时只留 stale");
            Assert.Equal(1, withoutClosed.ClosedSkipped);
            Assert.Equal(1, withoutClosed.ParsedFiles);
            Assert.Equal(staleId, withoutClosed.Candidates[0].SessionId);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 浅判是**只读**的：扫描绝不能删除任何文件。这条断言把"扫描"和"保留策略"两件事钉死在
    /// 各自的职责里——扫描负责找出来，删不删由保留策略决定。
    /// </summary>
    [Test]
    public static void StartupRecoveryScanNeverTouchesFiles()
    {
        var dir = NewTempDirectory();
        try
        {
            var age = 400;
            WriteSession(dir, "20260101-000000-4242-44440001", "user-enabled:ui", new[] { Head("g1", "user-enabled:ui"), Closed("g1") }, ageDays: age);
            WriteSession(dir, "20260101-000000-4242-44440002", "user-enabled:ui", new[] { Head("g2", "user-enabled:ui"), Change("g2", 1) }, ageDays: age);
            WriteSession(dir, "20260101-000000-4242-44440003", "placeholder", GateLines("g3"), ageDays: age);

            var before = Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();

            var scan = StartupRecovery.Scan(dir, includeClosed: false);
            Assert.Equal(3, scan.FilesSeen);
            Assert.Equal(2, scan.ClosedSkipped, "两个 sealed 的应被跳过");

            var after = Directory.GetFiles(dir).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
            Assert.Equal(before.Length, after.Length);
            Assert.True(before.SequenceEqual(after), "扫描不得增删任何文件");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>统计字段在空目录 / 不存在目录上的形态：全 0，不抛。</summary>
    [Test]
    public static void StartupRecoveryScanReportsZeroCountsForEmptyDirectory()
    {
        var dir = NewTempDirectory();
        try
        {
            var scan = StartupRecovery.Scan(dir, includeClosed: false);
            Assert.Equal(0, scan.FilesSeen);
            Assert.Equal(0, scan.ClosedSkipped);
            Assert.Equal(0, scan.ParsedFiles);
            Assert.True(scan.ElapsedMs >= 0);
            Assert.Equal(0, scan.Candidates.Count);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }
}
