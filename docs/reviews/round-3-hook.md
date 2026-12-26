# Round 3 最终签收复审：Hook / Renderer（DRAFT-3）

评审对象：`docs/PLAN.md` v0.3（DRAFT-3，冻结候选）全文，对照 `docs/PLAN-v0.2.md`、`round-2-hook.md` 与原始基线基线。范围内重点：H-03、NEW-01、NEW-02（timer 裸 `this`）、NEW-03..07、B-03/native harness，以及为修订引入的新状态机与生命周期契约。

本轮仍只做静态评审；宿主机未实际编译/运行本计划代码。结论区分“签约前必须改的计划缺陷”和“只能在 VM 真机编译/运行后关闭的验证风险”。只新增本文件，未改源码、PLAN 或其他文件。

## 0. 最终裁决

**REJECT（本轮不签收；定点修订后可再签，不需要推翻 TCP/mailbox/单 host 路线）。**

第二轮的大部分问题确已实质关闭：`bridge.json` 路径统一、AddRef 票、mailbox 纯数据、单 DeckHost、per-widget await、严格 milli/JSON、recv timeout、auth-before-replace、bridge harness 都有明确落点。仍有 **2 个 blocker** 和 **2 个需签约前收紧的 major**：

1. **H-03 仍 PARTIAL → blocker**：清理旧 epoch 完全依赖“旧实例的 UI timer 已经存在且还会 tick”。若旧 Hook 已启动 bridge 但从未创建 timer（控制中心没开/首次 Apply 失败/刚刚注入），新 epoch 没有任何机制停旧 client；它仍会重连并踢掉新 active 连接。旧 host 的防御性直接按名字删除也不能恢复旧实例留下的行偏移/定义。
2. **R3-01 [blocker]：“按下—不移动—释放”会被新状态机永久卡在 `Finishing`**：`PointerPressed` 故意不再置 `commitDirty`，`FinalizeInteraction` 又只处理 `commitDirty && effective`；无脏值的最终化没有把状态收回 `Idle`、清 `pointerId`。随后远端值不再应用，新指针按“已有活动指针”被忽略。
3. **R3-02 [major]：断线清 outbox 与 `EnqueueEvent` 的 `linkUp` 检查仍可能 TOCTOU**。原子 `linkUp` 与 `m_outMu` 不是同一临界区；需把“是否接受事件”的 generation/flag 放在同一把锁下，并在新连接 hello 前再清一次残量。
4. **R3-03 [major]：native 交互状态机测试仍写“maybe if time / 如时间不足记录”**。它恰是捕获 R3-01 和所有取消/抢占边界的唯一低成本手段，应升级为强制门；最终稿还留有若干问号/二选一措辞，不宜作为冻结契约。

真机编译/API 重载、Slider 事件顺序、竖向裁切、主题切换、UIA 可得性属于实现后的验证风险；它们本身**不阻塞本轮签收**。但 R3-01、H-03 的残留是能从契约文字直接推出的逻辑漏洞，不是“等编译再看”。

---

## 1. Round 2 / 旧项逐项状态

状态：CLOSED / PARTIAL / OPEN。第二轮已 CLOSED 且未被 DRAFT-3 回退的项保留；下面列本轮核对结果。

| 旧项 | 本轮状态 | 依据 / 残留 |
|---|---|---|
| H-01 裸 `this` 生命周期 | **CLOSED（设计）** | 桥只持纯 mailbox；timer 在活跃期 AddRef 票保对象存活，`SetSite(null)` 任意线程只置 stop，由 UI tick 停 timer/清控件/Release 票，路径成立。实现须保证 `Release()` 为最后动作、异常时票也释放，见 §4.1 |
| H-02 dispatcher 竞争/启动依赖 | **CLOSED** | bridge 无后台 WinRT/无 `RunAsync`；timer 首次 UI Apply 创建；原始基线旧竞争保留但不新增 |
| H-03 epoch/旧桥/旧 host | **PARTIAL → blocker** | timer 已存在时旧 tick 会自清理，正确；但无 timer 的已启动旧 client 无自停路径，见 §2.1 |
| H-04 `m_config` 竞争 | **CLOSED（Deck 新路径）** | g_clampEnabled 原子镜像；新 tick 不读 m_config |
| P-01..P-06 | **CLOSED** | TCP 单 owner、非阻塞 I/O、明确 at-most-once、token、帧上限、无阻塞 Enqueue；旧管道问题不再适用 |
| X-01 单 host 行 | **CLOSED（设计）** | StackPanel host、单 Auto 定义、一次偏移；at==Size 用 Append，记录真实索引 |
| X-02 活性/亮度 | **CLOSED（设计）** | saved L1 当前或非当前均按 parent==savedL1 尝试恢复；定义用强引用对象身份查索引；host 外部摘除也恢复。真机亮度为附加验证风险 |
| X-03 名字/签名 | **CLOSED** | 唯一命名、结构化 layout |
| U-01 trailing/键盘/账本 | **CLOSED（原问题）** | timer trailing、250 ms 键盘空闲、final change+commit、无幽灵 commit。新状态机另有 R3-01，不否定原节流修正 |
| U-02 handled/finalize | **CLOSED（原问题）** | 全路由 AddHandler true；释放只置 Finishing，下一 tick 最终化；ValueChanged 在 Finishing 保持并记账本已写明。非脏值收尾遗漏见 R3-01 |
| U-03 乐观值回滚 | **CLOSED（设计）** | 废弃全局 generation await；按本 widget `def.valueMilli==awaitCommitMilli` 确认，不等则更新权威 def、超时回滚；其他 widget/无关快照不再清 awaiting。快照相等时值已正确，即使先确认也无显示错误 |
| U-04 范围/RAII | **CLOSED** | ConfigureRange 先扩界、milli 对齐、SuppressGuard；运行时 Slider 强制转换仍需 VM 验证 |
| U-05 竖向布局 | **PARTIAL（非阻塞验证风险）** | 已被 §1/§5 接受为真机风险；单 host Auto 行更可能自然增高，但多行/小窗/亮度并存的裁切只能实机确认。不以此阻止进入实现 |
| U-06 主题/header | **PARTIAL（非阻塞验证风险）** | MaxWidth/trim/AutomationId 已定；运行时主题和 SDK 枚举留待编译/实机，属正常实现验证 |
| J-01 严格 UTF8/语法 | **CLOSED（设计）** | 严格 RFC8259 子集、代理、重复 key、整帧原子；native tests 强制 |
| J-02 locale/数字 | **CLOSED** | 事件值改整数 milli 拼十进制，不再用 snprintf 浮点；比较容差 1e-6；milli 对齐拒绝规则明确 |
| J-03 schema/降级 | **CLOSED（设计）** | hubInstanceId 根字段必需、帧校验、整帧拒绝保留旧 gen |
| B-01 VS 路径 | **CLOSED（设计）** | WCB_VSDEV/C:\BuildTools/vswhere；基线已编译。最终 batch errorlevel 仍由 G2 实测 |
| B-02 编译坑 | **PARTIAL（仅编译验证风险）** | 头文件/API 注意已列；没有真实编译前不能宣告过，但其性质不阻塞计划签约 |
| B-03 Hook 侧 native tests | **CLOSED（protocol+bridge 范围）** | §5.1/§1 build/§8 将 protocol 与 bridge harness 实际运行列为强制。`deck_state_tests` 仍被 §5.7 写成可选，见 R3-03；属需补强的新测试缺口 |
| B-04 日志/异常 | **CLOSED（设计）** | 状态级日志、无 token、限频；实现遵守即可 |

DRAFT-3 的 Round 2 新项：

| Round 2 项 | 状态 | 核对 |
|---|---|---|
| NEW-01 `bridge.json` 路径 | **CLOSED** | §4/§5.3 统一 `%LOCALAPPDATA%\WinControlBarDeck\hub\bridge.json`；E2E 默认目录；harness 显式传文件路径，不猜父目录 |
| NEW-02 timer 裸 `this` | **CLOSED（设计）** | AddRef 票 + UI tick 自停；任意线程 SetSite 不直接 Stop/Release；见 §4.1 实现注意，不再构成 blocker |
| NEW-03 断线 outbox | **PARTIAL** | 清 outbox、仅 linkUp 发事件、hello 不入队的意图正确；检查/清除/重连之间仍缺同一临界区，见 R3-02 |
| NEW-04 await generation 竞态 | **CLOSED** | per-widget value 比较取代发送后取 generation；不再有快照被误判为旧 gen 的问题 |
| NEW-05 Cancel/Finishing 边界 | **PARTIAL** | Cancel 一律 Idle、右键判定、双指针、Finishing ValueChanged 都补了；非脏 Finishing 的收尾遗漏见 R3-01 |
| NEW-06 detached host 恢复 | **CLOSED** | 只要 saved L1 仍可达，即使 host 已被摘也按 parent/expected 行恢复并移除持有定义；不会误改新 L1 |
| NEW-07 recv timeout | **CLOSED** | 空闲 timeout continue；hello 2s 绝对 deadline；EOF/OSError 才断；writer 超时断慢客户端职责区分 |
| NEW-08 全局取消范围 | **CLOSED（接受 v1 限制）** | §5.5 明示任何结构变化取消全部 Deck 交互、单 Provider 验收；不再声称多 Provider 拖动独立。属已声明范围限制 |
| NEW-09 配置读取/token | **CLOSED** | 仅未连接/重连读 ≤4KiB、缓存、错误无 token；hook.log 状态级；唯一残留是同一 outbox 锁问题已归 R3-02 |
| NEW-10 未认证替换旧连接 | **CLOSED** | 新连接独立 reader 先认证，失败/超时只关新；认证成功才在 conn_lock 替换；旧 reader 按对象身份退出不清新 active |

---

## 2. Blockers

### 2.1 H-03（PARTIAL → blocker）旧 epoch 自清理依赖旧 timer 存在；已启动但无 timer 的旧 client 仍会互踢

DRAFT-3 §5.4：`SetSite(non-null)` 在 Advise 后**立即** `EnsureDeckStarted()` 创建并启动 bridge；但 timer/AddRef 票直到“首次 `ApplyConfigOnUI` 且 dispatcher 存在”才创建。旧 epoch 的唯一撤销机制是旧 timer 的下一次 `OnDeckTick`。因此存在合法窗口/状态：

- Hook 已注入，bridge 已连接并收到快照；控制中心尚未打开或首次 Apply 未发生 → 无 timer、无票、无 tick。
- 此时第二次注入成功，`m_myEpoch` 递增；新 Hook bridge 认证，Hub 关闭旧连接。
- 旧 Hook 的 I/O 线程完全不知道 epoch/m_stop（`m_stop` 也未被新 epoch 设置），250 ms 后重连；Hub 认证后把它设为 active 并关闭新 Hook；新 Hook 再重连……恢复 Round 2 描述的永久互踢。旧实例只要仍被 COM/宿主引用（正是原始基线 `s_activeHookEpoch` 存在的前提），就无 dtor 停它。
- 同理，旧 timer 创建抛异常/被提前停止，或 `SetSite(nullptr)` 发生在 timer 创建之前且外部引用未立即释放：SetSite 只置 `m_stop`，BridgeClient 无人停，继续运行到偶然析构。
- 旧 timer 存在但新 Hook 的首次 Build 抢在旧 tick 之前：新 Hook 用 `RemoveNamedChildrenFromGrid` 直接删掉旧命名 host，不会恢复旧 host 做过的原生 `+1` 行和 Auto RowDefinition；旧 tick 随后按 expected 值检查可能已不匹配而跳过恢复，留下永久偏移，或与旧记录交叉恢复。33 ms 窗口小但存在。

因此“旧 epoch tick 自撤”只覆盖了 timer 已运行的主路径，不是完整关闭条件。

**签约前应改成以下任一（推荐第 1 项）**：

1. **静态活动控制块/注册表**：每个 Deck runtime 有 `shared_ptr<ControlBlock>{atomic stopRequested; ...}`，Client IoLoop 每轮检查它；Hook 构造/附加时在静态 mutex 下把旧 epoch 的 ControlBlock 置 stop（并可从新 UI 路径请求旧 tick 清理）。旧 client 即使无 timer 也在 20 ms/退避等待中退出，不再重连。
2. 至少把 bridge 启动也延迟到 UI 线程创建 timer/取得票的同一原子步骤；旧实例无 timer 就不应有 client。再在 IoLoop 每轮检查 `m_stop`/已停标志。此方案仍需处理外部 SetSite(null) 在无 timer 时不会停止已存在 client 的不变量（保证不可能同时存在）。
3. 新 Hook 的“防御清理”不能只 `RemoveNamedChildrenFromGrid`；若发现旧命名 host，应按旧 host 是否持有可恢复记录做完整撤销，或者明确只允许旧 tick 撤销并确保 tick 一定先执行。用注册表协调最可靠。

E2E 的“重注入/epoch 变化旧行 33 ms+缓冲内自清”应增加一条**控制中心尚未打开就重新注入**的用例；否则主路径通过也掩盖此 blocker。

### 2.2 R3-01（新 blocker）`FinalizeInteraction` 对非脏交互没有收尾：正常“点一下/按住不移动/取消捕获”会卡死控件

§5.6 明确规定：

- `PointerPressed` 进入 `PointerActive`，且“`commitDirty` remains false until ValueChanged（avoid ghost commit）”，`pointerId` 设为本指针。
- `PointerReleased(matching)` 只置 `Finishing; finishingTick=now`，未清 `pointerId`。
- `Pump`：`Finishing && now>=finishingTick+1 → Finalize`。
- `FinalizeInteraction` 标注“if `commitDirty && effective`”，步骤全部以有 commit 为前提；没有 `commitDirty==false` 的分支。

于是用户在主键/触摸按下滑块（未移动、未触发 ValueChanged）后正常释放：

1. 状态 `PointerActive → Finishing`，`commitDirty=false`、`pointerId` 仍非零；
2. 下一 tick 调 Finalize，因无脏值不执行任何表内步骤，状态仍 `Finishing`；
3. 远端更新的 value 规则只应用 `Idle`/匹配的 `AwaitingResponse`，故滑块从此不再接受 Provider 回推；
4. 下一次主指针按下先见 `pointerId!=0`（“已有活动指针→忽略第二指针”），永远无法开启新拖动。只有离线/结构重建/移除才 Cancel 回 Idle。

`PointerCaptureLost/Canceled` 路径同样会进入无脏 `Finishing`（它会把 pointerId 清 0，但 Interaction 仍卡在 Finishing，后续本地 ValueChanged 因 `Finishing` 保持该状态，直到一次总结仍无 dirty? 用户移动后有 dirty 可 finalize，所以比正常释放好；正常释放 pointerId 非零更严重）。另外，PointerPressed 抢占一个无脏值的旧 `Finishing` 也因 pointerId 检查先返回。

这是普通鼠标操作即可触发的确定性状态机死锁，不是未验证的 WinRT 时序猜测。

**修复契约**：

- `FinalizeInteraction` 必须先做无条件收尾：若 `!alive || !effective` → `CancelInteraction`；若 `!commitDirty` → 清 `pointerId=0; hasPending=false; lastSentValid`按需保留、`Interaction=Idle`，**不发 change/commit、不进入 Awaiting**；只有 `commitDirty && effective` 才走 send/await 步骤。
- 或让 `Pump` 在调用前显式处理无脏 Finishing/KeyboardDirty 回 Idle。但把收尾放在 Finalize 内部更不易漏。
- `PointerPressed` 的“已有活动指针”检查应只拒绝 `Interaction==PointerActive`（且 pointerId 有效）的第二指针；`Finishing`、`AwaitingResponse`、`KeyboardDirty`、`Idle` 都不是活动按压状态，应按表先收尾/取消。释放回调也建议在进入 Finishing 时保留 `activePointerId` 供匹配，Finalize 清 0；CaptureLost 可单独记录不再接受该指针。
- 验收补充：仅按下释放不改值后，远端 value/detail 仍更新、随后能正常拖动并产生 commit；右键/中键按下释放不改变状态；按住→系统取消捕获→再拖正常。native `deck_state_tests` 必测这些转移。

---

## 3. 需签约前收紧的 majors

### R3-02 [major] `linkUp` 检查与断线清 outbox 不在同一临界区，旧事件仍可越过清理

§5.3 把 `DeckMailbox::linkUp` 声明为 atomic，由 I/O 线程在 disconnect 时置 false 后“清空 `m_outMu` 的全部旧事件”；`EnqueueEvent` 则“当 `linkUp==true` 且非 stop 时在锁内 push”。若按最自然的原子读写法：

1. UI 在 `m_outMu` 外（或即使锁内）读到 `linkUp==true`；
2. 被抢占；I/O 发现断线，`linkUp.store(false)`，取 `m_outMu` 清空队列，释放；
3. UI 继续取 `m_outMu` 推入 commit，解锁；
4. 250 ms 后重连，hello 成功后旧 commit 仍在队列并被发送。Hub 的 `layoutRev/leaseEpoch/hubInstanceId` 若未变仍会接受，重现 Round 2 NEW-03 的“UI 已清行/回滚却执行旧提交”。

仅靠 `linkUp` 在 IO 线程先写 false 不能自动排除窗口；即使 Enqueue 在 `m_outMu` 内读 `linkUp`，I/O 也必须**先在持 `m_outMu` 时使接受标志失效，再清队列**，否则仍可插入。

**修复**：

- `DeckBridgeClient` 内增加受 `m_outMu` 保护的 `m_acceptOutbox` 或 `m_connectionGen`，不要只依赖 mailbox 的 atomic。`EnqueueEvent` 全程持锁检查并 push；disconnect handler 持同一锁先 `m_acceptOutbox=false`、代次++、清空队列；新 TCP 建立到 hello 完成前保持 false。
- `linkUp=true` 是给 UI 的显示门；它只能在收到有效快照且 hello 已完整发送后设置。此时若要接受事件，I/O 线程持 `m_outMu` 设 `m_acceptOutbox=true`。重连握手前再持锁清一次队列以清残量。
- `DeckEvent` 带 `connectionGen`（或类型为 `{gen, event}`），I/O 发帧前校验等于当前代次，不等即丢。即使上述 flag 将来被重构，也有一层防旧代。
- 处理 §5.3 “若 hubInstanceId 变化则清 latest/outbox？outbox由IO线程清”这个问号：规则应写死为 **cfg/snapshot 的 hubInstanceId 与当前连接不一致即不置 linkUp、不接受事件；新连接/新 hub 实例清空 outbox 与旧残帧**。不要保留“？”。
- `deck_bridge_tests` 增加确定性注入：在 `EnqueueEvent` 检查后被暂停→模拟 disconnect→恢复 Enqueue→重连，fixture 不得收到事件。仅靠真实 socket 时序压力测试难以稳定命中。

### R3-03 [major] native harness 的强制性自相矛盾；`deck_state_tests` 仍是可选，且冻结稿残留未决问号

§5.1、§1 build、§8 索引把 `deck_protocol_tests.cpp`、`deck_bridge_tests.cpp`、`deck_state_tests.cpp` 写成“均用 VM cl 实编运行/强制”；但 §5.7 又写“`deck_state_tests` pure logic maybe if time; ... Round3 might sign off on plan; if actual time falls short document”。冻结候选不能同时是强制与可跳过。尤其是 R3-01 是纯状态逻辑 bug，真实 E2E 的 drag 一定会移动值，不会覆盖“按一下不移动”；没有状态机单测它将被漏掉。bridge harness 同理，R3-02 的竞态需可控 sink。

**修复**：把 protocol、bridge、state 三个 native 测试都写成 G2/最终 build 的硬门（可合并可执行文件，可精简 case 数但不可缺运行结果）；明确失败时记录真实失败、不能以“如时间不足文档说明”算通过。至少确定性覆盖：

- 无脏按压释放→Idle/pointerId=0→后续远端 apply 和新拖动均正常（R3-01）；
- PointerPressed 抢占 Finishing/KeyboardDirty/Awaiting 的顺序与旧 commit；CaptureLost 后重复事件；双指针；右键；
- Awaiting：等值快照确认、不等值快照只更新 def、超时回滚、离线取消；
- outbox 的 disconnect/Enqueue 竞态、重连只发 hello、旧代事件不发送（R3-02）。

同时清理 §5.6 的问号/不确定语（“仅 Idle?”、“lastSentValid=false?”、“取消 awaiting? 不等待旧确认”等），把采用的迁移写成唯一确定规则。否则不同实现者会得出不同状态机，评审只能对模糊文字作善意解释。

---

## 4. 其余修订的可行性核对

### 4.1 AddRef 票 / 任意线程 SetSite(null)：NEW-02 设计成立，需遵守实现约束

该方案在 COM 引用计数层面可行：票是实际 `AddRef`，不是布尔标志；timer 存活时外部 Release 只会减到≥1。`SetSite(nullptr)` 任意线程仅做 atomic `m_stop`，不碰公寓绑定的 timer；下一 UI tick 在 UI 线程执行清理；Stop/join 客户端有界（正常≤300 ms）后释放票。若这是最后引用，`Release()` 在成员函数内 `delete this` 合法，但必须：

- `Release()` 是 `OnDeckTick/ShutdownDeckOnUI` 触达 `this` 的最后动作；返回后函数不再访问任何成员（包括虚表调用/日志中的 this）。最好把票的释放放到最外层 tick 尾部，并用局部 bool 决定。
- 清理任何一步抛异常也要最终释放票并停 timer（RAII scope guard），否则对象/client 泄漏。
- 票必须在 `Start()` timer 之后、同一 UI 调用内立即取得；UI 线程不可被 tick 重入。
- 若 dispatcher 已关闭永不 tick，计划接受票/对象泄漏至进程退出，前提是确实不再有外部强引用导致提前析构。进程退出不要求释放 XAML。

这些是编码注意，不再要求改 AddRef 票方案；NEW-02 可标 CLOSED（设计）。

### 4.2 per-widget await：NEW-04 的 generation 竞态消失，方案可接受

以 `awaitCommitMilli==该 widget 权威 valueMilli` 确认，避开了发送/入队与回推的先后竞态；其他 widget 或无关 generation 不会清 awaiting。若权威值不等，先更新 `st.def.value` 并在 500 ms 后用它回滚，正确处理“真实值等于旧权威”“Provider 归一化为别的值”“commit 丢失但周期快照到达”。等值快照提前确认也无显示错误，因为 UI 值已等于当前权威值；v1 本就 at-most-once。仍应在实现里保证：

- `st.def.valueMilli` 是最近权威快照的 milli，不是本地乐观值；事件使用 `llround(slider.Value()*1000)` 并夹到范围，awaitCommit 是同一 finalM。
- Awaiting 被新用户输入取消时，要清 awaiting 标志；旧权威快照期间不覆盖本地新值（状态已是 KeyboardDirty/PointerActive）。
- 500 ms 对模拟 fan 足够；真实硬件/慢 Provider 需更长或 ack，不在 v1。 

### 4.3 H-03 主路径与旧 host 恢复

timer 已运行的旧 epoch：33 ms 内 tick 发现 `m_stop || epoch!=active` → RemoveDeckHostOnUI（saved L1 强引用+weak 元素+RowDefinition 对象身份）→停 timer/撤 token→停 client/join→释放票。Hub 关闭旧 socket 后旧 IO 250 ms 退避，旧 tick 通常先停它；即便 IO 抢先重连一次，旧 stop 后也停止，不再永久互踢。主路径设计正确，问题只在 §2.1 的无 timer 窗口与防御删除协调。修掉后 H-03 可 CLOSED。

### 4.4 单 DeckHost / detached 恢复 / 挂载活性

§5.5 已补齐 Round 2 NEW-06：saved `m_deckHostL1` 是否 current 都按 `parent==savedL1` 恢复，定义用强引用对象查 `IndexOf`，元素只在当前值等于记录的 shifted expected 时才还原，避免覆盖外部后来改动。Build 只在完整本地构造后挂树，`at==Size` 用 Append 记录实际索引；异常逆序回滚。可实施。真机仍需观察 DisplayArea 高度，但属于非阻塞运行时风险。

### 4.5 recv timeout / auth-before-replace / 配置读取 / token

§4 已把 `socket.timeout` 空闲继续、hello 2 s 绝对 deadline、新连接独立 reader、认证成功才替换、旧 reader 身份比较、writer `sendall` 超时断慢客户端分别写清；NEW-07/NEW-10 关闭。Hook 仅未连接/重连读 ≤4 KiB bridge config 并缓存、显式测试路径、不记录 token，NEW-09 关闭。Hub writer 首帧重发同 seq 的措辞已明确“新连接首帧可重发当前 seq；同一连接内递增”，Hook 不按 seq 全局严格递增拒绝重连首帧即可。

### 4.6 分层/构建/真机验证风险（不阻塞签约）

- `#pragma comment(lib,"ws2_32.lib")`、显式 include、`WCB_VSDEV`/C:\BuildTools/vswhere、三个 native tests 的 cl 编译命令均需 G2 真编确认；基线已编成只能证明原始基线源码/工具链，不证明新增 Winsock/C++20 代码。
- WinUI 路由事件在 Slider 上的实际到达顺序、右键 `PointerPointProperties` 判定、`std::from_chars(double)`、`SliderSnapsTo` 枚举名、`RowDefinition` 对象能否在 WinRT 集合作身份 IndexOf，应以真实 SDK 编译/运行确认；不要为无法编译的枚举名阻塞纸面签约，但实现时不得伪造结果。
- 无头/无 `Application` 的 ShellHost 中 `DispatcherTimer` 能否以 XAML 类型创建、33 ms 实际间隔、XAML 控件竖向裁切、运行时主题、UIA 可得性，只能由真机 E2E 关闭；这些是剩余验证风险而非当前设计 blocker。
- 真实硬件保障不在范围且 DRAFT-3 §1/§3.4/§6 已反复声明；模拟示例可接受 at-most-once，未来硬件协议需另行设计。

---

## 5. 签收所需最小修订

**必须（修完可签，不需推翻架构）**

1. H-03：增加不依赖旧 UI timer 存在的跨实例 stop 机制（静态 ControlBlock 注册表优先），或等价地让无 timer 时绝不存在可重连的旧 client；规范旧 host 防御清理，补“未打开控制中心即重新注入”测试。
2. R3-01：`FinalizeInteraction` 无脏值时无条件清 `pointerId/hasPending` 并回 `Idle`；活动 pointer 检查只在真正 PointerActive；补按压不移动释放的 native state case。
3. R3-02：用 `m_outMu` 保护的 accept flag/connectionGen 闭合 Enqueue 与 disconnect 清队列的竞态，连接成功前清残量，测试确定性命中。
4. R3-03：native protocol/bridge/state 全部列为强制门，删除“maybe if time / 如时间不足可记录”的弱化；清理 §5.6 的未决问号。

上述均为局部契约修改，TCP、mailbox、AddRef 票、单 DeckHost、per-widget await、milli/严格 JSON 路线保持不变。

## 6. 最终裁决

**REJECT — DRAFT-3 尚不能按当前文字冻结。** 修订 H-03 无 timer 窗口、R3-01 非脏 Finishing 死锁，并收紧 R3-02/R3-03 后，Hook/Renderer 计划即可签收进入实现。其余主要是真实编译与 ShellHost 运行时验证风险，不应被用作无限延期签约的理由，也不能在验证前宣称为既成事实。
