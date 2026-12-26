# Renderer v2 执行计划：数据驱动底部行 + 锁死原生样式顶部磁贴

状态：**DRAFT-2（首轮三路评审后的实施基线）**  
基线：Git `5c0fabc`（v1 可运行基线 `47c4c0a` 保持不变）  
目标：把 v1 的单个纵向 `DeckHost` 重构为原生纵向区域内的扁平水平行；底部允许插件内置原语经受控 JSON 模板组合，顶部只允许选择插件内置原生磁贴种类并填白名单业务参数、样式完全锁死。

> 本文取代 DRAFT-1；首轮评审 `docs/reviews/v2-arch.md`、`v2-renderer.md`、`v2-qa.md` 的 BLOCKER 均在本文给出确定规则，未关闭项必须作为实现门而不是“实现时再定”。

## 0. 范围与硬决策

### 0.1 硬门：先验证运行树，再写布局
- 原生 `SlidersGroup` 的真实类型、直接父子关系、可用宽度、行高/间距/主题随动尚未在本轮测量；**不得把“直接插入原生纵向容器”当作已证实**。
- M1 必须在新的一次性 clone 中 dump 运行树并完成无侵入插入 PoC。通过条件：可稳定找到原生纵向容器或包含原生音量行的直接可修改 Panel；插入一个空测试水平行后能删除且不改变原生控件 `ItemsSource`/Transform/row-span。
- 若原生类型不可直接改 `Children`，按以下顺序处理：① 找包含原生音量行的直接 `Panel`；② 仍不可行则停止 M4/M5 并保留 v1 冻结版，不退回“自造 L1Grid Host”掩盖问题。顶部 M5B 同样先过原生样本门；没有可靠原生样式样本不得宣称该 kind 为原生复刻。
- M1 输出 `docs/renderer-runtime-tree.md` 与机器可读几何探针（只在日志，不进入 Provider API），包含 parent 类型/身份、子索引、原生行与新增行 ActualHeight/top/pitch/横向基准、原生未移位校验。

### 0.2 底部：插件原语 + 受控目录，不是 XAML 引擎
- **编译期 kernel 能力表**是唯一能力和安全上界：每个 kernel 固定控件树、样式来源、允许字段/类型/范围、manifest-only vs patchable、固有事件与载荷、长度能力、可用宽不足时的行为。Python/C++ 各有一份由同一规范生成的只读能力表，不来自可编辑 JSON。
- **可读 JSON catalog 只能收窄** kernel 能力：声明可用原语预设（选择 kernel、设置合法默认/长度范围）、固定模板组合、flex-left 白名单和数量上限。不能新增 kernel/字段/事件/样式，不能写 `layout.axis/wrap/align`、`styleProfile` 任意映射、脚本或 XAML。
- 所有行固定为单层水平布局；禁止纵向嵌套、wrap、跨行/跨列或把 primitive 嵌进 primitive。
- **Provider** 只能选模板和已声明 primitive，填白名单业务数据；不能改 catalog/kernel、样式、坐标、任意嵌套。Provider 不可改 catalog 是 API 层能力隔离；若威胁包含同用户恶意进程，受支持安装需目录 ACL 只读或用管理员安装位置，便携/开发模式明确不提供该保证。

### 0.3 顶部：固定原生种类，样式锁死，不进入模板目录
- 顶部仍是原生多列 `RootGridView` 网格；原生 `ItemsSource` 永远只含原生 `QuickActionViewModel`。Provider 磁贴走独立同步 overlay，不改原生 items、Transform、分页或尺寸。
- 首版从运行实测原生种类归纳 kernel；至少覆盖实际存在的动作、Toggle/状态、Toggle+分裂箭头类型。计划用名：`action`、`toggle`、`toggle-split`；最终对外 ID 以 M1 清单为准，缺少可靠原生样本的类型不宣告可用。
- 每种 kind 唯一固定模板和原生样式；Provider 只填该 kind schema 的参数：
  - `action`: `glyph`, `title`；事件 `click`。
  - `toggle`: `glyph`, `title`, `active`；主区 `click` 只发送意图，UI active 只随 Hub 权威快照改变，不乐观翻转；Provider 用 patch 回推 active。
  - `toggle-split`: 同上 + 右侧固定箭头区只发 `more`；主区只发 `click`，两命中区互斥。
- 不得暴露 `enabled/active` 以外样式状态参数、颜色、圆角、字号、宽度、区域比例、任意子控件；`action` 不用 active。无 `enabled` 首版（点击可幂等，Provider 按 active/状态处理）。不调用本地 `ExecuteCustomAction`；本地运维 `customActions/tileOrder` 继续独立、只归操作者配置。
- Provider 磁贴排序确定：原生/操作者原项不变，Provider 磁贴追加在其后，按 `(provider.order, providerId, tileId)`；离线/retire/epoch 切换立即移除该 provider 的全部 overlay 磁贴；重开稳定不叠加。

### 0.4 协议版本：干净 v2，不伪装兼容
- **v1 冻结在 Git `47c4c0a`/后续文档提交**，现有 `deckhub`、`wcb`、v1 Hook 源码保持不动，v1 测试仍针对 v1 模块通过。
- 新增 v2 独立实现：Hub 包 `src/deckhub2`、HTTP `/v2/*`、discovery `api:2`；SDK `wcb.v2`；桥 `proto:2`；Hook 生产构建切 v2，旧 DLL 留在 release artifacts 并在 README 明确不可与 v2 Hub混跑。
- v2 Hub 不服务 v1 Hook，v2 Hook 不连接 v1 Hub；旧 `Slider` SDK 不映射到 v2。v1/v2 可执行文件/状态目录分离；不存在半兼容投影或截断 flex 行。能力/协议错误码结构化，SDK 不自动降级。
- Bridge v2 握手：Hook 先发 `{proto:2,op:"hello",hubInstanceId,token,schemaVersion,catalogVersion,catalogHash,contract:2}`。Hub 与自身启动快照比对（token/hub/proto/schema/version/hash/contract 全匹配）后才替换 active；失配发送 `{proto:2,op:"reject",code:"catalog_mismatch"|"unsupported_proto"|"catalog_unavailable",hubCatalogHash?}` 后只关新连接，不踢旧合法连接。接受后的首帧快照也携带同一身份三元组；Hook 再校验，缺失/不同/旧 proto 时清空动态行拒绝渲染。失配限频日志、不每 200ms 重连刷屏，保持原生 UI；重试间隔退避或等新实例。

### 0.5 Catalog 身份、路径与 fail-closed
- 选择 **单个 JSON 文件**，严格 UTF-8 无 BOM，最大 128 KiB；身份 `catalogHash = SHA-256(原始文件字节)` 小写 hex（包含空格/version 文本，精确字节，不搞跨语言 canonical JSON）；`catalogVersion` 仅显示标签，正则 `^[A-Za-z0-9][A-Za-z0-9._-]{0,31}$`。
- 默认安装路径：`%ProgramFiles%\WinControlBar\renderer\catalog.json`（Hook 由 DLL 模块目录解析，Hub 由 `ProgramFiles` 解析）；Hub 测试/开发可用显式 `--catalog-file`，Hook 不接受 Provider/环境指定路径，只有编译测试 harness 可显式传文件。无 Provider API 可改变路径或重载。
- **每进程只在启动读取一次**并生成不可变 `CatalogSnapshot(schemaVersion=2,catalogVersion,hash,primitives,templates)`；普通行重建/断线重连只复用内存快照，不重读磁盘。修改文件后必须同时重启 Hub 与 Hook/App；两端任一先切换由握手拒绝并保持原生 UI，不用半套。
- Catalog 缺失/不可读/坏 JSON/schema 不符/引用非法/超限：整个 catalog 拒绝，**零动态行、零 Provider tiles**，原生控制中心正常；Hub 可启动但 `/v2/health` 报 `catalogAvailable:false`，所有依赖目录的 publish/state 返回 `503 catalog_unavailable`，桥拒绝。日志含结构码/行号（可用时）不含 token；不存在内置 fallback 偷偷渲染。
- Catalog 规范（全部需测试向量）：closed objects；重复 key 拒绝；未知字段拒绝；ID/正则/长度/数组上限；原语模板引用存在；无嵌套/循环；固定模板槽位唯一；只允许指定枚举/数值整数 DIP；非法字节/代理/控制字符拒绝。Python/C++ 对同一 fixtures 给出相同 accept/reject 类别与 hash/规范化结果。

### 0.6 事件通道与状态归属（冻结 v2 规则）
- 域键 `(provider,rowId,slot)`；快照/事件显式含 `provider,row,item,type,value?`，不用含糊别名。Hub 先验 hubInstance/provider/active epoch/layoutRev/row/slot/kernel 是否允许该 type，再更新 pending。未知/过期拒绝计数并限频记录，不污染状态。
- 顶部磁贴事件在传输层映射为离散槽：`row = "@tile:<tileId>"`（或等价独立命名空间字段），`slot = "main"|"more"`，与 Provider row id 冲突拒绝；`click/more` 载荷无 value。全局离散 pending 达 256 时，新事件若目标槽已存在仅按该槽 FIFO 处理；若目标槽尚空则丢弃新事件并增加 `dropped_full`，绝不从其它槽淘汰。
- 滑条：每个 slider slot 独立 latest-wins 槽，`commit` 可覆盖未取走的 `change`；不同 slot 互不覆盖。状态机 per slider slot，保持 v1 的等待/回滚/离线取消；change 非保证送达，commit 权威由后续快照与 Provider 回推确认。
- 离散操作：`click`/`more` 按每 `(provider,row,slot)` 独立有界 FIFO（深度 16），总量上限 256；不跨 slot 淘汰，不把两次快速点击合并为一次。全局总计由 Hub 分配严格递增 `seq`，轮询按 seq 返回；同 slot FIFO 保序，不同 slot 不承诺 UI 点击与实际到达为严格因果序。溢出丢该 slot 最旧事件并累计 `dropped` 诊断；at-most-once 仍声明。Hook outbox v2 同规则：滑块 latest-wins 槽与离散 slot FIFO 分离，I/O 线程轮转发送；断线/epoch 清所有旧队列，不补发。
- Toggle 类型 `active` 只由权威快照驱动；点击只是意图。`more` 无值不伪造数值；所有事件带 type 固有形状。

### 0.7 资源配额与长度（v2）
- `MAX_ROWS_PER_PROVIDER=16`、`MAX_ROWS_TOTAL=64`、`MAX_ITEMS_PER_ROW=4`、`MAX_PRIMITIVES_TOTAL=128`、`MAX_TILES_PER_PROVIDER=4`、`MAX_TILES_TOTAL=16`、`MAX_DISCRETE_SLOTS_TOTAL=128`、每离散 slot FIFO 16、全局 pending 离散 256、滑块槽总 128。文本/数值沿用 v1 已定义字节/码点/milli 限制；catalog rows/caps 可收窄。
- 长度字段只对 kernel 声明支持的 primitive 开放：`fill` 或整数 DIP（范围例如 96..480，实际常量 M1 后冻结）并受模板预算约束；icon/button/text 的宽度由 kernel 固定/auto，不接受 Provider 长度。行内水平 gap/左右 padding/固定宽度归 kernel/模板；运行期 `available = parentAvailable - padding - gaps`，先扣固定宽度，`fill` slider 取剩余且不得低于该 kernel min；`auto` 文本按内容测量并有百分比上限、超长省略。若仍放不下，该整行不挂载并记 `row_no_room`，绝不裁命中区或负宽。`wrap` 永远禁止。
- 状态 patch 边界：manifest-only = row/template/primitive/slot/顺序/长度/glyph/静态 title/范围 step 等；slider 可 patch `value`、`enabled`；detail text 可 patch `text`；button 可 patch `enabled`；toggle 可 patch `active`。`visible` 在 v2 为 manifest-only，不提供热隐藏 patch。任何非法字段整请求拒绝且不改已应用状态。

### 0.8 生命周期/事务
- Hook 在脱离树对象中构建完整新行列表，先校验预算再挂载；挂载 k 失败逆序撤掉本次已加项，不碰原生兄弟。移除前核验 `parent==savedParent` 和对象身份；父容器替换时旧对象随树走并清理状态/引用。
- 超级目录、失配或 provider 离线时动态行清理/取消交互且不补发事件；原生区域可用。保留 v1 已验证 timer ticket、全局 epoch IO 自停、离线 TTL、reopen 单份。顶部 overlay 同样按 parent/identity 清理。

## 1. Catalog DRAFT（数据形状，不含任何行为/样式字段）
```json
{
  "schemaVersion": 2,
  "catalogVersion": "2026.12.26.2",
  "primitives": {
    "icon.lead": { "kernel": "icon" },
    "slider.main": { "kernel": "slider", "length": { "default": "fill", "min": 96, "max": 480, "allowFixed": true } },
    "text.detail": { "kernel": "text.detail" },
    "button.icon": { "kernel": "button.icon" }
  },
  "templates": {
    "inline-slider": {
      "kind": "fixed",
      "row": [
        { "slot": "lead", "primitive": "icon.lead", "required": false },
        { "slot": "main", "primitive": "slider.main", "required": true, "length": "fill" },
        { "slot": "detail", "primitive": "text.detail", "required": false }
      ]
    },
    "flex-left": {
      "kind": "flex",
      "allowed": ["icon.lead", "slider.main", "button.icon", "text.detail"],
      "limits": { "minItems": 1, "maxItems": 4, "maxSlider": 1, "maxButtons": 2 }
    }
  }
}
```
- Kernel `icon` 固定 FontIcon（glyph manifest）；`slider` 克隆原生已验证的 `Slider.Style`（静态轨道视觉；label 为静态可访问名/提示，detail 由独立 text 原语拥有）；`text.detail` 固定正文右值样式（`text` 可 patch）；`button.icon` 固定仿原生右按钮，glyph/accessibility label manifest、`enabled` patch、`click`。未来 toggle/select 是 kernel 升级。
- 顶部磁贴 schema 不在 catalog：manifest `tiles:[{id,kind:"action"|"toggle"|"toggle-split",glyph,title,active?}]`（action 不带 active；后两者必带）；运行时仅 active patch。SDK v2 类型 `Tile`。

## 2. 分阶段任务清单（每阶段一/多个 Git 提交）

### M0 — 计划与 Git（已完成）
- [x] v1 baseline Git `47c4c0a`，目录/架构计划前序提交。
- [x] 三路独立评审（`v2-arch.md`、`v2-renderer.md`、`v2-qa.md`）。
- [x] DRAFT-2 修订关闭计划级 BLOCKER，记录本文件并提交。
- [ ] 后续每阶段独立 commit；不 push；禁止提交凭据/`.runtime`/clone 原始转储。

### M1 — 环境重建与运行树 G0（硬门；无环境即不宣称 E2E）
- [ ] 在本机或可用隔离 clone 恢复 MSVC/Windows SDK/Python/vmtools 与一次性测试 VM；从 ROOT 快照 `1` linked clone，不清写 ROOT。若缺凭据/工具链，记录为未通过硬门，不跳写证据。
- [ ] 安装官方 WinControlBar + v1 基线，dump `SlidersGroup` 类型/直接子项/原生 volume row 的父子/行高/pitch/gap/水平基准/可用宽/主题/DPI；插入空水平测试行验证可逆。
- [ ] G0-A/B/C：空测试行升级为多行真实高度/增长裁剪/命中/恢复容差一起过；v2 生产切换前旧独立 `BuildBrightnessSliderUI` 必须停用或迁移，并以 brightness off/on 回归；校验原生 `Style()/Template()` 非空、Light/Dark/HC，采样排除任何 `WinControlBar.*` 自有元素。
- [ ] dump `RootGridView/GridViewItem` 原生磁贴样式/尺寸/列距及原生 kind 清单；若原生样本不可得，M5B 相应 kind 不宣告。
- [ ] G0-D：逐个原生 kind 有实测样本才宣告；追加 1/4/16 个 Provider tile 的 PoC 决定不改原生尺寸/分页前提下的真实容量与上限，再冻结顶部配额。
- [ ] 写 `docs/renderer-runtime-tree.md`、日志、G0 pass/fail；清理 clone/秘密，核对 ROOT hash。

### M2 — 冻结协议/能力表/Catalog 夹具（可并行于 M1）
- [ ] 新增 `contracts/v2/`：kernel 能力表（fields/events/ranges/style binding/quota）与 catalog fixtures（合法、坏 JSON、重复 key、未知字段、错误 kernel/引用、越界长度、模板/原语上限、UTF-8/BOM/空格/hash 向量）；Python/C++ 共用。
- [ ] 写 `renderer/catalog/catalog.json` 默认目录；SHA-256 原字节身份。
- [ ] Python catalog loader/validator/hash + C++ 严格 parser/validator；双端用同一 fixtures 结果对照测试（生产代码，不是只写镜像模型）。
- [ ] 新增 `docs/adr/0002-v2-protocol.md` 冻结 proto2/API `/v2`/桥握手拒绝帧/错误码/事件载荷。

### M3 — `deckhub2` + `wcb.v2`（Host 侧，独立于 Renderer clone）
- [ ] 新 `src/deckhub2`：catalog 加载、v2 模型（rows/tiles）、lease/epoch/layoutRev/stateRev、manifest/patch 字段边界、配额、per-slot 事件槽/离散 FIFO、拒绝/诊断、只读 `/v2/catalog` 与 health；无目录写路由（GET 之外 405/404 明确定义）。
- [ ] v2 HTTP `/v2/*`、discovery `api:2`；`run_hub.py --v2` 或独立 `run_hub2.py` 明确入口，不与旧状态目录混用。
- [ ] v2 BridgeServer（proto2）：hello 身份校验后才替换 active、拒绝帧不踢旧连接、首帧快照身份；同源 catalog hash；v1 bridge/tests 保持不动。
- [ ] `wcb.v2`：Row/Icon/Slider/Button/Text/Tile、固定与 flex-left 构造、按 row/slot patch、事件 row/slot、只读 catalog；无上传/修改/reload API；旧 `wcb` 不变。
- [ ] `tests/test_v2_*.py`：catalog/validation/negotiation/rejection/leases/events/queues/SDK/discrete 多槽/配额/无写入口；v1 原测试保持绿。

### M4 — Renderer v2 核心（Host 能力表 + catalog + 扁平行）
- [ ] 从 v1 Hook 派生 v2 模块（可在同 fork 内替换生产路径，保留 v1 Git history/DLL）；新增严格 catalog parser/validator、immutable snapshot、hello proto2/身份/拒绝处理、清理旧行；不读取 Provider 环境路径。
- [ ] 移除 `DeckHost/L1Grid` row-shift 路径；实现直接原生纵向容器子行管理（仅 G0 通过的插入点）、事务添加/回滚/身份移除；保留 timer ticket/epoch IO 自停/两阶段清理。
- [ ] 最小通用 primitive engine：先启用同一引擎的 `slider.main` + `text.detail` + `icon.lead` 构造 `inline-slider`；滑条按 slot 独立状态机，不破坏原生滑块采样（排除自身创建的元素）。v2 生产路径停用或迁移旧独立亮度 L1 插行，避免双轨。
- [ ] 运行期几何计算/溢出 `row_no_room`、无 wrap/无嵌套；日志字段 parent/row/pitch/gap；数据 patch 不重建，manifest/模板改变重建。
- [ ] `tests/native/v2_*` 链接生产 loader/protocol/bridge/outbox/状态逻辑；坏目录零行、身份拒绝、事务故障注入、outbox 多槽、epoch/断线清队列。

### M5 — `flex-left`、按钮原语与顶部原生种类
- [ ] 启用 `button.icon`（固定原生按钮样式、enabled、`click`）和 `flex-left` 组合/长度预算；固定 `inline-slider` 与 flex 共用 primitive 渲染器，不写第二套。
- [ ] Outbox v2 分离 slider latest-wins 与离散 FIFO、公平轮转，UI 快速点击/滑条拖动互不吞事件；Hub pending 同模型。
- [ ] 实现顶部 fixed native tile kernel(s)：仅 M1 实测可用 kinds；action/toggle/toggle-split 各自固定外观；Provider schema 仅允许 glyph/title/active（按 kind），样式锁死；overlay 追加排序、原生未触碰、离线移除、权威 active、`click/more` FIFO。
- [ ] 更新 `examples/fan_sim` 提供 v2 flex 行（slider + buttons/可选 tile）；退出恢复安全状态；不控制系统 WLAN/蓝牙。

### M6 — SDK 文档、Skill、发布物
- [ ] 同步 `wcb.v2` 到 `skill/wincontrolbar-widgets`，更新 SKILL/README/API/ARCHITECTURE 明确 v1 冻结与 v2 入口、模板只能选不能写、长度/参数边界。
- [ ] `install`/打包说明：Hook DLL、`renderer/catalog.json`、Hub/SDK 同版本；目录只读 ACL 说明；v1/v2 不混跑与回滚到旧 DLL/旧 commit。
- [ ] 文档同步检查（示例/API/schema 版本一致）。

### M7 — 验证与收尾
- [ ] 主机：v1 7 测试原样绿；v2 Python/catalog/SDK/API/bridge 测试绿；Provider 无写目录路径。
- [ ] Native：v2 parser/catalog/bridge/outbox/状态/故障注入测试绿并归档编译日志；无环境时明确未执行，不得以 Python 测试替代。
- [ ] VM E2E：G0 几何断言（直接子项同父、非 L1Grid/Host、高度/pitch/gap 与原生容差冻结、横向基准、原生未移位、remove 恢复）；物理拖动 change/commit；按钮/多槽/FIFO；离线/epoch/恢复/重开；坏/缺 catalog 零动态行且原生正常；两端 hash 失配拒绝/清行/不踢旧连接；只改 JSON 重启生效且 DLL hash 不变、A/B 回退生效；顶部样本/样式/状态/命中/不遮挡原生。
- [ ] 截图/日志/最终 DLL hash/v1、v2 catalog hash，更新 TEST-REPORT；清理 clone/.runtime；ROOT 对照；最终 Git commits，不 push。

## 3. 完成定义
1. 底部为原生纵向容器内直接水平行，树/几何探针可证，无 DeckHost/嵌套纵向栈和多余额外间距；失败有明确 no-go，不伪造通过。
2. JSON catalog 仅收窄 kernel 能力；改预设/模板/预算无需重编 DLL，原生样式锁死；坏目录/失配 fail-closed；Provider 无写入口。
3. `inline-slider`、`flex-left` 共用 kernel/primitive；滑块 latest-wins、离散 per-slot FIFO、多事件不互吞；lease/revision/timer 安全性质保持。
4. 顶部只用实测原生 kind、固定样式和受限参数；toggle active 权威；split click/more 正确隔离，不碰原生 ItemsSource/操作者本地动作。
5. v1 冻结测试绿；v2 主机/native/VM 证据或明确的环境阻塞清单；文档、发布、回滚、清理与 Git 历史完整。
