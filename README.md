# ForegroundBooster（前台增效器）

> 一个 Windows 桌面小工具：把 CPU、内存、I/O 资源**优先倾斜给当前前台窗口**，等你不用了，**一键按原值逐字段回滚**。

打开开关 → 资源向你在用的程序倾斜；关掉开关 → 完全恢复原状。每条改动都先落盘原值再写入，程序被强杀或崩溃后下次启动会自动补做回滚。

**v1.2.22** ｜ 测试 171/171 通过 ｜ 构建 0 警告 0 错误 ｜ Windows 10 / 11 x64

## 截图

主控制页（左深色 / 右浅色）——同一个界面，跟随系统主题自动切换：

<table>
<tr>
<td><img src="assets/screenshots/main-dark.png" alt="主界面（深色）" width="380"></td>
<td><img src="assets/screenshots/main-light.png" alt="主界面（浅色）" width="380"></td>
</tr>
<tr>
<td><img src="assets/screenshots/settings-dark.png" alt="设置页（深色）" width="380"></td>
<td><img src="assets/screenshots/settings-light.png" alt="设置页（浅色）" width="380"></td>
</tr>
</table>

底部悬浮 Dock 特写（左深色 / 右浅色）：

<table>
<tr>
<td><img src="assets/screenshots/dock-dark.png" alt="悬浮 Dock（深色）" width="380"></td>
<td><img src="assets/screenshots/dock-light.png" alt="悬浮 Dock（浅色）" width="380"></td>
</tr>
</table>

截图均为程序实机运行的真实窗口像素，非示意图。

## 快速上手

1. 下载发布包（`ForegroundBooster-portable-win-x64.zip`）并解压到任意目录。
2. 双击 `ForegroundBooster.exe`，点主界面的大开关。**程序不会自己开启**，必须手动点一次。
3. 首次运行可能出现 Windows SmartScreen 提示（程序未做代码签名）：点「更多信息」→「仍要运行」。

发布包**自带 .NET 运行时**，目标机无需安装 .NET、无需任何运行库；默认普通权限即可运行。

> ⚠️ 解压路径**不要包含中文或全角字符**（原因见「已知限制」）。

详细运行说明见 [`docs/how-to-run.txt`](docs/how-to-run.txt)。

## 界面导航

窗口底部是悬浮 Dock，五个按钮切换内容区；左上角三个圆点是最小化 / 最大化 / 关闭（关闭 = 最小化到托盘，不退出程序）。

| 页面 | 做什么 |
|---|---|
| **主控制** | 总开关、档位选择、当前前台进程与字段级改动明细、被调整的进程表 |
| **内存清理** | 系统内存实时采样、手动清理、自动清理的阈值与间隔、门禁判定结果 |
| **CPU 拓扑** | 处理器分组 / 核心分布与外部调度器检测（只读） |
| **电源** | 导入自带 `.pow` 方案并手动切换、切回上一个方案 |
| **设置** | 白名单、开机自启、外观主题、崩溃兜底计划任务、诊断日志级别 |

## 功能特性

**前台跟踪与档位**

- 监听前台窗口切换（`SetWinEventHook`），自动把资源重心移到当前前台进程。
- 前台进程被提升为 `HIGH` 优先级并解除 EcoQoS 限速；**绝不使用 `REALTIME`**。
- 「自定义」档位**尚未开放**，界面中为禁用状态（本项目不摆假开关）。

| 档位 | 对后台进程做什么 | 可逆性 |
|---|---|---|
| 轻度 | 优先级降到 `BelowNormal`，其余不动 | 完全可逆 |
| 标准（推荐） | `IDLE` + EcoQoS 限速 + 内存优先级 `VERY_LOW` + 主线程 I/O `VeryLow` | 完全可逆 |
| 重任务 | 与标准相同 | 完全可逆 |

工作集修剪（`unrecoverable:working-set`）是**不可逆**操作，按「没把握就不接线」的原则暂未开放，设置页中为禁用状态。

**不打扰你正在做的事**

- 用户白名单：自己指定永不动手的进程（内置系统 / 音频 / 反作弊 / 共存工具三层，不可误删）。
- 自动跳过「反复抢前台」的程序：按**行为**识别（60 秒内进入前台 ≥5 次、且平均停留不足 6 秒 → 跳过 5 分钟），**不绑定具体进程名**，换台电脑同样生效；有键鼠输入时不判定。
- 前台切换带去抖与最小驻留；「暂停 30 分钟」期间不压制也不回滚，到点自动恢复。

**内存清理**

- 工作集修剪 + 低优先级 standby 清理，手动与自动两条路径；手动清理不受空闲门禁限制。
- 自动清理受**三道空闲门禁**约束：整机 CPU 空闲率 ≥ 60%、键鼠空闲 ≥ 5 分钟、前台不是全屏程序；任一不满足即跳过并如实记录原因（`skipped:cpu-busy` / `skipped:input-active` / `skipped:fullscreen`）。
- 阈值清理（默认 95%）与定时间隔清理（默认 240 分钟）均可调，冷却期固定 10 分钟。

**界面与常驻**

- 浅色 / 深色双主题：跟随系统自动切换，也可固定（三档：跟随系统 / 固定深色 / 固定浅色）。
- 底部悬浮 Dock 导航，带弹簧物理效果（悬停放大、磁性吸附、透镜溢出、果冻形变），支持键盘导航（← → / Home / End）。
- 托盘常驻；开机自启（可选管理员档登录静默提权、不弹 UAC）。
- 热键 `Ctrl+Alt+Shift+R`：紧急全部恢复。
- 诊断日志：可开关、可调级别（`Off` / `Error` / `Warn` / `Info` / `Debug` / `Trace`）。

## 为什么它和别人不一样

大多数「优化 / 加速」工具的问题是：改了之后你**不知道它改了什么、也不知道怎么改回来**。这个工具把三件事做成了硬约束：

1. **开关语义严格可逆** —— 每写一个字段，先把原值落盘再加改动。关闭开关时逐字段写回原值，不是「重装一遍系统设置」也不是「重启大法」。
2. **崩溃自愈** —— 每条改动写入 jsonl 审计日志（`session-open` / `change` / `restore` / `session-closed`）。进程被强杀、崩溃或断电后，**下次启动会自动扫描未收尾的会话并回滚**，日志里会留下 `event=startup-recovery stale=1 restored=N`。
3. **全程可审计** —— 每条改动落盘；`Fb.Cli` 提供 `snapshot`（只读快照）/ `recover`（回滚）/ `verify`（校验残留）命令，**退出码即结论**。

## 如何确认「已经全部恢复」

**方法一（最直接）—— 看主界面**：关闭大开关或点「立即恢复全部」后，逐行看「被调整的进程」的「状态」列，应全部是 `restored`（已还原）/ `skipped-gone`（目标进程已退出）/ `skipped-changed-by-others`（别人又改过，不覆盖），不应再出现「已压制」。

**方法二 —— 用 CLI 校验残留**（源码环境）：

```powershell
dotnet run --project src/Fb.Cli/Fb.Cli.csproj -c Release -- verify --session <会话id>
```

输出末尾 `restored N / total M, residual 0` 即无残留；退出码 `0` = 无残留，`1` = 有残留，`2` = 用法错。

**方法三 —— 直接读改动流水**：每个会话文件以 `session-open` 开头、以 `session-closed` 结尾。

```powershell
Get-ChildItem "$env:LOCALAPPDATA\ForegroundBooster\sessions\*.jsonl" |
  Sort-Object LastWriteTime | Select-Object -Last 1 | Get-Content | Select-String "session-closed"
```

**Fb.Cli 其他命令**（便携发布包中**不含**此工具）：

```powershell
dotnet run --project src/Fb.Cli/Fb.Cli.csproj -c Release -- snapshot --json --quiet  # 只读快照
dotnet run --project src/Fb.Cli/Fb.Cli.csproj -c Release -- recover --stale         # 回滚全部遗留会话
dotnet run --project src/Fb.Cli/Fb.Cli.csproj -c Release -- memclean --dry-run --json
```

## 数据与隐私

全部数据在本机，**没有任何联网功能**，也不引用任何第三方包。数据目录为 `%LOCALAPPDATA%\ForegroundBooster\`：

| 路径 | 内容 |
|---|---|
| `config.json` | 设置（白名单、档位、日志级别、内存清理参数等） |
| `logs\fb-YYYYMMDD-NNN.log` | 诊断日志（按日滚动，自动裁剪旧文件） |
| `sessions\*.jsonl` | 改动流水（回滚依据） |

**卸载**：删掉 exe 与所在文件夹 + 删掉 `%LOCALAPPDATA%\ForegroundBooster\`。若开过自启，先在设置里取消勾选，否则会留下一条指向已删除 exe 的 `HKCU\...\Run` 值。程序不装服务、不写系统设置、不改 PATH。

## 从源码构建

需要 **.NET 8 SDK**。

```powershell
.\build.ps1 -Target Build      # 构建（Release）
.\build.ps1 -Target Test       # 跑测试（171 个用例，自执行控制台断言）
.\package.ps1 -Target Publish  # 打包：自包含单文件 win-x64 → .\dist，并生成 zip 与 SHA256.txt
```

`package.ps1` 还支持 `-Target Verify`（只校验已打包产物：存在性、大小、SHA256）与 `-Target SelfTest`（空目录自包含运行、进程可见性、强杀自愈的行为级验收）。

## 项目结构

| 路径 | 说明 |
|---|---|
| `src/Fb.Core` | 纯逻辑类库：Win32 互操作、策略引擎、快照回滚、内存清理、Dock 几何与弹簧、主题解析 |
| `src/Fb.App` | WPF 主程序：界面、引擎宿主、托盘、热键、主题服务 |
| `src/Fb.Cli` | 控制台工具：`snapshot` / `recover` / `verify` / `memclean` / `schedule` |
| `tests/Fb.Tests` | 自执行控制台断言测试（零第三方依赖，PASS/FAIL 由进程退出码承载） |
| `assets/screenshots` | README 配图 |
| `docs` | 用户手册、运行说明、版本历史、测试矩阵等深度文档 |

技术栈：.NET 8 + WPF（MVVM），**零第三方依赖**——所有样式手写，图标用矢量 `Path` / `Rectangle` / `Ellipse` 绘制，测试也不用 xUnit 等外部框架。

## 故障排查

| 现象 | 可能原因 | 处置 |
|---|---|---|
| 关掉窗口后进程还在 | 关窗 = 隐藏到托盘（设计如此） | 托盘右键「退出并恢复」，或「立即恢复全部」后再退 |
| 再次双击没反应 | 单实例限制，只允许一个实例 | 用已有窗口或托盘图标 |
| 日志里没有运行细节 | 日志级别是 `Warn`（默认） | 设置 → 诊断日志 → 改 `Info` → 点「立即刷出缓冲区」 |
| 内存清理后「可用内存没变」 | 换出到待命列表，数据不丢，属正常语义 | 不是故障 |
| 某个管理员进程压不动 | 普通权限不足 | 「以管理员重新启动」，或把该进程加白名单 |
| 开机自启没生效 | 路径含中文，或勾了 exe 的「以管理员身份运行」 | 见「已知限制」前两条 |

更多排查见 [`docs/USER-GUIDE.md`](docs/USER-GUIDE.md)。

## 已知限制

- **仅支持 Windows 10 / 11 x64**。
- **安装路径不能含中文或全角字符**。开机自启的计划任务按 ANSI 代码页解析路径，含中文时启动会失败并报 `0x80070002`（找不到文件），这是已实测的坑。
- **不要勾选 exe 属性里的「以管理员身份运行」**（兼容性 → `RUNASADMIN`）。勾上之后登录时由启动项拉起会先弹 UAC，人不在电脑前就等于没有自启，与本程序「设置页勾选『以管理员权限自启』后静默提权、不弹 UAC」的机制冲突。
- 需要管理员权限才能修改部分受保护进程的属性。程序默认以普通权限运行，设置页提供「以管理员重新启动」按钮。
- 反作弊保护的游戏进程无法修改属性，程序会失败并如实记录，不会静默跳过。
- 自动内存清理依赖「用户空闲」判定。若长时间持续小幅操作（键鼠始终不空闲），可能不会触发。
- 工作集修剪**当前版本固定关闭**（设置页中为禁用状态）：它是不可逆写入，本项目不做没把握的不可逆操作。
- 便携单文件发布包中不含 `Fb.Cli`，因此设置页的「崩溃兜底计划任务」按钮在便携版上会返回失败信息；需要该功能请用源码环境构建。
- 电源方案的导入与切换需要管理员权限，且只在你点按钮时执行。
- CPU 拓扑页是只读的，**不写处理器亲和性**。

## 文档索引

| 文档 | 内容 |
|---|---|
| [`docs/how-to-run.txt`](docs/how-to-run.txt) | 最短上手：怎么运行、怎么自检 |
| [`docs/USER-GUIDE.md`](docs/USER-GUIDE.md) | 完整用户手册（每一页每一个开关） |
| [`docs/CHANGELOG.md`](docs/CHANGELOG.md) | 版本历史与每版改动 |
| [`docs/TEST-MATRIX.md`](docs/TEST-MATRIX.md) | 测试矩阵实测结果 |
| [`docs/DOCK-MIGRATION-SPEC.md`](docs/DOCK-MIGRATION-SPEC.md) | 悬浮 Dock 行为规格 |
| [`docs/UI-GUIDE.md`](docs/UI-GUIDE.md) | UI 设计系统指南 |
| [`assets/screenshots/README.md`](assets/screenshots/README.md) | 配图说明与来源 |

## 许可

[MIT](LICENSE) © 2026 CTERkitty
