# Review：阶段 4 薄 App 生命周期与后台 Hub 控制面

- 日期：2026-12-29
- 范围：App 默认非驻留、退出即结束；App 侧 Hook 注入默认停用、由 native Hub `HookSupervisor` 负责；总览/设置的后台服务状态、启动按钮、每用户自启开关与本地化文案；native Hub `autostart` 生命周期 CLI；纯逻辑/本地 fake HTTP/CLI 测试。
- 关联：[ADR 0007](../adr/0007-pure-runtime-hub-and-app-control-plane.md)、[Hub Runtime C# v1 Spec](../spec/hub-runtime-csharp-v1.md) §2/§4/§9、[Hub Host Review](hub-native-host.md)、[Hook Supervisor Review](hub-native-hook-supervisor.md)
- 未修改：`src/hub-native/WinControlBar.Hub.Core/**`、Python Hub、Hook C++ 渲染器、SDK、旧 draft 存储/审批/部署/MCP 语义、release scripts；未改 AboutPage（仍为空）；未 git commit；未写外部项目/归属/许可信息。并行 agent 已有的预览重做、审批部署改动（`ControlPreviewModel.cs`、`SliderAreaPage.*`、`V4ReadOnlyRenderer.cs`、`V4LiveViewBuilder.cs`、`ControlDraftPreviewLoader.cs`、`ApprovedDeploymentComposer.cs`、`tests/app-v4-live` 既有改动等）原样保留未回退。

## 1. 结论

- **App 默认非驻留**：新配置 `minimizeToTray=false`、`showTrayIcon=false`，关闭主窗口即 `CleanupBeforeExit` → `Mcp.Stop()` → 进程退出；旧配置缺失这两个字段按新默认 `false`，旧配置显式 `true` 仍保留（旧模式托盘继续可用）。App 启动路径从不调用 `StartupService`/不写自身 Run 项，`Settings` 的“开机静默自启动”仅作为旧模式兼容选项并默认关闭。
- **Hook 注入归属切换**：`App.OnLaunched` 不再无条件 `Injector.StartWatching()`；仅在发现旧版（非 native）`hub.json` 时启动 App 侧 `HookInjectorService` 作兼容 fallback。native Hub（`hub.json.runtime` 为 `wincontrolbar-hub-native` 或 `csharp`，且含 64 位 hex `manageToken`）运行期，总览的接管状态来自 `GET /control/v1/status` 的 `hook.enabled/injected/targetPid/lastError` 与 `bridge.hookConnected`，映射为本地化文案（等待 ShellHost / 已连接 / 缺少 Hook 组件 / 失败重试中 / 资源管理器重启保护 / 未启用），不显示内部错误码。
- **不杀 Hub、不杀 Hub 管理的 ShellHost**：App 退出只 `Mcp.Stop()`、释放自己的 `HookInjectorService` 与 `HubLifecycleService`；`HubLifecycleService` 无任何 `Kill`/进程枚举，App 启动的 Hub 不挂 Job、退出不停止。native 模式下总览“重新接管”只写 `config.enabled=true` 并 `Save()`（触发 `Local\WinControlBar_ReloadEvent`），`Hub` 继续看护；“退出接管”只写 `config.enabled=false` + reload 让 Hook 原地 `RestoreAllOnUI`，不调用 `DetachTakeoverAsync`/不杀 ShellHost。旧版 fallback 保留原行为。
- **后台服务总览/设置**：总览新增“后台服务”卡片（状态点/本地化状态、说明“关闭本窗口不会停止它”、`启动后台服务`、`刷新状态`、`登录 Windows 后自动启动后台服务` 复选、MCP 生命周期说明）；2 秒 `DispatcherTimer` 轮询，`Unloaded` 停止；`Loaded` 立即刷新。无 Hub 时显示未启动；旧版 Python Hub 显示“旧版后台服务，不受本应用管理”且禁用启动（不覆盖/不启第二个）；版本不匹配/不可达/启动中对应文案；可执行文件缺失时禁用启动并显示缺失提示。设置页同时提供“后台服务自启（推荐）”开关与状态说明，旧 App 自启复选文案改为“旧版”。
- **启动与自启**：`HubLifecycleRules.BuildExecutableCandidates` 依次定位 `<AppBase>\native-hub\WinControlBar.Hub.exe` → `<AppBase>\WinControlBar.Hub.exe` → 仓库开发树 `src/hub-native/WinControlBar.Hub/bin/{Release,Debug}/net10.0-windows/WinControlBar.Hub.exe`（及 `dist/native-hub`）。启动使用 `ProcessStartInfo{ UseShellExecute=false, CreateNoWindow=true, Arguments="--background", WorkingDirectory=exe 目录 }`，不传 token/密码/port/state-dir，不捕捉输出；随后最多 8 秒轮询 discovery+`/control/v1/status` 直到 `runtime=="csharp"` 且状态 200。已 native 运行/旧版/版本不符均幂等返回且不重复起进程。
- **每用户自启 CLI**：`WinControlBar.Hub.exe autostart install|remove|status [--state-dir DIR]` 在 `Program.Main` 最前面（`HubCommandLine.Parse` 之前）分流，经 `AutostartService.CreateCurrentUser(stateDir)` 只操作 HKCU Run 的 `WinControlBar.Hub` 值；输出固定 `installed/upToDate/changed/lastError` 四行（不含命令路径/凭据），退出码 `0`/`1`，非法参数 `2`。App 只调用该 CLI（`--background` 不变）；`HubAutoStart` 偏好默认 `true`，仅在用户点击“启动后台服务”成功或显式拨动开关时才执行 `install`/`remove`，Hub 启动过程本身永不写注册表；失败显示本地化提示。
- **验证**：新增 `tests/app-v4-lifecycle` `PASS: 370/370`；App Release x64 `0 警告 / 0 错误`；`app-v4-live` `19 passed, 0 failed`；`app-v4-l10n` `1848/1848`；`app-v3-config` `45/45`；`app-v4-deploy` `14/14`；`app-v4-draft` `64/64`；`app-v4-client` `18/18`；`app-v3-mcp` `62/62` 与 windows 目标 `55/55 + 231/231`；Hub `0 警告 / 0 错误`；`hub-host-tests` `1041 checks` 回归；`hub-native-tests` `221 checks` 回归。真实 Hub 启动/自启注册表/ShellHost 注入未在本机执行，留 VM lead（见 §5）。

## 2. 改动清单

### 2.1 App（`src/app-v3/**`）

| 文件 | 改动 |
|---|---|
| `Models/AppConfig.cs` | `MinimizeToTray` 默认 `true→false`；`ShowTrayIcon` 默认 `true→false`；新增 `hubAutoStart` 默认 `true`。JSON 缺失字段自动取新默认，显式旧值保留。 |
| `Services/HubLifecycleService.cs`（新增） | 纯逻辑：`HubDiscoveryProbe`（只读 discovery，返回无 token 的 `HubDiscoveryInfo`）、`HubLifecycleRules`（legacy fallback 判定、状态映射、按钮可用性、hook 状态映射与本地化 key、可执行文件候选/定位、`--background` `ProcessStartInfo`、autostart CLI 输出解析）、`HubLifecycleService`（`RefreshAsync`/`StartAsync`/`QueryAutostartAsync`/`SetAutostartAsync`；构造可注入 locator/processStarter/autostartRunner/超时用于测试；无 Kill、无 token 日志）。 |
| `Services/HubControlClient.cs` | `HubHookStatus` 增加 `LastError` 并解析状态响应中已有的 `hook.lastError`（仍为闭集严格解析；此文件原为未提交新增，本次只做该增补）。 |
| `Services/HookInjectorService.cs` | `StartWatching()` 增加一次性 guard（`Interlocked`），避免重复启动 watch loop；其余旧行为不变。 |
| `App.xaml.cs` | 新增 `HubLifecycle`、`LegacyInjectorActive`；`OnLaunched` 仅在 `LegacyInjectorActive`（发现旧版非 native Hub）时 `Injector.StartWatching()`；否则不启动 App 侧 watcher。 |
| `MainWindow.xaml.cs` | 托盘菜单在 native 模式只写 `Enabled` + `Save`（reload），仅在 legacy 模式调用 `Injector.ResetAndReconnectAsync/DetachTakeoverAsync`；退出清理增加 `App.HubLifecycle.Dispose()`（只释放自身 HttpClient，不影响 Hub）。 |
| `Views/OverviewPage.xaml(.cs)` | 新增“后台服务”卡片；2s 定时刷新/Hub 状态按钮/自启复选与 CLI 调用；native Hub 模式下引擎状态改读 `/control/v1/status` 映射；Reset/Detach 分支为 config+reload（不杀 Hub 管理的 ShellHost），legacy fallback 保留；`OverviewPage_ActualThemeChanged` 仍刷新状态/预览并同步 Hub 卡片；无 token/端口/hash/seq 展示。 |
| `Views/SettingsPage.xaml(.cs)` | 新增后台服务自启开关（调用 Hub CLI，禁用条件与失败提示）；旧 App 自启选项/托盘选项改为旧模式说明；`ResetDefaults` 同步新开关。 |
| `Services/Loc.cs` | 新增 `hub_*` / `eng_hub_*` / `st_hub_*` 双语键；更新 `ov_engine_title`、`ov_reset_hook`、`st_autostart_*`、`st_tray_*` 文案；英文值无 CJK。 |

### 2.2 Hub 生命周期 CLI（仅允许文件 `src/hub-native/WinControlBar.Hub/Program.cs`）

- `Main` 最前分流 `autostart`，启动 HTTP/Hook 的常规路径不变。
- 新增纯函数 `TryParseAutostartArgs`、`FormatAutostartState`、`AutostartExitCode` 与 `RunAutostart`；只在 `RunAutostart` 显式调用 `AutostartService.CreateCurrentUser(stateDir)`，普通启动/`--background` 不写注册表。未改 `WinControlBar.Hub.Core/**`。

### 2.3 测试与日志

- 新增 `tests/app-v4-lifecycle/app-v4-lifecycle.csproj`、`Program.cs`（370 checks）：配置默认/迁移/显式保留；discovery 探测与 legacy fallback；服务状态映射（未启动/运行/旧版/不支持/不可达）；按钮可用性与 snapshot 标志；exe 候选顺序/开发树回退/定位/`ProcessStartInfo`（仅 `--background`、无窗口、无 secrets/port/state-dir）；hook 状态与 lastError 映射及本地化 key；本地 fake HTTP（TCP loopback）验证 `/control/v1/status` 解析/lastError/不支持 runtime/500/legacy；StartAsync 分支（已运行幂等、旧版阻止第二实例、无 exe、fake 进程写入 discovery 成功启动、超时且不杀进程）；autostart 输出解析/动作映射/缺 exe；`Program.TryParseAutostartArgs`/`FormatAutostartState`/退出码；源码契约（App 默认不 StartWatching、不启动 App 自启、不杀 Hub、启动仅 `--background`、Overview 文案与无 token、About 空白、native detach 不调用旧 Detach/Reset 等）；双语 key 解析与英文无 CJK。
- 更新 `tests/app-v3-config/Program.cs`：新默认与旧配置缺失字段、显式 `true` 保留。
- 更新 `tests/app-v4-live/Program.cs`：新增 `lifecycle.thin_app_background_hub_contract`，总用例 `19 passed`；原 18 项保留。
- 未改 `tests/app-v4-l10n` 断言；其全量 Loc map/视图源码审计通过。
- 日志（`artifacts/build/app-lifecycle-*.log`）：
  - `app-lifecycle-build.log`：App Release x64 `0 个警告 0 个错误`
  - `app-lifecycle-hub-build.log`：Hub `0 个警告 0 个错误`
  - `app-lifecycle-tests-build.log` / `app-lifecycle-tests.log`：`370/370 checks passed`
  - `app-lifecycle-live.log`：`19 passed, 0 failed, 19 total`
  - `app-lifecycle-l10n.log`：`1848/1848 checks passed`
  - `app-lifecycle-config.log`：`45/45 checks passed`
  - `app-lifecycle-deploy.log`：`14 passed`
  - `app-lifecycle-draft.log`：`64 passed`
  - `app-lifecycle-client.log`：`18 passed`
  - `app-lifecycle-mcp.log`：`62/62`；`app-lifecycle-mcp-windows.log`：`55/55 + 231/231`
  - `app-lifecycle-hub-host-tests.log`：`PASS: 1041 checks`
  - `app-lifecycle-hub-native-tests.log`：`PASS: 221 checks`

## 3. 生命周期与状态流

### 3.1 App 启动

1. `App` 构造：加载/迁移 `config.json`；创建 `HookInjectorService`（构造不启动 watcher）、停止态的 `McpRuntimeService`、`HubLifecycleService`。
2. `OnLaunched`：创建 `MainWindow`；用 `HubDiscoveryProbe` 读 `hub.json`（默认 `%LOCALAPPDATA%\WinControlBarDeck\v2\hub.json`，沿用 `WCB_V4_HUB_FILE`/`WCB_V2_HUB_FILE` 覆盖）。
   - 无 discovery / native discovery：`LegacyInjectorActive=false`，不启动 `Injector`；App 不注入、不看护。
   - 旧版（`api==2` 且无 native `manageToken/runtime`）：`LegacyInjectorActive=true`，调用 `Injector.StartWatching()` 保持旧环境兼容。
3. `OverviewPage.Loaded`：应用语言/主题、刷新配置预览；启动 2s timer 并异步 `RefreshAsync`。`Unloaded` 停 timer。

### 3.2 总览状态机

`HubLifecycleRules.MapServiceState`：
- `GET /control/v1/status` 200 且 `name=wincontrolbar-hub-native`、`runtime=csharp`、`runtimeApiVersion=1` → `Running`（仅此时把 `Status` 交给 UI）。
- 200 但 runtime/api/name 不符 → `VersionUnsupported`。
- `manage_unavailable`（旧 Hub 无管理 token/端点）→ `LegacyUnsupported`。
- `no_hub_discovery` → `NotRunning`；`invalid_discovery/connect_failed/timeout/request_failed/5xx` 等 → `Unreachable`；`invalid_response/unauthorized/token_role_forbidden` → `VersionUnsupported`。

按钮可用性：`CanStart = exe 可用 && (NotRunning || Unreachable)`；运行中/启动中/旧版/不支持禁用；`Refresh` 非启动中/非 busy 可用；`HubAutostartCheck` 仅 exe 可用且非 busy 可点；Hook 操作按钮仅 `Running` 或 `LegacyInjectorActive` 可用。总览不展示端口、token、hash、seq 或 Hub `stateDir`。

Hook 映射（native）：`enabled=false → 未启用`；`injected && bridge.hookConnected → 已连接`；`injected && !hookConnected → 已注入等待连接`；`lastError=hook_dll_missing → 缺组件`；`explorer_restart_guard → 已暂停`；`injection_failed/injection_exception/supervisor_error → 失败将自动重试`；其余（含 `target_not_found`/null）→ 等待 ShellHost（按 Win+A）。未知错误码不显示、落到等待状态。

### 3.3 启动 Hub

`StartHub_Click` → `HubLifecycleService.StartAsync`：
1. 先 `RefreshAsync`：已运行→`AlreadyRunning`；旧版→`LegacyRunning`；不支持→`VersionUnsupported`；均不启动进程。
2. 定位 exe；缺失→`ExeMissing`。
3. `Process.Start(BuildStartInfo(exe))`（`--background`、`UseShellExecute=false`、`CreateNoWindow=true`、cwd=exe 目录、不挂 Job）；`Process` 句柄只用于等待期间判断 `HasExited`，方法结束 `Dispose` 句柄（不杀进程）。
4. 每 250ms 轮询 `RefreshAsync`（最长 8s）；观察到 `Running`→`Started`；`LegacyUnsupported`/`VersionUnsupported` 提前返回；进程提前退出→`Failed`；超时→`TimedOut`，**不终止进程**。
5. 成功且 `config.hubAutoStart=true` → 调 `WinControlBar.Hub.exe autostart install`；失败/超时→总览显示本地化失败提示。`LegacyUnsupported` 时显示旧版提示，不覆盖旧 Hub discovery。

### 3.4 自启 CLI 流程

- 总览/设置拨动自启：写 `config.hubAutoStart`，随后 `autostart install`（开）或 `remove`（关）；失败显示 `hub_autostart_failed`，不改回开关（偏好保留，下次启动重试）。
- 首次点击“启动后台服务”成功时若偏好为开，自动 `install`（默认开，符合“首次成功启动后启用”）；用户无需手动拨动。若偏好关闭，仅启动 Hub，不写 Run。
- CLI 输出解析器只接受 `installed/upToDate/changed=true|false` 与 `lastError=none|<code>`；`lastError≠none` 或退出码非 0 视为失败；输出中无路径/凭据。

## 4. 兼容与行为差异

1. **旧配置保留**：旧版 `config.json` 里通常已显式写入 `"minimizeToTray": true/showTrayIcon:true`（旧默认落盘），按“显式 true 保留用户选择”原则仍会继续启用托盘/隐藏模式；只有新安装或字段缺失的配置变为非驻留。若希望所有旧用户强制迁移为非驻留，需要另行决定迁移策略（本任务未做，以免覆盖显式选择）。
2. **旧 Python Hub**：启动时发现非 native discovery 才启用 App Injector 旧路径；此模式下 `LegacyInjectorActive` 在本次进程生命周期内保持为 `true`。若用户随后手动换成 native Hub，应重启 App 才能切到 native 看护（避免同一进程内 App watcher 与 Hub supervisor 并发；重开 App 后 discovery 已是 native，旧 watcher 不会启动）。
3. **旧 App 自启 Run 项**：`StartupService` 不再是启动路径的一部分，仅在设置页旧模式开关显式拨动时写/删 `HKCU\...\Run\WinControlBar`；已存在的旧值不自动删除（保持用户已有旧模式），新用户默认无值。Hub 使用独立的 `WinControlBar.Hub` 值，互不改写。
4. **MCP/草稿/审批/部署**：均在 App 进程内，生命周期不变；App 关闭即 `Mcp.Stop()`→Agent 断开；已部署控件/Hook/Provider 由 Hub 继续。

## 5. 未实机项与风险（交 VM lead 验证）

| 编号 | 未在本机验证项 | 说明/验收判据 |
|---|---|---|
| V1 | **真实启动 `WinControlBar.Hub.exe --background`** | 本机测试只注入 fake `processStarter`；VM 需从 App 实际点击“启动后台服务”，确认新进程出现、无控制台窗口、`hub.json` 在 8s 内可发现、总览状态变运行中；关闭 App 后 Hub 进程仍在、`/control/v1/status` 仍 200。 |
| V2 | **真实 packaging 布局** | App 当前 csproj 未打包 Hub exe；发布/安装包需把 Hub exe（及其 runtimeconfig/依赖或自包含发布）放到 `<AppBase>\native-hub\WinControlBar.Hub.exe`。开发机上 `BuildExecutableCandidates` 会回退到仓库 `src/hub-native/.../bin/Release/net10.0-windows/WinControlBar.Hub.exe`。若 Hub 从 dev 目录运行，其 `HookDllLocator` 先找同目录 Hook DLL 再回退 `%ProgramFiles%\WinControlBar\WinControlBar.Hook.dll`；发布布局需确保 Hook DLL 可达。 |
| V3 | **真实 HKCU 自启写入/登录拉起** | `autostart install/remove` 仅用 fake/只读 `status` 验证；VM 快照上确认只写/删 `WinControlBar.Hub`（REG_SZ，命令 `"…\WinControlBar.Hub.exe" --background [--state-dir "…"]`），原 `WinControlBar` 与其他 Run 项不变；注销/登录后 Hub 自动运行且无控制台；移动 exe 后 `status` 报 `upToDate=false`，再 `install` 更新；重复执行幂等。注意必须经 apphost `WinControlBar.Hub.exe` 调用（`dotnet WinControlBar.Hub.dll` 时 `Environment.ProcessPath` 是 `dotnet.exe`）。 |
| V4 | **真实 Hub Hook 注入/恢复与总览状态** | App 只映射 `/control/v1/status.hook`；VM 需确认 Win+A 启动 ShellHost 后 Hub 注入成功，总览文案从“等待控制中心”变“已连接”；点“退出接管”只写 config+reload 且不杀 Hub 管理的 ShellHost（Hook 原地 `RestoreAllOnUI`），再点“重新接管”恢复；同时确认 App 没有启动自己的 `HookInjectorService`（无双 watcher/双注入）。 |
| V5 | **App 关闭/托盘路径真实 UI** | 验证默认 `MinimizeToTray=false` 下点窗口 X 后进程真正退出（任务管理器无 `WinControlBar.exe`）、MCP 端口释放；显式开启旧模式时仍可隐藏到托盘并恢复；`ShowTrayIcon=false` 时无托盘图标；旧配置显式 true 的迁移行为。 |
| V6 | **旧 Python Hub/旧版 discovery** | 用旧 Hub 写出的无 `manageToken` discovery 启动 App：确认 `LegacyInjectorActive=true`、旧 Injector 路径工作、总览后台服务卡片显示旧版且不启动第二实例。 |
| V7 | **升级后 App exe 路径变化** | `autostart` 的 exe 路径取自 `Environment.ProcessPath`；App 安装位置变化后需重新 `install` 或由安装器调用；当前 `Query` 的 `upToDate` 可用于检测旧路径（但 UI 不展示路径）。 |

## 6. 已知设计边界

- **Hub 停止语义**：本任务 App 不提供“停止后台服务”按钮（仅启动/刷新/自启），避免误停共享后台；Hub 退出/停止逻辑仍由 Hub 自身信号与 `HookSupervisor.StopAsync` 负责（见 Hook Supervisor Review R4/R12）。
- **旧版 fallback 的进程内切换**：见 §4.2；不实现运行时从 legacy watcher 动态切换到 native supervisor，避免并发注入。
- **自启 CLI 参数**：`autostart` 仅支持 `--state-dir`；会拒绝其他参数（`--port`/`--hook-dll` 等绝不能持久化进 Run，符合 Core AutostartService 约束）。App 以默认 state-dir 启动 Hub，因此 App 侧 `install` 不追加 `--state-dir`。
- **MCP 说明**：总览文案明确“连接 Agent 与草稿仅在 App 打开时可用；关闭 App 后 Agent 断开，已部署控件与后台服务继续运行”，与 ADR 0007 §3 一致。
- **无外部信息/About**：未向 AboutPage 写任何内容，未添加仓库/作者/许可/链接。

## 7. 复现命令

```powershell
$env:DOTNET_ROOT = (Join-Path $PWD '.runtime\dotnet')
$env:DOTNET_CLI_HOME = (Join-Path $PWD '.runtime\dotnet-home')
$env:NUGET_PACKAGES = (Join-Path $PWD '.runtime\nuget')
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$d = '.\.runtime\dotnet\dotnet.exe'

& $d build src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 --nologo -v minimal
& $d build src\hub-native\WinControlBar.Hub\WinControlBar.Hub.csproj -c Release --nologo -v minimal
& $d build tests\app-v4-lifecycle\app-v4-lifecycle.csproj -c Release --nologo -v minimal
& $d tests\app-v4-lifecycle\bin\Release\net10.0-windows\AppV4LifecycleTests.dll

& $d build tests\app-v4-live\AppV4LiveTests.csproj -c Release --nologo -v minimal
& $d tests\app-v4-live\bin\Release\net10.0-windows\AppV4LiveTests.dll
& $d build tests\app-v4-l10n\AppV4L10nTests.csproj -c Release --nologo -v minimal
& $d tests\app-v4-l10n\bin\Release\net10.0\AppV4L10nTests.dll
& $d build tests\app-v3-config\ConfigDurabilityTests.csproj -c Release --nologo -v minimal
& $d tests\app-v3-config\bin\Release\net10.0\ConfigDurabilityTests.dll
& $d build tests\hub-host-tests\hub-host-tests.csproj -c Release --nologo -v minimal
& $d tests\hub-host-tests\bin\Release\net10.0-windows\hub-host-tests.dll
```
