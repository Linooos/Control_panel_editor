# ADR 0004：v4 控件模型版本隔离与权威状态确认

- 状态：**提议，待架构复审签收（P2 编码前生效）**
- 日期：2026-12-27
- 关联：ADR 0003（L1Grid 宿主不变）、`docs/spec/control-model-v4.md`

## 背景

v2 的 hello/catalog/snapshot 是精确版本与闭集；新增原语字段或事件不能靠旧解析器忽略。v2 事件也无 opId/逐项 stateRev，当前 Slider 仅启发式等待，outbox/Hub 的 latest-wins 可能让 change 覆盖尚未送达的 commit。v4 不能建立在这两个假设上。

## 决定

### 1. 版本隔离

1. `proto2 / contract2 / snapshot schemaVersion2 / catalog schemaVersion2 / wcb.v2` 整体冻结为 **legacy**，不原地扩充字段、kernel、模板或事件。
2. v4 使用独立命名空间与版本：工作名 `controlSchemaVersion=4`、`catalogSchemaVersion=4`、v4 catalog 文件与独立 SHA、独立 v4 Provider API 命名空间。最终 URL/字段名由 P2 首个 schema 提交冻结，不能复用旧版本号。
3. Hub 可同时承载 legacy v2 与 v4 API：
   - legacy Provider 继续发旧 API/catalog/快照；旧 Hook 继续走 legacy hello/投影。
   - v4 Provider 走 v4 API；仅 v4 Hook 接收 v4 模型。Hub 可以把 legacy 模型通过明确、可测试的适配器投影给 v4 Hook；反向不成立。
   - v4-only Provider 对旧 Hook 不可见并记录 `unsupported_control_schema`，不裁剪字段后冒充旧模型。
4. App/MCP 投影分版本白名单 DTO；未知版本明确 `incompatible`，不崩溃、不猜测。
5. 发布清单绑定 Hub、Hook DLL、App、catalog 的版本与 SHA。P2–P4 未过全部 Gate 前保留 legacy 路径作为可用回滚；回滚到旧 v3 会重新暴露 M2 的风险在发布说明中声明，P1+ 应保存不含该入口的回滚包。

### 2. 权威状态与操作确认

1. 每个模型 item 带 Provider 单调 `stateRev`。Renderer/Hub 只接受较新 revision；旧 patch 被丢弃，不覆盖新模型。
2. 每个改变状态的 UI 操作带 `opId`（字段/连接内单调）与语义目标：`toggle(desired:boolean)` 或 Slider `commit(value,gestureId,opId)`。`click/more` 也带 opId 便于关联，但不强制永久视觉确认。
3. Wire 位置：`ackOpId` 是 item 权威状态 envelope 的协议字段，不是 primitive props。Provider 在一个权威 `patch` 中同时提交新状态值、递增 `stateRev` 与 `ackOpId`；Hub 原子保存并在 snapshot 的该 item 上转发 `stateRev`/`ackOpId`，不提供独立 ack 接口、不伪造。Provider 可对不改变显示值的操作提交同值但递增 `stateRev` 的 patch 来确认。只有 `item.ackOpId == pending.opId` 且该状态 `stateRev` 不低于当前接受值时才清除本地 pending；等于旧 revision 不重复应用，较小 revision 丢弃。`opId` 是事件/ack 关联字符串（Renderer 在字段内单调生成，建议 `<epoch>:<counter>`），不是可持久模型属性。
4. `busy` 与 `pending` 不同：`busy` 是 Provider 模型字段；`pending` 是 Renderer 本地在途态。等待默认上限 10s；无 ack 不显示成功，超时清除 pending 回到最后权威模型并显示未确认，不自动重试。
5. StateButton/Split 主区默认在 pending 时忽略重复输入，不排队；Split more 独立。不可逆设备动作的幂等/事务由 Provider 负责；事件仍是 best-effort/at-most-once，不宣称可靠投递。
6. Slider：
   - `change(gestureId,value)` 仅用于当前手势预览，可 latest-wins；
   - `commit(gestureId,value,opId)` 是最终意图；同一手势的 change 或后续手势不能覆盖已产生 commit；
   - 新手势可丢弃旧未确认预览，但不能撤回已发 commit；每个 commit 独立 ack；
   - outbox/Hub 必须分 gesture/放行 commit，不能再以 `(row,slot)` 一个槽覆盖。
7. 失效边界：`enabled=false`、`busy=true`、离线、layout/lease epoch 变化、重连、UI 卸载时清除 pending/preview 并忽略旧 ack；只显示最新 Provider 模型。

## 后果

- legacy v2 二进制/Provider 可原样回归；v4 增量不会破坏旧解析器。
- v4 Provider SDK 需回显 ackOpId；不回显的 Provider 仍可显示模型，但 UI 不会把操作标为已确认。
- outbox/状态 schema/Hook 渲染状态机在 P2 有一组必须通过的操作/事件向量；在实现前需补 v4 wire schema。
- 本 ADR 不包含支持 Agent 自定义模板/布局 DSL；那需单独 ADR。
