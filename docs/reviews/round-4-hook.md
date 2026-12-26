# Round 4 定点签收复审：Hook / Renderer（DRAFT-4）

评审对象：`docs/PLAN.md` v0.4（DRAFT-4，冻结候选）全文，重点核对 `round-3-hook.md` 的 H-03 残窗、R3-01、R3-02、R3-03 及 arch/qa 注意项。本轮是计划签收，不是实现验收；仍无本轮源码可编译/运行。只新增本文件，未改源码、PLAN 或其他文件。

## 0. 最终裁决

**APPROVED TO IMPLEMENT（计划层面签收；附两条非阻断实现注记）。**

Round 3 的两项 blocker 与两项 major 的**技术契约已经关闭**：

- H-03：bridge I/O 线程直接观察全局 epoch，不再依赖旧 UI timer 存在；≤20 ms 主循环/退避分片自停，旧连接关闭后不重连。
- R3-01：`FinalizeInteraction` 明确先保存 dirty，`!dirty` 无条件清 pointerId/hasPending/await 并回 `Idle`；Released 同时清 pointerId；“按下不动释放→Idle→远端更新/再次拖动”成立。
- R3-02：`m_acceptEvents`/outbox 全由 `m_outMu` 保护；disconnect 同锁关接受、清队列、增代次；重连 hello 后首有效快照才同锁清残量并开放；Enqueue 只在同一锁内检查。原来的跨锁 TOCTOU 已闭合。
- R3-03：§5.7 三套 native tests 均为强制硬门，列出协议、bridge 与纯状态机具体 case，不再允许“if time”跳过。

批准进入实现不等于批准跳过验证：最终 DLL 编译、API 重载、native harness 实跑、ShellHost 真机拖动/重连/布局/UIA 仍是 G2/G3 的硬性关闭证据，不能由本文件代替。

---

## 1. Round 3 项逐项核对

| Round 3 项 | 状态 | 核对结论 |
|---|---|---|
| H-03 旧 epoch 无 timer 残窗 | **CLOSED（设计）** | §5.3 构造参数 `globalEpoch/myEpoch`，IoLoop 在连接、select、发送、退避分片直接比较原子 epoch；不依赖 timer，不碰 Hook/XAML。旧桥≤约20 ms（连接 select 最坏到150 ms 分片边界）自停关 socket，不再重连；未建 timer 的旧 Hook 本身无 host。旧 timer 主路径继续负责有 host 实例的清理。 |
| R3-01 无脏 `Finishing` 死锁 | **CLOSED** | §5.6 PointerReleased 清 pointerId 置 `Finishing`；Finalize 第1/2步先算 `dirty=commitDirty&&alive&&effective`，非脏清状态回 Idle、不发事件；第3步起才进入 Awaiting/发送。PointerPressed 只在 `Interaction==PointerActive` 时拒绝第二指针，Finishing/Keyboard/Awaiting 先按明确顺序收尾。 |
| R3-02 outbox TOCTOU | **CLOSED** | `m_acceptEvents` 只由 I/O 线程在 `m_outMu` 下置位/清位；disconnect 同锁 false+clear+`++m_connGen`；Enqueue 全程同锁检查；重连只在首有效快照且同连接代次下清残量后置 true。旧代事件没有“断线已清又被推入”的窗口。 |
| R3-03 native harness/未决措辞 | **CLOSED（强制门）** | §5.1、§5.7、§1 build 一致要求 protocol/bridge/state 三套均实编运行并归档，不备选、不替代；case 覆盖 R3-01/R3-02、Awaiting、抢占、取消、回滚、epoch 无 timer 自停。个别旧稿残留问号见 §3，不影响已定契约，但实现前宜清理。 |

Round 2 已关闭且本轮未回退的项目继续 CLOSED：H-01/H-02/H-04、P-01..06、X-01..03、U-01..04、J-01..03、B-01/B-03/B-04、NEW-01/02/04/06/07/08/09/10。U-05/U-06/B-02 仍是真机验证或编译风险，不是计划 blocker。

---

## 2. 修订条款的实现可行性核查

### 2.1 全局 epoch 自停（H-03）

`globalEpoch` 指向进程内静态 `s_activeHookEpoch`，生命周期覆盖所有 Hook/Client；`myEpoch` 是实例值。I/O 线程只需原子 load，不访问 COM 或 XAML，满足“纯 mailbox/自身”边界。关键路径闭合：

- 旧 Hook 已 `SetSite` 启动 bridge、从未创建 timer：新 `SetSite` 增加 epoch 后，旧 IoLoop 在退避分片或 select 下一轮看到不等，关闭自己的 socket、退出线程、清 linkUp，不重连；旧实例无 timer 即无 host，不残留行。
- 旧 Hook 已有 timer：旧 tick 在 ≤33 ms 内 `ShutdownDeckOnUI`，移除旧 host、停 timer、join 已停/将停的 client、释放票。即使旧 I/O 抢先观察到 Hub 关旧连接并进入退避，epoch 检查阻止再次连接。
- 旧 client 若正在非阻塞 connect 的150 ms select 分片，停止时延可能超过20 ms，但它在发 hello 前仍会检查 epoch；不会成为认证 active 与新连接互踢。文档的“≤20 ms”对这一小阶段略乐观，不影响安全结论。
- `EnqueueEvent` 还检查 epoch，旧 tick 清理前的残留 UI 事件不会被旧桥接受。

建议实现注意：I/O 线程 `WaitForSingleObject(stopEvent,250)` 的旧句（§5.3 最后一条）必须按新版“可被 epoch/stop 打断的 ≤20 ms 分片共250 ms”实现，不能保留整段250 ms 不可打断等待；否则自停上界会变成250 ms，虽仍不至于永久互踢，但不符合新契约。

### 2.2 交互状态机（R3-01）

逐条追踪：

1. 按下不动：Pressed → `PointerActive`，`commitDirty=false`；Released → `Finishing`，`pointerId=0`；下一 tick Finalize → `dirty=false` → `Interaction=Idle; hasPending=false; lastSentValid=false; await=0`，不发 change/commit。下一帧远端 `Idle` apply 正常；再按下时仅 `PointerActive` 才拒绝第二指针，因此可正常开始新拖动。
2. CaptureLost/Canceled 不脏：`Finishing` 且 pointerId=0；Finalize 同样回 Idle。通知捕获丢失之后到达的重复事件在 Idle 被忽略。
3. Finishing 期间最后 ValueChanged：表明确保持 `Finishing` 并设 `commitDirty=true`、更新 pending；下一 tick Finalize 读取最终 slider.Value，先发必要的 change 再 commit，随后 Awaiting。不会丢最终吸附值。
4. PointerPressed 抢占：
   - 旧 `Finishing`/`KeyboardDirty` 先 `FinalizeInteraction(now)`：脏则旧值 change/commit 入队并短暂置 Awaiting；不脏则回 Idle。随后新按下无条件覆盖为 `PointerActive`，清空本地账本/awaiting，旧 commit 已在 I/O/队列中，新交互优先。不会把新按下误当旧 Awaiting。
   - 旧 `AwaitingResponse` 直接取消等待进入 PointerActive，不等待旧确认；旧状态由新输入支配，符合 latest-wins。
   - 已 `PointerActive` 的第二指针忽略；释放后再来的另一接触可按新交互处理。
5. 键盘：ValueChanged 进入 KeyboardDirty，`lastInputTick` 更新；250 ms 无条件 finalize（`lastInputTick=0` 立即）；LostFocus 只在 KeyboardDirty 时加速。Cancel 对任何非 Idle 均回 Idle。
6. dirty Finalize：`finalM` 为当前夹紧后的 milli；进 Awaiting、awaitCommit=finalM；lastSentValid 在新按下已清，首次 change 必尝试发送；最终 change（pending 或 lastSent 无效/不同）后 commit；发送失败 Cancel 回 Idle，由权威快照恢复。

原 blocker 的“无脏值永不收尾”路径已被显式消除，且新增的 native state case 会直接覆盖。`lastSentValid=false?` 这类残留注释不影响此结论：无论实现选择清或保留，新按下已明确重置，离线取消后首个用户输入最多走 trailing flush。

### 2.3 outbox 同锁闭合（R3-02）

锁序可静态推理：

- Enqueue 获取 `m_outMu` → 读 `m_acceptEvents`/stop/epoch → 不合法直接返回；合法则 push → 释放。它不取 mailbox 锁。epoch/stop 为原子读。
- Disconnect（I/O owner）取 `m_outMu` → `m_acceptEvents=false; m_out.clear(); ++m_connGen` → 释放；之后只在 mailbox atomic 置 `linkUp=false`。Enqueue 若先拿到锁，推入后被随后的 clear 清掉；若后拿锁，看到 false 拒绝。两种线性化都无旧事件存活。
- 重连握手期 `m_acceptEvents=false`；hello 完整发送并收到首个合法快照后，I/O 线程在 `m_outMu` 下验证连接代次、再清一次队列（防御）、置 true；释放后才 `linkUp=true` 供 UI。事件只可能在 accept=true 后进入，且属于这个新连接。
- 任一发送/接收错误都会走同一 disconnect handler；owner 线程独占 socket，无跨线程关闭。

因此“断线清完后 UI 又推一笔、重连后误发”的窗口关闭。停止时 Enqueue 也因 stop/epoch 失败。`DeckEvent` 带 hubInstanceId/layoutRev/leaseEpoch 是额外防线。建议 bridge harness 按 §5.7 用可控 sink 命中“Enqueue 临界区被 disconnect 跟随”的线性化，不仅靠真实 socket 竞速。

### 2.4 native tests（R3-03）

§5.7 已把三套均列为强制，且 DoD build 要归档实跑结果；`deck_state_tests` 设计为不依赖 WinRT 的纯逻辑 sink/可控时钟，完全可在 VM 编译运行。所列 case 覆盖旧 blocker 与边界。测试是计划硬门，实际未跑/失败仍不能算 DoD；这一区分已写明。

---

## 3. 非阻断注记（实现时必须遵守）

### N4-01 [非阻断实现注记] “新 Build 前防御性按名删除旧 DeckHost”不应在旧 timer 仍持有恢复记录时抢跑

H-03 的主机制已足够：旧桥自停；旧 timer 有 host 时 ≤33 ms 自行 `RemoveDeckHostOnUI`，按保存的 L1/元素 expected 行/定义身份完整恢复并移除 host。§5.4 也声明防御性 `RemoveNamedChildrenFromGrid(currentL1,"WinControlBar_DeckHost")` 只是保险、不承担恢复责任。

但若新 Hook 的首次 Build 恰在旧 tick 之前执行，并且真的发现旧 host，则**直接按名字删子元素**会先拿走旧 host；随后新 Build 又对原生元素 `+1`，旧 timer 的 Remove 检查“当前行==旧 expected（原+1）”会失配而跳过恢复，旧 host 的 Auto RowDefinition 虽按身份删除，原生行可能停在多偏移一次的位置。窗口小（旧 tick≤33 ms），但这是可以从调度顺序推出的风险，不是编译问题。

**实现规则**：不要把裸按名删除作为无条件抢跑清理。可选任一：

- 最简单：去掉该防御删除，让旧 tick 完成完整 lease 撤销；H-03 已保证旧桥不互踢，短暂旧 host 由旧 tick 清除。
- 或在静态/共享注册表确认没有旧 epoch owner 仍持有 host 时才允许裸删；有旧 owner 时延后新 Build 到其清理完成。
- 或把旧 lease 的 L1/保存记录交给新实例做完整恢复，而不是只删 host 子项。

这属于实现注记，不改变本轮 APPROVED：按主机制正确实现即可，不要求重构计划；但 G3 重注入用例应覆盖“旧 tick 尚未运行、新 Build 先运行”的时序（可测试钩子延迟旧 tick）。

### N4-02 [editorial] 冻结稿仍残留少量旧问号/二选一措辞

例如 §5.3 “等待 stopEvent? Use select…/Wait250”、§5.4 “Release 票/析构 GetCurrentThreadId…?”、§5.5 “expected shifted value maybe / IndexOf or fallback / if old tree alive?”，§5.6 Cancel 的 `lastSentValid=false?`，§6 “maybe also no value / broadcast…?”。本轮核对的强制契约本身已经明确，但这些旧注记会降低冻结文档可执行性。实现前按以下唯一规则清理即可：

- 退避用 stopEvent 20 ms 分片，socket 已连接用 select 20 ms，不保留整段250 ms 不可打断等待。
- 票的释放只在 UI Shutdown 最外层；析构不 `Release this`，仅断言/防御记录。
- 元素恢复先验证 parent 与 expected；RowDefinition 用强引用 `IndexOf`，缺失即不改他人定义。
- Cancel 清 `lastSentValid=false`（选择确定值）；新按下已重置，不影响正确性。
- fan_sim change 不 patch value（“maybe”删除）；周期同值 patch 的广播由 Hub 实现/测试确认。

不影响 APPROVED 裁决。

---

## 4. 实施后的验证边界

以下均不是本轮计划 blocker，但在真实证据出来前保持“未验证”：

- MSVC 对 C++/WinRT `DispatcherTimer::Tick` 委托、`AddHandler` 各路由委托、`RowDefinition` 强引用 `IndexOf`、Slider 枚举、`from_chars<double>`、Ws2_32 链接的实际编译结果；batch 的 WCB_VSDEV/C:\BuildTools/vswhere 分支与 errorlevel。
- 真机上 PointerPressed/ValueChanged 的精确顺序（尤其按下滑块是否先触发 ValueChanged）、程序化 ValueChanged 是否同步、右键属性判定；若同步假设不成立按 §5.6 末注记以实测修正 suppress 窗口。
- ControlCenter 实际高度/滚动、亮度 on/off 共存、主题切换、UIA 可得性。
- 三套 native tests 实跑、真 Hub protocol 往返、真实物理拖动能产生至少一个 commit、强杀离线/新 instance 接管、重注入无互踢。

这些由 G1–G3 和最终 DoD 真实日志/截图/hash 关闭；不得以本轮批准替代或伪造。

## 5. 最终结论

**APPROVED TO IMPLEMENT。** DRAFT-4 对 Round 3 四项的修订成立，Hook/Renderer 设计契约可进入实现。保留 N4-01 作为实现级防线：旧 epoch 的 host 恢复由旧 timer 完整 lease 撤销完成，新 Build 不得用裸按名删除抢跑；N4-02 为文档清理。若实跑发现与计划假设不符，按既定“真实失败证据、不伪称 DoD”处理。
