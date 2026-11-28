using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;

namespace Fb.Core.Power;

/// <summary>PowerSchemeService 的「安装并启用」主流程 Apply。T12 从 PowerSchemeService.cs 逐字搬迁：幂等判定、回滚与步骤记录逐字未改。</summary>
public sealed partial class PowerSchemeService
{
    /// <summary>
    /// 「安装并启用内置方案」。语义 = 幂等安装 + 激活：
    /// 已记录/已存在同名 → 只 setactive；否则 import（需管理员）后 setactive。
    ///
    /// <paramref name="powSourceFactory"/> 返回已打开的 .pow 流（调用方给内嵌资源或文件），
    /// 仅在真的需要 import 时才会被调用。
    /// <paramref name="allowElevation"/> 为 false 时绝不弹 UAC：非管理员直接返回 <c>not-admin</c>。
    /// </summary>
    public PowerSchemeApplyOutcome Apply(Func<Stream?>? powSourceFactory, bool allowElevation = false)
    {
        var steps = new List<string>();
        var calls = new List<PowerCfgResult>();
        var notes = new List<string>();

        var listBefore = PowerSchemeState.ListSchemes();
        calls.Add(listBefore.Raw);
        if (!listBefore.Ok)
        {
            return new PowerSchemeApplyOutcome
            {
                Code = "list-failed",
                Ok = false,
                Message = "powercfg /list 执行失败：" + listBefore.Raw.Raw,
                Calls = calls.ToArray(),
                Steps = steps.ToArray(),
                Notes = notes.ToArray(),
            };
        }

        var sameBefore = listBefore.CountByName(BuiltInSchemeName);
        var sameAfter = sameBefore;

        var activeBefore = PowerSchemeState.GetActiveScheme();
        calls.Add(activeBefore.Raw);

        var load = _store.Load();
        var config = load.Config;
        notes.AddRange(load.Notes);

        var plan = Plan(listBefore.Schemes, config.InstalledGuid);
        steps.Add("plan=" + plan.Kind + (plan.Guid is null ? string.Empty : " guid=" + plan.Guid));

        PowerSchemeApplyOutcome Result(
            string code,
            bool ok,
            string message,
            PowerScheme? activeAfter = null,
            string? installedGuid = null,
            bool importedNow = false,
            bool usedElevation = false,
            PowExtractResult? pow = null,
            ElevationResult? elevation = null)
        {
            return new PowerSchemeApplyOutcome
            {
                Code = code,
                Ok = ok,
                Message = message,
                Plan = plan,
                ActiveBefore = activeBefore.Active,
                ActiveAfter = activeAfter,
                SameNameCountBefore = sameBefore,
                SameNameCountAfter = sameAfter,
                InstalledGuid = installedGuid,
                ImportedNow = importedNow,
                UsedElevation = usedElevation,
                PowExtracted = pow?.Ok ?? false,
                PowPath = pow?.Path,
                PowSha256 = pow?.Sha256,
                ElevationLog = elevation?.LogText,
                Steps = steps.ToArray(),
                Calls = calls.ToArray(),
                Notes = notes.ToArray(),
            };
        }

        // ---- 情形 A/B：已有可用的目标 GUID，只需（或无需）setactive ----
        if (plan.Kind is PowerSchemePlanKind.ActivateRemembered or PowerSchemePlanKind.ReuseExisting)
        {
            var target = plan.Guid!;
            var isAlreadyActive = activeBefore.Active is not null
                && string.Equals(activeBefore.Active.Guid, target, StringComparison.OrdinalIgnoreCase);

            if (isAlreadyActive)
            {
                steps.Add("already-active: " + target);
                RecordApplied(config, activeBefore.Active, plan, importedByUs: false, notes);
                return Result("already-active", true,
                    "当前已经是「" + plan.Name + "」，无需切换。",
                    activeBefore.Active, target);
            }

            steps.Add("setactive " + target);
            var setActive = PowerCfgRunner.Run("/setactive", target);
            calls.Add(setActive);
            if (!setActive.Ok)
            {
                return Result("setactive-failed", false,
                    "切换到「" + plan.Name + "」失败：" + setActive.Raw,
                    activeBefore.Active, target);
            }

            var afterActive = PowerSchemeState.GetActiveScheme();
            calls.Add(afterActive.Raw);
            RecordApplied(config, activeBefore.Active, plan, importedByUs: false, notes);

            var code = plan.Kind == PowerSchemePlanKind.ActivateRemembered ? "activated" : "activated-existing";
            var message = plan.Kind == PowerSchemePlanKind.ReuseExisting
                ? "已存在同名方案，直接使用：已切换到「" + plan.Name + "」。"
                : "已切换到「" + plan.Name + "」。";
            return Result(code, true, message, afterActive.Active ?? new PowerScheme(target, plan.Name ?? string.Empty), target);
        }

        // ---- 情形 C：需要 import ----
        if (!PowerElevation.IsCurrentProcessElevated())
        {
            if (!allowElevation)
            {
                steps.Add("blocked: not-admin (未提权，未做任何修改)");
                return Result("not-admin", false,
                    "此操作需要管理员权限（powercfg /import 需提权）。本次没有做任何修改。");
            }

            if (PowerElevation.ShouldRefuseElevation())
            {
                steps.Add("blocked: refuse-elevation-loop");
                return Result("not-admin", false,
                    "已在提权链中（FB_ELEVATED=1），为避免循环不再提权。请用管理员身份重新打开本程序后再点一次。");
            }
        }

        var pow = EnsurePowCached(powSourceFactory, steps, notes);
        if (!pow.Ok)
        {
            return Result("pow-not-available", false, pow.Error ?? "没有可用的 .pow", pow: pow);
        }

        var usedElevation = false;
        ElevationResult? elevationResult = null;

        if (PowerElevation.IsCurrentProcessElevated())
        {
            steps.Add("import (当前进程已是管理员)");
            var import = PowerCfgRunner.Run("/import", pow.Path);
            calls.Add(import);
            if (!import.Ok)
            {
                return Result("import-failed", false, "powercfg /import 失败：" + import.Raw, pow: pow);
            }
        }
        else
        {
            steps.Add("import (单次 UAC 提权)");
            elevationResult = PowerElevation.RunPowerCfgImport(pow.Path, CacheDirectory);
            usedElevation = true;

            if (elevationResult.Cancelled)
            {
                steps.Add("elevation-cancelled");
                return Result("elevation-cancelled", false,
                    "已在 UAC 提示上取消提权，未做任何修改。", pow: pow, elevation: elevationResult);
            }

            if (!elevationResult.Started || elevationResult.ExitCode != 0)
            {
                steps.Add("elevation-failed: exit=" + elevationResult.ExitCode);
                return Result("import-failed", false,
                    "提权导入失败（exit=" + elevationResult.ExitCode + "）："
                    + (elevationResult.Error ?? elevationResult.LogText),
                    pow: pow, elevation: elevationResult);
            }
        }

        var listAfterImport = PowerSchemeState.ListSchemes();
        calls.Add(listAfterImport.Raw);
        if (!listAfterImport.Ok)
        {
            return Result("list-failed", false, "导入后 powercfg /list 失败：" + listAfterImport.Raw.Raw,
                usedElevation: usedElevation, pow: pow, elevation: elevationResult);
        }

        sameAfter = listAfterImport.CountByName(BuiltInSchemeName);
        steps.Add("same-name-count " + sameBefore + " -> " + sameAfter);

        var known = new HashSet<string>(listBefore.Schemes.Select(s => s.Guid), StringComparer.OrdinalIgnoreCase);
        var imported = listAfterImport.Schemes.FirstOrDefault(s => !known.Contains(s.Guid) && s.IsBuiltIn)
                       ?? listAfterImport.Schemes.FirstOrDefault(s => !known.Contains(s.Guid))
                       ?? listAfterImport.FindByName(BuiltInSchemeName).FirstOrDefault();

        if (imported is null)
        {
            steps.Add("import-uncertain: /list 里没看到新方案");
            return Result("import-uncertain", false,
                "导入命令没有报错，但 powercfg /list 里找不到新方案（同名条数 " + sameBefore + " -> " + sameAfter + "）。未切换。",
                usedElevation: usedElevation, pow: pow, elevation: elevationResult);
        }

        steps.Add("setactive " + imported.Guid);
        var setActiveImport = PowerCfgRunner.Run("/setactive", imported.Guid);
        calls.Add(setActiveImport);
        if (!setActiveImport.Ok)
        {
            return Result("setactive-failed", false,
                "导入成功（" + imported.Guid + "）但切换失败：" + setActiveImport.Raw,
                null, imported.Guid, importedNow: true, usedElevation: usedElevation, pow: pow, elevation: elevationResult);
        }

        var activeAfterImport = PowerSchemeState.GetActiveScheme();
        calls.Add(activeAfterImport.Raw);
        RecordApplied(config, activeBefore.Active, imported, importedByUs: true, notes);

        return Result("imported", true,
            "已导入并启用「" + imported.Name + "」。",
            activeAfterImport.Active ?? imported, imported.Guid,
            importedNow: true, usedElevation: usedElevation, pow: pow, elevation: elevationResult);
    }
}
