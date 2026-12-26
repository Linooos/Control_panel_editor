# 第二轮架构评审：WinControlDeck PLAN v0.2（DRAFT-2）

- 评审对象：`docs/PLAN.md` v0.2（DRAFT-2），并对照 `docs/reviews/round-1-arch.md` 的 ARCH-01..16 与 `docs/reviews/round-1-resolution.md`。
- 范围：只评规划与协议；不修改源码、PLAN 或测试，不把尚未发生的实现当作已完成证据。
- **结论：REJECT（仍有 2 个 blocker；不是推翻整体方案）。** 第一轮的架构级 blocker 大多已真正收敛：租约 fencing、单写者最新快照、TCP 桥、统一帧限额、布局 precondition、`detail_mode` 与 resource cap 的方向成立。剩余两个 blocker 都是局部契约错误，按文中替换文本修正后可降为 **APPROVED WITH MAJORS**，不需要重新设计整体分层。

**阻断项摘要**
- **NEW-01（blocker）**：`bridge.json` 在 §4 属于 `<state-dir>/bridge.json`（默认在 `...\WinControlBarDeck\hub\`），§6.2 却让 Hook 读 `%LOCALAPPDATA%\WinControlBarDeck\bridge.json`；路径不一致会使 E2E 根本无法连桥，或迫使 Hub 在测试时写真实用户目录。
- **NEW-02（blocker）**：at-most-once 可以接受，但用来补偿它的 `AwaitingResponse`/500ms 回滚并不可靠：任意快照都会因 `box.generation` 变化而清除等待，Provider 对 `change` 的乐观 `value` patch 又会把未送达的 commit 伪装成已确认，最终 UI 与实际后端永久不一致。

---

## 1. 第一轮 ARCH-01..16 逐条状态

| 编号 | 状态 | 核对结论 |
|---|---|---|
| ARCH-01 | **CLOSED** | §3.2 加入 `instance + lease_epoch` 双 fencing；在线抢注 `already_claimed`、离线过期才原子接管、epoch 增一，旧 epoch 全端点 409；§1 recover 与 §9 测试相符。SDK 初始等待 `retryAfterMs` 也可覆盖“新进程早于 TTL 启动”。 |
| ARCH-02 | **CLOSED** | 只有成功的 publish/heartbeat 更新 `last_heartbeat`；sweeper 不再看 `active_polls`；poll 退出不续租；每 Provider 单 poll、全局 poll 上限已定。 |
| ARCH-03 | **PARTIAL** | 有界队列溢出/隐藏 resync/改写已消费队尾的问题已通过“每 widget 单槽 latest-wins + 显式 at-most-once”消除，方向可接受；但计划把 UI 500ms 回滚写成丢 commit 的一致性补偿，而 NEW-02 证明该补偿不成立。若务必保留 at-most-once，必须修 NEW-02，不能只改文档说“不保证”却保留误导性的乐观权威状态。 |
| ARCH-04 | **CLOSED** | §5 单 broadcaster 线程、单槽最新快照、HTTP 线程只 submit 不做 I/O；已发出 seq 严格递增；写失败只清连接；重连/首个合法 hello 后发当前最新快照。需按 NEW-07 清掉断线前遗留 outbox，但不影响服务端广播结论。 |
| ARCH-05 | **CLOSED** | §2 统一 `MAX_FRAME_BYTES=262144`（不含换行）与 HTTP body；总 provider/widget 上限、UTF-8 字节/码点限制、Hub 序列化后断言和 Hook 同行上限一致；超限不产生半帧。 |
| ARCH-06 | **PARTIAL** | 桥只持 `shared_ptr<DeckMailbox>`，不再跨线程裸 `this`；UI 自持 33ms timer 主动拉 mailbox；一次性附着明确。但 UI timer 的 Tick 仍直接捕获裸 `this`，而 SetSite(null)/析构的 timer 停止写成“若在 UI 线程/若同公寓可”，未证明非 UI 线程释放时不会留下 Tick 回调，见 NEW-05。 |
| ARCH-07 | **CLOSED** | state 必带 `layout_revision + revision`；`stale_layout/stale_revision/revision_conflict`；同 revision 同规范化 body 幂等重放；publish 才归零 state_rev 并递增 layout/eventEpoch。旧布局 patch 污染问题已关闭。响应丢失后的客户端恢复是另一个缺口，见 NEW-04。 |
| ARCH-08 | **CLOSED** | v1 不自动重连 Hub 已同时写入范围、SDK、验收，不再有 404 自动恢复的矛盾；`hubInstanceId` 校验、心跳独立线程、事件 wait≤ttl/6、回调 close 禁止/异常隔离、close 有界 join 基本闭合。测试 TTL 过小时心跳下界仍有小问题，见 NEW-08。 |
| ARCH-09 | **PARTIAL** | `Idle/PointerActive/KeyboardDirty/Finishing/AwaitingResponse`、250ms 键盘空闲提交、失焦、RAII suppress、结构变化取消、layoutRev/leaseEpoch 事件 fence 都比 DRAFT-1 完整；但 `AwaitingResponse` 用全局 mailbox generation 判定权威回推不成立（NEW-02），`Finishing` 时新 PointerPressed 与 Cancel 状态转换仍有缺口（NEW-09）。 |
| ARCH-10 | **PARTIAL** | `detail_mode`、null 恢复 auto、列表顺序代替公开 `order_index`、instance 仅走 header、文本双限制都已补。毫单位模型仍有一个边界未闭合：max 不落在 step 网格时 max 永远不可达，且 float 直接乘 1000 的 half-up 不保证十进制语义，见 NEW-06。 |
| ARCH-11 | **PARTIAL** | Provider/widget/poll/连接/body/frame/日志上限已补，health 可观测；但每 Provider 写请求令牌桶 cap60、refill6/s 与 30Hz 滑块 patch 的载荷自相矛盾，持续拖动 2.5s 即耗尽并 429，见 NEW-03。 |
| ARCH-12 | **PARTIAL** | 独立 `%LOCALAPPDATA%\WinControlBarDeck\hub`、独占 lock、hubInstanceId、随机 bridgeToken+hello、loopback 随机端口总体成立；`bridge.json` 的目录在 §4/§5/§6.2 不一致，见 NEW-01。 |
| ARCH-13 | **CLOSED** | 放弃同步命名管道，改用 loopback TCP：Hub 侧 socket timeout、单写者、reader/Hook select 轮询与 stop event、Hook 单 Winsock 线程，已不再依赖 CloseHandle 唤醒阻塞 I/O。TCP 自身剩余问题分别在 NEW-01/07，不是旧管道阻塞问题复发。 |
| ARCH-14 | **PARTIAL** | 测试项目明显扩充，含接管、并发、慢客户端、幂等重放、rotation 等；但尚未覆盖 NEW-02 的丢 commit/伪回滚、NEW-04 的响应丢失后 revision 冲突、NEW-06 的 max 非网格、NEW-03 的持续 30Hz 限流；C++ bridge 只有协议测试，DeckBridgeClient 对接 Hub 的 native harness 仍是“可选/以后”，见 §5。 |
| ARCH-15 | **CLOSED** | detail 列 `MaxWidth=55%` + trimming、label ellipsis、离线文案常量化、色彩继承已有明确设计；最终以真实截图做目视兜底合理。 |
| ARCH-16 | **CLOSED** | hub.log 1 MiB 轮转、fan_sim 日志上限/脱敏已写；仍保留不记 token/密码。 |

---

## 2. Blocker：最小可行修正文本

### NEW-01 — `bridge.json` 路径规范互相矛盾，并破坏测试目录隔离

- **级别**：blocker（集成契约）。
- **判定**：拒绝当前路径文字，必须二选一并统一。
- **问题与证据**：
  - §4 规定默认 `--state-dir %LOCALAPPDATA%\WinControlBarDeck\hub`，并把 `hub.json`、`bridge.json` 都列为该 state-dir 的原子写文件。
  - §6.2（第 99 行）却明确让 `DeckBridgeClient` 读 `%LOCALAPPDATA%\WinControlBarDeck\bridge.json`，少了 `\hub`。
  - 若 Hub 实现按 §4 写入 `<state-dir>/bridge.json`，默认 Hook 会一直找不到文件、不连桥，E2E initial/drag 全失败。反之若 Hub 为迁就 Hook 固定写父目录，则 §9 所有使用临时 `--state-dir` 的主机测试都会写真实 `%LOCALAPPDATA%\WinControlBarDeck\bridge.json`，既违反测试隔离又会与真实 Hub/并行测试抢文件。
- **最小替换文本（写入 §4/§5/§6.2）**：
  > 规范路径：`bridge.json` 始终位于 Hub 的 state-dir 内。默认 state-dir 为 `%LOCALAPPDATA%\WinControlBarDeck\hub`，故默认 bridge 文件为 `%LOCALAPPDATA%\WinControlBarDeck\hub\bridge.json`；`hub.json`、`hub.log`、`bridge.json` 全部在这里。Hook 按同一默认绝对路径读取。测试或自定义 `--state-dir` 只写各自临时目录，绝不触碰默认目录；v1 若用自定义 state-dir 搭配真实 Hook，必须另加显式 `--bridge-file` 并同步告知 Hook，默认不启用。
- **关闭条件**：删除 §6.2 中父目录路径；增加一条“默认目录下 bridge.json 可被 Hook 读取、临时 state-dir 不产生默认目录文件”的契约测试。

### NEW-02 — `AwaitingResponse` 与全局 generation 不构成 commit 确认；乐观 value patch 会掩盖丢 commit

- **级别**：blocker（控制状态一致性）。
- **判定**：拒绝当前回滚/确认逻辑；at-most-once 本身可作为 v1 明确限制保留，但不能把未确认的 commit 当已确认。
- **问题与证据**：
  1. §6.7 在发送 commit 时记 `awaitStartGen = mailbox.generation`，并在之后“有新快照就应用权威 value 并回 Idle”。`generation` 是 **整条 mailbox** 的帧计数，会因其他 Provider、其他 widget、同一 widget 的 detail 预览或先前排队的旧快照而变化。任意无关新快照都能提前结束 Awaiting；它既不是该 commit 的 ack，也不能证明 Hub/Provider 处理了该 commit。
  2. §8 fan_sim 让 `change` 立刻更新 `display_duty/display_rpm` 并 `patch(value=v, detail=...)`，主循环再把 display 当 state 周期推送。即使最终 commit 在桥、Hub 单槽覆盖或 poll 响应丢失后根本没到 Provider，change 产生的 value patch 仍会到达 Hook，令它把“预览值”当成权威确认并退出 Awaiting；Provider 实际 duty 仍是旧值，UI 却永久显示新值。500ms 超时回滚因此不会触发。
  3. 单槽 latest-wins 本身允许“新意图覆盖未取走旧意图”，at-most-once 也允许传输丢失，这些可以作为 v1 的产品限制；问题在于计划同时声称“最终一致性由 Provider 回推 state、UI 超时回滚与下一次交互保证”，当前协议无法提供该保证，Agent/skill 会据此写错 Provider。
- **最小可行修正（不要求引入 ack/重试协议）**：
  1. **把预览与权威值分开。** §8 和 skill 明确规定：`change` 只能更新预览 detail（如“预览 RPM”），**不得** patch 权威 `value`；Provider 的周期推送只能推最后已确认的实际值，不能推预览值。`value` 只在 commit 真正处理后由 Provider patch 回实际值。
  2. **Awaiting 按 widget、按提交值判断，不看全局 generation。** Hook 为每个 `DeckUiState` 保存 `awaitCommitValue`；在 `AwaitingResponse` 时忽略该 widget 的远端 value 写入，直到收到该 widget 的权威快照且量化后的 `value == awaitCommitValue`（或将来的 `ackSeq`），才应用并回 `Idle`。其他 widget/provider 的快照只更新它们自己，不清除该 widget 的 Awaiting。超时后把 slider 恢复到**该 widget 最新快照的权威值**并回 Idle；之后迟到的实际值快照按普通远端更新应用。
  3. 若实现方不愿承诺上述区分，则必须删除“500ms 回滚/一致性补偿”的设计与 DoD 表述，并把 fan_sim 的预览也改为非权威；不能保留当前 `change` patch value + 任意 generation 清 Awaiting 的组合。
- **最小替换文本（§6.7 / §8）**：
  > `AwaitingResponse` 以控件为单位绑定本次 commit 的量化值/交互序号；只有该控件的权威快照值与之匹配（或显式 ack 达到该序号）才结束等待，其他快照不改变其 value。Provider 在 `change` 路径只更新预览 detail，不 patch 权威 `value`，周期推送只使用最后确认的实际值；`commit` 完成后才 patch 实际值。超时只回滚到该控件最新权威值。
- **关闭条件**：增加可控测试：丢弃 commit（桥/邮箱/poll 任一断点）、仅投递 change 预览、插入无关 widget 快照，三种情况都不能让 UI 把未处理 commit 显示为已确认；最终要么超时回滚，要么收到实际值匹配。

---

## 3. 新发现 Major

### NEW-03 — 每 Provider 写限流 60 burst / 6 req/s 无法承受 30Hz 滑块 patch

- **位置**：§4 令牌桶；§6.7 每 33ms change；§8 change 即时 patch。
- **级别**：major。
- **判定**：拒绝当前参数，必须调高或改造；否则持续拖动/键盘操作会让正常 Provider 被 429 打断。
- **理由**：Hook 在拖动中最多 30 change/s，SDK 事件回调又对每次 change 调一次 `Provider.patch`（state 是写请求）。令牌桶初始 60、补充 6/s，净消耗约 24/s，持续约 60/24=2.5s 即耗尽；后续 429 会使 `on_event` 抛错记录、commit 回推也可能被限流，最终触发回滚/状态不更新。E2E 的短拖可能侥幸通过，但契约不成立。
- **修改**：
  - 明确定价：v1 单活动滑块最高 30 state/s，再加周期状态推送、心跳、retire；令牌桶至少 `capacity=240, refill=120/s per provider`（或把 state 与 publish/heartbeat 分桶，state 桶满足持续 60/s 以上，其他写小桶）。若允许多个头像同时拖动，按 `30Hz × 并发滑块数` 给下界，或在 SDK 合并预览 patch。
  - 429 增加 `Retry-After` 已被 SDK 看到；但正常输入不应触发。添加“持续 5 秒、30Hz patch 不出现 429”的契约测试，以及真正超速时 429/恢复测试。仅调参数也要同步 §4 文本和表。
- **接受/拒绝理由**：限流方向接受；拒绝与已定 UI 载荷冲突的数值。

### NEW-04 — 响应丢失后重发“不同 body 的同 revision”会永久 `revision_conflict`，SDK 无恢复路径

- **位置**：§3.3 幂等规则、§7 Provider.patch/错误处理。
- **级别**：major（故障恢复；正常本机低概率）。
- **判定**：要求补客户端冲突恢复；当前“同 body 幂等重放”只覆盖同一请求重试，不覆盖下一次更新。
- **理由**：Hub 已成功应用 rev5，但 HTTP 响应在回程丢失；SDK 因未收到成功响应仍记 `state_rev=4`。下一次用户操作产生的 patch 会再次使用 `revision=5`，但字段内容不同；Hub 发现 `revision==state_rev` 且摘要不同，返回 409 `revision_conflict`。SDK 目前只把错误交给调用者（fan_sim 回调只记录），之后每次都从 4 算成 5，永久卡死，直到重启 Provider。没有自动重连 Hub 可以掩盖但不能修复这个本地状态。
- **修改**：
  - Hub 的 409 错误对象提供 `current_state_rev`（以及 `current_layout_revision`）；
  - SDK 在 `send_lock` 内遇到 `revision_conflict`/`stale_revision` 时，将本地 `state_rev` 更新为 Hub 返回值，若布局/epoch 仍匹配则以 `current_state_rev+1` 重发一次当前完整 desired state；409 `stale_layout/superseded` 不重试，走 lost；
  - 或给 state 请求增加 `requestId`/幂等键，由 Hub 缓存成功结果而不是只比较同 body。v1 采用“错误带 current rev + SDK 一次重发”更小。
  - 测试：注入“Hub 应用后断开响应→客户端下一次 patch”，断言最终 state 一致且不再 409。
- **接受/拒绝理由**：拒绝仅做同 body 幂等就称已解决请求重试；至少要让后续请求能从冲突中收敛。

### NEW-05 — UI timer 仍以裸 `this` 捕获，非 UI 线程 Stop/析构仅是“若同公寓可”

- **位置**：§6.3 第 107–108 行，§6.8。
- **级别**：major（残余 ARCH-06 生命周期风险）。
- **判定**：桥线程 UAF 已关闭；timer 这一条 UI 线程生命周期保证不能留不确定分支。
- **理由**：`DispatcherTimer.Tick({this, &WinControlBarHook::OnDeckTick})` 捕获裸 this。SetSite(nullptr)/析构若不在 UI 线程，计划只写“若在 UI 线程（通常）先 StopDeckTimerOnUI”“析构……停 timer（若同公寓可）”。`DispatcherTimer` 若仍 running/Dispatcher 仍持引用，成员释放后仍可能触发已死 this 的 handler；`Stop` 从错误公寓调用也可能失败。仅在 Tick 里查 `m_stop` 无法防止对象已析构。
- **修改（最小）**：
  - 定义硬约束：timer 的创建、Stop、Tick 撤销必须只在 UI dispatcher 线程执行。`SetSite(nullptr)` 若不在 UI 线程，必须通过 `m_dispatcher.RunAsync`/同步派发，并在此期间用显式 AddRef/共享 lifetime 保持 Hook 存活，等到 UI 上撤销完成再释放；或让 Tick 捕获独立的 `shared_ptr<DeckUiLifetime>`（含 mailbox 与 alive 标志，不含 Hook），绝不解引用裸 this。
  - 删除“若同公寓可”的放任写法，改为“无论调用线程，进入析构前必须保证 timer 已停止且无排队 Tick；否则设计不合格”。增加 fake dispatcher 的 off-UI SetSite null/析构测试，以及等待一个 33ms tick 周期的释放测试。
- **接受/拒绝理由**：接受一次性附着约束；拒绝 timer 生命周期依赖未证明的调用线程假设。

### NEW-06 — milli 定点在 max 不落在 step 网格时不可达，float half-up 与十进制语义不一致

- **位置**：§3.3 定点量化与验证；§6.4 parser。
- **级别**：major（稳定 API 的数值边界）。
- **判定**：要求补数值契约；不影响对齐的 fan 示例，但通用 slider 会在边界产生错误。
- **理由**：
  1. 规则只要求 `min<max`、`step<=max-min`。例如 `min=0,max=10,step=3`，value=10 经 `min+floor((v-min)/step+0.5)*step` 得 `9`，而 `>max` 才夹到 max 的条件不触发；最大值 10 永远不可达，Provider 永远收不到用户拖到最右的 10。Hook 与 Hub 若都如此量化，UI 最右值 10 会在 commit 时变 9；详细边界与“RangeValue=10”冲突。
  2. Python 用二进制 float `math.floor(x*1000+0.5)` 再 `copysign`，对 1.2345、-1.2345、0.0005 等十进制半值可能因二进制表示上下漂移；§6.4 C++ double 再量化一次可能产生不同 milli（尤其边界）。
- **修改**：
  - 验证阶段要求 `(max_milli - min_milli) % step_milli == 0`，否则 422 `range_not_step_aligned`（可在文档中让发布方自己先把 max 对齐）；或明确把 max 向下吸到 `min+k*step` 并返回实际 max。推荐拒绝不合法组合，避免静默改范围。步长合法时再量化 value，确保 max 可达。
  - JSON 数值用 `parse_float=Decimal` 或 `Decimal(str(x))` 后 `ROUND_HALF_UP` 到 0.001 再转 milli；不要先做二进制 float ×1000。定义负数按绝对值 half-up 后取负（对称）。C++ 接收十进制 JSON double 后再按同一十进制规则量化的结果应一致；golden 覆盖 1.2345/-1.2345/2.675/±max。
  - 同步 `state` patch 与新 publish 的校验和输出。
- **接受/拒绝理由**：接受用 milli 整数统一精度；拒绝允许 max 不可达及不确定的舍入。

---

## 4. 新发现 Minor

### NEW-07 — 断线后 Hook outbox 保留旧事件，重连可能迟到投递

- **位置**：§6.2 IoLoop 出错→重连 250ms；`m_out` 仅满 64 才丢。
- **级别**：minor（at-most-once 下允许丢，但不应补偿性地晚到）。
- **判定**：建议修。socket 错误只重置 hello/残帧，没有清空 `m_out`；重连若还是同一 Hub 进程、同一 lease/layout，Hub fence 不会拒绝旧队列里的 change/commit，旧 UI 交互可能在重连后突然生效。虽不是丢事件，而是延迟旧意图，对控制面仍不理想。
- **修改**：每次 link 断开在 IoLoop 内清空 outbox（或给事件带 connectionGeneration，重连只发送断开后新事件）；hello 单独字段/寿命令牌，不计入 64 槽数据队列，保证永远先于事件发送。UI 在 `linkUp=false` 立即取消交互，不等待下一次 tick。

### NEW-08 — SDK 心跳下界 `max(0.3, ttl/4)` 让小 TTL 测试必现离线抖动

- **位置**：§7 `Provider` 心跳间隔；§4 TTL 可配置。
- **级别**：minor。
- **判定**：建议修。TTL=0.3s 时心跳间隔被抬到 0.3s，与租约等长；sweeper 0.25s 很容易在两次心跳间判离线。生产 TTL=6 不受影响，但测试用短 TTL 会不稳定且掩盖逻辑。
- **修改**：定义 `ttl_clamped = max(ttl, 1.0)` 或心跳 `min(5.0, max(0.05, ttl/4))`；events wait 同理 `min(2.0, max(0.05, ttl/6))`，并写入参数校验范围，测试 TTL 取 0.6/1.0 等可稳定值。

### NEW-09 — `Finishing` 遇新 PointerPressed 与 `CancelInteraction` 对 KeyboardDirty/Awaiting 的转换未写全

- **位置**：§6.7 事件表、CancelInteraction 段。
- **级别**：minor。
- **判定**：要求补状态表单元测试，避免快速连点丢前一次 commit。
- **问题**：PointerPressed 行只描述 `Idle/KeyboardDirty` 时先 finalize；若上次松手后 Tick 尚未执行，状态还是 `Finishing`，新按下可能覆盖 pointerId/commitDirty 导致前一次最终值丢失或两次值混在一个 commit。`CancelInteraction` 只明确 `PointerActive/Finishing` 的 pointer 状态复位，对 KeyboardDirty/Awaiting 是否一律回 Idle 未写死。
- **修改**：PointerPressed 进入前对 `Finishing` 先同步 finalize 前一次（或忽略新按下直到下一 tick）；`CancelInteraction` 明确“无论原状态，一律清 pending/commitDirty/awaiting 并置 Idle，pointerId=0”。增加 tap-release-tap 间隔 <33ms、拖动中离线/重建的状态机测试。

---

## 5. 测试与验收补充结论

- 现有 acceptance 表方向正确，且离线恢复改为强制终止/新 instance 已符合 ARCH-01；E2E 不再用键盘替代物理拖动，UIA 不可用时有明确降级，不伪造自动证据。
- 需要把下面测试变成 blocker 关闭证据：
  1. NEW-01：默认 state-dir 的 bridge.json 被 Hook 找到；temp state-dir 运行不产生默认目录文件；Hub 重启更新 token 后 Hook 重读并重连。
  2. NEW-02：丢 commit 但 change 预览 state 到达，UI 必须回滚/保持旧实际值；无关 widget 快照不得结束等待；commit 正常回推才能刷新。
  3. NEW-03：持续 5s 30Hz state 写不触发 429；超速触发后能恢复。
  4. NEW-04：应用后断响应→下一次不同 body patch 能从冲突恢复，最终一致。
  5. NEW-06：0..10 step3、负半值、max 边界两端 golden。
  6. NEW-05/09：timer off-UI teardown/二次快速 tap/取消时无回调、无丢失。
- `tests/native` 只有协议 parser 测试仍不足以证明 `DeckBridgeClient` 的 hello 优先、nonblocking partial send、disconnect/reconnect、outbox 清理；建议将最小 native bridge harness 从“可选/以后”提升为 VM 阶段必跑（可用 Python 假 Hub 或真实 Hub），否则这些逻辑只能靠一次 E2E 碰运气。

## 6. 最终 Verdict

**REJECT（仍需修正 2 个 blocker，之后可进入实现）。**

- 先按 NEW-01 统一 `bridge.json` 到 state-dir，并删掉父目录路径；
- 再按 NEW-02 把 commit 的等待/回滚改为 per-widget、按提交值或显式 ack 判定，禁止 `change` 预览 patch 权威 value；同时修 fan_sim 的周期推送。
- NEW-03/04/05/06 为 major，必须在对应 Hub/SDK/Renderer 编码前落文档和测试，但不构成整体方案否决。上述 blocker 是局部契约修订，修复后无需再次重做架构方向，只需在 DRAFT-3/实现测试中验证关闭。
