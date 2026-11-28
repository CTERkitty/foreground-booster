using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T8 诊断日志系统的测试。
/// <para>
/// 这里的重点不是"能写出一行日志"，而是验证三条容易被说空话的承诺：
/// ① 关掉时真的零分配；② 灌爆队列时调用线程不阻塞且账目守恒；③ 写盘损坏/滚动时自己不出故障。
/// </para>
/// </summary>
internal static class LoggingTests
{
    [Test]
    public static void LogLevelOrderingMatchesSeverity()
    {
        Assert.Equal(0, (int)LogLevel.Off);
        Assert.True(LogLevel.Error < LogLevel.Warn, "Error 应比 Warn 严重");
        Assert.True(LogLevel.Warn < LogLevel.Info, "Warn 应比 Info 严重");
        Assert.True(LogLevel.Info < LogLevel.Debug, "Info 应比 Debug 严重");
        Assert.True(LogLevel.Debug < LogLevel.Trace, "Debug 应比 Trace 严重");
    }

    [Test]
    public static void LogIsEnabledHonoursCurrentLevel()
    {
        var original = Log.Level;
        try
        {
            Log.Level = LogLevel.Warn;
            Assert.True(Log.IsEnabled(LogLevel.Error), "Warn 级别下 Error 必须记");
            Assert.True(Log.IsEnabled(LogLevel.Warn), "Warn 级别下 Warn 必须记");
            Assert.False(Log.IsEnabled(LogLevel.Info), "Warn 级别下 Info 不该记");
            Assert.False(Log.IsEnabled(LogLevel.Off), "Off 自身永远不算启用");

            Log.Level = LogLevel.Trace;
            Assert.True(Log.IsEnabled(LogLevel.Trace), "Trace 级别下 Trace 必须记");

            Log.Level = LogLevel.Off;
            Assert.False(Log.IsEnabled(LogLevel.Error), "Off 时连 Error 都不记");
        }
        finally
        {
            Log.Level = original;
        }
    }

    [Test]
    public static void LogDisabledPathAllocatesNothing()
    {
        var original = Log.Level;
        try
        {
            Log.Level = LogLevel.Off;

            // 预热：让 JIT 把 IsEnabled 与 Write 都编译好，避免把编译开销算进基准。
            for (var i = 0; i < 1000; i++)
            {
                if (Log.IsEnabled(LogLevel.Trace))
                {
                    Log.Trace("warmup " + i);
                }
            }

            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < 100_000; i++)
            {
                if (Log.IsEnabled(LogLevel.Trace))
                {
                    Log.Trace("disabled " + i);
                }
            }

            var delta = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.True(delta < 4096, $"Off 模式下 10 万次调用仍分配了 {delta} 字节（要求 < 4096）");
        }
        finally
        {
            Log.Level = original;
        }
    }

    [Test]
    public static void LogLevelsTryParseRoundTrips()
    {
        Assert.True(LogLevels.TryParse("off", out var off) && off == LogLevel.Off);
        Assert.True(LogLevels.TryParse("WARN", out var warn) && warn == LogLevel.Warn);
        Assert.True(LogLevels.TryParse(" debug ", out var debug) && debug == LogLevel.Debug);
        Assert.True(LogLevels.TryParse("trace", out var trace) && trace == LogLevel.Trace);
        Assert.False(LogLevels.TryParse("nonsense", out _), "无法识别的级别应返回 false");
    }

    [Test]
    public static void LogFlattensExceptionToOneLine()
    {
        try
        {
            throw new InvalidOperationException("boom\nsecond-line\tafter-tab");
        }
        catch (InvalidOperationException exception)
        {
            var flat = Log.Flatten(exception);
            Assert.False(flat.Contains('\n'), "扁平化后不应残留真实换行");
            Assert.True(flat.Contains("InvalidOperationException"), "应保留异常类型名");
            Assert.True(flat.Contains("second-line"), "应保留消息内容");
        }
    }

    [Test]
    public static void WriterCreatesMissingDirectory()
    {
        var directory = NewTempDirectory();
        try
        {
            var nested = Path.Combine(directory, "nested", "deeper");
            using var writer = new LogWriter(nested);
            Assert.True(Directory.Exists(nested), "构造时应自建目录");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterWritesStructuredLine()
    {
        var directory = NewTempDirectory();
        try
        {
            var stamp = new DateTime(2026, 11, 22, 12, 0, 0, DateTimeKind.Utc);
            var writer = new LogWriter(directory, batchSize: 4);
            writer.TryEnqueue(new LogEntry(stamp, LogLevel.Warn, "event=test pid=42 field=PriorityClass"));
            writer.TryEnqueue(new LogEntry(stamp, LogLevel.Error, "event=boom result=failed"));
            writer.Shutdown();

            var files = Directory.GetFiles(directory, "fb-*.log");
            Assert.Equal(1, files.Length);

            var text = File.ReadAllText(files[0]);
            Assert.True(text.Contains("2026-11-22T12:00:00.000Z", StringComparison.Ordinal), "应含 ISO-8601 UTC 时间戳");
            Assert.True(text.Contains("[WARN] event=test pid=42 field=PriorityClass", StringComparison.Ordinal), text);
            Assert.True(text.Contains("[ERR] event=boom result=failed", StringComparison.Ordinal), text);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterAccountsEveryEntry()
    {
        var directory = NewTempDirectory();
        try
        {
            var writer = new LogWriter(directory);
            for (var i = 0; i < 200; i++)
            {
                writer.TryEnqueue(new LogEntry(DateTime.UtcNow, LogLevel.Info, "event=account i=" + i));
            }

            writer.Shutdown();
            Assert.Equal(200L, writer.WrittenCount, "200 条应全部写出");
            Assert.Equal(0L, writer.DroppedCount, "容量充足时不该丢弃");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterDoesNotBlockUnderFlood()
    {
        var directory = NewTempDirectory();
        try
        {
            var writer = new LogWriter(directory);
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            for (var i = 0; i < 50_000; i++)
            {
                writer.TryEnqueue(new LogEntry(DateTime.UtcNow, LogLevel.Trace, "event=flood i=" + i + " padding=0123456789abcdef"));
            }

            stopwatch.Stop();
            writer.Shutdown();

            Assert.True(stopwatch.ElapsedMilliseconds < 3000, $"灌 5 万条耗时 {stopwatch.ElapsedMilliseconds}ms，调用线程被阻塞了");
            Assert.Equal(50_000L, writer.WrittenCount + writer.DroppedCount, "每条必须要么写出要么计入丢弃，账目守恒");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterRollsAndTrimsOldFiles()
    {
        var directory = NewTempDirectory();
        try
        {
            var writer = new LogWriter(directory, maxFileBytes: 2048, maxFiles: 3);
            var padding = new string('x', 96);
            for (var i = 0; i < 300; i++)
            {
                writer.TryEnqueue(new LogEntry(DateTime.UtcNow, LogLevel.Info, "event=roll i=" + i + " pad=" + padding));
            }

            writer.Shutdown();

            var files = Directory.GetFiles(directory, "fb-*.log");
            Assert.True(files.Length >= 2, "2KB 上限下应当滚动过，实际文件数 " + files.Length);
            Assert.True(files.Length <= 3, "文件数不得超过 maxFiles=3，实际 " + files.Length);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterTrimsOldFilesOnStartWithoutRolling()
    {
        var directory = NewTempDirectory();
        try
        {
            // 关键：maxFileBytes 保持默认 10MB，也就是**故意让滚动永远不发生**。
            // 保留策略原来只挂在"滚动之后"，所以在这个场景里它一个文件都删不掉 ——
            // 这正是生产目录堆到 77 个文件的成因，也是本用例要钉死的回归点。
            for (var start = 0; start < 6; start++)
            {
                var writer = new LogWriter(directory, maxFiles: 3);
                writer.TryEnqueue(new LogEntry(DateTime.UtcNow, LogLevel.Warn, "event=start n=" + start));
                writer.Shutdown();
            }

            var files = Directory.GetFiles(directory, "fb-*.log");
            Assert.Equal(3, files.Length, "6 次启动、全程未滚动，仍应被裁到 maxFiles=3，实际 " + files.Length);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterTrimDeletesOldestByFileNameNotByTimestamp()
    {
        var directory = NewTempDirectory();
        try
        {
            var seeded = new[]
            {
                "fb-20000101-001.log",
                "fb-20000101-002.log",
                "fb-20000102-001.log",
                "fb-20000102-002.log",
                "fb-20000103-001.log",
            };

            foreach (var name in seeded)
            {
                File.WriteAllText(Path.Combine(directory, name), "event=seed\n");
            }

            // 反向触碰：把"按文件名最旧"的那个文件的 mtime 改成最新。
            // 旧实现按 mtime 排序，会把它当最新的留下；按文件名排序的实现必须删它。
            File.SetLastWriteTimeUtc(Path.Combine(directory, seeded[0]), DateTime.UtcNow.AddHours(1));

            var writer = new LogWriter(directory, maxFiles: 3);
            writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Warn, "event=current"));
            var current = writer.CurrentFilePath;
            writer.Shutdown();

            Assert.True(current.EndsWith(".log", StringComparison.OrdinalIgnoreCase), "应已确定当前文件路径");
            Assert.True(File.Exists(current), "当前正在写的文件不能被裁掉：" + current);

            var surviving = Directory.GetFiles(directory, "fb-*.log")
                .Select(Path.GetFileName)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToArray();

            Assert.Equal(3, surviving.Length, "应只剩 maxFiles=3 个，实际 " + string.Join(",", surviving));
            Assert.True(surviving.Contains("fb-20000102-002.log"), "应保留次新的历史文件，实际 " + string.Join(",", surviving));
            Assert.True(surviving.Contains("fb-20000103-001.log"), "应保留最新的历史文件，实际 " + string.Join(",", surviving));
            Assert.False(surviving.Contains("fb-20000101-001.log"), "mtime 被人为改新的那个仍应按文件名序被删");
            Assert.False(surviving.Contains("fb-20000102-001.log"), "应删掉第三旧的历史文件");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterKeepsCurrentFileEvenWhenItSortsOldest()
    {
        var directory = NewTempDirectory();
        try
        {
            // 造一个"文件名序比今天更靠后"的文件，逼当前文件排到有序列表的最前面：
            // 此时"删最旧的 excess 个"会选中当前文件，豁免逻辑必须生效。
            var future = Path.Combine(directory, "fb-29990101-001.log");
            File.WriteAllText(future, "event=seed\n");

            var writer = new LogWriter(directory, maxFiles: 1);
            writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Warn, "event=current"));
            var current = writer.CurrentFilePath;

            // trim 已经跑过（就在打开这个文件之后），现在往当前文件继续追加：
            // 流是 FileShare.Delete 打开的，"文件被删了但句柄还在"不会报错，
            // 所以必须用读回内容来证明这两行真的落在**存活的**文件里。
            writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Warn, "event=after-trim"));

            Assert.True(File.Exists(current), "当前文件排在最旧位置时也必须豁免，实际已被删：" + current);
            Assert.False(File.Exists(future), "超额的名额应由那个更晚日期的历史文件让出来");
            Assert.Equal(1, Directory.GetFiles(directory, "fb-*.log").Length);

            writer.Shutdown();

            var text = File.ReadAllText(current);
            Assert.True(text.Contains("event=current", StringComparison.Ordinal), "trim 后当前文件仍应可继续追加，实际内容：" + text);
            Assert.True(text.Contains("event=after-trim", StringComparison.Ordinal), "trim 后追加的那条必须落在当前文件里，实际内容：" + text);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterRollsAndNeverDeletesTheFileItIsWriting()
    {
        var directory = NewTempDirectory();
        try
        {
            var writer = new LogWriter(directory, maxFileBytes: 2048, maxFiles: 3);
            var padding = new string('y', 96);

            writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Info, "event=first"));
            Assert.True(File.Exists(writer.CurrentFilePath), "首条同步写入后当前文件应已存在");

            for (var batch = 0; batch < 6; batch++)
            {
                for (var i = 0; i < 50; i++)
                {
                    var n = (batch * 50) + i;
                    writer.TryEnqueue(new LogEntry(DateTime.UtcNow, LogLevel.Info, "event=roll i=" + n + " pad=" + padding));
                }

                // 给泵一点时间推进滚动，然后检查不变量：正在写的文件任何时刻都必须还在。
                System.Threading.Thread.Sleep(60);
                Assert.True(File.Exists(writer.CurrentFilePath), "第 " + batch + " 批之后当前文件已被删掉：" + writer.CurrentFilePath);
            }

            writer.Shutdown();

            var files = Directory.GetFiles(directory, "fb-*.log");
            Assert.True(files.Length >= 2, "2KB 上限下应当滚动过，实际 " + files.Length);
            Assert.True(files.Length <= 3, "文件数不得超过 maxFiles=3，实际 " + files.Length);

            // 最后一条必须落在某个存活文件里：若被写进一个已删除的文件，这行就找不回来了。
            Assert.True(
                files.Any(f => File.ReadAllText(f).Contains("i=299", StringComparison.Ordinal)),
                "最后一条日志丢失，说明它被写进了已删除的文件");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterFileIndexGrowsInsteadOfReusingTrimmedNumbers()
    {
        var directory = NewTempDirectory();
        try
        {
            for (var start = 0; start < 5; start++)
            {
                var writer = new LogWriter(directory, maxFiles: 2);
                writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Warn, "event=start n=" + start));
                writer.Shutdown();
            }

            var files = Directory.GetFiles(directory, "fb-*.log");
            Assert.Equal(2, files.Length, "maxFiles=2 应只剩 2 个，实际 " + files.Length);

            var prefix = "fb-" + DateTime.Now.ToString("yyyyMMdd") + "-";
            var indexes = files
                .Select(p => Path.GetFileName(p) ?? string.Empty)
                .Where(n => n.StartsWith(prefix, StringComparison.Ordinal))
                .Select(n => n.Substring(prefix.Length, n.Length - prefix.Length - ".log".Length))
                .Select(s => int.Parse(s, System.Globalization.CultureInfo.InvariantCulture))
                .OrderBy(i => i)
                .ToArray();

            // 老实现取"第一个空号"：被裁掉的 001 会被重新发出去，于是新文件拿到一个很旧的编号，
            // 而裁剪按文件名排序 —— 新文件会被当成最旧的删掉。序号只增不减才保证文件名序等于时间序。
            Assert.True(
                indexes.SequenceEqual(new[] { 4, 5 }),
                "同日 5 次启动后应保留序号 4、5，实际 " + string.Join(",", indexes));
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterStartsEachDayAtOneAndKeepsEarlierDays()
    {
        var directory = NewTempDirectory();
        try
        {
            var yesterday = DateTime.Now.AddDays(-1).ToString("yyyyMMdd");
            var earlier = new[]
            {
                "fb-" + yesterday + "-001.log",
                "fb-" + yesterday + "-002.log",
            };

            foreach (var name in earlier)
            {
                File.WriteAllText(Path.Combine(directory, name), "event=seed\n");
            }

            // maxFiles 给足：本用例只看"跨天序号从 001 重开"这一条语义，不掺裁剪。
            var writer = new LogWriter(directory, maxFiles: 10);
            writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Warn, "event=current"));
            var current = writer.CurrentFilePath;
            writer.Shutdown();

            var expected = Path.Combine(directory, "fb-" + DateTime.Now.ToString("yyyyMMdd") + "-001.log");
            Assert.Equal(expected, current, "跨天后当天应从 001 重新开始编号");
            Assert.True(File.Exists(Path.Combine(directory, earlier[0])), "昨天的文件不该被删");
            Assert.True(File.Exists(Path.Combine(directory, earlier[1])), "昨天的文件不该被删");
            Assert.Equal(3, Directory.GetFiles(directory, "fb-*.log").Length, "未超额时不该删任何文件");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterTrimLeavesEverythingWhenUnderLimit()
    {
        var directory = NewTempDirectory();
        try
        {
            var seeded = new[] { "fb-20000101-001.log", "fb-20000101-002.log" };
            foreach (var name in seeded)
            {
                File.WriteAllText(Path.Combine(directory, name), "event=seed\n");
            }

            var writer = new LogWriter(directory, maxFiles: 5);
            writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Warn, "event=current"));
            writer.Shutdown();

            Assert.Equal(3, Directory.GetFiles(directory, "fb-*.log").Length, "没超额时一个都不该删");
            Assert.True(File.Exists(Path.Combine(directory, seeded[0])), "未超额不得删除任何文件");
            Assert.True(File.Exists(Path.Combine(directory, seeded[1])), "未超额不得删除任何文件");
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterTenRestartsLeaveExactlyOneFileWhenMaxFilesIsOne()
    {
        var directory = NewTempDirectory();
        try
        {
            // 同一天连续启动 10 次（每次一个 LogWriter = 一次进程启动）。
            // 全程不滚动：maxFileBytes 用默认 10MB，专门复现"保留策略挂在滚动之后"的失效场景。
            for (var start = 0; start < 10; start++)
            {
                var writer = new LogWriter(directory, maxFiles: 1);
                writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Warn, "event=start n=" + start));
                writer.Shutdown();
            }

            var files = Directory.GetFiles(directory, "fb-*.log");
            Assert.Equal(1, files.Length, "maxFiles=1 时 10 次启动后应只剩 1 个文件，实际 " + files.Length);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    [Test]
    public static void WriterWriteImmediateSurvivesShutdown()
    {
        var directory = NewTempDirectory();
        try
        {
            var writer = new LogWriter(directory);
            writer.WriteImmediate(new LogEntry(DateTime.UtcNow, LogLevel.Error, "event=crash stack=\"System.Exception: boom\""));
            writer.Shutdown();

            var files = Directory.GetFiles(directory, "fb-*.log");
            Assert.Equal(1, files.Length);
            var text = File.ReadAllText(files[0]);
            Assert.True(text.Contains("event=crash stack=", StringComparison.Ordinal), text);
            Assert.Equal(1L, writer.WrittenCount);
        }
        finally
        {
            TryDeleteDirectory(directory);
        }
    }

    private static string NewTempDirectory()
    {
        // 不用 Path.GetTempPath()：本机的 agent 沙箱拒写 %TEMP%，会让写盘测试全部假失败。
        // 落在测试程序集自己的 bin 目录下，属于工作区，真实可写，且 --nologo 跑完随 bin 一起清掉。
        var directory = Path.Combine(AppContext.BaseDirectory, "_logtest-" + Guid.NewGuid().ToString("N"));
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
            // 测试清理失败不影响结论。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
