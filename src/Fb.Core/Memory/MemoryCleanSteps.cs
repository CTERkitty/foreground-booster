using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Fb.Core;

/// <summary>
/// 清理流水线里的一个步骤。顺序即 <see cref="MemoryCleanPipeline.OrderedSteps"/>，
/// <b>standby 必须最后</b>——理由写在那里。
/// </summary>
public enum MemoryCleanStep
{
    /// <summary>合并物理页（memory combining）：<c>NtSetSystemInformation(130, …)</c>。</summary>
    CombinePages = 0,

    /// <summary>
    /// 工作集清理。
    ///
    /// <para>
    /// <b>两条路径，由清理档位决定</b>（M8，2026-11）：保守档（**自动路径恒用**）走
    /// <see cref="MemoryCleaner"/> 自己的**逐进程** <c>TrimWorkingSet</c>——它带 PID 复用校验、
    /// 尊重全部安全筛选、且逐进程记账；激进档（只给手动点击）**先来一条全局命令**
    /// <c>NtSetSystemInformation(80, cmd=2)</c> 清空**所有**进程的工作集，再照常逐个修剪作为记账与兜底。
    /// 为什么分叉、以及"更狠"的代价，写在 <see cref="MemoryNativeMethods.MemoryEmptyWorkingSets"/> 上。
    /// </para>
    /// </summary>
    WorkingSets = 1,

    /// <summary>系统文件缓存：<c>SetSystemFileCacheSize(-1, -1, 0)</c>。</summary>
    FileCache = 2,

    /// <summary>
    /// 注册表缓存：<c>NtSetSystemInformation(155, NULL, 0)</c>（<c>SystemRegistryReconciliationInformation</c>）。
    ///
    /// <para>
    /// <b>只出现在激进档的计划里</b>（<see cref="MemoryCleanPipeline.AggressiveSteps"/>）：
    /// 它是 M8 为"手动清理不够狠"补上的第 5 类动作，保守档的步骤集合**一个字都没变**。
    /// 所以枚举值给 <c>6</c> 而不是插在 3——既有成员的值必须保持稳定（日志、jsonl、
    /// 验收脚本都按 <see cref="MemoryStepResult.SlugOf"/> 与枚举名对账，值本身不参与排序，
    /// 顺序由 <see cref="MemoryCleanPipeline.OrderedSteps"/> 定义）。
    /// </para>
    /// </summary>
    RegistryCache = 6,

    /// <summary>脏页刷写：<c>NtSetSystemInformation(80, 3, 4)</c>。</summary>
    ModifiedPages = 3,

    /// <summary>低优先级 standby list：<c>NtSetSystemInformation(80, 5, 4)</c>。<b>永远排在最后</b>。</summary>
    StandbyLists = 4,

    /// <summary>
    /// 降级路径：只回收本进程的托管堆（<c>GC.Collect</c>）。
    /// 检测到全屏（游戏）时，整份计划被替换成这一步——绝不做任何全局清理。
    /// </summary>
    ManagedHeap = 5,
}

/// <summary>
/// 一个步骤的结局。<b>不合并成"清理完成 / 清理失败"两档</b>：那样用户永远看不到
/// "这一步这台机器不支持""这一步没权限"——而那恰恰是最需要被看见的两件事。
/// </summary>
public enum MemoryStepState
{
    /// <summary>内核/系统接受了这个动作。</summary>
    Succeeded = 0,

    /// <summary>这台机器/这个内核版本不做这个动作（STATUS_NOT_IMPLEMENTED / INVALID_DEVICE_REQUEST / NOT_SUPPORTED 类）。</summary>
    Unsupported = 1,

    /// <summary>令牌没有所需特权（STATUS_PRIVILEGE_NOT_HELD / ACCESS_DENIED 类）。普通权限下的预期路径。</summary>
    PermissionDenied = 2,

    /// <summary>别的失败（NTSTATUS 原样带出）。</summary>
    Failed = 3,

    /// <summary>没执行：dry-run、没请求（standby）、或已经取消。</summary>
    Skipped = 4,

    /// <summary>轮到它之前调用方取消了。</summary>
    Cancelled = 5,
}

/// <summary>
/// 一个步骤的执行记录。字段与 jsonl 的 <c>step</c> 记录一一对应，方便 CLI / UI 逐个回显。
/// </summary>
public sealed record MemoryStepResult(
    string Step,
    MemoryStepState State,
    int NativeStatus,
    long ElapsedMs,
    string Detail)
{
    /// <summary>步骤名（枚举名，稳定字符串）。</summary>
    public static string NameOf(MemoryCleanStep step) => step.ToString();

    public bool Ok => State == MemoryStepState.Succeeded;

    /// <summary>稳定 token：<c>succeeded</c> / <c>unsupported</c> / <c>permission-denied</c> / <c>failed</c> / <c>skipped</c> / <c>cancelled</c>。</summary>
    public string StateToken => TokenOf(State);

    /// <summary>
    /// 日志/摘要行里用的 token：成功写 <c>ok</c>（与 <see cref="ToString"/> 里的原生状态口径一致），
    /// 其余用 <see cref="StateToken"/>。
    /// </summary>
    public string LogToken => State == MemoryStepState.Succeeded ? "ok" : StateToken;

    /// <summary>稳定短名（日志与 CLI 的 key）：<c>combine</c> / <c>working-sets</c> / … 。</summary>
    public string Slug => SlugOf(Step);

    public static string TokenOf(MemoryStepState state) => state switch
    {
        MemoryStepState.Succeeded => "succeeded",
        MemoryStepState.Unsupported => "unsupported",
        MemoryStepState.PermissionDenied => "permission-denied",
        MemoryStepState.Failed => "failed",
        MemoryStepState.Skipped => "skipped",
        _ => "cancelled",
    };

    /// <summary>
    /// 步骤名 → 稳定短名。**与枚举名解耦**：以后重命名枚举成员时这些字符串不许跟着变
    /// （日志、CLI 的 <c>steps</c> 块与验收脚本都按它对账）。
    /// </summary>
    public static string SlugOf(string stepName) => stepName switch
    {
        nameof(MemoryCleanStep.CombinePages) => "combine",
        nameof(MemoryCleanStep.WorkingSets) => "working-sets",
        nameof(MemoryCleanStep.FileCache) => "file-cache",
        nameof(MemoryCleanStep.RegistryCache) => "registry-cache",
        nameof(MemoryCleanStep.ModifiedPages) => "modified-pages",
        nameof(MemoryCleanStep.StandbyLists) => "standby",
        nameof(MemoryCleanStep.ManagedHeap) => "managed-heap",
        _ => stepName.ToLowerInvariant(),
    };

    /// <summary>
    /// 一行步骤摘要：<c>combine=ok working-sets=ok file-cache=permission-denied modified-pages=ok standby=ok game-protected=false</c>。
    ///
    /// <para>
    /// 日志（<c>event=memclean-steps</c>）与 CLI 的人类摘要共用同一行，避免两边措辞分叉；
    /// 每步一个 <c>key=value</c>，所以事后排查时"哪一步没成功"是一眼可见的，
    /// 不必去翻 jsonl 或猜。
    /// </para>
    /// </summary>
    public static string Summarize(IReadOnlyList<MemoryStepResult> steps, bool gameProtected)
    {
        var text = new StringBuilder();

        foreach (var step in steps)
        {
            if (text.Length > 0)
            {
                text.Append(' ');
            }

            text.Append(step.Slug).Append('=').Append(step.LogToken);
        }

        if (text.Length > 0)
        {
            text.Append(' ');
        }

        text.Append("game-protected=").Append(gameProtected ? "true" : "false");
        return text.ToString();
    }

    public override string ToString() => string.Format(
        CultureInfo.InvariantCulture,
        "{0}={1}({2}, {3}ms)",
        Step,
        StateToken,
        NativeStatus == 0 ? "ok" : MemoryNativeMethods.DescribeNtStatus(NativeStatus),
        ElapsedMs);
}

/// <summary>
/// status → <see cref="MemoryStepState"/> 的**唯一**判定入口。
///
/// <para>
/// 分类表对照（每一条都写清是哪个 NTSTATUS / Win32 码）：
/// </para>
/// <list type="bullet">
///   <item><b>Succeeded</b>：<c>status &gt;= 0</c>（NTSTATUS 成功约定）。</item>
///   <item><b>Unsupported</b>：<c>0xC0000002</c> STATUS_NOT_IMPLEMENTED、
///   <c>0xC0000003</c> STATUS_INVALID_INFO_CLASS、
///   <c>0xC0000010</c> STATUS_INVALID_DEVICE_REQUEST、
///   <c>0xC00000BB</c> STATUS_NOT_SUPPORTED。</item>
///   <item><b>PermissionDenied</b>：<c>0xC0000061</c> STATUS_PRIVILEGE_NOT_HELD、
///   <c>0xC0000022</c> STATUS_ACCESS_DENIED、
///   <c>0xC00000A1</c> STATUS_PRIVILEGED_INSTRUCTION、
///   <c>0x80070005</c> E_ACCESSDENIED、
///   <c>0x80070522</c> HRESULT_FROM_WIN32(ERROR_PRIVILEGE_NOT_HELD)、
///   <c>0x8007051A</c> HRESULT_FROM_WIN32(ERROR_NOT_ALL_ASSIGNED)。</item>
///   <item><b>Failed</b>：其余一切非负以外的东西，NTSTATUS 原样带到
///   <see cref="MemoryStepResult.NativeStatus"/>。</item>
/// </list>
/// </summary>
internal static class MemoryStepClassifier
{
    public static MemoryStepState Classify(int status)
    {
        if (status >= 0)
        {
            return MemoryStepState.Succeeded;
        }

        return status switch
        {
            MemoryNativeMethods.StatusNotImplemented => MemoryStepState.Unsupported,
            MemoryNativeMethods.StatusInvalidInfoClass => MemoryStepState.Unsupported,
            MemoryNativeMethods.StatusInvalidDeviceRequest => MemoryStepState.Unsupported,
            MemoryNativeMethods.StatusNotSupported => MemoryStepState.Unsupported,

            MemoryNativeMethods.StatusPrivilegeNotHeld => MemoryStepState.PermissionDenied,
            MemoryNativeMethods.StatusAccessDenied => MemoryStepState.PermissionDenied,
            MemoryNativeMethods.StatusPrivilegedInstruction => MemoryStepState.PermissionDenied,
            MemoryNativeMethods.HResultAccessDenied => MemoryStepState.PermissionDenied,
            MemoryNativeMethods.HResultPrivilegeNotHeld => MemoryStepState.PermissionDenied,
            MemoryNativeMethods.HResultNotAllAssigned => MemoryStepState.PermissionDenied,

            _ => MemoryStepState.Failed,
        };
    }
}

/// <summary>
/// 一个全局清理步骤的执行器。抽象的意义同 <see cref="IStandbyPurger"/>：让"每步失败/不支持/
/// 无权限都要如实分类、且绝不中断整轮"这条要求可以用替身逐条验证，不必真去动内核。
///
/// <para>
/// 与 <see cref="IStandbyPurger"/> 一样是 <c>public</c>：<see cref="MemoryCleaner.Clean"/> 是公开
/// 入口，它的可选参数不能是 internal 类型（CS0051）。默认实现
/// <see cref="WindowsMemoryStepNative"/> 保持 internal——调用方只需要这个契约。
/// </para>
/// </summary>
public interface IMemoryStepNative
{
    /// <summary>
    /// 执行 <paramref name="step"/> 并返回 NTSTATUS / HRESULT（<c>&gt;= 0</c> 视为成功）。
    /// 对不归它管的步骤（<see cref="MemoryCleanStep.ManagedHeap"/>）返回
    /// <c>STATUS_INVALID_DEVICE_REQUEST</c>。
    ///
    /// <para>
    /// <b><see cref="MemoryCleanStep.WorkingSets"/> 的语义在 M8（2026-11）扩了一档</b>：
    /// 它对这一步执行的是**全局**清空（<c>NtSetSystemInformation(80, cmd=2)</c>），
    /// <b>只由 <see cref="MemoryCleaner"/> 在手动激进档且作用域未被 <c>--only-pid</c> 收窄时调用</b>；
    /// 保守档走逐个进程 <c>TrimWorkingSet</c>，那条路径由 <see cref="MemoryCleaner"/> 自己实现
    /// （它才知道候选与 journal），**不会**经本接口。
    /// </para>
    /// </summary>
    int Execute(MemoryCleanStep step);
}

/// <summary>
/// 真实动作层：真正碰内核的那三个调用。特权在这里 Acquire / Release（成对），
/// 每一步单独成对——这样一个步骤拿到特权不会替另一步"顺手"开权限。
///
/// <para>
/// <b>唯一不包特权的例外是 <see cref="FlushModifiedList"/>（2026-11 修复 B1）</b>：
/// 内核对命令值 3 短路免检特权，包一层 <c>Acquire</c> 只会让这一步在普通权限下
/// <b>永不执行</b>。理由与证据写在实现处。
/// </para>
/// </summary>
internal interface IMemoryStepApi
{
    /// <summary>
    /// 合并物理页。需要 <c>SeProfileSingleProcessPrivilege</c>：内核 <c>NtSetSystemInformation</c>
    /// 对信息类 130 走 <c>SeSinglePrivilegeCheck(SeProfileSingleProcessPrivilege, PreviousMode)</c>，
    /// 不满足时返回 <c>0xC0000061</c>（证据：23H2 <c>ntoskrnl</c> 反编译
    /// <c>NtSetSystemInformation.c</c> 的 <c>SystemCombinePhysicalMemoryInformation</c> 分支）。
    /// </summary>
    int CombinePhysicalMemory();

    /// <summary>
    /// 刷新系统文件缓存：<c>SetSystemFileCacheSize(SizeTMax, SizeTMax, 0)</c>——MSDN 的原话是
    /// "To flush the cache, specify (SIZE_T)-1"，而 <c>Flags=0</c> 表示"保留当前的限制设置"。
    /// 需要 <c>SeIncreaseQuotaPrivilege</c>；拿不到时 Win32 报
    /// <c>ERROR_PRIVILEGE_NOT_HELD</c>（1314 → <c>0x80070522</c>），分类为 <c>permission-denied</c>。
    /// </summary>
    int SetSystemFileCache();

    /// <summary>
    /// 请求把修改页（脏页）刷回磁盘。<b>不需要任何特权</b>：内核 <c>MmIssueMemoryListCommand</c>
    /// 对命令值 3 短路、不做 <c>SeSinglePrivilegeCheck</c>——证据见实现处的注释。
    /// </summary>
    int FlushModifiedList();

    /// <summary>
    /// <b>全局</b>清空工作集：<c>NtSetSystemInformation(SystemMemoryListInformation, cmd=2)</c>。
    /// 需要 <c>SeProfileSingleProcessPrivilege</c>（与 standby 的 cmd=4/5 同一条特权）。
    /// **只由手动激进档调用**——它清的是**所有**进程的工作集，包括安全筛选排除掉的那些。
    /// </summary>
    int EmptyAllWorkingSets();

    /// <summary>
    /// 注册表缓存：<c>NtSetSystemInformation(155, NULL, 0)</c>
    /// （<c>SystemRegistryReconciliationInformation</c>）。**只由手动激进档调用**。
    /// 所需特权按"内存清理类命令同一条"处理（<c>SeProfileSingleProcessPrivilege</c>）；
    /// 依据与不确定性写在 <see cref="MemoryNativeMethods.SystemRegistryReconciliationInformation"/> 上。
    /// </summary>
    int PurgeRegistryCache();
}

/// <summary>
/// 真正的系统调用（P/Invoke）层，与特权层分开。
///
/// <para>
/// 分开的理由是<b>可断言</b>："拿不到特权就不执行动作"这类要求，必须能证明"动作一次都没发生"。
/// 在一个提升过的会话里（开发机就是）真的调一次 <c>SetSystemFileCacheSize</c> /
/// <c>NtSetSystemInformation</c>，就是真的改了一次内核状态；所以测试必须能换掉这一层。
/// </para>
/// </summary>
internal interface IMemoryStepActions
{
    /// <summary><c>NtSetSystemInformation(130, &amp;info, sizeof(info))</c>。</summary>
    int CombinePhysicalMemory();

    /// <summary><c>SetSystemFileCacheSize(SizeTMax, SizeTMax, 0)</c>，失败时把 Win32 码包成 HRESULT。</summary>
    int SetSystemFileCache();

    /// <summary><c>NtSetSystemInformation(SystemMemoryListInformation, 3, 4)</c>。</summary>
    int FlushModifiedList();

    /// <summary><c>NtSetSystemInformation(SystemMemoryListInformation, 2, 4)</c>——清空所有进程的工作集。</summary>
    int EmptyAllWorkingSets();

    /// <summary><c>NtSetSystemInformation(155, NULL, 0)</c>——注册表缓存。</summary>
    int PurgeRegistryCache();
}

/// <summary><see cref="IMemoryStepActions"/> 的真实实现：本模块唯一直接碰内核的地方。</summary>
internal sealed class NativeMemoryStepActions : IMemoryStepActions
{
    /// <summary>无状态，可共享。</summary>
    public static readonly NativeMemoryStepActions Default = new();

    public int CombinePhysicalMemory()
    {
        try
        {
            var info = default(MemoryNativeMethods.MEMORY_COMBINE_INFORMATION);
            return MemoryNativeMethods.NtSetSystemInformationCombine(
                MemoryNativeMethods.SystemCombinePhysicalMemoryInformation,
                ref info,
                MemoryNativeMethods.MemoryCombineInformationSize);
        }
        catch (EntryPointNotFoundException)
        {
            return unchecked((int)0xC000007F); // STATUS_PROCEDURE_NOT_FOUND
        }
        catch (DllNotFoundException)
        {
            return unchecked((int)0xC0000135); // STATUS_DLL_NOT_FOUND
        }
    }

    public int SetSystemFileCache()
    {
        try
        {
            // 两个参数都给 SIZE_T 的最大值、Flags=0：MSDN 文档化的 flush 用法
            // （"To flush the cache, specify (SIZE_T)-1"），Flags=0 = 保留当前限制设置。
            var max = MemoryNativeMethods.SizeTMax;
            if (MemoryNativeMethods.SetSystemFileCacheSize(max, max, 0))
            {
                return 0;
            }

            // 失败按 Win32 码走：特权被并发关掉时这里是 ERROR_PRIVILEGE_NOT_HELD (1314)，
            // 会落到 MemoryStepClassifier 的 PermissionDenied，而不是笼统的"失败"。
            return MemoryNativeMethods.HResultFromWin32(Marshal.GetLastWin32Error());
        }
        catch (EntryPointNotFoundException)
        {
            return unchecked((int)0xC000007F);
        }
        catch (DllNotFoundException)
        {
            return unchecked((int)0xC0000135);
        }
    }

    public int FlushModifiedList()
    {
        try
        {
            var command = MemoryNativeMethods.MemoryFlushModifiedList; // 3
            return MemoryNativeMethods.NtSetSystemInformation(
                MemoryNativeMethods.SystemMemoryListInformation,
                ref command,
                sizeof(int));
        }
        catch (EntryPointNotFoundException)
        {
            return unchecked((int)0xC000007F);
        }
        catch (DllNotFoundException)
        {
            return unchecked((int)0xC0000135);
        }
    }

    /// <summary>
    /// 清空**所有**进程的工作集（M8）。命令值 2 = <c>MemoryEmptyWorkingSets</c>。
    ///
    /// <para>
    /// 与 <see cref="FlushModifiedList"/>（cmd=3）的关键差别：<b>它不是内核里的免特权例外</b>。
    /// 依据是同一段反编译（Windows 11 23H2 <c>MmIssueMemoryListCommand</c>）：
    /// <c>v3 == 3 || SeSinglePrivilegeCheck(SeProfileSingleProcessPrivilege, a3)</c>——
    /// 只有值 3 短路特权检查，值为 2 的命令必须由调用方持有 <c>SeProfileSingleProcessPrivilege</c>。
    /// </para>
    /// </summary>
    public int EmptyAllWorkingSets()
    {
        try
        {
            var command = MemoryNativeMethods.MemoryEmptyWorkingSets; // 2
            return MemoryNativeMethods.NtSetSystemInformation(
                MemoryNativeMethods.SystemMemoryListInformation,
                ref command,
                sizeof(int));
        }
        catch (EntryPointNotFoundException)
        {
            return unchecked((int)0xC000007F); // STATUS_PROCEDURE_NOT_FOUND
        }
        catch (DllNotFoundException)
        {
            return unchecked((int)0xC0000135); // STATUS_DLL_NOT_FOUND
        }
    }

    /// <summary>
    /// 注册表缓存（M8）：<c>NtSetSystemInformation(155, NULL, 0)</c>。
    ///
    /// <para>
    /// 输入缓冲区**真的**是空的（长度 0）：System Informer 的 "Empty registry cache"
    /// 与 Mem Reduct 的注册表缓存清理都是这个形状；本类为此单独声明了一个 <c>IntPtr</c> 重载
    /// （<see cref="MemoryNativeMethods.NtSetSystemInformationEmpty"/>）。
    /// </para>
    /// </summary>
    public int PurgeRegistryCache()
    {
        try
        {
            return MemoryNativeMethods.NtSetSystemInformationEmpty(
                MemoryNativeMethods.SystemRegistryReconciliationInformation,
                IntPtr.Zero,
                0);
        }
        catch (EntryPointNotFoundException)
        {
            return unchecked((int)0xC000007F);
        }
        catch (DllNotFoundException)
        {
            return unchecked((int)0xC0000135);
        }
    }
}

/// <summary>
/// <see cref="IMemoryStepApi"/> 的真实实现：在真实动作前把特权开起来、动作后还原。
///
/// <para>
/// <b>成对的特权</b>：需要特权的方法都是 <c>Acquire → try { 动作 } finally { Release }</c> 的形状，
/// 且 <c>Release</c> 写在 <c>finally</c> 里——动作抛异常（P/Invoke 找不到入口、DLL 缺失）
/// 时特权照样被还原。Acquire 失败直接返回失败码，调用方据此分类为
/// <see cref="MemoryStepState.PermissionDenied"/>，不重试、不弹窗。
/// </para>
///
/// <para>
/// <b>哪个方法要不要特权，以内核为准，不以"看起来危险"为准</b>：
/// <see cref="CombinePhysicalMemory"/>（类 130）、<see cref="EmptyAllWorkingSets"/>（命令 2）、
/// <see cref="PurgeRegistryCache"/>（类 155）与 standby（命令 4/5）确实需要
/// <c>SeProfileSingleProcessPrivilege</c>；<see cref="SetSystemFileCache"/> 需要
/// <c>SeIncreaseQuotaPrivilege</c>；而 <see cref="FlushModifiedList"/>（命令 3）<b>不需要</b>——
/// 见该方法的证据注释（这是唯一一个有反编译证据的例外，其余都按"照常检查"处理）。
/// </para>
/// </summary>
internal sealed class WindowsMemoryStepApi : IMemoryStepApi
{
    /// <summary>无状态（特权句柄每次成对创建/释放），可共享。</summary>
    public static readonly WindowsMemoryStepApi Default = new();

    private readonly IPrivilegeApi? _privileges;
    private readonly IMemoryStepActions _actions;

    /// <param name="privileges">特权替身（测试注入用）。null = 真实令牌。</param>
    /// <param name="actions">动作替身（测试注入用）。null = 真实 P/Invoke。</param>
    public WindowsMemoryStepApi(IPrivilegeApi? privileges = null, IMemoryStepActions? actions = null)
    {
        _privileges = privileges;
        _actions = actions ?? NativeMemoryStepActions.Default;
    }

    public int CombinePhysicalMemory()
    {
        var guard = PrivilegeGuard.Acquire(MemoryNativeMethods.SeProfileSingleProcessPrivilege, _privileges);
        try
        {
            if (!guard.Ok)
            {
                // 拿不到特权就不去撞内核：返回的码与"内核自己拒绝"是同一个 0xC0000061。
                return guard.Status;
            }

            return _actions.CombinePhysicalMemory();
        }
        finally
        {
            guard.Dispose();
        }
    }

    public int SetSystemFileCache()
    {
        var guard = PrivilegeGuard.Acquire(MemoryNativeMethods.SeIncreaseQuotaPrivilege, _privileges);
        try
        {
            if (!guard.Ok)
            {
                return guard.Status;
            }

            return _actions.SetSystemFileCache();
        }
        finally
        {
            guard.Dispose();
        }
    }

    /// <summary>
    /// 脏页刷写：<b>刻意不包特权</b>（2026-11 修复 B1）。
    ///
    /// <para>
    /// 内核 <c>MmIssueMemoryListCommand</c> 对命令值 3 短路、不做特权检查：
    /// </para>
    /// <code>
    /// if ( a2 &lt; 4 )  return 3221225476LL;                                   // STATUS_INFO_LENGTH_MISMATCH
    /// v3 = *a1;
    /// if ( *a1 &gt; 5 ) return 3221225485LL;                                   // STATUS_INVALID_PARAMETER
    /// if ( v3 == 3 || SeSinglePrivilegeCheck(SeProfileSingleProcessPrivilege, a3) )
    ///     return MmPerformMemoryListCommand(v3);
    /// return 3221225569LL;                                                // STATUS_PRIVILEGE_NOT_HELD
    /// </code>
    /// <para>
    /// 证据：Windows 11 23H2 <c>ntoskrnl</c> 反编译 <c>MmIssueMemoryListCommand.c</c>
    /// （M2 评审报告 §七 保留的原件）。只有命令值 4/5 才要求
    /// <c>SeProfileSingleProcessPrivilege</c>；cmd 3 是内核里的硬编码例外。
    /// </para>
    /// <para>
    /// 所以这里以前那层 <c>Acquire</c> 不是加固，而是把一个本来免特权就能成功的动作
    /// <b>焊死在"关"</b>：普通权限下 <c>guard.Ok</c> 为 false → 一步内核调用都不会发生 →
    /// 结果却被分类成 <c>permission-denied</c>，与内核事实正好相反。
    /// <b>请勿"顺手补回"这层特权包裹。</b>
    /// </para>
    /// </summary>
    public int FlushModifiedList() => _actions.FlushModifiedList();

    /// <summary>
    /// 全局清空工作集（M8）：<c>cmd=2</c> + <c>SeProfileSingleProcessPrivilege</c>。
    ///
    /// <para>
    /// 与 standby（cmd=4/5）走的是同一条特权：内核 <c>MmIssueMemoryListCommand</c> 只对
    /// <b>值 3</b> 短路特权检查，值 2 照常检查。拿不到特权就不去撞内核，
    /// 直接返回那个 <c>0xC0000061</c>——调用方分类为 <see cref="MemoryStepState.PermissionDenied"/>，
    /// **不假装成功**。
    /// </para>
    /// </summary>
    public int EmptyAllWorkingSets()
    {
        var guard = PrivilegeGuard.Acquire(MemoryNativeMethods.SeProfileSingleProcessPrivilege, _privileges);
        try
        {
            return guard.Ok ? _actions.EmptyAllWorkingSets() : guard.Status;
        }
        finally
        {
            guard.Dispose();
        }
    }

    /// <summary>
    /// 注册表缓存（M8）：按 <c>SeProfileSingleProcessPrivilege</c> 成对启停特权。
    ///
    /// <para>
    /// <b>为什么给它也包特权</b>：上游三个长期使用者（System Informer / Mem Reduct / Pavise）都是
    /// 先启用这条特权再调它；而"内核这一分支到底检查不检查特权"没有反编译证据。
    /// 两害相权：多包一层，最坏情况是非管理员下少做一步；不包，最坏情况是拿不到权限时
    /// 反复被内核拒绝并把它记成 <c>Success</c>——后者才是本模块明令禁止的"假装成功"。
    /// 依据与不确定性完整记录在
    /// <see cref="MemoryNativeMethods.SystemRegistryReconciliationInformation"/>。
    /// </para>
    /// </summary>
    public int PurgeRegistryCache()
    {
        var guard = PrivilegeGuard.Acquire(MemoryNativeMethods.SeProfileSingleProcessPrivilege, _privileges);
        try
        {
            return guard.Ok ? _actions.PurgeRegistryCache() : guard.Status;
        }
        finally
        {
            guard.Dispose();
        }
    }
}

/// <summary>
/// <see cref="IMemoryStepNative"/> 的**默认**实现：把系统级动作派给
/// <see cref="IMemoryStepApi"/>。
///
/// <para>
/// <b>standby 不在这里</b>：它由 <see cref="MemoryCleaner.Clean"/> 直接经
/// <see cref="IStandbyPurger"/> 执行，好让"命令值 5 只写死在
/// <see cref="NtSetSystemInformationPurger"/> 里"这条单一出口继续成立，也让
/// <c>Clean(purger: …)</c> 这个既有参数在注入步骤执行器时依然生效。
/// 本类对 standby 步返回 <c>STATUS_INVALID_DEVICE_REQUEST</c>（"不归我管"），与
/// <see cref="MemoryCleanStep.ManagedHeap"/> 一致。
/// </para>
///
/// <para>
/// <b>两个 M8（2026-11）动作只能被手动激进档触发，这里不做任何档位判断</b>：
/// <see cref="MemoryCleanStep.WorkingSets"/>（全局 <c>cmd=2</c>）与
/// <see cref="MemoryCleanStep.RegistryCache"/>（类 155）都实打实地影响整机，
/// 而"要不要这么做"由**计划**与**调用点**决定——
/// <see cref="MemoryCleanPipeline.OrderedSteps"/> 根本不含注册表缓存步，
/// <see cref="MemoryCleaner"/> 也只在手动激进档且作用域未被 <c>--only-pid</c> 收窄时才调工作集那一条。
/// 在这里再判一次档位只会造出第二个真相来源。
/// </para>
/// </summary>
internal sealed class WindowsMemoryStepNative : IMemoryStepNative
{
    private readonly IMemoryStepApi _api;

    public WindowsMemoryStepNative(IMemoryStepApi? api = null) => _api = api ?? WindowsMemoryStepApi.Default;

    public int Execute(MemoryCleanStep step) => step switch
    {
        MemoryCleanStep.CombinePages => _api.CombinePhysicalMemory(),
        // M8：**全局**清空所有进程的工作集。调用者须先确认"这是手动激进档、且作用域没被收窄"。
        MemoryCleanStep.WorkingSets => _api.EmptyAllWorkingSets(),
        MemoryCleanStep.FileCache => _api.SetSystemFileCache(),
        // M8：注册表缓存。它只出现在激进档的计划里（保守档计划不含此步）。
        MemoryCleanStep.RegistryCache => _api.PurgeRegistryCache(),
        MemoryCleanStep.ModifiedPages => _api.FlushModifiedList(),
        _ => MemoryNativeMethods.StatusInvalidDeviceRequest,
    };
}
