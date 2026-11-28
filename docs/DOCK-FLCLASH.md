# 悬浮 Dock 的 FlClash 复刻对照表（v1.2.13 起，v1.2.14 补充渲染说明）

本文记录 `MainWindow.xaml` / `MainWindow.xaml.cs` / `App.xaml` 里那套 Dock 交互的**每一个数字是从哪来的**，方便以后调参时知道改哪个常量、会有什么代价。

## 1. 参考对象与出处

| 项 | 内容 |
|---|---|
| 设计来源 | [FlClash](https://github.com/chen08209/FlClash)（Flutter 写的代理客户端）的悬浮导航栏 |
| **真正实现在哪** | FlClash 自己的 `lib/views/navigation.dart` 只是个接口，UI 在作者自研的 UI 包 **`prism_ui`**：`lib/navigation_dock.dart`（约 2150 行） |
| 仓库关系 | `plugins/prism_ui` 是 git submodule → `git@github.com:chen08209/prism_ui.git`，FlClash 锁定 commit `6c47901cc80b5325bdb9650579ca2e000a60b39e` |
| 我们复刻了 | 尺寸体系、布局算法、四条弹簧参数、透镜溢出行为、悬停磁性、按压缩放、页面滑动切换 |
| 我们**没有**复刻 | 「液体玻璃」那一层（`_GlassLens` / `_LensContent` / `_LensTint` 三个类）——按你的要求省掉 |

### 关于许可证

FlClash / prism_ui 的许可与其代码的再分发条件以它们仓库里的 `LICENSE` 为准。本项目**没有复制任何 Dart 源码行**：这里抄的是**几何尺寸与弹簧常数**（事实性参数）以及**交互行为**（按下放大、悬停吸附、换项滑动），C# 侧是独立实现。若将来要把本程序对外分发，建议先核对上游许可再做一次确认。

## 2. 尺寸换算（我们：434 × 68 × 5 项）

FlClash 用的是「每项等宽 + 两端让出 padding」的布局（`_dockLayout`）：

```
overhang = (span - barPadding*2) / count < minPitch ? crowdedOverhang : barPadding
pitch    = (span - overhang*2) / count
lensW    = pitch + overhang*2
inset    = overhang
```

代入 `span = 434`、`barPadding = 4`、`count = 5`：

| 量 | 值 | 说明 |
|---|---|---|
| `pitch` | **85.2** | 每项占位宽度 = `DockPitch` |
| `lensWidth` | **93.2** | 透镜比项宽出两侧各 4（= `DockLensWidth`） |
| 项左边缘 | 4 / 89.2 / 174.4 / 259.6 / 344.8 | `Canvas.Left`，= `4 + 85.2*i` |
| 透镜 X | 0 / 85.2 / 170.4 / 255.6 / 340.8 | `= i * DockPitch`，首尾正好贴住两端 |
| 按下整条放大 | `1 + min(434/8, 16)/434` = **1.0369** | `_pressGrowth = 1/8`、上限 16 |
| 单项拿起放大 | `1 + 0.125` = **1.125** | `growthOf(85.2, 16) = min(85.2/8,16)/85.2` |

Dock 高度 68（你确认过「现在的高度挺合适的」，所以没照抄它的 62）。圆角取 **34 = 68/2**，对应它的 `AppShape.full`（全圆）。**Dock 外层不画描边**：FlClash 的非玻璃模式只有填充 + 阴影。

## 3. 四条弹簧（C# 侧 `Spring.cs`）

半隐式欧拉积分：`a = -ω²·x - 2ζω·v`，`dt` 钳在 1/30 秒。每条弹簧的参数来自 Flutter 的 `(mass, stiffness, ratio)` 或 `duration + bounce`：

| 用途 | 参数 | 换算 |
|---|---|---|
| 透镜换项滑动 | Flutter `400ms, bounce 0.15` | `Spring(?, ω=22, ζ=0.6)` |
| 按下抬起/落下 | `(mass 1, stiffness 311, ratio 0.593)` | `ω = √311 ≈ 17.6`、`ζ = 0.593` |
| 悬停放大 | `250ms` 档 | `Spring(?, ω=28, ζ=0.85)` |
| 光标位置跟随 | `120ms` 档 | `Spring(?, ω=18, ζ=0.7)` |
| 果冻伸缩 | `(1, 100, 0.4)` | `ω = 10`、`ζ = 0.4` |
| 单项缩放 | settle 档 | `ω = 14`、`ζ = 0.6` |
| 单项磁性偏移 | — | `ω = 20`、`ζ = 0.55` |

`SpringDriver` 挂在 `CompositionTarget.Rendering` 上，**每帧只推 `TranslateTransform` / `ScaleTransform`，绝不改布局属性**——这是 v1.2.7 那版「平滑滚动」翻车的教训（每帧 `ScrollToVerticalOffset` 会触发重排，毛玻璃 + `DropShadowEffect` 下必掉帧）。

## 4. 四个交互的算法

### 4.1 透镜滑动 + 果冻（`_lensRect` / `_wobble`）

```
growth   = 8 * 2 * lift          // lift: 0 = 平放, 1 = 被拿起
lensW    = (93.2 + growth) * (1 + stretch)
lensH    = (68   + growth) * (1 - stretch * 1.4)
stretch  = 0.2 * saturate(|透镜速度| / 3)     // 越快越横向拉长、纵向压扁
```

`saturate(v) = 1 - 2/(e^{2v} + 1)`（压在 0..1）。停下时 `stretch → 0`，透镜弹回原形。

**关键：`lift = 1` 时透镜四边各长出 8，会溢出 Dock 边界。** 所以 Dock 外层**不能有 `Clip`**——第一版我加了 `Border.Clip`，透镜被框死在里面，就是你看到「不够灵动、像被框住」的直接原因。

### 4.2 悬停：轻微放大 + 磁性吸附

- 光标连续位置（项单位）：`position = (x - 8) / 85.2 - 0.5`，钳在 `-0.5 .. 4.5`
- 命中哪一项：`|position - i| <= 0.5`
- 放大：该项 `lift → 0.4`（FlClash 的 `_hoverSwell`），视觉上放大 5%
- 磁性：`dx = (position - i) * 0.1 * 85.2`，最多 ±4.3 px，项内容朝光标偏
- 透镜也跟着偏：`lean = (position - 选中项) * 0.2`，且只在光标就落在选中项上时才生效

### 4.3 按下 = 拿起（`_lift` / `_dropLift`）

- 按下：`lift → 1` → 该项放大 12.5%（68 → 76.5，上下各溢出 4.25）、高亮块提亮到 `#33FFFFFF`、图标与文字变主题蓝
- 整条 Dock 同时膨胀 3.69%
- 松开**不立刻落下**：等透镜滑到位（`_dropPending && _lensShift.IsResting`）才 `lift → 0`，否则「拿起来→放回」会断成两截

### 4.4 选项卡滑动（`SlidePage`）

```
travel = 内容区宽度 * 0.16
新页: X 从 ±travel → 0（280ms CubicEase.EaseOut），Opacity 0.15 → 1（200ms）
旧页: X 从 0 → ∓travel*0.5（240ms），Opacity 1 → 0（200ms），完成后 Collapsed
```

第一版做成了「淡入淡出」，因为页面 `Visibility` 还是靠 `IndexVisible` 转换器绑 `PageIndex` 切——两个页面永远不同时可见，自然只能渐变。现在 5 个视图的 `Visibility` 全交给代码管理，才有「旧页滑出 + 新页滑入」的叠影。

## 5. 图标

「主控制」用的是 FlClash 的 **dashboard（控制台）** 图标：24×24 坐标系里四个圆角方块，左上高、右上矮、左下矮、右下高，圆角 2。原实现是 `AppGlyphs.dashboard`（`lib/ui/icons/app_glyphs.dart`），这里用 4 个 `Rectangle RadiusX/Y=2` 在本项目里重画，`Fill` 绑 `RadioButton.Foreground`，所以选中/按下时会跟着变蓝。

## 6. 调参速查

| 想改什么 | 改哪里 |
|---|---|
| Dock 宽/高 | `MainWindow.xaml` 的 `Dock` 宽高 + `DockWidthDip` / `DockHeight` + `App.xaml` 的 `DockItem` 宽高，**并重算 `DockPitch`/`DockLensWidth`** |
| 透镜放大多少 | `MainWindow.xaml.cs` 的 `DockLensGrowth`（默认 8） |
| 悬停放大多少 | `DockHoverSwell`（0.4）、`DockItemGrow`（0.125） |
| 磁性强弱 | `DockMagnet`（0.1）、`DockLean`（0.2） |
| 弹簧软硬 | 构造函数里那 7 个 `new Spring(...)` 的 `omega` / `zeta` |
| 页面滑动幅度 | `PageSlideRatio`（0.16） |
| 拿起时高亮多亮 | `App.xaml` 里 `DockItem` 模板 `Trigger IsPressed` 的 `#33FFFFFF` |
## 7. v1.2.14 对 Dock 渲染的两个影响

这两点不是 FlClash 的参数，而是我们在 WPF 上把它跑起来必须付的代价，记在这里免得以后自己踩。

### 7.1 窗口改分层后，Dock 走软件渲染

v1.2.14 为消除窗口圆角锯齿，把窗口改成 `AllowsTransparency="True"` 的分层窗口。WPF 在分层窗口下**整套合成退回软件渲染**，Dock 的每帧 `TranslateTransform` / `ScaleTransform` 更新也因此从 GPU 侧移到 CPU 侧。这就是为什么 7.2 的停渲染必须做——不是优化，是补上分层窗口的账。

### 7.2 弹簧全部静止时必须停掉渲染循环

`SpringDriver` 用 `CompositionTarget.Rendering` 驱动，这个事件只要挂上就每帧触发。FlClash 里对应的 `Ticker` 由 Flutter 自己按需管理，我们得手动管：

```csharp
// OnDockFrame 末尾
var idle = _lensShift.IsResting && _dockPress.IsResting && _lensLift.IsResting
        && _hoverAt.IsResting && _lensJelly.IsResting;
for (var i = 0; i < DockCount; i++)
    idle &= _itemLift[i].IsResting && _itemParallax[i].IsResting;
if (idle) _dockClock.Stop();          // 任何交互入口都会重新 Start()
```

配合把 `_itemParallax` 的 `restEpsilon` 从默认 `0.05` 项收到 `0.005` 项：磁性偏移的最大值本身才 `0.1 × 43 = 4.3 px`，用 `0.05 项（= 4.3 px）` 作静止阈值会让吸附停在半路且永远判不到静止。

实测：空闲 CPU **7.49% → 0.10%**（单核），工作集 201 MB，交互手感无变化。

### 7.3 调 Dock 时别忘了这两条

- 新增任何**持续运行**的动画/计时器，都要把它的 `IsResting` 并进上面的 `idle` 判断，否则空闲 CPU 会悄悄涨回去。
- 如果哪天为了文字清晰度去掉 `AllowsTransparency`（换回 `SetWindowRgn` 圆角），7.1 的软件渲染成本会消失，但 `Stop()` 逻辑留着无害——静止就不该重绘。