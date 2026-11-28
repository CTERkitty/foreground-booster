namespace Fb.Core.Theming;

/// <summary>
/// 用户在设置页选的档位（写进 <c>config.json</c> 的 <c>ui.themeMode</c>）。
/// </summary>
/// <remarks>
/// 取值字符串与 <c>UiSettings.EngineTier</c> 的既有风格保持一致（<c>"System"</c>/<c>"Dark"</c>/<c>"Light"</c>，
/// 用 <see cref="Enum.TryParse{TEnum}(string, out TEnum)"/> 解析、<c>nameof</c> 写出），
/// 这样 config.json 里的三个字段读写方式统一，也不会出现"C# 枚举名"和"手写字符串"两套并存。
/// </remarks>
public enum ThemeMode
{
    /// <summary>跟随系统（默认档）。</summary>
    System = 0,

    /// <summary>固定深色：忽略系统当前是浅色还是深色。</summary>
    Dark = 1,

    /// <summary>固定浅色。</summary>
    Light = 2,
}

/// <summary>最终用哪一套色板。</summary>
public enum AppTheme
{
    Dark = 0,
    Light = 1,
}

/// <summary>
/// 主题解析：把「用户档位 + 系统当前是否浅色」映射成「最终用哪套」。
/// </summary>
/// <remarks>
/// <para>
/// 为什么这段逻辑放在 <c>Fb.Core</c> 而不是 <c>Fb.App</c>：<c>tests\Fb.Tests</c> 只引用 <c>Fb.Core</c>
/// （<c>Fb.App</c> 是 WinExe，测试工程刻意不引用它）。留在 App 里这段判断就只能靠真机手点验证，
/// 而"系统值读不到时该回落成什么"恰恰是最需要回归保护的分支。XAML 字典与图片资源的连接留在
/// <c>Fb.App\Services\ThemeService.cs</c>（那部分无法单测，靠真机验证）。
/// </para>
/// <para>
/// 本类型刻意不碰注册表、不碰任何 WPF 类型：输入是<b>已经读好的</b> <c>bool?</c>，
/// 输出是一个纯枚举。读取系统值由 App 层负责，这里只做判断，因此可以完全脱离 UI 单测。
/// </para>
/// </remarks>
public static class ThemeResolver
{
    /// <summary>档位字符串解析失败时的兜底档位。</summary>
    /// <remarks>
    /// 用 <see cref="ThemeMode.System"/>：与 <c>UiSettings.ThemeMode</c> 的字段默认值一致，
    /// 这样"config.json 没这个键"和"键值被写坏成乱码"两种情况的归宿完全相同，不会互相打架。
    /// </remarks>
    public const ThemeMode DefaultMode = ThemeMode.System;

    /// <summary>
    /// 系统值读不到时假定为深色。
    /// </summary>
    /// <remarks>
    /// 依据：本程序原生就是深色 Sonoma 风，且深色是绝大多数 Windows 桌面场景的既有观感。
    /// 读不到值时若假定浅色，在"注册表键缺失"的精简系统上会把一个本该深色的界面刷成白的，
    /// 而反过来假定深色，最坏情况只是用户看到熟悉的深色外观。
    /// </remarks>
    public const bool AssumeDarkWhenUnknown = true;

    /// <summary>
    /// 解析档位字符串。空值、null、无法识别的写法一律回落到 <see cref="DefaultMode"/>。
    /// </summary>
    /// <remarks>
    /// 大小写不敏感：手改过 config.json 的用户写出 <c>"light"</c> 也该被认出来，
    /// 而不是静默退回"跟随系统"让他以为档位没生效。
    /// </remarks>
    public static ThemeMode ParseMode(string? raw)
        => Enum.TryParse<ThemeMode>(raw?.Trim(), ignoreCase: true, out var mode) && Enum.IsDefined(mode)
            ? mode
            : DefaultMode;

    /// <summary>
    /// 档位 → 最终主题。
    /// </summary>
    /// <param name="mode">用户档位。</param>
    /// <param name="systemIsLight">
    /// 系统当前是否浅色。来自 <c>HKCU\...\Themes\Personalize\AppsUseLightTheme</c>（1=浅色，0=深色）。
    /// <c>null</c> 表示该值读不到（键不存在 / 类型不对 / 无权限）—— 见 <see cref="AssumeDarkWhenUnknown"/>。
    /// </param>
    public static AppTheme Resolve(ThemeMode mode, bool? systemIsLight) => mode switch
    {
        // 固定档位：完全不看系统值，连读都不用读。
        ThemeMode.Dark => AppTheme.Dark,
        ThemeMode.Light => AppTheme.Light,

        // 跟随系统：系统值未知时按深色兜底。
        _ => (systemIsLight ?? !AssumeDarkWhenUnknown) ? AppTheme.Light : AppTheme.Dark,
    };

    /// <summary>档位字符串 → 最终主题（<see cref="ParseMode"/> + <see cref="Resolve"/> 的组合）。</summary>
    public static AppTheme ResolveFromRaw(string? rawMode, bool? systemIsLight)
        => Resolve(ParseMode(rawMode), systemIsLight);

    /// <summary>最终主题 → 要合并进 <c>Application.Resources</c> 的字典文件名。</summary>
    public static string DictionaryFileName(AppTheme theme)
        => theme == AppTheme.Light ? "Light.xaml" : "Dark.xaml";

    /// <summary>最终主题 → 设置页三档里该选中的那一个（固定档位不该跟随系统值而移动）。</summary>
    public static ThemeMode ModeOf(AppTheme theme) => theme == AppTheme.Light ? ThemeMode.Light : ThemeMode.Dark;
}
