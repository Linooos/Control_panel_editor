# Round 2 — QA 与可复现性复审

- 对象：`docs/PLAN.md` v0.2 DRAFT-2；逐条核对 `round-1-qa.md` QA-01..18，并参考 `round-1-resolution.md`。
- 范围：只读检查新版计划、处置表、现有 host 侧证据；未改 PLAN/源码，未操作 VM、未重复安装或测试 guest 工具链。除本文件外未写工作区。
- **Verdict：Conditional GO — 无新 Blocker。** 第一轮 5 个 Blocker 均有实质关闭；验收现在基本可计算，命名管道风险通过改为带令牌的 loopback TCP + 单写者解决。建议按 DRAFT-2 进入 G1，但在冻结接口/写对应测试前处理下列 4 个新 Major；它们都是局部协议/实现约束，不需要再改架构，也不应借此再扩功能。

## 一、旧项核对（QA-01..18）

汇总：**CLOSED 12**（01/02/03/04/05/07/09/11/13/14/17/18），**PARTIAL 6**（06/08/10/12/15/16），**OPEN 0**。PARTIAL 多为执行证据或测试补强，不再是原 Blocker。

| 项 | 状态 | 复审依据与剩余动作 |
|---|---|---|
| QA-01 客观验收 | **CLOSED** | §1 表已有 expected/observed/status/evidence、run-id、明确数值/时限/失败即 failed；物理拖动不得被键盘替代；UIA 不可用单列 `visual_review`。小修见 QA2-04/07。 |
| QA-02 离线恢复矛盾 | **CLOSED** | §3.2 用 instance + `lease_epoch` 双 fencing；离线过期允许新 instance 接管并增 epoch，旧 epoch 全端点 409；§7 初始 publish 等租约、§9 有恢复测试。并发接管残余见 QA2-01。 |
| QA-03 桥背压/停机 | **CLOSED** | §5 改为本地 TCP：状态锁只提交不可变最新槽，独立 broadcaster 做 I/O，写超时/失败断链，旧中间帧可跳过；Hook 用单 owner 非阻塞 Winsock + stop join。原命名管道挂起路径不再存在；新生命周期风险见 QA2-05/06。 |
| QA-04 自动登录边界 | **CLOSED** | 处置表与实际记录：只在一次性 linked clone 用操作者提供的测试口令，已成功进入桌面并安装 vmtools；文本脚本/计划中未发现明文秘密；ROOT 未运行。最终删除/扫描仍由 QA-15 收口。 |
| QA-05 embeddable Python | **CLOSED** | 固定 3.12.10；本地 `.runtime/python-3.12.10-embed-amd64.zip` 实测 SHA-256 与计划一致；处置表明确 `._pth` 显式加入 `src`，不再依赖 `PYTHONPATH`。`deckhub` 实体尚未实现，G1 仍须证 `import deckhub` 与 `-m deckhub`。 |
| QA-06 证据结构/脱敏 | **PARTIAL** | §1 已用 `<UTC>-<runid>/result.json` 且 cleanup 要求无 token/密码/invite。尚未写死：原始 UIA 探针 JSON 文件名、可收 artifact 白名单、日志脱敏由哪个组件保证、以及从实际临时 token 做一次自动扫描的命令/门禁。 |
| QA-07 vmtools 引导 | **CLOSED** | 只读核对 `.runtime/vmtools/doctor.json`：`ok=true`、1.3.1、`all_local_tools_present=true`、证书 pin；config 摘要 allowed root 仅为 `artifacts/test-exchange`。安装日志显示交互用户任务安装成功。后续不再日常回退 vmrun。 |
| QA-08 工具链/基线 | **PARTIAL** | 处置表报告已装 MSVC 14.44.35207 + SDK 10.0.26100.0 且具 cppwinrt；§6.1 修了 BuildTools 路径。但按要求“先编译未修改原始基线”的基线 DLL/exit code/cl 版本尚未进入 artifacts；这是 G2 第一项，不是计划缺陷。 |
| QA-09 resync/合并语义 | **CLOSED** | 取消溢出队列与 resync，改每 widget 单槽 latest-wins；无队列溢出，响应/清空/at-most-once 写明；§9 有对应测试。与 §1 `change` 判据的小冲突见 QA2-04。 |
| QA-10 SDK 锁/fan 覆盖 | **PARTIAL** | §7 的 `send_lock` 覆盖 revision+HTTP+记账，SDK 部分关闭。§8 仍可能在 backend 锁内“读 display”后在锁外调用 `provider.patch`，与 commit 的 patch 反序；见 QA2-02。 |
| QA-11 Windows 退出/Hub 重启 | **CLOSED** | §7/§8 明确 v1 不自动重连、lost 停线程、回调异常处理、close/retire 幂等且有界；§9 用 `--duration` 测正常退出、强杀测离线；Hub 重启决策已冻结为 Provider 同时重启。 |
| QA-12 负向/并发/安全矩阵 | **PARTIAL** | §9 显著扩充，原多数条目已落入。仍缺：接管时旧 poll 在途的定向测试（QA2-01）、无效新连接不得踢掉有效 Hook（QA2-05）、持续拖动写突发与 429（QA2-03）、真实 Hub/bridge token 不落日志/证据的自动扫描；`rate limit maybe` 不应留成可选措辞。 |
| QA-13 C++ 独立测试 | **CLOSED** | §6.1/§9 将 `tests/native/deck_protocol_tests.cpp` 纳入同一 cl，用 Python 生成 golden，覆盖严格 JSON/畸形/截断；bridge 分帧仍由 E2E/重连辅助可接受。须在 G2 真编译运行并留日志。 |
| QA-14 管道无认证 | **CLOSED** | 改为 127.0.0.1 TCP，随机 256-bit `bridgeToken` 首行 hello 常量时间比对后才广播；HTTP 与 bridge 独立 token；同用户信任边界明确。新的连接替换小问题见 QA2-05。 |
| QA-15 回退/清理/ROOT | **PARTIAL** | §1 新增 cleanup 判据和 ROOT vmx/snapshot 核对，方向正确。仍无 fail-safe 操作顺序/失败残留处理/删除前路径+VM 身份断言；处置表未回应此项。最终真删前必须补齐并留结果。 |
| QA-16 时间盒/优先级 | **PARTIAL** | §10 有 G0..G3 门，比 v0.1 好；但标题为“时间盒”却没有各门分钟上限、超时决策或明确砍单项；v0.2 新增 epoch、令牌桶、幂等重放、严格解析等，范围反而变大。见本节末建议。 |
| QA-17 伪 live-update | **CLOSED** | §1 明确移除“值不变而 RPM 变”的硬截图要求，reflect 仅要求随 duty 的真回推。 |
| QA-18 数值/时钟细节 | **CLOSED** | §2 明确边界/字节与码点；§3.3 milli 定点与 detail auto/custom；§3.2 字段 monotonic；§7 心跳/轮询取整与 TTL 测试规则明确；state 必带 revision/layout。 |

**只读核对补充**：`vmrun list` 当时仍仅 clone 运行；ROOT 快照 `default`、`1`，clone 快照 0。ROOT `.vmx` 当前只读摘要：4164 bytes、mtimeUtc `2026-12-23T18:21:04.1157104Z`、SHA-256 `c6ce59861b72b861082c698ff50a2213d8c7799d66db781e218726c5939691dd`。这是评审时点值，最终 cleanup 应与此一致；guest 内 BuildTools/Python 的实测结论本轮未重复执行，以 Lead 报告为准，日志/hash 仍须从 outbox 归档。

## 二、新增发现

### QA2-01 [Major] 接管只 fencing 了后续请求，没有定义“旧长轮询仍在途”时的 owner 转移

**证据**：§3.2 规定每 Provider 只有一个 `poll_active`，已有则 `409 poll_in_progress`；Provider 离线后仍允许旧 poll 返回，takeover 只写 `instance/lease_epoch/event_epoch` 等字段，没有重置或转移 `poll_active`。§7 又说 SDK 遇错误会 lost/停循环，但只明确了 already_claimed/superseded 的处理。

**影响**：若 I1 的 GET events 正在 Condition 上等待（服务端在写响应前不知道客户端已死），此时租约过期并发生 I2 接管，新会话可能立即收到 `poll_in_progress`；若 SDK 把它当致命错误，就会出现“publish 恢复成功、事件线程却死掉”。旧 poll 醒来时若不再次校验 epoch，还可能取走新会话事件或无权限清除 I2 的 registration。默认 TTL=6s、poll wait=1s 时，强杀流程通常已避开此窗口，所以不是当前 E2E 的必然失败，但恢复语义尚不完整。

**可执行修改**：

- 将 poll registration 记为 `(owner lease_epoch, poll_token)`，不要只用一个 bool。takeover 时 `notify_all`，使旧 waiter 醒来先校验 epoch 并返回 409 superseded；新 epoch 的 poll 可原子替换旧 registration。旧请求退出时仅当 token/epoch 仍匹配才清标志，绝不能清新会话的 active poll。
- SDK 将 `poll_in_progress`/`too_many_polls`/429 视为瞬时错误，按 `Retry-After`/短退避重试；只有 `superseded`、404 或确定性协议错才置 lost。event loop 不应因一次 409 退出。
- §9 增定向测试：I1 发起长轮询并确认服务端已挂起 → 停止心跳使其过期 → I2 接管 → I2 的 events 必须立即成功（不等旧 wait 超时）；I1 的旧请求得到 409 且不消费 I2 的事件；I2 的下一次 poll 仍正常。

### QA2-02 [Major] fan_sim 仍存在“锁内读 display、锁外 patch”的 TOCTOU，周期 patch 可能晚于 commit patch

**证据**：§8 描述 `change/commit` 在 backend 锁内更新 `display_duty/display_rpm`，随后调用 `provider.patch(...)`；周期线程也是“锁读 display → patch”。§7 的 SDK `send_lock` 只保证调用 `patch` 后的发送顺序，不会阻止调用方把旧快照晚送入锁。

**反例**：周期线程在锁内读到预览 `55` 后、调用 patch 前被抢占；事件线程完成 commit=60、把 display 更新为 60 并先调用 `patch(60)`；周期线程恢复后调用 `patch(55)`，SDK 合法地为其分配更高 revision。Hub 最终收到 60 后又收到 55，权威值回退，直至下一次 0.5s 周期或永不恢复（若周期已退出）。

**可执行修改**：

- 增加一个覆盖“读取状态到提交 patch”的 publish gate（或直接让所有 patch 经单一 publisher 队列）：在 gate 内读取 display 快照并同步调用 `provider.patch`，保证状态版本顺序与出站 revision 顺序一致。commit 的 80ms 延迟仍在 gate 外；醒来后在 gate 内一次性更新 actual/display 并发送。不要仅锁住结构体更新。
- §9/fan 单测加可控调度：用 barrier/钩子让周期线程读到 preview=55 后暂停，事件线程执行 change→commit=60，再放行旧周期发送；断言最终 Hub/fan 状态是 60/3200 而不是 55/3000。 

### QA2-03 [Major] 写令牌桶上限与正常拖动产生的 state 写速率不相容，可能把最终 commit 回推打成 429

**证据**：§4 写请求每 Provider 桶容量 60、补充 6/s；§6.7 用户输入立即发 change，之后每 33ms 允许一次（约 30/s）；§8 每个 change 都 `provider.patch`，另有 0.5s 周期推和约 1.5s heartbeat。持续拖动约 `60/(30-6)≈2.5s` 就会耗尽令牌。§7 没有规定 `rate_limited` 的 SDK 回退；500ms `awaitUntil` 也不会等待被拒的最终回推。

**影响**：短 E2E 拖动（约 0.5s，约 15 次 patch）在 60 容量内，能通过；但用户持续拖动约 3s 后预览 patch 开始 429，松手时的 commit 回推也可能失败。模拟后端已执行实际值，UI 却超时回滚到最后一次权威预览，出现“松手后跳回旧值”。

**可执行修改**：

- 调整契约使二者相容，二选一：① 将预览 patch 在 fan_sim/SDK 限制为 ≤4–5/s（仅最新预览，不逐 ValueChanged 发 HTTP），最终 commit 单独保留令牌或最高优先级；② 提高每 Provider state 速率预算到可覆盖持续 30/s（例如容量 ≥120、refill ≥40/s），同时保留整机连接/总量保护。
- 对 `rate_limited` 做有界重试（尊重 Retry-After）；state 写已有 revision 幂等重放，相同请求重试安全。SDK 不应因 429 把 Provider 标 lost。
- 测试持续 8–10s 的 30Hz change + commit + heartbeat：0 个非预期 429，或有界重试后最终 Hub/UI/backend 一致且 UI 未停在回滚值。

### QA2-04 [Major] §1 强制 Provider 日志“至少 1 条 change”，但 §3.4 明确允许 change 被 commit 覆盖或丢失

**证据**：§1 drag 条件是“至少 1 条 change、1 条 commit”；§3.4 规定每 widget 单槽 latest-wins，最终 commit 会覆盖未取走的 change，并明确 at-most-once、响应/桥丢失时不重试不 ack。

**影响**：一次健康、正确的拖动可能在 Provider 侧只观察到 commit（如事件线程恰好短暂未挂在 wait、调度延迟、或整段输入快于一次 poll），从而被验收误判失败。反过来，5 秒 wall-clock 停留通常能观察到 change，但这是时序经验，不是协议保证，不满足“可复现判据”。

**可执行修改**（二选一，倾向前者）：

- 放宽核心 drag 判据为“至少 1 条 commit + 最终状态/UI 一致”；change 预览若观察到则记入证据，但不作为 pass/fail 的必要条件。这最符合明确声明的 at-most-once。
- 若必须证明 change 预览，修改邮箱为每 widget 至多两个槽：`latest_change` 与 `commit`；poll 同时有两者时按 seq 先返回 change 再返回 commit，仍保持 O(1) 有界且 commit 不被普通 change 静默覆盖。然后才可把“观察到 change”写成保证。相应更新 §3.4/§9，并明确跨拖动的新 change 是否仍可覆盖旧未取 commit。

### QA2-05 [Minor] 新 TCP 连接在认证前就替换旧连接，任意可达进程可反复踢掉有效 Hook

**证据**：§5 写“新连接若已有旧连接先关闭旧”，随后 reader 才校验 2s 内 hello。令牌校验虽保护数据不被发给错误客户端，但没有保护既有连接的可用性。

**影响**：同用户进程（本就在信任边界内）或误连的客户端无需 token 即可反复造成 Hook 断线/重连；不构成越权读数据，但让 E2E 受无关连接干扰时更难复现。

**可执行修改**：新连接先进入 pending/quarantine，完成 hello 认证后才原子替换 active 并关闭旧连接；认证失败只关新连接。测试：已有有效 Hook 连接时，另起错误 token/超时连接，有效连接仍持续收到下一帧且未被 EOF；再建立有效新连接才替换。

### QA2-06 [Minor] `hubInstanceId` 只出现在快照 schema，未纳入 C++ 根校验/outbox 重置；Hub 重启后旧排队事件可能通过已归零的 fencing

**证据**：§5 快照有 `hubInstanceId`，但 §6.4 根必需字段只列 proto/seq/connected；§6.2 断线仅清残帧/hello，不要求清 `m_out`。Hub 新进程的 `layoutRev=1, leaseEpoch=1` 会与旧会话初值重合。

**影响**：v1 不自动重连 Hub，故不是当前 DoD 路径；但若 Hub 意外重启而 Hook 自动重连，断线期间排队的旧 UI 事件没有 instance 标识，可能被新 Hub 的新 Provider 当作合法初始事件接受。属于低频 fencing 漏洞。

**可执行修改**：C++ parser 将 `hubInstanceId`（32 hex）列为必需；mailbox 记录当前 id，变更时丢弃 latest、清 UI/outbox，之后只接收新 id 的快照；更稳妥可在事件行也带 hubInstanceId 由 Hub 校验。加一个模拟 Hub 重启、epoch/rev 都归 1 的测试，旧排队事件不得生效。

### QA2-07 [Minor] `recover` 判据的“新值恢复展示”未量化，且没有证明恢复后交互路径真的重新启用

**证据**：§1 recover 只要求 snapshot online=true、“新值恢复展示”、截图；未写新 fan_sim 的预期值（应为 40 / `2400 RPM`，不是旧拖动值 v*），也没有恢复后再次操作产生事件的检查。UIA 不可用时，单张截图难以区分灰显旧控件与真正启用。

**可执行修改**：明确 recover 期望 snapshot/UI 为 value=40、detail=`2400 RPM`、online=true；若 UIA 可得断言 enabled，若不可得则在恢复后追加一次短物理拖动或键盘辅助，断言产生新的 commit 且值是另一合法 5 倍数。该追加输入不计入原 drag 的“一次物理拖动”，作为独立 recover-input 证据字段。

## 三、结论与建议冻结口径

1. **无新 Blocker；DRAFT-2 可以进入实施。** QA-01..05 原 blocker 已实际关闭，QA-02/03 的替代设计比 v0.1 更可测；vmtools、Python embeddable 的 host 侧证据与 Lead 陈述一致。
2. 在写 Hub/SDK/C++ 之前把 QA2-01..04 四处写进接口与测试（都是局部修订）；QA2-05..07 可随实现补齐。QA-06/12/15/16 的 PARTIAL 项作为 G1–G3 退出门，不再扩架构。
3. **控制范围**：后续只修上述缺口和真实编译/E2E 缺陷，不再新增协议能力。建议给 §10 补硬预算：剩余 G0 基线编译 ≤30min；G1 主机竖切 ≤90min；G2 native + 基线运行 ≤60min；G3 真实 UI/E2E ≤120min；文档/证据/清理 ≤45min（可与前面的 VM 等待并行）。若 G2 基线编译或 G3 首次真实拖动长时间不通，按“保留失败证据、记录缺口”收口，不用新功能掩盖集成问题。
