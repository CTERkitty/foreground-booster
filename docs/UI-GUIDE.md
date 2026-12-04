# Sonoma 风双主题桌面应用 UI 指南（WPF / .NET 8）

> 一份**可复用的设计系统规格 + 给 AI Agent 的生成指令**。
> 风格来源：一套 WPF/.NET 8 桌面程序，**同一套设计语言做深色与浅色两态**——圆角卡片、单一蓝色强调、底部悬浮 Dock、无系统边框的圆润窗口。
> 两套色板**各 59 个键、键名逐字对应**，支持跟随系统主题在运行时切换。所有参数都在真实程序里逐项调过，不是凭空设计的。

---

## 0. 这份指南是什么，怎么用

### 0.1 一句话

你想要一个「圆润、克制、动效跟手」的桌面应用界面——**深色和浅色两态都要有，还要能跟随系统**，就照这份指南搭。它分成五块：

| 块 | 给谁看 | 内容 |
|---|---|---|
| **第一部分 · 给 Agent 的生成指令** | AI Agent | 祈使句规则 + 可直接抄的 XAML 资源字典。**只读这一部分就能开工** |
| **第二部分 · 设计规范** | 人 | 配色表（**双主题 59 键对照**）、**主题架构**、字体阶梯、间距、尺寸、动效参数表 |
| **第三部分 · 悬浮 Dock 完整规格** | AI Agent / 人 | 一个可整份复用的复杂组件（几何 + 弹簧 + 状态机） |
| **第四部分 · 落地清单** | AI Agent | 从哪开始抄、最小可用版本 |
| **第五部分 · 自检清单** | AI Agent | 做完逐条核对 |

### 0.2 怎么把这份指南交给 Agent

**最小用法**（做普通界面，不要悬浮 Dock）：

> 这是新项目。请严格按 `UI-GUIDE.md` 的**第 0、1、2、3、4、5、6、7 节**搭建界面骨架与设计令牌（**第 2.1 节的"拆成两个色板字典"与 9.1 的 `DynamicResource` 是硬要求，不能省**），按**第 29–37 节**自检。产品需求如下：……

**完整用法**（要那套底部悬浮导航条）：

> 这是新项目。请严格按 `UI-GUIDE.md` 的**第一部分**搭整体风格，按**第三部分**实现底部悬浮导航条。产品需求如下：……（下面列出 N 个主功能页，对应导航条的 N 个图标）

**关键约定**：这份指南里所有数值都是**最终值**，不是建议区间。Agent 不要"优化"它们、不要取整、不要换成自己觉得更顺眼的数。凡是你想改的，先看**第 7 节十一条硬性禁令**和相应条目的"否则会发生什么"。

### 0.3 本指南的可移植性说明

本指南源自一个**性能类工具**程序，但**所有规则都已抽象**。文中出现的业务词（性能、内存、进程、清理……）只出现在两类位置：

1. **「示例」标注**的段落——用来说明某个设计决定当时是为了解决什么；
2. Dock 章节里的图标与页名——那是**位置占位**，换成音乐播放器的"曲库/播放/歌单"、记账 App 的"流水/统计/账户"完全成立。

凡是写成**规则**的地方，都不含业务词。

---

# 第一部分 · 给 Agent 的生成指令

## 1. 总体风格约束（先读这一节）

你要做的界面，气质是**「安静的玻璃 + 一点蓝」**——**深色态**是"安静的深色玻璃 + 一点蓝"，**浅色态**是"干净的浅灰纸面 + 同一种蓝"。两态是**同一套设计语言的两个曝光档**，不是两套风格：圆角、间距、层级、动效、蓝色语义全部共用，只有颜色值不同。

具体表现为：

1. **背景既不是纯黑、也不是纯白。** 深色态主背景在 `#1C1C1E` 附近（纯黑会让深灰卡片失去层次），浅色态在 `#F5F5F7` 附近（纯白会让白卡片失去层次）。两态都带极轻的竖向渐变（顶部略亮、底部略暗）。
2. **一切容器都是圆角。** 卡片 20、按钮 12、输入框 10、小面板 8、胶囊控件是全圆（高的一半）。
3. **卡片靠"边框 + 阴影"从背景里浮起来，不靠高对比。** 深色态卡片底 `#2B2D30` 比窗口底 `#1C1C1E` 只亮一点点；浅色态卡片是纯白 `#FFFFFF`，浮在 `#F5F5F7` 上。两态都靠 1px 描边（深色 `#3C4046` / 浅色 `#B6B6C2`）加一层柔和投影分层——但**浅色的投影要轻得多**（深色 `Opacity 0.28` → 浅色 `0.10`）。浅底反射率高，照搬深色的阴影强度会显得脏。
4. **强调色只有一个：蓝。** 深色态 `#4C8DFF`，浅色态加深为 `#1B5FD9`（同一色相；浅底上必须压暗才够对比度）。它只出现在「当前选中 / 主要动作 / 焦点」三种语义上。不要拿它做装饰。
5. **文字只有两级。** 深色态主文字 `#E8EAED`、次要 `#9AA0A6`；浅色态主文字 `#1C1C1E`、次要 `#5F6368`。不要引入第三级灰色。
6. **动效短、有物理感、绝不为动效牺牲跟手。** 按下 70ms，回弹 340ms 且带轻微过冲，跨项移动用弹簧。
7. **窗口无系统边框，四角圆润 20 DIP**，标题栏自绘，右上角是三个 macOS 风格的彩色圆点。
8. **底部有一条悬浮导航条**（若产品有多个主功能页），距窗口底 28 DIP、水平居中、整体可溢出、按下会"长大"。
9. **同一套设计语言必须出两态，并且能跟随系统。** 颜色拆成两个 `ResourceDictionary`（深 / 浅各一份、**各 59 键、键名逐字相同**），由主题服务在运行时整体替换；设置里给「跟随系统 / 固定深色 / 固定浅色」三档，默认跟随系统。**所有颜色引用一律用 `DynamicResource`**——用 `StaticResource` 会导致切主题时界面纹丝不动（原因见 9.1，这是本指南里最贵的一个坑）。

**禁止**：不要引入第三方 UI 库、图标字体、**第三方主题框架或主题库**。所有样式手写，**但必须自带双主题色板字典并支持跟随系统**——这是硬要求，不是可选项。

图标用 `Path` / `Rectangle` / `Ellipse` 的矢量数据画，颜色绑到宿主控件的 `Foreground`（这样选中态自动跟着变色）。

---

## 2. 设计令牌

把下面整段**原样**粘进 `App.xaml` 的 `<Application.Resources>`。这是全项目唯一的颜色与字体来源，任何 `.xaml` 里都不许写死十六进制颜色（本指南里出现的例外都会标注）。

### 2.1 颜色：拆成两个色板字典（结构必须照抄）

颜色**不是**直接写在 `App.xaml` 里的。必须拆成**两个 `ResourceDictionary` 文件**，放在 `Themes/` 目录下：

```
App.xaml                     ← 字体、文本样式、控件样式（引用颜色一律用 DynamicResource）
Themes/
  Dark.xaml                  ← 深色色板：59 个键
  Light.xaml                 ← 浅色色板：59 个键，键名与 Dark.xaml 逐字相同
```

**为什么必须拆**：运行时切主题的动作就是**整份替换 `MergedDictionaries` 里的那一个字典**。颜色混在 `App.xaml` 里就没法整体换掉，只能逐个键改，必然漏。

**三条硬性要求**：

1. **两套字典的键集合必须完全相同**（59 个键，一个不多一个不少）。少一个键不会报错，但那一处界面会**静默变成默认色**（透明或黑），而且只在那一套主题下出现。
2. **字典里只放颜色**（`SolidColorBrush` / `LinearGradientBrush` / `RadialGradientBrush` / `DropShadowEffect`）。字体、文本样式、控件样式留在 `App.xaml`——它们与主题无关，放进来只会让两套字典多出几十行无意义的重复。
3. **`App.xaml` 里引用颜色一律 `{DynamicResource ...}`**，绝不 `{StaticResource ...}`。原因见 **9.1**（这是本指南里最贵的坑）。

**`App.xaml` 的合并写法**（注意 `MergedDictionaries` 是**属性元素**，按 XAML 规则必须排在所有内容项**之前**，写在后面会编译报错 `MC3088`）：

```xml
<Application.Resources>
  <ResourceDictionary>

    <!-- 色板在最前：先合并基础层，后面的样式才能解析到 -->
    <ResourceDictionary.MergedDictionaries>
      <ResourceDictionary Source="Themes/Dark.xaml" />
    </ResourceDictionary.MergedDictionaries>

    <!-- 字体（与主题无关，留在这里） -->
    <FontFamily x:Key="UiFont">Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI</FontFamily>
    <FontFamily x:Key="MonoFont">Cascadia Mono, Consolas, Microsoft YaHei UI</FontFamily>

    <!-- 文本样式与全部控件样式都写在这里，颜色一律 {DynamicResource ...} -->
  </ResourceDictionary>
</Application.Resources>
```

**这里静态合并的那一份 `Dark.xaml` 是"设计期 + 启动兜底"用的**：设计器要能预览、程序启动到主题服务跑起来之前的那一瞬间要有色板可解析。运行时主题服务会把它**就位替换**掉（见 **9.5**），所以它不会被遗留在字典里变成"两份色板打架"。

**`Themes/Dark.xaml` 的骨架**（`Light.xaml` 结构完全相同，只把值换掉）：

```xml
<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">

  <!-- ===== 1. 窗口与容器 ===== -->
  <LinearGradientBrush x:Key="WindowBrush" StartPoint="0,0" EndPoint="0.2,1">
    <GradientStop Color="#212126" Offset="0" />
    <GradientStop Color="#1C1C1E" Offset="0.55" />
    <GradientStop Color="#17171A" Offset="1" />
  </LinearGradientBrush>
  <SolidColorBrush x:Key="WindowFlatBrush" Color="#1C1C1E" />
  <LinearGradientBrush x:Key="ScrimBrush" StartPoint="0.5,0" EndPoint="0.5,1">
    <GradientStop Color="#000A0B0D" Offset="0" />
    <GradientStop Color="#8C0A0B0D" Offset="0.42" />
    <GradientStop Color="#E60A0B0D" Offset="0.78" />
    <GradientStop Color="#FF07080A" Offset="1" />
  </LinearGradientBrush>
  <SolidColorBrush x:Key="CardBrush" Color="#2B2D30" />
  <!-- ……其余 55 个键，完整清单见 2.2 的 59 键对照表 -->

  <!-- ===== 2. 阴影（整支 DropShadowEffect 也作为资源，不要内联在样式里） ===== -->
  <DropShadowEffect x:Key="ShadowCardEffect" Color="#000000" BlurRadius="18"
                    ShadowDepth="4" Direction="270" Opacity="0.28" />
  <!-- ……其余 5 个 Effect -->

</ResourceDictionary>
```

> **阴影为什么也要进字典**：浅色下阴影的不透明度只有深色的 30%–45%（卡片 `0.28` → `0.10`）。如果把 `DropShadowEffect` 内联写在样式的 `Setter.Value` 里，它就**写死在加载期**了，换主题时不会跟着变——和颜色的坑是同一个（见 9.1）。整支 Effect 作为资源 + `Effect="{DynamicResource ShadowCardEffect}"` 就能跟随。
>
> **注意**：`DropShadowEffect` 是 `Freezable`，`DynamicResource` 换的是**整个实例**，不是改它的 `Opacity`。所以两套字典里各写一份完整的 `DropShadowEffect`，而不是"共用一份、切主题时改 Opacity"。

### 2.2 59 键完整对照表

**这是全项目颜色的唯一来源。** 两套值都从 `Themes/Dark.xaml` 与 `Themes/Light.xaml` 逐键实读，键名逐行一一对应。加一行前先确认两套字典都加了。

**计数口径**：共 **59 个键** = **49 个 `SolidColorBrush` + 3 个 `LinearGradientBrush` + 1 个 `RadialGradientBrush` + 6 个 `DropShadowEffect`**。两套字典的键集合**完全相同**（逐键比对，两边的差集都为空）。

| # | 令牌 | 深色值 | 浅色值 |
|---|---|---|---|
| 1 | `WindowBrush` | `#212126@0 → #1C1C1E@0.55 → #17171A@1` | `#FBFBFD@0 → #F5F5F7@0.55 → #EFEFF3@1` |
| 2 | `WindowFlatBrush` | `#1C1C1E` | `#F5F5F7` |
| 3 | `ScrimBrush` | `#000A0B0D@0 → #8C0A0B0D@0.42 → #E60A0B0D@0.78 → #FF07080A@1` | `#00EFEFF3@0 → #8CEFEFF3@0.42 → #E6EFEFF3@0.78 → #FFEFEFF3@1` |
| 4 | `CardBrush` | `#2B2D30` | `#FFFFFF` |
| 5 | `CardAltBrush` | `#33363B` | `#F2F2F5` |
| 6 | `CardHoverBrush` | `#32353A` | `#EDEDF2` |
| 7 | `DockBrush` | `#E62B2D30` | `#F2FFFFFF` |
| 8 | `BorderBrush2` | `#3C4046` | `#B6B6C2` |
| 9 | `HairlineBrush` | `#33363B` | `#E5E5EA` |
| 10 | `TextBrush` | `#E8EAED` | `#1C1C1E` |
| 11 | `TextDimBrush` | `#9AA0A6` | `#5F6368` |
| 12 | `AccentBrush` | `#4C8DFF` | `#1B5FD9` |
| 13 | `AccentDarkBrush` | `#2F5FB8` | `#16499F` |
| 14 | `DangerBrush` | `#E5484D` | `#C62828` |
| 15 | `WarnBrush` | `#F5A623` | `#8A5300` |
| 16 | `OkBrush` | `#3DD68C` | `#1B6E45` |
| 17 | `ChipBrush` | `#3A3D44` | `#E9E9EE` |
| 18 | `ChipHoverBrush` | `#454952` | `#DFDFE6` |
| 19 | `SegmentSelectedBrush` | `#4A4D55` | `#D5D5DC` |
| 20 | `FieldBrush` | `#26282C` | `#FFFFFF` |
| 21 | `SegmentHoverBrush` | `#33363B` | `#E0E0E7` |
| 22 | `AccentGradient` | `#4C8DFF@0 → #2F5FB8@1` | `#2A6BDF@0 → #16499F@1` |
| 23 | `ControlBorderBrush` | `#4A4D55` | `#A0A0AC` |
| 24 | `InputBorderBrush` | `#3C4046` | `#8E8E98` |
| 25 | `HoverOverlayBrush` | `#1FFFFFFF` | `#14000000` |
| 26 | `PressOverlayBrush` | `#33FFFFFF` | `#29000000` |
| 27 | `PopupBrush` | `#2E3034` | `#FFFFFF` |
| 28 | `ListHoverBrush` | `#35383D` | `#EDEDF2` |
| 29 | `ButtonPressedBrush` | `#4F535B` | `#D2D2DA` |
| 30 | `TextDisabledBrush` | `#5A5F66` | `#8E8E96` |
| 31 | `TrackBrush` | `#2A2D31` | `#E2E2E8` |
| 32 | `TooltipBrush` | `#F22B2D30` | `#FFFFFF` |
| 33 | `CapsuleTextBrush` | `#C8CCD2` | `#3A3A3E` |
| 34 | `KnobGrayBrush` | `#8E8E93` | `#AAAAB4` |
| 35 | `WarnBannerBrush` | `#2E2A22` | `#FFF7E8` |
| 36 | `WarnBannerBorderBrush` | `#5C4A22` | `#E0C88A` |
| 37 | `PanelTileBrush` | `#26282C` | `#F2F2F5` |
| 38 | `OnAccentTextBrush` | `#FFFFFF` | `#FFFFFF` |
| 39 | `AccentBorderBrush` | `#6FA6FF` | `#4A80E0` |
| 40 | `DangerBorderBrush` | `#FF6B6F` | `#E06A6A` |
| 41 | `ThumbBrush` | `#FFFFFF` | `#FFFFFF` |
| 42 | `SegmentSelectedTextBrush` | `#FFFFFF` | `#1C1C1E` |
| 43 | `ScrollThumbBrush` | `#4A4D55` | `#AEAEB8` |
| 44 | `CapsuleAccentBorderBrush` | `#7FB0FF` | `#4A80E0` |
| 45 | `ShadowCardEffect` | `Color=#000000 Blur=18 Depth=4 Op=0.28` | `Color=#000000 Blur=18 Depth=4 Op=0.10` |
| 46 | `ShadowCapsuleEffect` | `Color=#000000 Blur=20 Depth=5 Op=0.35` | `Color=#000000 Blur=20 Depth=5 Op=0.13` |
| 47 | `ShadowKnobEffect` | `Color=#000000 Blur=9 Depth=2 Op=0.32` | `Color=#000000 Blur=9 Depth=2 Op=0.12` |
| 48 | `ShadowAccentGlowEffect` | `Color=#4C8DFF Blur=38 Depth=0 Op=0.7` | `Color=#1B5FD9 Blur=38 Depth=0 Op=0.28` |
| 49 | `ShadowPopupEffect` | `Color=#000000 Blur=24 Depth=6 Op=0.5` | `Color=#000000 Blur=24 Depth=6 Op=0.18` |
| 50 | `ShadowThumbEffect` | `Color=#000000 Blur=8 Depth=2 Op=0.4` | `Color=#000000 Blur=8 Depth=2 Op=0.15` |
| 51 | `DockGlowBrush` | `#FFFFFFFF@0 → #78FFFFFF@0.45 → #00FFFFFF@1` | `#FF1B5FD9@0 → #781B5FD9@0.45 → #001B5FD9@1` |
| 52 | `DockLensFillBrush` | `#26FFFFFF` | `#141B5FD9` |
| 53 | `DockHoverFillBrush` | `#14FFFFFF` | `#14000000` |
| 54 | `DockLensStrokeBrush` | `#00FFFFFF` | `#661B5FD9` |
| 55 | `DockFocusRingFillBrush` | `#1AFFFFFF` | `#00000000` |
| 56 | `DockFocusRingStrokeBrush` | `#00FFFFFF` | `#1B5FD9` |
| 57 | `StatusDotSkippedBrush` | `#9AA0A6` | `#5F6368` |
| 58 | `StatusDotWarnBrush` | `#F5A623` | `#8A5300` |
| 59 | `StatusDotOkBrush` | `#3DD68C` | `#1B6E45` |

### 2.3 颜色语义（Agent 必须按这个用，不要自行发挥）

| 令牌 | 什么时候用 |
|---|---|
| `WindowBrush` | 窗口最外层背景，只此一处 |
| `WindowFlatBrush` | 需要纯色窗口底时的替代（图形/截图背景） |
| `ScrimBrush` | 内容区底部的渐隐遮罩，四段色标 |
| `CardBrush` | 所有卡片、面板的底 |
| `CardAltBrush` | 卡片**内部**的次级容器（分段控件外壳、提示框、小面板） |
| `CardHoverBrush` | 表格行 / 列表行 hover |
| `DockBrush` | 悬浮导航条本体（深色 `E6` = 90% 透明，浅色 `F2` = 95%） |
| `BorderBrush2` | 卡片描边、按钮默认描边 |
| `HairlineBrush` | 卡片内的 1px 分隔线、表格横线 |
| `TextBrush` | 所有正文与标题 |
| `TextDimBrush` | 说明文字、字段标签、未选中态 |
| `AccentBrush` | **只用于**：当前选中、主要按钮底、焦点描边、光标、选中项文字 |
| `AccentDarkBrush` | 强调渐变的暗端，不单独使用 |
| `DangerBrush` | 破坏性动作（删除、不可逆操作、紧急停止） |
| `WarnBrush` | 警告文字、警告圆点、需要注意的提示 |
| `OkBrush` | 成功状态圆点、操作已完成的确认 |
| `ChipBrush` | 按钮默认底、复选框/单选框底 |
| `ChipHoverBrush` | 按钮 hover 底、复选框 hover 底 |
| `SegmentSelectedBrush` | 分段控件选中段、列表项选中底 |
| `FieldBrush` | 输入框、列表控件的编辑底 |
| `SegmentHoverBrush` | 分段控件 hover 段底 |
| `AccentGradient` | 只有"开着的胶囊开关"用它 |
| `ControlBorderBrush` | 胶囊开关外壳描边 |
| `InputBorderBrush` | 输入框描边（**独立成键**：浅色下 `FieldBrush` 与 `CardBrush` 都是纯白，描边是识别"这是输入框"的唯一线索） |
| `HoverOverlayBrush` | 悬停高亮（覆盖层，半透明） |
| `PressOverlayBrush` | 按住高亮（覆盖层，半透明） |
| `PopupBrush` | 下拉弹出面板底 |
| `ListHoverBrush` | 列表项 hover 底 |
| `ButtonPressedBrush` | 按钮按下态底 |
| `TextDisabledBrush` | 禁用文字 |
| `TrackBrush` | 进度条底槽 |
| `TooltipBrush` | 提示气泡底 |
| `CapsuleTextBrush` | 胶囊开关关闭态文字 |
| `KnobGrayBrush` | 开关旋钮关闭态灰度层 |
| `WarnBannerBrush` | 警告横幅底 |
| `WarnBannerBorderBrush` | 警告横幅描边 |
| `PanelTileBrush` | 卡片内小面板的底 |
| `OnAccentTextBrush` | **实心底色上的文字**（主要按钮 / 危险按钮 / 选中态）。两套主题都是白 |
| `AccentBorderBrush` | 主要按钮描边 |
| `DangerBorderBrush` | 危险按钮描边 |
| `ThumbBrush` | 滑块旋钮、开关旋钮的填充 |
| `SegmentSelectedTextBrush` | 分段控件选中段文字 |
| `ScrollThumbBrush` | 滚动条滑块 |
| `CapsuleAccentBorderBrush` | 胶囊开关开启态描边 |
| `ShadowCardEffect` | 卡片投影 |
| `ShadowCapsuleEffect` | 胶囊开关外壳投影 |
| `ShadowKnobEffect` | 开关旋钮投影 |
| `ShadowAccentGlowEffect` | 开启态强调辉光 |
| `ShadowPopupEffect` | 下拉弹出面板投影 |
| `ShadowThumbEffect` | 滑块旋钮投影 |
| `DockGlowBrush` | 导航条辉光（径向渐变） |
| `DockLensFillBrush` | 透镜填充 |
| `DockHoverFillBrush` | 项悬停高亮填充 |
| `DockLensStrokeBrush` | 透镜描边 |
| `DockFocusRingFillBrush` | 键盘焦点环填充 |
| `DockFocusRingStrokeBrush` | 键盘焦点环描边 |
| `StatusDotSkippedBrush` | 状态圆点·跳过/中性 |
| `StatusDotWarnBrush` | 状态圆点·警告 |
| `StatusDotOkBrush` | 状态圆点·成功 |

**两态同值的局部色**（不进色板字典，直接写死在对应控件的模板里——它们在深浅两态下**取值相同**，所以写死是安全的）：

| 用途 | 值 | 说明 |
|---|---|---|
| 窗口关闭点 | `#FF5F57` | 三个圆点之一，两态同值 |
| 窗口最小化点 | `#FEBC2E` | 同上 |
| 窗口最大化点 | `#28C840` | 同上 |
| 按钮按下遮罩（渐变） | `#5C000000` → `#00000000` | 两态同值：都是"从上往下压暗" |

**规则**：**除了上面这 4 个值，任何地方都不许写死十六进制颜色。** 需要在某个主题下单独变色的局部值，也要两套各写一份并用 `DataTrigger` 切换——**不要**图省事只写一份。

### 2.4 字体与字号阶梯

**字体栈**（照抄，不要改顺序——第一个是变量字体，第二个是通用回退，第三个保证中文不糊）：

```xml
<FontFamily x:Key="UiFont">Segoe UI Variable Display, Segoe UI, Microsoft YaHei UI</FontFamily>
<FontFamily x:Key="MonoFont">Cascadia Mono, Consolas, Microsoft YaHei UI</FontFamily>
```

**核心阶梯只有 6 档**，其他都是页面内一次性的强调值：

| 档位 | 用途 | 字重 |
|---|---|---|
| **30** | 大数字（仪表盘式关键指标） | SemiBold |
| **16** | 卡片内小节标题 | SemiBold |
| **14** | 正文默认（`TextBlock` 的全局默认值） | Normal |
| **13.5** | 所有**交互控件**内的文字（按钮 / 输入框 / 复选框 / 下拉框 / 表格） | Normal |
| **13** | 说明文字、等宽路径、状态行 | Normal |
| **11.5** | 悬浮导航条的项标签 | Normal |

**一次性强调值**（只在特定页面出现，不要扩散成全项目阶梯）：`26`（页面级超大数字）、`20`（页面级重点实体名）、`19`（胶囊开关文案）、`18`（操作结果主行）、`15`（分段控件段文字）、`12.5`（只读等宽路径框）、`12`（提示气泡）。

**四条文本样式**（照抄）：

```xml
<!-- 全局默认：正文 14、自动换行 -->
<Style TargetType="TextBlock">
  <Setter Property="Foreground" Value="{DynamicResource TextBrush}" />
  <Setter Property="FontFamily" Value="{StaticResource UiFont}" />
  <Setter Property="FontSize" Value="14" />
  <Setter Property="TextWrapping" Value="Wrap" />
</Style>

<!-- 卡片小节标题 -->
<Style x:Key="SectionTitle" TargetType="TextBlock"
       BasedOn="{StaticResource {x:Type TextBlock}}">
  <Setter Property="FontSize" Value="16" />
  <Setter Property="FontWeight" Value="SemiBold" />
  <Setter Property="TextWrapping" Value="NoWrap" />
  <Setter Property="Margin" Value="0,0,0,14" />
</Style>

<!-- 次要说明文字 -->
<Style x:Key="DimText" TargetType="TextBlock"
       BasedOn="{StaticResource {x:Type TextBlock}}">
  <Setter Property="FontSize" Value="13" />
  <Setter Property="Foreground" Value="{DynamicResource TextDimBrush}" />
  <Setter Property="TextWrapping" Value="Wrap" />
  <Setter Property="Margin" Value="0,4,0,0" />
</Style>

<!-- 大数字 -->
<Style x:Key="BigValue" TargetType="TextBlock"
       BasedOn="{StaticResource {x:Type TextBlock}}">
  <Setter Property="FontSize" Value="30" />
  <Setter Property="FontWeight" Value="SemiBold" />
  <Setter Property="TextWrapping" Value="NoWrap" />
</Style>

<!-- 等宽（路径 / ID / 标记） -->
<Style x:Key="MonoText" TargetType="TextBlock"
       BasedOn="{StaticResource {x:Type TextBlock}}">
  <Setter Property="FontSize" Value="13" />
  <Setter Property="FontFamily" Value="{StaticResource MonoFont}" />
  <Setter Property="Foreground" Value="{DynamicResource TextDimBrush}" />
  <Setter Property="TextWrapping" Value="NoWrap" />
  <Setter Property="TextTrimming" Value="CharacterEllipsis" />
</Style>
```

**排版规则**：

1. 节标题 → 紧跟一行 `DimText` 说明，且说明行的上边距写成**负值**（`Margin="0,-10,0,14"`）来抵消 `SectionTitle` 自带的 14 下边距——这是因为两款样式各自的下边距叠起来会有 28，视觉上标题与说明之间会空得离谱。
2. 任何可能很长的单行文本（路径、设备名、进程名）必须给 `TextTrimming="CharacterEllipsis"` + `TextWrapping="NoWrap"`，或者给 `TextWrapping="Wrap"`。**不许出现横向溢出**。
3. 等宽字体只用于「机器产生的字符串」（路径、ID、寄存器值、坐标）。人看的文案一律用 UI 字体。

### 2.5 圆角阶梯

**只有这些值，不要发明新的**：

| 半径 | 用在哪 |
|---|---|
| **20** | 卡片、窗口外壳（`CornerRadius="20"`） |
| **12** | 按钮、下拉弹出面板、列表控件外框 |
| **11** | 按钮内部的按下遮罩（= 12 − 1，比父级小 1 以免盖住描边） |
| **10** | 输入框 |
| **8** | 卡片内小面板、提示气泡、下拉选项、列表项 |
| **6** | 复选框 |
| **5** | 进度条（= 高度 10 / 2） |
| **3** | 滚动条滑块（宽 6，全圆） |
| **全圆** | 圆角值 = 高度 / 2：分段控件容器 28、分段段 24、胶囊开关 38（高 76）、导航条 34（高 68）、导航项 hover 26 |

**规则**：任何"胶囊形"控件（分段控件、开关、导航条）的圆角**永远写成高度的一半**，并在注释里写清这个关系。改高度时必须同步改圆角。

### 2.6 间距体系

用 4 的倍数与几个固定值。**不要写 5、7、9、11、13 这种数**。

| 值 | 用途 |
|---|---|
| **4** | 图标与文字之间、元素内边距微调 |
| **8** | 相邻控件之间的紧间距 |
| **10** | 按钮之间的水平间距（`Margin="0,0,10,0"`） |
| **12** | 输入框内边距、列表项上下内边距 |
| **14** | 卡片内小节标题的下间距 |
| **16** | 卡片之间的垂直间距（`Margin="0,0,0,16"`） |
| **18** | 页面内容区上边距 |
| **20** | 页面左右边距的备选值 |
| **22** | 卡片左右内边距 |
| **28** | **页面左右边距、标题栏左右边距**（必须一致，见第 6 节） |
| **118** | 页面内容区下边距（给悬浮导航条留白） |
| **138** | 底部渐隐遮罩的高度 |

### 2.7 阴影

统一用 `DropShadowEffect`，方向一律 `270`（向下）：

| 对象 | Color | BlurRadius | ShadowDepth | Opacity |
|---|---|---|---|---|
| 卡片 | `#000000` | 18 | 4 | 0.28 |
| 悬浮导航条 | `#000000` | 32 | 10 | 0.55 |
| 胶囊开关外壳 | `#000000` | 20 | 5 | 0.35 |
| 开关旋钮 | `#000000` | 9 | 2 | 0.32 |
| 下拉弹出面板 | `#000000` | 24 | 6 | 0.5 |
| 滑块旋钮 | `#000000` | 8 | 2 | 0.4 |
| 开启态强调辉光 | `#4C8DFF` | 38 | 0 | 0.7 |

**性能规则**：**频繁重绘的大面积容器不要投影**。含表格、长列表、会滚动的卡片一律用下面这个 `CardFlat`：

```xml
<Style x:Key="Card" TargetType="Border">
  <Setter Property="Background" Value="{DynamicResource CardBrush}" />
  <Setter Property="BorderBrush" Value="{DynamicResource BorderBrush2}" />
  <Setter Property="BorderThickness" Value="1" />
  <Setter Property="CornerRadius" Value="20" />
  <Setter Property="Padding" Value="22,20" />
  <Setter Property="Margin" Value="0,0,0,16" />
  <Setter Property="SnapsToDevicePixels" Value="True" />
  <Setter Property="Effect">
    <Setter.Value>
      <DropShadowEffect Color="#000000" BlurRadius="18" ShadowDepth="4"
                        Direction="270" Opacity="0.28" />
    </Setter.Value>
  </Setter>
</Style>

<!-- 有表格 / 长列表的卡片用它：不投影 -->
<Style x:Key="CardFlat" TargetType="Border" BasedOn="{StaticResource Card}">
  <Setter Property="Effect" Value="{x:Null}" />
</Style>
```

---

## 3. 组件规格

### 3.1 卡片

见 2.7 的 `Card` / `CardFlat`。用法：

```xml
<Border Style="{StaticResource Card}">
  <StackPanel>
    <TextBlock Text="小节标题" Style="{StaticResource SectionTitle}" />
    <TextBlock Text="一句话说明" Style="{StaticResource DimText}" Margin="0,-10,0,12" />
    <!-- 内容 -->
  </StackPanel>
</Border>
```

**规则**：

1. 一个页面由若干卡片纵向排列组成，卡片之间靠 `Card` 自带的 `Margin="0,0,0,16"` 分开。不要在页面容器上再写间距。
2. 卡片内**只放一个** `StackPanel` 作为根，所有内容靠 `Margin` 各自控制间距。不要嵌套更多 `Card`（要分组就用 `CardAltBrush` 底的小面板，圆角 8）。
3. 卡片内的水平分隔线用 `Border`，高度 1、底色 `HairlineBrush`：

```xml
<Border Height="1" Background="{DynamicResource HairlineBrush}" Margin="0,16,0,14" />
```

4. 卡片内的按钮组用 `WrapPanel`（不用 `StackPanel`，窄窗口下能自动折行）。

### 3.2 按钮

三类 + 默认，都基于同一个模板。**先把默认 `Button` 样式整体换掉**（WPF 默认模板是浅色系统风，不换就白底白字）：

```xml
<Style TargetType="Button">
  <Setter Property="Background" Value="{DynamicResource ChipBrush}" />
  <Setter Property="Foreground" Value="{DynamicResource TextBrush}" />
  <Setter Property="BorderBrush" Value="{DynamicResource ControlBorderBrush}" />
  <Setter Property="BorderThickness" Value="1" />
  <Setter Property="Padding" Value="16,9" />
  <Setter Property="Margin" Value="0,0,10,0" />
  <Setter Property="FontFamily" Value="{StaticResource UiFont}" />
  <Setter Property="FontSize" Value="13.5" />
  <Setter Property="Cursor" Value="Hand" />
  <Setter Property="SnapsToDevicePixels" Value="True" />
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="Button">
        <Border x:Name="Bd"
                Background="{TemplateBinding Background}"
                BorderBrush="{TemplateBinding BorderBrush}"
                BorderThickness="{TemplateBinding BorderThickness}"
                CornerRadius="12"
                RenderTransformOrigin="0.5,0.5">
          <Border.RenderTransform>
            <ScaleTransform x:Name="BdScale" ScaleX="1" ScaleY="1" />
          </Border.RenderTransform>
          <Grid>
            <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center"
                              Margin="{TemplateBinding Padding}" />
            <!-- 按下时从上方压下来的暗色遮罩 -->
            <Border x:Name="PressShade" CornerRadius="11" IsHitTestVisible="False" Opacity="0">
              <Border.Background>
                <LinearGradientBrush StartPoint="0,0" EndPoint="0,1">
                  <GradientStop Color="#5C000000" Offset="0" />
                  <GradientStop Color="#00000000" Offset="0.65" />
                </LinearGradientBrush>
              </Border.Background>
            </Border>
          </Grid>
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True">
            <Setter TargetName="Bd" Property="Background" Value="{DynamicResource ChipHoverBrush}" />
          </Trigger>
          <Trigger Property="IsPressed" Value="True">
            <Setter TargetName="Bd" Property="Background" Value="{DynamicResource ButtonPressedBrush}" />
          </Trigger>
          <Trigger Property="IsEnabled" Value="False">
            <Setter TargetName="Bd" Property="Opacity" Value="0.42" />
          </Trigger>

          <!-- 按下：快（70ms） -->
          <EventTrigger RoutedEvent="PreviewMouseLeftButtonDown">
            <BeginStoryboard>
              <Storyboard>
                <DoubleAnimation Storyboard.TargetName="BdScale"
                                 Storyboard.TargetProperty="ScaleX" To="0.96" Duration="0:0:0.07" />
                <DoubleAnimation Storyboard.TargetName="BdScale"
                                 Storyboard.TargetProperty="ScaleY" To="0.96" Duration="0:0:0.07" />
                <DoubleAnimation Storyboard.TargetName="PressShade"
                                 Storyboard.TargetProperty="Opacity" To="1" Duration="0:0:0.09" />
              </Storyboard>
            </BeginStoryboard>
          </EventTrigger>

          <!-- 松开：慢（340ms）且带过冲 -->
          <EventTrigger RoutedEvent="PreviewMouseLeftButtonUp">
            <BeginStoryboard>
              <Storyboard>
                <DoubleAnimation Storyboard.TargetName="BdScale"
                                 Storyboard.TargetProperty="ScaleX" To="1" Duration="0:0:0.34">
                  <DoubleAnimation.EasingFunction>
                    <BackEase EasingMode="EaseOut" Amplitude="0.55" />
                  </DoubleAnimation.EasingFunction>
                </DoubleAnimation>
                <DoubleAnimation Storyboard.TargetName="BdScale"
                                 Storyboard.TargetProperty="ScaleY" To="1" Duration="0:0:0.34">
                  <DoubleAnimation.EasingFunction>
                    <BackEase EasingMode="EaseOut" Amplitude="0.55" />
                  </DoubleAnimation.EasingFunction>
                </DoubleAnimation>
                <DoubleAnimation Storyboard.TargetName="PressShade"
                                 Storyboard.TargetProperty="Opacity" To="0" Duration="0:0:0.14" />
              </Storyboard>
            </BeginStoryboard>
          </EventTrigger>

          <!-- 兜底：按住后把鼠标拖出按钮再松开，不会触发 ButtonUp，靠失去捕获复位 -->
          <EventTrigger RoutedEvent="LostMouseCapture">
            <BeginStoryboard>
              <Storyboard>
                <DoubleAnimation Storyboard.TargetName="BdScale"
                                 Storyboard.TargetProperty="ScaleX" To="1" Duration="0:0:0.26">
                  <DoubleAnimation.EasingFunction>
                    <BackEase EasingMode="EaseOut" Amplitude="0.55" />
                  </DoubleAnimation.EasingFunction>
                </DoubleAnimation>
                <DoubleAnimation Storyboard.TargetName="BdScale"
                                 Storyboard.TargetProperty="ScaleY" To="1" Duration="0:0:0.26">
                  <DoubleAnimation.EasingFunction>
                    <BackEase EasingMode="EaseOut" Amplitude="0.55" />
                  </DoubleAnimation.EasingFunction>
                </DoubleAnimation>
                <DoubleAnimation Storyboard.TargetName="PressShade"
                                 Storyboard.TargetProperty="Opacity" To="0" Duration="0:0:0.14" />
              </Storyboard>
            </BeginStoryboard>
          </EventTrigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>

<!-- 实心底色按钮的文字模板：**必须配它，否则设置的上 Foreground 永远不生效**。
     原因：Button 的 Content 是字符串时，ContentPresenter 会自动创建一个 TextBlock 来接住它，
     而这个隐式创建的 TextBlock 会套用那条件 `TargetType="TextBlock"`（无 x:Key）的隐式样式。
     那条样式里的 Foreground 优先级**高于**继承值，于是 PrimaryButton / DangerButton 上写的
     Foreground 永远传不到文字上——实测过：修之前浅色下按钮文字落在 TextBrush 上
     （深字压深蓝底，对比度只有 2.99，不到 AA 4.5），而本意要用的白字是 5.70。
     修法是显式给一个 ContentTemplate，从宿主 Button 取 Foreground（与 Dock 图标同一手法）。 -->
<DataTemplate x:Key="SolidButtonText">
  <TextBlock Text="{Binding}"
             Foreground="{Binding Foreground, RelativeSource={RelativeSource AncestorType=Button}}"
             TextWrapping="Wrap" TextAlignment="Center"
             HorizontalAlignment="Center" VerticalAlignment="Center" />
</DataTemplate>

<!-- 主要动作：一屏最多一个 -->
<Style x:Key="PrimaryButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
  <Setter Property="Background" Value="{DynamicResource AccentBrush}" />
  <Setter Property="BorderBrush" Value="{DynamicResource AccentBorderBrush}" />
  <Setter Property="Foreground" Value="{DynamicResource OnAccentTextBrush}" />
  <Setter Property="ContentTemplate" Value="{StaticResource SolidButtonText}" />
  <Setter Property="FontWeight" Value="SemiBold" />
  <Setter Property="Padding" Value="22,10" />
</Style>

<!-- 次要动作：透明底 -->
<Style x:Key="GhostButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
  <Setter Property="Background" Value="Transparent" />
  <Setter Property="BorderBrush" Value="{DynamicResource BorderBrush2}" />
</Style>

<!-- 破坏性 / 不可逆动作 -->
<Style x:Key="DangerButton" TargetType="Button" BasedOn="{StaticResource {x:Type Button}}">
  <Setter Property="Background" Value="{DynamicResource DangerBrush}" />
  <Setter Property="BorderBrush" Value="{DynamicResource DangerBorderBrush}" />
  <Setter Property="Foreground" Value="{DynamicResource OnAccentTextBrush}" />
  <Setter Property="ContentTemplate" Value="{StaticResource SolidButtonText}" />
  <Setter Property="FontWeight" Value="SemiBold" />
  <Setter Property="Padding" Value="22,10" />
</Style>
```

**按钮使用规则**：

0. **默认 `Button` 样式整体换掉、实心底按钮配 `SolidButtonText` 模板**——这两件事不做，WPF 会给出一套浅色系统风控件，或者出现"设了 Foreground 却不变色"的怪事（见上面模板处的说明）。
1. **一屏最多一个 `PrimaryButton`**。它是"你现在最该点的那个"。
2. 破坏性动作一律 `DangerButton`，且**必须**在它附近给出后果说明（`DimText`），不允许"点下去才知道"。
3. 一排按钮用 `WrapPanel`，靠按钮自带的 `Margin="0,0,10,0"` 分开。
4. 按钮文字超过 6 个汉字就要考虑加宽 `Padding`，别让它挤成两行（按钮文字默认不换行）。

### 3.3 分段控件（2–5 选一）

结构是：**外层一个 `CardAltBrush` 底的圆角 28 胶囊，内层若干等宽 `RadioButton`，高度 48**：

```xml
<Border Background="{DynamicResource CardAltBrush}" CornerRadius="28" Padding="4"
        MaxWidth="620" HorizontalAlignment="Stretch">
  <UniformGrid Columns="4" Height="48">
    <RadioButton Style="{StaticResource SegmentRadio}" GroupName="Tier" Content="选项一" />
    <RadioButton Style="{StaticResource SegmentRadio}" GroupName="Tier" Content="选项二" />
    <RadioButton Style="{StaticResource SegmentRadio}" GroupName="Tier" Content="选项三" />
    <RadioButton Style="{StaticResource SegmentRadio}" GroupName="Tier" Content="选项四"
                 IsEnabled="False" ToolTip="为什么这个选项暂时不能用" />
  </UniformGrid>
</Border>
```

```xml
<Style x:Key="SegmentRadio" TargetType="RadioButton">
  <Setter Property="Foreground" Value="{DynamicResource TextDimBrush}" />
  <Setter Property="FontFamily" Value="{StaticResource UiFont}" />
  <Setter Property="FontSize" Value="15" />
  <Setter Property="Cursor" Value="Hand" />
  <Setter Property="HorizontalContentAlignment" Value="Center" />
  <Setter Property="VerticalContentAlignment" Value="Center" />
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="RadioButton">
        <Border x:Name="Seg" Background="Transparent" CornerRadius="24" Margin="3,0">
          <ContentPresenter HorizontalAlignment="Center" VerticalAlignment="Center" />
        </Border>
        <ControlTemplate.Triggers>
          <MultiTrigger>
            <MultiTrigger.Conditions>
              <Condition Property="IsMouseOver" Value="True" />
              <Condition Property="IsChecked" Value="False" />
            </MultiTrigger.Conditions>
            <Setter TargetName="Seg" Property="Background" Value="{DynamicResource SegmentHoverBrush}" />
            <Setter Property="Foreground" Value="{DynamicResource TextBrush}" />
          </MultiTrigger>
          <Trigger Property="IsChecked" Value="True">
            <Setter TargetName="Seg" Property="Background" Value="{DynamicResource SegmentSelectedBrush}" />
            <Setter Property="Foreground" Value="{DynamicResource SegmentSelectedTextBrush}" />
            <Setter Property="FontWeight" Value="SemiBold" />
          </Trigger>
          <Trigger Property="IsEnabled" Value="False">
            <Setter Property="Foreground" Value="{DynamicResource TextDisabledBrush}" />
            <Setter TargetName="Seg" Property="Background" Value="Transparent" />
            <Setter Property="Cursor" Value="Arrow" />
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
```

**规则**：

1. **不要摆假开关**。某个选项当前不可用，就 `IsEnabled="False"` + 一个说明原因的 `ToolTip`，或者干脆不渲染这一项。不要做一个点了没反应的段。
2. 段数由 `UniformGrid.Columns` 决定；段宽自动等分，**不要**手动设每段宽度。
3. 段的自带 `Margin="3,0"` 是让选中块与外壳之间留出 3px 呼吸位，不要去掉。

### 3.4 开关：圆角胶囊（CapsuleToggle）

这是"开/关一个大功能"的主控件：**620 × 76**、圆角 38、左侧一个 60×60 白色旋钮滑动到右侧，开启时整体变成蓝色渐变并发光。

```xml
<Style x:Key="CapsuleToggle" TargetType="Button">
  <Setter Property="Height" Value="76" />
  <Setter Property="FontSize" Value="19" />
  <Setter Property="FontWeight" Value="SemiBold" />
  <Setter Property="Foreground" Value="{DynamicResource CapsuleTextBrush}" />
  <Setter Property="Background" Value="{DynamicResource ChipBrush}" />
  <Setter Property="FontFamily" Value="{StaticResource UiFont}" />
  <Setter Property="Cursor" Value="Hand" />
  <Setter Property="HorizontalContentAlignment" Value="Center" />
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="Button">
        <Grid>
          <Border x:Name="Capsule" CornerRadius="38"
                  Background="{TemplateBinding Background}"
                  BorderBrush="{DynamicResource ControlBorderBrush}" BorderThickness="1">
            <Border.Effect>
              <DropShadowEffect Color="#000000" BlurRadius="20" ShadowDepth="5"
                                Direction="270" Opacity="0.35" />
            </Border.Effect>
          </Border>

          <Border x:Name="Hover" CornerRadius="38" Background="{DynamicResource HoverOverlayBrush}"
                  Visibility="Collapsed" />

          <!-- 旋钮：60×60，左对齐，靠 TranslateTransform 滑动 -->
          <Grid x:Name="Knob" Width="60" Height="60" HorizontalAlignment="Left"
                Margin="9,0,0,0">
            <Grid.RenderTransform>
              <TranslateTransform x:Name="KnobShift" X="0" />
            </Grid.RenderTransform>
            <Ellipse Fill="{DynamicResource ThumbBrush}">
              <Ellipse.Effect>
                <DropShadowEffect Color="#000000" BlurRadius="9" ShadowDepth="2"
                                  Direction="270" Opacity="0.32" />
              </Ellipse.Effect>
            </Ellipse>
            <!-- 关闭态的灰度层：开启时淡出到 0 -->
            <Ellipse x:Name="KnobGray" Fill="{DynamicResource KnobGrayBrush}" />
          </Grid>

          <!-- 文案左右各留 80：给旋钮让位，同时保证文字真正居中 -->
          <ContentPresenter x:Name="Label" HorizontalAlignment="Center"
                            VerticalAlignment="Center" Margin="80,0,80,0" />
        </Grid>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True">
            <Setter TargetName="Hover" Property="Visibility" Value="Visible" />
          </Trigger>
          <Trigger Property="IsPressed" Value="True">
            <Setter TargetName="Hover" Property="Visibility" Value="Visible" />
            <Setter TargetName="Hover" Property="Background" Value="{DynamicResource PressOverlayBrush}" />
          </Trigger>
          <Trigger Property="IsEnabled" Value="False">
            <Setter Property="Opacity" Value="0.5" />
          </Trigger>

          <!-- 开启态：换 DataTrigger，Binding 到你的 IsOn 属性 -->
          <DataTrigger Binding="{Binding IsOn}" Value="True">
            <DataTrigger.EnterActions>
              <BeginStoryboard>
                <Storyboard>
                  <DoubleAnimation Storyboard.TargetName="KnobShift"
                                   Storyboard.TargetProperty="X" To="542"
                                   Duration="0:0:0.34">
                    <DoubleAnimation.EasingFunction>
                      <CubicEase EasingMode="EaseOut" />
                    </DoubleAnimation.EasingFunction>
                  </DoubleAnimation>
                  <DoubleAnimation Storyboard.TargetName="KnobGray"
                                   Storyboard.TargetProperty="Opacity" To="0"
                                   Duration="0:0:0.22" />
                </Storyboard>
              </BeginStoryboard>
            </DataTrigger.EnterActions>
            <DataTrigger.ExitActions>
              <BeginStoryboard>
                <Storyboard>
                  <DoubleAnimation Storyboard.TargetName="KnobShift"
                                   Storyboard.TargetProperty="X" To="0"
                                   Duration="0:0:0.34">
                    <DoubleAnimation.EasingFunction>
                      <CubicEase EasingMode="EaseOut" />
                    </DoubleAnimation.EasingFunction>
                  </DoubleAnimation>
                  <DoubleAnimation Storyboard.TargetName="KnobGray"
                                   Storyboard.TargetProperty="Opacity" To="1"
                                   Duration="0:0:0.22" />
                </Storyboard>
              </BeginStoryboard>
            </DataTrigger.ExitActions>
            <Setter TargetName="Capsule" Property="Background" Value="{DynamicResource AccentGradient}" />
            <Setter TargetName="Capsule" Property="BorderBrush" Value="{DynamicResource CapsuleAccentBorderBrush}" />
            <Setter TargetName="Capsule" Property="Effect">
              <Setter.Value>
                <DropShadowEffect Color="#4C8DFF" BlurRadius="38" ShadowDepth="0" Opacity="0.7" />
              </Setter.Value>
            </Setter>
            <Setter Property="Foreground" Value="{DynamicResource OnAccentTextBrush}" />
          </DataTrigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
```

**关键数字**：

- 开关宽 **620**，高 **76**，圆角 **38**（= 高 / 2）。
- 旋钮 **60×60**，左边距 **9**（= (76 − 60) / 2 + 1，让旋钮视觉上居中留 1px 描边位）。
- `KnobShift.X` 的终点 = **620 − 60 − 9 − 9 = 542**。**如果改了开关宽度，这个数必须重算**，否则旋钮会停在半路或撞出边框。
- 文案左右各留 80（`Margin="80,0,80,0"`）：因为旋钮占了左侧 78px，不留白的话文字看起来会偏右。

**规则**：开关文案里**自带档位/状态说明**，不要再在下面另起一行副文字（曾在按钮下方加过一行副文字，视觉上变成三段，被要求合并）。

### 3.5 输入控件

```xml
<Style TargetType="TextBox">
  <Setter Property="Background" Value="{DynamicResource FieldBrush}" />
  <Setter Property="Foreground" Value="{DynamicResource TextBrush}" />
  <Setter Property="BorderBrush" Value="{DynamicResource BorderBrush2}" />
  <Setter Property="BorderThickness" Value="1" />
  <Setter Property="Padding" Value="12,9" />
  <Setter Property="CaretBrush" Value="{DynamicResource AccentBrush}" />
  <Setter Property="SelectionBrush" Value="{DynamicResource AccentBrush}" />
  <Setter Property="FontFamily" Value="{StaticResource UiFont}" />
  <Setter Property="FontSize" Value="13.5" />
  <Setter Property="VerticalContentAlignment" Value="Center" />
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="TextBox">
        <Border x:Name="Bd" Background="{TemplateBinding Background}"
                BorderBrush="{TemplateBinding BorderBrush}"
                BorderThickness="{TemplateBinding BorderThickness}"
                CornerRadius="10" SnapsToDevicePixels="True">
          <!-- 这两行**不要**加回来（2026-12-04 踩过的坑）：
               · Margin="{TemplateBinding Padding}" —— WPF **已经**会把 TextBox.Padding 自动写进
                 PART_ContentHost.Padding，这里再叠一次 Margin 就是**二次扣减**。在固定高度的
                 输入框上（例如 Height="30" + Padding="12,9"）会把可用视口压到 **0**，
                 症状是"框能点、能聚焦、Tab 能移走焦点，但**打不进字、也看不到插入光标**"
                 （字其实进了 TextBox，只是没地方绘制）。
               · VerticalAlignment="{TemplateBinding VerticalContentAlignment}" —— 控件自身在父
                 容器中的对齐 ≠ 内容在控件内的对齐，属属性误用。
               正确做法：只保留 Focusable 与两个滚动条设置；需要控制高度时，用**本地**
                 Padding 或 Height 来调，不要动 PART_ContentHost 的外边距。 -->
          <ScrollViewer x:Name="PART_ContentHost"
                        Focusable="False"
                        HorizontalScrollBarVisibility="Hidden"
                        VerticalScrollBarVisibility="Hidden" />
        </Border>
        <ControlTemplate.Triggers>
          <Trigger Property="IsMouseOver" Value="True">
            <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource InputBorderBrush}" />
          </Trigger>
          <Trigger Property="IsKeyboardFocusWithin" Value="True">
            <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource AccentBrush}" />
          </Trigger>
          <Trigger Property="IsEnabled" Value="False">
            <Setter TargetName="Bd" Property="Opacity" Value="0.5" />
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>

<!-- 只读的路径 / ID 展示框：无边框、等宽、可选可复制 -->
<Style x:Key="ReadOnlyPathBox" TargetType="TextBox" BasedOn="{StaticResource {x:Type TextBox}}">
  <Setter Property="IsReadOnly" Value="True" />
  <Setter Property="Background" Value="Transparent" />
  <Setter Property="BorderThickness" Value="0" />
  <Setter Property="Padding" Value="0" />
  <Setter Property="FontFamily" Value="{StaticResource MonoFont}" />
  <Setter Property="FontSize" Value="12.5" />
  <Setter Property="Foreground" Value="{DynamicResource TextDimBrush}" />
  <Setter Property="TextWrapping" Value="NoWrap" />
</Style>
```

**规则**：

1. 输入框底色 `FieldBrush` **比卡片底更暗**，形成"凹陷"语义。不要把输入框做成比卡片亮的色。
2. 焦点态用蓝描边，不用外发光，不用改变高度/边距（改尺寸会导致整行抖动）。
3. 只读信息（路径、ID、句柄）一律用 `ReadOnlyPathBox`——**不要用 `TextBlock`**：`TextBox` 才能选中复制。这是本风格的硬约定：**凡是用户可能需要复制的东西，都要能选中**。

### 3.6 复选框、单选框、下拉框、列表、滑块、进度条

这五个控件的 WPF 默认模板都是浅色系统风，必须整体换掉。要点：

**复选框（CheckBox）**：20×20 圆角 6 的方块（`ChipBrush` 底、`#4A4D55` 描边），选中时变 `AccentBrush`，白色对勾用 `Path` 画（`StrokeThickness="2"`，圆头端点）。文字左间距 10。禁用时整体 `Opacity=0.45`。

**单选框（RadioButton）**：20×20 圆形（底与描边同复选框），选中时圆底变 `AccentBrush`，内嵌 8×8 白色圆点。文字左间距 10。

**下拉框（ComboBox）**：高 38、圆角 10、底 `ChipBrush`、右侧一个 10×5 的 `Path` 箭头（`TextDimBrush`）。弹出面板：底 `#2E3034`、圆角 12、`BlurRadius=24` 的投影、`PopupAnimation="Fade"`、`MaxHeight=260`。选项：圆角 8、hover 用 `SegmentSelectedBrush`、选中用 `AccentBrush` + 白字。

**列表（ListBox）**：外框底 `FieldBrush`、圆角 12、内边距 `0,4`。列表项：圆角 8、`Margin="4,1"`、内边距 `12,8`、hover 用 `#35383D`、选中用 `SegmentSelectedBrush` + 白字。

**滑块（Slider）**：轨道高 6（`CornerRadius=3`），已填充部分 `AccentBrush`、未填充 `ChipBrush`；旋钮 18×18 白色圆，2px 蓝描边，带 `BlurRadius=8` 投影。

**进度条（ProgressBar）**：高 10、圆角 5，底槽 `#2A2D31`、指示条 `AccentBrush`。

**表格（DataGrid）**：透明底、无外框、只画横线（`HairlineBrush`）、行高 40、表头高 38、表头文字 `TextDimBrush` 13、单元格文字 `TextBrush` 13.5、单元格左右内边距 10、行 hover 用 `CardHoverBrush`、**选中行不变色**（这一套界面里表格是只读日志，选中高亮反而让人误以为可以编辑；若你的表格可编辑，则改成 `SegmentSelectedBrush`）。必须开 `EnableRowVirtualization="True"`。

**提示气泡（ToolTip）**：必须自绘模板。WPF 默认气泡是**系统白底**，而我们把全局 `Foreground` 设成了浅色，会出现白底浅字看不清。模板改成：底 `#F22B2D30`、描边 `BorderBrush2`、圆角 8、内边距 `10,6`、字号 12、`HasDropShadow="False"`。

### 3.7 滚动条

自绘、极细：

- `ScrollBar` 宽 10，背景透明。
- 滑块（`Thumb`）宽 6、最小高 28、`#4A4D55`、圆角 3。
- 上下翻页按钮（`RepeatButton`）模板为**空**（`<Border Background="Transparent" />`）——不要系统箭头。
- 水平方向时高 10、宽自动。

**但真正重要的是下一节。**

### 3.8 页面滚动：用 Hidden，不要用 Auto

**规则（硬性）**：

```xml
<ScrollViewer VerticalScrollBarVisibility="Hidden" HorizontalScrollBarVisibility="Disabled">
```

**为什么**：`Auto` 在内容超出时才显示滚动条，而滚动条一旦出现就会**占掉宽度**，导致卡片右缘突然收窄十几像素、与标题栏右侧按钮错位。这套界面是"整页滚动"的信息流，滚动条只是辅助反馈，不该参与布局。用 `Hidden` 后：内容仍可用滚轮/触控板滚动，只是不显示条、不占位。

需要"能看见当前位置"的场合（如长列表卡片内），用 `Auto` 但**必须**在左右两侧都留出等宽的内边距来吸收宽度变化，或者把滚动条做成 `Overlay`（`ScrollViewer` 外层套一个浮层）。

**同时**：绝对不要自己写"平滑滚动"去接管滚轮。曾经试过用动画改写原生滚轮（每次滚轮事件新建一段 190ms 的动画、每帧调 `ScrollToVerticalOffset`），结果是**比重原生的还卡**，因为每帧调用都会触发布局。整块回滚。原生的滚轮行为已经足够顺，不要动它。

---

## 4. 动效规则

### 4.1 三条总原则

1. **按下要快，回弹要慢。** 按下 70ms，回弹 340ms。手按下去的那一瞬间必须立刻有反馈；松开之后的"弹回来"才是可以慢慢欣赏的部分。
2. **线性运动永远配 `CubicEase EaseOut`。** 任何位置/尺寸的移动都要有减速收尾，绝不匀速。唯一的例外是"按下"这一下（70ms 太快，缓动看不出来，用默认即可）。
3. **回弹带过冲，用 `BackEase EaseOut` + `Amplitude="0.55"`。** 纯线性回弹会显得"塑料"，过冲一点点就会有"弹性"的感觉。幅度不要超过 0.6，否则会明显抖动。

### 4.2 动效参数表（照抄）

| 场景 | 属性 | 目标值 | 时长 | 缓动 |
|---|---|---|---|---|
| 按钮按下 | `ScaleX/Y` | 1 → **0.96** | **70ms** | 默认（线性） |
| 按钮按下 | 遮罩 `Opacity` | 0 → 1 | **90ms** | 默认 |
| 按钮弹回 | `ScaleX/Y` | → 1 | **340ms** | `BackEase EaseOut`，`Amplitude=0.55` |
| 按钮弹回（兜底，鼠标拖出后松开） | `ScaleX/Y` | → 1 | **260ms** | 同上 |
| 按钮遮罩淡出 | `Opacity` | → 0 | **140ms** | 默认 |
| 胶囊开关旋钮滑动 | `TranslateTransform.X` | → 终点 | **340ms** | `CubicEase EaseOut` |
| 胶囊开关灰度层 | `Opacity` | 0 ↔ 1 | **220ms** | 默认 |
| 页面切换：新页滑入 | `TranslateTransform.X` | ±travel → 0 | **280ms** | `CubicEase EaseOut` |
| 页面切换：新页淡入 | `Opacity` | 0.15 → 1 | **200ms** | 无（线性） |
| 页面切换：旧页滑出 | `TranslateTransform.X` | 0 → ∓travel × 0.5 | **240ms** | `CubicEase EaseOut` |
| 页面切换：旧页淡出 | `Opacity` | 1 → 0 | **200ms** | `CubicEase EaseOut` |

**页面切换的 `travel`** = 内容区宽度 × **0.16**。新页从 `+travel`（向右切）或 `−travel`（向左切）滑入，旧页往反方向滑出**一半距离**（`0.5 × travel`）——这样两页不会撞在一起，有"叠影"感。旧页淡出动画的 `Completed` 回调里必须做三件复位：`Visibility=Collapsed`、清掉 `Opacity` 动画并复位成 1、把 `TranslateTransform.X` 复位成 0。**不复位的话这页下次切回来会带着上次的偏移**。

**为什么用 0.16 而不是"整整一屏"**：整屏滑动的位移太大，短距离切换会显得很飘；16% 的位移配上淡入淡出，视觉上足够表达"换了一页"，又不拖沓。

### 4.3 什么时候必须用物理弹簧（而不是 `DoubleAnimation`）

**规则**：凡是"目标值会被连续、高频重设"的动效，**必须**用持有 `(value, velocity)` 的弹簧积分器，不能用 `DoubleAnimation`。

典型场景：
- 鼠标悬停时的高亮块跟随光标；
- 拖动中的位置跟随；
- 会"甩"出去然后回弹的列表/卡片。

**为什么**：`DoubleAnimation`（以及 `BeginAnimation`）每次启动都会**从当前值重新开始、并且不继承速度**。当目标每一帧都在变，动画被反复重启，值会被钉在原地，表现为"跟不上手"。而弹簧积分器在 `SpringTo(newTarget)` 时**保留当前速度**，所以能连续跟随。

**实现要点**（半隐式欧拉 + 子步切分）：

```
a = (k·(target − x) − c·v) / m
v += a·h
x += v·h
```

- `dt` 先钳到 **1/30 秒**（卡顿/断点后的巨大 dt 会让积分发散）。
- **但钳位不够**：还必须按稳定条件切分子步——每个子步满足 `h·ω ≤ 0.25` 且 `h·c/m ≤ 0.25`，每帧至多 **16 个子步**。否则阻尼项过大时速度会**逐帧翻转符号并发散**（实测一个 `ω ≈ 52.4` 的临界阻尼弹簧在 `h = 1/60` 时 `h·c/m ≈ 1.75 > 1`，会冲到 `1e246`）。
- 静止判定：距离 `< rest` **且**速度 `< rest·√(k/m)` 时，吸附到目标、速度清零。
- 静止后 `Target` 属性要**读作当前值**，这样调用点 `if (target != spring.Target)` 这种"只在变化时重设"的写法会自然收敛。

**弹簧参数用「时长 + 回弹」表达**，便于调参：

```
ω = 2π / duration        // duration 近似等于一个振荡周期
k = ω² · m               // m 一律取 1
ζ = 1 − bounce           // bounce 0 → 无过冲（临界阻尼）
c = 2 · ζ · √(k·m)
```

> **诚实标注**：`ω = 2π/duration` 是**近似**关系（上游实现内部实际是数值拟合，无法在本机核实其精确口径）。含义是"恰好一个周期走完 duration 秒"。用这个换算搭出来的手感与参考实现一致，但如果你的项目要精确复刻某个特定框架的曲线，需要另行标定。

### 4.4 性能规则：每帧只推 `RenderTransform` / `Opacity`

**绝对不要**在动画的每一帧里改 `Width` / `Height` / `Margin` / `Canvas.Left` / `Canvas.Top`。这些是**布局属性**，改动会触发布局（`Measure` + `Arrange`）与重排，在有阴影、模糊、多层裁剪的界面上必掉帧。

正确做法：
- 位置变化 → `TranslateTransform`
- 大小变化 → `ScaleTransform`
- 淡入淡出 → `Opacity`
- 形状/裁剪变化 → 改 `Clip` 的几何（这是绘制层的事，不触发布局）
- 需要"一块尺寸每帧变化的色块" → 用自定义 `FrameworkElement` 重写 `OnRender` 里 `DrawRoundedRectangle`，**不要**去改 `Border` 的 `Width/Height`

**补充**：如果某个静态子树在动画期间被频繁重绘，可以给它加 `BitmapCache`。

---

## 5. 窗口外壳

### 5.1 目标形态

- 无系统边框（`WindowStyle="None"`），无可视标题栏。
- 四角圆角 **20 DIP**，与卡片圆角一致（同一套视觉语言）。
- 标题栏自绘：左边是标题文字，右边是三个 macOS 风格圆点。
- 窗口可拖动、可缩放（靠 `WindowChrome` 提供热区，不自己写拖拽逻辑）。
- 最大化时**四角变直角、圆角区域清除**。

### 5.2 实现：分层窗口 + 内层 Border

```xml
<Window x:Class="YourApp.MainWindow"
        FontFamily="{StaticResource UiFont}"
        WindowStyle="None"
        AllowsTransparency="True"
        Background="Transparent"
        ResizeMode="CanResize"
        WindowStartupLocation="Manual"
        UseLayoutRounding="True"
        SnapsToDevicePixels="True">

  <shell:WindowChrome.WindowChrome>
    <shell:WindowChrome CaptionHeight="46"
                        ResizeBorderThickness="6"
                        CornerRadius="16"
                        GlassFrameThickness="0"
                        UseAeroCaptionButtons="False" />
  </shell:WindowChrome.WindowChrome>

  <!-- 这一层 Border 就是窗口的可见外形 -->
  <Border x:Name="ShellRoot" CornerRadius="20"
          Background="{DynamicResource WindowBrush}" ClipToBounds="True">
    <Grid>
      <Grid.RowDefinitions>
        <RowDefinition Height="46" />
        <RowDefinition Height="*" />
      </Grid.RowDefinitions>
      <!-- 标题栏 / 内容区 / 渐隐遮罩 / 悬浮导航条 -->
    </Grid>
  </Border>
</Window>
```

**为什么用分层窗口（`AllowsTransparency=True`）而不是 `SetWindowRgn`**：

- `SetWindowRgn` 只能裁**1 位掩码区域**，圆角边缘是硬像素台阶。深色窗口压在亮色壁纸上的时候，锯齿非常明显。
- 分层窗口的圆角由 WPF 按 **per-pixel alpha 抗锯齿**绘制，边缘平滑。

### 5.3 分层窗口的代价（必须知道，不是可选项）

分层窗口下，WPF 的**整套合成退回软件渲染**。

- 一次整窗重绘（1240×960 规模）约 **16ms**；
- 空闲状态下如果每秒都在刷新，会吃掉约 **1% 单核**；
- 任何持续运行的动画都在 CPU 上跑。

**因此必须配套"静止即停渲染"**（见 4.3 与第三部分第 22 节）：任何自己驱动的渲染循环，在所有弹簧都静止、且没有按住指针时，必须从 `CompositionTarget.Rendering` 上摘掉自己的回调。

**这是账，不是优化。** 实测：不停渲染 → 空闲 CPU 约 **7.5%**（单核）；停渲染后 → **0.10%**。手感无任何变化。

如果哪天为了文字清晰度放弃分层窗口（换回 `SetWindowRgn`），这笔软件渲染成本会消失，但"静止即停"的逻辑留着无害——**静止就不该重绘**。

### 5.4 裁剪：`ClipToBounds` 不认 `CornerRadius`

**这是最容易踩的坑，必须按下面的做法写。**

`Border.ClipToBounds="True"` 只做**外接矩形的矩形裁剪**，它**不认识 `CornerRadius`**。

后果：窗口顶部的圆角看起来是好的（因为标题栏那层 `Grid` 没有背景，露出来的是 `ShellRoot` 自己按圆角绘制的 `Background`）；但底部如果有一层**贴边、铺满整宽、且最末色标完全不透明**的渐隐遮罩，它会把底下两个圆角重新填成**直角像素**。于是窗口变成"上圆下方"。

**正确做法**：给 `ShellRoot` 显式设一层 `RectangleGeometry` 裁剪，并且**在三个地方都要重算**：

```csharp
private const double WindowCornerRadiusDip = 20; // 与 App.xaml 里 Card 的 CornerRadius 保持一致

private void UpdateShellClip()
{
    double w = ShellRoot.ActualWidth;
    double h = ShellRoot.ActualHeight;

    // 尚未完成布局：不裁，让 Border 自己按圆角画，避免首帧闪一下直角
    if (w <= 0 || h <= 0) { ShellRoot.Clip = null; return; }

    double r = ShellRoot.CornerRadius.TopLeft;

    // 最大化时圆角被归零，此时不能裁，否则四角会缺一块
    if (r <= 0) { ShellRoot.Clip = null; return; }

    // 半径超过短边一半时圆角几何会自交，夹到一半
    r = Math.Min(r, Math.Min(w, h) / 2);

    ShellRoot.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
}
```

**三处调用，缺一不可**：

```csharp
// ① 初始化时
UpdateShellClip();

// ② 尺寸变化时
ShellRoot.SizeChanged += (_, _) => UpdateShellClip();

// ③ 窗口状态变化时——半径变了但尺寸往往没变，不会触发 SizeChanged，必须在这里重算
StateChanged += (_, _) =>
{
    ShellRoot.CornerRadius = WindowState == WindowState.Maximized
        ? new CornerRadius(0)
        : new CornerRadius(WindowCornerRadiusDip);
    UpdateShellClip();
};
```

> 注意：`ClipToBounds="True"` 仍然**要保留**在 `ShellRoot` 上——它负责把内容裁在窗口矩形内。`Clip` 是额外的一层几何裁剪，两者叠加。

### 5.5 自绘标题栏

```xml
<Grid Grid.Row="0" Margin="28,8,28,0">
  <TextBlock Text="应用名" FontSize="13.5" FontWeight="SemiBold"
             Foreground="{DynamicResource TextDimBrush}"
             HorizontalAlignment="Left" VerticalAlignment="Center"
             TextWrapping="NoWrap" />

  <StackPanel Orientation="Horizontal" HorizontalAlignment="Right" VerticalAlignment="Center"
              shell:WindowChrome.IsHitTestVisibleInChrome="True">
    <!-- 最小化 -->
    <Border Width="28" Height="28" Background="Transparent" Cursor="Hand" Margin="0,0,3,0"
            ToolTip="最小化窗口" ToolTipService.InitialShowDelay="2000"
            MouseLeftButtonUp="OnMinimizeDot">
      <Grid><Ellipse Width="19" Height="19" Fill="#FEBC2E" /></Grid>
    </Border>
    <!-- 最大化 / 还原 -->
    <Border Width="28" Height="28" Background="Transparent" Cursor="Hand" Margin="0,0,3,0"
            ToolTip="最大化 / 还原" ToolTipService.InitialShowDelay="2000"
            MouseLeftButtonUp="OnMaximizeDot">
      <Grid><Ellipse Width="19" Height="19" Fill="#28C840" /></Grid>
    </Border>
    <!-- 关闭（最外侧） -->
    <Border Width="28" Height="28" Background="Transparent" Cursor="Hand"
            ToolTip="关闭窗口" ToolTipService.InitialShowDelay="2000"
            MouseLeftButtonUp="OnCloseDot">
      <Grid><Ellipse Width="19" Height="19" Fill="#FF5F57" /></Grid>
    </Border>
  </StackPanel>
</Grid>
```

**七个必须遵守的细节**：

1. **顺序**：最小化 → 最大化 → 关闭，**关闭在最右（最外侧）**。
2. **圆点 19×19**，外面套一个 **28×28 的透明命中区**（`Border` + `Background="Transparent"`）。这一层是必需的：19px 的圆点直接点会很难点中。
3. **不需要 hover 时浮现符号**（× / − / +）。**明确不要**。圆点本身就是完整的视觉元素，加符号会显得廉价。
4. **圆点不加描边**。纯色填充即可。
5. `ToolTipService.InitialShowDelay="2000"`：这些按钮离鼠标很近，弹得太快会挡视线。2 秒是本项目的实测值。
6. 三个按钮必须放在 `shell:WindowChrome.IsHitTestVisibleInChrome="True"` 的容器里，否则点击会被标题栏的拖动热区吃掉。
7. **标题文字、圆点、内容区左缘必须垂直对齐在同一条中线上**。实测在 125% 缩放下，标题文字与圆点的垂直中心都落在同一个物理像素行上。做法是：标题栏 `Margin="28,8,28,0"`、标题与按钮组都用 `VerticalAlignment="Center"`。顶部留 8 是因为窗口顶端有一圈系统边框算在客户区之外，不留白按钮会显得贴顶。

**最大化 / 还原的实现**（自己记恢复矩形，不用系统的）：

```csharp
private Rect? _restoreRect;

private void OnMaximizeDot(object sender, MouseButtonEventArgs e)
{
    if (_restoreRect is { } restore)
    {
        Left = restore.Left; Top = restore.Top;
        Width = restore.Width; Height = restore.Height;
        _restoreRect = null;
    }
    else
    {
        _restoreRect = new Rect(Left, Top, Width, Height);
        var work = SystemParameters.WorkArea; // 用工作区，不要用 FullScreen
        Left = work.Left; Top = work.Top;
        Width = work.Width; Height = work.Height;
    }
}
```

**初始尺寸**（经验公式，避免窗口大到铺满桌面或被任务栏切掉）：

```
width  = clamp(工作区宽 − 90,  最小 760,  最大 1240)
height = clamp(工作区高 − 130, 最小 540,  最大 960)
```

并按工作区**居中**。多显示器/高 DPI 下要拿 `SystemParameters.WorkArea`（DIP）而不是物理像素。

### 5.6 底部渐隐遮罩

内容滚动到窗口底边时会被硬生生切断，很不体面。在内容区上叠一层**从透明到不透明的竖向渐变**，让内容"淡出"在底边。

```xml
<Border Grid.Row="1" VerticalAlignment="Bottom" Height="138"
        Panel.ZIndex="15" IsHitTestVisible="False">
  <Border.Background>
    <LinearGradientBrush StartPoint="0.5,0" EndPoint="0.5,1">
      <GradientStop Color="#000A0B0D" Offset="0" />
      <GradientStop Color="#8C0A0B0D" Offset="0.42" />
      <GradientStop Color="#E60A0B0D" Offset="0.78" />
      <GradientStop Color="#FF07080A" Offset="1" />
    </LinearGradientBrush>
  </Border.Background>
</Border>
```

**三个必须做到的**：

1. **`IsHitTestVisible="False"`**——否则它会挡住下方内容的点击。
2. **`Panel.ZIndex` 低于悬浮导航条**（这里是 15，导航条是 20）。
3. **最末色标必须完全不透明**（`#FF...`），否则底部会透出内容。**但也正是这一条会填掉窗口底部的圆角**，所以 5.4 的 `UpdateShellClip` 是必需的。遮罩的底色不要用纯黑，用 `#0A0B0D`（带一点蓝的深灰），与整窗渐变的末端 `#17171A` 更协调。

---

## 6. 布局与页面骨架

### 6.1 页面容器

每个页面（`UserControl`）的标准骨架：

```xml
<UserControl Background="Transparent">
  <ScrollViewer VerticalScrollBarVisibility="Hidden"
                HorizontalScrollBarVisibility="Disabled">
    <!-- 底部 118：悬浮导航条覆盖在内容之上，滚到底时最后一张卡片不会被挡住 -->
    <StackPanel Margin="28,18,28,118">
      <!-- 一张张卡片 -->
    </StackPanel>
  </ScrollViewer>
</UserControl>
```

**四个数字的意义**：

- **左右 28**：必须与标题栏的左右边距（`Margin="28,8,28,0"`）完全一致。不一致的话，卡片右侧会与右上角的窗口按钮对不齐——用户会立刻看出来"歪了"。
- **上 18**：第一张卡片与标题栏之间的呼吸位。
- **下 118**：给悬浮导航条让位。导航条整体高 84、距窗口底 20，合计约 104；再留 14 的呼吸位，所以是 118。**如果导航条尺寸改了，这个数必须跟着改**。

### 6.2 主窗口骨架与 Z 序

主窗口 `Grid` 的固定层级（从下到上）：

| Z | 内容 |
|---|---|
| 0 | 标题栏（第 0 行，高 46） |
| 0 | 内容宿主（第 1 行，`ContentControl` 里堆着所有页面，只有一个是 `Visible`） |
| 15 | 底部渐隐遮罩（高 138，贴底，不吃命中） |
| 20 | 悬浮导航条（贴底、居中、`Margin="0,0,0,20"`） |

**导航条的高度账**：控件整体高 **84** = 上方 8（阴影 + 透镜抬起余量）+ 条本体 **68** + 下方 8。再给控件 `Margin="0,0,0,20"`，于是条本体底边距窗口底 = 8 + 20 = **28 DIP**。

### 6.3 页面切换

- 所有页面**一次性全部构造**（都在 `ContentControl` 里），只切 `Visibility`。这样切回来是瞬时的，不会重新初始化。
- 切换时必须检查并**吸掉递归**：导航条的选中项变化会触发页面切换，页面切换又会回头去同步导航条的选中项。用一个 `bool` 标志位挡住第二圈（事件是同步派发的，直接在线性流程里就能挡住）。
- 页面的水平位移 `TranslateTransform` **每页一份，只建一次**，挂在 `view.RenderTransform` 上。
- **先定位导航条的选中项，再订阅它的选中变化事件**，否则初始化那一下会触发一次多余的页切换。

### 6.4 键盘可访问性

每个页面、每个自定义控件都要确保：

- Tab 能达到所有可交互元素；
- 焦点态**可见**（用自绘的焦点环，不要系统那圈虚线——`FocusVisualStyle="{x:Null}"`）；
- 自定义的复合控件（如导航条）至少支持**方向键在项之间移动**、`Home`/`End` 跳到首尾；
- 可交互元素的 `AutomationProperties.Name` 必须填（无障碍读屏要用）。**纯视觉副本要显式设为 `Focusable=false` + `IsTabStop=false` + 清空 Name**，否则会出现重复的语义节点和双份焦点。

---

## 7. 十一条硬性禁令

这十一条每一条都对应一次**真实故障**。它们不是"最佳实践建议"，是"再犯一次就会重演同样的问题"。

前八条与视觉/动效/性能有关，后三条（禁令 9–11）与**双主题**有关——它们是本轮才补上的，但踩坑代价同样是整块功能白做。

### 禁令 1：绝不用 `ClipToBounds` 实现圆角

**错误做法**：给容器设 `ClipToBounds="True"` 就以为圆角能裁住里面的内容。

**否则会发生**：`ClipToBounds` **只做外接矩形的矩形裁剪，完全不认识 `CornerRadius`**。任何贴边的、不透明的子元素（典型是底部渐隐遮罩）会把圆角区域重新填成直角像素。窗口变成"上圆下方"，而且顶部看着正常会让人以为是底部单独出了问题，排查方向完全跑偏。

**正确做法**：给容器显式设 `RectangleGeometry` 裁剪（半径要夹到短边一半以内），并在**尺寸变化**与**状态变化**两处都重算（见 5.4）。

### 禁令 2：绝不用 `DoubleAnimation` 替代物理弹簧

**错误做法**：鼠标跟随、拖动跟随这种"目标每帧都变"的动效用 `DoubleAnimation` + `BeginAnimation`。

**否则会发生**：每次 `BeginAnimation` 都从当前值**重新开始、并且不继承速度**。目标每帧变化 → 动画每帧重启 → **值被钉在原地**，表现为"拖动时跟不上手、一抽一抽"。这跟 Flutter 的 `AnimationController.animateWith` 重启 ticker 是同一个缺陷。

**正确做法**：自建持有 `(value, velocity)` 的积分器，`SpringTo(target)` 时只换目标、保留速度和位置（见 4.3）。

### 禁令 3：绝不每帧改布局属性

**错误做法**：在渲染循环里改 `Width` / `Height` / `Canvas.Left` / `Canvas.Top` / `Margin`。

**否则会发生**：每次改动都触发布局与重排，在带阴影 / 多层裁剪的界面上必然掉帧。曾经有一版"平滑滚动"就是这么翻车的：每条滚轮事件新建一段动画、每帧调 `ScrollToVerticalOffset`，结果比重原生的滚动还卡，最后整块回滚。

**正确做法**：位置用 `TranslateTransform`、大小用 `ScaleTransform`、透明度用 `Opacity`、形状用 `Clip` 几何或自定义 `OnRender`。

### 禁令 4：分层窗口必须配套"静止即停渲染"

**错误做法**：挂了 `CompositionTarget.Rendering` 就一直挂着，哪怕所有动画都已经停了。

**否则会发生**：分层窗口下整套合成走软件渲染，空闲时也每秒重绘整窗，**空闲 CPU 从 0.10% 涨到 7.5%（单核）**。笔记本上表现为风扇一直转、电量掉得快。

**正确做法**：任何自建渲染循环，在"所有弹簧静止 **且** 没有按住指针"时立刻摘掉回调；任何交互入口（按下、移动、选中变化）都重新挂上。**新增任何持续运行的动画/计时器，都要把它的静止判断并进这个总判断**，否则空闲 CPU 会悄悄涨回去。

### 禁令 5：`ScrollViewer` 用 `Hidden`，不用 `Auto`

**错误做法**：整页滚动用 `VerticalScrollBarVisibility="Auto"`。

**否则会发生**：内容超出时滚动条出现，**占掉约 17px 宽度**，卡片右缘突然收窄，与标题栏右上角的窗口按钮不再对齐。用户会说"歪了"。

**正确做法**：整页滚动一律 `Hidden`（仍可用滚轮滚动）。需要在卡片内显示滚动条时，用 `Auto` 但两侧留等宽内边距吸收宽度变化。

### 禁令 6：窗口外壳的几何裁剪必须在两处都重算

**错误做法**：只在 `SizeChanged` 里重算圆角裁剪。

**否则会发生**：最大化/还原时**半径变了但尺寸常常没变**（比如从"几乎铺满"最大化到"完全铺满"），不会触发 `SizeChanged`。结果是最大化后圆角不消失、或还原后圆角缺失、或四角缺一块露出桌面。

**正确做法**：`SizeChanged` **和** `StateChanged` 两处都调用同一个 `UpdateShellClip()`，并保证它是幂等的（内部先判断尺寸 ≤ 0、半径 ≤ 0 就清空 `Clip`）。

### 禁令 7：不要用"平滑滚动"改写原生滚轮

**错误做法**：为了让滚动"更顺"，接管 `MouseWheel`，自己插值。

**否则会发生**：每条滚轮事件新建一段动画 + 每帧调 `ScrollToVerticalOffset`，**每一次调用都触发布局**。实测比重原生的滚动还卡。这个功能做了又整块回滚，是纯投入无收益。

**正确做法**：不要动。原生滚轮在 `ScrollViewer` 上已经足够顺。

### 禁令 8：不要追求"一次删干净"式重构

**错误做法**：看到几处重复代码，就顺手把一整块重写成"更优雅"的版本。

**否则会发生**：原话是「上次精简代码整出一堆 bug」。UI 代码里的"重复部分"往往是**对称性**——左右两个裁剪区、两种状态、两处重算，看着像冗余，实际每一处都有独立的触发时机，合并掉就会漏掉某条路径。

**正确做法**：只做**局部、可解释、可回滚**的改动。一次改一个可视行为，改完立刻在实机上验证，再动下一个。

### 禁令 9：颜色类引用绝不可以用 `StaticResource`

**错误做法**：图省事，把颜色写成 `<Setter Property="Foreground" Value="{DynamicResource TextBrush}" />`。

**否则会发生**：**切主题时窗口纹丝不动。** `Style` 的 `Setter` 在**加载期**就把画刷**对象引用**钉死了；资源字典换成另一份之后，那些 `StaticResource` 引用仍然指向旧字典里的那个画刷实例。表现极具迷惑性——**代码全对、资源字典也换了、日志也打了，界面就是不变色**。本项目改造前颜色类 `StaticResource` 有 **115 处**，全部转成 `DynamicResource` 之后才真正生效。

**正确做法**：**颜色、渐变、`DropShadowEffect` 一律 `{DynamicResource ...}`**。字体（`UiFont` / `MonoFont`）、样式（`Card` / `DimText` / `PrimaryButton`…）、转换器（`StatusDot`…）与 `{x:Type ...}` 引用可用 `{StaticResource ...}`——它们与主题无关，用 `StaticResource` 反而少一次查询。

**验收方法**：不要只看代码。改完之后**在实机上真的切一次主题**，并确认每一处都变了色（尤其按钮文字、图标、Dock、表格行）。

### 禁令 10：两套色板字典的键集合绝不可以不等

**错误做法**：浅色字典少写几个键，或者键名拼写不一致（`BordrBrush2`）。

**否则会发生**：**不报错、不崩溃、静默变形。** 缺的键会退化成默认值（`null` → 透明或黑），而且**只在缺它的那一套主题下**出现。于是"深色是好的、浅色有块黑"，或者反过来。这类问题靠肉眼扫代码基本发现不了。

**正确做法**：改完色板**用脚本比对两边的键集合**（`set` 求差，两边都应为空），把这一步写进验收清单。加键时**两套一起加**，删键时**两套一起删**。

### 禁令 11：代码里 `new` 出来的画刷不会跟随主题

**错误做法**：在 C# 里 `_bar.Background = TryFindResource("DockBrush") as Brush;` 或者 `new SolidColorBrush(...)` —— 在构造函数或某次 `Build()` 里执行**一次**。

**否则会发生**：**部分跟随、部分不跟随**，症状比完全不跟随更难查。`TryFindResource` 取到的是**当时**那份字典里的画刷实例；主题换了，这个引用还指着旧实例。于是出现"条体变色了、图标和文字还是旧色"的半截主题。

**正确做法**：代码创建的 `FrameworkElement`，颜色一律用 **`SetResourceReference(依赖属性, "资源键")`** —— 它挂的是 `DynamicResource` 语义，资源一变属性在同一轮内自动重新求值（连 `Freezable` 渐变都会被整体换掉）。**不要**在 `OnRender` 里每帧 `TryFindResource`（那是每帧一次资源查找 + 建画刷）。

详细对照写法见 **9.6**。

---

# 第二部分 · 设计规范

这一部分是人读的规格表。第一部分是"怎么做"，这里是"是什么"。

## 8. 配色表

### 8.1 完整画刷表

**完整的 59 键双主题对照表在 2.2**（给 Agent 抄的版本）。这一节只讲**为什么两套值是这些数**。

快速对照（完整版见 2.2）：

| 令牌 | 深色 | 浅色 | 两态关系 |
|---|---|---|---|
| `WindowBrush` | `#212126` → `#1C1C1E` → `#17171A` | `#FBFBFD` → `#F5F5F7` → `#EFEFF3` | 同结构三段竖向渐变，明暗互换 |
| `CardBrush` | `#2B2D30` | `#FFFFFF` | 深色"比底亮 15 级"，浅色直接取纯白 |
| `CardAltBrush` | `#33363B` | `#F2F2F5` | 深色**比卡片亮**，浅色**比卡片暗**——方向相反 |
| `TextBrush` | `#E8EAED` | `#1C1C1E` | 近白 ↔ 近黑 |
| `TextDimBrush` | `#9AA0A6` | `#5F6368` | 中灰 ↔ 深灰 |
| `AccentBrush` | `#4C8DFF` | `#1B5FD9` | **同一色相，浅色压暗**；亮蓝在白底上只有 3.20 对比度 |
| `BorderBrush2` | `#3C4046` | `#B6B6C2` | 浅色描边要更实——它是浅底分层的主力 |
| `WarnBannerBrush` | `#2E2A22` | `#FFF7E8` | **整块换配色**，不是调亮度 |

> 下面这张表是**深色态**的原始规格（保留），每一行都对应一套浅色值，见 2.2。

| # | 令牌 | 深色值 | 类型 | 语义 |
|---|---|---|---|---|
| 1 | `WindowBrush` | `#212126` @0 → `#1C1C1E` @0.55 → `#17171A` @1 | 线性渐变，`StartPoint="0,0" EndPoint="0.2,1"` | 窗口底 |
| 2 | `WindowFlatBrush` | `#1C1C1E` | 纯色 | 纯色窗口底 |
| 3 | `CardBrush` | `#2B2D30` | 纯色 | 卡片、面板 |
| 4 | `CardAltBrush` | `#33363B` | 纯色 | 卡片内次级容器 |
| 5 | `CardHoverBrush` | `#32353A` | 纯色 | 表格/列表行 hover |
| 6 | `DockBrush` | `#E62B2D30` | 纯色，alpha `E6` = 90% | 悬浮导航条 |
| 7 | `FieldBrush` | `#26282C` | 纯色 | 输入框、列表编辑底（比卡片暗） |
| 8 | `BorderBrush2` | `#3C4046` | 纯色 | 描边（卡片、按钮、输入框） |
| 9 | `HairlineBrush` | `#33363B` | 纯色 | 1px 分隔线、表格横线 |
| 10 | `TextBrush` | `#E8EAED` | 纯色 | 主文字 |
| 11 | `TextDimBrush` | `#9AA0A6` | 纯色 | 次要文字 |
| 12 | `AccentBrush` | `#4C8DFF` | 纯色 | 强调（选中/主要动作/焦点） |
| 13 | `AccentDarkBrush` | `#2F5FB8` | 纯色 | 渐变暗端 |
| 14 | `DangerBrush` | `#E5484D` | 纯色 | 破坏性动作 |
| 15 | `WarnBrush` | `#F5A623` | 纯色 | 警告 |
| 16 | `OkBrush` | `#3DD68C` | 纯色 | 成功 |
| 17 | `ChipBrush` | `#3A3D44` | 纯色 | 按钮底、勾选控件底 |
| 18 | `ChipHoverBrush` | `#454952` | 纯色 | 按钮 hover |
| 19 | `SegmentSelectedBrush` | `#4A4D55` | 纯色 | 分段选中、列表项选中 |
| 20 | `AccentGradient` | `#4C8DFF` → `#2F5FB8` | 线性渐变，`StartPoint="0,0" EndPoint="1,0"` | 开启态胶囊开关 |

> **计数口径（T8/T9 改造后）**：色板字典共 **59 个键** = **49 个 `SolidColorBrush` + 3 个 `LinearGradientBrush` + 1 个 `RadialGradientBrush` + 6 个 `DropShadowEffect`**，两套字典键集合完全相同。
>
> 上表只列了最早那 20 个键。另有 1 个**匿名**渐变（按钮按下遮罩 `#5C000000` → `#00000000`，两态同值，不进字典）；**底部遮罩已从匿名渐变升级为主题资源 `ScrimBrush`**（理由见 9.7：它的语义是"向窗口底色渐隐"，浅色下必须是浅色遮罩，写死深色会在浅色界面上留一块灰黑）。

### 8.2 亮度层次（为什么这些值看起来是对的）

> **浅色态有另一套对应规则，见 9.8。** 本节的"亮度递增"只适用于深色。

深色界面里"层次"靠**亮度差**而非明暗对比。这套值的关系是：

```
窗口底   #1C1C1E   ← 基准
输入框   #26282C   ← 比窗口底亮一点，但因为嵌在卡片里，视觉上是"凹"
卡片     #2B2D30   ← 比窗口底亮 15 级
卡片悬浮 #32353A   ← 比卡片亮 6 级
卡片次级 #33363B   ← 比卡片亮 8 级
按钮     #3A3D44   ← 比卡片亮 15 级
按钮 hover #454952 ← 再亮 11 级
分段选中 #4A4D55   ← 再亮 5 级
```

**规则**：每一层比它下面的那层亮 **6–15 级**（0–255 尺度）。超过 20 级会显得"贴了张白纸"，小于 4 级会看不出层次。深浅顺序**绝不可逆**（比如按钮不可以比卡片暗）。

**唯一例外**：开启态胶囊开关用 `AccentGradient` 蓝色渐变，这是全界面唯一的彩色大面积填充。**这条两态都成立。**

### 8.3 强调色的三种用法（且只有三种）

1. **选中**：分段控件选中段文字变白 + 底变 `SegmentSelectedBrush`；列表选中底变 `SegmentSelectedBrush`；导航条选中项图标与文字变 `AccentBrush`。
2. **主要动作**：`PrimaryButton` 底 `AccentBrush`。**一屏最多一个**。
3. **焦点**：输入框 `IsKeyboardFocusWithin` 时描边变 `AccentBrush`；下拉框展开时描边变 `AccentBrush`；光标 `CaretBrush` 与选区 `SelectionBrush` 用 `AccentBrush`。

**不许**用强调色做：图标装饰、标题文字、进度条之外的装饰条、hover 底色。

### 8.4 状态色

| 状态 | 令牌 | 深色 | 浅色 | 出现位置 |
|---|---|---|---|---|
| 成功 / 已完成 | `OkBrush` | `#3DD68C` | `#1B6E45` | 状态圆点、确认文字 |
| 警告 / 需要注意 | `WarnBrush` | `#F5A623` | `#8A5300` | 圆点、警示文字、警告横幅 |
| 失败 / 错误 / 危险 | `DangerBrush` | `#E5484D` | `#C62828` | 危险按钮底、错误文字 |
| 中性 / 已跳过 | `StatusDotSkippedBrush` | `#9AA0A6` | `#5F6368` | 灰色圆点 |
| 进行中 | `AccentBrush` | `#4C8DFF` | `#1B5FD9` | 进度条、加载文字 |

**注意浅色的方向**：`OkBrush` / `WarnBrush` / `DangerBrush` 在浅色下**全部压暗**（`#3DD68C` → `#1B6E45`、`#F5A623` → `#8A5300`、`#E5484D` → `#C62828`）。三个亮色在浅底上当文字用都不够对比度——**"鲜艳"在浅色主题里是要付出可读性代价的**。

**状态圆点有独立的一套键**（`StatusDotSkippedBrush` / `StatusDotWarnBrush` / `StatusDotOkBrush`）。它们与 `OkBrush` / `WarnBrush` 在两态下取值**目前相同**，但**必须分开**：圆点是 8×8 的小实心块，文字是细笔画，两者对对比度的要求不同，将来分别调整是必然的；共用一个键就一定会在某次调整里顾此失彼。

**状态圆点的标准画法**：8×8 `Ellipse`，与文字水平间距 8，垂直居中。

```xml
<StackPanel Orientation="Horizontal" VerticalAlignment="Center">
  <Ellipse Width="8" Height="8" Margin="0,0,8,0" VerticalAlignment="Center"
           Fill="{Binding Status, Converter={StaticResource StatusDot}}" />
  <TextBlock Text="{Binding Status}" VerticalAlignment="Center" TextWrapping="NoWrap" />
</StackPanel>
```

状态文字到颜色的映射写在一个 `IValueConverter` 里（本项目按"以…开头/包含"匹配文案），并在转换器内**冻结画刷**（`brush.Freeze()`，见第 28 节）。

**警告横幅的标准画法**（整块提示，不是行内圆点）：

```xml
<Border Style="{DynamicResource Card}"
        Background="{DynamicResource WarnBannerBrush}"
        BorderBrush="{DynamicResource WarnBannerBorderBrush}">
  <StackPanel Orientation="Horizontal">
    <Ellipse Width="8" Height="8" Fill="{DynamicResource WarnBrush}"
             VerticalAlignment="Center" Margin="0,0,10,0" />
    <TextBlock Text="警告内容" FontWeight="SemiBold"
               Foreground="{DynamicResource WarnBrush}"
               VerticalAlignment="Center" TextWrapping="Wrap" />
  </StackPanel>
</Border>
```

**底色与描边必须走主题资源**，两态各一份：

| | 底色 | 描边 | 配色立场 |
|---|---|---|---|
| 深色 | `#2E2A22` | `#5C4A22` | "暗底 + 暖描边"：带黄调的深棕，描边是同色系稍亮 |
| 浅色 | `#FFF7E8` | `#E0C88A` | "浅黄底 + 暖黄描边" |

**不要**用红色底做警告横幅（红只留给"已经出错了"）。也**不要**只把深色的深棕"调亮"当浅色用——那会得到一个说不清是什么颜色的方块。

## 9. 主题架构（深色 / 浅色 / 跟随系统）

这一节是**双主题的实现规格**。第 2.1 节给了色板字典的**结构**，第 8 节给了**值**，这里给**机制**。

**一句话**：颜色拆成两套字典，运行时**整份替换**那一份字典；所有颜色引用用 `DynamicResource` 订阅它；用户在设置里选三档，默认跟随系统。

### 9.1 `DynamicResource` 还是 `StaticResource`（硬规则）

| 引用对象 | 用什么 | 为什么 |
|---|---|---|
| **颜色 / 渐变 / `DropShadowEffect`**（色板字典里的 59 个键） | **`{DynamicResource ...}`** | 必须在运行时换掉。用 `StaticResource` 会**静默失效**，见下 |
| 字体（`UiFont` / `MonoFont`）、文本样式、控件样式、转换器、`{x:Type ...}` | `{StaticResource ...}` | 与主题无关，加载期定死即可。用 `DynamicResource` 反而每次查找都多一次开销 |

**这是本指南里最贵的一个坑，必须理解它的机制。** `Style` 的 `Setter` 在 **XAML 加载期**就把**画刷对象引用**写进了属性里——不是"记住资源键、将来再查"，而是"现在就把那个 `SolidColorBrush` 实例拿过来存着"。资源字典换成另一份之后，这些引用**仍然指向旧字典里的那个实例**。

于是症状极具迷惑性：

- 代码全对，`MergedDictionaries` 也确实换掉了，日志也打了；
- **界面就是不变色**，纹丝不动。

本项目改造前颜色类 `StaticResource` 有 **115 处**，写成 `DynamicResource` 之后运行时切换才真正生效。转的时候注意——**别只转 `Foreground` / `Background`**，`Setter` 里的**每一个**颜色属性（`BorderBrush` / `Fill` / `Stroke` / `Effect` / `CaretBrush` / `SelectionBrush` / `Template` 内的 `Trigger` 的 `Setter`）都要转。

**验收方法（不能只看代码）**：改完之后**在实机上真的切一次主题**，逐屏确认每一处都变了色——尤其按钮文字、图标、Dock、表格行、滚动条、弹出面板。**只改代码不切主题，等于没验。**

### 9.2 三档主题模式

用户在设置里只做**一个**选择，三档：

| 档位 | 枚举值 | 含义 |
|---|---|---|
| **跟随系统** | `System`（默认） | 读系统当前的浅色/深色开关，系统一变立刻跟着变 |
| **固定深色** | `Dark` | 忽略系统设置，永远是深色 |
| **固定浅色** | `Light` | 忽略系统设置，永远是浅色 |

**实现建议**：三档用**一个分段控件**（复用 3.3 的 `SegmentRadio`），绑到**三个互斥的 `bool` 计算属性**（`IsThemeSystem` / `IsThemeDark` / `IsThemeLight`），底层是**一个** `ThemeMode` 枚举。

**为什么用三个 bool 包一个枚举**：`RadioButton` 的 `IsChecked` 是 `bool?`，直接绑枚举需要转换器、还要处理 `null`（三档全不选）。三个计算属性的 setter 写成"只有 `true` 才写回枚举"，天然不可能出现"两个同时选中"的非法状态。

**持久化**：写在配置文件的界面设置段里（本项目是 `config.json` 的 **`ui.themeMode`**）。**与它同段的其他设置要用同一种读写方式**——枚举存名字、字符串用同一套解析，不要出现"C# 枚举名"和"手写字符串"两套并存。

- 存**枚举的名字**（`"System"` / `"Dark"` / `"Light"`），不存数字。数字在枚举增删时会错位，名字不会。写的时候从枚举名生成（`nameof`），不要手打字符串字面量。
- 解析**大小写不敏感**——手改过配置文件的用户写出 `"light"` 也该被认出来，而不是静默退回"跟随系统"让他以为档位没生效。
- **旧配置里没有这个字段时必须能正常读**（向后兼容）。做法是"读不到就取默认值"，而**默认值就是 `System`**——于是"字段缺失"和"值被写坏成乱码"两种情况的归宿完全相同，不会互相打架。
- **写失败要如实告诉用户**（文件被占用 / 没写权限），不能"界面上选中了、实际没保存"。本项目在设置卡片里留了一行状态文本专门说这件事。

**顺序很重要**：先**写配置**、成功之后再**应用主题**。反过来的话，用户会看到界面变了、重启又变回去。

### 9.3 决策规则（纯逻辑，必须可单测）

把"档位 + 系统当前是否浅色"映射成"最终用哪套色板"这件事，**写成一段不碰注册表、不碰任何 UI 类型的纯函数**，放进一个零 UI 依赖的项目里：

```csharp
public enum ThemeMode { System = 0, Dark = 1, Light = 2 }   // 用户档位
public enum AppTheme  { Dark   = 0, Light = 1 }             // 最终用哪套色板

public static class ThemeResolver
{
    /// <summary>档位字符串解析失败时的兜底档位。与配置字段的默认值必须是同一个。</summary>
    public const ThemeMode DefaultMode = ThemeMode.System;

    /// <summary>系统值读不到时，假定为深色。</summary>
    public const bool AssumeDarkWhenUnknown = true;

    /// <summary>解析档位字符串。空值 / null / 无法识别的写法一律回落 DefaultMode。大小写不敏感。</summary>
    public static ThemeMode ParseMode(string? raw)
        => Enum.TryParse<ThemeMode>(raw?.Trim(), ignoreCase: true, out var m) && Enum.IsDefined(m)
            ? m : DefaultMode;

    /// <summary>档位 → 最终主题。systemIsLight 为 null 表示系统值读不到。</summary>
    public static AppTheme Resolve(ThemeMode mode, bool? systemIsLight) => mode switch
    {
        // 固定档位：完全不看系统值，连读都不用读
        ThemeMode.Dark  => AppTheme.Dark,
        ThemeMode.Light => AppTheme.Light,

        // 跟随系统：系统值未知时按深色兜底
        _ => (systemIsLight ?? !AssumeDarkWhenUnknown) ? AppTheme.Light : AppTheme.Dark,
    };

    /// <summary>最终主题 → 要合并进 Application.Resources 的字典文件名。</summary>
    public static string DictionaryFileName(AppTheme t)
        => t == AppTheme.Light ? "Light.xaml" : "Dark.xaml";
}
```

**为什么这段逻辑必须能单测**：`System` + `systemIsLight = null` 这条分支**在真机上几乎构造不出来**（要一台注册表缺键的精简系统）。留在 App 层就只能靠手点验证，而"系统值读不到时该回落成什么"恰恰是最需要回归保护的分支。**注意**：测试工程**不要**引用 `WinExe` 项目（引用不了，也不该引用），把纯逻辑放进一个被测试工程引用的库项目里。

**为什么读不到系统值时按深色兜底**（`AssumeDarkWhenUnknown = true`）：深色是绝大多数 Windows 桌面场景的既有观感，也是一个深色优先的程序的原生形态。读不到值时若假定浅色，会把一个本该深色的界面刷成白的；反过来假定深色，最坏情况只是用户看到熟悉的深色外观。**这是一个有意的偏向，不是随手写的默认值。**

**还有一条容易漏的**：设置页三档里"该选中哪一个"，要由**最终主题**反推（`AppTheme.Light → Light`，否则 `Dark`），而不是跟着系统值走——否则用户在"跟随系统"下看到选中项随系统跳动，会以为程序在替他改设置。

### 9.4 系统主题怎么判（注册表）

Windows 的"应用浅色/深色"开关在注册表里：

```
HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize
  AppsUseLightTheme   REG_DWORD   1 = 浅色，0 = 深色
```

**注意方向**：值名是 `AppsUseLightTheme`（**应用**是否浅色），**1 才是浅色**。写反了不会报错，只会让"跟随系统"完全反过来——这是这一节最容易写错的一行。

```csharp
public static bool? ReadSystemIsLightTheme()
{
    try
    {
        using var key = Registry.CurrentUser.OpenSubKey(
            @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", writable: false);
        if (key?.GetValue("AppsUseLightTheme") is not { } raw)
        {
            return null;                     // 键不存在
        }

        // 正常是 DWORD，但历史上出现过 REG_SZ "1" 的写法，两种都认
        return raw switch
        {
            int i    => i != 0,
            long l   => l != 0,
            string s when int.TryParse(s, out var parsed) => parsed != 0,
            _        => null,                // 类型不认识
        };
    }
    catch (Exception)
    {
        // SecurityException / UnauthorizedAccessException / IOException 都只意味着"读不到"，
        // 不该因为这个让程序起不来
        return null;
    }
}
```

**三条必须做到的**：

1. **读的是 `HKCU`（当前用户）**，不是 `HKLM`。用 `Registry.CurrentUser`，不要用 `Registry.LocalMachine`。
2. **只读（`writable: false`）**，而且**只读这一个值**。这个键属于系统主题设置，程序**绝不可以写它**（见 37.3）。
3. **任何异常都只意味着"读不到"，返回 `null`，绝不让程序因为读注册表失败而起不来**。缺键时由 9.3 的兜底规则接管。

### 9.5 运行时切换：监听 + 就位替换

**（1）怎么知道系统主题变了**

用 `Microsoft.Win32.SystemEvents.UserPreferenceChanged`：

```csharp
SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
{
    // 只看 General 与 Color（ImmersiveColorSet 归到 General）；
    // 字体、键盘、电源等类目与配色无关，没必要触发一次应用
    if (e.Category is not (UserPreferenceCategory.General
        or UserPreferenceCategory.Color
        or UserPreferenceCategory.VisualStyle))
    {
        return;
    }

    // 系统事件线程 → UI 线程。这里只做派发，判断留给 UI 线程做
    //（避免两次读注册表的结果不一致）
    _app.Dispatcher.BeginInvoke(new Action(() =>
    {
        if (Apply()) { ThemeChanged?.Invoke(this, _applied); }
    }));
}
```

**两个必须注意的点**：

- **它在"系统事件线程"上触发，不是 UI 线程。** 直接改 `Application.Resources` 会抛跨线程异常（`InvalidOperationException`）。**所有**对资源字典的操作都必须 `Dispatcher.BeginInvoke` 回到 UI 线程再做。
- **事件线程要求处理得够快。** 那里面只做一个 `Category` 比较 + 一次 `BeginInvoke`，**不做 IO、不读注册表、不建对象**。重活全部挪到 UI 线程。

**为什么不用轮询、也不用第三方库**：`SystemEvents` 在 WPF 项目里是**框架自带**的（`UseWPF=true` 时 SDK 自动带 `Microsoft.WindowsDesktop.App` 框架引用），**不需要任何 NuGet 包**。为了监听主题引入一个第三方库，是纯粹的坏账。若确实拿不到它，退而求其次是在窗口消息循环里处理 `WM_SETTINGCHANGE`。

**（2）怎么把新色板换上去**

```csharp
private const int ThemeDictionaryIndex = 0;   // 色板字典在 MergedDictionaries 里的锚点索引

public bool Apply()
{
    var target = ThemeResolver.Resolve(_readMode(), ReadSystemIsLightTheme());
    if (_current is not null && target == _applied) { return false; }   // 幂等

    // 先建新的再换旧的：中途抛异常时旧字典还在，界面不会落进"两套都没有"的状态
    var next = new ResourceDictionary { Source = MakeUri(target) };
    var dicts = _app.Resources.MergedDictionaries;

    // 第一次调用时，App.xaml 里静态合并的那份色板还在字典里（它是"设计期 + 启动兜底"用的）。
    // 必须把它清掉再用就位替换 —— 否则两份色板同时存在、键完全重名，
    // 命中哪个取决于索引顺序，运行时切换会变成"看起来没反应"或"只改了一半"。
    // 判据用文件名而不是"索引 0"：将来有别的字典插到前面也不会误伤。
    var existing = -1;
    for (var i = 0; i < dicts.Count; i++)
    {
        if (IsThemeDictionary(dicts[i])) { existing = i; break; }
    }

    if (existing < 0)
    {
        // 没有可替换的：插到最前，让色板作为基础层先被找到
        dicts.Insert(Math.Min(ThemeDictionaryIndex, dicts.Count), next);
    }
    else
    {
        // 就位替换：MergedDictionaries 是集合，赋值给索引会触发一次资源变更通知，
        // 所有 DynamicResource 引用在同一轮里重新解析
        dicts[existing] = next;
    }

    _current = next;
    _applied = target;
    return true;
}
```

**四个关键决定，每个都有原因**：

| 做法 | 为什么必须这样 |
|---|---|
| **就位替换**（`dicts[i] = next`），不是"先 `Remove` 再 `Insert`" | 先删后加会有一个**"色板整个缺失"的瞬间**。那一帧里**所有** `DynamicResource` 都解析不到、落成 `null`，界面会闪一下白（或黑）。就位替换是**一次**资源变更通知，没有中间态 |
| **先建新字典、再换上去** | 构造 `ResourceDictionary` 可能抛异常（路径写错、XAML 有语法错）。先建后换保证"换"这一步不会失败，失败时旧字典还在，界面不会两套都没有 |
| **`Apply()` 必须幂等** | 同一个目标主题重复调用直接返回、不碰字典。否则系统每发一次"主题变了"就重建一次字典，白白闪一下 |
| **判据用文件名，不用固定索引** | "色板一定在索引 0"只是当前的约定。将来有别的字典插到前面，写死索引 0 就会替换错对象。用 `Source` 的文件名判断才稳 |

**（3）关于"主题变更事件"**

代码里通常会有一个 `public event EventHandler<AppTheme>? ThemeChanged;`，供"需要重建自绘对象的订阅者"使用。**但要清楚它的语义边界**：只有**系统主题变化**这条路径会触发它。用户在**设置页手动换档**那条路径，语义上是"用户改了自己的偏好，界面随之调整"，通常是直接调 `Apply()` 而不经过这个事件。

**所以：不要依赖这个事件来让界面跟随主题。** 凡是能用 `DynamicResource` / `SetResourceReference`（见 9.6）跟随的，就让它自己跟随——那条路径**无论谁触发主题变更都成立**。把"界面正确性"押在一个"只在某条路径上才触发"的事件上，会在手动换档这条**最常见的路径**上静默失效。

### 9.6 代码自绘的画刷不会自己跟随（必读）

XAML 里的颜色靠 `DynamicResource` 自动跟随。**但在 C# 里拿到画刷、赋给某个属性之后，它就不跟随了。** 症结不在 `new`，而在**"一次取值、永久钉死引用"**。

```csharp
// ✗ 错：TryFindResource 取到的是"当时"那份字典里的那个实例。
//        这段代码通常在构造函数或某次 Build() 里只执行一次，
//        主题换了之后这个引用还指着旧实例。
_bar.Background = (Brush)TryFindResource("DockBrush");

// ✗ 更错：自己 new 一个。它跟资源字典没有任何关系，永远不会跟随。
_bar.Background = new SolidColorBrush(Color.FromRgb(0x2B, 0x2D, 0x30));

// ✓ 对：挂 DynamicResource 语义。资源一变，属性在同一轮内自动重新求值。
_bar.SetResourceReference(Border.BackgroundProperty, "DockBrush");

// ✓ 对：渐变、Effect 等 Freezable 一样适用 —— 换的是整个实例，不是改它的属性
_glowElement.SetResourceReference(Shape.FillProperty, "DockGlowBrush");
_lensElement.SetResourceReference(DockLensElement.FillBrushProperty, "DockLensFillBrush");
```

**四条实践要点**：

1. **存"资源键"而不是"画刷实例"。** 类里写 `private const string DockBrushKey = "DockBrush";`，而不是 `private Brush _dockBrush = ...;`。后者一旦缓存，就必然过期。
2. **`SetResourceReference` 要挂在"入树之前"**，并且**不要**同时给同一个属性写一个本地兜底值——本地值（local value）的优先级高于 `DynamicResource`，会把动态引用整个盖住。本项目曾经就是这样：Dock 条体背景 `_bar.Background = TryFindResource("DockBrush") as Brush` 只执行一次，导致条体不跟随主题，改成 `SetResourceReference` 之后解决。
3. **不要在 `OnRender` 里 `TryFindResource`。** 自定义绘制元素每帧都会重画，在那里查表等于"每帧一次资源查找 + 建画刷"。正确做法是把画刷做成**依赖属性**，入树时用 `SetResourceReference` 挂上，`OnRender` 只读属性。
4. **转换器（`IValueConverter`）是唯一的例外。** 它不是 `FrameworkElement`（那要求 `DependencyObject`），挂不了 `SetResourceReference`，只能在每次 `Convert` 里 `Application.Current.TryFindResource(key)`。要**在转换器内部 `Freeze()` 画刷**（跨线程安全 + 省掉变更通知），并且处理 `Application.Current` 为 `null` 的情况（单元测试、设计器里就是 `null`）——那样要有一条内置兜底色。

**判据**：一切**代码创建**的 `FrameworkElement`，只要它的颜色需要跟随主题，就必须用 `SetResourceReference`。**把这当成硬规则**，不要"等发现不跟随了再改"——因为症状是"部分跟随、部分不跟随"，比完全不跟随难查得多。

### 9.7 浅色不是把深色反过来

**最容易犯的错，就是把浅色当成深色的取反。** 两态在**取值方向**上确实相反，但在**成因**上完全不同，直接取反会得到一套"灰扑扑、脏兮兮、看不清"的界面。

**三条根本差异**：

| | 深色 | 浅色 |
|---|---|---|
| **层次靠什么** | **亮度差**：越靠上的元素越亮 | **描边 + 阴影**：白卡片浮在浅灰底上；底色差只在 2–8 级内微调 |
| **阴影的权重** | 重。卡片投影 `Opacity 0.28` | **轻得多**。同样一支阴影取 `0.10`（≈ 深色的 36%）。浅底反射率高，照搬深色强度会显得"脏"、像蒙了层灰 |
| **强调色** | 亮蓝 `#4C8DFF` | **必须压暗**为 `#1B5FD9`。同一个亮蓝在白底上对比度只有 **3.20**（不达 WCAG AA 4.5），压暗后达 **5.70** |

**四条具体的"不能照抄"**：

1. **警告横幅是整套换配色，不是调亮度。** 深色下是"深棕底 + 暖棕描边"（`#2E2A22` / `#5C4A22`），浅色下必须换成"浅黄底 + 暖黄描边"（`#FFF7E8` / `#E0C88A`）。把深棕调亮只会得到一个说不清是什么颜色的方块。**底色和描边都要跟着换成主题资源**，不要只换其中一个。
2. **输入框的"凹陷"语义靠描边，不靠底。** 深色下输入框 `#26282C` 比卡片 `#2B2D30` 暗，靠底色差就能看出"这是输入框"。浅色下 `FieldBrush` 与 `CardBrush` **都是纯白**——底色差为零，**描边成了识别"这是输入框"的唯一线索**，所以描边必须独立成一个键（`InputBorderBrush`），且对比度要够（按 WCAG 1.4.11 ≥3）。
3. **悬停 / 按下的"高亮"要反向。** 深色下的悬停是**加白**（`#1FFFFFFF` = 白 12%）；浅色下加白等于不可见，必须改成**压暗**（`#14000000` = 黑 8%）。同一个语义，两态方向相反。
4. **"纯白"这种视觉在浅色下会失效。** 深色条体上的辉光、透镜、悬停高亮原先都是代码里 `new` 出来的纯白画刷；浅色条体本身就是浅色，"白"等于不可见——**该反馈整个失效**。这些也必须做成主题资源（`DockGlowBrush` / `DockLensFillBrush` / `DockHoverFillBrush` / `DockLensStrokeBrush`），深色用白系、浅色用蓝系或黑系。

**反过来也一样**：深色下的"半透明白"、"深色遮罩"这些值，在浅色下多数要换成"半透明黑"或"浅色遮罩"。凡是画刷里带 alpha 的，两态都要**重新想一遍它的语义**，不能只改 RGB。

### 9.8 两态的"每层亮度差"规则

**深色态（原有规则，保留）**——层次靠**亮度递增**：

```
窗口底   #1C1C1E   ← 基准
输入框   #26282C   ← 比窗口底亮一点，但因为嵌在卡片里，视觉上是"凹"
卡片     #2B2D30   ← 比窗口底亮 15 级
卡片悬浮 #32353A   ← 比卡片亮 6 级
卡片次级 #33363B   ← 比卡片亮 8 级
按钮     #3A3D44   ← 比卡片亮 15 级
按钮 hover #454952 ← 再亮 11 级
分段选中 #4A4D55   ← 再亮 5 级
```

**规则**：每一层比它下面的那层亮 **6–15 级**（0–255 尺度）。超过 20 级会显得"贴了张白纸"，小于 4 级会看不出层次。深浅顺序**绝不可逆**（比如按钮不可以比卡片暗）。

**浅色态（对应规则）**——层次靠**"白卡片浮在浅灰底上" + 描边 + 阴影**：

```
窗口底   #F5F5F7   ← 基准（三段渐变：#FBFBFD → #F5F5F7 → #EFEFF3）
卡片     #FFFFFF   ← 纯白，比窗口底亮 10 级。这是全界面的"最高层"，到头了
卡片次级 #F2F2F5   ← 卡片**内部**的次级容器。注意方向：比卡片**暗** 13 级
卡片 hover #EDEDF2 ← 比卡片暗 18 级
按钮     #E9E9EE   ← 比卡片暗 22 级
按钮 hover #DFDFE6 ← 再暗 10 级
分段选中 #D5D5DC   ← 再暗 10 级
输入框   #FFFFFF   ← 与卡片同值 → **必须靠描边 #8E8E98 区分**（见 9.7）
```

**浅色态的三条规则**：

1. **方向与深色相反**：深色是"越上层越亮"，浅色是"卡片纯白占住上限，之后的次级元素只能往灰走"。**不要**试图在浅色里再找"比白更亮"的一层。
2. **层级差可以更小，但必须配描边**。深色靠 6–15 级亮度差撑起层次；浅色下 3–10 级的差别在浅底上并不明显（人眼对高亮度区的差别本就不敏感），所以**描边是主力**：卡片描边 `#B6B6C2`、发丝线 `#E5E5EA`、输入框描边 `#8E8E98`。
3. **阴影必须减到深色的 30%–45%**。本项目六支阴影的实测取值：卡片 `0.28 → 0.10`（36%）、胶囊外壳 `0.35 → 0.13`（37%）、旋钮 `0.32 → 0.12`（38%）、弹出面板 `0.5 → 0.18`（36%）、滑块旋钮 `0.4 → 0.15`（38%）、强调辉光 `0.7 → 0.28`（40%）。**辉光同时要换色**（`#4C8DFF → #1B5FD9`）。

**唯一的两态共同点**：开启态胶囊开关用强调色渐变，这是全界面唯一的彩色大面积填充——**这条规则两态都成立**。

## 10. 字体阶梯表

| 字号 | 字重 | 样式名 | 用途 |
|---|---|---|---|
| 30 | SemiBold | `BigValue` | 卡片内大数字（指标） |
| 26 | SemiBold | — | 页面级超大数字 |
| 20 | SemiBold | — | 页面级重点实体名 |
| 19 | SemiBold | （胶囊开关内） | 主开关文案 |
| 18 | SemiBold | — | 操作结果主行 |
| 16 | SemiBold | `SectionTitle` | 卡片小节标题 |
| 15 | Normal | — | 分段控件段文字 |
| 14 | Normal | （`TextBlock` 默认） | 正文 |
| 13.5 | Normal | — | 所有交互控件内文字 |
| 13 | Normal | `DimText` | 说明文字 |
| 13 | Normal + 等宽 | `MonoText` | 路径 / ID / 标记 |
| 12.5 | Normal + 等宽 | `ReadOnlyPathBox` | 只读路径框 |
| 12 | Normal | （提示气泡） | ToolTip |
| 11.5 | Normal | （导航条标签） | 悬浮导航条项标签 |

**规则**：新增文字先在这 6 档里找（30 / 16 / 14 / 13.5 / 13 / 11.5）。找不到才用一次性值，且要在 XAML 里就地写 `FontSize` 而**不要**新建一个全局样式——否则阶梯会越长越乱。

## 11. 间距体系表

| 值 | 语义 | 典型用法 |
|---|---|---|
| 1 | 发丝线 | `Border Height="1"` 分隔线 |
| 3 | 微 | 分段段的内缩 `Margin="3,0"`；窗口圆点之间的间隔 |
| 4 | 最小 | 图标与标签之间；分段容器内边距 |
| 6 | 小 | 弹出面板与触发器的间隔；进度条底槽高度的一半 |
| 8 | 小 | 圆点与文字之间；导航条的阴影余量；开关旋钮的左右内缩 |
| 9 | 小 | 按钮内边距 `Padding="16,9"` |
| 10 | 中 | 按钮之间的水平间距；输入框内边距 |
| 12 | 中 | 输入框内边距 `12,9`；列表项内边距 |
| 14 | 中 | 标题下间距；分隔线上下间距 |
| 16 | 中 | 卡片之间；按钮 `Padding="16,9"` 的横向 |
| 18 | 中 | 页面内容区上边距 |
| 20 | 大 | 卡片内边距 `22,20` 的纵向；导航条距窗口底 |
| 22 | 大 | 卡片左右内边距 |
| 28 | 大 | **页面左右边距 = 标题栏左右边距** |
| 46 | 结构 | 标题栏高度 |
| 118 | 结构 | 页面内容区下边距（给导航条让位） |
| 138 | 结构 | 底部渐隐遮罩高度 |

**规则**：不出现 5 / 7 / 11 / 13 / 15 / 17 这类"顺手写"的间距。要么用上表的值，要么用 4 的倍数。

## 12. 组件尺寸表

| 组件 | 尺寸 | 圆角 |
|---|---|---|
| 窗口圆角 | — | 20 |
| 卡片 | 自适应 | 20 |
| 卡片内边距 | 22,20 | — |
| 按钮（默认） | 高约 36（`Padding 16,9` + 13.5 字） | 12 |
| 按钮（主要/危险） | `Padding 22,10` | 12 |
| 按钮按下遮罩 | 比父级小 1 | 11 |
| 胶囊开关 | **620 × 76** | 38 |
| 开关旋钮 | 60 × 60，左边距 9 | 全圆 |
| 开关旋钮行程 | **542**（= 620 − 60 − 9 − 9） | — |
| 分段控件容器 | **高 56**（`Padding 4` + `UniformGrid Height 48` + 上下各 4）、`MaxWidth 620` | 28 |
| 分段段 | 高 48 | 24 |
| 输入框 | 高由 `Padding 12,9` 决定，圆角 10 | 10 |
| 下拉框 | 高 38、最小宽 130 | 10 |
| 下拉弹出面板 | `MaxHeight 260` | 12 |
| 列表 | 圆角 12，内边距 `0,4` | 12 |
| 滑块 | 高 22（轨道 6、旋钮 18） | 轨道 3 |
| 进度条 | 高 10 | 5 |
| 表格行 | 高 40 | — |
| 表格表头 | 高 38 | — |
| 复选框 | 20 × 20 | 6 |
| 单选框 | 20 × 20，内点 8 × 8 | 全圆 |
| 滚动条 | 宽 10；滑块宽 6、最小高 28 | 滑块 3 |
| 窗口圆点 | 19 × 19（命中区 28 × 28） | 全圆 |
| 标题栏 | 高 46 | — |
| 导航条 | **434 × 68**（控件整体 434 × 84） | 34 |
| 导航项 | 宽 = pitch（434 宽 5 项 → 85.2），高 68 | hover 26 |
| 导航项图标 | 22 × 22（`Viewbox`，内部 24×24 坐标） | — |
| 导航项标签 | 字号 11.5，距图标 4 | — |

## 13. 动效参数表

见 **4.2**。补充两条元规则：

1. **任何"位置/尺寸"的移动，如果时长超过 100ms，就必须有 `EaseOut` 类缓动。** 唯一允许线性的场合是"极短（≤ 100ms）的按下反馈"与"纯透明度淡入"。
2. **过冲只用于"回弹"**。前进方向的运动（滑入、展开、位移）不允许过冲——会显得失去控制。

## 14. 阴影与层级

| 层级 | 元素 | Z 序 | 深色阴影 | 浅色阴影 |
|---|---|---|---|---|
| 0 | 窗口背景 | — | 无 | 无 |
| 1 | 卡片 | 0 | `Blur 18 / Depth 4 / Op 0.28` | `Blur 18 / Depth 4 / Op 0.10` |
| 1 | 卡片（含表格/列表） | 0 | **无**（性能） | **无**（性能） |
| 2 | 卡片内小面板 | 0 | 无（靠 `CardAltBrush` 底色分层） | 无（靠 `CardAltBrush` 底色分层） |
| 3 | 底部渐隐遮罩 | **15** | 无（`ScrimBrush`） | 无（`ScrimBrush`） |
| 4 | 悬浮导航条 | **20** | `Blur 32 / Depth 10 / Op 0.55` | 同结构，`Op` 按 36% 折算 |
| 5 | 下拉弹出面板 | （Popup，天然置顶） | `Blur 24 / Depth 6 / Op 0.5` | `Blur 24 / Depth 6 / Op 0.18` |
| 5 | 提示气泡 | （Popup） | 无（`HasDropShadow="False"`） | 无（`HasDropShadow="False"`） |

**规则 1**：**大面积、会频繁重绘的元素不投影**。表里所有"有阴影"的元素都是小面积或静态的。

**规则 2（浅色专属）**：**浅色的阴影不透明度取深色的 30%–45%**。本项目六支命名阴影的实测折算：

| Effect | 深色 Op | 浅色 Op | 折算 |
|---|---|---|---|
| `ShadowCardEffect` | 0.28 | 0.10 | 36% |
| `ShadowCapsuleEffect` | 0.35 | 0.13 | 37% |
| `ShadowKnobEffect` | 0.32 | 0.12 | 38% |
| `ShadowAccentGlowEffect` | 0.7 | 0.28 | 40%（**同时换色** `#4C8DFF` → `#1B5FD9`） |
| `ShadowPopupEffect` | 0.5 | 0.18 | 36% |
| `ShadowThumbEffect` | 0.4 | 0.15 | 38% |

**为什么必须减**：浅底反射率高，同一支阴影压在浅色上视觉重量明显更大——照搬深色的 0.28 会让卡片显得"脏"、像蒙了层灰，而不是"浮起来"。**`BlurRadius` / `ShadowDepth` / `Direction` 三个几何参数两态保持不变**，只改 `Opacity`（辉光还要改 `Color`）。

---

# 第三部分 · 悬浮 Dock 完整规格

这一部分是一个**可以整份复用**的复杂组件：底部悬浮导航条。它带透镜放大、悬停磁性、按住"拿起"、果冻形变、辉光、拖动换项。

> **来源说明**：这套行为移植自一个 Flutter 应用（FlClash）的自研 UI 包 `prism_ui`（`navigation_dock.dart`），本项目的 C# 侧是**按几何尺寸与弹簧常数独立实现**的，不是 Dart 源码的逐行翻译。参数都是**事实性数值**（尺寸、频率、阻尼比）与交互行为。
> ⚠ **分发前请自行核对上游许可**（该上游项目为 GPL-3.0）。本指南给出的是参数与算法，不是代码。

**术语**：
- **条（bar）**：导航条本体，高 68、全圆角。
- **项（item）**：条上的一个目的地，等宽 `pitch`。
- **透镜（lens）**：选中项背后的那块半透明圆角高亮，会随选中项滑动、按下时"长大"、快速移动时横向拉长。
- **抬起（lift）**：0→1 的值。按下时 →1，透镜四边各长大 8px 并溢出条外。

## 15. 几何

### 15.1 核心公式

```
// 输入：span = 条宽，count = 项数
// 输出：pitch = 每项占位宽，lens = 透镜静止宽，inset = 第一项的左缘

if (count <= 1) {
    pitch = span - 8;
    lens  = span;
    inset = 4;
}
else {
    regularPitch = (span - 8) / count;
    if (regularPitch + 8 >= 84) {        // 等价于 regularPitch >= 76
        pitch = regularPitch;
        lens  = regularPitch + 8;
        inset = 4;
    }
    else {                                // 宽条装不下时的退化分支
        narrowLens   = min(84, span);
        closedPitch  = (span - narrowLens) / (count - 1);
        pitch        = closedPitch;
        lens         = narrowLens;
        inset        = (narrowLens - closedPitch) / 2;
    }
}
```

**参数含义**：
- `8` = `BarPadding × 2`（左右各 4 的内边距）。
- `84` = `MinLensWidth`（透镜的最小可用宽度，源于"项内要放得下一个 22px 图标 + 标签"）。
- 分支 C 是**窄条降级**：项挤在一起重叠，但选中透镜保持 84 的最小宽，看起来仍然是"透镜在项目上滑动"。

**静止透镜的位置**：

```
lensLeft = (position + 0.5) × pitch − lensWidth / 2 + inset
```

`position` 是**连续**的项位置（0 = 第 0 项中心，2.5 = 在 2、3 项之间）。透镜始终以"项中心"对齐。

### 15.2 本项目的具体数值（434 宽 5 项）

| 量 | 值 | 出处 |
|---|---|---|
| 控件整体 | 434 × 84 | 84 = 8 + 68 + 8（上下各 8 的阴影/抬起余量） |
| `span` | 426 | 434 − 8 |
| `pitch` | **85.2** | 426 / 5 |
| `lens` | **93.2** | 85.2 + 8 |
| `inset` | **4** | `BarPadding` |
| 项左缘 | 4 / 89.2 / 174.4 / 259.6 / 344.8 | `4 + 85.2 × i` |
| 透镜中心 X | 42.6 / 127.8 / 213.0 / 298.2 / 383.4 | `(i + 0.5) × 85.2` |
| 透镜左缘 X | −4 / 81.2 / 166.4 / 251.6 / 336.8 | 首尾**正好贴住条两端**（各溢出 4px 被条的圆角盖住） |
| 条圆角 | 34 | = 68 / 2 |
| 条距窗口底 | 28 | 8（控件内余量）+ 20（控件 `Margin`） |

> **已知的内部不一致**：规格散文里写"5 项需要 span ≥ 380"，但按上面的公式，临界点是 `pitch ≥ 76`，也就是 `span ≥ 76 × count + 8 = 388`。**以公式为准**（388）。这个差异只影响"多窄的条会掉进退化分支"这一个行为，不影响 434 这个正常尺寸。

### 15.3 透镜形状公式

```
growth     = 8 × 2 × lift                 // lift 0→1 时四边各长 8
lensWidth  = (lens + growth) × (1 + stretch)
lensHeight = (68   + growth) × (1 − stretch × 1.4)
lensLeft   = (position + 0.5) × pitch − lensWidth / 2
lensTop    = (68 − lensHeight) / 2
```

`stretch` 是果冻形变值（见 16.3）：横向拉长、纵向压扁（系数 1.4 > 1，所以压扁比拉长更明显，符合"果冻被拉细"的直觉）。

### 15.4 溢出规则

`lift = 1` 时透镜四边各长 **8px**。加上条本身是全圆角，透镜的上下左右都会**溢出条边界**。

**因此：条的外层容器绝对不能有 `Clip` 或 `ClipToBounds`。** 裁掉之后透镜会被框死在条里，整个控件会失去"灵动"感——这是本项目第一版最直接的翻车点，用户的原话是"不够灵动、像被框住"。

**推论**：控件整体高度必须是 `68 + 8 + 8 = 84`，多出来的上下各 8 既是阴影余量，也是**命中余量**（指针略高于条也能按到，见 19.2）。

### 15.5 常量总表

| 常量 | 值 | 含义 |
|---|---|---|
| `BarPadding` | 4 | 条内左右内边距 |
| `ShadowRoom` | 8 | 上下余量（阴影 + 抬起 + 命中） |
| `HitSlop` | 8 | 命中判定在条外的宽容量 |
| `MinLensWidth` | 84 | 透镜最小宽 |
| `IconSize` | 28 | 图标逻辑尺寸（本项目实际用 22 的 Viewbox 包 24 坐标） |
| `LabelSize` | 10 | 标签基准字号（本项目实际用 11.5） |
| `LabelGap` | 2 | 图标与标签间距（本项目实际用 4） |
| `LabelInset` | 2 | 标签裁剪区外扩 |
| `MinLabelSize` | 9 | 标签最小缩放（0.9） |
| `LensGrowth` | 8 | lift=1 时透镜每边增长 |
| `LensMagnify` | 0.16 | 透镜内那份实例的放大率（1 + 0.16×lift） |
| `PressGrowth` | 1/8 = 0.125 | 按下时条的整体放大基数 |
| `MaxPressGrowth` | 16 | 整条放大的像素上限 |
| `HoverSwell` | 0.4 | 悬停时条的目标放大系数（实际视觉约 +5%） |
| `HoverMagnet` | 0.2 | 悬停透镜向指针方向偏的最大比例 |
| `HoverParallax` | 0.5 | 项内容视差系数 |
| `HoverAlpha` | 0.08 | 悬停高亮块透明度（白 8%） |
| `Overdrag` | 0.35 | 拖动越界时的橡胶带限制（项单位） |
| `PullLimit` | 7/32 = 0.21875 | 整条横向拉伸的限幅（× 条高） |
| `PullStretch` | 0.5 | 拉伸值的折半系数 |
| `LiftSnap` | 0.975 | lift 到多少算"已抬起到位" |
| `LiftRelease` | 0.04 | 透镜距目标多近才允许"落下" |
| `JellySpeed` | 3 | 果冻速度归一化分母 |
| `JellyStretch` | 0.2 | 果冻形变幅度 |
| `JellyBrake` | 25 | 刹车项归一化分母 |
| `JellySquash` | 0.15 | 果冻压扁系数 |
| `JellyAspect` | 1.4 | 纵向压扁倍率 |
| `JellyRest` | 3e-3 | 果冻弹簧的静止容差（**必须比默认大**，见 16.4） |
| `GlowReach` | 28 | 辉光基础半径 |
| `GlowGrowth` | 3 | 辉光扩散倍数（最大半径 28 × 4 = 112） |
| `GlowPeak` | 0.06 | 辉光峰值透明度（实际用 `0.06 × glow²`） |
| `GlowWash` | 0.7 | 辉光"洗过"整条的比例（**语义未核实**） |
| `FlingProjectionMs` | 100 | 甩动投影时长 |
| `DragSlopPx` | 18 | 拖动判定门限（像素） |
| 透镜填充 | 白 15% | 选中项背后的高亮 |
| 悬停填充 | 白 8% | 悬停项背后的高亮 |

> **标注为"未核实"的项**：`GlowWash`（0.7）在上游喂给一个 fragment shader，其"洗过整条"的精确着色语义无法核实；本项目用径向渐变圆做**视觉近似**，并明确它不是行为等价。`LabelLeading`（14.5）的精确语义也未核实（是行高还是字距不确定）。

## 16. 弹簧物理

### 16.1 为什么不能用 `DoubleAnimation`

`DoubleAnimation`（以及 `BeginAnimation`）每次启动都会**从当前值重新开始、且不继承速度**。

对"目标值高频重设"的动效（悬停跟随、拖动跟随），这意味着动画每帧被重启，值被**钉在原地**——表现为"跟不上手、一抽一抽"。

Flutter 的 `AnimationController.animateWith` 有**完全相同的缺陷**（每次调用重启 ticker，新 ticker 第一帧 elapsed 为 0）。所以两边都得自建积分器。

**必须自建"持有 `(value, velocity)` 的弹簧"**，`SpringTo(target)` 时只换目标，**不重置速度、不重置位置**。

### 16.2 积分与子步切分

半隐式（辛）欧拉：

```
a = (k·(target − x) − c·v) / m
v += a·h
x += v·h
```

**两级保护**：

1. **帧级钳位**：`dt` 先钳到 **1/30 秒**。卡顿/断点后一次性给出很大的 `dt` 会让显式家族积分器发散。
2. **子步切分**：**钳位还不够**。稳定性取决于 `h·ω` 与 `h·c/m`：
   - 每个子步要求 `h·ω ≤ 0.25` 且 `h·c/m ≤ 0.25`；
   - 每帧至多 **16** 个子步（超出则按下限取子步长，宁可略不稳也不卡死）。

**为什么必须切子步——一个真实数字**：本项目最硬的弹簧 `ω = 2π/0.12 ≈ 52.4`、`ζ = 1`（临界阻尼），于是 `c/m = 2ζω ≈ 104.7`。在 `h = 1/60` 秒时：

```
h·ω    ≈ 0.87
h·c/m  ≈ 1.75  >  1        ← 阻尼项每步把速度推过头
```

`h·c/m > 1` 会让**速度符号逐帧翻转**并迅速发散：实测这个弹簧会冲到 **1e246**。

按上面的规则切分：`ceil(52.4/60/0.25) = 4` 个子步，两个条件都落到 0.25 以内，稳定。**1/60 帧下最硬的弹簧只需 4 个子步。**

子步只是把同一条半隐式欧拉公式走得更细，**不改变积分格式**。

### 16.3 静止判定

- 距离容差 `rest`（默认 **1e-3**）；
- 速度容差 `rest · √(k/m)`；
- 两者**同时**满足才判静止：把值吸附到目标、速度清零、状态置为静止。

**静止后 `Target` 属性必须读作当前值**（而不是记住的旧目标）。这样调用点"只在目标变化时才重设"的写法（`if (newTarget != spring.Target) spring.SpringTo(newTarget)`）会天然收敛，不会每帧都触发一次无意义的 `SpringTo`。

**果冻弹簧的容差要放大到 3e-3**：它的值本身很小（量级 0.1），用 1e-3 会让它在极小残差上**永远微动**，从而每帧都产生重绘、永远判不到静止、永远停不了渲染循环。

### 16.4 弹簧参数组（共 11 组）

参数用「时长 + 回弹」表达（`bounce 0` = 临界阻尼无过冲）：

```
ω = 2π / duration        // 近似：一个振荡周期走完 duration 秒
k = ω² · m               // m 一律取 1
ζ = 1 − bounce
c = 2 · ζ · √(k·m)
```

| # | 名称 | 参数 | 换算 | 驱动的量 | 语义 |
|---|---|---|---|---|---|
| ① | `TrackSpring` | duration 120ms, bounce 0 | ω≈52.4, c≈104.7 | 拖动越界的拉伸量；松手后"气球回弹" | **最快、跟手** |
| ② | `PressSpring` | m=1, k=311, ζ=0.593 | ω≈17.63, c≈20.91 | 按下时的条放大；按下的抬起；拉伸归零 | 中等，略有回弹 |
| ③ | `FollowSpring` | m=1, k=1024, ζ=0.9 | ω=32, c=57.6 | 拖动时透镜的跟手位置 | **刚度远大于其他**——跟手必须快 |
| ④ | `LiftSpring` | duration 250ms, bounce 0 | — | 抬起 `lift → 1` / `→ 0` | 抬起与落下 |
| ⑤ | `TravelSpring` | duration 400ms, bounce 0.15 | ω≈15.7, ζ=0.85 | 换项时透镜的跨项移动 | **最慢、最"重"** |
| ⑥ | `JellySpring` | m=1, k=100, ζ=0.4 | ω=10, c=8 | 果冻形变值 | **明显欠阻尼，会回弹** |
| ⑦ | `SettleSpring` | duration 500ms, bounce 0.32 | ζ=0.68 | 悬停时条的目标放大 | 慢收敛 |
| ⑧ | `HoverSpring` | duration 260ms, bounce 0.18 | ζ=0.82 | 悬停透镜位置；每项视差 | 悬停跟随 |
| ⑨ | `FadeSpring` | duration 200ms, bounce 0 | — | 悬停高亮的 0↔1 淡入淡出 | 无过冲 |
| ⑩ | `GlowInSpring` | duration 100ms, bounce 0 | — | 辉光 `→ 1` | **亮起很快** |
| ⑪ | `GlowOutSpring` | duration 500ms, bounce 0 | — | 辉光 `→ 0` 与扩散 `→ 1` | **慢速衰减 + 扩散 = 光晕散开** |

**关于"十二组"**：某些文档标题写"十二组弹簧"，但表格实际只有 **11** 组。另有 4 条内部弹簧（抬起 / 悬停 / 拉动 X / 拉动 Y）并**不是独立参数组**，它们复用 ②⑦①。另有一个 `PresenceSpring`（416ms, bounce 0.25）属于**另一个组件的页面过渡**，不在本节 11 组之内，列出仅为避免迁移时遗漏。

**调参直觉**：
- 想更跟手 → 提高 `FollowSpring` 的 `k`（它对拖动跟手的贡献最大）。
- 想更"重" → 拉长 `TravelSpring` 的 duration。
- 想更"弹" → 降低 `JellySpring` 的 `ζ`。
- **不要**为了让动画"更快"就把所有弹簧一起调硬——这套手感来自**不同弹簧之间的速度差**（跟手快、移动慢、亮起快、衰减慢），不是来自整体快慢。

## 17. 渲染方案：每项两份实例

### 17.1 为什么需要两份

参考实现（Flutter）在**一次 paint** 里把同一棵子树推两层裁剪画两遍：一遍"透镜外"、一遍"透镜内"，且透镜内那份整体染成主题色。

WPF 的视觉树是**严格的单父级有向树**——一个元素不可能同时出现在两处。

**三种替代方案**：

| 方案 | 做法 | 评价 |
|---|---|---|
| (a) `VisualBrush` 镜像 | 把项内容做成 `VisualBrush`，在两个带 `Clip` 的矩形里分别 `Fill` | 性能可接受，但**文字可能有渲染差异** |
| **(b) 两份实例** | 每项实例化两次，各带独立 `Clip` | **推荐**：与上游分层一一对应，便于逐层对齐。代价：元素数量 ×2 |
| (c) 单份 + 双 `OpacityMask`/`Clip` 组合 | — | 不够精确 |

**本项目选 (b)。**

因此：**图标必须是 `DataTemplate` 而不是现成的 `UIElement`**——只有模板能被实例化两次（`LoadContent()` 每调一次得到一份新实例）。

### 17.2 结构

```
OutsideHost                       Clip = ([moved(rest) ∪ bounds].inflate(2)) 减去透镜
  └─ _outsideMotion               Translate.X = 视差 × 项宽
       ├─ RadioButton             可聚焦、有语义、有 ToolTip 的那一份
       └─ 焦点环                    白 10% 圆角块，仅键盘聚焦时可见

InsideHost                        Clip = 透镜胶囊
  └─ _insideMotion                Scale = 1 + 0.16 × lift（围绕**本项中心**）+ Translate = 视差
       └─ RadioButton             纯视觉副本：不参与命中 / 焦点 / 无障碍
```

**一个关键约定**：`Clip` **一律设在"不带任何 `RenderTransform` 的外层 Host"上**。这样裁剪几何永远在"项局部坐标"里计算，与被变换的内容互不干扰——这正是上游的语义（裁剪用静止坐标，内容按静止/放大矩阵移动）。

### 17.3 两个裁剪几何

**透镜内**（就是透镜本身）：

```csharp
var r = ToRect(LensBounds(position, stretch, lift));
return new RectangleGeometry(r, r.Height / 2, r.Height / 2);   // 全圆角
```

**透镜外**（"本项矩形 ∪ 位移后的本项矩形"外扩 2，再减去透镜）：

```csharp
var bounds = new Rect(0, 0, _pitch, _height);
var moved  = new Rect(shiftPx, 0, _pitch, _height);
var reach  = Rect.Union(bounds, moved);
reach.Inflate(LabelInset, LabelInset);                          // 外扩 2

var lens     = ToRect(LensBounds(position, stretch, lift));
var lensClip = new RectangleGeometry(lens, lens.Height / 2, lens.Height / 2);
return new CombinedGeometry(GeometryCombineMode.Exclude,     // Exclude = evenOdd 的"减去"
                            new RectangleGeometry(reach), lensClip);
```

**`Exclude` 就是"减去"**：`CombinedGeometry(Exclude, A, B)` = A 中不属于 B 的部分。

**退化尺寸保护**：任何一方宽或高 ≤ 1 时，把宽高夹到 1，否则圆角几何会自交（`RectangleGeometry` 在退化尺寸下会画出意料之外的形状）。

### 17.4 每帧更新与"值没变就不重建"

```csharp
public void Update(double position, double stretch, double lift, double shift)
{
    var shiftPx = shift * _pitch;
    if (_outsideShift.X != shiftPx) _outsideShift.X = shiftPx;
    if (_insideShift.X  != shiftPx) _insideShift.X  = shiftPx;

    var magnify = 1 + 0.16 * lift;                 // LensMagnify
    if (_insideScale.ScaleX != magnify)
    {
        _insideScale.ScaleX = magnify;
        _insideScale.ScaleY = magnify;
    }

    // 裁剪几何重建很贵：入参没变就跳过（静止时一帧都不会重建）
    if (!_hasOutsideClip || _outPosition != position || _outStretch != stretch
        || _outLift != lift || _outShift != shiftPx)
    {
        _hasOutsideClip = true;
        _outPosition = position; _outStretch = stretch;
        _outLift = lift; _outShift = shiftPx;
        OutsideHost.Clip = BuildOutsideClip(position, stretch, lift, shiftPx);
    }

    if (_inPosition != position || _inStretch != stretch || _inLift != lift)
    {
        _inPosition = position; _inStretch = stretch; _inLift = lift;
        InsideHost.Clip = BuildLensClip(position, stretch, lift);
    }
}
```

**缓存的字段是 4 个 / 3 个 double**，每次比较就是几次浮点比较，非常便宜；但省下的是每帧 5 组几何对象的分配与合并计算。**静止态下这个缓存在 100% 命中**——这是"空闲不烧 CPU"的第二个支点（第一个是 22 节的停渲染）。

### 17.5 透镜内那份的着色

上游用 `ColorFilterLayer` + `BlendMode.srcIn` 把整份内容染成主题色。WPF 没有对等的"整体染色"。

**本项目做法**：透镜内那份的 `RadioButton.Foreground` 直接给主题色（`AccentBrush`），图标用 `Fill/Stroke` 绑 `Foreground`（`RelativeSource AncestorType=RadioButton`），标签文字也用 `Foreground`。

**结果与 `srcIn` 在视觉上等价**（因为项的内容本来就是单色的矢量图形）。**若你的图标本身是彩色的**，这个做法不成立——那时需要改用不透明遮罩（`OpacityMask`）或接受"透镜内不染色"的降级。

### 17.6 透镜本身的绘制

透镜与悬停高亮块**不要用 `Border` + 每帧改 `Width/Height`**（那是布局属性，见禁令 3）。

**用一个自定义 `FrameworkElement`，重写 `OnRender`**：

```csharp
internal sealed class DockLensElement : FrameworkElement
{
    private DockRect _rect; private double _barTop; private double _alpha; private bool _hasRect;

    public void SetShape(DockRect rect, double barTop, double alpha01)
    {
        // 变化小于阈值就不重绘（静止时零重绘）
        if (_hasRect
            && Math.Abs(_rect.Left - rect.Left) < 0.01 && Math.Abs(_rect.Top - rect.Top) < 0.01
            && Math.Abs(_rect.Width - rect.Width) < 0.01 && Math.Abs(_rect.Height - rect.Height) < 0.01
            && Math.Abs(_barTop - barTop) < 0.01 && Math.Abs(_alpha - alpha01) < 0.002)
            return;

        _rect = rect; _barTop = barTop; _alpha = alpha01;
        _hasRect = rect.Width > 0 && rect.Height > 0 && alpha01 > 0.001;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (!_hasRect || _alpha <= 0.001) return;

        var r = new Rect(_rect.Left, _barTop + _rect.Top,
                         Math.Max(1.0, _rect.Width), Math.Max(1.0, _rect.Height));
        double radius = Math.Min(r.Height / 2.0, r.Width / 2.0);
        var brush = new SolidColorBrush(Color.FromArgb(
            (byte)Math.Clamp(_alpha * 255.0, 0, 255), 255, 255, 255));
        brush.Freeze();
        dc.DrawRoundedRectangle(brush, null, r, radius, radius);
    }
}
```

**圆角半径取 `min(h/2, w/2)`**：这样"横向拉伸的果冻"仍然是胶囊而不是带直边的圆角矩形。

**悬停高亮块**用同一个类，透明度改成 `0.08 × hoverShow`。

### 17.7 辉光（视觉近似）

上游的辉光是 fragment shader（半径与"洗过整条"的着色公式**无法核实**）。本项目用**径向渐变圆 + 缩放**做近似：

```csharp
// 一个 224×224 的 Ellipse（= 最大半径 112 的两倍），中心白、边缘透明
brush.GradientStops.Add(new GradientStop(Color.FromArgb(255, 255, 255, 255), 0.0));
brush.GradientStops.Add(new GradientStop(Color.FromArgb(120, 255, 255, 255), 0.45));
brush.GradientStops.Add(new GradientStop(Color.FromArgb(0,   255, 255, 255), 1.0));
```

每帧：

```csharp
double reach = GlowReach * (1.0 + GlowGrowth * _glowSpread.Value);   // 28 → 112
double scale = reach / GlowMaxRadius;                                 // 相对 112
_glowScale.ScaleX = _glowScale.ScaleY = scale;
_glowShift.X = _glowAt - GlowMaxRadius;                               // _glowAt 是**条局部坐标**
_glowShift.Y = BarTop + BarHeight / 2.0 - GlowMaxRadius;
_glowElement.Opacity = GlowPeak * _glow.Value * _glow.Value;          // 0.06 × glow²
```

**两个要点**：
1. `_glowAt` 用**条局部坐标**，不是窗口坐标。
2. 透明度用 **`glow²`** 而不是 `glow`——二次曲线让辉光在刚亮起时更暗、接近满值时更亮，这是"闪一下"感到来源。

## 18. 果冻形变

### 18.1 目标值

```csharp
public static double JellyTarget(double velocity, double acceleration)
{
    double sign      = Math.Sign(velocity);
    double braking   = Math.Max(0, -acceleration * sign);
    return JellyStretch * Saturate(Math.Abs(velocity) / JellySpeed)     // +0.2 × saturate(|v|/3)
         - JellySquash  * Saturate(braking / JellyBrake);               // −0.15 × saturate(brake/25)
}

// Saturate(v) = 1 − 2/(e^(2v) + 1)      ← 奇函数，值域 (−1, 1)
```

`velocity` 的单位是**项/秒**（透镜在项之间的移动速度），`acceleration` 是它的加速度。

**三条语义**：
1. **走得越快，拉得越长**（拉伸项，上限 +0.2）。
2. **刹得越狠，压得越扁**（刹车项，上限 −0.15）。这正是"果冻"的来源：加速时被拉长，急停时被压扁。
3. 停下时两项都归零，透镜弹回原形。

> **已知不精确**：某些文档把这个 `Saturate` 的值域写成 `(0,1)`。按公式 `1 − 2/(e^(2v)+1)` 展开，实际值域是 **(−1, 1)**，且它是奇函数。**以公式为准。**

### 18.2 数值示例

| `velocity`（项/秒） | `acceleration` | 拉伸项 | 刹车项 | 结果 |
|---|---|---|---|---|
| 0 | 0 | 0 | 0 | **0.000**（静止） |
| 1 | 0 | 0.2 × 0.46 = 0.092 | 0 | **+0.092** |
| 3 | 0 | 0.2 × 0.86 = 0.173 | 0 | **+0.173** |
| 10 | 0 | 0.2 × 1.00 = 0.200 | 0 | **+0.200**（饱和） |
| 0 | −25 | 0 | 0.15 × 0.86 = 0.129 | **−0.129** |
| 3 | −25 | 0.173 | 0.129 | **+0.044**（拉长与压扁相互抵消） |

**注意最后一行**：透镜正在快速移动但同时在急刹车时，两个效果会相互抵消。这不是 bug——它让"甩过去然后停住"的动作看起来像一坨有质量的胶。

### 18.3 果冻与透镜的关系

果冻值 `stretch` 直接进 14.3 的透镜形状公式：

```
lensWidth  = (lens + growth) × (1 + stretch)
lensHeight = (68   + growth) × (1 − stretch × 1.4)
```

`stretch = +0.2` 时：宽 ×1.2、高 ×(1 − 0.28) = ×0.72。视觉上就是"被甩长了的胶囊"。

**每帧的驱动**：

```csharp
double jellyTarget = JellyTarget(_lensPos.Velocity, _lensPos.Acceleration);
if (Math.Abs(jellyTarget - _jelly.Target) > 1e-9)
    _jelly.SpringTo(jellyTarget, JellySpring);
```

## 19. 交互

### 19.1 状态机

状态定义：

| 状态 | 含义 |
|---|---|
| `IDLE` | 无按压、无悬停 |
| `HOVER` | 指针悬停、未按压 |
| `ARMED` | 已按下，但横向位移 < 18px |
| `DRAG` | 已越过 18px 门限 |
| `DROP` | 已释放，等待透镜到位或正在落下 |

| 当前 | 事件 | 条件 | 新状态 | 副作用 |
|---|---|---|---|---|
| — | Down | 已有在途指针 或 非主键 | 不变 | 无 |
| 任意 | Down | 主键且无在途指针 | `ARMED`（空列表则 `IDLE`） | 记录指针与按下点；`hoverShow → 0`（**立即**跳到位，不是渐变）；`glowSpread → 0`（立即）；`glow → 1`；`swell → 1`；`lift → 1`；`lens → 按下的项`；捕获鼠标；取焦点 |
| `ARMED` | Move | `|Δx| < 18` | `ARMED` | 只更新辉光位置 |
| `ARMED` | Move | `|Δx| ≥ 18` | `DRAG` | `dragging = true`，转下面的 `DRAG` 行为 |
| `DRAG` | Move | 每帧 | `DRAG` | `lens` 跟手（`FollowSpring`）；越界走橡胶带并把整条横向拉长；跨项时更新 `pressedIndex` |
| `ARMED`/`DRAG` | Up | — | `DROP` | 提交选中（若与当前不同）；`lens → 目标项`（`TravelSpring`）；`dropping = true`；`glow → 0`；`glowSpread → 1`；`stretch → 0`；若指针仍在条上则恢复悬停态 |
| `ARMED`/`DRAG` | Cancel | — | `DROP` | 同 Up，但只把 `lens` 送回**当前选中项**、**不提交** |
| `DROP` | 每帧 | `lift ≥ 0.975` 且无按压 且 `|lens.target − lens.value| ≤ 0.04` | `IDLE` | `dropping = false`；`lift → 0` |
| `IDLE` | Hover | 有条目 | `HOVER` | 设指针；`hoverPos` **首帧直接跳到位**（不从 0 滑入）；`hoverShow → 1`；`swell → 0.4` |
| `HOVER` | Hover | 每帧 | `HOVER` | `hoverPos` 跟随吸附位置 |
| `HOVER` | Exit | — | `IDLE` | 清指针；`hoverShow → 0`；`swell → 0` |
| 任意 | 选中项外部变化 | 无按压 | 不变 | 透镜弹到新位置（`TravelSpring`） |

**三处容易误读的时序（迁移时必须一致）**：

1. **`swell` 在按下时直接到 1，并在整个按住期间保持。** 悬停的"回落到 0.4"只在**没有按压**时才写入。所以按住不放时条一直是最大放大；松手后才回落到悬停值或 0。
2. **同一个最快弹簧（`TrackSpring`）同时管"越界拉伸"和"气球回弹"。** 拖动中每帧用它重设拉伸目标（快跟手），松手时改用 `PressSpring` 归零（慢回弹）。**"快跟手、慢回弹"就是从这里来的。**
3. **释放时会立刻检查一次"能否落下"。** 所以"透镜已经在目标上"的常规点击会**立即**开始落下；只有"跨项"的点击才会保持抬起，直到透镜滑到位。

### 19.2 命中：中线吸附

**这是最容易被忽略、但一旦不做就会被用户立刻发现的一条。**

如果按"项的矩形范围"做命中，就会出现：透镜抬起时四边各溢出 8px，指针落在溢出区域却点不到；或者条两端的圆角外"看得见却点不到 / 点得到却不在视觉上"。

**做法：重写 `HitTestCore`，把命中点投影到条的脊线上再判定。**

```csharp
protected override HitTestResult? HitTestCore(PointHitTestParameters p)
{
    var pt = p.HitPoint;
    if (!IsOverBar(pt)) return null;                 // 条范围外（含 8px 余量）

    double radius  = BarHeight / 2.0;
    double spineX  = Math.Clamp(pt.X, radius, Math.Max(radius, Width - radius));
    return new PointHitTestResult(this, new Point(spineX, BarTop + BarHeight / 2.0));
}

private bool IsOverBar(Point p) =>
    p.X >= -HitSlop && p.X <= Width + HitSlop
 && p.Y >= -HitSlop && p.Y <= BarTop + BarHeight + HitSlop;
```

**三个细节**：
1. **y 一律取条的中线**——所以"指针略高于条"（比如图标已经放大冒出来）也算按到条上。
2. **x 钳到 `[radius, Width − radius]`**——条是胶囊形，两端圆角之外的区域在视觉上属于条，钳制后不会出现"点得到却不在视觉上"。
3. 项的 `RadioButton` 一律设 **`IsHitTestVisible="False"`**，命中**全部**由控件的 `HitTestCore` 处理。这样点击与拖动共用同一套坐标逻辑，不会出现"按钮吃掉了一半的按下事件"导致拖动断掉。

### 19.3 位置换算与橡胶带

```csharp
// 条内 x → 最近项索引
int IndexAt(double x)
{
    double raw = (x - layout.Inset) / layout.Pitch - 0.5;
    return (int)Math.Clamp(Math.Round(raw, MidpointRounding.AwayFromZero), 0, count - 1);
}

// 条内 x → 连续项位置（越界走橡胶带）
double PositionAt(double x)
{
    double raw  = (x - layout.Inset) / layout.Pitch - 0.5;
    double last = count - 1;
    if (raw < 0)    return RubberBand(raw, Overdrag);
    if (raw > last) return last + RubberBand(raw - last, Overdrag);
    return raw;
}

// 悬停：吸附到最近项后，再向指针方向偏 20%
double LeanAt(double x)
{
    double raw     = (x - layout.Inset) / layout.Pitch - 0.5;
    double nearest = Math.Round(raw, MidpointRounding.AwayFromZero);
    return nearest + (raw - nearest) * HoverMagnet;      // HoverMagnet = 0.2
}
```

**橡胶带（阻尼曲线）**：

```csharp
public static double RubberBand(double overshoot, double limit)
{
    if (limit <= 0 || overshoot == 0 || !double.IsFinite(overshoot)) return 0;
    double sign = Math.Sign(overshoot);
    return limit * (1 - 1 / (Math.Abs(overshoot) * 0.55 / limit + 1)) * sign;
}
```

它的效果是"越拖越沉"：拖出 1 个单位只走约 0.35，拖出 10 个单位也不到 limit。

### 19.4 拖动越界时的整条拉伸

```csharp
double raw  = (p.X - layout.Inset) / layout.Pitch - 0.5;
double last = count - 1;
double over = 0;
if (raw < 0)         over = raw * layout.Pitch;
else if (raw > last) over = (raw - last) * layout.Pitch;

double limit     = BarHeight * PullLimit;                                  // 68 × 0.21875 ≈ 14.9
double stretched = RubberBand(over, limit) * PullStretch;                  // × 0.5
if (_stretch.Target != stretched) _stretch.SpringTo(stretched, TrackSpring);
```

整条的最大横向拉伸 ≈ 14.9 × 0.5 ≈ **7.5px**，视觉上是"条被拽长了一点"。不要调大——这条的用途是**触觉反馈的视觉化**，不是位移。

### 19.5 按下时的两个放大

```csharp
// 整条放大：基数 min(span/8, 16) 像素，再按 swell 缩放
double growPx   = Math.Min(_span * PressGrowth * 2.0, MaxPressGrowth);
double growScale = 1.0 + (_swell.Value * growPx * 2.0 / Math.Max(1.0, _span));
double pullScale = 1.0 + (_stretch.Value / Math.Max(1.0, _span));

_barScale.ScaleX = growScale * pullScale;    // 横向受拉伸影响
_barScale.ScaleY = growScale;                // 纵向不受
```

`span = 426` 时 `growPx = min(426/8, 16) = 16`，满按下时 `growScale = 1 + 16×2/426 ≈ 1.075`……**但实际观感是约 +3.7%**，因为 `swell` 的目标在按下时是 1、松手后回落到 0.4（悬停）或 0，而且 `swell` 本身是弹簧，很少真正到达 1。

**放大原点是 `(0.5, 1.0)`——条的中下缘**。这样条"向下扎"的感觉更像实物被按下去，而不是从中心膨胀。

**单项放大**：透镜内那份的 `ScaleTransform` 围绕**本项中心**放大 `1 + 0.16 × lift`（`lift = 1` 时 +16%，但因为它同时被裁剪到透镜内，视觉上看到的是"图标在透镜里变大"）。

> ⚠ **放大中心是"本项中心"，不是透镜中心。** 用透镜中心会让相邻项的图标在透镜边缘处发生不自然的伸缩。这一条在参考实现里有明确标注。

### 19.6 甩动

拖动松手时可以带一个甩动，把选中项往松手方向"推"最多 **1 项**：

```
投影时长 = 100ms
预测位置 = 当前连续位置 + 速度 × 0.1s
新的 pressedIndex = clamp(round(预测位置), 0, count-1)
```

**但注意**：越界拖动会**改写下一次**的 `pressedIndex`，**不会取消提交**。也就是说"按下 → 拖动越过 18px → 松手"**仍然会选中当前落点项**。这与"拖动不改选中"的直觉相反，是参考实现的既定行为。

**如果你决定偏离这一点，必须在代码注释里显式写"有意偏离"**，否则下一个人会以为是 bug。

### 19.7 提交语义

```
只有真正的 Up 才提交选中项。
Cancel（失焦/系统打断）不提交：透镜送回当前选中项。
```

```csharp
bool commit = pressed >= 0 && pressed != _selectedIndex;
double travelTarget = pressed >= 0 ? pressed : _selectedIndex;
_lensPos.SpringTo(travelTarget, TravelSpring);
_dropping = true;

if (commit)
{
    _selectedIndex = pressed;
    SelectedIndexChanged?.Invoke(this, pressed);      // 通知外部切页
}
```

**`SelectedIndex` 的 setter 要挡住重复赋值**（相同值直接返回），否则外部同步与内部提交会互相触发。

## 20. 键盘

| 按键 | 行为 |
|---|---|
| `←` | 选中项 −1（到 0 为止） |
| `→` | 选中项 +1（到末项为止） |
| `Home` | 选中第 0 项 |
| `End` | 选中末项 |
| `Tab` | 进入/离开整个控件（控件 `Focusable = true`） |

```csharp
protected override void OnKeyDown(KeyEventArgs e)
{
    base.OnKeyDown(e);
    if (!_built || _items.Count == 0) return;

    switch (e.Key)
    {
        case Key.Left:  SelectedIndex = Math.Max(0, _selectedIndex - 1);                  e.Handled = true; break;
        case Key.Right: SelectedIndex = Math.Min(_items.Count - 1, _selectedIndex + 1);   e.Handled = true; break;
        case Key.Home:  SelectedIndex = 0;                                                e.Handled = true; break;
        case Key.End:   SelectedIndex = _items.Count - 1;                                 e.Handled = true; break;
    }
}
```

**参考实现说明**：上游**没有显式绑定方向键**，靠 Flutter 默认的焦点遍历与 `ActivateIntent`（Enter/Space）。本项目**额外加了方向键**——这是**有意的增强**（底部导航条用左右键切页是桌面用户的肌肉记忆）。迁移到别的框架时，方向键支持是推荐项而非必需项。

## 21. 无障碍与焦点

| 项 | 做法 |
|---|---|
| 语义 | 每一项 = "可选中按钮"，`AutomationProperties.Name` = 项的标签文本 |
| 焦点 | **只有"透镜外"那一份**参与焦点与无障碍；透镜内那份显式 `Focusable=false`、`IsTabStop=false`、`Name` 清空 |
| 焦点环 | 自绘：宽 = `pitch`、高 = `max(4, height − 10)`、圆角 = 高/2、填充白 10%、无焦点时 `Opacity=0` |
| 系统焦点框 | 必须关掉（`FocusVisualStyle="{x:Null}"`），否则会叠一圈系统虚线 |
| ToolTip | **只在标签溢出时才挂**（`room = pitch − LabelInset×2`，标签实际宽 > room 才挂） |

**"只在透镜外挂语义"是本组件最关键的无障碍边界。** 如果两份实例都进无障碍树，读屏会读出两遍，`Tab` 会走两遍，用户会彻底懵。

## 22. 渲染循环与静态收敛

### 22.1 结构

```csharp
private bool _running;
private long _lastTick;

private void EnsureRunning()
{
    if (_running) return;
    _running = true;
    _lastTick = 0;
    CompositionTarget.Rendering += OnFrame;
}

private void StopClock()
{
    if (!_running) return;
    _running = false;
    CompositionTarget.Rendering -= OnFrame;
}

private void OnFrame(object? sender, EventArgs e)
{
    long now = Stopwatch.GetTimestamp();
    double dt = _lastTick == 0 ? 1.0 / 60.0
                               : (now - _lastTick) / (double)Stopwatch.Frequency;
    _lastTick = now;

    if (!double.IsFinite(dt) || dt <= 0) dt = 1.0 / 60.0;
    if (dt > 1.0 / 30.0) dt = 1.0 / 30.0;         // 窗口被挂起过：按 1/30 算，避免弹簧跳变

    bool moving = Tick(dt);
    Apply();

    // 全都静止且手指没按着 → 停掉渲染回调
    if (!moving && !_pointerDown) StopClock();
}
```

**任何交互入口都必须调用 `EnsureRunning()`**：按下、移动、离开、选中项变化、外部同步选中项。

### 22.2 `Tick` 返回"是否还有东西在动"

```csharp
bool moving = false;
moving |= _lensPos.Step(dt);
moving |= _followPos.Step(dt);
moving |= _hoverPos.Step(dt);
moving |= _hoverShow.Step(dt);
moving |= _lift.Step(dt);
moving |= _jelly.Step(dt);
moving |= _swell.Step(dt);
moving |= _stretch.Step(dt);
moving |= _glow.Step(dt);
moving |= _glowSpread.Step(dt);
for (int i = 0; i < _parallax.Count; i++) moving |= _parallax[i].Step(dt);
```

**新增任何持续运行的弹簧/计时器，都必须把它并进这个 `moving`**，否则它的静止不会被观察到，渲染循环永远不会停，空闲 CPU 会悄悄涨回去。

### 22.3 效果

| | 空闲 CPU（单核） |
|---|---|
| 不停渲染 | ≈ **7.5%** |
| 静止即停 | ≈ **0.10%** |

工作集不变，交互手感无任何变化。在**分层窗口（软件渲染）**下这一条是**必需的**，不是优化。

**补充**：悬停视差的静止容差必须**收紧**（从 0.05 项收到 0.005 项）。因为磁性偏移的最大值本身才 `0.2 × 0.5 × 85.2 ≈ 8.5px`……实际上如果视差的静止阈值取 0.05 项（≈ 4.3px），吸附会**停在半路**且永远判不到静止——这是个"阈值比信号还大"的典型错误。

## 23. 参数调校表

| 想改什么 | 改哪个常量 | 会连带影响什么 |
|---|---|---|
| 条宽 / 条高 | 控件 `Width` / `BarHeight` | **必须重算 `pitch` / `lens` / `inset`**；条高改了还要改圆角（= 高/2）、`PullLimit` 的基数、`pressedIndex` 的命中半径 |
| 项数 | `Items.Count` | `pitch` 自动重算；项数变化后 `selectedIndex` 要 `clamp` |
| 透镜大小 | `LensGrowth`（默认 8） | 溢出量 = 该值；控件上下余量 `ShadowRoom` 必须 ≥ 它 |
| 抬起幅度 | `LensGrowth` + `LensMagnify`（0.16） | 前者管透镜长大，后者管内容放大 |
| 悬停放大 | `HoverSwell`（0.4）、`PressGrowth`（0.125） | 值越大越"跳" |
| 磁性强弱 | `HoverMagnet`（0.2）、`HoverParallax`（0.5） | 磁性偏移最大 = `HoverMagnet × HoverParallax × pitch` |
| 弹簧软硬 | 那几个 `SpringDescription` 的 `duration` / `bounce` | **注意**：调硬后要检查子步数是否够（`h·ω ≤ 0.25`），太硬的弹簧在 16 子步上限下会不稳 |
| 果冻幅度 | `JellyStretch`（0.2）、`JellySquash`（0.15） | 过大（> 0.3）会让透镜看起来像"橡皮泥" |
| 辉光 | `GlowReach`（28）、`GlowGrowth`（3）、`GlowPeak`（0.06） | `GlowWash` 在本实现里**未使用** |
| 拖动门限 | `DragSlopPx`（18） | 调小会让"微动"也被判成拖动 |
| 越界阻力 | `Overdrag`（0.35）、`PullLimit`（0.219）、`PullStretch`（0.5） | 调小 = 更"硬"的边界 |
| 释放后的等待 | `LiftSnap`（0.975）、`LiftRelease`（0.04） | 调大 `LiftRelease` 会让落下更早 |

**调参纪律**：
1. **一次只改一个数**，改完在实机上交互一次（按下、悬停、拖动、换项各来一遍）。
2. 改 `pitch` 相关的东西之后，**必须**检查"项的左缘"与"透镜的位置"是否仍然对齐（把两项的公式手算一遍）。
3. 改条宽/条高之后，**必须**同步改这几处：`DockItem` 样式里的宽高、项内 `RadioButton` 的 `Width`（= `pitch`）、圆角、以及页面下边距 118。

## 24. 项内的布局（这条曾经连续返工三轮）

**规则：项内的 `RadioButton` 必须显式给出 `Width = pitch`，并且内容真正居中。**

**真实故障**：曾经把项的模板"精简"了一下，同时把宽高交给布局自动决定（`Width` 为 `NaN`）。结果是按钮收缩到内容宽度、并且靠左对齐，**项内容整体偏离透镜中心约 10 DIP**。用户连续三轮反馈"图标都是歪的"，最后才发现：

1. 模板里 `ContentPresenter` 没有设 `HorizontalAlignment`，于是它铺满整项、把内容顶到左边；
2. 按钮自身 `Width` 为 `NaN` 时，宽度由内容决定，`HorizontalAlignment="Stretch"` 在 `Canvas` 子项上不生效。

**正确的三个条件（缺一不可）**：

```csharp
var button = new RadioButton
{
    Content = stack,
    Width = pitch,                                     // ① 显式给宽 = pitch
    HorizontalAlignment = HorizontalAlignment.Stretch,  // ②
    VerticalAlignment   = VerticalAlignment.Stretch,
    HorizontalContentAlignment = HorizontalAlignment.Center,
    VerticalContentAlignment   = VerticalAlignment.Center,
    Padding = new Thickness(0),
    BorderThickness = new Thickness(0),
    IsHitTestVisible = false,                          // 命中全交给 HitTestCore
    FocusVisualStyle = null,                           // 不要系统虚线框
};

// 极简模板：ContentPresenter 必须显式居中
var template = new ControlTemplate(typeof(RadioButton));
var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
presenter.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);  // ③
presenter.SetValue(FrameworkElement.VerticalAlignmentProperty,   VerticalAlignment.Center);
template.VisualTree = presenter;
```

**项内的堆叠**：

```
StackPanel（H/V 都 Center）
  ├─ 图标（Viewbox 22×22，内部 24×24 坐标，Fill/Stroke 绑 Foreground）
  └─ 标签 TextBlock（字号 11.5，Margin="0,4,0,0"，居中）
```

**标签始终显示**：选中与未选中**只差颜色与透镜填充**，不隐藏文字，也不显示/隐藏任何"底部小圆点"。加小圆点会让图标与文字整体上移，是另一个"看起来歪"的来源。

**项的状态配色**（写在项模板的 Trigger 里）：

| 状态 | hover 块底色 | 文字/图标 |
|---|---|---|
| 默认 | 透明 | `TextDimBrush` |
| 悬停（未选中） | `#1FFFFFFF`（白 12%） | `TextBrush` |
| 选中 | 透明（由透镜表达） | `AccentBrush` |
| 按住 | `#33FFFFFF`（白 20%） | `AccentBrush` |

**按下时按住不放 = "拿起"**：高亮块更亮 + 图标与文字变蓝 + 整项放大 + 透镜长大并溢出条外。四个效果同时发生才叫"拿起"。

### 24.1 项的导航条样式

```xml
<Style x:Key="DockItem" TargetType="RadioButton">
  <Setter Property="Foreground" Value="{DynamicResource TextDimBrush}" />
  <Setter Property="FontFamily" Value="{StaticResource UiFont}" />
  <Setter Property="Cursor" Value="Hand" />
  <Setter Property="Width" Value="85.2" />          <!-- = pitch；改条宽必须同步改这里 -->
  <Setter Property="Height" Value="68" />
  <Setter Property="FocusVisualStyle" Value="{x:Null}" />
  <Setter Property="RenderTransformOrigin" Value="0.5,0.5" />
  <Setter Property="Template">
    <Setter.Value>
      <ControlTemplate TargetType="RadioButton">
        <Grid x:Name="ItemRoot" Background="Transparent" RenderTransformOrigin="0.5,0.5">
          <Grid.RenderTransform>
            <ScaleTransform ScaleX="1" ScaleY="1" />
          </Grid.RenderTransform>
          <Border x:Name="Hover" Background="Transparent" CornerRadius="26" />
          <StackPanel VerticalAlignment="Center" HorizontalAlignment="Center">
            <ContentPresenter ContentSource="Tag" HorizontalAlignment="Center" VerticalAlignment="Center" />
            <TextBlock x:Name="Cap" Text="{TemplateBinding Content}"
                       FontFamily="{StaticResource UiFont}" FontSize="11.5"
                       HorizontalAlignment="Center" TextAlignment="Center" Margin="0,4,0,0"
                       Foreground="{TemplateBinding Foreground}" />
          </StackPanel>
        </Grid>
        <ControlTemplate.Triggers>
          <MultiTrigger>
            <MultiTrigger.Conditions>
              <Condition Property="IsMouseOver" Value="True" />
              <Condition Property="IsChecked" Value="False" />
            </MultiTrigger.Conditions>
            <Setter TargetName="Hover" Property="Background" Value="#1FFFFFFF" />
            <Setter Property="Foreground" Value="{DynamicResource TextBrush}" />
          </MultiTrigger>
          <Trigger Property="IsChecked" Value="True">
            <Setter Property="Foreground" Value="{DynamicResource AccentBrush}" />
          </Trigger>
          <Trigger Property="IsPressed" Value="True">
            <Setter TargetName="Hover" Property="Background" Value="#33FFFFFF" />
            <Setter Property="Foreground" Value="{DynamicResource AccentBrush}" />
          </Trigger>
        </ControlTemplate.Triggers>
      </ControlTemplate>
    </Setter.Value>
  </Setter>
</Style>
```

**注意**：这个样式是给"单份实例"用的参考。第 17 节的双实例方案里，两份实例都用**极简模板**（只有 `ContentPresenter`），所有视觉由控件负责。

## 25. Dock 的视觉分层

从下到上：

| 序 | 元素 | 说明 |
|---|---|---|
| 1 | 条本体 | `DockBrush`（90% 不透明）、全圆角、`BlurRadius 32` 投影。**不画描边**（非玻璃模式只有填充 + 阴影） |
| 2 | 辉光圆 | 224×224 径向渐变 `Ellipse`，随按下位置与 `glow²` 变化 |
| 3 | 悬停高亮块 | 白 8% × `hoverShow`，位置用吸附后的 `hoverPos` |
| 4 | 选中透镜 | 白 15%，形状由 14.3 的公式给出（含果冻形变与抬起生长） |
| 5 | 各项"透镜外"实例 | 图标 + 标签 |
| 6 | 各项"透镜内"实例 | 被裁到透镜形状、放大、染成强调色 |

**"透镜内"那一层永远在最上**，所以透镜滑动时会**盖住**它经过的那些项——这正是"透镜在项目上滑动"的视觉来源。

**条本体不参与命中**（`IsHitTestVisible = false`），命中全部由控件自己的 `HitTestCore` 决定。

**控件本身的 `Background` 必须是 `Brushes.Transparent`**（不能是 `null`），否则 `Canvas` 接不到命中。

---

# 第四部分 · 落地清单

## 26. 最小可用版本

### 26.1 只要风格，不要悬浮导航条（约 400 行 XAML）

| 文件 | 内容 | 参考行数 |
|---|---|---|
| `App.xaml` | 第 2 节的资源字典 + 第 3 节的控件样式（按钮 / 分段 / 输入 / 勾选 / 下拉 / 列表 / 滑块 / 进度条 / 表格 / 滚动条 / 提示气泡） | ~900 |
| `MainWindow.xaml` | 第 5.2 / 5.5 / 6.2 的骨架：`WindowChrome` + `ShellRoot` + 标题栏 + 内容宿主 + 底部渐隐遮罩 | ~150 |
| `MainWindow.xaml.cs` | `UpdateShellClip()` + 三处调用 + 三个窗口圆点 + 页面切换 | ~250 |
| `Views/*.xaml` | 每个页面：`ScrollViewer(Hidden)` + `StackPanel Margin="28,18,28,118"` + 卡片 | 每页 50–200 |
| `Converters.cs` | `EmptyToCollapsed` / `InverseBool` / 状态色转换器 | ~70 |

**四个转换器**你基本都会用到：

| 转换器 | 作用 |
|---|---|
| `EmptyToCollapsed` | 空字符串 → `Collapsed`，非空 → `Visible`。**用于所有"有内容才占位"的提示行**——否则空提示会占掉一整行高度，卡片下半截留白过多 |
| `InverseBool` | `bool` 取反。用于"禁用态"绑定的 `IsEnabled` |
| `IntEqualsToVisibility` | `int` 与 `ConverterParameter` 相等 → `Visible`。用于多处共用一个页索引的场合 |
| `StatusDotBrush` | 状态文案 → 颜色画刷 |

### 26.2 加上悬浮导航条（再加约 2000 行）

| 文件 | 内容 | 参考行数 |
|---|---|---|
| `Controls/FloatingDock.cs` | 控件本体：布局、命中、鼠标、键盘、渲染循环、`Apply()` | ~830 |
| `Controls/FloatingDockItemVisual.cs` | 一个项的两份实例 + 两个裁剪几何 | ~300 |
| `Controls/FloatingDockItem.cs` | 项的数据（标签 + 图标模板） | ~20 |
| `Core/DockGeometry.cs` | 纯计算：布局、透镜矩形、橡胶带、果冻目标。**零 UI 依赖** | ~356 |
| `Core/DockSprings.cs` | 弹簧描述 + 积分器 + 11 组参数。**零 UI 依赖** | ~496 |
| `Tests/DockTests.cs` | 把上面两个文件的公式钉住 | ~600 |

**强烈建议把几何与弹簧放进一个"零 UI 依赖"的项目/命名空间**（本项目放在 `Core`，它不引用 WPF）。理由：

1. 可以**单测**（本项目的测试文件有 600 行，覆盖三个布局分支、透镜矩形、橡胶带、果冻目标、弹簧的四个语义）；
2. `System.Windows.Rect` 一旦被引进来，就把 WPF 依赖拖进了命令行工具与测试项目；
3. 调参时可以脱离 UI 跑数值验证。

**这就是为什么本项目自己定义了一个 `DockRect`**：

```csharp
public readonly record struct DockRect(double Left, double Top, double Width, double Height)
{
    public double Right  => Left + Width;
    public double Bottom => Top + Height;
    public double CenterX => Left + Width / 2;
    public double CenterY => Top + Height / 2;
    // IntersectsWith / Contains / Inflate(dx,dy) / Shift(dx,dy)
}
```

## 27. 文件骨架与职责

| 层 | 文件 | 职责 | 不许做什么 |
|---|---|---|---|
| 资源 | `App.xaml` | 画刷、字体、文本样式、全部控件样式与动效 | 不许写业务逻辑 |
| 外壳 | `MainWindow.xaml` / `.xaml.cs` | 窗口骨架、标题栏、圆角裁剪、页面切换 | 不许放业务逻辑 |
| 组件 | `Controls/FloatingDock*.cs` | 导航条 | 不许引用业务类型 |
| 纯计算 | `Core/DockGeometry.cs`、`Core/DockSprings.cs` | 几何与物理 | **不许引用任何 UI 命名空间** |
| 页面 | `Views/*.xaml` / `.xaml.cs` | 一个页面 = 一个文件 | 不许跨页面共享可变状态 |
| 转换 | `Converters/Converters.cs` | 值转换 | 转换器里不许有业务判断（除了"文案→颜色"这种纯展示映射） |
| 测试 | `Tests/DockTests.cs` | 钉住几何与弹簧 | — |

## 28. 落地时的九条工程约定

1. **颜色只有一处来源。** 颜色只写在 `Themes/Dark.xaml` 与 `Themes/Light.xaml` 里，任何 `.xaml` 都不写死十六进制颜色，一律 `{DynamicResource ...}`。本指南里那 4 个"两态同值的局部色"（窗口三点、按钮按下遮罩）是**局部语义**，允许写死在对应控件的模板里，但**不许被第二个文件复制**。
2. **画刷要 `Freeze()`。** 在 C# 里创建的 `SolidColorBrush` / `RadialGradientBrush`，如果不再修改，一律 `brush.Freeze()`。冻结后的画刷可以跨线程共享，且 WPF 不必为它维护变更通知——这是最低成本的性能收益。
3. **`SnapsToDevicePixels` / `UseLayoutRounding`**：窗口与卡片上开 `True`（避免 1px 描边糊掉）；**但导航条控件上要开 `False`**——它的位置是连续变化的浮点值，开对齐反而会让动画"跳格"。
4. **`Card` 的圆角与窗口圆角必须保持一致**（都是 20）。它们不一致时，标题栏下方第一张卡片与窗口边缘的弧度会打架。**把这两处的关系写成代码注释**，改一处要改两处。
5. **`ToolTip` 必须自绘模板。** 原因是全局把 `Foreground` 设成了浅色，而 WPF 默认气泡是系统白底——白底浅字，完全看不清。这个坑真实发生过（用户报"窗口按钮的悬停提示看不清"）。
6. **禁用态用 `Opacity`，不要换颜色。** 换颜色需要为每个控件定义一套禁用色，而且容易漏。统一 `Opacity 0.42`（按钮）/ `0.45`（勾选控件、滑块）/ `0.5`（输入框、下拉框）。
7. **改色板必须两侧同时改，并跑一次键集合比对。** 加键 / 删键 / 改名都要 `Dark.xaml` 与 `Light.xaml` 一起动。改完用脚本求两边的键集合差（两边都应为空）——**这一步不能靠眼睛**（禁令 10）。
8. **颜色类引用一律 `DynamicResource`，包括 `Setter` 里每一个颜色属性。** 别只转 `Foreground` / `Background`，`BorderBrush` / `Fill` / `Stroke` / `Effect` / `CaretBrush` / `SelectionBrush` 与模板内 `Trigger` 的 `Setter` 都要转（禁令 9）。
9. **代码创建的控件用 `SetResourceReference` 挂颜色，不要 `TryFindResource`。** 转换器（`IValueConverter`）是唯一例外——它不是 `DependencyObject`，只能在 `Convert` 里查表并 `Freeze()`（见 9.6）。

---

# 第五部分 · 自检清单

Agent 做完之后，逐条核对。**每一条都是可以在实机上验证的**，不是主观感受。

## 29. 窗口外壳

- [ ] 窗口**四个角都圆**了吗？（不只是上面两个——把窗口拖到亮色壁纸上看，底部两角必须是平滑弧线，不能有直角像素或台阶）
- [ ] 最大化之后**四角变直角**了吗？还原之后**又变回圆角**了吗？（连续做三次，不要只看一次）
- [ ] 拖动**窗口边缘**能改大小吗？（四条边、四个角都要试）
- [ ] **拖动标题栏空白处**能移动窗口吗？
- [ ] 三个圆点里，**关闭在最右**、**最小化在最左**吗？
- [ ] 圆点在 **125% / 150% 缩放**下还对齐吗？（缩放到 125% 再看一眼标题文字与圆点是否在同一水平中线）
- [ ] 圆点的 `ToolTip` 是**约 2 秒后**才出现吗？（不是立刻弹出来挡视线）
- [ ] 点标题栏圆点时，**不会有系统的窗口菜单**弹出来吗？

## 30. 布局对齐

- [ ] **卡片的左缘与标题文字的左缘**在同一条竖线上吗？（都是 28）
- [ ] **卡片的右缘与窗口圆点的右缘**在同一条竖线上吗？（都是 28）
- [ ] 把内容滚到**超出一屏**，卡片右缘**没有变窄**吗？（如果变窄了说明 `ScrollViewer` 用了 `Auto`）
- [ ] 每个页面的**最后一张卡片**滚到底时，**没有被导航条挡住**吗？
- [ ] **导航条水平居中**吗？（不是"看起来居中"——量一下左右边距）
- [ ] 导航条里的**图标与标签**在项内**真正居中**吗？（不是"偏一点点"——把透镜停在这一项上，看图标中心与透镜中心是否重合）
- [ ] **首尾两项的透镜**没有超出条的圆角吗？（应该正好贴住两端）

## 31. 动效

- [ ] 按下按钮时**立刻**有反馈吗？（不是 100ms 之后才有）
- [ ] 松开后按钮是**弹**回来的吗？（有一点点过冲，不是匀速回弹）
- [ ] **按住按钮、把鼠标拖到按钮外面再松开**，按钮会复位吗？（不会的话说明漏了 `LostMouseCapture` 兜底）
- [ ] 悬停导航条的项时，高亮块是**跟着光标连续移动**的吗？（不是"跳到这一项"然后卡住）
- [ ] 快速在导航条上横向来回移动，高亮块**跟着手**吗？（抽一抽的话说明用了 `DoubleAnimation` 而不是弹簧）
- [ ] 按下导航条的一项不放：整条**放大了**、透镜**长大并溢出条外**了吗？图标变蓝了吗？
- [ ] **跨项**点击时，透镜是**滑过去**的（不是瞬移）吗？滑到位之后才"落下"吗？
- [ ] 快速拖动透镜再松手，透镜会**先拉长、再压扁、然后弹回**吗？（果冻）
- [ ] 切页时是**新页滑入 + 旧页滑出**（不是淡入淡出）吗？
- [ ] 切到第三页再切回第一页，页面**没有残留的偏移**吗？（有残留说明 `Completed` 里没复位）

## 32. 性能与稳定性

- [ ] **什么都不做**盯着任务管理器：CPU 占用**接近 0**（不是几个百分点）吗？
- [ ] 在窗口里把鼠标**静止停在导航条上**几秒，CPU 降下来了吗？（悬停视差的容差太大时会永远判不到静止）
- [ ] 反复**切页 20 次**，CPU 与内存**不持续增长**吗？
- [ ] 把窗口**最小化再还原**，界面正常吗？（弹簧不会因为 `dt` 过大而"跳"或发散）
- [ ] 把窗口**拉到很大**（如 2560 宽）再缩回来，导航条还是居中的吗？
- [ ] **待机 10 分钟**后回来，CPU 仍然是接近 0 吗？
- [ ] 快速甩动/连续点击导航条 **30 次**，数值没有发散吗？（表现为图标飞出屏幕或尺寸爆炸）

## 33. 交互正确性

- [ ] 指针**略高于导航条**（在图标放大的区域）时，仍然能点中吗？（中线吸附）
- [ ] 条**两端的圆角之外**点一下，行为符合预期吗？（不应该"看得见点不到"）
- [ ] 拖动越过一点距离后松手，**选中项换了**吗？（这是既定行为：越过门限后松手仍然提交）
- [ ] 用 **`←` / `→` / `Home` / `End`** 能在导航条项之间移动吗？
- [ ] **Tab** 能在各页面控件之间正常走吗？焦点**看得见**吗？
- [ ] 导航条**不会**出现系统那圈虚线焦点框吗？
- [ ] 所有输入框的**焦点态描边变蓝**了吗？
- [ ] 下拉框的**弹出面板是深色**的吗？（不是系统白底）

## 34. 无障碍

- [ ] 用读屏工具走一遍导航条，**每一项只被读一次**吗？（读两次说明透镜内那份没排除）
- [ ] `Tab` 在导航条上**只停一次**吗？（停两次同理）
- [ ] 每个可点元素的 `AutomationProperties.Name` 都有意义吗？（不是"button"或空）
- [ ] 只有**键盘**操作时，焦点环**清楚可见**吗？

## 35. 内容与文案

- [ ] 每一处"空状态"都不会留下一整行空白吗？（用 `EmptyToCollapsed` 而不是常驻可见）
- [ ] 长路径/长名称**没有横向溢出**吗？（有省略号或换行）
- [ ] **需要复制的东西**（路径、ID、句柄）都能选中复制吗？（用只读 `TextBox` 而不是 `TextBlock`）
- [ ] 破坏性按钮旁边**写清了后果**吗？
- [ ] **一屏只有一个主要按钮**吗？
- [ ] 没有任何**点了没反应的假开关**吗？（不可用就禁用 + 说明原因）
- [ ] 没有任何**"偷偷改系统状态"的开关**吗？（见 37.5）

## 36. 主题（双态）

这一节**全部要在实机上切着主题验**，不能只读代码。

### 36.1 颜色引用

- [ ] 两套色板字典的**键集合完全相同**吗？（用脚本求差，两边都应为空；不能靠眼睛）
- [ ] 颜色类的 `StaticResource` 残留是 **0** 处吗？（搜 `{StaticResource` 后逐个看：剩下的应该全是字体 / 样式 / 转换器 / `{x:Type ...}` 这类）
- [ ] `Setter` 里的**每一个**颜色属性都转了吗？（`Foreground` / `Background` / `BorderBrush` / `Fill` / `Stroke` / `Effect` / `CaretBrush` / `SelectionBrush`，以及模板内 `Trigger` 的 `Setter`）
- [ ] 代码里 `new` 出来的画刷、`TryFindResource` 取出来的画刷，都换成 `SetResourceReference` 了吗？
- [ ] `Application.Resources.MergedDictionaries` 里**只有一份**色板字典吗？（不是"旧的没删、新的又加进去"）

### 36.2 切换行为

- [ ] **切主题时窗口真的变色了吗？**（必须实测，不能只看代码——这是禁令 9 的验收点）
- [ ] 逐屏看过吗？按钮文字、图标、Dock 条体与图标、表格行、滚动条、下拉弹出面板、提示气泡、警告横幅、状态圆点——**每一个都变了吗**？（"部分跟随"是这类问题最常见的形态）
- [ ] 切换时**有没有闪白 / 闪黑一下**？（有的话说明用了"先 `Remove` 再 `Insert`"，而不是就位替换）
- [ ] 在同一档位上重复触发一次主题变更（例如反复拨系统开关），界面**没有多余重建**吗？（`Apply()` 应当是幂等的）
- [ ] 反复深 ↔ 浅切 **10 次**，界面正常、无残留吗？

### 36.3 三档与持久化

- [ ] 设置里的三档**互斥**吗？（不会出现两个同时选中；连续快速点也不会）
- [ ] 「跟随系统」下，**去系统设置里改浅色 / 深色开关**，界面立刻跟着变吗？（是"立刻"，不是"重启后"）
- [ ] 「固定深色」/「固定浅色」下，**改系统开关**，界面**不跟着变**吗？
- [ ] 三档各选一次后**重启程序**，档位保持吗？
- [ ] **旧配置文件（没有 `themeMode` 字段）**能正常启动吗？启动后落在「跟随系统」吗？
- [ ] 把配置文件里的值**手改成小写**（`light`），仍然被正确识别吗？（不是静默退回"跟随系统"）
- [ ] 把配置文件里的值改成**乱码**，程序仍能启动、落在「跟随系统」吗？
- [ ] 配置**写不进去**时（文件被占用 / 无权限），界面**如实告诉用户**了吗？（不能"看起来选中了、实际没保存"）

### 36.4 可读性

- [ ] 浅色下**没有白底白字 / 浅底浅字**吗？（重点看：主要按钮文字、危险按钮文字、胶囊开关文案、分段选中段文字、下拉选中项）
- [ ] 浅色下**输入框与卡片**都是纯白时，还看得出"这是输入框"吗？（靠描边 `#8E8E98`）
- [ ] 浅色下**悬停 / 按下反馈看得见**吗？（浅底上加白等于不可见，必须是压暗）
- [ ] 浅色下 Dock 的**辉光 / 透镜 / 悬停高亮**还在吗？（原先是代码 `new` 的纯白，浅色下会整个失效）
- [ ] 浅色下**警告横幅**是"浅黄底 + 暖黄描边"，而不是调亮的深棕吗？
- [ ] 浅色下**阴影**明显比深色轻吗？（照搬深色强度会显得脏）
- [ ] 两态下**焦点环都清楚可见**吗？（键盘走一遍）

## 37. 用户体验铁律

这五条是从二十多轮实机返工里总结出来的，比任何视觉规范都重要。

### 37.1 用户看到的"歪"，几乎都是内容没在容器里真正居中

**排查顺序**（不要先怀疑渲染）：
1. 容器的**宽度算对了吗**？（`NaN` 宽度 + `Stretch` 在 `Canvas` 子项上不生效）
2. 内边距**左右对称**吗？（`Margin="80,0,80,0"` 而不是 `Margin="80,0,0,0"`）
3. 有没有**滚动条/其他元素挤占宽度**？
4. 模板里的 `ContentPresenter` 有没有显式居中？

### 37.2 用户给的截图常常是旧版本

**先截当前实机再改。** 曾经有一轮反馈的截图是两版之前的界面，按截图改完才发现改错了地方。动手前用当前构建重新截图。

### 37.3 任何开关都不许"偷偷改系统状态"

**真实事故**：曾经做过一个"把托盘图标钉在任务栏可见区"的功能，实现方式是写注册表 `IsPromoted=1`。用户手动隐藏它还会**自己弹回来**。最后整块删除。

**规则**：
- 任何会改变系统设置的功能，**默认值一律取"不打扰用户"的那一侧**；
- 界面上必须**写清它会改什么**；
- 必须提供**一键恢复**；
- **绝不允许**"用户改回去了，程序又改回来"。

### 37.4 涉及注册表 / 计划任务 / 自启动的验收，必须核对现场

**真实事故**：一次 UI 验收测试，顺手把"开机自动启动"勾上了，没人注意到，直到下次重启。

**规则**：验收清单里凡是碰到系统状态的项，**验完必须回到默认值并确认**。

### 37.5 默认值永远站在"不打扰用户"那一侧

自启动默认关、遥测默认关、自动优化默认关、任何写系统状态的开关默认关。用户主动打开才算数。

---

# 指南适用范围与已知缺口

## 38. 这份指南能覆盖什么

拿一个**完全不同的程序**（比如音乐播放器：底部导航条 = 曲库 / 正在播放 / 歌单 / 设置），**只看这份指南、不看原程序源码**，Agent 能够：

| 能力 | 覆盖度 | 依据 |
|---|---|---|
| 搭出同风格的静态界面（配色、卡片、按钮、输入、表格） | **完整** | 第 2 节给了可直接抄的资源字典，第 3 节给了全部控件的完整模板 |
| 搭出同风格的无边框圆角窗口 | **完整** | 第 5 节给了 XAML 骨架 + 代码 + 三个必须的调用点 |
| 复刻按钮/开关的按下与回弹手感 | **完整** | 第 4.2 节给了每个属性的目标值、时长、缓动类型 |
| 复刻页面切换动效 | **完整** | 第 4.2 节给了位移比例、三个时长与复位清单 |
| 实现一个"会跟手、有物理感"的弹簧动效 | **完整** | 第 4.3 节给了积分公式、子步判据、静止判定、参数换算 |
| 实现整套悬浮导航条 | **基本完整** | 第三部分给了几何公式、形状公式、11 组弹簧参数、两份实例的裁剪几何、完整状态机、命中吸附、调参表 |
| 避开主要的性能陷阱 | **完整** | 第 7 节十一条禁令 + 第 22 节停渲染 + 第 17.4 节几何缓存 |
| 做出**深色 + 浅色双主题**并跟随系统 | **完整** | 第 2.1 节给了两套字典骨架与 59 键对照表，第 9 节给了三档模式、决策规则、注册表键、运行时替换、代码自绘画刷与浅色取色立场的完整做法 |

## 39. 已知缺口（Agent 需要自己补的部分）

**如实列出，不要当成已经解决：**

1. **图标库没有给。** 指南只说"用 `Path` 画矢量图标、颜色绑 `Foreground`"，但没有给任何一套图标。**Agent 需要自己设计或挑选图标**，并保证每个图标是一个 24×24 坐标系的 `Path`/`Rectangle`/`Ellipse` 组合，且颜色**全部**绑到宿主控件的 `Foreground`。这是缺口里最大的一块。

2. **图标是彩色的场合，透镜内染色方案不成立。** 第 17.5 节的方案依赖"图标是单色矢量"。彩色位图图标需要改用 `OpacityMask`，或接受降级。指南没有给彩色图标的做法。

3. **"液体玻璃"这一层没有做。** 参考实现里有一整套玻璃折射/模糊/着色的 shader（`liquid_glass.frag`），本项目**明确省掉了**，用半透明填充 + 阴影近似。如果要那种效果，需要 `ShaderEffect` + HLSL，成本很大。`GlowWash`（0.7）的精确着色语义也**无法核实**。

4. **字体是 Windows 优先的。** 字体栈以 `Segoe UI Variable Display` 开头，跨平台时需要替换（macOS 用 `SF Pro Text`，Linux 用 `Inter` 或 `Noto Sans`）。字号阶梯与间距体系可以保留，但**行高需要重新标定**（不同字体的默认行高差异明显）。

5. **行高（leading）没有给出精确值。** 参考实现里有一个 `leading: 14.5` 的参数，但它的**精确语义无法核实**（是行高还是字距不确定）。本项目没用到它，靠 `Margin` 控制垂直节奏。

6. **没有覆盖"响应式"**（窗口很窄时的降级布局）。本项目的做法是设一个最小窗口尺寸（`MinWidth 980`）就不管了。如果目标程序需要适配窄窗口或移动端，需要自行设计断点。

7. ~~**没有覆盖"多主题/亮色"**~~ —— **本条已解决**：双主题（深色 / 浅色 / 跟随系统）的完整规格见 **第 9 节**，两套色板各 59 键，浅色层次规则见 9.8。

8. **动效的可访问性没有覆盖。** 没有处理"系统设置了减少动态效果"（`SystemParameters.ClientAreaAnimation` / `MenuAnimation`）。**这是应该补的**：检测到用户关闭动画时，应该把弹簧的时长缩短到接近瞬时，或直接 `JumpTo` 目标值。

9. **`ShutdownMode` / 多窗口 / 多显示器 DPI 切换**没有覆盖。第 5.5 节的初始尺寸公式只在启动时算一次；把窗口从 100% 缩放的显示器拖到 150% 的显示器上时，圆角裁剪与导航条几何**需要重新计算**（本项目的 `UpdateShellClip` 挂在 `SizeChanged` 上，能覆盖大部分情况，但 `DpiChanged` 是一个独立的、指南里没有处理的事件）。

10. **测试只覆盖纯计算层。** `DockTests` 钉住的是几何公式与弹簧语义，**视觉与交互没有自动化测试**。所有视觉结论都来自实机肉眼验收。

11. **"主题变更事件"目前是零订阅的，而且只在一条路径上触发。** 代码里有一个 `ThemeChanged` 事件（`ThemeService.cs:61` 声明、`:206` 在系统主题变化时触发）。但本项目**全项目没有任何订阅者**，并且**用户在设置页手动换档**那条路径（`SettingsViewModel.ApplyThemeMode`）是直接调 `Apply()` 的，**不触发这个事件**。

    **这是既有隐患，未修。** 之所以现在没出问题，是因为本项目所有需要跟随主题的地方都走了 `DynamicResource` / `SetResourceReference`（9.6），**不依赖这个事件**。

    **给 Agent 的提醒**：如果你打算用"订阅主题变更事件 + 手工重建画刷"这条路来跟随主题，请注意它会在**用户手动换档**这条最常见的路径上静默失效——因为那条路径不触发事件。**要么补齐触发点（让"档位变了"也走事件），要么干脆不依赖事件**（推荐后者：用 9.6 的动态引用）。两条路选一条，不要留一个"看起来能用、其实只在一半路径上生效"的事件。

12. **深色态下，实心底色按钮上的文字对比度是 3.20，未达 WCAG AA 的 4.5。** 底色是深色强调色 `#4C8DFF`，白字压在其上只有 **3.20**。根因是**这个蓝本身偏亮**：要让深色也达标就必须改 `#4C8DFF` 这个值，而那会改变用户已经接受的深色观感，属于"要用户对着屏幕一起调"的范畴，故**有意未改**。

    **浅色侧已修到达标**：浅色强调色改用压暗后的 `#1B5FD9`，白字压其上 **5.70**（≥ 4.5 ✓）。这也是 9.7 里"浅色强调色必须压暗"那一条的由来。

    **给 Agent 的提醒**：如果目标程序从零开始，**直接把深色强调色也选成一个相对亮度 ≤ 0.1833 的蓝**（这个阈值让"它在白底上"和"白字在它上面"能同时 ≥ 4.5）。本指南保留 `#4C8DFF` 是为了与既有程序一致，**不是因为它达标**。

13. **浅色下"滚动内容被窗口底边硬切"的观感比深色更明显。** 底部渐隐遮罩已经改成主题资源 `ScrimBrush`（深色四段 `#000A0B0D → #FF07080A`，浅色四段 `#00EFEFF3 → #FFEFEFF3`），两态都生效。但**浅色下内容的深色文字在浅色遮罩上淡出，视觉上比深色下更容易看出"下面还有内容被切了"**。这是取色本身的结果，不是没做遮罩。

    **给 Agent 的提醒**：若目标程序在浅色下这条观感很明显，可选的改法是**加高遮罩**（当前 138）或**让最末段色标提前达到完全不透明**。本指南没有给浅色专属的遮罩高度值——这是**未验证**的部分。

## 40. 一句结论

**这份指南足够让一个 Agent 做出"同一套风格与手感"的界面**——配色（**深色与浅色两态、各 59 键**）、圆角、层次、动效曲线、无边框窗口、悬浮导航条的物理行为都有精确到数字的规格；**双主题的机制**（拆字典、`DynamicResource` 硬规则、三档模式、决策规则、注册表判定、运行时就位替换、代码自绘画刷）也有可直接照做的写法和踩坑说明。

**三条最容易漏的**，单独再强调一次：

1. **颜色引用必须是 `DynamicResource`。** 用 `StaticResource` 不会报错，只会让切主题**完全无效**（禁令 9）。这一条是本指南里**唯一"代码全对、界面全错"**的坑。
2. **两套字典的键必须一一对应。** 少一个键不会报错，只会让那一处**静默变形**，而且**只在一套主题下**（禁令 10）。
3. **验收必须真的切主题看。** 只读代码验不出来——前两条的症状都是"不报错"。

**但"同风格"不等于"同成品"**：图标（缺口 1）、彩色内容的处理（缺口 2）、字体的跨平台标定（缺口 4、5）、以及所有"哪种信息该放在哪张卡片里"的**信息架构决策**，都需要新项目的 Agent 自己判断。这份指南能保证"看起来是一家人"，不能保证"长得一模一样"。

