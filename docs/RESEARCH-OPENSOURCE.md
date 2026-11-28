# 开源同类项目调研（2026-11-22）

> 触发：用户提出「找找 GitHub 有没有类似功能的开源项目，也许用开源项目改满足本次要求可能效果更好」。
> 结论先行：**没有能直接改用的项目**。核心组合需求在 GitHub 上查无实现。决议为**继续自研主线**，把其中的 MIT / Apache-2.0 项目作为合法可参照的**参考实现**。

## 一、调研方法与一个前提说明

`web_search` 工具（DeepSeek 搜索后端）本次全程 **HTTP 404 / 401 失效**，回退到 Bing 后返回的是与查询完全无关的中文 SEO 垃圾页（搜索「prifinitty」，返回的是搜狗输入法下载页）。

因此改用 **GitHub REST API 直接检索**（`api.github.com/search/repositories` + `/repos/{owner}/{repo}` + `/readme`），结果全部来自 GitHub 本体，未经搜索引擎二次转述。检索式共 7 组，覆盖：

- `process priority manager windows` / `process priority automation`
- `process lasso alternative`
- `foreground process priority boost`
- `ecoqos efficiency mode`
- `foreground ecoqos efficiency mode automatic background` → **0 结果**
- `restore process priority snapshot revert windows` → **0 结果**

最后两组是本次调研最关键的一击：**「前台自动感知 + EcoQoS + 快照回滚」这个组合，GitHub 上零命中。**

## 二、候选清单与逐项评估

| 项目 | ★ | 语言/栈 | 许可 | 活跃度 | 判定 |
|---|---|---|---|---|---|
| [PrimeBuild-pc/ThreadPilot](https://github.com/PrimeBuild-pc/ThreadPilot) | 73 | **C# / WPF / .NET 8** | **AGPL-3.0** | 活跃（2026-11-22 仍在提交） | 同栈最强，但**许可不可融合**、且不做自动管理 |
| [tsuchim/priority-gear](https://github.com/tsuchim/priority-gear) | 0 | **C# / WPF** | **MIT** | 停更（2026-05-31） | **唯一真做前台感知**，MIT 可参照 |
| [chienhaoc/WinMemoryOpt](https://github.com/chienhaoc/WinMemoryOpt) | 1 | C# / .NET Framework 4.8 | **Apache-2.0** | 半活跃（2026-11-06） | 内存方向 API 参考，**其"清全部"思路被我们否决** |
| [TatshSiow/Winderust](https://github.com/TatshSiow/Winderust) | 25 | Rust | GPL-3.0 | 活跃 | 技术栈不同，跨栈移植成本高于自研 |
| [LocustWrinkle/process-lasso-alternative](https://github.com/LocustWrinkle/process-lasso-alternative) | **109** | — | MIT | — | **空壳，无任何源码**（见 2.5） |
| [HS-043212/KillEff](https://github.com/HS-043212/KillEff) | 1 | C++ | EUPL-1.2 | — | 单一功能（关 EcoQoS），无管理逻辑 |
| [CybLight/Priority-Manager-X](https://github.com/CybLight/Priority-Manager-X) | 0 | C# | MIT | 2026-03 | 仅优先级，无前台感知、无快照 |
| [MAROON7doc/Windows-Process-Governor](https://github.com/MAROON7doc/Windows-Process-Governor) | 0 | PowerShell | MIT | 2026-03 | 功能描述最贴切但为脚本实现，无工程化 |
| [SeguraM03/quick-fps-optimizer](https://github.com/SeguraM03/quick-fps-optimizer) | 1 | C# | MIT | 2026-07 | 极简后台优化，无回滚 |

### 2.1 ThreadPilot —— 同栈最强，但三处致命不匹配

**实测元数据**：`stars=73 forks=6`，仓库 185 MB，created 2025-04-01，**pushed 2026-11-22（调研当天仍在提交）**，6 个 open issue，有 Dependabot 自动升级、xunit、CI、codecov、WinGet/Chocolatey 分发渠道。这是一个**真实、活跃、工程化的项目**，不是空壳。

**功能确实覆盖很广**（README 原文）：CPU Sets / CPU 亲和性 / 处理器组 / Intel `EfficiencyClass` 拓扑识别 / **三态 EcoQoS** / **内存优先级** / 电源计划切换 / 持久规则 / 托盘 / 7 语言 / Fluent UI / Realtime 被显式阻止 / High 优先级有警告。

**但它自己明确写了两条不可接受的话**（README "What it does not do (yet)" 原文）：

> - It applies the rules you set. **It has no automatic responsiveness management** like Process Lasso's ProBalance.
> - Saved rules apply only while ThreadPilot is running: **no Windows service**, no registry or IFEO persistence.

即：**它恰恰不做我们最核心的那件事**——根据当前前台自动调配资源。它是个「手工规则编辑器」。这直接消灭了「改它」的最大理由。

**许可硬伤**：AGPL-3.0。一旦基于它修改并分发，整个作品都必须按 AGPL 开源；即使我们只是内部自用，把 AGPL 代码并入自有项目也会污染代码库性质。

**另**：它「always asks for administrator rights」——与我们「默认普通权限」的设计相反。

结论：**只作功能对照与交互设计参照，不碰其代码。**

### 2.2 PriorityGear —— 唯一真做了"前台感知"，MIT，可直接参照

README 原文：

> PriorityGear is a Windows 11 process-priority manager with **foreground-aware rules**.
> - **Base priority for inactive processes.**
> - **Active priority when a process owns the foreground window.**
> - Periodic process scanning and foreground polling.
> - Process grid with matched rule, desired priority, active state, last apply result, and status.
> - Visible logs with **repeated failure throttling**.
> - Explicit failures when priority cannot be applied.
> - It does not require administrator rights.（v0.1 User Mode）

这正是 T3 的核心机制，且是 **MIT**、**C#/WPF 同栈**、作者声明为 **clean-room implementation**（真·原创，不是抄 AutoGear）。

**它的缺口**（也正是我们要做的增量，不能靠改它补上）：

1. 只操作 **PriorityClass 一个字段**，没有 EcoQoS / MemoryPriority / IoPriority —— 而 Windows 11 上 EcoQoS 才是真正的效能杠杆。
2. **没有快照持久化与可恢复回滚**：它只在运行时把优先级改来改去，进程退出后不负责恢复，更没有 jsonl 审计与崩溃自愈。我们的 T4 是产品可逆性承诺的根基，它完全没有对应物。
3. 没有内存清理模块。
4. 规则模型是「按 exe 名/路径匹配」，不是「全局把资源让给前台」的档位模型。
5. 2026-05-31 后停更，无人维护。

结论：**作为前台感知实现范式 + 失败节流 + 规则优先序的 MIT 参考实现使用**（借鉴需在文档中署名 MIT 来源）。不基于它二次开发——因为我们要补的四个缺口比它已有的部分更大。

### 2.3 WinMemoryOpt —— 内存模块的 API 参考，但思路需要反向

README 原文功能：**进程工作集修剪**（公有 Win32 API）、**Standby 列表清理**（未文档化 NT API）、**Modified page list 刷新**（未文档化 NT API）、以及：

> **1-Click Focus/Gaming Mode**: Provides a 5-second countdown to lock onto your foreground app, automatically compressing background memory hogs and applying Windows 11's **EcoQoS Efficiency Mode**.

这**独立验证了我们 T7 的思路是可行的**（别人也在用「锁定前台 + 给后台加 EcoQoS」的做法），且它的三档 API 划分与我们的 T7 设计一致。

**但它的默认行为正是我们判定有害的那一类**——「清全部 standby + 刷 modified page」会让内存数字变好看、随后大量重读磁盘。我们已在 T7 明确只做「低优先级 standby，且仅管理员、默认关」。

许可 Apache-2.0，可用可参照。结论：**作为 NT API 调用细节的参考，行为策略按我们的 §7 排除项执行，不跟它的默认值。**

### 2.4 Winderust —— 技术栈不对，无迁移价值

25★、Rust、GPL-3.0、9.9 MB、活跃（2026-11-22）。功能有 CPU 控制、实例数限制监控、保活重启动规则。但 Rust + GPL 双杀：跨栈移植的成本高于我们自研，许可同样不可融合。

### 2.5 ⚠️ 一个必须点名的空壳仓库

`LocustWrinkle/process-lasso-alternative`（README 自称 **Rein**）在搜索结果里排第一：**109 星**，描述精准命中「Game / Normal / Quiet 三档，启动游戏时翻转优先级与电源计划，关闭后还原」——看起来简直是我们的产品原型。

但实测证据：

- **顶层文件只有 5 个：`.github/`、`.gitignore`、`CONTRIBUTORS.md`、`LICENSE`、`README.md`、`assets/`。没有一行源码。**
- `forks=0`、`watchers=0`、`open_issues=0`。
- `created_at=2026-11-18`（调研前 4 天），但提交历史却有 2026-10-04 起的记录 —— 时间自相矛盾。
- GitHub 语言统计为空（无代码可统计）。

**109 星 + 零源码 + 零 fork + 零 watcher + 时间线矛盾 = 刷星的空壳/营销页。** 它的 README 里写的「v1.2.6 is out now」对应的 Releases 也没有可运行实现。

这条要特别记住：**搜索结果里排名最贴切、星数最高的那个，恰恰是最不能用的。** 星数和描述都不构成可信度证据，必须看文件树和提交历史。

## 三、许可结论（决定「能不能改」的硬约束）

| 许可 | 项目 | 能否并入我们的闭源/自用项目 |
|---|---|---|
| **MIT** | PriorityGear, Priority-Manager-X, Windows-Process-Governor | ✅ 可参照、可复用（保留版权声明） |
| **Apache-2.0** | WinMemoryOpt | ✅ 可参照（保留声明 + NOTICE） |
| **AGPL-3.0** | **ThreadPilot** | ❌ 传染性最强，分发即须全量开源 |
| **GPL-3.0** | Winderust | ❌ 同上（与 Mem Reduct 同类风险） |
| **EUPL-1.2** | KillEff | ⚠️ 弱传染，模糊地带，不碰 |
| 无源码 | Rein | ❌ 不存在可复用的东西 |

**既有的红线继续生效：禁止复制 Mem Reduct（GPL-3.0）代码，只按微软官方文档手写 P/Invoke。** 本条同样适用于 ThreadPilot 与 Winderust。

## 四、决议与后续动作

**决议：继续自研主线（用户 2026-11-22 20:16 确认）。**

理由（按权重）：

1. **核心组合需求零实现**：GitHub 精确检索「前台自动 + EcoQoS + 快照回滚」结果为 **0**。我们要的东西不存在现成品。
2. **唯一同栈活跃项目（ThreadPilot）恰不做自动管理**，且 AGPL + 强制管理员，方向与需求相反。
3. **唯一真做前台感知的项目（PriorityGear）缺四个关键字段与整个回滚体系**，要补的量大于它已有的量。
4. **自研进度已越线**：T1 完成（工具链 + 4 项目骨架 + 测试基础设施），T2 完成（`NativeMethods` 535 行、`ProcessEnumerator` 735 行、`IProcessControl` 349 行契约、`ProcessControl` 603 行，覆盖 4 个字段 + 4 种失败原因 + `pid+creationFileTime` 双键身份校验）。这套东西的深度已经超过上述任何一个项目可用于我们的部分。
5. **可逆性承诺无人可借**：T4 的「先落盘再改进程 / 仅当当前值==我写入的 after 才回写 / PID 复用双键防护 / 崩溃自愈」是本产品的立身之本，开源界没有对应实现可供改造。

**产出与借鉴分工：**

- **T3（前台跟踪 + 策略引擎）**：参照 PriorityGear（MIT）的前台轮询节奏、失败节流、规则优先序；其缺口由我们自行实现。
- **T4（快照回滚）**：自研，无可参照物。这是护城河。
- **T5（WPF 界面）**：可参考 ThreadPilot 的「High 优先级警告 + Realtime 禁止」交互设计（仅设计思路，不取代码），以及 Rein 的「三档一词」产品抽象（我们已有档位模型）。
- **T7（内存清理）**：参照 WinMemoryOpt（Apache-2.0）的 API 组合与三档危险度划分；**行为策略反向于它**——只清低优先级 standby 且默认关。
- **T6（打包分发）**：ThreadPilot 的 WinGet/Chocolatey 分发路径可作为远期参考。

**本文档为调研证据留档，后续专家在实现前应读一遍第三节许可结论，避免误引 GPL/AGPL 代码。**

---

调研执行：编排者（lead），全部结论基于 `api.github.com` 实时返回的元数据、README 原文与文件树，非搜索引擎转述。
