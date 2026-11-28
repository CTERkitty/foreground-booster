using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Fb.App.Converters;

/// <summary>空字符串 → Collapsed，非空 → Visible（用于恢复横幅）。</summary>
public sealed class EmptyToCollapsedConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        string.IsNullOrWhiteSpace(value as string) ? Visibility.Collapsed : Visibility.Visible;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>
/// int 与 ConverterParameter 相等 → Visible，否则 Collapsed。
/// T11：主窗只有一个内容宿主，5 个页面靠它做可见性切换（不再用 TabControl）。
/// </summary>
public sealed class IntEqualsToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is int current
            && int.TryParse(parameter as string ?? string.Empty, NumberStyles.Integer, CultureInfo.InvariantCulture, out var expected))
        {
            return current == expected ? Visibility.Visible : Visibility.Collapsed;
        }

        return Visibility.Collapsed;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

/// <summary>bool 取反（用于"禁用态"开关的 IsEnabled 绑定）。</summary>
public sealed class InverseBoolConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is bool b ? !b : true;
}

/// <summary>
/// 表格「状态」列圆点配色：跳过=灰、警告/失败=黄、其余（已应用）=绿。
/// 判定只读 Status 文案，不改 AppliedRow 的任何业务字段。
/// </summary>
/// <remarks>
/// <para>
/// <b>T9：颜色改为按主题查表，不再用静态只读字段。</b>
/// 改前是三个 <c>static readonly SolidColorBrush</c>，在类型初始化时 <c>new</c> 出来并
/// <c>Freeze()</c>，颜色永久钉死 —— 运行时切换主题时这三个点不会变色（T8 报告 §6.5 把它列为
/// "未验证项"，只读核实后确认是既有缺陷，不只是未验证）。
/// </para>
/// <para>
/// 更关键的是取值本身：改前那三个值（#9AA0A6 / #F5A623 / #3DD68C）是按深色卡片 #2B2D30 调的，
/// 放到浅色卡片 #FFFFFF 上实测对比度只有 <b>1.88 / 2.03 / 2.64</b>，全部低于 WCAG 1.4.11
/// 对非文本图元要求的 3:1 —— 浅色下这三个状态点基本"糊"在白底上。
/// </para>
/// <para>
/// <b>为什么用 <c>Application.Current.TryFindResource</c> 而不是缓存画刷</b>：
/// 转换器不是 <c>FrameworkElement</c>，挂不了 <c>SetResourceReference</c>（那要 DependencyObject
/// 且需要资源查找作用域）。它每次 <c>Convert</c> 都会被调用，而状态列只在数据更新时重绘、
/// 不在滚动热路径上逐帧调用，所以"每次查一次表"的开销可以忽略；
/// 换来的是主题一变立刻跟随，且不会因为持有旧字典的 Brush 而留下半截主题。
/// 查不到（App 尚未初始化 / 单元测试环境）时回落到深色值，保证转换器在任何上下文都可用。
/// </para>
/// </remarks>
public sealed class StatusDotBrushConverter : IValueConverter
{
    /// <summary>主题键：跳过 / 警告 / 正常。</summary>
    private const string SkippedKey = "StatusDotSkippedBrush";

    private const string WarnKey = "StatusDotWarnBrush";

    private const string OkKey = "StatusDotOkBrush";

    /// <summary>资源查不到时的兜底（= 深色值，保证任何上下文都有确定输出）。</summary>
    private static readonly SolidColorBrush SkippedFallback = Freeze(0x9A, 0xA0, 0xA6);

    private static readonly SolidColorBrush WarnFallback = Freeze(0xF5, 0xA6, 0x23);

    private static readonly SolidColorBrush OkFallback = Freeze(0x3D, 0xD6, 0x8C);

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var status = value as string ?? string.Empty;

        if (status.StartsWith("跳过", StringComparison.Ordinal))
        {
            return Lookup(SkippedKey, SkippedFallback);
        }

        if (status.Contains("警告", StringComparison.Ordinal) || status.Contains("失败", StringComparison.Ordinal))
        {
            return Lookup(WarnKey, WarnFallback);
        }

        return Lookup(OkKey, OkFallback);
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();

    /// <summary>按当前主题取画刷；取不到时用 <paramref name="fallback"/>。</summary>
    private static Brush Lookup(string key, Brush fallback)
    {
        // Application.Current 在单元测试 / 设计器里是 null，TryFindResource 也会因此不可用，
        // 所以两层都要挡。
        var app = Application.Current;
        if (app is null)
        {
            return fallback;
        }

        return app.TryFindResource(key) as Brush ?? fallback;
    }

    private static SolidColorBrush Freeze(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
