# Renderer v2 / Control Panel v4 计划：有限原生原语、模板与用户化 UI

> 状态：**方向基线 DRAFT-1（2026-12-27）**。产品方向来自最新一轮讨论；本文取代 `PLAN-v3.md` 中关于“大量状态化控件 / 内置 Python 自定义控件运行时 / 已批准控件主界面”的后续路线。v3 已完成且仍有效的部分保留（L1Grid 宿主 ADR、原生测量、MCP 回环传输与默认关闭原则）。
>
> 本文是后续任务的总指引。未标“已完成”的内容都是计划，不代表已实现或已通过验收。

## 1. 目标与范围

### 1.1 要解决的问题

- 原生视觉与 Windows 不一致，Provider 复刻仍是占位/近似。
- 控件模型不断按业务功能膨胀；状态逻辑与渲染器耦合。
- App 页面把 Hub、Catalog hash、seq、TTL、工具英文说明等实现细节暴露给普通用户。
- 曾为 Agent 生成的 Python Provider 建设通用执行/审批环境，但普通控件、已有后端（如 FanControl）并不需要它。

### 1.2 本阶段目标

1. Renderer **只渲染、只做标准输入输出**。领域状态、设备调用和复杂脚本全部在外部 Provider/后端。
2. 只维护有限的原生原语，原语内部用编译代码实现自己的交互状态；用模板组合出灵活控件组。
3. 把 App 主界面改成用户产品：控件组画廊、极简 MCP 接入、诊断收进高级页。
4. 保留既有 Hub / Provider / Hook 的真实运行能力，不因界面重构破坏原生控制中心、Hook 恢复和 v2 兼容。
5. 明确暂缓项：后端进程管理、系统服务、统一控件管理器、“已批准控件”主界面。

### 1.3 明确不做 / 暂缓

- **不再扩展内置 Python 自定义控件运行时**；M2 已写的 Python 探测、launcher、Job Object、安装/审批/运行代码作为实验代码冻结，不进入主界面，暂不继续投入。
- **暂不实现后端/管理模块**：不实现由 App 拉起任意 Provider 后端的通用管理器，不实现系统服务/登录宿主，不实现第三方可执行插件安装。
- **暂不在主界面显示“已批准的控件”**；该页从主流程退出/隐藏，保留代码供以后重新设计，不删除数据契约前先做迁移评估。
- Renderer 不执行 Agent 文本、脚本、C# 源码、XAML、样式表，不向 ShellHost 注入任意程序集。
- 不把“标准库 Python”当作安全边界，也不承诺防止同用户恶意代码。

## 2. 架构与职责边界

```text
Provider / 外部后端 / Agent 实现的服务
    负责：领域状态、设备访问、重试/恢复、策略、复杂脚本
    接口：发布控件组模型；接收标准事件；patch 权威状态
                   │ 本机 HTTP JSON（当前既有 v2 方式）
                   ▼
Hub
    负责：Provider 租约、模型/快照、事件路由、连接状态
                   │ 当前既有 proto2 loopback bridge
                   ▼
Renderer Hook (C++/WinRT)
    负责：原生渲染、交互状态、输入映射、产生标准事件
    不负责：业务状态、设备控制、第三方代码

App UI
    用户入口：控件组预览、MCP 接入、设置/诊断
    预览只演示，不代表真实设备已被驱动
```

### D1 — 原语是编译代码，不是数据解释器

当前 Hook 是注入 Shell 的 C++/WinRT 组件。原语实现采用**每个原语独立 C++/WinRT 实现单元**，直接组合原生 `Button`、`ToggleButton`、`Slider`、`FontIcon`、`TextBlock` 等。

- 不在运行期动态编译 C#；不向 Hook 加载 Agent 生成的 C#/DLL。
- “每个原语一份 C# 源码”的想法保留其精神：**行为随原语源码编译**；实现语言随宿主选择 C++/WinRT。
- 原语内部管理通用交互状态；原语不是业务状态机。
- 将来若渲染器改为独立 C# WinUI 进程，再评估 C# 原语实现；当前不为此制造第二套渲染器。

### D2 — 数据仍用数据格式，但只传状态，不传行为

- 网络快照、动态值、模板槽位、原语实例仍用带版本的 JSON 协议。
- JSON 不定义可执行行为；样式 token/模板布局由可信代码拥有。
- 模板允许“组合和绑槽位”，不允许脚本、XAML、任意代码或动态样式覆盖。

### D3 — 状态分三层

| 层 | 归属 | 例子 |
|---|---|---|
| 交互瞬时态 | Renderer 原语 | hover、pressed、focus、拖动中的本地预览、busy 样式、菜单展开 |
| 展示模型态 | Provider 发布，原语解释 | value、checked、enabled、visible、status/statusText、选中 tile |
| 领域/权威态 | 外部 Provider/后端 | WiFi 当前连接状态与连接流程、风扇目标/实际转速、Boost 计时与恢复、失败回滚 |

原则：

- Toggle 点击默认只发“希望设置成什么”的事件；原语不擅自把权威 `checked` 改成成功。
- Slider 拖动期间可保留本地预览并显示拖动交互状态；`commit` 后以 Provider patch 的权威值为准。
- Provider 未响应、离线、busy、error 都由模型状态体现为禁用/等待/错误，而非让渲染器猜测设备状态。
- 原语实现可以提供短暂按压/动画反馈，但不持有跨操作业务状态。

### D4 — 通信方式

沿用当前已验证路径，不在本阶段更换传输：

- Provider/任意外部后端 ↔ Hub：`127.0.0.1` HTTP JSON，Bearer token，发布/更新/心跳/retire，long-poll 取事件。
- Hook ↔ Hub：现有 proto2 本机 bridge（认证、快照/事件）。
- App ↔ Hub：只读投影/管理用已有 API；App 不直接和 Renderer 抢事件。
- Renderer 永不直接调用 Provider 进程/后端/设备接口。

后续如 HTTP 成瓶颈，可在不改变事件语义下优化 `change` 频率或 transport；本阶段不引入 WebSocket/gRPC/私有 IPC 双轨。

## 3. 原语目录（固定、可版本化）

原语只表达原生控件外观、交互与标准事件；任何“WiFi 控件、Boost 控件、温度控件”都是这些原语的模板组合，不是新原语。

### 3.1 通用契约

- 每个实例有稳定 `id`（组内唯一）、`kind`、可选 `automationName`。
- 通用模型字段（按适用性）：`visible`、`enabled`、`busy`、`value/checked`、`status`、`errorCode/statusText`。
- 通用交互态：Normal、PointerOver、Pressed、Focused、Disabled；State 类另有 Checked/Indeterminate；Slider 另有 Dragging/PendingCommit。
- 颜色/字体/圆角/间距使用原生 token 或实测 fallback，Provider 不能传任意 brush/CSS/XAML/模板。
- 事件包含 provider/group/item/type 与必要值；可带请求关联/版本，重复或过期处理在协议层定义。

### 3.2 七个核心原语

| 原语 | 形态/可配项（白名单） | 原语内部状态与行为 | 标准输出 |
|---|---|---|---|
| **Button** | 纯图标或图标+文字；标准/强调/危险/次要等有限语义；`enabled` | hover/pressed/focus/disabled；键盘 Enter/Space；命中动画 | `click`（或带固定 action id 的 invoke） |
| **StateButton** | 图标/图标+文字；`checked`、`enabled`、可选 `busy`/状态色；是/否型状态 | 在 Button 交互上增加 Checked 外观；点击显示按压；不自行提交成功；可选三态留作未来 | `toggle`，携带目标 `value`/intent；Provider 回写权威 checked |
| **SplitStateButton** | 主区是 StateButton/Button；次区是固定箭头/更多按钮；两区各自 enabled/checked/glyph | 两独立命中区、统一高度/表面；各自 hover/pressed/focus；禁用和键盘导航；不嵌套两个可交互控件 | 主区 `toggle/click`；次区 `more`；由模板/Provider 决定 more 的结果 |
| **Icon** | Fluent/系统图标字形、尺寸档、语义色（普通/强调/成功/警告/错误/禁用） | 纯展示，不响应 pointer；继承 enabled/离线灰显规则 | 无（若需点击必须由 Button/Toggle 容器承载） |
| **Text** | 标题/正文/说明/数值等有限排版档；截断/换行策略；语义色 | 测量/布局/可访问文本；不解析 Markdown、HTML 或脚本 | 无 |
| **Slider** | min/max/step/value、单位/格式、连续或离散、可选填充轨道；`enabled`、`busy` | hover/pressed/focus；拖动时本地临时值；键盘/滚轮步进；数值量化与边界保护；释放/键盘确认产生 commit | `change`（可选、预览用途、限频/最新优先）；`commit(value)` 是权威意图 |
| **SliderTrailingButton** | 与 Slider 同一行尾部的固定 icon button；`glyph`、可选 `checked`/`enabled`/状态色 | 45/48 DIP 级原生图标按钮命中、hover/pressed/focus；与 Slider 的布局/间距 token 一致 | `click`，或 `toggle(desired)`（如 mute/输出切换） |

说明：

- Tile/磁贴不是新的业务原语，优先由模板组合 Icon + Text + StateButton/Button；若原生视觉必须用 GridViewItem 容器，则该容器由模板/原语实现统一提供，Provider 不自行拼。
- Row/Group 是布局容器，不计入可交互原语；不得无限嵌套绕过校验。
- `status` 只影响有限语义外观/可读文本，不驱动 Renderer 自动执行业务转移。

### 3.3 示例：WiFi StateButton

Provider 发布 `checked:false, enabled:true, busy:false`。用户点击后原语只发 `{type:"toggle", value:true}`；Provider 连接系统 WiFi 服务期间 patch `busy:true/status:"连接中"`；成功 patch `checked:true, busy:false, status:"已连接"`，失败保持 false 并带错误。连接、重连、失败策略全在 Provider，不在原语。

## 4. 模板与控件组

### 4.1 定义

- **控件组实例**：一个 Provider 发布的一组槽位/原语实例及状态，有组 `id`、显示名/模板 id、版本。
- **模板**：可信开发者用编译原语定义的一种固定组合与布局，声明槽位、尺寸/间距、允许的原语类型、默认外观和事件出口。
- **灵活模板**：模板可以带可选槽位、重复次数上限、有限布局变体，使同一模板生成不同业务控件组，而不需要为每个业务新增原语。

### 4.2 来源与安全边界

1. 阶段一仅支持**编译注册的内置模板**，随 Hook/App 版本发布；Provider 选模板 id 并填槽位。新增模板 = 代码评审 + 原生视觉验收。
2. 后续如确需 Agent 自定义组合，只考虑受限声明式布局：白名单原语/容器、节点数/深度/文本长度上限、只引用设计 token；由严格校验器解析。它不是代码，不得写状态逻辑。
3. 不运行时编译 C#/C++，不加载 Agent 提供的模板程序集，不允许模板改原生控件模板/任意依赖属性。

### 4.3 期望首批模板（示例，后续按验收增补）

- SliderRow：Slider + 可选 leading/trailing icon + trailing action。
- SliderWithState：Slider + 右侧 Switch/StateButton。
- ActionTile：图标 Tile（Button/StateButton 语义）。
- SplitTile：SplitStateButton 磁贴（主切换 + more）。
- InfoRow：Icon + Text 状态展示。

模板不能强制 Provider 写入底层接口；Provider 只填值/收事件/回写模型。

## 5. App UI 产品规范

### 5.1 总原则

- App 是给人用的控制面板，不是开发者状态监视器。
- 主界面只出现用户对象和用户动作：控件组、预览、显示/隐藏、启用/停止（未来）、连接 MCP。内部 ID/hash/seq/TTL argv/SHA 不进主界面。
- 文案短、直白、可操作；空态给下一步入口；状态尽量体现在控件自身视觉上，不堆解释句。
- 主界面语言不出现 Hub、Catalog、HookConnected、Provider 行投影协议、JSON-RPC、工具英文描述等实现术语。
- 保持浅色/深色、高对比、DPI/缩放、键盘焦点、可访问名称。

### 5.2 保留不动的页面

- **总览与预览**：保留现有清晰信息架构和交互；只更新真实数据来源/必要状态，不借机重排。
- **系统卡片**：不改。
- **自定义按钮**：不改；它作为“用户语言、菜单清晰明确”的基准。

### 5.3 “滑条区域” → 控件组展示页

- 页面不显示 Hub 在线/只读投影正常/Catalog version-hash/Hook/seq/TTL。
- 有控件组：按组卡片预览，像已安装的控件集；展示真实原语外观、模板布局、组名/Provider 可读标题、状态可视。可显示当前值、在线/离线灰显。
- 预览交互：可以演示本地交互态/值变化，但必须标为 App 内预览，不驱动真实设备；或后续绑定只读示意。具体实现选最不易误导的一种并在测试中固定。
- 每组的显示/隐藏若保留，放在组卡片内直观开关/菜单，不再用“本机显示 Provider 行/磁贴”这种协议语言。
- 空态：“暂无控件组 / 让 Agent 帮你创建控件。” 提供去 MCP 页的入口，不显示内部变量。
- 页面加载/刷新错误用用户语言（“无法加载控件组，稍后重试”），诊断码只在高级信息。

### 5.4 “MCP 与自定义控件” → 极简 Agent 接入页

页面标题方向：“让 Agent 帮你创建控件”。

首屏只保留：

1. **开启 MCP**：默认关闭；每次启动 App 重置；提权/不可用时明确禁用与可读原因。
2. **只读**：默认开启；关闭后仅允许 Agent 写入待审草稿，不允许批准、安装、运行、停止或设备控制。切换到可写须有清楚但简短的确认。
3. **连接凭证 / 连接配置**：展示可用配置与复制/显示/轮换。安全上不提供“关闭认证仍监听”的选项；第三项作为凭证操作区（可沿用开关视觉，但语义是显示/使用凭证，不是关闭鉴权）。
4. **直接贴 JSON 配置**：展示标准 MCP 客户端 `mcpServers` JSON；默认 token 掩码，用户可显示/一键复制完整 JSON。复制内容含真实凭据，不写日志。

移出首屏：

- 三只读工具英文名称/描述列表。
- 最近调用审计默认铺满页面。
- “Hub/Catalog/Draft 档尚未实现”等内部说明。
- 任何为开发者解释协议的长句。

高级入口：

- “最近活动/审计”折叠块或设置→高级。
- 审计只显示用户能理解的动作与结果，技术细节/指纹按需。

### 5.5 “已批准的控件” → 暂缓

- 本阶段从主导航移除/隐藏，不继续开发联调其 Runtime/Python/批准/运行界面。
- 保留既有实验源码和测试，不改造成主流程依赖；以后重新评审去留。
- 未来若产品明确需要统一管理器，再按 §8 另行设计，不在本计划第一阶段交付。

### 5.6 设置 → 高级 / 诊断

收纳工程信息：

- Hub 版本/状态、Catalog version/hash、seq、TTL、HookConnected。
- MCP 会话/审计细节、错误码。
- 原生测量/诊断开关默认关，不在普通构建自动输出日志。

普通用户无需进入此页即可完成主流程。

## 6. MCP 在 v4 的职责

1. **传输/安全基线沿用**：仅回环、Bearer token、DPAPI 存取、默认关闭每次启动重置、2025-06-18 有状态 session、无 Origin/错 Host 拒绝、限额/并发、日志脱敏、显式同意才开启。
2. **只读默认**：Agent 先能读取可用模板/原语目录和必要的只读状态；不暴露 token、instance、绝对路径等。
3. **创建控件的含义改为声明式草稿**：Agent 用已批准模板/原语生成控件组模型草稿（槽位、有限属性、事件绑定意图），不是生成 Python/C#/C++ 可执行 Provider。
4. **草稿无执行权**：草稿不能安装、不能运行、不能改 catalog/样式、不能调用设备；提交“待审”只进入后续管理设计。
5. **现有 `custom_control_*` Python 草稿工具退役/隐藏**：不在默认工具面暴露，相关 M2 代码冻结；保留测试仅作为历史实验证据。
6. 在管理/后端方案未定前，MCP 创建流程的交付终点是：可校验的声明式控件组草稿 + App 内预览/审阅入口；真正连接真实后端、安装启用不在本阶段承诺。

## 7. 原生视觉与 S1 继承事项

- 继续使用实测方法（第 11/12 轮探针）：`GridViewItem` 96×88、margin 6/4、native segmented button 96×48、Light 色板等仅是已测基线，不当作所有状态的完整 token。
- 七原语逐一完成原生实现/样式映射：
  - Button/StateButton/Split 区域复用原生按钮视觉，不自创粗边框灰底。
  - Slider 优先非插件原生模板/轨道；测量 label/value typography、禁用、键盘焦点。
  - SliderTrailingButton 与原生音量右侧图标按钮对齐。
- 验收覆盖：Light/Dark/HighContrast、100%/125%/150%（至少 clone 可用范围）、焦点键盘、hover/pressed/checked/disabled/indeterminate（如适用）、离线灰显、长文本本地化。
- S1 只有在逐原语截图/状态矩阵与对比结论齐全后通过；不再以单个截图声称 Gate 通过。

## 8. 暂缓的后端、统一管理器与系统服务（只留方向）

本节不安排当前实现任务，仅记录以后权衡。

### 8.1 外部后端

- 设备/业务后端可由已有 FanControl、Agent 自己进程、独立服务实现，发布控件组模型并消费事件。
- Provider/后端可选择自带管理界面；Renderer 不承担外部逻辑。

### 8.2 App 统一管理（未来选项）

- 未来 App 可以成为控件组的统一管理器：安装/启用/停用/查看状态/后端绑定。
- “已批准控件”实验实现不能直接等同于该设计；重做前需明确哪些后端由 App 管理、哪些由外部自管、凭据/权限/卸载策略。

### 8.3 后台宿主/服务（未来选项）

- MVP 优先：后端由现有外部服务（如 FanControl）提供，或用户显式启动；App 不默认拉任意后台程序。
- 仅当需要关窗/未登录 UI 仍运行时，考虑按用户运行的后台宿主/登录任务；不默认申请 SYSTEM 服务。
- 涉及底层硬件特权写入时，只由固定可信 Broker/服务处理，不执行 Agent/Provider 任意代码。

## 9. 实施顺序与交付门

### P0 — 文档冻结（本文件）

- 本计划评审/签收；在 `PLAN-v3.md` 标注冲突部分由本文件取代。
- 不改生产行为。

### P1 — App 信息架构纠偏（优先）

工作范围：`src/app-v3` UI/Loc/导航/MCP 运行入口的呈现；不接后端。

- 从主导航隐藏“已批准的控件”；M2 服务不再构造可达页面或暴露入口；保留源码/测试。
- 重写“滑条区域”为用户控件组展示页：使用当前可得快照/样例做预览，空态/卡片；删除主界面内部状态卡与长解释；诊断移高级。
- 重写 MCP 页：极简开关/只读/凭证/JSON；默认关、每次重置、认证不可关；审计移折叠/高级。
- 保持 overview/system cards/custom buttons 外观与行为回归。
- 验收：中/英、浅/深/高对比至少基础、空态/错误态/关闭/开启真实截图；新用户文案不含内部术语；旧 Hub/Hook 回归不破坏。

### P2 — 原语契约与目录版本

- 把七原语字段/状态/事件写成版本化 schema + 示例向量；明确 legacy `Slider/Button/Tile` 的映射和兼容策略。
- 更新 `wcb.v2`/catalog 仅在向后兼容层下增量；不推倒现有 Hub/Provider 功能。
- 为模板槽位、状态分层、事件去重/陈旧响应制定测试向量。
- 验收：单元/契约测试；无效属性/超限模板拒绝；Provider 仍可发布既有样例。

### P3 — 原生原语实现与模板

- 将 Hook 中集中拼装的视觉代码拆为原语实现单元；先做 Slider、Button、StateButton、Icon、Text，再 SplitStateButton、SliderTrailingButton。
- 用模板重建现有 Provider 行/磁贴样例，不新增业务原语。
- 完成 §7 视觉矩阵与真实 clone 截图。
- 验收：S1 各原语 Gate；真实 Hub/Provider/Control Center 行/tile 正常；卸载恢复/故障注入不回归（S2 仍需矩阵）。

### P4 — MCP 声明式草稿与预览

- MCP 只读工具可发现模板/原语；后续加受限声明式草稿工具（创建/修改槽位/校验/请求审阅），无执行/批准/设备工具。
- App 预览控件组草稿；管理权限与后端绑定留待后续。
- 验收：安全测试（权限不升级、无任意代码/path 越界、默认重置）与可用性截图。

### P5 — 清理与未来决策

- 决定是否删除/归档冻结的 Python M2 代码与旧 `custom_control_*` 工具。
- 再讨论统一控件管理器、后台宿主、真实设备适配、服务集成；形成单独 ADR/计划，不混入 P1–P4。

## 10. 测试与验收矩阵

- **原语契约**：范围/步长/非法值、double click、键盘、拖动取消、重复提交、陈旧 patch、离线、busy、禁用、事件目标值幂等语义。
- **原生视觉**：每原语全部交互/语义态 × Light/Dark/HC × 常用缩放；截图对照原生参考。
- **模板**：槽位缺失/多余/类型错/节点限制/重复 id/危险文本；渲染降级为只读错误而不崩溃。
- **App UI**：overview/system/custom buttons 快照回归；P1 页面空态、有数据、MCP off/on/readonly/writable、复制 JSON 脱敏；不出现内部术语。
- **MCP**：沿用既有协议/安全测试；新增工具权限负例：只读不可写、草稿不能批准/运行/安装、token 不入响应/日志/审计。
- **运行时兼容**：真实 clone 上 Hub、Provider sample、Hook render、Control Center 正常；退出恢复/热 reload 既有测试不回归。
- **后端/管理**：本阶段不纳入验收。

## 11. 风险与待决问题

1. 原生原语复用真实 WinUI 模板与注入环境兼容性需继续实机验证；不能以近似 token 代替完整状态验收。
2. Slider 高频 change 的限频和权威值覆盖规则需契约测试，避免拖动卡顿或回弹。
3. StateButton/Toggle 的“点击后等待 Provider”反馈方式需实机可用性评审（禁用等待 vs 保留点击动画）。
4. App 控件组预览不驱动真实设备可能造成误解；需明确视觉标识与交互边界。
5. 声明式模板是否足够灵活、是否值得支持，需在 P2/P4 用实际样例验证；不足时优先增加模板而非新增业务原语。
6. 冻结 Python M2 的代码体积/维护负担、是否删除，需单独决策。
7. 统一管理器/后台服务的权限、开机、外部后端归属未定；不提前写死。

## 12. 当前基线资产处置表

| 已有资产 | v4 处置 |
|---|---|
| L1Grid ADR、Hub/Bridge、v2 SDK、空槽恢复等 | 保留，继续作为宿主协议基线 |
| S1 原生探针、tile Light token/v1视觉 | 保留测量；纳入原语重做，不等于 S1 Gate 通过 |
| App overview/system cards/custom buttons | 保留不改，作为回归基准 |
| App `SliderAreaPage` 内部状态卡/预览 | 重做为用户控件组页 |
| MCP loopback/DPAPI/session/默认关闭/只读 | 保留安全基础；页面与工具面按 v4 收缩 |
| MCP Draft `custom_control_*` Python 草稿工具 | 默认隐藏/退役，不再扩写 |
| `CustomControlStore/Installer/RuntimeProbe/ManagedRuntime/RuntimeService` 等 M2 | 冻结为实验代码，不接主 UI；后续决定归档/删除 |
| `CustomControlsPage`“已批准的控件” | 暂缓，退出主导航 |
| `docs/spec/custom-control-v3.md` 的 Python 执行/审批/运行部分 | 被本方向取代；历史保留，不再作为实施指引 |
| `docs/TEST-REPORT-v3.md` | 继续作为历史实测证据账本；新阶段追加新证据 |

---

**一句话路线：Renderer 只做有限原生原语与标准 I/O；原语内部状态用编译代码；Provider/后端拥有业务状态；模板负责灵活组合；App 界面回到用户语言；MCP 只提供简洁接入与声明式草稿；Python 运行时、已批准控件页、后端和系统服务暂缓。**
