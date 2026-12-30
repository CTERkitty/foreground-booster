namespace Fb.Core;

/// <summary>
/// 主窗口按当前显示器 <b>工作区（DIP）</b> 算出的最小尺寸、初始尺寸与位置。
/// 所有数值都是 WPF 的 DIP，不含任何系统调用，便于对高缩放小屏幕做纯函数回归测试。
/// </summary>
/// <param name="MinWidth">本轮窗口允许的最小宽度（不会超过工作区宽度）。</param>
/// <param name="MinHeight">本轮窗口允许的最小高度（不会超过工作区高度）。</param>
/// <param name="Width">初始宽度。</param>
/// <param name="Height">初始高度。</param>
/// <param name="Left">工作区内的左边（DIP）。</param>
/// <param name="Top">工作区内的上边（DIP）。</param>
public readonly record struct WindowFitResult(
    double MinWidth,
    double MinHeight,
    double Width,
    double Height,
    double Left,
    double Top);

/// <summary>
/// 主窗口“装得进工作区”的尺寸策略。
///
/// <para>
/// 背景（2026-12-25）：1080p + 175% 缩放时，物理工作区除以 1.75 后只剩约
/// 1097 × 585 DIP。旧版把 MinHeight 写死为 660 DIP（= 1155 物理像素），
/// 比整个工作区还高，窗口一旦创建就必然超出屏幕，也无法拖拽缩小；
/// MinWidth 980 DIP 又占了工作区的约 89%，用户想再收窄也没有余地。
/// </para>
///
/// <para>
/// 这里的约束：最小尺寸必须 ≤ 工作区（否则“能缩到的最小值”仍装不下）；
/// 常规工作区沿用原来的 980 × 960 初始尺寸；只把宽度下限降到仍能完整容纳
/// 主页 620 DIP 主开关的 780 DIP，高度下限降到 480 DIP（页面本来就可纵向滚动）。
/// </para>
/// </summary>
public static class WindowFit
{
    /// <summary>初始宽度，也是常规工作区下的宽度下限（原值，不变）。</summary>
    public const double DefaultWidth = 980;

    /// <summary>自动初始高度的上限（原值，不变）。</summary>
    public const double MaxAutoHeight = 960;

    /// <summary>窗口宽度可缩到的最小值：主页 620 DIP 胶囊 + 卡片内边距 + 页边距仍完整可见。</summary>
    public const double MinWidthLimit = 780;

    /// <summary>窗口高度可缩到的最小值：标题栏 + 至少一屏可滚动内容。</summary>
    public const double MinHeightLimit = 480;

    /// <summary>自动高度给工作区底部留出的余量（原逻辑的 130 DIP，保持不变）。</summary>
    public const double HeightReserve = 130;

    /// <summary>
    /// 按工作区（DIP）计算窗口本轮的最小尺寸、初始尺寸与居中位置。
    /// 返回的所有矩形边缘都保证工作区内；工作区比设计下限还小时，最小尺寸向它低头。
    /// </summary>
    public static WindowFitResult Fit(double workLeft, double workTop, double workWidth, double workHeight)
    {
        if (!(workWidth > 0) || !(workHeight > 0)
            || double.IsInfinity(workWidth) || double.IsInfinity(workHeight)
            || double.IsNaN(workLeft) || double.IsNaN(workTop))
        {
            throw new ArgumentOutOfRangeException(nameof(workWidth), "工作区必须是有限的、正尺寸的 DIP 矩形。");
        }

        // 关键不变量：最小尺寸永远不超过工作区，否则 WPF 会把请求的初始高度顶回最小高度。
        var minWidth = Math.Min(MinWidthLimit, workWidth);
        var minHeight = Math.Min(MinHeightLimit, workHeight);

        var width = Math.Min(DefaultWidth, workWidth);
        var maxHeight = Math.Min(MaxAutoHeight, workHeight);
        // 常规工作区沿用“高度最多 960、底部留 130”的旧逻辑；
        // 但它不得低于新的最小高度，也不得超过工作区高度。
        var height = Math.Min(maxHeight, Math.Max(MinHeightLimit, workHeight - HeightReserve));

        var left = workLeft + Math.Max(0, (workWidth - width) / 2);
        var top = workTop + Math.Max(0, (workHeight - height) / 2);

        return new WindowFitResult(minWidth, minHeight, width, height, left, top);
    }
}
