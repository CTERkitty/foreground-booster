namespace Fb.Core;

/// <summary>
/// 全局键鼠活动的对外门面（内部用的是 T7 那份 <c>GetLastInputInfo</c> 包装，
/// 它已经处理了 32 位 TickCount 回绕与 24 小时上限）。
/// </summary>
public static class UserActivity
{
    /// <summary>最近 <paramref name="seconds"/> 秒内是否有人按过键盘或点过鼠标。</summary>
    /// <remarks>
    /// 用作「这次前台切换是不是用户自己干的」的判据。测不出来时保守地返回 true
    /// （就当是用户在操作），这样自动跳过规则不会在探测失败的环境里乱开火。
    /// </remarks>
    public static bool ActiveWithin(double seconds)
    {
        if (seconds <= 0)
        {
            return true;
        }

        var sample = UserIdleProbe.Capture();
        if (!sample.Ok)
        {
            return true;
        }

        return sample.IdleMs < seconds * 1000.0;
    }
}
