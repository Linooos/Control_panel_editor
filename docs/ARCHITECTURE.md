# 架构与状态机

## 组件

1. **Renderer（`WinControlBar.Hook.dll`）**：寄生在应用注入的 Host 进程内，只订阅 Hub 快照。
   - `deck_protocol.*`：严格 UTF-8/RFC8259 子集解析器（拒重复 key、非法代理、非有限数、超深/超长/控制字符），milli 定点对齐与规范化校验，不抛异常跨边界。
   - `deck_bridge.*`：仅回环 TCP 客户端、hello 认证、快照读取与事件 outbox；单 I/O owner 线程持有全部 Winsock 对象。`DeckMailbox` 是纯数据 mailbox。I/O 线程直接观察全局 `s_activeHookEpoch`，旧 Hook 即使尚未建 UI timer 也会自停。
   - `hook_tap.cpp`：`DeckHost` 是 `L1Grid` 中插入的一行 `StackPanel`，内部每个快照可见控件一个 `Grid` 行。原生亮度/自定义项仍在自己的行；移除时恢复 L1 子元素 row/rowSpan 并删除自己的 `RowDefinition`。程序化写滑条均由 `DeckSuppressGuard` 抑制。
   - 一次性 `DispatcherTimer`（33ms）负责取 mailbox、应用快照、节流发送和推进状态机；timer ticket 额外持有一次 COM 引用，停表撤回调释放后才能析构，因此回调内不会访问悬空 `this`。

2. **Hub（`src/deckhub`）**：纯标准库 Python 3.10+。
   - HTTP：随机端口 `127.0.0.1:0`，Bearer token（每次启动随机 256-bit）；独立连接上限 64，超限直接 503。JSON body 上限 256 KiB。
   - `HubState`：`RLock + Condition` 保护全部权威状态，租约按 provider 单写；状态/事件/快照均有版本。
   - `BridgeServer`：独立 accept/reader/writer 线程。认证成功后原子替换 active 连接；旧连接随后 EOF 不会清掉新连接。最新快照广播 latest-wins，新认证连接立即收到当前快照。
   - 日志默认写 `hub.log`（约 1 MiB 轮转），也写 stderr；访问日志不含 header/token。

3. **SDK（`src/sdk/wcb`）**：显式禁用环境 HTTP 代理（`ProxyHandler({})`）。
   - 心跳 interval = `clamp(ttl/4, 0.1, 1.5)` 秒，事件 long-poll wait = `clamp(ttl/6, 0.05, 1.0)` 秒。
   - 每个 Provider 一个发送锁，覆盖“取 revision → HTTP → 记账”，避免并发 patch 踩 revision。
   - `already_claimed` 按 `retryAfterMs` 有界等待接管机会；`rate_limited` 对 state 最多重试 2 次；`poll_in_progress`/`too_many_polls` 瞬时退避。

## 关键状态

每个 provider 至少含：

| 字段 | 含义 |
|---|---|
| `instance` | Provider 进程实例随机 id；重启用新 id |
| `lease_epoch` | 每次新实例接管 +1；fencing token |
| `layout_revision` | manifest 变化 +1，重置 state rev、清 pending 事件 |
| `state_rev` | 最近一次成功 state 写入 revision |
| `event_epoch` | 一次 layout 生命周期内的 epoch，随布局变化递增 |
| `online/last_heartbeat` | 只有成功 publish/heartbeat 更新；sweeper 每 250ms 将过期者置 offline 并广播 |
| `pending_events` | 每 widget 一个 latest-wins 槽；poll 取走即清 |
| `poll_owner` | `(lease_epoch, token)`；接管时清除并 notify，旧 poll 无法清掉新 owner |

## Widget 交互状态机（v1 最终规则）

`Idle → PointerActive → Finishing → (dirty? AwaitingResponse → Idle)`

- **PointerPressed**：仅左键/触摸/笔主指针生效；已有 `PointerActive` 时忽略后续指针。若旧状态是 `Finishing` 或 `KeyboardDirty` 先 `Finalize` 旧交互，然后新按下无条件抢占（旧 commit 已入队，新输入优先）。新按下清 `commitDirty/hasPending/lastSentValid`，所以点击不移动不会产生幽灵事件。
- **ValueChanged**：仅来自真实用户输入；置 `dirty`，Idle/Awaiting 都进入 `KeyboardDirty`。Active/Finishing 保持原状态。首个 change 立即发（最多 30Hz leading），随后 33ms 内 trailing 合并。
- **PointerReleased/CaptureLost/Canceled**：进入 `Finishing`；下一个 timer tick 读取最终值。
- **Finalize**：先保存 `dirty = commitDirty && effective` 并清 `pointerId`。不 dirty 则无条件回 Idle 并清 pending/await（关闭按下不动卡死）。Dirty 则依次发最终 change（如需要）和 commit，进入 `AwaitingResponse`，`awaitUntil=now+500ms`。发送失败取消回 Idle，由下一份权威快照恢复。
- **KeyboardDirty**：最后输入后 250ms，或 `LostFocus` 立即 Finalize。
- **远端快照**：仅在 Idle 应用 value；Awaiting 时只有权威 value 等于 `awaitCommitMilli` 才确认并应用；其他状态只更新 `def/detail/enabled/online`，不写 slider。禁用/离线或布局重建取消所有非 Idle 状态。
- **Awaiting 超时**：用 `def.value`（最近权威值）抑制写回并回 Idle，保证不卡死且不向 Provider 重发事件。

这是 at-most-once、best-effort 的 UI 协议；对硬件有不可逆/高风险操作的 Provider 必须自行二次确认，不能把一次 commit 当作可靠事务。

## 渲染布局细节

几何优先匹配同一 `SlidersGroup` 中原生滑条：继承其 `Style`、`Padding`、`Foreground` 和宽度；左列图标 glyph，右侧内容区与原生滑条 X 对齐。标题行 `Grid` 两列：`*` 标签 + `Auto` detail（右对齐、Opacity 0.72、最多 55% 宽度、单行省略）。行高 ≥54，行禁用时 Opacity 0.5。

Automation IDs：滑条 `WinControlBar.Widget.<provider>.<widget>`；detail `WinControlBar.Detail.<provider>.<widget>`。事件直接挂在滑条上：`ValueChanged`、`PointerPressed`、`PointerReleased`、`PointerCaptureLost`、`PointerCanceled`、`LostFocus`。
