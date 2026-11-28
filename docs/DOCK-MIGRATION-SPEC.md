# 悬浮 Dock 行为规格（从 prism_ui / FlClash 提取）

> 本文用于把 FlClash（Flutter）的 `FloatingNavigationBar` **按行为等价**迁移到 C# / WPF。
> 本文只描述**行为**：几何公式、物理常数、状态机语义、交互规则、绘制语义。
> 不包含 Dart 源码摘抄（无超过 3 行的连续代码块），也不包含 C# 实现代码。

---

## 0. 来源、许可与可核实性

### 0.1 来源文件（本机只读副本）

| 文件 | read 工具计行数 | 说明 |
|---|---|---|
| `<本地副本目录>\flclash-ref\lib\navigation_dock.dart` | 2139 | 主文件：常量、布局、弹簧、状态机、绘制 |
| `<本地副本目录>\flclash-ref\lib\bar_item_presence.dart` | 1091 | `BarItemPresence` / `filledOf`（页面缩放时的"填充"边界） |
| `<本地副本目录>\flclash-ref\lib\goo.dart` | 670 | 相邻胶囊的"融合"轮廓（液体玻璃的 goo 几何） |
| `<本地副本目录>\flclash-ref\lib\press_surface.dart` | 496 | `PressSurface`（与 dock 无直接依赖，仅同库参考） |
| `<本地副本目录>\flclash-ref\lib\press_region.dart` | 213 | `PressRegion`（同上） |
| `<本地副本目录>\flclash-ref\lib\shape.dart` | 190 | `AppCorner` / `AppShape`（圆角来源） |
| `<本地副本目录>\flclash-ref\lib\press_sparkle.dart` | 208 | 按压火花（fragment shader，dock 未使用） |
| `<本地副本目录>\flclash-ref\lib\motion.dart` | 67 | `SpringCurve` / `ArrivingSimulation` 等（dock 未直接使用） |
| `<本地副本目录>\flclash-ref\lib\color.dart` | 355 | 动态配色（HCT 派生） |
| `<本地副本目录>\flclash-ref\lib\metrics.dart` | 32 | 自适应尺寸扩展（dock 未使用） |

行号截至本次提取时点的文件内容；上游若更新，行号需重核。

> 注：PowerShell `Measure-Object -Line` 对这些文件报出更小的行数（如主文件 1964），与 `read` 工具（2139）不一致，疑与行分隔符统计有关。**本文所有行号均以 `read` 工具的计数为准。**

### 0.2 许可约束（硬要求）

`prism_ui` 为 **GPL-3.0**。本文仅提取**事实性信息**（几何公式、常量数值、状态迁移语义、绘制顺序）。常量名与行号用于溯源，未复制上游实现代码。C# 侧必须独立实现，不得逐行翻译上游 Dart 源码。

### 0.3 本机**未能核实**的依赖（重要）

`navigation_dock.dart` 还 import 了以下文件，它们**不在** `<本地副本目录>\flclash-ref\lib\` 内（该目录只有上表 10 个文件 + `pubspec.yaml`），因此相关细节无法核实：

| 未能读取的文件 | 影响本文的哪一部分 |
|---|---|
| `liquid_glass.dart` | `LiquidGlass` / `LiquidGlassStyle`（`pill` / `lens` / `lensContent` / `scale`）/ `LiquidGlassGlow`（`none` 与 `wash` 的默认值）/ `LiquidGlassScope.of` / `qualityOf` / `LiquidGlassQuality` / `LiquidGlassPane` / `LiquidGlassGoo` / `LiquidGlassGroup` 的**具体参数与着色逻辑** |
| `RoundedSuperellipseBorder`（`shape.dart` 只 import 了它，实现不在本机） | `AppShape.full` 的**超椭圆曲线公式**（只知半径参数为 `AppCorner.full = 1000`） |
| `tooltip.dart` | Dock 的 `Tooltip` **默认显示延迟 / 淡入时长** |
| `surface.dart` | `Surface` / `SurfaceLevel.floatingOf` 的**具体颜色分级** |
| `context.dart` | `context.colorScheme` / `context.motionDuration` |
| `typography.dart` | `AppTextStyle.custom(size, leading, weight)` 中 `leading` 的**精确语义** |
| `icons/icons.dart` / `GlyphIcon` | 图标渲染细节 |
| `hct/hct.dart` | HCT 色彩空间实现（`Hct.from(hue, chroma, tone)`） |
| `card_surface.dart` / `common_button.dart` / `focus.dart`（`focusRingSide`） | 焦点环样式 |
| `shaders/liquid_glass.frag`、`shaders/ink_sparkle.frag` | 玻璃与火花的着色器本体 |

**因此**：本文给出所有**调用点传入的数值**（例如 `_glowReach = 28`、`wash = 0.7`），但凡是"上游库内部怎么用这些数值"的部分，一律标注为**未核实**。

---

## 1. 布局几何

### 1.1 常量总表

位置：`navigation_dock.dart` L24–L62。

| 名称 | 默认值 | 作用 | 源码行号 |
|---|---|---|---|
| `_barHeight` | `62` | 悬浮条本体高度（逻辑像素，不含系统字体缩放补偿） | L24 |
| `_barPadding` | `4` | 条内边距；同时决定"静止透镜比项宽出多少"（左右各 4） | L25 |
| `_edgeMargin` | `21` | 左右外边距；也是底部边距的下限 | L26 |
| `_shadowRoom` | `8` | 条上方为阴影预留的空白 | L27 |
| `_hitSlop` | `8` | 命中测试可超出条边界的像素数 | L28 |
| `_maxItemExtent` | `86` | 项数 < 5 时每项的最大宽度，用于限制整条最大宽度 | L29 |
| `_minLensWidth` | `84` | 透镜最小宽度；窄屏时透镜固定为此值 | L30 |
| `_fullWidthCount` | `5` | 项数 ≥ 此值时整条占满可用宽度 | L31 |
| `_iconSize` | `28` | 图标边长 | L32 |
| `_labelGap` | `2` | 图标与标签之间的间隙 | L33 |
| `_labelInset` | `2` | 项内左右内边距；同时是标签可用宽度的扣减量与裁剪扩张量 | L34 |
| `_labelSize` | `10` | 标签字号 | L35 |
| `_labelLeading` | `14.5` | 标签行高（见 1.5，语义未完全核实） | L36 |
| `_minLabelSize` | `9` | 标签缩放下限字号（→ 最小缩放系数 `9/10 = 0.9`） | L37 |
| `_pressGrowth` | `1/8 = 0.125` | 按压缩放系数（乘以 2 后作为增长率上限） | L38 |
| `_maxPressGrowth` | `16` | 按压缩放的**绝对像素**上限（`growthOf` 用 `maxGrowth/side`） | L39 |
| `_lensGrowth` | `8` | 透镜抬起时**单边**增长量（总增长 = `8*2*lift`） | L40 |
| `_lensMagnify` | `0.16` | 透镜内内容的放大系数（`1 + 0.16*lift`） | L41 |
| `_liftSnap` | `0.975` | 抬起度阈值：低于此值不再"保持抬起" | L42 |
| `_liftRelease` | `0.04` | 透镜到位判据（项单位） | L43 |
| `_hoverMagnet` | `0.2` | 悬停磁性强度（项单位偏移系数） | L44 |
| `_hoverParallax` | `0.5` | 视差系数（与 `_hoverMagnet` 相乘） | L45 |
| `_hoverAlpha` | `0.08` | 悬停高亮底色的最大不透明度 | L46 |
| `_hoverSwell` | `0.4` | 悬停时整条条的放大目标（0..1 的 `_swell` 值） | L47 |
| `_jellySpeed` | `3` | 果冻：速度归一化分母 | L48 |
| `_jellyStretch` | `0.2` | 果冻：正向拉伸幅度上限 | L49 |
| `_jellyBrake` | `25` | 果冻：减速归一化分母 | L50 |
| `_jellySquash` | `0.15` | 果冻：负向压缩幅度上限 | L51 |
| `_jellyAspect` | `1.4` | 果冻：高度受 stretch 影响的倍数 | L52 |
| `_jellyRest` | `3e-3` | `_jelly` 弹簧的静止容差（`_Spring(..., rest:)`） | L54 |
| `_glowReach` | `28` | 辉光基础半径 | L55 |
| `_glowGrowth` | `3` | 辉光扩散倍数（`reach *= 1 + 3*spread`） | L56 |
| `_glowPeak` | `0.06` | 辉光峰值强度（实际 `strength = 0.06*glow²`） | L57 |
| `_glowWash` | `0.7` | 辉光"洗过"整条的比例（语义未核实） | L58 |
| `_overdrag` | `0.35` | 拖动越界的橡胶带位移上限（**项单位**） | L59 |
| `_pullLimit` | `7/32 = 0.21875` | 橡胶带位移上限系数（相对最短边；像素） | L60 |
| `_pullStretch` | `0.5` | 拖动越界时整条的横向拉伸系数 | L61 |
| `_flingProjection` | `100 ms` | 甩动预测的时间窗 | L62 |

### 1.2 外层容器（`NavigationDock`，L311–L383）

高度与边距：

- `heightOf(context) = _barHeight + textScaler.scale(_labelSize) - _labelSize`（L323–327）
  → 系统字体放大时条会**变高**，放大量等于标签字号的增量。
- `_bottomMarginOf(context) = max(_edgeMargin, MediaQuery.padding.bottom)`（L329–330）
  → 底部安全区（如 iOS home indicator）与 `21` 取大者。
- `insetOf(context) = heightOf(context) + _bottomMarginOf(context)`（L333–334）
  → 内容滚动时底部需留出的空白。

外层 Padding（L339–345）：`fromLTRB(_edgeMargin=21, _shadowRoom=8, _edgeMargin=21, bottomMargin)`。

宽度约束（L353–361）：`Flexible` + `ConstrainedBox`，最大宽度为
`destinations.length >= _fullWidthCount(5) ? 无穷 : length * _maxItemExtent(86) + _barPadding*4(16)`。
即：**5 项及以上占满整个可用宽度；4 项时最大 4*86+16 = 360**；更少时按此公式线性缩小。

最外层尺寸（L377–381）：`SizedBox(width: 无穷, height: _shadowRoom + height + bottomMargin)`，内部 `RepaintBoundary` + `LayoutBuilder`。

命中扩展（`_HitSlop`，L386–L418）：两层 `_HitSlop`（外层一个、`Flexible` 内一个）。

- `hitTest`：若 `size.contains(position)` → 正常；否则若超出 `(0,0,w,h).inflate(_hitSlop=8)` 之外 → **false**；否则把 position 映射到"脊"上再做 `hitTestChildren`，并把自身加入命中结果。
- `_onSpine(position)`（L411–417）：`radius = size.shortestSide / 2`；返回 `Offset(position.dx.clamp(radius, size.width - radius), size.height / 2)`。
  → 语义：**胶囊两端的圆端不参与超边界命中，只有直身段参与**；并且纵坐标被强制到条的垂直中线。

### 1.3 `_dockLayout(span, count)` —— 完整公式（L135–L149）

入参 `span` = 条内可用宽度（已扣除 `_barPadding*2`）。调用点有两处且一致：
`_layout` getter（L923–926）用 `context.size!.width - _barPadding*2`；`LayoutBuilder` 内（L1299–1302）用 `constraints.maxWidth`。

返回值是三元组 `(pitch, lens, inset)`。

**分支 A：`count <= 1`**（L139–141）

```
pitch = span - _barPadding*2      // = span - 8
lens  = span
inset = _barPadding               // = 4
```

**分支 B：常规**（条件 `pitch + _barPadding*2 >= _minLensWidth`，即 `pitch >= 76`）（L142–145）

```
pitch = (span - _barPadding*2) / count
lens  = pitch + _barPadding*2          // 比项宽 8
inset = _barPadding                    // 4
```

**分支 C：窄屏**（条件 `pitch + _barPadding*2 < _minLensWidth`，即 `pitch < 76`）（L146–148）

```
lens  = min(_minLensWidth, span)             // 固定 84（或 span 更小时取 span）
closed= (span - lens) / (count - 1)
pitch = closed
inset = (lens - closed) / 2                  // 比 4 大 → 透镜向两侧压到邻居上
```

**与常规分支的行为差异**（迁移时必须分开实现）：

| 方面 | 分支 B（pitch ≥ 76） | 分支 C（pitch < 76） |
|---|---|---|
| 透镜宽度 | 随项宽变化：`pitch + 8` | **固定** `min(84, span)` |
| 项间距 | `pitch = (span-8)/count` | `pitch = (span-lens)/(count-1)`（项数越多越窄，且与两端 padding 无关） |
| 项内缩 | `inset = 4` | `inset = (lens-closed)/2`，可能远大于 4 |
| 透镜与邻居 | 透镜左右各溢出 4，**不重叠** | `lens > pitch`，相邻静止透镜**会重叠**（绘制顺序决定谁在上） |
| `_positionAt` 反解 | 仍成立 | 仍成立（两分支的 `pitch/inset` 满足同一关系） |

临界宽度换算（`span = width_of_bar - 8`）：`pitch = (span-8)/count ≥ 76`

| 项数 | 进入分支 B 所需 span | 对应条宽（`span+8`） |
|---|---|---|
| 2 | 152 | 160 |
| 3 | 228 | 236 |
| 4 | 304 | 312 |
| 5 | 380 | **388** |
| 6 | 456 | 464 |

→ 本项目的 434 宽条（`span=426`）在 5 项时走**分支 B**；若窗口收窄到条宽 < 388，则 5 项会切到分支 C（透镜变固定 84、项间距骤减），这是窄屏下视觉突变的位置。

### 1.4 `_lensRect(...)` —— 透镜矩形公式（L114–L131）

参数：`position`（项单位，0 = 第 0 项中心）、`stretch`（果冻值）、`pitch`、`width`（= `layout.lens`）、`height`、`lift`（0..1）。

```
growth     = _lensGrowth * 2 * lift              // = 16 * lift
lensWidth  = (width  + growth) * (1 + stretch)
lensHeight = (height + growth) * (1 - stretch * _jellyAspect)   // _jellyAspect = 1.4
left       = (position + 0.5) * pitch - lensWidth / 2
top        = (height - lensHeight) / 2
```

调用点与坐标修正：

- `build` 内（L1307–1314）：`pitch = layout.pitch`、`position = _lens.value`、`width = layout.lens`、`height = constraints.maxHeight`、`stretch = _jelly.value`、`lift = _lift.value`，结果再 `.shift(Offset(layout.inset, 0))`。
- `_RenderLensTint._lensBounds`（L1960–1977）：以**本项**为原点，`pitch = size.width`（该项宽度）、`position = _lens.value - _index`、`width = _lensWidth`、`height = size.height`；RTL 时对结果做水平镜像（`Rect.fromLTRB(w-right, top, w-left, bottom)`）。

代入可验证：`lift=0, stretch=0` 时透镜左边界 = `inset + i*pitch - 4`，即**静止透镜比它的项左右各宽出 `_barPadding` = 4**（注释 L133–134 明确此语义）。

`lift=1` 时透镜四边各增长 `8`（`growth/2 = 8`），**纵向也增长 8**（`top = (height-lensHeight)/2` 居中）。
→ 这是「透镜必须能溢出 bar 边界」的第一个原因；详见 4.6 与 7。

### 1.5 标签与字号（L1251–1343）

- 样式：`AppTextStyle.custom(size: _labelSize(10), leading: _labelLeading(14.5), weight: w500)`（L1251–1256，`leading` 的精确语义**未核实**）。
- 每个标签用 `TextPainter`（`maxLines: 1`、带 `textScaler`）测量（L288–302），得到 `width` / `height`。
- `room = layout.pitch - _labelInset * 2`（L1303）。
- 缩放系数（L1304–1306）：
  `labelScale = widest <= room ? 1.0 : max(room / widest, _minLabelSize / _labelSize)`
  即：**正常不缩放；一旦最宽标签超出，则所有标签等比缩小，且下限为 0.9（= 9/10）**。
- 每个标签的字号 = `_labelSize * labelScale`，并传入 `labelHeight = max(所有标签高度)`（L1265–1268、L1335）。
- 溢出标记：`labelOverflows = labels[index].width * labelScale > room`（L1336–1337）→ 只有溢出时才挂 `Tooltip`（见第 6 章）。

**选中/未选中时的标签显示规则**（重要，易误读）：

标签**始终显示**，不因选中而隐藏。选中项与未选中项的差异只有：

1. **颜色**：所有项的图标与标签都取 `colorScheme.onSurfaceVariant`（L1667、L1698、L1710）。
2. **透镜内那一份**（仅玻璃模式且抬起时，`_LensPart.inside`）会被 `BlendMode.srcIn` 重新染色为 `colorScheme.primary`；若玻璃质量为 `standard`，还会把 primary 的三个通道乘以 `LiquidGlassStyle.lensContent(colorScheme).brightness` 并 clamp 到 1（L1669–1679）。
3. **渐变**：非玻璃模式下，`_Lens` 的填充随 `lift` 从 0 → 8% `onSurface` 叠色（见 4.2），产生"选中项被托起"的观感。

### 1.6 `count <= 1` 与空列表的行为

- 布局：见 1.3 分支 A（`pitch = span-8`、`lens = span`、`inset = 4`）。
- `_lastIndex = max(0, length - 1)`（L919）→ 空列表时为 `0`；`_selectedIndex = widget.selectedIndex.clamp(0, _lastIndex)`（L921）。
- `_press` 在 `destinations.isEmpty` 时直接返回（L1170–1172）：空列表不产生按压状态。
- `_showHover` 在 `destinations.isEmpty` 时返回（L1082）。
- `build` 中：`_Lens` / `_HoverHighlight` / `_GlassLens` 仅在有项时插入（L1349–1375）；`lensed` 也带 `isNotEmpty` 判定（L1345）。
- `didUpdateWidget` 的 `rest` 复位（L948–951）在项数变化后仍按 `_selectedIndex` 收敛。

### 1.7 项与层级结构（布局树，L1283–1389）

自外向内（`FloatingNavigationBar.build`）：

1. `AnimatedBuilder`(`_barMotion` = `[_swell, _stretch]`) → `_PressTransform(lift: _swell, pull: (_stretch, 0))`（L1398–1406）
   —— 整条条的按压缩放 + 拖动拉伸。
2. `_DockSurface`（玻璃则 `LiquidGlass`，否则 `DecoratedBox(ShapeDecoration(AppShape.full, dockShadows))`）（L254–286）。
3. `Surface(color: 玻璃 ? transparent : SurfaceLevel.floatingOf(...), shape: AppShape.full)`。
4. `Listener(behavior: opaque)` —— 原始指针事件（注释 L1281–1282 说明**故意不用手势识别器**：拖动没有竞争者，且等待手势会让透镜抬起过晚）。
5. `MouseRegion(onHover, onExit)`。
6. `Padding(all: _barPadding)`。
7. `_FilledBoundary` → `RepaintBoundary` +（若存在 `BarItemPresence.filledOf`）`Visibility`（L2114–2138）。语义：页面缩放时玻璃"空掉"。
8. `LayoutBuilder` → `Stack(clipBehavior: Clip.none)`：
   1. `_Lens`（`_motion` 驱动）
   2. `_HoverHighlight`（`_hoverMotion = [_hover, _hoverShow]` 驱动）
   3. `_GlassLens`（玻璃且有项时）
   4. `items(_LensPart.both)` 或（玻璃且 `_lifted` 时）`items(_LensPart.outside)`
   5. 玻璃且 `_lifted` 时：`_LensContent(child: items(_LensPart.inside))`

`items(part)`（L1315–1343）：`Padding(horizontal: layout.inset)` + `Row`，每项一个 `Expanded(_FloatingBarItem(...))`，参数含 `index`、`part`、`lens`（`_lens` 弹簧）、`lensWidth = layout.lens`、`jelly`、`parallax[index]`、`lift`、缩放后的 `labelStyle`、`labelHeight`、`labelOverflows`、`onActivate`。

`lensed = 玻璃 && _lifted && 有项`（L1344–1345）；`_lifted` 由 `_noteLift` 在 `_lift.value > 0` 变化时 `setState`（L1019–1024）。

---

## 2. 物理弹簧

### 2.1 `_Spring` 类的积分方式（L156–L234）

它是 `ChangeNotifier` + `ValueListenable<double>`，自己驱动一个 `Ticker`：

| 成员 | 初值 / 语义 |
|---|---|
| `rest` | 静止容差，默认 `1e-3`；仅 `_jelly` 显式传 `_jellyRest = 3e-3`（L898） |
| `_value` / `_target` | 当前值 / 目标值 |
| `_simulation` | `SpringSimulation?`；为 `null` 表示"已静止" |
| `_spring` | 当前 `SpringDescription` |
| `_now` | 最近一帧的 ticker 耗时（秒） |
| `_start` | 当前模拟的零时刻（相对 ticker 起点） |

关键行为：

- `target` getter（L174）：`_simulation == null ? _value : _target` → **静止时 target 读作当前值**，因此 `if (target != x.target)` 这类"只在变化时重设"的判断天然收敛（`_wobble` L979、`_leanContent` L1013、`_settleSwell` L1099 都依赖它）。
- `velocity` getter（L176）：`_simulation?.dx(_now - _start) ?? 0`。
- `acceleration` getter（L178–185）：`(stiffness*(_target-_value) - damping*velocity) / mass`。
- `springTo(target, spring)`（L187–206）：
  - 每次都**新建** `SpringSimulation(spring, _value, target, velocity)`，容差为 `Tolerance(distance: rest, velocity: rest*sqrt(stiffness/mass))`；
  - 若 ticker 已在跑：只把 `_start = _now`（⇒ 新模拟从 `t = 0` 重新计时，而**速度被继承**）；
  - 否则 `_now = _start = 0` 并启动 ticker。
- `jumpTo(value)`（L208–213）：停 ticker、`_simulation = null`、直接赋值并 `notifyListeners()`。用于 `_hover.jumpTo`（L1089）与 `_glowSpread.jumpTo(0)`（L1134）。
- `_tick(elapsed)`（L215–227）：`_now = elapsed 秒`；`time = _now - _start`；若 `simulation.isDone(time)` → `_value = _target`、`_simulation = null`、停 ticker；否则 `_value = simulation.x(time)`；然后 `notifyListeners()`。

**与 Flutter 内建 `SpringSimulation` / `AnimationController.animateWith` 的差异**（这是本类的存在理由，见 L151–155 的文档注释）：

> `AnimationController.animateWith` 每次调用都会**重启 ticker**，而新 ticker 的**第一帧读到的 elapsed 为 0**。于是：**手指每帧移动、每帧重设目标时，模拟被反复重置到 t=0，值被钉在原地**——拖动时"跟不上手"。
>
> `_Spring` 的对策是：ticker 只在第一次启动；重设目标时只把 `_start` 移到当前 `_now`，所以 `t=0` 时采样到的正是当前值（`x(0) == _value`），**不产生顿挫**，且速度连续。

迁移含义：WPF 里若用 `DoubleAnimation`（每次 `BeginAnimation` 都会从当前值重新开始、且**不继承速度**）会踩同一个坑。必须自建"持有 (value, velocity) 的弹簧积分器"，重设目标时**保留速度**、只重置时间基准。

### 2.2 十二组弹簧与它们各自驱动的量

位置：L63–L104。`withDurationAndBounce` 的 `bounce` 换算成阻尼比 `ratio = 1 - bounce`。

| # | 常量 | 定义（L） | 等价参数 | 驱动的量（生成点） |
|---|---|---|---|---|
| 1 | `_trackSpring` | `duration 120 ms`（L63–65） | `ratio = 1`（无过冲，临界阻尼），`ω = 2π/0.12 ≈ 52.4`，`damping ≈ 104.7` | `_ElasticPressState` 的 `_pullX` / `_pullY`（L583–584）；本条的 `_stretch` 拖动越界（L1195–1198） |
| 2 | `_pressSpring` | `(mass 1, stiffness 311, ratio 0.593)`（L66–70） | `ω ≈ 17.63`，`damping ≈ 20.91` | `_ElasticPressState._lift` 的按下（L550）与释放（L596–597、L609）；本条的 `_swell` 按下（L1132）、释放收敛（L1166）、`_stretch` 归零（L1161） |
| 3 | `_followSpring` | `(mass 1, stiffness 1024, ratio 0.9)`（L71–75） | `ω = 32`，`damping = 57.6` | 拖动时透镜跟手位置 `_lens`（L1200）——跟手要快，所以刚度远大于其它 |
| 4 | `_liftSpring` | `duration 250 ms`（L76–78） | `ratio = 1` | 透镜的抬起 `_lift → 1`（L1178）与脱落 `_lift → 0`（L1035） |
| 5 | `_travelSpring` | `duration 400 ms, bounce 0.15`（L79–82） | `ratio = 0.85`，`ω ≈ 15.7`，`damping ≈ 26.7` | 换项时透镜的跨项移动（L1179、L1241、L950、L1076 用 `_hoverSpring`） |
| 6 | `_jellySpring` | `(mass 1, stiffness 100, ratio 0.4)`（L83–87） | `ω = 10`，`damping = 8`（欠阻尼，会明显回弹） | 果冻 `_jelly` 的形变值（L980） |
| 7 | `_settleSpring` | `duration 500 ms, bounce 0.32`（L88–91） | `ratio = 0.68` | 悬停时 `_swell` 的目标（L1112、L1120）；`_ElasticPressState._hover`（L638） |
| 8 | `_hoverSpring` | `duration 260 ms, bounce 0.18`（L92–95） | `ratio = 0.82` | 悬停透镜位置 `_hover`（L1091、L1076）与每项视差 `_parallax[i]`（L1014） |
| 9 | `_fadeSpring` | `duration 200 ms`（L96–98） | `ratio = 1` | `_hoverShow` 的 0↔1 淡入淡出（L1093、L1117、L1130） |
| 10 | `_glowInSpring` | `duration 100 ms`（L99–101） | `ratio = 1` | 辉光值 `_glow → 1`（L1135） |
| 11 | `_glowOutSpring` | `duration 500 ms`（L102–104） | `ratio = 1` | `_glow → 0` 与 `_glowSpread → 1`（L1159–1160）：**慢速衰减 + 扩散，形成"光晕散开"** |

补充：`_ElasticPressState` 内部还有 4 条独立弹簧 `_lift` / `_hover` / `_pullX` / `_pullY`（L517–520），它们与条内的同名弹簧**不是同一对象**（前者属于按钮级 `ElasticPress`，后者属于 `FloatingNavigationBar`）。

### 2.3 两处弹簧的数值语义

- **`withDurationAndBounce(duration, bounce)`**：Flutter 由 `duration` 推 `ω`（约 `2π/duration`），再取 `ratio = 1 - bounce`。迁移时若自写弹簧，可用 `stiffness = ω²·mass`、`damping = 2·ratio·√(stiffness·mass)`。
- **`Tolerance`**：`distance = rest`、`velocity = rest·√(k/m)`。`_jelly` 的 `rest` 放大到 `3e-3`（注释 L53：最宽移动端透镜 134dp 抬起时，两侧各 1/5 dp）——**这是为了避免果冻值在极小残差上永远微动**。

---

## 3. 交互状态机

### 3.1 状态字段（L908–917）

| 字段 | 类型 / 初值 | 语义 |
|---|---|---|
| `_pointer` | `int? = null` | 当前按下的指针 id；非 null 即"有条目级按压" |
| `_pressedIndex` | `int? = null` | 按下后透镜目标所在的项；`null` = 无按压 |
| `_pressX` | `double = 0` | 按下时的局部 x（判 `kTouchSlop` 用） |
| `_dragging` | `bool = false` | 是否已越过拖动门限 |
| `_dropping` | `bool = false` | 松动后等待"透镜到位再落" |
| `_lifted` | `bool = false` | `_lift.value > 0` 的**镜像布尔**（`setState` 用，L1019–1024） |
| `_tracker` | `VelocityTracker?` | 甩动测速 |
| `_cursor` | `Offset?` | 鼠标当前局部位置（touch 不写） |
| `_hoverAt` | `ValueNotifier<double?>` | 光标所在的**连续项位置**（null = 不在条上） |

### 3.2 输入事件清单

| 事件 | 处理函数（L） | 关键动作 |
|---|---|---|
| `PointerDownEvent` | `_handlePointerDown`（L1123–1137） | 过滤：`_pointer != null` 或非主键则忽略；随后见下表 |
| `PointerMoveEvent` | `_handlePointerMove`（L1139–1146） | 喂 tracker、更新 `_glowAt` + `_shine()`、`_slide()` |
| `PointerUpEvent` | `_handlePointerEnd`（L1148–1167） | 见下表（`commit = true`） |
| `PointerCancelEvent` | 同上 | `commit = false`，且不做甩动 |
| `PointerHoverEvent` | `_handleHover`（L1104–1113） | `event.kind == touch` 一律忽略（注释 L1105–1106：引擎会在触摸落地前合成 hover，且 touch 指针直到移除才消失，会导致高亮残留） |
| `PointerExitEvent` | `_handleExit`（L1115–1121） | 清 `_cursor`、淡出高亮、`_hoverAt = null`、复位透镜与膨胀 |
| `MouseRegion.onHover` / `onExit` | 同上两个函数（L1289–1291） | — |

### 3.3 按下（Down）的完整副作用顺序（L1123–1137）

```
1. _pointer = event.pointer
2. _tracker = VelocityTracker.withKind(kind)..addPosition(timeStamp, localPosition)
3. _hoverShow.springTo(0, _fadeSpring)      // 悬停高亮淡出
4. _hoverAt.value = null                     // 视差归零
5. _swell.springTo(1, _pressSpring)          // 整条快速放大（直到释放才结束，见 §3.10 悬念点）
6. _glowAt = localPosition
7. _glowSpread.jumpTo(0)
8. _glow.springTo(1, _glowInSpring)
9. _press(localPosition)
```

`_press(localPosition)`（L1169–1180）：

```
if destinations.isEmpty: return
index = _indexAt(_positionAt(localPosition))
_pressedIndex = index
_pressX = localPosition.dx
_dragging = false ; _dropping = false
_lift.springTo(1, _liftSpring)              // 透镜抬起
_lens.springTo(index.toDouble(), _travelSpring)   // 透镜移向按下的项
```

### 3.4 拖动（Move）与 `kTouchSlop` 门限（L1182–1206）

`_slide` 的三段逻辑：

1. `_pressedIndex == null` → 直接返回。
2. 若尚未 `_dragging`：`|localPosition.dx - _pressX| < kTouchSlop`（Flutter 常量 = **18.0** 逻辑像素）→ 返回；否则 `_dragging = true`。
3. 越界拉伸：`overshoot = dx - dx.clamp(0, size.width)`；`_stretch.springTo(_rubberBand(overshoot, size.shortestSide * _pullLimit), _trackSpring)`。
   → `_pullLimit = 7/32`，条高 ≈ 62 时上限 ≈ `62*0.21875 ≈ 13.6` 像素。
4. `_lens.springTo(_positionAt(localPosition), _followSpring)` —— 透镜跟手（高刚度）。
5. `index = _indexAt(position)`；若 `index != _pressedIndex`：`HapticFeedback.selectionClick()` 并更新 `_pressedIndex`。

### 3.5 `_positionAt` 反解与 `_rubberBand`（L1038–1052、L106–109）

```
dx       = (ltr ? localPosition.dx : width - localPosition.dx)
position = (dx - _barPadding - layout.inset) / layout.pitch - 0.5
if position < 0            : return _rubberBand(position, _overdrag)
if position > _lastIndex   : return _lastIndex + _rubberBand(position - _lastIndex, _overdrag)
else                       : return position
```

橡胶带（L106–109）：

```
_rubberBand(overshoot, limit) = limit * (1 - 1/(|overshoot| * 0.55/limit + 1)) * sign(overshoot)
```

两条不同 limit 的用途：

| 调用点 | limit | 单位 | 含义 |
|---|---|---|---|
| `_positionAt` 越界 | `_overdrag = 0.35` | **项** | 手指拖出条外时，透镜最多再走 0.35 项，且**趋近而不达到** |
| `_slide` 的 `_stretch` | `size.shortestSide * _pullLimit`（≈13.6 px） | 像素 | 整条横向拉伸量上限 |

### 3.6 释放（Up）与 `commit` 语义（L1148–1167、L1233–1246）

UP 的顺序（**顺序本身是语义**）：

```
1. _pointer = null ; tracker = _tracker ; _tracker = null
2. if (PointerUpEvent && tracker != null) _fling(tracker.getVelocity().pixelsPerSecond.dx)
3. _release(commit: true)
4. _glow.springTo(0, _glowOutSpring) ; _glowSpread.springTo(1, _glowOutSpring)
5. _stretch.springTo(0, _pressSpring)
6. if (_cursor != null) { _cursor = event.localPosition ; _showHover() }   // 鼠标仍悬停 → 恢复高亮
7. _settleSwell(_pressSpring)
```

`_release(commit)`：

```
index = _pressedIndex ; if (index == null) return
_pressedIndex = null ; _dragging = false ; _dropping = true
_lens.springTo((commit ? index : _selectedIndex).toDouble(), _travelSpring)
_dropLift()
if (commit && index != widget.selectedIndex) widget.onSelected(index)
```

**`commit` 语义**：只有"真正的 Up"才提交选中项；Cancel 只把透镜送回原选中项，不改变 `selectedIndex`。两种情况都先把 `_lens` 动画到目标，再由 `didUpdateWidget` 收敛到 `_lensRest`。

### 3.7 抬升保持与脱落（L1026–1036、L1178、L604–610）

```
_dropLift():                          // 监听 _lift 与 _lens
  if (!_dropping || _pointer != null || _lift.value < _liftSnap(0.975)) return
  if (|_lens.target - _lens.value| > _liftRelease(0.04)) return      // 透镜尚未到位
  _dropping = false ; _lift.springTo(0, _liftSpring)
```

`_noteLift()`（L1019–1024）：`_lift.value > 0` 的布尔值变化时 `setState(_lifted)`。

`_ElasticPressState` 里的**对应物**（L594–610，按钮级 `ElasticPress` 用）：

```
_release(): _pointer = null ; _pullX/_pullY.springTo(0, _pressSpring) ; _releasing = true ; _settle()
_settle():  if (!_releasing || _lift.value < _liftSnap(0.975)) return
            _releasing = false ; _lift.springTo(0, _pressSpring)
```

`_settle` 是 `_lift` 的监听器（L535），所以"轻点"时 `_lift` 会**先升到 0.975 以上再掉头** —— 注释 L602–603 明确这是刻意模仿 UIKit：**tap 也会把透镜抬满再落**。

### 3.8 甩动（L1210–1231）

```
if (!_dragging || _pressedIndex == null) return
extent    = _layout.pitch
direction = ltr ? 1 : -1
lead      = velocityX / extent * direction * (_flingProjection(100ms) 换算成秒 = 0.1)
index     = (_lens.target + lead).round().clamp(_pressedIndex - 1, _pressedIndex + 1).clamp(0, _lastIndex)
if (index != _pressedIndex) { HapticFeedback.selectionClick() ; _pressedIndex = index }
```

要点：

- **速度阈值不是显式常量**：能否跨越下一项由 `lead` 是否使 `round()` 进位决定，即 `|velocityX| * 0.1 / pitch ≥ 0.5` → `|v| ≥ 5 * pitch`（`pitch ≈ 85` 时约 **425 px/s**）。
- **最多只越过一项**（`clamp(pressed-1, pressed+1)`），即使甩得极快。
- 只有"曾经 `_dragging`"才可能甩动 → **点击不会甩动**。

### 3.9 悬停（L1006–1021、L1056–1095、L1104–1121）

| 量 | 公式 | 位置 |
|---|---|---|
| 项内偏移 | `offset = (_hoverAt.value - index)` | L1009 |
| 该项视差目标 | `|offset| > 0.5 ? 0 : offset * _hoverMagnet(0.2) * _hoverParallax(0.5)` → 即 `offset * 0.1` | L1010–1012 |
| 透镜倾斜目标 | `_leanAt(position) = _indexAt(position) + (position - _indexAt(position)) * _hoverMagnet(0.2)` | L1056–1059 |
| 透镜静止位 | 若 `_hoverAt == null` 或 `_indexAt(_hoverAt) != _selectedIndex` → `_selectedIndex`；否则 `_leanAt(_hoverAt)` | L1061–1067 |
| 高亮块位置 | `start = layout.inset + (_hover.value + 0.5) * layout.pitch - layout.lens/2`，`width = layout.lens`，`opacity = _hoverShow.value` | L1361–1368 |
| 高亮块颜色 | `onSurface.withValues(alpha: _hoverAlpha(0.08) * opacity.clamp(0,1))`；alpha 为 0 时渲染 `SizedBox.shrink()` | L1426–1429、L1438 |
| 条膨胀目标 | `_cursor == null ? 0 : _hoverSwell(0.4)`，且仅 `_pointer == null` 时设置 | L1097–1102 |
| 淡入首帧 | `_hoverShow.target == 0 && _hoverShow.value == 0` → `_hover.jumpTo(target)`（**首帧直接跳到位，避免从 0 滑入**）；否则 `springTo(target, _hoverSpring)` | L1088–1092 |

`_leanLens()`（L1070–1078）：`_pressedIndex != null` 或 `_indexAt(_lens.target) != _selectedIndex` 时**不介入**（注释 L1069：刚被点击的目的地，透镜交给 `didUpdateWidget`）。

`_handleExit`（L1115–1121）：`_cursor = null` → `_hoverShow → 0`（`_fadeSpring`）→ `_hoverAt = null` → `_leanLens()` → `_settleSwell(_settleSpring)`。注意 `_settleSwell(_settleSpring)` 因为 `_cursor` 已为 null，目标是 0。

### 3.10 三处易误读的时序（迁移时必须一致）

1. **`_swell` 在按下时直接到 1，并在整个按住期间保持**：因为 `_settleSwell` 只在 `_pointer == null` 时才写 `_swell`（L1099）。所以按住不放条一直是最大放大；松手后才回落到 `_hoverSwell`（鼠标仍悬停）或 0。
2. **`_trackSpring` 同时管"越界拉伸"和"气球回弹"**：`_stretch` 在 UP 时用 `_pressSpring` 归零（L1161），但拖动中每帧用 `_trackSpring` 重设目标 —— 快跟手、慢回弹。
3. **`_dropLift` 在 `_release` 内被立刻调用一次**（L1242），所以"透镜已经在目标上"的常规点击会立即开始掉落；只有"跨项"的点击才会保持抬起直到透镜到位。

### 3.11 状态迁移表

状态定义：`IDLE`（无按压）、`HOVER`（鼠标悬停、无按压）、`ARMED`（已按下、未越 slop）、`DRAG`（已越 slop）、`DROP`（已释放、等待透镜到位或正在落下）。

| 当前状态 | 事件 | 条件 | 新状态 | 副作用 |
|---|---|---|---|---|
| — | `PointerDown` | `_pointer != null` 或非主键 | 不变 | 无（L1124–1126） |
| 任意 | `PointerDown` | 主键且无在途指针 | `ARMED`（空列表则 `IDLE`） | `_pointer`、`_tracker`、`_hoverShow→0`、`_hoverAt=null`、`_swell→1`、`_glowAt`、`_glowSpread=0`、`_glow→1`；`_press()`：`_pressedIndex`、`_pressX`、`_dragging=false`、`_dropping=false`、`_lift→1`、`_lens→index` |
| `ARMED` | `PointerMove` | `|dx - _pressX| < 18` | `ARMED` | 只更新 `_glowAt` + `_shine()`（L1142–1143） |
| `ARMED` | `PointerMove` | `|dx - _pressX| >= 18` | `DRAG` | `_dragging = true`，随后执行 §3.4 全部副作用 |
| `DRAG` | `PointerMove` | 每帧 | `DRAG` | `_stretch←rubberBand(越界)`、`_lens←_positionAt`（`_followSpring`）、跨项时触觉 + `_pressedIndex` |
| `ARMED` | `PointerUp` | — | `DROP` | `_fling`（因 `!_dragging` 直接返回）→ `_release(commit=true)`：`_pressedIndex=null`、`_dragging=false`、`_dropping=true`、`_lens→index`、`_dropLift()`、（`index != selected` 时）`onSelected(index)`；`_glow→0`+`_glowSpread→1`、`_stretch→0`、若有 `_cursor` 则 `_showHover()`、`_settleSwell` |
| `DRAG` | `PointerUp` | — | `DROP` | 同上，但先 `_fling(速度)`（可能改写 `_pressedIndex`，最多 ±1 项） |
| `ARMED`/`DRAG` | `PointerCancel` | — | `DROP` | `_release(commit=false)`：透镜回 `_selectedIndex`，**不触发** `onSelected`；其余同上 |
| `DROP` | `_lift` 变化 | `_lift >= 0.975` 且 `_pointer == null` 且 `|_lens.target - _lens.value| <= 0.04` | `IDLE`（`_lift→0`） | `_dropping = false`、`_lift.springTo(0, _liftSpring)` |
| `DROP` | `_lens` 变化 | 同上 | `IDLE` | 同上（两个监听器任一满足即触发） |
| `IDLE` | `PointerHover`（非 touch） | 有项 | `HOVER` | `_cursor`、`_showHover()`（`_hoverAt`、`_hover`、`_hoverShow→1`、`_leanLens`）、`_settleSwell(_settleSpring)` |
| `HOVER` | `PointerHover` | 每帧 | `HOVER` | 同上（`_hover` 跟随 `_leanAt`） |
| `HOVER` | `PointerExit` | — | `IDLE` | `_cursor=null`、`_hoverShow→0`、`_hoverAt=null`、`_leanLens()`、`_settleSwell(_settleSpring)`（目标 0） |
| `HOVER`/`IDLE` | `widget.selectedIndex` 变化 | `_pressedIndex == null` | 不变 | `didUpdateWidget`：`_syncParallax`、`_leanContent`、`_lens→_lensRest`（`_travelSpring`） |
| 任意 | `destinations.length` 变化 | — | 不变 | `_syncParallax` 增删 `_parallax` 弹簧；`_selectedIndex` 被 `clamp` |

### 3.12 点击与拖动的判定边界（汇总）

"按下了但拖动过就当成拖拽而非点击"的判定条件是**唯一的**：

- **`_dragging`** 由 `_slide` 在 `|dx - _pressX| >= kTouchSlop(18)` 时置真；
- 它影响三件事：① `_fling` 是否生效（L1212）；② 无其它副作用（`_release` 不看 `_dragging`，**仍然 commit**）。

即：**越过 slop 后松手仍然会选中当前 `_pressedIndex`**（只是可能被甩动改写）。这一点与"拖动不改选中"的直觉相反，迁移时必须保持等价，除非明确决定偏离。

---

## 4. 视觉绘制语义

### 4.1 绘制分层（`Stack`，`clipBehavior: Clip.none`，L1346–1389）

从下到上的绘制顺序：

1. `_Lens` —— 静止/抬起的透镜底色块（全圆角）
2. `_HoverHighlight` —— 悬停高亮块（全圆角，`onSurface` 8% × `_hoverShow`）
3. `_GlassLens` —— 仅玻璃模式：抬起后的透明玻璃透镜 + 透镜阴影
4. `items(outside 或 both)` —— 目的地图标+标签（**"透镜外"那一份**）
5. 仅玻璃且 `_lifted`：`_LensContent(items(inside))` —— **"透镜内"那一份**，被裁到透镜形状并染色

### 4.2 `_Lens`（L1446–1485）

| 模式 | 填充 |
|---|---|
| 玻璃 | `platter` = 由 `secondary` 的 HCT(hue, chroma) + tone（暗色 `4.0` / 亮色 `90.0`）合成，`alpha = 0.85`；实际 alpha 再乘 `(1 - lift)` → 抬起后透镜淡出，交给 `_GlassLens` |
| 非玻璃 | `Color.alphaBlend(onSurface.withValues(alpha: 0.08 * lift), SurfaceLevel.floatingOf(colorScheme).next.colorOf(colorScheme))` → 静止时是托起一层的浮面色，抬起时叠加 8% `onSurface` |
| 形状 | `AppShape.full`（超椭圆、半径 `AppCorner.full = 1000` → 视觉上是胶囊/全圆端） |

### 4.3 `_GlassLens` 与 `_LensContent`（L1487–1588、L1590–1611）

- `_GlassLens`：`lift <= 0` 渲染 `SizedBox.shrink()`；否则 `LiquidGlass(style: LiquidGlassStyle.lens(colorScheme).scale(lift), shadows: _lensShadows(colorScheme, lift))`，外面套 `IgnorePointer`。
- `_lensShadows`（L1517–1528）：单条 `BoxShadow(color: shadow @ alpha 0.055*strength*lift, blurRadius: 5, offset: (0, 8))`，`strength = 暗色 3.0 / 亮色 1.0`。
- `_LensContent`：`warp = (glassQuality == ultra)`（L1270–1271、L1383）。
  - 非 warp：`Positioned.fill` + `IgnorePointer` + `ExcludeSemantics` + `ClipPath(_LensClip)`。
  - warp：在 `ClipPath(clipBehavior: antiAliasWithSaveLayer)` 内叠 `Stack(clipBehavior: Clip.none)`：先是 `Positioned.fill(child)`，再是 **透镜矩形内的 `LiquidGlass(lensContent().scale(lift))`**。注释 L1530–1532 说明原因：目的地被**离屏绘制**到自己的 pane，所以那片玻璃读到的是"目的地"而不是"条"。
- 圆角来源：`_LensClip.getClip` 用 `AppShape.full.getOuterPath(rect)`（L1597–1606）；RTL 时对 `rect` 做水平镜像。`shouldReclip` 只比较 `rect` 与 `textDirection`（L1608–1610）——**RTL 下注意 `rect` 的镜像必须在 clip 侧再做一次**。

### 4.4 `_RenderLensTint`（L1808–2112）—— 最核心、也最难迁移

它由 `_LensTint`（`SingleChildRenderObjectWidget`，L1754–1806）包装，作为**每个 dock 项**的外层（L1680–1716：`_LensTint(part, lens, lensWidth, jelly, lift, parallax, index, color: tint, textDirection, child: Padding(horizontal: _labelInset, child: Column[GlyphIcon(_iconSize), SizedBox(_labelGap), 标签]))`）。它把每个 dock 项拆成 outside / inside 两份，各自独立裁剪与变换。用到的层句柄（L1829–1833）：`_outside`、`_inside`（`ClipPathLayer`）、`_tint`（`ColorFilterLayer`）、`_outsideMotion`、`_insideMotion`（`TransformLayer`）。

**（a）本项坐标下的透镜矩形**（`_lensBounds`，L1960–1977）

```
rect = _lensRect(
  position: _lens.value - _index,     // 透镜相对本项的连续位置
  stretch:  _jelly.value,
  pitch:    size.width,               // 本项的宽度
  width:    _lensWidth,               // = layout.lens
  height:   size.height,
  lift:     _lift.value,
)
// RTL: Rect.fromLTRB(w - rect.right, rect.top, w - rect.left, rect.bottom)
```

**（b）两份内容的变换**（`_motion(scale)`，L1979–1991）

```
direction = ltr ? 1 : -1
shift     = _parallax.value * size.width * direction
if (scale == 1 && shift == 0) → 无变换（返回 null）
center    = size.center(Offset.zero)
matrix    = diag(scale, scale, 1)
平移       = (center.dx * (1 - scale) + shift, center.dy * (1 - scale))
```

应用到布局系统：`applyPaintTransform` 用 `_motion(1)`（L1994–1999）—— 注释 L1753 明确：**内容在视觉上倾斜（视差），但布局与命中测试仍按静止位置**。

**（c）`paint` 的判定与分支**（L2021–2087）

```
rest       = _motion(1)
magnified  = _motion(1 + _lensMagnify(0.16) * _lift.value)
bounds     = Offset.zero & size
moved(m)   = m == null ? bounds : transformRect(m, bounds)

lensBounds = _lensBounds
reached    = lensBounds 左右各内缩 _barPadding(4)        // L2034–2039
outside    = (_part != inside)      // 该项需要绘制"透镜外"一份
inside     = (_part != outside)     // 该项需要绘制"透镜内"一份

// 早退：透镜（含放大后的）与两份内容都不相交
if (!reached.overlaps(moved(rest)) && !reached.overlaps(moved(magnified))) {
    清空 _outside/_inside/_tint/_insideMotion
    outside ? _paintMoved(rest, _outsideMotion) : (_outsideMotion.layer = null)
    return
}

reach = moved(rest).expandToInclude(bounds).inflate(_labelInset(2))
lens  = AppShape.full.getOuterPath(lensBounds)

// OUTSIDE：reach 减去 lens（evenOdd）
if (outside) pushClipPath(reach, Path()..fillType=evenOdd..addRect(reach)..addPath(lens, Offset.zero),
                          (ctx, off) => _paintMoved(rest, _outsideMotion))
else         清空 _outside / _outsideMotion

// INSIDE：裁到 lens，再着色 + 放大
if (inside)  pushClipPath(lensBounds, lens, (ctx, off) => _paintTinted(lensBounds, magnified))
else         清空 _inside / _tint / _insideMotion
```

**（d）`_paintTinted`（L2089–2111）** —— "透镜内"的着色与放大：

```
filter = ColorFilter.mode(_color, BlendMode.srcIn)      // 全部替换成本项色（primary）
if (needsCompositing) pushColorFilter(filter, () => _paintMoved(magnified, _insideMotion))
else                  saveLayer(lensBounds.shift(offset), Paint()..colorFilter = filter)
                      _paintMoved(magnified, _insideMotion) ; restore()
```

**（e）语义总结（迁移必须复现的六条）**

1. 每个项都有一份"透镜外"和一份"透镜内"；非玻璃模式两份始终都在（`_LensPart.both`），玻璃抬起时分成两组**不同 widget 实例**（`outside` 走 4、`inside` 走 5），后者还要被染色。
2. **透镜外形**由 `AppShape.full.getOuterPath(lensBounds)` 提供，**所有裁剪都跟随 `_lens.value` 与 `_jelly.value` 每帧变化**。
3. **outside 的裁剪区**是 `[moved(rest) ∪ bounds].inflate(2)` **减去**透镜（evenOdd）——即"排除透镜占的区域"，并预留 2px 给阴影/抗锯齿。
4. **inside 的裁剪区**就是透镜本身；其内容用 `1 + 0.16 * lift` 缩放，中心对齐本项中心，再叠加视差位移。
5. **inside 的颜色**被 `BlendMode.srcIn` 整体替换为 `colorScheme.primary`（`standard` 质量下还要乘 `lensContent().brightness` 并 clamp）——所以"透镜里的图标是主题色"。
6. **放大中心是"本项中心"，不是透镜中心**（`size.center`）；因为透镜与本项几乎同心（只差 `_barPadding` 与果冻形变），视觉上可接受。

**（f）关于 `magnified` 与 `rest` 的"lerp"——澄清（本机源码中不存在 lerp）**

任务书提到"`magnified` 与 `rest` 的 lerp 规则"，但**全文件 grep `lerp` 无任何匹配**。真实机制是：

- `rest = _motion(1)`，`magnified = _motion(1 + 0.16 * _lift.value)` —— 是**两个独立矩阵**，不是插值出来的中间态；
- "从 rest 渐变到 magnified"这一视觉效果**完全由 `_lift.value` 自身随弹簧连续变化来实现**（`1 + 0.16*lift` 在 `lift ∈ [0,1]` 上连续），不需要再对矩阵插值；
- `rest` 用于 outside 分支的绘制与命中/布局（`applyPaintTransform`），`magnified` **只用于 inside 分支**的绘制与缩放中心。
- 除此之外，`_Lens` 颜色的渐变也是靠 `lift` 直接参与运算（`alphaBlend(onSurface@0.08*lift, ...)`），同样没有 lerp。

→ 迁移时的等价做法：**只维护一个 `lift` 值**，用它分别算出"外部矩阵"和"内部矩阵"，不要引入额外的插值状态。

### 4.5 `_RenderPressTransform`（L771–867）—— 按钮/条级压缩变换

`_transform`（L818–831）：

```
panel   = panelOf?.call(this) ?? (Offset.zero & size)
swell   = 1 + _lift * ElasticPress.growthOf(panel.longestSide, maxGrowth)
scaleX  = swell * (1 + |_pull.dx| / panel.width  * _pullStretch(0.5))
scaleY  = swell * (1 + |_pull.dy| / panel.height * _pullStretch(0.5))
center  = panel.center
matrix  = diag(scaleX, scaleY, 1)
平移     = (center.dx * (1 - scaleX) + _pull.dx, center.dy * (1 - scaleY) + _pull.dy, 0)
```

`growthOf`（L450–451）：`min(_pressGrowth * 2, maxGrowth / side)` = `min(0.25, 16/side)`。

`paint`（L833–847）：`child == null || size.isEmpty || (_lift == 0 && _pull == 0)` → 直接画（并丢弃旧层）；否则 `pushTransform(..., oldLayer: 旧 TransformLayer)`。

`hitTest`（L850–866）：若点在 `bounds` 内，或（`_lift == 0 && _pull == 0`）→ 正常；否则若点落在**变换后的矩形**内 → 把点 `clampDouble` 到 `[0, size - precisionErrorTolerance]` 后再命中（注释 L849：**让指针停在已被放大覆盖的位置上，避免抖动导致闪烁**）。

**`_lift` 与 `_press` 的区别（易混）**：`_RenderPressTransform` 同时持有两个量（L780–781）：

- `_lift` —— 参与 `_transform` 的 `swell` 计算与早退判断；**悬停也会抬高它**（见下）。
- `_press` —— 只被 `ElasticPress.liftOf(box)` 静态读取（L490–497），语义是"**press，never hover**"。`ElasticPress` 构造时 `lift: _lift.value + (1 - _lift.value) * _hover.value`、`press: _lift.value`（L646–647）——即**悬停只影响 `_lift`（视觉缩放），不影响 `_press`（谁是"被按下的那个"）**。
- 顶层条的 `_PressTransform(lift: _swell.value, pull: Offset(_stretch.value, 0))` **未传 `press`**，由构造函数 `press = press ?? lift` 兜底为同一个值（L742）。

`_moved()`（L811–816）：任一 setter 变化 → `markNeedsPaint()` + 通知所有 `_followers`。`_followers` 由 `ElasticPress.followPresses(box, onMove)` 注册（L474–487），配合 `ElasticPress.paintBoundsOf(box)`（L453–471，沿父链累积所有 `_RenderPressTransform` 的矩阵再反算）——**这是"外层放大后，内层元素仍能算对自己被画到了哪里"的机制**（例如按压缩放时要告诉子元素新的绘制边界）。

命中偏移（`_HitSlop`，见 1.2）与 `_onSpine`：**纵坐标被强制到条中线上**。这就是 `_HitSlop` / `_onSpine` 的"命中偏移"语义 —— 它让条两端的**圆角外空隙**在只差 ≤8px 时仍能命中，但把命中点吸附到条的垂直中线，避免圆角的"空洞"。

### 4.6 为什么"透镜/按压块必须能溢出 bar 边界"

四个独立的溢出源，任一都要求父级**不得裁剪**：

| 来源 | 数值 | 位置 |
|---|---|---|
| 透镜抬起 | 四边各 `_lensGrowth / 2 = 8` | `_lensRect` L122–124 |
| 按压块放大 | 条级 `swell = 1 + 1*min(0.25, 16/longestSide)`；434 宽条 = `1.0369`，`14` 项下高度方向更明显 | `growthOf` L450–451 + `_transform` |
| 单项按下放大 | `growthOf(项宽 85.2) = 0.125`（项级 `ElasticPress`） | L450–451 |
| 拖动拉伸 | `scaleX = swell * (1 + |_stretch| / 条宽 * 0.5)`；`_stretch` 值域 `[0, 13.6]` 像素（见 3.5），434 宽条上最多 `+1.57%`；顶层 `_PressTransform` 只传 x 分量，故 `scaleY` 不受影响 | `_transform` L823 + L1400–1404 |

因此 `NavigationDock` 的 `SizedBox` 高度是 `_shadowRoom + height + bottomMargin`（L377–381）—— **顶部额外留 8 就是给溢出与阴影的**；`Stack` 用 `Clip.none`（L1347）；且 `_PressTransform` 作用在条的最外层，所以放大后的条可以盖住 `_shadowRoom` 区域。**旧文档记录的那次"加了 `Clip` 导致灵动感消失"就是这个原因。**

### 4.7 辉光（glow）

调用链：`_shine()`（L986–994）→ `_touchGlow.value = LiquidGlassGlow(center: _glowAt, reach: ..., strength: ..., wash: ...)` → `_DockSurface` 里 `ValueListenableBuilder` 把它喂给 `LiquidGlass`（L271–276）。

```
reach    = _glowReach(28) * (1 + _glowGrowth(3) * _glowSpread.value)     // ∈ [28, 112]
strength = _glowPeak(0.06) * glow * glow                                  // 二次曲线，注意是 glow²
wash     = _glowWash(0.7)
center   = _glowAt                                                        // 按下点 / 最近的移动点（局部坐标）
```

时序：Down → `_glowSpread.jumpTo(0)`、`_glow → 1`（100ms 进）；Move → 只更新 `_glowAt` 并立即 `_shine()`；Up → `_glow → 0`、`_glowSpread → 1`（各 500ms 出）。
→ 观感：**亮起快（100ms）、熄灭慢（500ms）且同时向外扩散（半径 28→112）**。

`_glowAt` 是**条局部坐标**（`event.localPosition`），不是屏幕坐标。

### 4.8 `_DockSurface` 的阴影（L237–L251）

```
strength = 暗色 ? 3.0 : 1.0
BoxShadow(color: shadow @ alpha 0.08*strength, blurRadius: 24, offset: (0, 8))
BoxShadow(color: shadow @ alpha 0.04*strength, blurRadius:  3, offset: (0, 1))
```

即：**暗色下 alpha 分别为 0.24 / 0.12，亮色下 0.08 / 0.04**。透镜阴影另见 4.3（`blurRadius 5`、`offset (0,8)`、`alpha 0.055*strength*lift`）。

### 4.9 `_HoverHighlight`（L1413–1444）

`Positioned.directional(start, top: 0, bottom: 0, width: width)` + `DecoratedBox(ShapeDecoration(color: onSurface @ alpha, shape: AppShape.full))`；`alpha == 0` 时返回 `SizedBox.shrink()`（避免空层）。

---

## 5. 果冻形变

### 5.1 六个常量与合成公式

常量：`_jellySpeed = 3`、`_jellyStretch = 0.2`、`_jellyBrake = 25`、`_jellySquash = 0.15`、`_jellyAspect = 1.4`、`_jellyRest = 3e-3`（L48–54）。

`_wobble()`（L973–982，`_lens` 的监听器）：

```
velocity = _lens.velocity                              // 弹簧速度（项/秒）
braking  = max(0, -_lens.acceleration * sign(velocity)) // 与运动方向相反的加速度分量
target   = _jellyStretch * _saturate(|velocity| / _jellySpeed)
         - _jellySquash  * _saturate(braking / _jellyBrake)
if (target != _jelly.target) _jelly.springTo(target, _jellySpring)
```

饱和函数（L111）：`_saturate(v) = 1 - 2 / (e^(2v) + 1)` ∈ (0,1)，对称且软饱和。

### 5.2 数值示例

设 `v`（项/秒）与 `b`（刹车值）：

| 情形 | `v` | `b` | `_saturate(v/3)` | `_saturate(b/25)` | `target` |
|---|---|---|---|---|---|
| 静止 | 0 | 0 | 0 | 0 | **0** |
| 快速滑行 | 6 | 0 | 1−2/(e⁴+1)=0.964 | 0 | **+0.193** |
| 中速滑行 | 1.5 | 0 | 1−2/(e+1)=0.463 | 0 | **+0.093** |
| 抵达减速 | ~0 | 50 | 0 | 1−2/(e⁴+1)=0.964 | **−0.145** |
| 同时 | 3 | 25 | 1−2/(e²+1)=0.762 | 0.762 | **+0.038** |

正向（滑行）→ 横向拉伸；负向（刹车）→ 横向压缩、纵向变高。

### 5.3 对 `_lensRect` 的影响

传入 `stretch = _jelly.value`：

```
lensWidth  = (width  + 16*lift) * (1 + stretch)          // stretch > 0 时变宽
lensHeight = (height + 16*lift) * (1 - stretch * 1.4)    // stretch > 0 时变矮
```

即**面积近似守恒的挤压**：`target = +0.193` 时宽度 ×1.193、高度 ×(1 − 0.27) = ×0.73。加上 `_jellySpring`（`ratio 0.4`）欠阻尼，所以形变本身也会回弹出负值，形成"抖动一下"的果冻感。

`_jelly` 的容差放大到 `3e-3`（L898）——停止时不会残留肉眼不可见的抖动。

---

## 6. 键盘与无障碍

### 6.1 键盘激活（L1654–1661、L1721–1727）

每项（`_LensPart.both` 或 `outside` 的那一份，`inside` 直接返回裸内容，L1718–1720）包一层 `FocusableActionDetector`：

```
actions = { ActivateIntent: CallbackAction(onInvoke: () { widget.onActivate(); return null; }) }
mouseCursor = SystemMouseCursors.click
onShowFocusHighlight = (v) => setState(_focused = v)
```

`onActivate` = `() => widget.onSelected(index)`（L1338）。
**没有显式绑定方向键 / Tab 顺序**：靠 Flutter 默认 `FocusTraversal` 与 `ActivateIntent`（Enter/Space 由 `WidgetsApp` 的默认快捷键映射产生）。

### 6.2 语义（L1725–1731）

`Semantics(container: true, button: true, selected: widget.selected, label: destination.label, excludeSemantics: true, onTap: widget.onActivate)` —— 每项语义上是一个"可选中按钮"，其内容不被逐字读出（`excludeSemantics: true`）。

**重要边界**：`_LensPart.inside` 的那一份在 L1718–1720 **直接 `return content`**，即**不包 `FocusableActionDetector`、不包 `Semantics`、不画焦点环、不挂 Tooltip**。也就是说：焦点/语义/Tooltip 只存在于 `outside`（或 `both`）那一份；`inside` 是被 `ExcludeSemantics` 包住的纯绘制副本（见 4.3 的 `_LensContent`）。
→ 迁移时若采用"两份实例"方案，**必须只让 outside 组参与命中与无障碍**，否则会出现重复的语义节点与双份焦点。

### 6.3 焦点视觉（L1732–1740）

```
color  = _focused ? onSurface @ 0.1 : transparent
shape  = AppShape.full.copyWith(side: _focused ? focusRingSide(colorScheme) : BorderSide.none)
```

### 6.4 Tooltip（L1741–1743）

```
widget.labelOverflows ? Tooltip(message: destination.label, child: content) : content
```

即：**只有当 `labels[index].width * labelScale > room` 时才挂 Tooltip**（`room = layout.pitch - _labelInset*2`，见 1.5）。
→ 行为等价要点：Tooltip 的**显示延迟与淡入时长由上游 `tooltip.dart` 决定，本机未核实**；dock 侧只做一个"溢出即挂"的开关。

配合的淡入逻辑是**悬停高亮**（不是 Tooltip）：`_hoverShow` 由 `_fadeSpring`（200ms）驱动 0↔1，首帧用 `jumpTo` 直接到位（L1088–1092）。

---

## 7. WPF 落地可行性评估

分三类标注每一项。类别定义：

- **① 直接可做**：WPF 有等价原语，声明式或少量代码即可。
- **② 需自绘/自定义控件**：WPF 没有现成控件，需要 `OnRender` + `DrawingContext` 或自写 `FrameworkElement`/`Shape`/`Adorner`，并需要每帧重算几何。
- **③ 无直接对应物**：Flutter 特有的渲染模型（RenderObject 级变换、fragment shader、两处裁剪同一份内容），需设计替代方案。

### 7.1 逐项评估表

| 规格项 | 类别 | WPF 对应 / 替代方案 |
|---|---|---|
| 1.2 外层布局、边距、宽度上限 | ① | `Grid`/`Border` 的 `Margin` + `MaxWidth`；`heightOf` 的字体缩放用 `FontSize` 参与计算即可 |
| 1.2 `_HitSlop` 超额命中（inflate 8px） | ② | WPF 命中测试默认就是**矩形**、且**超出 `ActualWidth` 的部分不参与命中**。替代：把 Dock 的根元素向外扩 8px 的 `Margin`（负 `Margin` 不可靠），或重写 `HitTestCore(PointHitTestParameters)` 手动判定（返回自定义 `HitTestResult`） |
| 1.2 `_onSpine` 把命中点吸附到中线 | ② | 同上，在重写的 `HitTestCore` 里对 y 取中线、x 用 `Math.Clamp` 到 `[r, w-r]` |
| 1.3 `_dockLayout` 三分支 | ① | 纯函数，C# 直译（注意分支 C 的 `count == 1` 除零保护：`count <= 1` 已先行返回） |
| 1.4 `_lensRect` | ① | 纯几何；`Rect` 在 WPF 是 `System.Windows.Rect` |
| 1.4 透镜静止时左右溢出 4px | ① | 只要父容器不裁剪（`ClipToBounds = false`，默认值）即可 |
| 1.5 标签测量与整体等比缩放 | ① | `FormattedText` 或 `TextBlock.Measure(availableSize)` 拿 `DesiredSize`；按公式算 `labelScale` |
| 1.5 标签始终显示、仅颜色/染色区分 | ① | 直接照做 |
| 2.1 `_Spring` 的积分（保留速度、不重启 ticker） | ② | **不能用 `DoubleAnimation`**（每次 `BeginAnimation` 从当前值重启且丢速度）。必须自写弹簧积分器，挂在 `CompositionTarget.Rendering` 上，每帧 `dt` 钳位后做半隐式欧拉 |
| 2.2 十二组弹簧参数 | ① | 参数是事实性数值；`duration+bounce` 需换算成 `(stiffness, damping)`：`k = ω²·m`、`c = 2·ratio·√(k·m)`，`ω ≈ 2π/duration` |
| 2.2 `_Spring.target` 在静止时读作当前值 | ① | 积分器上加一个 `Target` 属性，静止分支返回 `Value` |
| 3.x 整套状态机 | ① | 纯逻辑，直译；`kTouchSlop = 18`、`_flingProjection = 100ms` 是常量 |
| 3.8 甩动阈值隐含在 `lead` 里 | ① | `lead = v / pitch * dir * 0.1`，`round()` 后 `clamp(pressed±1, 0, last)` |
| 3.9 悬停磁性与视差 | ① | 每项一个 `TranslateTransform`，`X = parallax * 项宽` |
| 4.2 `_Lens` 填充 | ① | `Border`/`Rectangle` 的 `Fill` + `CornerRadius`；颜色混合用 `Color.Multiply`/自写 alpha blend |
| 4.3 透镜阴影 | ① | `DropShadowEffect`（`BlurRadius`、`ShadowDepth`、`Opacity`、`Direction`）—— 注意 `DropShadowEffect` 的 `BlurRadius` 与 Flutter 的 `blurRadius` **不是同一标度**（Flutter 约等于标准差×2），需按视觉调参 |
| 4.3 `_LensClip` 用 `AppShape.full` 外轮廓裁剪 | ② | WPF 的 `Clip` 只接受 `Geometry`。全圆端胶囊可用 `RectangleGeometry(RadiusX=H/2, RadiusY=H/2)`；若要超椭圆曲线则需 `StreamGeometry` 自绘 |
| 4.4 把一个项**同时渲染到两个裁剪区** | ③ | **Flutter 的 `RenderObject` 可以在一次 `paint` 里推两层裁剪、把同一棵子树画两遍**。WPF 的一个 `Visual` 只能有一个父级，无法"同一元素画两处"。替代方案（三选一）：<br>(a) **`VisualBrush` 镜像**：把项内容做成 `VisualBrush`，在两个 `Rectangle`（各带 `Clip`）里分别 `Fill`；需 `Freeze` 与 `AutoLayoutContent` 设置，性能可接受但**文字可能有渲染差异**。<br>(b) **两份实例**：`ItemsControl` 生成 two layers（outside / inside），各带独立 `Clip`；与 Flutter 做法最接近，代价是元素数量×2。<br>(c) **单份 + 双 `OpacityMask`/`Clip` 组合**：不够精确。<br>**推荐 (b)**，与上游分层一致、便于逐层对齐 |
| 4.4 每帧重算 `lensBounds` 驱动的 `Clip`（含 RTL） | ② | 在 `OnRender` 里构造 `RectangleGeometry` 并赋值给 `Clip`（`Clip` 非冻结才能每帧改）；或重写 `GetLayoutClip` |
| 4.4 `outside` 的 evenOdd 裁剪（`reach` 减 `lens`） | ② | `CombinedGeometry(Exclude, reachRect, lensGeo)`，或 `PathGeometry` 设 `FillRule = EvenOdd` 后加两个 figure —— 后者更省（一次构建、可冻结） |
| 4.4 `BlendMode.srcIn` 整体染色（`ColorFilterLayer`） | ③ | WPF 的 `Effect` 只有 `BlurEffect`/`DropShadowEffect`（旧版）以及 `ShaderEffect`（需 `.ps` 字节码）。替代：<br>(a) 把"透镜内"那一份的 Foreground/Fill 直接**换成 primary 色**（等价于 `srcIn` + 单色内容，因为图标与文字本身是单色矢量）—— **推荐**，无需效果层；<br>(b) 若内容含多色，用 `OpacityMask` + 纯色 `Rectangle` 覆盖 |
| 4.4 `magnified` 缩放中心 = 本项中心（非透镜中心） | ① | `ScaleTransform(CenterX/Y = 项中心)` + `TranslateTransform`（视差），合成 `TransformGroup` |
| 4.4 `applyPaintTransform` 视觉偏移不入布局 | ① | WPF 的 `RenderTransform` 本来就不影响布局与命中（除非用 `LayoutTransform`）—— **语义天然一致** |
| 4.5 `_RenderPressTransform` 的条级缩放 + 拖动拉伸 | ① | `TransformGroup`(`ScaleTransform` + `TranslateTransform`)，`RenderTransformOrigin = 面板中心`；`Panel` 尺寸用于换算 `growthOf` |
| 4.5 `pushTransform(oldLayer:)` 的层复用（性能路径） | ③ | WPF 由 `RenderTransform`/`BitmapCache` 隐式处理，没有等价的"层句柄复用"。替代：对静态子树设 `CacheMode = BitmapCache`，动态子树留给 WPF 自己合成 |
| 4.5 命中测试跟随放大后的矩形（防抖） | ② | 重写 `HitTestCore`：若点不在 `ActualWidth/Height` 内，用 `Transform.Inverse` 反算后再判定 |
| 4.7 辉光（`reach` 28→112、`strength = 0.06·glow²`、`wash 0.7`） | ③ | **这是 `liquid_glass.frag` 的 fragment shader**，WPF 无内置对应物。替代：<br>(a) `RadialGradientBrush` + `Ellipse`（`RadiusX/Y = reach`，`GradientStops` 用 `0.06·glow²` 作中心 alpha），**推荐**；<br>(b) `BlurEffect` 作用于一个高亮小圆；<br>(c) `ShaderEffect` + HLSL 做近似，代价大 |
| 4.8 条的两条 `BoxShadow` | ① | `DropShadowEffect`（或 `Border.Effect`）；暗色 alpha 0.24/0.12、亮色 0.08/0.04，`BlurRadius` 24/3、偏移 (0,8)/(0,1) |
| 4.2/4.3 液体玻璃本体（`LiquidGlass`、`LiquidGlassStyle.pill/lens/lensContent`） | ③ | 无对应物。替代：`Border` + 半透明 `LinearGradientBrush` + `DropShadowEffect` + （可选）`BlurEffect` 背景采样；若要真正折射需 `ShaderEffect` 捕获背景（`VisualBrush` + HLSL），**成本高，建议先不做** |
| 4.4 `_LensContent` 的 `antiAliasWithSaveLayer` | ② | WPF 的 `Clip` 默认抗锯齿；如需 `SaveLayer` 语义（先合成再裁剪），用 `ContainerVisual`/`DrawingVisual` 或嵌套 `Border` + `OpacityMask` |
| 5.x 果冻形变 | ① | 纯几何：`_jelly` 值 → `lensWidth/lensHeight`；每帧改 `Rectangle` 的 `Width/Height` + `Canvas.Left/Top`（注意会触发布局！见 7.3） |
| 6.1 键盘激活（`ActivateIntent`） | ① | `Button`/`KeyBinding`；或 `Focusable=true` + `KeyDown` 处理 Enter/Space |
| 6.3 焦点环 | ① | `FocusVisualStyle` 或自绘 `Border`（`Visibility` 绑定 `IsKeyboardFocused`） |
| 6.4 Tooltip（溢出才挂） | ① | `ToolTipService.SetToolTip`；`InitialShowDelay`/`BetweenShowDelay`/`ShowDuration` **需自行设定**（上游延迟未核实） |
| 1.7 `_FilledBoundary`（页面缩放时玻璃空掉） | ① | `Visibility` + `Opacity` 绑定（保留布局用 `Visibility.Hidden`，保留动画用 `Opacity=0` + `IsHitTestVisible=false`） |
| `goo.dart` 的相邻胶囊融合（`_restBlend=8`、`_pressBlend=8`、`_neckStep=0.5`） | ③ | 需要 SDF 平滑并集 + 数值光线投射（`_bridge` 用 128 条射线 + Douglas-Peucker 简化）。WPF 替代：**不做融合**（dock 本身也不使用 `GooSurface`，`goo.dart` 是给 `TonalButtonGroup` 用的）；若必须，用 `CombinedGeometry(Union)` 粗略近似 |
| `press_sparkle.dart` 的 `ink_sparkle.frag` | ③ | dock 未使用，可忽略 |
| `bar_item_presence.dart` 的页面过渡（`_presenceSpring 416ms bounce 0.25`、`_absentScale 1.2`、`_absentBlur 10`） | ① / ③ | 弹簧可直译；`_absentBlur 10` 的模糊在 WPF 用 `BlurEffect` 近似（`Radius` 标度不同） |

### 7.2 三个最难落地的点（结论）

**难点 1：一个 dock 项必须同时渲染到"透镜内"和"透镜外"两个裁剪区（4.4）。**
Flutter 在**一次 paint** 里推两层 `ClipPath` 把同一棵子树画两遍，还能给其中一份挂 `ColorFilterLayer`。WPF 的 `Visual` 树是严格的单父级有向树，**一个元素不可能出现在两处**。
→ 替代：`ItemsControl` 生成**两份实例**（outside / inside 两组，`Clip` 各自每帧重算），与上游的 `_LensPart.outside` / `inside` 分层一一对应；透镜内的那份把图标/文字颜色直接换成 primary 色（等价 `srcIn`），从而省掉效果层。

**难点 2：`_RenderPressTransform` 这类 RenderObject 级变换 + 层句柄复用 + 命中跟随放大（4.5）。**
`pushTransform(oldLayer:)` 的层复用没有对等物；命中测试"点落在放大后矩形内就把点 clamp 回边界"也要手写。
→ 替代：用 `RenderTransform`（`TransformGroup`）+ 重写 `HitTestCore` 做 `Matrix.Inverse` 反算；层复用换成对静态子树设 `BitmapCache`。

**难点 3：辉光与液体玻璃（4.7、4.3）——fragment shader 无对应物。**
`reach/strength/wash` 最终都喂给 `liquid_glass.frag`；`strength = 0.06·glow²` 的二次曲线、`wash 0.7` 的"洗过整条"语义都**无法在本机核实**其精确着色。
→ 替代：辉光用 `RadialGradientBrush` + `Ellipse`（半径 `28·(1+3·spread)`、中心 alpha `0.06·glow²`）做叠加层；玻璃本体先用半透明渐变 + 阴影近似，**明确标注为视觉近似而非行为等价**，待拿到上游 shader 后再评估是否上 `ShaderEffect`。

### 7.3 迁移时必须知道的 WPF 陷阱（来自本规格的不变量）

1. **绝不要 `ClipToBounds = true`**：透镜抬起 +8、按压放大 +3.7%、拖动拉伸都会溢出（4.6）。
2. **不要用 `Width`/`Height`/`Canvas.Left` 每帧改透镜**：那会触发布局与重排（项目 v1.2.7 已有翻车记录）。透镜用固定尺寸的 `Rectangle` + `RenderTransform`（`ScaleTransform` + `TranslateTransform`）表达，`_lensRect` 只作为**计算变形的输入**。
3. **`DoubleAnimation` 不能替代 `_Spring`**：见 2.1 的"重启 ticker 导致手指每帧移动时值被钉住"。必须自写积分器并保留速度。
4. **`_jelly` 的容差 3e-3** 要保留，否则形变会永远微动、触发无谓的重绘。
5. **`_glowAt` 用条局部坐标**，不是窗口坐标。
6. **命中测试的中线吸附**（`_onSpine`）必须复刻，否则胶囊两端圆角外会出现"看得见点不到 / 点得到却不在视觉上"的错位。
7. **拖动越过 18px 后松手仍然提交选中项**（3.12）——这是上游行为，若要偏离需显式记录为"有意偏离"。

---

## 8. 未核实项清单（供后续派工）

以下细节因上游文件不在本机，本文无法给出精确数值，实现时需另行获取或明确以近似替代：

| 项 | 需核实的内容 | 影响章节 |
|---|---|---|
| `LiquidGlassStyle.pill` / `.lens` / `.lensContent` / `.scale(t)` | 各自的实际绘制参数、`brightness` 字段含义 | 4.2、4.3、4.4 |
| `LiquidGlassGlow.none` / `wash` | 默认值与"洗"的着色公式 | 4.7 |
| `LiquidGlassScope.of` / `qualityOf` | `standard` / `ultra` 的判定来源 | 1.7、4.3、4.4 |
| `RoundedSuperellipseBorder` | 超椭圆的指数/近似算法（`AppCorner.full = 1000` 只是半径参数） | 1.4、4.2、4.3、4.4、6.3 |
| `SurfaceLevel.floatingOf(...).next` | 颜色层级 | 4.2 |
| `AppTextStyle.custom(leading:)` | `leading` 是行高还是字距 | 1.5 |
| `tooltip.dart` | Tooltip 的显示延迟、淡入时长、样式 | 6.4 |
| `focusRingSide` | 焦点环宽度/颜色 | 6.3 |
| `shaders/liquid_glass.frag`、`shaders/ink_sparkle.frag` | 玻璃与火花的实际着色 | 4.3、4.7 |
| `GlyphIcon`（`glyph` / `fill` / `size` / `color`） | 图标如何按 `fill` 渲染 | 1.7 |

> **行数口径说明**：任务书给出的每个文件行数与 `read` 工具完全一致（10 个文件全部核对无误）。唯一不一致的是 PowerShell `Measure-Object -Line`（例如主文件报 1964，`read` 报 2139），疑与行分隔符统计有关。**本文一律以 `read` 工具的计数为准。**

> **代码摘抄合规声明**：本文所有代码块均为**伪代码或公式**（含中文注释与 `if`/`return` 结构），不是上游 Dart 源码的连续摘录；文中引用的上游标识符（常量名、类名、方法名）与行号仅用于溯源。未复制任何超过 3 行的上游连续实现代码。

---

## 9. 章节索引（供派工）

| 章节 | 标题 | 主要内容 |
|---|---|---|
| 0 | 来源、许可与可核实性 | 文件清单、GPL 约束、未核实依赖 |
| 1 | 布局几何 | 常量表、外层容器、`_dockLayout` 三分支、`_lensRect`、标签与字号、`count<=1`、布局树 |
| 2 | 物理弹簧 | `_Spring` 积分与 `SpringSimulation` 差异、12 组弹簧参数与用途 |
| 3 | 交互状态机 | 状态字段、事件清单、按下/拖动/释放/甩动/悬停、抬升脱落、迁移表、点击 vs 拖动 |
| 4 | 视觉绘制语义 | 分层、`_Lens`、`_GlassLens`/`_LensContent`、`_RenderLensTint`（含 magnified/rest 澄清）、`_RenderPressTransform`、溢出原因、辉光、阴影、悬停高亮 |
| 5 | 果冻形变 | 6 常量、`_wobble` 公式、数值示例、对 `_lensRect` 的影响 |
| 6 | 键盘与无障碍 | `FocusableActionDetector`、`Semantics`、焦点视觉、Tooltip 条件 |
| 7 | WPF 落地可行性评估 | 逐项三类标注、三大难点、WPF 陷阱 |
| 8 | 未核实项清单 | 需另行获取的上游细节 |
| 9 | 章节索引 | 本表 |

