using System.Reflection;

namespace Fb.App.Engine;

/// <summary>
/// 应用元数据的唯一来源：显示名与版本号。
///
/// 版本号只在 <c>Fb.App.csproj</c> 的 <c>&lt;Version&gt;</c> 里改一处，这里运行时读程序集，
/// 绝不在代码里重复写死字符串——历史上出现过「启动日志 version=0.5.0 / CLI 0.2.0-t2-interop /
/// csproj 0.5.0」三处不一致，用户看日志时无法确认自己跑的是哪个版本。
///
/// 显示名是纯中文「前台增效器」：窗口标题、托盘、气泡提示、关于卡统一用它；
/// exe 文件名（<c>ForegroundBooster.exe</c>）与数据目录名（<c>%LOCALAPPDATA%\ForegroundBooster</c>）
/// 保持英文不变，改它们会丢掉用户已有的快照与配置。
/// </summary>
public static class AppInfo
{
    /// <summary>界面与托盘统一使用的产品名。</summary>
    public const string DisplayName = "前台增效器";

    /// <summary>
    /// 程序集信息版本，形如 <c>1.2.0</c>。
    /// 优先读 <see cref="AssemblyInformationalVersionAttribute"/>（由 csproj 的 <c>&lt;Version&gt;</c> 派生），
    /// 取不到时退回四段程序集版本的前三段。
    /// </summary>
    public static string Version { get; } = ResolveVersion();

    private static string ResolveVersion()
    {
        var assembly = typeof(AppInfo).Assembly;

        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        if (!string.IsNullOrWhiteSpace(informational))
        {
            // .NET SDK 在有 SourceRevisionId（通常是 git 提交）时会追加 "+<sha>"；
            // 本仓库不是 git 仓库，正常不会有，但仍然按契约裁掉，避免版本串里混进哈希。
            var plus = informational.IndexOf('+');
            return plus > 0 ? informational[..plus] : informational;
        }

        var version = assembly.GetName().Version;
        return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }
}
