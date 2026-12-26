# Round 2 复审：Hook / Renderer（DRAFT-2）

评审对象：`docs/PLAN.md` v0.2（DRAFT-2），重点为 §2、§5、§6、§9 全文，并对照 `docs/PLAN-v0.1.md`、`docs/reviews/round-1-hook.md` 与 `docs/reviews/round-1-resolution.md`。仍以 24H2 原始基线 `hook_tap.cpp` 等为基线；本轮没有实现代码可审，以下判断针对计划契约本身。

限制不变：宿主机没有完成本轮真实编译/运行，**“可编译/API 正确/事件顺序正确”仍不是已验证事实**。本轮只新增本文件，未改源码、PLAN、脚本或其他评审。

分级沿用 Round 1：**blocker** 必须冻结前改设计；**major** 实现前必须解决的正确性/可靠性缺口；**minor** 可随实现修正。

## 0. 结论

**Verdict：方向明显更可行，但 DRAFT-2 仍有条件不满足，不建议原样冻结。**

- 放弃同步命名管道、改 loopback TCP + 随机端口 + `bridgeToken` 是合理简化；Winsock 单 owner `IoLoop`、纯数据 `DeckMailbox`、UI `DispatcherTimer`、单 `DeckHost`、结构化 layout、严格 typed JSON、native protocol tests 的主干都成立。
- 但仍有 **3 个 blocker**：**H-03 尚未关闭且升级为 blocker**（旧 epoch 的桥/timer/旧 host 未撤销，能与新 Hook 在 Hub“单连接替换”下形成永久重连抖动）；**NEW-01 发现文件路径写错**（默认实现必然找不到 `bridge.json`）；**NEW-02 timer 仍以裸 `this` 注册且非 UI 线程拆除只“通常”成立**，H-01 只修了一半。
- 交互状态机已从草稿变为可编码设计，但 timeout 回退有真实的 generation 捕获竞态，`CancelInteraction` 也没有把所有非 Idle 状态收回；在修正 NEW-03..06 前不能把“关闭 U-01..04”当成事实。
- 明确 at-most-once、模拟后端、不做真实硬件提交保证，是 v1 可接受的范围收缩；真实硬件不能继承这一语义。

---

## 1. Round 1 逐项处置核对

状态只取 **CLOSED / PARTIAL / OPEN**。CLOSED 表示该项在原评审范围内已由 DRAFT-2 的契约解决；不表示代码已编译验证。

| 旧项 | 状态 | 核对依据 / 残留 |
|---|---|---|
| H-01 裸 `this` 生命周期 | **PARTIAL** | 桥线程确实只持 `shared_ptr<DeckMailbox>`/自身，改革正确；但 UI `DispatcherTimer::Tick` 仍捕获裸 `this`，且拆除只在“在 UI 线程（通常）”时停 timer，见 NEW-02 |
| H-02 dispatcher 数据竞争/启动依赖 | **CLOSED**（Deck 路径） | Deck 无后台读 dispatcher、无后台 `RunAsync`；桥在 `SetSite` 成功后可立即启动。原始基线既有 watcher 竞争仍在，但不是 DRAFT-2 新增路径 |
| H-03 epoch / `m_stop` / 旧桥 | **OPEN → blocker** | “不支持同一对象复用”解决了 `m_stop` 复位，却没解决旧 COM 对象仍活着时的旧 client/timer/host；与 Hub“新连接替换旧连接”组合会 thrash，见 §2.1 |
| H-04 `m_config` 竞争 | **CLOSED（Deck 新路径）** | §6.3 用原子 `g_clampEnabled`，Deck timer/消费不读 `m_config`；原始基线 watcher/UI 自有竞争保留为已知非新增风险。实现时 `g_clampEnabled` 必须是唯一 enabled 镜像，不能又在 Tick 读 `m_config` |
| P-01 管道句柄/Stop | **CLOSED（机制替换）** | 不再有 HANDLE 跨线程关闭；TCP socket 只在 Winsock owner 线程创建/关闭，UI 不入阻塞 I/O。新协议问题另列 NEW-03/07 |
| P-02 UI 线程同步写 | **CLOSED** | `EnqueueEvent` 只进有界 outbox；I/O 线程发送。需保证 `EnqueueEvent` 也不做文件/日志 I/O |
| P-03 帧/总量上限 | **CLOSED** | `MAX_FRAME_BYTES=262144` 两端统一；总 widget≤64、Provider≤32、字段字节/码点上限；Hub 超限不截断，Hook 超限 discard-until-newline。64KiB 缓冲歧义随 pipe 消失 |
| P-04 固定管道认证/信任边界 | **CLOSED（声明模型内）** | 随机端口+256-bit token+首行 hello 防冒充服务端/伪造客户端，同用户信任边界写明。新连接“先踢旧再验 token”是 NEW-10 的本地 DoS 小问题 |
| P-05 at-most-once / 丢 commit | **CLOSED（作为显式限制）** | §3.4 明确不重试、无 ack，真实硬件不属 v1；UI 以权威回推或超时回退保证显示最终一致。注意实现 bug 由 NEW-03/04 跟踪，不能把“允许丢”误读为“可在回滚后补发旧 commit” |
| P-06 轮询/连接活性 | **CLOSED** | 20 ms select/stop 轮询+EOF 检测；无独立应用心跳可接受为本地 v1 minor 限制 |
| X-01 row/rowspan 恢复 | **CLOSED（设计）** | 单 `StackPanel host` 占一条 Auto RowDefinition，只做一次偏移；子控件更新不再动原生行。实现仍有 `InsertAt(Size)`/类型笔误等编译期确认点，见 §4 |
| X-02 活性/亮度基线 | **PARTIAL** | 挂载检查、先本地建后挂树、修亮度 Append/脱离恢复都有了；但“host 不在原 parent 就完全不恢复”把外部摘掉 host 误当整树替换，见 NEW-06 |
| X-03 同名/布局签名 | **CLOSED** | host 唯一名、row 带索引名；结构化逐字段比较，不拼字符串 |
| U-01 trailing/键盘提交/发送账本 | **CLOSED（主契约）** | UI timer 同时做 trailing flush，键盘 250 ms 空闲 commit、`LostFocus` 加速，显式 `commitDirty`，远端 apply 不改发送账本；边界状态见 U-02/U-03 和 NEW-05 |
| U-02 handledEventsToo/延后 finalize | **PARTIAL** | 全部路由事件用 `AddHandler(...,true)`、释放只置 `Finishing`、下一 tick 再读最终值，方向正确；`ValueChanged` 在 `Finishing` 时如何迁移未定义，多点/右键判定仍含糊，见 NEW-05 |
| U-03 乐观值回滚/权威确认 | **PARTIAL** | 500 ms timeout 回退到 `st->def.value` 的设计能解决“真实值等于旧值不广播”的永久卡值；`awaitStartGen` 在发送后才取，快速回推会被漏认，且“任意新快照”不等于 commit 的权威响应，见 NEW-04 |
| U-04 范围设置/suppress RAII | **CLOSED** | `ConfigureRange` 先扩界再精确设范围/步进/值；`SuppressGuard` 保存旧值恢复，异常安全；范围变化一并抑制 |
| U-05 竖向布局 | **PARTIAL** | 明确列为真机风险，结论诚实；但 v1 E2E 仅单控件且亮度关闭（§1 末、§6.5），多行/亮度共存/小窗仍可能裁切，只能以 VM 结果关闭 |
| U-06 主题/header/文案 | **PARTIAL** | detail 列 MaxWidth 55%、trim、唯一 AutomationId、结构化布局已补；运行时主题切换复制前景仍写“开发中实测”，非阻塞但未闭环 |
| J-01 严格语法/UTF-8/代理 | **CLOSED（设计）** | RFC8259 子集、严格 UTF-8、代理配对、NUL/控制字符、重复 key、严格 SkipValue、深度/帧上限均写明；以 native tests 证实 |
| J-02 locale/有限数/溢出/输出 | **PARTIAL** | 解析端 from_chars/C locale、整数溢出、非有限处理已明确；§6.2 仍允许 `snprintf("%.3f")` 输出事件值，未锁定 C locale/舍入，见 §3 J-02 |
| J-03 schema/整帧原子/降级 | **CLOSED（设计）** | 整帧原子拒绝、保持旧 latest/gen；根/widget 字段、重复 key、未知 type、总量上限确定；忽略 `detailAuto` 明确 |
| B-01 VS 路径/构建入口 | **CLOSED（设计）** | `WCB_VSDEV`→`C:\BuildTools`→vswhere/原路径；工具链已确认在 C:\BuildTools。仍需 G2 实际编译确认 batch 的 errorlevel/引号 |
| B-02 编译/API 坑清单 | **PARTIAL（待编译）** | 显式 include、hstring、委托/AddHandler、GridLength 注意已写进计划/处置；真实 SDK 编译是唯一关闭证据 |
| B-03 Hook 侧真实编译测试 | **PARTIAL** | protocol native tests 已列必需；bridge harness 仍写“maybe/could skip”，不足以捕获本轮 NEW-03..07。见 §5 |
| B-04 日志/异常隔离 | **CLOSED（设计）** | 解析失败限频、不热路径写盘、线程 loop catch、Hub log 轮转已有；实现须确保 hello/token 不进日志（见 NEW-09） |

---

## 2. 仍然阻断或只部分关闭的旧项

### H-03 [OPEN，升级为 blocker] 旧 epoch 的 client/timer/host 没有被撤销，Hub 单连接替换会形成重连抖动

DRAFT-2 §6.3 只规定“一次性附着，不支持同一对象 detach 后 attach；`SetSite(null)` 后不再启动”，但没有规定**新 Hook epoch 建立时，仍存活的旧 Hook 实例怎么停**。原始基线 `s_activeHookEpoch` 的存在本身就说明旧实例可能晚于新实例释放（`hook_tap.cpp:481,610-612,665`）。新设计下旧实例仍有：

1. `DeckBridgeClient` I/O 线程与旧 TCP 连接；
2. 33 ms `DispatcherTimer`；
3. 已挂到可视树的旧 `WinControlBar_DeckHost`。

旧 timer 的 Tick 因 epoch 不匹配直接 return，不会停 timer/client，也不会移除旧 host。假设新 active Hook 已连接，旧 client 因 Hub 新连接替换而 EOF，250 ms 后退避重连；Hub §5 的策略是“新连接若已有旧连接先关闭旧（新连接替换）”，于是旧 client 把新 active 连接踢掉；新 active 又是“新连接”，再把旧踢掉……两个同 token 的客户端可无限互踢，每个 active 连接维持不到几百毫秒，UI 反复清行/重建，Hub `hookConnected` 抖动。若旧 `SetSite(nullptr)` 只是 detach 而未销毁/XAML 树未清，旧 host 还会与新 host 重叠，出现两个“风扇”行。

**修复（blocker）**：

- 用静态 mutex 保护的活动 Deck 注册表保存旧实例的 `shared_ptr<DeckControl>`/weak 句柄；新 `m_myEpoch` 发布成功时对所有旧成员执行线程安全的 `RequestStop()`（atomic flag + event），旧 IoLoop 退出、旧 timer 下一次 Tick 自停。不要从新线程直接碰旧 XAML。
- `SetSite(nullptr)` 若仍在同一 UI/公寓，必须先停 Tick、令所有 state dead、从 L1 移除 host（必要时通过 dispatcher 同步/排队并保活对象直到完成）；不能假定宿主一定会销毁控制中心树而把残留留给下一次 Hook。
- 新 Hook 首次在 L1 挂载前可清理由旧版本留下的唯一命名 `WinControlBar_DeckHost`，作为防御性恢复；转义重注入 E2E 必须验证 PID 不变时旧 host 不残留、无重连抖动。
- 服务端可记录连接代次只用于防误清，不应靠“最后连接获胜”代替客户端撤销旧 epoch。

### H-01 [PARTIAL] / NEW-02 [blocker] `DispatcherTimer::Tick` 仍以裸 `this` 长期注册，拆除线程未保证

桥→Hook 的 UAF 路径已消除，这部分值得肯定。但 §6.3 写 `Tick({this,&WinControlBarHook::OnDeckTick})`，又写 `SetSite(nullptr)`“若在 UI 线程（通常）先 StopDeckTimerOnUI”，析构“停 timer（若同公寓可）”。这不满足生命周期证明：

- `SetSite(nullptr)` 是 COM 回调，不保证在 ShellHost UI 线程/同一公寓调用；销毁可能由最后一个 COM 引用在别的线程 `Release` 触发。
- `DispatcherTimer` 运行时由 dispatcher 持有；仅释放成员包装或在线程外调用 `Stop` 不保证停掉/撤销已登记的 Tick。Tick 委托持有裸 `this`，对象删掉后下一次 33 ms tick 即 UAF。
- 即使 timer 停了，旧 host 仍挂在树时，其鼠标/焦点 handler 也可能在拆除期间执行。计划说“进程内非常驻销毁风险与原始基线一致”，但原始基线是既有技术债，不能作为新增永久 timer 的关闭证据。

**修复建议（任选一种，写进计划契约）**：

1. **生命周期引用**：timer 的存在本身对 Hook 持有一个明确的强引用（如 `AddRef` 的 RAII 票，Tick 自停在 UI 线程时 `Release`）；`SetSite(nullptr)` 仅置 `m_stop`/发出停止请求，让 UI 线程 Tick 观察到后 `Stop`、撤 token、释放票。对象在 timer 活跃期间不可能析构。需避免外部 ref 与“票”形成永久泄漏，并处理 dispatcher 已关闭不再 Tick 的进程退出场景。
2. **弱令牌子对象**：把 timer/Deck UI 状态放到独立的 UI-thread pump，Tick 只捕获 `weak_ptr`/agile 令牌，不捕获 Hook；Hook 析构使令牌失效，Tick 无操作并自停。任何持有裸 owner 的回调仍需 UI 线程串行销毁。

无论哪种，都必须把“停 timer、撤 token、清 states、移除/失效控件”绑定到**可保证执行的 UI 线程拆除协议**，而不是 `if (在 UI 线程)`。这一项解决前 H-01 不能标 CLOSED。

---

## 3. 新问题

### NEW-01 [blocker] `bridge.json` 的写入目录与 Hook 读取目录不一致，默认部署找不到桥

- §4：Hub 默认 `--state-dir %LOCALAPPDATA%\WinControlBarDeck\hub`，`hub.json` 与 `bridge.json` 都在 state-dir；§7 的 `Hub.discover` 也读 `...\WinControlBarDeck\hub\hub.json`。
- §5/§6.2：Hook 明确读 `%LOCALAPPDATA%\WinControlBarDeck\bridge.json`，少了 `\hub`。§6.2 又对 fallback 写“g_dataDir parent?”。

按两处字面实现，Hook 永远找不到 Hub 写出的文件，`linkUp` 永远 false，E2E initial 必失败。此外 v0.1 的 E2E 用 `--state-dir C:\WCB\runtime`，若继续自定义目录，固定路径的 Hook 也不会知道新地址。

**修复**：定义单一常量/单一文档事实源，例如 Hub 默认在 `%LOCALAPPDATA%\WinControlBarDeck\hub\bridge.json`，Hook 读同一完整路径；删除 fallback 问号。E2E 若要自定义 state-dir，必须同时提供受控的测试注入方式（环境变量/配置文件路径参数）或让 E2E 使用默认目录。native harness 可显式传路径，不应靠猜 `g_dataDir parent`。在 §9 加“Hook 读到的 bridge.json 与 Hub 写出的绝对路径一致”的构建/E2E断言。

### NEW-03 [major] 断线后 outbox 未清，重连会把已取消/已回滚的旧事件当新指令发送

§6.2 只说错误时关闭 socket、清残帧/hello 状态，没有说清 `m_out` 或给它标记连接代次；并且重连时把 hello“插到 outbox 头部”，已有事件还在后面。

失效序列：用户松手，commit(v) 已 `EnqueueEvent`；I/O 线程发送前遇到断线（或事件排在 outbox 尾部），`linkUp=false`；UI 下一 tick 清行/取消交互，用户看到控件消失或回退；250 ms 后重连，hello 成功，旧 commit(v) 被补发。若 Hub 模型未重启、`layoutRev/leaseEpoch` 仍匹配，Hub 会合法接受这条来自已取消交互的提交，后端被写了一个 UI 已回滚的值。at-most-once 只允许“丢”，不允许“延迟到取消之后才生效”。

**修复**：连接断开时在 `m_outMu` 下清空非 hello 的旧连接事件；`EnqueueEvent` 在未连接/hello 未完成时直接拒绝（返回 false），或每事件带 `connectionGeneration`，hello 完成前/旧代次一律丢。重连只发 hello，再由成功后的新 UI 交互产生事件；不要将旧队列与 hello 混在同一 `deque<DeckEvent>`。用 bridge harness 测“发送前断线→重连不得收到旧 commit”。

### NEW-04 [major] `awaitStartGen` 在发送之后才取，快速权威回推会被当作“旧 generation”导致误回滚

§6.7 tick ①顺序是：Send change/commit → 进入 `AwaitingResponse` → `awaitStartGen=box.generation`。I/O 线程与 UI 线程并发，发送实际是入队，但 IoLoop 可能在 UI 线程赋值前就发出事件；Hub 广播、IoLoop 收到并 `PublishSnapshot` 后 `box.generation` 已递增。于是 `awaitStartGen` 记到的是**包含这次权威响应**的 generation。之后 Consume 看到快照的 generation 等于而非大于 `awaitStartGen`，不会清 awaiting；等到 `awaitUntil`，条件 `generation<=awaitStartGen` 成立，反而把滑块恢复为旧的 `st->def.value`。真实窗口很小，但属于可复现的并发边界（UI 抢占/调试器/慢 Provider 不消除它）。

**修复**：在真正 `EnqueueEvent` 之前锁 mailbox 读取 `sentAtGen`（或直接捕获单调连接/模型序号），把 `awaitStartGen` 预先设为该下界；之后任何新 Publish 的 generation 必大于它。状态转换顺序：`Interaction=AwaitingResponse; awaitStartGen=ReadGen(); awaitUntil=now+500; Enqueue(change...); Enqueue(commit...)`。或者让 Hub 回显被接受的 `seq`/ack，按目标 seq 匹配；v1 无 ack 时至少不能发送后才取基线。补充确定性测试：注入“入队即同步到达响应”的假 sink。

另一个语义弱点：当前把**任意**新快照 generation（可能是其他 widget 的更新或旧 change 的 preview）当成 commit 的权威完成并清 awaiting。它会临时把新交互的值改回旧权威值，再由后续真实 commit 快照纠正；正常本地 TCP 可接受，但应写清“不是 ack，只是任一后续权威快照”。更稳妥是按 widget 比较该快照里的权和/或仅在 commit 之后从 UI 视角出现的快照清 awaiting。

### NEW-05 [major] 状态机边界迁移不完整：`CancelInteraction` 不回 Idle，`Finishing` 遇 ValueChanged、Awaiting 遇按下、多点未定义

§6.7 已大幅改善，但按表直接实现会出现状态卡住或延迟：

1. `CancelInteraction` 仅对 `PointerActive/Finishing` 置 Idle，却先行清 `commitDirty/pending/awaiting`。若离线/禁用发生在 `KeyboardDirty` 或 `AwaitingResponse`，Interaction 可能仍停在原枚举；slider 重新启用后，远端 apply 只接受 Idle/Awaiting（且 Awaiting 需新快照），键盘分支又见 `commitDirty=false` 可能永不收尾，控件不再响应。**修复：任何非 Idle 状态取消时都无条件 `Interaction=Idle`，清 pointerId、pending、awaiting、commitDirty。**
2. `ValueChanged` 规则只说“PointerActive 保持；否则 KeyboardDirty”。若最终一次 ValueChanged 在 `PointerReleased` 之后、`Finishing` 期间到达（这正是延后 finalize 要防的情况），按字面会把状态改成 KeyboardDirty，丢掉“下一 tick 立即 finalize”的承诺；若保留 Finishing，则必须明确仍更新 pending/commitDirty。建议：`PointerActive||Finishing` 时保持原状态并更新值账本；Idle/KeyboardDirty/Awaiting 时进入/保持 KeyboardDirty 并取消 awaiting。
3. `PointerPressed` 在 `AwaitingResponse` 时没有显式迁移；应取消旧 awaiting、清 hasPending，进入 PointerActive。`PointerActive` 时第二次 pointer 按下应忽略（只跟踪首个活动 pointer），`CaptureLost` 也应校验 pointer（若事件参数可用）或至少不接受非活动 pointer 的取消；否则双指/笔可提前提交。
4. 右键/主键判定写“至少忽略鼠标右键 `PointerDeviceType` 或 `PointerUpdateKind`? 简化认所有非右键”仍是开放问题：PointerDeviceType 只说明 mouse/pen/touch，不说明哪一个键；需按 `PointerPointProperties::IsLeftButtonPressed`/PointerUpdateKind 明确，对 touch/pen 用主接触。不要用 `PointerPressed` 无条件开始拖动。
5. `LostFocus` 在 Finishing/Awaiting 无动作可以；但若 KeyboardDirty 被禁用取消后仍触发，必须先看 `Interaction==Idle`/alive/有效代次，不能把 lastInputTick=0 当提交请求。

这些不需要新增协议，但应在状态转换表用“当前状态 × 事件 → 新状态/动作”完整列出，而不是部分条件句。C++ 实现后由 native 纯逻辑状态机测试（把发送函数 mock 掉）可在不进 ShellHost 的情况下验证，强烈建议。

### NEW-06 [major] `RemoveDeckHostOnUI` 把“host 被摘掉但旧 L1 仍在”误判为整树替换，偏移和 RowDefinition 泄漏

§6.5 规定：若 host `parent!=m_deckHostParent` 就“不修改旧/新树其它元素，仅释放引用”。但如果外部只移除了 host（例如宿主重建该子项、其它 overlay 重排）而保存的 `L1Grid` 仍是当前树、原生子元素仍是当时 `+1` 后的行号：此时不恢复 → 原生控件永久下移一行，Auto RowDefinition 残留；随后重建再插 host，行列布局继续恶化。反过来，整棵 L1 被替换时确实不该盲改旧树/新树。

**修复**：拆除前先判定当前树归属：

- 若当前 `FindNamedElement("L1Grid")` 仍等于保存的 `m_deckHostParent`，或保存的 parent 本身仍挂在当前可视树：即使 host 已被摘，也要按记录恢复仍 `parent==saved L1` 的子元素 `r/span`，并删除仍由本 lease 持有的那条定义（核对该索引处定义身份或至少校验 `sgFe` 行仍为预期偏移）。
- 只有保存的 L1 已不再是当前树/自身已脱离时，才仅清理旧引用，不改新树。保存的 RowDefinition 对象可强引用做身份比较，避免索引被外部插删后误删。
- Build 时对 `at==RowDefinitions().Size()` 的 `InsertAt(Size)` 合法性作编译/运行验证；不合法则 `Append`，并记录实际索引。`at>Size` 应重查树或失败退出，不修改。

### NEW-07 [major] Hub bridge reader 的 0.25 s socket timeout 必须当“空闲继续”，不能当断线；否则认证连接每 0.25 s 被自己清掉

§5 同时写“连接设超时 0.25 s”“reader recv 拼行”“EOF/错误清连接”。Python `socket.recv` 在 `settimeout(0.25)` 下空闲会抛 `TimeoutError/socket.timeout`；若按“错误”统一处理，长轮询 Provider 无模型变化时，Hook 连接每 250 ms 被服务端关闭，UI 永远闪。握手首行还有 2 s 总时限，不能把每次 timeout 累加错或重置。

**修复**：Hub reader 的 recv 循环对 `socket.timeout` 仅检查 stop/连接代次后继续；用 `time.monotonic()` 的绝对 deadline 管 hello 2 s 和 partial frame 上限。`hookConnected=false`/清 conn 只在 EOF(`b""`)、真实 OSError、认证失败或 Stop 时；writer 的 `sendall` 超时则是有意断慢客户端，两线程职责区分。真实连接空闲 >2 s 的测试应保持 `hookConnected=true`。这是 Hub 侧实现约束，但直接决定新 Renderer 桥是否可用。

### NEW-08 [minor] 全量 layout 变化取消所有控件的交互，多 Provider 下影响面过大；可作为明确 v1 限制但需写清

§6.6/§6.7 选择“任何结构变化先 Cancel 所有 state、重建 host，不提交旧值”。对单 Provider 单控件 E2E 可接受、也降低复杂度；但通用模型下 Provider B 的 label/publish 变化会重建全局 host，并取消用户正在拖的 Provider A 滑条且不发 commit（即使 A 的 key/def/layoutRev/leaseEpoch 完全没变）。这不是数据损坏，且 resolution 已主动声明；建议把取消范围收敛到被移除/key 或 layoutRev/leaseEpoch 改变的 widget，未变 widget 保留状态；至少在本轮文档明确“v1 结构变化可能取消任何正在进行的拖动”的 UX 限制，E2E 只按单 Provider 验收，不宣称多 Provider 拖动不受影响。

### NEW-09 [minor] `ReadBridgeConfig` 的调用频率、文件共享与 token 保密未写死

§6.2 开头“每轮 ReadBridgeConfig()”随后又描述每轮 select 20 ms，容易被实现成已连接时每 20 ms 读盘。应写：仅在无 socket/重连退避时读配置，成功后缓存 `(port, token)`；Hub 重启导致 EOF 后清空缓存再读新文件。文件读取要求有界（如≤4 KiB）、允许共享删除/写（Hub 原子替换），解析失败限频且不得输出 token。hello 帧/token 永不进 `hook.log`/异常字符串；native bridge harness 的失败日志也脱敏。UI timer 始终 30 Hz 可接受，但没有 host、无 pending、无新 generation 时可先比较原子计数再决定是否拷贝/查树，减少 ShellHost 空转。

### NEW-10 [minor] Hub 在验证 hello 之前就用新连接替换旧连接，未认证本地连接可打断 Renderer

§5 写“新连接若已有旧连接先关闭旧”，然后 reader 才在 2 s 内验 token。任何能连到 loopback 端口的本机其他用户/进程无需 token 即可反复连接，把合法 Hook 踢下线（只能打断显示，不能读取快照或提交事件）。同用户恶意不在信任模型，其他本地用户的 DoS 仍应低成本避免：先让新连接完成 hello 认证，再在同一把连接锁下替换旧；认证失败只关新连接，不动当前已认证连接。配套测试“坏 token 新连接不改变 hookConnected/合法连接”。另 bridgeToken 在 loopback 明文发送是本地设计可接受，但不要在文档称其提供机密性。

---

## 4. 关键技术可行性与修订建议

### 4.1 TCP + bridgeToken 比命名管道更合适

是。Python stdlib socket 的线程/超时语义比 ctypes 操作 overlapped named pipe 更容易写对；随机 loopback 端口避免固定名字抢占，token 阻止其他本地用户伪造 hello，TCP_NODELAY 对交互延迟必要。v1 同用户信任 + 模拟后端下，无 TLS/无服务端 MAC 可接受。关键前提是修正 NEW-01、NEW-07，并把“认证后才替换”作为实现要求。不要为了省事退回文件 IPC：文件没有连接断开语义，回滚/旧事件/心跳更难，Round 2 无新证据支持换路线。

### 4.2 Winsock 单 owner `IoLoop` 可实现，但计划需补全这几个 WinSock 细节

- `WSAStartup` 失败要停止重试并记日志；`socket()` 用 `SOCK_STREAM, IPPROTO_TCP`，可设 `WSA_FLAG_OVERLAPPED` 但非阻塞 `select` 方案不需要。
- 非阻塞 `connect`：`WSAEWOULDBLOCK/WSAEINPROGRESS` 后必须 `select` 的 **writefds + exceptfds**，超时≤300 ms（分片等待，期间看 stop/wake），就绪后 `getsockopt(SO_ERROR)` 为 0 才算连上；`WSAECONNREFUSED` 等直接关闭退避。只等 writefds 可能漏掉失败或误判。
- 非阻塞 `recv`：`SOCKET_ERROR && WSAGetLastError()==WSAEWOULDBLOCK/WSAEWOULDBLOCK` 是正常无数据；返回 0 是 EOF；其它错误断线。partial UTF-8 只能留在字节缓冲，收到 `\n` 才解析整行。行超过 `MAX_FRAME_BYTES`（不含换行）进入 discard，只到 `\n` 才退出；超长无换行不得无限缓存。
- 非阻塞 `send`：保留当前帧的 offset/剩余字节；`WSAEWOULDBLOCK` 立即让出本轮，不能在内层死循环占满 CPU；每连接的 hello 必须作为第一串字节完整发送完，再发后续 outbox（不能并发插入 hello 到已开始发送的事件之间）。
- 所有 `closesocket` 只在 I/O 线程；`select` 20 ms 轮询 stop/stopEvent 给出 Stop 上界约 20 ms + connect 分片响应，join 有界。`FD_SET` 前检查 `INVALID_SOCKET`；退出路径对 `WSAStartup` 成功才 `WSACleanup`。`SOCKET` 是指针宽度，不要存成 `int`/`UINT`。
- `m_out` 是把 UI 的入站事件变为出站帧；`hello`/未来 ack 应使用单独类型，而不是把 token 塞进 `DeckEvent` 混用。

### 4.3 mailbox + UI DispatcherTimer

纯 `shared_ptr<DeckMailbox>` 正确切断桥→Hook 的引用，generation 让 dirty 丢失不再致命；`linkUp` atomic 可以接受短暂竞态（下一 tick 清行）。实现时：

- 所有 `latest/generation/dirty` 读写都在 mailbox 锁内；`linkUp` 可为锁外 atomic，但 UI 清行行为要在每 tick 重新读，不能缓存永不更新。落 UI 的 `dirty=false`、`m_deckAppliedGen=gen` 应在同一锁内做版本校验，若期间已有更新代次不能覆盖；仅当成功消费且当前仍是该 gen。
- `linkUp=false` 清行但保留 latest 供调试/重连没问题；重连首帧必须完整新 generation。`connected:false` 合法帧按“空模型”处理，不能把 linkUp 卡在 false/true 矛盾。
- timer 的 33 ms 同时服务 remote apply、trailing change、键盘 idle commit、await timeout，足够且比后台 RunAsync 简单。tick 内先 Consume 再 Pump 的顺序应保留；初始 timer 在 UI Apply 创建，桥可在 `SetSite` 后先跑。
- timer 生命周期按 NEW-02 修；否则纯 mailbox 的优点会被 UI 侧裸 this 抵消。

### 4.4 单 DeckHost StackPanel 一行

设计可行且比 N 行插入安全：`StackPanel(Vertical)` 是一个 Grid 子元素，放 Auto 行，内部每个 widget row 为独立水平 Grid；更新子控件不改变 L1 原生行。注意：

- §6.5 类型写成 `wuxc::Grid m_deckHost{nullptr}? Host 用 wuxc::StackPanel`，实现前统一为 `wuxc::StackPanel`（或明确 `Grid` 包 `StackPanel`），不要带入歧义。
- 先构造本地 host+children，但 `StackPanel` 子项在被 Append 到 host 前同样可能在 UI 线程创建；异常时本地 shared/com 引用自动释放即可，不碰 L1。创建事件 handler 时 state 先设 `alive=true`，失败时 alive=false。
- 原生子元素只 `+1` 行，跨 `at` 的只 `+1` span；字符/布局计算与 Round 1 相同，单次逆操作成立。保存 RowDefinition 对象/插入索引；恢复前验证 parent 与当前行，防外部改动。NEW-06 的 detached 清理必须补。
- 亮度互操作仍是同一 L1 上的两把 lease，LIFO：Deck 后插先拆。修亮度时，恢复记录应独立于 `m_brightnessRow` 是否仍存在；删除定义时要确认是本次 Append/Insert 的那一条，不能误删 Deck/原生定义。E2E 至少加一个非阻塞的本地冒烟（亮度 overlay 或 ddc 不一定要真实显示器，可仅验证行数与移除后原生 GetRow 恢复）；若真机成本高，作为附加测试并明确未验证风险。
- §6.6 step 4 同时保留“延后重建”与“v1 简化为取消重建”两段，最终实现应删掉未采用分支，避免开发者不知道该走哪个行为。选择“结构变即取消”可行但见 NEW-08。

### 4.5 交互状态机 / await 回滚 / 真实硬件边界

整体字段与事件表够实现，建议修正 NEW-04/05 后冻结。补充：

- `awaitUntil=now+500 ms` 固定值对模拟 fan（80 ms 延迟+本地调度）充裕；对通用 Provider 只是 UI 收敛时间，不等于后端失败。超时回滚后 Provider 若迟到回推，Idle 会接受它；这是最终一致而非取消后端。文档应这样写。
- `AwaitingResponse` 期间收到新快照时，Consume 应用该控件的权威值并回 Idle；须保证不回写 `lastSentValue/commitDirty` 造成下一次误发。每次新用户输入取消旧 awaiting 是正确的。
- 离线/禁用/移除时先 Cancel/置 dead 再 `IsEnabled(false)`/动树；回调里只认 `alive` 且 map 中同一 `shared_ptr` 的活动 pointer。不要在禁用后才清状态。
- `commitDirty` 在 PointerPressed 就置 true 会导致“按下没改值也发 commit”；可接受但无意义，建议只由真实 ValueChanged 置脏，减少幽灵提交。
- **真实硬件/固定硬件承诺**：计划没有、也不应有“必定写入成功”的承诺。at-most-once、无 ack、500 ms UI 回滚、结构变化可取消未提交值，只适合模拟显示/预览。若将来接真实风扇，应另行定义可去重 eventId/ack、设备确认/读回、失败语义和权限；不能把本轮 `SimulatedFanBackend` 的验收外推到真实硬件。此项范围声明在 DRAFT-2 是正确的，不构成 blocker。

### 4.6 JSON / 数值

§6.4 的严格 parser 合同和 `tests/native/deck_protocol_tests.cpp` 是正确投入；DRAFT-2 对 J-01/J-03 可关闭。J-02 只差输出：

- 事件值不要保留 `snprintf("%.3f")` 这条依赖 CRT locale 的备选。统一 `std::to_chars`（先检查 finite），或在线程局部固定 C locale 的 `_snprintf_s_l`，并对 -0、超大整数/指数可解析性做 golden。
- Hub milli 定点输出到 JSON 的浮点可能带二进制误差；C++ schema 的“量化规则”不要把合法 `0.3` 因 `0.3*1000 != 300` 拒绝。按 `max(|x|,1e-9)` 容差舍入到 milli，或只校验有限/范围/步进后以 Slider 自身量化显示；事件发送值以 Slider 的 double 舍入到 milli 最接近值。写进 fixture。

### 4.7 构建修复

§6.1 的 `WCB_VSDEV`/`C:\BuildTools`/vswhere 回退方向正确，`C:\BuildTools` 已确认存在可编译工具链，故 B-01 设计 CLOSED。实现 batch 时注意括号块内的 `errorlevel`、带空格的 `%WCB_VSDEV%` 引号及 `else` 语法，并在 `VsDevCmd` 失败后立即 `exit /b 1`，否则会继续用未设置环境编译并给出误导错误。`ws2_32.lib` pragma 放 `deck_bridge.cpp` 或项目统一均可，链接器需真的收到；先编原始基线基线再编修改版可区分新增错误。

---

## 5. 测试闭合建议

§9 的 native protocol tests 必须保留并真正运行；为关闭本轮新风险，最低限度再加一个可执行测试目标（无需注入 ShellHost）：

1. **`deck_protocol_tests`**：按计划；另加 `to_chars` 输出被 Python `json.loads(..., parse_constant=reject)` 接受、量化边界 0.001/负数/大数、快照最大字段量组合、每字节切包由 harness 负责协议以上不测。
2. **`deck_bridge_tests`（从“maybe”升为必需）**：可把 `DeckBridgeClient` 的配置路径/重连退避改为构造参数，或设置测试用 `LOCALAPPDATA`；连 Python `BridgeServer` 或同形 fixture。必须覆盖：hello 是首帧；认证失败不 linkUp；正常空闲 >2 s 不断；接收一帧拆成单字节；多帧一次到达；超长帧丢弃后下一帧恢复；Hub 关闭→linkUp false→Hub 新端口/新 token→重连最新快照；**发送前断线后重连不收到旧 commit（NEW-03）**；队列满丢最旧 change/all-commit 策略；慢/不可读对端时 EnqueueEvent 微秒级返回且 Stop≤有界；重复 Stop；WSACleanup 后无崩溃。用一个可暂停/恢复的 fixture server 验证半帧与 RST。
3. **交互纯逻辑测试**：把 `PumpInteractions`/状态迁移从 WinRT Slider 抽成可用假控件接口测试，或在 native harness 实现最小 fake `Value()`；覆盖新用户输入于 Awaiting、`ValueChanged` 在 Finishing 之后、键盘不丢焦点 250 ms、LostFocus 加速且不重复、离线在 KeyboardDirty/Awaiting 取消后重新上线可响应、双 pointer、resume snapshot 在 commit 入队前到达的 await 竞态。WinRT UI 的真实事件到达顺序仍由 VM E2E 验证。
4. **VM E2E**：原始计划 drag/offline/recover/reopen 外，至少保留截图证据；加“重新注入 PID 不变（或延迟释放旧 Hook）不重复行、不抖动”。亮度 on/off、多控件、运行时主题按成本附加，报告区分 core/additional，不能把未测称通过。

---

## 6. 冻结前最小修改清单

**必须（blocker）**

1. NEW-01：统一 `bridge.json` 绝对路径，E2E 部署用同一 state-dir，去掉 fallback 问号。
2. H-03：新 epoch 停止旧 DeckBridgeClient/timer，并在 UI 可行路径清理旧 host；验证重注入不互踢/不重复。
3. NEW-02：给出 timer/事件 handler 对裸 `this` 的强/弱生命周期方案，保证非 UI `SetSite(nullptr)` 也不会 UAF，H-01 才可 CLOSED。

**强烈建议同轮修正（major，均可小改）**

4. NEW-03：断线清 outbox / 按连接代次丢弃旧事件，重连只发 hello。
5. NEW-04：发送前捕获 await 基线，补快速回推测试。
6. NEW-05：状态表补全所有状态×事件，`CancelInteraction` 无条件回 Idle；右键/双指明确。
7. NEW-06：detached host 但旧 L1 仍当前时仍恢复偏移/定义。
8. NEW-07：Hub reader 对 `socket.timeout` 空闲继续，不自断连接。
9. 把 bridge harness 从可选改为必需（B-03），J-02 输出统一 locale 无关。

**可在实现中处理（minor）**：NEW-08 声明范围/尽量按 widget 取消，NEW-09 缓存配置与脱敏，NEW-10 先认证后替换，状态机只由真实 ValueChanged 置脏，timer 空转优化。

完成 1–3 并采纳 4–8 的文字修订后，本评审倾向 **CLOSED（设计）/ 可进入 G1–G2**；实际 WinRT 编译、事件时序、竖向布局和亮度共存仍必须由真实构建/VM 证据关闭，不能由计划文字代替。

## 7. 最终裁决

**DRAFT-2：NEEDS REVISION。** 不因方向否定，而是仍存在可定位的阻断项：H-03（旧 epoch 互踢/残留）、NEW-01（路径不一致）、NEW-02（timer 裸 this/非 UI 拆除）。它们是局部可修的设计/常量问题，不需要推翻 TCP、mailbox、单 host 或状态机路线；修正上述 blockers 与 NEW-03..07 后可以冻结进入实现。
