# v2 架构第二轮签收：DRAFT-2（commit `3f9b177`）

- 评审对象：`docs/PLAN-v2.md` DRAFT-2，重点只复核首轮 `V2-B01..B04`；不重开首轮全文或 v1 已签收项。
- 方式：只读计划与基线，只新增本文件。
- **结论：APPROVED WITH IMPLEMENTATION GATES（计划层面可进入实施；下列 gate 未满足不得宣称对应能力/阶段完成）。**

## 1. 四个 blocker 逐项核对

| 首轮项 | 状态 | DRAFT-2 关闭依据 | 仍需实现门验证的点 |
|---|---|---|---|
| V2-B01 顶部 Provider 磁贴无契约 | **CLOSED（计划）** | §0.3（24–31 行）冻结 `action/toggle/toggle-split`、字段白名单 `glyph/title/active`、`click/more`、toggle 权威 active、Provider 磁贴按 `(order, providerId, tileId)` 追加、离线/换 epoch 移除、overlay 不碰原生 ItemsSource、不调用 `ExecuteCustomAction`；§1（90 行）给出 manifest `tiles` 与 SDK `Tile`。本地 `customActions` 明确仍只属操作者。 | G1：M1 实测决定实际可用 kind，无样本不宣告；overlay 不遮挡/不叠份、主区与箭头命中互斥由 VM 验证。 |
| V2-B02 kernel 能力与目录策略未分层 | **CLOSED（计划）** | §0.2（17–21 行）把编译期 kernel 能力表定为唯一上界，目录只收窄，不能写行为字段/样式映射/布局；§0.5 与 M2（106–109 行）规定 kernel 能力表、Python/C++ 双端同源 fixtures；示例（62–90 行）只含 kernel 引用、长度与模板结构，样式/事件由 kernel 定义。 | G2：能力表必须先进生产代码及共享 fixtures，再让 Hub/Hook 依赖；不能以目录 JSON 自声明事件/样式。 |
| V2-B03 目录身份/hash/握手不闭环 | **CLOSED（计划）** | §0.4（33–37 行）冻结独立 v2、hello 携带 schemaVersion/catalogVersion/catalogHash/contract、先验后替换 active、失配结构化 reject 且不踢旧连接、接受后首帧回带身份三元组、Hook 再验并清行动态区。§0.5（39–44 行）定原始字节 SHA-256、128 KiB、明确默认路径、每进程只读一次、缺失/坏目录 503+零动态行；失配退避限频。 | G3：两端 digest/规范化 fixture 实际对齐；DLL 目录与 Hub `%ProgramFiles%` 在安装/测试路径下确实指向同一文件；拒绝帧、清行、不刷屏用故障注入/VM 验证。 |
| V2-B04 多原语事件通道/载荷未定 | **CLOSED（计划）** | §0.6（46–50 行）冻结域键、滑条每 slot latest-wins（commit 可覆盖未取走 change）、离散事件每 `(provider,row,slot)` 独立 FIFO 深度 16/总 256、不跨 slot 淘汰/不合并连点、全局 seq 与溢出丢弃诊断；Hook outbox 同模型且断线/epoch 清队列。§0.7 给总量上限。 | G4：Hub 与 Hook outbox 均须用生产实现做多 slot/溢出/重连故障注入；`dropped` 诊断可观测且限频，不把 at-most-once 写成必达。 |

**首轮四个 BLOCKER 均在计划规则层关闭，没有发现需要再次阻断签约的新矛盾。**

## 2. 非阻断实施门（编码/验收时收紧）

1. **顶部事件键落 ADR**：§0.6 的键写作 `(provider,rowId,slot)`，顶部 tile 使用 `tileId`。M2 的 `docs/adr/0002-v2-protocol.md` 应明确 tile 的 `(provider,tileId,zone: main|more)`（或等价映射）、toggle-split 的 `active` 与 `click/more` 载荷，避免把 tileId 临时塞进 `rowId` 造成歧义；不改变已冻结的 kind/事件集合。
2. **长度常量与最小窗口**：§0.7 的 96..480 与 `MAX_...` 明确标为 M1 后冻结值；验收必须证明 4 项、最长文本、最小可用宽下 `row_no_room` 行为一致，且 Hub 静态预算不假装预知窗口宽。
3. **v2 clean cut 产物矩阵**：v1 模块/测试保持不动，新模块、入口、discovery `api:2`、安装目录、DLL/catalog/SDK 同版本要在打包阶段列清；旧 DLL/旧 SDK 与 v2 混跑只承诺明确拒绝/文档说明，不承诺兼容。
4. **G0 仍是硬门**：直接子项挂载与顶部原生 kind 样本未实测前，只能完成 M2/M3 等不依赖布局的模块；M4/M5B 的完成状态不得以计划通过替代实机证据。若 G0 失败，按 §0.1 停对应阶段并留 v1，不降级成自造 L1 Host 或合成样式冒充原生。

## 3. 结论

**APPROVED WITH IMPLEMENTATION GATES。** DRAFT-2 对 V2-B01..B04 给出了可执行的字段、身份、通道和失败规则；首轮余下 majors 也已转为明确边界/测试门。可开始实现，最终签收仍以各 gate 的真实测试与 VM 证据为准。
