using System.Diagnostics;
using Fb.App.Services;
using Fb.Core.Mvvm;

namespace Fb.App.ViewModels;

/// <summary>
/// CPU 拓扑面板：只读。绝不提供"绑定核心"按钮——本版本不实现亲和性写入，
/// 摆一个点了没用的开关比不摆更糟。
/// </summary>
public sealed class CpuPanelViewModel : ObservableObject
{
    private readonly bool _lassoManaging;

    private string _topologyText;
    private string _topologyDetail;
    private string _foregroundText = "尚未取得前台进程。";
    private string _lassoText;
    private string _coreCountText;

    public CpuPanelViewModel()
    {
        var probe = CpuTopology.Probe();

        _topologyText = probe.Ok ? probe.Summary : "未知拓扑";
        _topologyDetail = probe.ShortSummary + "。" + (probe.Detail ?? string.Empty);
        _coreCountText = "逻辑处理器：" + Environment.ProcessorCount + "（Environment.ProcessorCount）";

        _lassoManaging = ExternalManagerDetector.IsProcessLassoManaging(out var evidence);
        _lassoText = _lassoManaging
            ? "核心分配已由 Process Lasso 管理（其 RestrainByAffinity 已把后台限制到 E 核），本程序不重复实现。检测依据：" + evidence
            : "未检测到 Process Lasso。本程序仍不提供核绑定写入（v1 不实现），面板只读。";
    }

    public string TopologyText
    {
        get => _topologyText;
        private set => SetProperty(ref _topologyText, value);
    }

    public string TopologyDetail
    {
        get => _topologyDetail;
        private set => SetProperty(ref _topologyDetail, value);
    }

    public string ForegroundText
    {
        get => _foregroundText;
        private set => SetProperty(ref _foregroundText, value);
    }

    public string LassoText
    {
        get => _lassoText;
        private set => SetProperty(ref _lassoText, value);
    }

    public string CoreCountText
    {
        get => _coreCountText;
        private set => SetProperty(ref _coreCountText, value);
    }

    public bool IsLassoManaging => _lassoManaging;

    /// <summary>恒为 true：本版本只读，任何"绑定开关"都禁用（任务书要求）。</summary>
    public bool BindingDisabled => true;

    public string BindingHint => _lassoManaging
        ? "已由 Process Lasso 接管核心分配，本程序的绑定开关禁用。"
        : "本版本不实现核绑定写入（需 Core 侧扩展 + 充分验证），故不提供可点击的绑定开关。";

    public void OnEngineStateChanged(bool running)
    {
        if (!running)
        {
            ForegroundText = "引擎已停止，不做前台核范围采样。";
        }
    }

    /// <summary>前台切换时由主 VM 在 UI 线程调用；只读 affinity，不写。</summary>
    public void OnForeground(int pid, string? name)
    {
        if (pid <= 0)
        {
            return;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            var mask = process.ProcessorAffinity.ToInt64();
            var cores = new List<int>();
            for (var i = 0; i < 64; i++)
            {
                if ((mask & (1L << i)) != 0)
                {
                    cores.Add(i);
                }
            }

            var range = cores.Count == Environment.ProcessorCount
                ? "全部 " + cores.Count + " 个逻辑核（" + CpuTopology.Compact(cores) + "）"
                : cores.Count + " 个逻辑核（" + CpuTopology.Compact(cores) + "）";

            ForegroundText = (name ?? "前台进程") + " (pid " + pid + ") 当前可用：" + range
                             + "　·　只读采样（GetProcessAffinityMask），本程序不修改亲和性。";
        }
        catch (Exception ex)
        {
            ForegroundText = (name ?? "前台进程") + " (pid " + pid + ")：读不到可用核范围（"
                             + ex.GetType().Name + "），可能已退出或权限不足。";
        }
    }
}
