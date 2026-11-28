using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Fb.Core.Power;

namespace Fb.Cli.Commands;

/// <summary>
/// <c>Fb.Cli power list|status|apply|restore</c>：电源计划模块的只读/幂等安装入口。
///
/// <para>退出码：0 成功；1 失败；2 用法错误；3 <c>not-admin</c>（需要管理员，未做任何修改）。</para>
/// <para><c>--json</c> 时 stdout 只有一份 JSON，人读摘要不打到 stdout，方便脚本 <c>ConvertFrom-Json</c>。</para>
/// <para>**默认不提权**：<c>apply</c> 只有显式加 <c>--elevate</c> 才会弹 UAC。</para>
/// </summary>
public static class PowerCommand
{
    private const int ExitOk = 0;
    private const int ExitFail = 1;
    private const int ExitUsage = 2;
    private const int ExitNotAdmin = 3;

    private static readonly JsonSerializerOptions JsonOut = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static int Run(string[] args)
    {
        EnsureUtf8Output();

        if (args.Length < 2)
        {
            return BadUsage("power 缺少子命令，可用：list | status | apply | restore");
        }

        var verb = args[1].ToLowerInvariant();
        var json = false;
        var elevate = false;
        string? powPath = null;

        for (var i = 2; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg)
            {
                case "--json":
                    json = true;
                    continue;
                case "--elevate":
                    elevate = true;
                    continue;
                case "--pow":
                    if (i + 1 >= args.Length) return BadUsage("--pow 需要一个文件路径");
                    powPath = args[++i];
                    continue;
            }

            if (arg.StartsWith("--pow=", StringComparison.Ordinal))
            {
                powPath = arg["--pow=".Length..];
                continue;
            }

            if (arg is "-h" or "--help" or "/?" or "help")
            {
                return PrintHelp();
            }

            return BadUsage("未知参数：" + arg);
        }

        try
        {
            return verb switch
            {
                "list" => List(json),
                "status" => Status(json),
                "apply" => Apply(json, elevate, powPath),
                "restore" => Restore(json),
                "help" => PrintHelp(),
                _ => BadUsage("未知子命令：" + verb + "（可用：list | status | apply | restore）"),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("power: failed: " + ex.GetType().Name + ": " + ex.Message);
            return ExitFail;
        }
    }

    private static int List(bool json)
    {
        var list = PowerSchemeState.ListSchemes();
        var active = PowerSchemeState.GetActiveScheme();

        if (!list.Ok)
        {
            Console.Error.WriteLine("power list: powercfg /list 失败：" + list.Raw.Raw);
            return ExitFail;
        }

        if (json)
        {
            WriteJson(new
            {
                command = "list",
                code = "ok",
                ok = true,
                active = active.Active is null ? null : Project(active.Active, active.Active.Guid),
                count = list.Schemes.Count,
                schemes = list.Schemes.Select(s => Project(s, active.Guid)).ToArray(),
                raw = new { list = Raw(list.Raw), active = Raw(active.Raw) },
            });
            return ExitOk;
        }

        Console.WriteLine("现有电源方案（" + list.Schemes.Count + " 个）：");
        foreach (var scheme in list.Schemes)
        {
            var mark = string.Equals(scheme.Guid, active.Guid, StringComparison.OrdinalIgnoreCase) ? " *" : "  ";
            var tag = scheme.IsBuiltIn ? "  [内置方案同名]" : string.Empty;
            Console.WriteLine($"  {scheme.Guid}  {scheme.Name}{mark}{tag}");
        }

        Console.WriteLine();
        Console.WriteLine(active.Active is null
            ? "当前活动方案：解析失败"
            : "当前活动方案：" + active.Active.Name + "  (" + active.Active.Guid + ")");
        return ExitOk;
    }

    private static int Status(bool json)
    {
        var service = new PowerSchemeService();
        var snapshot = service.GetSnapshot();

        if (json)
        {
            WriteJson(new
            {
                command = "status",
                code = "ok",
                ok = snapshot.List.Ok,
                isAdmin = snapshot.IsAdmin,
                elevationRefused = snapshot.ElevationRefused,
                active = snapshot.Active.Active is null ? null : Project(snapshot.Active.Active, snapshot.Active.Active.Guid),
                count = snapshot.List.Schemes.Count,
                sameNameCount = snapshot.SameNameCount,
                schemes = snapshot.List.Schemes.Select(s => Project(s, snapshot.Active.Guid)).ToArray(),
                config = new
                {
                    path = PowerSchemeConfigStore.DefaultFilePath,
                    installedGuid = snapshot.Config.InstalledGuid,
                    installedName = snapshot.Config.InstalledName,
                    importedByUs = snapshot.Config.ImportedByUs,
                    previousActiveGuid = snapshot.Config.PreviousActiveGuid,
                    previousActiveName = snapshot.Config.PreviousActiveName,
                    lastAppliedUtc = snapshot.Config.LastAppliedUtc,
                    lastRestoredUtc = snapshot.Config.LastRestoredUtc,
                },
                plan = PlanProjection(snapshot.Plan),
                cachedPow = new
                {
                    path = snapshot.CachedPowPath,
                    exists = snapshot.CachedPowExists,
                    bytes = snapshot.CachedPowBytes,
                    sha256 = snapshot.CachedPowSha256,
                    expectedBytes = PowerSchemeService.ExpectedPowBytes,
                },
                notes = snapshot.Notes.ToArray(),
                raw = new { list = Raw(snapshot.List.Raw), active = Raw(snapshot.Active.Raw) },
            });
            return snapshot.List.Ok ? ExitOk : ExitFail;
        }

        Console.WriteLine("当前活动方案：" + (snapshot.Active.Active is null
            ? "解析失败"
            : snapshot.Active.Active.Name + "  (" + snapshot.Active.Active.Guid + ")"));
        Console.WriteLine("权限：" + (snapshot.IsAdmin ? "管理员" : "非管理员"));
        Console.WriteLine("方案总数：" + snapshot.List.Schemes.Count + "；同名内置方案条数：" + snapshot.SameNameCount);
        Console.WriteLine("配置：" + PowerSchemeConfigStore.DefaultFilePath);
        Console.WriteLine("  已记录 GUID：" + (snapshot.Config.InstalledGuid ?? "(无)")
            + "；本程序导入：" + snapshot.Config.ImportedByUs
            + "；操作前方案：" + (snapshot.Config.PreviousActiveGuid ?? "(无)"));
        Console.WriteLine("计划：" + snapshot.Plan.Kind + " — " + snapshot.Plan.Explanation);
        Console.WriteLine("缓存 .pow：" + snapshot.CachedPowPath
            + (snapshot.CachedPowExists ? "（" + snapshot.CachedPowBytes + " 字节）" : "（不存在）"));
        foreach (var note in snapshot.Notes) Console.Error.WriteLine("  note: " + note);
        return snapshot.List.Ok ? ExitOk : ExitFail;
    }

    private static int Apply(bool json, bool elevate, string? powPath)
    {
        var service = new PowerSchemeService();
        Func<Stream?>? factory = powPath is null ? null : () => File.OpenRead(powPath);

        var outcome = service.Apply(factory, elevate);
        var exitCode = outcome.Ok ? ExitOk : outcome.Code == "not-admin" ? ExitNotAdmin : ExitFail;

        if (json)
        {
            WriteJson(new
            {
                command = "apply",
                code = outcome.Code,
                ok = outcome.Ok,
                message = outcome.Message,
                elevateRequested = elevate,
                plan = outcome.Plan is null ? null : PlanProjection(outcome.Plan),
                activeBefore = outcome.ActiveBefore is null ? null : Project(outcome.ActiveBefore, outcome.ActiveBefore.Guid),
                activeAfter = outcome.ActiveAfter is null ? null : Project(outcome.ActiveAfter, outcome.ActiveAfter.Guid),
                sameNameCountBefore = outcome.SameNameCountBefore,
                sameNameCountAfter = outcome.SameNameCountAfter,
                installedGuid = outcome.InstalledGuid,
                importedNow = outcome.ImportedNow,
                usedElevation = outcome.UsedElevation,
                pow = new { extracted = outcome.PowExtracted, path = outcome.PowPath, sha256 = outcome.PowSha256 },
                steps = outcome.Steps.ToArray(),
                notes = outcome.Notes.ToArray(),
                raw = outcome.RawText,
            });
            return exitCode;
        }

        Console.WriteLine("结果：" + outcome.Code + (outcome.Ok ? "（成功）" : "（未生效）"));
        Console.WriteLine("说明：" + outcome.Message);
        if (outcome.Plan is not null) Console.WriteLine("计划：" + outcome.Plan.Kind + " — " + outcome.Plan.Explanation);
        Console.WriteLine("同名方案条数：" + outcome.SameNameCountBefore + " -> " + outcome.SameNameCountAfter);
        if (!string.IsNullOrWhiteSpace(outcome.InstalledGuid)) Console.WriteLine("GUID：" + outcome.InstalledGuid);
        foreach (var step in outcome.Steps) Console.WriteLine("  step: " + step);
        foreach (var note in outcome.Notes) Console.Error.WriteLine("  note: " + note);
        if (!string.IsNullOrWhiteSpace(outcome.RawText)) Console.Error.WriteLine("--- powercfg 原文 ---" + Environment.NewLine + outcome.RawText);
        return exitCode;
    }

    private static int Restore(bool json)
    {
        var service = new PowerSchemeService();
        var outcome = service.Restore();
        var exitCode = outcome.Ok ? ExitOk : ExitFail;

        if (json)
        {
            WriteJson(new
            {
                command = "restore",
                code = outcome.Code,
                ok = outcome.Ok,
                message = outcome.Message,
                activeBefore = outcome.ActiveBefore is null ? null : Project(outcome.ActiveBefore, outcome.ActiveBefore.Guid),
                activeAfter = outcome.ActiveAfter is null ? null : Project(outcome.ActiveAfter, outcome.ActiveAfter.Guid),
                previousGuid = outcome.PreviousGuid,
                previousName = outcome.PreviousName,
                removedInstalled = outcome.RemovedInstalled,
                removedGuid = outcome.RemovedGuid,
                steps = outcome.Steps.ToArray(),
                notes = outcome.Notes.ToArray(),
                raw = outcome.RawText,
            });
            return exitCode;
        }

        Console.WriteLine("结果：" + outcome.Code + (outcome.Ok ? "（成功）" : "（未动作）"));
        Console.WriteLine("说明：" + outcome.Message);
        foreach (var step in outcome.Steps) Console.WriteLine("  step: " + step);
        foreach (var note in outcome.Notes) Console.Error.WriteLine("  note: " + note);
        return exitCode;
    }

    private static object Project(PowerScheme scheme, string? activeGuid) => new
    {
        guid = scheme.Guid,
        name = scheme.Name,
        builtIn = scheme.IsBuiltIn,
        active = string.Equals(scheme.Guid, activeGuid, StringComparison.OrdinalIgnoreCase),
    };

    private static object PlanProjection(PowerSchemePlan plan) => new
    {
        kind = plan.Kind.ToString(),
        guid = plan.Guid,
        name = plan.Name,
        requiresImport = plan.RequiresImport,
        requiresAdmin = plan.RequiresAdmin,
        explanation = plan.Explanation,
        conflictNote = plan.ConflictNote,
    };

    private static object Raw(PowerCfgResult result) => new
    {
        exitCode = result.ExitCode,
        timedOut = result.TimedOut,
        startError = result.StartError,
        stdout = result.StdOut,
        stderr = result.StdErr,
    };

    private static void WriteJson(object payload) => Console.WriteLine(JsonSerializer.Serialize(payload, JsonOut));

    /// <summary>
    /// 本机实测（T10）：stdout 被重定向（无控制台）时，.NET 默认拿 ANSI(cp936) 写输出，
    /// JSON 里的中文会变成 GBK 字节，脚本按 UTF-8 读就成了乱码。
    /// 这里把 stdout/stderr 显式换成 UTF-8（无 BOM）——机器可读输出统一 UTF-8 才是对的。
    /// </summary>
    private static void EnsureUtf8Output()
    {
        try
        {
            var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
            Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true });
            Console.SetError(new StreamWriter(Console.OpenStandardError(), utf8) { AutoFlush = true });
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or NotSupportedException)
        {
            // 拿不到标准流（极端宿主）：保持原样，让上层看到不完美的输出也比崩溃好。
        }
    }

    private static int BadUsage(string message)
    {
        Console.Error.WriteLine("power: " + message);
        Console.Error.WriteLine("用法：Fb.Cli power <list|status|apply|restore> [--json] [--elevate] [--pow <path>]");
        return ExitUsage;
    }

    private static int PrintHelp()
    {
        Console.WriteLine("用法：Fb.Cli power <list|status|apply|restore> [--json] [--elevate] [--pow <path>]");
        Console.WriteLine("  list     列出全部电源方案（只读）");
        Console.WriteLine("  status   当前活动方案 + 配置 + 计划 + 缓存 .pow（只读）");
        Console.WriteLine("  apply    安装并启用内置方案（幂等：已有则只切换；非管理员默认直接返回 not-admin，加 --elevate 才弹 UAC）");
        Console.WriteLine("  restore  切回操作前的方案，并按边界删除本程序导入的那份");
        Console.WriteLine("  --pow    从指定 .pow 文件取源（CLI 没有内嵌资源时的入口）");
        Console.WriteLine("退出码：0 成功 / 1 失败 / 2 用法错误 / 3 not-admin");
        return ExitOk;
    }
}
