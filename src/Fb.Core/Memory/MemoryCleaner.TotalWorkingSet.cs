using System.Diagnostics;

namespace Fb.Core;

/// <summary>
/// **全机进程工作集之和**的一次采样（M8b，2026-12）。
///
/// <para>
/// 它唯一的存在理由是给"全局清空工作集"（<c>NtSetSystemInformation(80, cmd=2)</c>）那一步
/// 记账：那条命令由内核遍历整个进程表，释放的是**所有**进程的工作集，而
/// <see cref="MemoryCleanResult.ProcessReleasedBytes"/> 的每个 before 值都是在它跑完之后才读的，
/// 于是逐进程 Σ 完全看不到这条命令的贡献。
/// </para>
///
/// <para>
/// <b><see cref="Ok"/> 为 false 表示"这次测不到"，绝不是"释放 0"</b>——与
/// <see cref="MemoryCleanProcessOutcome.ReleasedBytes"/> 为 null 是同一套约定：
/// 测不到就说测不到，不编数字。
/// </para>
/// </summary>
/// <param name="Bytes">可读到的那些进程的工作集字节数之和。</param>
/// <param name="ProcessCount">真正贡献了 <paramref name="Bytes"/> 的进程数。</param>
/// <param name="UnreadableCount">
/// 读不到工作集的进程数（session 0 的受保护进程、刚退出的、权限不足的…）。
/// <b>大于 0 时 <paramref name="Bytes"/> 只是下限</b>，必须如实标注。
/// </param>
/// <param name="Reason">不可用/不完整的原因 token（可用且无缺失时为 null）。</param>
public readonly record struct WorkingSetTotalSample(
    bool Ok,
    long Bytes,
    int ProcessCount,
    int UnreadableCount,
    string? Reason);

/// <summary>
/// <see cref="MemoryCleaner"/> 的全机工作集求和（M8b）。
/// </summary>
public sealed partial class MemoryCleaner
{
    /// <summary>
    /// 读一次"全机进程工作集之和"。
    ///
    /// <para>
    /// <b>为什么用 <see cref="Process.GetProcesses"/> + 既有的
    /// <see cref="TryReadWorkingSet"/>，而不是自己解析 <c>SystemProcessInformation</c></b>：
    /// 后者要硬编码 <c>SYSTEM_PROCESS_INFORMATION.WorkingSetSize</c> 的结构偏移（x64 上是 0x90），
    /// 那是一份没有文档保证的脆弱知识；本模块只在**必须**时才付这种代价（如 session id，
    /// 那里没有免句柄的替代路径）。这里不必须——逐进程读走的是已经过生产验证的同一条路径。
    /// </para>
    ///
    /// <para>
    /// <b>代价</b>：一次调用 ≈ 一次进程表枚举 + 每个进程一次
    /// <c>OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION)</c> + <c>GetProcessMemoryInfo</c>
    /// （本机约 330 个进程，实测毫秒级）。它只在**手动激进档**下、且只在那一条全局命令前后各调一次，
    /// 相对那一轮 6–7 秒的清理可以忽略。
    /// </para>
    ///
    /// <para>
    /// <b>方向性</b>：读的是内存计数器，不会把页换入（不扰动被测对象）；但两次采样之间进程已经在
    /// 重新换入代码页，加上读不到工作集的进程不计入，所以结果**天然是下限**——宁可少报，绝不夸大。
    /// </para>
    /// </summary>
    internal static WorkingSetTotalSample ReadTotalWorkingSets()
    {
        Process[] processes;
        try
        {
            processes = Process.GetProcesses();
        }
        catch (Exception ex)
        {
            // 枚举本身就失败了：如实说测不到，不返回 0（返回 0 会被读作"清空前本来就是 0"）。
            return new WorkingSetTotalSample(false, 0, 0, 0, "enumerate:" + ex.GetType().Name);
        }

        long sum = 0;
        var counted = 0;
        var unreadable = 0;

        foreach (var process in processes)
        {
            using (process)
            {
                int pid;
                try
                {
                    pid = process.Id;
                }
                catch (InvalidOperationException)
                {
                    // 枚举与读取之间它已经退出了：与"读不到工作集"不同，这只是它不在名单里了。
                    continue;
                }

                if (pid <= 0)
                {
                    // pid 0 = Idle（伪进程，没有真正的工作集），不参与求和也不算缺失。
                    continue;
                }

                if (TryReadWorkingSet(pid, out var bytes, out _))
                {
                    sum += bytes;
                    counted++;
                }
                else
                {
                    unreadable++;
                }
            }
        }

        return counted == 0
            ? new WorkingSetTotalSample(false, 0, 0, unreadable, "no-readable-process")
            : new WorkingSetTotalSample(
                true,
                sum,
                counted,
                unreadable,
                unreadable > 0 ? "partial" : null);
    }
}
