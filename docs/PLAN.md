# WinControlDeck 实施计划 v0.4（DRAFT-4，第三轮定点修订，冻结候选）

> 本稿取代 DRAFT-2/3 的冲突条款。历史版本 `docs/PLAN-v0.1.md`、`docs/PLAN-v0.2.md`（v0.3 的约定保留在本稿）；评审 `docs/reviews/round-1-*`、`round-2-*`、`round-3-*`。DRAFT-4 仅定点关闭 round-3-hook 的 H-03 残窗、R3-01、R3-02、R3-03 及 arch/qa 的注意项，不扩范围。

## 1. 范围 / DoD / 验收（修订 QA2-04、QA2-07）

三层边界保持不变：注入 Renderer（C++/WinRT，只消费受约束快照，v1 仅 `slider` + `detail`）←→ Hub（stdlib Python 后端）←→ Provider（普通进程 + `wcb` SDK）。v1 **不**做真实硬件写入、不做 ack/可靠控制指令、不自动跨 Hub 进程重连、不通用加载插件 DLL。TCA 说明：业务控制可靠性仅适用于模拟/展示；真实硬件必须另行实现 ack/读回/权限。

每次 VM E2E 写 `artifacts/e2e/<UTC>-<runid>/result.json`（每项 expected/observed/status/evidence），核心任一项 fail→run failed；失败记录保留不复用目录。

| 检查 | 客观判据 |
|---|---|
| build | 未改原始基线基线已在 clone 编译成功（已有 `artifacts/build/baseline-build.log`）；最终修改版 exit0、DLL x64、导出正确、SHA256；native protocol/bridge harness 实际运行结果；guest Python 3.12.10 `import deckhub` 与 `-m deckhub --help` |
| initial | Hub snapshot `local.fan/duty`: value=40, detail="2400 RPM", online=true, layoutRev≥1, leaseEpoch≥1；Hook 日志显示 bridge authenticated、mailbox gen、DeckHost attached；`01-initial.png`；UIA（若可用）：AutomationId `WinControlBar.Widget.local.fan.duty` found/enabled/RangeValue≈40/详情文本 `2400 RPM` |
| drag | 至少一次真实 `vm_mouse_drag`（物理鼠标，基于截图/UIA 实测 thumb 位置）。Provider 日志 **至少 1 条 `commit`**（`change` 预览为 best-effort，观察到记入不算必需）；最后 commit 请求值 v*∈[20,100]、v*为5倍数且≠40；最终 Provider confirmed duty=v*、rpm=800+40*v*；Hub snapshot/Provider日志/截图一致；UIA 可得时值/详情匹配。键盘/API直接 patch 不能算 drag 通过 |
| reflect | final UI detail 来自 Provider 处理 commit 后 patch 的实际 RPM；Hub snapshot 与 `02-after-drag.png` 相符；预览期间（若日志有 change）detail 为“预览 …”而非权威 value |
| offline | **强杀** Provider（不调用 retire），≤TTL+2s snapshot online=false；UIA 可得 IsEnabled=false、详情=`Provider 离线`；`04-offline.png`；离线后再拖不发 commit/change |
| recover | 新 Provider 进程（新 instance）等待/重试 already_claimed 后在 ≤TTL+3s publish 成功并获 `leaseEpoch=旧+1`；snapshot online=true, value=40, detail=`2400 RPM`, layoutRev≥1；`05-reconnected.png`；旧 instance heartbeat/state/events/retire 均409且不影响新状态；可选 recover-input 再拖一次生成新 commit 作为附加证据 |
| stable | 关闭再开控制中心，一行；重注入/epoch 变化旧行 33ms+缓冲内自清且不互踢；ShellHost 存活或系统自动重启后 Hook 重连，Hub 收到新连接快照；`06-reopened.png` |
| cleanup | clone 软/硬停并有界等待、`deleteVM` 后路径消失/`vmrun list` 无 clone；ROOT `.vmx` SHA256 与 mtime 同评审基线（`c6ce5986…91dd`、2026-12-23T18:21:04Z）；artifacts/dist 自动扫描无 token/密码/invite 标记；`.runtime` 删除 |

UIA 探针（VM 内管理员/交互 PowerShell，`UIAutomationClient`，按 AutomationId 输出 JSON `found/isEnabled/RangeValue/Name/BoundingRectangle/详情文本`）结果保存 `artifacts/e2e/<run>/uia/*.json`；若 ShellHost 控件对 UIA 不可见，记录探针原始错误并降级为 `visual_review`（人工读原始截图）+ Hub/Provider 日志客观断言；不伪造 UIA。

## 2. 常量与数值/文本域（关闭 ARCH-05/10、NEW-06）

- `PROTO=1`；`MAX_FRAME_BYTES=262144`（一行 JSON 不含 `\n` 的 UTF-8 字节）；`MAX_HTTP_BODY_BYTES=262144`；`MAX_PROVIDERS=32`；`MAX_WIDGETS_PER_PROVIDER=16`；`MAX_WIDGETS_TOTAL=64`；`MAX_HTTP_CONNECTIONS=64`；`MAX_ACTIVE_POLLS_TOTAL=32`；`LEASE_TTL_DEFAULT=6.0`；SDK 心跳间隔 `min(1.5, max(0.05, ttl/4))`，事件 wait `min(1.0, max(0.05, ttl/6))`；Hub 要求 ttl∈[0.5,300]（短测试用0.8/1.0）；sweeper 0.25s。
- 文本：provider id `^[a-z0-9][a-z0-9._-]{1,47}$`，widget id `^[a-z0-9][a-z0-9._-]{0,47}$`；title/label 1..32 码点且 UTF-8≤128B；glyph 1..8 UTF-8 字节（单个码点，可 PUA/普通符号，拒绝控制/代理）；unit 0..8码点≤24B；detail 0..64码点≤256B；禁止 C0/C1、换行、bidi、孤立代理、NUL。Provider order int -1000..1000 默认100；widget 顺序=manifest list 顺序（服务端生成索引，不接受公开 order_index）。
- **milli 定点**：数值域 −1e6..1e6，内部整数 milli。解析用 `Decimal(str(value))`（`json.loads` 用 `parse_float=Decimal, parse_int=Decimal` 后校验；拒绝 bool/NaN/Inf/非数字）乘以1000 后 `ROUND_HALF_UP` 取整（正负对称 half-up）。范围允许值 ±1e9 milli。`step>=1 milli`，`max>min`，且 **(max_milli - min_milli) % step_milli == 0**，否则 422 `range_not_step_aligned`；不合法不静默改界。量化 value=`min + floor((clamped-min)/step + 0.5)*step`，<=max；因整除 max 可达。输出 JSON number：milli%1000==0 输出 int，否则输出精确十进制最多3位字符串经 `json.dumps` 会输出 float；为消除二进制误差，序列化用自定义 `RawNumber`/or builtins：Python float 如 0.3 的标准 repr 是可往返十进制0.3，接受；比较/存储始终 milli 整数。格式化 `format_value` 仅用 milli 整数拼十进制（去尾零/负零），`%` 紧贴，其他非空单位前加空格。
- state `detail_mode auto|custom`：publish 缺省/null→auto，字符串（含空串）→custom；patch 省略保持，null→auto，字符串→custom；auto 在 value 改变时重算；输出已解析 `detail` + `detailAuto` bool。enabled/visible bool 默认 true。
- C++ 解析：数值用 `std::from_chars(double)`/或手写十进制转 milli（容差 1e-6）；比较 range/step 容忍二进制误差；事件值以 UI double 转 milli `llround(value*1000)`，合法有限夹范围。输出事件值用整数 milli 拼十进制 JSON number（locale 无关），不用 snprintf 浮点。

## 3. Hub 状态机（最终）

### 3.1 Provider/消息
字段：`id,title,order,instance,lease_epoch,layout_revision,state_rev,event_epoch,online,last_heartbeat(monotonic),created,event_cursor,pending_events:dict[widget→Pending],poll_owner:(epoch,token)|None,last_state_request,rate_tokens,rate_time`。`hubInstanceId=uuid4().hex`。`event_cursor` 全局 Hub `itertools.count(1)` 永不复位。

### 3.2 publish / heartbeat / 接管 fencing（ARCH-01/02、QA2-01）
- 请求头：`Authorization: Bearer`；`X-WCB-Instance` 必填；首次 publish 可无 epoch（0）；其余全部需 `X-WCB-Epoch` 与当前一致，否则 409 `superseded`（缺 epoch 422 missing_epoch）。SDK 每进程 uuid4 hex 新 instance。
- publish 无记录→创建 epoch1,layout1,state_rev0,event_epoch1,online=true,last_heartbeat=now；必须先通过全量校验/资源限制。同 instance+epoch：规范化 manifest+初始值完全相同→200 no-op（不改 layout/state/events；刷新 last_heartbeat=now；保持现有等待中的 poll）；不同→`layout_revision+=1,state_rev=0,event_epoch+=1`，替换 widgets、初始化 state、`pending_events.clear()`，但**保留同 epoch 的 `poll_owner`**（布局更新不取消同会话 poll）；notify_all 使 poll 醒来发现无事件继续等新布局事件。返回200。不同 instance：现有在线或 `now-last_heartbeat<=ttl`→409 `already_claimed` error.retryAfterMs=max(1,ceil((ttl-(now-last_heartbeat))*1000))；不改/不广播。已离线且过期→原子接管：instance=new,lease_epoch+=1,layout_revision+=1,state_rev=0,event_epoch+=1,pending_events.clear,poll_owner=None（并 notify_all 让旧 poll 醒；旧 poll 醒来见 epoch 不匹配返回 409 superseded 且 finally 不清新 owner）,online=true,last_heartbeat=now；返回201。旧 epoch 所有端点 409 superseded。
- heartbeat：匹配→last_heartbeat=now；若 offline→online=true 广播。返回 leaseEpoch/ttl。**仅 publish 成功与 heartbeat 更新 last_heartbeat**；state/events/retire 不更新、不复活。sweeper：online && now-last_heartbeat>ttl→online=false 广播一次（即使 poll pending）。
- events：校验 instance+epoch. `poll_owner`：若同 epoch 已有 poll→409 `poll_in_progress`；若旧epoch poll→new epoch 可设置自己的 token 替换；全局活跃认证 polls≥32→429 too_many_polls。进入时生成 token，`poll_owner=(epoch,token)`；wait 0..25 Condition.wait 循环，被 notify 或每次醒来检查 epoch/instance 是否仍当前，否则返回 409 superseded；取当前 pending（若 layout changed same epoch pending已清然后可等新事件）。退出 `finally`: 仅当 poll_owner==(epoch,token) 才清 None；不改 last_heartbeat。retire或接管 notify_all。SDK 对 poll_in_progress/too_many_polls/rate_limited 视为瞬时，尊重 Retry-After/短退避重试；只有 superseded/404/401 等确定性错误的 lost。
- retire：仅当前 instance+epoch→删除+notify_all；旧→409。

### 3.3 state 写 / revision 幂等 / 错误恢复（NEW-04、QA2-02）
- body 严格 `{layout_revision:int>0, revision:int>0, updates:{widget:{value?,detail?,enabled?,visible?}}}`，未知顶层/字段 422。检查顺序 epoch/layout/revision。`layout_revision!=`→409 stale_layout（error.current_state_rev,current_layout_revision）。`revision<state_rev`→409 stale_revision（current_*）。`revision==state_rev`：规范化请求完全等于上次成功请求→返回上次成功响应（不重播/不广播）；否则→409 `revision_conflict`（error.current_state_rev,current_layout_revision）。`revision>state_rev`：全量校验→原子应用→保存规范化摘要+响应；成功 `{ok,revision,changed,snapshotSeq}`。
- SDK `patch` 单 `send_lock` 覆盖“取 revision=state_rev+1、构造、HTTP、接收/更新 state_rev”。若收到 `stale_revision`/`revision_conflict` 且 epoch/layout 仍当前：用 error.current_state_rev 更新本地 `state_rev`，以 `current+1` 同 updates 重发一次；若仍失败抛 HubError。`stale_layout`/`superseded` 不重试。测试：先直接 API 占用 revision 模拟响应丢失，再 SDK patch 自动恢复最终一致。
- rate limit：每 Provider 令牌桶 cap=240, refill=120/s（认证写请求消耗1；覆盖30Hz拖动+2Hz周期+heartbeat）；超→429 `rate_limited` + `Retry-After: 1` + retryAfterMs；SDK patch 对429做有界重试（≤2次，sleep retryAfter/1000）幂等安全；持续5s 30Hz无429测试；人为超速后等待恢复。
- 每个请求都检查 hubInstance/body；计算后广播快照；失败无副作用。

### 3.4 事件邮箱 latest-wins（ARCH-03、QA2-04）
- Hook→Hub 行（经认证 TCP bridge）必须含 `hubInstanceId`（匹配当前）、`provider,widget,type change|commit,value,layoutRev,leaseEpoch`；Hub 校验 provider 存在、epoch/layout 等于当前、widget slider、finite；不匹配丢弃限频日志，广播当前快照可选（本实现只丢弃）。规范化 milli 夹值。未知字段忽略。
- `pending_events[widget] = {seq,cursor_global++,type,valueMilli,ts}` 单槽覆盖（含 commit 被后续新 change 覆盖，语义最新意图优先）。无队列无 resync。poll 取走全部（按 seq 升序）并清空，返回 `{events:[{seq,widget,type,value,ts}],cursor:最后seq或上次,eventEpoch}`。wait 期间有新事件 notify。
- 明确 **at-most-once、best-effort**：断线/解析失败/poll响应丢失/commit被后续交互覆盖均可丢事件；无 ack/retry。Preview `change` 不保证被 Provider 看到；最终 `commit` 在稳定交互且链路正常时通常被看到。真实硬件不能依赖此保证。

## 4. HTTP / 发现 / Bridge（关闭 NEW-01/07、QA2-05、NEW-10）

- 规范路径：Hub 默认 `--state-dir %LOCALAPPDATA%\WinControlBarDeck\hub`；`hub.json`、`hub.log`、`bridge.json`、`hub.lock` 全在该 state-dir。**`bridge.json` 绝对路径=`%LOCALAPPDATA%\WinControlBarDeck\hub\bridge.json`**；Hook 读取同一默认路径。自定义 `--state-dir` 仅用于 `--no-bridge`/测试/自定义 native harness（显式传入 bridge 文件路径）；VM E2E 用默认目录。绝不写父目录。
- `hub.json` 同 v0.2 + `hubInstanceId`；`bridge.json` `{proto:1,hubInstanceId,host:"127.0.0.1",port,bridgeToken(64hex)}`。原子写；权限用户目录继承。Bridge token 与 HTTP token 独立。日志永不打印 token/Authorization/hello。
- 单实例 msvcrt.locking `hub.lock`；拿不到 exit2。`hub.log` >1MiB轮转一份。ThreadingHTTPServer 只127.0.0.1:0，连接 semaphore64（超→503），daemon线程，request timeout；HTTP Token独立 random32。Rate等见§3.3。
- 端点：GET health（无鉴权：含 hubInstanceId/leaseTtl/providerCount/activePolls/hookConnected）；POST publish/state/heartbeat/retire；GET events→在§3.4；GET snapshot调试（Bearer；无秘密）。错误字段含 error.code/message/retryAfterMs?/current_state_rev?/current_layout_revision?。
- **BridgeServer TCP**：listener loopback随机port；acceptor 新连接先作为独立未认证连接进入其 reader 线程，不触碰现有 active 连接。未认证连接总数上限 `MAX_UNAUTH_CONNS=8`，超过即关闭新 raw socket（认证后不占此额度）。reader 用 `sock.settimeout(0.25)`；**socket.timeout 只表示空闲→检查 stop/绝对 deadline 后 continue，绝不视作断线**。首行须 2s 内到达（`helloDeadline=monotonic()+2`）；解析 hello token 常量时间比较 + hubInstanceId/proto；失败/超时只关新连接，现有 active 不变。认证成功后在 conn_lock 下把 active 换为该连接（旧连接 close 使其 reader EOF 退出），`hookConnected=true`，通知 broadcaster 发当前最新快照。reader 后续 recv 循环：b""=EOF、OSError=断线；数据拼 `\n` 行，行长>MAX_FRAME_BYTES 进入 discard-until-newline 并限频日志（不中断连接）；完整行 UTF8→json→`hub.on_hook_event`；该行若来自已被替换的连接丢弃。每连接独立 reader，active 只指最近认证连接；旧连接退出时按对象身份比较，不能把新 active 置空。Stop：set stop、close listener 与 active socket；join 线程≤2s。
- **单写者广播**：Hub 状态锁内构造快照并 `snapshot_seq+=1`、`broadcaster.submit(seq,snapshot)`（仅覆盖 pending/notify、无 I/O）。`Broadcaster` 独立线程等待 pending；取最新、序列化 bytes（断言 len≤MAX_FRAME_BYTES；include `hubInstanceId`）；仅当 active authenticated 则 `sendall`；socket timeout0.25，失败只关闭该连接并 hookConnected=false；发送期间有新 seq 则继续发最新，已发 seq 严格递增。新认证连接触发 pending重发当前快照（seq同最后或不递增？新连接首帧可重发当前 seq；同一连接内递增）。不持 state锁 I/O。Stop join≤2s。
- 快照 schema：`{proto:1,hubInstanceId,seq,connected:true,widgets:[{key,provider,title,order,online,id,type:"slider",label,glyph,min,max,step,value,unit,detail,detailAuto,enabled,layoutRev,leaseEpoch}]}`，visible only，排序 `(order,provider,id,index)`。全部数值 milli输出；max/min/step/value保证对齐。

## 5. Renderer（C++，最终）

### 5.1 文件/构建
- `deck_protocol.h/.cpp`纯 C++严格解析/格式化；`deck_bridge.h/.cpp` Mailbox+Winsock；`hook_tap.cpp`整合；`tests/native/deck_protocol_tests.cpp`、`tests/native/deck_bridge_tests.cpp`、`tests/native/deck_state_tests.cpp`(纯逻辑交互机) 均用 VM cl 实编运行。`build_hook.bat`：`if defined WCB_VSDEV call "%WCB_VSDEV%"` else if exist `C:\BuildTools\Common7\Tools\VsDevCmd.bat` call ...（检查 errorlevel），else vswhere/原默认；cl 列表 config.cpp deck_protocol.cpp deck_bridge.cpp hook_tap.cpp；`#pragma comment(lib,"ws2_32.lib")`。
- HTTP Hub 实现作为最终工作区 `src/deckhub/`，SDK `src/sdk/wcb/`，fan_sim `examples/fan_sim/provider.py`，skill 同前。

### 5.2 严格 parser（同DRAFT2 J-01..03）
- RFC8259子集、严格UTF8、代理配对、拒绝重复key/控制/NUL/非有限/溢出/尾逗号/注释/前导零；整数 from_chars；数字 event output milli decimal。
- 根必须 `proto==1,seq>=0 int,connected bool,hubInstanceId 32hex`；connected=true widgets array；false时widgets缺省或[]。widget全部字段必需除detailAuto；type slider；key==provider+"/"+id；ids regex；文本/范围/step对齐校验；最多64；重复key拒绝。整帧原子接受或拒绝，保持旧 latest/generation。
- C++ event JSON line：`{"proto":1,"op":"event","hubInstanceId":"...","provider":"...","widget":"...","type":"change","value":57,"layoutRev":1,"leaseEpoch":1}\n`，ids ASCII安全；value整数milli输出（如57或57.5）。Hub校验hubInstanceId。

### 5.3 DeckMailbox / DeckBridgeClient（关闭 P-01/02、NEW-01/03/07/09、QA2-06）
```cpp
struct DeckMailbox { mutex mu; optional<DeckSnapshot> latest; uint64_t generation=0; bool dirty=false; string hubInstanceId; atomic<bool> linkUp{false}; };
class DeckBridgeClient { shared_ptr<DeckMailbox> box; thread io; HANDLE stopEvent,wakeEvent; mutex outMu; deque<DeckEvent> out; ... };
```
- `DeckBridgeClient(box, optional<wstring> bridgeFileForTests, const std::atomic<uint64_t>& globalEpoch, uint64_t myEpoch)`；生产默认 `%LOCALAPPDATA%\WinControlBarDeck\hub\bridge.json`（SHGetKnownFolderPath）。测试 harness 显式传临时 state-dir bridge file；不读环境猜测。**epoch watch 不依赖 timer**：IoLoop 每一轮（含未连接退避 `WaitForSingleObject(stopEvent,20)` 分片）及 connect/select/backoff 各阶段都检查 `myEpoch != globalEpoch.load()`；一旦不等，自己置本地退出标志、`box->linkUp=false`、在唯一 owner 线程关闭 socket、退出线程并返回；不重连、不发邮箱更新。它只触碰 mailbox 与两个原子整数，不碰 Hook/XAML。这样即使旧 Hook 在 `SetSite` 后尚未创建 UI timer 就被新 epoch 取代，旧桥也在 ≤20ms 自停，不会与新 Hook 互踢；它从未建过 UI 行，无残余 host。已有 timer 的旧 Hook 由 §5.4 tick 清理 host/票据。
- IoLoop 单线程独占所有 Winsock 对象：任一阶段先查 epoch/stop。WSAStartup；未连接时读 bridge config（每次重连/启动读取，≤4KiB，共享读；已连接缓存不每轮读盘；解析 host/port/token/hubInstanceId，错误限频日志不含 token）。读取后保存 cfg；创建 socket TCP；非阻塞 connect + select writefds/exceptfds 150ms 分片，每片检查 epoch/stop；SO_ERROR==0 才算连接。连上后清残帧、设置 `sendHelloPending=true`，**不置 linkUp / 不接受事件**；发 hello `{"proto":1,"op":"hello","hubInstanceId":...,"token":...}` 完整。随后 nonblocking recv：每次最多4096，拼行；WSAEWOULDBLOCK正常；EOF/error→disconnect handler。recv 完整行 ParseDeckSnapshotUtf8；校验 hubInstanceId==cfg.hubInstanceId；非法整帧丢弃限频日志；有效→lock box 更新 latest/generation++/dirty=true/hubInstanceId；随后在 `outMu` 下：若仍同一连接代次则先清掉队列残量（正常已空）再置 `m_acceptEvents=true`；最后 `linkUp=true`（仅有效帧且hello已发）。Disconnect handler（同一IO线程，唯一清队列者）：closesocket；先 `outMu` 下 `m_acceptEvents=false; m_out.clear(); ++m_connGen`；`linkUp=false`；清残帧/helloPending/cache cfg；backoff 用可被 epoch/stop 打断的 ≤20ms 分片等待共250ms。UI下一tick见linkUp false即清行并取消交互；旧队列不重连后补发。
- outbox（**R3-02 同锁闭合**）：`EnqueueEvent`只锁 `m_outMu`：`if(!m_acceptEvents || stop/epoch无效) return false;` 否则push。`m_acceptEvents` 只在 `m_outMu` 内读写；IO owner 在 disconnect 时同锁先置 false 再清队列；重连后仅首个有效快照才置 true，且置 true 前同锁再清一次残量。因此不存在“断线清完后 UI 又推入并被重连发送”的窗口。容量64满：丢最旧 `change`；若全commit丢最旧（at-most-once已声明）；Enqueue不做IO/日志/锁外调用。hello不进 outbox，由 IO 状态机单独发送，保证首个字节行；事件仅在 hello 完整发送且收到首帧后才被接受/发送。`DeckEvent`含 hubInstanceId/provider/widget/type/valueMilli/layoutRev/leaseEpoch。
- 非阻塞 send：维护当前 hello/event 帧 byte buffer+offset；`send()` 返回 WSAEWOULDBLOCK保留剩余下一轮；错误→disconnect。主循环每次≤20ms：处理 recv（读直到WBLOCK）、处理 pending send、等待 stopEvent? Use `select` timeout20ms on socket; also Peek stopEvent each iteration. For reconnect backoff use WaitForSingleObject(stopEvent,250). Stop: SetEvent(stop); join; thread closes socket; after join CloseHandle/WSACleanup; idempotent. `Start` once. No cross-thread close.
- State logging hook.log: bridge auth/linkup/disconnect at most每状态一次；无 token。

### 5.4 UI timer / 生命周期（关闭 H-01/02/03、NEW-02/05）
- **强引用票**：首次创建 timer 时 `AddRef()` 一次记为 `m_deckTimerTicket=true`；`OnDeckTick` 回调捕获裸 `this` 此时有票保证对象活着。`SetSite(nullptr)` 任意线程只 `m_stop.store(true)`（并原子 requested），**不直接 Stop timer/client，也不释放票**。下一次 UI tick（≤33ms）看到 `m_stop || m_myEpoch!=s_activeHookEpoch.load()` → 执行 `ShutdownDeckOnUI()`：① `RemoveDeckHostOnUI()` 先取消交互移除行；② if host still attached from old tree? Remove handles; ③ `m_deckTimer.Stop(); m_deckTimer.Tick(m_deckTickToken)`撤销；m_deckTimer=null；m_deckTimerHooked=false；④ Stop client/join（IO≤~300ms，尽量短；timer回调内在UI等有界）；⑤ `m_deckTimerTicket=false; Release()`；此后不再触碰this成员。因为票在，外部 Release 不会提前析构。若 dispatcher 已关闭不再 tick：进程退出场景对象/票泄漏至进程结束，无 UAF。`SetSite(nullptr)` 若 never timer started → no ticket；不会析构 until external releases; dtor stops client. 析构断言 ticket false（若 true 说明外部违规；防御性仅在 `GetCurrentThreadId()==UI thread` Stop+Release? Avoid Release this in dtor）；设计上析构只在票释放后发生。
- `EnsureDeckStarted()` called immediately SetSite(non-null) after Advise: creates mailbox/client Start. No dispatcher needed. `SetSite(non-null)` if m_stop already true returns E_UNEXPECTED (single attach).
- First `ApplyConfigOnUI` on UI thread when dispatcher exists and timer null: create `DispatcherTimer`, Interval 33ms, `Tick({this,&OnDeckTick})`, Start, AddRef ticket. Bridge may have latest before timer created.
- `OnDeckTick`: first if `m_stop || epoch mismatch` → ShutdownDeckOnUI return. Else if `!g_clampEnabled.load()` → if host exists RemoveDeckHostOnUI; also cancel states; return. Else try `ConsumeDeckMailboxOnUI(); PumpDeckInteractionsOnUI();` catch log限频。Do not read m_config. Timer revision no heavy if no pending/host? still cheap; can early compare mailbox generation/dirty.
- Old Hook still running when new epoch increments: **两层自停**：① 旧 DeckBridgeClient 的 IoLoop 直接观察全局 epoch（§5.3 构造参数），无论是否已有 timer 都在 ≤20ms 退出并断开 socket，绝不重连；② 若旧 timer 已存在，其下一次 ≤33ms tick 见 epoch mismatch 走 ShutdownDeckOnUI（移除旧 host、停 timer/client、释放票）。若旧 Hook 尚未创建 timer，则它从未建 UI 行，无 host 残留。Hub 只在认证成功时替换 active；旧 socket 退出后新 Hook 的已认证连接保持。新 Build 前防御性移除当前 L1 中遗留的 `WinControlBar_DeckHost` 仅作为额外保险，不承担恢复旧行号职责（旧 timer/RemoveHost 负责）。E2E 重注入（连续 SetSite）须断言不重复行、不抖动。
- Destructor defensive: m_stop=true; if client exists Stop/reset; no XAML operations. Timer already cleaned by ticket before dtor. XAML event handlers live on visuals owned by tree; RemoveDeckHost sets states dead and removes visual.

### 5.5 单 DeckHost（关闭 X-01/02、NEW-06）
- Host type `wuxc::StackPanel` Vertical Spacing0; Name `WinControlBar_DeckHost`；成员 `wuxc::StackPanel m_deckHost{nullptr}; wuxc::Grid m_deckHostL1{nullptr}; int m_deckHostRow=-1; wuxc::RowDefinition m_deckInsertedDef{nullptr};` shifted rows/spans saved with weak refs + expected shifted value maybe. map key→shared_ptr<DeckUiState>; structured `DeckAppliedLayout` vector keys/type/label/glyph/min/max/step/unit/title/order/provider/layoutRev/leaseEpoch.
- Build: local host & rows fully constructed first (suppress not needed initial), if any failure return false untouched. Confirm current `L1Grid` is parent of `SlidersGroup` via walking parents maybe `FindNamedElement` and `VisualTreeHelper::GetParent(sgFe)==l1`. `at=Grid::GetRow(sgFe)` must 0..RowDefinitions.Size; if at==Size use Append (record actual index) or InsertAt validated; choose `Append` when ==Size. Defensive RemoveNamedChildrenFromGrid(l1,"WinControlBar_DeckHost"). Save each current child r/rs; r>=at→SetRow(r+1), record expected new r+1; r<at && rs>1 && r+rs>at→span+1 record expected new span. Append new Auto RowDefinition via `.Append` if at==Size else `InsertAt(at, def)`; store strong `m_deckInsertedDef`. Set host Grid.Row=at, ColumnSpan colCount, append. On exception rollback executed steps reverse using alive parent checks.
- RemoveOnUI:
  - mark all states dead=true,suppress=true (no callbacks), host.IsHitTestVisible(false) if nonnull.
  - Determine currentL1=FindNamedElement("L1Grid") as Grid. If saved `m_deckHostL1` exists and (currentL1==saved L1): restore saved weak elements where still `GetParent(fe)==savedL1` and current row/span==recorded shifted expected → set original. Remove saved RowDefinition: find its index in `savedL1.RowDefinitions()` via IndexOf(object) or fallback verify index then RemoveAt; never remove if absent/other. Remove host from savedL1 children if parent==savedL1.
  - Else if saved L1 not current: still if host parent==saved L1 remove host and restore saved elements that remain parent savedL1? Could be old tree still alive but no longer current; restoring is harmless and cleans if later referenced. Do it whenever parent==savedL1 regardless current. Only don't touch current new L1. Clear fields always. This handles host externally removed while L1 current (restore runs).
- Tick consumption structural:
  - find current toggles/root grid; find current L1 & sg; if missing return pending.
  - If host exists but `GetParent(host)!=currentL1` or applied layout!=latest.layout or `m_deckHostL1!=currentL1`: remove old (above), rebuild all. **v1: any structural change cancels interactions for all Deck widgets** (documented limitation). For single provider fine.
  - If same layout attached: update each state.
- Baseline brightness removal patch as DRAFT2: restore rows/span only for elements still parent==L1; delete RowDefinition via object identity; record actual insertion index when Append. RemoveCustomUIOnUI order Deck first then brightness etc.
- Update UI:
  - def from latest widget. `online=def.online`, effective=def.enabled&&online. If previously effective and now !effective: CancelInteraction(st) before slider.IsEnabled(false). If coming back enabled keep state Idle.
  - `row.Opacity(eff?1:0.5)`, `slider.IsEnabled(eff)`.
  - update label/glyph maybe same layout but content could change only structural includes label/glyph so rebuild; still set text.
  - detail text: if !online => constant `L"Provider 离线"`; else def.detail. `detailText.Text(...)`; `AutomationProperties::SetHelpText` optional.
  - remote value apply per interaction rules §5.6.
- Range configure initial as DRAFT2; `Slider.SnapsTo` check actual SDK maybe default StepValues; set `StepFrequency(step)`, maybe `SnapsTo(wuxp::SliderSnapsTo::StepValues)` if enum available. Test E2E actual values. Ranges min/max from Hub aligned.
- Names unique: host `WinControlBar_DeckHost`; row names index; AutomationIds as planned incl detail `WinControlBar.Detail.local.fan.duty`.

### 5.6 每控件交互状态机（最终；关闭 NEW-04/05、ARCH-09）
枚举 `Idle, PointerActive, Finishing, KeyboardDirty, AwaitingResponse`。字段 alive,suppress,pointerId(0 none),hasPending,pendingValueMilli,lastSentMilli,lastSentValid,lastSendTick,lastInputTick,commitDirty,awaitCommitMilli,awaitUntil。

**事件表（当前状态 × 事件）**

| 事件 | 行为 |
|---|---|
| 新远端快照 update(def) | 更新 st.def/detail/online/effective，不写发送账本。若 `!effective`→CancelInteraction。value 应用：仅当 `Interaction==Idle` 或 `AwaitingResponse` 且 该widget权威 def.valueMilli == awaitCommitMilli → apply value, Interaction=Idle（确认）；若 Awaiting 且 value != awaitCommit → 不写 slider，仅更新 st.def.value（记录最新权威，等超时回滚用）；其他状态不写 slider。`Awaiting` 是否确认只看本widget值相等，绝不因其他generation/其他widget快照清除。 |
| PointerPressed | 先判定主指针：若 `PointerDeviceType==Mouse` 且当前点属性非左键按下则忽略；触摸/笔取首个接触作为主。**仅当 `Interaction==PointerActive` 才视为已有活动指针并忽略第二指针**（Finishing 已在 release 清 pointerId）。先处理旧状态：若 `Finishing` 或 `KeyboardDirty` →立即 `FinalizeInteraction(now)` 收尾旧交互（脏则发旧 commit，不脏则仅回 Idle）；若 `AwaitingResponse`→取消 awaiting（不等待旧确认，新输入优先）。然后 `pointerId=e.Pointer.PointerId; Interaction=PointerActive; lastInput=now; commitDirty=false; hasPending=false; lastSentValid=false;` 不设置 Handled。 |
| PointerReleased (matching pointer) | 若 PointerActive 且 pointer id 匹配→`Interaction=Finishing; finishingTick=now; pointerId=0;` 等下一 tick；不直接发。 |
| PointerCaptureLost / PointerCanceled | 若 PointerActive 或 Finishing → `Interaction=Finishing; finishingTick=now; pointerId=0`（保留 commitDirty 记账；不直接发）。右/中键不进入 PointerPressed；若 CaptureLost 到达而状态不是 PointerActive/Finishing 则忽略。 |
| ValueChanged (not suppress, alive) | 用户来源：`commitDirty=true; lastInputTick=now; pendingValue=new;` 若 `Idle` →`KeyboardDirty`；`AwaitingResponse`→取消awaiting进入`KeyboardDirty`；`KeyboardDirty`保持；`PointerActive`/`Finishing`保持原状态（Finishing期间最终吸附值仍记账本，仍在下一tick最终化）。节流：if !lastSentValid || now-lastSendTick>=33 → SendChange(new),lastSent=new,lastSendValid=true,lastSendTick=now,hasPending=false; else hasPending=true。 |
| LostFocus | 仅若 alive && Interaction==KeyboardDirty → lastInputTick=0 促使下一tick finalize；其他无动作。 |
| Offline/disabled/removed/结构重建 | `CancelInteraction(st)`：无论原状态一律 `Interaction=Idle; pointerId=0; hasPending=false; commitDirty=false; awaiting=false; await fields=0; lastSentValid=false?` 发送账本可清 lastSentValid=false；不发任何事件。若结构重建 state dead=true。重新启用后从 St.def 权威值 apply。 |

**FinalizeInteraction(st, now)**（从 KeyboardDirty/Finishing 或新按下抢占时调用；**必须对任何状态收尾，不得依赖 commitDirty 才清状态**）：
1. 先保存 `bool dirty=commitDirty && alive && effective`；`pointerId=0;`
2. **若 !dirty**：`Interaction=Idle; hasPending=false; lastSentValid=false; await fields=0;` 返回。不发送任何事件。这关闭 R3-01：“按下—不移动—释放”在下一 tick 从 Finishing 正常回 Idle，后续远端 apply/新拖动/键盘都恢复。
3. dirty：value=clamp(slider.Value())→milli；finalM=value。Set `Interaction=AwaitingResponse; awaitCommitMilli=finalM; awaitUntil=now+500; lastInput=now`。
4. 发送：若 `hasPending && pendingMilli!=lastSent`（或 lastSentValid false 且 finalM 任意）则发最终 `change(finalM)`（best effort）；随后 `Send commit(finalM)`。顺序 change 后 commit；Hub latest-wins 使 commit 覆盖未取走的 change。清 `hasPending=false; commitDirty=false; pointerId=0; lastSentMilli=finalM; lastSentValid=true; lastSendTick=now`。
5. 若 Send 返回 false（链路不可接受事件）：`CancelInteraction(st)` 回 Idle；等待远端权威快照/下一 tick UI 按 st.def.value 恢复，不残留 Awaiting。
**PumpDeckInteractionsOnUI(now)** per alive state in map order:
- If !effective/alive Cancel.
- If PointerActive/Finishing && hasPending && now-lastSend>=33: send pending change update lastSent/tick/hasPending false.
- If Finishing && now>=finishingTick+1 (next tick) →Finalize (timer tick spacing already >0).
- If KeyboardDirty && now-lastInputTick>=250ms (lastInputTick==0 means immediate) →Finalize.
- If AwaitingResponse && now>=awaitUntil: rollback `SuppressGuard` slider.Value to st.def.value (latest authoritative milli converted), Interaction=Idle; clear awaiting. Do not send.
- If AwaitingResponse && remote update already matched handled in update.
Also KeyboardDirty idle preview trailing flush: above pointer only; for KeyboardDirty trailing send when now-lastSend>=33 && hasPending as well. General if (PointerActive||Finishing||KeyboardDirty)&&hasPending&&now-lastSend>=33.
- Timer is33ms so keyboard debounce 250ms based lastInputTick updated only user ValueChanged. Great.
- 状态机确定规则（已移除所有问号/待定）：PointerPressed 先保存旧状态→若 Finishing/KeyboardDirty 调 FinalizeInteraction（不脏则回 Idle，脏则发旧 change/commit 进入 AwaitingResponse 等旧确认）→随后新按下无条件覆盖为 PointerActive 并清本地账本（新输入优先，旧 commit 已入队）。Idle/AwaitingResponse 按下直接进 PointerActive，清 awaiting/pending。PointerActive 中另一指针按下直接忽略。所有最终值读取发生在 `Pump` 或下一按下，不在 Released 体内；释放后最后 ValueChanged 仍归 Finishing 记账，下一 tick Finalize。commitDirty 仅由真实 ValueChanged 置 true，所以点击/按住不动不产生幽灵 commit 且不会卡住。
- `SuppressGuard` 保护所有程序化写入 value/min/max/step/rollback；WinRT 事件预计同步，若真机发现延迟则测试记录并在远端 apply 后的下一 tick 前不清 suppress（实现细节以 E2E 验证，不影响契约：程序化更新不得产生用户事件）。
- SendEvent builds DeckEvent with st.def layoutRev/leaseEpoch/hubInstanceId from mailbox current. if Enqueue false Cancel.

### 5.7 Native tests required（全部强制硬门，R3-03）
- 三套 native 测试都必须用 clone 内 MSVC 实际编译运行并归档 stdout/exit code/hash，不得以 E2E 或 Python 测试替代，不得“if time”跳过：① `deck_protocol_tests`：合法/边界（milli 对齐、负数、极值、中文、代理对）/各类非法与截断/重复 key/超限/fuzz + 输出被 Python `json.loads(parse_constant=reject)` 接受；② `deck_bridge_tests`：直接实例化 `DeckBridgeClient` 对接 Python 真 Hub 或同协议 fixture，覆盖 hello 首帧、无效 token 不 linkUp、空闲>2s不断、拆包/多帧、超长丢帧后恢复、断线→linkUp false→清 outbox（发送前断线重连不得收到旧 commit）、认证失败、Hub 关闭/新端口新 token 重连收到最新快照、Enqueue 不阻塞/队列满策略、Stop 有界且幂等、epoch 变化旧 client 无 timer 也自停；③ `deck_state_tests`：把交互状态机抽为不依赖 WinRT 的纯逻辑（回调 sink 记录发出事件、可控时钟/假 slider 值），覆盖按下不动释放→Idle、移动后release下一tick发change+commit恰一次、KeyboardDirty 250ms自动提交/LostFocus加速、Finishing期间ValueChanged、PointerPressed抢占Finishing/Keyboard/Awaiting、Awaiting值匹配确认/不匹配超时回滚/无关新快照不清、离线/禁用/重建 Cancel所有状态、双指针/右键忽略、Send失败回滚。实现可将三者分成单文件 exe；测试源码在工作区 `tests/native/`。

## 6. SDK / fan_sim / skill（最终）
- SDK as DRAFT2 §7 plus: `poll_in_progress`,`too_many_polls`,`rate_limited` transient retry with retryAfterMs/short backoff; lost only superseded/retired/404/401. heartbeats only thread updates lease. initial publish already_claimed loops until retryAfterMs deadline (max e.g. 10s). `patch` send_lock covers whole as above, retries 409 conflict once, 429 up to2. State fields `state_rev,layout_revision,leaseEpoch`.
- Hub restart v1 not auto recover; Provider must restart. SDK health verify hubInstanceId on discover.
- fan_sim: single `publish_gate=threading.RLock()` serializes all state observation and provider.patch calls. State: confirmed_duty=40, confirmed_rpm=2400, preview fields optional, `preview_active`.
   - on_event change(value): under gate: preview_duty=v; preview_rpm=800+40*v; preview_active=true; call provider.patch(detail=f"预览 {rpm} RPM") only! Does NOT patch `value` (authority remains confirmed), maybe also no value. log preview.
   - on_event commit(value): do not hold gate during sleep. Under gate read? commit request; outside sleep latency. Then under gate: actual=quantize(value) [same], confirmed_duty=actual, confirmed_rpm=800+40*actual, preview_active=false; provider.patch(value=actual, detail=f"{rpm} RPM"). If actual != requested hook times out rollback to actual snapshot; our sim actual always equals request due already aligned -> hook confirms. log.
   - periodic loop every0.5s: under gate if preview_active: skip patch (or only heartbeat SDK handles; no patch). else provider.patch(value=confirmed_duty, detail=f"{confirmed_rpm} RPM") [always same; Hub broadcast every state patch even no change? Our Hub will broadcast on each accepted new revision regardless changed, so hook gets authority snapshot. Good. This helps confirm after timeout; and periodic refresh.]
   - Potential event thread change→commit sequential, preview flag set by change then commit clears after latency. Periodic during latency sees preview_active true skip. patch ordering all under gate. Commit handler releases gate during sleep so periodic sees preview true skips. good.
   - graceful duration: finally under gate restore confirmed duty40/rpm2400, preview false; try provider.patch(...); provider.retire(); provider.close(); log exit. If Hub unavailable exceptions caught. Log JSON line thread-safe with lock flush cap rotate1MiB. `--latency-ms`, `--duration`, `--log`, `--hub-file`.
- Skill update semantics: change is preview best-effort, Provider must not treat as authoritative value; commit is final intent best effort; periodic push actual. Since v1 at-most-once, real hardware needs stronger protocol.

## 7. Timing gates / verification
G0 freeze round3. G1 Hub/SDK/fan+tests target≤90min. G2 native compile/protocol/bridge harness baseline≤60. G3 UI/E2E≤120. Docs/cleanup45. If stuck report gaps truthfully. Current prep facts: clone `WCB-Eval-20261226` running auto-login; vmtools installed doctor ok; VS BuildTools compiler works baseline DLL SHA256 `957EE849…66F3`, log in artifacts; Python embed 3.12.10 imported in clone. ROOT baseline hash from qa review.

## 8. Round2 处置索引
| 评审项 | DRAFT-3 条款 |
|---|---|
| ARCH NEW-01/NEW-04/hook NEW-01 路径 | §4 规范同目录；§5.3 同路径+ctor override |
| ARCH NEW-02 / QA2-04 预览权威 | §5.6 per-widget await equal value；§6 fan change only preview detail no value patch；§1 drag only commit required |
| ARCH NEW-03 / QA2-03 限流 | §3.3 cap240 refill120/s + SDK 429 retry + 5s30Hz test |
| ARCH NEW-04 | §3.3 error current rev + SDK retry once; test |
| ARCH NEW-05 / hook H-03/NEW-02 timer旧epoch | §5.4 AddRef票/UI tick自停清理/epoch mismatch shutdown/new Hook防御清旧host |
| ARCH NEW-06 milli边界 | §2 max对齐拒绝 range_not_step_aligned + Decimal half-up |
| hook NEW-03 outbox | §5.3 disconnect clear, linkUp gate, hello separate |
| hook NEW-04 await gen | §5.6取消全局gen判定，per-widget await value |
| hook NEW-05 Cancel/Finishing | §5.6完整状态表/Cancel always Idle/PointerPressed preempts finalize/right-left |
| hook NEW-06 detached host | §5.5 saved L1/definition object identity restore even host external removed |
| hook NEW-07 timeout | §4 reader socket.timeout idle continue absolute deadline |
| hook NEW-08 全量取消 | §5.5 v1明确限制 + E2E单provider |
| hook NEW-09 配置读取/token日志 | §5.3 cache only reconnect, limited size, no token logs |
| hook NEW-10/QA2-05 auth replace | §4 authenticate new before active replacement; invalid doesn't disturb |
| QA2-01 poll ownership | §3.2 poll_owner=(epoch,token), takeover notifies, old poll409 no clear new; SDK transient retry |
| QA2-02 fan TOCTOU | §6 publish_gate covers state read+patch |
| QA2-06 hubInstanceId | §5.2 root required; §5.3 mailbox validates; event line and Hub validates; change clears |
| QA2-07 recover | §1 value40/2400 new epoch + optional recover-input |
| B-03 harness | §5.1/5.7 mandatory native tests in VM |
