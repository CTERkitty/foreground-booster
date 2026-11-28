using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;

namespace Fb.Core.Power;

/// <summary>PowerSchemeService 的 Restore（还原到安装前的活动方案）。T12 从 PowerSchemeService.cs 逐字搬迁，无逻辑改动。</summary>
public sealed partial class PowerSchemeService
{
    // ~~~~~~~~~~~~~ 恢复 ~~~~~~~~~~~~~

    /// <summary>
    /// 「恢复为操作前的方案」：切回 <c>previousActiveGuid</c>，并且**只**删除本程序 import 出来的那份
    /// （<c>importedByUs=true</c> 且不在用）。判不定就只切回、不删。
    /// </summary>
    public PowerSchemeRestoreOutcome Restore()
    {
        var steps = new List<string>();
        var calls = new List<PowerCfgResult>();
        var notes = new List<string>();

        var load = _store.Load();
        var config = load.Config;
        notes.AddRange(load.Notes);

        var activeBefore = PowerSchemeState.GetActiveScheme();
        calls.Add(activeBefore.Raw);

        if (string.IsNullOrWhiteSpace(config.PreviousActiveGuid))
        {
            steps.Add("no-previous-recorded");
            return new PowerSchemeRestoreOutcome
            {
                Code = "no-previous-recorded",
                Ok = false,
                Message = "配置里没有记录到「操作前的方案」，本次什么都没做。",
                ActiveBefore = activeBefore.Active,
                ActiveAfter = activeBefore.Active,
                Steps = steps.ToArray(),
                Calls = calls.ToArray(),
                Notes = notes.ToArray(),
            };
        }

        var previousGuid = config.PreviousActiveGuid;
        var list = PowerSchemeState.ListSchemes();
        calls.Add(list.Raw);

        var previous = list.Find(previousGuid);
        if (previous is null)
        {
            steps.Add("previous-missing: " + previousGuid);
            return new PowerSchemeRestoreOutcome
            {
                Code = "previous-missing",
                Ok = false,
                Message = "操作前的方案（" + previousGuid + "）已不在系统里，本次什么都没做。",
                ActiveBefore = activeBefore.Active,
                ActiveAfter = activeBefore.Active,
                PreviousGuid = previousGuid,
                PreviousName = config.PreviousActiveName,
                Steps = steps.ToArray(),
                Calls = calls.ToArray(),
                Notes = notes.ToArray(),
            };
        }

        var alreadyThere = activeBefore.Active is not null
            && string.Equals(activeBefore.Active.Guid, previous.Guid, StringComparison.OrdinalIgnoreCase);

        PowerScheme? activeAfter = activeBefore.Active;
        if (!alreadyThere)
        {
            steps.Add("setactive " + previous.Guid);
            var setActive = PowerCfgRunner.Run("/setactive", previous.Guid);
            calls.Add(setActive);
            if (!setActive.Ok)
            {
                return new PowerSchemeRestoreOutcome
                {
                    Code = "setactive-failed",
                    Ok = false,
                    Message = "切回「" + previous.Name + "」失败：" + setActive.Raw,
                    ActiveBefore = activeBefore.Active,
                    ActiveAfter = activeBefore.Active,
                    PreviousGuid = previous.Guid,
                    PreviousName = previous.Name,
                    Steps = steps.ToArray(),
                    Calls = calls.ToArray(),
                    Notes = notes.ToArray(),
                };
            }

            var refreshed = PowerSchemeState.GetActiveScheme();
            calls.Add(refreshed.Raw);
            activeAfter = refreshed.Active ?? previous;
        }
        else
        {
            steps.Add("already-previous: " + previous.Guid);
        }

        // ---- 删除边界：只删「本程序 import 的、且当前不在用」的那一份 ----
        var removedInstalled = false;
        string? removedGuid = null;

        if (config.ImportedByUs && !string.IsNullOrWhiteSpace(config.InstalledGuid))
        {
            var installedGuid = config.InstalledGuid;
            var isActiveNow = activeAfter is not null
                && string.Equals(activeAfter.Guid, installedGuid, StringComparison.OrdinalIgnoreCase);

            if (isActiveNow)
            {
                steps.Add("delete-skipped-active: " + installedGuid);
                notes.Add("本程序导入的方案仍是活动方案，按规则不删除");
            }
            else
            {
                var remove = RemoveScheme(installedGuid);
                calls.Add(remove.Call ?? PowerCfgResult.Failed("delete-not-attempted"));
                notes.AddRange(remove.Notes);
                steps.Add("delete " + installedGuid + " -> " + remove.Code);
                removedInstalled = remove.Ok;
                removedGuid = remove.Ok ? installedGuid : null;
                if (!remove.Ok) notes.Add("删除未执行：" + remove.Message);
            }
        }
        else
        {
            steps.Add("delete-skipped-not-ours");
            notes.Add("没有记录到「本程序导入」的方案，按规则不删除任何方案");
        }

        config.PreviousActiveGuid = null;
        config.PreviousActiveName = null;
        config.PreviousActiveCapturedUtc = null;
        config.InstalledGuid = removedInstalled ? null : config.InstalledGuid;
        config.InstalledName = removedInstalled ? null : config.InstalledName;
        config.ImportedByUs = removedInstalled ? false : config.ImportedByUs;
        config.LastRestoredUtc = NowIso();
        SaveConfigQuietly(config, notes);

        return new PowerSchemeRestoreOutcome
        {
            Code = removedInstalled ? "restored-and-removed" : "restored",
            Ok = true,
            Message = removedInstalled
                ? "已切回「" + previous.Name + "」，并删除了本程序导入的方案。"
                : "已切回「" + previous.Name + "」。",
            ActiveBefore = activeBefore.Active,
            ActiveAfter = activeAfter,
            PreviousGuid = previous.Guid,
            PreviousName = previous.Name,
            RemovedInstalled = removedInstalled,
            RemovedGuid = removedGuid,
            Steps = steps.ToArray(),
            Calls = calls.ToArray(),
            Notes = notes.ToArray(),
        };
    }

    // ~~~~~~~~~~~~~ 删除（严格边界） ~~~~~~~~~~~~~

    /// <summary>
    /// 删除一个方案。三条硬边界：
    /// 1) 活动方案绝不删（返回 <c>refuse-active</c>，不做任何动作）；
    /// 2) 只允许删本程序记录过的 GUID（<c>installedGuid</c>）或与内嵌方案同名者（<c>refuse-not-ours</c>）；
    /// 3) 系统里查不到就不动作（<c>not-found</c>）。绝不批量删任何东西。
    /// </summary>
}
