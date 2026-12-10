using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T40：<c>sessions\</c> 的**上限清理**测试（P3）。
///
/// <para>
/// <b>全部在自建临时目录里做，绝不碰真实的 <c>%LOCALAPPDATA%\ForegroundBooster\sessions</c>。</b>
/// 与 <c>SnapshotRetentionTests</c> 同源的理由：本项目其它测试会往真实目录写门禁碎片，
/// 只有自建目录才说得清"哪些文件是我造的、该发生什么"。
/// </para>
///
/// <para>
/// <b>断言的重心是那个唯一不能错的方向：未 closed 的会话一个都不能删。</b>
/// 因此每个用例都同时造"已 closed 的旧文件"（该被删）与"未 closed 的文件"（绝不能被删），
/// 并且刻意让未 closed 的那些**比谁都旧**——如果实现按"最旧优先"而不看 sealed，
/// 它们会第一个被删掉，测试立刻红。
/// </para>
/// </summary>
internal static class SessionCapTests
{
    private static readonly DateTime NowUtc = DateTime.UtcNow;

    // ------------------------------------------------------------------
    // 临时目录与构造器（与 SnapshotRetentionTests 同构，但自成一份，
    // 避免把两个文件的私有 helper 纠缠在一起）
    // ------------------------------------------------------------------

    private static string NewTempDirectory()
    {
        // 不用 Path.GetTempPath()：本机沙箱拒写 %TEMP%，会让写盘测试全部假失败。
        var directory = Path.Combine(AppContext.BaseDirectory, "_captest-" + Guid.NewGuid().ToString("N"));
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
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string WriteSession(
        string directory,
        string sessionId,
        string trigger,
        string[] lines,
        double ageDays,
        int padBytes = 0)
    {
        var path = Path.Combine(directory, sessionId + ".jsonl");
        var text = string.Join("\n", lines) + "\n";

        if (padBytes > 0)
        {
            // 用一条无副作用的填充记录把体积撑起来，模拟远程机器那个 1364 KB 的会话。
            // 必须是合法 JSON 行：否则尾部探测会因为解析失败而走"无法判定"分支，
            // 被测的就不是体积上限了。
            //
            // **必须插在最后一行之前**：真实会话的 session-closed 永远在文件末尾，
            // 而尾部探测只读最后 4 KB。把填充追加到 close 之后会让 close 落到窗口外，
            // 于是这个文件会被（正确地）判成未 sealed —— 那是另一个被测行为，不是这里要的。
            var pad = new SnapshotRecord
            {
                TsUtc = NowUtc.AddDays(-40),
                Op = SnapshotOps.Change,
                SessionId = sessionId,
                Pid = 4242,
                Field = ProcessField.PriorityClass.Name(),
                Before = "0x20",
                After = "0x80",
                Reason = new string('x', Math.Max(16, padBytes)),
            };

            var padded = new List<string>(lines);
            var insertAt = Math.Max(0, padded.Count - 1);
            padded.Insert(insertAt, JsonSerializer.Serialize(pad, SnapshotJson.Options));
            text = string.Join("\n", padded) + "\n";
        }

        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

        if (ageDays > 0)
        {
            File.SetLastWriteTimeUtc(path, NowUtc.AddDays(-ageDays));
        }

        return path;
    }

    private static string Head(string sessionId, string trigger) =>
        JsonSerializer.Serialize(
            new SnapshotRecord
            {
                TsUtc = NowUtc.AddDays(-40),
                Op = SnapshotOps.SessionOpen,
                Schema = FileSnapshotJournal.SchemaTag,
                Version = FileSnapshotJournal.SchemaVersion,
                SessionId = sessionId,
                App = "Fb.Tests",
                Trigger = trigger,
                Pid = 4242,
            },
            SnapshotJson.Options);

    private static string Change(string sessionId) =>
        JsonSerializer.Serialize(
            new SnapshotRecord
            {
                TsUtc = NowUtc.AddDays(-40),
                Op = SnapshotOps.Change,
                SessionId = sessionId,
                Pid = 4242,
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

    /// <summary>门禁会话：头部 <c>trigger="scheduled-gate"</c> + 一条 <c>mem-clean-gate</c> + 闭合。</summary>
    private static string[] GateLines(string sessionId)
    {
        return new[]
        {
            Head(sessionId, SessionRetention.GateTrigger),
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
                SnapshotJson.Options),
            Closed(sessionId, "gate"),
        };
    }

    private static bool Exists(string path) => File.Exists(path);

    private static string[] SessionIds(string directory) =>
        Directory
            .EnumerateFiles(directory, "*.jsonl")
            .Select(f => Path.GetFileNameWithoutExtension(f)!)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToArray();

    // ------------------------------------------------------------------
    // 核心用例：数量上限 + 未 closed 一个都不删 + 旧 closed 被删
    // ------------------------------------------------------------------

    /// <summary>
    /// <b>P3 的主用例（任务书验收第 5 条）。</b>造 60 个文件，上限压到 20，混合三种形态：
    /// ① 30 个"已 closed 且很旧" → 该被删，且后备资源；
    /// ② 10 个"未 closed（崩溃凭据）" → <b>无论多旧都一个不能删</b>；
    /// ③ 20 个"已 closed 且很新" → 只剩 10 个名额，所以这批里会被删掉 10 个。
    /// 验证：总数降到上限内、未 closed 全在、已 closed 的旧文件被删且删的是最旧的那批。
    ///
    /// <para>
    /// 名额账（写清楚，否则很容易把断言写反）：60 个文件 → 上限 20，必须删 40 个。
    /// 可用名额 = 20 - 10（未 closed 全部保留）= 10。所以删掉的是 30 个旧 closed <b>全部</b>
    /// 外加 20 个新 closed 里最旧的 10 个。剩下的 20 = 10 个未 closed + 10 个最新 closed。
    /// </para>
    /// </summary>
    [Test]
    public static void CapPruneKeepsEveryUnclosedSessionAndDeletesOldestClosedFirst()
    {
        var dir = NewTempDirectory();
        try
        {
            var unclosed = new List<string>();
            var oldClosed = new List<string>();
            var newClosed = new List<string>();

            // ① 未 closed：刻意造成**最旧**（ageDays=900），若实现漏看 sealed 就会先删它们。
            for (var i = 0; i < 10; i++)
            {
                var id = "20260101-0000" + i.ToString("D2", CultureInfo.InvariantCulture) + "-4242-aaaa" + i.ToString("D4", CultureInfo.InvariantCulture);
                unclosed.Add(WriteSession(
                    dir,
                    id,
                    "user-enabled:ui",
                    new[] { Head(id, "user-enabled:ui"), Change(id) },
                    ageDays: 900));
            }

            // ② 已 closed 且更旧的一批（ageDays=500..529）：这是主要该被删的东西。
            for (var i = 0; i < 30; i++)
            {
                var id = "20260201-0000" + i.ToString("D2", CultureInfo.InvariantCulture) + "-4242-bbbb" + i.ToString("D4", CultureInfo.InvariantCulture);
                oldClosed.Add(WriteSession(
                    dir,
                    id,
                    "user-enabled:ui",
                    new[] { Head(id, "user-enabled:ui"), Change(id), Closed(id) },
                    ageDays: 500 + i));
            }

            // ③ 已 closed 但相对新（ageDays=1..20）：名额只剩 10 个，最旧的 10 个会被删。
            for (var i = 0; i < 20; i++)
            {
                var id = "20260301-0000" + i.ToString("D2", CultureInfo.InvariantCulture) + "-4242-cccc" + i.ToString("D4", CultureInfo.InvariantCulture);
                newClosed.Add(WriteSession(
                    dir,
                    id,
                    "user-enabled:ui",
                    new[] { Head(id, "user-enabled:ui"), Closed(id) },
                    ageDays: 1 + i));
            }

            Assert.Equal(60, SessionIds(dir).Length, "起点必须是 60 个文件");

            var result = SessionRetention.PruneByCap(maxFiles: 20, maxTotalBytes: SessionRetention.DefaultMaxTotalBytes, dryRun: false, directory: dir);

            // 断言 1：总数降到上限内。
            var after = SessionIds(dir);
            Assert.True(after.Length <= 20, "清理后总数应 <= 20，实际 " + after.Length);
            Assert.Equal(60, result.Scanned);
            Assert.Equal(40, result.Deleted, "60 - 20 = 40 个该被删");
            Assert.Equal(0, result.Failed, "没有任何文件被占用，失败必须是 0");
            Assert.Equal(after.Length, result.Kept);

            // 断言 2（红线）：未 closed 的一个都没删。
            foreach (var path in unclosed)
            {
                Assert.True(Exists(path), "未 closed 的崩溃凭据绝不能被删：" + Path.GetFileName(path));
            }

            Assert.Equal(10, result.KeptUnsealed, "10 个未 closed 应全部计入保留侧");

            // 断言 3：被删的是"最旧优先"——
            //   30 个旧 closed 全没了（它们最旧），20 个新 closed 里最旧的 10 个也没了，
            //   最新的 10 个必须还在。
            //   注意 ageDays 越大越旧：本批是 ageDays = 1 + i，所以 i 越大越旧，
            //   即 list 前 10 个（i=0..9）是最新的、后 10 个（i=10..19）是该被删的。
            Assert.Equal(0, oldClosed.Count(Exists), "30 个旧 closed 全都该被删（旧的最先）");

            var newestTen = newClosed.Take(10).ToArray();
            foreach (var path in newestTen)
            {
                Assert.True(Exists(path), "最新的那 10 个 closed 不该被动到：" + Path.GetFileName(path));
            }

            foreach (var path in newClosed.Skip(10))
            {
                Assert.False(Exists(path), "新 closed 里最旧的 10 个应被删：" + Path.GetFileName(path));
            }
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 目录里的东西全都不可删（门禁 + 未 closed）时"超限也删不动"：
    /// 必须安静地什么都不做，并把真实数字留在结果里（<see cref="SessionRetentionResult.StillOverCap"/>）。
    /// 这条断言守的是"不要为了回到上限去删不该删的"。
    /// </summary>
    [Test]
    public static void CapPruneDeletesNothingWhenEverythingIsProtected()
    {
        var dir = NewTempDirectory();
        try
        {
            for (var i = 0; i < 15; i++)
            {
                var id = "20260101-0000" + i.ToString("D2", CultureInfo.InvariantCulture) + "-4242-dddd" + i.ToString("D4", CultureInfo.InvariantCulture);
                WriteSession(dir, id, "placeholder", GateLines(id), ageDays: 400);
            }

            for (var i = 0; i < 15; i++)
            {
                var id = "20260101-0000" + i.ToString("D2", CultureInfo.InvariantCulture) + "-4242-eeee" + i.ToString("D4", CultureInfo.InvariantCulture);
                WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Change(id) }, ageDays: 400);
            }

            var before = SessionIds(dir).Length;
            Assert.Equal(30, before);

            var result = SessionRetention.PruneByCap(maxFiles: 5, maxTotalBytes: SessionRetention.DefaultMaxTotalBytes, dryRun: false, directory: dir);

            Assert.Equal(0, result.PlannedCount, "没有任何文件可删");
            Assert.Equal(0, result.Deleted);
            Assert.Equal(15, result.KeptGate);
            Assert.Equal(15, result.KeptUnsealed);
            Assert.Equal(30, SessionIds(dir).Length, "一个文件都不该消失");
            Assert.True(result.StillOverCap, "仍然超限（被不可删的文件占满），结果要如实报出来");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 体积上限单独生效：数量远低于上限，但总字节超了 → 依然按最旧优先删到体积以内。
    /// 这条是"数量封顶挡不住单个大文件"的证据（远程机器那个 1364 KB 的会话）。
    /// </summary>
    [Test]
    public static void CapPruneEnforcesByteCapIndependentlyOfFileCount()
    {
        var dir = NewTempDirectory();
        try
        {
            // 5 个各约 40 KB 的已 closed 会话：总数 5（远低于 maxFiles=200），但总体积约 200 KB。
            var paths = new List<string>();
            for (var i = 0; i < 5; i++)
            {
                var id = "20260101-0000" + i.ToString("D2", CultureInfo.InvariantCulture) + "-4242-ffff" + i.ToString("D4", CultureInfo.InvariantCulture);
                paths.Add(WriteSession(
                    dir,
                    id,
                    "user-enabled:ui",
                    new[] { Head(id, "user-enabled:ui"), Closed(id) },
                    ageDays: 100 - i,
                    padBytes: 40 * 1024));
            }

            var totalBefore = paths.Sum(p => new FileInfo(p).Length);
            Assert.True(totalBefore > 150 * 1024, "起点体积应显著大于上限，实际 " + totalBefore);

            var result = SessionRetention.PruneByCap(
                maxFiles: SessionRetention.DefaultMaxFiles,
                maxTotalBytes: 100 * 1024,
                dryRun: false,
                directory: dir);

            Assert.True(result.Deleted > 0, "体积超限时必须真的删掉一些");
            Assert.True(result.TotalBytesAfter <= 100 * 1024, "删完应回到体积上限以内，实际 " + result.TotalBytesAfter);
            Assert.True(SessionIds(dir).Length >= 1, "至少要留一个文件（不能删光）");
            Assert.Equal(totalBefore, result.TotalBytesBefore);

            // 删的是最旧的那批：最旧的（ageDays=100）一定不在了，最新的（ageDays=96）应该在。
            Assert.False(Exists(paths[0]), "最旧的应被删");
            Assert.True(Exists(paths[4]), "最新的应还在");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>没超限时一个都不动（这是每 24 小时都会走一次的常态路径，必须绝对安静）。</summary>
    [Test]
    public static void CapPruneDoesNothingWhenUnderBothCaps()
    {
        var dir = NewTempDirectory();
        try
        {
            for (var i = 0; i < 5; i++)
            {
                var id = "20260101-0000" + i.ToString("D2", CultureInfo.InvariantCulture) + "-4242-9999" + i.ToString("D4", CultureInfo.InvariantCulture);
                WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Closed(id) }, ageDays: 400);
            }

            var result = SessionRetention.PruneByCap(maxFiles: 200, maxTotalBytes: SessionRetention.DefaultMaxTotalBytes, dryRun: false, directory: dir);

            Assert.Equal(5, result.Scanned);
            Assert.Equal(0, result.PlannedCount);
            Assert.Equal(0, result.Deleted);
            Assert.Equal(5, SessionIds(dir).Length, "全都该留着");
            Assert.False(result.StillOverCap);
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>dryRun：给出清单、一个都不删，且清单长度刚好是"回到上限需要删的个数"。</summary>
    [Test]
    public static void CapPruneDryRunListsExactCandidatesAndDeletesNothing()
    {
        var dir = NewTempDirectory();
        try
        {
            for (var i = 0; i < 25; i++)
            {
                var id = "20260101-0000" + i.ToString("D2", CultureInfo.InvariantCulture) + "-4242-7777" + i.ToString("D4", CultureInfo.InvariantCulture);
                WriteSession(dir, id, "user-enabled:ui", new[] { Head(id, "user-enabled:ui"), Closed(id) }, ageDays: 300 - i);
            }

            var result = SessionRetention.PruneByCap(maxFiles: 10, maxTotalBytes: SessionRetention.DefaultMaxTotalBytes, dryRun: true, directory: dir);

            Assert.Equal(25, SessionIds(dir).Length, "dryRun 一个都不能删");
            Assert.Equal(0, result.Deleted);
            Assert.Equal(15, result.PlannedCount, "25 - 10 = 15 个应进清单");
            Assert.Equal(15, result.Planned.Count);

            // 清单必须是最旧的那 15 个（ageDays 越大越旧）。
            Assert.Equal("20260101-000000-4242-77770000", result.Planned[0].SessionId, "清单第一条应是最旧的");
            Assert.True(result.TotalBytesAfter < result.TotalBytesBefore, "dryRun 也要给出删后的估计体积");
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>上限参数非法时直接拒绝（"留 0 个"会删光历史，不接受隐式语义）。</summary>
    [Test]
    public static void CapPruneRejectsNonPositiveCaps()
    {
        var dir = NewTempDirectory();
        try
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => SessionRetention.PruneByCap(maxFiles: 0, directory: dir));
            Assert.Throws<ArgumentOutOfRangeException>(() => SessionRetention.PruneByCap(maxFiles: -1, directory: dir));
            Assert.Throws<ArgumentOutOfRangeException>(() => SessionRetention.PruneByCap(maxTotalBytes: 0, directory: dir));
            Assert.Throws<ArgumentOutOfRangeException>(() => SessionRetention.PruneByCap(maxTotalBytes: -1, directory: dir));
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>目录不存在：安静返回 0，不抛（它跑在启动路径上，不该多一个失败模式）。</summary>
    [Test]
    public static void CapPruneToleratesMissingDirectory()
    {
        var missing = Path.Combine(AppContext.BaseDirectory, "_captest-missing-" + Guid.NewGuid().ToString("N"));
        var result = SessionRetention.PruneByCap(maxFiles: 10, directory: missing);
        Assert.Equal(0, result.Scanned);
        Assert.Equal(0, result.Deleted);
        Assert.Equal(0, result.Failed);
        Assert.False(result.StillOverCap);
    }

    /// <summary>正在被写的文件删不掉 → 静默跳过并计入失败，绝不中断整轮。</summary>
    [Test]
    public static void CapPruneCountsLockedFileAsFailureAndKeepsGoing()
    {
        var dir = NewTempDirectory();
        try
        {
            var lockedId = "20260101-000000-4242-66660001";
            var locked = WriteSession(dir, lockedId, "user-enabled:ui", new[] { Head(lockedId, "user-enabled:ui"), Closed(lockedId) }, ageDays: 400);
            var freeId = "20260101-000000-4242-66660002";
            var free = WriteSession(dir, freeId, "user-enabled:ui", new[] { Head(freeId, "user-enabled:ui"), Closed(freeId) }, ageDays: 300);

            // 用与会话写入器完全相同的共享模式占住它：读得到、删不掉。
            using (FileSnapshotJournal.OpenAppend(locked))
            {
                var result = SessionRetention.PruneByCap(maxFiles: 1, maxTotalBytes: SessionRetention.DefaultMaxTotalBytes, dryRun: false, directory: dir);

                Assert.Equal(2, result.Scanned);
                Assert.Equal(1, result.Deleted, "没被占用的那个要删掉");
                Assert.Equal(1, result.Failed, "被占用的那个计入失败");
                Assert.True(Exists(locked), "被占用的文件必须还在");
                Assert.False(Exists(free), "另一个仍应照删——一次失败不能中断整轮");
            }
        }
        finally
        {
            TryDeleteDirectory(dir);
        }
    }

    /// <summary>
    /// 常量本身要有据可依：上限必须显著大于"一次正常运行产生的文件数"，
    /// 同时小于远程机器实测的 398 个 —— 否则清理策略对那种机器就是空转。
    /// </summary>
    [Test]
    public static void CapConstantsAreSane()
    {
        Assert.True(SessionRetention.DefaultMaxFiles >= 100, "上限太小会误删正常历史");
        Assert.True(SessionRetention.DefaultMaxFiles <= 400, "上限必须低于远程机器实测的 398 级规模，否则形同虚设");
        Assert.Equal(100L * 1024 * 1024, SessionRetention.DefaultMaxTotalBytes, "体积上限是 100 MB");
        Assert.True(SessionRetention.DefaultMaxTotalBytes > 1364L * 1024, "体积上限必须容得下单个最大会话（远程实测 1364 KB）");
    }
}