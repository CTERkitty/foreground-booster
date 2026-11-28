using Fb.Core.Theming;

namespace Fb.Tests;

/// <summary>
/// T8 主题解析的回归测试。刻意覆盖"系统值读不到"与"配置值被写坏"这两条只在特定机器上
/// 才会走到的分支 —— 它们在真机上极难复现，只能靠这里守住。
/// </summary>
public static class ThemeResolverTests
{
    // ---------------- ParseMode：档位字符串解析 ----------------

    [Test]
    public static void ThemeParseAcceptsThreeCanonicalNames()
    {
        Assert.Equal(ThemeMode.System, ThemeResolver.ParseMode("System"));
        Assert.Equal(ThemeMode.Dark, ThemeResolver.ParseMode("Dark"));
        Assert.Equal(ThemeMode.Light, ThemeResolver.ParseMode("Light"));
    }

    [Test]
    public static void ThemeParseIsCaseInsensitive()
    {
        // 手改过 config.json 的用户写出小写也该被认出来，而不是静默退回"跟随系统"。
        Assert.Equal(ThemeMode.Light, ThemeResolver.ParseMode("light"));
        Assert.Equal(ThemeMode.Dark, ThemeResolver.ParseMode("DARK"));
        Assert.Equal(ThemeMode.System, ThemeResolver.ParseMode("system"));
    }

    [Test]
    public static void ThemeParseTrimsSurroundingWhitespace()
    {
        Assert.Equal(ThemeMode.Light, ThemeResolver.ParseMode("  Light\t"));
    }

    [Test]
    public static void ThemeParseFallsBackToSystemOnNullOrEmpty()
    {
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode(null));
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode(string.Empty));
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode("   "));
        Assert.Equal(ThemeMode.System, ThemeResolver.DefaultMode);
    }

    [Test]
    public static void ThemeParseFallsBackToSystemOnGarbage()
    {
        // 配置文件被写坏 / 是更早版本写的别的词 —— 都不能抛，要退回默认档。
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode("Night"));
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode("0"));
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode("Auto"));
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode("ThemeMode.System"));
    }

    [Test]
    public static void ThemeParseRejectsUndefinedNumericEnumValue()
    {
        // Enum.TryParse 对纯数字字符串是"成功"的（"7" → (ThemeMode)7）。
        // 若不过 Enum.IsDefined，config.json 里一个手滑的 7 会变成一个没有分支命中的枚举值，
        // 一路传到 switch 的 default 里 —— 那是"看起来能用但语义不明"的坏状态。
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode("7"));
        Assert.Equal(ThemeResolver.DefaultMode, ThemeResolver.ParseMode("-1"));
    }

    [Test]
    public static void ThemeParseAcceptsDefinedNumericEnumValue()
    {
        // 反过来，合法的数字写法该被认出来（JSON 里存成数字的旧文件）。
        Assert.Equal(ThemeMode.Dark, ThemeResolver.ParseMode("1"));
        Assert.Equal(ThemeMode.Light, ThemeResolver.ParseMode("2"));
    }

    // ---------------- Resolve：跟随系统 ----------------

    [Test]
    public static void ThemeSystemModeFollowsLightSystemValue()
    {
        Assert.Equal(AppTheme.Light, ThemeResolver.Resolve(ThemeMode.System, systemIsLight: true));
    }

    [Test]
    public static void ThemeSystemModeFollowsDarkSystemValue()
    {
        Assert.Equal(AppTheme.Dark, ThemeResolver.Resolve(ThemeMode.System, systemIsLight: false));
    }

    [Test]
    public static void ThemeSystemModeFallsBackToDarkWhenSystemValueUnknown()
    {
        // 注册表键缺失的精简系统：读不到时按深色（程序原生就是深色，退回深色的代价最小）。
        Assert.Equal(AppTheme.Dark, ThemeResolver.Resolve(ThemeMode.System, systemIsLight: null));
        Assert.True(ThemeResolver.AssumeDarkWhenUnknown);
    }

    // ---------------- Resolve：固定档位必须忽略系统值 ----------------

    [Test]
    public static void ThemeFixedDarkIgnoresLightSystemValue()
    {
        // 这是最容易写错的一条：固定深色时若还去参考系统值，用户切了系统主题界面就跟着变，
        // "固定"两个字就失去意义。
        Assert.Equal(AppTheme.Dark, ThemeResolver.Resolve(ThemeMode.Dark, systemIsLight: true));
        Assert.Equal(AppTheme.Dark, ThemeResolver.Resolve(ThemeMode.Dark, systemIsLight: false));
        Assert.Equal(AppTheme.Dark, ThemeResolver.Resolve(ThemeMode.Dark, systemIsLight: null));
    }

    [Test]
    public static void ThemeFixedLightIgnoresDarkSystemValue()
    {
        Assert.Equal(AppTheme.Light, ThemeResolver.Resolve(ThemeMode.Light, systemIsLight: false));
        Assert.Equal(AppTheme.Light, ThemeResolver.Resolve(ThemeMode.Light, systemIsLight: true));
        Assert.Equal(AppTheme.Light, ThemeResolver.Resolve(ThemeMode.Light, systemIsLight: null));
    }

    // ---------------- ResolveFromRaw：配置字符串 → 主题（端到端） ----------------

    [Test]
    public static void ThemeRawSystemFollowsSystemValue()
    {
        Assert.Equal(AppTheme.Light, ThemeResolver.ResolveFromRaw("System", systemIsLight: true));
        Assert.Equal(AppTheme.Dark, ThemeResolver.ResolveFromRaw("System", systemIsLight: false));
    }

    [Test]
    public static void ThemeRawGarbageBehavesLikeSystem()
    {
        // "配置坏了" 与 "配置是 System" 归宿相同，避免两套兜底逻辑互相打架。
        Assert.Equal(AppTheme.Light, ThemeResolver.ResolveFromRaw("?broken?", systemIsLight: true));
        Assert.Equal(AppTheme.Dark, ThemeResolver.ResolveFromRaw(null, systemIsLight: false));
    }

    [Test]
    public static void ThemeRawFixedBeatsSystemValue()
    {
        Assert.Equal(AppTheme.Dark, ThemeResolver.ResolveFromRaw("Dark", systemIsLight: true));
        Assert.Equal(AppTheme.Light, ThemeResolver.ResolveFromRaw("Light", systemIsLight: false));
    }

    // ---------------- 两套取值必须完全覆盖，不能漏档 ----------------

    [Test]
    public static void ThemeEveryModeResolvesToADefinedTheme()
    {
        foreach (var mode in Enum.GetValues<ThemeMode>())
        {
            foreach (bool? system in new bool?[] { true, false, null })
            {
                var theme = ThemeResolver.Resolve(mode, system);
                Assert.True(
                    theme is AppTheme.Dark or AppTheme.Light,
                    $"mode={mode} system={system} 解析出了未定义的 {theme}");
            }
        }
    }

    [Test]
    public static void ThemeEveryModeMapsToAnExistingDictionaryName()
    {
        // 字典名写错会在运行时以一个含糊的"找不到资源"异常爆掉（而且是在换主题那一刻），
        // 这里把它固定住。
        Assert.Equal("Dark.xaml", ThemeResolver.DictionaryFileName(AppTheme.Dark));
        Assert.Equal("Light.xaml", ThemeResolver.DictionaryFileName(AppTheme.Light));
    }

    [Test]
    public static void ThemeModeOfRoundTripsThroughResolve()
    {
        // ModeOf 用于"把已应用的主题反推回设置页该选中哪一档"。
        Assert.Equal(ThemeMode.Dark, ThemeResolver.ModeOf(AppTheme.Dark));
        Assert.Equal(ThemeMode.Light, ThemeResolver.ModeOf(AppTheme.Light));
    }
}
