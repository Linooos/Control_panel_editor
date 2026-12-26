# Renderer v2 QA 二轮签收（DRAFT-2）

评审对象：[PLAN-v2.md](../PLAN-v2.md) DRAFT-2，commit `3f9b177`（父 `5c0fabc`）。本轮只读复核并新增本文件，未改代码/计划，未提交。

## 结论

**计划层签收：无剩余 BLOCKER，可进入 M1/M2。** 首轮 6 个 BLOCKER 均已在计划中落成确定规则或硬门；其中 B01 的数值容差与 B06 的环境恢复是**实施门/证据门**，不再是计划文本缺口。本结论不是发布签收：**当前 G0 仍未通过**（本机无编译器、无运行 clone），在 M1 留证前不得宣称任何 native/E2E/实机结果。

## 首轮 BLOCKER 逐项核对

| 首轮项 | DRAFT-2 落点 | 判定 |
|---|---|---|
| B01 几何探针/容差 | L12-15：M1 先 dump，插入/删除空行可逆，输出机器可读探针（parent 身份/子索引/ActualHeight/top/pitch/横向基准/原生未移位，只进日志）；L140：E2E 列全同父、非 L1Grid/Host、高度/pitch/gap 容差冻结、remove 恢复 | **CLOSED（计划层）**；容差数值留 M1 实测后冻结可接受 |
| B02 身份/握手/拒绝 | L37：hello 带 schemaVersion/catalogVersion/catalogHash/contract，全匹配才替换 active；失配回 `reject` 码且不踢旧合法连接；Hook 再验首帧，缺失/不同/旧 proto 清行动态行；限频退避。L40-44：原始字节 SHA-256 小写 hex、无 BOM、128KiB、版本正则、只读原始字节不搞 canonical JSON、Python/C++ 同 fixtures | **CLOSED**；拒绝码与载荷方向明确 |
| B03 fail-closed/重载边界 | L42-44：每进程启动只读一次不可变快照，重建/重连不重读；改文件必须同时重启两端；缺失/坏/超限整份拒绝，零动态行/零 Provider tiles，原生正常；Hub 启动但 health `catalogAvailable:false`，依赖目录 publish/state 返回 `503 catalog_unavailable`，桥拒绝；无内置 fallback | **CLOSED**；原先“重建 UI 是否重读”的歧义已消除 |
| B04 v1 冻结 | L33-36：v1 冻结、旧 `deckhub/wcb`/v1 Hook 源码不动、v1 测试仍对 v1 模块通过；v2 独立 `src/deckhub2`、`/v2`、`api:2`、`wcb.v2`、`proto:2`；不提供旧 Slider 到 v2 的投影，不自动降级；M7 L138 v1 7 测试原样绿 | **CLOSED**；范围改为干净 v2、不伪装兼容，是明确且可测的决策 |
| B05 FIFO/权威状态 | L46-50：域键 `(provider,rowId,slot)`；slider per-slot latest-wins；click/more per-slot 有界 FIFO(16)、总 pending 256、不跨 slot 淘汰、不合并、Hub 全局递增 seq、溢出丢该 slot 最旧并计数；Hook outbox 同规则并轮转；断线/epoch 清队列；toggle active 只由权威快照驱动 | **CLOSED**；主要语义已确定 |
| B06 环境硬门 | L100-104：M1/G0 为硬门，缺凭据/工具链记为未通过、不跳写证据、`不得以 Python 测试替代`；L14 原生类型不可行则停 M4/M5 保留 v1；L139-141 证据/清理清单 | **CLOSED（规则层）**；实际 G0 仍为未通过状态 |

同时确认首轮多项 MAJOR 已在计划中收口：顶部 kind 以 M1 实测为限且 toggle active 权威（L24-31、L103、L129、L140）；样式白名单/禁止样式字段（L26-30、L129）；Provider 写边界分 API 与 ACL 两层（L21、L43、L113）；JSON 改动 A/B 与回退、DLL hash 不变（L140）；配额/`row_no_room`/不裁命中区（L52-55）；native 测试链接生产代码（L109、L124）；安装与回滚说明（L134）。

## 非阻塞遗留（签收后、进入相应阶段前关闭）

- **R2-01 [MAJOR，M3 编码前写进 ADR 0002] 顶部磁贴事件的域键/字段名尚未与行模型完全对齐。** L46-47 只定义 `(provider,rowId,slot)` 并要求帧含 `provider,row,item,type,value?`，但顶部 manifest 只有 `tiles:[{id,kind,...}]`（L90），没有 `rowId/slot`；action/toggle 主区 `click`、split 的 `more` 如何落到 FIFO 域键未写（例如 `row=tileId, slot="main"/"more"` 或单独 tile 键）。另外 `item` 与 `slot` 两词并存，应统一。另补一条：L49/L53 的全局 pending 上限 256 已满而目标 slot 为空时，新离散事件是拒绝、反压还是其他策略；“溢出丢该 slot 最旧”只覆盖该 slot 非空。补进 ADR 与 `tests/test_v2_*` 后本项关闭；不阻塞计划签收。
- **R2-02 [MAJOR，发布门] v2 最终产物回传与回滚实跑仍应写成显式步骤。** M7 L141 只写“最终 DLL hash…更新 TEST-REPORT；清理 clone”，M6 L134 是说明/文档；建议明确：删除一次性 clone 前把实际被测 v2 Hook DLL、`renderer/catalog.json`、SDK/文档副本回传到工作区发布目录并核对 SHA-256 与 clone 内相同，避免 `dist/` 仍停留 v1；回滚除文字说明外至少实跑一次恢复旧 DLL/SDK 并确认 health。非计划阻塞，但发布前必须有。
- **R2-03 [MINOR，M2 fixtures 冻结前统一命名] 原语/内核 ID 在目录草案与任务清单不一致。** L67-70 用 `icon.lead`、`slider.main`、`text.detail`、`button.icon`（kernel 名为 `icon/slider/text.detail/button.icon`），而 M4 L122 写 `core.slider`、`core.text.detail`、`core.icon`，M5 L127 写 `core.button.icon`。请在 `contracts/v2` 里先统一“primitive 实例 ID / kernel ID”并让默认 catalog 与文档用同一套名字。
- **R2-04 [MINOR，M4 开工前澄清]** L34 要求“现有 v1 Hook 源码保持不动”，M4 L120 又写“从 v1 Hook 派生 v2 模块（可在同 fork 内替换生产路径）”。请明确 v1 源文件/测试目录始终原样保留，v2 是独立路径与新构建目标，避免“派生/替换”被实现成直接改旧文件或让 v1 测试转而跑 v2 代码。

## 签收条件（提醒，不新开缺陷）

- B01 的关闭以 M1 交付为条件：`docs/renderer-runtime-tree.md` 必须给出实际数值容差与机器可读探针字段样例；必须存在真实原生参照，缺失时 FAIL/BLOCKED 而非用常量兜底；几何断言所引用的 DLL 哈希须等于最终发布候选 DLL。
- B06：在 G0 通过前，进度报告只可写“主机 Python 测试通过/未执行 native 与 E2E”。复核时工作树 `3f9b177`，M1 恢复尚未发生。
