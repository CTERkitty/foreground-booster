using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Fb.App.Controls;

/// <summary>
/// 「墨滴开关」（T41 重做）。
///
/// <para>
/// <b>为什么是空类</b>：它只是给 <see cref="ToggleButton"/> 一个可被样式定向的类型。
/// 全部视觉由 <c>App.xaml</c> 里的 <c>InkSwitchStyle</c> 的 <see cref="ControlTemplate"/> 描述，
/// 状态切换（滑钮右移 + 墨面扩散）由 <see cref="System.Windows.Trigger"/> 驱动。
/// </para>
///
/// <para>
/// <b>为什么上一版失败（重要教训）</b>：上一版继承 ToggleButton 却把整个视觉画在
/// <c>OnRender</c> 里，滑钮位置靠一个自管理的 Tween（<c>_knobX</c>）驱动，
/// 于是"状态变了"和"视觉变了"是两条独立的路：绑定回填 <c>IsChecked</c> 时不走
/// <c>OnChecked</c>，Tween 就不会更新，重绘出来滑钮还在原位 —— 表现为"按了没反应"。
/// 补了 <c>OverrideMetadata</c> 回调去手动 Jump 也只是到处打补丁。
/// 正确做法是让 WPF 的 Trigger 系统做唯一真相：<c>IsChecked</c> 一变，
/// 模板里的 Setter/Storyboard 自动生效，不存在"忘记同步"的可能。
/// </para>
///
/// <para>
/// 触摸：<see cref="ToggleButton"/> 继承自 <c>ButtonBase</c>，内置已把 TouchDown/TouchUp
/// 转成 Click 并标记 Handled，因此触摸点击开箱可用，<b>不要</b>再手动处理触摸事件
/// （上一版手动写导致一次点击切换两次，界面状态与 config 相反）。
/// </para>
/// </summary>
public sealed class InkSwitch : ToggleButton
{
    /// <summary>构造：只设与模板无关的交互属性，视觉一律交给样式。</summary>
    public InkSwitch()
    {
        Focusable = true;
        FocusVisualStyle = null;
        Cursor = System.Windows.Input.Cursors.Hand;
    }
}
