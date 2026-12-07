# 变更记录

## v1.2.29 — 2026-12-07（自动清理检查节拍与冷却）

### 一、动机

拉长自动内存清理检查节拍和两次调度清理之间的冷却时间，减少后台检查和频繁清理。

### 二、改动

- 自动清理门禁由每 30 秒检查一次改为每 10 分钟检查一次。
- 固定冷却从 10 分钟增至 30 分钟。内存清理页说明引用引擎和调度器常量。

### 三、影响面

门禁每 10 分钟才检查一次，间隔滑块下限同步由 5 分钟提高到 10 分钟，范围为 10–240 分钟。旧配置中的 5–9 分钟按 10 分钟处理。实际调度清理还受 30 分钟冷却约束。

### 四、验证

发布验证见测试矩阵第 53 条。

### 五、未做项

完整门禁和冷却周期的真机计时不在本轮验证范围内。

### 六、交付

| 项目 | 交付内容 |
| --- | --- |
| 版本 | `1.2.29`，`FileVersion 1.2.29.0` |
| 交付目录 | `「交付目录」\` 内含 EXE、便携 ZIP、SHA256 和运行说明 |
| 部署目录 | `「部署目录」\` 内含 EXE、SHA256 和运行说明 |

## v1.2.28 — 2026-12-06（Dock 连点折返跳动 + 右键菜单四角直角残留）

这一版修两个**看得见的缺陷**：① 底部 Dock 的选中高亮（选中项背后那块透镜）在**快速连续点击不同图标**时会出现**折返跳动**——高亮先朝上一个图标多滑一段，再拐回来；② 输入框的**右键菜单四角有直角残留**——圆角以外、菜单矩形以内的像素被菜单自己的投影填成暗色，看起来像「圆角贴在一块方板上」。

**行为逻辑零变化**：Dock 的选中判定、点击切换、页面导航、右键菜单的剪切 / 复制 / 粘贴 / 全选 —— **逐字未改**；本轮**新增 22 条测试**（287 → **309**），一条未删。

### 一、Dock 选中高亮的折返跳动

| 项目 | 内容 |
|---|---|
| 症状 | **快速连续点击不同图标**时，选中高亮先朝上一个图标多滑一段，再折返回来；间隔较长（哪怕半秒）的从容点击看不出问题 |
| 根因 | 规格 §2.1 的 `springTo` 语义是「重设目标、**保留速度**」—— 这对「手指每帧推进目标」是必须的；但**点击**是另一回事：连点不同项时每次按下都换目标，而速度仍指向旧目标，弹簧必须先「刹车」再倒车 |
| 机制 | 反向动量全程累积：目标已换到反方向，速度还在旧方向，于是位移先继续加大、到 0 才折返 |
| 实测 | 离屏逐帧实测（真实 WPF、逐帧采样透镜位置）：**100 ms 间隔**跨全条 0↔4 来回 → 反方向累积位移 **40.6 px**、单帧最大位移 **19.5 px**、速度反号 **5 次**；**600 ms** 从容点击同样来回只有 **2.3 px**、**0 次**反号 |
| 修复 | 新增 `DockSpring.SpringToRetarget(target, description, reverseKeep = 0)`：新目标与当前速度**反向**时按 `reverseKeep` 衰减速度（默认清零），**同向（含速度为 0）时与 `SpringTo` 逐位一致**；Dock 的按下路径改走它。这样**减轻并消除快速连续点击不同图标时选中高亮的折返跳动**——透镜从当前位置直接朝新图标加速 |
| 悬停磁吸 | 悬停项的 `_leanAt` 原先用 `Math.Round` 做磁吸，鼠标跨过两项中线时目标值会**瞬移 `1 − HoverMagnet` 项宽**（本项目 pitch ≈ 85 DIP 时约 **68 DIP**），弹簧被要求追一个跳变过的目标，视觉上就是「高亮猛地跳一下」。改用 `DockGeometry.HoverLean`：同样的磁吸意图（正对项中心时几乎不动、跨中线时移动最快），但处处 C¹ 连续，**没有瞬移点** |
| 规格关系 | 上游规格未定义「点击重定向」这一场景的速度处理（其 `springTo` 一律保留速度），故这不是改写规格参数，而是规格**未覆盖处的补充**；`DockSprings.TravelSpring` 的 duration 400 ms / bounce 0.15 **一律不动**，「弹性手感」保留 |

### 二、右键菜单四角的直角残留

| 项目 | 内容 |
|---|---|
| 症状 | 输入框弹出的右键菜单**四角有直角暗块残留**，像「圆角贴在方块上」 |
| 根因 | `ContextMenu` 模板里**单层** `Border` 同时承载投影 `Effect` 与圆角 / 底色 / 描边 |
| 机制 | WPF 的 `Effect` 会先把整棵子树栅格化到一张**矩形**离屏位图再做投影，且输出被裁剪到元素矩形内。单层 Border 时这块矩形就是菜单本身：**圆角以外、矩形以内**的像素被阴影填成暗色，矩形以外反而没有阴影 |
| 修复 | 拆成两层 `Border`：**外层** `Background="Transparent"` 承载 `Effect`，并留 `14,14,14,20` 的余量（BlurRadius 24 → 半径 12，ShadowDepth 6 向下）；**内层**只负责圆角 `CornerRadius=10` / 底色 / 1px 描边。这样阴影在圆角四周自然散开，不再被裁成直角 |
| 色板 | 全部复用既有主题键（`PopupBrush` / `BorderBrush2` / `TextBrush` / `ListHoverBrush` / `TextDisabledBrush` / `ShadowPopupEffect`），**不新增任何颜色**；颜色类一律 `DynamicResource`（双主题切换时 `StaticResource` 会把 Brush 实例钉死，换主题后菜单不跟色 —— 本项目历史硬约束） |
| 口径 | 本版只是**修复弹出菜单四角出现的直角残留**，菜单本身的配色、字号、菜单项与行为未变 |

### 三、测试（287 → 309，新增 22 条，一条未删）

| 文件 | 变化 |
|---|---|
| `tests\Fb.Tests\DockSpringRetargetTests.cs` | **新增 10 条**：反向重定向清速度、同向保留速度、零速度时等价于只换目标、`SpringTo` 反向仍保留速度（**回归护栏**，防止以后把两条路径合并掉）、不越过起点、`SpringTo` 作为对照确实越起点、频繁点击削减回程、`reverseKeep = 0.5` 保留一半、`reverseKeep = 1` 等价于 `SpringTo`、越界抛 `ArgumentOutOfRangeException` |
| `tests\Fb.Tests\DockHoverLeanTests.cs` | **新增 12 条**：`HoverLean` 没有旧版 `Math.Round` 的阶跃、单调不减、磁吸为 1 时钉在项中心且线性、项中心强磁吸、在项中心与旧版一致且不超半项、越界 / 非有限值钳制；`SmoothStep01` 两端零斜率；`HoverWeight` 到边缘渐隐而无阶跃；`HoverLensClearance` 在两块胶囊相碰前隐去、真正分开后才完全可见、对称且 C¹、退化输入仍保留悬停提示 |
| `tests\Fb.Tests\SnapshotRetentionTests.cs` | **修复既有 flaky**（非本版功能）：用例里**写死 pid 4242** 表示「owner 已死」的会话，而 Windows 会**循环复用 pid** —— 该 pid 在别的机器、别的时刻可能正被某个进程占用，此时崩溃会话会被**正确**判成 `StaleButLive`，断言「必为 Stale」就失败。改为 `EnsureNoSuchPid` 从当前 pid 往上**动态找一个此刻不存在的 pid**；**断言语义未变** |

`Fb.Tests` 不引 `Fb.App`：Dock 的改动落在**几何层与弹簧层**（`Fb.Core`），有单测覆盖；右键菜单的改动在 **XAML 模板层**，**没有自动化单测**，取证方式是源码核对 + 模板结构对照（见下方未验证项）。

### 四、验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Build` | **0 警告 0 错误**（exit 0） |
| `build.ps1 -Target Test` | **309 / 309 passed, 0 failed. RESULT: PASS**（exit 0；287 → 309，+22，一条未删） |
| 版本号 | 三处 csproj 统一 `1.2.28`（`Fb.App` 另有 `AssemblyVersion 1.2.28.0`） |
| `package.ps1` Publish / Verify | 均 **exit 0**；Verify 五项全 `[ok]`（逐条输出见 `docs\TEST-MATRIX.md` §52） |
| 部署位 | `FileVersion 1.2.28.0`、`ProductVersion 1.2.28+12696b0`；SHA256 与交付目录实文件、与部署位 `SHA256.txt` **三方逐字相同** |
| 启动验证 | **已在部署位启动**（收尾轮执行）：pid **33664**、`Responding = True`、窗口标题「前台增效器」；日志实录 `event=app-start version=1.2.28 elevated=True launch=manual` → `event=tray-ready` → `event=hotkey-registered gesture=Ctrl+Alt+Shift+R` → `event=engine-start session=20261206-220951-33664-6e85d4a4 tier=Standard trigger=auto-resume:lastrun scope=all`，本会话日志 `[ERROR]` **0 条**。**Dock 连点手感与菜单四角的真机目视结论仍待用户确认**，本文件不把它写成已确认 |

### 五、本轮仍未做（如实列出，**不要当成已完成**）

1. **右键菜单模板层无自动化单测**：`Fb.Tests` 不引 `Fb.App`，`ContextMenu` 模板（含本轮的两层 Border）没有单测，只有源码核对与模板结构对照。
2. **真机目视待用户确认**：程序已在部署位启动（见 §四），但 Dock 连点手感与菜单四角属主观观感，发布轮未做用户目视确认；本文件不把它写成已确认。
3. **托盘图标未与应用图标统一**：`TrayService` 仍是自绘 `Path` 图标（同 v1.2.25 / v1.2.26 / v1.2.27）。
4. **内存清理门禁里「键鼠必须 ≥5 分钟没动」这一条仍然没改**（同 v1.2.24 起每一版）。
5. **测试污染 F10 仍在**：每跑一次 `-Target Test` 会往真实 `sessions\` 目录写门禁碎片文件（测试自身副作用，不影响产品运行）。
6. 深色下键盘焦点环对比度仍为 **1.38**；`assets\screenshots\` 里的 README 配图仍是 v1.2.22 的实机像素，本轮未重抓。
7. **远端收尾已完成**：发布提交 `1c3f6d5` 已推送 `origin/main`；标签 `v1.2.28` 已推送；GitHub Release **v1.2.28** 已创建（附件：`ForegroundBooster-portable-win-x64.zip` + `ForegroundBooster.exe`）。

### 六、交付表

| 项目 | 值 |
|---|---|
| 版本 | 1.2.28（`FileVersion 1.2.28.0`，`ProductVersion 1.2.28+12696b0`） |
| 文件大小 | 163,756,540 字节（156.2 MB） |
| SHA256 | `88cd9ea3eca571d92a64e28fe75ad15418c3bf012142d38ba17aa46f627ad12a`（与交付目录实文件、部署位 `SHA256.txt` 三方 `Get-FileHash` 复核一致） |
| 便携包 | `ForegroundBooster-portable-win-x64.zip` 65,909,174 字节（62.9 MB） |
| 构建时间 | 2026-12-06 21:45:35（本轮 Publish 时间戳） |
| 交付目录 | `「交付目录」\`（四件：exe / zip / `SHA256.txt` / `如何运行.txt`，其中 `如何运行.txt` 已含本版变化一节） |
| 部署位 | `「部署目录」\`（旧版备份 `.bak-1228`；`FileVersion 1.2.28.0`；部署后**已启动**，见 §四） |
| 远端 | 本次发布提交 `1c3f6d5` 已推送 `origin/main`；GitHub Release **v1.2.28** 已创建（附件：`ForegroundBooster-portable-win-x64.zip` + `ForegroundBooster.exe`） |

## v1.2.27 — 2026-12-04（固定高度输入框的文本区高度修复）

这一版修一个**看得见的缺陷**：CPU 拓扑页「程序名」输入框**能点、能聚焦、能收字、Tab 也能把焦点移走，但屏幕上既不显示字符、也不显示插入光标**。根因不在输入链路，在**自定义 `TextBox` 模板**——文本承载区 `PART_ContentHost` 上多写了一层 `Margin="{TemplateBinding Padding}"`，与 WPF 自动写进内容宿主的 `Padding` 叠加成**二次扣减**：固定高度（`Height="30"`）下文本区高度被压到 **0**，文字与插入光标都无处绘制。本版删除该行，并把**工程文档里复制的同一写法**一并修正。

**行为逻辑零变化**：输入、绑定、校验、规则保存、亲和性/效率模式的落地与恢复链 —— **逐字未改**；本轮**没有新增也没有删除任何测试用例**（仍是 **287** 条）。

### 一、症状与根因

| 项目 | 内容 |
|---|---|
| 症状 | 固定高度的输入框内**文字不显示、插入光标不可见**；但控件仍正常收字（UI Automation 读到的 `value` 与键盘输入一致）、仍能聚焦、Tab 可离开 |
| 根因 | `src\Fb.App\App.xaml` 隐式 `TextBox` 模板里，`PART_ContentHost` 上写了 `Margin="{TemplateBinding Padding}"` |
| 机制 | WPF **已经**把 `TextBox.Padding` 自动写进 `PART_ContentHost.Padding`；模板再叠一次 `Margin` 就是**二次扣减**。`(30 − 2 边框) − 18(自动 Padding) − 18(Margin) = −8`，钳到 **0** ⇒ 文本承载区 `ViewportHeight = 0` |
| 对照 | 官方 `Aero2` 模板的 `PART_ContentHost` **既没有 `Margin` 也没有 `VerticalAlignment`**（用 `XamlWriter` 序列化本机真实模板复核） |
| 修复 | 删除该 `Margin`；同处一并删除 `VerticalAlignment="{TemplateBinding VerticalContentAlignment}"`（控件**自身**在父容器中的对齐 ≠ **内容**在控件内的对齐，属属性误用）。原处留下注释写明「这两行不要加回来」与症状 |

### 二、固定高度输入框的本地内边距

删除多余的 `Margin` 后视口恢复正常，但 `Height="30"` 与全局 `Padding="12,9"` 仍有冲突：内容区只剩 `30 − 2 − 18 = 10px` < 行高 `17.96px`，文字会被裁掉一半。

| 位置 | 改动 | 说明 |
|---|---|---|
| `src\Fb.App\Views\CpuPanelView.xaml`「程序名」输入框 | 本地 `Padding="12,4"`（**保留 `Height="30"`**） | 内容区 `20px ≥ 行高`，放得下一行并留 2px 余量；**框高与相邻控件的视觉关系零变化** |
| 全局 `Padding="12,9"`（`App.xaml`） | **不动** | 设置页白名单输入框（高 38，内容区 18px）显示正常、无裁剪，无需改动；实测该框本次一并修好 |

### 三、工程文档同步

`docs\UI-GUIDE.md` 里**复制了同一处模板写法**（含那个 `Margin`）。本轮同步修正，并在原处留下注释，写明：这两行为什么不能加回来、加回来会怎样、症状长什么样、需要调高度时应当动**本地** `Padding` / `Height` 而不是内容宿主的外边距。

### 四、真机实测（部署位 `「部署目录」\`）

| 项目 | 结果 |
|---|---|
| 字符可见 | CPU 拓扑页「程序名」框内文字**清晰可见、不裁剪、垂直居中**（证据截图见交付报告 `_b1-inputfix-report.md` §6） |
| 插入光标可见 | 框内**插入光标可见**；清空后光标仍在框内 |
| Tab 导航 | 在输入框上按 Tab，焦点正常转移到「效率模式」复选框（UIA `hasKeyboardFocus=true`） |
| 设置页白名单框 | 与全局模板共用，注入 `notepad` 后**清晰可见**、无裁剪（未回归） |
| 离屏最小实验 | 窗口置于屏幕外（`ShowActivated=false`，不抢焦点），`RenderTargetBitmap` 取**真实像素**：官方模板 `ViewportHeight = 10` vs 修复前 `0` vs 修复后 `10`；变量隔离证明**元凶是 `Margin`、不是 `VerticalAlignment`** |

### 五、验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Test` | **287 / 287 passed, 0 failed. RESULT: PASS**（本轮未新增用例，一条未删） |
| `build.ps1 -Target Build` | **0 警告 0 错误** |
| 版本号 | 三处 csproj 统一 `1.2.27`（`Fb.App` 另有 `AssemblyVersion 1.2.27.0`） |
| `package.ps1 -Target Publish` / `Verify` / `SelfTest` | 见 `docs\TEST-MATRIX.md` §51（逐条退出码与关键输出） |

### 六、本轮仍未做（如实列出，**不要当成已完成**）

1. **托盘图标未与应用图标统一**：`TrayService` 仍是自绘 `Path` 图标（同 v1.2.25 / v1.2.26）。
2. **内存清理门禁里「键鼠必须 ≥5 分钟没动」这一条仍然没改**（同 v1.2.24 / v1.2.25 / v1.2.26）。
3. **测试污染 F10 仍在**：每跑一次 `-Target Test` 会往真实 `sessions\` 目录写门禁碎片文件（测试自身副作用，不影响产品运行）。
4. **模板层无自动化单测**：`Fb.Tests` 不引 `Fb.App`，本轮改动全在 XAML。取证方式是**离屏最小 WPF 实验（真实像素）+ 部署位真机实测（UIA + 截图）**，两者都在上文列出。
5. 深色下键盘焦点环对比度仍为 **1.38**；`assets\screenshots\` 里的 README 配图仍是 v1.2.22 的实机像素，本轮未重抓。

### 七、交付表

| 项目 | 值 |
|---|---|
| 版本 | 1.2.27（`FileVersion 1.2.27.0`，`ProductVersion 1.2.27+37d1e57`） |
| 文件大小 | 163,756,540 字节（156.2 MB） |
| SHA256 | `6e3ea168af8a52d3d902f6b0aed200f92f996e70b63aeeac451d8540384715e1`（与交付目录实文件 `Get-FileHash` 复核一致） |
| 便携包 | `ForegroundBooster-portable-win-x64.zip` 65,901,217 字节（62.8 MB） |
| 构建时间 | 2026-12-04 13:45:11（本轮 Publish 时间戳） |
| 交付目录 | `「交付目录」\`（四件：exe / zip / `SHA256.txt` / `如何运行.txt`） |
| 部署位 | `「部署目录」\`（旧版备份 `.bak-1227`；`FileVersion 1.2.27.0`，**图标资源经 `ExtractAssociatedIcon` 实测可提取**） |
| 远端 | 本次发布提交已推送 `origin/main`；GitHub Release **v1.2.27**（附件：`ForegroundBooster-portable-win-x64.zip` + `ForegroundBooster.exe`） |

## v1.2.26 — 2026-12-04（核心选择器的术语与信息层级统一）

这一版只动**看得见的部分**：CPU 拓扑页核心选择器的**按钮文案**与**分组信息层级**，统一到本项目既有的「性能核 / 能效核」术语体系与呈现方式；另有一处去掉「游戏」专用预设的措辞、三份公开文档的同步，以及项目内一份内部草案的移出。

**行为零变化**：选择逻辑（`CpuCoreLayout.QuickSelect`）、亲和性掩码的落地、效率模式的前后台判定、自定义规则优先于档位、退出恢复链 —— **逐字未改**；本轮**没有新增也没有删除任何测试用例**（仍是 **287** 条）。

### 一、快捷按钮改用本项目自己的术语体系

| 按钮 | 做什么 | 措辞取向 |
|---|---|---|
| **全选** | 本机全部逻辑处理器 | 保持不变 |
| **只选性能核** | 全部性能核（P 核）的线程 | 与分组标签「性能核」同一套词 |
| **只选能效核** | 全部能效核（E 核）的线程 | 与分组标签「能效核」同一套词 |
| **每核留单线程** | 每颗物理核只留一个线程（编号最小的那个） | 描述**结果**，不描述实现机制 |
| **每核用满线程** | 已选中的核，把兄弟线程一并补上 | 同上 |

- **术语依据**：「性能核 / 能效核」是 Intel 官方中文术语（P-core / E-core），本项目**分组标签本来就用它**——按钮文案与分组标签现在是同一套词，读者不需要在两套称呼之间做映射。
- **按钮的行为一个都没变**：仍是五个快捷选择，绑定命令与「本机无 P/E 之分时两个核按钮禁用」的判定都不变。
- **命令名与 Core 层枚举不变**：`SelectAllCommand` / `SelectPerformanceCommand` / `SelectEfficiencyCommand` / `RemoveSmtCommand` / `AddSmtCommand`，对应 `CpuQuickSelect.{All, PerformanceOnly, EfficiencyOnly, RemoveSmt, AddSmt}` —— 只改 `Button.Content`，接线一行未动。
- 本轮把这套术语**贯穿到底**：按钮文案、分组标签、Core 层注释、测试断言、用户文档现在用**同一套词**——`src\` / `tests\` / `docs\` / `README.md` 全文检索一致，不存在第二套称呼。

### 二、分组信息层级：标题行 + 统计次行，SMT 状态改徽标

| | 改前 | 改后 |
|---|---|---|
| 分组标题与统计 | 标题靠左、统计说明**靠右**（左右分栏、同一条基线） | **标题行**（`性能核`）+ **次行**小字统计（`6 物理核 · 12 线程`） |
| SMT 状态 | 写在统计说明的**文字里** | 标题右侧的**徽标**（`SMT`），紧贴标题 |
| 徽标提示 | — | ToolTip「每核多线程（SMT）」 |
| 信息量 | 核数 + 线程数 + SMT | 核数 + 线程数 + SMT（**一项不丢**，只换位置） |

- 实现：`CpuPanelView.xaml` 的三个样式 `SmtBadgeBase` / `SmtBadgePerformanceCore` / `SmtBadgeEfficiencyCore`；徽标可见性用 `DataTrigger` 绑 `PerformanceHasSmt` / `EfficiencyHasSmt` —— 本项目没有 `BooleanToVisibilityConverter`，**不为一个徽标新增转换器类**。
- **色板零新增**：徽标只用既有键 `ChipBrush` / `ControlBorderBrush` / `TextDimBrush`。
- 统计小字的取值来自 `PerformanceGroupStatText` / `EfficiencyGroupStatText`，是本机实读的物理核数与线程数，不是估算（i5-12600KF 上显示 `6 物理核 · 12 线程` / `4 物理核 · 4 线程`）。

### 三、Core 层去掉「游戏」专用预设的措辞

`src\Fb.Core\Cpu\` 里「给**游戏**固定核心」一类的表述改为「给**指定程序**固定核心」——本产品是通用工具（白名单只由用户逐条定义，不对任何程序做自动识别），措辞不应把功能窄化成游戏专用。**这是注释与文档措辞层面的修正，不改任何判定逻辑。**

### 四、公开文档同步

| 文档 | 同步内容 |
|---|---|
| `README.md` | 版本行 → `v1.2.26` |
| `docs\USER-GUIDE.md` | §5 的五个按钮文案；用户手册标题与「关于」页指向的版本声明 → `1.2.26` |
| `docs\how-to-run.txt` | 首行版本号 → `v1.2.26`；§3 的按钮文案；新增第 30 节（本版变化） |
| `docs\CHANGELOG.md` | 本段 |
| `docs\TEST-MATRIX.md` | 新增 §50（本版发布实测），§49 的行号引用核对仍然准确 |

### 五、内部设计草案移出项目目录

项目树内不再保留内部设计草案（原 `docs\DRAFT-cpu-topology-and-ui.md`）：它此前**不在 `.gitignore` 的排除列表内**，会随仓库一起公开。现已移到项目目录之外的私有位置（`「工作目录」\_DRAFT-cpu-topology-and-ui.md`），**项目树内 0 残留**。这是仓库内容的清理，不涉及运行时产物。

### 六、验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Test` | **287 / 287 passed, 0 failed. RESULT: PASS**（本轮未新增用例，一条未删） |
| `build.ps1 -Target Build` | **0 警告 0 错误** |
| 版本号 | 三处 csproj 统一 `1.2.26`（`Fb.App` 另有 `AssemblyVersion 1.2.26.0`） |
| `package.ps1 -Target Publish` / `Verify` / `SelfTest` | 见 `docs\TEST-MATRIX.md` §50（逐条退出码与关键输出） |

### 七、本轮仍未做（如实列出，**不要当成已完成**）

1. **托盘图标未与应用图标统一**：`TrayService` 仍是自绘 `Path` 图标（同 v1.2.25）。
2. **提醒横幅与本次排版改动未在产品运行实例上点按钮实测**：手动激进档会真改系统内存，且不允许终止用户正在使用的实例；本版排版改动的取证方式为 **XAML / VM 源码核对 + 既有 287 条测试全绿**，Fb.Tests 不引 Fb.App，VM / XAML 层无单测。
3. **内存清理门禁里「键鼠必须 ≥5 分钟没动」这一条仍然没改**（同 v1.2.24 / v1.2.25）。
4. **测试污染 F10 仍在**：每跑一次 `-Target Test` 会往真实 `sessions\` 目录写门禁碎片文件（测试自身副作用，不影响产品运行）。
5. 深色下键盘焦点环对比度仍为 **1.38**；`assets\screenshots\` 里的 README 配图仍是 v1.2.22 的实机像素，本轮未重抓。
6. `docs\USER-GUIDE.md` 的 `v1.2.0` 版本声明为历史遗留（本版已同步为 `1.2.26`，见「四」）。

### 八、交付表

| 项目 | 值 |
|---|---|
| 版本 | 1.2.26（`FileVersion 1.2.26.0`，`ProductVersion 1.2.26+32d19f6`） |
| 文件大小 | 163,756,540 字节（156.2 MB） |
| SHA256 | `6e2c4b94b066c1b692a342293989c87141e7e4a1f7fbf6912d39f84676997fd8`（与交付目录实文件 `Get-FileHash` 复核一致） |
| 便携包 | `ForegroundBooster-portable-win-x64.zip` 65,901,001 字节（62.8 MB） |
| 构建时间 | 2026-12-04 12:33:38（本轮 Publish 时间戳） |
| 交付目录 | `「交付目录」\`（四件：exe / zip / `SHA256.txt` / `如何运行.txt`） |
| 部署位 | `「部署目录」\`（旧版备份 `.bak-1226`；`FileVersion 1.2.26.0`，**图标资源经 `ExtractAssociatedIcon` 实测可提取**） |
| 远端 | **本次未推送**：本地 `HEAD` 与 `origin/main` 同为 `32d19f6` |

## v1.2.25 — 2026-12-04（应用图标 + 手动清理频繁提醒 + CPU 拓扑白名单）

这一版发布三项新功能：修掉 exe 缺应用图标的可见缺陷、给「手动清理点太勤」加一条一次性提醒、把 CPU 拓扑页从「只读」扩展成**用户逐条指定**的「核心 + 效率模式」白名单。

三项的边界先说清楚：图标是**资源接线**（不改任何行为）；提醒是**只读提示**（不弹窗、不常驻、不写系统）；CPU 白名单**只对用户逐条指定的程序生效**——命中才改，不命中一个字都不动，自动识别一律没有。

### 一、应用图标：仪表盘造型（修 exe 图标缺失）

用户截图实证两处异常、同一根因（exe 没有应用图标资源）：资源管理器里 `ForegroundBooster.exe` 显示默认空白图标；任务栏右键菜单「前台增效器」项无图标。

| 项目 | 内容 |
|---|---|
| 资源文件 | `src\Fb.App\Assets\app.ico`（**64,081 字节**，**7 帧**：16 / 24 / 32 / 48 / 64 / 128 / 256） |
| 接线 | `src\Fb.App\Fb.App.csproj:19` —— `<ApplicationIcon>Assets\app.ico</ApplicationIcon>` |
| 造型 | 蓝底圆角方块（`#4C8DFF → #2F5FB8` 渐变）+ 白色表盘 + 深蓝锥形指针；256 帧另带 240° 弧刻度 |
| 小尺寸 | 16 / 24 / 32 是**专门简化过的版本**（只留白盘 + 指针、无刻度），**不是大图缩放**——放大后仍可辨认 |
| 帧格式 | 16/24/32/48/64 用 32bpp BMP 帧，128/256 用内嵌 PNG 帧 |

- 生效面：exe 的图标资源本身（资源管理器 / 任务栏 / 右键菜单读的都是它）。
- **本轮未统一**：托盘图标（`TrayService`）仍是原来自绘的 `Path` 图标，不在本版内。
- 资源管理器可能仍显示旧图标 —— 那是 Windows 图标缓存，不是产物问题（刷新缓存或重启 explorer 才会变）。

### 二、手动清理频繁提醒（文案逐字为用户指定）

**10 分钟内第 3 次手动清理、且本次释放量 ≥ 256 MB** 时，在内存清理页「手动清理」卡片的**结果区**显示一条黄色横幅。**不弹窗、不常驻**（保持 30 分钟后自行消失）。

> 频繁的手动清理内存并不一定提升流畅度，反而因为要回写重读导致系统卡顿

四个判据各自的取舍（都写进了类型注释）：

| 判据 | 值 | 为什么是它 |
|---|---|---|
| 窗口 | 10 分钟 | 判据是「**短窗口内多次**」，不是「每次清理都提醒」，也不是「间隔过短」 |
| 次数阈值 | 3 次（含本次） | 一次两次正是用户想要的力度，那时说教是噪音；前 2 次**刻意不提**（手滑点两下属正常试用） |
| 释放量门槛 | 256 MB | 只有**这次确实换出了可观内存**才提——没清出东西就说明本次几乎没产生「回写重读」的代价，此时开口只是叠加说教 |
| 保持期 | 30 分钟 | 出现后保持显示，避免「显示→消失→再显示」的闪烁；**起点 = 最近一次真正触发**（不是最近一次清理），否则偶发清理会把提醒无限续命 = 常驻 |

- **自动清理不参与计数**（阈值轮 / 定时轮 / 退出游戏后那一次）：这条提醒针对的是用户反复手动的行为，自动路径的频率由门禁与 10 分钟冷却决定。
- **喂入点唯一**：`CleanNowAsync` 的 `UpdateFrequentCleanReminder`。`EngineHost.CleanNow` 会额外抛一次 `MemoryCleaned(manual)`，若在 `OnCleaned` / `ApplyResult` 喂入，会把一次点击计成两次。
- **文案单一来源**：字面量在 `src\Fb.Core\Memory\ManualCleanReminder.cs` 的 `Text` 常量（逐字、不得改写），呈现层 `Fb.App.Engine.UiText` **转发同一个常量**；Fb.Tests 只引 Fb.Core，字面量放 Core 才能做逐字断言。
- **阈值固定，不进 `config.json`**：与「清理冷却期固定 10 分钟、不可配置」同一先例——它是一次性行为提示，不是需要长期调参的功能。
- 判定结果带**三个布尔项**（窗口是否达标 / 释放量是否达标 / 是否靠保持期显示），所以事后能直接看出「为什么提 / 为什么不提」。
- 对比度（两主题离屏渲染实测）：浅色 **5.94:1** / 深色 **7.05:1**，均 ≥ WCAG AA。

### 三、CPU 拓扑白名单：指定程序的核心 + 效率模式

白名单项 = `{ 程序, 运行核心, 效率模式 }`，**只由用户逐条定义**，程序不做任何自动识别。

| 字段 | 生效规则 |
|---|---|
| **运行核心**（亲和性掩码） | **无条件生效**（前台 / 后台都按它跑） |
| **效率模式**（EcoQoS） | **仅后台生效**，切到前台**自动解除**（**事件驱动**，不是轮询） |
| 与档位的关系 | **自定义规则优先于档位**（在 `Decide` 层改写，切档位冲不掉；档位规则表里永远没有亲和性字段） |
| 退出恢复 | **正常退出时恢复**（复用既有 `Restorer`，恢复链一行未改） |
| 维持 | **不做**：只在进程「首次出现」时设一次；程序自己把值改回去我们**不追** |

- **越界不静默截断**：请求的掩码含本机不可用位（或为 0）时返回 `NotSupported` 并**什么都不写**，落地器如实记成 `skipped:not-supported`（不是被当成「参数写错了」）。
- **30 秒兜底定时器只对「首次出现」设一次**，且**不参与前后台判定**——它只在那一刻读一次当前角色，用于决定「这个新进程进来时该不该带效率模式」，之后就再也不看它。
- UI（`CpuPanelView` / `CpuPanelViewModel`）：P / E **分组**、**每物理核一格显示线程号**、五个快捷按钮（**全选 / 只选性能核 / 只选能效核 / 每核留单线程 / 每核用满线程**）、右上角**「已选 N/M」**、核心点选、规则编辑与列表。
- **色板零新增**：复用现有 **59 键**，Dark / Light 键集合差异 **0 条**；`CpuPanelView` 引用的 13 个 `DynamicResource` 键**全部为既有键**。

### 四、推翻了既有 PLAN §3.1 的「v1 禁止改亲和性」

这是本轮**唯一一处推翻既有设计文档**的地方，理由（用户 2026-12-04 裁决 + 编排者核验，原文注释见 `ProcessControl.ApplyAffinityMask`）：

1. **性质变了。** PLAN §3.1 禁的是「程序自己**猜**着改全机进程的亲和性」：判据是运行时启发式（「这是游戏吗」「哪个是渲染线程」），猜错就让用户的前台程序抢不到核，而收益无法量化。本版改的是**用户逐条指定**的白名单项 —— 命中才改，不命中一个字都不动，不存在误判，那笔「不对称代价」的账在这里不成立。
2. **天然可逆。** 亲和性就是一个位掩码：读一次、存一个数、写回一次。恢复链（`Restorer` → `Restore(target, field, before, expectedCurrent)`）**一个字都不用改**就覆盖了它 —— 它本来就是按通用字段协议工作的。对比之下，工作集修剪（`WorkingSetTrimmed`）才是真的不可逆。
3. **不做维持。** 只在「首次出现」时设一次，不做反复抢。

### 五、真机实测

| 项目 | 结果 |
|---|---|
| 本机拓扑 | i5-12600KF：10 物理核 / 16 逻辑处理器 = **P 6 核（12 线程）+ E 4 核（4 线程）**；`P: C00[0 1] C02[2 3] C04[4 5] C06[6 7] C08[8 9] C10[10 11]`、`E: C12[12] C13[13] C14[14] C15[15]`，与 `GetSystemCpuSetInformation` 实读一致 |
| 亲和性真机往返 | 自建 helper 进程：原始 `0xFFFF` → 写入 `0x1` → 读回 `0x1` → 恢复 `0xFFFF`（全往返通过） |
| 第三方改过后恢复 | `skipped:changed-by-others`，**值保持不变**（绝不覆盖别人刚写进去的值） |
| 提醒横幅对比度 | 浅色 **5.94:1** / 深色 **7.05:1**（均 ≥ WCAG AA） |

### 六、验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Test` | **287 / 287 passed, 0 failed. RESULT: PASS**（v1.2.24 的 246 条一条未删。本轮累计 **+41**：手动清理提醒 **11** 条（`ManualCleanReminderTests`）→ 257；CPU 拓扑白名单 **30** 条（`CpuRuleTests` 22 + `CpuTopologyGroupTests` 8）→ 287。图标是资源接线，无单测，靠 `ExtractAssociatedIcon` 实测提取验证） |
| `build.ps1 -Target Build` | **0 警告 0 错误** |
| 版本号 | 三处 csproj 统一 `1.2.25`（`Fb.App` 另有 `AssemblyVersion`） |
| `package.ps1 -Target Publish` / `Verify` / `SelfTest` | 见 `TEST-MATRIX.md` §49（逐条退出码与关键输出） |

### 七、本轮仍未做（如实列出，**不要当成已完成**）

1. **托盘图标未与新的应用图标统一**：`TrayService` 仍是自绘 `Path` 图标，见「一」。
2. **提醒横幅未在产品运行实例上点按钮实测**：手动激进档会真改系统内存，且不允许终止用户正在使用的实例；取证方式为**两主题离屏渲染**（对比度像素实测）+ **逐字断言**。Fb.Tests 不引 Fb.App，VM / XAML 层无单测。
3. **资源管理器图标缓存刷新不在程序范围内**：要人工刷缓存或重启 explorer。
4. **内存清理门禁里「键鼠必须 ≥5 分钟没动」这一条仍然没改**：与 v1.2.24 同为未落代码项（用户 2026-11-28 的裁决尚未落进代码）。
5. **测试污染 F10 仍在**：每跑一次 `-Target Test` 会往真实 `sessions\` 目录写门禁碎片文件（测试自身的副作用，不影响产品运行）。
6. 深色下键盘焦点环对比度仍为 **1.38**（`#1AFFFFFF` on `#2B2D30`）；`assets\screenshots\` 里的 README 配图仍是 v1.2.22 的实机像素，本轮未重抓。

### 八、交付表

| 项目 | 值 |
|---|---|
| 版本 | 1.2.25（`FileVersion 1.2.25.0`） |
| 文件大小 | 163,752,444 字节（156.2 MB） |
| SHA256 | `41259a28dc57da66ab0c320d6c0d4c13d9b118ce1db1712599317313f29fed0c`（与交付目录实文件 `Get-FileHash` 复核一致） |
| 构建时间 | 2026-12-04 12:06:15（本轮 Publish 时间戳） |
| 交付目录 | `「交付目录」\`（四件：exe / zip / `SHA256.txt` / `如何运行.txt`） |
| 部署位 | `「部署目录」\`（旧版备份 `.bak-1225`；`FileVersion 1.2.25.0`，**图标资源经 `ExtractAssociatedIcon` 实测可提取**） |
| 远端 | **本次未推送**：本地 `HEAD` 与 `origin/main` 同为 `32d19f6` |

## v1.2.24 — 2026-12-04（手动激进档补齐竞品级力度 + 释放量统计口径修正）

用户反馈「手动清理不够狠」之后，这一版把**手动「立即清理」（激进档）**的力度补到开源竞品（Pavise）那一档，并顺手修掉一个把释放量**低估约 35 倍**的统计口径缺陷。

**边界先说清楚：这两项只作用于手动激进档。保守档与所有自动路径（定时间隔轮、阈值轮、全屏结束后那一次、CLI `--scheduled`）逐字未变**——这与 v1.2.23 是同一条硬约束，不是附带效果。

### 一、激进档清工作集改走一条全局命令

| | 保守档（含一切自动路径） | 手动激进档 |
|---|---|---|
| 清工作集 | 逐个进程 `TrimWorkingSet`（**未改**） | **先**一条全局命令 `NtSetSystemInformation(SystemMemoryListInformation, cmd=2)` = `MemoryEmptyWorkingSets`——**一条命令清空所有进程的工作集**，**再**照常逐个修剪 |

- 改前的问题：激进档虽然已经放开了候选门槛（1 MB）与数量上限，但**实现仍然"一次一个进程"**——无论怎么放宽限制，一次也只动一个，力度上不去。
- 现在先跑全局那一条，随后那轮逐进程循环只处理"全局命令之后又长回来的一小块"。
- `--only-pid` 收窄作用域时**全局那一段不跑**（收窄的语义就是"只动这一个"，全局命令会直接违背它），此时明细里记 `scope=only-pid`，释放量口径退回逐进程 Σ。
- 游戏降级路径同样不跑全局命令（检测到前台全屏时整轮只剩 `ManagedHeap`）。
- **它需要 `SeProfileSingleProcessPrivilege`**：与 `cmd=3`（脏页刷写）不同，值 2 **不是**内核里的免特权例外——反编译证据是 `v3 == 3 || SeSinglePrivilegeCheck(SeProfileSingleProcessPrivilege, a3)`，只有值 3 短路特权检查。拿不到特权时按既有口径如实记为 `permission-denied` 并**真的不执行**（其余步骤照常），不假装成功。

### 二、新增一步：注册表缓存（激进档 6 步）

激进档计划在 `FileCache` 与 `ModifiedPages` **之间**插入 `RegistryCache`：

```
① CombinePages → ② WorkingSets → ③ FileCache → ④ RegistryCache → ⑤ ModifiedPages → ⑥ StandbyLists
```

- 实现：`NtSetSystemInformation(155, NULL, 0)`——`SystemRegistryReconciliationInformation`（`0x9B` = 155），输入缓冲区**真的是空的**（长度 0），与 System Informer 的 "Empty registry cache"、Mem Reduct 的注册表缓存清理同一形状。
- **只有激进档的计划有这一步**：它的实际释放路径没有权威文档（该信息类是"私有"类，微软无文档、无上游公开头文件条目），收益不可预估，但同样要特权、同样可能失败——**自动路径不该在用户不在场时多背一个"可能没效果"的失败项**。
- 这一步的 Detail **只写内核返回的结局，不写"释放了 N MB"**——不编数字。
- 保守档计划**没有这一步**（断言 `MemoryConservativePlanIsUnchangedAndCarriesNoRegistryCacheStep` 钉住），自动路径的步骤串与 v1.2.23 一字不差（断言 `MemoryAggressiveProfileAddsRegistryCacheRightAfterFileCache` 钉住插入位置）。

### 三、修掉低估约 35 倍的「已回收工作集」口径

**起因是一次真机实测**：激进档跑完全局 `cmd=2`（系统可用内存确实上去了），而界面「已回收工作集」只显示 **237 MB**——因为逐进程那一段的 `before` 全是在**全局命令之后**才读的，全局那条命令的贡献落在它之外（逐进程 before/after 的差值必然接近 0）。结果是**手动清理在界面上看起来比自动清理还弱**，而用户的全部诉求正是"点一下就要看得见效果"。

改法（**只增字段**，既有的两条释放量名称与语义**一个字都没动**）：

| 字段 | 含义 |
|---|---|
| `GlobalWorkingSetReleasedBytes`（新增） | 全局清空工作集那一步的**实测量** = 命令前后"全机进程工作集之和"的差。`null` = **没测**（这一步没跑 / 采样器不可用 / 不降反升不给负数），**绝不读作"释放 0"** |
| `TotalReleasedBytes`（新增） | 用户可见的"本轮释放量" = 全局段（有则加）+ 逐进程 Σ。UI「已回收工作集」与 CLI 新增的 `total released` 行都读它 |
| `ProcessReleasedBytes` / `SystemDeltaBytes` | **未改**：仍是"我们剪了多少"的主口径与"整机对照" |

- 两段账目的时间窗**不重叠**（全局段量"清空前 → trim 前"，逐进程 Σ 量"trim 前 → trim 后"），相加不会重复计算。
- **保守档下 `TotalReleasedBytes` 恒等于 `ProcessReleasedBytes`**（那一档没有任何全局动作），所以自动路径显示的数字与旧版**一个字都没变**——这是刻意设计，有断言钉住。
- CLI 把构成直接写出来，否则用户看见 `total` 比 `process-level` 大却不知道多出来的是什么：
  - 激进档 → `total released         : 8407 MB（全局清空工作集 8169 MB + 逐进程 Σ 237 MB）`
  - 保守档 → `（等于逐进程 Σ：本档没有全局动作）`
- 日志的 working-sets 明细行追加 `global-released=`（实测字节数，或 `unmeasured`——留空会读起来像 0）：
  `global=ok global-released=8566206464 trimmed=152/153 released=248967168`
- 它**仍然不等于**"整机可用内存的变化"（那是 `SystemDeltaBytes`，会被别的进程的分配/释放污染）——两个数字一起看才是完整画面。

### 四、真机实测

| 场景 | 结果 |
|---|---|
| 保守档 | 约 **2.4 GB**（两条读数 2359 MB / 2565 MB，与改前基线 2307 MB 同量级——本来就没打算改它） |
| 手动激进档 | 约 **8.0 GB**：全局段 **8,566,206,464 字节**（约 8169 MB）+ 逐进程 Σ **248,967,168 字节**（约 237 MB），合计约 8.2 GiB。working-sets 步骤原始明细：`global=ok global-released=8566206464 trimmed=152/153 released=248967168` |
| 低估倍数 | 改前只报逐进程那一段，真实量是它的 (8566206464+248967168)/248967168 ≈ **35.4 倍** |
| `--only-pid` 收窄 | 靶子进程 **579 MB → 5 MB**，且全局段不跑（收窄语义未被破坏） |

### 五、验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Test` | **246 / 246 passed, 0 failed. RESULT: PASS**（v1.2.23 的 227 条一条未删，本轮新增 19 条：全局命令与命令值常量、注册表缓存步骤与插入位置、保守档计划不变、自动路径零调用、释放量三段账目与 35 倍口径） |
| `build.ps1 -Target Build` | **0 警告 0 错误** |
| `package.ps1 -Target Publish` / `Verify` / `SelfTest` | 见 `TEST-MATRIX.md` §48（逐条退出码与关键输出） |
| 版本号 | 三处 csproj 统一 `1.2.24`（`Fb.App` 另有 `AssemblyVersion`） |

### 六、本轮仍未做（如实列出，**不要当成已完成**）

1. **内存清理门禁里「键鼠必须 ≥5 分钟没动」这一条仍然没改**：用户 2026-11-28 的裁决（CPU 空闲达标即清理、键鼠不再作为阻塞条件）**仍未落进代码**，行为与裁决前一致。它对应另立的条目，不在 v1.2.24 内。
2. **注册表缓存那一步（信息类 155）的收益没有独立计量**：它与全局工作集那一条共用同一轮采样，日志里只留下"跑过"与内核结局，**没有单独报出它释放了多少**。这不是漏写，是"没有可确证的测量口径就不编数字"。
3. 抖动识别的低频统计日志、门禁碎片聚合 + 日志三写一：仍未做。
4. **测试污染 F10 仍在**：每跑一次 `-Target Test` 会往真实 `sessions\` 目录写 8 个门禁碎片文件（测试自身的副作用，不影响产品运行）。
5. 深色下键盘焦点环对比度仍为 **1.38**（`#1AFFFFFF` on `#2B2D30`）；`assets\screenshots\` 里的 README 配图仍是 v1.2.22 的实机像素，本轮未重抓。

### 七、交付表

| 项目 | 值 |
|---|---|
| 版本 | 1.2.24（`FileVersion 1.2.24.0`） |
| 文件大小 | 见交付目录实际字节数（打包时写入） |
| SHA256 | 见交付目录 `SHA256.txt`（与实文件 `Get-FileHash` 复核一致） |
| 构建时间 | 2026-12-04（本轮 Publish 时间戳） |
| 交付目录 | `「交付目录」\`（四件：exe / zip / `SHA256.txt` / `如何运行.txt`） |
| 部署位 | `「部署目录」\`（旧版备份 `.bak-1224`） |
| 远端 | **本次未推送**：本地 `HEAD` 与 `origin/main` 同为 `32d19f6` |

## v1.2.23 — 2026-12-04（内存清理：5 步流水线 + 全屏结束后自动清理 + 手动清理改激进档）

这一版把「内存清理」整块重做：清理由原来的 1–2 步扩成 **5 步流水线**，新增**游戏 / 全屏结束后自动清一次**（事件驱动），并把**手动**「立即清理」改成激进档。**自动路径的力度一个字都没动**——这是本版的硬约束，不是附带效果。

### 一、清理变成 5 步流水线（standby 必须最后）

| 序 | 步骤 | 做什么 |
|---|---|---|
| ① | `CombinePages` | 合并物理页：`NtSetSystemInformation(130, …)` |
| ② | `WorkingSets` | 逐个进程清工作集（保留逐进程 `TrimWorkingSet`，不用全局命令） |
| ③ | `FileCache` | 系统文件缓存：`SetSystemFileCacheSize(-1, -1, 0)` |
| ④ | `ModifiedPages` | 脏页刷写：`NtSetSystemInformation(80, 3, 4)` |
| ⑤ | `StandbyLists` | standby 清理 ← **永远最后** |

**为什么 standby 最后**：standby list 装的是"被读过、但当前没人用"的文件页，而前面每一步（清工作集、清文件缓存、刷脏页）都会**产生新的** standby 页。先清 standby 的话，后面几步造出来的那些就全留下了，前面的工作白做。

**顺带修掉的顺序错误**：旧实现把 standby 清理写在"采完 after 读数"**之后**，于是结果里的 `After` / `SystemDeltaBytes` 从头到尾都没反映过 standby 的效果。

四条一起落地的语义：

- **每步失败/不支持/无权限都不中断整轮**——一个动作做不了，其它动作照做，且每步结局逐个记录，不再笼统报一句"清理完成"。
- **每步结局分 6 档**：`succeeded` / `unsupported` / `permission-denied` / `failed` / `skipped` / `cancelled`，UI 与日志逐步回显（"这台机器不支持这一步""这一步没权限"是最需要被看见的两件事）。
- **全屏（游戏）降级**：每一步执行**前**都重新问一次"前台是不是全屏"，一旦是，整份计划立刻替换成只剩 `ManagedHeap`（只回收本进程托管堆）一步，绝不再做任何全局清理；原本计划 5 步、实际 1 步会如实标出（`PlannedSteps` vs `ExpectedSteps`）。
- **等待是可取消的**：脏页刷写成功后单独等 **500 ms**（写盘要时间），全部步骤结束后等 **400 ms** 再采"清理后"读数；带取消令牌时用 `WaitHandle.WaitOne`，取消信号立刻唤醒，不是死等满整段。

### 二、修掉「低优先级 standby」那个常量 bug（cmd 4 ↔ 5）

`SYSTEM_MEMORY_LIST_COMMAND` 的权威取值表：`0` 捕获访问位 / `1` 捕获并重置访问位 / `2` 清空工作集 / `3` 刷写修改页（**不是**"清空全部"）/ `4` 清空**全部** standby / `5` 只清**低优先级** standby。

本类此前把"低优先级"写成 `4` —— 也就是**注释宣称只清低优先级、代码实际执行的是清空全部**。现在两个值各自提成公开常量（`LowPriorityStandbyCommand = 5` / `AllStandbyCommand = 4`），测试与验收脚本可以直接断言"行为 == 设计承诺"，不必读实现。

### 三、手动「立即清理」= 激进档；自动路径逐字不变

| | 手动（UI「立即清理」/ 显式手动 CLI） | 自动（定时轮、阈值轮、全屏结束） |
|---|---|---|
| standby 命令 | `cmd=4` 清**全部** | `cmd=5` 只清低优先级 |
| 候选进程工作集门槛 | **1 MB** | 配置值（默认 300 MB） |
| 候选数量上限 | **不设上限**（按工作集降序清完） | 配置值（默认 30 个） |

- **档位默认值恒为保守档**：所有既有调用方、以及任何"忘了传档位"的新代码拿到的都是保守档，于是"自动路径绝不被激进"这条红线**不依赖调用方记得传参**。
- **安全底线一条都没放开**：用户白名单、关键进程（`IsProcessCritical` / session 0 / 系统分类）、前台进程、拿不到创建时间的进程、调用方给的 `onlyPids` 作用域，全部照旧。
- **代价如实写明**（UI 文案与 CLI 同一份）：清全部待命页 = 之后打开程序可能要重新读盘、会略慢一点；几百个候选时这一轮会花 1–3 秒。
- **非管理员不假装成功**：清全部待命页需要 `SeProfileSingleProcessPrivilege`，拿不到时内核返回 `0xC0000061`，这一步被如实记为 `permission-denied` 并**真的没执行**（其余步骤照常），界面直说"以管理员身份重启后更彻底"。
- 自动清理那个勾选框（低优先级 standby）**只管自动清理**，界面上写明了这一点。

### 四、新增：游戏 / 全屏结束后延迟 10 分钟清一次（事件驱动）

**三段判定，缺一不清**：

1. 观察到「全屏 → 非全屏」转换 → **不立即清理**，启动 **10 分钟**延迟（可配 1–120 分钟）。
2. 延迟到期 → **重新复查前台**。
3. 复查：此刻又处于全屏（用户重新开了游戏）→ **取消**本次清理；距上次清理 **< 30 分钟**（可配 10–1440 分钟）→ 跳过并记原因；两条都通过 → **清一次（保守档）**。

- 延迟期间再次「全屏 → 非全屏」**不重置**延迟，也不会重复计时。
- 这条路径**故意不过**那三道空闲门禁：门禁里的"键鼠空闲 5 分钟"会把"刚退游戏、正要接着用电脑"的场面全部挡掉，于是这条路径永远轮不到——那正是要修的症状。时机判据由事件本身给出。
- 但仍受两道既有保护：清理过程中逐步复查全屏（发现游戏立刻降级）、前台全屏判定**复用同一个来源**，代码里没有第二处"窗口矩形 vs 显示器矩形"的比较。
- **全屏启发式容差由 2 px 改为 4 px**（唯一来源 `ForegroundInterop.FullscreenTolerancePx`），原来的 2 px 会漏判掉一部分真实全屏窗口。
- 前台状态测不出来时 **fail-closed**：保守不清。
- 一行日志到底：`event=memclean-after-game outcome=cleaned|delay-armed|delay-pending|cancelled-fullscreen|skipped-min-interval|foreground-unknown|failed trigger=after-game detail=… profile=conservative delayMinutes=10 …`。

### 五、独立评审发现的 6 个问题（1 个阻断 + 5 个重要）已修

1. **阻断**：给"本来不需要特权"的脏页刷写动作也加了特权要求 —— 那一步在普通权限下必然 `permission-denied`，**等于永不执行**。现在它无条件执行（断言 `ModifiedPageFlushRunsWithoutAnyPrivilegeAndIsNeverBlockedByIt`）。
2. **特权并发**：每次启用都记"当前属性"、每次释放都原样设回，会让两条流互相把对方的特权关掉（后续步骤误报 `permission-denied`、动作静默不执行），或反过来把"启用"残留到进程退出。改为进程级**引用计数**：只在**最后一个持有者**释放时还原回第一个持有者记下的基准属性；「改令牌 + 登记基准」与「计数归零 + 还原」都在同一临界区内，堵掉那条窗口。
3. **还原失败不再静默**：还原失败意味着特权可能在进程余生里保持启用，以前没有任何痕迹。现在留一条 Warn（key=value 口径），并且 `Release` 幂等且绝不抛。
4. **`CancellationTokenSource` 已释放**：取消/等待撞上已释放的 CTS 会抛异常，现在按"已取消"处理并如实标记（`MemoryPipelineSurvivesADisposedCancellationTokenSource`）。
5. **每步结果没有消费者**：现在逐步写进 UI（`MemoryStepText`）与日志一行摘要（`MemoryCleanWritesOneStepSummaryLineToTheLog`），journal 在**执行前**先记意图（`MemoryJournalRecordsStepIntentBeforeTheStepRuns`），崩溃后能看出"这一步打算做、但没留下结果"。
6. **测试注入点零使用**：等待 / 时钟 / 前台探测全部可注入，本轮新增用例真正用上了它们（否则"流水线可测"只是一句声明）。

### 六、验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Test` | **227 / 227 passed, 0 failed. RESULT: PASS**（v1.2.22 的 171 条一条未删，新增 56 条） |
| `package.ps1 -Target Publish` / `Verify` / `SelfTest` | 见 `TEST-MATRIX.md` §47（逐条退出码与关键输出） |
| 版本号 | 三处 csproj 统一 `1.2.23`（`Fb.App` 另有 `AssemblyVersion`） |

### 七、本轮仍未做（如实列出，**不要当成已完成**）

1. **内存清理门禁里「键鼠必须 ≥5 分钟没动」这一条仍然没改**：用户 2026-11-28 的裁决（CPU 空闲达标即清理、键鼠不再作为阻塞条件）**仍未落进代码**，行为与裁决前一致。它对应另立的条目，不在 v1.2.23 内。
2. 抖动识别的低频统计日志、门禁碎片聚合 + 日志三写一：未做。
3. **测试污染 F10 仍在**：每跑一次 `-Target Test` 会往真实 `sessions\` 目录写 8 个门禁碎片文件（测试自身的副作用，不影响产品运行）。
4. 深色下键盘焦点环对比度仅 **1.38**（`#1AFFFFFF` on `#2B2D30`）：本轮明确"深色保持现状"。
5. 本轮**没有重抓** `assets\screenshots\` 里的 README 配图，那 6 张仍是 v1.2.22 的实机像素。

### 八、交付表

| 项目 | 值 |
|---|---|
| 版本 | 1.2.23（`FileVersion 1.2.23.0`） |
| 文件大小 | 见交付目录实际字节数（打包时写入） |
| SHA256 | 见交付目录 `SHA256.txt`（与实文件 `Get-FileHash` 复核一致） |
| 构建时间 | 2026-12-04（本轮 Publish 时间戳） |
| 交付目录 | `「交付目录」\`（四件：exe / zip / `SHA256.txt` / `如何运行.txt`） |
| 部署位 | `「部署目录」\`（旧版备份 `.bak-1223`） |
| 远端 | **本次未推送**：本地 `HEAD` 与 `origin/main` 同为 `32d19f6` |

## v1.2.22 — 2026-11-28（保留策略真正生效 + 浅色主题）

这一版做两件事：**把两条「说了但没做到」的保留策略修成真生效**，以及**加一套浅色主题**（可以跟随系统）。另外把启动扫描从 179 ms 压到 43 ms。

先说清楚**这一版没有做什么**：本轮原始计划里还有 5 项，因为已到用户约定的交付时间点，按「已完成多少发多少」的口径封版，**它们不在 v1.2.22 里**。详见本文最后一节「本轮未包含的延后项」——其中第 1 项（内存清理门禁里「键鼠」这一条）是用户自己拍板要改、但**代码里还没改**的，别以为已经生效了。

### 一、日志保留：`_maxFiles = 5` 以前是写着好看的

`src\Fb.Core\Logging\LogWriter.cs` 里 `DefaultMaxFiles = 5` 一直都在，但清理函数 `TrimOldFilesLocked` 只在「当前文件涨到 10 MB 触发滚动」时被调用。后果是：**只要没涨到 10 MB，就永远不清理**——日志目录只会越堆越多。本机实测堆到了 **77 个文件 / 244,033 字节**。

改法（四处，都在同一个文件里）：

| 改动 | 内容 |
|---|---|
| 调用点上提 | `TrimOldFilesLocked` 改为**每次** `OpenStreamLocked` 成功后调用，不再只在滚动时调用 |
| 排序口径 | 改按**文件名里的日期+序号**排序（原来按目录枚举顺序，不稳定） |
| 当前文件豁免 | 显式排除正在写的那个文件，避免「刚开的文件被自己删掉」 |
| 序号推进 | `NextFileIndex` 改为**当天最大序号 + 1**（原来是复用/递增口径不一致，跨天会撞名） |

实测：真机 logs 目录由 **77 个 → 5 个**文件。连续启动 10 次后 `fb-*.log` 计数仍为 1（不空转造文件）。文件格式与异步泵语义**未改**。

### 二、sessions 保留：7 天、按内容判定、未封口的一律留

`sessions\` 下是字段级回滚记录。它以前**只增不减**。这一版加了两条东西：

- 新增 `src\Fb.Core\Snapshot\SessionRetention.cs`：`Prune(keepDays = 7, dryRun)`。
- 新增 `src\Fb.Core\Snapshot\SessionTailProbe.cs`：`IsClosed` 只读**尾部约 4 KB** 判断有没有 `session-closed`，不整读文件。

判定严格是**两条同时成立**才删：① 尾部确实有 `session-closed`；② 文件 mtime 早于 `keepDays`。**未封口的一律保留**（那是崩溃现场，正是要留着回滚的证据）。

**绝不删门禁文件**：按内容里的 `op` / `trigger` 判定，`trigger=scheduled-gate` 这类门禁记录即使超过 30 天也保留。真机交叉核对（keepDays=1 的副本上）：`planned=129`、`deleted=129`、`kept-unsealed=3`、**623 个门禁文件无一进清单**，三条断言 `PLANNED_MATCHES_EXPECTED` / `ALL_UNSEALED_KEPT` / `ALL_GATE_KEPT` 全部 True，`failed=0`。prune 本身每 24 小时节流一次。

真实目录**全程未删任何文件**（验证前后 760/760，未封口的 3 个都在），只读 dryRun + 副本真删两步分开做。

### 三、启动扫描：179 ms → 43 ms

`StartupRecovery.Scan` 以前会把每个会话文件**整读**一遍才知道它封口没有。改成两阶段：先用 `SessionTailProbe` 只看尾部，已封口的直接 `continue`，不整读。

同机同输入对照（★同进程交替 A/B，剔除进程启动 / JIT / 缓存干扰）：真实目录基线中位 **179 ms → 43 ms（−76.0%）**；多轮独立进程热缓存下 **689 ms → 144 ms（−79.1%）**。

端到端 `recover --stale` **没有**达到 −80%，原因是量出来的：端到端耗时里扫描只占 **0.7%**（scan 42–47 ms vs RecoverAll 6,328–6,334 ms），95% 以上是回滚本身（374–507 次 restored、436 次 skipped-gone 的进程属性读写）。所以扫描再快也压不动端到端，这一条不装作达标。

新增日志 `event=recover-scan files=… closed-skipped=… parsed=… elapsedMs=…` 已实证落盘（`files=760 closed-skipped=757 parsed=3 elapsedMs=136`）。**`event=engine-initial-apply` 与 `event=startup-recovery` 两行文本一个字都没改**（打包 SelfTest 会断言这两行）。

### 四、浅色主题 + 跟随系统

以前只有深色。这一版新增：

| 文件 | 内容 |
|---|---|
| `src\Fb.App\Themes\Dark.xaml` | 新增，**59 个键**（深色取值 = 改前字面量，深色观感零回归） |
| `src\Fb.App\Themes\Light.xaml` | 新增，**59 个键**，与 Dark 键集合完全相同（脚本核对） |
| `src\Fb.App\Services\ThemeService.cs` | 主题加载/切换 |
| `src\Fb.App\Services\ThemeResolver.cs` | 三档解析（跟随系统 / 固定深色 / 固定浅色） |
| `src\Fb.App\ViewModels\SettingsViewModel.cs` | 设置页三档单选，写 `config.json` 的 `ui.themeMode` |

115 处颜色引用改为 `DynamicResource`，切换是即时的、不需要重启。

**对比度按 WCAG 实测（从截图取像素算，不是拿预设色表自证）**：窗口背景 `#FFFFFF` / `#1C1C1E` = **17.01**；卡片与正文强调 `#FFFFFF` / `#1B5FD9` = **5.70**；次级文字 `#5F6368` on 白 = **5.85 ~ 6.05**；主按钮 `#1B5FD9` / 白字 = **5.70**；输入框描边 `#8E8E98` on 白 = **3.24**（非文本，要求 ≥3.0）；Dock 未选中 / 选中文字 = **5.60 / 5.27**。全部 ≥4.5（非文本项 ≥3.0）。

深色切换往返可逆：深→浅→深三次取色回到与初始完全一致的值。

### 五、浅色细节精调

| 项目 | 改法 |
|---|---|
| 底部遮罩「黑带」 | 四色标抽成主题键 `ScrimBrush`（**不是隐藏**）。浅色下底部由近黑变为 `#EFEFF3`，与窗口底同值 → 黑带消失；深色保持 `#07080A` |
| 6 处阴影 | 按浅色重新标定降到 30%–40%。依据：浅底反射率 ≈ 1.0、深底 ≈ 0.026，同一个黑影在浅色下视觉权重高一个数量级 |
| Dock 透镜 | 浅色**没有**照建议改成低 alpha 黑：算下来选中项文字对比度只有 5.13，余量太窄。改按主题公式取色（dark `#484A4B` / light `#E7ECF6`，实测与公式精确吻合） |
| 焦点环 | 浅色改成 `Fill=#00000000`（全透明）+ `Stroke=#1B5FD9` + 2 DIP 描边。照搬深色的实心块会把选中项的图标和文字整个盖住 |
| 状态点三色 | 浅色对比度 **1.88 / 2.03 / 2.64 → 6.05 / 6.33 / 6.24** |

`Dark.xaml` / `Light.xaml` 均由 43 键扩到 **59 键**。

### 六、验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Build` | 0 个警告 0 个错误 |
| `build.ps1 -Target Test` | **171 / 171 passed, 0 failed. RESULT: PASS**（v1.2.21 的 120 条一条未删） |
| `package.ps1 -Target Publish` / `Verify` / `SelfTest` | 三条全部 exit 0 |
| 日志保留 | 真机 logs **77 → 5** 个文件 |
| sessions 保留 | 副本 keepDays=1：planned=129 / deleted=129 / kept-unsealed=3 / 门禁文件 623 个零误删 |
| 启动扫描 | 同口径 A/B **179 ms → 43 ms（−76.0%）** |
| 浅色对比度 | 全项 ≥4.5（非文本项 ≥3.0），明细见 §4 |

### 七、本轮未包含的延后项（如实列出，**不要当成已完成**）

1. **内存清理门禁里「键鼠必须 ≥5 分钟没动」这一条，代码里还在拦。** 你在 2026-11-28 明确裁决过：「CPU 空闲达标即清理、键鼠不再作为阻塞条件」——依据是本机实测 194 次被拦里 **173 次 `inputIdle=0.0`**，降门槛到 1 分钟仍然无效。**这个裁决还没有落实成代码**，所以现在的行为仍与裁决前一致：键鼠动过就跳过。真正改它的是另立的条目（W4 门禁判据调整），不在 v1.2.22 内。
2. **抖动识别可观测性**（`jitter-stats` 低频日志）——没做。现在想核对跳过了谁，仍只能搜 `event=jitter-skip`。
3. **门禁碎片聚合 + 日志三写一 + 测试污染修复**——没做。已知缺陷 **F10** 仍在：**每跑一次 `-Target Test` 会往真实 `sessions\` 目录写 8 个门禁碎片文件**（本机实测 760 → 768）。这是测试自己的副作用，不影响产品运行，但会让 sessions 目录缓慢长胖。
4. **主题变更事件 `ThemeChanged` 语义收口**——没做。属既有隐患，未在本轮改动范围内。
5. 深色下键盘焦点环对比度仅 **1.38**（`#1AFFFFFF` on `#2B2D30`）——这是 T8 之前就有的弱点，本轮明确「深色保持现状」，**未改**。

以上第 1 项与第 3 项建议优先处理：前者是行为与你的裁决不一致，后者会持续污染数据目录。

### 八、交付表

| 项目 | 值 |
|---|---|
| 版本 | 1.2.22（`FileVersion 1.2.22.0`） |
| 文件大小 | 见交付目录 `SHA256.txt` 同目录的实际值（打包时写入） |
| SHA256 | 见交付目录 `SHA256.txt`（与实文件 `Get-FileHash` 复核一致） |
| 构建时间 | 2026-11-28（本轮 Publish 时间戳） |

## v1.2.21 — 2026-11-26（自动跳过「反复抢前台」的程序：按行为识别，不写死进程名）

你说「写个自动化规则，那些反复抢前台的就不压制它了，给它白名单」，同时要求**别只适配这台电脑**——软件要能装到别的机器上。所以这一版没有把 `O+Connect` / `GTWall` / 某桌面 Agent 工具 这些名字写进代码，而是**按行为识别**：谁在反复抢前台，就自动跳过谁。换台电脑、换一批同类软件，规则照样成立。

### 一、为什么会有这个问题

上一版查出空闲占用有两条真因，其中一条是「有窗口反复抢前台」：每抢一次，引擎就要压制新前台、再把旧前台降回去，一次写 6 条记录，每条都 `FlushFileBuffers`（崩溃安全的红线，不能改成批量落盘）。当时抓到的现场是 60 秒 483 行日志、36.43% 单核。

上一版的处理建议是「手动把这类程序加进白名单」。这一版把它变成自动的：不用用户知道对方叫什么。

### 二、怎么判定「反复抢前台」

新增 `src\Fb.Core\Policy\ForegroundJitterGuard.cs`，纯计算、无 Windows 依赖，参数：

| 参数 | 默认 | 含义 |
|---|---|---|
| `WindowMs` | 60 000 ms | 观察窗口 |
| `HitsToFlag` | 5 | 窗口内进入前台达到 5 次才考虑 |
| `ShortDwellMs` | 6 000 ms | 且每次平均停留不足 6 秒 |
| `BanMs` | 300 000 ms | 判定后跳过它 5 分钟，之后自动重判 |
| `TrackCapacity` | 512 | 最多同时跟踪的 pid 数，超出按最旧淘汰 |

两条关键约束：

1. **有键鼠输入时不判定**。新增 `src\Fb.Core\Policy\UserActivity.cs`（复用内存门禁里已有的 `UserIdleProbe.Capture()`，32 位 TickCount 回绕和 24 小时上限都处理过）。最近 3 秒内有输入就一律不判——否则用户自己连续 Alt+Tab 会被误当成抖动源。探测失败时按「有活动」处理，宁可少判。
2. **只影响压制，不影响白名单**。抖动源是「临时跳过」：不写进 `userWhitelist`、不持久化、不改变用户在界面上看到的白名单列表。程序退出即清空。

### 三、改动清单

| 文件 | 改动 |
|---|---|
| `src\Fb.Core\Policy\ForegroundJitterGuard.cs` | 新增。`Observe(pid, nowMs, userActive)` / `IsSuppressed(pid, nowMs)` / `SuppressedPids` / `Reset` / `FlaggedCount` |
| `src\Fb.Core\Policy\UserActivity.cs` | 新增。`ActiveWithin(double seconds)` |
| `src\Fb.App\Engine\EngineHost.cs` | 新增 `_jitter` 字段 + `JitterUserActiveSeconds = 3.0` |
| `src\Fb.App\Engine\EngineHost.Apply.cs` | `OnForegroundChanged` 开头同步观察并判跳过；旧前台降回时也跳过已判定的 pid |
| `src\Fb.App\Engine\UiSettings.cs` | 新增 `AutoSkipJitter`（默认 `true`），写入 `config.json` 的 `ui.autoSkipJitter` |
| `src\Fb.App\ViewModels\SettingsViewModel.cs` | 新增 `AutoSkipJitter` 属性 + `JitterHint` 说明文案 |
| `src\Fb.App\Views\SettingsView.xaml` | 白名单卡底部新增「自动跳过反复抢前台的程序」勾选框 |
| `tests\Fb.Tests\JitterTests.cs` | 新增 8 条断言 |

说明：旧前台降回那一行原本是无条件执行，现在多一个 `IsJitterSkipped(previous.Pid)` 判断。这一点是必要的——如果不加，抖动源被判跳过之后，它上一次被压制的那份属性会在别的窗口切走时又被降一档，等于规则失效。

### 四、8 条测试钉住的边界

| 测试 | 钉住什么 |
|---|---|
| `Jitter_FastAlternation_IsFlagged` | 每 3 秒被顶一次、连续 6 轮 → 必须判定 |
| `Jitter_LongDwell_IsNotFlagged` | 每个应用停 30 秒的正常使用 → 不许判 |
| `Jitter_FewQuickSwitches_IsNotFlagged` | 只切三四次（未达阈值）→ 不许判 |
| `Jitter_UserActive_SuppressesFlagging` | 同样的高频切换但有键鼠输入 → 一律不判 |
| `Jitter_WindowExpiry_ClearsHistory` | 静置 10 分钟后旧样本必须失效 |
| `Jitter_BanExpires` | 5 分钟跳过期到点必须自动解除 |
| `Jitter_PidZeroIsIgnored` | 没有前台（pid ≤ 0）不产生判定 |
| `Jitter_Reset_ClearsEverything` | `Reset()` 清空全部状态 |

### 五、验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Build` | 0 个警告 0 个错误 |
| `build.ps1 -Target Test` | **120 / 120 passed**（原 112 + 新增 8） |
| 设置页渲染 | UIAutomation 读到勾选框「自动跳过反复抢前台的程序」，默认 **On** |
| 开关写盘 | 切换 On → Off，`config.json` 的 `ui.autoSkipJitter` 由 `true` 变 `false`；再切回变 `true` |
| 正常使用不误伤 | 引擎启动后 75 秒内日志无任何 `event=jitter-skip`，同时 `event=engine-initial-apply rows=588 decisions=297` 正常下发 |

真机自动化验证「抖动识别」这一步没法机器做：Windows 只允许前台进程 `SetForegroundWindow`，我在后台造不出「被顶掉 5 次」的场景。规则本身由上面 8 条断言覆盖，真机等实际出现抖动源时看日志里的 `event=jitter-skip` 即可（会记录 pid / 进程名 / 窗口标题）。

### 六、交付表

| 项目 | 值 |
|---|---|
| 版本 | 1.2.21 |
| 文件大小 | 163,113,468 字节（155.6 MB） |
| SHA256 | `a0f7b67d5bb5c40ce1e38c09d2bbfe31febecca8ace9eee6e30c3243e7141c73` |
| 构建时间 | 2026-11-26 00:59:48 |

## v1.2.20 — 2026-11-26（压一压空闲占用：内存数字降频 + 不可见页面不采样）

上一版量到空闲约 1% 单核，你说「那就压一下」。这一版只做了两处**安全保守**的改动，没有动任何业务逻辑，也没有做代码瘦身（你说过上次精简整出过一堆 bug）。

### 一、先说排查过程，因为大头不在能改的地方

按「谁在每秒干活」逐个排除，全部是实测：

| 怀疑对象 | 位置 | 结论 |
|---|---|---|
| UI 秒表 | `src\Fb.App\ViewModels\MainViewModel.cs` 的 `_uiTimer`（1 秒） | 保留，但里面的内存采样降频了 |
| 内存清理定时器 | `src\Fb.App\Engine\EngineHost.Memory.cs:27`（30 秒） | 摊薄后约 0.03%，排除 |
| CPU 空闲探测 | `src\Fb.Core\Memory\MemoryCleanGate.cs`（`Thread.Sleep(1000)`） | `Sleep` 不占 CPU，且有 3 分钟节流，排除 |
| 门禁状态刷新 | `MemoryPanelViewModel.RefreshGateStatus()` | 开头有 `ReferenceEquals` 短路，排除 |
| Dock 渲染 | `src\Fb.App\Controls\FloatingDock.cs` | 静止即 `StopClock()` 退订 `CompositionTarget.Rendering`；把整个 Dock 设成 `Visibility="Collapsed"` 做对照，CPU 没降（1.25% 对 0.83%，在噪声内）→ **排除** |
| 前台切换处理 | `src\Fb.App\Engine\EngineHost.Apply.cs:91` | 关掉引擎后仍 1.3% → **排除它作为主因** |

真正量出来的两条：

1. **分层窗口的固有代价**。本程序为了圆角抗锯齿，窗口是 `AllowsTransparency="True"` 的分层窗口，任何一次视觉变化都要整窗重走软件渲染（1240×960 约 16 ms/次）。最小化后 20 秒均值 **0.31%**，还原后 20 秒均值 **1.95%** —— 差值就是渲染。
2. **有窗口在抢前台**。会话日志里 60 秒从 48 行涨到 483 行，抓到的是 `O+Connect`（OPPO 互联，无标题窗口）、某桌面 Agent 工具、`GTWall`（GT 远程）在 3~5 秒间隔互相抢前台。每抢一次，引擎要把新前台压上去、把旧前台降回来，**一次切换写 6 条记录，每条都 `FlushFileBuffers`**（`src\Fb.Core\Policy\WriteThroughJournal.cs`、`src\Fb.Core\Snapshot\FileSnapshotJournal.cs`）。这条路径是崩溃安全红线（`ISnapshotJournal` 契约写明「返回即已 FlushFileBuffers」），**不能改成批量 flush**，所以没动。

### 二、改了什么（两处，都在 UI 层）

1. **内存数字降频**（`src\Fb.App\ViewModels\MainViewModel.cs`）：新增 `MemoryTickDivisor = 2`，秒表里 `if (++_memTickCount % MemoryTickDivisor == 0) Memory.Tick();`，并在启动时先主动采一次，避免首帧空着。
2. **不可见页面不采样**（`MemoryPanelViewModel` + `MemoryPanelView`）：视图模型加 `public bool IsVisible`，`Tick()` 开头 `if (!IsVisible) return;`；`MemoryPanelView.xaml` 根元素挂 `IsVisibleChanged="OnIsVisibleChanged"`，code-behind 把可见性告诉视图模型，切回来时立刻补采一次。

第 2 条走的是「视图自己告诉视图模型」，而不是让 `MainViewModel` 感知页面结构 —— `MainWindow.xaml.cs:13` 那条注释（业务层不感知 UI 结构）得守住。

补一个坑：`IsVisibleChanged` 只在可见性「变化」时触发，如果首帧时 `DataContext` 还没就绪，这次通知会被丢掉，之后就一直按默认 `true` 采样。所以在 `Loaded` 里再按当前实际可见性同步一次。

### 三、实测

| 场景 | 改前 | 改后 |
|---|---|---|
| 主控制页（内存页不可见），30 秒均值 | 1.01% 单核 | **0.83%** 单核 |
| 同一实例最小化 20 秒 | 0.73% | **0.31%** |
| 内存刷新完全禁掉（实验用，未发布） | — | 0.69% |

工作集 189.6 MB。`build` 0 警告 0 错误，`Test` 112/112 PASS。

**老实说：收益不大**（1.01% → 0.83%）。剩下的部分改不动 —— 分层窗口渲染是圆角抗锯齿的代价，`FlushFileBuffers` 是崩溃安全的代价。

### 四、你可以自己拿回的那部分

如果那 0.2~0.5% 你在意，最有效的一步在设置页：**把 `O+Connect`、某桌面 Agent 工具、`GTWall` 这类会自己抢前台的程序加进「用户白名单」**。它们不再被压制，就没了 3~5 秒一次的「压制 + 降回 + 6 条 fsync」。

### 五、交付

| 项 | 值 |
|---|---|
| SHA256 | `1ba4f29cbea9467934cf876be65ac5ed62c76db46ffdc254384170a0f798b304` |
| 大小 | 163,019,260 字节（155.5 MB） |
| 打包时间 | 2026-11-26 00:08 |

## v1.2.19 — 2026-11-25（Dock 整份迁移：把 FlClash 的浮动导航条按行为等价重写进 WPF）

这一版换掉了底部 Dock 的全部实现。之前那个是我按参考视频和几张截图猜出来的（弹簧参数靠手调、抛物线靠目测），这次按用户要求把 FlClash 的 `FloatingNavigationBar` **整份行为迁移**过来做 demo，验完直接定版。

### 〇、先说许可，这是硬事实

- `chen08209/FlClash` 与它的 UI 子模块 `chen08209/prism_ui` 都是 **GNU GPL v3**（两份 `LICENSE` 各 35,149 字节，全文核对过）。
- 本项目的既有红线是不碰 GPL/AGPL 代码，所以这次**没有搬运任何一行 Dart**。做法是：先把 2139 行 `navigation_dock.dart` 及其 9 个依赖文件（`bar_item_presence.dart` / `goo.dart` / `press_surface.dart` / `press_region.dart` / `shape.dart` / `press_sparkle.dart` / `motion.dart` / `color.dart` / `metrics.dart`）的**行为抽取成规格文档**（`docs/DOCK-MIGRATION-SPEC.md`，926 行 / 68,176 字节，10 章 40 小节，每个常量标明名称、默认值、作用、源码行号），再按规格用 C# 重写。
- 因此产出物是**独立实现**，不是衍生作品；但如果你之后要把本程序对外分发，请自行复核这条边界（规格文档已留档，可完整追溯每个数字的出处）。

### 一、新增：一个纯计算层（可在无 UI 环境下测试）

| 文件 | 行数 | 职责 |
|---|---|---|
| `src\Fb.Core\DockGeometry.cs` | 295 | 所有几何：`DockLayout(span,count)` 给出 pitch/inset/lens、`LensRect`、`HoverRect`、`GlowGeometry`、`RubberBand`、`JellyTarget`、`FlingProjection` |
| `src\Fb.Core\DockSprings.cs` | 424 | 11 组弹簧描述与半隐式欧拉积分器 `DockSpring` |
| `tests\Fb.Tests\DockTests.cs` | 576 | **35 条新断言**（测试总数 77 → 112） |

`Fb.Core` 保持纯类库（**没有**加 `UseWPF`，没有 `System.Windows` 依赖），几何返回值用自定义 `readonly record struct DockRect`，不引 `System.Windows.Rect`——否则会把 `Fb.Cli` 和测试项目一起拖进 WPF 依赖。

**这里有个必须记下来的坑**：半隐式欧拉只把 `dt` 钳到 1/30 是不够的。`_trackSpring` 的 `c/m ≈ 104.7`，帧率 1/60 时阻尼项 `h·c/m ≈ 1.75 > 1`，速度会逐帧翻转并**发散到 1e246**（旧 `Spring.cs` 就是这个毛病，只是没跑到那么极端）。现在实现约束是 `h·ω ≤ 0.25` 且 `h·c/m ≤ 0.25`、每帧最多 16 个子步（1/60 帧下最硬的弹簧只需 4 步），并有断言钉住 `Step(100)` 与 `Step(1/30)` 结果一致。

### 二、新增：渲染与交互层

| 文件 | 行数 | 职责 |
|---|---|---|
| `src\Fb.App\Controls\FloatingDock.cs` | 826 | 控件本体：11 条弹簧、五态状态机、中线吸附命中、每帧只推 `RenderTransform` |
| `src\Fb.App\Controls\FloatingDockItemVisual.cs` | 278 | 单项视觉：**透镜内外两份实例**（规格 §7.1 方案 b） |
| `src\Fb.App\Controls\FloatingDockItem.cs` | 18 | 数据项（标签 + 图标模板） |

**为什么一项要做两份**：Flutter 那边一次 paint 推两层 `ClipPath`，同一棵子树既画在透镜外（灰）又画在透镜内（蓝）。WPF 没有等价物，所以每项实例化两份：`OutsideHost` 用 `CombinedGeometry(Exclude)` 挖掉透镜区域、`InsideHost` 用圆角 `RectangleGeometry` 只留透镜区域，透镜内那份换主题色，等于 `BlendMode.srcIn`。

**迁移过来的交互**（都对得上规格）：

- **悬停**：放大到 1.16 倍（`LensMagnify`），水平磁性吸附 + 0.1、视差 + 0.2，跟手不跟格；
- **按下**：整条轻微收缩，透镜膨胀 `16/434`，选中项图标继续放大；
- **按住选中项**：透镜抬起（`lift → 1`），**上下溢出条外**——这正是用户当初说"框死在 dock 区域内"的那处；
- **换项**：400 ms / bounce 0.15 的弹簧滑过去，透镜沿路有果冻拉伸（`JellyTarget` 由透镜速度与加速度合成）；
- **拖动**：越过 18 px 才算拖，跨项松手**仍然提交**选中项；
- **键盘**：←/→/Home/End；
- **命中**：不按控件矩形算，而是把指针 y 吸附到条中线再求最近项（规格 §1.2 的 `_onSpine`），所以条外侧一点点也能点中。

几何以 `DockLayout(434, 5)` 为准：`pitch = 85.2`、`lens = 93.2`（= pitch + `LensGrowth 8`，静止时比项宽 8，左右各溢出 4）、`inset = 4`。旧实现里写的 85.2/93.2 猜对了 pitch，但透镜增长与抬起逻辑是错的。

### 三、删除：旧 Dock 实现整块退役

- `src\Fb.App\Services\Spring.cs`（150 行）——没有子步切分的旧弹簧，已被 `Fb.Core\DockSprings.cs` 取代，全仓无引用；
- `src\Fb.App\MainWindow.xaml` 里 119 行旧 Dock 区块（`Border x:Name="Dock"` + `DockLens` + 五个 `RadioButton`）→ 换成一行 `<controls:FloatingDock x:Name="Dock" Width="434" Height="84" .../>`，五个图标改写成五个 `DataTemplate` 资源（`DockIcon0`…`DockIcon4`），**图形一个没改**；
- `src\Fb.App\MainWindow.xaml.cs`：删掉 12 个 Dock 常量、14 个字段、12 个方法（`OnDockFrame` / `DockTransformOf` / `MoveDockLens` / `OnDockPressDown` / `OnDockPressUp` / `OnDockLostCapture` / `ReleaseDockPress` / `OnDockChecked` / `OnDockHoverMove` / `OnDockHoverLeave` / `OnContentRendered` / `Saturate`），换成 `BuildDock()` + `AddDockItem()`；页面切换仍走原来的 `SetPage` / `SlidePage`，`FB_UI_START_TAB` / `FB_UI_START_PAGE` 两个环境变量照旧可用。

净效果：`MainWindow.xaml` 227 → **192 行**，`MainWindow.xaml.cs` 25,298 → **13,677 字节**。

### 四、修掉一个"代码看着对、画面是歪的"bug

**现象**：图标和文字在每个项里整体偏左约 10 DIP。

**根因**（是靠探针打出真实布局才找到的，读代码看不出来）：`RadioButton.Width = double.NaN`（Auto）配上自定义精简模板（模板根只有一个 `ContentPresenter`）之后，按钮**不吃父容器的 Stretch**，缩到了内容宽度 **67.2 DIP**，然后在 85.2 宽的项里左对齐；`ContentPresenter` 确实居中了，但它居中的是那个 67.2 的框，于是内容中心落在项中心左边 10 DIP。

```
host  left=4.00  aw=85.20   ← 项宽正确
btn   left=4.00  aw=67.20   ← 按钮缩了，且贴左
cp    left=20.35 aw=34.50   ← 在 67.2 里居中 → 落点不是项中心
```

**改法**：`BuildButton` 增加 `width` 参数，`Width = _pitch`（85.2），按钮等于项宽即可。

**修后像素级复核**（125% 缩放，理论项中心 562.25 物理像素）：五项内容中心实测 562 / 668.5 / 774 / 881.5 / 987.5，偏差 **0 / 0 / −0.5 / +1 / −0.5** 物理像素；首项三个元素同心——透镜 561.5、图标 561.5、文字 560.5。

### 验证

```
build : 0 个警告 0 个错误
test  : 112/112 passed, 0 failed. RESULT: PASS   （77 → 112，新增 35 条 Dock 断言，一条没删）
残留  : src\** 已无 SpringDriver / new Spring( 引用；Fb.Core 无 System.Windows 依赖
```

### 交付

| 项 | 值 |
|---|---|
| exe | 163,015,164 字节（155.5 MB），2026-11-25 23:10:44 |
| SHA256 | `fb8ae2f3b7299aa55c6400e814e3b1074705e2dda8ac334285fbe9167bd7120a` |
| 便携包 | `ForegroundBooster-portable-win-x64.zip`（62.5 MB，内含 exe + SHA256.txt + 如何运行.txt） |
| 验收目录 | `<交付目录>\`（4 件，Verify 五项全 ok） |
| 使用目录 | `<安装目录>\`（部署前备份 `.bak-1218`） |
## v1.2.18 — 2026-11-25（两处「程序替你作主」的收手：不再强钉托盘图标，圆点不再浮符号）

这一版没有新功能，只有两处**删代码**：把两个「程序自作主张、用户管不了」的行为整块拆掉。

### 一、托盘图标不再被强行钉到任务栏可见区

**现象**：你手动把「前台增效器」的托盘图标拖进 `^` 溢出区藏起来，下次开机/重启程序，它又自己跑回可见区了。你的意思是：图标显示还是隐藏，我自己决定。

**根因**：v1.2.4 为了让用户「不觉得程序没启动」，加了一段补偿逻辑（原 `src\Fb.App\Services\TrayService.cs`）：

- 程序创建托盘图标后，写注册表 `HKCU\Control Panel\NotifyIconSettings\<id>\IsPromoted = 1`，把**属于自己 exe 的那一条**强行提升成「固定显示」；
- 因为 explorer 会把刚写的值覆盖回 0，又在启动后 **2 秒、6 秒各补写一次**。

要害在「补写」这一环：它没法区分「这条记录是 explorer 自己覆盖的」和「这是你亲手拖进溢出区留下的选择」——两种情况的落盘结果都是 0，而程序一律当成前者，于是**每次启动都把你的选择抹掉**。

**改法**：整段移除，一行不留 —— `EnsureTrayIconPromoted()` 方法、它的调用点、以及 2 秒 / 6 秒那两个延迟补写块全部删除。`TrayService.cs` 从 **329 行降到 251 行**。

保留的：托盘图标本身（`WinForms.NotifyIcon`）、右键菜单全部 9 项（显示主窗口 / 开启 / 关闭并恢复 / 暂停 30 分钟 / 立即恢复运行 / 打开日志目录 / 打开快照目录 / 退出并恢复 + 3 条分隔线）、双击显示窗口、两条气泡提示、`BuildIcon()`、`Dispose()`。

顺带把自启气泡的文案改准了（`src\Fb.App\Services\TrayService.cs:139-140`）：

```csharp
_icon.BalloonTipText = "这是开机自启。图标在任务栏右下角；如果没看到，点一下 ^ 展开溢出区，"
    + "把图标拖到任务栏就会一直显示。右键图标 → 退出并恢复。";
```

以前那句隐含「程序会替你固定」，现在直说「你自己拖一下就会一直显示」——**行为与文案对齐，图标显示/隐藏从此完全由你掌控。**

### 二、标题栏三个圆点不再悬停浮出符号

**现象**：鼠标移到标题栏那三个圆点（黄 / 绿 / 红）上，圆点里会淡入 `−` / `+` / `×` 三种符号。你的原话是「不需要，看不懂」。

**根因**：v1.2.0 做 macOS 交通灯时，给圆点内部各加了一个「悬停才显形」的符号 `Path`，靠 `IsMouseOver` 的 `DataTrigger` 控制 `Opacity` 淡入淡出。

**改法**：删掉三个符号及其 `DataTrigger`。现在每个 `<Border>` 里只剩一个彩色 `<Ellipse>`（19×19，`#FEBC2E` / `#28C840` / `#FF5F57`，`src\Fb.App\MainWindow.xaml:51,59,67`）。`MainWindow.xaml` 从 **266 行降到 227 行**。

保留的：三个 ToolTip（「最小化窗口」/「最大化 / 还原」/「关闭窗口（最小化到托盘）」）、`ToolTipService.InitialShowDelay="2000"` 的悬停 2 秒延迟、三个点击事件（`OnMinimizeDot` / `OnMaximizeDot` / `OnCloseDot`）、以及底部 Dock 的五个图标 Path —— 一个都没动。

### 验证

```
build : 0 个警告 0 个错误
test  : 77/77 passed, 0 failed. RESULT: PASS
残留  ：src\**（排除 bin/obj，共 102 个源文件）grep IsPromoted / EnsureTrayIconPromoted /
        NotifyIconSettings → 全部 0 命中
        src\Fb.App\MainWindow.xaml grep IsMouseOver → 0 命中；grep DataTrigger → 0 命中
```

残留复核的原始输出：

```text
source files scanned: 102
IsPromoted: 0 hit(s)
EnsureTrayIconPromoted: 0 hit(s)
NotifyIconSettings: 0 hit(s)
MainWindow.xaml lines: 227
DataTrigger count: 0
```

诚实说明：同一个 grep 在 `IsMouseOver` 上另有 **9 处命中，全部在 `src\Fb.App\App.xaml`**（按钮 / 开关 / 下拉框的既有悬停样式，第 154 / 273 / 339 / 392 / 436 / 511 / 552 / 659 / 901 行）。它们与标题栏圆点无关，本次**未改动**。

### 交付

| 项 | 值 |
| --- | --- |
| 版本 | 1.2.18（`Version 1.2.18` / `AssemblyVersion 1.2.18.0` / `FileVersion 1.2.18.0`，`Fb.Core` / `Fb.Cli` / `Fb.App` 三处 csproj 同步） |
| SHA256 | `8279eeb8e789f81429fa72fd40570f2b74bada6a565f9993988d1878324a142b` |
| 大小 | 162,949,628 字节（155.4 MB） |
| 生成时间 | 2026-11-25 20:26:33 |
| 便携 zip | 65,524,873 字节（62.5 MB），三件：`ForegroundBooster.exe` + `SHA256.txt` + `如何运行.txt`（重新打包后的最终字节数；首次打包出的 zip 里还是上一版的 `如何运行.txt`，已用本版文档重打） |
| 交付路径 | `<交付目录>\`（exe + SHA256.txt + 便携 zip + 如何运行.txt；旧版本产物按惯例保留） |
| Verify | `[ok] SHA256 matches SHA256.txt` / `[ok] exactly one .exe` / `[package.ps1] Verify: all checks passed` |

## v1.2.17 — 2026-11-24（内存清理图标重画：把「一排脚」换成三个颗粒）

你说「你这内存条的画的太丑了，至少不能这样一条一条的脚」。原来那个图标是「外框 + 4 条竖条 + 底部 2 个宽方块」，底部两个方块的装配感确实像一排小脚，22 DIP 下还会糊成一条灰带。

### 试过什么、为什么被否

| 方案 | 结果 |
| --- | --- |
| A：2 条横向粗带 + 底部 6 根细金手指 | **否**。金手指还是一排小竖齿，与被删掉的老问题同源；2 条粗带还让图标像电池/汉堡 |
| B/C/D：把金手指改成虚线 | **否**。`DashStyle` 在离屏渲染下没生效，聚成一整条实心块，反而更像底座 |
| E：外框 18×10.2 + 3 颗 4×3.4 颗粒 | 方向对了，但**框偏扁、颗粒贴边**，放进 Dock 比旁边 CPU 芯片矮一截 |
| **F2（定稿）：外框 18×12.6 r2.8 + 3 颗 3.4×3.4 r0.9** | 通过 |

选型是拿离屏渲染做的：24×24 网格按 8× 放大看形状、按 1× 看真实辨识度（候选图 `%TEMP%\fbicon\e3\gridF-big.png` / `gridF-real.png`）。

### 最终几何（`src\Fb.App\MainWindow.xaml:206-217`）

```xml
<Rectangle Width="18" Height="12.6" RadiusX="2.8" RadiusY="2.8"
           VerticalAlignment="Top" Margin="0,5.7,0,0" StrokeThickness="1.9" ... />
<Rectangle Width="3.4" Height="3.4" RadiusX="0.9" RadiusY="0.9"
           HorizontalAlignment="Left" VerticalAlignment="Top" Margin="5.6,10.3,0,0" ... />
<Rectangle Width="3.4" Height="3.4" RadiusX="0.9" RadiusY="0.9" ... Margin="10.3,10.3,0,0" ... />
<Rectangle Width="3.4" Height="3.4" RadiusX="0.9" RadiusY="0.9" ... Margin="15,10.3,0,0" ... />
```

对齐自检：外框垂直中心 `5.7 + 12.6/2 = 12.0`，颗粒垂直中心 `10.3 + 3.4/2 = 12.0`；三颗水平中心 `7.3 / 12.0 / 16.7` 与外框中心 `12.0` 同轴，两端留白各 `1.65`。

`Stroke`/`Fill` 全部沿用 `{Binding Foreground, RelativeSource={RelativeSource AncestorType=RadioButton}}`，跟着 Dock 选中/悬停变色，没有写死任何颜色；`StrokeThickness` 保持 `1.9`，与 CPU 芯片、齿轮一致。

### 顺带核实：你同一批截图里的另外四条反馈，在当前版本上已经是对的

| 你的反馈 | 实测 |
| --- | --- |
| 下面留白多、显得不居中 | `MainView.xaml:11` `Card Padding="26,24"`、`:8` `Margin="28,18,28,118"`；胶囊顶距卡片顶 28 DIP、档位框底距卡片底 21.6 DIP（`v46-current-raw.png`） |
| 档位框太方，和胶囊割裂 | `MainView.xaml:22` `CornerRadius="28"` + `Padding="4"` + 内层 `Height="48"` → 外框高 56 = 2×28，是完整 pill（`v49-tier-corner.png` 6 倍放大） |
| 按钮突出、没对齐 | 红点右缘 `x≈1534`、卡片右缘 `x≈1540`（`v49-title-buttons.png` 5 倍放大） |
| 滚动条突出 | 五个 View 全是 `VerticalScrollBarVisibility="Hidden"`，窗口右缘 `x=1530–1573` 是纯底色（`v47-scrollbar-zoom.png`） |

那三张截图拍的是更早版本（Dock 首项还是房子图标、胶囊是两行、档位框偏方、右侧有滚动条），这些在 v1.2.9–v1.2.15 里已经陆续修掉。

### 验证

```
build : 0 个警告 0 个错误
test  : 77/77 passed, RESULT: PASS
真机：docs/screenshots/v51-dock-row.png（Dock 整条）、v51-dock1-mem.png（新图标 4 倍放大）
```

### 交付

| 项 | 值 |
| --- | --- |
| SHA256 | `62797d7a7fa2758c83d5295a277c8db172ddb95b3bb572f8f43668d7575d9e5c` |
| 大小 | 162,957,820 字节（155.4 MB） |
| 生成时间 | 2026-11-24 23:39:41 |
| 便携 zip | 65,529,506 字节（62.5 MB） |

（中间打过一次 v1.2.16，是「框 18×10.2 + 3 颗 4×3.4」那一版，没交付就被 F2 取代，未单独发布。）

## v1.2.15 — 2026-11-24（底部两个角是直角：给窗口外壳加真正的圆角裁剪）

你指着截图问「为什么这里的圆角没有处理？」—— 顶部两个角是圆的，底部两个角是直角。

### 为什么会这样

v1.2.14 把圆角交给 `MainWindow.xaml:26` 那层 `Border x:Name="ShellRoot" CornerRadius="20" ClipToBounds="True"` 来画。但 **WPF 的 `ClipToBounds` 只做边界框的矩形裁剪，它根本不认 `CornerRadius`** —— 它裁的是 `(0,0,w,h)` 这个矩形，不是圆角矩形。

于是圆角外侧露出什么颜色，完全取决于**谁在圆角区域上画了东西**：

- 顶部正常：标题栏那层 `Grid` 没有背景，圆角外面什么都没有，露出的是 ShellRoot 自己按圆角绘制的 `Background`。
- 底部坏掉：`MainWindow.xaml:133` 那块「底部渐变遮罩」`Height="138"`、`VerticalAlignment="Bottom"`、铺满整宽，它的 `LinearGradientBrush` 最后一个色标是 `#FF07080A`（**完全不透明**）。它把窗口底边整条填实，自然把两个角的直角区域也一起填满了 —— 截图里那两角的颜色正是 `#07080A`。

顺带确认：这次跟 v1.2.9 那套 `SetWindowRgn` 无关，`WindowShape.Apply` 在分层窗口下第一行就 `return` 了，圆角从那时起就纯由 ShellRoot 绘制。

### 改法

给 ShellRoot 挂真正的圆角裁剪几何（`src\Fb.App\MainWindow.xaml.cs:330` 的 `UpdateShellClip()`）：

```csharp
var r = ShellRoot.CornerRadius.TopLeft;                       // 20，与 App.xaml 的 Card 一致
ShellRoot.Clip = new RectangleGeometry(new Rect(0, 0, w, h), r, r);
```

三处调用点，少一个就会露洞：

1. `Loaded` 里首次布局完成之后（`MainWindow.xaml.cs:140`）—— 这之前 `ActualWidth/Height` 还是 0，算不出几何。
2. `ShellRoot.SizeChanged`（`:148`）—— 窗口拉伸时只有 ShellRoot 的尺寸是真的。
3. `StateChanged`（`:158`）—— 最大化会把 `CornerRadius` 归零、还原再置回 20，**但尺寸通常没变、不会触发 `SizeChanged`**；不在这里重算，就会「最大化后仍按旧几何裁、还原后又剩直角」。

`ClipToBounds="True"` 保留（与 `Clip` 几何求交，无害），`AllowsTransparency` 一行没动。

### 验证

```
build : 0 个警告 0 个错误
test  : 77/77 passed, RESULT: PASS
非最大化：docs/screenshots/v41-corner-fixed.png（整窗 + 28px 外围）
          左下角放大 3 倍 v42-corner-bl.png / 右下角 v42-corner-br.png —— 弧线外侧透出壁纸与任务栏
顶部     ：v42-corner-tl.png —— 与改动前一致，没有被裁出缺口
最大化   ：v43-maximized.png + v44-max-bl/br.png —— 四角无圆角（CornerRadius 归零 → Clip=null）
还原往返 ：v45-restored-bl.png / v45-restored-br.png —— 圆角正常恢复（这条最容易漏，专门验了）
Dock     ：未受影响。Dock 底边距窗口底 28 DIP，向下阴影 ≈ 10 深度 + 16 半模糊 = 26 < 28；
           且 434 宽居中，最小窗宽 980 时左右各余 273 DIP，压根进不了 20 DIP 的圆角区。
```

顺带排查了同类隐患：全部 view 的根元素都是 `Background="Transparent"`，其余不透明块都带 Margin/CornerRadius，不贴窗口边；`DockBrush`(#E62B2D30) 半透明且离四边数百 DIP。**没有第二处需要一并裁的遮罩**。

### 交付

| 项 | 值 |
|---|---|
| 版本 | 1.2.15 |
| SHA256 | `f9c1140f2ba20d5aba25733f8219306a32856e2f37b4c9c9a01e0aaff90c1dc2` |
| 大小 | 162,957,820 B（155.4 MB） |
| 打包时间 | 2026-11-24 23:13:56 |
| build / test | 0 警告 0 错误 / 77 通过 0 失败 |

---

## v1.2.14 — 2026-11-24（窗口圆角的锯齿感：改用分层窗口抗锯齿 + Dock 停手就停渲染）

你说「窗口圆角的锯齿感有点重」。

### 为什么会有锯齿

v1.2.9 起窗口圆角是 `SetWindowRgn` + `CreateRoundRectRgn` 裁出来的：**区域裁剪是 1 位掩码，非黑即白，没有抗锯齿**。20 DIP 的弧边在 150% 缩放下就是一层层 1px 的硬阶梯，深色窗口压在亮壁纸上尤其刺眼。当时的注释里我自己写过这个代价（「比内外弧度不一致好受」），但真看起来确实不行。

### 改法：分层窗口

- `MainWindow.xaml` 加 `AllowsTransparency="True"` + `Background="Transparent"`，最外层包一层 `Border x:Name="ShellRoot" CornerRadius="20" Background="{StaticResource WindowBrush}" ClipToBounds="True"`。
- 这样圆角由 WPF 按 **per-pixel alpha** 合成，边缘是抗锯齿的平滑弧线，且弧度与内层卡片严格一致（都是 20）。
- `WindowShape.Apply` 开头加 `if (window.AllowsTransparency) return;`：分层窗口下**不能再叠一层 1 位区域**（那正是锯齿来源），也无需关掉系统圆角（系统不给分层窗口加圆角）。旧路径完整保留，只作为回退。
- 最大化时 `StateChanged` 把 `ShellRoot.CornerRadius` 归零，否则四角会透出桌面。

### 顺带修的：空闲时不再空转渲染

换成软件渲染后测到空闲 CPU **7.49%（单核）**。根因是 `SpringDriver` 挂在 `CompositionTarget.Rendering` 上、启动后从不停止，Dock 静止时也在每帧跑一遍。现在 `OnDockFrame` 末尾判断**所有弹簧都静止就 `Stop()`**，任何交互再 `Start()`。改后空闲 **0.10%（单核）**，工作集 201 MB。

同时把 `_itemParallax` 的 `restEpsilon` 从默认 0.05 项（= 4.3 px）收紧到 0.005 项（= 0.43 px）—— 否则磁性吸附会停在半路（最大值本身才 4.3 px）。

### 验证

```
build : 0 个警告 0 个错误
test  : 77/77 passed, RESULT: PASS
空闲  : cpu 0.10 % of one core, ws 201 MB（分层窗口前为 7.49%）
圆角  : docs/screenshots/v39-corner-antialiased.png（右上角放大 3 倍，弧边为渐变过渡而非阶梯）
交互  : 按下「CPU 拓扑」→ docs/screenshots/v40-dock-press-zoom.png（放大 3 倍，高亮块溢出 Dock 上下边界）
```

### 遗留权衡（说清楚，不藏）

分层窗口让整窗走软件渲染，**文字从 ClearType 子像素退化为灰度抗锯齿**。在这台 150% 缩放的 2K 屏上看不出差别（截图里正文清晰度与之前一致），但如果你以后觉得字发虚，可以去掉 `AllowsTransparency` 换回区域裁剪——代价就是圆角重新出现阶梯。

### 交付

| 项 | 值 |
|---|---|
| 版本 | 1.2.14（`1.2.14.0`） |
| exe | 162,957,820 bytes（155.4 MB） |
| SHA256 | `84d76b1f21446511d90084ebd5974341a10abe8b239ca84c43d84cf07a2f8951` |
| 时间 | 2026-11-24 22:16:11 |
| 交付位置 | `<交付目录>\` |
| 使用位置 | `<安装目录>\ForegroundBooster.exe`（旧版备份 `.bak-1213`） |

## v1.2.13 — 2026-11-24（悬浮 Dock 按 FlClash 同款复刻：透镜溢出、悬停放大、磁性吸附、拿起果冻、页面滑动）

按你的要求把悬浮 Dock 换成 [FlClash](https://github.com/chen08209/FlClash) 的同款设计，**不做它的「液体玻璃」层**，并把「主控制」的小房子图标换成它的 **dashboard（控制台）** 四宫格。尺寸、弹簧、算法逐项对照见 **`docs/DOCK-FLCLASH.md`**。

### 第一版为什么「不够灵动」（你的原话：有点糙、被框死在 dock 区域内）

1. **透镜被 Clip 框死** —— 我在 Dock 外层写了 `Border.Clip`（`Rect="0,0,434,68"`）。FlClash 的透镜在「拿起」时四边各长出 8，**本来就要溢出 bar**，被 Clip 一裁就变成「在框里挤」。
2. **只有换项滑动，没有悬停反馈** —— 缺 `_hoverSwell`（悬停放大）与 `_hoverMagnet`（磁性吸附）。
3. **按住没有「拿起」** —— 只放大了整条 bar，没放大被按住的那一项。
4. **页面切换做成淡入淡出** —— 因为 5 个视图的 `Visibility` 还绑在 `PageIndex` 转换器上，两页永不同时可见，于是只能渐变。

### 改了什么

1. **删掉 Dock 外层的 `Border.Clip`**，让透镜与「拿起」的项可以溢出边界。
2. **新增 `src/Fb.App/Services/Spring.cs`**：半隐式欧拉弹簧（`a = -ω²x - 2ζωv`，`dt` 钳 1/30 秒）+ `SpringDriver`（挂 `CompositionTarget.Rendering`，每帧只推 `TranslateTransform`/`ScaleTransform`，绝不改布局 —— v1.2.7 平滑滚动的教训）。
3. **透镜**：位置 `i × 85.2`（首尾贴住两端）；`growth = 8 × 2 × lift`；速度越快横向拉得越开、纵向压得越扁（`stretch = 0.2 × saturate(v/3)`），停下弹回。
4. **悬停**：`position = (x - 8)/85.2 - 0.5` 反解出光标在第几项；命中项 `lift → 0.4`（放大 5%）；`dx = (position - i) × 0.1 × 85.2` 做磁性偏移（最多 ±4.3px）；透镜在光标落在选中项上时也跟着偏（`lean = 0.2`）。
5. **按下 = 拿起**：命中项 `lift → 1`（放大 12.5%，68 → 76.5，上下各溢出 4.25）、高亮块提亮到 `#33FFFFFF`、图标与文字变主题蓝；整条 bar 同时膨胀 3.69%；**松开后等透镜滑到位才落下**（`_dropPending`），否则「拿起→放回」会断成两截。
6. **选项卡滑动**：5 个视图的 `Visibility` 改由代码管理；`SlidePage` 让旧页朝反方向滑出并淡出（240ms / 200ms）、新页从侧边滑入（280ms `CubicEase.EaseOut`），幅度 = 内容区宽度 × 16%。
7. **主控制图标**换成 dashboard 四宫格（四个 `Rectangle RadiusX/Y=2`，左上高、右上矮、左下矮、右下高，`Fill` 绑 `Foreground` 所以会被选中/按下染色）。
8. Dock 圆角 20 → **34**（= 68/2 全圆，对应 FlClash 的 `AppShape.full`），去掉描边（它的非玻璃模式只有填充 + 阴影）；`DockItem` 82×60 → **85.2×68**，高亮块 `CornerRadius` 26、去掉上下 3px 内缩。
9. 修一个真实崩溃点：`LostMouseCapture` 的委托是 `MouseEventHandler`、`PreviewMouseLeftButtonUp` 是 `MouseButtonEventHandler`，共用一个方法会 `CS0123`，必须拆成两个签名。

### 验证（真机，受控作用域 `FB_UI_ONLY_PIDS`）

```
build   : 0 个警告 0 个错误
test    : 77/77 passed, RESULT: PASS
handler : 只碰自建 helper（日志 cmd / 30648 四字段均「已压制」），explorer、GUI 自身未被动
```

截图（`docs/screenshots/`，用屏幕抓取而非 `PrintWindow` —— 后者在这种自裁圆角窗口上会返回空白图）：

- `v38-main-dock-idle.png` —— 静止态：全圆角胶囊、透镜贴在第 1 项
- `v35-dock-hover.png` —— 悬停「内存清理」：该项放大、高亮块出现、透镜不变
- `v36-dock-press.png` —— 按住「内存清理」：**高亮块明显变高并溢出 Dock 上下边界**、图标与文字变蓝、整条 bar 膨胀
- `v37-dock-slide.png` —— 点「电源」瞬间：旧页（内存清理）向左滑出淡出、新页（电源）从右侧滑入，两页叠影

### 已知限制

1. 拖拽（`_pull` / 过度拖拽回弹）没做 —— FlClash 里那是给 iOS 手势用的，桌面鼠标拖动切换没有实际意义。
2. 「液体玻璃」按要求不做：透镜是 `#26FFFFFF` 的纯色半透明，没有模糊采样与色散边。
3 . 磁性偏移只有 ±4.3px，鼠标移动很快时肉眼看不出——与 FlClash 幅度一致，不是没生效。

### 交付

| 项 | 值 |
|---|---|
| 版本 | 1.2.13（`1.2.13.0`） |
| exe | 162,953,724 bytes（155.4 MB） |
| SHA256 | `d22b7e1296c70e030cfda012725ef46a636bfd312d5b1c9a3013229598aa922e` |
| 时间 | 2026-11-24 22:03:28 |
| 交付位置 | `<交付目录>\`（只是验收位置） |
| 使用位置 | `<安装目录>\ForegroundBooster.exe`（旧版备份 `.bak-1212`） |

## v1.2.12 — 2026-11-24（修一个自己引入的回归：点了开关按钮文字不刷新，看起来像「点不启动」）

用户报「奇怪，为什么现在我点击启动不了」。

### 真相

v1.2.10 按「不要重复文字」的要求把 EngineHost.Start 成功后的 RaiseStatus("已开启：X档") 删掉了 ——
而 EngineHost 只有 StatusChanged 这一个事件，主控制页的按钮文字（PowerButtonText）正是靠它
触发 RefreshState() 刷新的。删掉之后：引擎确实开起来了（日志有 engine-start、后台被压制），
但**按钮文字停在「已关闭 · 点击开启」**，看起来就是没点上。用户于是再点一下，这一下是「关闭」，
把刚开起来的引擎关掉 —— 日志里留下五对「开 → 1 秒 → 关」的记录，完全对得上。

### 改了什么

1. ToggleAsync / ResumeFromMemoryAsync 成功分支**显式调用 RefreshState()**，不再依赖那条被删掉的 RaiseStatus。
2. 开启成功给一条**一次性**状态（6 秒后自动消失）：「已开启：标准档 · 已压制 N 项后台进程」。
   一次性确认不算常驻重复，也不与页面最下方的黄色横幅重复。
3. 关闭成功同样给一次性提示「已关闭：所有改动已恢复到原状」。
4. **防误触**：开启成功后 3 秒内，再点「关闭」方向的点击直接忽略（ToggleGuardSeconds = 3）。
   实测手点的犹豫期是 1~2 秒，取 3 秒覆盖。
5. 程序自己按记忆自动开启（uto-resume）时也走同样的刷新与提示，并同样进入守卫期 ——
   否则「程序替我开了、我以为是没开、去点一下」正好把它关掉。

### 验证（真机，受控作用域 FB_UI_ONLY_PIDS）

`
1) BEFORE     = 已关闭 · 点击开启
2) 点一次     = 已开启 · 标准档 · 点击关闭并恢复        (+1.7s)
3) 3 秒内连点 = 已开启 · 标准档 · 点击关闭并恢复        (+3.3s)  ← 被忽略，没被关掉
4) 过守卫期再点关闭 → 已关闭 · 点击开启
日志：1 次 engine-start、1 次 engine-stop（那次连点没有产生任何日志）
`

uild.ps1 -Target Build 0 警告 0 错误；-Target Test **77/77 passed**。

### 交付

| 项目 | 值 |
|---|---|
| 版本 | 1.2.12（FileVersion 1.2.12.0）|
| 文件 | `<交付目录>\ForegroundBooster.exe`，162,933,244 字节（155.4 MB）|
| SHA256 | `90a7bce5fbd2e906f617a1b3c153df6219291ed9f895f05753172163690ce341` |
| 使用目录 | `<安装目录>\ForegroundBooster.exe`（旧版备份 `ForegroundBooster.exe.bak-1211`）|

> 注：1.2.11 只在本地打过一次，随后就查到按钮不刷新的根因，故并入 1.2.12 一起交付，未单独对外。
## v1.2.10 — 2026-11-24（把重复的状态文字收干净：档位并进胶囊主文案）

用户看完 v1.2.9 的截图又反馈了两轮：胶囊下方的「已开启：标准档」和页面中间那串
「恢复结果：恢复 X / Y 项…」都是同一件事重复说了两遍（横幅在最下面本来就看得见），
而且胶囊里的档位副行和主文案字号不一致。

### 改了什么

1. **档位并进胶囊主文案**：`CapsuleToggle` 模板里的 `StackPanel` + `SubLabel` 副行撤回到
   单个 `ContentPresenter`；`MainViewModel.PowerButtonText` 改为
   `"已开启 · " + TierShortText + " · 点击关闭并恢复"` —— 档位与主文案在同一个 `TextBlock`、
   同字号（19）、同 `SemiBold`，即用户要的「同一行、字体格式相同、放在『已开启』后面」。
2. **删掉胶囊下方那条重复状态**：`EngineHost.Start` 开启成功后不再 `RaiseStatus("已开启：X档")`。
3. **恢复结果不在档位下面重复**：恢复汇总处 `StatusText = RecoveryBanner` 改成
   `StatusText = string.Empty`。横幅本身**保留** —— 黄色横幅仍在页面最下方（表格之后），
   只是不再把同一段话往页面中间再抛一遍。

### 验证

`build.ps1 -Target Build` 0 警告 0 错误；`-Target Test` **77/77 passed, RESULT: PASS**。
实机截图 `docs/screenshots/v31-main-on.png`：胶囊一行「已开启 · 标准档 · 点击关闭并恢复」，
档位选择器下方没有任何文字，最下方黄色横幅照旧显示恢复明细。

### 交付

| 项目 | 值 |
|---|---|
| 版本 | 1.2.10（`FileVersion 1.2.10.0`）|
| 文件 | `<交付目录>\ForegroundBooster.exe`，162,929,148 字节（155.4 MB）|
| SHA256 | `0ce8fab0e3f274b8ad40f61db66a7c2dc772012eeb45f947b9b3d423fbacd867` |
| 时间 | 2026-11-24 20:32:07 |
| 使用目录 | `<安装目录>\ForegroundBooster.exe`（旧版备份 `ForegroundBooster.exe.bak-129`）|

## v1.2.9 — 2026-11-24（界面返工：档位进胶囊、标题栏重排、外框圆角与卡片统一、恢复默认选项）

用户一次提了 12 项（附 5 张标注截图），随后又就细节连续三轮反馈。逐条落地如下。

### 按需求改的（①–⑤⑧⑨）

1. **去掉开关下面的冗余描述**，档位提示挪进胶囊内部：`CapsuleToggle` 模板里单行
   `ContentPresenter` 换成 `StackPanel`，下挂一行 `SubLabel`（12.5px、0.78 透明度）绑
   `MainViewModel.TierShortText`（「轻度档 / 标准档 / 重任务档」）。主控制页随之删掉
   「运行中 / 档位：X」三行文字块。
2. **档位挪到胶囊下面**，做成与胶囊同宽的圆角分段控件（外层 `CornerRadius=28`、
   内部 `SegmentRadio` 的 `Seg` `CornerRadius=24`，都是半高，和胶囊 `38/76` 同一套比例）。
3. **「运行中改档位不会立刻切换」不再常驻**：`TierHint` 改成有条件返回 ——
   只有「引擎开着、且选的档位与正在跑的档位不同」时才提示，并直接给出做法
   （「先点开关『关闭并恢复』，再开一次」）。
4. **标题栏重排**：标题移到最左、`FontSize=13.5`、`FontWeight=SemiBold`，与右侧三个圆点
   同一水平中线；三个按钮移到最右、顺序改为 最小化(黄) → 最大化(绿) → 关闭(红，最外侧)。
   标题条 `Grid` 去掉固定 `Height`、改 `Margin="28,8,28,0"`：窗口顶端有一圈系统边框算在客户区
   之外，不留白的话按钮视觉上会贴顶。像素实测：圆点中心 y=34、标题中心 y=34，完全对齐。
5. **黄色恢复横幅移到页面最下面**（表格卡之后），不再压在开关卡上方。
6. **底部渐变遮罩加高**：`Height 104 → 138`（约等于半个 Dock 高）。
7. **Dock 的「内存清理」图标重画**：原来的两支「笔」看不出是内存，改成横置内存条 ——
   外框 `Rectangle 18×12 / RadiusX 2.4 / Stroke 1.9` + 4 颗竖颗粒 + 底部两条带缺口的粗横带，
   与 CPU / 设置图标的 1.9 描边线性风格统一。
8. **设置页「开机自启动」旁新增排查提醒卡**（「开机没自启？先查这两条」）：
   ① exe 属性→兼容性里勾了「以管理员身份运行」会在登录时弹 UAC，人不在等于没自启；
   ② 安装目录含中文/全角字符会让计划任务按 ANSI 代码页解析失败（本机实测 `0x80070002`）。

### 新增功能（⑦）

9. **设置页「恢复默认选项」**（「工作集修剪」卡之后）：二次确认后把内存清理六项恢复默认
   （阈值 95% / 间隔 240 分钟 / 三个开关全开 / 300MB / 空闲 5 分钟 / CPU 60%）、日志级别回 `Info`，
   **不动**白名单、开机自启设置、记忆的运行档位、电源方案。实测 `ui.logLevel` 由 `Error` → `Info`。

### 外观返工（用户三轮反馈）

10. **开关卡下方留白过多**：根因是 `StatusText` 空串时仍占一整行高 —— 加
    `Visibility="{Binding StatusText, Converter={StaticResource EmptyToCollapsed}}"`，空就不占位。
    同时 `ToggleAsync` / `ResumeFromMemoryAsync` / 冷却结束主动清空状态文字（成功不再留一句话）。
11. **档位框「太方」**：容器 `CornerRadius 14 → 28`、内部 `Seg 22 → 24`。
12. **内存条图标「一条一条的脚」太丑**：金手指从 5 根细竖线改成 2 条带缺口的粗横带。
13. **三个圆点比卡片右缘更靠右（没对齐）**：根因是页面 `ScrollViewer` 用
    `VerticalScrollBarVisibility="Auto"`，滚动条出现时内容区缩窄 17px，卡片右缘相对窗口外移。
    先试「常显滚动条 + 标题栏右边距 45」，用户随即指出**滚动条本身也突出、不好看** →
    最终五个 View 统一 `VerticalScrollBarVisibility="Hidden"`（可滚，不出条），
    标题栏恢复 `Margin="28,0,28,0"`，内容区不吃滚动条宽度，按钮与卡片右缘严格对齐。
14. **外框圆角与卡片弧度不一致**：Win11 给无边框窗口自动加的圆角是**固定半径**（约 8 DIP），
    API 只提供 DONOTROUND / ROUND / ROUNDSMALL 三档，改不了半径。
    新增 `src\Fb.App\Services\WindowShape.cs`：`DwmSetWindowAttribute(33, DWMWCP_DONOTROUND)`
    关掉系统圆角，再 `SetWindowRgn(CreateRoundRectRgn(...))` 按卡片半径 20 DIP 自裁区域，
    在 `Loaded / SizeChanged / StateChanged` 时重算，最大化时清除区域（否则四角缺口）。
    代价是边缘无抗锯齿（要彻底消除只能改分层窗口，代价是整窗软件渲染 + 文字变灰度子像素，
    对常看文字的工具软件不划算，注释里写明了取舍）。
15. **悬停提示延迟 2 秒**：三个窗口按钮的 `ToolTipService.InitialShowDelay` 120ms → **2000ms**。

### 不改的（⑥）

16. 用户问「Process Lasso 那种『某进程改不动 → 反复重试』的死循环我们会不会有」——**不会**，
    已核代码：`ActionApplier` 先读当前值，已是目标值就返回 `already-target` 直接跳过、不写；
    读失败（access-denied）记一次 skip 就返回，不重试；写入只发生在**前台切换时的新旧两个进程**上
    （不是每轮扫全机 369 个）；skip 记录按 `(pid, 字段, 原因)` 每会话只记一次。
    故不需要任何退避机制。

### 交付

| 项 | 值 |
| --- | --- |
| 版本 | 1.2.9（`FileVersion 1.2.9.0`） |
| 交付目录 | `<交付目录>\ForegroundBooster.exe` |
| 使用位置 | `<安装目录>\ForegroundBooster.exe`（旧版备份 `.bak-128`） |
| 体积 | 162,929,141 字节（155.4 MB） |
| SHA256 | `f6f88b8c507870bb04ab753f531842cbe5896b563570f5ccd133beb886d674ab` |
| 打包时间 | 2026-11-24 20:19:25 |
| 单元测试 | 77/77 通过 |
| 测试矩阵 | 30 条：通过 21 / 未执行 8 / 部分通过 1 |

## v1.2.8 — 2026-11-24（管理员权限自启档：勾了「以管理员身份运行」也能开机自启）

用户反馈（附 exe 属性→兼容性截图）：「我还有发现，如果是勾选了以管理员身份运行，那么就不会开机自启动了」，随后选定 B 方案（做管理员自启）。

### 根因

勾选「以管理员身份运行」会按 exe 完整路径写进
`HKCU\Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers`（值形如 `~ RUNASADMIN`）。
`explorer.exe` 拉起注册表 Run 项和启动文件夹快捷方式前会查这张表并要求提权 ——
**登录时人不在电脑前，没人点 UAC，等于没自启**；而当时的登录计划任务用
`TASK_RUNLEVEL_LUA`（最低权限），exe 却被要求提权，两边对不上也起不来。三条通道全废。

### 改动

1. `ShellServices.TrySetAutoStart(enabled, out message, runAsAdmin = false)` 新增档位参数。
   **管理员档**只写登录计划任务，并删掉 Run 项与启动文件夹快捷方式（那两条会弹 UAC）。
2. **顺序**：管理员档下**先**建最高权限任务，**成功之后**才清另外两条。反过来的话，
   一旦建任务失败（典型：当前不是管理员 → `0x80070005`），用户原有的自启就被凭空删掉了。
   本机实测过这个坑，故写死在代码注释里。
3. `TryInstallLogonTask` 新增 `runAsAdmin` 参数，`definition.Principal.RunLevel = runAsAdmin ? 1 : 0;`
   （`1 = TASK_RUNLEVEL_HIGHEST`：登录时由 Task Scheduler 直接发高权限令牌，**不弹 UAC**）。
4. 新增 `ShellServices.QueryLogonTaskRunLevel()`（读 `Definition.Principal.RunLevel`），
   用于发现「档位改成管理员、任务还是旧权限」的漂移。
5. `RepairAutoStartIfNeeded(bool runAsAdmin = false)` 按档位分支：管理员档只校验计划任务
   （路径 + `RunLevel == 1`），普通档仍是三处各自比对。
6. `UiSettings.AutoStartRunAsAdmin`（`config.json` 的 `ui.autoStartRunAsAdmin`，默认 false）。
7. 设置页「启动与权限」新增 CheckBox「以管理员权限自启（登录时静默提权，不弹 UAC）」+ 说明；
   新增 `AutoStartStatus` 在卡内显示最近一次操作结果（以前失败信息落在白名单卡里，用户看不到）。

### 实测（本机，非管理员）

- 勾选管理员档 → 建任务被拒 → **ToggleState 自动回滚为 Off**，卡内显示：
  「设为「以管理员权限自启」失败：已有同名计划任务由管理员创建，当前权限改不了。用「以管理员重新启动」再打开一次设置页开关即可永久修好（重建时会把控制权交回当前用户）。原始错误：拒绝访问。 (0x80070005 (E_ACCESSDENIED))。需要先「以管理员重新启动」，再打开这个开关。原来的自启设置没有改动。」
- 失败后三通道原样保留：`run = "<安装目录>\ForegroundBooster.exe" --autostart`、
  `lnk exists = True`、`task = <安装目录>\ForegroundBooster.exe runlevel=Limited`。
- 顺手修复：本次测试用 PowerShell 往返改 config.json 时，把 `powerScheme.installedName`
  的中文名按 GBK 读写坏了（`U+6D94 U+71BB …`），已改回「也许可能非常好用」并核对与
  `powercfg /list` 里 `946d891b-…` 的方案名一致。**教训：读写 config.json 必须显式用
  `[System.Text.Encoding]::UTF8` / `UTF8Encoding($false)`，不能用 pwsh 5.1 默认编码。**

### 成功路径补测（2026-11-24 11:51–11:54，DSH 以管理员身份运行）

用户手动给 DSH 提权后复测同一条流程，**成功路径验证通过**（详细原文见 `TEST-MATRIX.md` 第 28 条）：

```
admin-cb before = Off  →  after = On            # 不再回滚
卡内提示：已设为「以管理员权限自启」（路径：<安装目录>\ForegroundBooster.exe）：
登录计划任务 ✓（最高权限、不弹 UAC）；已移除注册表 Run 项与启动文件夹快捷方式…

task: action = <安装目录>\ForegroundBooster.exe --autostart
      runlevel = Highest        # TASK_RUNLEVEL_HIGHEST
      userid = %USERNAME%   logontype = Interactive   trigger = PT20S   state = Ready
run value = (已删除)     lnk = False                     # 另两条按设计清空
ACL: %COMPUTERNAME%\%USERNAME% | Allow | FullControl              # SDDL 生效，控制权已交回用户
config: autoStartRunAsAdmin = True

schtasks /run → pid=25180  cmd="… --autostart"  MainWindowHandle=0  Responding=True
令牌检查 elevated=YES（管理员令牌）  Last Result = 267009 (0x41301 = 正在运行)
```

同时清掉了孤儿 `~ RUNASADMIN` 记录（指向已删除的桌面副本
`%USERPROFILE%\Desktop\一些工具\前台增效器\ForegroundBooster.exe`）。

### 已知限制

- 「登录时静默提权」是通过手动 `schtasks /run` 验证的；**真实登录场景仍需用户重启一次确认**
  托盘图标出现（此时 Run 项与 lnk 已被程序删除，属预期）。
- 若把「以管理员权限自启」关掉，会退回普通档：重建最低权限任务并恢复 Run 项与快捷方式。
- 本机 `ui.logLevel` 现为 `Error`，`event=app-start` 属 Info 级会被过滤 —— 排查自启是否执行时
  需先把级别调到 Info 以上，否则日志里看不到记录（易误判为「没启动」）。

### 交付

- `<交付目录>\ForegroundBooster.exe` v1.2.8，162,920,949 字节（155.4 MB）
- `SHA256 = 11b098ae71640483adcce28206de774cb6521c6f1d8c665f39b69c34628de325`
- 使用目录 `<安装目录>\ForegroundBooster.exe` 已同步（旧版备份 `.bak-127`）
- 测试矩阵 28 条：20 通过 / 8 未执行 / 0 不通过

## v1.2.7 — 2026-11-24（回滚平滑滚动：实测手感更差）

用户反馈：「你这鼠标滚轮滑动还不如不改呢，现在连正常滚轮滑动都是一抽一抽的」

### 结论：v1.2.6 的平滑滚动实现不合格，整块移除

- `src\Fb.App\Services\SmoothScroll.cs` 已删除；5 个 View 的 `xmlns:sv` 与
  `sv:SmoothScroll.IsEnabled="True"` 全部移除。滚轮行为回到 WPF 原生。

### 为什么那一版会「抽」

1. `AnimatedOffset` 的 `PropertyChanged` 回调里每帧调 `ScrollViewer.ScrollToVerticalOffset()`，
   等于**每帧触发一次布局与渲染**。本程序页面里有毛玻璃卡片、`DropShadowEffect`、`DataGrid`、
   圆角 `Clip`，单帧成本本来就高，60 fps 下必然掉帧。
2. 连续滚动时每个 `PreviewMouseWheel` 都新建动画并从「当前视觉偏移」重新起步（190 ms 没走完
   就被下一个事件打断），节奏被反复重置，观感就是一顿一顿。
3. `FillBehavior = HoldEnd` + `Completed` 里先 `BeginAnimation(null)` 再 `SetValue`，
   中间会有一帧基值回弹，末尾轻跳一下。

### 教训

WPF 的平滑滚动不是加个缓动就完事：稳的做法是动画只改 `RenderTransform`（纯合成层，
不触发布局），动画结束后一次性 `ScrollToVerticalOffset` 并把位移清零；同时还要处理边界、
hit-test、内层可滚动控件。复杂度远超这个细节本身的价值。
**没把握做对的地方，宁可保持原生行为。**

### 交付

| 项 | 值 |
|---|---|
| 版本 | 1.2.7（`FileVersion 1.2.7.0`） |
| exe | 162,912,757 字节（155.4 MB） |
| SHA256 | `616a2c014854bf14267898bca21ff960ca6be3014ebc43d8775eb7246f55bc6b` |
| 时间 | 2026-11-24 09:02:49 |
| 单元测试 | 77/77 通过 |

v1.2.6 的其余改动（中文路径警告、开关居中排版、计划任务 ACL 与陈旧检测、只修坏的那条通道）
全部保留。

## v1.2.6 — 2026-11-24（中文路径警告 + 开关居中排版 + 平滑滚动 + 计划任务 ACL 修复）

### 用户提的三件事

「我自己有发现，安装路径不能有中文，我挪到 "<安装目录>" 之后可以正常开机自启动，
你也把这个提醒写进设置里面提醒。另外开启按钮你得挪到居中，文字你也要合适的合理排版。
还有给页面鼠标滑动添加一个平滑滑动」

### 中文路径：确认是真凶

- `<交付目录>` 含中文 → `-match '[^\x00-\x7F]'` = True；`<安装目录>` = False。
- 计划任务 `ForegroundBooster-AutoStart` 当时仍指旧桌面中文路径，
  `LastTaskResult = -2147024894`（即 `0x80070002` ERROR_FILE_NOT_FOUND），每次登录都失败。
- 根因：登录计划任务与启动文件夹快捷方式由系统按 ANSI 代码页解析路径，中文目录找不到程序。
  与我早前 `FbAutostartTrace.cmd` 在中文路径下报 `EXE-MISSING` 完全同源。

### 改了什么

- **设置页新增安装位置提示**：`SettingsViewModel.InstallDirText` 显示 `Environment.ProcessPath`
  所在目录；含非 ASCII 字符时才显示橙色警告（`HasInstallPathWarning` → `InstallPathWarning`），
  说明后果与建议（纯英文、无空格目录），并说明挪过去运行一次自启路径会自动跟上。
  纯英文路径下**不显示**这条警告。
- **`RepairAutoStartIfNeeded` 改为三处各自比对、只修坏的那条**：新增
  `ShellServices.QueryStartupShortcutTarget()` 读 lnk 的 `TargetPath`；Run 值 / lnk / 计划任务
  逐项与当前 exe 比对，任一不符才动手；只有计划任务坏时单独 `TryInstallLogonTask`，
  不再为了修一条去重写另外两条（也就不会连带再撞一次 `0x80070005`）。
  新增 `event=autostart-check exe=… task=… lnk=… run=… mismatch=…` 调试日志。
- **计划任务 ACL 修复（`BuildTaskSddl`）**：`RegisterTaskDefinition` 最后一个参数显式传
  `D:(A;;FA;;;<当前用户SID>)(A;;FA;;;BA)(A;;FA;;;SY)`。原因：任务文件默认 ACL 属主是创建者，
  本机那条是 04:10 提权运行时建的，属主成了 `BUILTIN\Administrators`，当前用户只有 Read，
  之后既改不了也删不掉（实测 `Unregister-ScheduledTask` → 拒绝访问、`schtasks /change` → Access denied）。
- **权限类错误给出能照着做的提示**：`TryInstallLogonTask` 捕获 `0x80070005` / `E_ACCESSDENIED` /
  拒绝访问时返回「已有同名计划任务由管理员创建……用「以管理员重新启动」再打开一次设置页开关即可
  永久修好」；设置页这条通道出问题时另显示橙色说明（`AutoStartTaskHint`）。
- **主控制页开关居中 + 排版整理**：开关卡由「左开关 + 竖分线 + 右状态」三列改为四行居中布局；
  胶囊按钮 620 宽不变（`KnobShift.X = 542` 按这个宽度算），`已停止 / 档位 / 提示文案` 三段居中，
  主状态字号 24 → 22，行距统一。
- **五个页面平滑滚动**：新增 `src\Fb.App\Services\SmoothScroll.cs` 附加行为
  （`PreviewMouseWheel` 接管 + `AnimatedOffset` 附加 DP 做 190 ms `CubicEase` 缓动，每格 96 px）。
  两个关键细节：动画途中在目标值上累加（不以视觉偏移为基准，否则快速滚动被吃掉）；
  命中 `DataGrid/ListBox/ListView/ComboBox/TextBox/RichTextBox` 内侧可滚动控件时不接管
  （在表格上滚一格不会整页翻走）。
- 版本 1.2.5 → 1.2.6（三个 csproj）。

### 实测原文

主控制页 `docs/screenshots/v24-main-centered.png`：开关居中，下方「已停止 / 档位：标准 /
可以了：点开开关开始调节。」三行居中。

设置页安装位置 `v25-settings-install-path.png`：

```text
启动与权限
安装位置（开机自启会记这里）
<安装目录>
☑ 开机自动启动（当前用户，默认关闭）
```

路径是纯英文 → 没有橙色警告（符合预期）。

设置页计划任务提示 `v26-autostart-task-hint.png`（橙色）：

```text
登录计划任务仍指向旧路径：%USERPROFILE%\Desktop\一些工具\前台增效器\ForegroundBooster.exe。
该任务由管理员权限创建，普通权限改不掉；点下面的「以管理员重新启动」，再打开本页一次即可永久修好。
Run 项与启动文件夹快捷方式已指向正确位置，开机自启不受影响。
```

启动日志（1.2.6，普通手动启动）：

```text
2026-11-24T00:53:00.384Z [INFO] event=app-start version=1.2.6 elevated=False logLevel=Info launch=manual
2026-11-24T00:53:01.293Z [INFO] event=tray-ready
2026-11-24T00:53:01.294Z [INFO] event=hotkey-registered gesture=Ctrl+Alt+Shift+R
2026-11-24T00:53:01.351Z [WARN] event=autostart-task-repair-failed exe=<安装目录>\ForegroundBooster.exe
  | 已有同名计划任务由管理员创建，当前权限改不了。用「以管理员重新启动」再打开一次设置页开关即可永久修好
    （重建时会把控制权交回当前用户）。原始错误：拒绝访问。(0x80070005 (E_ACCESSDENIED))
```

注意这一次 Run 项与 lnk 都是对的，所以只走了「单独修计划任务」分支，
**没有**去重写 Run/lnk——正是这次要的行为。

### 交付

| 项 | 值 |
|---|---|
| 版本 | 1.2.6（`FileVersion 1.2.6.0`） |
| exe | 162,920,949 字节（155.4 MB） |
| SHA256 | `8f70b41bb593c1916370fff809f2fa588f4412e227b89d2bd5fa9dbceda645a3` |
| 时间 | 2026-11-24 08:52:32 |
| 验收位置 | `<交付目录>\`（4 件） |
| 使用位置 | `<安装目录>\ForegroundBooster.exe`（旧版备份 `.bak-126`） |
| 单元测试 | 77/77 通过 |

### 已知限制

- 本机那条 `ForegroundBooster-AutoStart` 计划任务仍指向已删除的桌面中文路径，且属主是
  `BUILTIN\Administrators`，普通权限修不了。**需要点一次「以管理员重新启动」，再开关一次
  「开机自动启动」**，任务会按新 sddl 重建、控制权交回当前用户，以后就能自愈。
  在此之前开机自启仍由 Run 项与启动文件夹快捷方式承担（这两条是正确的）。
- 平滑滚动的动画时长与步长是常量（190 ms / 96 px），未做成设置项。

## v1.2.5 — 2026-11-24（自启开关接管计划任务 + 便携化）

### 用户提的两件事

「要不要把设置页里「开机自动启动」那个开关也接到计划任务上」→ 做。
「最终交付是我验收的文件夹，不是我用的文件夹。而且你还要确定我换了一台电脑运行本程序也要能正常运行，而不是只能在 `<交付目录>` 才能用」

### 改了什么

- **开关管三条通道**：`ShellServices.TrySetAutoStart` 打开时同时写
  ① `HKCU\...\Run\ForegroundBooster`、② 启动文件夹 `前台增效器.lnk`、
  ③ 登录计划任务 `ForegroundBooster-AutoStart`；关闭时三条一起清。
  以前开关只管前两条，计划任务得手动 `schtasks` 删，语义不一致。
- **计划任务用 COM 建，不用 `schtasks.exe`**：`Schedule.Service` + `RegisterTaskDefinition`
  （flags `6 = TASK_CREATE_OR_UPDATE`，logonType `3 = INTERACTIVE_TOKEN`，`RunLevel = 0`）。
  原因：非管理员跑 `schtasks /create /sc onlogon` 实测报 `Access denied`，COM 可以。
  任务内容：登录触发、延迟 20 秒、动作 `"<当前 exe>" --autostart`、工作目录 = exe 所在目录。
- **`IsAutoStartEnabled` 也认计划任务**：Run 项、lnk、任务三者任一存在即显示「已开启」。
- **便携自愈 `RepairAutoStartIfNeeded()`**（`App.OnStartup` 调用）：自启已开启但记录的 exe 路径
  与当前 `Environment.ProcessPath` 不符时，按当前路径重写三条通道，记
  `event=autostart-repaired`；路径一致就完全不动，也绝不凭空创建启动项。
- 设置页「开机自动启动」下方说明文字改成三条通道 + 便携语义。
- 版本 1.2.4 → 1.2.5（三个 csproj）。

### 实测原文

便携性 + 三通道（1.2.5 单文件 exe 拷到 `%LOCALAPPDATA%\FbPortableTest\`，
`PATH=C:\Windows\System32;C:\Windows`、`DOTNET_ROOT=D:\nonexistent-dotnet-root`、
`DOTNET_MULTILEVEL_LOOKUP=0`）：

```
pid=9348  path=%USERPROFILE%\AppData\Local\FbPortableTest\ForegroundBooster.exe
pid=9348  title='前台增效器'  handle=1117706  ws=218.8MB      <- 干净环境启动成功
--- BEFORE（自愈前，原本指向交付目录）---
Run  = "%USERPROFILE%\AppData\Local\FbPortableTest\ForegroundBooster.exe" --autostart
lnk  = %USERPROFILE%\AppData\Local\FbPortableTest\ForegroundBooster.exe --autostart
task = %USERPROFILE%\AppData\Local\FbPortableTest\ForegroundBooster.exe --autostart
                                                              <- 三处已被自愈改到新位置
--- 开关关一次 ---
Run = （空）   lnk exists = False   task = 已删除            <- 三条一起清
--- 再开一次（交付目录实例）---
Run  = "<交付目录>\ForegroundBooster.exe" --autostart
lnk  = <交付目录>\ForegroundBooster.exe --autostart
task = <交付目录>\ForegroundBooster.exe --autostart
```

`build.ps1 -Target Build` 0 警告 0 错误；`-Target Test` 77/77 PASS。

### 交付

| 项 | 值 |
|---|---|
| 路径 | `<交付目录>\ForegroundBooster.exe` |
| 版本 | `1.2.5` / `1.2.5.0` |
| 体积 | 162,896,373 字节（155.4 MB） |
| SHA256 | `6f6529585faaf9d451d8913e9f2d048ba61b69fc71379853dc1abb019d10423e` |
| 时间 | 2026-11-24 04:26:24 |

### 已知限制

- 计划任务在**任务计划程序**里可见（`\ForegroundBooster-AutoStart`），用户手动删掉它不影响 Run/lnk 两条通道。
- 便携自愈只修「已开启但路径变了」；如果你把 exe 拷到新机器上、自启本来就没开过，需要自己开一次。
- 三个通道同时生效会拉起多个进程，靠单实例互斥让第二个静默退出；日志里只有一条 `app-launch`。

## v1.2.4 — 2026-11-24（自启与托盘：让"它到底跑没跑"看得见）

### 用户报的问题

「目前依旧不能开机自启动，即便我在任务管理器已经看到它了，但还是重启电脑后全部程序已经加载完毕也没在托盘见到」
「重启电脑的时候我也打开 ^ 看了，折叠里面也是没有的」

### 查到的事实

- 启动项**本身没问题**：`HKCU\...\Run` 的 `ForegroundBooster` 存在且 `StartupApproved` 首字节 `02`（启用）；
  启动文件夹另有两条 lnk，其中用户手建的那条**没有 `--autostart`**（会拉起带窗口的实例，与静默那条抢单实例）。
- 托盘**一直创建成功**：12 次启动日志全是 `event=tray-ready`，从无 `tray-init-failed`。
- **真正的取证障碍**：`config.json` 里 `logLevel=Error`，而 `app-launch`(Warn) 与 `tray-ready`(Info)
  都被级别过滤 → 开机那次到底跑没跑，日志里一片空白。
- `HKCU\Control Panel\NotifyIconSettings` 里桌面 exe 那条 `IsPromoted` 是空的 =
  Windows 11 默认把新图标折叠进溢出区。
- 旧代码顺序是「先隐藏窗口 → 再建托盘」，托盘失败时用户既无窗口也无图标。

### 本次改动

1. `TrayService` 新增 `IsReady`；创建图标后调用 `EnsureTrayIconPromoted()`
   （只按 `ExecutablePath` 精确匹配**自己那条**记录写 `IsPromoted=1`，不动别人的），
   并在 2 秒、6 秒后各补写一次（explorer 会覆盖回 0）。
2. 新增 `ShowAutoStartHint()`：自启驻留时弹一次气泡，告诉用户图标在右下角、可按 `^` 展开。
3. `App.OnStartup` 改为**先建托盘再决定隐藏**；托盘未就绪则保留窗口并写 `event=autostart-keep-window`。
4. 交付目录改为 `<交付目录>`，`package.ps1` 默认值同步；
   Run 项与启动文件夹 lnk 都指向交付目录并带 `--autostart`（删掉那条无参数的多余 lnk）。
5. `config.json` 的 `ui.logLevel` 改为 `Info`（自启一定留下 `event=app-launch` 铁证）。

### 实测（2026-11-24 04:05–04:08，非管理员）

```
[WARN] event=app-launch launch=autostart version=1.2.4
[INFO] event=tray-ready
[INFO] event=tray-promoted exe=<交付目录>\ForegroundBooster.exe
[INFO] event=auto-resume skipped reason=last-run-was-off
[INFO] event=startup-recovery stale=0 restored=0
注册表：9090651113405355919 | IsPromoted=1 | <交付目录>\ForegroundBooster.exe
自启模式窗口：pid=25416 title='' handle=0（按预期隐藏）
lnk 实测启动：pid=21384 cmd="<交付目录>\ForegroundBooster.exe" --autostart
```

### 交付

| 项 | 值 |
| --- | --- |
| 路径 | `<交付目录>\ForegroundBooster.exe` |
| 版本 | `1.2.4`（`FileVersion 1.2.4.0`） |
| 体积 | 162,884,085 字节（155.3 MB） |
| SHA256 | `604b6e12af2b32e53249f5940f7849db76622864796c983178954fb56363ea18` |
| 时间 | 2026-11-24 04:07:09 |

### 已知限制

- 是否「系统执行了启动项」只能靠下次开机的 `event=app-launch` 判定；本机 `EnablePrefetcher=0`，
  所以 Prefetch 不能作为证据。
- `IsPromoted` 写入后如需立刻生效仍可能要重启 explorer；程序在下次登录会再写一遍。

## v1.2.3 — 2026-11-24（把「刚启动那几秒点不动」讲清楚）

### 用户报的问题

「我刚启动程序为什么会有几秒钟点击启动无反应的？如果是在运行什么等待什么，得弄个提示吧」

### 根因

那 5 秒是 v1.2.1 加的启动冷却期（防脚本/注入在启动瞬间开引擎）。被拦时程序确实写了提示，
但 **`StatusText` 只绑在电源页（`PowerPlaceholderView.xaml:26`）**，主控制页没有显示位置，
所以用户只看到点不动、看不到原因；`ToggleAsync` 又用笼统的「开启失败，详见下方与日志」把真实原因覆盖掉。

### 改动

1. `EngineHost`：新增 `StartupCooldownRemainingSeconds`（剩余秒数，向上取整）与 `LastStatusMessage`
   （`RaiseStatus` 首行保存），让界面能拿到「刚才为什么没成功」。
2. `MainViewModel`：
   - `PowerButtonText` 在冷却期显示「准备中 · N 秒」，冷却前 `ToggleCommand.CanExecute` 为 false；
   - 新增 `IsInitializing` / `InitializingText`，每秒刷新，冷却结束自动隐藏；
   - `ToggleAsync` 失败文案改用 `_engine.LastStatusMessage`，不再吞掉真实原因。
3. `MainView.xaml`：开关卡改为三行栅格 —— 第一行开关与状态、第二行启动提示（蓝色独占整行）、
   第三行最近一次操作结果。原来的状态提示挤在右列 350px 里被截断，现在整行铺开。

### 实测

- 启动后 1.4 秒截图（`docs/screenshots/v22-cooldown-tip.png`）：按钮「准备中 · 4 秒」+ 滑块变灰
  + 蓝字「程序刚启动，正在准备（约 4 秒），开关暂时点不动。」
- 再过 4.6 秒截图（`docs/screenshots/v23-cooldown-done.png`）：按钮恢复「已关闭 · 点击开启」，
  蓝字消失，状态行变「可以了：点开关开始调节。」
- `build.ps1 -Target Build` 0 警告 0 错误；`-Target Test` 77/77 PASS。

### 交付

| 项 | 值 |
| --- | --- |
| 位置 | `<交付目录>\ForegroundBooster.exe` |
| 版本 | `1.2.3`（FileVersion `1.2.3.0`） |
| 体积 | 155.3 MB（162,871,797 字节） |
| 打包时间 | 2026-11-24 03:37:36 |
| SHA256 | `ca1db3904f76c83e1a0bf3f9ea15b0acdb2bb0e4de07ee552b5034672db6216a` |

## v1.2.2 — 2026-11-24（记住运行总开关 + 开机自启双通道 + 自启静默驻留）

### 用户报的两个问题

1. 「不能开机自启动」——`HKCU\...\Run` 里确实有本程序的项，`StartupApproved\Run` 首字节
   `0x02`（= 启用，没被「设置 → 应用 → 启动」关掉），但开机后托盘里没有它，
   `Prefetch` 里也没有 `FOREGROUNDBOOSTER*`，倾向开机时确实没被拉起。
2. 「不会记忆运行总开关」——原本开着，重启后再打开程序是关闭状态。

排查时还发现一个连带问题：默认 `logLevel=Error` 会把 `event=app-start`（Info 级）过滤掉，
导致连「这次到底启动过没有」都查不到。

### 改动

1. **记忆运行总开关**（`UiSettings` / `MainViewModel` / `EngineHost`）
   - `config.json` 的 `ui` 段新增 `engineEnabled` / `engineTier`，记的是**用户意图**而不是物理状态：
     程序退出时照旧把所有改动恢复原状，但这个值保持 `true`，下次启动按上次档位自动开。
   - 只有主窗口点「已开启 · 点击关闭并恢复」才把它置 `false`；托盘「退出并恢复」不算（那条路是
     「我要走了但保留意图」）。
   - `EngineHost.Start` 的冷却期只拦外力，`trigger=auto-resume:*` 放行。
2. **开机自启双通道**（`ShellServices`）
   - 通道一：`HKCU\...\Run` 项，值改成 `"<exe>" --autostart`。
   - 通道二：启动文件夹快捷方式 `前台增效器.lnk`（反射 `WScript.Shell` 写，不引任何包）。
   - 两处任一存在即视为「已开启」；关闭时两处一起删。建计划任务需要管理员（本机实测
     `schtasks /create /sc onlogon` 返回 `ERROR: Access is denied.`），所以不走那条路。
3. **自启静默驻留**（`App.OnStartup`）
   - 识别 `--autostart`：只驻留托盘、不弹主窗口；单实例互斥撞车时**静默退出**（登录时不弹框）。
   - 自启后等 **12 秒**（手动启动等 3 秒）再按记忆档位自动开引擎，避开登录时的启动争抢。
   - 自启被拉起时额外写一条 `Warn` 级 `event=app-launch launch=autostart version=…`，
     这样即使 `logLevel=Error` 也能从日志确认「这次是自启拉起来的」。
4. **诊断日志默认级别**从 `Error` 提到 `Info`（出问题才看得见启动/恢复线索；仍可在设置页调回）。

### 实测（原始日志）

```
19:15:19.896Z [WARN] event=app-launch launch=autostart version=1.2.1
19:15:19.895Z [INFO] event=app-start version=1.2.1 elevated=False logLevel=Error launch=autostart
19:15:21.083Z [INFO] event=auto-resume scheduled delaySec=12 tier=Standard
19:15:21.084Z [INFO] event=startup-done engine=stopped rememberedEnabled=true rememberedTier=Standard
19:15:33.107Z [INFO] event=engine-start session=20261124-031533-6172-6fe2eecb tier=Standard trigger=auto-resume:lastrun scope=1pids
19:15:33.121Z [INFO] event=auto-resume result=on
```

关闭开关 → `ui.engineEnabled=false`、`event=engine-stop reason=已关闭并恢复 restored=3 residual=0`；
意图为 false 时启动 → `event=auto-resume skipped reason=last-run-was-off`。
双通道：开关关 → `Run` 值删除 + `.lnk` 删除；开关开 → `Run` 值 `"<exe>" --autostart` +
`.lnk`（TargetPath/Arguments={`--autostart`}/WorkingDirectory 均正确）。

### 交付

| 项 | 值 |
|---|---|
| 位置 | `<交付目录>\ForegroundBooster.exe`（4 件） |
| 版本 | 1.2.2（`FileVersion 1.2.2.0`） |
| 体积 | 162,871,797 bytes（155.3 MB） |
| SHA256 | `e07d95465dca6d4c79a94de23ce85dfb853ec68fa935808581daaa730bbc7ec4` |
| 构建时间 | 2026-11-24 03:19:47 |

## v1.2.1 — 2026-11-24（启动审计 + 启动冷却期：修「启动后自动开引擎」）

### 事故经过（如实记录）

02:33 我从 `「工作目录」` 启动 GUI 做沙箱对照实验时，**漏设 `FB_UI_ONLY_PIDS` 作用域**，
该实例按标准档把全机后台压了一遍：会话 `20261124-023350-47056-ca8239e7.jsonl` 内
`change` **589** 条、`restore` 1178 条。恢复结果 `restored 415 / total 589`，`residual 83`。
残留的 83 项全部是 `failed (open-process)`：目标进程（RTSS / MSIAfterburner / ArmourySocketServer /
taskhostw / ChsIME 等受保护进程）对 `PROCESS_SET_INFORMATION` 一律返回 `err=5`，
非管理员令牌无法写入。这些是运行时属性（优先级 / EcoQoS / 内存优先级 / IO 优先级），
**不写盘、不影响数据、进程或电脑重启即复位**。处理方式见 `docs/INCIDENT-2026-11-24.md`。

### 排查结论

能开启引擎的入口**只有两个**：主窗口开关（`MainViewModel.ToggleCommand` → `ToggleAsync` →
`EngineHost.Start`）与托盘菜单（`TrayService` 的「开启（压制后台优先级）」）。启动路径
（`App.OnStartup` → `RecoverStaleAsync` → `EngineHost.RecoverStaleSessionsAsync`）只做崩溃残留回滚，
**不调 `Start()`**。两次受控复现（带作用域 + Debug 日志）都没有重现「自动开引擎」。
另外 02:33 那次在全部日志文件里**没有任何 `app-start` 记录**，而会话文件确实存在，
配合该进程句柄被保护、路径读不到，判断那次进程处于非正常状态（疑被安全软件接管成受限进程）。

### 修复（3 个文件）

1. **来源署名** —— `EngineHost.Start(tier, onlyPids, string trigger = "user-enabled:ui")`：
   `trigger` 写进会话 jsonl 首行 `session-open`，`engine-start` 日志同时带 `trigger` 与 `scope`。
   以后翻日志一眼能看出是谁开的、作用域多大。
2. **启动冷却期** —— 进程启动后 **5 秒内拒绝开启**：
   记 `event=engine-start-blocked reason=startup-cooldown trigger=…` 并提示「程序刚启动，请稍等几秒再开启」。
   正常用户要等窗口出现、看清按钮才会点，落不进这 5 秒；自动化脚本、被注入的调用、
   或任何「自己开起来」的路径都会落进去被挡住。常量 `EngineHost.StartupCooldownSeconds = 5`。
3. **启动自述日志** —— `App.OnStartup` 末尾记 `event=startup-done engine=stopped auto-start-engine=false`，
   让每次启动都有一个明确的「引擎此刻是关的」证据。

### 实测验证（原文）

```
18:46:48.359Z [INFO] event=startup-done engine=stopped auto-start-engine=false
18:46:48.550Z [WARN] event=engine-start-blocked reason=startup-cooldown trigger=user-click:main
   ↑ 启动后 1.7 秒点击开启 → 被挡下，sessions 新增 0，无任何进程被碰
18:47:02.248Z [INFO] event=engine-start session=20261124-024702-53712-d021dfc6 tier=Standard trigger=user-click:main scope=1pids
18:47:02.608Z [INFO] event=engine-initial-apply rows=44 decisions=371
   ↑ 过冷却期再点 → 正常开启，作用域 1 个 pid，helper 优先级变 Idle
18:47:35.429Z [INFO] event=engine-stop reason=已关闭并恢复 restored=3 residual=0
   ↑ 关闭并恢复 → 3 项全部还原，残留 0；helper 优先级回到 Normal
```

新会话首行 `trigger = "user-click:main"`，`verify --session` 退出码 **0**（residual 0）。
Build 0 警告 0 错误，单元测试 **77/77**。

## v1.2.0 — 2026-11-24（六项需求 + UI 重构 + 代码瘦身）

用户本轮提了六件事：①按固定间隔清理、只在空闲时跑（避免清理把游戏搞卡）②底部状态条搬进设置页
③电源计划一键安装 ④诊断日志白底白字 ⑤软件名改中文 ⑥精简代码。另外追加了「UI 太丑，按参考图重做」
与「加动效」，以及「内存清理默认值按我这样拉满」。

### 一、UI 全面重构（深色 Sonoma 风 + 悬浮 Dock）

- 导航从顶部 `TabControl` 换成**底部悬浮 Dock**（五项：主控制 / 内存清理 / CPU 拓扑 / 电源 / 设置），
  `TabControl` 已从 `App.xaml` 与 `MainWindow.xaml` 全部移除。
- 窗口自绘标题栏：`WindowStyle=None` + `WindowChrome`；左上三个交通灯按钮 19px、28×28 热区，
  符号（× − +）默认隐藏、悬停才显，带 `ToolTip`。
- Dock：`Width=434 Height=68 CornerRadius=20`，距窗口底 28，`Border.Clip` 圆角裁剪（WPF 的 Border
  只画圆角不裁剪子元素，不裁剪就会露出直角色块）；底部叠一层 104px 黑色渐变遮罩（`ZIndex=15`，Dock 为 20）
  让内容边缘过渡不生硬。
- 四个页面根 `StackPanel` 底部留白 `118`，保证滚到底时最后一张卡不被 Dock 压住。
- 三个动效（`App.xaml` + `MainWindow.xaml.cs`）：
  - 胶囊开关：滑块 `TranslateTransform` 位移 0↔542（0.34s `CubicEase`）+ 关闭时叠一层 `#8E8E93` 灰 + 渐变变灰。
  - 按钮：`PreviewMouseLeftButtonDown` 缩到 0.96 + 内阴影，松开用 `BackEase(Amplitude=0.55)` 回弹。
  - Dock 指示块：白色发光块按页索引滑动（260ms），`OnContentRendered` 首帧不带动画定位。
- 状态条（会话 ID / 快照路径 / 能力探测 / 热键 / 作用域）整块搬进设置页「运行信息」卡，首页常驻文字清零。

### 二、内存清理：固定间隔 + 空闲三门禁 + 默认拉满

- 新增 `src\Fb.Core\Memory\MemoryCleanGate.cs`：跑清理前先过三道门禁——**整机 CPU 空闲率**
  （`GetSystemTimes` 双采样 1 秒）、**键鼠空闲时长**（`GetLastInputInfo`）、**前台是否全屏**
  （复用 T3 的 `IsFullscreenWindow` 判据，容差 2px）。任一不过就跳过并记录原因。
- **修复了一个致命降级路径**：`MemoryCleaner.ForegroundProbe` 拿不到前台 tracker 时返回
  `FullscreenKnown=false`，门禁永远判 `foreground-unknown` → 自动清理永远不触发。现在降级路径自己
  算全屏（`LooksFullscreen`），`TrackerDwellMs` 1200→600。
- 默认值按用户要求「拉满」：阈值清理 **95%**、固定间隔 **240 分钟**、三个开关默认全开；
  CPU 空闲门槛 **60**（不是 80——本机桌面静置实测整机空闲率只有 66–71%，80 会让自动清理永远等不到；
  游戏时整机通常 <20%，60 仍挡得住）；键鼠空闲 5 分钟；冷却仍固定 10 分钟不可配。
- 「还没到检查时间点」不再静默：落一条 `MemoryGateStatus`，内存页「定时清理状态」卡显示
  判定结论 / 原因 / 下次检查时间。

### 三、电源计划模块（新增，默认绝不自动切换）

- `src\Fb.Core\Power\`：`PowerCfgRunner`（封装 `powercfg`）、`PowerSchemeService`（list/import/apply/restore）、
  `PowerSchemeConfigStore`、`PowerElevation`、`PowerSchemeState`。
- `C:\powercfg.pow` 以 **`EmbeddedResource`** 内嵌进 exe（`Content` 在单文件发布下不会被打包，换台电脑就失效），
  用户点「一键安装」才 `powercfg /import`，幂等键是记在 `config.json` 里的 GUID。
- 启动、运行、退出三次 `getactivescheme` 完全一致——**默认不改任何人的电源计划**。
- 电源页底部给了「控制面板 → 电源选项」的引导文案 + 可复制的只读路径框。

### 四、诊断日志字体修复

`App.xaml` 只给 `ComboBox` 设了 `Background/Foreground`，没换模板，Aero2 的 `ComboBoxItem`（下拉列表项）
仍是系统白底，而文字继承 `TextBrush`（浅色）→ 白底白字。现在 `ComboBox` 与 `ComboBoxItem` 都换成了深色模板。

**追加修复（2026-11-24 02:24，用户当场反馈）**：窗口按钮的悬停提示（`ToolTip`）也是同一个病——
系统白底 + 继承浅色前景 → 看不清「最大化 / 还原」。`App.xaml` 新增隐式 `Style TargetType="ToolTip"`，
自绘深色气泡（`#F22B2D30` 底、`#3C4046` 描边、圆角 8、内边距 10,6）。这是一处**发布后的二次修复**，
因此本次打包跑了两遍：`c28ad35d…`（02:18:54）已被 `f45404c8…`（02:25:27）取代。
证据截图：`docs\screenshots\v20-tooltip-dx76.png`。

### 五、名称与版本统一

- 显示名统一为纯中文「前台增效器」：窗口标题、托盘提示、气泡标题、文件说明（`AssemblyTitle`）、
  产品名（`Product`）。**exe 文件名仍是 `ForegroundBooster.exe`，数据目录仍是 `%LOCALAPPDATA%\ForegroundBooster`**
  ——改它们会丢掉用户已有的快照与配置。
- 版本号统一到 **1.2.0**，唯一来源是 `Fb.App.csproj` 的 `<Version>`：新增
  `src\Fb.App\Engine\AppInfo.cs`（`DisplayName` + 运行时读 `AssemblyInformationalVersionAttribute`），
  启动日志与 CLI `--version` 都读它。此前 `0.5.0` / `0.2.0-t2-interop` / `0.5.0.0` 三处不一致的问题消失：
  现在实测 `Fb.Cli 1.2.0`、`FileVersion 1.2.0.0`、`ProductVersion 1.2.0`。
- 设置页新增「关于」卡：名称、版本、数据目录、当前日志目录、隐私声明。

### 六、代码瘦身（等价重构）

- 8 个超过 600 行的文件用 `partial` 按职责拆分，方法体逐字搬迁、零逻辑改动：
  `PowerSchemeService` 951→436、`EngineHost` 1021→451(+Apply 380 +Memory 255)、`AdminCommands` 738→403(+Recover 191 +Schedule 172)、
  `ProcessEnumerator` 735→500(+Handles 87 +Toolhelp 168)、`ForegroundTracker` 640→577(+Win32 101)、
  `ProcessControl` 603→409(+Readers 120 +Writers 90)、`MemCleanCommand` 616→368(+Output 281)。
  `src\` 下**已无超过 600 行的文件**（最大 576）。
- `"ForegroundBooster"` 字面量去重：13 处 → 3 处（剩 2 处在禁止改动的文件里），统一到 `SnapshotPaths.AppFolderName`。
- 删除 3 处死代码（各附全仓 grep 0 引用证据）、合并 3 组重复实现（数据根、encoder、字面量）。
- 详见 `docs\REFACTOR-REPORT.md`（含行数表、删除清单、合并清单、红线自查、CLI 前后 diff）。

### 验证

- `build.ps1 -Target Build`：0 警告 0 错误。
- `build.ps1 -Target Test`：**77/77 passed, 0 failed**（新增 18 条门禁测试；4 条旧断言随 CPU 门槛 80→60 同步更新）。
- 门禁实测日志：`event=memclean-auto-skipped trigger=interval skipToken=skipped:cpu-busy` 与
  `event=memclean-auto trigger=interval ... cpuIdle=83.0 inputIdle=10.2 fullscreen=false decision=run`。
- 实机截图：`docs\screenshots\v10-gate-run.png`、`v11-gate-notdue.png`、`v12-about-card.png`、`v14-about-bottom.png`。

### 交付

| 项 | 值 |
|---|---|
| 位置 | `<交付目录>\ForegroundBooster.exe` |
| 体积 | 162,847,221 字节（155.3 MB） |
| SHA256 | `f45404c8c2ec166fb0bead78c4cd850d446350a462f8f7e80df737d600c77697` |
| 打包时间 | 2026-11-24 02:25:27 |
| 交付目录内容 | 恰好 4 件，`.exe` 唯一（`ForegroundBooster.exe` / `SHA256.txt` / `ForegroundBooster-portable-win-x64.zip` / `如何运行.txt`） |
| 实机验收 | `<交付目录>` 下启动：`event=engine-initial-apply rows=44 decisions=369`（>300 ✓）；启动前后 `powercfg /getactivescheme` 完全一致（不自动切电源 ✓）；自包含强验（PATH 剔 SDK + `DOTNET_ROOT` 指向不存在）窗口标题「前台增效器」✓ |
| 测试矩阵 | 17 条：9 条真跑通过 / 8 条未执行（未执行项均写原因与自测步骤） |
| 报告 | `docs\T13-REPORT.md`、`docs\T14-REPORT.md` |

### 未做 / 未验

- 电源的真 `/import`、`/setactive`、`/delete` 成功路径需管理员，本机以普通权限只验证了「不改变现状」与内嵌资源完整性。
- 电源页面的真机导入需要在管理员会话里点一次按钮才能确认（步骤见 TEST-MATRIX）。

## v1.0.1 — 2026-11-22 22:24（表格可用性修复，重新发布）

### 变了什么

`src\Fb.App\ViewModels\MainViewModel.cs`
- 新增 `readonly ICollectionView _rowsView`，构造时 `CollectionViewSource.GetDefaultView(Rows)` 并挂 `Filter = RowFilter`。
- 新增只读属性 `RowsView`（表格真正绑定的对象）与可写属性 `ShowSkipped`（setter 里 `_rowsView.Refresh()`）。
- 新增 `private bool RowFilter(object item)`：`_showSkipped || item is not AppliedRow row || !row.IsSkipped`。
- `Rows` 全量集合与 `_rowIndex` 逻辑**未改**，过滤只发生在视图层，不影响去重、500 行上限、恢复逻辑。

`src\Fb.App\Views\MainView.xaml`
- `DataGrid ItemsSource` 从 `{Binding Rows}` 改为 `{Binding RowsView}`。
- 标题下新增复选框「显示被跳过的项（系统进程等按策略忽略的行）」，绑定 `ShowSkipped`，前景色 `TextDimBrush`。
- 列标题「恢复前 / 原始值」→「原始值」，「恢复目标 / 当前值」→「当前值」（原写法把"这一列是什么"和"这一行的值是什么"混在一句里，读起来要做二次换算）。
- 调整列宽：进程 140→132、字段 112→108、原始/当前 124→112、状态 184→176、说明 `Width="*"` 加 `MinWidth="140"`，缓解状态列文字被挤压。
- 底部说明文字重写，讲清三种状态（已压制/已提升、已是目标值、跳过）并说明默认过滤行为。

### 为什么

T5 实机截图暴露的问题：一次全量扫描会把几十条 `跳过：系统进程，未调整`（多为 session 0 的 svchost）写进表格，
而它们**不代表任何实际改动**，结果把真正动过手的行（notepad 的 PriorityClass/MemoryPriority 等）挤到看不见。
表格是用户判断"这软件到底做了什么"的唯一窗口，噪声淹没信号等于失去可观测性。

### 验证

- `dotnet build ForegroundBooster.sln -c Release`：0 警告 0 错误
- `tests\Fb.Tests`（自执行控制台断言）：59/59 passed，0 failed
- 实机截图：`docs\screenshots\06-main-filtered.png`（复选框与列标题确认渲染正常）
- `package.ps1 -Target Publish` → 全部 Verify 项 ok

> 说明：过滤逻辑（`RowFilter`）**没有单元测试**——`AppliedRow` 与 `MainViewModel` 都在 `Fb.App`（WPF 项目），
> 而 `tests\Fb.Tests` 只引用 `Fb.Core`。为这一处三行谓词把 WPF 拉进测试项目不划算，故靠代码审查 + 实机截图。
> 若将来把 `AppliedRow` 下移到 `Fb.Core`，应一并补测。

### 交付

| 项 | 值 |
|---|---|
| 路径 | `<交付目录>\ForegroundBooster.exe` |
| 大小 | 162,421,237 字节（154.9 MB） |
| 时间 | 2026-11-22 22:24:10 |
| SHA256 | `74e1cc52be32e58381047291abaced815e19bcef0dc938022c90a42b8592ae8e` |

同目录另有 `SHA256.txt`、`ForegroundBooster-portable-win-x64.zip`（62.3 MB）、`如何运行.txt`，均已同步更新。

**注意**：`docs\T6-REPORT.md` 里记录的 `412cb81e…` 是 v1.0.0 首次交付时的哈希，已被本次取代。
两者的差别仅是上述表格改动，功能逻辑与安全边界完全一致。
