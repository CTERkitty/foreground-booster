namespace Fb.Core;

/// <summary>
/// PLAN §9.2 动作 B 的实现：<c>NtSetSystemInformation(SystemMemoryListInformation, command)</c>。
/// 本类**只做两件事**，命令值写死在各自的方法里：
/// <list type="bullet">
///   <item><see cref="PurgeLowPriorityStandby"/> → <c>cmd=5</c>（只清**低优先级** standby）——保守档，
///   **自动路径恒用这一档**。</item>
///   <item><see cref="PurgeAllStandby"/> → <c>cmd=4</c>（清**全部** standby）——激进档，
///   **只有手动路径能调**。</item>
/// </list>
///
/// <para>
/// <b>命令值语义（2026-11 / M1 修正）</b>：<c>SYSTEM_MEMORY_LIST_COMMAND</c> 的权威取值表是
/// <c>0</c> 捕获访问位 / <c>1</c> 捕获并重置访问位 / <c>2</c> 清空工作集 /
/// <c>3</c> 刷写修改页（<b>不是</b>"清空全部"）/ <c>4</c> 清空**全部** standby /
/// <c>5</c> 只清**低优先级** standby。本类此前把低优先级写成 <c>4</c>——那实际执行的是
/// 它自己在下面第 4 条里声明"永不实现"的动作。现在用的是 <c>5</c>，行为与设计承诺一致。
/// </para>
///
/// <para>
/// <b>两个命令值各自的适用场景（M6 追加，2026-11）</b>：
/// </para>
/// <list type="number">
///   <item><b><c>cmd=5</c>（低优先级）—— 自动路径的唯一选择。</b>
///   低优先级 standby 只包含"内核判定便宜、可以先扔"的那部分（预读页、一次性缓存），
///   清掉它的收益本来就小、代价也小。定时/阈值轮与 M5 的"游戏结束后一次"都走它：
///   这两条路径用户没在场表达意图，**清得越狠，之后重新读盘的抖动越明显**（游戏里就是卡顿）。
///   即便是这一档，默认也**不启用**（PLAN §9.2：动作 B 需管理员，默认关闭）。</item>
///   <item><b><c>cmd=4</c>（全部）—— 只给手动路径，且只因为用户明确点了按钮。</b>
///   standby list 装的是**已经被读过的文件缓存**（exe/dll/字体、被 mmap 的数据文件）。
///   清空它立刻让"可用内存"报表好看几百 MB 到几 GB，但那些页没有消失——它们变成"必须重新读盘"。
///   所以它是"数字好看"换"下次读盘更慢"，只有在用户**这一次**明确要求"看见明显下降"时才是对的。
///   自动清理调它 = 让用户在毫无察觉的情况下反复付这笔代价，这正是 M6 明令禁止的那件事。
///   它需要 <c>SeProfileSingleProcessPrivilege</c>（与 cmd=5 同一条特权，见下面的权限事实）。</item>
/// </list>
///
/// <para>
/// <b>两个档位都不会"假装成功"</b>：拿不到特权就返回内核口径的那个
/// <c>STATUS_PRIVILEGE_NOT_HELD (0xC0000061)</c>，由调用方分类为
/// <see cref="MemoryStepState.PermissionDenied"/>；非管理员下这就是**预期路径**，
/// 不抛异常、不重试、不弹窗（UI 据此提示"以管理员重启可获得更彻底的清理"）。
/// </para>
///
/// <para>
/// 权限事实：普通令牌没有 SeProfileSingleProcessPrivilege，调用必然返回
/// <c>STATUS_PRIVILEGE_NOT_HELD (0xC0000061)</c>。本类把它翻译成 <c>not-admin</c> 结果返回，
/// **不抛异常、不重试、不弹窗**。
/// </para>
///
/// <para>
/// <b>特权改用显式获取（2026-11）</b>：以前这里直接调 API，赌调用发起时令牌里该特权已经启用。
/// 现在每次调用都 <c>Acquire → try { 调用 } finally { Release }</c>，成对且异常路径不漏。
/// 拿不到特权时返回的就是那个 <c>0xC0000061</c>——与"直接调用被内核拒绝"是同一个码，
/// 所以对本类的调用方而言结果口径没有任何变化。
/// </para>
/// </summary>
public sealed class NtSetSystemInformationPurger : IStandbyPurger
{
    /// <summary>
    /// 保守档的命令值（低优先级 standby = <c>5</c>），**引用而非复制**
    /// <see cref="MemoryNativeMethods.MemoryPurgeLowPriorityStandbyList"/>。
    ///
    /// <para>
    /// 公开它是有具体理由的：2026-11 修掉的那个 bug 正是"注释宣称只清低优先级、
    /// 代码实际执行清空全部（值 4）"。现在这个常量可以被测试与验收脚本直接断言，
    /// 任何人不必读实现就能核对"行为 == 设计承诺"。
    /// </para>
    /// </summary>
    public const int LowPriorityStandbyCommand = MemoryNativeMethods.MemoryPurgeLowPriorityStandbyList;

    /// <summary>
    /// 激进档的命令值（清**全部** standby = <c>4</c>），**引用而非复制**
    /// <see cref="MemoryNativeMethods.MemoryPurgeStandbyList"/>。
    ///
    /// <para>
    /// 为什么它现在有了常量（M6）：用户明确要求手动「立即清理」要立竿见影，而这一档正是
    /// "可用内存数字大幅下降"的主要来源（竞品的手动清理也用它）。它**只能**由
    /// <see cref="PurgeAllStandby"/> 使用，而后者在项目里只有一个调用点：
    /// <see cref="MemoryCleaner.Clean"/> 里"手动激进档"的那个分支。
    /// 与 <see cref="LowPriorityStandbyCommand"/> 的区别、以及各自适用场景，
    /// 写在本类的类型注释里——那段是唯一的对照表。
    /// </para>
    /// </summary>
    public const int AllStandbyCommand = MemoryNativeMethods.MemoryPurgeStandbyList;

    private readonly IPrivilegeApi? _privileges;

    /// <summary>无状态，可共享。</summary>
    public static readonly NtSetSystemInformationPurger Default = new();

    public NtSetSystemInformationPurger()
        : this(null)
    {
    }

    /// <summary>给测试注入特权替身用（internal 是为了不把 <see cref="IPrivilegeApi"/> 暴露成公开契约）。</summary>
    internal NtSetSystemInformationPurger(IPrivilegeApi? privileges) => _privileges = privileges;

    /// <summary>
    /// 只用于输出提示：<c>Environment.IsPrivilegedProcess</c>（.NET 8）为真说明令牌是提升过的，
    /// 此时动作 B 才有机会成功。**不作为门禁**——真正的判决永远是内核返回的 NTSTATUS。
    /// </summary>
    public bool IsAvailable => Environment.IsPrivilegedProcess;

    /// <summary>保守档：只清低优先级 standby（<c>cmd=5</c>）。自动路径恒用这个。</summary>
    public StandbyPurgeResult PurgeLowPriorityStandby() =>
        Purge(LowPriorityStandbyCommand, "low-priority-standby-list");

    /// <summary>
    /// 激进档：清**全部** standby（<c>cmd=4</c>）。**只有手动路径能调**（见类型注释第 2 条）。
    /// </summary>
    public StandbyPurgeResult PurgeAllStandby() =>
        Purge(AllStandbyCommand, "all-standby-list");

    /// <summary>
    /// 两个档位共用的执行体：唯一的差别就是 <paramref name="command"/>（4 / 5）与成功后写进
    /// <see cref="StandbyPurgeResult.Detail"/> 的 <paramref name="detail"/>。
    /// <b>放在这里就没有第二条通往内核的路</b>：命令值只能来自上面两个常量。
    /// </summary>
    private StandbyPurgeResult Purge(int command, string detail)
    {
        // 输入是一个 4 字节的 SYSTEM_MEMORY_LIST_COMMAND；4 = 清全部，5 = 只清低优先级。
        var value = command;

        // 本轮的特权：Acquire 与 Release 成对，Release 在 finally 里（下面整段 try/finally 覆盖所有返回路径）。
        // 两个命令值都需要 SeProfileSingleProcessPrivilege：内核 MmIssueMemoryListCommand 对
        // 「值 >= 4 且 != 3」的那些命令一律走 SeSinglePrivilegeCheck（证据见 WindowsMemoryStepApi
        // 里那段反编译注释），cmd=4 并不比 cmd=5 宽松。
        var guard = PrivilegeGuard.Acquire(MemoryNativeMethods.SeProfileSingleProcessPrivilege, _privileges);
        try
        {
            if (!guard.Ok)
            {
                // 拿不到特权就不去撞内核：结果码与"内核拒绝"一致（0xC0000061 → not-admin）。
                return StandbyPurgeResult.Failure(
                    guard.Status,
                    "privilege:" + MemoryNativeMethods.DescribeNtStatus(guard.Status));
            }

            int status;
            try
            {
                status = MemoryNativeMethods.NtSetSystemInformation(
                    MemoryNativeMethods.SystemMemoryListInformation,
                    ref value,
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
                ? new StandbyPurgeResult(StandbyPurgeOutcome.Purged, 0, "purged", detail)
                : StandbyPurgeResult.Failure(status, detail + ":rejected");
        }
        finally
        {
            guard.Dispose();
        }
    }
}
