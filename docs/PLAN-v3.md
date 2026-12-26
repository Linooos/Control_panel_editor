# Renderer v2 后续计划：原生视觉、滑条区域 UI 与 MCP 自定义控件

> **方向更新（2026-12-27）**：后续任务以 `docs/PLAN-v4.md` 为总指引。本文历史内容保留；其中内置 Python 可执行自定义控件、已批准控件主界面和后端扩展路线已被 v4 暂缓/取代。已完成的 L1Grid、原生测量、MCP 回环安全基础等仍有效。

> 状态：**DRAFT-2，已吸收首轮三路评审的阻断项，待复审**。本文件只定义下一阶段；复审签收前不开始生产代码修改。
> 基线：`main @ d1e849a`，v2 核心功能与既有证据见 `docs/TEST-REPORT-v2.md`。

## 1. 现状与本次要解决的问题

已成立的事实：

- `deckhub2`、`wcb.v2`、catalog、snapshot、layout、outbox、proto2 bridge、隔离 v2 Hook 已实现并在真实 Win11 24H2–26H2 clone 中运行。
- 底部 Provider 行实际挂在 **L1Grid 的独立平级行**，不是 `SlidersGroup` 内部 `ItemsStackPanel`；后者经实机证明不能安全接收普通 UIElement。用户已原则接受“若回退更稳定则接受”，但需要固化为正式架构记录。
- 顶部 Provider tiles 与行内按钮当前是 `Border/Button/FontIcon/TextBlock` 拼出的 `neutral_placeholder` 复刻，**功能通过不等于视觉验收通过**。用户已指出按钮样式/字体与原生不一致。
- 原生 `WinControlBar.App` 是 WinUI 3/.NET 10 桌面前端，当前只有总览预览、系统卡片、自定义按钮、设置；预览中的滑条是静态示例，没有 WinControlDeck v2 状态，也没有 MCP 或 Agent 自定义控件入口。
- v1 源码/产物保持冻结；新的 Hook 在 `src/renderer-v2/Hook`，v2 DLL 在独立输出目录。

本阶段目标：

1. 把新增行按钮与三类 Provider tile 做到可验收的原生视觉，不再把占位实现称为原生复刻。
2. 正式固化 L1Grid 回退契约、恢复事务和稳定性边界，并完成剩余压力/主题/DPI 矩阵。
3. 在隔离的 App v3 中加入“滑条区域”与“MCP / 自定义控件”界面逻辑。
4. 提供本机 MCP 连接，让 Agent 能读取 v2 状态并制作自定义控件草稿；生产启用必须由操作者在 App 中审阅批准。

非目标：

- 不让 Provider/Agent 写 catalog、样式表、XAML/CSS 或向 ShellHost 注入任意代码。
- 不重新发明 v1 Deck API；v1/v2 仍不混跑。
- 不把 L1Grid 回退重新改成不安全的 ItemsStackPanel 子项追加。
- 不实现“任意原生新 kernel 热加载”；需要新原生控件行为时仍走编译期 kernel/插件升级。

## 2. 信任层与架构边界

| 层 | 身份 | 可以做什么 | 不可以做什么 |
|---|---|---|---|
| Operator / App UI | 本机登录用户 | 开关接管、查看状态、批准/停用自定义控件、配置 MCP 权限与端口、隐藏本地 Provider 区域 | 不能绕过原生恢复、不能把批准权委托给未认证网络请求 |
| Provider / SDK | 普通外部进程 | 在 catalog 已声明模板/原语中选择并填业务参数，发布/回收 lease | 不写 catalog/样式/CSS/XAML，不安装代码，不直接控制 Hook |
| MCP Agent | 本机经认证的 MCP 客户端 | 只读状态；在 staging 目录创建/修改自定义控件草稿；提交审批请求 | 不能写安装目录/catalog、不能直接批准、不能启动未批准代码、不能访问 staging 以外文件 |
| Approved Custom Control | 操作者明确批准的本机 Provider 包 | 使用公开 `wcb.v2` SDK 作为独立子进程发布自己的行/tiles | 规范上仍只是普通 Provider、无 Hook 特权；OS 不隔离同用户 Python，详见 §8.4 |
| Hook kernel | 编译进 DLL 的可信代码 | proto2、catalog 校验、快照、L1Grid 行/tiles overlay、事件 | 不执行 Agent 文本/XAML，不把网络输入当样式或代码 |

**核心边界**：MCP 的“自定义控件”首先是使用既有 v2 原语/模板的 Provider 草稿与受管进程；它不是把生成代码送进 ShellHost。真正新增原生控件种类属于 kernel 开发，不在 MCP 热安装范围。

## 3. 冻结的设计决定（提案）

### D1 — 接受 L1Grid 平级行，正式修订 v2 结构契约

- 保留原生 `SlidersGroup`/音量滑块，不替换它。
- 无普通纵向 StackPanel 时选 L1Grid；每行一个独立 `RowDefinition` + L1Grid 直接子元素，不构造纵向 DeckHost。
- 插入前保存所有行号/跨行，失败完整回滚；移除按弱引用/父身份恢复，移除本插件插入的定义。
- 明确 **禁止目标** `ItemsStackPanel`，含类型检测及其所有别名/投影。
- 以 ADR 记录实测树：`GridViewItem → ItemsStackPanel → ItemsPresenter → ScrollContentPresenter → … → SlidersGroup`。
- 原生覆盖最小化：仅 L1Grid 的子项集合、RowDefinitions 和自身行的 Grid.Row/ColumnSpan。

### D2 — 原生优先，视觉复刻只作经测量回退

每个新增视觉元素按以下顺序选实现：

1. 复用真实原生控件/模板/主题资源（在只读调查确认可安全实例化后）。
2. 无法复用时，按实测样本+设计 token 做复刻；token 必须来自当前宿主测量，不用随意常量。
3. 测量不足或主题状态缺失时保持不可验收状态，不用“看起来差不多”关闭。

需要覆盖的对象：

- 行内 `button.icon`（普通/disabled/hover/pressed/focus，含图标与可选 label）。
- 行内 slider 的外围 label/value typography、轨道命中与禁用态；滑块本体优先沿用非插件原生 Style/Template。
- 顶部 Provider tiles：`action`、`toggle`、`toggle-split`（主区/右侧 `more` 独立命中），四态 + active。
- 磁贴的圆角、Pill/卡片表面、背景材质明度、边框、间距、图标字体/大小/居中、标题字体族/字号/字重/行高、颜色资源。

原生控件复用若需要改变 GridView ItemsSource、写原生子项或注入任意模板，直接判为不可接受，回到复刻。

### D3 — Operator 可以控制“显示与否”，但不替 Provider 写业务数据

App 的滑条区域页面是**运维/预览界面**，不是第二个 Provider 编辑器：

- 展示 v2 Hub/认证/目录身份、在线 Provider 的只读行与 tiles、模板/原语、lease/layoutRev、离线原因、事件计数。
- 提供 Operator 本地偏好：显示/隐藏 Provider 行区域、显示/隐藏 Provider tiles（独立开关）；默认都开启。偏好属于操作者，可随时恢复，不修改 Provider 发布内容/catalog。
- “预览”是从 Hub 只读快照渲染的 App 内预览，不控制真实 Hook 的 XAML，不假装替代 Control Center；真实壳内视觉仍以 Hook E2E 和截图验收。
- App 绝不提供 catalog 写按钮、任意样式输入或“编辑 Provider 业务值”入口。

### D4 — App v3 物理隔离

- 新前端源码放 `src/app-v3/`（从冻结的 `WinControlBar.App` 基线复制）；`src/WinControlBar` 不修改。
- 新产物输出独立目录，例如 `dist/wincontrolbar-app-v3/`，日志/配置版本可区分；安装部署脚本只显式替换 clone 内目标，不覆盖既有 v1 资产。
- 继续使用现有 WinUI 3/.NET 10 技术栈；新增功能优先 C#/XAML，不引入 Node/WebView 运行时依赖。
- 语言本地化 `Loc`、主题资源、窗口关闭到托盘、Hook 注入/守护行为保留。

### D5 — MCP 是 App 内的本机授权服务，默认关闭

- App v3 内嵌本机回环 MCP endpoint；默认关闭，UI 开启后才监听。建议首版 `http://127.0.0.1:47893/mcp`（可改端口，仅 `127.0.0.1`/`localhost` 回环，不能绑 `0.0.0.0`）。
- MCP 使用 JSON-RPC 2.0 over Streamable HTTP 的最小子集；认证用每安装随机 256-bit Bearer token，仅显示/复制/轮换，不写日志、不写普通 config，使用单独 `%LOCALAPPDATA%\WinControlBar\mcp-secret.json`（DPAPI current-user 或等价 ACL）。
- 首版只接受 loopback `Host`/`Origin` 校验；拒绝浏览器跨源滥用（无 CORS 放行，校验 Content-Type/Origin，无有效 token 返回 401）。MCP 客户端配置由 App 生成可复制片段。
- UI 提供：总开关、端口、端点、token 复制/轮换、客户端连接/最近调用审计、权限档位（只读；只读+staging 草稿）、撤销/停止。关闭时立即停止监听并撤销活动会话。
- 不因安装 App 自动开机监听；不自动把 token 发给任意 URL。

### D6 — Agent 只能写 staging 草稿，批准与运行由 Operator 控制

路径：

- Staging 根：`%LOCALAPPDATA%\WinControlBarDeck\authoring\`。
- 每个控件目录 `<id>/` 由 MCP 创建；严格 ID `^[a-z0-9][a-z0-9._-]{1,47}$`，逐段 realpath/重解析点检查，拒绝 `..`、绝对路径、链接逃逸和超配额文件。
- 草稿只能包含 manifest、一个 Provider 入口源文件、允许的小图标资产与说明；上限（如 ≤64 文件、单文件 ≤256 KiB、总 ≤1 MiB，图标另限）在实现前冻结。禁止可执行二进制、DLL、符号链接、启动脚本自动执行。
- MCP 写入使用乐观版本/内容 SHA；并发修改冲突拒绝，不静默覆盖。
- MCP 工具分两档：
  - Read：`wcb_status`、`wcb_catalog_describe`、`wcb_snapshot_read`、`custom_control_list`、`custom_control_read`。
  - Draft：`custom_control_create`、`custom_control_update_file`、`custom_control_validate`、`custom_control_request_review`。不提供 `approve`/`enable`/`launch`/`delete_installed`。
- Operator 在 App 的“自定义控件”列表查看摘要、文件列表、安装命令/runtime、SHA、入口脚本、验证结果；明确点击“批准并安装”后才原子复制到 `custom-controls/<id>/`。批准记录版本哈希；草稿后续改动不会自动生效。
- “运行”是另一个独立动作，展示解释器绝对路径、参数、工作目录与环境；首版只支持配置的解释器运行纯源码 Provider，不允许 shell 拼接。运行状态、PID、日志、退出码可见，可 Stop/Remove。禁止自动执行、后台隐藏更新、继承管理员令牌；子进程以普通用户、最小环境、工作目录隔离启动。
- 自定义控件仍只能通过公开 Hub HTTP/SDK 发布，App 不把其提升为 catalog/renderer 作者。其运行依赖本机已有 Hub；App 只显示 Hub 状态与 discovery 路径，不内嵌/启动 Hub（首版）。

### D7 — 兼容旧配置与失败可回退

- App 新增配置字段有默认值，旧 config 无字段可读；保存保持未知旧字段或做显式版本迁移，不丢 operator custom actions。
- 新 v2 Hook 操作者开关通过既有 config reload signal 生效；未知字段旧 Hook 忽略；v2 Hook 不信任来自 Provider 的任何配置覆盖。
- MCP 故障、日志/磁盘损坏、端口占用或权限失败只影响 App 新页面/服务：Hook 原有动态区域与原生恢复不受影响；关闭 MCP 不影响已运行 Provider 的 v2 协议路径（由 Operator 决定是否停自定义控件）。

## 4. 工作流与阶段门槛

### V0 — 计划评审与架构记录（当前，先行）

- 本 DRAFT-1 经 3 路独立评审：架构/安全、WinUI/视觉与 App UX、QA/可测与回退。
- 输出 `docs/reviews/v3-*.md`；修订到无 blocker；把 L1Grid 回退记入 ADR（`docs/adr/0003-l1grid-flat-row-host.md`）并更新 TEST-REPORT 状态口径。
- **Gate V0**：计划中没有未定义信任边界/权限落点；每阶段有可验证退出标准；用户接受后再进入实现。

### S1 — 原生视觉复刻与资源探测

1. 在 clone 增加只读诊断（临时/受控日志，不进产品热路径）：输出原生 tile 控件类、可视化子元素树、关键依赖属性（CornerRadius/Padding/MinHeight/FontFamily/FontSize/FontWeight/Background/Foreground/Opacity/Width/Height/Margin）以及原生按钮状态；禁止修改原生项。
2. 保存 Light/Dark/High Contrast 与 100%/125%/150% 的样本截图与数值；识别哪些资源可公共取得、哪些是 Shell 私有。
3. 优先实现原生模板复用 PoC；若不可安全取得，建立 `V2VisualTokens`（Hook 内编译期/主题映射）替代硬编码 `neutral_placeholder`。
4. 重做 Provider tile 视觉与 `button.icon` 行按钮；对 toggle-split 精确划分主区/arrow 命中且外观为一体原生分段。
5. 图片对比不设空泛“看起来像”：至少做并排截图、找到的几何差值（高度/圆角/字号/颜色）记录；100% DPI 下关键尺寸与原生样本偏差目标 ≤1 DIP、颜色由主题资源直接继承（若用采样常量需列出）。无法满足时保持阻塞并报告，不宣称完成。
- **Gate S1**：Light/Dark/HC 和 disabled/active/pressed/hover 样本可复核；最终 v2 DLL 不再含 `neutral_placeholder` 的交付默认；新增视觉不改变 native GridView ItemsSource/分页。

### S2 — L1Grid 回退固化与稳健性

1. 把当前 Hook 内的插入/恢复逻辑抽成可审查小模块或等价清晰分区，加入实例/行定义/原行号的不可变事务记录；重复挂载先释放旧记录，不累积。
2. Operator 开关（见 D3）接入：关闭行区域/磁贴区域时不卸载原生，仅移除本插件节点；重新开启重建；处理 signal、离线、锁屏恢复、ShellHost 重启。
3. 补测试：反复打开/关闭与重连、100 次挂载/恢复循环、多 Provider 2/4/8 行与 tiles 上限、窄宽 `row_no_room`、原生行号/span 完整还原、ShellHost 重启后无重复。
4. 补 DPI/主题/触控/滚轮截图及多 Provider/FIFO 压力；若发现 L1Grid 结构冲突，fail-closed 零插件行并保留恢复日志。
- **Gate S2**：原始 L1Grid RowDefinitions/Children 顺序/行号/span 在卸载后逐项等于挂载前（测试/日志核对）；无重复节点；最终 DLL 通过矩阵。

### A1 — App v3 壳层、状态与“滑条区域”页面

1. 复制 App 基线到 `src/app-v3`，先做无行为变化构建，验证 clone 可编译运行和原接管/托盘功能回归。
2. 新增 v2 只读状态服务：读取 `%LOCALAPPDATA%\WinControlBarDeck\v2\hub.json`（及测试显式 path），GET `/v2/health`、只读 `/v2/snapshot`；token 只驻内存/请求头，不进普通日志。Hub/v2 不可用时显示可解释状态，不崩溃。
3. 新增“滑条区域”导航页：
   - 顶部状态卡：Hub 版本/端口、catalogVersion/hash/available、Auth/连接状态、leaseTtl；
   - Provider 列表/预览：rows 的模板/原语/online/disabled、tiles 的 kind/active/online；只读；
   - Operator 开关：`v2ProviderRowsEnabled`、`v2ProviderTilesEnabled`（本地偏好），由 Hook v2 热重载；关闭只影响本机可见性；
   - 预览必须使用与真实 Hook 一致的已批准视觉 token/布局说明；App 预览仅示意，不驱动真实 XAML。
4. 总览增加 v2 简状态（是否认证、rows/tiles 数、catalog 是否有效）；语言资源同时补中文/英文键；浅深主题可用。
- **Gate A1**：旧页面/接管/托盘/自定义按钮无回归；新页面对“Hub 未启动/无目录/Provider 离线/在线/超长文本”均有实机截图与错误状态；App 不提供 catalog 写入口。

### M1 — App 内 MCP 本机服务与 UI

1. 新增 MCP/JSON-RPC 小型服务（只绑定回环）；实现 initialize、tools/list、tools/call 所需最小协议子集，错误结构可诊断。
2. 认证与 UI：默认关闭；开启后生成/使用 token；显示 endpoint 和可复制客户端配置片段；连接/调用审计（时间、tool、结果码，不含 token/完整敏感载荷）；权限档位（只读 / 只读+草稿）；轮换 token 断开旧会话；关闭停止服务。
3. 只读工具接 A1 状态服务；catalog 仍只读；snapshot 返回内容做大小上限与敏感字段过滤（不能泄露 hub token，因为 snapshot API 本身已用 token 请求但不回显）。
4. 测试：未认证 401、错误 Origin/Host、非 loopback 绑定拒绝、方法不存在的 JSON-RPC 错误、并发调用、token 轮换、关闭端口释放、审计脱敏、UI 状态同步。
- **Gate M1**：外部本机 MCP 客户端能以配置片段初始化并调用只读工具；无 token 无法访问；Store/日志搜不到 token；关闭后端口关闭。

### M2 — Staging 草稿、审批与受管 Provider

1. 冻结 `custom-control.json` manifest v1：`schemaVersion,id,name,description,icon?`、runtime（首版 `python` 路径由 Operator 本次会话选择）、entrypoint 相对路径、SDK API、所需模板/原语说明（只作文档，发布仍由 Hub/catalog 判定）。首版运行环境不提供第三方包安装；这不是代码安全边界（批准代码仍任意）。
2. 实现 staging 文件工具（create/update/read/list/validate/request_review）；路径逃逸/配额/二进制/可执行扩展名/链接拒绝；draft 状态机 `draft → validating → changes_requested|ready_for_review → approved|rejected|installed`；任何 MCP 写入不改变 approved/installed 版本。
3. `validate` 与 Hub/catalog 同源或严格镜像的 schema 检查：至少 manifest/文件/ID/路径；可用隔离 Python 子进程编译/无执行检查？禁止自动运行生成的 Provider；语法检查可以 `ast.parse` 模式（若解释器可用）但不得执行顶层代码，失败信息进审批页。
4. App “MCP / 自定义控件”UI：
   - 开发草稿列表、文件内容/差异查看、请求审批 badge；
   - 批准页展示 runtime、入口绝对路径、文件 SHA、网络/Hub 权限说明；明确 “批准安装”和“启动”分开；
   - 运行面板 PID、状态、最近日志、Stop、卸载；异常退出不自动重启。
5. 受管子进程：普通用户、非提权、唯一 `BuildLaunchPlan` 固定 executable+参数列表、工作目录内容寻址安装目录、最小环境并设置 v2 hub discovery path、日志截断轮转但标为不可信输出；仅批准且安装后可启动。首版依赖仅 Python 内置库与打包 wcb.v2，不提供 shell。
6. 端到端：MCP 创建草稿 → Agent 用 wcb.v2 写一个控件（例如 icon+slider+button 或 action/toggle tiles）→ App 审阅/批准/启动 → 真实 Hub+Control Center 出现该 Provider 行/磁贴并可拖动/click，Provider 收到 events → Stop 后离线灰显→卸载无残留。
- **Gate M2**：Agent 没有任何直接批准/运行/写 catalog/写安装目录工具；Operator UI 可追溯每版 hash/命令/日志；恶意路径/超限/篡改被拒；批准并启动流程在 clone 完整通过。

### G1 — 汇总与交付

- 更新 API/Skill v3（App 运维操作、MCP 客户端配置、自定义控件开发流程），保留 Provider 边界说明。
- 统一报告：功能、视觉、稳定矩阵、MCP 安全测试、已知限制和实测截图/哈希。
- 只在每个阶段自测通过后 Git commit；不 rewrite v1；不自动 push。

## 5. 详细测试矩阵

| 域 | 用例 | 期望/证据 |
|---|---|---|
| 原生视觉 | Light/Dark/HC × 100/125/150%，action/toggle/toggle-split、button disabled/active/pressed/hover | 对照截图+实测几何/资源；未达标阻塞 |
| Slider Host | 开/关控制中心 100 次、ShellHost 重启、App 两开关切换 | 无重复行/tile；L1Grid 原始 rows/spans/children 顺序还原 |
| Provider 压力 | 1/2/4 Provider；rows/tiles 配额边界；快速上线/离线/epoch | Hub 配额拒绝/恢复正确；UI 不崩、无错挂 |
| 事件 | slider change 节流/commit、连续 button/tile clicks、more | Provider journal seq/type/value 正确，at-most-once/FIFO 界限 |
| 目录/协议 | 坏 catalog、hash 失配、目录 A/B、无 catalog | fail-closed 原生 UI 正常；恢复重连；不热载旧身份 |
| App 状态 | Hub 未启动/断线/恢复、无 token、超长 label | 错误可读、不崩、不写 Hub/catalog |
| MCP 安全 | 无 token、错权限、错 Origin/Host、非 loopback、路径遍历/链接/大文件/二进制、并发修改、轮换 | 全部拒绝并有审计；token 不出现在日志/报告 |
| 自定义控件 | 草稿→审核→批准→启动→交互→Stop/卸载；草稿审批后篡改 | 只有批准 hash 可运行；篡改不生效；仍只是普通 Provider |

## 6. 风险与回退

- **原生资源私有**：可能无法复用；回退为实测复刻，视觉门未达标不交付。
- **L1Grid 跨版本模板变化**：入口自检失败则零插件行；不改原生 ItemsSource；明确只支持已测 Win11 版本。
- **App/MCP 扩大攻击面**：默认关闭、仅回环、Bearer token 本用户保护、staging 隔离、Operator 二次批准、无任意 Hook 注入。
- **生成 Provider 代码风险**：批准即同用户任意代码，不是可信内核也不是沙箱；审批页展示入口/完整 argv/哈希及风险，可 Stop/Remove；日志为第三方不可信输出，仅对 App 主动持有的 token 尽力清洗，不承诺同用户代码无法读出/打印秘密。
- **回退**：各阶段独立开关/产物；关闭 MCP 不影响 v2 Hook；移除自定义控件不影响原生/其它 Provider；保留 v1/dist 独立不混跑。

## 7. 评审关注点

请评审明确回答：

1. 信任层与 D2/D5/D6 是否存在越权、任意代码进入 Hook、路径/令牌泄露或 UI 误导？
2. App v3 承载“滑条区域只读运维预览+本地显示开关”和 MCP 服务是否职责合理？是否应独立进程而非 App 内嵌？
3. S1 视觉验收是否可执行且不会误用私有资源/破坏 GridView？S2 对 L1Grid 事务恢复与旧 operator 行为有无遗漏？
4. M2 受管 Python Provider 的依赖/权限/崩溃清理是否足够；哪些必须移出首版？
5. 是否存在缺少的失败门、测试、回退或必须冻结的数据格式，导致实现中再次出现“主页通过但视觉/MCP 未验收”的误报？

---

## 8. DRAFT-2 修订（对前文冲突处具有优先效力）

首轮评审见 `docs/reviews/v3-architecture.md`、`v3-app-ux.md`、`v3-security-qa.md`。三路均为 REVISE；以下为逐项落地后的规范性修订，不再以 DRAFT-1 的宽泛表述验收。

### 8.1 基线账本与原生改写边界（回应架构 B1/B6）

- V0 先把 `TEST-REPORT-v2.md` 的历史描述与实测结论统一：以最新“已执行”清单为准，去掉旧“未执行 hash/A-B”等过时条目；每条证据登记 commit、源码状态、构建日志与 DLL SHA。DLL `8c8a…` 对应“删除重复日志后的最终重建”源码；运行中断言以该最终二进制或同源码重建件为准。
- 官方基线 WinControlBar 在接管模式下本来就改写：`RootGridView.Template`（裸 ItemsPresenter）、包裹外层 ScrollViewer、ScrollViewer 模式、ItemsWrapGrid/ItemsPresenter 高度、分页（SetPagerNumberOfPages(…,1) 并隐藏 pager）、filtered ItemsSource、原生 `GridViewItem.RenderTransform`。这些是**继承的接管模式既有改写**，不再声称原生 GridView 完全未动；v3 不新增第二套同类改写。
- ADR 0003 必须列“改写项 / 归属(v1继承或v3新增) / 生效模式 / 原因 / 恢复动作 / 版本依赖”。v2 Provider rows/tiles 自身只增删 L1Grid 行、tiles overlay、绘制控件；不直接写入原生 GridView ItemsSource/Transform/pager。关闭 Provider rows/tiles 两开关只移除插件节点，不退出原生接管；退出接管沿用基线的原始模板/ItemsSource/Transform/pager/高度恢复，并补退出后逐项基线比对测试。

### 8.2 L1Grid 正式契约与失败语义（回应架构 B2）

- **删除普通 StackPanel 优先路径**。当前已测安全路径只有 L1Grid；解析器只接受唯一 `L1Grid`/`SlidersGroup`/非插件原生 Slider 锚点与合理 sgRow，不再选择未验证的 StackPanel，也不把 ItemsStackPanel 当候选。
- 首次挂载前读取并校验结构指纹（元素身份、Rows/Columns 数、目标 sgRow、现有原生行号/span）；不满足则 `v2_l1_refused`，零修改、零插件行。
- 事务记录必须包含：宿主/原 sliders parent 身份、**每个插入 RowDefinition 的强引用**、移动元素 weak ref + 原 row/span + 插件写入值、插入位置、插件 root 身份。挂载后核对每个插件 root 的父容器和预期 row。
- 卸载只按对象身份移除自己的 root；移除自己插入的定义用强引用定位（IndexOf），绝不按“sgRow 下标连续 RemoveAt”猜。恢复原行/span 仅当对象仍存活、仍由该 L1Grid 直接持有且当前值仍等于插件写入值；任何不匹配写 `v2_l1_restore_conflict`，不覆盖原生新值、不盲删可能被复用的定义，保留尽可能多的结构并报告；全部无冲突才发 restored。
- 行挂载期间不改原生子项自身 ActualHeight/Width；只允许其 Grid.Row 按插入数量确定性下移。测试在挂载前/中/后快照所有原生子项尺寸/相对计划、row/span/Transform；覆盖第 k 行创建或 append 失败、原生中途改行/跨行、native RowDefinitions 增删、weak_ref 失效、ShellHost 重启与 100 次开关；XAML 访问异常不作为可恢复承诺，只处理 WinRT/HRESULT 失败路径并 fail-closed。

### 8.3 视觉验收可操作化（回应架构 B3）

- 状态矩阵冻结为实际可达状态：
  - Row `button.icon`: normal / pointer-over / pressed / keyboard-focus / disabled；离线继承行 disabled+opacity。
  - Row slider: 复用原生非插件 Style/Template，包含 normal/pointer-over/thumbs pressed/focus/disabled；外围 label/value 复刻 normal + disabled。
  - Provider tiles 仅 online 时渲染（offline 从 overlay 移除，**无 disabled tile**）：`action` normal/over/pressed/focus；`toggle` 与 `toggle-split` 的 active/inactive × 上述指针/焦点态；`toggle-split` 主区/右区各自 hover/pressed/focus，右区仅 `more`。
  - 主题 Light/Dark/HighContrast（HC 下颜色必须取系统主题资源）；DPI 100/125/150%，以 DIP 归一比较并记录物理像素取整。
- 复用只允许公开 WinUI 控件、公开依赖属性与运行期实例读取（只读原生非插件样本）；禁止反编译/从原生二进制或私有 PRI 提取资源、禁止写原生 Template。若原生模板不能公共复用，就采用实测复刻。
- 冻结实测 token 表（字体族/字号/字重/行高、圆角、内外 padding、最小高宽、gap、图标 glyph 字体/大小、颜色/材质资源键、各状态 overlay）；颜色优先 ThemeResource/SystemColors；常量只用于测试断言，不作为 HC 色值。
- 删除 `neutral_placeholder` 不是字符串门：S1 后生产路径若测量缺项/未知主题/token 未验收必须 fail-closed 不挂新视觉并记录 `v2_visual_unmeasured`；故障注入验证没有任何占位 palette/metrics 分支可达。Provider rows 与否也需当前测量 token（layout metrics 由真实测量/冻结表生成），否则不挂动态区。
- 100% 下目标关键框尺寸偏差 ≤1 DIP；125/150 按取整规则另列。并排原生截图 + 数值表作为 Gate，未达到不声称完成。

### 8.4 信任模型更正：批准即同用户代码（回应架构 B4/安全 B1/B7）

- 删除“自定义控件不能读 App/安装目录、不是任意代码”的技术隔离承诺。明确：**批准 Python 控件＝允许以当前用户身份执行 Agent 生成的任意脚本**；它可读当前用户文件（包括 Hub token）、联网、派生子进程。MCP 工具白名单/审批只约束守规 MCP 客户端，不是 OS 沙箱。
- 首版不声称 OS 沙箱，不实现 AppContainer；审批页用醒目文字说明权限。若要真正隔离，另立计划用受限令牌/AppContainer/ACL；不在首版偷偷承诺。
- 唯一硬边界仍成立：Hook/Hub 只消费 catalog 允许的声明式数据；staging 草稿永不自动执行；Hook 不加载 Agent XAML/代码。批准安装与运行分离、均默认不自动执行，运行前显示风险确认。

### 8.5 App v3 采用替换式部署与耐久配置（回应 App B1/B5）

- v3 是**安装位置的替换版**，不做 v1/v3 App 并存：同 `WinControlBar.exe` 产品身份、单实例名、HKCU Run 值、`%LOCALAPPDATA%\WinControlBar\config.json` 与既有日志/托盘语义；构建源码隔离在 `src/app-v3`，输出 `dist/wincontrolbar-app-v3`，部署前备份旧目录，复制时携带 `dist/wincontrolbar-hook-v2` 已验证 DLL 而非旧 native 路径。旧 App 关闭后才部署，验证回滚用备份恢复。
- `AppConfig` 增加 `JsonExtensionData` 保留旧版未知字段；`ConfigService.Load` 损坏/空/半写不再立即覆盖：保留备份 `config.json.bak`、旧有效文件或默认并显示可读错误；保存为同目录临时文件 flush + 原子替换、保留备份；保存失败回滚 UI 开关并就地报错，不在 UI 线程炸崩。
- 只有两个新的 operator 布尔字段进入 `config.json`：`v2ProviderRowsEnabled`、`v2ProviderTilesEnabled`，缺省 true。MCP secret/审批/审计/草稿元数据全部在 `%LOCALAPPDATA%\WinControlBar\v3\` 子目录，绝不进 config。Hook `LoadHookConfig` 解析失败保留上一次有效值（首读默认），坏配置不重置已关闭可见性。App 与 Hook 不得同时写 config；App 为唯一写者，Hook 只读。
- 每次 App 启动 MCP 一律默认关闭，不继承上次开启，不因 HKCU Run `--background` 自动启监听；只有本次会话 Operator 手势后启用，默认只读档。托盘关闭仅隐藏窗口时服务可留，但托盘 tooltip/menu 明确显示“MCP 运行中/N 个控件运行中”并可一键关闭；真正 Exit 先停受管进程树、停 MCP 释放端口、再原清理。

### 8.6 App↔Hub 只读凭据和 App 专用投影（回应 App B2/安全 B2）

- Hub v3 在 discovery 增发独立 `readToken`（或等价只读凭据），只允许 `GET /v2/health`、`GET /v2/catalog`、`GET /v2/app/snapshot`，不能 publish/state/retire/events；写凭据 `token` 永不交给 App/MCP。仍是本机同用户文件，不宣称能抵抗已批准任意代码读取，只降低误用/泄漏面。
- 新只读投影 `GET /v2/app/snapshot` 带 `schemaVersion`，由 Hub 白名单 DTO 构造，只含：identity/catalog 状态、hookConnected、providers 摘要（不含 instance/内部 timing）、rows/tiles 的展示字段与在线/lease/layoutRev、seq/time。透传 debug `/v2/snapshot` 的 `providers[].instance` 等不给 App/MCP。App 页面与 MCP `wcb_*` 共用同一投影和大小/截断限制。
- HookConnected 与 snapshot.connected 分开显示；离线原因只写“离线/未连接/已退役”可证状态，不猜测崩溃原因。App 状态机覆盖无发现文件、坏 JSON、旧端口/连接拒绝、超时、401、503 catalog 非法、版本不兼容；轮询 1s、失败退避到 2/5/15s，HttpClient 禁代理/重定向，后台解析，离开页面取消。
- `/v2/catalog` 按 hash 缓存读取；App 不提供任何 catalog 修改控件。

### 8.7 MCP 协议、凭据与生命周期冻结（回应安全 B3/B4）

独立规范 `docs/spec/mcp-v3.md` 必须在 M1 编码前冻结，至少包含：

- 协议：首版实现 MCP Streamable HTTP 的 JSON 响应子集；支持修订仅 `2025-06-18`，initialize 后签发内存随机 `Mcp-Session-Id`，绑 token generation/协商协议；initialize result 返回服务端支持版本，客户端不接受自行断开，不直接抛 initialize error；未收到 `notifications/initialized` 前禁止工具调用；通知 202；POST JSON-only，GET/DELETE 405；无 SSE；无 batch；错误 JSON-RPC 码与 HTTP 状态矩阵；请求/头/帧/嵌套/并发/失败鉴权限速上限。设置文件不能恢复启用/档位/runtime 授权；每次启动默认关闭只读，每次升档/选解释器必须本次 Operator 手势。
- 服务用 Kestrel/TcpListener 显式绑 `127.0.0.1`（不用需 URL ACL 的 HttpListener），只本机；Host/Origin 严格检查；拒绝提权 App 启用（记录完整性级别；服务与敏感解析不留在 high integrity）。
- Secret 使用 `ProtectedData.Protect(CurrentUser)`，密文文件仅 `{v,alg,blob}`，独立 ACL、原子替换；损坏/跨机不可解则 MCP 保持关闭并可轮换，不回落明文。token 轮换/权限降档/关闭立即撤销 session/旧 token，在途请求取消或拒收。审计只存内存环（时间/tool/结果码/耗时），禁止 token/完整路径/秘密载荷。
- App 工具面仍只读 + staging 草稿，批准/启动/卸载只能来自 App UI；不得暴露任意 HTTP/命令工具。所有返回显式 DTO 白名单，不返回原始 hub/config/异常栈。

### 8.8 Staging、Manifest、批准快照与受管运行（回应安全 B4/B5/B6/B7、App B3/B4）

- 先冻结 `docs/spec/custom-control-v3.md`：manifest v1 闭集仅 `schemaVersion,id,name,description,icon?,entrypoint,sdkApi,required*`；首版 icon 仅 glyph、无二进制写入槽；runtime 属 Operator **本次会话** 设置，revision/hash/批准状态属 App 私有记录，Agent 不能写。文件槽固定 `custom-control.json`、`provider.py`、可选 `README.md`；MCP 工具不接受路径参数，只按槽名。路径使用句柄式逐段打开、拒重解析点/junction/硬链接/ADS 冒号/尾点尾空格/保留设备名/大小写碰撞；`CREATE_NEW`/原子替换；活动草稿 `authoring/<id>/<draft-revision>/`；配额/速率/回收区按 spec。草稿文本净化控制符/bidi 仅显示；`ast.parse` 只作语法检查，在限时限内存且 Job 约束的一次性 `-I -B` 子进程，不 import/执行/写 pyc；模板合法性仍由 Hub 发布时判定。
- 状态机 `draft→validating→changes_requested|ready_for_review→approved→installed→running→stopped/failed`；新 revision 由 create 在已安装且无活动草稿时创建，旧安装保留；写只作用于当前活动草稿，任何变更使旧审作废。批准时从已打开句柄算 `approvalRecord`，由唯一 `BuildLaunchPlan` 包含完整 `argv`（含 runtime/launcher/sdk payload/revision-dir/discovery）、`cwd`、launcher/SDK/runtime/安装文件的 SHA；运行只执行该记录，启动前重算并做逐项相等断言。另存 App 私有审批库；从这次读取的快照校验复制到内容寻址安装副本。任一变化拒启标“已篡改”；处理竞态与漂移，不宣称防同用户恶意篡改。运行中拒卸载/升级/换 runtime。
- Runtime 前置：Operator 文件选择真实 `python.exe` 绝对路径，不使用 Store 占位/shim/`py.exe`；不执行草稿方式探测版本与 SHA 并绑定审批；缺失/不符禁用启动。App 随包只读 `wcb.v2` SDK 副本（版本/协议信息）；不依赖宿主 PYTHONPATH。
- 启动使用 `UseShellExecute=false`、`ArgumentList` 与空白名单环境（SystemRoot/WINDIR/TEMP/TMP 私有、PATH 仅 System32、`WCB_V2_HUB_FILE`），`-I -B -X utf8 -u`；不主动注入 MCP/Hub token；通过 App 私有 launcher 将只读 SDK 注入 sys.path 后 runpy 入口。CREATE_SUSPENDED→Job Object(`KILL_ON_JOB_CLOSE`+内存上限)→Resume；Stop 限时杀整树 ≤5s，App 崩溃 Job 回收子/孙进程。子进程以普通用户、非提权，提权 App 拒绝批准/安装/启动；批准代码可读取同用户密钥，不声称只可 import 标准库是安全边界。
- 受管 Provider 停后 Hub 要等 lease TTL（约6s）才 offline；UI 区分“进程已停止”；同 id/duplicate provider 单实例限制；stdout/stderr 双读防死锁，日志轮转，但日志是第三方不可信输出：App 只对自持 token 尽力清洗/不主动记录，不保证任意代码打印的秘密不落盘；报告用哨兵 token 核查 App 注入面与日志上传，不采集真实秘密。运行记录持久化，重开只显示上次退出码/异常结束，不自动重启。
- 自定义控件只是普通 Provider：仍无任何 catalog/Hook 权限；App 不启动 Hub（首版），运行前 Hub 不可用则禁用启动并解释。

### 8.9 修订后的门槛

- **V0 复审**：三路确认本节解决各自 blockers；`docs/spec/mcp-v3.md`、`custom-control-v3.md` 与 ADR 0003 在开始对应实现前完成并复审。V0 仅允许启动无行为变化的 `src/app-v3` 复制构建与安全/失败注入基础设施，不开始 MCP 生产监听。
- **S1/S2** 采用 §8.1–8.3 的逐项清单与故障注入证据；最终报告不得以 App 草图或旧截图代替。
- **A1** 采用 §8.5–8.6；先交无行为变化构建/旧功能回归，再交只读状态服务与页面；配置耐久测试必须先通过。
- **M1** 采用 §8.7 与 spec 的 HTTP 反例、独立 MCP 客户端实测、完整性/自启/托盘/轮换/关闭、DPAPI 损坏和哨兵 token 全出口检查。
- **M2** 采用 §8.8 与冻结 spec；仅 glyph 图标、无二进制写入槽；`custom_control_create` 为已安装 id 开新 revision，旧安装保留；approvalRecord 保存唯一 BuildLaunchPlan 的完整 argv/cwd/launcher/SDK/runtime/文件哈希，启动前做相等断言；批准/运行非默认焦点、状态清楚、哈希链/Job/环境转储/恶意草稿/强杀 App 回收/20 次启停/卸载残留全部实测；日志按不可信第三方输出定义，报告如实写“批准即同用户任意代码”。
