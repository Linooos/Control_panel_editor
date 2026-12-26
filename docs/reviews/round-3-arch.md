# 第三轮架构评审（最终签收）：WinControlDeck PLAN v0.3 DRAFT-3

- 评审对象：`docs/PLAN.md` v0.3 DRAFT-3，对照 `docs/reviews/round-2-arch.md` 的 NEW-01..09 与第一轮遗留项。
- 只读评审；不修改源码、PLAN 或测试。
- **最终结论：APPROVED TO IMPLEMENT（批准冻结 DRAFT-3，可进入实现）。** 第二轮两个 blocker 与四个 major、三个 minor 均有对应的契约修改；本轮未发现新的 blocker。v0.3 的跨层协议、状态机与验收口径已达到可实施/可冻结水平。

## 1. 第二轮 NEW 项关闭核对

| 编号 | 原级别 | 状态 | 核对依据与结论 |
|---|---|---|---|
| NEW-01 | blocker | **CLOSED** | §4 明确所有 Hub 状态/发现文件都在 state-dir，默认 `bridge.json` 为 `%LOCALAPPDATA%\WinControlBarDeck\hub\bridge.json`；§5.3 生产路径完全一致，测试通过 `DeckBridgeClient(..., bridgeFileForTests)` 显式传入，E2E 用默认目录。路径矛盾与测试污染默认目录的风险均消除。 |
| NEW-02 | blocker | **CLOSED** | §5.6 改为每个 widget 用自己的 `awaitCommitMilli` 与权威 `def.valueMilli` 比较确认，明确不看全局 `box.generation`，其他 widget/Provider 的快照不清 Awaiting；不匹配时只更新最新权威值，超时回滚到该权威值。§6 规定 fan_sim 的 `change` 只 patch 预览 `detail`，不 patch 权威 `value`，周期推送在预览期间跳过，只有 `commit` 处理后 patch 实际 value；§1 drag 也改为至少一条 commit 而非把 change 当确认。这样丢 commit 时不会被预览伪装成确认，at-most-once 的失败对 UI 可见。 |
| NEW-03 | major | **CLOSED** | §3.3 每 Provider 写桶改为 cap 240、refill 120/s；30Hz 拖动 + 2Hz 周期 + heartbeat 的总消耗低于补充。SDK 对 429 有界重试（≤2 次、尊重 `retryAfterMs`），并加入持续 5 秒 30Hz 不 429 的测试。 |
| NEW-04 | major | **CLOSED** | §3.3 的 `stale_layout`/`stale_revision`/`revision_conflict` 均返回 `current_state_rev/current_layout_revision`；§6 SDK 在 epoch/layout 仍当前时更新本地 `state_rev` 后以 `current+1` 重发同 updates 一次；429 重试使用相同 revision/body，幂等安全。§3.3/§7 还要求模拟响应丢失后的自动恢复测试。 |
| NEW-05 | major | **CLOSED** | §5.4 用 `AddRef()` 强引用票保护 Timer：持有票期间外部 `Release` 不会析构对象；`SetSite(nullptr)` 任意线程只置停止标志，下一次 UI tick 在 UI 线程执行 `ShutdownDeckOnUI()`（移除行、停 Timer/撤销 Tick、停并 join 客户端、释放票）。析构不再假设在 UI 线程做 XAML 操作；dispatcher 已关闭时允许票/对象存活至进程结束，不会 UAF。已消除“若同公寓可”的不确定分支。 |
| NEW-06 | major | **CLOSED** | §2 强制 `(max_milli-min_milli) % step_milli == 0`，否则 422 `range_not_step_aligned`，max 可达；数值解析用 `parse_float=Decimal, parse_int=Decimal` 后转 milli 并 `ROUND_HALF_UP`，统一整数比较/量化/格式化。C++ 侧以 milli 输出并校验范围/对齐，避免十进制半值经二进制浮点漂移。fan 示例与 golden 覆盖可验证。 |
| NEW-07 | minor | **CLOSED** | §5.3 断线处理在 IO 线程内清空 `m_out`、残帧和 hello 状态，`EnqueueEvent` 仅在 `linkUp=true` 且非 stop 时接收；hello 不进事件队列而是认证前优先发送。`hubInstanceId` 同时进入 bridge.json、快照、Hook 事件并由两端校验；旧连接队列不会在重连后迟到投递。 |
| NEW-08 | minor | **CLOSED** | §2 定义 TTL 范围 [0.5,300]s，心跳 `min(1.5,max(0.05,ttl/4))`，事件 wait `min(1.0,max(0.05,ttl/6))`；短测试 TTL（0.8/1.0）下心跳显著短于 TTL，不再有 0.3s 边界抖动。 |
| NEW-09 | minor | **CLOSED** | §5.6 完整事件表规定 PointerPressed 遇 `Finishing`/`KeyboardDirty` 现有未提交值先 finalize，再开始新指针；`AwaitingResponse` 新交互优先；右/中键不进入有效交互；`CancelInteraction` 无论原状态均清 pending/commit/await 并回 Idle。pointerId、CaptureLost、快速 release-press 的处理已写清，且列入 native 状态机测试。 |

**结论：第二轮 2 个 blocker、4 个 major、3 个 minor 全部关闭。** 第一轮曾为 PARTIAL 的 ARCH-03/06/09/10/11/12/14 也分别由上述 NEW-02/05/09/06/03/01及 §5.7/§6/§7 的补充关闭，不再有遗留架构阻断项。

## 2. 第一轮尾部项最终状态

| 项 | 最终状态 | 说明 |
|---|---|---|
| ARCH-03 | CLOSED | at-most-once 明确为 v1 限制；预览不写权威值、per-widget 提交值确认使丢 commit 可回滚且不被乐观状态掩盖。 |
| ARCH-06 | CLOSED | 桥线程无 Hook 指针；Timer 以 AddRef 票 + UI tick 线程内清理保证生命周期。 |
| ARCH-09 | CLOSED | 状态机覆盖 Finishing 抢占、取消、失焦、键盘消抖、超时回滚与旧布局 fence。 |
| ARCH-10 | CLOSED | detail_mode、milli 整数、max/step 对齐、列表序、header instance 均闭合。 |
| ARCH-11 | CLOSED | 连接/Provider/widget/poll/body/frame/日志/速率上限完整且与 UI 载荷兼容。 |
| ARCH-12 | CLOSED | 目录、单实例锁、bridge token、hubInstanceId 与默认/Hook 路径统一。 |
| ARCH-14 | CLOSED | 新增 native protocol/bridge/state 测试、并发与故障恢复测试；最终以 VM 真实构建/E2E 证据验收。 |

## 3. 新发现

**未发现新 blocker。**

以下为不改变签收结论的实现注意（非阻断；建议在编码/测试中落实）：

1. **N3-01 minor（文字收口）**：§3.2 同 instance+epoch 重新 publish 那一行仍留有“poll registration保留? ... superseded？”的设问句。后文已倾向“保留等待、可在同 epoch 继续等新事件”，请实现前在 API 文档定成唯一规则，并加“激活长轮询期间同 epoch 改 layout”的测试；不产生设计分歧即可。
2. **N3-02 minor（强制状态机测试）**：§5.7 仍写 `deck_state_tests` “maybe if time”。NEW-02/09 是本次签收的核心安全逻辑，建议明确该测试为 VM 阶段必跑（可与 protocol/bridge 测试合并成一个 exe），不作为可跳项；否则仅靠 E2E 正常路径无法证明丢 commit 回滚与快速双击状态转换。
3. **N3-03 minor（桥接未认证连接上限）**：§4 已做到“新连接先认证再替换 active”，避免无效 hello 踢掉现有 Hook；但 acceptor 对未认证连接尚未写并发上限。建议加小的 pending-auth 连接上限（例如 8）和短时拒绝/关闭，避免其他本机用户对 loopback bridge 端口开大量连接只耗线程。该风险不阻塞同用户 v1 验证，属于实现期加固。
4. **N3-04 minor（引用票释放细节）**：§5.4 的 AddRef 票方案成立；实现时释放票的 `Release()` 必须是 Tick 路径中对 `this` 的最后访问，释放后立即返回，且 `DllCanUnloadNow` 依赖的全局对象计数保持与 m_refs 一致。以 native/VM 释放测试验证即可。

## 4. 最终 Verdict

**APPROVED TO IMPLEMENT —— 可以冻结 `docs/PLAN.md` v0.3（DRAFT-3）并进入实现。**

理由：两轮评审中的全部 blocker 与 major 均已在最终契约中给出明确、可测试的状态机/字段/路径/限额与失败处理；剩余事项是 minor 级文档收口与实现期加固，不构成架构未决。进入实现后应严格按 §7 的时间盒保留真实证据，不因进度压力删减 NEW-02、NEW-04、NEW-06 对应的回归测试或把 at-most-once 描述成可靠控制指令。
