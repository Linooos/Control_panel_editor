# 第一轮架构评审：WinControlDeck PLAN v0.1 DRAFT-1

- 评审对象：`docs/PLAN.md`（v0.1 DRAFT-1，2026-12-26 快照）
- 评审角色：独立架构评审者；本次不修改源码、PLAN 或测试。
- 参考事实：逐条阅读 PLAN；只读抽查原始基线 `baseline-snapshot/24H2/src/WinControlBar.Hook/hook_tap.cpp` 中 `SetSite`、`RemoveCustomUIOnUI`、`ApplyConfigOnUI`、`RestoreAllOnUI` 等现有生命周期。
- **结论：REJECT —— 当前版本不冻结，不进入实现。** 方向正确，但存在 7 个 blocker、7 个 major；其中租约接管、事件最终值交付、广播并发、Hook 生命周期和历史版本一致性必须先改设计，不能留给编码阶段“边写边定”。关闭 blocker 后更新为 DRAFT-2，复审 `ARCH-01/03/04/06/07` 即可重新判定是否进入实现。

## 0. 结论与问题索引

| 编号 | 级别 | 主题 | 判定 |
|---|---|---|---|
| ARCH-01 | blocker | Provider 崩溃后 instance 永久占用；离线重启验收自相矛盾 | 拒绝当前条款 |
| ARCH-02 | blocker | `active_polls` 豁免离线，长轮询可无限“保活” | 拒绝当前条款 |
| ARCH-03 | blocker | 队列溢出可丢 commit；resync 无协议；change 合并会改写已消费事件 | 拒绝当前条款 |
| ARCH-04 | blocker | 同步广播、锁内 I/O、并发快照乱序与背压 | 拒绝当前条款 |
| ARCH-05 | blocker | 64 KiB 管道行、256 KiB 解析上限、无总容量约束互相冲突 | 拒绝当前条款 |
| ARCH-06 | blocker | Hook 跨线程裸 `this`、dispatcher 竞态、`m_stop` 不可逆与 UAF | 拒绝当前条款 |
| ARCH-07 | blocker | publish 清 revision、旧 patch 可落新布局；状态写无幂等重放语义 | 拒绝当前条款 |
| ARCH-08 | major | SDK 生命周期：Hub 重启实际是重发现而非 404；close/回调/重连竞态 | 必须重写该节 |
| ARCH-09 | major | 交互状态机缺键盘、结构重建、离线和失焦提交路径；旧布局事件可误提交 | 必须重写该节 |
| ARCH-10 | major | 数据模型缺 `detail` 自动/自定义状态、精度一致性和输入字段归属 | 必须补契约 |
| ARCH-11 | major | 并发/DoS 额度只有单请求上限，没有总量、连接、轮询和速率边界 | 必须补限额 |
| ARCH-12 | major | 发现文件、state-dir、单实例与固定全局管道名的会话隔离问题 | 必须补命名/隔离规则 |
| ARCH-13 | major | 阻塞 I/O 不能靠 CloseHandle 可靠唤醒；连接句柄所有权不清 | 必须改为可取消 I/O |
| ARCH-14 | major | 测试矩阵缺少本次设计的关键失败模式；工期缺 go/no-go 门槛 | 必须补测试与关口 |
| ARCH-15 | minor | 长 detail 挤压 label、离线文案硬编码、字形缺失的展示退化 | 建议修 |
| ARCH-16 | minor | 日志无轮转；长跑 Provider 可写满状态盘 | 建议修 |

---

## 1. 接受的设计决定（这些不重开）

1. **四层边界正确**：Renderer 只消费受约束的控件模型；Hub 负责 Provider 会话、排序、租约、事件与快照；Provider 是普通用户态进程；SDK 封装 HTTP、线程和心跳。Agent 不接触注入 DLL/XAML，这是实现“零注入写功能”的正确切法。
2. **v1 只做 slider + inline detail 是合理的范围控制**。它证明“通用渲染器 + 业务后端”的完整通路，不应在首版加入 toggle/button/readout。文档必须持续明确这是 v1 能力，而不是完整通用面板；类型扩展留在协议版本内。
3. **本地回环 + 随机端口 + Bearer token + 无 CORS + 不返回完整请求体日志**是合适的基础姿态；不加载第三方编译型 DLL、不向 Renderer 发原始 XAML/脚本也是正确的安全边界。
4. **Provider 是权威数据源，state patch 不回灌成 UI 事件**；change 表示预览、commit 表示最终交互，方向正确。但交付保证需按 ARCH-03/07/09 补齐。
5. **LIFO 行插入思路成立**。只读检查现有 `RemoveCustomUIOnUI()` 是先 `RemoveBrightnessUIOnUI()`，`ApplyConfigOnUI()` 仅在 generation 变化或元素脱树时整组重建。因而 Deck 在 brightness 之后插入、删除时先移除 Deck 再移除 brightness，能恢复两套记录的行/行跨。此结论只针对当前原始基线路径，必须用亮度开/关、Footer、重建交错的测试锁定；不要求在 v1 修改亮度逻辑。
6. **只在 disposable clone 内安装工具、官方宿主和替换 DLL，ROOT 与宿主机不改**是正确验证方式。文档中应继续把“真实 VM 证据”与“主机单测”分开，不用单测替代 VM 验收。
7. **自写受限 JSON 解析器可以接受**，前提是只做协议白名单、严格限长/限深，并接受跨语言 golden 测试和 UTF-8 校验；无需为了少一个依赖而实现通用 JSON 的全部特性。

---

## 2. Blocker

### ARCH-01 — Provider 崩溃后无法被新进程接管；与离线重启验收直接矛盾

- **位置**：§4.4 publish/retire、§6 SDK lost、§9.3 第 9 步。
- **判定**：**拒绝当前条款（blocker）**。
- **问题与理由**：
  - §4.4 规定“已存在则要求 instance 匹配；不匹配 409 superseded；旧 Provider 调用也 409”。如果 Provider 被强杀或断网，Hub 里旧记录和旧 instance 仍在，只是 `online=false`。新进程由 `hub.provider(...)` 自动生成新 uuid，重启后的第一次 publish 就会永久 409，无法自行恢复。若要恢复只能拿旧 instance/epoch 调 retire，而新进程并没有它。
  - §9.3 第 9 步却要求“停 Provider，等 TTL 灰显，重启 Provider（SDK 新实例）后恢复”。按当前规则这一步必然失败：不 retire 会保留旧 instance 并拒绝新实例；retire 则删除整行，无法得到“灰显后再恢复”的截图。这是验收与协议的硬矛盾。
  - 同一个 instance 字符串若由调用方持久化复用，旧进程恢复后还能冒充新进程；仅凭 instance 也不能隔离“新会话”和“旧僵尸请求”。需要一个租约代次作为 fencing token。
- **必须修改**：
  - `Provider` 记录增加 `leaseEpoch:int`、`instance:str`、`online:bool`、`lastHeartbeat:time`、`manifestRevision:int`、`stateRev:int`、`eventEpoch:int`。所有 provider 请求（含 publish 后续调用、heartbeat、state、events、retire）使用 `X-WCB-Instance` 与 `X-WCB-Epoch`；不匹配 409 `superseded`。初始 publish 只带 instance，由 Hub 创建并返回 epoch。
  - 接管规则写死为：记录不存在 → 创建；instance+epoch 相同 → 正常；instance 或 epoch 不同且记录仍在线或未过 TTL → 409 `already_claimed`，带 `retryAfterMs`，**不清状态、不广播**；记录已过租约且 `online=false` → 在 Hub 锁内原子替换 instance，`leaseEpoch += 1`，清理旧事件与旧 state，递增 `manifestRevision`/`eventEpoch`，按新 manifest 广播。新会话已有的广播只使用新 epoch。
  - `retire` 只允许当前 instance+epoch；旧会话的延迟 retire 不得删除新会话。Heartbeat/state/events 对旧 epoch 一律 409，不能刷新 `last_seen`。
  - SDK 使用每个进程新的 uuid；启动/重连遇到 `already_claimed` 时退避到租约过期后重试接管；遇到 `superseded` 立即进入 `SUPERSEDED` 并停止重试，通知 `on_lost`。这样两个正常进程争抢同一 id 不会互相抢锁。
  - 验收改写：离线场景必须用**不调用 retire 的强杀/断心跳**制造；等待 `online=false` 截图后，再启动新 Provider，等待/触发接管，截图恢复。正常退出 `retire` 是删除行，不作为“灰显恢复”的前置步骤。
  - 建议新增 §4.4 规则标题“会话接管与 fencing”，并把 `already_claimed`、`superseded`、`stale_epoch` 列入错误码表。
- **接受/拒绝理由**：拒绝，因为它同时破坏“Provider 可重启”“Agent 只写业务逻辑”和 DoD 的真实恢复路径；不是文档措辞问题，而是状态模型缺一代 fencing。

### ARCH-02 — `active_polls` 阻断离线判断，长轮询成为无限保活

- **位置**：§4.4 sweeper 与 events 退出规则。
- **判定**：**拒绝当前条款（blocker）**。
- **问题与理由**：
  - 离线条件写为 `active_polls == 0 && now-last_seen > ttl`。只要一个事件请求一直等待，`active_polls > 0` 就完全不检查租约；默认 wait 可到 25 秒且长于 TTL 10 秒，即使心跳线程死掉，连续长轮询也能让 Provider 永远显示在线。客户端崩溃后未关闭的 TCP 连接在服务端不会立刻消失，至少把离线判断拖过一个 wait 周期。
  - events 退出时又 `last_seen=now`，等于让 events 接口成为第二个隐式心跳；这与“租约由 heartbeat 维持”的语义冲突，测试也很难判断哪个线程负责保活。
  - 这正是“保活饥饿”：心跳已失效的 Provider 却因为轮询线程活着而长期占在线状态，UI 保持可用并继续接收操作。
- **必须修改**：
  - 删除 `active_polls == 0` 这个离线前提。Sweeper 只看：`online && now - last_heartbeat > leaseTtlSec → online=false，广播一次`。
  - `last_heartbeat` 只由成功的 publish/接管与显式 heartbeat 更新；state patch 与 GET events（进入和退出）不更新它。`active_polls` 降级为并发/诊断计数，绝不参与租约。
  - 允许长轮询在 Provider 被判离线后继续等到超时或唤醒；它不能阻止离线。Heartbeat 成功时若 `online=false` 置回 true 并广播。事件请求本身在离线时仍可读完已排队事件，但不改变在线状态。
  - 每个 Provider 同时最多一个长轮询：已有活跃 poll 时新请求 409 `poll_in_progress`（附 `retryAfterMs`），或由服务端显式取消旧 poll；不要静默并行两个消费端。SDK 只启动一个事件线程以满足此约束。
- **接受/拒绝理由**：拒绝，租约不能有“长连接豁免”旁路；去掉该旁路后状态机更简单，也更容易做确定性测试。

### ARCH-03 — 事件队列可丢最终 commit；`resync_required` 没有交付协议；change 合并会改坏已消费事件

- **位置**：§4.4 events、§4.6 队列入队/合并、§6 SDK 事件线程。
- **判定**：**拒绝当前条款（blocker）**。
- **问题与理由**：
  1. 队列满时“先丢最旧 change，仍满丢最旧任意并置 resync”。若队列里只有 commit，`最旧任意` 就是 commit；Provider 收不到最终设定值，UI 用户已经松手却没有任何消费者可补偿。`resync_required` 只是一个布尔字段，GET 响应格式没有它，SDK 也没有对应回调或重放协议。
  2. “队尾紧邻同 widget 的 change 时替换其 value 并保留 seq/ts，不新增”。如果这个队尾事件已经被上一轮 poll 返回（消费游标已到该 seq），替换后的新值永远不会被这次 `after=seq` 的消费者看到；用户持续拖动时预览回调可以不更新，直到松手才出现一次 commit。合并只能作用于**尚未交付**的队尾。
  3. `next_seq` 在 publish/清事件时是否重置未定义；旧游标与“新生命周期从 0 开始”的 seq 无法区分。`after > cursor` 被静默夹到当前游标，客户端无法知道中间发生断代或丢事件，只会看起来“没有新事件”。
  4. Hook→Hub 的管道写失败只断开，无重试/确认。这个 at-most-once 可以接受为 v1 限制，但必须写出来；不能和 Hub→Provider 的可靠最终值混为一谈。
- **必须修改（事件契约）**：
  - 游标改为不透明的生命周期游标，如 `cursor:"<eventEpoch>:<seq>"`；`eventEpoch` 在 manifest 替换/接管/删除重建时递增，`seq` 只在同一 epoch 内单调、清队不回到旧 epoch。`after` 缺失取当前尾部；格式错 400；其他 epoch 或超前游标 409 `cursor_invalid`，返回当前 `{eventEpoch,cursor}`，SDK 据此清本地游标并走重新同步，不静默跳号。
  - GET `/events` 成功响应至少固定为 `{proto,eventEpoch,cursor,events,resyncRequired,reconcile}`。事件字段保留 `{seq,widget,type,value,ts}`；`reconcile` 非空时每项至少 `{widget,type:"commit",value,seq,coalesced:true}`，表示该 widget 当前应生效的最终值。
  - 只合并 `seq > deliveredHighWater` 的未交付队尾 change；已交付的队尾不得原地修改，必须追加新事件。`deliveredHighWater` 是服务端曾返回给 poll 的最大 seq；只有下一次请求的合法 `after` 推进了消费游标，才清除 `seq <= after` 的已确认事件，这样响应丢失时旧游标仍可重读。
  - 溢出策略必须保证**每个 widget 的最新最终值不丢**。建议维护每 widget 的 `interactionState = {lastType,lastValue,lastSeq,lastCommittedValue?,lastCommittedSeq?}`（不随队列淘汰丢失）。溢出时：先淘汰已确认事件；再折叠未确认的同 widget change，只保留最新；若只剩大量 commit，则每个 widget 保留其最新未确认 commit（允许在有更新的 commit/change 时用 reconcile 表示以最新 commit 为准），并置 `resyncRequired=true`。`resync` 通过响应中的 `reconcile` 原子交付，不再只是一个不可观察的布尔量。
  - 明确交付语义：同一 epoch 正常容量内，commit 按序号交付；溢出时允许把多个未确认的同一 widget 交互折叠为最新最终 commit，但不会丢到“没有任何最终值”；change 是尽力预览，允许合并/丢弃。SDK 增加 `on_resync(records)`（默认按 commit 调 `on_event`）并在回调前应用所有 reconcile；示例 Provider 对 reconcile 调后端设定最终值并 patch 实际值。
  - 明确 Hook→Hub 为 **at-most-once**：管道断、行超限或行解析失败时该次 change/commit 可以丢；重连后 Hook 以 Hub 当前快照覆盖 UI，Provider 后续状态 patch 或下一次交互重新校准。若未来要求“控制命令至少一次”，另加事件 id + ack/去重，不在 v1 偷渡。
- **接受/拒绝理由**：拒绝“任意丢 + 隐藏 resync”的当前条款。commit 是控制意图的终端状态，允许完全丢失会让面板显示与实际后端永久不一致；reconcile 是维持有界队列同时保留最终值的最小代价。

### ARCH-04 — 同步管道广播会阻塞 HTTP/持锁路径，且并发广播可能旧快照覆盖新快照

- **位置**：§4.2/§4.6 `state.changed()`、§4.7 `broadcast` 与 `write_lock`。
- **判定**：**拒绝当前条款（blocker）**。
- **问题与理由**：
  - `state.changed()` 在状态变更时直接 `bridge.broadcast(snapshot)`；而 §4.2 说所有修改在 `HubState` 锁内。若广播在锁内，一次慢管道写就让所有 API、sweeper、hook event 入队全部停住。反过来若先释放状态锁再写，两个请求线程可能分别拿到 seq 5 与 seq 6，却由 seq 6 先抢到 `write_lock`、seq 5 后写入，Hook 最终显示旧快照；`write_lock` 只互斥不保序。
  - `ThreadingHTTPServer` 每个 patch 线程同步等 `WriteFile`，背压直接从 Renderer/Hub 管道传回所有 Provider HTTP 线程，甚至 thread 堆积。这与“只发最新不积压”矛盾：实际上每个调用都占着写锁排队，并没有合并。
  - Hub 管道读线程执行 `on_hook_event` 需要状态锁；写线程若在状态锁内等管道对端读取，而 ShellHost UI 线程又等读取事件后的快照，可能形成跨层锁环。即使当前 WinRT 实现偶然不触发，也不能作为并发设计依赖。
- **必须修改（明确的锁与背压模型）**：
  - 拆出唯一的 `SnapshotBroadcaster` 线程与单槽邮箱。`HubState` 锁内只做：校验、修改模型、递增 `snapshot_seq`、构造不可变 snapshot 的深拷贝、把 `(seq, snapshot)` 写入/覆盖邮箱并 notify；**不序列化 JSON、不拿 bridge 锁、不写管道**，然后释放状态锁并正常返回 HTTP。
  - 邮箱只保留 `pending` 中 seq 最大的快照；较旧快照可被覆盖（快照是完整状态，丢弃中间帧无损最终状态）。广播线程每次取最新待发项，单线程串行序列化与写；若写入中的是 seq 5，期间产生 seq 6，写完后再发 seq 6。绝不出现 6 后发 5。
  - 桥接连接管理：接受线程只负责建立连接并交付给广播线程；广播线程独占写、另设读线程或 overlapped 收发；连接对象用引用计数/唯一所有权关闭，读 EOF 不与并发写同时关闭句柄（与 ARCH-13 合并实现）。新连接建立、旧连接断开、Hub 启动时都立即把当前最新快照写入邮箱。
  - 写失败只关闭该连接并等待重连，不改变 Hub 状态、不影响其他 API 线程；日志限频。锁序固定为 `HubState → (释放) → Broadcaster mailbox`；bridge 内任何路径不得反向获取 `HubState` 锁（`on_hook_event` 只在读出完整行、释放 bridge 锁后调用 Hub）。
  - 单测必须包含：慢/停读管道同时持续 patch/heartbeat，HTTP 仍及时返回；并发产生 seq 5..10 时 Hook 收到的 seq 严格递增；重连首帧是最新完整快照。
- **接受/拒绝理由**：拒绝，当前写法在负载下要么死锁/饥饿，要么乱序覆盖；单槽邮箱是最小且足够的修复。

### ARCH-05 — 64 KiB 管道行、256 KiB 解析上限和无限 Provider 数互相冲突，快照可被静默丢弃

- **位置**：§4.3 请求 256 KiB、§4.7 行上限 64 KiB、§5.1 解析器输入 256 KiB、§4.3 仅限制每 Provider 16 个 widget。
- **判定**：**拒绝当前条款（blocker）**。
- **问题与理由**：
  - Hub 广播快照没有总大小限制，Provider 数量也没有上限；16 widgets 只是每个 Provider 的上限。超过约一百多个 widget 后快照就可能超过 64 KiB，而 bridge 读取端的“单行≤64 KiB，超限丢弃到下一换行”会把整帧丢掉且只 log 一次。之后所有 UI 更新都不再显示，直到快照缩回；这是静默功能失效。
  - 同一协议一边说解析输入≤256 KiB，一边管道帧≤64 KiB，Hook 与 Hub没有共享常量；即使实际产品数据很大，也不能通过把帧丢掉了事。Hook 解析器上限高于传输上限没有意义，反而掩盖错配。
  - 只限每 Provider 时，token 持有者或一个失控 Agent 可发布很多 Provider，耗尽内存与管道；这同时是容量/DoS 问题，不能全靠“本地可信”。
- **必须修改（共享协议常量 + 服务端原子拒绝）**：
  - 在协议文档写唯一常量，例如 `MAX_PIPE_FRAME_BYTES = 262144`（含末尾 `\n`）、`MAX_HTTP_BODY_BYTES = 262144`、`MAX_PROVIDERS = 64`、`MAX_WIDGETS_PER_PROVIDER = 16`、`MAX_WIDGETS_TOTAL = 128`、`MAX_WIDGETS_VISIBLE_TOTAL = 128`。如果继续用换行分帧，两端读取缓冲区、Hub 序列化检查、Hook 解析器上限必须全部等于 `MAX_PIPE_FRAME_BYTES`；不允许出现 64 KiB/256 KiB 两个数。若改为 4 字节长度前缀，则同样固定最大帧长，不接受超大帧的部分读取。
  - publish 和 state patch 在提交前用规范化后的候选快照计算编码字节数；超过 `MAX_PIPE_FRAME_BYTES` 返回 422 `snapshot_too_large`，请求原子失败、不改变状态、不广播。Provider 数、总 widget 数、单 Provider widget 数超限分别返回 422 `provider_limit`、`widget_limit` 等，而非创建后再截断。
  - `MAX_WIDGETS_TOTAL` 下界要能容纳预期 E2E，同时给 UTF-8 多字节 label/detail 留余量；按最坏转义（引号/反斜杠）加总宽高，不要用平均字节数估算。补 262143/262144/262145 字节快照边界测试及多 Provider 总量测试。
  - 解析器遇到超长帧必须丢弃并记录带连接代次的单次日志，不得把半行交给 `on_hook_event`；Hub 写入前必须自检长度，保证“正常路径永远不产生超限帧”。
- **接受/拒绝理由**：拒绝，属于明确的协议上限不一致；可配置常量加原子校验即可修，不应在实现时再猜。

### ARCH-06 — Hook 跨线程裸 `this`、dispatcher 竞态和永久 `m_stop` 会带来 UAF/关不掉

- **位置**：§5.3 回调、§5.7 SetSite/析构、§5.5 绑定 lambda、§5.6 Consume。
- **判定**：**拒绝当前条款（blocker）**。
- **问题与理由**：
  - 计划让桥回调线程执行 `this->m_dispatcher.RunAsync([this] { ConsumeDeckOnUI(); })`。`RunAsync` 返回不等于 lambda 已执行；若 `SetSite(nullptr)`、COM 释放或宿主退出先发生，`WinControlBarHook` 可能已经析构，而队列里的 `[this]` 仍会解引用 `m_stop`/`m_dispatcher`。仅在 lambda 里检查 `m_stop` 不能阻止 UAF。
  - `m_dispatcher` 在 `OnVisualTreeChange` 写入、在桥线程读取；计划提到加 `m_deckDispatcherMutex` 是必要的，但还必须在锁内拷贝 `CoreDispatcher`、释放锁后再 `RunAsync`，不得持锁调用 WinRT。现有代码对 `m_dispatcher` 也非系统化加锁，不能直接把新线程接上去当已安全。
  - `SetSite(nullptr)` 和析构都把 `m_stop=true`，之后不再重置；若同一个 COM 对象重新 `SetSite(non-null)`，`EnsureDeckStarted` 永远不能正常重启。另一方面 `SetSite(nullptr)` 只把 `m_stop` 置 true，未定义如何排空已在 UI 队列里的旧绑定任务，以及旧回调到达时如何与新一轮绑定隔离。
  - `m_deckClient->Stop()` 若等待自己所在回调线程、或在 UI 线程同步等待桥线程随后试图 `RunAsync`，会产生退出死锁；当前 `Stop/析构` 的 join 关系未写清。
- **必须修改（生命周期状态机）**：
  - 把 Deck 的快照缓存、行/控件表、交互状态和桥客户端封装到独立的 `DeckUiSession`（`std::shared_ptr` 持有），session **不反向持有** `WinControlBarHook*`。Hook 只负责在 UI 线程把当前 `dispatcher`/控件树交给 session，并转发 Hook 启停。桥回调只捕获 `std::weak_ptr<DeckUiSession>`；提升成功后检查 session 的 `stopping/bindEpoch`，再在拷贝出的 dispatcher 上投递同样只捕获 weak session 的任务。任务永远不解引用裸 this。
  - `m_dispatcher` 用独立 mutex 保护；写入后拷贝；调用 `RunAsync` 不持任何 session/Hub 锁。任务执行时先检查 session 仍有效且 `bindEpoch` 等于投递时的值，否则直接返回；UI 线程是唯一可访问 XAML 行/控件对象的线程。
  - 用每次绑定独立的 `bindEpoch` 和 `stopping` 代替全局永久 `m_stop`。状态：`Unbound → Active(epoch)`（SetSite non-null 成功）→ `Stopping`（SetSite null/析构：禁止新投递、停止并 join 桥线程、唤醒等待，最后把 session 标 stopped）→ `Unbound/Closed`。若 COM 允许重新 SetSite(non-null)，创建新 session/epoch；旧 epoch 的排队任务只做 no-op。若决定只支持一次性绑定，必须明确拒绝第二次绑定并在测试中证明，不得保留“看似可重启但 m_stop 永久为 true”的代码。
  - 析构/`SetSite(nullptr)` 必须在释放 session 前停止桥并 join；不得在析构里再调用任何 UI/XAML 更新。若 UI 线程调用停用，不等待需要在 UI 线程执行的任务（避免自锁）；排队任务持有 session shared_ptr，因此对象存活到任务被丢弃为止。session 在 stopped 后清空 XAML 引用，避免把已销毁视觉树长期吊住。
  - 增加用 fake dispatcher 或 true 延迟队列的测试（二次 SetSite、停用后旧回调、析构竞态）；VM 里至少覆盖关闭/重开控制中心与宿主退出日志无 crash。
- **接受/拒绝理由**：拒绝，跨线程拥有权是 host 崩溃/UAF 的高风险来源，也是无法靠 try/catch 包住的错误；必须先用独立 session 生命周期解决。

### ARCH-07 — publish 清掉 revision 且无布局前置条件，旧 state patch 可污染新布局；请求重试没有幂等语义

- **位置**：§4.3 state patch、§4.4 publish、§6 SDK patch。
- **判定**：**拒绝当前条款（blocker）**。
- **问题与理由**：
  - `publish` 替换 manifest 时“清空旧事件与 `state_rev`”，而 patch 的 `revision` 只是“严格大于该 Provider 上次 state_rev”。旧布局上的一个在途 patch（rev=5）如果在新 publish 把 state_rev 归零后到达，满足 `5 > 0`，会被应用到新布局同名 widget 上；即使新布局语义已变，也会成功写入旧值。仅靠 SDK 自己一把锁不够，网络延迟、重试和外部 API 调用都可能造成该顺序。
  - `revision` 可选让并发写退化为最后到达者覆盖，且无法区分“同一 revision 的重复请求”和“冲突请求”。请求在服务端已应用但响应丢失后，SDK 重试可能撞到 stale；若不重试，又要猜是否成功。
  - `layout_revision` 只出现在 publish 响应和契约描述里，没有进入 state precondition 或事件，无法 fencing 旧布局。
- **必须修改（状态写协议）**：
  - publish 响应和 GET provider metadata 返回 `{leaseEpoch, layoutRevision, stateRev, eventEpoch, eventCursor}`（字段名可统一为 snake_case，但文档必须唯一）。每完成一次 manifest 替换 `layoutRevision += 1`、`stateRev = 0`；`layoutRevision` 在 Provider 记录生命周期内不复用。
  - state 请求体改为 `{layout_revision:int, revision:int, updates:{...}}`，两项均必填。`layout_revision` 不等于当前值 → 409 `stale_layout`；`revision < state_rev` → 409 `stale_revision`；`revision == state_rev` 且规范化 updates 与上次成功请求完全一致 → 返回上次的幂等成功结果（不重复广播/不改变状态）；`revision == state_rev` 但内容不同 → 409 `revision_conflict`；`revision > state_rev` 且校验通过 → 原子应用并记录该 revision 的规范化摘要与成功响应摘要（足够 v1 只记最近一次）。缺失或非正整数 → 422 `invalid_patch`。
  - state 成功后的广播快照同样带 `snapshotSeq`，并包含每个 widget 的 `layoutRev`（至少快照顶层为各 Provider 当前 layoutRevision）。Hook 发送事件时带生成该事件所用控件的 `layoutRev`；Hub 在 `on_hook_event` 中若与当前 Provider 的 layoutRevision 不符，丢弃该旧事件并广播当前快照，不得把旧布局的 commit 套到新布局。
  - publish 也需要明确的重复语义：相同 instance+epoch 对当前完全相同的规范化 manifest/初始值再次 publish → 200 no-op（不递增 layout、不清事件）；只有内容变化才递增 layout 并清事件。需要显式重置状态时用 state patch，而不是重复 publish。若传输层超时后无法确定 publish 是否成功，SDK 在重新发现后再走同一套 publish/patch 收敛，不盲目用旧 revision。
  - 实现和测试要覆盖“publish 与旧 state 并发，旧 state 永不生效”“同 revision 同体重放幂等、异体冲突”“重连后新 layout 必须升 revision”。这同时让 Hook 能拒绝旧布局的 UI 事件（配合 ARCH-09）。
- **接受/拒绝理由**：拒绝，当前 revision 只是裸序号，不绑定 manifest 生命周期，不能防 ABA/旧写覆盖；补 `layout_revision` 与幂等判断比在上层加更多锁可靠。

---

## 3. Major

### ARCH-08 — SDK 生命周期与重连：Hub 重启实际是新发现/新端口，不是同一个 URL 上的 404

- **位置**：§4.4 最后一句（404→后台重新 publish）与 §6（v1 不自动重新 publish）互相矛盾；§6 的线程、close 描述。
- **判定**：**拒绝当前节作为实现依据（major，必须重写）**。
- **问题与理由**：
  - Hub 重启通常换了随机端口与 token（若 token 每进程生成）；旧 SDK 的 base URL 会得到 connection refused，根本到不了 `404 provider_not_found`。只处理 404 不能恢复。`hub.json` 也可能在重启后才原子替换，SDK 必须重新 discover，并验证新的 `hubInstanceId`，不能继续用旧文件缓存。
  - 心跳线程与事件线程都可能发现会话失效，各自重试会重复 publish/抢 epoch、event cursor 错乱、回调重入。`close()` 在 stop 后最多 join 1 秒，但事件请求 socket timeout 是 `wait+5`（wait 最长 10，即 15 秒）；线程可在 close 返回后仍回调用户函数，甚至在 Provider 已 retire 后调用 patch。
  - 目前没有定义 `on_event` 抛异常、在回调里调用 `patch()`/`close()`、或事件线程收到 409 superseded 后的行为；`publish` 后启动守护线程的时序也会让第一次心跳/事件与主线程 publish/close 竞争。
- **必须修改**：
  - SDK 生命周期显式状态：`INIT → ONLINE → RECONNECTING → (ONLINE | SUPERSEDED/LOST) → CLOSED`。用一把生命周期锁和一个 `session_generation` 协调 heartbeat、events、publish/patch 与 close；404/连接错误/401 不是分别重试，而是由单一 leader 重新 `Hub.discover()`、`GET /v1/health` 校验 `hubInstanceId`，更新 base URL/token，再按新 state 的 epoch 重新 attach。
  - 为自动恢复保留 `_manifest` 与每个 widget 的完整 `_desired_state`（value/detail/enabled/visible）。新 Hub 无记录时用一次 publish 带完整当前值，随后恢复心跳/事件，不让 UI 先闪回发布初值；重新挂接失败则退避，超过 `SUPERSEDED` 不重试。若工期选择 v1 不自动恢复，必须将其写成明确非目标，删除 §4.4 的自动 republish 承诺，验收/README/skill 说明需要外部 supervisor 重启 Provider；不能像现在两边都写。
  - 每个 Provider 只允许一个事件消费循环和一个心跳线程，空闲不另起重复线程；events 的 `wait` 取 1–3 秒（不是 10 秒），HTTP 连接/读取设置有限超时，轮询断开用退避。`on_event` 在事件线程串行执行，异常只记录并继续；文档禁止回调长时间阻塞，回调内可调用 `patch`（不得递归 close）。
  - `close()` 与 `retire()` 分离且幂等：`retire()` 在当前 ONLINE epoch 发送成功后进入 CLOSED；`close()` 只关闭本地资源（上下文管理器默认不隐式 retire，除非显式参数）。close 在锁内置 CLOSED、唤醒等待、主动关闭当前 `http.client` 连接/socket，再 join 线程（join 超时应大于实际 socket 超时；若选择短 wait 则 3–5 秒足够）。任何用户回调在 close 返回后不得再执行；从事件线程调用 close 不得 join 自己，需明确 raise 或异步关闭。
  - `patch` 的 revision 分配与实际发送串行化（同一把发送锁内按 ARCH-07 构造/发送/记录结果，至少不能允许后一请求先发）；失败时保留 `_desired_state`，通过重新 attach 全量收敛。事件响应的 `cursor`/`eventEpoch` 由 SDK 保存，resync 通过 `on_resync` 应用。
  - 错误对象保留 `status/code/message/retry_after_ms/current_epoch` 等可操作字段，不把 `retryAfterMs` 丢弃成字符串。
- **接受/拒绝理由**：拒绝当前含混状态机。SDK 是 Agent 不写线程代码的前提，若它自己会“假在线/关后回调/重启全断”，整个体验目标不成立。

### ARCH-09 — Renderer 交互状态机缺键盘、结构重建与失焦提交；旧控件可能提交到新布局

- **位置**：§5.3 字段、§5.5 绑定、§5.6 更新、§5.7 重建。
- **判定**：**拒绝当前伪代码直接实现（major，需成状态机）**。
- **问题与理由**：
  - 现在只用 `dragging` 控制是否忽略远端回写。键盘方向键操作 Slider 时 `dragging=false`；用户刚按键发出 change，Provider 的旧状态 patch 或已排队快照（seq 更早）到达会把 slider 值覆盖回旧值，用户输入丢失。按下到松手之间是一次交互，但仅跟踪 pointer 不够。
  - `dirtyCommit` 在 §5.3/§5.5 中出现但流程没有完整使用；`LostFocus` 只在节流里有模糊描述；`Unloaded`、config 重建、页面关闭、SetSite nullptr、Provider 离线都没有定义是否提交/取消。键盘改值后一直保留焦点不提交，或关闭控制中心丢最后值，都会造成“后端没收到用户最终意图”。
  - 结构重建（sig 变化）可在拖动中直接 `RemoveDeckRowsOnUI()` 移除正在捕获指针的 Slider；旧 `DeckUiState` 弱引用失效/新控件重新绑定，提交可能丢失或发错。旧布局事件即使到达 Hub，当前协议没有携带 layout fence。
  - 当前 `suppressEvents` 布尔仅围绕 `slider.Value(def.value)`；必须保证设置期间不发送，且任何异常也恢复标志（用 RAII `applying_remote`）。仅靠 bool 不足以表达“正在交互”。
- **必须修改（每控件交互状态）**：
  - 用状态枚举 `IDLE | POINTER_ACTIVE | KEYBOARD_DIRTY | COMMIT_SENT` 代替零散 `dragging/dirtyCommit`；字段保留 `pendingValue/hasPending/lastSentValue/lastChangeSent/suppressEvents`。`POINTER_ACTIVE` 从 PointerPressed 到 PointerReleased/PointerCaptureLost，只处理该 Slider 的捕获；release 与 capture-lost 必须合并成幂等结束（第二个事件不再发第二遍 commit）。
  - `KEYBOARD_DIRTY` 是获得焦点后由用户键盘/滚轮等非程序改变触发；远端快照在 `POINTER_ACTIVE` 与 `KEYBOARD_DIRTY` 时不得改 value（detail/label/在线状态仍可更新）。`IDLE` 才应用远端 value。
  - 统一 `FinishInteraction(mode)`：若存在未发的 pending，先发送最终 change（可选，确保预览尾值），再发送恰好一次 commit（带当前值与该控件捕获的 `layoutRev`），状态回 `IDLE`。提交触发点至少包括：PointerReleased、PointerCaptureLost、LostFocus、Unloaded，以及“由配置/服务端移除该行之前”。若行因 Provider 离线、widget invisible 或 layoutRev 变化被移除，则**取消而不提交**（状态回 IDLE 并采用新快照），因为离线/新布局下提交旧定义是错误控制。SetSite(nullptr)/shutdown 在停止桥之前按“配置移除”路径处理。
  - 拖拽/键盘编辑中若快照改变布局 sig：只更新 detail/在线视觉，结构重建延后到交互结束并提交之后；若期间 widget 被删除或 layoutRev 改变，立即取消并重建。禁止在 `POINTER_ACTIVE` 中销毁正在捕获指针的旧 Slider。重建后保留焦点/键盘可访问性要写测试。
  - `SendEvent` 的 `change` 节流仍是每 33ms 最多一次；最后一次值不能在无后续事件时无限悬挂：用 UI Timer 或结束时 flush 兜底；仅靠下一次 ValueChanged 不够。`SendEvent` 格式加入 `layoutRev` 字段；Hub 按 ARCH-07 丢弃过期布局事件并回发快照。程序设置远端值使用 `suppressEvents` + try/finally，不把这一同步动作当用户事件。
  - 明确 `PointerCaptureLost` 也可能是正常 release 后发生，但不得重复提交；`PointerPressed` 时未真正改值就 release 是否提交由“值是否变化/是否曾 dirty”决定，避免单击产生无意义 commit。
- **接受/拒绝理由**：拒绝当前伪代码。滑块不是一次性按钮，必须把交互作为可取消/可提交的状态机；否则键盘与关闭路径的丢提交/幽灵提交是必然的。

### ARCH-10 — 数据模型语义不闭合：`detail` 自动/自定义、数值精度、序字段和输入字段归属

- **位置**：§4.2 Widget 字段、§4.3 校验、§6 Slider、§5.2 示例。
- **判定**：**拒绝当前细节（major，补成规范）**。
- **问题与理由**：
  - `detail` 缺省/空串自动 `format_value`，但 patch/值变化后何时自动重算、Provider 推来的字符串是否算自定义没有状态位。若 Provider 只 patch `value`，旧 detail 可能不刷新；若用户希望真正空 detail，又无法区分空串与自动格式。示例始终手推 detail，掩盖了通用 API 的问题。
  - 允许任意有限 `step`（可到 1e-300）与固定“最多 3 位小数去尾零”的格式化矛盾；量化后的值可能超过 3 位小数，JSON double 与 C++ double 对 round/格式化边界也未必一致。需要统一精度域，避免同一值 Hub 与 Hook 显示不同。
  - `Widget` 有 `order_index`，但 §4.3 没说明它从哪里输入、合法范围、是否允许重复；SDK 的 `Slider` 也没有对应字段。`instance` 又说可放对象、又说经 header 校验，未指定 publish 时究竟放 body 还是 header；实现者会各自发明。
- **必须修改**：
  - `detail` 引入明确模式（内部 `detail_mode:auto|custom`）。publish：字段省略或 `null` 为 auto，任何字符串（允许空串）为 custom。patch：字段省略=保持；`null`=恢复 auto；字符串=custom。auto 在每次 value 改变后由 Hub 按 value/unit 重算；响应与快照输出解析后的 `detail`（字符串）及 `detailAuto:boolean`（Hook 可忽略该布尔字段），不能把自动生成的 detail 反写成 custom。`format_value` 改按统一的毫单位定点或明确精度规则实现，不依赖二进制浮点 `round` 边界。
  - 数值域建议 v1 固定为千分位定点：`min/max/step/value` 都必须量化为 0.001 的整数倍，范围 ±1e6，`step >= 0.001`，Hub 用整数 milli 做比较/量化/格式化；输出 JSON number 时再转十进制小数。若不想固定精度，则必须规定“最多 3 位小数且 step/value 同精度”并拒绝更细 step（422 `invalid_step`）；不能一边收 1e-4 step 一边只格式 3 位。显示统一去负零。
  - 删除公开的 `order_index` 输入歧义：manifest 的 list 顺序即 `order_index`（服务端生成），快照可输出索引供调试；若确实要显式排序，则加入 `order:int` 校验，二选一，SDK 同步。Provider 的 `order` 仍按 -1000..1000，`title` 必填。
  - 把 `instance` 规范为所有 provider 请求的 header `X-WCB-Instance`（首次 publish 也带；body 不再重复），`X-WCB-Epoch` 在接管后的所有请求带；文档给出 publish/state/events/retire 的完整 JSON 请求/响应示例，不能只给路径表。
  - 所有显示文本（title/label/unit/detail/glyph）同时限制字符数与 UTF-8 字节数，拒绝 C0/C1 控制字符、换行、bidi 控制、未配对代理；label 不允许空串，detail 可为空 custom。未知请求字段严格 422（避免拼错静默忽略），快照未知字段可忽略以向前兼容。布尔绝不能当数字（计划已提到，保留并测试）。
- **接受/拒绝理由**：拒绝当前隐含语义。API 是给 Agent 的稳定契约，`detail` 和精度是日常最常用字段；如果这里靠示例约定，就不是真正通用。

### ARCH-11 — 只有单请求限额，缺少连接/Provider/轮询/速率等资源上限

- **位置**：§4.1/§4.3/§4.5/§4.8。
- **判定**：**拒绝当前资源模型（major，补限额）**。
- **问题与理由**：
  - `ThreadingHTTPServer` 默认每连接起线程，没有最大连接、accept/read 超时、活跃长轮询上限。一个本地失控脚本可以开大量长连接或只写一半 Content-Length 占线程；每 Provider 的 2048 事件队列 × 无限 Provider 也能堆内存。虽然 token 只在本机，但 Agent 写的 Provider 本身就可能 leak/失控，不能假设每个客户端都善意。
  - 只限 body≤256 KiB 不限制并发请求频率；state patch 可被忙循环刷，导致快照序列化/管道写放大。计划没有 `Provider` 数量、总 widget 数（ARCH-05 已给）、总轮询数、单 Provider 多 poll 的处理。
- **必须修改**：
  - 服务端在 `ThreadingHTTPServer` 外加连接信号量（如 128）与 `socket.settimeout`（读头/体、写响应分开，比如 5s；长轮询只允许等待参数上限 25s，不能占读头超时）。超出连接数立即 503/关闭，不排无限线程。或者用有界线程池并给长轮询单独配额；不要让长轮询占满后心跳永远得不到线程。
  - 全局 `MAX_PROVIDERS`、`MAX_WIDGETS_TOTAL`（见 ARCH-05）、每 Provider 同时 1 个活跃 poll（ARCH-02）、全局活跃 poll 上限（例如 32，超出 429 `too_many_polls` + Retry-After），单请求体上限、最大帧上限。超限错误码固定，不半更新。
  - 对认证写请求加简单的每 Provider 令牌桶作为保护（例如 burst 200、持续 60 req/s；窗口可按测试调整），429 带 `Retry-After`；SDK 对 429 退避，不自动重发无限循环。若首版不加频率限制，必须给出连接/队列上限足够和压力测试数字，不能完全不测。
  - 为 sweeper、轮询等待、日志和 event queue 都设上界；生产环境不允许 daemon 线程异常后无人回收。`health` 至少可观测 `providerCount/hookConnected/activePolls`，不泄露 token。
- **接受/拒绝理由**：拒绝当前无上限模型。这里不需要复杂认证，但必须有硬资源预算，否则“可编程控制面”很容易变成一两个坏 Provider 就拖垮整个 Hub。

### ARCH-12 — 发现文件、默认 state-dir、单实例锁与固定管道名跨会话冲突/可被抢注

- **位置**：§4.1 默认目录与 hub.json、§4.7 固定 `WinControlBar.Deck.v1`、§5.1 Hook 硬编码名字。
- **判定**：**拒绝当前命名/发现细节（major）**。
- **问题与理由**：
  - Hub 默认 `%LOCALAPPDATA%\WinControlBar`，而原始基线 Hook 已把这个目录用作 `config.json`、`hook.log`、`discovered_tiles.json` 的数据目录；Hub 再写 `hub.json`/`hub.log` 会混入同一目录，清理/权限/诊断互相干扰。至少应改为独立子目录（如 `%LOCALAPPDATA%\WinControlBarDeck\hub` 或 `...\WinControlBar\hub`）。
  - “由发现文件 pid 防重复”不足以防 PID 复用和启动竞态：两个 Hub 同时启动都可能看到旧文件并各自写 `hub.json`，后写者覆盖前者；旧文件的 pid 可能恰好被无关进程复用。SDK 只按文件存在连接也可能连到已死的端口或错误实例。
  - 固定全局 pipe 名 `\\.\pipe\WinControlBar.Deck.v1` 会让同一机器的多个 Windows 会话/用户共用同一个名字；RDP 多会话下可能连到另一会话的 Hub，至少会互相抢注。管道无认证/capability，先启动的本地进程可抢占该名字，Hook 会把假快照当控制面板，或监听 Provider 的 UI 事件。v1 可信任同用户进程，但不应信任其他会话/可抢注命名。
- **必须修改**：
  - 默认 Hub state dir 改为不与 Hook 数据目录混用的子目录，并文档明确 `%LOCALAPPDATA%` 下的 ACL 要求；测试不写真实目录。
  - Hub 在绑定端口前用独占锁文件/本地命名 mutex（名字由规范化 state-dir 的 hash 派生）取得单实例权，拿到锁后才读并替换 `hub.json`。`hub.json` 增加 `hubInstanceId`（随机 UUID）、`pid`、`sessionId`；health 无鉴权也返回 `hubInstanceId` 供 SDK 校验“端口确实是我发现的那个 Hub”。SDK 在发现、重连时都重新读文件并验证；读文件失败/health 不匹配要退避重试而不是信任旧缓存。
  - pipe 名按用户 SID/WTS 会话隔离，或由 Hub 启动时生成随机后缀写入仅本用户可读的 `bridge.json`，Hook 从同一目录读取（启动早期没有就重试）。至少不能固定跨会话全局名。若继续硬编码，必须用 `(user SID, sessionId)` 派生名称并在文档/测试证明隔离；Hook 和 Hub 使用同一推导函数。
  - 管道创建安全属性仅当前用户/系统/管理员可读写，并保留 `PIPE_REJECT_REMOTE_CLIENTS`；桥接首行可加短随机 token 验证 Hub/Hook 配对（如果 `bridge.json` 已提供随机名，可作为 capability）。这比让任何本机会话直接连接更稳。`--pipe-name` 仅用于测试，不能绕过会话隔离后成为生产默认。
- **接受/拒绝理由**：拒绝当前固定命名与 PID 判断。它们不是理论洁癖：默认目录已与现有 Hook 数据目录撞车，多个会话/重复启动都会产生可复现错误。

### ARCH-13 — 阻塞管道 I/O 不能用“关闭句柄”保证唤醒，连接句柄所有权也有竞态

- **位置**：§4.7 accept/read_loop/stop、§5.1 DeckBridgeClient 的 Peek/Write。
- **判定**：**拒绝当前阻塞 I/O 方案（major，必须写可取消模型）**。
- **问题与理由**：
  - `accept_loop` 阻塞在 `ConnectNamedPipeW`，`read_loop` 阻塞在同步 `ReadFile(4096)`，计划说“stop 时关闭监听句柄唤醒阻塞，线程有界 join”。Windows 上跨线程 `CloseHandle` 对同步阻塞中的管道句柄不保证使 ReadFile/ConnectNamedPipe 返回；writer 阻塞在 `WriteFile` 时更没有停止路径。最终可能 Hub Ctrl+C 卡住或测试超时。
  - `conn` 单一裸 HANDLE 被读线程、写线程和 stop 三方访问：读线程 EOF 后关闭句柄时，写线程可能刚在 `write_lock` 外拿到该句柄并调用 WriteFile；随后句柄值被复用会写到别的对象。计划只提到 `write_lock` 序列化 writer，没有定义 conn 生命周期。
  - Hook 客户端写失败会关句柄重连，但读线程可能同时阻塞/使用；同样需要明确的 stop 事件与句柄所有权。
- **必须修改**：
  - 服务端全部管道 I/O 改为 overlapped（`FILE_FLAG_OVERLAPPED`），每个连接用事件 + `WaitForMultipleObjects(stopEvent, ioEvent)`；停止时 `CancelIoEx(handle, &ov)` 再等待 I/O 完成、关闭句柄。或者至少用 `CancelSynchronousIo` 对保存的线程句柄取消阻塞并随后关闭；但不能只靠 CloseHandle。写端也必须可取消（overlapped write 或每次小块带超时）。
  - 连接对象用 `shared_ptr/refcount` 或状态机独占所有权：`accept` 创建 conn，读循环/写循环各持引用，EOF/写失败只标 broken 并通知另一侧，最后一个引用释放时才 CloseHandle。stop 先置 closing、唤醒/取消所有阻塞，再关闭 handle，join 有界。新连接只能在旧 conn 完全关闭后接受或按明确替换规则关闭旧连接，禁止同时两个写者。
  - 管道客户端读用 `PeekNamedPipe`+只在有数据时 `ReadFile(available)` 的路径可保留，但写/连接也必须有取消信号；回调线程不得在持锁时同步等待 UI。增加“客户端不读取导致 pipe 满”“连接在 ConnectNamedPipe 期间停止”“读线程阻塞时关闭 Hub”三个确定性测试，要求 2 秒内退出。
- **接受/拒绝理由**：拒绝当前“关句柄就会醒”的假前提。管道关闭路径是退出稳定性的基础，必须用可直接验证的取消原语。

### ARCH-14 — 测试与验收缺关键失败矩阵；工期没有决定门槛

- **位置**：§4.8、§8、§9.3、§10、§11。
- **判定**：**要求补充（major）**。
- **问题与理由**：
  - 现有测试点覆盖了正常 API 和基本长轮询，但没有为本次评审暴露的失败模式建断言：崩溃后新 instance 接管、旧 epoch 写被拒、长轮询不阻止离线、队列溢出仍交付最终 commit/reconcile、并发广播顺序与慢管道、帧上限、SetSite 二次绑定/延迟 UI 回调、键盘失焦/结构重建提交、旧 layout 事件被拒、Hub 重启 SDK 重发现、管道 stop 时阻塞取消。只按当前 §4.8 写完，代码会带 blocker 上线。
  - DoD 的“VM 截图与日志”没有把亮度共存、配置禁用再启用、拖动中重建、Hub 重启后 Provider 恢复纳入 E2E；这些是架构最容易坏的地方，不能只在主机单测里用假对象。
  - 工期上 VS Build Tools/Windows SDK 安装可能显著超过编码时间，当前计划把工具部署和 C++ 实现排在评审冻结后是合理的，但缺少“先冻结 API、先纵向闭环、再做可选重连/扩展”的门槛，容易在 VM 安装等待时并行改协议造成返工。
- **必须修改**：
  1. 把上述失败模式逐条加入测试表（每个测试至少覆盖一个 scenario，不放宽断言）。强调使用真实 socket/named pipe、可控慢客户端和 fake dispatcher，不只调内部函数。
  2. 增加跨语言 golden：Python 生成正常/转义/Unicode/非法/超限快照和事件，VM 内 C++ 测试解析/拒绝；Hook 事件 JSON 由 Hub 校验器读取；`format_value` 边界（负零、0.0005、最大值、单位空格）两端一致。
  3. VM E2E 至少加：亮度开启时 Deck 行不重叠，先删 Deck 再删 Brightness 后恢复；关闭并重启控制中心行不重复；拖动中 Provider 被强杀/恢复；config 禁用再启用；Hub 重启后按所选 SDK 策略恢复或明确报 lost；键盘方向键+失焦提交；Hub stop 在管道客户端卡住时仍退出。
  4. 实施顺序改为三个 gate：**G0 契约冻结**（ARCH-01..07 修改并复审）→ **G1 主机纵向**（Hub+SDK+fan 示例、全部状态机/并发/溢出测试绿）→ **G2 Renderer 与 VM E2E**（解析器先过 golden 再接 UI）。VM 工具安装可在 G0 后启动，但不得在 G0 前把 Provider 示例写死再倒逼协议。
- **接受/拒绝理由**：接受现有测试分层，但拒绝其覆盖范围和“全部已完成”的工期表达；补测试是关闭 blocker 的证据，不是可选项。

---

## 4. Minor（不阻塞进入实现，但建议本轮文档一并修）

### ARCH-15 — 行内排版与文案退化边界

- **位置**：§5.4 header Grid、detailText、离线文案。
- **判定**：建议修改（minor）。header 右侧 detail 最多 64 字符的 `Auto` 列可能把左侧 label 挤到不可见；建议 `detailText.MaxWidth` 占可用宽度约一半（或第 2 列 `MinWidth/MaxWidth` + TextTrimming）并测试超长 label/detail。`"Provider 离线"` 是硬编码中文，至少集中成常量并确保中文/英文系统均可读；glyph 载入失败时验证 `FontFamily` 与 fallback，不把空白图标当功能失败。

### ARCH-16 — Hub/Provider 日志无轮转

- **位置**：§4.1 `hub.log` 追加、§4.7 异常日志、§7.1 `--log`。
- **判定**：建议修改（minor）。长跑 Provider（周期 patch/重连/错误）可无限增长；Hub 日志改用有界轮转（可先用简单大小上限 + 重命名，或限制错误日志频率），Provider `--log` 也设上限/flush 说明。日志仍不写 token/Authorization/完整 body。

---

## 5. 对 PLAN §12 六个问题的直接回答

1. **分层/API 是否够让 Agent 零注入？** 分层正确；v1 只做 slider 是明确的范围限制，可接受。当前稳定 API 还缺会话接管、布局 revision、状态幂等、`detail` 模式与资源限额（ARCH-01/03/07/10/11），补完 Agent 才无需理解这些细节。
2. **轮询/租约/合并/并发的竞态？** 有：活性旁路（02）、丢 commit/隐藏 resync/改已消费队尾（03）、并发旧快照覆盖和持锁写（04）、Hub 重启实际重发现（08），不是只加线程锁能解决；需按事件契约和单线程广播模型重写。`layout_revision + leaseEpoch + state revision` 三者角色必须分开：分别 fence 布局、会话、单次 patch。
3. **Hook 行插入 LIFO 与亮度共存、XAML 线程/生命周期？** LIFO 思路与现有 `RemoveCustomUIOnUI` 顺序匹配，可保留，但仅为条件成立而非已被测试证明；真正阻塞的是跨线程 session 生命周期（06）、可取消桥 I/O（13）和交互状态机（09）。不要在拖动中重建行。
4. **C++ 解析/schema/拖动回推是否完整？过度设计？** 自写受限解析器方向可接受，不是过度设计，但需共享帧上限、UTF-8 校验、跨语言 golden（05/14）。schema 的 `<placeholder>` 不允许存在：publish/state/events 的版本、字段、错误码必须写成规范。拖动回推目前不完整（09）。
5. **VM 构建/官方宿主/vmtools/自动登录可控且不污染？** 隔离 clone、只替换 clone 内 Hook、ROOT 不动、临时自动登录关闭后删 clone 的方向正确；`vmtools` 与安装器失败要有界并记录，不要为此修改 ROOT/宿主机。构建前需冻结协议，VM 时间建议作为独立风险项跟踪，不能挤占并发/事件安全。
6. **测试矩阵是否足够？** 不够，至少需 ARCH-14 的失败矩阵、边界 golden 和 E2E 交错场景；先补测试设计再实现，避免实现后为了通过测试降低契约。

## 6. Verdict

**REJECT（当前不进入实现，不冻结 DRAFT-1）。**

进入实现的前提是：将 ARCH-01、02、03、04、05、06、07 全部按上述字段/状态机/并发模型改写，并至少复审这几项的修订（其余 major 必须在对应模块开工前关闭）。若 issue 关闭后 DRAFT-2 仍保留“不同 instance 无法在离线后接管”或“队列可丢弃唯一 commit”的任何路径，则应继续 REJECT，不能因为 VM 能跑通一次滑条演示就放行。
