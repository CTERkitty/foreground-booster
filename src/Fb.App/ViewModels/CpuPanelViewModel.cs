using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using Fb.App.Engine;
using Fb.App.Services;
using Fb.Core;
using Fb.Core.Mvvm;

namespace Fb.App.ViewModels;

/// <summary>
/// CPU 面板（T14）：<b>白名单项 = { 程序, 运行核心, 效率模式 }</b>。
///
/// <para>
/// 界面结构：按性能核（P）/ 能效核（E）分组、每颗物理核一格、格里显示它的线程号
/// （性能核两格如 <c>C08 → 8 9</c>、能效核一格）、五个快捷按钮（全选 / 只选性能核 /
/// 只选能效核 / 每核留单线程 / 每核用满线程）、右上角「已选 N / M」计数、选中态高亮。
/// </para>
///
/// <para>
/// <b>不开新页、Dock 导航不变</b>：这些都是本页里的新卡片。
/// 颜色一律 <c>DynamicResource</c>，且**没有新增任何色板键**（沿用既有 59 键）。
/// </para>
///
/// <para>
/// <b>只读采样与写入的分界</b>：面板读进程当前可用核（<c>Process.GetProcessById</c>）纯只读；
/// 真正的写只发生在「保存这条规则」→ 引擎的策略路径（先落盘再写、读回校验、可恢复）。
/// </para>
/// </summary>
public sealed class CpuPanelViewModel : ObservableObject
{
    private readonly EngineHost? _engine;
    private readonly bool _lassoManaging;
    private readonly CpuCoreLayout _layout;
    private readonly List<CpuThreadCellViewModel> _threads = new();

    private string _topologyText;
    private string _topologyDetail;
    private string _foregroundText = "尚未取得前台进程。";
    private string _lassoText;
    private string _coreCountText;
    private string _ruleName = string.Empty;
    private bool _ruleEco;
    private string _ruleStatus = string.Empty;
    private bool _bulkUpdating;

    public CpuPanelViewModel(EngineHost? engine = null)
    {
        _engine = engine;

        var probe = CpuTopology.Probe();
        _layout = probe.Layout;

        _topologyText = probe.Ok ? probe.Summary : "未知拓扑";
        _topologyDetail = probe.ShortSummary + "。" + (probe.Detail ?? string.Empty);
        _coreCountText = "逻辑处理器：" + Environment.ProcessorCount + "（Environment.ProcessorCount）";

        _lassoManaging = ExternalManagerDetector.IsProcessLassoManaging(out var evidence);
        _lassoText = _lassoManaging
            ? "检测到 Process Lasso 正在运行（依据：" + evidence + "）。本程序的自定义规则与它的核心分配可能重复，"
              + "两边都在改同一个进程时以最后写的为准；这是如实告知，不是错误。"
            : "未检测到 Process Lasso。本程序只按你下面定的规则改，不做任何自动识别。";

        BuildCoreGrid();
        ReloadRules();

        SelectAllCommand = new RelayCommand(() => ApplyQuick(CpuQuickSelect.All), () => SelectorEnabled);
        SelectPerformanceCommand = new RelayCommand(() => ApplyQuick(CpuQuickSelect.PerformanceOnly), () => SelectorEnabled && _layout.IsHybrid);
        SelectEfficiencyCommand = new RelayCommand(() => ApplyQuick(CpuQuickSelect.EfficiencyOnly), () => SelectorEnabled && _layout.IsHybrid);
        RemoveSmtCommand = new RelayCommand(() => ApplyQuick(CpuQuickSelect.RemoveSmt), () => SelectorEnabled);
        AddSmtCommand = new RelayCommand(() => ApplyQuick(CpuQuickSelect.AddSmt), () => SelectorEnabled);
        SaveRuleCommand = new RelayCommand(SaveRule, () => _engine is not null && (SelectedCores.Count > 0 || RuleEco));
        LoadRuleCommand = new RelayCommand(
            parameter =>
            {
                if (parameter is CpuRuleRowViewModel row)
                {
                    LoadIntoEditor(row.Rule);
                }
            },
            parameter => parameter is CpuRuleRowViewModel);
        RemoveRuleCommand = new RelayCommand(
            parameter => RemoveRule(parameter as CpuRuleRowViewModel),
            parameter => _engine is not null && parameter is CpuRuleRowViewModel);
        ClearRuleCommand = new RelayCommand(ClearEditor);

        _ruleStatus = SelectorEnabled
            ? "选几个核心（也可以顺手打开效率模式）、填上程序名，再点「保存这条规则」。"
            : "本机没给出可用的物理核分组，核心选择器不可用；效率模式仍可单独设置。";
    }

    // ------------------------------------------------------------------
    // 拓扑（只读）
    // ------------------------------------------------------------------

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

    public string CoreCountText
    {
        get => _coreCountText;
        private set => SetProperty(ref _coreCountText, value);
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

    public bool IsLassoManaging => _lassoManaging;

    /// <summary>本机是否给出了可用的物理核分组（false = 选择器禁用）。</summary>
    public bool SelectorEnabled => _layout.Grouped;

    public bool HasCoreGrid => _layout.Grouped && _threads.Count > 0;

    /// <summary>本机是否有 P/E 之分（没有时"只选性能核 / 只选能效核"两个按钮禁用，而不是给出错的结果）。</summary>
    public bool IsHybridTopology => _layout.IsHybrid;

    public string TopologyGroupingText => _layout.Grouped
        ? "物理核分组：" + _layout.Cores.Count + " 颗（P " + _layout.PerformanceCores.Count
          + " 核 / E " + _layout.EfficiencyCores.Count + " 核），按 (Group, CoreIndex) 从 GetSystemCpuSetInformation 得出。"
        : "未能取得物理核分组（本机没有返回 CPU Set 信息）。";

    // ------------------------------------------------------------------
    // 核心选择器
    // ------------------------------------------------------------------

    public ObservableCollection<CpuCoreCellViewModel> PerformanceCoreCells { get; } = new();

    public ObservableCollection<CpuCoreCellViewModel> EfficiencyCoreCells { get; } = new();

    public int TotalThreadCount => _threads.Count;

    public int SelectedCount => _threads.Count(t => t.IsSelected);

    /// <summary>右上角那行「已选 N / M」计数。</summary>
    public string SelectionText => "已选 " + SelectedCount + " / " + TotalThreadCount;

    /// <summary>
    /// 分组标题**下一行**的统计小字：这个分组有几颗物理核、多少个线程。
    /// 「是否每核多线程（SMT）」**不并进这行文字**，改由标题右侧的 SMT 徽标表达
    /// （见 <see cref="PerformanceHasSmt"/> / <see cref="EfficiencyHasSmt"/>）。
    /// </summary>
    public string PerformanceGroupStatText => _layout.Grouped
        ? _layout.PerformanceCores.Count + " 物理核 · " + _layout.PerformanceLogicalProcessors.Count + " 线程"
        : "—";

    public string EfficiencyGroupStatText => _layout.Grouped
        ? _layout.EfficiencyCores.Count + " 物理核 · " + _layout.EfficiencyLogicalProcessors.Count + " 线程"
        : "—";

    /// <summary>性能核分组里是否存在每核多线程（SMT）的核 —— 界面用它决定「SMT」徽标是否出现。</summary>
    public bool PerformanceHasSmt => _layout.Grouped && _layout.PerformanceCores.Any(c => c.HasSmt);

    /// <summary>能效核分组里是否存在每核多线程（SMT）的核 —— 同上。</summary>
    public bool EfficiencyHasSmt => _layout.Grouped && _layout.EfficiencyCores.Any(c => c.HasSmt);

    public RelayCommand SelectAllCommand { get; }
    public RelayCommand SelectPerformanceCommand { get; }
    public RelayCommand SelectEfficiencyCommand { get; }
    public RelayCommand RemoveSmtCommand { get; }
    public RelayCommand AddSmtCommand { get; }
    public RelayCommand SaveRuleCommand { get; }
    public RelayCommand LoadRuleCommand { get; }
    public RelayCommand RemoveRuleCommand { get; }
    public RelayCommand ClearRuleCommand { get; }

    /// <summary>当前选中的核心（升序）。保存规则时用它。</summary>
    public IReadOnlyList<int> SelectedCores =>
        _threads.Where(t => t.IsSelected).Select(t => t.LogicalIndex).OrderBy(x => x).ToArray();

    // ------------------------------------------------------------------
    // 规则编辑
    // ------------------------------------------------------------------

    public ObservableCollection<CpuRuleRowViewModel> Rules { get; } = new();

    public bool HasRules => Rules.Count > 0;

    public string RulesSummary => _engine is null
        ? "（引擎未接线，规则面板不可保存）"
        : _engine.CpuRules.IsEmpty
            ? "还没有自定义规则。清空白名单 = 整块功能关闭（没有独立总开关）。"
            : "已保存 " + _engine.CpuRules.Count + " 条规则。运行中的引擎会按新规则重设一次。";

    public string ConfigPathText => _engine?.CpuRuleConfigPath ?? "(未接线)";

    public string RuleName
    {
        get => _ruleName;
        set
        {
            if (SetProperty(ref _ruleName, value))
            {
                SaveRuleCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool RuleEco
    {
        get => _ruleEco;
        set
        {
            if (SetProperty(ref _ruleEco, value))
            {
                OnPropertyChanged(nameof(EcoHint));
                SaveRuleCommand.RaiseCanExecuteChanged();
            }
        }
    }

    /// <summary>效率模式的范围提示（用户 2026-12-04 的分项裁决：仅后台生效）。</summary>
    public string EcoHint => _ruleEco
        ? "已打开：该程序在后台时跑效率模式，切到前台自动解除（运行核心不受此影响，一直生效）。"
        : "未打开：该程序不受效率模式限制；若档位原本要压制它，也按你的规则放行（自定义优先）。";

    public string RuleStatus
    {
        get => _ruleStatus;
        private set => SetProperty(ref _ruleStatus, value);
    }

    public string EngineHintText => _engine?.IsRunning == true
        ? "引擎运行中：保存后新规则会对命中的进程生效（已经设过的进程不会被动第二次 —— 见「不做维持」）。"
        : "引擎未运行：规则照样保存到 config.json，开启引擎后按它对命中的进程生效。";

    // ------------------------------------------------------------------
    // 内部
    // ------------------------------------------------------------------

    private void BuildCoreGrid()
    {
        if (!_layout.Grouped)
        {
            return;
        }

        foreach (var core in _layout.Cores)
        {
            var cell = new CpuCoreCellViewModel(this, core);
            if (core.IsPerformanceCore)
            {
                PerformanceCoreCells.Add(cell);
            }
            else
            {
                EfficiencyCoreCells.Add(cell);
            }

            _threads.AddRange(cell.Threads);
        }
    }

    private void ReloadRules()
    {
        Rules.Clear();
        foreach (var rule in _engine?.CpuRules.Rules ?? Array.Empty<CpuRule>())
        {
            Rules.Add(new CpuRuleRowViewModel(rule, _layout));
        }

        OnPropertyChanged(nameof(HasRules));
        OnPropertyChanged(nameof(RulesSummary));
        OnPropertyChanged(nameof(ConfigPathText));
    }

    /// <summary>线程格的勾选状态变了（由 <see cref="CpuThreadCellViewModel"/> 回调）。</summary>
    internal void OnThreadSelectionChanged() => RefreshSelection();

    private void RefreshSelection()
    {
        if (_bulkUpdating)
        {
            return;
        }

        OnPropertyChanged(nameof(SelectedCount));
        OnPropertyChanged(nameof(SelectionText));
        SaveRuleCommand.RaiseCanExecuteChanged();
    }

    private void ApplyQuick(CpuQuickSelect kind)
    {
        var current = SelectedCores;
        var next = new HashSet<int>(_layout.QuickSelect(kind, current));

        // 批量改勾选：先压住逐格通知，改完统一刷一次（否则 16 个格子会触发 16 轮计数与按钮刷新）。
        _bulkUpdating = true;
        try
        {
            foreach (var thread in _threads)
            {
                thread.IsSelected = next.Contains(thread.LogicalIndex);
            }
        }
        finally
        {
            _bulkUpdating = false;
        }

        RefreshSelection();
    }

    private void LoadIntoEditor(CpuRule rule)
    {
        RuleName = rule.Name;
        RuleEco = rule.Eco;

        var wanted = new HashSet<int>(rule.Cores);
        _bulkUpdating = true;
        try
        {
            foreach (var thread in _threads)
            {
                thread.IsSelected = wanted.Contains(thread.LogicalIndex);
            }
        }
        finally
        {
            _bulkUpdating = false;
        }

        RefreshSelection();
        RuleStatus = "已把「" + rule.Name + "」载入编辑区（改完点保存即覆盖同名的那条）。";
    }

    private void ClearEditor()
    {
        RuleName = string.Empty;
        RuleEco = false;

        _bulkUpdating = true;
        try
        {
            foreach (var thread in _threads)
            {
                thread.IsSelected = false;
            }
        }
        finally
        {
            _bulkUpdating = false;
        }

        RefreshSelection();
        RuleStatus = "编辑区已清空。";
    }

    private void SaveRule()
    {
        if (_engine is null)
        {
            RuleStatus = "引擎未接线，无法保存。";
            return;
        }

        var rule = CpuRule.TryCreate(RuleName, SelectedCores, RuleEco, out var error);
        if (rule is null)
        {
            RuleStatus = "没保存：" + error;
            return;
        }

        var next = new List<CpuRule>(_engine.CpuRules.Rules);
        var index = next.FindIndex(r => string.Equals(
            CpuRule.NormalizeName(r.Name), rule.Name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            next[index] = rule;
        }
        else
        {
            next.Add(rule);
        }

        if (!_engine.SaveCpuRules(next))
        {
            RuleStatus = "写入 config.json 失败（文件被占用或没有写权限），本次改动没有生效。";
            return;
        }

        ReloadRules();
        RuleStatus = "已保存：" + rule.Describe() + "。已经设过的进程不会被动第二次（不做维持）；"
                     + "要回到原状用主开关的「关闭并恢复」。";
    }

    private void RemoveRule(CpuRuleRowViewModel? row)
    {
        if (_engine is null || row is null)
        {
            return;
        }

        var next = _engine.CpuRules.Rules
            .Where(r => !string.Equals(CpuRule.NormalizeName(r.Name), row.Name, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (!_engine.SaveCpuRules(next))
        {
            RuleStatus = "写入 config.json 失败，这条规则没有被删掉。";
            return;
        }

        ReloadRules();
        RuleStatus = "已删除「" + row.Name + "」。已经施加的改动不会自动撤销（要撤销用「关闭并恢复」）。";
    }

    // ------------------------------------------------------------------
    // 由 MainViewModel 调用
    // ------------------------------------------------------------------

    public void OnEngineStateChanged(bool running)
    {
        OnPropertyChanged(nameof(EngineHintText));
        ReloadRules();

        if (!running)
        {
            ForegroundText = "引擎已停止，不做前台核范围采样。";
        }
    }

    /// <summary>
    /// 前台切换时由主 VM 在 UI 线程调用。<b>只读采样，不写任何东西</b>：
    /// 真正的写入只发生在引擎的策略路径上（先落盘 → 写 → 读回）。
    /// </summary>
    public void OnForeground(int pid, string? name)
    {
        if (pid <= 0)
        {
            return;
        }

        var matched = _engine?.CpuRules.Match(name);
        var ruleNote = matched is null
            ? "　·　未命中自定义规则"
            : "　·　命中自定义规则「" + matched.Name + "」：运行核心 " + matched.CoresText;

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
                             + "　·　只读采样" + ruleNote;
        }
        catch (Exception ex)
        {
            ForegroundText = (name ?? "前台进程") + " (pid " + pid + ")：读不到可用核范围（"
                             + ex.GetType().Name + "），可能已退出或权限不足。" + ruleNote;
        }
    }
}

/// <summary>一颗物理核在界面上的格子：标题 <c>C08</c> + 它的线程按钮（P 核两个、E 核一个）。</summary>
public sealed class CpuCoreCellViewModel : ObservableObject
{
    private readonly CpuPanelViewModel _panel;

    internal CpuCoreCellViewModel(CpuPanelViewModel panel, CpuPhysicalCore core)
    {
        _panel = panel;
        Label = core.Label;
        IsPerformanceCore = core.IsPerformanceCore;
        Threads = core.LogicalProcessors
            .Select(logical => new CpuThreadCellViewModel(this, logical))
            .ToArray();
    }

    public string Label { get; }

    public bool IsPerformanceCore { get; }

    public IReadOnlyList<CpuThreadCellViewModel> Threads { get; }

    /// <summary>这颗核上有任何一个线程被选中 → 整格高亮（选中态）。</summary>
    public bool AnySelected => Threads.Any(t => t.IsSelected);

    public string SmtTag => Threads.Count > 1 ? "SMT" : string.Empty;

    internal void OnThreadSelectionChanged()
    {
        OnPropertyChanged(nameof(AnySelected));
        _panel.OnThreadSelectionChanged();
    }
}

/// <summary>一个逻辑处理器的按钮（格里显示的那一个数字）。</summary>
public sealed class CpuThreadCellViewModel : ObservableObject
{
    private readonly CpuCoreCellViewModel _owner;
    private bool _isSelected;

    internal CpuThreadCellViewModel(CpuCoreCellViewModel owner, int logicalIndex)
    {
        _owner = owner;
        LogicalIndex = logicalIndex;
    }

    public int LogicalIndex { get; }

    public string Text => LogicalIndex.ToString(CultureInfo.InvariantCulture);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                _owner.OnThreadSelectionChanged();
            }
        }
    }
}

/// <summary>规则列表里的一行（只读展示；选中后可以「载入编辑区」或「删除」）。</summary>
public sealed class CpuRuleRowViewModel
{
    public CpuRuleRowViewModel(CpuRule rule, CpuCoreLayout layout)
    {
        Rule = rule;
        Name = rule.Name;
        CoresText = rule.CoresText;
        EcoText = rule.Eco ? "后台开启" : "不受限";

        var missing = rule.Cores.Where(c => layout.Grouped && !layout.IsKnown(c)).ToArray();
        if (missing.Length > 0)
        {
            Warning = "本机没有这些核心：「" + string.Join(", ", missing) + "」—— 落地时会被拒成 not-supported，不会静默改成别的核。";
        }
        else if (!rule.IsValid)
        {
            Warning = rule.ValidationError ?? string.Empty;
        }
        else
        {
            Warning = string.Empty;
        }
    }

    public CpuRule Rule { get; }

    public string Name { get; }

    public string CoresText { get; }

    public string EcoText { get; }

    /// <summary>非空表示这条规则有问题（界面用警示色，不如实说明会让人以为它生效了）。</summary>
    public string Warning { get; }

    public bool HasWarning => Warning.Length > 0;

    public string Describe() => Rule.Describe();
}
