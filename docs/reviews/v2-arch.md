# v2 架构评审：数据目录、多原语行与顶部磁贴（PLAN-v2 DRAFT-1）

- 评审对象：`docs/PLAN-v2.md`（工作树 HEAD `5c0fabc`；计划内容与 DRAFT-1 一致）。
- 对照基线：`src/deckhub`、`src/sdk/wcb`、`src/WinControlBar/src/WinControlBar.Hook`，以及 `docs/API.md`、`docs/ARCHITECTURE.md`。
- 范围：只评审 v2 新增的设计边界，不重开 v1 已签收的 TCP/mailbox、租约、单 Host、strict JSON/milli、状态机并发项。下列代码行仅作为 v2 契约必须兼容的现状证据。
- 本轮只新增本文件，未改代码、计划或测试；没有把计划的“将实现/待实测”当作已取得的结果。

## 0. 结论

**REJECT — 当前文字不足以冻结进入实现。** 扁平原语行、目录与 Provider 分离、顶部不复用可编辑底部模板这些方向成立；但四个核心契约还没有闭合：

| 编号 | 级别 | 问题 |
|---|---|---|
| V2-B01 | BLOCKER | “Provider 可用顶部磁贴”只有验收描述，没有发布/状态/事件/槽位/所有权契约；现有顶部磁贴其实是 Hook 本地的运维者命令配置，不能与 Provider 数据混用。 |
| V2-B02 | BLOCKER | 没有把“kernel 固有能力”与“目录可调策略”分开。示例把 events/styleProfile/layout 都当数据，按当前规则目录可以写出与 kernel 不一致或破坏平铺/样式锁定的目录。 |
| V2-B03 | BLOCKER | 目录身份只有单向 hello 字段；hash 定义、路径、成功确认、结构化拒绝、Hook 端清除旧行均未定义，现有桥也没有 ack。 |
| V2-B04 | BLOCKER | 多 slot 的事件通道仍留给评审决定。照 v1 按 widget 覆盖，任何按钮/滑条都能互相吞事件；照现有全局 outbox，连续点击也会被无关 change 挤掉。 |
| V2-M01 | MAJOR | “Hook 重建 UI 时读目录”与“无运行期热重载”冲突：必须冻结为每进程/每会话的不可变目录快照，并写清重启、失配、失败回滚。 |
| V2-M02 | MAJOR | HTTP `/v1` 与桥 `proto:1` 的兼容矩阵推到 M3 再决定；旧 Hook 只认 slider widgets，旧 Hub 无错误帧。必须在 M2/M3 编码前定案。 |
| V2-M03 | MAJOR | 没有逐字段区分 manifest/layout 与可变 state；length、visible、模板字段若可 patch，会绕过 layoutRev 围栏并在交互中重建。 |
| V2-M04 | MAJOR | 旧 `Slider(...)` 映射 `inline-slider` 缺 label、auto detail 与 UI 归属，直接丢失现有显式兼容承诺。 |
| V2-M05 | MAJOR | 长度/溢出预算只有示例，没有封闭语法和确定性算法；当前草案连 max、间距、窗口过窄规则都没有。 |
| V2-M06 | MAJOR | “Provider 不得改目录”实际只是无 API 写入口。同用户 Provider 可直接写用户可写安装目录；ACL 不是自动成立的，hash 也不是来源认证。 |
| V2-M07 | MAJOR | Python 与 C++ 两套校验没有共同规范语料；行/原语/事件通道配额仍是 v1 widget 口径，未重新限定。 |
| V2-m01 | MINOR | 阶段顺序会先做一版 inline-slider、再按原语重做；顶部 Provider 契约又排在 M3 协议完成之后。调整任务切分即可。 |

---

## 1. Blockers

### V2-B01 [BLOCKER] 顶部“Provider 原生磁贴”缺少整条数据/事件/所有权契约

**计划依据**：§0.6（33–39 行）称 Provider 可选择原生磁贴种类并填业务参数；M5B（175–182 行）要求普通动作、toggle、split 且由 Provider 回推状态；DoD 2a（220 行）把它列为完成条件。但 §2（104–112 行）的模型只有 `Row` 与 `change/commit/click`，M6（184–190 行）的 SDK 只列 `Row/FlexRow` 和 `Icon/Slider/Button/Text`，没有磁贴类型。

**与现有代码的距离**：

- 顶部磁贴今天是运维者 `HookConfig.customActions`，不是 Hub 数据（`config.h:5-28`）。`ApplyConfigOnUI` 从该配置挑出启用的项（`hook_tap.cpp:2791-2800`），`BuildCustomTilesInPagerUI` 生成 overlay，点击调用本地 `ExecuteCustomAction`（`hook_tap.cpp:2212-2384`、`2344`）。
- 该本地动作含 `actionType/target`、`exe/command`、`runAsAdmin`、`runas`、自定义图标路径（`hook_tap.cpp:413-454`、`config.h:8-16`）。这与“Provider 只传受限业务参数”完全不是同一信任域。
- Hook 目前只有 operator 的 `tileOrder/customActions` 槽位算法；没有跨 Provider 的 tile key、配额、排序或 Hub 侧字段。

**缺口不是“实现时再定”可以弥补的**：不同开发者会各自发明 `tiles` 顶层字段、patch 键、事件名和 overlay 插槽规则，M3 的 Hub 与 M5B 的 Hook 无法对接；只测 Hook 注入固定配置也可能假通过 DoD。

**必须补齐的契约**：

1. 先做产品决定：如果顶部磁贴仍是 operator-only，就删去“Provider 可以插入/回推”的措辞；如果 Provider 真能用，则把它作为与底部 `Row` 并列的独立域，给出 `publish`、状态 patch、快照、事件、SDK 类型的完整 JSON 形状。不要把磁贴放进可编辑的 catalog JSON。
2. 稳定键定为 `(provider, tileId)`（或同等的全局唯一键），定义 tiles 清单的归属（Provider manifest 的一部分或独立注册）及其与 `layoutRev/leaseEpoch` 的关系。明确 provider 离线/退出/换 epoch 时对应 overlay 全部清除。
3. 首版固定 kind ID 与各自唯一 schema；例如 action 只有 `glyph/title/enabled`，toggle 另有只读 `active`，split 的箭头与两个命中区属于 kind 本身而不是任意样式参数。计划第 36 行的“是否有分裂箭头”若可置假会改变结构，应拆成独立 kind 或明确允许值/语义。
4. 明确事件：普通磁贴 `click`；toggle 产生什么事件、`active` 仅由权威快照驱动还是允许乐观翻转再回滚；split 的主区与箭头事件名（计划中 `more` 与旧草案 `primary/secondary` 不一致），且所有事件无值或哪些事件带 bool，一并写清。若采用乐观 toggle，必须像滑条一样定义超时回滚与旧 epoch 隔离；更简单的安全规则是点击只发意图，表面状态只认 Hub 快照。
5. 指定原生/operator 自定义/Provider 三者的确定性排序、容量、分页/最大行数与冲突规则；现有代码对 native 的 `ItemsSource`、RenderTransform 和高度有大量同步操作（`hook_tap.cpp:2870-3016`），新 Provider 磁贴不得借机修改它们。
6. **隔离本地动作**：Provider 磁贴的数据 schema 必须显式拒绝 `actionType/target/iconLightPath/iconDarkPath/closeBeforeExecute/runAsAdmin` 以及任何路径、子控件、样式字段；点击只走 Hub 事件，不调用 `ExecuteCustomAction`。
7. “锁死原生样式”的可测口径：`SampleNativeUncheckedStyle` 找不到原生样本时会合成一个背景/边框（`hook_tap.cpp:2059-2076`）。这可以留作绘制降级，但不得当作“实测原生一致”通过；某 kind 在目标系统无可靠样本时应不对外宣告该 kind，或明确标记降级。测试须走真实 Provider→Hub→Hook→点击→Hub→Provider 回路，并覆盖租约切换/重开不叠加。

### V2-B02 [BLOCKER] kernel 固有能力与目录策略没有分层；目录可写字段越过了“不能创造行为/锁死样式”

**计划依据**：§0.2–0.3（14–24 行）一方面说原语有固定外观/样式、JSON 不能创造新行为，另一方面说 JSON 可改“允许属性/默认值/模板结构”。示例把 `kernel`、`styleProfile`、`events`、`props`、`layout.axis/align/wrap` 全写在 JSON 中（49–99 行）。

**问题**：只做“未知字段拒绝、引用存在”不能保证语义一致。例如：

- 给 `core.slider.events` 写 `["click"]`，Hub 可以据此接受点击，但 slider kernel 根本不发；删掉 `commit` 会造成 UI 仍发、Hub 按目录拒绝。事件是 kernel 的产出能力，不是可任意声明的字段。
- `styleProfile` 只验证“是内置 ID”仍可把 slider 指向按钮 profile；若还允许目录自由换 profile，则“原语固定外观/样式”也不成立。尚不清楚 JSON 是只能从 kernel 的匹配集合中选，还是可以任意指定。
- `props` 写进 kernel 不消费的字段（如给 icon 加 `color`、给 slider 加 `command`）时，Hub 与 Hook 必然一个接受一个忽略/拒绝。目录可“允许属性”必须只能**收窄**已编译 kernel 支持的字段，不能扩张。
- `layout.wrap:false` 只是示例值；没有规则禁止 `true` 或未知 enum。若目录可开 wrap，就破坏“单一水平行、行内不纵向嵌套”，并可能改变直接子项布局。`axis`/`verticalAlign` 同理。

**修订建议：建立只读的编译期 kernel 能力表，目录只是其上的受限策略。**

| 归属 | 内容 |
|---|---|
| C++ 编译期 capability manifest | 每个 kernel 支持哪些 prop 及类型/范围/必填性；哪些 prop 只能出现在 manifest，哪些可运行时 patch；会发出哪些事件及载荷；允许的 `styleProfile` 集合；允许的布局取值；尺寸上下界与渲染/手势语义。 |
| Python/C++ 共读的只读 capability 清单 | ID、版本、支持集合必须一致，供 Hub 校验和 SDK 只读发现。不能从可编辑 catalog 反推“它支持什么”。 |
| JSON catalog 可编辑策略 | 基于已有 kernel 的别名/预设；在 capability 内设置默认值；可选地**缩小**允许 props/取值范围；增删模板、固定模板组合、flex 白名单/上限。不能增加 prop/事件/样式/布局模式，不能把 `axis` 改为非水平，不能接受 `wrap:true`。 |

补充规则：`styleProfile` 必须逐 kernel 白名单匹配；模板只允许叶子 primitive，不允许 primitive 内再嵌容器/模板（若将来允许模板 include，另定 DAG、深度与展开上限，不能只写“无循环”）；`required` 与 flex 列表的关系、默认 slot 名全部封闭枚举/正则。目录里不要放执行语义字符串；若保留 `events` 字段，它只能声明 kernel 发出事件的子集策略并同时约束 Hub 接受与 Hook 发射，首版更简单的做法是彻底移出可编辑目录。

### V2-B03 [BLOCKER] 目录身份/版本只放进了单向 hello，缺 hash 规范、成功确认与结构化失配路径

**计划依据**：22 行“一个版本号/哈希，原子读取和校验”；112 行“桥 hello 增加 catalogVersion/hash；版本不一致时 Hub 拒绝依赖目录的新发布并给出 `renderer_catalog_mismatch`”；203 行只验证拒绝。

**现状证据**：

- Hook 的 hello 只有 `proto:1, op:hello, hubInstanceId, token`，发完即等快照（`deck_bridge.cpp:274-275`）。Hub 校验 token/hubId 后直接把该连接设为 active 并推最新快照（`bridge.py:154-163`、`_set_active`），没有 hello ack，也没有拒绝码。
- Hook 只把能够解析的快照标为 `linkUp`（`deck_bridge.cpp:203-222`）；失配若只表现为对端关闭，只能看到断线并重连，无法区分“Hub 没启动/旧版/目录不一致”。若已展示旧行，计划没说何时清掉。
- `catalogVersion` 是自报字符串，无法证明同一内容；计划未说明 hash 是原文件字节还是规范化对象，也没说算法、编码/换行处理、是否包含 version、错误时怎么办。Python 与 C++ 各自实现“规范化后哈希”极易出现字节差异。
- “Hook 与 Hub 读同一文件”没有落到路径契约：Hook 的根来自注入器传入的 `g_dataDir`（`hook_tap.cpp:1278-1287`），Hub 现在只拿 `state_dir`；安装器将 catalog 复制到哪里、Hub 用何参数定位、无参测试走哪条路径均未定义。Provider 不可提供路径。

**修订建议：把目录当作带身份的双向会话契约。**

1. 规定唯一算法，推荐 **SHA-256 over 校验通过的原始 UTF-8 文件字节**（无 BOM，文件大小设上限），输出固定小写 hex；version 是人对内容的标签，hash 才是身份。若坚持 canonical hash，必须给出跨语言字节级规范与固定测试向量；无论哪种，C++/Python 用同一组 fixture 断言相同 digest。
2. 路径：由安装布局决定一个固定位置；Hook/Hub 可用 operator 配置覆盖（仅进程启动参数/受控安装配置，不进 Provider API，不读 Provider 环境）。两边的默认解析算法与错误语义一致。缺文件、不可读、坏 JSON 都不得退化成内置默认目录继续跑（当前 `LoadHookConfig` 的宽松/默认行为不能复用于 catalog）。
3. 握手：Hook 在发送 hello 前已从内存快照算出 `schemaVersion/contractVersion/catalogVersion/catalogHash`；Hub 先验 token/hubId，再验自己已加载快照和 Hub 端支持的协议/能力，全部通过才替换 active。拒绝必须在替换 old active 之前，不能把旧连接踢掉。
4. Hub 要回去显式确认：`hello_ack`（含 Hub 的契约版本、目录版本/hash）或等价地让每个 v2 快照都带这些字段。Hook 校验“快照声明的身份 == 自己加载的身份”，缺失/不符/旧 `proto:1` 一律不应用。仅让 Hub 单向检查 Hook 自报 hash 不够：Hook 无法知道 Hub 是否真的按同一目录解释行。
5. 失配要可诊断且 fail-closed：Hub 发送机器可读拒绝帧/在可选连接上发错误后关闭，至少写限频日志 `renderer_catalog_mismatch`（含两端 version/hash，不含 token）；Hook 记录一次并清除/禁用全部依赖目录的行，使用退避而非每 200 ms 重连刷屏，直到本进程重载后再握手。Hub 写请求返回稳定 409/503 错误 JSON（二选一写死），旧已连接 UI 也不能继续显示成有效布局。
6. 回归：坏 hash 字节改动、仅 version 改、仅空白改（按选定口径）、Hook 重启/Hub 未重启、Hub 重启/Hook 未重启、正常重启自动恢复，以及“拒绝新 Hook 时不踢掉已认证且匹配的旧连接”。

### V2-B04 [BLOCKER] 事件寻址只写到“带 row/slot”，多原语的通道、合并、丢失与载荷规则仍未决定

**计划依据**：108–110 行规定事件带 row/item/type/value/layoutRev/leaseEpoch，随即把按钮“单槽合并还是独立队列”留给评审。这是 v2 从单 widget 变多原语后最核心的正确性变更，不能留白。

**为什么 v1 机制不能直接套用**：

- Hub 的 `pending_events` 是 `dict[widget_id] = event`（`state.py:391-394`），后到的事件无条件覆盖先到者，类型也不分。v2 若仍按 row/widget 存，同一行 slider 的 `change/commit`、按钮 A 的 click、按钮 B 的 more 会互相覆盖；若按 `(row,slot)` 存，slider 的 change 与 commit 同槽又会把 change 丢掉，需明确这是否就是期望的 latest-wins。
- Hook 的 outbox 是全局 64 深度 FIFO（`deck_bridge.cpp:346-355`）；满时先删任意一条 `change`，否则删最老的，即便那是唯一的按钮 click/commit。它保证至多一次，不保证不相干 slot 间不误伤。
- Hub 的 `on_hook_event` 对一切事件都强制数值 `value` 并量化为 slider 值（`state.py:369-395`）；click/more 显然没有 slider value，必须按类型分支，不能把缺值默认成 0。

**必须冻结的事件契约（建议取下列最简单规则）**：

1. 事件域键为 `(provider, rowId, slot)`，并在消息中包含 `hubInstanceId/provider/row/item/slot/type`（兼容期可同时带旧 `widget` 别名）。Hub 依当前 manifest 验 provider/leaseEpoch/layoutRev/row/slot/kernel 后，再验该 kernel 是否允许此 type。
2. **状态型滑条**：每个 slider slot 的 change/commit 共用或分设通道要写明。若保持 v1 行为，同一 slot 内 commit 是最新有意状态，旧 change 被覆盖可接受，但 Provider 只见 commit 不能推定为“预览 change 必达”；若要预览独立，必须使用独立键/有序队列。不得被另一 slot 的按钮事件覆盖。Awaiting/回滚仍按 per-slot 状态机，互不清等待。
3. **离散按钮**：每个 button slot 独立有界 FIFO，不跨 slot 淘汰；同 slot 快速连点是否保留多次（建议保留到容量，溢出丢最老或丢最新要明说并暴露诊断）不能悄悄把“加一/切换模式”两次点击合并成一次。如果产品选择合并，就只对声明幂等的动作允许，并在 API 文档明确非计数语义。
4. **顶部 toggle/split**：toggle 的意图事件与 authority `active` 分离；split 主区和箭头必须产生两个可区分 type 或至少可区分 `item`、且不会同时发。无值事件不得携带伪造的 slider 数值。
5. Hook outbox 同样要按通道限界/公平（或明确证明全局容量足够且丢哪类事件）；至少“持续拖滑条时点击另一按钮”和“快速点两按钮后拖滑条”的确定性 native/Hub 测试必须验证不相干事件不被吞。跨 slot 只承诺按 Hub 分配 `seq` 的投递顺序；若承诺用户操作全序，需把两段队列合成有序日志，否则写明仅同 slot FIFO。断开重连、epoch 切换后旧按钮 click 不能补发（沿用 v1 清队列边界）。
6. 错误/丢弃可观测：Hub 记录未认证/过期/未知 slot/类型不允许的拒绝计数，但限频，避免任意 Provider 刷日志。`click` 丢失由 at-most-once 语义允许；不能声称可靠按键投递。

---

## 2. Majors

### V2-M01 [MAJOR] 目录快照的生命周期、重启与失败回滚边界不清

**计划依据**：25 行说 P1“在 Hook 重建 UI / App 重启时读取即可”，热重载列为 backlog（209 行）；M4 又称模板/items/length/顺序变化要重建（160 行）。两处“重建”不是一回事：Provider 发布新 layout 导致的 UI 重建若重新读磁盘，就是一个未声明的热重载，而且不会经过新的 hello 握手。

**风险**：Hub 保持旧快照 A，Hook 某次布局重建读成 B，双方 hash 从此不同却仍在同一已认证连接上；或者运维者改坏文件后，下一次 Provider 发布让动态行突然消失，而 Hub 仍按 A 校验接受数据。Hook 断线重连时若已切到 B，Hub A 拒绝，旧行是否清除也没有规则。

**修订建议**：

- 目录只在 **Hub 进程启动** 与 **Hook 新实例激活** 时从磁盘读取、校验并生成不可变 `CatalogSnapshot`；普通 `ApplyConfigOnUI`、Provider 布局重建、断线重连都只使用该内存快照（重连只重新握手，不重读文件）。
- 运维编辑后必须重启 Hub 与 Hook（或安装器同时重启两者）。Hub 不变而 Hook 重启可凭同 hash 通过；任一先换成新 hash 时走 B03 的拒绝，旧 UI 清空等待另一侧重启。不要用“最终会一致”的半可用状态。
- 原生/底部动态区失败策略写死：目录缺失/坏 → Hub 可不开或只提供不计入动态能力的降级健康面，但依赖目录的 publish/state 必须以同一错误码拒绝且不广播半成品；Hook 本地目录坏则不创建任何动态行、不进入持续重试，原生控制中心仍可用。日志含一次原因+hash/行号（若可用），不刷屏、不含 token。
- 构建事务：先在脱离树的对象中准备全部新行；挂接时只操作自己持有的子元素。若第 k 个 appends 失败，逆序撤销本次已加的 0..k-1，恢复旧行（或明确进入空动态区），绝不改原生兄弟的 row/span/ItemsSource/Transform。移除或父容器变化时按身份确认 `parent==savedParent` 再摘；不要误删重排后的他人元素。取消交互不补发 commit。
- 回滚测试：注入第 2 个 append 抛错、外部重新挂父/移走一行、重入 Apply、原生重排、从旧 DeckHost 残留升级等。

### V2-M02 [MAJOR] 协议版本兼容在 M3 才决定，核心线格式尚不冻结

计划 111 行把 `/v2` 还是保留 `/v1` 留给“M3 明确写进 ADR”。但 M2 的目录能力发现、hello hash、M3 的模型/测试、M6 的旧 Slider 兼容都依赖它。现状是 `API=1`、`PROTO=1`（`constants.py:1-2`），HTTP 只有 `/v1/...`（`api.py:17`），桥快照强校验 `proto==1`、`widgets[*].type=="slider"`（`deck_protocol.cpp:350-391`）；新 Hub 若把 `widgets` 改 `rows`，旧 Hook 的连接永远 linkUp 不了，新 Hook 遇旧 Hub 也没有可识别的“不支持”响应。

**修订建议（编码前写 ADR）**：

- HTTP：保留 `/v1` 的旧 `Slider` 语义，新增 `/v2` 作为 Row/Flex/capability/top domain 的版本化入口（或明确一次性升版本且不承诺混合版本）。旧 SDK 的 `Slider(...)` 可由 SDK 直接产出旧 `/v1` 或适配成 `/v2` 固定模板，但必须选定一种并测试旧请求打到新 Hub。旧 Hub 对新 SDK 应得到清晰 404/版本错误，SDK 不静默降级到错误布局。
- Bridge：新 Hook 明确以 `proto:2` 握手；Hub 对不同 proto 选择已发布/已拒绝，绝不把 v1 widget 快照塞给 v2 Hook。说明 v2 Hub 是否继续服务 v1 Hook、还是要求 Hook 随 Hub 同版本升级；若支持混跑，哪些 Provider 行可投影为旧 slider（只允许单个 legacy slider 行）也要定义，不能把多按钮行截断显示成滑条。
- 能力发现返回 contract/proto/catalog 版本；错误码表跨 HTTP/bridge/SDK 相同。把旧 SDK→新 Hub、新 SDK→旧 Hub、旧 Hook→新 Hub、新 Hook→旧 Hub、两端全新五组列入 M7。

### V2-M03 [MAJOR] manifest/layout 与 state 的字段边界未定义，layoutRev 可能被绕过

计划 106–110 行只给 Row/items 与“按 (rowId,slot) 更新”的方向；M4 160 行说 length/顺序变就重建。但没有字段表说明哪些能经 state patch 改。v1 的 state 仅允许 `value/detail/enabled/visible`（`state.py:263-269`、`model.py:182-208`），其中 `visible` 会让快照少一项、Hook 重建，却不增加 `layoutRev`（`state.py:315-318`）；这说明“可变字段也会改变布局”已有先例，v2 若不分类会放大成目录/模板级问题。

**修订建议**：

- Row manifest（Provider `publish` 的内容，改变即 `layoutRev++`、`stateRev` 归零、旧 pending 事件清理）：row id、template id、基于模板的 item 列表、slot、primitive 类型、顺序、长度、静态预设选择。任何 Provider 想改这些只能重发 manifest，不能在交互中 patch。
- 逐 kernel 列出可变 props 及其 patch 规则：slider.value（量化为原值）、text 的运行时 text、enabled/可见性等；label/detail 若为静态则 manifest，若允许运行时更新则列为 state 并定义是否重建。`glyph` 是否可变、按钮 enabled 与行 online 的组合要在能力表里明确。
- `visible` 不能既像普通属性 patch 又改变布局而不 fencing；首版建议设为 manifest-only，或把显隐变更实现成一次显式布局事务并递增 layoutRev/取消交互，同时保留旧 SDK 在 `/v1` 的既有行为。
- 快照是归一化后的行模型：明确 wire 字段名、`row.item` 与 `row.slot` 是否同值、稳定键示例，以及旧 `key/provider/widget` 别名的生成规则。补“patch 模板/长度/顺序/未知 slot/错类型字段均拒绝且不改任何已应用状态”的测试。

### V2-M04 [MAJOR] 旧 `Slider(...)` → `inline-slider` 的映射缺 label、detail/auto 归属

计划承诺旧 `Slider(...)` 映射到 `inline-slider`（111 行），但示例 `inline-slider` 只有 `core.icon → core.slider → core.text.detail`（80–84 行），`core.slider.props` 与 `core.text.detail.props` 中没有 label；`core.slider` 又同时收了 `detail`（55–60 行），与独立 detail 原语重复。现有 Slider 有 `label`、`glyph/unit/detail`，label 会渲染为可读标题/UIA 名称，Hub 在 auto 模式按 value/unit 计算 `detail`（`model.py:104-153`、`hook_tap.cpp:962-979`、`1001-1006`）。按草案照做最直接的结果是标题或无障碍名消失，或者两个控件争同一个 detail。

**修订建议：给出一张旧字段→新 slot/prop 的权威映射表并由 golden 测试锁定。**

- 例如 `rowId = old widget id`；`main` 为 slider；label 成为 slider 的必需 `label`（渲染为行标题/无障碍名）或固定模板的 label 元素，不放任模板省略到无名称；glyph→icon.glyph；old detail→detail 文本/一个明确的原语，不要让 slider 与 text 同时拥有。
- auto detail 只能有一个所有者：建议 Hub 继续权威计算 auto 字符串并写投影到该行的 detail 文本（或明确由 slider kernel 自己渲染且模板没有第二个 detail）。`patch(detail=None)` 恢复 auto、仅 `value` 改自动刷新等行为须保留测试。
- 旧 patch `("duty", value=..., detail=...)` 映射到哪个 row/slot；旧事件回调仍收到 `ev.widget=="duty"`，同时新增 `row/slot`；`unit` 是否参与展示但不可 patch 也写明。
- 若产品决定不保证视觉/回调级兼容，必须明确“凡是旧 Slider 都视作 v1 遗留路径，与 v2 无关”，不能继续声称兼容又不定义映射。

### V2-M05 [MAJOR] 长度/宽度预算与过窄溢出没有封闭定义

计划 100 行说“有效像素或 fill，有最小/最大和整行预算”，169 行说“溢出时按模板规则处理并测试”，但示例 `core.slider.length` 只有 `default:"fill", min:96, allowFixed:true`，没有 max、整套行预算字段、gap/padding 归属或溢出动作。`text.detail.maxPercent:40` 的百分比相对谁、与 fill 如何同时分配也未定义。`flex-left` 的 maxItems 只约束数量，4 项（24+40+40+40%+间距）在窄面板或长文本下没有可计算的可行解。

**修订建议**：

- 定义封闭的长度类型：整数有效像素（范围/步进/是否允许 Provider 给固定值）、`fill`、`auto`（文字上限）；每 kernel 给 min/max；模板/profile 固定 gap/padding 及取整规则。若数字算预算须用整数避免浮点边界漂移（milli/千分位或直接整数 DIP）。
- 运行期分配算法写清：固定项先占位；auto 文本最多上限并按需省略/收缩；fill slider 取剩余，但不得低于 min；对外层可用宽减去 padding/gap 后小于所有硬下界时的结果必须唯一（建议整行不挂载并诊断 `row_no_room`，不生成负宽/压扁命中区的半成品）。`wrap` 永远禁止。
- 目录/清单校验与运行期可用宽度分开：Hub 不知窗口宽度，只能验静态上下界、数量与模板可满足性；Hook 在每次挂载/尺寸变化时求实际布局。快照的 length 是归一化后的请求，不是 Hook 任意改写后造成 Hub/UI 不一致的隐藏值；若 Hook 必须夹紧，返回值/诊断规则要声明。
- 规定 `flex-left` 是否要求至少一个 slider、允许空/纯按钮行的语义、重复 primitive（同 glyph 多按钮）限制及 maxItems 如何计数（含不可见？）。补最小窗口、最大文本、4 项、DPI、禁用/离线、动态长度改变的测试。

### V2-M06 [MAJOR] “Provider 不得改目录/原语”的网络边界不等于本机安全边界

计划 26–29、142、203 行正确禁止 Hub/SDK 写路由与写入方法，并把保护寄托于安装目录 ACL。但要据此声称“Provider 不能修改目录”还差前提：Provider 若与 Hub/Hook 同用户运行，对 `%LOCALAPPDATA%`、源码树、便携解压目录等用户可写路径可自行 `open/write`；不经过任何 API。hash 只说明两端读到同一内容，不证明内容由运维者批准，也不防两端重启后一起接受被改目录。当前开发布局就在用户目录下，默认不满足 ACL 前提。

**修订建议**：

- 把保证拆成两句：① API/SDK 层面永不提供写入口，这是协作式能力隔离；② 若威胁模型包含恶意同用户 Provider，则受支持的生产安装必须让安装目录对 Provider 账户只读（Program Files/管理员 ACL/服务账户），并在安装器/验收中检查 effective ACL。便携/开发模式明确不在该威胁模型内。
- 不要让 Provider 通过环境变量、HTTP 参数、SDK 对象改变 catalog 路径或指定另一份目录；只读发现只返回当前已认证快照的归一化能力。
- 如果要在用户可写安装下也抵抗篡改，需要编译期信任公钥验证目录签名（或更强安装权限），而不是再加 hash/隐藏写路由；这是额外产品决定，不应当作已由当前计划实现。目录 schema 本身限制为已有 kernel 数据，即使被改也不得导致任意代码执行，这是第二道防线，不是“不可改”的证明。

### V2-M07 [MAJOR] 双端校验缺少共同语料，资源配额仍按 v1 widget 口径

M2 要 Python 与 C++ 各写一套“读取/规范化/校验/哈希”（140–141 行），但 M7 只笼统写 host 与 native 测试。两个实现可能在重复 key、UTF-8/代理、BOM、尾随数据、最大整数、文本按码点还是 UTF-16/字节、数组长度/默认值、错误分类上分叉；任何“Hub 接受 Hook 拒绝”的目录都会让发布成功但 UI fail-closed。v2 的配额也没有重述：v1 是每 Provider 16、全局 64 widgets（`constants.py:6-7`），现在一行可有多原语、多个持久状态与事件通道，但仍沿用“widget”概念会让 64 到底限制行还是原语、按 slot 的 pending 总内存多大都无答案。

**修订建议**：

- 先在文档定一个规范性 catalog 文法：closed object、重复 key 拒绝、UTF-8 严格、字段类型/必填/默认、ID 与 slot 正则及最大长度、文本码点/UTF-8 字节限制、数值整数 DIP/像素上下界、模板/原语数量、每模板 items、展开后总项、允许的模板/原语引用域。长度都设具体上限（文件字节、对象数、字符串长度），设计值可调但必须进测试，不能只写“有限”。
- 建立一份共享 fixture 目录，每例含输入字节、期望接受/拒绝及规范错误类、若接受则规范模型与目录 hash。Python unittest 与 C++ harness 跑同一批文件；目录和 v2 快照解析都至少共享哈希/拒绝边界语料。把“仅 format/version 变化按 B03 口径处理”的向量也放进去。
- 重新给配额：每 Provider/全局行数、每行项数来自 catalog，状态/待发事件通道按行内可交互 slot 计数，给每通道队列上限和全局上限；这些上限参与 422/429 与内存 DoS 测试。不能把 v1 的 16/64 只改名不动计数单位。

---

## 3. Minor

### V2-m01 [MINOR] 任务切分与依赖顺序需要前置契约、避免两份 inline-slider

- B02 的 kernel capability 表、B03 的目录身份/线格式、B04 的事件通道、B01 的产品范围必须先成为 P0 契约，否则 M2 的校验器/M3 的 Hub 编码目标会反复改。尤其 M3 在 M5B 之前就完成协议，但顶部 Provider 事件也是协议的一部分，不能等 M3 冻结后再补一种数据域。
- M4 写“先只实现固定 inline-slider 的纯水平行”，M5 又写“core.icon/slider/text 原语、inline-slider 由同批原语构建，与 flex 共享”。按字面会先写一个专用行、再拆成原语重写，既有重复实现也容易让 M4 的测试后来失效。建议 M4 直接实现最小通用原语引擎（含固定模板路径）+ catalog 加载 + 直接子项 host，仅启用 inline-slider；M5 增加 button/flex 复用同一 engine，而不是第二套渲染。M5B 可在 M5 后实现视觉，但其协议/SDK 归属已在 P0/M3 定下。
- M1 的原生树实测仍是必须先行门槛；M2 纯目录/协议工作可与其并行，不必把文档冻结也阻塞在克隆环境。不要把“尚未实测”的 SlidersGroup 类型/原生 kind 清单写成既成事实，只保留可验证的降级/失配规则即可。

---

## 4. 可保留的决定与复核门槛

以下方向本轮没有异议，不应在修订时丢掉：直接成为原生纵向容器水平子行、废弃 v1 纵向 DeckHost/row-shift；模板只组织插件预定义 kernel，不接收 Provider XAML/CSS/脚本/嵌套；目录是 operator 资产而非 Provider 写配置；坏目录不部分渲染；顶部不放进可编辑底部 catalog；滑条 per-slot 状态机/租约围栏/at-most-once 仍沿用 v1，不改写为可靠事务。

**复审通过的最低条件**：B01–B04 落成可实施的字段/交互/错误契约并删除“需评审后定”；M01–M07 明确归属与优先级后可再签。真机 SlidersGroup/原生 tile 类型、Python/C++ 实际解析、ShellHost 交互、ACL 生效仍只能由后续实现的实测证据关闭，不能用本轮文档批准替代。
