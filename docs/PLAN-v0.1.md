# WinControlDeck 实施计划（v0.1，待评审）

> 状态：DRAFT-1，尚未进入实现。本文是交给子 Agent 评审的对象；每轮评审后的修订记录放在 `docs/reviews/`。
>
> 工作区：`Control_panel_editor`。基线源码：`baseline-snapshot/24H2`（原始基线 `c722837875`）。

## 1. 目标与验收口径

把 WinControlBar 从“硬编码改控制中心”改造成一个可编程的通用控制面：

1. **Renderer（渲染插件）**：预先构建、注入系统控制中心宿主进程的通用 XAML 渲染器。只认识受约束的控件模型（v1 为 slider + inline detail），不认识风扇/温度/任何业务。业务侧只通过本机 API 推数据、收事件。
2. **Hub（模块化后端/控制面板管理器）**：独立于 ShellHost 的用户态进程。维护 Provider/控件模型、租约、事件队列、排序、离线状态；对外提供 localhost HTTP+JSON API，对内通过命名管道向 Renderer 推送快照、接收 UI 事件。
3. **Provider（Agent 产出物）**：普通 Python 进程，通过随附 SDK `wcb` 调 Hub API。Agent 不需要修改、编译、加载任何注入代码。
4. **Skill**：工作区内可复制的 `wincontrolbar-widgets` skill 文档与示例，教 Agent 按 API 写 Provider。
5. **VM 验证**：在从 ROOT VM 快照 `1` 克隆的隔离测试机中完成构建、部署与真实 Win11 26H2 控制中心内的端到端验证；证据放 `artifacts/`。

**完成定义（DoD）**

- 工作区包含：可重复构建的源码、构建产物（修改后的 `WinControlBar.Hook.dll`）、Hub 后端源码、Python SDK、模拟风扇 Provider、Skill、测试与文档。
- 主机自动化测试全绿（API/状态机/边界/桥接）。
- 隔离 VM 中：Hub 与模拟风扇 Provider 运行；原版 WinControlBar 宿主程序用我们的 Hook 注入 `ShellHost.exe`；打开 Win+A 控制中心能看到由 API 发布的“风扇”滑条及实时 RPM 文案；拖动滑条后 Provider 收到 change/commit，回推状态后 UI 文案刷新；Provider 停掉后控件灰显/离线。留存截图与脱敏事件日志。
- ROOT VM、宿主机系统配置、用户全局 skills 目录均不做持久修改；临时 clone 测试后关闭/删除。

**非目标（v1 明确不做）**

- 不实现真实风扇硬件写入，只用 `SimulatedFanBackend` 验证架构；真实后端由具体硬件的 Provider/Broker 另行实现。
- 不验证 21H2–23H2（仅以 24H2–26H2 的 `ShellHost.exe` 验证）；不改 WinControlBar 原生卡片过滤/亮度等功能。
- 不加载第三方编译型 DLL 插件，不向 Renderer 发送原始 XAML/脚本。Provider 是普通进程。
- 不把 Hub 提权；API 只绑定 loopback。v1 Renderer 只消费 `slider`（`detail` 字段就是实时数据读数）；toggle/button/readout 在协议中预留，不在本次实现/验收范围。

## 2. 已完成的侦察事实

- 宿主机：有 .NET 10 runtime、Python 3.14、git、curl、PowerShell；**无 .NET SDK、无 MSVC/Windows SDK**。构建工具在 VM clone 内安装，最终只把产物/日志拷回工作区。
- VMware Workstation 已装；`vmrun`、`vmcli`（MKS 截屏/键盘）可用。`vmware-mcp` REST 8697 未运行，MCP `vm_list` 返回 `All connection attempts failed`；因此宿主机电源/快照/克隆走 `vmrun`，客户机内走部署后的 vmtools（首选）或 `vmrun -gu/-gp` 回退。
- ROOT VM：`E:\VM\VMWARE\Windows 11 x64 ROOT\Windows 11 x64 ROOT.vmx`，快照 `default`、`1`；当前未运行。
- 已从 ROOT 快照 `1` 创建 linked clone：`E:\VM\VMWARE\WCB-Eval-20261226\WCB-Eval-20261226.vmx`，MAC `00:0c:29:dc:38:00`，NAT IP `192.168.224.130`。只操作该 clone。
- Clone：`pc` 属于 Administrators，VMware Tools 运行中，`vmrun runProgramInGuest` 非交互可执行且 High Integrity；OS 为 `10.0.26300.9168`、DisplayVersion `26H2`、CurrentBuild `26300`、ProductName `Windows 10 IoT Enterprise`；C 盘约 245 GB 可用；可访问 GitHub raw。
- Clone 内无 dotnet、无 cl、无 Windows Kits、无 vmtools `VmAgent`；仅 PowerShell 5.1 + `curl.exe`。凭据由用户提供，不写入交付物。
- 24H2 基线：`HookInjectorService.TryAttach` 把 `WinControlBar.Hook.dll` 路径传给 `Windows.UI.Xaml.dll!InitializeXamlDiagnosticsEx`；Hook 是进程内 COM 服务器；`WinControlBar.exe` 是启动器/守护者，不参与渲染。故可把官方 release exe 当注入宿主，只替换同目录 Hook DLL。

## 3. 工作区目录（最终交付布局）

```
Control_panel_editor/
├─ docs/
│  ├─ PLAN.md                    # 本文件（评审后更新版本号）
│  ├─ ARCHITECTURE.md            # 最终实现说明/时序
│  ├─ API.md                     # Provider HTTP/事件契约
│  ├─ TEST-REPORT.md             # 主机+VM 验证结果与证据索引
│  └─ reviews/                   # 每轮评审意见与关闭记录
├─ src/
│  ├─ WinControlBar/24H2/...     # 完整 24H2 源码；仅修改 Hook
│  ├─ deckhub/                   # Python 标准库 Hub：__init__ __main__ hub model api bridge discovery logging_util
│  └─ sdk/wcb/                   # Agent 用 SDK（stdlib only）：__init__ client models errors
├─ examples/fan_sim/provider.py  # 模拟风扇 Provider
├─ skill/wincontrolbar-widgets/  # SKILL.md + references + scripts/wcb 副本
├─ tests/                        # unittest 主机测试
├─ tools/                        # vm/ 客户机控制辅助；e2e_vm.py；构建驱动
├─ artifacts/                    # 构建日志、截图、脱敏 JSON、hash
+└─ dist/                         # 最终产物（构建生成）
```

`baseline-snapshot/` 保留为原始基线原始快照；源码修改只发生在 `src/WinControlBar/` 与新增目录。

## 4. Hub 后端设计（`src/deckhub/`）

### 4.1 运行形态与参数

- `python -m deckhub --state-dir <dir> [--port 0] [--lease-ttl 10] [--pipe-name WinControlBar.Deck.v1] [--no-bridge]`。
- 默认状态目录 `%LOCALAPPDATA%\WinControlBar`；`hub.json` 写到 `<state-dir>/hub.json`，日志 `<state-dir>/hub.log`。测试用临时目录，绝不碰真实用户目录。
- 仅绑定 `127.0.0.1` 随机端口。`token=secrets.token_urlsafe(32)`。`hub.json` 原子写（临时文件+`os.replace`）：`{api:1,url,port,token,pid,pipe,startedAt,leaseTtlSec}`。正常退出且文件仍属于自己时删除。
- 日志同时 stderr 与 `hub.log`（追加、flush）；只记方法/路径/状态/耗时/providerId，不记 token/Authorization/完整请求体。
- Ctrl+C/SIGTERM 优雅退出：停止 HTTP、关闭桥、删 discovery。同 state-dir 可由发现文件 pid 防重复；测试隔离目录即可。

### 4.2 数据模型（`model.py`）

- `Widget(provider_id, widget_id, type, label, glyph, unit, detail, min, max, step, value, enabled, visible, order_index)` dataclass。
- `Provider(id, title, order, online, layout_revision, instance, last_seen, active_polls, state_rev, widgets: OrderedDict[str,Widget], events: deque[dict], next_seq:int, resync_required:bool)`。
- 全局 `HubState` 持有 `RLock` 与 `Condition(lock)`；所有修改在锁内。另有只读 `snapshot_seq`，每次模型/状态变化递增。

### 4.3 输入验证（硬约束）

- body ≤256 KiB；`Content-Type` 必须 application/json（允许 charset）；UTF-8 严格；顶层 object；`json.loads(parse_constant=reject)` 禁 NaN/Infinity。
- provider id `^[a-z0-9][a-z0-9._-]{1,47}$`；widget id `^[a-z0-9][a-z0-9._-]{0,47}$`。
- provider：`title` 1..32 字符、`order` int -1000..1000 默认100、可选 `instance` 字符串 1..64（SDK 自动生成 uuid hex；不传则服务端不校验实例），`slots` object 仅允许 `quick.sliders`（其他 422 `unsupported_slot`）。
- 每 provider ≤16 widgets；manifest 内 id 唯一；v1 `type` 只允许 `slider`（否则 422 `unsupported_widget_type`）。
- slider：`label` 1..32 默认 id；`glyph` 可选 UTF-8 ≤8 字节、不允许控制字符；`min,max` 有限数且 `-1e6<=min<max<=1e6`；`step` 有限 `0<step<=max-min`；`value` 默认 min，夹到 `[min,max]` 并量化 `min + round((v-min)/step)*step`（四舍五入用 floor(x+0.5) 避免银行家舍入差异，最终夹紧 max）；`unit` ≤8；`detail` ≤64，缺省/空串由 `format_value(value,unit)`；`enabled/visible` bool 默认 true。
- `format_value`：整数值无小数；否则最多3位小数去尾零；unit=`%` 紧贴，其他非空单位前加空格。
- state patch：`{revision?: int, updates:{widgetId:{field:value}}}`；`revision` 若给必须 int 且严格大于该 provider 上次 `state_rev`，否则 409 `stale_revision`；成功后 `state_rev=revision`。updates 非空；每字段校验：`value` 同上量化、`detail` ≤64 字符串（空串→自动格式）、`enabled/visible` bool；未知字段/类型错 →422 `invalid_patch`；未知 widget→404 `widget_not_found`。全量校验后一次性原子应用，不产生半更新。
- 拒绝请求不改变状态、不广播。
- 数值输出均 JSON number；bool 不接受为 number（Python 中 bool 是 int 子类，需显式排除）。

### 4.4 状态机与租约

- `POST /v1/providers/{id}/publish`：新 id 创建；已存在则要求 instance 匹配（首次 publish 带 instance 时保存；后续不匹配→409 `superseded`；旧 Provider 调用也 409）。替换 manifest、清空旧事件与 `state_rev`、`online=true`、`last_seen=now`、`layout_revision+=1`。返回 `{ok,provider,revision,acceptedWidgets,leaseTtlSec}`。
- `POST /v1/providers/{id}/heartbeat`：若存在/instance 匹配则 `last_seen=now`；若原离线→online=true 并广播。返回 `{ok,online:true,serverTime,leaseTtlSec}`。任何合法 provider 调用都刷新 `last_seen`。
- `GET /v1/providers/{id}/events?after=<seq>&wait=<0..25>`：进入 `active_polls+=1`；等在 Condition 上直到有 `seq>after` 的事件/超时/retire；最多返回256条/批；`cursor`=返回的最后 seq，如无事件=`max(after, next_seq-1)`；退出 `active_polls-=1,last_seen=now`；instance 经 header 校验。`after` 大于当前 cursor 或缺失按当前 cursor 处理（只收后续）。`resync_required` 表示中间有 change 被丢弃。retire 时唤醒等待者。
- `POST /v1/providers/{id}/retire`：删除并广播；之后404 `provider_not_found`。SDK finally 调用。
- sweeper 每0.25s：`active_polls==0 && now-last_seen>ttl` → online=false 广播一次。离线仍出现在快照 `online:false`；Renderer 禁用/灰显。心搏/调用可复活。没有持久化：Hub 重启后 Provider SDK 需自动重连重发（见 §6）。v1 先实现 SDK 重连检测（404→后台重新 publish/patch 最新状态）；若时间不足至少文档说明 Provider 由启动器重新拉起，评审决定。
- `GET /v1/health` 无鉴权：`{ok:true,name:"wincontrolbar-deck",api:1,leaseTtlSec,providerCount,hookConnected}`。其他都要 `Authorization: Bearer <token>`，比较用 `hmac.compare_digest`。错误统一 `{"error":{"code","message"}}`。

### 4.5 HTTP 路由（`api.py`）

`ThreadingHTTPServer` + `BaseHTTPRequestHandler`（daemon_threads、allow_reuse_address）。一致 `send_json`、`Content-Length`、`Connection: close`；路由严格。

| 方法/路径 | 成功状态 | 说明 |
|---|---|---|
| GET `/v1/health` | 200 | 无鉴权 |
| POST `/v1/providers/{id}/publish` | 201 新建 / 200 更新 | revision |
| POST `/v1/providers/{id}/state` | 200 | `{ok,revision,changed:[ids],snapshotSeq}` |
| POST `/v1/providers/{id}/heartbeat` | 200 | |
| GET `/v1/providers/{id}/events` | 200 | 长轮询 wait 0..25 |
| POST `/v1/providers/{id}/retire` | 200 | |
| GET `/v1/snapshot` | 200 | 完整模型调试 |

错误：400 invalid_json/bad_request；401 unauthorized；404 not_found/provider_not_found/widget_not_found；405 method_not_allowed；409 stale_revision/superseded；411 length_required；413 payload_too_large；415 unsupported_media_type；422 各校验码；500 internal_error（只回通用信息）。不提供 CORS。provider calls 的 `X-WCB-Instance` header 若 provider 有 instance 则必须匹配，否则 409。

### 4.6 快照与事件语义

- 任何变更调用 `state.changed()`→递增 `snapshot_seq`→`bridge.broadcast(snapshot)`。bridge 未连接只更新缓存，连接后立即发当前快照。
- 快照只含 visible widget，按 `(provider.order, provider.id, order_index, widget_id)` 排序；每项字段含 `key=provider+"/"+id, provider, title(provider title), order, online, id, type, label, glyph, min, max, step, value, unit, detail, enabled`。
- UI 事件由 Hook 经 bridge 进入：校验行 JSON→`hub.on_hook_event(obj)`。provider 必须存在且匹配其 instance（管道只桥接当前 Hook，instance 用 provider 当前 instance 无需 Hook 提供）→ widget 存在且 slider→`type in {change,commit}`→value 有限数字→夹到范围/量化。追加 `{seq,provider,widget,type,value,ts}`；通知 Condition。
- 队列容量2048：满时丢最旧 change（commit 不丢）；仍满则丢最旧任意并置 resync。若队尾紧邻的是同 widget 的 change 且当前也是 change→替换其 value 并保留 seq/ts 更新，不新增；commit 始终新增并带最后值。
- Provider 的 state patch 不产生 UI 事件；Provider 是权威数据源。

### 4.7 Bridge 服务端（`bridge.py`）

- Windows named pipe `\\.\pipe\<pipe_name>`：duplex、byte 模式、byte read、blocking wait、unlimited instances、64KiB out/in、`PIPE_REJECT_REMOTE_CLIENTS`。ctypes 显式声明所有 kernel32 函数 argtypes/restype（句柄 `c_void_p`，64位安全）。
- `accept_loop` 线程：CreateNamedPipeW→ConnectNamedPipe 阻塞→保存 conn→`read_loop` 循环 ReadFile(4096) 拼 `\n` 行（单行≤64KiB，超限丢弃到下一换行）→`hub.on_hook_event`。断开/EOF→清 conn、关闭句柄、重新创建。stop 时关闭监听句柄唤醒阻塞，线程有界 join。
- `broadcast(obj)`：`json.dumps(ensure_ascii=False,separators=(',',':'))+"\n"` UTF-8；`write_lock` 内对当前 conn `WriteFile` 循环写完。失败只断开，不影响 Hub。顺序由 snapshot_seq 保证，只发最新不积压。发送前若 conn 为空直接返回。
- `--no-bridge` 供非 Windows 单测；测试用独立 `--pipe-name wcb-test-<pid>-<rand>`。
- Hub 可查询 `bridge.connected` 给 health。

### 4.8 主机 API 测试点（`tests/test_hub.py`/`test_model.py`）

真实 socket/HTTP（urllib/raw）非只调内部函数：未带/错 token；未知路由/方法；坏 JSON/NaN/超大 body/错 Content-Type；publish 校验逐字段与量化；重复 publish/无 instance/instance 抢占；patch 原子性/stale revision/夹值/空 detail；事件顺序、change 合并、commit 保留、长轮询唤醒/超时/retire 唤醒/resync；心跳/离线/复活/retire；多 provider 排序/visible 过滤；discovery 生成/清理；并发多线程 patch/heartbeat/snapshot 一致性。加速用 TTL 0.3s 等测试参数（API 接受 float>0）。

## 5. Renderer 插件设计（修改 `src/WinControlBar/24H2/src/WinControlBar.Hook/`）

### 5.1 新文件与构建

- 新增 `deck_protocol.h/.cpp`：结构体 + 独立递归下降 JSON 解析（string 处理 `\uXXXX` 含代理对、常用转义；number 小数/指数；bool/null/array/object；深度≤32；输入≤256KiB）；`ParseDeckSnapshotUtf8` 返回 `DeckSnapshot{seq,connected,vector<DeckWidget>}`；对字段缺失/类型错/范围非法逐项丢弃或整帧拒绝（整帧无效则忽略并 log 一次）；未知字段跳过。
- 新增 `deck_bridge.h/.cpp`：`DeckBridgeClient` 仅 Win32。`Start(callback)`、`Stop()`、`SendEvent(provider,widget,type,double)`。连接 `CreateFileW("\\\\.\\pipe\\WinControlBar.Deck.v1", GENERIC_READ|GENERIC_WRITE,0,null,OPEN_EXISTING,0,null)`（名字常量化，和 Hub 默认一致）；失败每250ms重试直到 stop。循环 `PeekNamedPipe` 看可读字节→`ReadFile` 拼行→每行 Parse→回调移动 `DeckSnapshot`；无数据 Sleep(25ms)。写事件用 mutex，格式化 JSON 行（ids 已在 Hub 校验为安全字符；仍用 WriteFile 全量循环），失败关闭句柄重连。回调线程不碰 XAML。
- 修改 `hook_tap.cpp`：包含、成员、生命周期、UI helper；其它逻辑不变。修改 `build_hook.bat` 的 cl 源文件列表追加 `deck_protocol.cpp deck_bridge.cpp`；保留 /utf-8 C++20 /LD 等。.def 不变。
- 不改原 App/Models/ConfigService；不新增 config.json 字段；不改 21H2；不改原始基线已有亮度/原生过滤行为。

### 5.2 管道快照与事件

Hub→Hook 快照示例：
```json
{"proto":1,"seq":12,"connected":true,"widgets":[{"key":"local.fan/duty","provider":"local.fan","title":"风扇 (模拟)","order":20,"online":true,"id":"duty","type":"slider","label":"风扇","glyph":"\uE9CA","min":20,"max":100,"step":5,"value":40,"unit":"%","detail":"2400 RPM","enabled":true}]}
```
`connected:false` 或空 widgets 清空 Deck UI。Hook→Hub：
```json
{"proto":1,"op":"event","provider":"local.fan","widget":"duty","type":"change","value":55}
{"proto":1,"op":"event","provider":"local.fan","widget":"duty","type":"commit","value":55}
```
JSON 数字输出：整数值可写整数；C++ 解析成 double。

### 5.3 Renderer 状态（加入 `WinControlBarHook`）

```cpp
struct DeckUiState {
    DeckWidget def;
    wuxc::Grid row{nullptr};
    wuxc::Slider slider{nullptr};
    wuxc::TextBlock labelText{nullptr};
    wuxc::TextBlock detailText{nullptr};
    wuxc::FontIcon icon{nullptr};
    bool suppressEvents=false;
    bool dragging=false;
    bool dirtyCommit=false;
    double lastSentValue=0; ULONGLONG lastSentTick=0;
    bool hasPending=false; double pendingValue=0;
};
std::unique_ptr<DeckBridgeClient> m_deckClient;
std::mutex m_deckMutex;
DeckSnapshot m_deckLatest;          // 最近管道收到
bool m_deckDirty=false;
bool m_deckStarted=false;
std::wstring m_deckLayoutSig;
std::unordered_map<std::wstring,std::shared_ptr<DeckUiState>> m_deckUi;
std::vector<wuxc::Grid> m_deckRows;
int m_deckInsertAt=-1;
std::vector<std::pair<winrt::weak_ref<wux::FrameworkElement>,int>> m_deckShiftedL1,m_deckSpannedL1;
```
回调：lock m_deckMutex→`m_deckLatest=move(s); m_deckDirty=true`→若 `m_dispatcher` 存在且 `!m_stop` 则 `RunAsync(ConsumeDeckOnUI)`（抛异常吞掉）。不碰 XAML。连接断开由 DeckBridgeClient 注入 `connected=false` 同路径。访问 `m_dispatcher` 要注意线程安全：由 UI/回调线程写，桥线程读；简单用 `std::mutex m_deckDispatcherMutex` 或只在成员已有 dispatcher 后启动/切到 UI 派发。评审可建议更稳妥的 `wuc::CoreDispatcher` 拷贝。

### 5.4 滑条行视觉

- `BuildDeckRowsOnUI` 内重新测量：找 `SlidersGroup`、`L1Grid`、原生 `Slider`（现有 `FindNativeSlider`）；取 `Style()`、`Padding()`、`Foreground()`；几何 `volSliderX/volSliderW/volIconX` 用与原亮度相同的 `TransformToVisual(l1)` 测量与默认 56/246/24。
- 每行 `wuxc::Grid row`：Name `WinControlBar_DeckRow`，`HorizontalAlignment=Stretch`，`MinHeight=52`，`Margin=Thickness(0,4,0,2)`。
- 子元素1 `FontIcon icon`：Segoe Fluent Icons，FontSize 16，`HorizontalAlignment=Left`，`VerticalAlignment=Center`，`Margin=Thickness(volIconX,0,0,0)`，Glyph 来自 def.glyph 或 `\uE713`。
- 子元素2 `StackPanel panel`：Vertical，`Margin=Thickness(volSliderX,0,0,0)`，`Width=volSliderW`，Spacing 0。
  - header `Grid`：ColumnDefinitions `*` 和 `Auto`。`labelText` 左：Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI，FontSize12，单行 CharacterEllipsis。`detailText` 右：FontSize11，Opacity0.72，单行，Margin左8。默认前景/主题继承，无硬编码亮暗色。
  - `Slider slider`：Style=native style（若非空）；Padding/Foreground 复制；Minimum/Maximum/StepFrequency/Value；Width=volSliderW；设置 AutomationProperties AutomationId `WinControlBar.Widget.<provider>.<id>`、Name=label。
- 颜色/主题由原生资源继承；图标字形不存在则显示空白仍可用，最终示例字形在 VM 里目视确认。

### 5.5 行插入/移除（仅 Deck 自己的行）

`BuildDeckRowsOnUI(widgets)`：
1. 前置 `m_deckRows.empty() && m_deckInsertAt<0`；找 `l1`、`sgFe`；`int at=Grid::GetRow(sgFe)`（此时可能已有亮度行，at 是当前实际行）。
2. `N=widgets.size()`。遍历此刻 `l1.Children()`（不含 deck 行）的 FrameworkElement：记录 r/rs；若 `r>=at` 保存原 r 并 `SetRow(r+N)`；否则若 `rs>1 && r+rs>at` 保存原 rs 并 `SetRowSpan(rs+N)`。
3. 对 k=0..N-1 `RowDefinitions().InsertAt(at+k, Auto)`；`m_deckInsertAt=at`。
4. 逐 widget 创建 state+row；`SetColumnSpan(row, max(1,colCount))`、`SetRow(row, at+k)`、`l1.Children().Append(row)`、`m_deckUi[key]=state`、`m_deckRows.push_back(row)`。
5. 绑定事件（lambda 捕获 `this` 与 `weak_ptr<DeckUiState>`，在 UI 线程触发）：
   - `ValueChanged(sender,args)`：取 state；若 `suppressEvents` 返回；若 `dragging` 或键盘操作都走发送逻辑。`UpdateDetailFromLocalValue`：仅当 `!st->def.hasCustomDetail`？简化：只更新滑块，不改 detail；detail 由 Provider 回推。发送节流：now=GetTickCount64；若距 `lastSentTick>=33` 或 `!hasPending && now-lastSentTick>=33`→立即 `SendEvent("change",new)`，`lastSentValue=new,lastSentTick=now,hasPending=false`；否则 `pendingValue=new,hasPending=true`。另在 `ConsumeDeckOnUI` 开头 flush pending if now-lastSentTick>=33（dirty 快照/下一次树事件会调；C++ 可另起小 timer? 简单在 DeckBridgeClient 的 reader 循环每33ms 回调 `FlushDeckPending` via dispatcher 会太频繁。由于拖动持续产生 ValueChanged，最后一次 pending 在松手时 commit 发送最终值足够）。  
   - `PointerPressed`（AddHandler with handledEventsToo=true）：`dragging=true`。
   - `PointerReleased`/`PointerCaptureLost`：若 `dragging`：`dragging=false`；拿当前 slider.Value；若 `hasPending` 或 value!=lastSentValue → 发一次 `change` 最新值；然后 `SendEvent("commit",value)`；清 pending；`dirtyCommit=false`。
   - 键盘/程序变更：在 `LostFocus` 时若 `!dragging && (lastSentValue!=pending or last change not committed)` → 发 `commit` 当前值；用 `bool commitDirty` 在发 change 时置 true，commit 时清 false。
   节流字段仅 UI 线程访问，无需锁。`SendEvent` 线程安全（桥内部锁）。
   
`RemoveDeckRowsOnUI()`：若 `m_deckInsertAt>=0` 且可从 `m_l1Host`? 我们未保存 host 智能指针；保存 `winrt::weak_ref<wuxc::Grid> m_deckHostRef` 或在 state 保存 l1。设 `wuxc::Grid m_deckHost{nullptr}`（与 `m_brightnessHost` 类似，析构自动释放，需注意循环引用？原生 UI 树已经持有 row；成员强引用释放时 map 清空即可；现有代码同样持有 m_brightnessHost）。移除 rows（用 Children.IndexOf 循环），从最大 index 倒序 `RowDefinitions().RemoveAt` 共 N 个（m_deckInsertAt+N-1..at）；恢复 shifted/spanned；清 map/rows/sig/at=-1/host=nullptr。幂等，不触碰亮度字段。

与亮度互操作（LIFO）：修改 `RemoveCustomUIOnUI()` 开头先 `RemoveDeckRowsOnUI()`，其后再原 `RemoveBrightnessUIOnUI()` 等。原 `ApplyConfigOnUI` 重建顺序 `BuildCustomTilesInPagerUI→BuildBrightnessSliderUI→BuildFooterButtonsUI`，在 Brightness 之后插入 `ConsumeDeckOnUI()`（或显式 BuildDeckRows）。Deck 记录的是亮度已插入后的行号；先移除 Deck 再移除 Brightness 恢复两个基线。生成代重建时 `RemoveCustomUIOnUI` 清空 Deck UI 但 `m_deckLatest` 保留，随后重新构建时恢复。`RemoveDeckRowsOnUI` 不修改亮度自己的 `m_shiftedL1Elements` 等。

### 5.6 快照消费、结构/状态分离

`ConsumeDeckOnUI()`（UI 线程）：
1. epoch 检查、`m_stop` 检查；若 `!m_config.enabled` 返回（保留 dirty）。
2. 锁 m_deckMutex 拷贝 latest，若 `!m_deckDirty && !force` 可返回；清 dirty。若 `!latest.connected || widgets.empty()`→`RemoveDeckRowsOnUI()` 返回。注：若没有实际变化但 UI 被 generation 重建清掉，`m_deckUi.empty()` 时也重建。
3. 找 `TogglesGroup`→`RootGridView` 确认中心就绪；找 `L1Grid/SlidersGroup` 失败→`m_deckDirty=true; return`，等下次树事件。
4. `sig` 由所有 widgets 的 `key,type,label,glyph,min,max,step,unit, provider,title,order` 生成（状态字段不含）。若 `m_deckRows.empty() || sig!=m_deckLayoutSig`：`RemoveDeckRowsOnUI(); BuildDeckRowsOnUI(latest.widgets); m_deckLayoutSig=sig;`。否则原地更新。
5. 对每个 widget：若 key 不存在（不应，除非结构变）跳过/触发重建；`UpdateDeckWidgetUi`：
   - `st->def=def`。`eff=def.enabled && def.online`。`slider.IsEnabled(eff); row.Opacity(eff?1.0:0.52);` label/glyph 更新。
   - `detailText.Text(def.online ? def.detail : L"Provider 离线")`。
   - 若 `!st->dragging`：`suppressEvents=true; if(fabs(slider.Value()-def.value)>0.0001) slider.Value(def.value); suppressEvents=false;` 同步 `lastSentValue=def.value`? UI 程序设值不触发发送。仅拖动/用户键盘输入时发。避免远端回推的值触发回环。
6. 渲染异常各层 catch hresult_error 写日志，不让异常越过 UI 回调。
7. 消费后若 m_deckDirty 又为 true（处理期间新到）再投递一次 RunAsync；简单可在 `ConsumeDeckOnUI` 末尾检测并 `ScheduleDeckConsume()`。

### 5.7 生命周期接线（逐处）

- 成员初始化/析构：析构开头 `m_stop=true`；若 m_deckClient 存在 `Stop()`+reset；不要求在析构里操作 XAML（对象销毁时元素随树）。
- `SetSite(non-null)`：在 Advise 成功后 `EnsureDeckStarted()`：只在 `m_dispatcher` 已有值时启动；否则在 `OnVisualTreeChange` 取到 dispatcher 后调用。`m_deckStarted` 防重。
- `SetSite(nullptr)`：`m_stop=true; if(m_deckClient) m_deckClient->Stop();` 现有逻辑继续。
- `OnVisualTreeChange`：现有 interesting→ScheduleApply；在取得 dispatcher 后若未启动则 `EnsureDeckStarted()`；若 m_deckDirty 且 dispatcher 则 Schedule/Publish。不改 dedup 机制。
- `ApplyConfigOnUI`：`if(!enabled){RestoreAllOnUI; return;}` 保持；末尾（正常路径，包括 builtCustomUiGen==curGen 的 else）调用 `ConsumeDeckOnUI()`。在下一次 UI 线程上调用。
- `RestoreAllOnUI`：其调用的 `RemoveCustomUIOnUI` 已会移除 Deck 行；保持 m_deckDirty=true 以便重新启用时恢复。也可在 Restore 末尾显式标 dirty=true。
- `m_isApplying` 只在 ApplyConfigOnUI 内；`ConsumeDeckOnUI` 自身不修改该标志（由同一 UI 线程串行）。Deck 修改视觉树可能触发 OnVisualTreeChange 回调，但加名可能值得关注吗？我们行命名 WinControlBar_DeckRow 不匹配 interesting 列表；类型 Slider 不匹配 GridViewItem/ToggleSwitch/Page，不会循环调度。好。

### 5.8 代码质量

- 新增逻辑所有 WinRT 调用 try/catch；连接/断开/结构重建写 `hook.log`，逐次状态更新不写 spam。
- 字体/文本由 TextBlock(Inlines 不解析标记) 显示；无用户输入直接 XAML 解析。
- 依赖仅 Win32 + 现有 C++/WinRT 头；不改原始基线行为 diff 范围受控。

## 6. SDK（`src/sdk/wcb/`）

- `errors.py`: `HubError(status,code,message,details=None)`, `DiscoveryError`。
- `models.py`: `Slider` dataclass（id,label,glyph="\uE9CA",min=0,max=100,step=1,value=None,unit="",detail="",enabled=True,visible=True），`to_dict()`；客户端预校验与 Hub 一致（清晰本地错误由 HTTP 返回也可）。
- `client.py`:
  - `Hub.discover(path=None)`：path/$WCB_HUB_FILE/%LOCALAPPDATA%/WinControlBar/hub.json；不存在/坏 JSON 抛 DiscoveryError。`hub.health()`。
  - `hub.provider(id,title,order=100,instance=None)` 生成 uuid4 hex instance；返回 `Provider`。`Provider.publish(slots:dict[str,list[Slider]])` POST，保存 service TTL/revision，启动守护线程：heartbeat 每 max(1,ttl/3)s；与后台事件线程分开或同一循环。`on_event(fn)` 注册回调并确保事件线程运行；事件线程循环 GET events(after=cursor,wait=min(10,max(1,ttl-2)))，逐事件构造 `Event(seq,widget,type,value)` 调 fn；异常捕获记录 stderr，网络断线退避0.5s重试，404 provider_not_found 时停止并标记 lost（v1 不自动重新 publish；示例由进程存活期间 Hub 不重启假设；文档说明 Hub 重启需重启 Provider）。
  - `poll_events(after=None,wait=0)` 手动（若后台线程未启动）。
  - `patch(widget_id, **fields)` / `update(dict)`：锁内 `state_rev+=1`，POST state 带 revision；HubError 透传，stale/superseded 不自动重试。
  - `heartbeat()`、`retire()`、`close()`；context manager `__enter__` returns self, `__exit__` close only。所有 HTTP 带 Authorization + `X-WCB-Instance`；urllib opener `ProxyHandler({})` 直连；超时普通5s，events wait+5s。线程 daemon，close 设 stop event 并最多 join 1s（socket 超时有限）。
  - Thread-safe logging optional callback? Provider prints own logs; SDK silent except errors.
- `__init__.py` exports Hub, Provider, Slider, Event, HubError, DiscoveryError。
- 纯标准库 Python ≥3.10。`scripts/wcb` 为构建时从 src/sdk/wcb 复制的副本，测试校验一致。

## 7. 示例 Provider 与 Skill

### 7.1 `examples/fan_sim/provider.py`

- `SimulatedFanBackend(threading.Lock)`：duty=40,rpm=800+duty*40（40→2400）；`set_duty(v)` 模拟 ~0.08s sleep 后量化到 5 倍数夹 20..100，更新 duty/rpm；`restore_auto()` 回40。明确注释仅模拟。
- `FanProvider`: `Hub.discover()`（支持 env WCB_HUB_FILE；CLI `--hub-file`）；provider id `local.fan`, title `风扇 (模拟)`, order20；发布一个 Slider id=duty,label=风扇,glyph="\ue9ca",min20,max100,step5,value=backend.duty,unit="%",detail=f"{rpm} RPM"。
- on_event：`change`→立即用 ev.value 更新模拟 RPM 并 patch(value=ev.value, detail=...)，action log `preview`；`commit`→backend.set_duty(ev.value)，patch(actual, detail=f"{actualrpm} RPM")，log `commit requested=.. actual=.. rpm=..`。锁保护 backend。
- 主循环每0.5s 推一次当前 duty/rpm（保活/数据刷新）；`--log` 写结构化每行 JSON 到文件并 flush；`--duration` 可选便于测试；SIGINT/SIGTERM/KeyboardInterrupt → finally `restore_auto(); provider.retire(); provider.close(); log("exit")`。启动时也 patch initial snapshot after publish。允许 `--simulate-latency-ms 80` 测试用可调。
- 例子证明 Agent 只需写后端数据逻辑；SDK 处理协议/线程/心跳。

### 7.2 `skill/wincontrolbar-widgets/`

- `SKILL.md` frontmatter `name: wincontrolbar-widgets`, description 中英：控制中心/快速设置里添加自定义滑条、实时读数、接入风扇/传感器数据时使用。
- 正文：职责边界（只写 Provider，普通用户态；不要改/编译 Hook，不注入 ShellHost/XAML）；先 `Hub.discover()`；用 `Slider` 描述；`publish({"quick.sliders":[...]})`；事件语义 change=预览/commit=最终，实际值以回推为准；`patch(value,detail)` 刷新；心跳/退出 retire/SDK 后台线程；数据源轮询、限频、离线/报错处理；硬件控制的安全回退归 Provider；常见错误码与示例位置。不要写任何凭据/令牌。
- `references/api.md` 精简 HTTP/事件/schema；`scripts/wcb` SDK 副本；`examples/fan_sim.py` 副本或说明路径。

## 8. 主机测试

`python -m unittest discover -s tests -v`（宿主 Python 3.14，代码兼容3.10）：
1. `test_model.py`：量化/格式化/校验表。
2. `test_api.py`：真实 HTTP，见 §4.8。
3. `test_bridge.py`（Windows）：唯一 pipe 启 Hub+Bridge；ctypes 测试客户端连接收首帧 snapshot；patch 后收广播；发 change/commit 行验证 provider events；断开重连收最新。
4. `test_sdk.py`：真实 Hub（子进程或线程）；publish/自动心跳/on_event 回调/patch/retire/错误映射；fan_sim 短时运行 --duration 验证日志。
5. `test_skill_assets.py`：SDK 副本 hash 一致、SKILL/API 文档存在；fan_sim backend 单测。
全测试写临时目录，不写真实 LOCALAPPDATA、不注册启动项、不联网。

## 9. VM 构建与端到端验证

### 9.1 环境准备（只写 disposable clone）
1. 正确配置临时自动登录：用 `.reg`/cmd 正确写 Winlogon（第一次经 vmrun 传 reg add 参数因引号失败，已计划修正），`vmrun reset` 后 MKS 截图确认进入桌面。临时密码只存在 clone；测试后删除 clone。
2. 部署 vmtools 到 clone：打包工作区 `vmtools/`（不含任何 invite/令牌，运行时现生成）→ vmrun copy 到 `C:\WCB\vmtools.zip` → clone 内解压 → 安装器 `install.ps1 -AdvertiseHost <可达地址>` 以 pc 运行。取回 `C:\ProgramData\VmAgent\invite.json` 到工作区私有 `.runtime/vmtools/invite.json`（不输出内容），`vmtools.ps1 configure --invite ... --config .runtime/vmtools/client.json --allow-root <workspace artifacts/test-exchange> --force`；`doctor` ok 后客户机内操作优先 `vmtools call vm_powershell ... --config ...`/copy；若失败按 skill 预算诊断，不无限重试，回退 vmrun 并记录缺口。
3. clone 内装构建工具：下载 VS Build Tools bootstrapper（aka.ms），静默安装 `Microsoft.VisualStudio.Workload.VCTools` + Windows 11 SDK（含 C++/WinRT 头/winmd 支持），装到 `C:\BuildTools`；日志保留拷回 artifacts。若缺 C++/WinRT headers 再添加对应组件。轮询安装状态有界，不重复启动多个安装器。全程仅 clone。
4. clone 内 Python：官方 embeddable Python 3.12 zip 解压 `C:\WCB\python`（仅标准库，足够 Hub/SDK/示例）。构建/测试脚本不依赖 pip。
5. 如果安装时间很长，可与主机编码并行，但只在计划评审冻结后开始。

### 9.2 构建 Renderer
- 工作区 `src/WinControlBar/24H2/src/WinControlBar.Hook` 同步到 clone `C:\WCB\src\hook`；调用 `VsDevCmd.bat -arch=amd64` 后运行修改后的 `build_hook.bat x64`（或直接等价 cl 命令）。产物拷回 `dist/wincontrolbar-hook/WinControlBar.Hook.dll`。记录编译输出/版本/hash 到 artifacts/build；失败修工作区源码→重同步→重编译。

### 9.3 部署与运行 E2E
1. 下载官方 release `WinControlBar-Setup-11.26300.2612.2503-x64.exe` 到工作区缓存 `vendor/`，核对 GitHub API sha256 `e9e134c8666faeb91c223ff9f2040f37a7ff8f309761f3b16ec92a86b7c0ccaa`；仅装进 clone，作为已知注入宿主/启动器。
2. clone 静默安装官方版（`/VERYSILENT /SUPPRESSMSGBOXES /NORESTART`）；确认安装目录；备份其原 Hook DLL 到 clone artifacts，然后用自编译 DLL 覆盖同名文件。
3. 复制 `src/deckhub`、`src/sdk`、`examples/fan_sim` 到 clone `C:\WCB\app`。后台启动 Hub：`python -m deckhub --state-dir C:\WCB\runtime --pipe-name WinControlBar.Deck.v1 --port 0`（工作目录/ PYTHONPATH 指向 C:\WCB\app\src\deckhub 的父目录）。确认 hub.json 与 /v1/health。
4. 后台启动模拟风扇 Provider，确认 Hub snapshot 含 local.fan/duty value40 detail "2400 RPM"。
5. 首次启动前写 `%LOCALAPPDATA%\WinControlBar\config.json` 模板（enabled=true,maxVisibleRows=3,brightnessMode=off,hiddenTileIds 可空,tileOrder 空,customActions 空或默认? 为画面清晰可空；必须是合法 AppConfig JSON；由程序加载后不丢字段）。启动官方 `WinControlBar.exe`（加载我们的 Hook DLL）。用 vmtools 验证进程、hook.log 出现 Deck bridge 连接日志、Hub /health hookConnected true。
6. vmtools `vm_press_key win+a`（或 ms-actioncenter URI），等待后 vmtools `vm_screenshot` 保存 `artifacts/e2e/01-initial.png`；视觉确认“风扇”行 + “2400 RPM”位于音量条上方。
7. 拖拽：基于截图定位滑条坐标（物理像素；可脚本识别/人工给定记录坐标），`vm_mouse_drag` 从左到右。断言 Provider 日志出现 change/commit、实际 RPM=800+duty*40；Hub snapshot value/detail 更新；截图 `02-after-drag.png` 显示新 RPM/滑块位置。若 UIPI/坐标导致拖拽失败，记录并尝试键盘方向键聚焦滑条；不伪造证据。
8. 实时数据刷新：Provider 每0.5s采样本身会推相同/变化 detail；也可经 SDK 主动 patch 模拟 RPM 变化（例如温度导致），截图 `03-live-update.png` 显示数值发生变化而滑条值未变（证明实时数据通道）。
9. 离线：停 Provider，等待 >TTL，截图 `04-offline.png` 应灰显/“Provider 离线”；snapshot online=false。重启 Provider publish（SDK新实例）后截图 `05-reconnected.png` 恢复；`retire` 后 snapshot 不含 provider，UI 行移除截图可选。
10. 稳定性：关闭/重开控制中心再截图确认行不重复；ShellHost 进程存活/被系统重启后自动恢复。若崩溃/黑屏为阻塞问题必须修复重测。
11. 脚本化辅助 `tools/e2e_vm.py` 可调 vmtools CLI 并通过 HTTP 查询 Hub；证据写在 artifacts，不打印 token/invite。

### 9.4 证据与清理
- `artifacts/e2e/`：原始截图、Provider/Hub 脱敏日志、hook.log 片段、snapshot.json、结果 JSON、DLL sha256、环境版本。
- `.runtime/` 只存邀请/客户端配置/令牌；不进交付物、不贴聊天；结束删除或将 client 清掉。
- 最终停止 clone（`vmrun stop soft/hard`）并用 `vmrun deleteVM` 删除 `E:\VM\VMWARE\WCB-Eval-20261226`；确认 ROOT 关键文件未被修改；只保留工作区产物与证据。

## 10. 实施顺序（评审冻结后）
1. 复制原始基线24H2到 `src/WinControlBar`；建 Python 包骨架/model/logging。
2. 实现 Hub state+API+lease/events；写并过 test_model/test_api。
3. 实现 bridge+test_bridge；SDK+test_sdk；fan_sim；宿主机无注入先跑通 Hub+Provider。
4. 并行在 clone 内准备 vmtools、VS Build Tools、Python 运行时。
5. 实现 C++ deck_protocol/deck_bridge + hook_tap 集成；clone 编译通过；记录日志。
6. 安装官方宿主+替换 Hook；跑完整 E2E；修问题重测。
7. 写 README/ARCHITECTURE/API/TEST-REPORT/skill；汇总 artifacts/dist；清理 clone/秘密；交付用户。

## 11. 风险与应对

| 风险 | 应对 |
|---|---|
| VM 内装 VS Build Tools 慢/失败 | 只装 VCTools+SDK 必需；日志；备选工作区便携布局构建；网络/组件不可用则报告缺口，不伪造 DLL |
| C++ 编译错误 | 小步编译；沿用原始基线已验证的 C++/WinRT 写法；先最小渲染再事件 |
| 行插入导致错位/ShellHost 崩 | 先关闭亮度/自定义 overlay；LIFO 恢复；break 即修；只影响 disposable clone |
| 拖拽/远端更新回环覆盖 | suppressEvents + dragging 期间不接受远端 value；commit 后 Provider 回推实际值 |
| 管道/线程退出挂起 | stop 关闭句柄唤醒阻塞、PeekNamedPipe 非阻塞读、join 有界；test_bridge 覆盖 |
| vmtools 部署失败 | 按 skill 错误表/预算；autologon 先解决；回退 vmrun 并如实记录 GUI 工具缺口 |
| 范围膨胀 | 非目标严格；v1 slider；协议预留扩展 |
| 秘密泄漏 | 密码/令牌/invite/client.json 不入库/不打印/不进最终报告；临时 clone 删除 |

## 12. 请评审者逐条回答
1. 分层/API 是否让 Agent 真正零注入编写功能？最小能力缺什么？
2. 轮询/租约/事件合并/并发是否有竞态、死锁、饥饿？revision/instance 设计是否够？
3. Hook 行插入 LIFO 与亮度共存是否成立？XAML 线程/生命周期/析构问题？
4. C++ 解析/schema/拖动状态回推是否完整正确？是否过度设计？
5. VM 构建路径、官方 exe 当宿主、vmtools/autologon 是否可控且不污染宿主/ROOT？
6. 测试矩阵/验收是否足够，哪些必须加、哪些可延后？给出 blocker / major / minor 分级与明确修改建议。
