# WinControlDeck 实施计划 v0.2（DRAFT-2，第一轮评审修订后）

> 取代 `docs/PLAN-v0.1.md` 的冲突条款；v0.1 中未被本稿否定的背景/侦察事实/非目标仍有效。本轮逐条回应 `docs/reviews/round-1-{arch,hook,qa}.md`。状态：待第二轮复审。

## 1. 范围与 DoD（修订 QA-01/16）

三层：Renderer（注入的通用渲染器）←→ Hub（独立 Python 后端/管理器）←→ Provider（Agent 写的普通进程 + `wcb` SDK）。v1 仍只做 **一个 slider 类型 + inline detail 读数**；不实现真实硬件写入、不自动重连 Hub、不动态加载 DLL。

**客观验收**（每次 E2E 输出 `artifacts/e2e/<UTC>-<runid>/result.json`，每项 expected/observed/status/evidence；任一核心项 fail 则 run failed）：

| 检查 | 通过条件 |
|---|---|
| env/build | VM 内未修改原始基线先编译出 x64 DLL；最终修改版编译 exit0、PE x64、导出 DllGetClassObject/DllCanUnloadNow、sha256 入档；Python 3.12.10 import 与 Hub health ok |
| initial | Hub snapshot `local.fan/duty`: value=40, detail="2400 RPM", online=true；Hook mailbox 收到 seq>0 且 UI host attached 日志；原始截图 `01-initial.png`；若 UIA 可用：AutomationId `WinControlBar.Widget.local.fan.duty` 存在且 enabled、RangeValue=40、详情文本 `2400 RPM` |
| drag | 仅一次真实物理 `vm_mouse_drag`（移动方向/起点终点基于截图与 UIA bounds）；Provider 日志至少 1 条 change、1 条 commit，最后 commit 值 v*∈[20,100] 且为5倍数，v*≠40；最终 Provider 实际 duty=v*、rpm=800+40*v*；Hub snapshot 同值；截图 `02-after-drag.png`；UIA 可得时值/详情一致。change 条数不断言（允许合并）；键盘不算拖动通过 |
| reflect | 最终 detail 改变（RPM 随 duty 变）由 Provider 收到事件后回推，Hub snapshot 与截图相符；不另要求“值不变而 RPM 变”的截图（明确延后） |
| offline | 强制终止 Provider（不调用 retire），≤TTL+2s Hub snapshot online=false；UIA 可得时 IsEnabled=false、详情=`Provider 离线`；截图 `04-offline.png`；离线时对滑块再拖不产生新事件 |
| recover | 新 Provider 进程新 instance 在 ≤TTL+3s publish 成功获新 leaseEpoch；snapshot online=true、新值恢复展示；截图 `05-reconnected.png`；旧 instance 任何调用 409，不得影响新会话 |
| stable | 关闭再打开控制中心（Win+A 两次），UIA 节点数仍 1（或截图+Hub/Hook 无重复日志）；ShellHost PID 存活或系统自动重启后 hook 自动重连成功；提供 `06-reopened.png` |
| cleanup | clone 已停并删除（或如实记录残留）；ROOT vmx 哈希/快照列表前后一致；交付物/artifacts 不含 token/密码/invite 标记 |

若 UIA 在 ShellHost 控件上不可用：保留探针输出，drag 仍必须由 `vm_mouse_drag` 经真实屏幕操作生效（日志可证明）；人工图片判读单列为 `visual_review`，不伪装自动 UIA。键盘只做辅助回归。E2E 不包含真实亮度共存作为阻塞（列为附加，若成本允许执行）。

## 2. 协议常量（统一，ARCH-05/11）

`PROTO=1`；`MAX_FRAME_BYTES=262144`（一行 JSON 不含末尾 `\n` 的 UTF-8 字节数）；`MAX_HTTP_BODY_BYTES=262144`；`MAX_PROVIDERS=32`；`MAX_WIDGETS_PER_PROVIDER=16`；`MAX_WIDGETS_TOTAL=64`；`MAX_ACTIVE_POLLS_TOTAL=32`；`MAX_HTTP_CONNECTIONS=64`；`LEASE_TTL_DEFAULT=6.0s`；`EVENT_WAIT_MAX=25.0s`（SDK 用≤ttl/4）。字符串长度均指 Unicode 码点（Python len）/ C++ 验证 UTF-16 code units 与码点兼容上限同时限制 UTF-8 字节：provider id ASCII；title 1..32 cp/≤128B；label 1..32 cp/≤128B；glyph 1..8 UTF-8 bytes（单码点，PUA/普通符号，不允许控制/代理）；unit 0..8 cp/≤24B；detail 0..64 cp/≤256B。拒绝 C0/C1 控制字符、换行、bidi 控制、未配对代理。布尔不当作数字。所有出站协议行在 Hub 生成后用 UTF-8 编码做长度断言；超限属于内部错误不截断发送。

## 3. Hub 数据模型与状态机（ARCH-01/02/03/07/10）

### 3.1 Provider

字段：`id,title,order,instance,lease_epoch(初始1),layout_revision(初始1),state_rev(0),online(bool),created/heartbeat monotonic,event_epoch(初始1),next_seq(全局事件计数),pending_events: dict[widget_id→{seq,type,value,ts}],widgets OrderedDict,last_state_request`。`hubInstanceId=uuid4().hex`。

### 3.2 会话请求头与接管（fencing）

- 所有 provider 请求带 `X-WCB-Instance`（SDK 每进程新 uuid4 hex）。首次 publish 不带 epoch（或 epoch=0）；Hub 创建返回 `leaseEpoch=1`。之后所有请求必须带匹配的 `X-WCB-Epoch`（整数）。不匹配/缺 epoch → 409 `superseded`（旧会话）或 422 `missing_epoch`（首次 publish 除外）。旧会话任何 heartbeat/state/events/publish/retire 都 409 `superseded`，不刷新时间、不改状态。
- publish：无记录→创建。同 instance+epoch→更新：规范化 manifest 与新状态完全一致则为 no-op 200（不递增 layout、不清事件）；不同则 `layout_revision+=1,state_rev=0`，widgets 替换、state 初始化、pending_events 清空、`event_epoch+=1`、`online=true,last_seen_heartbeat=now`，返回 200。不同 instance：若现有 `online==true` 或 `now-last_heartbeat<=ttl` →409 `already_claimed`（带 `retryAfterMs`，不清旧状态不广播）；若已离线且租约过期→原子接管：`instance=新,lease_epoch+=1,layout_revision+=1,state_rev=0,event_epoch+=1,pending_events.clear,online=true,last_heartbeat=now`，201，旧 epoch 调用全部 409 `superseded`。同 instance 不同 epoch 只有首次返回的当前 epoch 合法，否则 superseded。
- heartbeat：匹配当前 instance+epoch→`last_heartbeat=now`；若原先 offline→online=true 广播。返回 `{ok,online:true,serverTime,leaseTtlSec,leaseEpoch}`。**只有 publish 成功与 heartbeat 更新 last_heartbeat**；state/events/retire 不更新。
- sweeper 每0.25s：`online && now-last_heartbeat>ttl`→online=false，广播一次。`active_polls` 不参与离线判断； Provider 离线仍可 poll 完已排队事件或返回，但不能借此复活（heartbeat 才能）。
- 每 provider 同时最多一个 events 长轮询：`poll_active` bool；已存在→409 `poll_in_progress`。全局活跃 poll≥32→429 `too_many_polls`。poll 等待用 Condition `wait(timeout)` 可被 stop 唤醒。退出只清 poll_active，不改 last_heartbeat。
- retire：仅当前 instance+epoch→删除并 notify；旧会话 409。其他非当前 epoch 的延迟请求不得删除新会话。

### 3.3 状态写（幂等 revision + layout fence）

- `POST state` body 严格字段 `{layout_revision:int>0, revision:int>0, updates:{...}}`，三项必填，未知顶层字段 422。检查 epoch→`layout_revision!=当前`→409 `stale_layout`；`revision<state_rev`→409 `stale_revision`；`revision==state_rev`：若规范化 updates 与保存的上次成功请求完全相同→返回保存的成功响应（幂等重放，不重播/不改）；否则 409 `revision_conflict`；`revision>state_rev`：全量校验→原子应用→保存规范化摘要+响应。新 revision 可跳号但必须递增。成功响应 `{ok,revision,changed,snapshotSeq}`。
- updates 非空、每 widget 存在、只允许 `value/detail/enabled/visible`：
  - **数值定点域**：所有 min/max/step/value 必须量化为 0.001 的整数倍；内部用 `int` 毫单位（round half up: `int(math.floor(x*1000+0.5))` 对正，负值对称 `math.copysign`）。范围绝对值≤1e9 milli（±1e6）；step≥1 milli且≤max-min；value 夹到范围后量化到 `min + floor((v-min)/step+0.5)*step`，若>max夹到max。JSON 输出 `milli/1000`（整数则 int，否则 float 最多3位小数）。格式 `format_value` 用整数 milli：整数值无小数；否则最多3位去尾零/去负零；unit `%` 紧贴，其他非空前加空格。
  - `detail` 模式：内部 `detail_mode:auto|custom`。publish：`detail` 省略或 null→auto；任何字符串（允许空串）→custom。patch：字段省略保持；null→auto；字符串→custom。auto 在 value 改变后重算为 `format_value`；输出快照/响应同时给解析后的 `detail` 字符串和 `detailAuto` bool（Hook 可忽略 bool）。初始 value 后确定 detail。
  - enabled/visible bool。空 updates 422。任何字段校验失败整请求无副作用。
- 规范化成功摘要用于幂等比较（updates 的规范 JSON）。`state_rev` 在新 publish 时归零。

### 3.4 事件邮箱（取代 v0.1 队列/resync）

- Hook 事件经桥：严格 JSON object `{proto:1,op:"event",provider,widget,type:"change"|"commit",value:number,layoutRev:int,leaseEpoch:int}`；校验有限 number、provider 存在、`leaseEpoch`/`layoutRev` 与当前一致（否则丢弃并限频日志；不广播）；widget 存在且 slider；value 按 §3.3 量化夹紧。字段未知忽略以向前兼容；类型错误丢弃。
- **每 widget 单槽 latest-wins 合并邮箱**：`pending_events[widget] = {seq:global_next++, type, value_milli, ts}`，无论之前是 change/commit 都覆盖。不会溢出（≤总 widget 数）；同一拖动的中间 change 自然被最新替换；最终 commit 覆盖 change，直到被 poll 取走；新的用户交互 change 可以覆盖尚未取走的旧 commit，语义为“最新意图优先”。无 resync/reconcile。
- `GET events?wait=<float0..25>`（SDK wait≤ttl/4）：若 pending 非空→锁内取全部按 seq 升序并清空，返回 `{events:[{seq,widget,type,value,ts}],cursor:最后seq或上次,eventEpoch}`。若空且 wait>0→Condition 等至有事件/超时/retire；唤醒后再取。Provider 离线/心跳失效不阻止返回已有事件。`after` 参数 v1 不接受（未知 query 400）；SDK 仅用返回 cursor 做诊断。
- 明确 **at-most-once**：响应丢失/连接断开/Hook桥丢行/Provider 不 poll 时事件可丢失；不重试不 ack。最终一致性由 Provider 收到后回推 state、UI 超时回滚与用户下一次交互保证。文档与 skill 必须写明；真实硬件不得把未确认 commit 当保证（这是模拟示例，仅预览/显示）。
- Hook→Hub 事件在桥断/格式错也可丢；重连后 Hub 当前快照覆盖 UI。

## 4. Hub HTTP/发现/资源限制（ARCH-08/11/12）

- 默认 `--state-dir %LOCALAPPDATA%\WinControlBarDeck\hub`（与原始基线 Hook 的 `%LOCALAPPDATA%\WinControlBar` 分开）。`hub.json`：`{api:1,hubInstanceId,url,port,token,pid,startedAt,leaseTtlSec}`；`bridge.json`：`{proto:1,host:"127.0.0.1",port,bridgeToken}`。均原子写、仅当前用户可读写（用户 LocalAppData 继承 ACL）。`hub.log` 有界轮转简单实现：超过 1 MiB 重命名 `.1` 再新建。测试用临时 state-dir，不碰真实目录。
- 单实例：Win32 `msvcrt.locking(lockfd, LK_NBLCK, 1)` 独占 `<state-dir>/hub.lock`；拿不到→stderr+exit 2。正常退出关闭/删除自己 hub.json。`GET /v1/health` 无鉴权：`{ok:true,name:"wincontrolbar-deck",api:1,hubInstanceId,leaseTtlSec,providerCount,activePolls,hookConnected}`。
- HTTP 只绑 127.0.0.1:0；Bearer token 用 hmac.compare_digest；其他错误同 v0.1。响应头 `Cache-Control: no-store`、`Connection: close`。ThreadingHTTPServer 外层最多 64 并发（信号量 acquire 非阻塞失败 503；`process_request` 包装线程执行后 release；`request_queue_size=64`）；套接字请求超时适当：Thread handler 读 body 5s，长轮询在 wait 上限内不计 read timeout。daemon_threads=True，服务停止后 join 不无限等。
- 认证：除 health 全部需 Bearer。写请求每 Provider 简单令牌桶（容量60，补充6/s）→429 `rate_limited` + `Retry-After:1`；health/events 不计。v1 本机同用户信任模型，token 防其他本机用户/进程；不声称防管理员/同用户恶意进程。
- 端点同 v0.1：publish/state/heartbeat/events/retire/snapshot/health；events 响应更新。错误新增 `already_claimed(409), superseded(409), stale_layout(409), revision_conflict(409), poll_in_progress(409), too_many_polls(429), rate_limited(429), provider_limit/widget_limit(422), snapshot_too_large(422)`。错误 `error` 对象可含 `retryAfterMs`。

## 5. 桥：loopback TCP（替代命名管道；关闭 ARCH-04/13）

> 经评审，同步命名管道在 Python stdlib+ctypes 下的可取消性/句柄所有权风险高、收益低。改用仅 127.0.0.1 的 TCP 控制桥，随机端口+每次启动随机 256-bit bridgeToken，token 只写 `bridge.json`（受用户目录 ACL 保护）。HTTP API 仍是独立端口/独立 token。TCP 是本地 IPC，不出主机。

- Hub `BridgeServer`：`socket(AF_INET,SOCK_STREAM)` bind 127.0.0.1:0 listen(4) settimeout(0.25)。accept 线程循环；新连接若已有旧连接先关闭旧（新连接替换）；设定 TCP_NODELAY、超时0.25s。每连接 reader 线程 recv拼 `\n` 行≤MAX_FRAME_BYTES+1，首行必须是 `{"proto":1,"op":"hello","token":bridgeToken}`，hmac校验失败/2s内未收到→关闭；成功则 `hookConnected=true` 并立即请求广播当前快照。后续每行交 `hub.on_hook_event`，异常只记录；EOF/错误清除自己的连接（按连接代次比较，不误清新连接），`hookConnected=false`。`Stop` 设事件、close listener/conn、join accept/reader（超时2s）。
- **单写者/单槽邮箱**：Hub 状态修改在 state 锁内构造完整不可变快照 dict 并递增 snapshot_seq，然后调用 `broadcaster.submit(seq,snapshot)`（只存最新 pending 并 notify，不做序列化/IO）；HTTP 线程立即返回。独立 `broadcaster` 线程取最新 pending，序列化（缓存 UTF-8 bytes），若有已认证连接则 `sendall` 到 socket（超时0.25，捕获异常→关闭该连接），同一时间仅它写。若发送期间出现更新 seq，循环发送最新，旧中间帧可跳过；已发出 seq 严格递增。连接建立的 hello 也在写者线程发送（先发最新快照）。锁序：任何代码不持 state 锁调用 bridge；writer 不取 state 锁。stop→使 pending 唤醒→close conn→join。
- 快照 schema（utf8 JSON）：`{proto:1,seq,hubInstanceId,connected:true,widgets:[{key,provider,title,order,online,id,type:"slider",label,glyph,min,max,step,value,unit,detail,detailAuto,enabled,layoutRev,leaseEpoch}]}`，仅 visible，按 `(order,provider,id,index)` 排序。Hub 断开/退出不发 connected:false；Hook 自己发现 TCP EOF→清 UI。Hub 启动无 Hook 时只缓存最新快照，连接后发送。最大值由 §2 约束，writer 序列化后断言 ≤MAX_FRAME_BYTES。
- Hub 侧 socket 实现 stdlib `socket/threading`，不依赖 asyncio。

## 6. Renderer 插件（DRAFT-2：纯数据 mailbox + UI DispatcherTimer + 单 owner Winsock 线程 + 单 DeckHost 行）

### 6.1 文件/构建
- `deck_protocol.h/.cpp`（纯 C++ 严格解析/序列化，无 WinRT）；`deck_bridge.h/.cpp`（`DeckMailbox` + `DeckBridgeClient` Winsock）；修改 `hook_tap.cpp`；`build_hook.bat` 源文件追加。链接 `ws2_32.lib`（`#pragma comment(lib,"ws2_32.lib")`）。`build_hook.bat` 改为 `if defined WCB_VSDEV (call "%WCB_VSDEV%") else if exist "C:\BuildTools\Common7\Tools\VsDevCmd.bat" call ... else` vswhere/原默认；我们实际 clone 安装位置 `C:\BuildTools`。
- 另加 `tests/native/deck_protocol_tests.cpp` 用同一 cl 编译纯 C++ 控制台测试（不注入）。

### 6.2 DeckMailbox / DeckBridgeClient（无裸 Hook 指针）
```cpp
struct DeckMailbox { std::mutex mu; std::optional<DeckSnapshot> latest; uint64_t generation=0; bool dirty=false; std::atomic<bool> linkUp{false}; };
class DeckBridgeClient {
 public:
  DeckBridgeClient(std::shared_ptr<DeckMailbox> box);
  void Start(); void Stop(); bool EnqueueEvent(const DeckEvent& ev); // nonblocking
 private:
  void IoLoop(); // sole owner of Winsock socket/handles
  std::shared_ptr<DeckMailbox> m_box; std::thread m_thread; HANDLE m_stopEvent,m_wakeEvent;
  std::mutex m_outMu; std::deque<DeckEvent> m_out; // bounded64
};
```
- 桥线程只捕获 `shared_ptr<DeckMailbox>` 与自身；不持有/调用 Hook。Mailbox `latest` 由桥接收行解析成功后写入（覆盖旧、generation++、dirty=true）。断线仅 `linkUp=false`；UI timer 看到 linkUp false 清行（不清 latest 可保留用于重连首帧）。`linkUp=true` 只在收到首个有效快照后置。重连首帧由 Hub 提供最新完整模型。
- IoLoop（唯一线程拥有 socket）：`WSAStartup(MAKEWORD(2,2))`；每轮 `ReadBridgeConfig()` 读取 `%LOCALAPPDATA%\WinControlBarDeck\bridge.json`（严格小 JSON：host 固定127.0.0.1、port 1..65535、token 64 hex；文件不存在非法则 WaitForSingleObject(stopEvent,250) 重试）。`socket()`、设为非阻塞或短超时，`connect`（非阻塞+select 最多300ms，期间检查 stop）；连接后设 TCP_NODELAY、nonblocking，向 outbox 头部插入 hello 事件（token）优先发送。每轮用 `select` 读集合+短超时(20ms)以及 stopEvent 无法直接 select 用轮询 stopEvent 20ms；读可用字节拼行，每行≤MAX_FRAME_BYTES（超限进入 discard-until-newline并记一次日志），解析失败整帧丢弃限频日志；成功 `PublishSnapshot`。发送：从 `m_out` 依次取，hello 最先；Winsock nonblocking send 部分写循环，若 WSAEWOULDBLOCK 保留剩余到下一轮；错误→关闭 socket、`linkUp=false`、丢弃残帧/hello状态，250ms退避重连。`EnqueueEvent` 锁内 push；若队列≥64：优先丢最旧 `change`；若全为 commit 则丢最旧（commit 在 v1 at-most-once 已知限制）。`Stop`：SetEvent(stop)；`m_thread.join()`（IoLoop select最多20ms响应，Winsock send/recv非阻塞不会卡）；CloseHandle events；join后析构 socket已关。WSACleanup只在线程退出调用。无跨线程 socket close。`Stop` 幂等。
- Socket may block in connect; nonblocking connect with select bounded. DNS none host literal. Winsock messages irrelevant.
- `%LOCALAPPDATA%\WinControlBarDeck\bridge.json` path: `SHGetKnownFolderPath(FOLDERID_LocalAppData)` + suffix; fallback g_dataDir parent? Use known folder. Encoding UTF-8. Bridge token validated by Hub.
- Event serialization in bridge thread: build compact line: `{"proto":1,"op":"event","provider":"...","widget":"...","type":"commit","value":57,"layoutRev":3,"leaseEpoch":1}\n`; ids ASCII regex already from def, no escaping needed but implement JSON escape for defense. value use `std::to_chars` shortest or `snprintf("%.3f")` trimmed; hub quantizes milli. `DeckEvent` includes provider,widget,type enum,value(double),layoutRev,leaseEpoch,eventId? no ack v1.

### 6.3 UI timer 与所有权（关闭 H-01/H-02）
- `WinControlBarHook` 新成员：`std::shared_ptr<DeckMailbox> m_deckBox; std::unique_ptr<DeckBridgeClient> m_deckClient; wux::DispatcherTimer m_deckTimer{nullptr}; bool m_deckTimerHooked=false; uint64_t m_deckAppliedGen=0;` 以及 Deck UI map/host lease 字段（§6.5）。**不再新增从桥线程访问 `m_dispatcher`/`this` 的路径。**
- `SetSite(non-null)`：Advise 成功后立即 `EnsureDeckStarted()`，不依赖 dispatcher：创建 mailbox/Client 并 Start。对象一次性 Attached；**不支持同一 COM 对象 detach 后再 attach**（原始基线语义也是一次绑定）；`m_stop` 不重置，若 SetSite(null) 后再 non-null 直接返回失败/忽略不启动。
- 首次 `ApplyConfigOnUI` 在 UI 线程确认 `m_dispatcher` 后调用 `EnsureDeckTimerOnUI()`：创建 `DispatcherTimer`，Interval 33ms，`Tick({this,&WinControlBarHook::OnDeckTick})`，Start。timer 只在此后存在于 UI 线程。
- `OnDeckTick`（UI 线程，try/catch 全包，不抛过委托边界）：若 `m_stop` 或 epoch 非活跃 return；若 `!g_clampEnabled.load()`（原子镜像 enabled，**不读可能被 watcher 改写的 m_config**）→ 若已有 Deck host 则 RemoveDeckHostOnUI；return。否则 `ConsumeDeckMailboxOnUI()`（§6.6）+ `PumpDeckInteractionsOnUI()`（§6.7）。
- `SetSite(nullptr)`：置 `m_stop=true`；若在 UI 线程（通常）先 `StopDeckTimerOnUI()`（Stop、Tick 撤销、置空）；再 `if(m_deckClient){m_deckClient->Stop(); m_deckClient.reset();}`。不在此处操作 XAML 行（控件中心树可能已销毁，timer 停止即不再更新）。析构同样先 `m_stop=true`、停 timer（若同公寓可）再停/join 客户端、清 map；Client 不引用 this，故即使晚到只写 mailbox。Mailbox 可存活至 shared_ptr 释放。
- Tick handler 捕获 this 只会在 timer 存活且 UI 线程执行；Stop+撤销 token 后不会再有新调用。Deck 控件 event handlers 捕获 this/st weak：RemoveDeckHost 先 mark alive=false 再清 map，已排队委托 checks dead state；COM 对象在进程内非常驻销毁风险与原始基线一致，已显著收窄。
- 原始基线既有 watcher/dispatcher 竞争不改其逻辑；Deck 新线程完全不触碰 dispatcher/m_config。

### 6.4 严格 JSON/protocol（J-01/02/03）
- `deck_protocol` 只接受 RFC8259 子集：UTF-8 严格（`MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS)`；拒绝非法/截断/过长）；转义仅 `\" \\ \/ \b \f \n \r \t \uXXXX`，`\u` 4 hex，高代理必须紧跟低代理合并，孤立代理拒绝；字符串中未转义控制<0x20拒绝；NUL拒绝。数字：手写词法（禁前导零/加号/`.5`/`1.`），整数语义字段用 `from_chars<int64/uint64>` 检查范围；浮点用 `from_chars(double)`（VC14.44支持）或 `_strtod_l` C locale，拒绝非有限/溢出。深度≤32（对象/数组各自计数），整帧≤MAX_FRAME_BYTES；对象重复 key 拒绝；未知字段用同一 parser `SkipValue` 严格跳过；尾随只允许 whitespace。
- 严格整帧原子：任何 schema 错→返回 false 保持旧 mailbox.latest/generation。根必须有 proto=1(整数)、seq 非负整数、connected bool；connected=true 必须 widgets array；`connected:false` 允许省略 widgets（清空模型，seq照常更新）。widget 字段全部必需除 detailAuto 可忽略：key/provider/id ASCII 正则同Hub，key==provider+"/"+id；title/label/unit/detail/glyph 长度；type=="slider"；order int -1000..1000；online/enabled bool；min/max/step/value finite、范围/量化规则；value夹紧；重复 key/widget 拒绝；数量≤MAX_WIDGETS_TOTAL。未知 type 整帧拒绝。
- 输出事件只为 ASCII ids/枚举+格式化数字；不输出不可信字符串。单测 golden 由 Python 生成。

### 6.5 单 DeckHost 行（关闭 X-01/02/03, P-03）
- 放弃“N 行插入”。UI 持有：`wuxc::Grid m_deckHost{nullptr}`? Host 用 `wuxc::StackPanel`（Vertical，Spacing 0）直接作一个子元素；`wuxc::Grid m_deckHostParent{nullptr}`、`int m_deckHostRow=-1`、`bool m_deckHostRowDefAdded=false`、`vector<pair<weak_ref<FrameworkElement>,int>> m_deckShiftedRows,m_deckShiftedSpans`、map key→shared_ptr<DeckUiState>、`DeckLayoutSnapshot m_deckAppliedLayout`（vector keys/types/labels/glyph/min/max/step/unit/title/order/provider/leaseEpoch/layoutRev 逐字段比较，不拼字符串）。
- `BuildDeckHostOnUI(widgets)`：**先在本地构造完整 `StackPanel host` 及全部子行（不挂树）**；若任一抛异常/不合法→丢弃本地对象返回 false，不触碰 L1。确认 `SlidersGroup` 在当前 `L1Grid`、`at=Grid::GetRow(sgFe)` 在 `[0,RowDefinitions.Size()]`；如 at==Size 用 InsertAt(Size) 合法。保存每个现有子元素 r/rs：`r>=at`→r+1；`r<at && rs>1 && r+rs>at`→span+1。`InsertAt(at,Auto)`；设置 host `Grid.Row=at`、`ColumnSpan=max(1,colCount)`、`HorizontalAlignment=Stretch`；`l1.Children().Append(host)`；记录；若中途异常按已执行逆序回滚。每行在 host 内部都是 StackPanel 子项，不触碰 L1 行号。
- 行视觉：每个 widget row `wuxc::Grid` `MinHeight≈54`（不固定死高度，Auto），Margin `(0,4,0,2)`。FontIcon 左 margin volIconX；右侧 `StackPanel`/`Grid` 内容宽 volSliderW margin left volSliderX：header Grid 两列 `*` + `MaxWidth=volSliderW*0.55` 的 detail 列（label/detail TextTrimming CharacterEllipsis、NoWrap/MaxLines1、detail TextAlignment Right Opacity.72 Margin left8），下方 Slider。程序构造顺序先用默认 0..100 范围安全，再通过 `ConfigureRange`（见下）。字体/颜色继承；不硬编码亮暗。`AutomationProperties`：Slider Id `WinControlBar.Widget.<provider>.<id>` Name=label；detail TextBlock Id `WinControlBar.Detail.<provider>.<id>`；host Name `WinControlBar_DeckHost`；row Name `WinControlBar_DeckRow_<index>`（索引唯一，仅调试）。
- `ConfigureRange(slider,min,max,step)`：先以现有范围为新范围扩界（若 min>curMax 先设 Maximum(max)；若 max<curMin 先设 Minimum(min)；否则向外扩），再精确设 Minimum/Maximum/StepFrequency，最后设 Value；全程 RAII `SuppressGuard(st->suppressEvents)`。
- `RemoveDeckHostOnUI()`：若 host 存在，先对 map 所有 state `alive=false; suppress=true`（取消一切 pending，不提交）并 `host.IsHitTestVisible(false)`；从 map 清空移除 event handlers? 行即将丢弃且 alive=false handlers no-op；若 host parent==m_deckHostParent（仍挂原树）：移除 host、按保存记录恢复仍 parent==L1 的元素原 r/span、若 m_deckHostRowDefAdded 且索引<Size 删除该 RowDefinition。若 host 已不在原 parent（树被替换）：不修改旧/新树其它元素，仅释放引用。清所有字段/applied layout；幂等。
- 挂载活性 `IsDeckHostAttachedOnUI(currentL1)`：host非空、`VisualTreeHelper::GetParent(host)==currentL1`、map keys 与 layout 一致、每 row parent==host。Tick每次消费时查找当前 `L1Grid`/`SlidersGroup`（FindNamedElement）；若 host 不存在或 sig 需重建：先若已 detached 直接丢弃旧记录；重新 Build。若 layout 未变且 attached→update in place。如果 host 挂在旧 L1 但当前命名元素变新→RemoveDeckHostOnUI (old parent check may restore old l1 if still alive; then find new). Hook 重建 L1 后下一次 tick 自动重挂载。
- 修改原始基线 `RemoveBrightnessUIOnUI`：保留原行为但修复记录丢失：即使 `m_brightnessRow` 已脱离，只要 `m_addedBrightnessRowDef` 且 insertRow 在范围有记录则删除定义；存 `m_brightnessRow` parent 检查再恢复行号；`Append` 时 `m_brightnessInsertedRow=actual index`。这是对原始基线的必要健壮性修补，写进 diff 说明。`RemoveCustomUIOnUI` 先 `RemoveDeckHostOnUI()` 再 `RemoveBrightnessUIOnUI()`，LIFO；Deck 单 host 一次偏移与亮度互不干扰。
- 兼容亮度 off/on 作为 E2E 附加测试；主机无渲染不能测，VM 若时间允许。

### 6.6 Mailbox 消费
`ConsumeDeckMailboxOnUI()`：
1. 读 `m_box->linkUp`；锁 mailbox 取 generation/dirty/latest copy（not optional）。
2. 若 `!linkUp`：若 host 存在 RemoveDeckHostOnUI；重置 applied layout/UI；return。
3. 若 `!dirty && generation==m_deckAppliedGen && host attached && layout matches latest`：只做 update from latest（处理交互 flush）；否则把 latest.widgets 作为目标。无 widgets→Remove host return。
4. 找 `TogglesGroup/RootGridView` 确认已就绪；找当前 L1/SlidersGroup 失败→保留 dirty=true 下 tick 重试。若需要结构重建且某控件处于 PointerActive：**延后重建**（只更新现有 detail/online 状态），记录 pendingLayout。等交互 finalize/取消后再重建。若 widget 被移除或 layoutRev 改变：属于取消路径→立即 Remove/rebuild（alive=false 防提交）。v1 可简化为：任何结构变化时先对所有 state 调 `CancelInteraction`（alive 旧 state=false），再重建，指针拖动被中断则不发 commit；符合“拖动中删除/新布局取消”。但这可能让 Provider 热更新同一 layout 不重建。Layout key includes layoutRev/leaseEpoch; only changes on publish. Remove/re-add on provider reconnect new leaseEpoch will cancel drag; okay. So implement cancel-on-structural-change.
5. 每 widget `UpdateDeckUi(st,def)`：
   - `st->def=def`; eff=def.enabled && def.online; effective disable. Detail= online?def.detail:L"Provider 离线"; if offline or disabled mark? **If !online** cancel interaction first alive perhaps state remains but pending cleared; disable slider. If enabled returns, allow again. Label/glyph update only on rebuild? layout fixed; but content can update each tick.
   - Remote value apply only when `!st->suppress && st->interaction==Idle && !st->awaitingResponse`（or awaiting response accepted when snapshot gen > awaitGen）。 On apply `SuppressGuard` set Value; catches stale.
   - `row.Opacity(eff?1.0:0.5)`, `slider.IsEnabled(eff)`; setting IsEnabled false can raise capture lost; set state alive? We use CancelInteraction before disabling if offline/disabled. alive remains true but pending cleared. 
6. mark `m_deckAppliedGen=gen`, dirty=false.

### 6.7 交互状态机/节流/回推（关闭 U-01..04, ARCH-09）
每 `DeckUiState`（shared_ptr，UI线程独占）：`enum class Interaction { Idle, PointerActive, KeyboardDirty, Finishing, AwaitingResponse }`；字段 alive=true,suppress=false,pointerId=0,hasPending=false,pendingValue,lastSentValue=NaN,lastSentAny=false,lastSendTick=0,lastInputTick=0,commitDirty=false,awaitStartGen=0,awaitUntil=0。

| 事件 | 动作 |
|---|---|
| PointerPressed (AddHandler handledEventsToo=true) | 只接受主键/触摸（若可获得指针设备类型；至少忽略鼠标右键 `PointerDeviceType` 或 `PointerUpdateKind`? 简化认所有非右键；记录 `e.Pointer.PointerId`）；若当前 Idle/KeyboardDirty 则先 Finalize 键盘 pending？键盘 dirty 有未提交值且 pointer 新交互：先 finalize 旧值发 commit 再开始 pointer。置 PointerActive, pointerId, commitDirty=true,lastInputTick=now。不设 Handled。 |
| ValueChanged | 若 suppress/!alive 返回；用户来源（无论 pointer 或键盘）；`userDirty` implicit commitDirty=true; lastInputTick=now; if PointerActive保持；else Interaction=KeyboardDirty（若 Idle/Awaiting? 新用户输入覆盖等待权威→取消 awaiting，进入 KeyboardDirty）。节流：now-lastSendTick>=33ms或!lastSentAny → Send change(newValue),lastSentValue=new,lastSendTick=now,hasPending=false；否则 pendingValue=new,hasPending=true。 |
| PointerReleased/CaptureLost/Canceled | 若 Interaction==PointerActive 且（CaptureLost 或 同 pointerId）：置 Finishing，不在此同步发事件；确保 alive。 |
| LostFocus | 若 KeyboardDirty→lastInputTick=0（下一 tick finalizes）；若 Finishing不受影响。 |
| Timer tick `PumpInteractionsOnUI` | ① 若 Finishing：发 pending change（若有）再在当前 `slider.Value()` 夹紧有效后若 commitDirty → Send commit(final)，清 pending/commitDirty,lastInput=now；进入 AwaitingResponse; awaitStartGen=box.generation; awaitUntil=now+500ms。② 若 KeyboardDirty 且 now-lastInputTick>=250ms 且无待用户继续 → 同 finalize。③ 若 PointerActive/KeyboardDirty 且 hasPending 且 now-lastSendTick>=33 → 发 pending change，更新账本。④ AwaitingResponse：若 now>=awaitUntil 且期间 mailbox generation<=awaitStartGen（无新权威快照）→ SuppressGuard 将 slider.Value 恢复为 st->def.value（最后权威）、清 awaiting。若有新快照，Consume 在 update 时应用并清 awaiting。⑤ 若 state被取消 alive=false→no-op。 |
| 远端快照 update value | 仅当 Interaction==Idle 或 AwaitingResponse（有新快照时应用权威 value并→Idle）或 KeyboardDirty? 不允许覆盖用户未提交键盘值。PointerActive/Finishing/KeyboardDirty 时不写 slider.Value；继续更新 detail/label/enabled但若 !online/!enabled 需 Cancel。 |

- `Send change/commit` 使用当前控件 `layoutRev/leaseEpoch` 打包 `DeckEvent` 入 Client outbox；`outbox full` 丢旧 change，commit 保留（client.EnqueueEvent 返回; 最新 commit 不因单次 push 失败丢? 队列满全commit理论罕见，v1 at-most-once documented; Enqueue commit if full drop oldest commit too, UI awaits timeout回滚）。无 ack from Hub；回推 state 的广播即 authority。
- `CancelInteraction(st)`：`pending=hasPending=false; commitDirty=false; awaiting=false; if(Interaction==PointerActive/Finishing) pointer cancel state Idle`；用于 alive=false/离线/禁用/结构重建/RemoveHost。事件仍可能从已禁用 slider 来，检查 alive && current map state pointer matches。
- `SuppressGuard` RAII bool& sets true, restore old on exit even exception.
- Keyboard idle commit 250ms still works if focus retained; LostFocus accelerates. Pointer release commits next tick, after final ValueChanged. Right-click ignored; second touch only active pointer releases first? Only matching id or CaptureLost. Good.

### 6.8 生命周期细节汇总（要改的位置）
`hook_tap.cpp`：includes `<memory>,<optional>,<mutex>,<atomic>,<deque>,<string>,<vector>,<algorithm>,<cmath>,<cstdint>,<cstdio>`；成员；ctor/dtor；`SetSite`；`OnVisualTreeChange` 不新增 dispatcher 写入（保留原始基线）；`RemoveCustomUIOnUI` 加先 RemoveDeckHostOnUI；`RemoveBrightnessUIOnUI` 修补；`ApplyConfigOnUI` 在 `RestoreAll` 后按 g_clampEnabled? 原逻辑当 enabled false branch returns; when enabled call `EnsureDeckTimerOnUI()` at start and build deck through tick or call `ConsumeDeckMailboxOnUI()` near end after brightness/footer; `RestoreAllOnUI` 清除 host 但 timer 可继续 tick（会看到 disabled? g_clampEnabled stores enabled in Apply; watcher sets when reload; yes g_clampEnabled.store(m_config.enabled) already at lines 2072/617/2458; RestoreAll triggered when !enabled). `m_stop` not reset; one-shot attach. `EnsureDeckStarted` called SetSite immediately after Advise. Timer started first Apply when dispatcher known.
`BuildDeckRowsOnUI` etc in new `deck_ui` code inside hook_tap.cpp or separate `.cpp` needing private class access; easier keep methods inside class in hook_tap.cpp while protocol/bridge separate. Fine.

## 7. SDK（关闭 ARCH-08, QA-10/11）
- `Hub.discover(path=None)`: path→$WCB_HUB_FILE→`%LOCALAPPDATA%\WinControlBarDeck\hub\hub.json`; GET health verify hubInstanceId matches file; unavailable/invalid DiscoveryError. No caching beyond.
- `hub.provider(id,title,order=100)` instance=uuid4().hex; state INIT.
- `Provider.publish(slots)` initial no epoch; store `leaseEpoch,layoutRevision,stateRev,leaseTtlSec`; set ONLINE; start two daemon threads: heartbeat every max(0.3, ttl/4), event poll loop GET events wait=min(2.0,max(0.1,ttl/6)), dispatch callback; errors send lost event, stop loops. No auto reconnect/republish v1 documented.
- `Provider.patch(widget_id,**fields)` / `update(dict)`: one `send_lock` held across increment? Need revision assignment + HTTP + response bookkeeping all inside send_lock. revision=state_rev+1; POST with layout_revision, revision, updates; on success update state_rev=captured. No concurrent out-of-order. For detail auto semantics: fields can value, detail None→JSON null, enabled, visible. `last_response`.
- Event callback `Event(seq,widget,type,value)`; on_event callback serial event thread; exception logged stderr continue. Callback may call patch (send_lock separate; fine). close from callback: raise RuntimeError("close from callback") or set stop not join current; plan simpler documented no close in callback. `close()` sets stop, closes active socket? Using urllib with timeout wait+2 max4s; socket closed by timeout; join heartbeat/events max5s each bounded; idempotent. If called from event thread raise. `retire()` uses current epoch, on success CLOSED and close. Context manager `__exit__` calls close (not retire); example explicit finally.
- State on errors: 409 already_claimed before initial -> retry after retryAfterMs until deadline? For recovery E2E new Provider starts after Hub already marked offline so succeeds. If starts early during TTL, SDK publish can receive already_claimed with retryAfterMs; implement `publish(wait_for_lease=True)` loop sleeps retryAfterMs+50 up to e.g. 10s; that helps. For normal. On superseded from any call -> state LOST, stop loops, raise HubError; event thread can't raise to caller, store `provider.lost_error` and optional `on_lost`. Keep simple.
- HTTP transport: `urllib.request` opener no proxies, each call builds Request; for events timeout=wait+2. `HubError` parse error object fields `code,message,retry_after_ms`.
- `Provider.heartbeat_once()`.

## 8. fan_sim / skill
- Backend sim with lock: `commit_requested_duty` after latency; maintain `display_duty/display_rpm` updated optimistically on change previews. on_event in SDK event thread: change→ lock set display_duty=v, display_rpm=800+40*v, provider.patch(value=v,detail=...); log preview. commit→ compute actual quantized v (already), sleep latency outside lock, lock set actual=display=actual,rpm; patch(value=actual,detail=actualrpm); log commit with requested/actual. Periodic main loop every0.5s: lock read current display/actual both same maintained; patch(value=display_duty,detail=display_rpm) as telemetry heartbeat; because display only changed by callbacks/main? Main doesn't overwrite preview with backend old actual. Simpler all state update under lock in on_event. This prevents QA-10 stale overwrite. Logs JSON lines with lock+flush, rotate size maybe 1MB. Graceful `--duration` or SIGINT/KeyboardInterrupt: finally restore_auto sets display duty40 rpm2400, attempt patch/retire catching HubError, close, log exit.
- skill docs updated to new semantics (at-most-once, latest-wins), instance/epoch hidden by SDK, `detail` semantics, no injection, sample.
- Real hardware safety note.

## 9. Tests（扩充 ARCH-14/QA-12/13）
Host Python unittest real sockets:
- test_model: milli rounding incl negatives/half, format, detail auto/custom, validation boundaries.
- test_api: auth/paths/body limits/Content-Type/NaN/bool-not-number; provider limit/widget total; publish no-op vs layout rev; already_claimed/retryAfter, TTL expiry offline, takeover epoch++, old epoch every endpoint 409, heartbeat revive; state required layout/revision, stale_layout/stale_revision/revision_conflict/idempotent replay same body, atomic invalid; visible filter, sort; events latest-wins/commit replaces change/consume clears/one active poll/too many/heartbeat-only lease even during long poll; retire wakes; rate limit maybe; concurrency: concurrent state under send_lock? Direct API clients revisions unique. Snapshot seq strictly increasing observed via bridge or test broadcaster. discovery/cleanup/single instance.
- test_bridge: real loopback with unique temp state dir; fake hook client auth hello -> gets latest snapshot; invalid token rejected; patch->broadcast seq increasing; slow/nonreading client (shutdown receive buffer? connect no recv small data still buffer large; set SO_RCVBUF low and many patches) ensure HTTP returns fast; disconnect/reconnect latest only; malformed/oversized lines ignored; events valid accepted/stale layout dropped; stop <2s with idle and nonreading clients.
- test_sdk: real Hub subprocess; publish/wait lease takeover; heartbeat keeps online over >2 TTL; event callback + patches; concurrent threads patch no unexpected409 final state equals highest serialized; on_event exception doesn't kill; retire/close idempotent bounded; lost after retire. fan_sim duration run with temp log verify events/deterministic preview not overwritten.
- test_native compilation in VM: compile `deck_protocol_tests.cpp` with cl; run golden + malformed/fuzz. Bridge harness maybe compile C++ DeckBridgeClient with tiny console against Hub? Could skip full harness if E2E, but QA major. We can implement a small `--bridge-selftest`? Time. Plan says native protocol tests mandatory; bridge client tested via E2E/reconnect maybe. Could create `tests/native/deck_bridge_tests.cpp` using same classes connecting to Python Hub test server; maybe later if time.
- VM E2E as §1 with UIA probe best effort. Also brightness on/off optional additional; reopen mandatory. Cleanup secret scan.

## 10. 实施门/时间盒
G0 文档+二三轮评审冻结；G1 主机竖切（Hub/SDK/fan）+tests green；G2 native protocol tests + baseline compile；G3 UI/E2E. 工具链已在 clone 准备：BuildTools 14.44.35207、Windows SDK 10.0.26100.0、Python 3.12.10 embed（SHA256 4acbed...a3c3）、vmtools 1.3.1 doctor ok、autologon 仅 clone。若 DLL 无法编译或 UI 无法显示，保留真实失败证据，不伪称 DoD。最终清理 clone/秘密/ROOT校验。
