using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// I4 的"呈现层"用例：步骤结局必须真的能被看到。
///
/// <para>
/// 这里走的是一条**非 dry-run、但零副作用**的清理路径：步骤执行器是替身（不碰内核）、
/// 候选是空的（工作集步自己记 skipped）、standby 不请求、journal 落在临时目录里。
/// 于是"日志里到底有没有那条步骤摘要行"可以被真的断言，而不是靠读代码相信它。
/// </para>
///
/// <para>
/// 顺带说明：<c>event=memclean-steps</c> 与既有的 <c>event=memclean-manual</c> 同为 Info 级，
/// 所以默认（Warn）级别下不落盘——要用日志排查时把级别打开（<c>FB_LOG_LEVEL=info</c>）即可。
/// </para>
/// </summary>
internal static class MemoryCleanStepOutputTests
{
    [Test]
    public static void MemoryCleanWritesOneStepSummaryLineToTheLog()
    {
        // 不用 %TEMP%：agent 沙箱拒写它（与 MemoryCleanTests 同一取舍）。
        var directory = Path.Combine(AppContext.BaseDirectory, "_memcleanlog-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(directory);

        var originalLevel = Log.Level;

        try
        {
            Log.Initialize(LogLevel.Info, directory);

            var cleaner = new MemoryCleaner(
                workingSetReader: _ => new WorkingSetSample(true, 8L * 1024 * 1024, null),
                foregroundProbe: () => new ForegroundSample(true, 4242, null, "test"),
                idleProbe: () => new IdleSample(true, 60_000, "test"),
                stepNative: new FakeStepNative());

            // journal 显式落在临时目录：这一轮不许往用户的 sessions 目录写东西。
            var journal = MemoryCleanJournal.Create(directory: directory, trigger: "test");

            var result = cleaner.Clean(
                new MemoryCleanOptions { ThresholdMb = 300, MaxProcesses = 30, IdleMinutes = 5 },
                snapshots: Array.Empty<ProcessSnapshot>(),
                requireUserIdle: false,
                gamePresent: () => false,
                wait: _ => { },
                journal: journal);

            Log.Shutdown(TimeSpan.FromSeconds(2));

            var lines = Directory.GetFiles(directory, "fb-*.log")
                .SelectMany(File.ReadAllLines)
                .ToList();

            var expected = "event=memclean-steps " + MemoryStepResult.Summarize(result.Steps, result.GameProtected)
                           + " planned=" + result.PlannedSteps
                           + " expected=" + result.ExpectedSteps
                           + " cancelled=false";

            Assert.True(
                lines.Any(line => line.Contains(expected, StringComparison.Ordinal)),
                "日志里必须有一条步骤摘要行；期望包含 <" + expected + ">，实际：" + string.Join(" | ", lines));

            // 逐字钉住（不靠拼接）：这就是"哪一步没成功"在日志里的样子。
            // combine / file-cache / modified-pages 走替换执行器 → ok；工作集没有候选 → skipped；
            // standby 未请求 → skipped。
            const string exact =
                "event=memclean-steps combine=ok working-sets=skipped file-cache=ok modified-pages=ok "
                + "standby=skipped game-protected=false planned=5 expected=5 cancelled=false";

            Assert.True(
                lines.Any(line => line.Contains(exact, StringComparison.Ordinal)),
                "步骤摘要行的形状变了；期望 <" + exact + ">，实际：" + string.Join(" | ", lines));

            // 零副作用断言：替身没被执行器绕过、候选为空、journal 落在临时目录。
            Assert.Equal(0, result.CandidateCount);
            Assert.Equal(5, result.Steps.Count);
            Assert.False(result.DryRun);
            Assert.True(
                result.JournalPath is not null && result.JournalPath.StartsWith(directory, StringComparison.OrdinalIgnoreCase),
                "journal 必须落在临时目录里，实际：" + result.JournalPath);
        }
        finally
        {
            Log.Level = originalLevel;

            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
                // 日志文件可能还被写盘器占着；临时目录残留不影响断言结论。
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
