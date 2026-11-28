using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Text;

namespace Fb.Core.Power;

/// <summary>一次提权尝试的结果（提权失败/被取消不抛异常，全部结构化返回）。</summary>
public sealed record ElevationResult(
    bool Attempted,
    bool Started,
    bool Cancelled,
    int ExitCode,
    string LogText,
    string? Error,
    string ScriptPath,
    string LogPath)
{
    public static ElevationResult Refused(string error) =>
        new(false, false, false, -1, string.Empty, error, string.Empty, string.Empty);
}

/// <summary>
/// 单次提权通道（<c>Verb="runas"</c>）。
///
/// <para>
/// **为什么不提权自身进程**：<c>Fb.App</c> 用命名互斥体 <c>Local\ForegroundBooster.Ui</c> 做单实例，
/// 提权启动的第二个实例会被它挡掉并立即退出（那样 import 永远做不到，还会弹出"已经在运行"）。
/// 所以这里**只**把 <c>powercfg /import</c> 这一步提权执行：写一个全 ASCII 的一次性 .cmd 到缓存目录，
/// 用 runas 启动它，输出重定向到日志文件。
/// </para>
///
/// <para>
/// **为什么用 .cmd + 日志文件**：<c>UseShellExecute=true</c> 时无法重定向 stdout/stderr，
/// 而任务要求"失败不静默、带回 powercfg 原始输出"。让 cmd 自己把输出写进日志再读回来，
/// 既拿到原文也拿到真实退出码（脚本内 <c>EXITCODE=</c> 行兜底）。
/// </para>
///
/// <para>
/// **防循环**：环境变量 <c>FB_ELEVATED=1</c> 由脚本内部设置给子进程；若当前进程已带该变量，
/// 说明已经处在一次提权链里，<see cref="ShouldRefuseElevation"/> 返回 true，调用方不得再提权。
/// </para>
/// </summary>
public static class PowerElevation
{
    public const string ElevatedEnvVar = "FB_ELEVATED";
    public const int DefaultTimeoutMs = 60000;

    /// <summary>当前进程是否管理员（不写任何东西）。</summary>
    public static bool IsCurrentProcessElevated()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>已处在提权链里（FB_ELEVATED=1）→ 不许再提权，避免无限弹 UAC。</summary>
    public static bool ShouldRefuseElevation() =>
        string.Equals(Environment.GetEnvironmentVariable(ElevatedEnvVar), "1", StringComparison.Ordinal);

    /// <summary>
    /// 以管理员身份执行一次 <c>powercfg /import &lt;powPath&gt;</c>。
    /// 会弹出 UAC；用户拒绝 → <see cref="ElevationResult.Cancelled"/>=true 且不抛异常。
    /// </summary>
    public static ElevationResult RunPowerCfgImport(string powPath, string scriptDirectory, int timeoutMs = DefaultTimeoutMs)
    {
        if (ShouldRefuseElevation())
        {
            return ElevationResult.Refused("refuse-elevation-loop: " + ElevatedEnvVar + "=1 already set");
        }

        if (string.IsNullOrWhiteSpace(powPath) || !File.Exists(powPath))
        {
            return ElevationResult.Refused("pow-missing: " + powPath);
        }

        var scriptPath = Path.Combine(scriptDirectory, "power-import.cmd");
        var logPath = Path.Combine(scriptDirectory, "power-import.log");

        try
        {
            Directory.CreateDirectory(scriptDirectory);
            File.WriteAllText(scriptPath, ImportScript, Encoding.ASCII);
            if (File.Exists(logPath)) File.Delete(logPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ElevationResult.Refused("script-write-failed: " + ex.GetType().Name + ": " + ex.Message)
                with { ScriptPath = scriptPath, LogPath = logPath };
        }

        var psi = new ProcessStartInfo
        {
            FileName = scriptPath,
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };
        psi.ArgumentList.Add(powPath);
        psi.ArgumentList.Add(logPath);

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223 || ex.HResult == unchecked((int)0x800704C7))
        {
            // ERROR_CANCELLED：用户在 UAC 上点了「否」。
            return new ElevationResult(true, false, true, -1, string.Empty,
                "uac-cancelled: " + ex.Message, scriptPath, logPath);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or PlatformNotSupportedException or FileNotFoundException)
        {
            return new ElevationResult(true, false, false, -1, string.Empty,
                ex.GetType().Name + ": " + ex.Message, scriptPath, logPath);
        }

        if (process is null)
        {
            return new ElevationResult(true, false, false, -1, string.Empty, "process-start-returned-null", scriptPath, logPath);
        }

        var exitCode = -1;
        using (process)
        {
            try
            {
                if (!process.WaitForExit(timeoutMs))
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                        // 已退出/无权限：忽略。
                    }
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // 读不到进程状态：靠日志判断。
            }

            try
            {
                exitCode = process.ExitCode;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                exitCode = -1;
            }
        }

        var logText = ReadLog(logPath);
        var fromLog = ParseExitCodeFromLog(logText);
        if (fromLog is not null) exitCode = fromLog.Value;

        return new ElevationResult(true, true, false, exitCode, logText, null, scriptPath, logPath);
    }

    /// <summary>读回日志（读不到就是空串，不算异常）。</summary>
    public static string ReadLog(string logPath)
    {
        try
        {
            return File.Exists(logPath) ? File.ReadAllText(logPath) : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary>从日志里取脚本写入的 <c>EXITCODE=n</c>。</summary>
    public static int? ParseExitCodeFromLog(string logText)
    {
        if (string.IsNullOrEmpty(logText)) return null;

        foreach (var rawLine in logText.Split('\n'))
        {
            var line = rawLine.Trim();
            const string marker = "EXITCODE=";
            if (!line.StartsWith(marker, StringComparison.Ordinal)) continue;
            if (int.TryParse(line.AsSpan(marker.Length).Trim(), out var value)) return value;
        }

        return null;
    }

    /// <summary>
    /// 全 ASCII、路径只从命令行参数进来的提权脚本。
    /// 输出统一进 %2；末尾追加 EXITCODE= 供父进程在拿不到进程退出码时兜底。
    /// </summary>
    private const string ImportScript =
        "@echo off\r\n" +
        "setlocal\r\n" +
        "set " + ElevatedEnvVar + "=1\r\n" +
        "set POW=%~1\r\n" +
        "set LOG=%~2\r\n" +
        "powercfg /import \"%POW%\" > \"%LOG%\" 2>&1\r\n" +
        "set RC=%ERRORLEVEL%\r\n" +
        ">> \"%LOG%\" echo EXITCODE=%RC%\r\n" +
        "endlocal & exit /b %RC%\r\n";
}
