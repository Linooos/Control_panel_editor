# Review：v4 native 剩余实机项（真实重启自启 / 退出与重新接管 / legacy v2 混合 / DPI）

- 日期：2026-12-29 01:50–02:27（guest 本地时间，Asia/Shanghai）
- 范围：只在独占 VM guest 内操作；未修改源码、未修改 host App 工作树、未 git commit、未写外部项目信息。
- 证据：截图在 `artifacts/e2e/v4-native-24…50-*.png`；日志/状态在 `artifacts/build/v4-native-remaining-*` 与 `artifacts/build/final-*`。所有保存文本均不含 token、bridgeToken 或凭据；`hub.json` 只输出字段名/长度，token 值从未写入文件。

## 1. 结论

| 项 | 结果 | 一句话证据 |
|---|---|---|
| A 真实重启后的每用户自启 | **PASS（功能）**，附 UX 缺口 | 两次真实重启（01:56:59、02:21:43）后无需手动启动，Hub 分别以 PID 3504、3444 自动出现，runtime=csharp、active=1、Hook 自动注入；App 未自启，旧 Python Hub 未自启。**但**由 Run 启动时 Windows Terminal 出现可见控制台窗口，标题为 `C:\Program Files\WinControlBar\WinControlBar.Hub.exe`。 |
| B native 模式“退出接管 / 重新接管” | **PASS** | 真实鼠标点击退出：config.enabled=true→false，Hook `v4 renderer stopped (config disabled)` + `RestoreAllOnUI restored native drag + original ItemsSource`，Win+A 仅见原生磁贴；Hub PID 3504、ShellHost PID 1768、App PID 2660 全部保留。重新接管：enabled→true，同一 Hub/ShellHost 上 `v4_rows_mounted groups=1 items=3`，CC 再次显示 Power preview。 |
| C native C# Hub 的 legacy v2 混合实机 | **PASS（热态复跑）**，冷启动首跑异常见 §4 | C# Hub `legacyProviderPublish=true`；legacy `local.fan.v2` publish 返回 201、heartbeat 200、自然 retire 200；Hook `v4_unmounted_legacy_priority` → `v2_rows_built rows=1` → `v2_tiles_built count=2`；CC 显示 legacy `Auto`/`Boost` 与 `Fan duty 40%`；retire 后 `v4_rows_mounted` 恢复。**但第一次 15s 冷跑时 publish 已被接受却未在有效窗口内画出 legacy 行**，热态后再跑稳定复现。 |
| D DPI 150% | **FAIL（环境不可达；非产品失败判定）**，125% 中间态已实测 | Windows 设置 Scale 仅提供 100%/125%；UIA ScrollPattern `VerticallyScrollable=false`。选 125% 即时生效 `GetDpiForWindow(App)=120`、guest dpi=120。写 `PerMonitorSettings\DpiValue=2` 并真实重启后 guest 仍被钳制在 dpi=120，设置页仍显示 125%。未达到 dpi=144；已恢复 100%（guest dpi=96、App dpi=96）。 |

## 2. A — 真实重启自启

### 2.1 重启前基线与备份（01:55:34，`v4-native-remaining-before.txt`）

- 进程：App PID 2464；Hub PID 6808（Parent PID 2464，`"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`）；测试 Provider Python PID 3892；ShellHost PID 1740；explorer PID 3176。与 `docs/reviews/v4-native-e2e.md` §6 一致。
- HKCU `Software\Microsoft\Windows\CurrentVersion\Run\WinControlBar.Hub` = `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`。
- 用户/公共 Startup 文件夹均只有 `desktop.ini`；无 WINCONTROL/WCB 计划任务；旧 Python Hub 发现文件不存在。
- 默认 `%LOCALAPPDATA%\WinControlBarDeck\v2\deployments.json`：slot `power_preview` status=active、currentRevision=1、revisions=1、approvedAt `2026-12-28T16:33:21.880Z`、digest 64hex（脱敏），group title `Power preview`，item `level` slider value=7。
- guest 内备份到 `C:\WCB\remaining-backup\`：`deployments.json.before-reboot`、`hub.json.before-reboot`、`bridge.json.before-reboot`、`config.before-reboot.json`、`hook.before-reboot.log`。host 不保存含 token 的 hub/bridge 备份。
- Autologon：`AutoAdminLogon=1 DefaultUserName=pc AutoLogonCount=11`（不读取/不输出口令）。

### 2.2 第一次真实重启（`artifacts/build/v4-native-remaining-reboot-launch.txt`、`v4-native-remaining-after-reboot.txt`）

`shutdown.exe /r /t 0`，host 时钟 `2026-12-29T01:56:59.361+08:00`。vmtools `vm_status` 重启后 `uptime_ms≈4464`。

| 事件 | guest 本地时间 | 证据 |
|---|---|---|
| OS 上次启动 | 01:57:12.500 | `Win32_OperatingSystem.LastBootUpTime` |
| explorer / ShellHost | 01:57:19 | explorer PID 2084；ShellHost PID 1768 |
| **WinControlBar.Hub.exe 自动启动** | startedAt 01:57:23.44（CreateTime 显示 01:57:22，计划任务式启动取整） | PID **3504**，Parent PID **2084 (explorer)**，CommandLine `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background` |
| 默认状态目录更新 | hub.json / bridge.json / hub.lock 01:57:23 | `hub.json` 新内容 pid=3504、url=`http://127.0.0.1:51289`、runtime=`wincontrolbar-hub-native`、runtimeVersion=`0.1.0-foundation`、api/proto=2、leaseTtlSec=6、三 token 长度均64（值不输出） |
| Hook 自动注入 | 01:57:23.547 attached；01:57:23.550 started | `hook.log`：`WinControlBar.Hook v2 ... attached! PID=1768 epoch=1`；`v2_bridge_authenticated` 01:57:24.543；`v4_poll_connected seq=0 providers=1 groups=1 items=3 pending=0 linkGen=1` 01:57:25.658 |
| Hub 启动日志 | 17:57:23.451Z–23.554Z | `hub_starting ... "legacyProviderPublish":false,"background":true`；`hook_supervisor hook.injected pid=1768`；`hub_started port=51289 bridgePort=51290 hookEnabled=true` |

- **没有手动启动 Hub**。此时进程只有 explorer、ShellHost、WinControlBar.Hub.exe；**WinControlBar.exe 不存在，python.exe 不存在**；旧 Python Hub 文件不存在，47892/47893 无监听。
- `control/v1/status` 当时也可由新 hub.json 读得 runtime=csharp/deployments active1，但重启后首份磁盘证据已足以证明自启；注意在 provider 手动启动前，测试 Provider 当然不在线（测试脚本仅手工运行）。
- 截图 `v4-native-24-autostart-desktop-noapp.png`：桌面无 App；**有一个 Windows Terminal 窗口**，标题/标签 `C:\Program Files\WinControlBar\...`。进程核对：`WindowsTerminal.exe` PID 4560 CreateTime 01:57:22，`MainWindowTitle=C:\Program Files\WinControlBar\WinControlBar.Hub.exe`，另有 Hub 的 conhost PID 3576。这是 Hub 经 Explorer→HKCU Run 启动时的可见控制台表现，不是 App、不是旧 Hub。

### 2.3 手动拉起测试 Provider 与 App（不改 Hub）

- 01:59:52 以 WMI `Win32_Process.Create` 运行 `"C:\WCB\python\python.exe" C:\WCB\e2e_provider.py`（guest `C:\WCB\e2e_provider.py` SHA-256 `29b7b9a003150a6e10641bb525dc4b79ce80ad1dfbabf1e3bb0e3ea428b54321`，与 host `artifacts/build/v4-native-provider.py` 相同）。PID **6524**，日志/状态仍写 `C:\WCB\logs\v4-native-provider.*`。
- 01:59:52.784 provider 日志 `register httpStatus=201 ok=true created=true online=true leaseEpoch=1`；负向检查仍为 422 `provider_metadata_forbidden` / 403 `provider_publish_forbidden`。
- 02:00:09 `control/v1/status`：`runtime=csharp`，`hubInstanceId=8f3e7c2f45d7a348e42bae490ca440e9`，pid=3504，`legacyProviderPublish=false`，`bridge.hookConnected=true`、`hook.injected=true,targetPid=1768,lastError=null`，`deployments.active=1`，providers `[s1s2.demo online=true registered=true leaseEpoch=1]`。Hook 于 01:59:53.018 收到 `v4_snapshot_seq seq=1 groups=1 items=3 pending=0`。见 `v4-native-remaining-provider-launch.txt`、`v4-native-remaining-after-provider.txt`。
- 02:00:18 真实 Win+A：Hook `v4_rows_mounted groups=1 items=3 pending=0 insertRow=1 hostW=358 theme=1`（02:00:18.795），截图 `v4-native-24-autostart-cc-deployed.png` CC 右下显示 `Power preview` 滑条 7、Power 按钮。
- 02:00:49 WMI 手动启动 `"C:\Program Files\WinControlBar\WinControlBar.exe"` PID **2660**。`v4-native-25-autostart-app-overview.png`：Overview 启用接管蓝色；“后台服务 运行中”；“登录 Windows 后自动启动后台服务”已勾；看护状态“后台服务已连接控制中心”；CC 同时可见已部署组。
- 点击左侧“控件组”后 `v4-native-25b-autostart-app-controls.png`：`Native Power Demo` 绿色“在线”，已发布 `power_preview` 预览值 7，下面仍为 4 张待审草稿（Fan preview、Night shift 等）；证明部署从磁盘恢复且 App 读到 Hub 运行态。

### 2.4 第二次真实重启（DPI 实验顺带复验）

02:21:43.809 host 触发 `shutdown /r /t 0`（`v4-native-remaining-DPI-reboot-launch.txt`）。重启后 `v4-native-remaining-post-reboot2-procs.txt`：`ShellHost.exe` PID **3548** CreateTime 02:21:58；`WinControlBar.Hub.exe` PID **3444** Parent **3288(explorer)** CreateTime 02:22:00，命令行仍仅 `--background`；`WindowsTerminal.exe` PID 3380 CreateTime 02:22:00 再次可见，标题 Hub 路径。App/Python 均未自启。最终 `control/v1/status` 显示新 `hubInstanceId=75b3d75c9278a6324e2fb01409bdbd0d`、port 59722、bridge59723、`legacyProviderPublish=false`、`hook.injected targetPid=3548`、deployments active1。这是第二次独立的重启自启复验。

## 3. B — native 模式“退出接管 / 重新接管”

App Overview 位于前台的物理坐标与截图一致；输入通过 vmtools `vm_mouse_click` 真实 SendInput，不是直接改 config。

| 状态 | config.enabled | Hub / ShellHost / App | Hub status | Hook 关键日志 | 截图 |
|---|---|---|---|---|---|
| 点击前 02:00:56–02:02:13 | true（zh-CN，hubAutoStart=true） | Hub 3504（instance 8f3e…） / ShellHost 1768 / App 2660；Provider6524 online | runtime csharp、hook.injected targetPid1768、bridge.hookConnected true、active1、s1s2.demo online leaseEpoch1 | 02:00:18.795 `v4_rows_mounted groups=1 items=3` | `v4-native-25-autostart-app-overview.png`、`v4-native-24-autostart-cc-deployed.png`；状态 `v4-native-remaining-B-before-detach.txt` |
| **点击“退出接管” (723,663)** 后 02:02:25 | **false** | **完全相同的 PID**：Hub3504 startedAt不变、ShellHost1768、App2660仍 Responding；Provider6524 online leaseEpoch1 | csharp、hook injected true target1768、bridge.hookConnected true、active1、provider online | 02:02:14.764 `Reloaded config.json (brightnessMode=off, orderCount=7)`；02:02:14.766 `v4 renderer stopped (config disabled)`；02:02:14.794 `RestoreAllOnUI restored native drag + original ItemsSource`；02:02:15.767 第二次 Reloaded + RestoreAllOnUI（App 保存触发两次通知，幂等） | `v4-native-26-after-detach-overview.png`；状态 `v4-native-remaining-B-after-detach.txt`；完整摘录 `v4-native-remaining-B-hook-excerpt.log` |
| 退出后 Win+A 02:02:41 | false | 同上 | 同上 | 无新的 v4 挂载；CC 原生 | `v4-native-27-after-detach-cc-native.png` |
| **点击“重新接管” (630,663)** 后 02:02:59–03:00 | **true** | **仍是同一** Hub3504 / ShellHost1768 / App2660；Provider6524 online | hook target1768、bridge connected true、active1、provider online | 02:02:56.341 Reloaded config；`v4_poller_started`；`v4_renderer_started`；`v4_poll_connected seq=1 providers=1 groups=1 items=3 pending=0 linkGen=1`；02:02:56.383 `v4_rows_mounted groups=1 items=3 pending=0 insertRow=1 hostW=358 theme=1`；02:02:57.356 再次 Reloaded；02:02:57.403 再次 v4_rows_mounted | `v4-native-28-after-reattach-overview.png`；状态 `v4-native-remaining-B-after-reattach.txt` |
| 重新接管后 Win+A 02:03:21 | true | 同上 | 同上 | 同上 | `v4-native-29-after-reattach-cc-deployed.png` |

- 退出后 App Overview：“启用 WinControlBar 接管”开关灰色关闭；“后台服务 运行中”；“接管与看护状态 后台服务已连接控制中心”仍绿点。右侧 App 预览由 v4+自定义恢复为纯原生；实际 CC 仅显示 6 个原生磁贴（辅助功能、节能模式、夜间模式、投影、就近共享、实时字幕）+ 音量条/齿轮，**没有 Power preview、没有锁屏/截屏等自定义磁贴**。符合 `OverviewPage.xaml.cs` native 分支只 `Config.Save()`、不调用旧 `DetachTakeoverAsync()` 的设计。
- 重新接管后 App 开关蓝；右侧预览恢复自定义磁贴；CC 重新出现 `Power preview` 滑条值 7 与 Power 按钮，同时原生/自定义磁贴仍在。
- 结论：退出/重新接管在 native 模式为**原地 Hook 配置重载**，不杀 Hub、不杀受 Hub 看护的 ShellHost；同一 ShellHost 重新挂载成功，无需重启 App/Hub/Provider。

## 4. C — native C# Hub + legacy v2 Python Provider 混合实机

### 4.1 优雅停止 App/Provider/Hub

- 02:05:45 CloseMainWindow App PID2660 → 正常退出；停测试 Provider PID6524。`v4-native-remaining-C-stop-app-provider.txt`。
- 02:06:07 对 Hub PID3504 用 `FreeConsole/AttachConsole(3504)/SetConsoleCtrlHandler/GenerateConsoleCtrlEvent(CTRL_C_EVENT)`；全部返回 True（err=6 为上次错误码残留）。`v4-native-remaining-C-stop-hub.txt`、`v4-native-remaining-C-after-stop.txt`：
  - `HubCount=0 ShellHostCount=1`；旧 Hooked ShellHost1768 被 Hub 还原并终止，新原生 ShellHost **5708** CreateTime 02:06:07，随后由新 Hub 自动注入。
  - hub.log：18:06:07.264Z `hub_stopping`、`.476Z http_stopped`、`.478Z hook_supervisor hook.restore.terminated pid=1768`、`.789Z hub_stopped`。
  - `hub.json`/`bridge.json` 被优雅清除；仅留 stale `hub.lock`（下次启动正常接管）和 `deployments.json`（955B 完好）。

### 4.2 启动带 legacy flag 的 C# Hub（WMI 创建于交互桌面）

命令（PID **3260**，`v4-native-remaining-C-launch.txt`）：

```
"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background --legacy-provider-publish --catalog-file "C:\Program Files\WinControlBar\renderer\catalog.json"
```

02:06:42 status（`v4-native-remaining-C-legacy-launched.txt`）：runtime=csharp、`legacyProviderPublish=true`、新 instance `674413d2672f5d23cf5214193640a38c`、port58147/bridge58148、hook.injected=true targetPid5708、bridge.hookConnected=true、deployments.active=1、catalog v4Available/legacyAvailable true。v4 测试 Provider 被我们有意停掉，故 s1s2.demo online=false/registered=false；v4 部署仍在槽中。hub.log 启动记录 `legacyProviderPublish:true`、`legacyCatalogAvailable:true`。Hook 02:06:36.079 注入5708；02:06:36.291 v2桥认证；02:06:36.478 v4_poll_connected。策略为 legacy 激活时让位，因此此预热 CC `v4-native-30b-…` 仅原生/自定义磁贴；v4 Provider 离线故无彩色 v4 行。

### 4.3 Legacy Provider 准备

- guest `C:\WCB\app\provider_v2.py` 存在（4376B，mtime 2026-12-26 21:48:00），SHA-256 `a471143291e11809650f957de5d41c2e6100e6a47d186575746c9e2a3c541aa2` = host `examples/fan_sim/provider_v2.py`。`C:\WCB\python\python.exe --help` 正常列出 `--hub-file/--duration/--event-log`，guest SDK 可用（`C:\WCB\app\src\sdk`、`C:\WCB\wcb\src\sdk`）；见 `v4-native-remaining-legacy-provider-check.txt`。未上传/未改脚本。
- 启动参数实际使用默认 hub 发现文件绝对路径：`--hub-file C:\Users\pc\AppData\Local\WinControlBarDeck\v2\hub.json --duration N --event-log C:\WCB\logs\native-legacy-events.jsonl`，工作目录 `C:\WCB\app`。

### 4.4 第一次 15s 冷跑：publish 成功但有效窗口内未画出 legacy UI

- 02:07:26.501 启动 PID5088，`--duration 15`（`v4-native-remaining-C-provider-launch.txt`）。CC 已提前 Win+A 打开并在 02:06:59 由 Hook 初始化（`v2 UI timer started (33ms)`、`v4 UI timer started (120ms)`、`Captured original ItemsSource (6 items)`、`Applied unified slot order: native=5 custom=2 knownMeta=6`、`custom_tiles_built theme=light count=2`）。
- Hub 日志（`v4-native-remaining-C-legacy-first-run-analysis.txt`）：18:07:26.670Z `POST /v2/providers/local.fan.v2/publish status=201 ms=22.7`；随后每约1s `GET .../events 200`；周期 `POST .../heartbeat 200`；18:07:41.777Z `POST .../state 200`；18:07:41.805Z `POST .../retire 200`；retire 后 events409。进程约02:07:41.8自然退出，event log 因无交互为空属正常。
- 02:07:38.5 截图 `v4-native-31-legacy-provider-cc-active.png`：CC 右下仍只有原生/自定义磁贴，**没有 Fan duty**。
- Hook 全量日志（`v4-native-remaining-C-hook-first-run.log`）在 02:07:00–02:07:41 没有任何 `v2_rows_built`/`v2_tiles_built`/`v4_unmounted_legacy_priority`；直到 retire 后的 **02:07:50.562** 才首次出现 `v2_bridge_status state=3 linkUp=1 attempts=1 authenticated=1 snapshots=4 lastError=`，02:07:50.641 `v4_host_ready` + `v4_rows_mounted groups=1 items=3`。`v4-native-32-legacyhub-after-retire.png` 显示 v4 Power preview（s1s2.demo 离线故灰显）。即：**C# legacy `/v2` 接受并完整走完 publish/lease/retire；但本次冷跑 15s 有效窗口内 Hook UI 未提交 legacy 行**。只记录现象，未改源码，未定位根因（可能与当时 Windows Terminal/CC 的 UI timer 冷态调度有关，属推测）。

### 4.5 热态复跑（40s、30s）：混合实机 PASS

| 轮次 | 启动 | 结果 |
|---|---|---|
| 第2轮 **40s** | 02:11:10.231 PID1388（`v4-native-remaining-C-provider-launch40.txt`） | **发布即画**：02:11:10.402–.405 Hook 完成 legacy 切换；`v4-native-33-legacy40-early.png` 显示混合 UI；02:11:50.550/50.550 恢复 v4 |
| 第3轮 **30s** | 02:12:31.576 PID6664（`v4-native-remaining-C-provider-launch30.txt`） | 同轮用于抓活快照与事件；`v4-native-35-legacy-cc-active.png`；02:13:01.98 恢复 v4 |

- 02:11:10.402–.405 hook.log 原文：

```
[02:11:10.402] v2_layout_diagnostics 12:tile_no_room;12:local.fan.v2;9:fan.quiet;
[02:11:10.405] v4_unmounted_legacy_priority
[02:11:10.405] v2_l1_fallback_attached rows=1 insertRow=1
[02:11:10.405] v2_rows_built rows=1 hostW=358.000000 nativeStyle=1 nativeSample=1 palette=engineering_placeholder
[02:11:10.405] v2_tiles_built count=2 theme=1 canvas=324x288 style=native_probe_measured_v1
```

- **CC 实际画面**（`v4-native-33-legacy40-early.png`、`v4-native-35-legacy-cc-active.png`）：右侧下方为原生 6 磁贴 + 自定义锁屏/截屏磁贴（混合原生表面保留），新出现 legacy 磁贴 **Auto**（toggle-split，带下拉箭头）与 **Boost**（action，闪电图标），最底行 **Fan duty**：温度计/风扇图标、滑条填充、`40%`、Boost 按钮、Reset 按钮；下方音量+齿轮仍在。此时 v4 `Power preview` 行不在（被 legacy priority 卸载），s1s2.demo 本来就离线。
- 第三个 legacy 磁贴 `fan.quiet`(Quiet) 在 provider snapshot 中存在，但 Hook 布局诊断 `tile_no_room ... 9:fan.quiet`，所以 UI 只生成 `count=2` 个 legacy 磁贴。属于容量/布局实际表现，记录为观察项。
- **Hub `/v2/snapshot` 活快照**（`v4-native-remaining-C-legacy-active-snapshot.txt`，02:12:31.863，用发现文件 provider token；redacted only tokens never printed）：`snapshot.seq=7 connected=true rows[0] provider=local.fan.v2 title="Fan v2" order=20 online=true id=fan template=flex-left layoutRev=1 leaseEpoch=1`；items：lead icon、duty slider.main `label="Fan duty", min=20,max=100,step=5,value=40,unit="%" state.value=40 enabled=true`、boost/reset buttons；tiles `fan.auto`(toggle-split active=false)、`fan.boost`(action)、`fan.quiet`(toggle active=false)；providers[0] `id=local.fan.v2 online=true leaseEpoch=1 layoutRevision=1 stateRev=0 eventEpoch=1 pendingEvents=0 rejectedEvents=0 rows=["fan"] tiles=[fan.auto,fan.boost,fan.quiet]`；`hookConnected=true catalogAvailable=true`。注：用 `readToken` 访问 `/v2/snapshot` 得403，`token`（provider/manage）得200；legacy API 的既有角色边界，非故障。
- **事件通路（附加）**：02:12:44.5 在 CC 真实点击 legacy `Auto` 磁贴 (1282,593)。`C:\WCB\logs\native-legacy-events.jsonl` 写入 `{"seq":1,"provider":"local.fan.v2","row":null,"tile":"fan.auto","item":"click","type":"click","value":null}`（host 归档 `artifacts/build/v4-native-remaining-legacy-events.jsonl`，108B）。因截图/读取时已过30s有效期，未在有效窗口内截到 active=true；只确认事件送达并被 provider 脚本记录，不宣称已验证 UI toggle 回显。`v4-native-36-legacy-after-auto-click.png` 实际已到 retire 后，显示恢复的 v4 行（provider离线灰显）。
- **自然 retire → 恢复 v4**：第2轮 02:11:50.550 `v4_host_ready ...` + `v4_rows_mounted groups=1 items=3 pending=0 insertRow=1 hostW=358 theme=1`；`v4-native-34-legacy40-after-retire.png`：legacy Fan duty/Auto/Boost 消失，v4 `Power preview` 滑条7/Power按钮回到 CC，因 v4 测试 Provider 已停而灰显但行结构完整恢复。Hub log 对应 `POST .../state 200`、`POST .../retire 200`，进程自然退出。第3轮 02:13:01.980/01.988 同样恢复。
- 最终停止 legacy Hub：02:13:49.978 同一 Ctrl+C 法，HubCount=0，日志 `hub_stopping/http_stopped/hook.restore.terminated pid=5708/hub_stopped`，ShellHost新1492。`v4-native-remaining-C-stop-legacy-hub.txt`。

## 5. D — DPI 150% 尝试与恢复

- **100% 基线**：vmtools `vm_guest_info` displays dpi=96；`GetDpiForWindow(WinControlBar PID2712)=96`；`PerMonitorSettings\NOEDID_15AD_0405_…\DpiValue=0`；`v4-native-remaining-DPI-before.txt`。
- 打开 `ms-settings:display`（Windows Settings 中文）：`v4-native-38-dpi-settings-display.png` 显示 Scale=100%(Recommended)。点开下拉 `v4-native-39-dpi-scale-menu.png` 仅两项 100%/125%。鼠标滚轮 -3/-10（`v4-native-40*.png`）、Down/End 键盘导航后，设置页仍只提供 100%/125%。guest UIA（`UIAutomationClient`）读到 `ComboBox [Scale]` 支持 ScrollPattern，但 `VerticallyScrollable=false, VerticalViewSize=100`，descendants 仅 ListItem 100%(Recommended)、125%。**该 VM 显示（1476×874，VMware 虚拟显示）的 Settings 不提供150%**。
- **125% 中间态**：键盘选 125%（`v4-native-40c`、`41`），Enter 后 `v4-native-42-dpi125-selected.png`：Scale=125%，`GetDpiForWindow(App)=120`、`PerMonitorSettings DpiValue=1`，guest dpi=120（`v4-native-remaining-DPI-125.txt`）。`v4-native-44-dpi125-overview.png`：125% 下 App Overview 放大可读，窗口靠满屏但未见内容裁切；这是中间实测，不等同于150%验收。
- **尝试注册表强制150%**：`dpi-set2.ps1` 把该显示器 `DpiValue` 从1改2（host log `v4-native-remaining-DPI-registry-set2.txt`）；即时 App dpi 仍120。随后真实重启（§2.4）。重启后 `vm_guest_info` dpi 仍 **120**，不是144；`v4-native-remaining-DPI-after-reboot.txt`：`DpiValue=2`、`WindowMetrics AppliedDPI=120`；`v4-native-45-dpi-after-reboot.png` 为125%桌面；再开 Settings `v4-native-46-dpi-restore-settings.png` 仍显示 Scale **125%**（下拉仅100/125，`v4-native-47`）。结论：OS 将 DpiValue=2 钳制/归一为当前显示允许的125%；**无法使 guest/窗口达到144**。没有进一步改 EDID/分辨率或注入系统组件。
- **恢复100%**：在 Settings Scale 下拉点击 100%（`v4-native-47` → 选择后 `v4-native-48-dpi-restored100-settings.png`）。`v4-native-remaining-DPI-restored.txt`：guest dpi=96、`PerMonitorSettings DpiValue=0`；`WindowMetrics AppliedDPI` 暂显120为滞后缓存，不能作有效判据；重新启动 App 后 `GetDpiForWindow(WinControlBar PID988)=96`，vmtools guest dpi=96。最终 Light/zh/100 的 App/CC 截图见 §6。

## 6. 最终 guest 状态（稳定可运行，2026-12-29 02:26:31，`artifacts/build/v4-native-remaining-final-state.txt`）

- 默认 native Hub：`WinControlBar.Hub.exe` PID **3444**，CreateTime 02:22:00，由第二次真实重启 explorer(PID3288) 经 HKCU Run 自动启动；命令行仅 `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`。status：runtime=`csharp`、runtimeVersion `0.1.0-foundation`、hubInstanceId `75b3d75c9278a6324e2fb01409bdbd0d`、port59722/bridge59723、**legacyProviderPublish=false**、bridge.hookConnected=true、hook.injected=true targetPid **3548** lastError=null、deployments active=1 retired=0 revisionsRetained=1、s1s2.demo online=true registered=true leaseEpoch=1、v4Available/legacyAvailable true。
- v4 测试 Provider：`python.exe` PID **3348**（Parent WMI 3268），CommandLine `"C:\WCB\python\python.exe" C:\WCB\e2e_provider.py`，状态 `registered=true online=true eventsSeen=0 patches=0`（重启后尚无交互事件属正常）；日志 `C:\WCB\logs\v4-native-provider.*`。
- 薄 App：`WinControlBar.exe` PID **988**，WMI 手动启动，窗口 `WinControlBar` Responding；Overview 显示接管开、后台服务运行中、自启勾选、看护已连接；`config.enabled=true`、language=`zh-CN`、hubAutoStart=true、minimizeToTray=false、showTrayIcon=false、v2ProviderRowsEnabled/TilesEnabled true。Light 主题从截图与 Hook `theme=1`/`custom_tiles_built theme=light` 验证。
- DPI：guest 96、App GetDpi=96、PerMonitor DpiValue=0、Settings100%。系统语言/应用文案仍中文。
- 最终 Hook（`hook.log`，02:25:52.899 Win+A）：`v2 UI timer started (33ms)`、`v4 UI timer started (120ms)`、`Captured original ItemsSource (6 items)`、`Applied unified slot order: native=5 custom=2 knownMeta=6`、`custom_tiles_built theme=light count=2`、`v2_bridge_status state=3 linkUp=1 attempts=1 authenticated=1 snapshots=1 lastError=`、**02:25:53.071 `v4_rows_mounted groups=1 items=3 pending=0 insertRow=1 hostW=358 theme=1`**。
- 最终截图：`v4-native-49-final-overview-light-zh-100.png`（App Overview/CC已打开见下一张）、`v4-native-50-final-cc-deployed.png`（App Overview 前景 + Win+A CC 右下显示 `Power preview` 滑条7、Power按钮、原生/自定义磁贴；中文/浅色/100%）。
- 结束后可见窗口仅 WinControlBar 与系统 TextInputHost。测试用 Python 控制台与自启产生的 WindowsTerminal 均只用 `ShowWindowAsync(SW_HIDE)` 隐藏，进程仍在（Python3348、WindowsTerminal3380），未杀 Hub/未改 Run。guest 保留 `C:\WCB\remaining-backup\*` 备份、`C:\WCB\logs\native-legacy-events.jsonl`、`deployments.json` 原审批记录（power_preview rev1，active）。

## 7. 发现 / 残余问题（只记录，未改源码）

1. **[UX，自启] HKCU Run 启动 Hub 会出现可见 Windows Terminal 控制台窗口**：两次真实重启均复现，窗口创建时间与 Hub 相同、标题为 Hub 路径；Hub 后台功能/Hook/部署不受影响。由 App/WMI 隐藏启动时不出现。若产品要求“后台静默自启”，建议后续把 Hub 改为 GUI 子系统或启动时隐藏/释放控制台；本次最终仅为干净截图用 ShowWindow 暂时隐藏，并未修复根因。
2. **[待定位，legacy 冷启动] 首次 15s 运行 publish 201/心跳/自然 retire 全成功，但 Hook 在该有效窗口没有 `v2_rows_built`；热态重跑（40s/30s）两次均即时挂载并在 retire 恢复 v4**。说明 native legacy 混合主路径已打通，但冷态首显存在时序/可观测性缺口，需研发复现；不确定是测试环境 CC 焦点/计时器还是 Hook 首轮消费问题。
3. **[布局容量，legacy] legacy `fan.quiet` 磁贴被 `tile_no_room` 诊断省略，只绘制 Auto/Boost 两个 legacy 磁贴**；provider snapshot 中三个都存在且 online。未判定为缺陷，记录真实渲染结果。
4. **[环境限制] DPI 150% 在该 guest 的 Settings 不提供，注册表强制被钳制为125%（dpi120）**；因此不能给出150%下 App/CC 可读性的结论。125% 已实测 App Overview（以及前轮已有125%证据）可读；本次未在125%逐一检查所有对话框。已恢复100%。
5. **未改任何源码/未提交 git**；`deployments.json` 保留未替换，仅新增正常运行时日志轮转 `hub.log.1` 等。

## 8. 证据索引

- A：[重启前基线](../../artifacts/build/v4-native-remaining-before.txt)、[备份/哈希](../../artifacts/build/v4-native-remaining-prereboot.txt)、[重启发起](../../artifacts/build/v4-native-remaining-reboot-launch.txt)、[重启后磁盘/进程/状态](../../artifacts/build/v4-native-remaining-after-reboot.txt)、[Provider 启动](../../artifacts/build/v4-native-remaining-provider-launch.txt)、[在线状态/Hook](../../artifacts/build/v4-native-remaining-after-provider.txt)、[App 启动](../../artifacts/build/v4-native-remaining-app-launch.txt)、截图 `v4-native-24-autostart-desktop-noapp.png`、`24-autostart-cc-deployed.png`、`25-autostart-app-overview.png`、`25b-autostart-app-controls.png`。
- B：[退出前](../../artifacts/build/v4-native-remaining-B-before-detach.txt)、[退出后](../../artifacts/build/v4-native-remaining-B-after-detach.txt)、[重新接管后](../../artifacts/build/v4-native-remaining-B-after-reattach.txt)、[Hook 摘录](../../artifacts/build/v4-native-remaining-B-hook-excerpt.log)；截图 `v4-native-26`–`29`。
- C：[停 App/Provider](../../artifacts/build/v4-native-remaining-C-stop-app-provider.txt)、[Ctrl+C 停 Hub](../../artifacts/build/v4-native-remaining-C-stop-hub.txt)、[停止后清理](../../artifacts/build/v4-native-remaining-C-after-stop.txt)、[legacy Hub 启动](../../artifacts/build/v4-native-remaining-C-launch.txt)、[legacy Hub 状态](../../artifacts/build/v4-native-remaining-C-legacy-launched.txt)、[Provider 脚本/SDK 检查](../../artifacts/build/v4-native-remaining-legacy-provider-check.txt)、[首跑分析](../../artifacts/build/v4-native-remaining-C-legacy-first-run-analysis.txt)、[首跑 Hook 全量](../../artifacts/build/v4-native-remaining-C-hook-first-run.log)、[活快照 seq7](../../artifacts/build/v4-native-remaining-C-legacy-active-snapshot.txt)、[事件与 Hook 恢复](../../artifacts/build/v4-native-remaining-C-legacy-event-check.txt)、[事件 JSONL](../../artifacts/build/v4-native-remaining-legacy-events.jsonl)、[停 legacy Hub](../../artifacts/build/v4-native-remaining-C-stop-legacy-hub.txt)；截图 `v4-native-30`–`36`。
- D：[基线](../../artifacts/build/v4-native-remaining-DPI-before.txt)、[125%](../../artifacts/build/v4-native-remaining-DPI-125.txt)、[注册表2](../../artifacts/build/v4-native-remaining-DPI-registry-set2.txt)、[重启后](../../artifacts/build/v4-native-remaining-DPI-after-reboot.txt)、[恢复后](../../artifacts/build/v4-native-remaining-DPI-restored.txt)；截图 `v4-native-38`–`48`。
- 最终：[状态/进程/Hook](../../artifacts/build/v4-native-remaining-final-state.txt)、[第二次重启进程](../../artifacts/build/v4-native-remaining-post-reboot2-procs.txt)、[Provider/App 启动](../../artifacts/build/final-provider-launch.txt)、[隐藏控制台](../../artifacts/build/final-hide-consoles.txt)；截图 `v4-native-49-final-overview-light-zh-100.png`、`v4-native-50-final-cc-deployed.png`。
