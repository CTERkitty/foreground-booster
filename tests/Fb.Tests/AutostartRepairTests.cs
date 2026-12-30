using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// 自启自愈判定的回归测试（<see cref="AutostartRepair.Decide"/>，纯函数）。
///
/// <para>
/// 起因（2026-12-29 本机实测）：v1.2.36 的自愈门槛是「三处通道至少还在一处」。
/// 通道被整体清空后（重装/升级时卸载器删除 Run 项、启动文件夹快捷方式、计划任务），
/// 程序把自启当成关着、自愈直接返回，用户开过的管理员档自启静默丢失——开机什么都不会发生。
/// v1.2.37 起门槛改为持久化意图（<c>autoStartEnabled</c>），这些用例锁定新语义。
/// </para>
/// </summary>
public static class AutostartRepairTests
{
    private const string Exe = @"D:\MyAPP\ForegroundBooster\ForegroundBooster.exe";

    private static AutostartRepairAction Decide(
        bool intentEnabled,
        bool runAsAdminTier,
        bool channelsPresent,
        string? taskExe = Exe,
        int? taskRunLevel = AutostartAudit.HighestRunLevel,
        string? shortcutTarget = null,
        string? runValue = null)
        => AutostartRepair.Decide(intentEnabled, runAsAdminTier, channelsPresent,
            taskExe, taskRunLevel, shortcutTarget, runValue, Exe);

    // ---------------- 意图关 ----------------

    [Test]
    public static void IntentOffWithEmptyChannelsDoesNothing()
    {
        Assert.Equal(AutostartRepairAction.None, Decide(false, runAsAdminTier: false, channelsPresent: false));
        Assert.Equal(AutostartRepairAction.None, Decide(false, runAsAdminTier: true, channelsPresent: false));
    }

    [Test]
    public static void IntentOffWithChannelsPresentRemovesAll()
    {
        // 用户把 config 手改成 false（或迁移前遗留）：实况要跟意图一致，三处一起清。
        Assert.Equal(AutostartRepairAction.RemoveAll, Decide(false, runAsAdminTier: false, channelsPresent: true));
        Assert.Equal(AutostartRepairAction.RemoveAll, Decide(false, runAsAdminTier: true, channelsPresent: true));
    }

    // ---------------- 管理员档 ----------------

    [Test]
    public static void AdminTierRebuildsWhenTaskMissing()
    {
        // 本机 2026-12-29 的实况：意图管理员档、三处全空 → 必须重建最高权限任务。
        Assert.Equal(AutostartRepairAction.RebuildAdminTask,
            Decide(true, runAsAdminTier: true, channelsPresent: false, taskExe: null, taskRunLevel: null));
    }

    [Test]
    public static void AdminTierRebuildsWhenTaskNotHighest()
    {
        Assert.Equal(AutostartRepairAction.RebuildAdminTask,
            Decide(true, runAsAdminTier: true, channelsPresent: true, taskRunLevel: AutostartAudit.LowestRunLevel));
    }

    [Test]
    public static void AdminTierRebuildsWhenTaskPointsAtOldPath()
    {
        Assert.Equal(AutostartRepairAction.RebuildAdminTask,
            Decide(true, runAsAdminTier: true, channelsPresent: true,
                taskExe: @"C:\Old\ForegroundBooster\ForegroundBooster.exe"));
    }

    [Test]
    public static void AdminTierHealthyTaskDoesNothing()
    {
        Assert.Equal(AutostartRepairAction.None,
            Decide(true, runAsAdminTier: true, channelsPresent: true,
                taskExe: Exe, taskRunLevel: AutostartAudit.HighestRunLevel));
    }

    [Test]
    public static void AdminTierAcceptsCaseAndTrailingSlashDifferences()
    {
        Assert.Equal(AutostartRepairAction.None,
            Decide(true, runAsAdminTier: true, channelsPresent: true,
                taskExe: @"d:\myapp\foregroundbooster\foregroundbooster.exe\",
                taskRunLevel: AutostartAudit.HighestRunLevel));
    }

    // ---------------- 普通档 ----------------

    [Test]
    public static void NormalTierHealthyChannelsDoNothing()
    {
        Assert.Equal(AutostartRepairAction.None, Decide(true, runAsAdminTier: false, channelsPresent: true,
            taskExe: Exe, taskRunLevel: AutostartAudit.LowestRunLevel,
            shortcutTarget: Exe, runValue: "\"" + Exe + "\" --autostart"));
    }

    [Test]
    public static void NormalTierRebuildsAllWhenRunOrShortcutMissing()
    {
        // 开关语义是「三处一起」：任一 explorer 通道不见 → 整体重写。
        Assert.Equal(AutostartRepairAction.RebuildAll, Decide(true, runAsAdminTier: false, channelsPresent: true,
            taskExe: Exe, shortcutTarget: null, runValue: "\"" + Exe + "\" --autostart"));
        Assert.Equal(AutostartRepairAction.RebuildAll, Decide(true, runAsAdminTier: false, channelsPresent: true,
            taskExe: Exe, shortcutTarget: Exe, runValue: null));
    }

    [Test]
    public static void NormalTierRebuildsOnlyTaskWhenExplorerChannelsOk()
    {
        // Run/lnk 都对、只有任务坏：只重写任务（避免连带撞 0x80070005）。
        Assert.Equal(AutostartRepairAction.RebuildTaskOnly, Decide(true, runAsAdminTier: false, channelsPresent: true,
            taskExe: null, taskRunLevel: null,
            shortcutTarget: Exe, runValue: "\"" + Exe + "\" --autostart"));
    }

    [Test]
    public static void NormalTierRebuildsAllWhenRunPointsAtOldPath()
    {
        Assert.Equal(AutostartRepairAction.RebuildAll, Decide(true, runAsAdminTier: false, channelsPresent: true,
            taskExe: Exe,
            shortcutTarget: Exe,
            runValue: @"C:\Old\ForegroundBooster\ForegroundBooster.exe --autostart"));
    }

    // ---------------- 边界 ----------------

    [Test]
    public static void NullCurrentExeDoesNothing()
    {
        Assert.Equal(AutostartRepairAction.None, AutostartRepair.Decide(
            intentEnabled: true, runAsAdminTier: true, channelsPresent: true,
            taskExe: Exe, taskRunLevel: AutostartAudit.HighestRunLevel,
            shortcutTarget: null, runValue: null, currentExe: null));
    }

    [Test]
    public static void AllCombinationsNeverThrow()
    {
        foreach (var intent in new[] { false, true })
        foreach (var tier in new[] { false, true })
        foreach (var present in new[] { false, true })
        foreach (var level in new int?[] { null, 0, 1 })
        {
            var action = AutostartRepair.Decide(intent, tier, present,
                present ? Exe : null, level, present ? Exe : null,
                present ? "\"" + Exe + "\" --autostart" : null, Exe);
            Assert.True(Enum.IsDefined(action));
        }
    }
}