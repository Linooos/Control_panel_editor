# Native C# Hub 运行态修复报告（WinExe 自启静默 / legacy v2 冷启动定位）

- 日期：2026-12-29（host 时间，Asia/Shanghai）
- 范围：只改 `src/hub-native/**`、`tests/hub-*-tests/**`、本报告与 `artifacts/build/hub-fix-*`；未改 App/Views、Hook、Python、release 脚本；未写真实 HKCU；未 git commit；未使用 VM。
- 结论：
  1. **已修复（host 验证通过，待 VM 实机复验）**：`WinControlBar.Hub.exe` 由 console 子系统改为 Windows GUI 子系统（`WinExe`）。HKCU Run / CreateProcess 启动 `--background` 不再分配 console/Windows Terminal；CLI 在交互终端和控制台/管道重定向下仍可用。
  2. **已定位、未改 Hub 生产代码（证据指向 Hook 侧时序，不在本任务允许修改范围）**：C# Hub 在冷启动 hello 后会把 legacy publish 的非空 snapshot 立即经 bridge 发出。VM 首轮的有效窗口内 Hook 没有运行 `OnV2Tick`；其 latest-only mailbox 在首个 tick 时只剩 retire 后的空 snapshot，所以未渲染。新增了 Hub/bridge 回归测试证明不丢帧、重连重放当前快照。

## 1. HKCU Run 自启出现可见 Windows Terminal 窗口

### 1.1 根因

- 原 `WinControlBar.Hub.csproj` 为 `<OutputType>Exe</OutputType>`，apphost 是 **console 子系统**。
- 由 explorer 经 HKCU Run 启动时，Windows 为新 console 进程分配控制台；现代 Windows 把默认终端设为 Windows Terminal，于是可见窗口实际属于 `WindowsTerminal.exe`，控制台宿主为 `conhost.exe`。
- `Program` 的 `ShowWindow(GetConsoleWindow(), 0)` 对 Windows Terminal 不可靠：拿到的不是 Terminal 顶层窗口（或为 pseudoconsole 隐藏窗口），且 Linux/Windows Terminal 作为默认终端时该 hack 会失效。原实现还依赖 `--background` 在 `GetConsoleWindow` 后隐藏，窗口已经创建。

### 1.2 实现

- `src/hub-native/WinControlBar.Hub/WinControlBar.Hub.csproj`：`OutputType` 改为 `WinExe`。apphost 仍是 x64 PE32+，PE OptionalHeader.Subsystem 由 3（CUI）变为 2（Windows GUI）。
- 新增 `src/hub-native/WinControlBar.Hub.Core/Host/NativeConsole.cs`：
  - 入口在首次调用 `Console.*` 前执行 `NativeConsole.Prepare(background)`。
  - `--background`：立即返回，不 `AttachConsole`、不创建窗口、不写 stdout/stderr；`Program` 的 background 错误分支（invalid catalog / already_running / startup failed / 参数错误）全部静默；background 不注册 `Console.CancelKeyPress` 或 console `PosixSignal`，只保留 `ProcessExit`。
  - 非 background：未附加 console 时调用 `AttachConsole(ATTACH_PARENT_PROCESS=0xFFFFFFFF)`。成功则用 `Console.OpenStandardOutput/Error` + 新 `StreamWriter` 重新绑定非重定向的流；失败（如 Explorer 双击 `--help`，父进程无 console）直接返回，不分配/不显示额外窗口、不阻塞。
  - 重定向保护：用 `GetStdHandle` + `GetFileType` 识别 pipe/disk 句柄；`AttachConsole` 后如被重定向则 `SetStdHandle` 恢复原句柄，不绑定该流，stdout/stderr pipe 内容不被破坏。两路都被重定向时仍会尝试附着父 console（不写 console，只为 smoke-release 的 `CTRL_BREAK_EVENT` 能送达），若父进程无 console 则附着失败也无影响。
  - `Plan(background, alreadyAttached, stdoutRedirected, stderrRedirected)` 是纯策略，供 hub-native-tests 覆盖各种组合。
- 保留 `TryHideOwnBackgroundConsole` 仅作 best-effort；WinExe background 下没有 console，不再依赖它。

### 1.3 CLI 兼容性

| 场景 | 行为 |
|---|---|
| 终端交互运行 `--version` / `--help` | 附着父 console 重新绑定，输出可见（Python AllocConsole 实测屏幕缓冲区读到 `WinControlBar.Hub 1.0.0`） |
| stdout/stderr 被 host tests / smoke-release / `subprocess.PIPE` / 文件重定向 | 原句柄保留，正常输出；`--version` 得 `WinControlBar.Hub 1.0.0` |
| 参数错误（非 background） | 附着 console 后 stderr 输出，exit 2；重定向捕获 stderr 正常（`--port 99999` -> `WinControlBar.Hub: --port must be an integer in 0..65535`） |
| `autostart status` | stdout 输出 `installed=... upToDate=... changed=... lastError=...`；只读 HKCU，不写 |
| 前台正常启动（无 `--background`） | 继续输出 `WCB-HUB2 ...` 日志与 `WCB-HUB2-READY ...`；`CTRL_BREAK_EVENT` 可优雅退出并清理 `hub.json` |
| `--background` | 不附着/不创建 console，MainWindowHandle=0，无子进程 conhost/WindowsTerminal，stdout/stderr 0 字节，HTTP 正常 |
| Explorer 双击无 console 启动 | `AttachConsole` 失败后静默继续（`--version` exit 0、参数错误 exit 2），没有额外窗口 |

`scripts/verify-release.ps1` 经检查只要求 Hub exe 是 x64 PE（`Test-PeX64`），没有限制 console 子系统字段，因此未改该脚本或任何 release 流程。`tests/hub-host-tests` 新增 PE Subsystem==2 断言，以后若退回 Exe 会失败。

### 1.4 host 证据

- `artifacts/build/hub-fix-host-tests.log`：CLI smoke 通过（含新增 GUI subsystem 与 autostart status stdout 检查）。
- `artifacts/build/hub-fix-console-harness.log`：在真实分配的 console 中交互运行 `--version`，屏幕缓冲区读到 `WinControlBar.Hub 1.0.0`；随后 smoke-release 风格（stdout pipe + stderr STDOUT + `CREATE_NEW_PROCESS_GROUP`）启动前台 Hub，读到 ready line、`/v2/health` 200、发送 `CTRL_BREAK_EVENT` 后 `graceful=True exit=0 hub_json_remains=False`。
- `artifacts/build/hub-fix-background-probe.log`：`--background --state-dir %TEMP% ... --no-hook --no-bridge --no-log-file` 111ms 出 `hub.json`，health 200，`main_window_handle=0`、`main_window_title=[]`、`bg_child_processes=[]`、`bg_stdout_bytes=0 bg_stderr_bytes=0`。终止用 `Stop-Process`（background 按设计无 console，不走 Ctrl+C；未写入真实 HKCU）。
- `artifacts/build/hub-fix-version-stdout.txt`：`Start-Process -RedirectStandardOutput` 得到 `WinControlBar.Hub 1.0.0`。PE 读取：`machine=0x8664 magic=0x020B subsystem=2`。

## 2. Legacy v2 冷启动首轮未在 Control Center 渲染

### 2.1 VM 证据重读

来自 `docs/reviews/v4-native-remaining.md` §4.4、`artifacts/build/v4-native-remaining-C-*`：

- 02:06:36.079 Hook 注入 ShellHost 5708；02:06:36.291 `v2_bridge_authenticated`（Hub 已发初始空 snapshot seq0）；02:06:36.478 v4 poll connected。
- 02:06:59.009 Hook `v2 UI timer started (33ms)`，到 02:06:59.134 custom tiles built 后**没有** `v2_bridge_status` 或 `v2_rows_built`。
- 02:07:26.670 C# Hub `POST /v2/providers/local.fan.v2/publish` 201（seq1，rows=1/tiles=3）；02:07:41.777 state 200（seq2）；02:07:41.805 retire 200（seq3 空）；期间心跳/events 都正常。
- 直到 retire 后 **02:07:50.562** 才首次出现 `v2_bridge_status state=3 linkUp=1 attempts=1 authenticated=1 snapshots=4 lastError=`；紧接 02:07:50.641 `v4_rows_mounted`。`snapshots=4` 正好是 seq0（hello 空）+ seq1（publish 非空）+ seq2（state）+ seq3（retire 空）。
- 热态两轮：provider 02:11:10.231 启动，Hook 02:11:10.402–.405 即完成 `v4_unmounted_legacy_priority`/`v2_rows_built rows=1`/`v2_tiles_built count=2`，相差约 171ms；02:11:50.550 才恢复 v4。

### 2.2 C# Hub 代码检查

- `LegacyRuntime.ChangedLocked()` 对 publish/new provider、重新上线、state、retire 无条件 `_snapshotSeq++` 并调用 `_snapshotSink(frame, seq)`；`SnapshotSink` 不检查 `HookConnected`（`HookConnected` 只用于 App/debug 投影与状态）。
- `HubApplication` 将 `localLegacy.SnapshotSink` 接到 `LegacyBridgeServer.SubmitLegacySnapshotAsync`，将 `HookConnectedProvider` 接到 `bridge.HookConnected`；没有只通知 v4 或漏接 callback。`HookConnected` 不是 snapshot 发送门控。
- `LegacyBridgeServer.ActivateConnection()` 在合法 hello 后取 `SnapshotProvider()`（即 `LegacyRuntime.GetSnapshotFrame()` 当前状态）并重置 `_latest/_pending`，所以 hello 之前积累的状态不会丢、也不会用旧 pending 覆盖新状态；Writer loop 随后发送更新的 `_pending`。
- `SubmitLegacySnapshotAsync` 校验帧后同时更新 `_latest/_pending` 并 Pulse writer。无 Hook 连接时保留 pending，不报错；HookConnected false→true 的 hello 会重放当前 snapshot。
- 与 Python `src/deckhub2/bridge.py` 对比：同样是 latest-wins，`_activate` 同样在 hello 时发当前 snapshot；`Hub._state_changed` 同样直接 `submit_snapshot`。没有 C# 特有的“等下一次变更/等热态才发”的逻辑。

### 2.3 host 全进程复现（实际 WinExe Hub + legacy provider + TCP 假 Hook）

`artifacts/build/hub-fix-cold-bridge.py` 启动真实 Release `WinControlBar.Hub.exe --background --legacy-provider-publish --catalog-file renderer/catalog/catalog.json --no-hook --no-log-file`，先用 `bridge.json` 做 hello 并读初始空 snapshot，再启动仓库 `examples/fan_sim/provider_v2.py --duration 3`，记录 bridge 帧：

`artifacts/build/hub-fix-cold-bridge.log`：

```
frame seq=0 rows=0 tiles=0 at=hello
frame seq=1 rows=1 tiles=3 t=0.107s
frame seq=2 rows=1 tiles=3 t=3.145s
frame seq=3 rows=0 tiles=0 t=3.146s
PASS: cold hello -> 2 non-empty pushed frame(s) -> empty retire; active_to_retire_gap=3.0389999999999997s
```

即冷态 hello 后第一次 publish 约 **107ms** 就推到 bridge，非空帧保持到 retire 前（约 3.04s），不存在“首个 legacy publish 没送出 / 要等热态”的 Hub 行为。retire 后空帧也按序到达。

### 2.4 根因结论与边界

- **最高置信度根因在 Hook 侧**：首轮冷启动时 Hook 的 UI 派发（`OnV2Tick`/`DispatcherTimer`）在 02:06:59–02:07:50 期间没有运行；`V2BridgeMailbox` 是 latest-only（`latestJson` 单槽、`generation` 只保留最新），首个 UI tick 时读到的是 retire 后的空 snap，非空 snap 已被覆盖。热态下 UI timer 持续运行，所以 publish 后 ~171ms 即消费并挂载。Hook 日志的 `snapshots=4` 在该首 tick 打印，与“tx 已收齐 4 帧但未消费”一致。
- **剩余不确定性**：没有 Hook 侧每帧接收时间戳，无法从 VM 日志区分这 15s 里是 Hook I/O 线程没及时读 socket 还是 UI timer 没 tick；两者都在 Hook 进程，且 host 全进程测试已证明 C# Hub 写出发生在 publish 后 ~107ms。Hook 源码 `src/renderer-v2/deck_bridge_v2.cpp`（`PublishSnapshot` 覆盖单槽）与 `hook_tap.cpp`（`ConsumeV2MailboxOnUI` 只在 tick 中执行）正是该 latest-only 消费模式。按任务范围未改 Hook。
- **为何不用 Hub 侧兜底“修复”**：合法 retire 后必须发送空 snapshot 并让 v4 恢复；若 Hub 延迟/扣留 retire 空帧或重放旧的非空帧，会让已退休 provider 的 legacy 行继续显示，违反协议语义，也会破坏现有 retire/恢复测试。Hub 侧也没有 UI 消费 ack，无法知道 Hook 是否已渲染。
- 若需要彻底消除该冷态窗口，最小修改点应在 Hook：为 snapshot 增加接收/消费时间戳日志，或在该一次性冷启动场景中避免 UI 首 tick 前最新非空帧被 retire 空帧覆盖（例如 Hook 保留一代非空 transient 直到被消费/过期，或恢复 UI timer 的调度）。这不在 `src/hub-native/**` 允许范围内，本次未动。

### 2.5 新增回归测试（仅测试，无 Hub 生产逻辑改动）

`tests/hub-legacy-tests/BridgeTests.cs`：

- `bridge: cold hello -> publish -> retire frames are all delivered in order`：先 hello 收 seq0 空；随后 publish 立即读到 seq1 rows=4/tiles=3；retire 读到 seq2 空。证明冷 hello 后首个 publish 不需重连/热态。
- `bridge: reconnect after hookConnected false replays the latest legacy snapshot`：Hook 未连时 publish seq1；首连接 hello 得 seq1；断开使 `HookConnected` false；第二次 hello 仍得当前 seq1 rows=4/tiles=3，随后 retire 得 seq2 空。覆盖 connected false→true 重放 latest。
- 既有 happy path 仍覆盖“publish 先于 hello 排队”。

## 3. 改动文件

- 修改：`src/hub-native/WinControlBar.Hub/WinControlBar.Hub.csproj`（WinExe）
- 新增：`src/hub-native/WinControlBar.Hub.Core/Host/NativeConsole.cs`
- 修改：`src/hub-native/WinControlBar.Hub/Program.cs`（早期 console bootstrap、background 静默/不注册 console 信号）
- 修改：`tests/hub-native-tests/Program.cs`（NativeConsole.Plan 6 组策略断言）
- 修改：`tests/hub-host-tests/Program.cs`（Release Hub PE GUI subsystem 断言、`autostart status` stdout 断言）
- 修改：`tests/hub-legacy-tests/BridgeTests.cs`（冷 hello→publish→retire、断连重放回归）
- 新增：本报告、`artifacts/build/hub-fix-*` 日志与三个 host 探针脚本
- 未改：App/Views、`tests/app-*`、`src/renderer-v2/**`、`src/deckhub2/**`、`src/sdk/**`、`scripts/verify-release.ps1` 及其他 release 脚本。

## 4. 测试结果（最终 Release 构建）

| 测试 | 结果 | 日志 |
|---|---|---|
| `hub-native-tests` | PASS 227 checks, 0 failure | `artifacts/build/hub-fix-native-tests.log` |
| `hub-legacy-tests` | PASS 2328 checks, 0 failure | `artifacts/build/hub-fix-legacy-tests.log` |
| `hub-host-tests` | PASS 1044 checks, 0 failure | `artifacts/build/hub-fix-host-tests.log` |
| `hub-hook-tests` | PASS 376 checks, 0 failure | `artifacts/build/hub-fix-hook-tests.log` |
| `hub-v4-tests` | PASS 2094 checks, 0 failure | `artifacts/build/hub-fix-v4-tests.log` |
| 交互 console / CTRL_BREAK harness | PASS | `artifacts/build/hub-fix-console-harness.log` |
| background 无窗口/零输出/health 探针 | PASS | `artifacts/build/hub-fix-background-probe.log` |
| 全进程冷 legacy bridge 探针 | PASS | `artifacts/build/hub-fix-cold-bridge.log` |

构建日志：`artifacts/build/hub-fix-build-*.log`，全部 0 warning / 0 error。

## 5. 剩余需 VM 实机复验

1. **部署新二进制**：将本次 Release 的 `WinControlBar.Hub.exe`、`WinControlBar.Hub.dll`、`WinControlBar.Hub.Core.dll`（及 deps/runtimeconfig）替换到 VM 安装目录的 `app/`（或让负责发布的 agent 重新出包）；确认安装目录 Hub exe 的 PE Subsystem=2。不要在 host 写 HKCU。
2. **真实重启自启无窗口**：重启后不手动启动任何东西，确认：
   - `WinControlBar.Hub.exe` 由 explorer 经 HKCU Run `--background` 自动出现，Hub 功能/`/control/v1/status` 正常；
   - 没有与 Hub 同时出现/同 PID 的 `WindowsTerminal.exe` 顶层窗口、无 Hub 控制的 conhost 窗口（对照重启前记录的 Terminal/conhost 集合）；
   - 桌面上不再有标题为 Hub 路径的终端窗口。
3. **CLI 实机**：在 PowerShell/CMD 终端直接运行 `WinControlBar.Hub.exe --version`（可见 `WinControlBar.Hub 1.0.0`）、`--help`、错误参数、`autostart status`；在 Host/脚本管道重定向下再确认输出；不要在 VM 真实执行 `install/remove` 除非已备份原 Run 值。
4. **冷 legacy 复验**：停掉旧 Hub（新 WinExe background 无 console，旧的 `AttachConsole(pid)+GenerateConsoleEvent` 不能再用；用 `Stop-Process` 后重新启动新 Hub `--background --legacy-provider-publish` 并确认 Hook 注入）。等 Control Center（CC）冷打开且 Hook 日志出现 `v2_bridge_status state=3`、`v2 UI timer started` 后，再启动 `provider_v2.py --duration 15`，观察在 15s 有效窗口内是否出现 `v4_unmounted_legacy_priority`/`v2_rows_built` 和 legacy `Fan duty/Auto/Boost`；retire 后应恢复 v4。
5. **若 legacy 冷启动仍复现（用于最终钉死 Hook 侧）**：在同一 VM 上保持真实 Hook 运行，同时用本机 TCP 假 Hook（或 `artifacts/build/hub-fix-cold-bridge.py` 的思路）连同一个 C# Hub 的 bridge：若假 Hook 在 publish 后 <1s 收到 rows=1/tiles=3，而真实 Hook 仍到 retire 后才打印 `snapshots=4`，即可确证是 Hook 的 I/O/UI 调度与 latest-only mailbox 消费时序，不是 Hub 输出。随后应在 Hook 侧（另行授权范围）增加收帧/UI tick 时间戳并修复，而不是在 Hub 侧扣留 retire 空帧。

## 6. 备注

- 没有修改 `scripts/verify-release.ps1`：它当前无 console subsystem 断言，WinExe 仍通过其 x64/PE/托管检查；本次用 host test 固定 GUI subsystem 要求。如需在 release verify 里新增该断言，可在后续与 release 负责人一起改，避免本次触碰 release 流程。
- 未在 host 复现 VM 的 Hook UI 冷态 51s 停顿（host 没有交互 ShellHost/Control Center XAML），故 legacy 项标记为“根因定位/回归保障完成，待 VM 实机确认与最终修复决策”。
