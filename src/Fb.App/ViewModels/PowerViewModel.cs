using System;
using System.Threading.Tasks;
using Fb.App.Services;
using Fb.Core;
using Fb.Core.Mvvm;
using Fb.Core.Power;

namespace Fb.App.ViewModels;

/// <summary>
/// 电源页 ViewModel（T10）。
///
/// <para>职责边界：本 VM **只读**观测电源计划（启动 / 刷新 / 退出三个时点各查一次
/// <c>powercfg /getactivescheme</c> 用于显示），**任何路径都不会自动 setactive**——
/// 切换只发生在用户点「安装并启用内置方案」或「恢复为操作前的方案」之后。</para>
///
/// <para>绑定方式：视图自己持有本 VM（<c>PowerPlaceholderView.Vm</c>），XAML 里用
/// <c>ElementName=Root</c> 绑定，因为 MainWindow 会把自己的 DataContext 压到这个视图上。</para>
/// </summary>
public sealed class PowerViewModel : ObservableObject
{
    private readonly PowerSchemeService _service = new();

    private string _activeName = "(读取中)";
    private string _activeGuid = string.Empty;
    private string _schemeCountText = "正在读取系统电源方案…";
    private string _planHint = string.Empty;
    private string _previousText = "操作前方案：(未记录)";
    private string _installedText = "本程序未记录安装过的方案";
    private bool _isAdmin;
    private string _adminText = "检测权限中…";
    private bool _busy;
    private string _statusText = "正在读取当前电源计划…";
    private string _statusTone = "dim";
    private string _lastResultText = string.Empty;
    private string _lastResultTone = "dim";
    private string _lastResultRaw = string.Empty;

    public PowerViewModel()
    {
        InstallCommand = new RelayCommand(_ => { _ = InstallAndActivateAsync(); }, _ => !Busy);
        RestoreCommand = new RelayCommand(_ => { _ = RestoreAsync(); }, _ => !Busy);
        RefreshCommand = new RelayCommand(_ => Refresh(), _ => !Busy);

        // 时点 1/3（启动）：只读观测，仅用于显示。
        Refresh();
        Log.Info("event=power-observe phase=start scheme=\"" + ActiveName + "\" guid=" + ActiveGuid
                 + " admin=" + IsAdmin + " (read-only, no auto-switch)");
    }

    public string Title => "电源计划";

    public string Notice => "本程序不会自动切换电源计划，只有点按钮才会生效。";

    public string BuiltInHint => "内置方案：" + PowerSchemeKnownNames.BuiltIn + "；需要管理员权限";

    /// <summary>
    /// 引导用户去系统里微调细项的路径。只用于展示与复制，本程序不会打开它、也不会改里面的细项。
    /// </summary>
    public string ControlPanelPath => @"控制面板 → 所有控制面板项 → 电源选项 → 更改计划设置";

    public string ActiveName { get => _activeName; private set => SetProperty(ref _activeName, value); }

    public string ActiveGuid { get => _activeGuid; private set => SetProperty(ref _activeGuid, value); }

    public string SchemeCountText { get => _schemeCountText; private set => SetProperty(ref _schemeCountText, value); }

    public string PlanHint { get => _planHint; private set => SetProperty(ref _planHint, value); }

    public string PreviousText { get => _previousText; private set => SetProperty(ref _previousText, value); }

    public string InstalledText { get => _installedText; private set => SetProperty(ref _installedText, value); }

    public bool IsAdmin { get => _isAdmin; private set => SetProperty(ref _isAdmin, value); }

    public string AdminText { get => _adminText; private set => SetProperty(ref _adminText, value); }

    public bool Busy { get => _busy; private set => SetProperty(ref _busy, value); }

    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

    /// <summary>"ok" / "warn" / "danger" / "dim"——XAML 用 DataTrigger 映射到 Ok/Warn/Danger/TextDim 画刷。</summary>
    public string StatusTone { get => _statusTone; private set => SetProperty(ref _statusTone, value); }

    public string LastResultText { get => _lastResultText; private set => SetProperty(ref _lastResultText, value); }

    public string LastResultTone { get => _lastResultTone; private set => SetProperty(ref _lastResultTone, value); }

    public string LastResultRaw { get => _lastResultRaw; private set => SetProperty(ref _lastResultRaw, value); }

    public bool HasResult => !string.IsNullOrWhiteSpace(LastResultText);

    public RelayCommand InstallCommand { get; }

    public RelayCommand RestoreCommand { get; }

    public RelayCommand RefreshCommand { get; }

    /// <summary>时点 2/3（运行中）：只读刷新显示。</summary>
    public void Refresh()
    {
        try
        {
            var snapshot = _service.GetSnapshot();
            ApplySnapshot(snapshot);
            Log.Info("event=power-observe phase=running scheme=\"" + ActiveName + "\" guid=" + ActiveGuid
                     + " admin=" + IsAdmin + " (read-only)");
            if (!snapshot.List.Ok)
            {
                StatusTone = "danger";
                StatusText = "读取电源方案失败：" + FirstLine(snapshot.List.Raw.Raw);
            }
        }
        catch (Exception ex)
        {
            StatusTone = "danger";
            StatusText = "读取电源方案异常：" + ex.GetType().Name + ": " + ex.Message;
            Log.Warn("event=power-observe-failed phase=running " + Log.Flatten(ex));
        }
    }

    /// <summary>时点 3/3（退出）：只读观测一次，供日志对照"退出前后一致"。</summary>
    public void ObserveExit()
    {
        try
        {
            var active = PowerSchemeState.GetActiveScheme();
            Log.Info("event=power-observe phase=exit scheme=\"" + (active.Name ?? "?") + "\" guid=" + (active.Guid ?? "?")
                     + " (read-only, no auto-switch)");
        }
        catch (Exception ex)
        {
            Log.Warn("event=power-observe-failed phase=exit " + Log.Flatten(ex));
        }
    }

    private void ApplySnapshot(PowerSchemeSnapshot snapshot)
    {
        ActiveName = snapshot.Active.Active?.Name ?? "(未知)";
        ActiveGuid = snapshot.Active.Active?.Guid ?? string.Empty;
        IsAdmin = snapshot.IsAdmin;
        AdminText = snapshot.IsAdmin ? "当前权限：管理员" : "当前权限：非管理员";
        SchemeCountText = "系统中 " + snapshot.List.Schemes.Count + " 个电源方案；同名内置方案 "
                          + snapshot.SameNameCount + " 个";
        PlanHint = snapshot.Plan.Explanation
                   + (string.IsNullOrWhiteSpace(snapshot.Plan.ConflictNote) ? string.Empty : "；" + snapshot.Plan.ConflictNote);
        PreviousText = string.IsNullOrWhiteSpace(snapshot.Config.PreviousActiveGuid)
            ? "操作前方案：(未记录)"
            : "操作前方案：" + (snapshot.Config.PreviousActiveName ?? "?") + "  (" + snapshot.Config.PreviousActiveGuid + ")";
        InstalledText = string.IsNullOrWhiteSpace(snapshot.Config.InstalledGuid)
            ? "本程序未记录安装过的方案"
            : "已记录：" + (snapshot.Config.InstalledName ?? "?") + "  (" + snapshot.Config.InstalledGuid + ")"
              + (snapshot.Config.ImportedByUs ? "，由本程序导入" : "，非本程序导入");

        if (StatusTone == "dim" || StatusTone == "danger")
        {
            var active = snapshot.Active.Active;
            if (active is null)
            {
                StatusTone = "danger";
                StatusText = "未能解析当前活动方案";
            }
            else if (active.IsBuiltIn)
            {
                StatusTone = "ok";
                StatusText = "当前活动方案就是内置方案「" + active.Name + "」，已经在生效。";
            }
            else
            {
                var needsAdmin = snapshot.Plan.RequiresAdmin && !snapshot.IsAdmin;
                StatusTone = needsAdmin ? "warn" : "dim";
                StatusText = "当前活动方案：" + active.Name
                             + (needsAdmin ? "（安装内置方案需要管理员权限）" : "（点按钮可切换到内置方案）");
            }
        }
    }

    private async Task InstallAndActivateAsync()
    {
        if (Busy) return;
        SetBusy(true);
        SetResult("dim", "正在处理…", string.Empty);

        try
        {
            var snapshot = await Task.Run(() => _service.GetSnapshot()).ConfigureAwait(true);
            ApplySnapshot(snapshot);

            var allowElevation = false;
            if (snapshot.Plan.RequiresAdmin && !snapshot.IsAdmin)
            {
                // 明确提示，绝不静默失败：非管理员无法 /import。
                var message = "此操作需要管理员权限。" + Environment.NewLine + Environment.NewLine
                              + "原因：内置方案尚未安装到本机，powercfg /import 必须由管理员执行。" + Environment.NewLine
                              + Environment.NewLine
                              + "点「是」：以管理员身份执行一次导入（会弹出 UAC 授权窗口）。" + Environment.NewLine
                              + "点「否」：不做任何修改。";
                if (!ShellServices.AskYesNo(message, "需要管理员权限"))
                {
                    SetResult("warn", "已取消 · 此操作需要管理员权限，未做任何修改", string.Empty);
                    Log.Warn("event=power-apply-declined reason=not-admin");
                    return;
                }

                if (PowerElevation.ShouldRefuseElevation())
                {
                    SetResult("warn", "已取消 · 检测到 FB_ELEVATED=1，为避免反复弹窗不再提权", string.Empty);
                    return;
                }

                allowElevation = true;
            }

            var outcome = await Task.Run(() => _service.Apply(null, allowElevation)).ConfigureAwait(true);

            LastResultText = outcome.Code + " · " + outcome.Message;
            LastResultTone = outcome.Ok
                ? "ok"
                : outcome.Code is "not-admin" or "elevation-cancelled" ? "warn" : "danger";
            LastResultRaw = outcome.RawText;
            OnPropertyChanged(nameof(HasResult));

            Log.Info("event=power-apply code=" + outcome.Code + " ok=" + outcome.Ok
                     + " imported=" + outcome.ImportedNow + " elevate=" + outcome.UsedElevation
                     + " sameName=" + outcome.SameNameCountBefore + "->" + outcome.SameNameCountAfter);

            Refresh();
        }
        catch (Exception ex)
        {
            SetResult("danger", "失败：" + ex.GetType().Name + ": " + ex.Message, string.Empty);
            Log.Error("event=power-apply-failed " + Log.Flatten(ex));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async Task RestoreAsync()
    {
        if (Busy) return;
        SetBusy(true);
        SetResult("dim", "正在处理…", string.Empty);

        try
        {
            var outcome = await Task.Run(() => _service.Restore()).ConfigureAwait(true);
            LastResultText = outcome.Code + " · " + outcome.Message;
            LastResultTone = outcome.Ok ? "ok" : "warn";
            LastResultRaw = outcome.RawText;
            OnPropertyChanged(nameof(HasResult));
            Log.Info("event=power-restore code=" + outcome.Code + " ok=" + outcome.Ok
                     + " removed=" + outcome.RemovedInstalled);
            Refresh();
        }
        catch (Exception ex)
        {
            SetResult("danger", "失败：" + ex.GetType().Name + ": " + ex.Message, string.Empty);
            Log.Error("event=power-restore-failed " + Log.Flatten(ex));
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        Busy = busy;
        InstallCommand.RaiseCanExecuteChanged();
        RestoreCommand.RaiseCanExecuteChanged();
        RefreshCommand.RaiseCanExecuteChanged();
    }

    private void SetResult(string tone, string text, string raw)
    {
        LastResultTone = tone;
        LastResultText = text;
        LastResultRaw = raw;
        OnPropertyChanged(nameof(HasResult));
    }

    private static string FirstLine(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var index = text.IndexOfAny(new[] { '\r', '\n' });
        return index < 0 ? text : text[..index];
    }
}
