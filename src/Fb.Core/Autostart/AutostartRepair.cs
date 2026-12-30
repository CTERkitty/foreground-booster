namespace Fb.Core;

/// <summary>启动自愈这一次要对自启通道做什么。<c>ShellServices</c> 只负责执行，判定全在这里。</summary>
/// <remarks>
/// <b>为什么要单独抽出来。</b>v1.2.36 及更早的版本，自愈的门槛是「三处通道至少还在一处」
/// （<c>IsAutoStartEnabled()</c>）。通道一旦被整体清空——典型是重装/升级时卸载器把
/// Run 项、启动文件夹快捷方式、计划任务一起删掉——程序就认为自启"关着"，自愈直接返回，
/// 用户开过的自启就这么静默丢了（本机 2026-12-29 实测：三处全空、config 只记着管理员档意图）。
/// 现在门槛改成**持久化的用户意图**（<c>autoStartEnabled</c>），意图在、通道没了就重建。
/// </remarks>
public enum AutostartRepairAction
{
    /// <summary>意图与实况一致（或意图关且通道空）：什么都不做。</summary>
    None = 0,

    /// <summary>意图关、但通道还在：把三处一起删掉，让实况跟意图一致。</summary>
    RemoveAll = 1,

    /// <summary>普通档：Run 项或启动文件夹快捷方式缺失/指错 → 三处整体重写。</summary>
    RebuildAll = 2,

    /// <summary>普通档：Run 项与快捷方式都对、只有计划任务缺失/指错 → 只重写计划任务。</summary>
    RebuildTaskOnly = 3,

    /// <summary>管理员档：计划任务缺失、指错路径、或不是最高权限 → 用最高权限重写计划任务。</summary>
    RebuildAdminTask = 4,
}

/// <summary>
/// 自启自愈的**纯判定**：事实全部由调用方（<c>ShellServices</c>）读系统后塞进来，
/// 与 <see cref="AutostartAudit"/> 同构——判定可单测，不需要伪造注册表/计划任务/文件。
/// </summary>
/// <param name="intentEnabled">持久化的用户意图（config 的 <c>autoStartEnabled</c>）。</param>
/// <param name="runAsAdminTier">档位：true = 管理员权限自启（只走最高权限计划任务）。</param>
/// <param name="channelsPresent">三处通道是否至少还在一处（<c>IsAutoStartEnabled()</c>）。</param>
/// <param name="taskExe">计划任务动作里记的 exe 路径（读不到为 null）。</param>
/// <param name="taskRunLevel">计划任务运行级别：0 = 最低，1 = 最高（读不到为 null）。</param>
/// <param name="shortcutTarget">启动文件夹快捷方式指向的 exe（不存在为 null）。</param>
/// <param name="runValue">注册表 Run 项的值（不存在为 null）。</param>
/// <param name="currentExe">当前正在运行的 exe 路径。</param>
public static class AutostartRepair
{
    public static AutostartRepairAction Decide(
        bool intentEnabled,
        bool runAsAdminTier,
        bool channelsPresent,
        string? taskExe,
        int? taskRunLevel,
        string? shortcutTarget,
        string? runValue,
        string? currentExe)
    {
        if (string.IsNullOrWhiteSpace(currentExe))
        {
            // 拿不到自己的路径就什么都改不了（单实例互斥、自愈重写都依赖它）。
            return AutostartRepairAction.None;
        }

        if (!intentEnabled)
        {
            // 意图关：通道还在就清掉，让实况跟意图一致；本来就空则不动。
            return channelsPresent ? AutostartRepairAction.RemoveAll : AutostartRepairAction.None;
        }

        if (runAsAdminTier)
        {
            // 管理员档只认一条通道：最高权限、且指向当前 exe 的计划任务。
            var adminTaskOk = SamePath(taskExe, currentExe)
                && taskRunLevel == AutostartAudit.HighestRunLevel;
            return adminTaskOk ? AutostartRepairAction.None : AutostartRepairAction.RebuildAdminTask;
        }

        // 普通档三处都要在、都要指对。Run 项沿用旧判据（值里包含当前 exe 路径即算对），
        // 与历史行为一致，避免把"带引号的注册表值"误判成不符。
        var runOk = !string.IsNullOrWhiteSpace(runValue)
            && runValue.Contains(currentExe, StringComparison.OrdinalIgnoreCase);
        var lnkOk = SamePath(shortcutTarget, currentExe);
        var taskOk = SamePath(taskExe, currentExe);

        if (!runOk || !lnkOk)
        {
            return AutostartRepairAction.RebuildAll;
        }

        return taskOk ? AutostartRepairAction.None : AutostartRepairAction.RebuildTaskOnly;
    }

    private static bool SamePath(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
        {
            return false;
        }

        try
        {
            return string.Equals(
                Path.GetFullPath(left).TrimEnd('\\'),
                Path.GetFullPath(right).TrimEnd('\\'),
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
        }
    }
}
