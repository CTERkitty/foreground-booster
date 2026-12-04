using System.Runtime.InteropServices;

namespace Fb.Core;

/// <summary>
/// 启用/还原一个令牌特权的底层抽象。存在的唯一理由是**可测**：
/// "特权不足时每一步都要如实返回 PermissionDenied、而且启用过就一定要还原"
/// 这条要求必须能在不碰真实令牌的前提下被断言，否则它只是一句注释。
/// </summary>
internal interface IPrivilegeApi
{
    /// <summary>尝试启用 <paramref name="privilege"/>（LUID 低 32 位）。返回 0 = 已启用。</summary>
    int Enable(uint privilege, out object? state);

    /// <summary>还原并释放 <see cref="Enable"/> 交出的状态。<b>必须幂等且绝不抛</b>。</summary>
    void Release(object? state);
}

/// <summary>
/// 一次"启用特权"的成对句柄：<see cref="Acquire"/> 之后**无论成败**都要 <see cref="Dispose"/>。
///
/// <para>
/// <b>为什么成对是硬要求</b>：这些特权（SeProfileSingleProcess / SeIncreaseQuota）在
/// 进程退出前都不会自己消失。若启用后没还原，本进程余生都带着一个本不该常开的特权——
/// 而内存清理是**偶发**动作，没有理由让特权常驻。
/// </para>
///
/// <para>
/// 失败时 <see cref="Status"/> 是 NTSTATUS / HRESULT 原样值，<see cref="Ok"/> 为 false，
/// 调用方据此返回 <c>PermissionDenied</c> 分类；<b>不抛异常、不弹窗</b>。
/// </para>
/// </summary>
internal sealed class PrivilegeGuard : IDisposable
{
    private readonly IPrivilegeApi _api;
    private readonly object? _state;
    private bool _released;

    private PrivilegeGuard(IPrivilegeApi api, object? state, int status)
    {
        _api = api;
        _state = state;
        Status = status;
    }

    /// <summary>0 = 特权已启用；否则是失败码。</summary>
    public int Status { get; }

    public bool Ok => Status == 0;

    /// <summary>
    /// 取得特权。<paramref name="api"/> 为 null 时走真实的 Win32 实现。
    /// 底层抛出的任何异常都被压成 <see cref="MemoryNativeMethods.StatusInvalidDeviceRequest"/>
    /// ——本方法的调用方要的是"能不能用"，不是一个异常。
    /// </summary>
    public static PrivilegeGuard Acquire(uint privilege, IPrivilegeApi? api = null)
    {
        var effective = api ?? WindowsPrivilegeApi.Default;
        object? state = null;
        int status;

        try
        {
            status = effective.Enable(privilege, out state);
        }
        catch (Exception)
        {
            status = MemoryNativeMethods.StatusInvalidDeviceRequest;
            state = null;
        }

        return new PrivilegeGuard(effective, state, status);
    }

    /// <summary>幂等。未真正启用过（或已释放过）时什么都不做。</summary>
    public void Dispose()
    {
        if (_released)
        {
            return;
        }

        _released = true;

        if (_state is null)
        {
            return;
        }

        try
        {
            _api.Release(_state);
        }
        catch (Exception)
        {
            // 释放路径绝不抛：调用方此时通常正在返回一个已经定好的结果。
        }
    }
}

/// <summary>
/// 进程级特权的引用计数（2026-11 修复 I1）。
///
/// <para>
/// 令牌属性是**进程级**的，而清理确实存在两条能真并发的流：UI 手动「立即清理」不经冷却期，
/// 自动轮的单飞只串行自动轮之间。若每次 Acquire 都记"当前属性"、每次 Release 都原样设回，
/// 两条流会互相把对方的特权关掉（误报 <c>permission-denied</c>、动作静默不执行），
/// 或者反过来把"启用"残留到进程退出。
/// </para>
///
/// <para>
/// 计数归零才还原，"复用别人的特权"与"还原别人正在用的特权"这两件事就都不会发生——
/// <b>但这只解决了问题的一半</b>：计数本身挡不住"基准记错"（见下面 N1 那段）。
/// 基准属性取<b>第一个持有者</b>启用之前的值，
/// 所以"本来禁用的恢复禁用、本来启用的恢复启用"这条语义一个字都没变。
/// </para>
///
/// <para>
/// <b>基准误记的窗口已经闭合</b>（2026-11 修复 N1）：「读令牌当前属性 → 改令牌 → 登记基准」
/// 这三步必须是一个原子动作。否则：A 已经把令牌改成 enabled、但还没登记基准就被调度出去；
/// B 这时读到的"当前属性"已经是 enabled，却因为先抢到登记而把 enabled 记成<b>基准</b>——
/// 于是计数归零时还原成一个仍然启用的属性，<b>特权残留到进程退出，而且不触发
/// <see cref="WindowsPrivilegeApi"/> 的还原失败告警、没有任何痕迹</b>。
/// 光有"只有第一个持有者才记基准"这条规则挡不住它，因为"谁是第一个持有者"是由<b>登记顺序</b>
/// 决定的，而基准的可信度取决于<b>读令牌属性的顺序</b>——两者必须由同一把锁绑在一起。
/// 因此这三步一律经 <c>InCriticalSection</c> 执行；反方向的
/// 「计数归零 → 还原令牌」与后续 Enter 之间是同一个窗口的另一面，同样在临界区内。
/// </para>
///
/// <para>
/// 纯逻辑、不碰令牌，所以它能被直接断言（<c>MemoryCleanPrivilegeTests</c>）——
/// 否则"并发下不互相关特权"又只是一句注释。
/// </para>
/// </summary>
internal sealed class PrivilegeRefCount
{
    private readonly object _gate = new();
    private readonly Dictionary<uint, Holder> _holders = new();

    /// <summary>
    /// 在<b>与本计数表同一把锁</b>内执行 <paramref name="critical"/>（2026-11 修复 N1）。
    ///
    /// <para>
    /// 存在的理由只有一个：「读令牌当前属性 → 改令牌 → 登记基准」这三步必须是一个原子动作，
    /// 否则会出现基准误记——把"别人改出来的 enabled"当成"本来就启用"记下来，归零时还原成
    /// 仍然启用，特权残留到进程退出且不留痕迹（完整交错见类型注释）。
    /// </para>
    ///
    /// <para>
    /// 锁与 <see cref="Enter"/> / <see cref="Exit"/> 是同一把（<c>Monitor</c> 可重入），所以
    /// 临界区内可以直接调用它们——生产路径正是这么用的。锁只覆盖这一小段「改令牌 + 记账」：
    /// 采样、等待与逐进程修剪<b>都不</b>在锁内，"整轮清理一把大锁"的老问题不会回来。
    /// </para>
    ///
    /// <para>
    /// <b>临界区内只允许做微秒级的操作</b>（<c>AdjustTokenPrivileges</c> 改的是进程令牌的几个位，
    /// 属这一类）：不要写日志、不要等待、不要调用任何可能长时间阻塞的东西——它会把并发的
    /// 那条清理流一起挡住，而日志与告警都是有意的"锁外动作"。
    /// </para>
    /// </summary>
    public void InCriticalSection(Action critical)
    {
        ArgumentNullException.ThrowIfNull(critical);

        lock (_gate)
        {
            critical();
        }
    }

    /// <summary>
    /// 同上，只是临界区带返回值（生产路径用它把 <c>AdjustTokenPrivileges</c> 的结局带出来）。
    /// </summary>
    public T InCriticalSection<T>(Func<T> critical)
    {
        ArgumentNullException.ThrowIfNull(critical);

        lock (_gate)
        {
            return critical();
        }
    }

    /// <summary>
    /// 登记一次**成功**的启用。返回 true 表示当前没有别的持有者，<paramref name="baseline"/> /
    /// <paramref name="hasBaseline"/> 就是这次启用之前的令牌属性（应记为基准）；返回 false 表示
    /// 已经有持有者，基准由它记着，本次不覆盖。
    /// </summary>
    public bool Enter(uint privilege, bool hasPrevious, uint previousAttributes, out uint baseline, out bool hasBaseline)
    {
        lock (_gate)
        {
            if (_holders.TryGetValue(privilege, out var holder))
            {
                holder.Count++;
                baseline = holder.Baseline;
                hasBaseline = holder.HasBaseline;
                return false;
            }

            _holders[privilege] = new Holder { Count = 1, HasBaseline = hasPrevious, Baseline = previousAttributes };
            baseline = previousAttributes;
            hasBaseline = hasPrevious;
            return true;
        }
    }

    /// <summary>
    /// 注销一次启用。返回 true = 计数已归零、调用方应把令牌还原到 <paramref name="baseline"/>
    /// （第一个持有者记下的属性）；返回 false = 还有别的持有者，这次<b>不做任何令牌操作</b>。
    /// </summary>
    public bool Exit(uint privilege, out uint baseline, out bool hasBaseline)
    {
        lock (_gate)
        {
            if (!_holders.TryGetValue(privilege, out var holder))
            {
                // 没有记录（从未成功启用，或已经被还原过）：不还原，也绝不猜一个属性值去写令牌。
                baseline = 0;
                hasBaseline = false;
                return false;
            }

            holder.Count--;
            if (holder.Count > 0)
            {
                baseline = holder.Baseline;
                hasBaseline = holder.HasBaseline;
                return false;
            }

            _holders.Remove(privilege);
            baseline = holder.Baseline;
            hasBaseline = holder.HasBaseline;
            return true;
        }
    }

    /// <summary>当前持有者数（0 = 本模块当前没在这条特权上留开着的东西）。诊断与测试用。</summary>
    public int CountOf(uint privilege)
    {
        lock (_gate)
        {
            return _holders.TryGetValue(privilege, out var holder) ? holder.Count : 0;
        }
    }

    private sealed class Holder
    {
        public int Count { get; set; }

        public bool HasBaseline { get; set; }

        public uint Baseline { get; set; }
    }
}

/// <summary>
/// 真实的特权启用/还原实现，走**文档化**的 <c>AdjustTokenPrivileges</c>（advapi32）。
///
/// <para>
/// <b>为什么不用 <c>RtlAcquirePrivilege</c>（ntdll 未文档化）</b>：
/// </para>
/// <list type="number">
///   <item>它是未导出文档的内部函数：<c>Flags</c> 的取值、<c>ReturnedState</c> 的结构、
///   失败时的状态码都没有公开定义，"能不能成功"要靠逆向结论来赌。本任务的每一步
///   都依赖它成功，不适合押在未公开行为上。</item>
///   <item><c>AdjustTokenPrivileges</c> 给出了一个 <b>可精确检测</b>的"特权不在令牌里"信号：
///   函数返回 TRUE 但 <c>GetLastError() == ERROR_NOT_ALL_ASSIGNED (1300)</c>。
///   用它就能把"非管理员常见路径"与"真的出错了"分开——这正是 ⑤ 要求如实分类的前提。</item>
///   <item>两者都需要管理员令牌：普通用户令牌里这两个特权**根本不存在**，
///   RtlAcquirePrivilege 会返回 <c>STATUS_PRIVILEGE_NOT_HELD</c>，我们把它统一映射成同一个码
///   （<see cref="MemoryNativeMethods.StatusPrivilegeNotHeld"/>），下游分类与既有
///   <c>NtSetSystemInformationPurger</c> 的 <c>not-admin</c> 口径完全一致。</item>
/// </list>
///
/// <para>
/// <b>与 RtlAcquirePrivilege 的真实差异</b>：本实现按**令牌**（进程级）启用，RtlAcquirePrivilege
/// 是按**线程**。这个差异在并发清理流下必须被处理，不能靠"清理本来就被串行化"糊过去
/// （2026-11 修复 I1）：
/// </para>
/// <list type="bullet">
///   <item>冷却期（<see cref="MemoryCleanScheduler.CooldownMinutes"/>）只约束
///   <c>MemoryCleanScheduler</c> 的**自动**路径；手动路径（<c>EngineHost.CleanNow</c>，UI 的
///   「立即清理」）**不经** scheduler。</item>
///   <item>自动轮的单飞标记只串行"自动轮之间"，不挡手动轮。</item>
///   <item>于是手动轮与自动轮<b>可以真并发</b>，而两条流改的是同一个进程令牌：若每次 Acquire 都记
///   "当前属性"、每次 Release 都把它设回去，两流会互相把对方的特权关掉（后续步骤误报
///   <c>permission-denied</c> 且动作静默不执行），或反过来把"启用"残留到进程退出。</item>
/// </list>
/// <para>
/// 解决办法是引用计数（<see cref="PrivilegeRefCount"/>）：同一次启用只在**最后一个持有者**释放时
/// 才把令牌还原回第一个持有者记下的基准属性。选它而不是"整轮清理一把大锁"，是因为需要互斥的
/// 只有"改令牌属性"这个窗口——用大锁把采样（1 秒）、等待（500/400ms）与逐进程修剪整段串起来，
/// 只会让手动清理白等几十秒，换不来任何额外正确性。
/// </para>
///
/// <para>
/// <b>光有计数还差半步</b>（2026-11 修复 N1）：互斥必须覆盖「读令牌属性 → 改令牌 → 登记基准」
/// 整条链，否则并发的另一条流会把"别人改出来的 enabled"读成"本来就启用"并记成基准，归零时
/// 还原成一个仍然启用的属性、<b>特权残留到进程退出且不留痕迹</b>。因此改令牌的两对操作——
/// 「启用 + 登记基准」与「计数归零 + 还原」——都在 <c>PrivilegeRefCount.InCriticalSection</c>
/// 内完成：被锁住的仍然只有令牌那一个窗口。
/// </para>
/// </summary>
internal sealed class WindowsPrivilegeApi : IPrivilegeApi
{
    /// <summary>无状态，可共享。</summary>
    public static readonly WindowsPrivilegeApi Default = new();

    /// <summary>
    /// 进程级引用计数表（static：令牌是进程级的，计数也就必须是进程级的，
    /// 与"是否恰好用了 <see cref="Default"/> 单例"无关）。
    /// </summary>
    private static readonly PrivilegeRefCount RefCounts = new();

    /// <summary>启用时用的属性值：<c>SE_PRIVILEGE_ENABLED</c>。</summary>
    private const uint SePrivilegeEnabled = 0x00000002;

    private const uint TokenAdjustPrivileges = 0x0020;
    private const uint TokenQuery = 0x0008;

    public int Enable(uint privilege, out object? state)
    {
        state = null;

        if (PrivilegeName(privilege) is not { } name)
        {
            // 我们不认识的 LUID 索引：如实说"不支持"，而不是去猜字符串（猜错会静默失败）。
            return MemoryNativeMethods.StatusInvalidInfoClass;
        }

        if (!OpenProcessToken(GetCurrentProcess(), TokenAdjustPrivileges | TokenQuery, out var token))
        {
            return MemoryNativeMethods.HResultFromWin32(Marshal.GetLastWin32Error());
        }

        var handedOver = false;
        try
        {
            if (!LookupPrivilegeValueW(null, name, out var luid))
            {
                return MemoryNativeMethods.HResultFromWin32(Marshal.GetLastWin32Error());
            }

            var size = Marshal.SizeOf<TOKEN_PRIVILEGES>();
            var enable = new TOKEN_PRIVILEGES
            {
                PrivilegeCount = 1,
                Privileges = new LUID_AND_ATTRIBUTES { Luid = luid, Attributes = SePrivilegeEnabled },
            };

            // 【N1】「读 previous → 改令牌 → 登记基准」作为**一个临界区**执行（见 AdjustAndRegister）。
            // 这三步被并发切开时，后到的那条流会读到"别人已经改过的令牌"、并把 enabled 记成基准，
            // 归零时还原成一个仍然启用的属性 → 特权残留到进程退出，且不留任何痕迹。
            // 把 AdjustTokenPrivileges 放进锁内是可接受的：它只改进程令牌的几个位（微秒级），
            // 而需要互斥的本来就只有这一个窗口——不是整轮清理（见类型注释）。
            var status = RefCounts.InCriticalSection(() => AdjustAndRegister(token, luid, ref enable, size));
            if (status != 0)
            {
                return status;
            }

            // 拿到状态，交给 PrivilegeGuard 在 Dispose 时注销引用计数、必要时还原。
            state = new TokenState(token, luid);
            handedOver = true;
            return 0;
        }
        finally
        {
            if (!handedOver)
            {
                CloseHandle(token);
            }
        }
    }

    /// <summary>
    /// 「读令牌当前属性 → 改令牌 → 登记基准」这一整段（2026-11 修复 N1 的主体）。
    ///
    /// <para>
    /// <b>只允许经 <c>PrivilegeRefCount.InCriticalSection</c> 调用</b>：只有这样，它才与
    /// 引用计数共用同一把锁，"谁是第一个持有者"与"基准读到的是启用前的属性"这两件事才同时成立。
    /// </para>
    /// </summary>
    private static int AdjustAndRegister(IntPtr token, LUID luid, ref TOKEN_PRIVILEGES enable, int size)
    {
        var previous = default(TOKEN_PRIVILEGES);
        if (!AdjustTokenPrivileges(token, false, ref enable, size, ref previous, out var returned))
        {
            return MemoryNativeMethods.HResultFromWin32(Marshal.GetLastWin32Error());
        }

        var error = Marshal.GetLastWin32Error();
        if (error == MemoryNativeMethods.ErrorNotAllAssigned)
        {
            // 令牌里没有这个特权。**这不是异常**：非管理员下的预期路径。
            return MemoryNativeMethods.StatusPrivilegeNotHeld;
        }

        if (error != 0)
        {
            return MemoryNativeMethods.HResultFromWin32(error);
        }

        // 登记引用计数：基准属性只在"第一个持有者"时记下，由最后一个持有者还原。
        // 并发的那条清理流还指望这个特权开着，所以这里不能"每次启用都记一遍当前属性"。
        // 键用**实际 LUID 的低 32 位**（而不是入参常量）：Release 那边拿到的也是 LUID，
        // 两边必须是同一个键，否则计数会错乱、还原会被跳过。
        RefCounts.Enter(
            luid.LowPart,
            hasPrevious: returned > 0 && previous.PrivilegeCount > 0,
            previousAttributes: previous.Privileges.Attributes,
            baseline: out _,
            hasBaseline: out _);

        return 0;
    }

    public void Release(object? state)
    {
        if (state is not TokenState tokenState)
        {
            return;
        }

        try
        {
            RestoreFailure? failure = null;

            // 【N1】「计数归零 → 还原令牌」与 Enable 那边的「改令牌 → 登记基准」是同一条竞态的两面：
            // 还原若落在临界区外，下一条流就可能在"本条流已归零、但令牌还没还原"的空档里读到
            // enabled 并把它记成基准——残留照样发生。所以两对操作都用同一临界区。
            RefCounts.InCriticalSection(() =>
            {
                // 只有最后一个持有者才真动令牌：中途退出时把"别人正在用"的特权关掉，
                // 就是 I1 那条误报 permission-denied 的成因。
                if (RefCounts.Exit(tokenState.Privilege.LowPart, out var baseline, out var hasBaseline))
                {
                    // 基准来自"第一个持有者启用之前"的属性：之前就启用的仍然启用，之前禁用的恢复禁用；
                    // 拿不到基准时才退化为"禁用"。
                    failure = Restore(tokenState.Token, tokenState.Privilege, hasBaseline ? baseline : 0u);
                }
            });

            // 痕迹（I2 的 Warn）记在**临界区之外**：临界区内只做"改令牌 + 记账"这类微秒级操作，
            // 日志落盘不属于它——它会把并发的另一条清理流一起挡在锁外。
            if (failure is { } failed)
            {
                ReportRestoreFailure(tokenState.Privilege, failed.Win32Error, failed.Why);
            }
        }
        catch (Exception)
        {
            // 释放路径绝不抛。
        }
        finally
        {
            try
            {
                CloseHandle(tokenState.Token);
            }
            catch (Exception)
            {
                // 句柄关不掉也没法做什么；不抛。
            }
        }
    }

    /// <summary>
    /// 一次还原的负面结局：win32 码 + 原因。<c>null</c>（即"没有这个值"）表示干净还原、无需留痕。
    /// 它只描述"发生了什么"，真正的痕迹（Warn）由调用方在<b>临界区之外</b>记下。
    /// </summary>
    private readonly record struct RestoreFailure(int Win32Error, string Why);

    /// <summary>
    /// 把令牌属性设回 <paramref name="attributes"/>，返回"没干净还原"的结局（<c>null</c> = 干净）。
    ///
    /// <para>
    /// <b>还原结果不再被静默忽略</b>（2026-11 修复 I2）：还原失败意味着特权可能在进程余生里保持启用，
    /// 而那必须留下痕迹——所以这里检查 <c>AdjustTokenPrivileges</c> 的返回值与 <c>GetLastError</c>。
    /// </para>
    ///
    /// <para>
    /// 它由 <see cref="Release"/> 在<b>临界区之内</b>调用（N1：还原令牌与后续 Enter 必须互斥），
    /// 因此本方法只做"写令牌 + 判定结局"两件微秒级的事、<b>不记日志</b>：落痕交给临界区之外的
    /// <see cref="ReportRestoreFailure"/>（<see cref="Log.Warn"/> 是默认就在记的级别）。
    /// </para>
    /// </summary>
    private static RestoreFailure? Restore(IntPtr token, LUID privilege, uint attributes)
    {
        var restore = new TOKEN_PRIVILEGES
        {
            PrivilegeCount = 1,
            Privileges = new LUID_AND_ATTRIBUTES { Luid = privilege, Attributes = attributes },
        };

        bool adjusted;
        try
        {
            adjusted = AdjustTokenPrivileges(token, false, ref restore, 0, IntPtr.Zero, IntPtr.Zero);
        }
        catch (Exception ex)
        {
            return new RestoreFailure(0, "ex:" + ex.GetType().Name);
        }

        var error = Marshal.GetLastWin32Error();

        // 干净还原 = 调用成功且没有 Wins32 级告警。ERROR_NOT_ALL_ASSIGNED (1300) 也意味着
        // "这个特权没能按请求设回去"（例如令牌已被并发改动），同样要留痕。
        if (adjusted && error == 0)
        {
            return null;
        }

        return new RestoreFailure(error, adjusted ? "last-error" : "call-failed");
    }

    /// <summary>还原失败的**可观测痕迹**：一条 Warn，字段用 key=value（与项目日志口径一致）。</summary>
    private static void ReportRestoreFailure(LUID privilege, int win32Error, string why)
    {
        var name = PrivilegeName(privilege.LowPart) ?? ("luid-" + privilege.LowPart.ToString(System.Globalization.CultureInfo.InvariantCulture));

        Log.Warn("event=memclean-privilege-restore-failed privilege=" + name
                 + " win32=" + win32Error
                 + " why=" + why
                 + " impact=privilege-may-stay-enabled-until-process-exit");
    }

    /// <summary>LUID 低 32 位 → 特权名。只列本模块真正用到的两个；其余一律不猜。</summary>
    private static string? PrivilegeName(uint privilege) => privilege switch
    {
        MemoryNativeMethods.SeIncreaseQuotaPrivilege => "SeIncreaseQuotaPrivilege",
        MemoryNativeMethods.SeProfileSingleProcessPrivilege => "SeProfileSingleProcessPrivilege",
        _ => null,
    };

    private sealed record TokenState(IntPtr Token, LUID Privilege);

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LUID_AND_ATTRIBUTES
    {
        public LUID Luid;
        public uint Attributes;
    }

    /// <summary>TOKEN_PRIVILEGES（winnt.h）。把单元素数组内联展开，避免 <c>ByValArray</c> 的编组歧义。</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct TOKEN_PRIVILEGES
    {
        public uint PrivilegeCount;
        public LUID_AND_ATTRIBUTES Privileges;
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool LookupPrivilegeValueW(string? systemName, string name, out LUID luid);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        int bufferLength,
        ref TOKEN_PRIVILEGES previousState,
        out int returnLength);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AdjustTokenPrivileges(
        IntPtr tokenHandle,
        [MarshalAs(UnmanagedType.Bool)] bool disableAllPrivileges,
        ref TOKEN_PRIVILEGES newState,
        int bufferLength,
        IntPtr previousState,
        IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
}
