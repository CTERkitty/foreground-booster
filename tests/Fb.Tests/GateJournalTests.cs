using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// v1.2.34：门禁记录从"每次评估一个会话文件"改为统一追加
/// <c>gates\mem-clean-gate.jsonl</c> 聚合文件。本文件覆盖：
/// 聚合文件隔离、旧碎片迁移（幂等 / 真实会话跳过 / 去重）、10 MB 上限与 .1→.2→.3 轮转。
/// </summary>
internal static class GateJournalTests
{
    private static readonly DateTime FixedTs = new DateTime(2026, 12, 20, 10, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>与 <see cref="FixedTs"/> 对应的 ISO 字符串；聚合文件里的 ts 字段用它做去重键的一部分。</summary>
    private const string FixedTsText = "2026-12-20T10:00:00.0000000Z";

    private static string NewTempDirectory(string prefix)
    {
        var path = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private static void TryDeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }
        catch (IOException)
        {
            // 临时目录清理失败不影响断言。
        }
    }

    private static MemoryCleanGateResult NewGate(bool decision = true, string reason = "idle") =>
        new MemoryCleanGateResult(
            Decision: decision,
            Reason: reason,
            CpuIdlePercent: decision ? 95.0 : 20.0,
            CpuOk: decision,
            CpuSampleMs: 1000,
            InputIdleMinutes: decision ? 30.0 : 1.0,
            InputOk: decision,
            Fullscreen: false,
            FullscreenKnown: true,
            CpuThresholdPercent: 50,
            InputThresholdMinutes: 5,
            Failures: Array.Empty<string>(),
            ForegroundDetail: "not-foreground",
            SampledAtUtc: FixedTs);

    /// <summary>拼一行与聚合文件同形的门禁记录（ts 固定，便于做去重键断言）。</summary>
    private static string GateLine(string detail)
    {
        return "{\"ts\":\"" + FixedTsText + "\",\"op\":\"mem-clean-gate\",\"pid\":12345,\"result\":\"skipped\",\"detail\":\"" + detail + "\"}";
    }

    private static int CountJournalLines(string journalPath)
    {
        if (!File.Exists(journalPath))
        {
            return 0;
        }

        int count = 0;
        foreach (var line in File.ReadLines(journalPath))
        {
            if (line.Contains("\"op\":\"mem-clean-gate\"", StringComparison.Ordinal))
            {
                count++;
            }
        }

        return count;
    }

    // ------------------------------------------------------------------
    // 常量与默认目录
    // ------------------------------------------------------------------

    [Test]
    public static void GateJournalConstantsMatchSpec()
    {
        Assert.Equal(10 * 1024 * 1024, GateJournal.MaxFileBytes, "单文件上限必须是 10 MB");
        Assert.Equal(3, GateJournal.MaxArchives, "归档份数必须是 3");
        Assert.Equal("gates", GateJournal.FolderName);
        Assert.Equal("mem-clean-gate.jsonl", GateJournal.FileName);
    }

    [Test]
    public static void JournalFilePathResolvesUnderAppData()
    {
        string? path = GateJournal.JournalFilePath();
        Assert.NotNull(path);

        // 默认目录 = %LOCALAPPDATA%\ForegroundBooster\gates（SnapshotPaths.AppDataDirectory 同款解析）。
        string expectedDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "ForegroundBooster", "gates");
        string? directory = Path.GetDirectoryName(path);
        Assert.True(string.Equals(directory, expectedDirectory, StringComparison.OrdinalIgnoreCase),
            "默认目录应落在 " + expectedDirectory + " 之下，实际：" + directory);

        Assert.Equal(
            Path.Combine("/tmp/journal", "mem-clean-gate.jsonl"),
            GateJournal.JournalFilePath("/tmp/journal"));
    }

    // ------------------------------------------------------------------
    // 聚合文件隔离
    // ------------------------------------------------------------------

    [Test]
    public static void AppendWritesGateRecordToIsolatedJournal()
    {
        string root = NewTempDirectory("fb-gate-append");
        try
        {
            string gateDir = Path.Combine(root, "gates");
            string? path = GateJournal.Append(NewGate(), gateDir);

            Assert.NotNull(path);
            Assert.Equal(Path.Combine(gateDir, "mem-clean-gate.jsonl"), path);
            Assert.True(File.Exists(path));

            var lines = File.ReadLines(path!).ToList();
            Assert.True(lines.Count == 1, "应恰好写入一行：" + lines.Count);
            Assert.True(lines[0].Contains("\"op\":\"mem-clean-gate\"", StringComparison.Ordinal));
            Assert.True(lines[0].Contains("\"decision\":\"run\"", StringComparison.Ordinal),
                "通过门禁应记录 decision=run");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Test]
    public static void AppendNullGateReturnsNull()
    {
        string root = NewTempDirectory("fb-gate-null");
        try
        {
            string gateDir = Path.Combine(root, "gates");
            Assert.True(GateJournal.Append(null, gateDir) is null);
            Assert.False(Directory.Exists(gateDir), "gate 为 null 时不应创建目录");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    // ------------------------------------------------------------------
    // 旧碎片迁移
    // ------------------------------------------------------------------

    [Test]
    public static void MigrateReturnsZeroWhenSessionsDirectoryMissing()
    {
        string root = NewTempDirectory("fb-gate-migrate-missing");
        try
        {
            Assert.Equal(0, GateJournal.MigrateLegacyFragments(Path.Combine(root, "no-such-sessions")));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Test]
    public static void MigrateMovesGateFragmentsAndKeepsRealSessions()
    {
        string root = NewTempDirectory("fb-gate-migrate");
        try
        {
            string journalDir = Path.Combine(root, "gates");
            string legacyDir = Path.Combine(root, "sessions");
            Directory.CreateDirectory(legacyDir);

            // 一个带门禁记录的会话文件（v1.2.34 之前的碎片形态）→ 应被整体搬走。
            string gateSession = Path.Combine(legacyDir, "20261220-090000-1-1234-abcd.jsonl");
            File.WriteAllLines(gateSession, new[]
            {
                "{\"ts\":\"2026-12-20T09:00:00.0000000Z\",\"op\":\"session-open\",\"schema\":\"fb.session/1\",\"version\":1,\"sessionId\":\"20261220-090000-1-1234-abcd\",\"app\":\"test\"}",
                GateLine("cpu-busy"),
                "{\"ts\":\"2026-12-20T09:30:00.0000000Z\",\"op\":\"session-closed\",\"sessionId\":\"20261220-090000-1-1234-abcd\",\"reason\":\"gate\"}",
            });

            // 一个真实会话文件（无门禁记录）→ 必须原样留下。
            string realSession = Path.Combine(legacyDir, "20261220-091000-2-5678-efab.jsonl");
            File.WriteAllLines(realSession, new[]
            {
                "{\"ts\":\"2026-12-20T09:10:00.0000000Z\",\"op\":\"session-open\",\"schema\":\"fb.session/1\",\"version\":1,\"sessionId\":\"20261220-091000-2-5678-efab\",\"app\":\"test\"}",
                "{\"ts\":\"2026-12-20T09:15:00.0000000Z\",\"op\":\"change\",\"sessionId\":\"20261220-091000-2-5678-efab\",\"pid\":4096,\"result\":\"restored\"}",
                "{\"ts\":\"2026-12-20T09:35:00.0000000Z\",\"op\":\"session-closed\",\"sessionId\":\"20261220-091000-2-5678-efab\",\"reason\":\"clean\"}",
            });
            string realSessionBefore = File.ReadAllText(realSession);

            // 非 jsonl 文件不应被动。
            string notes = Path.Combine(legacyDir, "notes.txt");
            File.WriteAllText(notes, "keep me");

            int migrated = GateJournal.MigrateLegacyFragments(legacyDir, journalDir);
            Assert.Equal(1, migrated);

            Assert.False(File.Exists(gateSession), "门禁碎片文件应被删除");
            Assert.True(File.Exists(realSession), "真实会话文件不应被动");
            Assert.Equal(realSessionBefore, File.ReadAllText(realSession));
            Assert.Equal("keep me", File.ReadAllText(notes));

            // 记录应出现在聚合文件里，且 sessions 目录不再有任何 mem-clean-gate 文件。
            string journalPath = Path.Combine(journalDir, "mem-clean-gate.jsonl");
            Assert.True(File.Exists(journalPath), "聚合文件应存在");
            Assert.Equal(1, CountJournalLines(journalPath));
            Assert.False(Directory.GetFiles(legacyDir, "mem-clean-gate.jsonl").Length > 0,
                "sessions 目录不应再出现聚合文件");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Test]
    public static void MigrateIsIdempotent()
    {
        string root = NewTempDirectory("fb-gate-idempotent");
        try
        {
            string journalDir = Path.Combine(root, "gates");
            string legacyDir = Path.Combine(root, "sessions");
            Directory.CreateDirectory(legacyDir);
            File.WriteAllText(Path.Combine(legacyDir, "20261220-090000-1-1234-abcd.jsonl"), GateLine("cpu-busy") + "\n");

            Assert.Equal(1, GateJournal.MigrateLegacyFragments(legacyDir, journalDir));
            Assert.Equal(0, GateJournal.MigrateLegacyFragments(legacyDir, journalDir), "第二次迁移应为 0（碎片已搬完）");

            string journalPath = Path.Combine(journalDir, "mem-clean-gate.jsonl");
            Assert.Equal(1, CountJournalLines(journalPath), "聚合文件里只应有一条记录");
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Test]
    public static void MigrateSkipsLockedFiles()
    {
        string root = NewTempDirectory("fb-gate-locked");
        try
        {
            string journalDir = Path.Combine(root, "gates");
            string legacyDir = Path.Combine(root, "sessions");
            Directory.CreateDirectory(legacyDir);

            string locked = Path.Combine(legacyDir, "20261220-090000-1-1234-abcd.jsonl");
            File.WriteAllText(locked, GateLine("cpu-busy") + "\n");

            // 用独占句柄模拟「当前会话日志被本程序自己持有」：迁移必须跳过而不是抛。
            using (var held = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                int migrated = GateJournal.MigrateLegacyFragments(legacyDir, journalDir);
                Assert.Equal(0, migrated, "锁定的碎片应被跳过且不计入迁移数");
            }

            // 文件释放后，下次迁移应能正常搬走。
            Assert.Equal(1, GateJournal.MigrateLegacyFragments(legacyDir, journalDir));
            Assert.False(File.Exists(locked));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Test]
    public static void MigrateDedupesAgainstExistingJournalRecords()
    {
        string root = NewTempDirectory("fb-gate-dedupe");
        try
        {
            string journalDir = Path.Combine(root, "gates");
            string legacyDir = Path.Combine(root, "sessions");
            Directory.CreateDirectory(legacyDir);

            // 聚合文件里已有一条同键记录（ts|pid|detail 完全相同）。
            string journalPath = Path.Combine(journalDir, "mem-clean-gate.jsonl");
            Directory.CreateDirectory(journalDir);
            File.WriteAllText(journalPath, GateLine("cpu-busy") + "\n");

            // 碎片里是同一条 → 不应重复追加。
            File.WriteAllText(Path.Combine(legacyDir, "20261220-090000-1-1234-abcd.jsonl"), GateLine("cpu-busy") + "\n");
            Assert.Equal(0, GateJournal.MigrateLegacyFragments(legacyDir, journalDir));

            // 碎片里是另一条 → 应追加。
            File.WriteAllText(Path.Combine(legacyDir, "20261220-090000-1-1234-abcd.jsonl"), GateLine("other-detail") + "\n");
            Assert.Equal(1, GateJournal.MigrateLegacyFragments(legacyDir, journalDir));

            Assert.Equal(2, CountJournalLines(journalPath));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Test]
    public static void MigrateDedupesWithinBatch()
    {
        string root = NewTempDirectory("fb-gate-dedupe-batch");
        try
        {
            string journalDir = Path.Combine(root, "gates");
            string legacyDir = Path.Combine(root, "sessions");
            Directory.CreateDirectory(legacyDir);

            // 同一文件里两条完全相同的门禁记录 → 只搬一条。
            File.WriteAllText(Path.Combine(legacyDir, "20261220-090000-1-1234-abcd.jsonl"),
                GateLine("cpu-busy") + "\n" + GateLine("cpu-busy") + "\n");

            Assert.Equal(1, GateJournal.MigrateLegacyFragments(legacyDir, journalDir));
            Assert.Equal(1, CountJournalLines(Path.Combine(journalDir, "mem-clean-gate.jsonl")));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    // ------------------------------------------------------------------
    // 10 MB 上限与 .1→.2→.3 轮转
    // ------------------------------------------------------------------

    [Test]
    public static void RotateShiftsArchives()
    {
        string root = NewTempDirectory("fb-gate-rotate");
        try
        {
            string journalDir = Path.Combine(root, "gates");
            Directory.CreateDirectory(journalDir);
            string journalPath = Path.Combine(journalDir, "mem-clean-gate.jsonl");

            // 主文件写到超过 10 MB，触发轮转。
            var padding = new string('x', 1024 * 1024);
            using (var fs = new FileStream(journalPath, FileMode.Create, FileAccess.Write))
            {
                var bytes = Encoding.UTF8.GetBytes(padding);
                for (int i = 0; i < 11; i++) // 11 MiB > 10 MiB
                {
                    fs.Write(bytes, 0, bytes.Length);
                }
            }

            // 轮转认的是 <聚合文件名去扩展名>.N（如 mem-clean-gate.2），不是 <聚合文件名>.N。
            string stem = Path.GetFileNameWithoutExtension(journalPath);
            File.WriteAllText(Path.Combine(journalDir, stem + ".1"), "OLD-ARCHIVE-1");
            File.WriteAllText(Path.Combine(journalDir, stem + ".2"), "OLD-ARCHIVE-2");

            string? path = GateJournal.Append(NewGate(), journalDir);

            Assert.NotNull(path);
            Assert.Equal(journalPath, path);

            string archive3 = Path.Combine(journalDir, stem + ".3");
            string archive2 = Path.Combine(journalDir, stem + ".2");
            string archive1 = Path.Combine(journalDir, stem + ".1");

            Assert.True(File.Exists(archive3), ".2 应被覆盖为 .3");
            Assert.Equal("OLD-ARCHIVE-2", File.ReadAllText(archive3));
            Assert.True(File.Exists(archive2), ".1 应被覆盖为 .2");
            Assert.Equal("OLD-ARCHIVE-1", File.ReadAllText(archive2));
            Assert.True(File.Exists(archive1), "主文件应轮转为 .1");

            var lines = File.ReadLines(journalPath).ToList();
            Assert.True(lines.Count == 1, "轮转后主文件应只含新记录：" + lines.Count);
            Assert.True(lines[0].Contains("\"op\":\"mem-clean-gate\"", StringComparison.Ordinal));
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }

    [Test]
    public static void AppendBelowLimitDoesNotRotate()
    {
        string root = NewTempDirectory("fb-gate-no-rotate");
        try
        {
            string gateDir = Path.Combine(root, "gates");
            string? path = GateJournal.Append(NewGate(), gateDir);
            Assert.NotNull(path);

            string stem = Path.GetFileNameWithoutExtension(path!);
            Assert.False(File.Exists(Path.Combine(gateDir, stem + ".1")), "未超限不应轮转");
            Assert.False(File.Exists(Path.Combine(gateDir, stem + ".2")));
            Assert.False(File.Exists(Path.Combine(gateDir, stem + ".3")));
            Assert.True(File.ReadLines(path!).ToList().Count == 1);
        }
        finally
        {
            TryDeleteDirectory(root);
        }
    }
}