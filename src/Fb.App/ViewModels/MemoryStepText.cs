using Fb.Core;

namespace Fb.App.ViewModels;

/// <summary>
/// 流水线步骤的展示文案（2026-11 / M3 修复 I4）。
///
/// <para>
/// 只在内存面板用，所以留在 <c>ViewModels</c> 而不进 <c>Fb.App.Engine.UiText</c>
/// （那是"给用户看的 token"的总出口，改它超出本次修复的写域）。措辞纪律与 UiText 一致：
/// 只说这一步的结局，不说「系统更快」「已优化内存」，不承诺没做到的事。
/// </para>
/// </summary>
internal static class MemoryStepText
{
    /// <summary>步骤名（键是 <see cref="MemoryStepResult.Step"/>，即枚举名字符串）。</summary>
    public static string Name(string stepName) => stepName switch
    {
        nameof(MemoryCleanStep.CombinePages) => "合并物理页",
        nameof(MemoryCleanStep.WorkingSets) => "清理各进程工作集",
        nameof(MemoryCleanStep.FileCache) => "回收系统文件缓存",
        nameof(MemoryCleanStep.RegistryCache) => "清理注册表缓存",
        nameof(MemoryCleanStep.ModifiedPages) => "脏页写回磁盘",
        nameof(MemoryCleanStep.StandbyLists) => "清理待命列表（standby）",
        nameof(MemoryCleanStep.ManagedHeap) => "回收本程序内存",
        _ => stepName,
    };

    /// <summary>这一步的结局（中文短语；与 <see cref="MemoryStepResult.StateToken"/> 一一对应）。</summary>
    public static string State(MemoryStepState state) => state switch
    {
        MemoryStepState.Succeeded => "已完成",
        MemoryStepState.Unsupported => "本机不支持",
        MemoryStepState.PermissionDenied => "权限不足",
        MemoryStepState.Failed => "失败",
        MemoryStepState.Skipped => "本次未执行",
        _ => "已取消",
    };

    /// <summary>一行说明，例如 <c>回收系统文件缓存：权限不足</c>。</summary>
    public static string Describe(MemoryStepResult step) => Name(step.Step) + "：" + State(step.State);
}
