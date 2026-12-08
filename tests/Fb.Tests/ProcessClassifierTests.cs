using Fb.Core;

namespace Fb.Tests;

/// <summary>
/// T31：ProcessClassifier 硬白名单的**名字匹配**测试（此前分类器没有直接单测——
/// 既有测试都用预分类的枚举值构造快照，只测策略引擎的消费侧）。
///
/// <para>
/// 背景：T31 往 <see cref="ProcessClassifier.Layer3Coexistence"/> 新增了远程控制/串流类与
/// 游戏加速器类。这两个类目对延迟极敏感，被误压/剪工作集会直接破坏体验；而**错加一个名字
/// 会让那个正常软件永远失去优化资格**，所以这里的护栏是双向的：新条目必须命中 Whitelist，
/// 同时常见普通进程必须仍是 Normal。
/// </para>
///
/// <para>
/// 全部在内存里构造快照，不碰真实进程。调用 <see cref="ProcessClassifier.Classify"/> 时
/// 传 <c>byPid: null</c> 跳过反作弊祖先解析（那条路径有独立的测试面）。
/// </para>
/// </summary>
internal static class ProcessClassifierTests
{
    private static ProcessSnapshot Snap(string name) => new()
    {
        Pid = 4000,
        Name = name,
        SessionId = 1, // 非 0：否则会在名字匹配之前被 session0 门拦下，测不到白名单
    };

    // ---------------------------------------------------------- 远程控制 / 串流

    [Test]
    public static void ClassifierWhitelistsRemoteControlTools()
    {
        // 每个类目挑代表进程断言；全清单一致性由名字常量本身保证（同一 HashSet）。
        foreach (var name in new[] { "todesk", "todesk_service", "sunloginclient", "anydesk", "teamviewer", "rustdesk", "parsec", "moonlight", "sunshine" })
        {
            var result = ProcessClassifier.Classify(Snap(name), byPid: null);
            Assert.Equal(ProcessClassification.Whitelist, result.Classification,
                $"远程控制/串流进程 {name} 应命中 Layer3 白名单");
            Assert.True(result.Reasons.Any(r => r.StartsWith("layer3", StringComparison.Ordinal)),
                $"{name} 的原因里应带 layer3 标记");
        }
    }

    // ---------------------------------------------------------- 游戏加速器

    [Test]
    public static void ClassifierWhitelistsGameBoosters()
    {
        foreach (var name in new[] { "uu", "uupro", "leigod", "leigod_service", "qiyou" })
        {
            var result = ProcessClassifier.Classify(Snap(name), byPid: null);
            Assert.Equal(ProcessClassification.Whitelist, result.Classification,
                $"游戏加速器进程 {name} 应命中 Layer3 白名单");
        }
    }

    // ---------------------------------------------------------- 回归护栏：不误伤

    [Test]
    public static void ClassifierStillTouchesOrdinaryProcesses()
    {
        // 白名单扩容的另一半风险是"收得太宽"：这些常见进程必须仍是 Normal（可调整）。
        // thunder（迅雷）特意点名——它和"雷神加速器"一字之差，但雷神的进程名是 leigod 系，
        // thunder 必须保持 Normal（误收会连累下载工具失去优化资格）。
        foreach (var name in new[] { "notepad", "chrome", "msedge", "wechat", "thunder", "steam" })
        {
            var result = ProcessClassifier.Classify(Snap(name), byPid: null);
            Assert.Equal(ProcessClassification.Normal, result.Classification,
                $"普通进程 {name} 不应被新白名单误伤（保持可调整）");
        }
    }

    [Test]
    public static void ClassifierKeepsLayer3ExistingEntries()
    {
        // 既有条目回归护栏：改清单不许把老成员弄丢（processlasso 等）。
        foreach (var name in new[] { "processlasso", "wallpaper32", "everything" })
        {
            var result = ProcessClassifier.Classify(Snap(name), byPid: null);
            Assert.Equal(ProcessClassification.Whitelist, result.Classification,
                $"既有共存工具 {name} 必须仍在 Layer3 白名单");
        }
    }
}
