namespace Fb.Core;

/// <summary>
/// PLAN §9.2 动作 B 的实现：<c>NtSetSystemInformation(SystemMemoryListInformation, 4)</c>，
/// 只清**低优先级** standby list。
///
/// <para>
/// <b>为什么这里有且只有一个命令值</b>：把 <c>SystemInformationClass = SystemMemoryListInformation</c>
/// 与命令值 4（低优先级 standby）写死在同一个方法里，就没有第二个入口能带入别的命令值。
/// 特别是**清空全部 standby** 的那个命令（命令值 3）在本项目里被永久排除，理由如下，
/// 这理由比"性能数字"重要：
/// </para>
///
/// <list type="number">
///   <item>standby list 装的是**已经被读过的文件缓存**（exe/dll/字体、被 mmap 的数据文件）。
///   清空它立刻让"可用内存"报表好看几百 MB 到几 GB，但那些页没有消失——它们变成"必须重新读盘"。</item>
///   <item>于是清理之后的每一次冷启动、每一次切窗口、每一次 DLL 加载都要走磁盘。在 SSD 上是延迟，
///   在机械盘/网络盘上是灾难。**我们优化的是"感觉快"，不是"数字好看"**（PLAN §9.1）。</item>
///   <item>低优先级 standby 只包含"内核判定便宜、可以先扔"的那部分（预读页、一次性缓存），
///   清掉它的收益本来就小、代价也小——这才是可以开放给用户默认使用的那一档。
///   即便是这一档，默认也**不启用**（PLAN §9.2：动作 B 需管理员，默认关闭）。</item>
///   <item>清空全部 standby 还需要 SeProfileSingleProcessPrivilege；本机当前令牌非管理员、
///   PLAN 也禁止提权，所以它连"能不能跑通"都不该成为设计前提。**永不实现**是最省事也最诚实的排除方式：
///   代码里没有那个调用，配置里没有那个开关，就不存在"某天被误打开"的风险。</item>
/// </list>
///
/// <para>
/// 权限事实（本机实测）：普通令牌没有 SeProfileSingleProcessPrivilege，调用必然返回
/// <c>STATUS_PRIVILEGE_NOT_HELD (0xC0000061)</c>。本类把它翻译成 <c>not-admin</c> 结果返回，
/// **不抛异常、不重试、不弹窗**。
/// </para>
/// </summary>
public sealed class NtSetSystemInformationPurger : IStandbyPurger
{
    /// <summary>无状态，可共享。</summary>
    public static readonly NtSetSystemInformationPurger Default = new();

    /// <summary>
    /// 只用于输出提示：<c>Environment.IsPrivilegedProcess</c>（.NET 8）为真说明令牌是提升过的，
    /// 此时动作 B 才有机会成功。**不作为门禁**——真正的判决永远是内核返回的 NTSTATUS。
    /// </summary>
    public bool IsAvailable => Environment.IsPrivilegedProcess;

    public StandbyPurgeResult PurgeLowPriorityStandby()
    {
        // 输入是一个 4 字节的 SYSTEM_MEMORY_LIST_COMMAND；值 4 = 只清低优先级 standby。
        var command = MemoryNativeMethods.MemoryPurgeLowPriorityStandbyList;

        int status;
        try
        {
            status = MemoryNativeMethods.NtSetSystemInformation(
                MemoryNativeMethods.SystemMemoryListInformation,
                ref command,
                sizeof(int));
        }
        catch (EntryPointNotFoundException ex)
        {
            // ntdll 里没有这个导出（极老的系统或裁剪过的镜像）：如实记，不当成功。
            return StandbyPurgeResult.Failure(
                unchecked((int)0xC000007F), // STATUS_PROCEDURE_NOT_FOUND
                "entry-point-not-found: " + ex.Message);
        }
        catch (DllNotFoundException ex)
        {
            return StandbyPurgeResult.Failure(
                unchecked((int)0xC0000135), // STATUS_DLL_NOT_FOUND
                "ntdll-missing: " + ex.Message);
        }

        return status == 0
            ? StandbyPurgeResult.Purged()
            : StandbyPurgeResult.Failure(status);
    }
}
