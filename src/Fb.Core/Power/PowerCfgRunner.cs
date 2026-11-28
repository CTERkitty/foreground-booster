using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Fb.Core.Power;

/// <summary>
/// powercfg.exe 的一次调用结果。失败不抛异常：退出码、stdout、stderr 全部原样带回，
/// 供 UI 与报告直接引用（T10 要求「不许静默失败」）。
/// </summary>
public sealed record PowerCfgResult(
    int ExitCode,
    string StdOut,
    string StdErr,
    bool TimedOut,
    string? StartError)
{
    /// <summary>启动成功、未超时、退出码 0。</summary>
    public bool Ok => StartError is null && !TimedOut && ExitCode == 0;

    /// <summary>stdout + stderr 拼接（报告/日志用）。</summary>
    public string Raw
    {
        get
        {
            var sb = new StringBuilder();
            if (!string.IsNullOrWhiteSpace(StdOut)) sb.Append(StdOut.Trim());
            if (!string.IsNullOrWhiteSpace(StdErr))
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append(StdErr.Trim());
            }

            if (StartError is not null)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("start-error: ").Append(StartError);
            }

            if (TimedOut)
            {
                if (sb.Length > 0) sb.Append('\n');
                sb.Append("timed-out");
            }

            return sb.ToString();
        }
    }

    public static PowerCfgResult Failed(string error) => new(-1, string.Empty, string.Empty, false, error);
}

/// <summary>
/// powercfg.exe 的唯一调用点：无窗口、重定向输出、默认 15s 超时、不抛异常。
/// 实测（本机 Win11 中文）：powercfg 输出为 UTF-8 无 BOM；此处仍按字节读取并做
/// 「严格 UTF-8 → 控制台代码页」两级解码，避免非 UTF-8 系统上中文方案名变成乱码。
/// </summary>
public static class PowerCfgRunner
{
    /// <summary>
    /// 注册 CodePages 编码提供程序：.NET 8 在 Windows 上一般能用 NLS 直接拿到 cp936，
    /// 但 InvariantGlobalization=true 的宿主（本仓库的 Fb.Cli 就是）会拿不到——
    /// 注册一下最稳，且它属于共享框架，不需要任何 NuGet 包。
    /// </summary>
    static PowerCfgRunner()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        }
        catch (Exception ex) when (ex is PlatformNotSupportedException or InvalidOperationException)
        {
            // 极端情况下（受限运行时）忽略：Decode 还有 Latin1 兜底。
        }
    }

    public const int DefaultTimeoutMs = 15000;

    /// <summary>System32\powercfg.exe 的绝对路径（找不到时退回 "powercfg.exe" 交给 PATH）。</summary>
    public static string ExecutablePath { get; } = ResolveExecutablePath();

    public static PowerCfgResult Run(params string[] arguments) => RunWithTimeout(DefaultTimeoutMs, arguments);

    public static PowerCfgResult RunWithTimeout(int timeoutMs, params string[] arguments)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        foreach (var argument in arguments)
        {
            psi.ArgumentList.Add(argument);
        }

        Process? process;
        try
        {
            process = Process.Start(psi);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or PlatformNotSupportedException)
        {
            return PowerCfgResult.Failed(ex.GetType().Name + ": " + ex.Message);
        }

        if (process is null)
        {
            return PowerCfgResult.Failed("process-start-returned-null");
        }

        using (process)
        {
            // 两个流必须并发读完，否则 powercfg 输出稍大就会互相阻塞。
            var stdOut = Task.Run(() => ReadAllBytes(process.StandardOutput.BaseStream));
            var stdErr = Task.Run(() => ReadAllBytes(process.StandardError.BaseStream));

            var timedOut = false;
            try
            {
                if (!process.WaitForExit(timeoutMs))
                {
                    timedOut = true;
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
                    {
                        // 进程已退出/无法终止：交给下面的超时结论，不升级为异常。
                    }

                    process.WaitForExit(2000);
                }
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                return PowerCfgResult.Failed(ex.GetType().Name + ": " + ex.Message);
            }

            var outBytes = AwaitBytes(stdOut);
            var errBytes = AwaitBytes(stdErr);

            var exitCode = -1;
            try
            {
                exitCode = process.ExitCode;
            }
            catch (InvalidOperationException)
            {
                // 读不到退出码：保留 -1，Ok 判定会落到 false，调用方据此报失败。
            }

            return new PowerCfgResult(exitCode, Decode(outBytes), Decode(errBytes), timedOut, null);
        }
    }

    private static byte[] AwaitBytes(Task<byte[]> task)
    {
        try
        {
            return task.Wait(3000) ? task.Result : Array.Empty<byte>();
        }
        catch (Exception ex) when (ex is AggregateException or ObjectDisposedException or IOException)
        {
            return Array.Empty<byte>();
        }
    }

    private static byte[] ReadAllBytes(Stream stream)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        while (true)
        {
            int read;
            try
            {
                read = stream.Read(chunk, 0, chunk.Length);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or NotSupportedException)
            {
                break;
            }

            if (read <= 0) break;
            buffer.Write(chunk, 0, read);
            if (buffer.Length > 8 * 1024 * 1024) break; // 防御：powercfg 输出不会这么大
        }

        return buffer.ToArray();
    }

    private static string Decode(byte[] bytes)
    {
        if (bytes.Length == 0) return string.Empty;

        // 1) 先试真 UTF-8（严格模式：遇到非法字节就抛，不会"猜"出乱码）。
        try
        {
            return StrictUtf8.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            // 落到下面：说明不是 UTF-8。
        }

        // 2) 实测结论（T10）：powercfg 的 stdout 被重定向到管道/文件时，中文系统上写的是
        //    **GBK(cp936)** 字节，不是 UTF-8。绝不能拿 GetConsoleOutputCP() 当依据——
        //    在 Windows Terminal / PowerShell 里那通常是 65001，会把 GBK 字节按宽松 UTF-8
        //    解成一堆 U+FFFD（曾经就是这里出的乱码 bug）。
        var legacy = TryDecodeLegacy(bytes);
        if (legacy is not null) return legacy;

        return Encoding.Latin1.GetString(bytes);
    }

    /// <summary>按候选旧代码页解码，取第一个「没有替换字符」的结果。</summary>
    private static string? TryDecodeLegacy(byte[] bytes)
    {
        foreach (var encoding in LegacyEncodings())
        {
            try
            {
                var text = encoding.GetString(bytes);
                if (text.IndexOf('\uFFFD') < 0) return text;
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or DecoderFallbackException)
            {
                // 这个候选不可用，试下一个。
            }
        }

        return null;
    }

    private static IReadOnlyList<Encoding> LegacyEncodings()
    {
        if (LegacyCache is not null) return LegacyCache;

        var list = new List<Encoding>(3);
        // 中文 Windows 控制台程序的默认输出代码页：GBK。
        AddCodePage(list, 936);
        // 再兜一层：本机控制台代码页（可能是 437 / 1252 等单字节页）。
        try
        {
            var consoleCodePage = (int)GetConsoleOutputCP();
            if (consoleCodePage > 0 && consoleCodePage != 936 && consoleCodePage != 65001)
            {
                AddCodePage(list, consoleCodePage);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            // 忽略。
        }

        LegacyCache = list;
        return list;
    }

    private static void AddCodePage(List<Encoding> list, int codePage)
    {
        try
        {
            list.Add(Encoding.GetEncoding(codePage));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            // 该代码页在这台机器上不可用（例如 InvariantGlobalization=true 的宿主），跳过。
        }
    }

    private static IReadOnlyList<Encoding>? LegacyCache;


    private static string ResolveExecutablePath()
    {
        try
        {
            var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (!string.IsNullOrEmpty(system))
            {
                var candidate = Path.Combine(system, "powercfg.exe");
                if (File.Exists(candidate)) return candidate;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // 忽略：退回 PATH 查找。
        }

        return "powercfg.exe";
    }

    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    [DllImport("kernel32.dll", SetLastError = false)]
    private static extern uint GetConsoleOutputCP();
}
