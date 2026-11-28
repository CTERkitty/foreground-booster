using System.Collections;
using System.Windows;
using Fb.Core.Theming;
using Microsoft.Win32;

namespace Fb.App.Services;

/// <summary>
/// 主题服务：读系统主题、监听它变化、把对应色板字典并进 <c>Application.Resources</c>。
/// </summary>
/// <remarks>
/// <para>
/// <b>为什么用 <see cref="SystemEvents.UserPreferenceChanged"/></b>：
/// 本机核实过 <c>Microsoft.Win32.SystemEvents.dll</c> 就在
/// <c>%LOCALAPPDATA%\Microsoft\dotnet\shared\Microsoft.WindowsDesktop.App\8.0.34\</c> 里，
/// 同时存在于 ref pack（<c>packs\Microsoft.WindowsDesktop.App.Ref\8.0.34\ref\net8.0\</c>）。
/// <c>Fb.App.csproj</c> 是 <c>UseWPF=true</c>，SDK 因此自动带上 <c>Microsoft.WindowsDesktop.App</c>
/// 框架引用，<c>SystemEvents</c> 无需任何 <c>PackageReference</c> 即可编译 —— 本项目"零第三方 NuGet"
/// 的约束没有被破坏，所以没走 WM_SETTINGCHANGE 兜底或轮询方案。
/// </para>
/// <para>
/// <b>线程模型</b>：<see cref="SystemEvents.UserPreferenceChanged"/> 在**系统事件线程**上触发，
/// 不是 UI 线程。直接改 <c>Application.Resources</c> 会抛跨线程异常，所以一律
/// <c>Dispatcher.BeginInvoke</c> 回 UI 线程。事件线程还要求处理得够快，这里只做一个 bool 比较 +
/// 一次 BeginInvoke，不做 IO。
/// </para>
/// <para>
/// <b>为什么同时读 <c>AppsUseLightTheme</c> 与订阅 <c>UserPreferenceChanged</c></b>：
/// 前者给"此刻是什么"，后者给"什么时候变了"。两个都用才能既正确启动又运行时跟随。
/// 注册表里 <c>AppsUseLightTheme</c> 缺键的精简系统上，读取返回 null，由
/// <see cref="ThemeResolver"/> 按深色兜底（见那里的注释）。
/// </para>
/// </remarks>
public sealed class ThemeService : IDisposable
{
    /// <summary>系统"应用浅色主题"开关。1 = 浅色，0 = 深色。</summary>
    private const string PersonalizeKeyPath =
        @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    private const string AppsUseLightThemeValue = "AppsUseLightTheme";

    private readonly Application _app;
    private readonly Func<ThemeMode> _readMode;

    /// <summary>
    /// 色板字典在 <c>Application.Resources.MergedDictionaries</c> 里的锚点索引。
    /// </summary>
    /// <remarks>
    /// 字典放在<b>索引 0</b>：App.xaml 里先合并色板、再声明 Style，于是 Style 里的
    /// <c>DynamicResource</c> 一定能解析到色板。若追加到末尾也不会出错（键不重名），
    /// 但把"基础层"放在最前更符合资源查找的直觉，也方便以后叠加别的字典。
    /// </remarks>
    private const int ThemeDictionaryIndex = 0;

    private ResourceDictionary? _current;
    private AppTheme _applied;
    private bool _disposed;
    private bool _subscribed;

    /// <summary>主题实际发生变化时触发（在 UI 线程上）。参数是切换后的主题。</summary>
    public event EventHandler<AppTheme>? ThemeChanged;

    public ThemeService(Application app, Func<ThemeMode> readMode)
    {
        _app = app;
        _readMode = readMode;
    }

    /// <summary>当前已应用的主题。</summary>
    public AppTheme Current => _applied;

    /// <summary>
    /// 应用一次主题（幂等：解析结果与当前一致时直接返回，不碰资源字典）。
    /// </summary>
    /// <returns>本次是否真的换了主题。</returns>
    public bool Apply()
    {
        if (_disposed)
        {
            return false;
        }

        var target = ThemeResolver.Resolve(_readMode(), ReadSystemIsLightTheme());
        if (_current is not null && target == _applied)
        {
            return false;
        }

        // 先建新的再换旧的：中途抛异常时旧字典还在，界面不会落进"两套都没有"的状态。
        var next = new ResourceDictionary { Source = MakeUri(target) };
        var dicts = _app.Resources.MergedDictionaries;

        // 第一次调用时，App.xaml 里静态合并的那份色板还在字典里（它是"XAML 设计期 + 启动兜底"用的）。
        // 必须把它清掉再用就位替换 —— 否则两份色板会同时存在，键完全重名，
        // 命中哪个取决于索引顺序（后者优先），运行时切换就会变成"看起来没反应"或"只改了一半"。
        // 判据用文件名而不是"索引 0"：将来有别的字典插到前面也不会误伤。
        var existing = -1;
        for (var i = 0; i < dicts.Count; i++)
        {
            if (IsThemeDictionary(dicts[i]))
            {
                existing = i;
                break;
            }
        }

        if (existing < 0)
        {
            // 没有可替换的（例如静态合并被移除过）：插到最前，让色板作为基础层先被找到。
            dicts.Insert(Math.Min(ThemeDictionaryIndex, dicts.Count), next);
        }
        else
        {
            // 就位替换：MergedDictionaries 是集合，赋值给索引会触发一次资源变更通知，
            // 所有 DynamicResource 引用在同一轮里重新解析。先 Remove 再 Insert 会有一个
            // "色板整个缺失"的瞬间，那一帧里所有 DynamicResource 都会落成 null（界面闪白/闪黑）。
            dicts[existing] = next;
        }

        _current = next;
        _applied = target;
        return true;
    }

    private static Uri MakeUri(AppTheme theme)
        => new("Themes/" + ThemeResolver.DictionaryFileName(theme), UriKind.Relative);

    /// <summary>这个合并字典是不是我们的色板字典。</summary>
    private static bool IsThemeDictionary(ResourceDictionary dictionary)
    {
        var source = dictionary.Source?.OriginalString;
        if (string.IsNullOrEmpty(source))
        {
            return false;
        }

        // 兼容 "Themes/Dark.xaml" 与 "/Fb.App;component/Themes/Dark.xaml" 两种写法。
        return source.EndsWith("Dark.xaml", StringComparison.OrdinalIgnoreCase)
               || source.EndsWith("Light.xaml", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>开始跟随系统主题变化。必须在 UI 线程调用。</summary>
    public void StartWatching()
    {
        if (_subscribed || _disposed)
        {
            return;
        }

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        _subscribed = true;
    }

    /// <summary>
    /// 读注册表判断系统当前是否浅色主题。
    /// </summary>
    /// <returns>读不到（键不存在 / 类型不对 / 无权限）时返回 <c>null</c>，由解析层按深色兜底。</returns>
    public static bool? ReadSystemIsLightTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(PersonalizeKeyPath, writable: false);
            if (key?.GetValue(AppsUseLightThemeValue) is not { } raw)
            {
                return null;
            }

            // 该值正常是 DWORD，但历史上出现过 REG_SZ "1" 的写法，两种都认。
            return raw switch
            {
                int i => i != 0,
                long l => l != 0,
                string s when int.TryParse(s, out var parsed) => parsed != 0,
                _ => null,
            };
        }
        catch (Exception)
        {
            // SecurityException / UnauthorizedAccessException / IOException 都只意味着"读不到"，
            // 不该因为这个让程序起不来。
            return null;
        }
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        // 只看 General 与 Color：ImmersiveColorSet 归到 General。
        // 其它类目（字体、键盘、电源…）与配色无关，没必要触发一次应用。
        if (e.Category is not (UserPreferenceCategory.General
            or UserPreferenceCategory.Color
            or UserPreferenceCategory.VisualStyle))
        {
            return;
        }

        // 系统事件线程 → UI 线程。这里只做派发，判断留给 UI 线程做（避免两次读注册表还不一致）。
        _app.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (Apply())
            {
                ThemeChanged?.Invoke(this, _applied);
            }
        }));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_subscribed)
        {
            SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
            _subscribed = false;
        }
    }
}
