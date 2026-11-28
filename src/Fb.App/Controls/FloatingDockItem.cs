using System.Windows;

namespace Fb.App.Controls;

/// <summary>
/// 悬浮 Dock 的一个目的地（页）。
///
/// <para>
/// 它只是数据：<see cref="Label"/> 是中文页名，<see cref="IconTemplate"/> 是该页的图标模板。
/// 图标之所以是 <see cref="DataTemplate"/> 而不是现成的 <see cref="UIElement"/>，是因为规格 §4.4(e)
/// 第 1 条要求每一项都必须在"透镜外"与"透镜内"两个裁剪区里**各有一份独立实例**——同一个
/// UIElement 无法同时挂在两个父级上，只有模板能被实例化两次。
/// </para>
/// </summary>
public sealed class FloatingDockItem
{
    /// <summary>页名（Dock 项下方的文字，也是 ToolTip 文本）。</summary>
    public string Label { get; set; } = string.Empty;

    /// <summary>图标模板：一个 22×22 的 <c>Viewbox</c>，内部图形用 Foreground 着色。</summary>
    public DataTemplate? IconTemplate { get; set; }
}
