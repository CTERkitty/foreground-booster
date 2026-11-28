# ForegroundBooster（前台增效器）用户手册 v1.2.0

适用对象：`<交付目录>\ForegroundBooster.exe`（自包含单文件，win-x64，版本 1.2.0）
配套文档：`README.md`（这是什么 / 怎么构建）、`docs\TEST-MATRIX.md`（测试矩阵实测结果）、
`如何运行.txt`（最短上手，和 exe 放在一起）

**界面导航（v1.2 起）**：窗口底部是悬浮 Dock，五个按钮依次为
`主控制`（§2）、`内存清理`（§3）、`CPU 拓扑`（§5）、`电源`（§5.5）、`设置`（§6）——
点击即在内容区切换，白色发光块会滑到当前页。窗口左上角三个圆点是最小化 / 最大化 / 关闭
（关闭 = 最小化到托盘，不退出程序；真正退出请用主控制页的开关关闭后再从托盘菜单退出）。

---

## 0. 一句话原理

它把**后台**进程的调度优先级调低（并加 EcoQoS 限速、降低内存优先级），把 CPU 让给**前台**你正在用的
程序。所有改动都是**字段级记录、可回滚**的——关掉开关时逐条写回原值；如果程序被强杀/崩溃，
下次启动会自动补做回滚。

---

## 1. 安装与首次运行

1. 把 `<交付目录>` 整个文件夹留在原地，双击 `ForegroundBooster.exe`。
   **不需要**安装 .NET、不需要任何运行库、不需要 VC++ 运行库。
2. 首次运行可能会出现 Windows SmartScreen 提示（因为本程序没有代码签名）：
   点「更多信息」→「仍要运行」。
3. 启动后主界面「状态」显示待命，大开关是 `已关闭 · 点击开启`。
   **程序不会自己开启**，必须你点一下——这是刻意的设计（避免开机就悄悄改全机进程）。

> ⚠ **不要把这个 exe 复制回 `<沙箱目录>` 下面运行。**
> 该目录被微软电脑管家做了路径级沙箱：同一份 exe 在这里只能看到约 29 个进程（正常应为 320+），
> 而且实测会被直接拦截、报「操作被取消」而起不来。详见 `TEST-MATRIX.md` 第 13 条。

### 需要管理员吗？
日常不需要。以下两件事才需要管理员：
- 「内存清理」页的「同时清理低优先级的待命页（仅管理员）」；
- 想压制以管理员身份运行的后台进程（普通权限改不动它们，程序会 `skipped` 并写明原因）。

需要时可在「设置」页点「以管理员重新启动」（会弹 UAC）。

---

## 2. 主控制页

| 元素 | 说明 |
|---|---|
| 大开关 | `已关闭 · 点击开启` → `已开启 · 点击关闭并恢复`。开启 = 立即压制当前所有后台进程；关闭 = 逐条回滚 |
| 状态 / 档位 | 当前运行状态与档位名（轻度 / 标准 / 重任务） |
| 「立即恢复全部」 | 不管开关状态，立刻把记录过的改动全部写回原值（红色按钮） |
| 「暂停 30 分钟」/「恢复运行」 | 临时停 30 分钟，期间不压制也不回滚；到点自动恢复 |
| 档位（轻度 / 标准（推荐）/ 重任务 / 自定义（v1 未开放）） | 见第 4 节。第四档是禁用状态，本版本没有自定义入口 |
| 当前前台进程 | 显示前台窗口的进程名、路径，以及本程序对它做了什么（前台进程会被提升/跳过，具体看该行说明） |
| 被调整的进程 | 字段级明细表，最多保留 500 行 |

### 「被调整的进程」怎么看

列：`时间 / 进程 / PID / 字段 / 恢复前（原始值） / 恢复目标（当前值） / 状态 / 说明`

- 字段：`PriorityClass`（优先级类）、`PowerThrottling`（EcoQoS 限速）、`MemoryPriority`（内存优先级）、
  `IoPriority`（IO 优先级）。
- 状态字段的读法：
  - `已压制` / `已提升` = **写入并读回确认**成功；
  - `跳过：xxx` = **按策略没动它**（原因写在右列，例如白名单、session 0、系统核心组件、权限不足）；
  - `restored` = 已还原；`skipped-gone` = 目标进程已退出；`unrecoverable:working-set` = 工作集修剪，无法还原（见第 7 节）。

> 这个列表只显示**被改动过**的进程，不是全机进程列表。想知道程序到底看见了多少进程，
> 用第 8 节的自检方法（看日志里 `decisions=`）。

---

## 3. 内存清理页

- 顶部是系统内存实时采样（每秒刷新）：可用 / 已用 / 使用率。
- **手动清理**：点了就动手（`requireUserIdle:false`），不受「你正在使用电脑」限制。
  结果会给出「候选 / 实际回收」的数量与跳过原因统计，并记入 `op=mem-clean` 历史。
- **自动清理**（v1.2 默认**全开**，与你上次设置的「拉满」一致）：
  - 「内存使用率达到阈值时自动清理」：阈值默认 **95%**（60–95 可调）；
  - 「按固定间隔自动清理」：默认 **每 240 分钟**一次（5–240 可调）。
  - 不管哪条触发，动手前都要过**三道空闲门禁**（这就是「清理会把游戏搞卡」的解药）：
    1. 整机 CPU 空闲率 ≥ **60%**（双采样 1 秒算出来；游戏时整机通常 <20%，一定被挡住）；
    2. 键鼠已空闲 ≥ **5 分钟**（你正在操作时一律不动手）；
    3. 前台**不是全屏程序**（全屏游戏 / 全屏视频）。
    任一不满足就跳过，并记下原因（`skipped:cpu-busy` / `skipped:input-active` / `skipped:foreground-fullscreen`）。
  - 冷却期固定 **10 分钟**，不可配置（防高频反复清理）。
- **定时清理状态**卡：显示最近一次判定结论（已执行 / 已跳过）、原因、以及下次检查时间。
  「还没到检查时间点」也会如实显示，不再是空白。
- 「同时清理低优先级的待命页（仅管理员）」：需要管理员，普通权限会提示无权限（不会抛异常）。
- 关于收益：清理是把进程工作集换出到待命列表，**数据不丢**，系统需要时会读回，
  所以「整机可用内存」通常看起来不变。内存不紧张时收益接近零——这页只在有内存压力时有意义。
- 默认值存在 `%LOCALAPPDATA%\ForegroundBooster\config.json` 的 `ui` 段与 `memClean` 段，改一次就记住。

---

## 4. 三个档位（做什么 / 代价）

| 档位 | 对后台进程做什么 | 可逆性 | 什么场景用 |
|---|---|---|---|
| 轻度 | 优先级降到 `BELOW_NORMAL`，其余不动 | 完全可逆 | 保守；笔记本电池、只想微调 |
| 标准（推荐） | 优先级降到 `IDLE` + EcoQoS 限速（executionSpeed=1）+ 内存优先级 `VERY_LOW` + 主线程 IO 优先级 `VeryLow` | 完全可逆 | 日常：前台游戏/编译/视频会议时压后台 |
| 重任务 | 同标准，另可勾选「工作集修剪」 | 前三项可逆，**工作集修剪不可逆** | 内存吃紧、明确知道代价时 |

切换档位后需要重新点一次开关才会按新档位重算。

---

## 5. CPU 拓扑页（只读）

- 显示 P 核 / E 核拓扑、核心数量与识别依据（`GetSystemCpuSetInformation` → `EfficiencyClass`，
  没有用老式 affinity 掩码去猜）。
- 显示当前前台进程可用的核范围、以及是否检测到外部调度器（如 Process Lasso）。
- **这一页没有任何可点的绑定开关**，是刻意的：本版本不写亲和性（写错了会让前台程序抢不到核，
  收益又难以量化）。只把事实说清楚，不摆假开关。

---

## 5.5 电源页（v1.2 新增，默认绝不自动切换）

- 这一页只做一件事：**把你自备的电源方案一键装到这台电脑上并启用**，或者在不用时删掉。
- 方案文件 `powercfg.pow` 已**内嵌进 exe**（`EmbeddedResource`），所以换任何一台 Windows 电脑都能用，
  不依赖 `C:\powercfg.pow` 还在不在。
- 三个按钮：
  - 「安装并启用」：`powercfg /import` 导入 + `powercfg /setactive` 设成当前方案；
    幂等——已装过就直接启用，不会重复导入出同名副本（GUID 记在 `config.json` 的 `powerScheme` 段）。
  - 「恢复上一个方案」：切回你原来的方案；「删除已安装方案」只删**非活动**的那份。
  - 所有操作都需要点按钮，**程序启动、运行、退出三次都会核对当前方案，绝不自己改**。
- 需要管理员：导入/删除方案是系统级操作。普通权限下按钮会提示「需要以管理员重新启动」，
  不会半途写坏什么东西。
- 页面底部有「控制面板 → 电源选项」的路径引导（可复制的只读路径框），想手动调细节可以从那儿进。

---

## 6. 设置页

### 6.1 白名单（三层，只读 + 追加）
- 第 1 层（系统/音频/合成，内置不可删）：`System, Idle, Registry, smss, csrss, wininit, services,
  lsass, winlogon, LogonUI, sihost, dwm, audiodg, explorer, MsMpEng, SecurityHealthService,
  nvcontainer, NVDisplay.Container`。
- 第 2 层（反作弊 / DRM，内置不可删）：`vgc, vgk, EasyAntiCheat, EasyAntiCheat_EOS, BEService,
  BEDaisy, mhyprot*`。
- 第 3 层（共存工具，内置不可删）：`ProcessLasso, WallpaperEngine, Everything`。
- 你可以自己「添加 / 删除所选」追加用户白名单（存在配置里，立即生效）。
- 另外：session 0 的进程、系统关键进程、System32 核心组件也会被判 `system` 跳过（见 `TEST-MATRIX.md` 第 8 条实测数据）。

### 6.2 启动与权限
- 「开机自动启动（当前用户，默认关闭）」：勾选后写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`
  的 `ForegroundBooster` 值；取消勾选会删掉该值。**默认关闭，程序绝不自动开启。**
- 「以管理员重新启动」：`runas` 提权重启；旁边显示当前是否已是管理员。

### 6.3 崩溃兜底计划任务
- 该按钮会调用 `Fb.Cli schedule install/uninstall` 注册 Windows 计划任务。
- **便携单文件包里没有 `Fb.Cli`**，所以在 `<交付目录>` 这版上点它只会返回失败信息，属已知限制；
  需要这个功能请用源码环境（`docs\T6-REPORT.md` 有说明）。默认关闭，不影响其他功能。

### 6.4 诊断日志
- 级别：`Off / Error / Warn / Info / Debug / Trace`，**默认 `Warn`**。
- 想在日志里看到 `event=` 这类运行细节（包括第 8 节的自检行），必须先把级别切到 `Info`，
  再点「立即刷出缓冲区」。
- 「打开日志目录 / 打开配置目录 / 打开快照目录」三个按钮直接定位到 `%LOCALAPPDATA%\ForegroundBooster\`。

### 6.5 工作集修剪（不可逆）
- 勾选后，重任务档会额外把进程工作集修剪到最小。日志标记 `unrecoverable:working-set`，
  关闭开关**无法**把已经换出的页重新塞回去（只能等系统按需读回）。
- 默认关闭；不确定就不要开。

### 6.6 关于（v1.2 新增）
- 显示程序名「前台增效器」、版本号（当前 `1.2.0`）、**数据目录** `%LOCALAPPDATA%\ForegroundBooster\`
  （配置、快照、日志都在它下面）、**当前日志目录**（日志级别为 `Off` 时显示「日志已关闭」）。
- 这两个路径框可以选中复制，排查问题时直接贴给别人。
- 版本号的唯一来源是 `Fb.App.csproj` 的 `<Version>`；启动日志里的 `event=app-start version=` 与
  命令行 `Fb.Cli --version` 都读同一个值，不会再出现三处不一致。

---

## 7. 如何确认「已经全部恢复」

三种方法，任选其一，建议第一种：

**方法一（最直接）——看主界面**
关闭大开关或点「立即恢复全部」后，逐行看「被调整的进程」的「状态」列：全部应为
`restored` / `skipped-gone`（目标已退出）/ `skipped-changed-by-others`（别人又改过，不覆盖）。
不应再出现「已压制」。工作集修剪的行走显示 `unrecoverable:working-set` 属预期。

**方法二 —— 用 CLI 校验残留（需源码环境）**

```powershell
& '%USERPROFILE%\AppData\Local\Microsoft\dotnet\dotnet.exe' run `
  --project .\src\Fb.Cli\Fb.Cli.csproj -c Release -- `
  verify --session <会话id>
```

输出末尾 `restored N / total M, residual 0` 即无残留；退出码 0 = 无残留，1 = 有残留，2 = 用法错。
会话 id 就是 `%LOCALAPPDATA%\ForegroundBooster\sessions\` 下的文件名（不含 `.jsonl`）。
注意 `verify` **必须**带 `--session`，否则会以退出码 2 报用法错。

**方法三 —— 直接读改动流水**

```powershell
Get-ChildItem "$env:LOCALAPPDATA\ForegroundBooster\sessions\*.jsonl" | Sort-Object LastWriteTime | Select-Object -Last 1 | Get-Content | Select-String "session-closed"
```

每个会话文件以 `session-open` 开头、以 `session-closed` 结尾；`reason` 会是
`user-disabled` / `complete` / `recovered-on-start` 等。有 `session-closed` 即代表那次会话已收尾。

---

## 8. 自检：程序真的「看见整台机器」了吗

沙箱/权限问题最典型的表现就是"看着没报错，其实什么也没做"。30 秒自检：

1. 「设置」→ 诊断日志级别选 `Info` → 点「立即刷出缓冲区」；
2. 回主控制页点一次大开关，等 2 秒；
3. 执行：

```powershell
Select-String -Path "$env:LOCALAPPDATA\ForegroundBooster\logs\fb-*.log" -Pattern "engine-initial-apply" | Select-Object -Last 1
```

看到类似 `event=engine-initial-apply rows=44 decisions=329` 就对了：
- `decisions=` = 实际枚举到的进程总数，**300 以上正常**（本机实测 327~330）；
- `30 左右` = 被路径级沙箱了 → 把整个文件夹挪到 `<交付目录>` 或 `%LOCALAPPDATA%` 下再跑；
- 完全没有这一行 = 日志级别还是 `Warn`，或开关没点上。

---

## 9. 崩溃 / 断电之后

- 每次开启都会在 `sessions\` 建一个会话文件，逐条记录"改了谁、哪个字段、原值多少"。
- 程序被强杀、崩溃或断电后，**下次启动会自动扫描未收尾的会话并回滚**，日志里出现：

```text
event=startup-recovery stale=1 restored=3
```

含义：找到 1 个未收尾会话，回滚了 3 个字段。实测证据见 `docs\TEST-MATRIX.md` 第 7 条。
- 已知边界：如果目标进程在恢复时已经退出（或它的句柄已不可用），该字段会被记为
  `skipped-gone` / `skipped:not-supported`（实测里 IO 优先级遇到过），因为进程已不存在——没有实际残留，
  但如果那个进程还在、优先级仍是压低的值，请用 `verify` 复核并保留日志。

---

## 10. 数据与隐私

全部数据在本机，**没有任何联网功能**，也不引用第三方包：

| 路径 | 内容 |
|---|---|
| `%LOCALAPPDATA%\ForegroundBooster\config.json` | 设置（含白名单、档位、日志级别等） |
| `%LOCALAPPDATA%\ForegroundBooster\logs\fb-YYYYMMDD-NNN.log` | 诊断日志（按日滚动，自动裁剪旧文件） |
| `%LOCALAPPDATA%\ForegroundBooster\sessions\*.jsonl` | 改动流水（回滚依据 + 内存清理历史） |

卸载：删掉 exe 与 `<交付目录>` 文件夹 + 删掉 `%LOCALAPPDATA%\ForegroundBooster\`；
若开过自启，先在设置里取消勾选（否则会留下一条指向已删除 exe 的 `HKCU\...\Run` 值）。
程序不装服务、不写系统设置、不动 PATH。

---

## 11. 故障排查

| 现象 | 可能原因 | 处置 |
|---|---|---|
| 开了开关像没开，CPU 没变化 | 被路径级沙箱（进程数只有 ~29） | 按第 8 节自检；把文件夹挪到 `<交付目录>` |
| 双击 exe 直接报「操作被取消」 | 同上，宿主策略拦截 | 必须放在非 `<沙箱目录>` 目录 |
| 关掉窗口后进程还在 | 关窗 = 隐藏到托盘（设计如此） | 托盘右键「退出并恢复」，或「立即恢复全部」后再退 |
| 再次双击没反应，弹一个提示框 | 单实例限制（互斥量只允许一个实例） | 用已有窗口/托盘图标，不要开第二个 |
| 日志里没有 `event=` 行 | 级别是 `Warn`（默认） | 设置 → 诊断日志 → 改 `Info` → 立即刷出缓冲区 |
| 内存清理后"可用内存没变" | 换出到待命列表，属正常语义 | 见第 3 节；这不是故障 |
| 「崩溃兜底计划任务」点了没成功 | 便携版不含 Fb.Cli | 已知限制，见 6.3 |
| 某个管理员进程压不动 | 普通权限不足 | 以管理员重新启动，或把该进程加白名单 |
| 前台程序反而变慢 | 档位过重/与外部调度器冲突 | 降到「轻度」；确认 Process Lasso 等在白名单内 |

---

## 12. 命令速查（需源码环境，exe 里不含 CLI）

```powershell
$sdk = '%USERPROFILE%\AppData\Local\Microsoft\dotnet\dotnet.exe'
$cli = '.\src\Fb.Cli\Fb.Cli.csproj'

# 只读快照（全机进程 + 分类 + 归因），不写任何属性
& $sdk run --project $cli -c Release -- snapshot --json --quiet --no-io-priority

# 回滚一个指定会话 / 回滚全部遗留会话
& $sdk run --project $cli -c Release -- recover --session <会话id>
& $sdk run --project $cli -c Release -- recover --stale

# 校验残留（必须带 --session）
& $sdk run --project $cli -c Release -- verify --session <会话id>

# 内存清理（--dry-run 只统计不动手）
& $sdk run --project $cli -c Release -- memclean --dry-run --json

# 自测：真实 roundtrip（默认操作 Fb.Cli 自己）
& $sdk run --project $cli -c Release -- selftest roundtrip --count 5
```

⚠ 本机**禁止**使用 `dotnet test`（testhost 会弹模态崩溃框并挂死）；跑单元测试请用
`& $sdk run --project tests\Fb.Tests -c Release`。
