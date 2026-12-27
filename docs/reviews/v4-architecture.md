# PLAN-v4 架构评审

- 评审对象：[PLAN-v4.md](../PLAN-v4.md) DRAFT-1（仓库基线 `ed89fb5`）
- 关联基线：[ADR 0003](../adr/0003-l1grid-flat-row-host.md)、[API-v2.md](../API-v2.md)、[mcp-v3.md](../spec/mcp-v3.md)、[custom-control-v3.md](../spec/custom-control-v3.md)
- 方式：只读审阅计划、规格与当前源码；未执行实机测试，本文件只新增评审产物。

## 结论

**BLOCKED。**

方向本身成立：Renderer 只做编译进来的有限原语、模板只负责组合、Provider 持有领域状态、Provider 不向 ShellHost 注入代码，这些边界与当前注入架构和 v2 的职责分工相容。问题在于 DRAFT-1 还没有把**协议版本与迁移、权威状态确认、原语/模板闭集契约、App 预览的呈现来源、MCP 声明式草稿的文档边界**定到可实现、可验收的程度。按现文进入 P2/P3/P4，会分别产生无法兼容的“v2 增量”、无法判定的 ack/回弹行为、两套各画各的预览，以及事实上的自定义布局 DSL。

在下列阻断项关闭前：

- **P1 仅可先行范围收窄的部分**：导航隐藏、MCP 接入页简化、把现有页面改为控件组列表、明确标注为“App 内示意预览”的静态或纯本地预览、既有页面回归。
- **P1 中“展示真实原语外观/模板布局”的部分不得签收**：当前 App 只有 `ProgressBar`/`TextBlock` 示意，没有与 Hook 对齐的原语渲染器，见 H2。
- **P2、P3、P4 不开工**；先完成 C1、C2、H1，并分别冻结 H2、H3 的边界。

## 一、总体可实现性

### 1. 有限 C++/WinRT 原语与模板分层

**可实现，但前提是把它做成编译期闭集，不是可配置布局引擎。**

- 当前 Hook 已在 ShellHost 内用 C++/WinRT 创建并操作 `Button`、`Grid`、`FontIcon`、`TextBlock`、`Slider` 与 Canvas 子项；L1Grid 宿主、tile overlay、事件 outbox 已有可运行路径。把 `hook_tap.cpp` 中内联视觉代码拆成每个原语一个实现单元、由内置模板组合，技术路线与现状一致，不引入新宿主或动态 XAML 载入。
- 当前限制也明确：`styleHitButton` 是手写透明按钮样式，`MakeV2TileVisual` 是 Light 硬编码色板和 Dark 保守回退，并非已经证明“复用原生模板”。P3 仍必须通过逐原语、逐状态、逐主题/DPI 的实测矩阵；计划 §7 已把这一点留作 S1，方向正确。
- 模板层应限定为**随 Hook 编译发布的内置模板**。目录只能选择、收窄参数，不得通过 JSON 新增行为、布局表达式、样式或事件绑定。若“灵活模板”需要在运行期按目录改槽位结构/布局，它已经不是编译模板，应移到 H3 所说的后续声明式 spec，不能混进 P2。
- 原生 `ToggleButton`/按钮的选中与按压视觉可能由控件自身在点击时改变。原语源码必须把“视觉反馈”和“权威 checked 值”分开，不能双向绑定成点击即永久选中；这需要 P3 的真实交互测试证明。

### 2. 原语交互态 / 展示模型态 / Provider 权威态

三层划分正确，且当前 v2 已经证明必须如此：Provider 持有值，Renderer 只发送意图，快照回写展示模型。计划 §3.3 的 WiFi 例子在归属上没有问题。

但“边界成立”不等于“协议足以实现”。原语要显示等待、确认、回滚和防止陈旧 patch，必须有可判定的确认规则；现文只有一句“以 Provider patch 的权威值为准”，没有定义怎样知道一份 patch 对应哪次操作、超时怎么办、连续操作谁覆盖谁。详见 C2。

### 3. 向后兼容与迁移

计划保留了现有 Hub/Provider/Hook 的运行价值，这个目标正确。但当前 v2 是**整帧、闭集、精确版本匹配**的协议：新增字段和事件就会让旧解析器整份拒绝，单靠“在 wcb.v2/catalog 下增量”无法同时兼容旧 Hook 和新模型。必须选一个明确的版本/迁移方案。详见 C1。

## 二、阻断问题（按严重性）

### C1（严重）· “在 wcb.v2/catalog 下增量兼容”不可实现：缺少版本与迁移契约

**位置：** PLAN §2 D4（L83–92）、§9 P2（L272–277）、§12（L320）。

**现状证据：**

- `src/deckhub2/bridge.py:178-193` 与 `src/renderer-v2/deck_bridge_v2.cpp:594-611` 的 hello 同时精确匹配 `proto=2`、`contract=2`、`schemaVersion=2`、`catalogVersion`、`catalogHash`。任一 catalog 字节变化都会换 hash，仍使用旧 `bridge.json` 的 Hook 会得到 `catalog_mismatch`，不会进入渲染。
- `src/deckhub2/constants.py:53-98` 把 kernel 闭集固定为 `icon/slider/text.detail/button.icon`，事件闭集是 `change/commit/click/more`。`src/renderer-v2/deck_outbox_v2.cpp:5-9` 和 `src/deckhub2/state.py:449-489` 对类型做闭集判定。
- `src/renderer-v2/deck_catalog_v2.cpp:584-601` 与 `src/renderer-v2/deck_snapshot_v2.cpp:690-697` 只接受 schemaVersion 2；快照还用 `Closed(...)` 拒绝未知字段。新增 `checked/busy/status`、`toggle` 事件或新 kernel 不是旧 Hook 可忽略的扩展。
- App 也只读 schemaVersion 1 的投影、并严格要求目录 schemaVersion 2：`src/app-v3/Services/V2HubClient.cs:159,205-208`。旧投影 DTO 也不会正确解释新原语模型。

**影响：** 计划说“更新 wcb.v2/catalog 仅在向后兼容层下增量”，但当前解析器没有协商、可选字段扩展或双版本并存机制。按字面实现只能二选一：要么改坏旧 Hook/旧 App，要么新字段永远进不了传输。P2 验收标准“Provider 仍可发布既有样例”也没有说明是旧 Hook、旧 Hub、旧 SDK 还是新 Hook + 旧样例。

**修改建议：**

1. P2 前写一份协议 ADR，先选路线：**推荐把现有 v2/proto2/catalog schema 2 整体冻结为 legacy，新原语模型使用新 wire/catalog schema 版本（独立端点或明确的新版本号）**；如果坚持双栈同 Hub，则定义每连接的 hello 协商/独立版本端点，不得靠旧解析器忽略未知字段。
2. 列完整兼容矩阵：新 Hub × 旧/新 Provider、新 Hook × 旧/新目录、新 App × 旧 Hub/旧投影、降级回旧版本时会发生什么。明确承诺到哪一格；“旧 Provider 可继续发布旧模板”与“旧 Hook 可显示新目录”是两件事，不能合并表述。
3. 明确旧模板/旧 tile 在新版本中的映射与适配层：`icon.lead/slider.main/text.detail/button.icon` 与 `action/toggle/toggle-split` 应映射到新原语/模板，不应要求现有 Provider 重写才能继续运行；映射由 Hub 归一化还是在 Hook 兼容层完成也要写清。
4. 为 App 的 `app/snapshot` 投影单独定版本策略。它必须继续用白名单 DTO、截断和脱敏，不能为了解决预览字段而改成透传调试快照。
5. 降级与回退必须可操作：旧版本和新版本不得共享同一目录 hash 假作兼容；部署时 Hook、目录、Hub、App 的版本配套关系写入发布清单。

### C2（严重）· 原语无法按现文确认“权威态”：缺少操作关联、串行化与过期策略

**位置：** PLAN §2 D3（L68–81）、§3.1（L98–104）、§3.2（L108–122）、§3.3（L124–126）、§10（L297–305）。

**现状证据：**

- Provider 事件帧只带 `provider/row/tile/slot/type/value/layoutRev/leaseEpoch`（`src/deckhub2/state.py:449-577`），没有 request/operation id 或事件代次。Hook 快照中的行/项只带 `layoutRev/leaseEpoch`，不带每次 state patch 后的 `stateRev`（`src/deckhub2/state.py:82-117`）。Provider 的 `stateRev` 只用于 Provider 写请求的冲突检查和响应（`state.py:384-446`），Hook 看不到“这份展示值确认了我刚才的哪次点击”。
- 当前 Slider 等待逻辑是 500ms 窗口内“权威值碰巧等于 commit 值就接受，否则继续等值”的启发式（`src/renderer-v2/Hook/hook_tap.cpp:1856-1900`）。它没有确认语义，不能直接推广到 Toggle、Split、多个并发操作或人工设备延迟超过 500ms 的 Provider。
- 当前 outbox 的 slider lane 对 `change` 与 `commit` 共用最新值覆盖（`src/renderer-v2/deck_outbox_v2.cpp:37-55`）；Hub 同样以 `(row, slot)` 单槽覆盖（`state.py:542-554`）。`API-v2.md:85` 明确“每个 slider slot latest-wins”。因此一个尚未取走的 `commit` 可以被后续 `change` 覆盖，不能把“送达 commit”当作可靠终态意图。
- 计划让 `StateButton` 点击只发目标值、不自行置选中（正确），但同时规定 `busy`、错误与等待由 Provider 状态驱动。现文没有说明在等待期间第二次点击能否发出、Split 主区和 more 并发如何互不干扰、禁用/离线/重连/布局变化时本地预览如何撤销。

**影响：** 实现者只能各自选择乐观置位、超时回滚或无限等待，产生“回弹”“点击丢失”“旧 patch 覆盖新操作”或“设备已完成但 UI 显示失败”。验收矩阵中的“重复提交、陈旧 patch、busy、幂等”没有可判定预期。

**修改建议：** 在 P2 的 schema/协议里先定一份逐原语状态机与权威规则，至少包含：

1. **操作身份与确认。** 每个会改变状态的动作带单调 `opId` 或 intent revision；Provider 的权威 patch/模型能回显对应的 ack/generation，或定义不依赖回显的明确规则。没有 ack 能力时，不得声称“已确认”；UI 只能显示“等待 Provider/未确认”。Hub 不得替 Provider 伪造确认。
2. **每字段所有权。** `checked/active/value/enabled/busy/visible/status` 分别由谁在何时写；Renderer 的本地值只能是 `preview`，不能写入模型态持久字段。`errorCode` 是诊断，不能直接拼成任意 UI/日志文本。
3. **串行/合并规则。** Toggle 连续点击是排队、末次覆盖、等待中禁用还是允许抢占，只能选一种并写明；Split 主区与次区独立，不互相锁死。Slider 只允许**同一次手势**的 `change` 被其 `commit` 覆盖，已完成手势的 `commit` 不得被后续手势的预览 `change` 无声替换；新拖动应先取消/明确超越旧等待。
4. **确认与超时。** 在哪个快照代次/ack 后确认、确认前显示什么、等待上限后回到哪份权威值、是否再次提交（默认不自动重试）、Provider 回写不同值是否视为合法覆盖还是冲突，必须有确定答案。
5. **失效边界。** `enabled=false`、`busy`、离线、目录/布局变化、lease epoch 变化、断线重连、UI 卸载时取消在途动作和本地预览；新代次旧输入不得生效。
6. **事件保证等级。** 继续如实声明 at-most-once/best-effort，二次确认与不可逆设备操作仍由 Provider 负责；不要用 UI 确认替代设备事务。

## 三、高优先级阻断

### H1（高）· 七原语与模板没有冻结到可编码的闭集契约

**位置：** PLAN §3.1–3.2（L98–122）、§4.1–4.2（L130–140）、§9 P2（L272–277）。

**问题：**

- 计划用 `Button / StateButton / SplitStateButton / Icon / Text / Slider / SliderTrailingButton` 七个展示名，但现有目录/协议使用 preset id 与编译 kernel（如 `button.icon`、`icon.lead`）两套命名；没有规定新版本的 primitive id、kernel 名、是否为 preset、模板按 kernel 还是 id 约束。`StateButton` 的“可选三态留作未来”又提前放进了契约，边界不清。
- 逐原语哪些通用字段适用、事件类型与载荷（boolean 目标值怎样编码、是否带 opId/requestId）、`busy` 是否阻挡输入、错误是否改变可用性、`status` 的有限枚举、单位/数值精度、长度/计数上限都未定。
- “灵活模板”没有结构/上限定义。哪些槽位可空、重复次数、同类型最大数量、节点/深度/文本长度预算、未知原语降级、兼容不同目录版本时的编译能力如何校验均缺失。当前 v2 用 Python 与 C++ 两套硬编码白名单（`src/deckhub2/constants.py`、`src/renderer-v2/deck_catalog_v2.cpp:1030-1036`）做同一校验，新版本若没有统一规范与共享测试向量，极易分叉。

**修改建议：** P2 先交付机器可读/表格化的闭集规范：规范 id 表、逐字段/逐状态的适用矩阵、事件载荷、模板槽位与编译能力表、所有数值/字符串/节点上限；明确目录只能收窄已编译能力。保留“新增业务控件 = 改模板/原语源码 + 评审”，不要把这些决定留给 C++ 实现者临场选择。把三态、Switch 等未定形态列到 P5 后再议，不进入首批契约。

### H2（高）· “真实原语预览”没有归属：P1 承诺超过现有 App 能力，也可能造成双渲染器漂移

**位置：** PLAN §5.3（L168–175）、§7（L225–233）、§9 P1/P4（L262–290）、§11.4（L312）。

**现状证据：** `src/app-v3/Views/SliderAreaPage.xaml.cs:235-279` 的“预览”用 `ProgressBar`、普通 `TextBlock` 和硬编码 150 DIP 宽度示意，既不是原语外观，也没有模板布局或真实交互态。计划 P1 同时要求“保留当前可得快照做预览”和“展示真实原语外观、模板布局、可演示本地交互态”，但未规定由谁实现 App 预览：是在 WinUI 3 App 内另写一套 C# 原语/模板渲染器，还是只显示 Hook 截图；也没有与 P3 C++/WinRT 版本的对照方式和容差。

**影响：** 如果 P1 直接宣称“真实原语”，当前实现只能造假通过；如果立即在 App 造第二套渲染器，又没有 parity 契约，之后 C++ Hook 与 C# App 会各自修改样式/事件/布局。P4 草稿预览若复用该路径，会把漂移带入审阅结果。

**修改建议：**

1. 把 P1 拆为 **P1a（可立即做）** 和 **P1b（待原语就绪）**：P1a 只做导航/文案/列表/空态和清晰标注的“App 内示意预览”，明说“不驱动真实 Control Center，不代表原生最终视觉”；不出现可被误认为真实控件的交互结果。
2. 若需要真实预览，明确采用**同一模型、两套编译渲染器**的契约：App 从同一目录版本和同一模型 DTO 渲染，逐原语/状态/主题/DPI 与 Hook 做截图、尺寸与语义事件黄金向量对照，未通过的对齐项只能标“示意”；不要让 App 调 Hook 或读取 Shell 原生树来预览。
3. P1b/P4 的预览必须把事件汇点禁用或仅落到本地丢弃 sink：不访问 Provider、不写 Hub、不改变真实设备/状态，并明确显示尚未安装/未驱动。P3 实机截图与 App 截图分开归档，不得互相签收。

### H3（高）· P4 的“声明式草稿”范围未冻结，已越出 §4.2 的“仅内置编译模板”

**位置：** PLAN §4.2（L136–140）、§6.3–6.6（L220–223）、§9 P4（L286–290）、§10（L303）。

**问题：**

- §4.2 说 Agent 自定义组合“后续如确需”才考虑受限声明式布局；但 §6.3 与 P4 直接要求 Agent 生成声明式控件组草稿，含槽位、有限属性和“事件绑定意图”，并由 App 预览。现文没有区分：是**只能实例化内置编译模板并填槽位值**，还是可以自己声明槽位/布局/绑定。按后者理解，P4 就提前引入了 DSL，和“阶段一仅编译注册内置模板”冲突。
- “事件绑定意图”如果没有闭合语义，很容易长出 action id、URL、命令、脚本或设备接口；这违反 §2 D2“数据只传状态，不传行为”。
- 现有草稿存储与工具是 Python 源码专用：`CustomControlStore.cs` 固定 `provider.py` 模板与 `custom_control_*` 工具；`McpProtocol.cs:112-129` 在 Draft 档列出这些工具，`McpProtocol.cs:285-306` 的 `inputSchema` 目前只是空对象。把声明式草稿塞进同一 store/工具名会与冻结的 Python 路线、旧审批数据、`ast.parse` 校验混在一起。

**修改建议：**

1. 冻结 P4 为**内置编译模板的实例化草稿**：草稿 = `schemaVersion + 控件组 id/显示名 + 已批准 templateId + 槽位到原语实例的映射 + 受白名单约束的 props/初始展示态`。不得声明布局、样式、脚本、XAML、节点树或新原语；事件出口由模板与实例 id 固定推导，草稿里不出现 URL/命令/脚本/任意 action/设备绑定。若确实需要“事件绑定”，只能是经闭集验证的展示/语义标签，P4 可干脆不做。
2. 使用**新的工具族与独立草稿存储/校验器**（建议 `control_group_draft_*` 之类新名），不复用 `custom_control_*` 名称和 `CustomControlStore`；旧 Python 草稿代码和工具面保持冻结并从默认列表隐藏。
3. 先写草稿 JSON Schema、限制（id/名称/文本长度、槽位数量、props 闭集、模板存在性与必填槽、重复 id）和确定性错误码；校验只做 schema/catalog/预算检查，不加载模板代码、不执行 Python、不联网、不写 pyc。
4. 明确 P4 不提供 approve/install/enable/启动/绑定后端/改 catalog/设备操作工具；“提交待审”仅记录草稿状态供 Operator 预览，真正管理流程留到 P5 以后。
5. 如果仍想要 Agent 自定义模板：P4 不做，另立 ADR + 解析器/节点与深度/布局与样式闭集/预览安全评审，且以 P3 证明内置模板不够用为前提。

## 四、非阻断建议

1. **术语统一。** 原语叫 `StateButton`，模板表里又写“Switch/StateButton”；请二选一或明确 Switch 只是 StateButton 的模板视觉角色，避免无意中变成第八种原语。`busy` 与“等待权威确认 pending”也要区分：前者是 Provider 发布的状态，后者是 Renderer 本地在途状态，不得混写为同一个模型字段。
2. **错误/状态语义限制。** Provider 的 `errorCode` 只作诊断，不能直接被 Renderer 渲染为任意英文/多行文本；有限 `status` 枚举映射本地化文案，`statusText` 也应有长度/字符集上限。自动化可访问名由模板与 Provider 文本组成，避免协议内部 id 进入用户可读标签。
3. **目录/模板构建身份。** 继续使用原始字节 SHA-256 和进程只读单次加载，不热重载。发布物应把 Hub、Hook、catalog、App 原语渲染器版本写成一个可核对的 manifest；同一 catalog 版本不能对应两种目录字节。P3 实机验收必须记录最终 DLL 的 SHA，App 截图不能替代 Hook 原生树/截图证据。
4. **错误/降级路径。** 未知模板、未知原语、目录坏/缺、Provider 发布参数非法都应整份拒绝并零挂载，不能部分渲染；已有诊断码应保留并做限频。模板溢出/过深/重复 id 的测试应进入 P2 共享向量，而不是只由单个渲染器测。
5. **`wcb.v2` 旧能力诚实标注。** P2 过渡期文档不要继续把当前仅四 kernel、四事件、schema 2 的现状与计划中的七原语混写；新增能力未跨过对应 Gate 前标“计划”，避免 Agent/开发者按文档调用不存在的字段。
6. **旧 `custom_control_*` 的迁移卫生。** 对象字节和旧审批记录可以保留，但新的默认 MCP 页面/工具列表不要加载 `CustomControlStore` 或构造旧草稿服务；先隐藏再在 P5 决定归档/删除。新草稿即使复用磁盘根目录，也应是不同子目录/不同 schema，不能把旧 Python 草稿误当声明式草稿显示。

## 五、冻结与延期清单

| 项目 | 本轮决定 |
|---|---|
| v2/proto2/catalog schema 2、现有 SDK/旧样例 | **冻结为 legacy 基线**；不原地加 kernel/事件/字段；作为新版本兼容回归对象 |
| 七类原语的分类与“不再按业务新增原语” | **冻结为方向**；具体 id/字段/事件由 P2 闭集契约冻结，未定形态不进首批 |
| 编译进 Hook 的内置模板、可信代码评审 | **冻结为 P1–P4 唯一模板形态**；不运行期编译，不加载 Agent 模板程序集 |
| M2 Python 探测/launcher/审批/ManagedRuntime/服务 | **冻结为实验代码**，不接主流程、不构造默认入口；去留留 P5 |
| `custom_control_*` Python 文件工具、`CustomControlsPage` 已批准页 | **退出默认 UI/工具面**，保留源码与历史测试供追溯，不继续开发 |
| App overview、系统卡片、自定义按钮 | **冻结外观/行为**，作为 P1 回归基准 |
| MCP 回环/DPAPI/Bearer session/默认关闭/每次重置/默认只读/提权拒绝 | **冻结安全基线**，只改展示与权限档对应工具集 |
| Agent 自定义模板/布局 DSL、任意样式/主题 token 覆盖 | **延期**；另立 ADR，不在 P4 偷渡 |
| App 预览驱动真实设备/真实 Hub 操作 | **延期**；预览永远只读/本地丢弃，真实控制只走 Hook/Provider |
| 草稿安装/批准/运行、后端绑定、统一控件管理器、后台宿主/登录服务/SYSTEM 服务 | **延期到 P5 以后另案**；本阶段不纳入验收 |
| Python M2 代码删除/归档 | **延期到 P5 决策**，现在不删除数据契约 |

## 六、P1–P4 可执行验收 Gate

### Gate P1 — 用户界面纠偏（可先做 P1a；P1b 受 H2 约束）

**进入：** 不改协议/catalog；明确区分示意预览与真实原语预览。

**必须通过：**

1. 主导航不出现“已批准的控件”，主流程、托盘菜单、快捷入口均不能路由到 `CustomControlsPage`；App 正常启动不会构造 M2 运行时/安装器/运行记录服务；源码与历史测试保留。
2. 控件组页面向用户：有数据、空态、加载失败、离线灰、截断提示均有本地化文案；正常可见文本扫描不出现 `Hub/Catalog/HookConnected/seq/TTL/layoutRev/leaseEpoch/catalogHash/JSON-RPC/argv/SHA` 等实现词；诊断信息只进高级页。
3. MCP 页首屏只有开关/只读/凭证/配置四类可操作项；首次启动关闭、重启复位关闭+只读；非提权才可开启；不存在关闭鉴权继续监听的路径；显示/复制完整 token 是显式动作，默认掩码；复制内容不进日志；降档/轮换后旧会话失败；审计折叠或移入高级页。
4. 预览只发静态或本地丢弃事件：断网/无 Provider 也能显示；不向 Hub POST 事件、不写设备；卡片或区域有常驻“App 内示意预览，不驱动真实设备”，没有真实原语 parity 时不使用“原生外观/真实控件”措辞。
5. overview、系统卡片、自定义按钮的原有截图回归与交互测试通过；旧 v2 样例快照仍能加载并形成控件组卡片。
6. 证据：中/英、浅/深、至少基础高对比截图；空态/错误/关/开/只读/草稿档开关截图；有数据/离线/截断截图；若做 125/150% 一并列出版本与缩放。

**不得签收：** 用当前 `ProgressBar` 示意截图标“真实原语 S1 通过”，或 P1 代码改动仍在正常路径构造已冻结 M2 服务。

### Gate P2 — 目录/协议闭集与权威状态契约

**进入：** C1、C2、H1 的计划文本和 ADR 已评审关闭；选定兼容路线与版本号。

**必须通过：**

1. **版本/迁移矩阵可执行。** 新 wire/catalog/schema 版本有唯一版本号与解析器；新 Hub/Hook/App 对旧版本失配返回明确错误且不半挂载；按 ADR 承诺的兼容格逐项实测（旧 Provider 旧模板发布、旧 Hook 对上旧目录、降级/回滚）。未承诺的格明确拒绝，不能静默错读。
2. **共享契约向量。** Python Hub、C++ Hook、App 校验器对同一批 fixture 结果一致：合法/非法目录、重复 id、未知原语/模板、错槽位、错类型、缺必填、超长文本、超数量/深度、边界 min/max/step、非量化值、越界值、未知字段、重复 key，全部整请求拒绝且零状态变化。
3. **事件/权威状态向量。** 逐原语覆盖：连点/双击、按下未移动、拖动取消、键盘步进、滚轮、最终提交、旧 patch、同 revision 重放、冲突 revision、stale layout/lease、离线、重连、busy、disabled、布局变更。断言：不永久乐观置 checked；同手势 commit 不被 change 覆盖；过期事件/快照不覆盖新模型；等待状态最终可判定；无 ack 不显示已确认；离线/禁用零事件。
4. **能力表唯一。** 编译期 kernel/模板/事件能力表与文档、JSON Schema、测试向量同源；目录只能收窄已编译能力；目录内不出现样式/行为/脚本/可执行表达式字段。
5. **投影兼容。** App/MCP 的只读投影按新版本白名单输出，不含 token、instance、心跳、内部计数；截断逻辑不改变 Hub 状态；App 旧投影版本遇到未知版本不崩溃。
6. **回归。** 旧 `tests/test_v2_hub.py`、`test_v2_sdk.py`、`test_v2_bridge_integration.py`、native v2 测试继续通过；新增 authority 与 schema 向量全部有日志/断言；每类允许/拒绝样例均记录精确错误码。

### Gate P3 — 原生原语、编译模板、S1/S2

**进入：** Gate P2 通过；H2 已选择 P1b 预览路径；ADR 0003 的 L1Grid 约束不变。

**必须通过：**

1. **实现形态。** 七个原语各自有独立 C++/WinRT 实现单元与编译期类型；模板由编译代码映射，Provider/目录无法注入新模板代码、脚本、XAML、样式表或程序集。所有 UI/XAML 访问只在 UI 线程；I/O/Provider 数据仅做纯数据解析。
2. **模板回归。** 现有 Provider 行/tile 样例改由模板组合重建，没有按 provider 名或业务类型分支；`inline-slider/flex-left` 旧发布与新模板都走同一原语实现；未知模板/原语 fail-closed 为零行/零 tile 并留错误码。
3. **交互与可访问性。** 每个原语真实输入验证：鼠标左/右、触摸/笔捕获丢失、键盘 Enter/Space/方向/Home/End、焦点环、重复按键、双击；`SplitStateButton` 主区与 more 命中互斥；disabled/offline/busy 不产生事件。UIAutomation 名称、角色、值模式可读；程序化写控件不触发用户事件。
4. **原生视觉矩阵。** 七原语 × 可达状态（Normal/PointerOver/Pressed/Focused/Disabled，适用者加 Checked/Indeterminate/Dragging/Pending/Error/Offline/Busy）× Light/Dark/HighContrast × 100%/125%/150% 的截图、原生对照和几何/颜色来源表；颜色引用主题资源而非硬编码回退；测量缺失/过期/未知主题时拒绝挂载并留 `v2_visual_unmeasured` 类诊断，不得改名绕过。当前 S1 探针只作测量基础，不等于 Gate 通过。
5. **L1Grid/S2 生命周期。** 按 ADR 0003 实测挂载前/中/后结构快照：RowDefinitions 身份、直接子项顺序、原 row/span；故障注入第 k 行失败、原生增删行定义/改 row/span、弱引用失效；100 次开关；卸载、退出接管、冲突回滚、ShellHost 重启；退出接管后逐项还原。两显示开关只移除本插件节点，原生 `SlidersGroup` 子项从未被改写。
6. **证据。** 记录可对应提交与最终 DLL SHA 的测试日志、原始 clone 截图；App 截图不计入原生视觉或 S2 证据。

### Gate P4 — MCP 声明式草稿与只读预览

**进入：** Gate P2 通过；H3 范围冻结；如需真实草稿预览，Gate P3 的共享模型/渲染器已通过 parity；否则只做标注清楚的示意预览。

**必须通过：**

1. **工具面隔离。** Read 档仅 `wcb_status`、`wcb_catalog_describe`、`wcb_snapshot_read`；Draft 档新增新命名草稿工具并显式列出、真实 `inputSchema` 为闭集，不再列出/可调用 `custom_control_*`。只读档调用任何写工具由引擎层拒绝（不仅靠隐藏列表）；旧 Python 服务未构造、旧安装/审批/运行入口不可达。
2. **草稿模型闭集。** 只允许内置 `templateId` 与已声明槽位的值/有限 props；拒绝未知字段、未知模板/原语、额外槽位、重复/非法 id、超长/超量、附加脚本/布局/样式/路径/URL/命令/事件目标。草稿没有可执行字段，也不存在新模板定义。
3. **校验与存储。** 校验为纯函数式 schema/catalog 检查，不执行 Python、不加载外部模板、不联网、不写 `.pyc`；CAS 更新冲突明确拒绝；原子临时文件+替换；独立于 Python 草稿的根目录/schema 与配额；ID 路径穿越、保留设备名、ADS/链接/尾点/大小写碰撞均拒绝。
4. **无执行权。** 无 approve/install/enable/start/stop/backend-bind/device 工具；草稿状态最多到待预览/待审记录，不启动任何进程、不改 catalog/配置/Hub/安装目录、不写事件到 Hub。
5. **预览边界。** 草稿可在 App 内进入明确标注的预览；预览关闭事件汇点，点击只改变对话框内示意状态或直接忽略；不显示“已安装/已生效/已驱动设备”。非法/超限草稿显示只读错误卡而不崩溃，不退回显示部分模型。
6. **MCP 安全回归。** 默认关闭、每次启动复位关闭+只读；开启/升档仅当前会话显式动作；升档/降档/轮换/关闭清除会话并撤销旧 token；仅回环、Host/Origin/Content-Type/限额/并发仍拒绝；错误与审计不含 token、完整草稿/路径；工具调用不能读取任意文件或触发网络。
7. **端到端证据。** 一次真实 MCP 客户端流程：启用 → 读工具列表 → 升 Draft → 创建草稿 → 更新（含 CAS 冲突）→ 校验失败/成功 → 提交预览/待审 → App 看到明确标注预览 → 确认无 Provider/设备/安装调用 → 关闭或重启后权限复位。并列出旧 `custom_control_*` 不可见/不可调用的日志。

---

**最终签收条件：** 关闭 C1/C2/H1 并更新 PLAN-v4 后再复审；H2/P1a 可作为窄范围先行，但不得用其宣称七原语真实预览；P2、P3、P4 分别以上述 Gate 的实测证据签收，前序 Gate 未过不得用后续截图或说明替代。

---

## DRAFT-2 复审

- 复审对象：`docs/PLAN-v4.md` DRAFT-2（新增 §13）、`docs/adr/0004-v4-control-model-versioning-and-authority.md`、`docs/reviews/v4-resolution.md`、`docs/spec/mcp-v3.md` 的退役声明。
- 方式：只读复核上述变更及与原评审的逐项对应；未运行实现/实机测试。
- **结论：APPROVED WITH GATES。** 先前的计划层阻断 C1/C2/H1/H2/H3 已按下列方式关闭；本结论只批准 DRAFT-2/ADR 0004 作为后续实施的契约基础，不表示任何 P1–P4 实现、视觉或安全验收已经通过。`docs/adr/0004` 可作为 P2 首个 schema/协议 ADR 的已批准基线，工作名与最终 wire/URL/字段仍须在 P2 冻结。

### 原阻断项关闭核对

| 原项 | 计划层状态 | 关闭依据与保留的 Gate |
|---|---|---|
| C1 版本/迁移 | **CLOSED（计划层）** | §13.1、ADR 0004 §1：v2/proto2/schema2 冻结为 legacy；v4 独立版本/命名空间与双栈 Hub 适配；给出兼容矩阵、App 投影另版、发布 SHA 和回滚约束。P2 必须把“工作名”落成真实 schema/端点与逐格实测，不能只留文字。 |
| C2 权威态确认 | **CLOSED（计划层）** | §13.2、ADR 0004 §2：逐项 `stateRev`、Renderer `opId/gestureId`、Provider `ackOpId`、匹配 item+opId+最新 revision 才清 pending、10s 超时不重试、`busy` 与 `pending` 分离、Slider 手势/commit 分道及全部失效边界。P2 仍须给出 wire 编码与并发/乱序向量（见下）。 |
| H1 原语/模板闭集 | **CLOSED（计划层）** | §13.3 固定七个 `v4.*` primitiveId、首批 props/事件、五个内置模板、数值/文本/嵌套/双端拒绝上限，并排除三态。P2 需将表格变成唯一 schema+共享 fixture。 |
| H2 预览归属 | **CLOSED（计划层）** | §13.4 将 P1 拆为 P1a 不可交互示意预览（`IsHitTestVisible=false`、持续标注、不宣称原生），真实预览推迟到 P3 后并以共享模型/C++ parity 为条件；此前评审 Gate P1/P3 的边界继续有效。 |
| H3 P4 草稿范围 | **CLOSED（计划层）** | §13.4 将 P4 限定为内置模板实例化并填槽位，不允许模板/布局/样式/事件目标；新 `control_group_draft_*` 与新目录/schema，不复用 Python `CustomControlStore`/`custom_control_*`。`mcp-v3.md` 已明确把旧六工具标为退役。 |

### 进入 P2 前的文字/契约补正（不阻断 DRAFT-2 通过，必须落入 P2 冻结）

1. **`PLAN-v4.md:355` 的 revision 不等式写反了。** 现文“Renderer 只显示不大于已接受最高 revision 的状态，旧 patch 丢弃”与 ADR 0004 §2.1 及上下文相反。必须改为：“Renderer/Hub 只接受 revision **大于**该项已接受值的更新；相等按幂等处理、内容不同按冲突拒绝；小于当前值的旧 patch 丢弃。” P2 向量同时覆盖 `rev<`、`rev==`（同/不同 payload）、`rev>`、初始 rev 与重连后基准。
2. **`PLAN-v4.md:361` 的 `status`/错误码未进入 §13.3 的闭集表。** 现表头写“首批 props（闭集，除 `id/kind/stateRev` 外）”，但所有行的 props 都没有 §13.2(7) 所说的 `status` 或 `errorCode`。P2 必须在 v4 schema 中把它们显式放入公共 envelope（或在表中逐原语列出）并给出有限 `status` 枚举、诊断码格式与显示边界，不能让实现者自行添字段。
3. **`PLAN-v4.md:381–382` 的数量/控制符口径需消歧。** “沿用 v2 上界或更小”与随后写出的 `provider≤64`、`items/group≤32`、`slots/template≤8` 显然大于 v2 当前上限（32 providers、16 rows/provider、4 items/row）。改为明确“v4 使用下列独立上限，不与 v2 数值继承”，并由 P2 共享向量同时锁定 v2 legacy 与 v4；控制符一句“拒绝 C0/C1（不含 tab/LF/CR…）统一禁止换行”也要改成无矛盾表述（建议明确 tab/LF/CR 是否视为拒绝，首期纯单行则统一拒绝）。
4. **ADR 0004 的 `ackOpId` 传送面在 P2 必须具体化。** 选择一个明确 wire 位置（item 状态 envelope 中的 ack 字段或独立 ack 帧/投影），定义 ack 的消费、保留/清除、重复 ack、乱序 ack、Provider 只改值不回 ack、多 item 同 patch、同 rev 重放与 Hub 适配 legacy Provider 时的行为；Hub 只转发不伪造的约束须有正反测试。
5. **P1a 的 Gate 继续按 DRAFT-2 收紧：** 只读三工具与新真实 `inputSchema`；M2 服务/Store/launcher 不构造、不进发布包；旧 `custom_control_*` 不在任何当前工具表且调用被拒；MCP 裁剪/限速/URL/ACL/提交点复验及凭据 canary 由 P1 证据签收。**P2–P4 仍逐项执行前文 Gate P2/P3/P4 的全部条目**，特别是共享契约向量、权威状态时序矩阵、七原语实机 S1/S2、以及 P4 无执行/无副作用金丝雀；本复审不改变任何 Gate 的通过标准。

---

## G0 PLAN 层签收

已复核 `PLAN-v4.md` §13.2/§13.3 与 ADR 0004 的最新修订：四项 P2 入口补正均已落实——revision 仅接受更大值（相等幂等丢弃）、`ackOpId` 随 Provider 权威 patch 的递增 `stateRev` 写入 item envelope 并由 Hub 原子保存转发、`status/statusText/errorCode` 已放入公共模型元数据且 `icon/text` 不接受交互/ack 字段、上限明确采用不超过 v2 对应预算的 v4 独立上界并澄清文本换行规则。

**G0 架构结论：APPROVED WITH GATES（PLAN 层可签收）。** 无剩余计划层阻断；DRAFT-2 与 ADR 0004 可作为 P2 编码前基线。此处仅签收计划文档，不签收任何 P1–P4 实现或实机/安全证据；P2 仍须按前文 Gate 冻结最终 wire 名称/版本、`ackOpId` 同 revision 幂等/冲突语义、共享 schema 与权威状态向量，P1a/P2/P3/P4 的执行门槛不变。
