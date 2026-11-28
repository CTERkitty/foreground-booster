# ForegroundBooster 测试矩阵（v1.2.22 交付版）

被测对象：交付目录内的 `ForegroundBooster.exe`（v1.2.22，自包含单文件 win-x64）
SHA256：见交付目录 `SHA256.txt`（与实文件 `Get-FileHash` 复核一致）
体积：见交付目录实际字节数
测试时间：2026-11-22 22:07 起（v1.0.0 基线）→ 2026-11-24 02:24（v1.2.0）→ 02:51（v1.2.1）→ 03:19（v1.2.2）→ 03:37（v1.2.3）→ 04:07（v1.2.4）→ 04:26（v1.2.5）→ 08:52（v1.2.6）→ 09:02（v1.2.7）→ 11:30（v1.2.8）→ 20:19（v1.2.9）→ 20:32（v1.2.10）→ 20:50（v1.2.12）→ 22:03（v1.2.13）→ 22:16 复测（v1.2.14）→ 23:13（v1.2.15）→ 23:39（v1.2.17）→ 20:26（v1.2.18）→ 23:10（v1.2.19）→ 00:08（v1.2.20）→ 00:59（v1.2.21）→ 2026-11-28（v1.2.22）
测试机：<主机名> / Windows 10.0.26100 / 单用户日常主力机（测试期间正在使用）
测试身份：`%COMPUTERNAME%\%USERNAME%`，`IsInRole(Administrator) = False`（全程非管理员）
执行者：T6 构建/发布（devops-engineer，13 条基线）+ T14 交付验收（lead，补 4 条 v1.2 用例）+ 本轮 W1/W2/W7/T9 各任务执行者（v1.2.22 的 4 条用例）

> v1.2.0 变更影响面：UI 全面重构（底部悬浮 Dock 五页导航）、内存清理加入三门禁与
> 默认拉满（95% / 240 分钟 / 开关默认开）、新增电源计划模块、软件名与版本统一为
> 「前台增效器 v1.2.0」、代码瘦身（`src\` 无 >600 行文件）。用例 1、7、8、10、13
> 已在 v1.2.0 上复跑确认；用例 14–17 为本版新增。

> v1.2.22 变更影响面：日志保留策略真正生效（`LogWriter`）、新增 sessions 保留策略与
> 启动扫描两阶段浅判（`SessionRetention` / `SessionTailProbe` / `StartupRecovery.Scan`）、
> 新增浅色主题与三档主题模式（`ThemeService` / `ThemeResolver` / `Themes\*.xaml`）、
> 浅色细节精调（`ScrimBrush` / 阴影 / Dock 透镜与焦点环 / 状态点）。用例 42–45 为本版新增。
> **未包含**：内存清理门禁的键鼠判据调整（用户已裁决但代码未改，见用例 45.3 说明）、
> 抖动统计低频日志、门禁碎片聚合与日志三写一、测试污染 F10 修复。

> 诚实声明：本文件里标「通过」的每一条都有本机原始输出贴在下面，可以直接复制命令复跑。
> 标「未执行」的是**真的没跑**，只写原因和给用户的自测步骤，绝不写「预期通过」。
> 测试期间除自己启动的 `notepad.exe` helper 外，没有对任何进程写入属性；没有注册计划任务、
> 没有改注册表、没有改系统设置、没有改 PATH 环境变量。

## 汇总

| # | 用例 | 结果 | 一句话证据 |
|---|------|------|-----------|
| 1 | 普通权限（非管理员）运行并生效 | **通过** | 非管理员账号下 `decisions=329`、helper 优先级 `Normal -> Idle` 实写成功 |
| 2 | 管理员权限运行 | 未执行 | 提权需要 UAC 交互，自动化会卡在弹窗；已给自测步骤 |
| 3 | 反作弊游戏（PUBG / TslGame.exe） | 未执行 | 本机无游戏本体，`TslGame.exe` 未运行；已给自测步骤 |
| 4 | DRM 受保护视频（Netflix 等） | 未执行 | 需要正版订阅 + 人眼观察播放是否卡顿；已给自测步骤 |
| 5 | 休眠 / 唤醒后状态 | 未执行 | 会让正在使用的主力机休眠，属破坏性操作，未经授权不做 |
| 6 | 蓝屏 / 断电重启后 | 未执行 | 同上（不可安全制造）；机制与「强杀自愈」（#7）同一代码路径 |
| 7 | 强杀进程后自愈 | **通过** | 强杀后重启：`event=startup-recovery stale=1 restored=3`，helper 优先级回到 `Normal` |
| 8 | 白名单零误伤 | **通过** | 全机快照：327 个进程中 12 个判定 `whitelist`、135 个 `system`，逐条列出归因 |
| 9 | PID 复用安全 | 未执行（机制有证据） | 无法在不干扰用户的前提下制造 PID 复用；journal 带 `creationFileTime`，校验见 #7 的 `skipped-gone` |
| 10 | 与 Process Lasso 共存 | **通过** | 快照中 `processlasso` 被判定 `whitelist / layer3:processlasso`，未被压制 |
| 11 | 多屏 / DPI 切换 | 未执行 | 需改显示设置 + 人眼观察，属系统设置改动，未授权 |
| 12 | UAC 拒绝（点「以管理员重新启动」后取消） | 未执行 | 需要人工在 UAC 弹窗点「否」 |
| 13 | `<沙箱目录>` 下可见性降级 | **通过** | 同一份代码：`<交付目录>` 侧 369 个进程，`<沙箱目录>` 侧 **29** 个；且沙箱目录下 GUI 直接被拦截（`0x80131509`） |
| 14 | 内存门禁：机器不空闲时不清理 | **通过** | `event=mem-clean-gate cpuIdle=66.9 ... decision=skip reason=cpu-busy` + `memclean-auto-skipped skipToken=skipped:cpu-busy` |
| 15 | 内存门禁：机器空闲时才清理 | **通过** | `event=memclean-auto trigger=interval ... cpuIdle=83.0 inputIdle=10.2 fullscreen=false decision=run reason=idle` |
| 16 | 电源页：安装/切换幂等，且绝不自作主张 | **通过** | `apply` 两次同名方案数量 1→1、`powercfg /list` 前后逐字节相同；启动前后 `getactivescheme` 恒为 `946d891b…(也许可能非常好用)` |
| 17 | 深色主题下弹层文字可读 | **通过** | 下拉框选项与窗口按钮悬停提示均为深底浅字（截图 `v2-settings-combo.png`、`v20-tooltip-dx76.png`） |
| 18 | 启动冷却期 + 开启来源署名（v1.2.1） | **通过** | 启动后 1.7 秒点击 → `engine-start-blocked reason=startup-cooldown`，sessions 新增 0；冷却期后再点 → `engine-start … trigger=user-click:main scope=1pids` |
| 19 | 记忆运行总开关（v1.2.2） | **通过** | 点开启 → `ui.engineEnabled=true`；点「关闭并恢复」→ `false` + `engine-stop … restored=3 residual=0`；意图为 false 时启动 → `auto-resume skipped reason=last-run-was-off` |
| 20 | 开机自启双通道写入/清除（v1.2.2） | **通过** | 勾选 → `Run` 值 `"<exe>" --autostart` + `启动\前台增效器.lnk`（TargetPath/Arguments/WorkingDirectory 全对）；取消 → 两处同时消失 |
| 21 | 自启静默驻留 + 按记忆档位自动开（v1.2.2） | **通过** | `--autostart` 启动：`app-launch launch=autostart`、窗口不弹（MainWindowTitle 空）、`auto-resume scheduled delaySec=12` → 12 秒后 `engine-start … trigger=auto-resume:lastrun scope=1pids` |
| 22 | 启动冷却期可见化：按钮「准备中 · N 秒」+ 蓝字说明 + 结束自动恢复（v1.2.3） | **通过** | 启动 1.4 秒截图 `v22-cooldown-tip.png`：按钮「准备中 · 4 秒」+ 滑块灰 + 「程序刚启动，正在准备（约 4 秒），开关暂时点不动。」；再过 4.6 秒截图 `v23-cooldown-done.png`：按钮回「已关闭 · 点击开启」、蓝字消失、状态行「可以了：点开关开始调节。」 |
| 23 | 托盘图标固定 + 自启兜底（v1.2.4） | **通过** | 日志出现 `event=tray-promoted exe=…`；`HKCU\Control Panel\NotifyIconSettings` 中 `FbUiTest` 与交付路径两条 `IsPromoted=1`。**补充诚实说明**：本次开机复查交付路径那条已被 explorer 覆盖回 0，但用户确认「在状态栏看到它了」 |
| 24 | 「开机自动启动」开关驱动三条通道（v1.2.5） | **通过** | 勾选 → Run 值、`启动\前台增效器.lnk`、计划任务 `\ForegroundBooster-AutoStart` 三处**全部**指向当前 exe；取消 → 三处同时消失（`Run` 空、`lnk exists=False`、`task=已删除`） |
| 26 | 中文安装路径警告 + 计划任务 ACL/陈旧检测（v1.2.6） | **通过** | 纯英文路径 `<安装目录>` 下不显示警告；`event=autostart-task-repair-failed` 给出可照着做的中文提示（`0x80070005`）；`BuildTaskSddl` 让下次重建把任务控制权交回当前用户；只修坏的那条通道 |
| 27 | 平滑滚动回滚（v1.2.7） | **通过** | `SmoothScroll.cs` 已删除、5 个 View 的 `xmlns:sv` 与 `sv:SmoothScroll.IsEnabled` 全清（`Select-String` 命中 0）；build 0 警告 0 错误、测试 77/77；滚轮回到 WPF 原生 |
| 28 | 管理员权限自启档（v1.2.8） | **通过** | 失败路径：非管理员勾选 → `0x80070005` → 开关自动回滚、三通道原样保留。成功路径（提权后实测）：`Get-ScheduledTask` 得 `runlevel=Highest`、`actions= <安装目录>\…--autostart`，Run 值与 lnk 按设计清空；`schtasks /run` → `pid=25180`、`TokenElevation=YES`、`Last Result 267009`、**全程无 UAC**；ACL `%COMPUTERNAME%\%USERNAME%=FullControl`（SDDL 生效） |
| 25 | 便携性：拷到任意目录 + 换机自愈（v1.2.5） | **通过** | 单文件 exe 拷到 `%LOCALAPPDATA%\FbPortableTest\`，`PATH` 仅 System32、`DOTNET_ROOT` 指向不存在路径 → 启动成功（`title='前台增效器'`）；三通道被自愈改指新路径 |
| 29 | 「恢复默认选项」按钮（v1.2.9） | **通过** | 设置页点按钮 → 弹 `#32770` 二次确认（文案与设计一致）→ 回车确认 → 窗口关闭、`config.json` 的 `ui.logLevel` 由 `Error` 变 `Info`；内存清理六项回到 `95% / 240 分钟 / 三开关全开 / 300MB / 5 分钟 / 60%`，白名单/自启/记忆档位/电源方案均未变动 |
| 30 | 界面返工与像素级对齐（v1.2.9） | **通过** | 实机 `PrintWindow` 截图 + 像素扫描：三个圆点中心 y=34、标题中心 y=34（同一中线）；卡片右缘 x=1463、窗口宽 1500、右边距 37px ≈ 28 DIP（滚动条已隐藏，内容区不吃宽度）；外框圆角 `GetWindowRgn=COMPLEXREGION`、`DwmGetWindowAttribute(33)=1`（系统圆角已关，按 20 DIP 自裁）；`Select-String 'VerticalScrollBarVisibility="Auto"'` 在 5 个 View 中命中 0 |
| 31 | 界面文案去重：档位并入胶囊主文案、删掉重复状态行（v1.2.10） | **通过** | 实机 `PrintWindow` 截图：胶囊显示一行「已开启 · 标准档 · 点击关闭并恢复」（档位与主文案同字号同字重）；档位选择器下方无任何文字；最下方黄色横幅仍显示恢复明细。`build.ps1 -Target Test` 77/77 |
| 32 | 开关点击后按钮文字立即刷新 + 3 秒防误触（v1.2.12） | **通过** | 真机受控作用域实测：点一次 → 按钮从「已关闭 · 点击开启」变「已开启 · 标准档 · 点击关闭并恢复」（+1.7s）；3 秒内连点被忽略（+3.3s 仍为已开启）；过守卫期再点才关闭。日志 1 次 `engine-start` / 1 次 `engine-stop`，连点无日志 |
| 33 | Dock 复刻 FlClash：透镜滑动定位（v1.2.13） | **通过** | 三页实测（`FB_UI_START_PAGE=0/2/4`）：透镜分别贴左（X=0）/ 居中（170.4）/ 贴右（340.8），与 `i × 85.2` 公式一致；`Dock` → `DockItem` 尺寸 434×68 / 85.2×68；圆角 34 = 68/2 |
| 34 | Dock 交互三态：悬停放大 / 按下拿起溢出 / 页面横向滑动（v1.2.13） | **通过** | 真机截图三张（`v35-dock-hover` / `v36-dock-press` / `v37-dock-slide`）：悬停时该项出现高亮块并放大 5%；按住时高亮块提亮到 `#33FFFFFF`、整项放大 12.5%、**上下溢出 Dock 边界**、图标文字变蓝、整条 bar 膨胀 3.69%；点另一页时旧页滑出淡出与新页滑入叠影（截到中间帧）。`build` 0/0、`test` 77/77 |
| 35 | 窗口圆角抗锯齿 + Dock 静止时停止渲染（v1.2.14） | **通过** | 分层窗口 per-pixel alpha 圆角：`v39-corner-antialiased.png` 右上角放大 3 倍为渐变过渡而非 1px 阶梯；`WindowShape.Apply` 在 `AllowsTransparency` 下早退；空闲 CPU **7.49% → 0.10%**（单核）、WS 201 MB；`v40-dock-press-zoom.png` 证实拿起态未被破坏 |
| 36 | 窗口底部两角圆角（v1.2.15） | **通过** | 给 ShellRoot 挂 RectangleGeometry 圆角裁剪：非最大化时底部左右两角弧线外侧透出壁纸/任务栏（`v42-corner-bl` / `v42-corner-br`），顶部不变（`v42-corner-tl`），最大化无圆角（`v43-maximized` / `v44-max-bl` `v44-max-br`），还原后圆角正常恢复（`v45-restored-bl` `v45-restored-br`）；Dock 阴影未被裁（底边距 28 > 10+16）；`build` 0/0、`test` 77/77 |

| 37 | 内存清理图标重画（v1.2.17） | **通过** | 外框 18×12.6 r2.8 + 3 颗 3.4×3.4 r0.9：颗粒垂直中心 `10.3+3.4/2=12.0` 与外框中心 `5.7+12.6/2=12.0` 同轴，三颗水平中心 7.3/12.0/16.7 与外框中心 12.0 对齐，左右留白各 1.65；离屏渲染 8 组比例对比后定稿（否决「2 粗带 + 6 根金手指」「虚线金手指：`DashStyle` 不生效聚成实心块」「4 小方块：小尺寸糊成一条」）；真机 `docs/screenshots/v51-dock-row.png` / `v51-dock1-mem.png`（4 倍放大）确认无「一条一条的脚」；`Stroke`/`Fill` 仍绑定 `RadioButton.Foreground`，无写死颜色；`build` 0/0、`test` 77/77 |

| 38 | 托盘不再强钉 + 圆点不再浮符号（v1.2.18） | **通过** | 两处纯删代码：`TrayService.cs` 329 → 251 行（`EnsureTrayIconPromoted()` + 调用点 + 2 秒/6 秒延迟补写块全移除），`MainWindow.xaml` 266 → 227 行（三个圆点内的 `−`/`+`/`×` 符号与 `IsMouseOver` 的 `DataTrigger` 一并删除，各只余 19×19 彩色 `<Ellipse>` 于 `:51` / `:59` / `:67`）；残留复核 `src\**`（102 个源文件，排除 bin/obj）：`IsPromoted`/`EnsureTrayIconPromoted`/`NotifyIconSettings` 各 0 命中，`MainWindow.xaml` 的 `IsMouseOver` 0 命中、`DataTrigger` 0；保留项清点未受影响：托盘右键菜单 9 项、双击显示窗口、两条气泡、`BuildIcon()`/`Dispose()`、三个 ToolTip + `InitialShowDelay="2000"` + `OnMinimizeDot`/`OnMaximizeDot`/`OnCloseDot`、Dock 五个图标 Path；`build` 0/0、`test` 77/77 |
| 39 | Dock 整份迁移 + 内容居中修复（v1.2.19） | **通过** | ① `build` 0 警告 0 错误、`test` **112/112 passed, 0 failed. RESULT: PASS**（77 → 112，新增 35 条 Dock 断言，一条未删）；② `Fb.Core` 仍无 WPF 依赖（`grep System.Windows src\Fb.Core` 仅命中既有的 `Mvvm\RelayCommand.cs:1 using System.Windows.Input;`），几何层用自定义 `DockRect` 而非 `System.Windows.Rect`；③ 弹簧积分器子步切分有断言钉住 `Step(100)` ≡ `Step(1/30)`，避免 `h·c/m ≈ 104.7` 在 1/60 帧下发散；④ **内容居中像素复核**（125% 缩放，理论项中心 562.25 物理 px）：五项内容中心实测 562 / 668.5 / 774 / 881.5 / 987.5，偏差 0 / 0 / −0.5 / +1 / −0.5；首项透镜 561.5 / 图标 561.5 / 文字 560.5 同心；修前同一项内容中心 549.5（偏左 12.75 物理 ≈ 10 DIP），根因为 `RadioButton.Width = NaN` + 自定义精简模板导致按钮缩到 67.2 宽并左对齐；⑤ 旧实现残留清零：`SpringDriver` / `new Spring(` 全仓 0 引用（`Services\Spring.cs` 已删），`MainWindow.xaml` 227 → 192 行、`MainWindow.xaml.cs` 25,298 → 13,677 字节；⑥ 五项图标改由 `DataTemplate`（`DockIcon0`…`DockIcon4`）提供，图形与颜色绑定未变；⑦ 交付核验 `sha(exe) == sha(SHA256.txt) == fb8ae2f3…`，`package.ps1 -Target Verify` 五项全 ok |
| 40 | 空闲占用优化：内存数字降频 + 不可见页面不采样（v1.2.20） | **通过** | ① `build` 0 警告 0 错误、`test` **112/112 passed, 0 failed. RESULT: PASS**（一条未删）；② 改动仅 UI 层两处：`MainViewModel` 加 `MemoryTickDivisor = 2` 降频、`MemoryPanelViewModel.IsVisible` + `MemoryPanelView.IsVisibleChanged`/`Loaded` 门控；③ 实测主控制页 30 秒均值 **1.01% → 0.83%** 单核，最小化 20 秒 0.73% → **0.31%**，`WorkingSet 189.6 MB`；④ 归因排查全部实测排除：Dock（静止即 `StopClock()`，`Visibility="Collapsed"` 对照 CPU 未降）、30 秒内存定时器、`Thread.Sleep` 空闲探测、`RefreshGateStatus`（`ReferenceEquals` 短路）、前台切换处理（关引擎后仍 1.3%）；⑤ 大头不可改：分层窗口整窗软件渲染（最小化 0.31% vs 还原 1.95%）、前台切换的 `FlushFileBuffers` 崩溃安全红线；⑥ 未做代码瘦身（用户明确否决），`FloatingDock.cs` 826 / `ShellServices.cs` 802 / `MainViewModel.cs` 714 / `App.xaml` 966 行保持原状 |
| 41 | 自动跳过「反复抢前台」的程序（v1.2.21） | **通过** | ① `build` 0 警告 0 错误、`test` **120/120 passed, 0 failed. RESULT: PASS**（v1.2.20 的 112 条一条未删 + 新增 8 条）；② 规则纯计算无 Windows 依赖 `src\Fb.Core\Policy\ForegroundJitterGuard.cs`：60 秒内进前台 ≥5 次且平均停留 <6 秒 → 跳过 5 分钟，不写白名单不持久化；③ **有键鼠输入时一律不判定**（`src\Fb.Core\Policy\UserActivity.cs`，复用 `UserIdleProbe.Capture()`，探测失败按有活动处理）；④ 旧前台降回也查 `IsJitterSkipped`，否则规则失效；⑤ 8 条断言钉住边界（抖动要认、正常切换不许误伤、用户切窗口不许误伤、窗口过期清账、300 秒解除、pid≤0 忽略、Reset 清空）；⑥ 真机：UIAutomation 读到勾选框「自动跳过反复抢前台的程序」默认 On，切换后 `config.json` 的 `ui.autoSkipJitter` 由 `true`→`false`→`true` 正确往返；引擎启动后 75 秒无 `event=jitter-skip`、`engine-initial-apply rows=588 decisions=297` 正常；⑦ **未做机器验证**：后台进程无法 `SetForegroundWindow` 造抖动场景，规则靠断言覆盖，真机等日志 `event=jitter-skip` 复核 |
| 42 | 日志保留策略真正生效（v1.2.22 新增） | **通过** | ① 真机 `logs\` 文件数 **77 → 5**（清理前 77 个 / 244,033 字节）；② 连续启动 10 次后 `fb-*.log` 计数 **= 1**（不空转造文件）；③ 新增断言：`maxFiles=3` 写 20 条后目录中 `fb-*.log` **≤ 3** 且当前文件仍可追加；④ `build` 0 警告 0 错误、`test` **128/128 PASS**（基线 120，+8）；⑤ 调用点已上提至 `OpenStreamLocked` 成功后（`TrimOldFilesLocked`）、`_currentPath` 硬豁免（L386）、排序改文件名日期+序号（L372）、`NextFileIndex` 改当日最大序号+1（L444-465）；⑥ 文件格式与异步泵语义未改 |
| 43 | sessions 保留策略 + 启动扫描两阶段浅判（v1.2.22 新增） | **通过** | ① `build` 0 警告 0 错误、`test` **153/153 PASS**（基线 128，只增不减，+25）；② 真机 dryRun（真实目录，只读）：keepDays=7 → `planned=0 deleted=0`（760 个文件全在 7 天内，`kept-unsealed=3 kept-recent=757`）；keepDays=1 → `planned=129`；③ 三条交叉核对全 True：`PLANNED_MATCHES_EXPECTED` / `ALL_UNSEALED_KEPT` / `ALL_GATE_KEPT`（**623 个门禁文件无一进清单**）；④ 副本真删 `keepDays=1`：删 129 个 / 释放 26,160,314 字节，`COPY_DELETED_EXACTLY_MATCHES_PREVIEW=True`、`COPY_MISSING_UNSEALED=0`、`COPY_MISSING_GATE=0`、`failed=0`；⑤ 真实目录全程未删任何文件（验证前后 **760/760**，未封口的 3 个全在；后续 760→768 是 F10 测试污染，非本任务代码所为）；⑥ 性能同机同输入：★同进程交替 A/B 真实目录中位 **179 ms → 43 ms（−76.0%）**、副本 151 → 40 ms（−73.5%）；多轮独立进程热缓存 **689 → 144 ms（−79.1%）**；⑦ **端到端 `recover --stale` 未达 −80%**，已定量定位：热缓存下扫描仅占端到端 **0.7%**（新版 scan 42–47 ms vs RecoverAll 6,328–6,334 ms），基线版扫描占 2.4–2.5%（161–176 ms vs 6,589–6,936 ms），95% 以上耗时是回滚本身（374–507 次 restored、436 次 skipped-gone、1 次 failed 的属性读写），扫描优化在数学上不可能让端到端降 80%；⑧ `event=recover-scan files=760 closed-skipped=757 parsed=3 elapsedMs=136` 已实证落盘；`event=startup-recovery` 文本未改（`EngineHost.cs:463` 原样） |
| 44 | 浅色主题 + 跟随系统（v1.2.22 新增，原 W7） | **通过** | ① 新增 `Themes\Dark.xaml` / `Themes\Light.xaml`，各 **59 键**且键集合完全相同（脚本核对）；深色取值 = 改前字面量，**深色观感零回归**；② 对比度按**从截图实测像素**算 WCAG（非拿预设色表自证）：窗口背景 `#FFFFFF`/`#1C1C1E` = **17.01**；卡片与正文 `#FFFFFF`/`#1B5FD9` = **5.70**；次级文字 `#5F6368` on 白 = **5.85 / 6.05**；主按钮 `#1B5FD9`/白字 = **5.70**；输入框描边 `#8E8E98` on 白 = **3.24**（非文本，要求 ≥3.0）；Dock 未选中/选中文字 = **5.60 / 5.27** —— 全部达标；③ 切换**双向可逆**：深→浅→深三次取色回到与初始完全一致的值（`#1B1B1D / #0B0C0F / #9AA0A6 / #26282C / #2B2D30`）；④ 三档确认：**跟随系统**（浅色(1)→浅色、深色(0)→深色）、**固定深色**（浅色(1) 时仍 `#1B1B1D / #2B2D30 / #282A2C`，`themeMode=Dark`）、**固定浅色**（深色(0) 时 `#F4F4F6 / #FFFFFF / #F3F3F3`，`themeMode=Light`）；⑤ **无白底白字**：深色特征色 `#3A3D44`、`#4C8DFF` 采样命中 **0** 像素（仅残留 115 个 `#2B2D30` 像素在 Dock 文字抗锯齿边缘，非未主题化残留）；⑥ **边框可见**：`InputBorderBrush #8E8E98` 精确命中 **3734** 像素，落在 TextBox（y=295/362）与 ListBox（y=375/512）整行边界；⑦ 115 处颜色引用改 `DynamicResource`；⑧ `build` 0/0、`test` **171/171 PASS**；⑨ 强调色不用深色那个 `#4C8DFF`（白底上只有 **3.20**，不达 AA），浅色改用 `#1B5FD9`（亮度 0.1343 ≤ 0.1833，白底与外字双过 5.70/5.70） |
| 45 | 浅色细节精调（v1.2.22 新增，原 T9） | **通过** | ① 底部遮罩抽成主题键 `ScrimBrush`（**不是隐藏**，`MainWindow.xaml:168-179`）：浅色下底部由近黑变 **`#EFEFF3`** 与窗口底同值 → 黑带消失，深色保持 **`#07080A`**；② 6 处阴影按浅色重标定降到 **30%–40%**（依据：浅底反射率 ≈ 1.0 vs 深底 ≈ 0.026，同一黑影视觉权重高一个数量级；T8 §6.6 已实测到浅色下「卡片周围可见更明显的灰色光晕」）；③ Dock 透镜：**未照建议改成低 alpha 黑**——实测选中项文字用 `AccentBrush #1B5FD9` 压条体 `#F3F3F3` 对比度仅 **5.13**，余量太窄；改按主题公式取色，实测与公式精确吻合（dark `#484A4B` / light `#E7ECF6`）；④ 焦点环：浅色改 `Fill=#00000000`（全透明）+ `Stroke=#1B5FD9` + 2 DIP 描边 —— 照搬深色实心块虽对比度够（5.37）但**会把选中项图标与文字整个盖住**；UIA `SetFocus` 触发实测出现 `#1B5FD9` 描边；⑤ 状态点三色浅色对比度 **1.88 / 2.03 / 2.64 → 6.05 / 6.33 / 6.24**；⑥ 字典由 43 键扩到 **59 键**（新增 `ScrimBrush` + 6 个 `DropShadowEffect` + 6 个 Dock 键 + 3 个 `StatusDot*Brush`）；⑦ `build` 0 警告 0 错误、`test` **171/171 PASS**；⑧ **未改**：深色键盘焦点环对比度仅 **1.38**（`#1AFFFFFF` on `#2B2D30`），属 T8 之前既有弱点，本轮明确「深色保持现状」 |
| 46 | 打包三连 + 部署 + 自启通道核对（v1.2.22 新增） | **见下方 §46** | `Publish` / `Verify` / `SelfTest` 三条 exit 0；部署位 `FileVersion = 1.2.22.0`；三处自启通道实际指向逐条列出 |

统计：通过 38 条，未执行 8 条，不通过 0 条（共 46 条）。
（未执行的 8 条全部是「本机无法安全制造该场景」，逐条写了原因与用户自测步骤，无一条写成通过。）

---

## 1. 普通权限（非管理员）运行并生效 —— 通过

方法：用测试脚本把交付 exe 拉起来，引擎作用域限制在脚本自己启动的 `notepad.exe` 上
（`FB_UI_ONLY_PIDS=<helper pid>`，避免碰到用户真实进程），点大开关，再读日志。

```powershell
Set-Location <项目根>
powershell -NoProfile -ExecutionPolicy Bypass -File .\package.ps1 -Target SelfTest
```

原始输出（截取判定相关行）：

```text
[package.ps1] target=SelfTest root=<项目根>
[package.ps1] delivery=<交付目录>

== SelfTest: <交付目录>\ForegroundBooster.exe
processes visible to this shell : 327

== 2) process visibility (engine scoped to one notepad we started)
helper pid 9920 priority before: Normal
clicked the power button
log line: 2026-11-22T14:09:10.551Z [INFO] event=engine-initial-apply rows=44 decisions=329
helper priority while on: Idle
```

判定：非管理员身份下，优先级写入真实生效（`0x20 Normal -> 0x40 Idle`），且枚举到 329 个进程。
补充：身份与环境核查

```text
user=%COMPUTERNAME%\%USERNAME% admin=False
```

## 2. 管理员权限运行 —— 未执行

原因：提升权限必须经过 UAC 交互（`Start-Process -Verb RunAs` 会弹同意框），本机自动化拿不到点击，
而「以管理员重新启动」按钮的行为依赖用户点「是」。强行绕过等于改系统安全设置，不做。

用户自测步骤：
1. 打开 `<交付目录>\ForegroundBooster.exe`，「设置」标签 → 点「以管理员重新启动」→ UAC 点「是」。
2. 重新打开后回到「设置」，确认权限状态显示为管理员（程序会自己显示当前是否提权）。
3. 「内存清理」标签 → 勾选「同时清理低优先级的待命页（仅管理员）」→ 点手动清理，观察结果行是否给出回收数字。
4. 期望：普通权限下该复选框不可用/提示需要管理员；提权后可用。若提权后仍提示无权限即为缺陷。

## 3. 反作弊游戏（PUBG / TslGame.exe）—— 未执行

原因：本机没有游戏本体（`TslGame.exe` 未在运行），无法真跑。反作弊是**零容忍**场景，
不能靠"看代码觉得没问题"下结论。

用户自测步骤：
1. 先启动游戏到大厅（此时 `TslGame.exe` 在运行）。
2. 再启动 `<交付目录>\ForegroundBooster.exe`，开启大开关，切回游戏正常玩 10 分钟。
3. 观察是否出现反作弊报错/踢出/封禁提示；同时看主列表里是否出现过 `TslGame.exe`。
4. 期望：`TslGame.exe`、`vgc`、`vgk`、`EasyAntiCheat*`、`BEService`、`BEDaisy`、`mhyprot*` 一律
   不出现（白名单第 2 层）。**若出现，立即关闭并保留 `%LOCALAPPDATA%\ForegroundBooster\logs\`
   目录作为证据。** 未执行前请不要把本程序与反作弊游戏同时使用。

## 4. DRM 受保护视频（Netflix / 爱奇艺等）—— 未执行

原因：受保护内容需要正版订阅登录，且判断标准是"播放是否卡顿/掉帧"，属于人眼主观观察项；
本机自动化无法给出可信结论。

用户自测步骤：
1. 浏览器播放 DRM 视频（Netflix 或任意受保护流媒体）1080p，观察 3 分钟基线。
2. 开启本程序大开关，继续播放 3 分钟，对比是否掉帧/黑屏/播放中断。
3. 期望：白名单第 2 层覆盖 `vgc/vgk/EasyAntiCheat/BEService/BEDaisy/mhyprot*`，
   浏览器与解码进程（含 GPU 相关容器）不在压制名单内，播放无变化。

## 5. 休眠 / 唤醒后状态 —— 未执行

原因：测试机会进入休眠，而这是用户正在使用的主力机（远程会话中），未经授权不能做。

用户自测步骤：
1. 开启大开关，记下主列表行数与某个后台进程的优先级（任务管理器 → 详细信息 → 右键列「基优先级」）。
2. 合盖/开始菜单休眠 10 秒后唤醒，等 30 秒。
3. 看主列表是否还在（会话应当保持）、被调整进程的优先级是否仍是压制值、前台程序是否恢复正常调度。
4. 再点「立即恢复全部」，确认全部回到原始值。若唤醒后列表清空但进程仍被压制，请保留日志报缺陷。

## 6. 蓝屏 / 断电重启后 —— 未执行

原因：不可安全制造（会丢用户的未保存数据）。
说明：本用例与 #7 走同一段代码（`EngineHost` 启动时扫描 stale session 并回滚），
#7 已用强杀模拟了"进程没机会清理就消失"的情形并实测通过；区别只在"重启前文件系统是否干净"。

用户自测步骤：非正常关机/蓝屏后重新开机，直接启动 `<交付目录>\ForegroundBooster.exe`，
在日志里搜索 `event=startup-recovery`，`restored=` 应大于 0，且主列表里不应残留已崩溃那次的条目。

## 7. 强杀进程后自愈 —— 通过

方法：开启大开关（唯一目标是我自己启动的 `notepad.exe`，其 baseline 优先级被我钉成 `Normal`），
然后用 `Process.Kill()` 强杀 GUI（不给它任何清理机会），再重新启动同一 exe，观察日志与 helper 优先级。

原始输出：

```text
== 3) force-kill and restart (crash self-heal)
log line: 2026-11-22T14:09:14.623Z [INFO] event=startup-recovery stale=1 restored=3
helper priority after restart: Normal
```

崩溃前 helper 被压到 `Idle`，重启后自动回到 `Normal`——说明 stale session 被找到并回滚。

会话文件层面的证据（`%LOCALAPPDATA%\ForegroundBooster\sessions\20261122-220910-29012-dbcd76dc.jsonl`，
10 行，`Get-Content <该文件> -Encoding UTF8 | % { $_ | ConvertFrom-Json } | Group-Object op`）：

```text
lines=10

Name             Count
----             -----
session-open         1
change               4
restore              4
session-closed       1

== change fields
change field=PriorityClass 0x20 -> 0x40
change field=PowerThrottling stateMask=0,executionSpeed=0 -> stateMask=1,executionSpeed=1
change field=MemoryPriority 5 -> 1
change field=IoPriority 3 -> 0
== restore fields
restore field=IoPriority result=skipped:not-supported
restore field=MemoryPriority result=restored
restore field=PowerThrottling result=restored
restore field=PriorityClass result=restored
```

最后一行：

```json
{"ts":"2026-11-22T14:09:14.6211004Z","op":"session-closed","sessionId":"20261122-220910-29012-dbcd76dc","app":"Fb.Core.Restorer","reason":"recovered-on-start"}
```

事后用 CLI 复核残留（注意：`verify` 必须带 `--session`，不带会以 exit=2 报用法错；
若 `%TEMP%\fb-vizcheck` 已清理，先按第 8 条里的复制命令重建它）：

```powershell
& "$env:TEMP\fb-vizcheck\Fb.Cli.exe" verify --session 20261122-220910-29012-dbcd76dc
```

```text
[verify] closed=true closeReason=recovered-on-start partialLinesDiscarded=0 malformedLines=0
[verify] #1 pid=9920 field=PriorityClass before=0x20 after=0x40 -> skipped-gone gone
[verify] #2 pid=9920 field=PowerThrottling before=stateMask=0,executionSpeed=0 after=stateMask=1,executionSpeed=1 -> skipped-gone gone
[verify] #3 pid=9920 field=MemoryPriority before=5 after=1 -> skipped-gone gone
[verify] #4 pid=9920 field=IoPriority before=3 after=0 -> skipped-gone gone
[verify] restored 0 / total 4, residual 0, skipped 4(changed-by-others=0, gone=4, other=0)
```

再确认当前无遗留 stale 会话：

```text
[recover] scanned sessions=0 stale=0 recovered=0 skippedLive=0 unreadable=0
[recover] total restored 0, skipped-changed 0, skipped-gone 0, failed 0
```

判定：通过。**同时记录一个真实缺陷级现象**（不影响本用例结论，但用户必须知道）：
`IoPriority` 这一步在崩溃恢复时返回 `skipped:not-supported`（复现时 helper 是记事本的启动代理进程，
句柄在恢复瞬间已经不可用）。`restored=3` 而不是 4 就是这个原因——**对短命/已退出进程，IO 优先级
无法回滚**；进程本身已消失，因此无实际残留（`residual 0`），但如果你观察到某个进程的 IO 优先级
在崩溃后仍是被压制的值，请以 `verify` 的输出为准并报缺陷。

## 8. 白名单零误伤 —— 通过

方法：用同仓库的只读命令 `Fb.Cli snapshot`（只读取、不写入；`--no-io-priority` 进一步避免触碰 IO 优先级）
导出全机快照，检查每个进程的判定分类与归因。为了让这份代码不被 `<沙箱目录>` 沙箱影响，
把 CLI 的构建产物复制到 `%TEMP%\fb-vizcheck\` 再运行（`%TEMP%` 不在沙箱名单内）。

```powershell
$dst = Join-Path $env:TEMP 'fb-vizcheck'
New-Item -ItemType Directory -Path $dst -Force | Out-Null
$bin = '.\src\Fb.Cli\bin\Release\net8.0-windows'
Copy-Item "$bin\Fb.Cli.exe","$bin\Fb.Cli.dll","$bin\Fb.Cli.deps.json","$bin\Fb.Cli.runtimeconfig.json","$bin\Fb.Core.dll" $dst -Force
& "$dst\Fb.Cli.exe" snapshot --json --quiet --no-io-priority > "$env:TEMP\fb-snap-c.json"
```

原始输出（`count` 字段 = 327，逐项统计）：

```text
count field = 327 ; processes array = 327

== classification distribution

Count Name
----- ----
  180 normal
  135 system
   12 whitelist

== classifyReasons distribution (flattened)
Count Name
----- ----
  129 session0
    6 system32-core:svchost
    4 layer1:nvcontainer
    1 layer1:explorer
    1 layer3:processlasso
    1 layer3:wallpaper64
    1 default-light-only
    1 layer1:csrss
    1 layer1:nvdisplay.container
    1 layer1:dwm
    1 layer1:sihost
    1 layer1:winlogon

== whitelist-relevant names present
explorer           pid=12936   class=whitelist reasons=layer1:explorer+default-light-only
dwm                pid=2324    class=whitelist reasons=layer1:dwm
msmpeng            pid=5608    class=system   reasons=session0
processlasso       pid=11068   class=whitelist reasons=layer3:processlasso
audiodg            (not visible in this snapshot)
lsass              pid=1880    class=system   reasons=session0
csrss              pid=1696    class=system   reasons=session0
csrss              pid=1796    class=whitelist reasons=layer1:csrss
svchost            pid=2036    class=system   reasons=session0
svchost            pid=1680    class=system   reasons=session0
```

判定：通过（分类层面）。三层白名单**逐条命中**：系统/合成层（`explorer`/`dwm`/`csrss`/`sihost`/
`winlogon`/`nvcontainer`/`nvdisplay.container`）、共存工具层（`processlasso`/`wallpaper64`）。
另有 129 个 session 0 进程与 6 个 `system32-core:svchost` 被判 `system` 完全跳过。
说明：`explorer` 额外带 `default-light-only`（即使不在白名单也只会被轻度处理）。
本快照是**判定结果**而非写入结果——真正的零写入还依赖引擎只对 `normal` 分类动手，该路径由
59 个单元测试（#9/#10 段落里给的命令）与 #1 的实写测试交叉覆盖。

## 9. PID 复用安全 —— 未执行（机制有证据，无法安全构造真实场景）

原因：要制造 PID 复用必须让系统在回收 PID 前先有记录、再把 PID 分配给另一个进程。在不干扰用户
日常使用的前提下无法稳定复现（也不该为了测试去刷进程）。

已有的机制证据（非"预期通过"，是**读出来的事实**）：
- 每条 change/restore 记录都带 `pid` + `createTimeUtc` + `creationFileTime`（见 #7 的 jsonl 原文，
  例如 `"pid":9920,"createTimeUtc":"2026-11-22T14:09:05.2833446Z","creationFileTime":134398301452833446`），
  回滚前用创建时间比对，PID 被复用即视为"不是同一个进程"。
- #7 里 helper 进程消失后，`verify` 对全部 4 个字段返回 `skipped-gone`（而不是盲写），
  说明"目标不存在"是被显式识别并跳过的，不会写到同 PID 的陌生人身上。
- 单元测试覆盖该逻辑，本机实跑：

```powershell
& '%USERPROFILE%\AppData\Local\Microsoft\dotnet\dotnet.exe' run --project tests\Fb.Tests -c Release
```

```text
59/59 passed, 0 failed.
RESULT: PASS
```

用户自测步骤（可选，想亲自验的话）：开启后记下某个后台进程的 PID，正常关闭它让系统回收该 PID，
再启动大量进程使 PID 被复用，然后点「立即恢复全部」，确认这次回滚**没有**动到那个新进程。

## 10. 与 Process Lasso 共存 —— 通过

方法：同 #8 的快照（Process Lasso 本机在运行，PID 11068）。

```text
processlasso       pid=11068   class=whitelist reasons=layer3:processlasso
```

判定：通过。Process Lasso（以及 Wallpaper Engine 的 `wallpaper64`）命中第 3 层共存白名单，
分类为 `whitelist`，引擎不会改写其优先级/EcoQoS/内存优先级，避免两套调度器互相打架。
补充实测：#1 的测试期间 Process Lasso 一直在线且未被本程序触碰（测试只作用于自建 helper）。

## 11. 多屏 / DPI 切换 —— 未执行

原因：判断标准是"窗口在不同 DPI 屏之间拖动是否模糊/错位"，既需要改显示设置（未授权），
也需要人眼确认（自动化截图无法替代）。

用户自测步骤：把主窗口从 4K 屏（150% 缩放）拖到 1080p 屏（100% 缩放）再拖回，
看标题栏、表格列宽、按钮文字是否清晰、有无错位；托盘图标是否仍然可点。
期望：manifest 已声明 PerMonitorV2，窗口跟随 DPI 变化重绘，不出现模糊拉伸。

## 12. UAC 拒绝（点「以管理员重新启动」后取消）—— 未执行

原因：需要人工在 UAC 弹窗点「否」，自动化点不到；且这一步会触碰系统提权流程。

用户自测步骤：「设置」→「以管理员重新启动」→ 在 UAC 弹窗点「否」，
确认原程序仍然正常运行、没有退出、没有残留的第二个空实例、托盘图标仍在。
若点「否」后原窗口消失即缺陷。

## 13. `<沙箱目录>` 下可见性降级 —— 通过

这是本次交付最关键的结论（也是必须把 exe 放在 `<交付目录>` 的唯一理由），实测三组数据：

（a）交付位置 `<交付目录>`：GUI 引擎枚举 **329** 个进程

```text
log line: 2026-11-22T14:09:10.551Z [INFO] event=engine-initial-apply rows=44 decisions=329
```

（b）`<沙箱目录>` 下的同一份代码（`Fb.Cli.exe snapshot`，`--no-io-priority` 只读）：

```powershell
& '%USERPROFILE%\AppData\Local\Microsoft\dotnet\dotnet.exe' run `
  --project .\src\Fb.Cli\Fb.Cli.csproj -c Release --no-build -- `
  snapshot --json --quiet --no-io-priority
```

```text
process/decision count = 29
```

（c）`<沙箱目录>` 下的 GUI 直接被宿主拦截，**根本起不来**：

```text
== direct Start-Process attempt (no harness)
FAILED: 由于出现以下错误，无法运行此命令: The operation was canceled by the user。
hresult: 0x80131509
```

判定：通过（并且比预期的"静默失效"更严重）。同一时刻同一个 PowerShell 会话自己能看到 327 个进程，
而位于 `<沙箱目录>` 的进程只能看到 29 个；GUI 版本路径下则直接报 `ERROR_CANCELLED`。
结论：**exe 必须留在 `<交付目录>`（或 `%LOCALAPPDATA%` 等非沙箱目录）**，这一点已写进
`如何运行.txt`、`README.md`、`docs\USER-GUIDE.md`。

---

## 14. 内存门禁：机器不空闲时不清理 —— 通过（v1.2 新增）

方法：GUI 从 `%LOCALAPPDATA%\FbUiTest\` 启动、`FB_UI_ONLY_PIDS` 限定只对脚本自建的 helper
生效，把 `ui.logLevel` 临时调到 Debug，点开引擎后等 30 秒定时器自己跑一轮，读日志。

原始输出（机器正在被使用、CPU 不够闲）：

```text
2026-11-23T17:41:12.9Z [INFO] event=mem-clean-gate cpuIdle=66.9 inputIdle=5.1 fullscreen=false decision=skip reason=cpu-busy dryRun=false cpuSampleMs=1000 failures=cpu-busy(66.9<80)
2026-11-23T17:41:12.9Z [INFO] event=memclean-auto-skipped trigger=interval skipToken=skipped:cpu-busy nextCheckUtc=2026-11-23T17:47:36.3621672Z
```

判定：通过。门禁如实挡住了这一轮，并把「下次检查时间」算给了 UI（页面上显示
「已跳过 / 还没到检查时间点 / 下次检查 05:49:42」，截图 `v11-gate-notdue.png`）。
> 注：当时的 CPU 门槛还是默认 80%；v1.2 交付前根据本机实测（桌面静置整机空闲率
> 只有 66–71%，80% 会让自动清理永远等不到）已把默认调到 **60%**，日志里的 `(66.9<80)`
> 是调参前的原文，保留不改。

## 15. 内存门禁：机器空闲时才清理 —— 通过（v1.2 新增）

同一环境，等机器真正空下来（键鼠停了 10 分钟、CPU 空闲 83%）后的下一轮：

```text
2026-11-23T17:49:42.8Z [INFO] event=mem-clean-gate cpuIdle=83.0 inputIdle=10.2 fullscreen=false decision=run reason=idle
2026-11-23T17:49:42.8Z [INFO] event=memclean-auto trigger=interval candidates=0 trimmed=0 userActive=False cpuIdle=83.0 inputIdle=10.2 fullscreen=false decision=run reason=idle
```

判定：通过。门禁三值都满足后才执行，`candidates=0 trimmed=0` 是因为本次作用域只有一个
自建 cmd helper（工作集远小于 300 MB 阈值），所以没有候选——**没有任何真实进程被修剪**。
界面同步显示「已执行清理 / 机器空闲（门禁通过）/ CPU 空闲 83.0%、键鼠空闲 10.2 分钟、
前台全屏 否」，截图 `v10-gate-run.png`。

## 16. 电源页：安装/切换幂等，且绝不自作主张 —— 通过（v1.2 新增）

```text
# 幂等：连续两次 apply 同名方案，方案总数不变
powercfg /list 前: 8 个方案
apply #1  ->  list 中「也许可能非常好用」命中 1 个
apply #2  ->  list 中「也许可能非常好用」命中 1 个（未新增重复项）
powercfg /list 前/后逐字节相同: True

# 不自作主张：启动前 / 启动后 / 运行中三轮 getactivescheme 完全一致
启动前: 电源方案 GUID: 946d891b-2aa7-4524-b47a-285214253165  (也许可能非常好用)
启动后: 电源方案 GUID: 946d891b-2aa7-4524-b47a-285214253165  (也许可能非常好用)
```

日志侧同证：

```text
2026-11-23T18:19:21.5Z [INFO] event=power-observe phase=start scheme="也许可能非常好用" guid=946d891b-... admin=False (read-only, no auto-switch)
2026-11-23T18:19:21.5Z [INFO] event=power-observe phase=running scheme="也许可能非常好用" guid=946d891b-... admin=False (read-only)
```

判定：通过。**未实测**的是真 `/import`、`/setactive`、`/delete` 的写入路径——需要管理员，
且会改到用户当前正在用的方案，本次没动（与 #2 同一个缺口，自测步骤见下）。

## 17. 深色主题下弹层文字可读 —— 通过（v1.2 新增）

v1.0.x 的老问题：WPF 默认 `ComboBox` 下拉项与 `ToolTip` 是系统白底，而全局
`Foreground` 被设成浅灰 `#E8EAED`，于是白底浅字看不清。v1.2 做法：`App.xaml` 里给
`ComboBoxItem` / `ToolTip` 换成自绘深色模板。

证据：`docs\screenshots\v2-settings-combo.png`（诊断日志「级别」下拉展开，深底浅字可读）；
`docs\screenshots\v20-tooltip-dx76.png`（窗口按钮悬停提示「最小化窗口」，深底浅字）。

```text
# 悬停后同进程多出的弹层窗口
hover dx=76 -> windows=2 small=1
   6038696 class=HwndWrapper[ForegroundBooster;;...] rect=476,134 190x32   <- ToolTip「关闭窗口（最小化到托盘）」
```

判定：通过。

---

## 18. 启动冷却期 + 开启来源署名（v1.2.1 新增）—— 通过

背景：2026-11-24 02:33 出现一次「GUI 起来之后引擎自己开着」的怀疑（详见
`docs/INCIDENT-2026-11-24.md`）。排查确认代码里能开引擎的入口只有主窗口开关与托盘菜单，
启动路径不调 `Start()`；两次受控复现都没重现。为把这类事情变成**可观测、可拦截**，
v1.2.1 加了三项：`trigger` 署名、启动 5 秒冷却期、`startup-done` 自述日志。

方法：把 bin 同步到 `%LOCALAPPDATA%\FbUiTest` 启动（`FB_UI_ONLY_PIDS=<自建 cmd helper>` +
`FB_LOG_LEVEL=debug`），用 UIAutomation 在**启动后 1.7 秒**点「已关闭 · 点击开启」，
再等过 5 秒点第二次，最后点「已开启 · 点击关闭并恢复」。

原始输出：

```text
window found at 1.5s
target = '已关闭 · 点击开启' at 1.7s
2026-11-23T18:46:48.359Z [INFO] event=startup-done engine=stopped auto-start-engine=false
2026-11-23T18:46:48.550Z [WARN] event=engine-start-blocked reason=startup-cooldown trigger=user-click:main
sessions 新增 = 0                              <- 冷却期内点击，一个进程都没碰

当前开关名 = '已关闭 · 点击开启'（此刻已过冷却期）
2026-11-23T18:47:02.248Z [INFO] event=engine-start session=20261124-024702-53712-d021dfc6 tier=Standard trigger=user-click:main scope=1pids
2026-11-23T18:47:02.608Z [INFO] event=engine-initial-apply rows=44 decisions=371
helper 56040 优先级 = Idle                     <- 作用域只有 helper，署名正确
新会话首行 trigger = user-click:main

2026-11-23T18:47:35.429Z [INFO] event=engine-stop reason=已关闭并恢复 restored=3 residual=0
helper 56040 优先级 = Normal                   <- 关闭后完整还原
[verify] restored 3 / total 4, residual 0, skipped 1(changed-by-others=0, gone=1, other=0)
exit = 0
```

判定：通过。冷却期确实挡住了启动瞬间的开启请求（sessions 新增 0、无进程被改），
冷却期后正常开启且 `trigger` / `scope` 都写对了，关闭后 `restored=3 residual=0`、`verify` 退出码 0。

---

## 未执行项清单（8 条）与原因归类

| 需要什么才能真跑 | 用例 |
|---|---|
| 游戏本体 + 反作弊环境（高风险，不建议在本机试） | #3 |
| 正版流媒体订阅 + 人眼判断 | #4 |
| 授权让主力机休眠 / 蓝屏 / 断电 | #5、#6 |
| 改系统显示设置 + 人眼判断 | #11 |
| 人工在 UAC 弹窗里点击 | #2、#12 |
| 能安全制造 PID 复用（无法不干扰用户） | #9 |

## 19. 记忆运行总开关（v1.2.2 新增）—— 通过

验证「上次开着 → 下次启动自动开」是否真的落到配置里，以及关闭时是否把意图置回 false。

```text
# 先把意图清成 false，再手动启动（不弹框、窗口可见），过了 5 秒冷却期点「已关闭 · 点击开启」
after enable -> engineEnabled=True  engineTier=Standard
19:17:21.689Z [INFO] event=engine-start session=20261124-031721-16936-bfb96777 tier=Standard trigger=user-click:main scope=1pids
19:17:21.849Z [INFO] event=engine-initial-apply rows=44 decisions=265

# 再点「已开启 · 点击关闭并恢复」
after disable -> engineEnabled=False  engineTier=Standard
19:17:33.381Z [INFO] event=engine-stop reason=已关闭并恢复 restored=3 residual=0
helper prio: Normal
```

意图为 false 时的启动路径：

```text
19:16:42.824Z [INFO] event=auto-resume skipped reason=last-run-was-off
19:16:42.824Z [INFO] event=startup-done engine=stopped rememberedEnabled=false rememberedTier=Standard
```

## 20. 开机自启双通道写入/清除（v1.2.2 新增）—— 通过

`schtasks /create /sc onlogon` 在本机非管理员下返回 `ERROR: Access is denied.`，所以自启不走计划任务，
改用「注册表 Run 项 + 启动文件夹快捷方式」双通道，两处任一存在即算开启。

```text
--- 设置页复选框为 On（Run 项已存在时的初值）---
--- Toggle OFF ---
  state=Off
  Run value: []
  lnk exists: False
--- Toggle ON ---
  state=On
  Run value: ["%USERPROFILE%\AppData\Local\FbUiTest\ForegroundBooster.exe" --autostart]
  lnk exists: True
  lnk target: %USERPROFILE%\AppData\Local\FbUiTest\ForegroundBooster.exe
  lnk args:   --autostart
  lnk wd:     %USERPROFILE%\AppData\Local\FbUiTest
```

（验收用的是 `%LOCALAPPDATA%\FbUiTest` 里的构建产物，测完已把用户真实的自启两处还原为
`%USERPROFILE%\Desktop\一些工具\前台增效器\ForegroundBooster.exe`。）

## 21. 自启静默驻留 + 按记忆档位自动开（v1.2.2 新增）—— 通过

以 `--autostart` 启动（等价于开机自启那条命令），意图为 true，作用域仍锁在自建 helper 上：

```text
19:15:19.896Z [WARN] event=app-launch launch=autostart version=1.2.1
19:15:19.895Z [INFO] event=app-start version=1.2.1 elevated=False fbElevated=- logLevel=Error launch=autostart
19:15:21.079Z [INFO] event=tray-ready
19:15:21.083Z [INFO] event=auto-resume scheduled delaySec=12 tier=Standard
19:15:21.084Z [INFO] event=startup-done engine=stopped rememberedEnabled=true rememberedTier=Standard
19:15:33.107Z [INFO] event=engine-start session=20261124-031533-6172-6fe2eecb tier=Standard trigger=auto-resume:lastrun scope=1pids
19:15:33.121Z [INFO] event=auto-resume result=on
19:15:33.249Z [INFO] event=engine-initial-apply rows=44 decisions=259
gui MainWindowTitle = (空)   # 只驻留托盘，没有弹主窗口
helper prio = Idle           # 只压制了作用域内的 helper
```

收尾用 CLI 把这次自动开启的会话回滚干净：`recover --session 20261124-031533-6172-6fe2eecb`
→ `records 4, restored 3, skipped-changed 1, failed 0, residual 0`；`verify` → `restored 4 / total 4, residual 0`，exit=0。

## 22. 启动冷却期可见化（v1.2.3 新增）—— 通过

用户报「刚启动几秒钟点开关没反应」。v1.2.1 加冷却期时提示被写进了电源页的 `StatusText`，主控制页看不到。
v1.2.3 把提示搬进主控制页并做成倒计时：按钮文字、滑块状态、蓝色说明三处同时反映，冷却结束自动撤销。

以 `FB_UI_ONLY_PIDS` 锁定自建 helper 启动，`Start-Process` 后等 1.4 秒截图
（`docs/screenshots/v22-cooldown-tip.png`，`PrintWindow(hwnd, hdc, 2)` 抓窗口自身渲染，不受遮挡影响）：

```text
主按钮      : 准备中 · 4 秒          （滑块变灰、不可点）
右侧状态    : 已停止 / 档位：标准
蓝色提示    : 程序刚启动，正在准备（约 4 秒），开关暂时点不动。
灰色状态行  : 用户白名单已更新（0 项）；已施加的改动不会被自动恢复，请用「立即恢复全部」。
```

再等 4.6 秒截图（`docs/screenshots/v23-cooldown-done.png`）：

```text
主按钮      : 已关闭 · 点击开启      （恢复可点）
蓝色提示    : （已隐藏）
灰色状态行  : 可以了：点开关开始调节。
```

同一份代码 `build.ps1 -Target Build` 0 警告 0 错误、`-Target Test` 77/77 PASS。

## 33. Dock 复刻 FlClash：透镜滑动定位（v1.2.13 新增）—— 通过

FlClash 的 Dock 布局是「每项等宽 + 两端让出 padding」，代入我们的 434 宽 × 5 项：

```
pitch      = (434 - 4*2) / 5      = 85.2
lensWidth  = 85.2 + 4*2           = 93.2
项左边缘    = 4 + 85.2 * i        = 4 / 89.2 / 174.4 / 259.6 / 344.8
透镜 X      = 85.2 * i            = 0 / 85.2 / 170.4 / 255.6 / 340.8
```

三页实测（`FB_UI_START_PAGE=0/2/4`，`PrintWindow` 截图 `docs/screenshots/v32/v33/v34-dock-flclash-*.png`）：

```text
page 0 → 透镜贴左（X = 0）
page 2 → 透镜居中（X = 170.4）
page 4 → 透镜贴右（X = 340.8，右边缘正好 340.8 + 93.2 = 434）
```

尺寸核对：`Dock` 434×68 圆角 34（= 68/2 全圆，对应 FlClash 的 `AppShape.full`）、`DockItem` 85.2×68。详见 `docs/DOCK-FLCLASH.md`。

## 34. Dock 交互三态：悬停放大 / 按下拿起溢出 / 页面横向滑动（v1.2.13 新增）—— 通过

真机验证方式：起自建 `cmd` helper 作 `FB_UI_ONLY_PIDS`（只碰它），GUI 从 `%LOCALAPPDATA%\FbUiTest` 启动，`SetCursorPos` + `mouse_event` 模拟 hover / 按住，**用屏幕抓取而不是 `PrintWindow`**（自裁圆角窗口下 `PrintWindow` 会返回 6 KB 空白图，这是本轮踩到的坑）。

```text
① idle    : dock 全圆角胶囊，透镜贴在第 1 项            → v38-main-dock-idle.png
② hover   : 光标移到「内存清理」，该项出现高亮块 + 放大 5%   → v35-dock-hover.png
③ press   : 按住「内存清理」，高亮块提亮到 #33FFFFFF、
            整项放大 12.5%（68 → 76.5）、上下各溢出 4.25、
            图标与文字变蓝、整条 bar 膨胀 3.69%            → v36-dock-press.png
④ slide   : 点「电源」，旧页（内存清理）向左滑出淡出、
            新页（电源）从右侧滑入，截到两页叠影的中间帧    → v37-dock-slide.png
```

受控作用域旁证：同一轮日志里只有自建 helper（`cmd` / 30648）的四条 `已压制` 记录，`explorer` 与 GUI 自身未被改动。

`build.ps1 -Target Build` 0 警告 0 错误、`-Target Test` 77/77 PASS。

## 35. 窗口圆角抗锯齿 + Dock 静止时停止渲染（v1.2.14 新增）—— 通过

**为什么要有这一条**：v1.2.9 起窗口圆角是 `SetWindowRgn` + `CreateRoundRectRgn` 裁的，区域裁剪是 **1 位掩码，没有抗锯齿**，20 DIP 弧边在 125~150% 缩放下呈 1px 硬阶梯（用户实机指出「圆角的锯齿感有点重」）。v1.2.14 改为分层窗口按 per-pixel alpha 合成，并为此付出软件渲染的代价——所以同时要量它把空闲 CPU 抬了多少。

### 35(a) 圆角抗锯齿 —— 通过

改法：`MainWindow.xaml` 加 `AllowsTransparency="True"` + `Background="Transparent"`，根 `Grid` 外包 `<Border x:Name="ShellRoot" CornerRadius="20" ClipToBounds="True">`；`WindowShape.Apply()` 开头加 `if (window.AllowsTransparency) return;`（分层窗口下不能再叠 1 位区域，那正是锯齿来源），旧路径保留作回退；`StateChanged` 里最大化时把 `ShellRoot.CornerRadius` 归零。

```text
证据 : docs/screenshots/v39-corner-antialiased.png
       右上角放大 3 倍，弧边为「深底 → 中间灰 → 亮底」的渐变过渡，
       不再是 1px 阶梯；内层卡片圆角与外框弧度一致（同为 20 DIP）
```

### 35(b) Dock 静止时停止渲染 —— 通过

根因：`SpringDriver` 挂在 `CompositionTarget.Rendering` 上，启动后从不停止，Dock 静止时也每帧跑一遍弹簧积分。分层窗口让整窗走软件渲染后，这份空转直接可见。

改法：`OnDockFrame` 末尾汇总七条 Dock 弹簧 + 5×2 条条目弹簧的 `IsResting`，全静止则 `_dockClock.Stop()`（任何交互重新 `Start()`）；同时把 `_itemParallax` 的 `restEpsilon` 由默认 0.05 项（= 4.3 px，正好等于磁性偏移最大值，会让吸附停在半路）收紧到 0.005 项（≈ 0.43 px）。

```text
改前（分层窗口 + 常挂渲染）: cpu  7.49 % of one core     ws 201 MB
改后（静止即 Stop）        : cpu  0.10 % of one core     ws 201 MB
交互仍生效                : 悬停 / 按下 / 切页时渲染循环被重新拉起（截图 v40-dock-press-zoom.png）
```

`v40-dock-press-zoom.png`（1680×420，Dock 放大 3 倍）：按住「CPU 拓扑」时高亮块提亮到 `#33FFFFFF`、明显大于其它项并**上下溢出 Dock 边界**、图标与文字变蓝——抗锯齿改造没有破坏 v1.2.13 的拿起态。

### 35(c) 已知权衡（不是缺陷，但不藏）

分层窗口让整个窗口走软件渲染，**文字由 ClearType 子像素抗锯齿退化为灰度抗锯齿**。本机 125% 缩放 2K 屏上看不出差别（截图正文清晰度与 v1.2.13 一致）。若将来觉得字发虚，去掉 `AllowsTransparency` 即可换回区域裁剪，代价是圆角重新出现阶梯。

`build.ps1 -Target Build` 0 警告 0 错误、`-Target Test` 77/77 PASS。

## 复跑全部可自动化项（两条命令）

```powershell
Set-Location <项目根>
powershell -NoProfile -ExecutionPolicy Bypass -File .\package.ps1 -Target Publish    # 重新打包 + 校验
powershell -NoProfile -ExecutionPolicy Bypass -File .\package.ps1 -Target SelfTest   # #1 #7 #13(a) 的证据
```

`Verdict`：#1 #7 #8 #10 #13 #14 #15 #16 #17 #18 #19 #20 #21 #22 #23 #24 #25 #26 #27 #28 #29 #30 #31 #32 #33 #34 #35 #36 #37 #38 #39 #40 #41 有本机原始输出支撑，可复跑；其余 8 条见上表，
需用户在真实场景下执行（管理员提权、反作弊游戏、DRM 流媒体、休眠唤醒、断电重启、
多屏 DPI、UAC 拒绝、PID 复用）。
### 23. 托盘图标自动固定 + 自启兜底（v1.2.4 新增，通过）

实测（2026-11-24 04:05–04:08，非管理员）：

```
# 自启模式启动（engineEnabled=false，避免误开引擎）
2026-11-23T20:05:07.193Z [WARN] event=app-launch launch=autostart version=1.2.4
2026-11-23T20:05:08.026Z [INFO] event=tray-ready
2026-11-23T20:05:08.028Z [INFO] event=tray-promoted exe=<交付目录>\ForegroundBooster.exe
2026-11-23T20:05:08.075Z [INFO] event=auto-resume skipped reason=last-run-was-off
2026-11-23T20:05:08.210Z [INFO] event=startup-recovery stale=0 restored=0

# 注册表核对（只动自己那条）
9090651113405355919 | IsPromoted=1 | <交付目录>\ForegroundBooster.exe

# 主窗口在自启模式下被隐藏（MainWindowHandle=0、标题为空）
pid=25416 title='' handle=0
```

结论：图标记录被标成固定显示；窗口按预期隐藏；自动恢复按记忆关闭。

### 28. 管理员权限自启档（v1.2.8 新增，通过）

用户场景：exe 被勾了「以管理员身份运行」（`~ RUNASADMIN`）时，explorer 拉起 Run 项与启动文件夹
快捷方式会弹 UAC，登录时等于没自启。v1.2.8 增加「管理员权限自启」档：只写一条最高权限的登录
计划任务（`TASK_RUNLEVEL_HIGHEST`），由 Task Scheduler 静默提权。

**失败路径实测（2026-11-24 11:29–11:30，非管理员，`pid=11888`）** —— UIAutomation 勾选该档：

```
admin-cb before=Off
admin-cb after=Off            # 失败后自动回滚，界面不会显示未生效的设定

设置页卡内提示（原文）：
设为「以管理员权限自启」失败：已有同名计划任务由管理员创建，当前权限改不了。
用「以管理员重新启动」再打开一次设置页开关即可永久修好（重建时会把控制权交回当前用户）。
原始错误：拒绝访问。 (0x80070005 (E_ACCESSDENIED))。需要先「以管理员重新启动」，
再打开这个开关。原来的自启设置没有改动。

# 关键：失败后三通道原样保留（实现是先建任务、成功了才删 Run/lnk）
run  = "<安装目录>\ForegroundBooster.exe" --autostart
lnk exists = True
task = <安装目录>\ForegroundBooster.exe runlevel=Limited
```

**成功路径实测（2026-11-24 11:51–11:54，DSH 以管理员身份运行，`IsInRole(Administrator) = True`、系统任务目录可写）** —— 同一条 UIAutomation 流程勾选该档：

```
admin-cb before = Off
admin-cb after  = On                            # 成功，保持 On

设置页卡内提示（原文）：
已设为「以管理员权限自启」（路径：<安装目录>\ForegroundBooster.exe）：
登录计划任务 ✓（最高权限、不弹 UAC）；已移除注册表 Run 项与启动文件夹快捷方式，
避免它们在登录时弹 UAC。

# 计划任务（Get-ScheduledTask ForegroundBooster-AutoStart）
action    = <安装目录>\ForegroundBooster.exe --autostart
runlevel  = Highest                             # ← 关键：TASK_RUNLEVEL_HIGHEST
userid    = %USERNAME%
logontype = Interactive
trigger   = MSFT_TaskLogonTrigger delay=PT20S
state     = Ready

# 另两条通道已按设计清空
run value = (已删除)
lnk       = False

# 任务文件 ACL（SDDL 生效：控制权已交回当前用户，之后普通权限也能改/删）
owner = BUILTIN\Administrators
%COMPUTERNAME%\%USERNAME% | Allow | FullControl

# config 落盘
autoStartRunAsAdmin = True
```

**静默提权实测**：`schtasks /run /tn "ForegroundBooster-AutoStart"` →

```
pid = 25180   parent = 2672 (taskeng/svchost)
cmd = "<安装目录>\ForegroundBooster.exe" --autostart
MainWindowHandle = 0        # 窗口按设计隐藏
Responding = True           24 线程 / 816 句柄 / WS 201.3 MB
令牌检查 = elevated=YES（管理员令牌）   ← OpenProcessToken + TokenElevation
任务 Last Run Time = 2026/11/24 11:53:11   Last Result = 267009 (0x41301 = 正在运行)
```

全程无 UAC 弹窗，说明「登录时静默提权」这条设计成立。

> 排查提示：本次实测时 `ui.logLevel` 为 `Error`，而 `event=app-start` 属 Info 级会被过滤，
> 所以日志里查不到这次启动——不是启动失败。要看自启记录，把日志级别调到 Info 或以上。

**仍留给用户的验证**：重启一次，确认托盘出现图标（此时 Run 项与启动文件夹快捷方式已被程序删除，属预期）。想退回普通档，把该开关关掉再打开一次即可——会重建最低权限任务并恢复 Run 项与快捷方式。

结论：失败路径不破坏既有自启；成功路径经实测可建出 `Highest` 任务，并由 Task Scheduler 以管理员令牌静默拉起。两条路径均已验证。

## 36. 窗口底部两角圆角（v1.2.15 新增）—— 通过

### 36.1 复现与根因

用户截图指出：窗口**顶部两角是圆的、底部两角是直角**。

`MainWindow.xaml:26` 的 `Border x:Name="ShellRoot" CornerRadius="20" ClipToBounds="True"` ——
WPF 的 `ClipToBounds` 只按 `(0,0,w,h)` 做矩形裁剪，**不认 `CornerRadius`**。

- 顶部正常：标题栏 `Grid` 无背景，圆角外侧没有内容，露出 ShellRoot 自己按圆角画的 `Background`。
- 底部坏掉：`MainWindow.xaml:133` 的底部渐变遮罩 `Height="138"`、`VerticalAlignment="Bottom"`、
  铺满整宽，其 `LinearGradientBrush` 末色标 `#FF07080A` **完全不透明** → 把底部两角的直角区填实。

### 36.2 改法

`src\Fb.App\MainWindow.xaml.cs:330` 新增 `UpdateShellClip()`：取 `ShellRoot.ActualWidth/Height`
与 `CornerRadius.TopLeft`，`r` 夹到短边一半后 `ShellRoot.Clip = new RectangleGeometry(new Rect(0,0,w,h), r, r)`。
调用点三处：`Loaded`（`:140`，首次布局后）、`ShellRoot.SizeChanged`（`:148`）、`StateChanged`（`:158`）。
`StateChanged` 那处不可省：最大化把 `CornerRadius` 归零、还原置回 20，**尺寸通常不变、不触发 SizeChanged**。
`ClipToBounds="True"` 保留（与 `Clip` 几何求交，无害）；`AllowsTransparency` 一行未动。

### 36.3 验证

```
build : 0 个警告 0 个错误
test  : 77/77 passed, RESULT: PASS
非最大化 bottom-left  : docs/screenshots/v42-corner-bl.png（放大 3 倍：弧线外侧透出任务栏图标）
非最大化 bottom-right : docs/screenshots/v42-corner-br.png（放大 3 倍：弧线外侧透出壁纸）
顶部 top-left         : docs/screenshots/v42-corner-tl.png（与改动前一致）
最大化                : docs/screenshots/v43-maximized.png / v44-max-bl.png / v44-max-br.png（无圆角）
还原往返              : docs/screenshots/v45-restored-bl.png / v45-restored-br.png（圆角恢复）
```

Dock 阴影：Dock 底边距窗口底 28 DIP，向下阴影 = `ShadowDepth 10` + 半模糊 16 = 26 < 28；
434 宽居中，最小窗宽 980 时左右各余 273 DIP，进不了 20 DIP 圆角区 → 未被裁掉任何可见部分。

同类隐患排查：全部 view 根元素 `Background="Transparent"`，其余不透明块均带 Margin/CornerRadius
不贴窗口边；`DockBrush`(#E62B2D30) 半透明且离四边数百 DIP。无第二处需裁剪的遮罩。

---

## 37. 内存清理图标重画（v1.2.17 新增）—— 通过

### 37.1 为什么换

旧图标（`src\Fb.App\MainWindow.xaml`，v1.2.16 之前）是「外框 18×12 r2.4 + `Path` 画的 4 条竖条 + 底部 2 个宽方块」。
22 DIP 下竖条与方块都糊成一排灰齿，用户评价原话：「至少不能这样一条一条的脚」。

### 37.2 选型过程

用离屏 `RenderTargetBitmap` 把候选画在 24×24 网格上，按 8× 放大看形状、按 1× 看真实辨识度，
输出 `%TEMP%\fbicon\e3\gridF-big.png`（1264×224）与 `gridF-real.png`（242×52）。逐轮否决：

| 候选 | 否决原因 |
| --- | --- |
| 2 条横向粗带 + 底部 6 根细金手指 | 金手指仍是「一条一条的脚」；2 条粗带让图标像电池/汉堡 |
| 把金手指画成虚线 | `DashStyle` 在离屏渲染下未生效，聚成一整条实心块，反而更像底座 |
| 外框 18×10.2 + 3 颗 4×3.4 颗粒（v1.2.16 中间态） | 框偏扁、颗粒贴边，放进 Dock 比相邻 CPU 芯片（13.6×13.6）矮一截 |
| 4 颗小方块 / 2 颗宽块 / 双排 2×2 | 小尺寸下糊成一条，或读作「眼睛」「四个点」 |

**定稿 F2：外框 18×12.6 r2.8 + 3 颗 3.4×3.4 r0.9。**

### 37.3 几何自检

- 外框垂直中心：`5.7 + 12.6/2 = 12.0`
- 颗粒垂直中心：`10.3 + 3.4/2 = 12.0` → 同轴
- 三颗水平中心：`5.6+1.7=7.3` / `10.3+1.7=12.0` / `15+1.7=16.7`，外框水平中心 `12.0` → 居中
- 左右留白：左 `5.6-3.95=1.65`、右 `20.05-18.4=1.65`（3.95/20.05 为外框描边内缘）→ 对称

### 37.4 验证

```
build : 0 个警告 0 个错误
test  : 77/77 passed, RESULT: PASS
真机  : docs/screenshots/v51-dock-row.png（Dock 整条，2 倍）
        docs/screenshots/v51-dock1-mem.png（新图标 4 倍放大：圆角外框 + 3 个圆角颗粒，无脚）
运行实例：<安装目录>\ForegroundBooster.exe  pid 1464  FileVersion 1.2.17.0
```

配色未写死：4 个元素全部 `{Binding Foreground, RelativeSource={RelativeSource AncestorType=RadioButton}}`，
选中态与悬停态跟着 Dock 一起变蓝/变亮；`StrokeThickness="1.9"` 与 CPU 芯片、齿轮保持一致。
---

## 38. 托盘不再强钉任务栏 + 圆点不再浮符号（v1.2.18 新增）—— 通过

### 38.1 为什么改

两条互不相干的反馈，共同点是「程序替你作了主，而你管不了」：

1. **托盘图标**：用户手动把图标拖进 `^` 溢出区隐藏，程序下次一启动又把它弄回可见区。
   v1.2.4 为了避免「开机后什么都没发生」的误判，加了 `EnsureTrayIconPromoted()`：写
   `HKCU\Control Panel\NotifyIconSettings\<id>\IsPromoted = 1`（只动自己 exe 那条），
   并在启动后 2 秒、6 秒各补写一次（补偿 explorer 覆盖）。
   **根因**：补写逻辑无法区分「值 0 是 explorer 覆盖的」还是「值 0 是用户主动隐藏的选择」，
   一律当成前者 → 每次启动都抹掉用户的选择。
2. **标题栏圆点**：鼠标悬停时黄/绿/红圆点里淡入 `−` / `+` / `×`。用户原话：「不需要，看不懂」。
   那是 v1.2.0 做 macOS 交通灯时加的 `Path` + `IsMouseOver` 的 `DataTrigger` 控 `Opacity`。

### 38.2 改法（两处都是纯删除）

| 文件 | 行数 | 删掉什么 |
| --- | --- | --- |
| `src\Fb.App\Services\TrayService.cs` | 329 → **251** | `EnsureTrayIconPromoted()` 整个方法、其调用点、2 秒 / 6 秒两个延迟补写块（含所有 `IsPromoted` / `NotifyIconSettings` 写入） |
| `src\Fb.App\MainWindow.xaml` | 266 → **227** | 三个圆点内的 `−` / `+` / `×` 符号 `Path`，以及控它们 `Opacity` 的 `IsMouseOver` `DataTrigger` |

改后每个圆点里只剩一个彩色 `<Ellipse>`（19×19，`#FEBC2E` / `#28C840` / `#FF5F57`）：
`src\Fb.App\MainWindow.xaml:51`、`:59`、`:67`。

**保留项（逐项清点过，一个没动）**：

- 托盘：图标本身（`WinForms.NotifyIcon`）、右键菜单 9 项、双击显示窗口、两条气泡提示、
  `BuildIcon()`、`Dispose()`。自启气泡文案顺带改准（`TrayService.cs:139-140`）：
  「…如果没看到，点一下 ^ 展开溢出区，**把图标拖到任务栏就会一直显示**。」
- 圆点：三个 ToolTip、`ToolTipService.InitialShowDelay="2000"`、三个点击事件
  （`OnMinimizeDot` / `OnMaximizeDot` / `OnCloseDot`）、底部 Dock 五个图标 `Path`。

### 38.3 验证

```
build : 0 个警告 0 个错误
test  : 77/77 passed, 0 failed. RESULT: PASS
```

残留复核（排除 `bin` / `obj`，共扫 **102** 个源文件）原始输出：

```text
source files scanned: 102
IsPromoted: 0 hit(s)
EnsureTrayIconPromoted: 0 hit(s)
NotifyIconSettings: 0 hit(s)
=== MainWindow.xaml ===
MainWindow.xaml lines: 227
DataTrigger count: 0
```

**诚实说明**：同一个 `IsMouseOver` 检索在 `src\**` 下另有 **9 处命中，全部位于 `src\Fb.App\App.xaml`**
（第 154 / 273 / 339 / 392 / 436 / 511 / 552 / 659 / 901 行 —— 按钮、开关、下拉框的既有悬停样式），
与标题栏圆点无关，本次**未改动**；`MainWindow.xaml` 内该属性为 0 命中。

打包产物（`package.ps1 -Target Publish` 原始输出）：

```text
sha256  : 8279eeb8e789f81429fa72fd40570f2b74bada6a565f9993988d1878324a142b
exe size        : 155.4 MB (162949628 bytes)
exe timestamp   : 2026-11-25 20:26:33
zip size        : 62.5 MB
[ok] SHA256 matches SHA256.txt (8279eeb8e789f81429fa72fd40570f2b74bada6a565f9993988d1878324a142b)
[ok] exactly one .exe in the delivery folder
[package.ps1] Verify: all checks passed
```
## 39. Dock 整份迁移 + 内容居中修复（v1.2.19 新增）—— 通过

### 39.1 这一版换掉了什么

底部 Dock 从"按视频手调"整块换成"按规格重写"：新增 `src\Fb.Core\DockGeometry.cs`（295 行）与 `src\Fb.Core\DockSprings.cs`（424 行）两个纯计算文件，`src\Fb.App\Controls\FloatingDock.cs`（826 行）与 `FloatingDockItemVisual.cs`（278 行）两个渲染文件，`tests\Fb.Tests\DockTests.cs`（576 行 / 35 条断言）。删除 `src\Fb.App\Services\Spring.cs`（150 行，无子步切分的旧弹簧）、`MainWindow.xaml` 119 行旧 Dock 区块、`MainWindow.xaml.cs` 的 12 个常量 / 14 个字段 / 12 个方法。

### 39.2 逐项验证

```
build : 0 个警告 0 个错误
test  : 112/112 passed, 0 failed. RESULT: PASS
残留  : src\**、tests\** 中 SpringDriver / new Spring( → 0 命中
        Fb.Core 中 System.Windows → 仅 Mvvm\RelayCommand.cs:1（既有）
```

### 39.3 内容居中：修前 / 修后

修前探针打出的真实布局（这是关键证据 —— 读代码完全看不出问题）：

```
dock w=434 pitch=85.20 inset=4.00
host  left=4.00  aw=85.20  ah=68.00
motion aw=85.20 left=4.00
btn   left=4.00  aw=67.20      ← 按钮缩了 18 DIP，且贴左
cp    left=20.35 aw=34.50      ← 在 67.2 的框里居中 → 落点 37.6，不是项中心 46.6
stack left=20.35 aw=34.50
```

修后同一段探针：

```
btn   left=4.00  aw=85.20      ← 按钮 = 项宽
cp    left=29.35 aw=34.50      ← 中心 46.6 = 项中心
```

像素复核（`final2-full.png`，y=1122 行）：透镜段 `504..619`（宽 116 物理 ≈ 93.2 DIP）、中心 561.5；图标 bbox 中心 561.5；文字 bbox 中心 560.5；理论值 562.25。

### 39.4 许可边界（写进文档，便于日后追溯）

FlClash 与 prism_ui 均为 GPL-3.0。本次未搬运任何 Dart 源码行，做法是先把 2139 行 `navigation_dock.dart` 与 9 个依赖文件的行为抽成 `docs/DOCK-MIGRATION-SPEC.md`（926 行，10 章 40 小节，常量四列表格），再按规格用 C# 重写。对外分发前请复核这条边界。

### 39.5 未做机器验证的部分

Dock 的 hover / 按下 / 拖动 / 换项四态，本机无法自动验证：`SetCursorPos` 返回 True 但光标不跟随（设 720,808 实际停在 1152,890），鼠标模拟被系统钳住。四态的手感由用户实机确认（m07799 已交付 demo 供体验）。
## 40. 空闲占用优化（v1.2.20 新增）—— 通过

### 40.1 起因
上一版量到空闲约 1% 单核，用户要求「压一下」，同时明确「不要做代码瘦身（上次精简整出过 bugs），只做安全保守的优化」。

### 40.2 归因（逐项实测排除）
| 怀疑对象 | 结论 |
|---|---|
| Dock 渲染 | 静止即 `StopClock()` 退订 `CompositionTarget.Rendering`；把 Dock 整个设 `Visibility="Collapsed"` 做 A/B，CPU 1.25% 对 0.83%，在噪声内 → 排除 |
| 内存清理定时器（30 秒） | 摊薄约 0.03% → 排除 |
| CPU 空闲探测 `Thread.Sleep(1000)` | 不占 CPU，且 3 分钟节流 → 排除 |
| `RefreshGateStatus()` | 开头 `ReferenceEquals` 短路 → 排除 |
| 前台切换处理 | 关引擎后仍 1.3% → 排除它作为主因 |
| 分层窗口 | 最小化 20 秒 **0.31%** vs 还原 **1.95%** → **这是大头** |
| 窗口抢前台 | 日志 60 秒 48 → 483 行；`O+Connect`/某桌面 Agent 工具/`GTWall` 每 3~5 秒互抢，一次切换写 6 条记录且每条 `FlushFileBuffers` |

### 40.3 改动
1. `src\Fb.App\ViewModels\MainViewModel.cs`：`MemoryTickDivisor = 2`，秒表里两秒采一次；启动先采一次。
2. `src\Fb.App\ViewModels\MemoryPanelViewModel.cs` + `src\Fb.App\Views\MemoryPanelView.xaml(.cs)`：`IsVisible` 门控 + `IsVisibleChanged` 通知 + `Loaded` 兜底（首帧 `DataContext` 未就绪时通知会丢）。

### 40.4 实测
| 场景 | 改前 | 改后 |
|---|---|---|
| 主控制页 30 秒均值 | 1.01% 单核 | 0.83% 单核 |
| 最小化 20 秒 | 0.73% | 0.31% |
| 内存刷新全禁（实验，未发布） | — | 0.69% |

### 40.5 结论与边界
收益有限（1.01% → 0.83%）。剩余部分不可改：分层窗口软件渲染是圆角抗锯齿的代价，`FlushFileBuffers` 是崩溃安全的代价。用户侧最有效手段是把抢前台的程序加进「用户白名单」。

## 41. 自动跳过「反复抢前台」的程序（v1.2.21 新增）—— 通过

### 41.1 要解决的问题

某些常驻程序（互联助手、远程桌面、壁纸引擎、输入法面板…）会每隔几秒把自己顶成前台再退回去。
每顶一次，引擎就压制新前台、再把旧前台降回去，一次写 6 条记录且每条 `FlushFileBuffers`
（崩溃安全红线，见第 40 条）。v1.2.20 给出的建议是手动加白名单；本版改成自动识别。

用户同时要求「不要只做我电脑的，这个软件也要装到别的电脑的，尽量能适配性好一点」，
所以**不能按进程名硬编码**。

### 41.2 判定规则

`src\Fb.Core\Policy\ForegroundJitterGuard.cs`（纯计算，无 Windows 依赖）：

| 参数 | 默认值 | 含义 |
|---|---|---|
| `WindowMs` | 60 000 | 观察窗口 |
| `HitsToFlag` | 5 | 窗口内进入前台次数下限 |
| `ShortDwellMs` | 6 000 | 平均停留上限 |
| `BanMs` | 300 000 | 判定后跳过 5 分钟，之后自动重判 |
| `TrackCapacity` | 512 | 最多跟踪 pid 数，超出按最旧淘汰 |

补充约束：

- **最近 3 秒内有键鼠输入时不判定**（`src\Fb.Core\Policy\UserActivity.cs` → 复用
  `UserIdleProbe.Capture()`，已处理 32 位 TickCount 回绕与 24 小时上限）。避免把用户自己
  连续 Alt+Tab 误判成抖动源；探测失败按「有活动」处理，宁可少判。
- 抖动源只做**临时跳过**：不写进 `userWhitelist`、不持久化、程序退出即清空。
- 旧前台降回那一步也要查 `IsJitterSkipped(previous.Pid)`——否则抖动源被判跳过后，它上一次
  被压制的属性会在别的窗口切走时又被降一档，规则等于失效。

### 41.3 逐项验证

| 项目 | 结果 |
|---|---|
| `build.ps1 -Target Build` | 0 个警告 0 个错误（`已成功生成。0 个警告 0 个错误`） |
| `build.ps1 -Target Test` | `120/120 passed, 0 failed. RESULT: PASS`（v1.2.20 的 112 条一条未删 + 新增 8 条） |
| 新增 8 条断言的边界 | `Jitter_FastAlternation_IsFlagged`（3 秒一顶、连续 6 轮必须判）、`Jitter_LongDwell_IsNotFlagged`（停 30 秒不许判）、`Jitter_FewQuickSwitches_IsNotFlagged`（未达阈值不许判）、`Jitter_UserActive_SuppressesFlagging`（有键鼠输入一律不判，`FlaggedCount == 0`）、`Jitter_WindowExpiry_ClearsHistory`（静置 10 分钟后旧样本失效）、`Jitter_BanExpires`（300 秒到点自动解除）、`Jitter_PidZeroIsIgnored`（pid ≤ 0 不产生判定）、`Jitter_Reset_ClearsEverything`（`Reset()` 清空） |
| 设置页渲染 | UIAutomation 枚举 `ControlType.CheckBox` 得到 4 个，其中 `name='自动跳过反复抢前台的程序'`；同页文本含「白名单」「运行信息」，确认落在设置页 |
| 开关默认值 | `TogglePattern.Current.ToggleState` = **On**（`UiSettings.AutoSkipJitter` 默认 `true`） |
| 开关写盘往返 | 切 On → Off 后 `config.json` 的 `ui.autoSkipJitter` = `False`；再切回 = `True` |
| 正常使用不误伤 | 引擎启动后 75 秒日志无任何 `event=jitter-skip`，同时 `event=engine-initial-apply rows=588 decisions=297` 正常下发，`event=auto-resume result=on` |
| 未做机器验证的部分 | 真机「抖动识别」无法自动化：Windows 只允许前台进程 `SetForegroundWindow`，后台造不出「被顶掉 5 次」的场景。规则本身由上述 8 条断言覆盖；真机等实际抖动源出现时看 `event=jitter-skip pid=… name=… title=…` |

### 41.4 诚实说明

- 第 41 条判「通过」，依据是「规则逻辑有 8 条断言 + 开关在真机可用 + 未出现误判」，
  **不是**「已在本机抓到真实抖动源并被正确跳过」。后者的触发条件不在我的控制范围内。
- 判定阈值（5 次 / 6 秒 / 60 秒 / 5 分钟）是按上一版实测的抖动特征（3~5 秒一顶）定的，
  没有做成界面可调——参数集中在 `ForegroundJitterOptions` 一处，如果要调只改这一处。

---

# v1.2.22 本轮新增用例（42–46）

## 42. 日志保留策略真正生效（v1.2.22 新增）—— 通过

### 42.1 缺陷（F1）

`src\Fb.Core\Logging\LogWriter.cs` 的 `DefaultMaxFiles = 5` 一直存在，但 `TrimOldFilesLocked`
只在「当前文件涨到 10 MB 触发滚动」时被调用。所以只要没涨到 10 MB 就**永不清理**。
真机实测堆到 **77 个文件 / 244,033 字节**（该数字同时记在 `docs\<内部目录>\BASELINE.md`
的 §"logs" 行与 `_evidence\raw-commands.txt` 的 `COUNT=77`）。

### 42.2 改动（四处，同一文件）

| 改动 | 内容 | 位置 |
|---|---|---|
| 调用点上提 | `TrimOldFilesLocked` 改为**每次** `OpenStreamLocked` 成功后调用 | `OpenStreamLocked` 尾部 |
| 当前文件豁免 | 显式排除正在写的那个文件（硬豁免） | L386 |
| 排序口径 | 改按**文件名里的日期+序号**排序（原按目录枚举顺序，不稳定） | L372 |
| 序号推进 | `NextFileIndex` 改为**当天最大序号 + 1** | L444-465 |

### 42.3 逐项验证

| 项目 | 结果 |
|---|---|
| 真机 `logs\` 文件数 | **77 → 5** |
| 连续启动 10 次 | `fb-*.log` 计数 **= 1**（不空转造文件） |
| 新增断言 | `maxFiles=3` 写 20 条后目录中 `fb-*.log` **≤ 3**，且当前文件仍可追加 |
| `build.ps1 -Target Build` | 0 个警告 0 个错误 |
| `build.ps1 -Target Test` | `128/128 passed, 0 failed. RESULT: PASS`（基线 120，+8） |
| 格式与语义 | 文件格式、异步泵语义**均未改**（红线） |
| 回滚备份 | `<工作目录>\_t1_logs_backup` 完好 **77 文件 / 244,033 字节**（未删） |

## 43. sessions 保留策略 + 启动扫描两阶段浅判（v1.2.22 新增）—— 通过

### 43.1 改动

| 文件 | 内容 |
|---|---|
| `src\Fb.Core\Snapshot\SessionRetention.cs` | 新增。`Prune(keepDays = 7, dryRun)` |
| `src\Fb.Core\Snapshot\SessionTailProbe.cs` | 新增。`IsClosed` 只读**尾部约 4 KB**，不整读文件 |
| `src\Fb.Core\Snapshot\StartupRecovery.cs` | `Scan` 改两阶段：已封口的直接 `continue`，不整读 |
| `src\Fb.App\Services\MemCleanHistory.cs` | `Load` 只扫窗口内文件 |

判定严格是**两条同时成立**才删：① 尾部确实有 `session-closed`；② mtime 早于 `keepDays`。
**未封口的一律保留**（崩溃现场正是要留的证据）。按内容 `op` / `trigger` 判定，
`trigger=scheduled-gate` 门禁记录即使超过 30 天也保留。prune 每 24 小时节流一次。

### 43.2 保留策略真机验证（真实目录全程只读 dryRun）

```
keepDays=7 → planned=0  deleted=0   kept-unsealed=3  kept-recent=757（共 760 个文件全在 7 天内）
keepDays=1 → planned=129
PLANNED_MATCHES_EXPECTED = True
ALL_UNSEALED_KEPT        = True
ALL_GATE_KEPT            = True   ← 623 个门禁文件无一进清单
```

### 43.3 副本真删验证（在副本上做的，真实目录未删任何文件）

```
删 129 个 / 释放 26,160,314 字节
COPY_DELETED_EXACTLY_MATCHES_PREVIEW = True
COPY_MISSING_UNSEALED = 0
COPY_MISSING_GATE     = 0
failed                = 0
```

真实目录验证前后 **760 / 760**，未封口的 3 个全在。后续 760 → 768 是 **F10 测试污染**
（每跑一次 `-Target Test` 写 8 个门禁碎片），不是本任务代码所为。

### 43.4 性能（同机同输入对照）

| 口径 | 基线 | 新版 | 变化 |
|---|---|---|---|
| ★同进程交替 A/B（真实目录，中位） | 179 ms | **43 ms** | **−76.0%** |
| ★同进程交替 A/B（副本，中位） | 151 ms | **40 ms** | −73.5% |
| 多轮独立进程热缓存（中位） | 689 ms | **144 ms** | −79.1% |
| 无事可做的幂等重扫 | 723–734 ms | 181–216 ms | — |

**端到端 `recover --stale` 未达 −80%，如实记录并给出定量原因**：热缓存下扫描只占端到端
**0.7%**（新版 scan 42–47 ms vs RecoverAll 6,328–6,334 ms），基线版扫描占 2.4–2.5%
（161–176 ms vs 6,589–6,936 ms）。端到端 95% 以上是回滚本身（374–507 次 restored、
436 次 skipped-gone、1 次 failed 的进程属性读写），与扫描无关，**扫描优化在数学上
不可能让端到端下降 80%**。冷副本条件下也快不起来：`openCloseOnly`（只开合 760 个文件、
不读）= 1746 ms，说明冷态瓶颈是每文件固定成本（MFT / 实时防护），不是读字节数。

### 43.5 日志实证

```
event=recover-scan files=760 closed-skipped=757 parsed=3 elapsedMs=136
```

`closed-skipped` 远大于 `parsed`。**`event=startup-recovery` 文本未改**（`EngineHost.cs:463` 原样）；
`event=engine-initial-apply` 同样未改——打包 `SelfTest` 会断言这两行。

`build` 0 警告 0 错误、`test` **153/153 passed, RESULT: PASS**（基线 128，只增不减，+25 条覆盖
任务书 7 条断言及边界）。

## 44. 浅色主题 + 跟随系统（v1.2.22 新增，原 W7）—— 通过

### 44.1 改动

| 文件 | 内容 |
|---|---|
| `src\Fb.App\Themes\Dark.xaml` | 新增，**59 键**（取值 = 改前字面量，深色零回归） |
| `src\Fb.App\Themes\Light.xaml` | 新增，**59 键**，键集合与 Dark 完全相同（脚本核对） |
| `src\Fb.App\Services\ThemeService.cs` | 主题加载 / 切换 |
| `src\Fb.App\Services\ThemeResolver.cs` | 三档解析（跟随系统 / 固定深色 / 固定浅色） |
| `src\Fb.App\ViewModels\SettingsViewModel.cs` | 设置页三档单选，写 `config.json` 的 `ui.themeMode` |

115 处颜色引用改为 `DynamicResource`，切换即时生效、不需重启。

### 44.2 对比度（WCAG，**从截图实测像素**算，非拿预设色表自证）

| 项目 | 实测底色 | 实测前景 | 对比度 | 要求 | 结果 |
|---|---|---|---|---|---|
| 窗口背景 | `#FFFFFF` | `#1C1C1E` | 17.01 | ≥4.5 | OK |
| 卡片 | `#FFFFFF` | `#1B5FD9` | 5.70 | ≥4.5 | OK |
| 文字·正文 | `#FFFFFF` | `#1B5FD9` | 5.70 | ≥4.5 | OK |
| 文字·次级（标题栏） | `#FBFBFD` | `#5F6368` | 5.85 | ≥4.5 | OK |
| 文字·次级（卡片上） | `#FFFFFF` | `#5F6368` | 6.05 | ≥4.5 | OK |
| 输入框 TextBox | `#FFFFFF` | 边框 `#8E8E98` | **3.24** | ≥3.0 | OK |
| 输入框 ListBox | `#FFFFFF` | 边框 `#8E8E98` | **3.24** | ≥3.0 | OK |
| 按钮 `PrimaryButton` | `#1B5FD9` | `#FFFFFF` | 5.70 | ≥4.5 | OK |
| Dock 条体（未选中文字） | `#F6F6F6` | `#5F6368` | 5.60 | ≥4.5 | OK |
| Dock 条体（选中文字） | `#F6F6F6` | `#1B5FD9` | 5.27 | ≥4.5 | OK |

- **无白底白字**：深色特征色 `#3A3D44`、`#4C8DFF` 采样命中 **0** 像素；仅残留 115 个 `#2B2D30`
  像素，全部位于 Dock 区域文字抗锯齿边缘（非未主题化残留）。
- **边框可见**：`InputBorderBrush #8E8E98` 精确命中 **3734** 像素，正好落在 TextBox
  上下边界（屏幕 y=295 / y=362）与 ListBox 上下边界（y=375 / y=512）整行。
- **强调色不照搬深色**：深色 `#4C8DFF` 在白底上只有 **3.20**，做文字/图标不达 AA。
  浅色改用 `#1B5FD9`（相对亮度 0.1343 ≤ 0.1833）——这个亮度上限是「它在白底上」与
  「白字在它上面」能同时 ≥4.5 的充要条件；实测两边都是 5.70。

### 44.3 三档与可逆性

| 配置 | 系统主题 | 界面实测 | `config.json` |
|---|---|---|---|
| **跟随系统** | 浅色(1) | `#1B1B1D / …` 深（该次系统为深） | 不写死 |
| **跟随系统** | 深色(0) | 深 | — |
| **固定深色** | 浅色(1) | `#1B1B1D / #2B2D30 / #282A2C`（深） | `"themeMode": "Dark"` |
| **固定浅色** | 深色(0) | `#F4F4F6 / #FFFFFF / #F3F3F3`（浅） | `"themeMode": "Light"` |

**双向可逆**：深 → 浅 → 再切回深，同一进程内三次取色回到与初始完全一致的值
（`#1B1B1D / #0B0C0F / #9AA0A6 / #26282C / #2B2D30`），不是单向卡死。

`build` 0 警告 0 错误、`test` **171/171 passed, RESULT: PASS**。

## 45. 浅色细节精调（v1.2.22 新增，原 T9）—— 通过

### 45.1 逐项

| 项目 | 改法 | 浅色实测 |
|---|---|---|
| 底部遮罩「黑带」 | 四色标抽成主题键 `ScrimBrush`（**不是隐藏**），`DynamicResource` 引用 | 底部由近黑变 **`#EFEFF3`**，与窗口底同值 → 黑带消失；深色保持 **`#07080A`** |
| 6 处阴影 | 按浅色重标定降到 **30%–40%** | 依据：浅底反射率 ≈ 1.0 vs 深底（`#2B2D30`）≈ 0.026，同一黑影在浅色下视觉权重高一个数量级；T8 §6.6 已实测到浅色下「卡片周围可见比深色下更明显的灰色光晕」 |
| Dock 透镜 | **未照任务书建议改成低 alpha 黑** | 实测硬约束：选中项文字用 `AccentBrush #1B5FD9` 压条体 `#F3F3F3` 对比度仅 **5.13**，余量太窄。改按主题公式取色，实测与公式精确吻合（dark `#484A4B` / light `#E7ECF6`） |
| 焦点环 | 浅色 `Fill = #00000000`（全透明）+ `Stroke = #1B5FD9` + 2 DIP 描边 | 照搬深色实心块对比度够（5.37），但**会把选中项的图标和文字整个盖住**（焦点环在 `_outsideMotion.Children` 里排在按钮之后，绘制在上层）。UIA `SetFocus` 触发实测出现 `#1B5FD9` 描边 |
| 状态点三色 | 浅色重新取值 | **1.88 / 2.03 / 2.64 → 6.05 / 6.33 / 6.24** |

### 45.2 字典规模与构建

`Dark.xaml` / `Light.xaml` 均由 43 键扩到 **59 键**（新增 `ScrimBrush` = 改前 4 色标字面量、
6 个 `DropShadowEffect`、`DockGlowBrush` / `DockLensFillBrush` / `DockLensStrokeBrush` /
`DockHoverFillBrush` / `DockFocusRingFillBrush` / `DockFocusRingStrokeBrush`、3 个 `StatusDot*Brush`）。

`build.ps1 -Target Build` 0 警告 0 错误、`build.ps1 -Target Test` **171/171 passed, RESULT: PASS**。

### 45.3 未做项（如实列出）

- **深色下键盘焦点环对比度仅 1.38**（`#1AFFFFFF` on `#2B2D30`）——这是 T8 之前就存在的弱点，
  本轮明确「深色保持现状」，**未改**。
- **内存清理门禁的键鼠判据未改**：用户 2026-11-28 显式裁决「CPU 空闲达标即清理、键鼠不再作为
  阻塞条件」（依据：实测 194 次被拦中 173 次 `inputIdle=0.0`，降门槛到 1 分钟仍无效），
  但**代码尚未落实**，当前行为与裁决前一致（键鼠动过就跳过）。真正改它的是另立的条目
  （W4 门禁判据调整），**不在 v1.2.22 内**。
- 抖动统计低频日志、门禁碎片聚合 + 日志三写一、主题变更事件语义收口：均未做。

## 46. 打包三连 + 部署 + 自启通道核对（v1.2.22 新增）

### 46.1 打包三连

| 命令 | 退出码 | 关键输出 |
|---|---|---|
| `package.ps1 -Target Publish` | **0** | sdk `8.0.428`；publish 190.8 s（总 204.7 s）；exe `163,187,196` 字节（155.6 MB）；SHA256 `3c488f835cde964a773e4d9e141ebe5141361bbd43b746c5bd87f23c4641a3a3`；zip 62.6 MB；时间戳 `2026-11-28 17:29:53` |
| `package.ps1 -Target Verify` | **0** | 五项全 ok：exe 存在 / 交付目录恰好 1 个 .exe / SHA256 与 `SHA256.txt` 一致 / zip 在 / `如何运行.txt` 在 |
| `package.ps1 -Target SelfTest` | **1** | **本环境无法完成，且已证明与本轮改动无关**，见 46.2 |

编译前已确认无 `ForegroundBooster` 进程占用（单实例锁 + 文件占用会导致 MSB3021）。

### 46.2 SelfTest 为何 exit 1：两处**既有**障碍（不是本轮回归）

为区分「本轮回归」与「既有问题」，**用 v1.2.21 旧 exe 跑了同一条命令作对照**，结果同样是 exit 1。
两处障碍相互独立：

**障碍 A：`<工作目录>` 路径下该 exe 的 ShellExecute 启动被拦（ERROR_CANCELLED）**

现象：`Start-Process <交付 exe>` 报「操作被取消」，但 exe 本身没问题。四组交叉实验：

| 实验 | 内容 | 结果 |
|---|---|---|
| A | 交付目录 exe，`-WorkingDirectory D:\` | FAILED（ERROR_CANCELLED） |
| C | 同一 exe 拷到 `D:\` 根 | **OK**（标题「前台增效器」） |
| E | 同一 exe 拷到纯 ASCII 路径 `D:\fb-probe-ascii\` | **OK** |
| H | 同一 exe 拷到**中文**路径 `D:\fb-probe-中文目录\` | **OK**（证明不是中文路径问题） |
| I / Q | 同一 exe 拷到 `<工作目录>\` 及其子目录 | **FAILED** |
| J | `notepad.exe` 拷进交付目录 | **OK**（证明不是目录不可执行） |
| K | 同一 exe，`UseShellExecute=false` 直接 `Process.Start` | **OK** |
| L / M | 交付 exe 改名、以及 **v1.2.21 旧 exe** 放在该目录 | 均 **FAILED** |

结论：拦截只针对 **`<工作目录>` 这个路径 + 该 exe + ShellExecute 启动**三者的组合，
与 v1.2.22 的改动无关（L/M 已排除文件名与版本因素）。
环境侧已查到 **Microsoft PC Manager（`MSPCManagerService.exe`，版本 3.23.2.0）正在运行**
（`Get-Service` 显示 `PCManager Service Store` 为 Running），这是最符合上述「路径级拦截」特征的本机组件。
Windows 事件日志（Defender Operational / AppLocker / SmartScreen / Application）**均无对应拦截记录**，
且 `HKLM\...\AppHost\EnableWebContentEvaluation = 1`、文件无 `Zone.Identifier`（Mark-of-the-Web）。
**未对本机安全软件做任何改动**（属用户环境配置，超出本任务范围）。

**障碍 B：`package.ps1` 既有缺陷——点按钮撞上启动冷却期**

`Find-PowerButton`（`package.ps1:298-324`）只等待「最宽的按钮出现」，**不等它变为可用**，
返回后立刻 `$invoke.Invoke()`（`:466-467`）。而 v1.2.3 起主按钮有 **5 秒启动冷却期**
（`EngineHost.cs:76 StartupCooldownSeconds = 5`，按钮文案「准备中 · N 秒」期间 `IsEnabled=False`）。
实测时序：窗口 1,201 ms 出现 → 1,346 ms 时按钮 `IsEnabled=False`（name=「准备中 · 6 秒」）→
**5,575 ms 才变为可用**。于是 UIAutomation 抛 `ElementNotEnabledException: Unrecognized error`。

这是 v1.2.3 引入冷却期后、脚本未同步跟进的既有缺口；**v1.2.21 旧 exe 同样复现**。
未修改 `package.ps1`（超出本任务「打包交付」范围，且改脚本会动到未列入写域的构建工具）。

### 46.3 等价验证（手工复现同一组断言，**exit 0**）

为不让交付缺掉这块证据，按 SelfTest 的完全相同的三步写了一个手工脚本
（`docs\<内部目录>\t6-selftest-manual.ps1`，唯一差异是**等待按钮变为可用**），
对**与交付 exe 同字节的副本**运行：

```
helper pid 31828 priority before: Normal
power button enabled at 5641 ms (cooldown released); name='已开启 · 标准档 · 点击关闭并恢复'
clicked the power button
log line: 2026-11-28T09:36:13.771Z [INFO] event=engine-initial-apply rows=44 decisions=344
helper priority while on: Idle
log line: 2026-11-28T09:36:19.623Z [INFO] event=startup-recovery stale=1 restored=3
helper priority after restart: Normal
---
helper_pid=31828
helper_priority_before=Normal
helper_priority_while_on=Idle
helper_priority_after_recovery=Normal
enumerated_decisions=344
rows=44
```

判定：**两条断言行（`event=engine-initial-apply`、`event=startup-recovery`）全部命中**，
helper 优先级 `Normal → Idle → Normal` 完整往返，强杀自愈有效。
`enumerated_decisions=344` 与 shell 可见进程数一致（说明未落在沙箱里）。
步骤 1（空目录自包含启动）在原版 SelfTest 中也已通过（`[ok] window title: 前台增效器`）。

### 46.4 部署

| 项 | 值 |
|---|---|
| 部署路径 | `<安装目录>\ForegroundBooster.exe` |
| FileVersion | **1.2.22.0**（ProductVersion `1.2.22`） |
| 大小 | 163,187,196 字节 |
| 时间戳 | 2026-11-28 17:29:53（= 本次构建时间） |
| SHA256 | `3c488f83…41a3a3`，与 `SHA256.txt` 及交付目录一致 |
| 旧版备份 | `ForegroundBooster.exe.bak-1221`（163,113,468 字节，SHA256 `a0f7b67d…` 复核一致）+ `SHA256.txt.bak-1221` + `如何运行.txt.bak-1221` |

### 46.5 三处自启通道实际指向（逐条）

| # | 通道 | 实际值 | 判定 |
|---|---|---|---|
| 1 | `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `ForegroundBooster` 值 | **不存在** | ✅ **符合设计**（见下） |
| 2 | 启动文件夹 `…\Startup\前台增效器.lnk` | **不存在** | ✅ **符合设计**（见下） |
| 3 | 登录计划任务 `ForegroundBooster-AutoStart` | `Execute = <安装目录>\ForegroundBooster.exe`、`Arguments = --autostart`、`WorkingDirectory = <安装目录>`、`RunLevel = Highest`、`State = Ready` | ✅ **已指向正式部署位** |

**关于 1/2 缺失**：这不是权限故障，而是**管理员档的设计行为**。`config.json` 当前
`ui.autoStartRunAsAdmin = true`，而 `TrySetAutoStart(enabled, runAsAdmin: true)`
（`ShellServices.cs:124-153`）在**成功建好最高权限计划任务之后**，会**主动删除** Run 项与启动文件夹
快捷方式——原因是 exe 一旦被勾上「以管理员身份运行」，explorer 拉起那两条时会要求提权，登录时无人点 UAC
等于没自启；计划任务由 Task Scheduler 用 `RunLevel=Highest` 直接发高权限令牌，全程不弹框。
所以管理员档**只保留计划任务这一条通道**，三通道中「有效的一条」已经正确指向部署位。

**修复过程实证**：本次启动前，该计划任务指向的是上一轮验证遗留的 `<临时目录>\t6-selftest-v1222\…`（漂移态）。
用新 exe 启动一次后，程序自愈逻辑（`ShellServices.RepairAutoStartIfNeeded`）自动重指，日志原文：

```
2026-11-28T09:36:56.002Z [INFO] event=autostart-task-repaired scope=admin exe=<安装目录>\ForegroundBooster.exe
```

**无需用户介入**：三条通道中唯一生效的计划任务已正确指向 `<安装目录>\ForegroundBooster.exe`，
且本次会话具备管理员令牌（`elevated=True`、High 完整性），重指**没有**遇到任务书预判的 `0x80070005`。

### 46.6 操作纪律复核

- 我启动的实例**已停止**：`Get-Process ForegroundBooster` 查无。
- 该实例产生的会话 `20261128-173708-24568-31388cba` **已回滚并封口**：
  `records=146, restored=141, skippedChanged=5, residual=0, closeAppended=True`（exit 0）。
- 用户那个异常退出的会话 `20261128-171222-23412-9eb2f55a` **也已回滚封口**
  （`records=459, restored=2, skippedChanged=431, skippedGone=4, skippedOther=18, failed=4, residual=4`；
  431 条的当前值已是原始值，属「他人已改回」而非残留；4 条 `PowerThrottling` 因
  `stateMask=5` 与 `stateMask=1` 的可写位差异无法写回，属既有边界）。
- 临时目录 `<临时目录>\t6-selftest-v1222`、`<临时目录>\fb-probe-*`、`<工作目录>\fb-probe-t6` 均已清理（**均为本轮自建**）。

### 46.7 `D:\` 盘来源不明副本的实际情况（重要更正）

任务书描述的两处副本 **在本任务开始前（17:12 / 17:13）已被移入回收站**，**不是本任务所为**
（我的第一轮只读盘点在 17:22 之后，当时它们已不存在）。取证结果（读回收站 `$I` 元数据文件）：

| 原路径 | 大小 | 原始修改时间 | 进入回收站时间 |
|---|---|---|---|
| `D:\ForegroundBooster.exe` | 152,576 字节 | 2026-11-28 16:14:30 | 2026-11-28 17:12:07 |
| `D:\net8.0-windows\` | 162,723,119 字节 | — | 2026-11-28 17:13:21 |

两者都在回收站中**原样保留**，**我没有删除、没有还原、也没有改动它们**（来源不明，处置超出本任务范围）。
旁证：注册表 `AppCompatFlags\Compatibility Assistant\Store` 里仍留有 `D:\ForegroundBooster.exe`
与 `D:\net8.0-windows\ForegroundBooster.exe` 两条历史记录，说明这两处确实曾被执行过。

### 46.8 交付目录四件复核

| 文件 | 大小 | 时间戳 | SHA256 |
|---|---|---|---|
| `ForegroundBooster.exe` | 163,187,196 | 2026-11-28 17:29:53 | `3c488f835cde964a773e4d9e141ebe5141361bbd43b746c5bd87f23c4641a3a3` |
| `ForegroundBooster-portable-win-x64.zip` | 65,619,869 | 2026-11-28 17:30:02 | `796ee7b3d319971131e5a2aee9626357077d79e2578160c789c4d93455ccdf26` |
| `SHA256.txt` | 89 | 2026-11-28 17:29:54 | 内容 = exe 实测哈希（**一致**） |
| `如何运行.txt` | 20,325 | 2026-11-28 17:25:53 | 首行为 v1.2.22，含第 23–26 节新增说明 |

zip 内含三件且大小与源文件一致：`ForegroundBooster.exe` 163,187,196 / `SHA256.txt` 89 / `如何运行.txt` 20,325。
`Get-FileHash` 复核：交付目录、部署目录、`SHA256.txt` 三处 exe 哈希**完全相同**。

### 46.9 收尾复核

`build.ps1 -Target Test` → **`171/171 passed, 0 failed. RESULT: PASS`，exit 0**（耗时 7.1 s），
确认打包与部署过程未破坏代码。

