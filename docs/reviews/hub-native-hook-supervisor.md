# Review：C# Native Hub 的 Hook 看护（HookSupervisor）与每用户自启（AutostartService）

- 日期：2026-12-28
- 范围：已批准计划阶段 3/4 的前置：为 `WinControlBar.Hub.Core` 实现不依赖 App 进程的 `IHookSupervisor` 与每用户登录自启模块，以及纯逻辑/假对象测试。
- 关联：[Hub Runtime C# v1 Spec](../spec/hub-runtime-csharp-v1.md) §9、[ADR 0007](../adr/0007-pure-runtime-hub-and-app-control-plane.md)、[Foundation review](hub-native-foundation.md)、[ADR 0003](../adr/0003-l1grid-flat-row-host.md)
- 新增/修改文件（仅本任务写范围）：
  - `src/hub-native/WinControlBar.Hub.Core/Runtime/HookSupervisor.cs`
  - `src/hub-native/WinControlBar.Hub.Core/Runtime/AutostartService.cs`
  - `tests/hub-hook-tests/hub-hook-tests.csproj`、`tests/hub-hook-tests/Program.cs`、`tests/hub-hook-tests/.gitignore`
  - `artifacts/build/hub-hook-build.log`、`artifacts/build/hub-hook-tests.log`
  - 本报告
- 未修改：`Program.cs`、`Host/*`、`v4`/`legacy`/Foundation 共享文件、App、Python、Hook C++、SDK、安装脚本；未 git commit；未写入外部项目/归属/许可信息。

## 1. 结论

- **HookSupervisor 已实现并可直接由 Program 实例化**：在 Hub 进程内定位已存在的同用户 `ShellHost.exe`（**不启动** ShellHost）、用与 App 相同的 `Windows.UI.Xaml.dll!InitializeXamlDiagnosticsEx` 调用注入 `WinControlBar.Hook.dll`、成功后设置 `Local\WinControlBar_ReloadEvent`、约 1.5 秒周期看护（目标退出自动重注、PID 复用识别、失败重试、explorer 重启保护）、固定 code 脱敏状态、`StopAsync`/`DisposeAsync` 清理并恢复。
- **AutostartService 已实现并通过假注册表测试**：仅操作 HKCU `Software\Microsoft\Windows\CurrentVersion\Run` 的 `WinControlBar.Hub` 值（REG_SZ），不改 App 的 `WinControlBar` 值，不触碰 HKLM/服务/计划任务；命令只允许 `"<canonical-exe>" --background [--state-dir "<canonical-dir>"]`，拒绝相对路径、引号/控制字符与任何可选参数注入；`Enable/Disable/Query` 幂等；**构造/启动不自动写注册表**，真实 HKCU 实现只有 `AutostartService.CreateCurrentUser(...)`（或显式传入 `CurrentUserRunRegistry`）才会被调用。
- **验证**：`hub-hook-tests` 真实工程构建 `0 警告 / 0 错误`；测试 `PASS: 376 checks, 0 failure(s)`，独立连续运行 6 次均退出 0；现有 `hub-native-tests` 仍 `221 checks, 0 failure(s)`。
- **安全边界**：本机（开发机）**没有执行真实注入**，**没有读写真实 HKCU Run**。所有注入/进程/桥/时钟/注册表交互在测试中均为 fake；唯一的 OS 副作用是临时目录下创建 2 字节的假 `WinControlBar.Hook.dll`（从未被加载）与 `CommandLineToArgvW` 解析字符串。真实注入与真实自启注册表必须留到一次性 VM 验证（见 §6）。

## 2. 原 App 事实（先读代码，以下为证据）

### 2.1 目标进程与权限：attach 现有 ShellHost，不启动它，不要求管理员

- `src/app-v3/App.xaml.cs:57` 构造 `HookInjectorService`；`:62-74` `OnLaunched` 无条件 `Injector.StartWatching()`（没有 `--no-hook` 概念）。
- `src/app-v3/Services/HookInjectorService.cs:273-281` `FindTargetProcess("ShellHost")` = `Process.GetProcessesByName("ShellHost")` 中首个 `!HasExited`；`:166-210` `TryAttach` 只查找**已存在**的 ShellHost，不 `Process.Start`。未找到时状态为“未检测到 ShellHost，请按 Win+A 打开一次控制中心”（`Services/Loc.cs:224`）——即由系统 Win+A 启动 ShellHost，App 只附着。
- `src/app-v3/app.manifest` 没有 `requestedExecutionLevel`（asInvoker），注入完全在同用户权限内完成；无管理员/服务/提权步骤。
- 注入 DLL 路径：`HookInjectorService.cs:46` = `Path.Combine(AppContext.BaseDirectory, "WinControlBar.Hook.dll")`。App 的 csproj（`src/app-v3/WinControlBar.App.csproj:43-47`）把 `dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll` 链接复制为 App 输出目录中的 `WinControlBar.Hook.dll`，所以真实安装布局是 `<App 安装目录>\WinControlBar.Hook.dll`（README/脚本默认 `C:\Program Files\WinControlBar\`）。

### 2.2 注入调用

`src/app-v3/Services/HookInjectorService.cs:8-17, 183-209`：

```csharp
private static readonly Guid ClsidWinControlBarHook = new("C4B1A920-6E54-4B3D-9A1F-802411260001");

[DllImport("Windows.UI.Xaml.dll", CharSet = CharSet.Unicode)]
private static extern int InitializeXamlDiagnosticsEx(
    string endPointName, uint pid, string wszDllXamlDiagnostics,
    string wszTAPDllName, Guid tapClsid, string wszInitializationData);

int hr = InitializeXamlDiagnosticsEx(
    "VisualDiagConnection1", (uint)target.Id, "", HookDllPath,
    ClsidWinControlBarHook, ConfigService.DataDir);
```

- `hr == 0` 才记录 `_attachedPid = target.Id`；随后调用 `_configService.SignalHookReload()`（`HookInjectorService.cs:198`）。
- `ConfigService.DataDir` = `%LOCALAPPDATA%\WinControlBar`（`Services/ConfigService.cs:10-12`）。
- `SignalHookReload()` = `OpenEventW(EVENT_MODIFY_STATE, false, "Local\\WinControlBar_ReloadEvent")` → `SetEvent` → `CloseHandle`（`ConfigService.cs:213-221`）；`Save(notifyHook:true)` 也会调用它（`:178`）。
- `docs/reviews/round-1-hook.md:51` 记录：“返回 `hr==0` 只表示诊断注入调用成功，不表示任何 UI 已建好”。
- 失败（DLL 不存在、无目标、HRESULT 非 0、异常）只更新 UI 状态，不崩溃 App（`:168-180, 202-209`）。

### 2.3 看护 / 重启 / explorer 保护

- `HookInjectorService.cs:20` `PeriodicTimer(1500ms)`；`:48-51` `StartWatching()` 后台 `Task.Run`；`:138-164` `WatchLoopAsync`：先立即 `TryAttach()`，之后每 tick：
  1. `CheckExplorerCrashGuard()`（`:110-136`）：记录 `explorer` 进程 PID；若 30 秒窗口内 PID 变化 ≥2 次 → 把配置 `Enabled=false`、`Save(notifyHook:true)`（即通知 Hook 还原）并请求通知；不杀 ShellHost。
  2. 已附着时用 `Process.GetProcessById(_attachedPid).HasExited` 判断；退出则清空 `_attachedPid`，随后 `TryAttach()` 找新的 ShellHost 重新注入。
  3. 未附着时每次 tick 重试 `TryAttach()`（DLL 缺失/无目标/注入失败都会持续重试）。
- `DetachTakeoverAsync()`（`:70-108`，“退出接管”/托盘“停止并退出”）：设置 `_detached=true`、配置 `Enabled=false` 并 `Save(notifyHook:true)`（原子写 config + 触发 `ReloadEvent`，Hook 收到后 `ApplyConfigOnUI` 执行 `RestoreAllOnUI` 还原原生 UI），然后 `Kill(false)` 已附着的 ShellHost（若没有已附着 PID 则杀掉所有 `ShellHost`），等待 300ms。`MainWindow.xaml.cs:81-85` 托盘“退出并停止接管”走此路径；`OverviewPage.xaml.cs:366-379` 按钮走此路径。
- `ResetAndReconnectAsync()`（`:212-252`）：配置 `Enabled=true`、杀掉已附着/全部 ShellHost、等 700ms，再最多 6 次 ×500ms `TryAttach`。
- `ResumeFromDetached()`（`:63-68`）：总开关重新打开时清除 `_detached` 并 `TryAttach`（`OverviewPage.xaml.cs:333-342`）。
- 普通窗口关闭：`MainWindow.xaml.cs:143-155` 在 `MinimizeToTray` 时只是隐藏窗口到托盘，**不退出接管**；`ExitApplication/CleanupBeforeExit`（`:169-188`）只 `Injector.Dispose()`（取消 timer/CTS），**不**执行 `DetachTakeoverAsync`、不改 config、不杀 ShellHost。即 App 正常退出会把已注入的 Hook 留在 ShellHost 内（Hook 自己因 Hub/App 离线只显示离线态），只有显式“退出接管”才还原。

### 2.4 还原 / 退出接管的现有契约（Hook 侧）

- `src/renderer-v2/Hook/WinControlBar.Hook.def` 只导出两个 COM 入口：`DllGetClassObject`、`DllCanUnloadNow`（PRIVATE）；**没有** detach/unload 导出。`hook_tap.cpp:5431-5485` 是 `IClassFactory`/`DllGetClassObject`/`DllCanUnloadNow`/`DllMain`；没有外部卸载/还原 API。
- `hook_tap.cpp:3426-3528` `SetSite(pUnkSite)`：从 `IXamlDiagnostics::GetInitializationData` 取初始化串写入 `g_dataDir`（`:3460-3469`；空则 `%LOCALAPPDATA%\WinControlBar`，`:92-101`）；从 `g_dataDir\config.json` 读 `HookConfig`（`:3481`；缺省 `enabled=true`，见 `config.h`），启动 `AdviseVisualTreeChange` 与 watcher 线程；`enabled` 时启动 v4/v2 渲染。
- watcher 线程（`hook_tap.cpp:5389-5428`）创建 `Local\WinControlBar_ReloadEvent`，每秒等待或检测 `config.json` mtime；收到信号/文件变化且解析有效时调用 `ApplyConfigOnUI()`。
- `ApplyConfigOnUI()`（`:4981-5009`）：若 `!m_config.enabled` → 关 v4 渲染并调用 `RestoreAllOnUI()`（`:3928-3986`，隐藏 overlay、移除插件 UI、恢复外层 ScrollViewer、恢复原生 `RootGridView` 拖动/`ItemsSource`/`RenderTransform`/pager/滚动模式等）；原生依然可用。**这是唯一的“不杀进程的原地还原”通道**，入口是 `g_dataDir\config.json` 的 `enabled=false` + reload 信号。
- `SetSite(nullptr)`（`:3428-3453`）只停止 watcher、关 v4、`UnadviseVisualTreeChange`；不重新执行 `RestoreAllOnUI`。DLL 没有卸载入口，所以彻底移除 Hook 只能靠重启目标进程。
- `docs/adr/0003-l1grid-flat-row-host.md:26,45`：卸载/退出接管/逐项还原是契约，**S2 Gate 尚未完整实测通过**，不能当作已验证承诺。
- 构建：`src/renderer-v2/Hook/build_hook.bat` 用 MSVC（x64/arm64，`/std:c++20 /utf-8 /EHsc /O2 /LD /MD`）把 `config.cpp hook_tap.cpp` 与 `deck_*` 编为 `dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll`，链接 `/DEF:WinControlBar.Hook.def`。本任务未修改它，也不需要改导出。

### 2.5 Hook 的发现路径（集成注意）

- Hook 的 `hook.log`/`config.json` 目录来自注入时传入的初始化数据（`%LOCALAPPDATA%\WinControlBar`）。
- 但 v4/v2 渲染器读发现文件用的是 `V2ResolveBridgePath()`（`hook_tap.cpp:173-190`）：`%LOCALAPPDATA%\WinControlBarDeck\v2\bridge.json`（仅 `WCB_V2_BRIDGE_FILE` 环境变量可覆盖），`EnsureV4StartedOnUI`（`:2317-2331`）把它交给 `V4HookRenderer`；`deck_v4_poll.h:5-6`、`deck_v4_poll.cpp:557-572` 从同一目录读 `hub.json` 的 `port/readToken` 与 `bridge.json` 的 `bridgeToken`。
- 即：**默认 `--state-dir`（`%LOCALAPPDATA%\WinControlBarDeck\v2`）下 Hook 自动发现 Hub；非默认 `--state-dir` 时，现有 Hook 仍只找默认目录**（除非 ShellHost 进程环境里设置了 `WCB_V2_BRIDGE_FILE`）。本任务不改 Hook/App，列为集成风险（§4 R7）。

## 3. 交付设计

### 3.1 HookSupervisor（`src/hub-native/WinControlBar.Hub.Core/Runtime/HookSupervisor.cs`）

命名空间 `WinControlBar.Hub.Core.Runtime`；`HookSupervisor : WinControlBar.Hub.Core.Contracts.IHookSupervisor`。

公开类型：

| 类型 | 作用 |
|---|---|
| `HookSupervisorErrorCodes` | 固定错误 code 常量：`hook_dll_missing`、`target_not_found`、`injection_failed`、`injection_exception`、`explorer_restart_guard`、`supervisor_error`；`restore_failed` 仅用于脱敏日志 |
| `HookTargetProcess(int Pid, long StartTimeUtcTicks = 0)` | 目标身份（PID + 启动时间，防 PID 复用误判/误杀） |
| `HookInjectionResult(bool Success, int HResult, string? ErrorCode)` | 注入结果；`HResult` 仅用于脱敏日志 `hr=0x…` |
| `IHookInjector` | `HookInjectionResult Inject(int targetPid, string hookDllPath, string dataDir)` |
| `IHookProcessProbe` | `FindTarget()` / `IsAlive(target)` / `GetExplorerPid()` / `Terminate(target)`；测试用 fake |
| `IHookReloadSignal` | `Signal()`；生产实现 `NamedEventHookReloadSignal`（与 App 同名同参数 `OpenEventW/SetEvent/CloseHandle`） |
| `HookDllLocator` | 默认候选顺序：`<hub-dir>\WinControlBar.Hook.dll` → `%ProgramFiles%\WinControlBar\WinControlBar.Hook.dll`（去重；无需请求/HTTP/App 状态）。显式 `--hook-dll` 时**只用该路径，绝不回退** |
| `HookSupervisorOptions` | `Enabled=true`、`HookDllPath`、`DataDir`、`TargetProcessName="ShellHost"`、`PollInterval=1500ms`、`ExplorerRestartWindow=30s`、`ExplorerRestartLimit=2`、`RestoreWait=300ms`、`RestoreOnStop=true`；`FromHubOptions(HubOptions, hubBaseDir?, programFilesDir?, localAppDataDir?)` 映射 `Enabled=!NoHook`、`HookDllPath=Resolve(options.HookDll,…)`、`DataDir=<LocalAppData>\WinControlBar` |
| `ExplorerRestartGuard` | 纯逻辑；移植 App 的 30 秒 2 次 explorer PID 变化规则（首次观察仅建基线，PID=0 忽略，超出窗口的旧记录被淘汰） |
| `XamlDiagnosticsHookInjector` | 生产注入器；`EndpointName="VisualDiagConnection1"`、`HookClsid= C4B1A920-6E54-4B3D-9A1F-802411260001`，参数/返回类型与 App 完全一致；`[DefaultDllImportSearchPaths(DllImportSearchPath.System32)]` 防同目录 DLL 劫持；`hr==0` 为成功，其余固定 `injection_failed`（日志带 HRESULT），DllNotFound/EntryPoint/BadImageFormat 等固定 `injection_exception` |
| `WindowsHookProcessProbe` | BCL `System.Diagnostics.Process` 实现：`GetProcessesByName(target)` 取首个 `!HasExited` 并记录 `StartTime`；`IsAlive`/`Terminate` 重新校验 PID+启动时间+进程名；`Terminate` 仅 `Kill(entireProcessTree:false)`，只针对已注入的那个身份 |
| `HookSupervisor` | 公开构造与语义见下 |

公开构造（与发给 host-dev 的签名文本一致）：

```csharp
public HookSupervisor(HookSupervisorOptions options,
                      Func<bool>? bridgeConnected = null,
                      Action<string>? log = null);                     // 生产：真实探针+注入器+ReloadEvent

public HookSupervisor(HookSupervisorOptions options,
                      IHookProcessProbe probe, IHookInjector injector,
                      IHookReloadSignal? reloadSignal = null,
                      Func<bool>? bridgeConnected = null,
                      Action<string>? log = null,
                      Func<DateTimeOffset>? utcNow = null);             // 测试/DI；reloadSignal=null 为无副作用 no-op

public HookSupervisorStatus Status { get; }
public bool IsRunning { get; }
public Task StartAsync(CancellationToken cancellationToken = default);
public Task StopAsync(CancellationToken cancellationToken = default);
public ValueTask DisposeAsync();
```

状态语义（`HookSupervisorStatus(Enabled, Injected, TargetPid, BridgeConnected, LastError)`）：

- `Enabled` = 配置启用（`!options.NoHook`）且未被 explorer 保护熔断；**不表示循环当前在跑**。
- 构造后未 Start：配置启用 → `(true,false,null,false,null)`；`--no-hook` → `(false,false,null,false,null)`。
- `--no-hook`：`StartAsync/StopAsync/DisposeAsync` 全部安全 no-op，不探测进程、不碰 DLL、不启动循环、不调 bridge 回调。
- 启用但 DLL 不存在/为空：`StartAsync` 快速正常返回，状态 `(true,false,null,false,"hook_dll_missing")`；循环每 1.5s 重检，DLL 后续出现会自动恢复注入（与 App 每 tick 重试一致）。
- 无目标 ShellHost：`StartAsync` 快速正常返回，状态 `(true,false,null,false,"target_not_found")`；自动重试直到窗口出现。
- 注入成功：`(true,true,pid, bridge, null)`，并按 App 次序调用 ReloadEvent 信号；日志 `hook.injected pid=N`。
- 目标退出/重启：`IsAlive` 失败 → 清注入态、日志 `hook.target.exited pid=N`，同一 tick 重新查找并注入新 ShellHost；相同 PID 不同启动时间也当作退出重注。
- 注入失败/异常：固定 code，`Injected=false`、`TargetPid=null`；任意 fake/自定义注入器返回的非白名单文本一律归一为 `injection_failed`，不会进入状态或日志；每 tick 重试；日志只在 code/HRESULT 变化时写一次（避免刷屏）。
- 探针异常：`FindTarget` 异常 → `supervisor_error` 并继续重试；`GetExplorerPid` 异常跳过本次保护检查不阻塞注入；`IsAlive` 异常按目标丢失处理（下一 tick 尝试重注，与 App 的 catch→TryAttach 行为一致）。
- `BridgeConnected`：仅 `Enabled && Injected` 时调用 `bridgeConnected()` 回调；回调异常吞掉 → `false`；为 `null` → `false`；在 `_gate` 锁外调用，不会与宿主状态锁形成环。
- explorer 保护触发（30s 内 PID 变化 ≥2 次）：锁存 `(false,false,null,false,"explorer_restart_guard")`，不再注入；若当时有已注入目标，先 best-effort 终止该目标（见 §4 R5）；Host 重启后锁存才解除。
- `StartAsync(ct)`：幂等；入口若 `ct` 已取消抛 `OperationCanceledException` 且不改状态；首次探测+注入在循环任务内同步完成后才返回（返回即可读 `Status`）；调用期间的取消 token 只约束本次启动等待，取消时自动 `StopAsync` 清理后重抛；循环自身持有到 `StopAsync`/`DisposeAsync`。
- `StopAsync(ct)`：幂等；取消并等待循环退出（含正在进行的首次注入）；取走已注入目标后按 `RestoreOnStop`（默认 true）检查身份仍存活则 `Terminate`，按 `RestoreWait`（默认 300ms，可用 ct 提前结束）等待，然后清空 `Injected/TargetPid/BridgeConnected/LastError`。目标已死 → 跳过终止（日志 `hook.restore.skipped`）；终止失败 → 仍清空状态并记日志 `hook.restore.failed code=restore_failed`；清零后允许再次 `StartAsync`。`DisposeAsync` 幂等，之后 `StartAsync` 抛 `ObjectDisposedException`。
- 循环异常边界：所有外部调用（probe/injector/reload/log/bridge）逐项 try/catch；循环级异常记 `supervisor_error`，不逃逸成未观察任务异常、不崩溃 Hub、不空转（每次 tick 间隔由 `PeriodicTimer` 限定）。
- 日志：`log` 回调只收到这些固定格式串：`hook.error code=<code> [hr=0x…]`、`hook.injected pid=N`、`hook.target.exited pid=N`、`hook.guard.tripped code=explorer_restart_guard`、`hook.restore.terminated pid=N` / `.skipped` / `.failed code=restore_failed pid=N`、`hook.reload_signal.failed`、`hook.supervisor.error code=supervisor_error`。不含 DLL/数据目录绝对路径、异常消息、token、D-Bus/请求内容。
- 并发：`_gate` 保护状态；`StopAsync` 先取消再等待循环任务后才取走注入态并恢复。故意构造“`StopAsync` 与首次注入成功竞态”与“`StartAsync` token 取消竞态”：若注入调用已返回成功但 token 已取消/已停止，不提交注入态并立即终止该次目标，不发送 Reload 信号（测试覆盖，各只终止一次、无二次误杀）。

### 3.2 AutostartService（`src/hub-native/WinControlBar.Hub.Core/Runtime/AutostartService.cs`）

| 类型 | 说明 |
|---|---|
| `AutostartErrorCodes` | `autostart_invalid_executable`、`autostart_invalid_state_dir`、`autostart_registry_error`、`autostart_value_wrong_type` |
| `AutostartRegistryValue(bool Exists, bool IsRegSz, string? Value)` | Run 值的原始视图 |
| `AutostartState(bool Installed, bool UpToDate, bool Changed, string? Command, string? ExpectedCommand, string? LastError)` | `Command`=注册表现存字符串；`ExpectedCommand`=按当前 exe/state-dir 规范生成；`UpToDate`=存在且 REG_SZ 且逐字等于期望；`Changed`=本次操作是否写/删了值（Query 恒 false） |
| `IAutostartRegistry` | `GetValue/SetString/DeleteValue`，测试注入内存 fake |
| `AutostartCommand` | 常量 `RunKeyPath`、`ValueName="WinControlBar.Hub"`、`BackgroundArgument="--background"`、`StateDirArgument="--state-dir"`；纯函数 `TryBuild(executablePath, stateDir, defaultStateDir, out command, out errorCode)`、`QuoteArgument`、`DefaultStateDir()` |
| `AutostartService` | `AutostartService(IAutostartRegistry registry, string? executablePath, string? stateDir = null, string? defaultStateDir = null)`；`static CreateCurrentUser(string? stateDir = null)`；`AutostartState Query()`、`Enable()`、`Disable()` |
| `CurrentUserRunRegistry : IAutostartRegistry` | 真实 HKCU 实现：`advapi32.dll` 的 `RegOpenKeyExW/RegCreateKeyExW/RegQueryValueExW/RegSetValueExW/RegDeleteValueW/RegCloseKey`，`HKEY_CURRENT_USER = (IntPtr)(LONG)0x80000001`（与 winreg.h 同样符号扩展），仅打开 `Software\Microsoft\Windows\CurrentVersion\Run`，读写/删除仅限传入的 valueName；只读 `KEY_QUERY_VALUE`、写/删 `KEY_QUERY_VALUE|KEY_SET_VALUE`；读取大小上限 64 KiB；缺失键/值返回 false 而非异常；其他 Win32 错误抛 `Win32Exception` 由服务折成固定 code |

命令规范（`TryBuild`）：

- 期望命令：`"<exe>" --background`；仅当 `stateDir` 非空且规范化后不等于默认 state-dir（`Path.TrimEndingDirectorySeparator` + `OrdinalIgnoreCase`）时追加 ` --state-dir "<dir>"`。
- exe：必须 `Path.IsPathFullyQualified`、不含 `"`/C0 控制字符/DEL、不以目录分隔符结尾、以 `.exe` 结尾（不区分大小写）；规范化用 `Path.GetFullPath`。相对路径/非 exe/带引号或换行一律 `autostart_invalid_executable`，不产生命令。
- stateDir：非空时必须绝对路径且无 `"`/控制字符/换行；规范化去掉尾部分隔符（根目录如 `D:\` 保留）；引号采用 `CommandLineToArgvW` 规则：整体加双引号，末尾连续反斜杠加倍（如 `"D:\\"`），因此路径含空格、`&`、结尾反斜杠/根目录都能被标准参数解析还原为单个参数；任何位置出现 `"`、换行、制表符直接拒绝为 `autostart_invalid_state_dir`。不拼接、不保存任何可选参数（`--hook-dll`、`--port` 等无法经自启持久化，符合“不注入可选路径/参数”）。
- 只写 `REG_SZ`（写 `Encoding.Unicode` 含结尾 NUL）；不写 `REG_EXPAND_SZ`，不展开环境变量。
- `Enable()`：若现存值已是 REG_SZ 且与期望逐字相等 → 不写、`Changed=false`（幂等）；否则写一次并返回 `Installed=true, UpToDate=true, Changed=true`。若现存值类型不符（即使文本一样）→ Query 返回 `Installed=true, UpToDate=false, LastError=autostart_value_wrong_type`，Enable 会覆盖为 REG_SZ。
- `Disable()`：删除 `WinControlBar.Hub`（存在则 `Changed=true`，不存在则 `Changed=false`，均成功且 `Installed=false`）；即使 exe/state-dir 参数无效也能执行删除；不触碰其他值。
- 重定位：`Query()` 比较注册表现存值与按当前 exe/state-dir 计算的期望值；移动/升级后 `Installed=true, UpToDate=false, Command=旧, ExpectedCommand=新`，再次 `Enable()` 重写为新路径（测试覆盖）。
- 失败：注册表读写删异常折成 `autostart_registry_error` 并尽量回读实际状态，不抛异常、不产生部分字符串。
- **不自动调用**：`AutostartService` 构造、`Query()` 只可能调用 `GetValue`；`CreateCurrentUser` 是唯一绑定真实 `CurrentUserRunRegistry` 与 `Environment.ProcessPath` 的工厂，模块内没有任何静态构造/启动自动写；测试只用 fake，不调用 `CreateCurrentUser`、不实例化 `CurrentUserRunRegistry`。

## 4. C# 移植差异与风险

| # | 项 | 原 App / 现有 Hook | C# Hub 实现 | 风险/处置 |
|---|---|---|---|---|
| R1 | 注入调用所在进程 | WinUI 3 `WinControlBar.exe`（Microsoft.UI.Xaml）P/Invoke `Windows.UI.Xaml.dll` | 纯 .NET 10 console Hub 进程做相同 P/Invoke；加 `System32` 搜索路径 | 纯 console 首次加载 `Windows.UI.Xaml.dll` 并调用 `InitializeXamlDiagnosticsEx` 的可行性/副作用需 VM 实测（§6 V1/V13）；不保证与 WinUI 3 进程完全等价 |
| R2 | `hr==0` 语义 | 仅表示注入 API 返回成功，不代表 UI 已挂载 | 相同：`Status.Injected` 对应 `hr==0`；未额外验证 Hook 是否真的 `SetSite` 成功 | 宿主/面板不要把 `Injected=true` 当成“已接管”；端到端以 `BridgeConnected`（bridge 回调）与 Hook 日志为准 |
| R3 | 身份校验 | App 仅按 PID 判断存活，重注前不核对名称/启动时间 | `FindTarget` 取首个存活 `ShellHost` 并记录 `StartTime`；`IsAlive`/`Terminate` 校验 PID+启动时间+名称；GetProcessById 进程对象 Dispose 避免句柄泄漏 | `StartTime` 读取失败时退化为 PID+名称；同用户下正常可读 |
| R4 | 停止/Dispose 的“还原” | App 显式退出接管 = 写 `%LOCALAPPDATA%\WinControlBar\config.json` 的 `enabled=false` + 置 `ReloadEvent`（Hook `RestoreAllOnUI` 原地还原）再杀已附着 ShellHost；普通 App 退出只 Dispose 不还原 | Hub **不写** App 拥有的 `config.json`；`StopAsync`/`DisposeAsync` 默认（`RestoreOnStop=true`）只做终止“自身注入的那个 ShellHost 身份”这一步，进程销毁即移除 Hook，下次 Win+A 启动的是原生 ShellHost | 原地 `RestoreAllOnUI` 路径 Hub 不会触发（需要 Hook 提供独立 disable 通道或批准写共享 config，属后续 ADR/集成决定）；依赖系统重新拉起 ShellHost；ADR 0003 S2“退出接管逐项还原”仍需 VM 验证。若宿主希望非破坏性停止，可设 `RestoreOnStop=false`（此时 Hook 仍留在 ShellHost，Hub 离线期间控件离线/失效，直到 ShellHost 重启） |
| R5 | explorer 重启保护触发后的动作 | App：写 config `Enabled=false` + `SignalHookReload`（Hook 原地 `RestoreAllOnUI`）+ 通知；不杀 ShellHost | Hub：锁存禁用状态并返回 `explorer_restart_guard`；若当时有已注入目标则 best-effort 终止之（因无法写 config 触发原地还原）；不弹通知 | 与 App 行为不同（多了终止已注入 ShellHost，少 toast 通知）。宿主可通过 `Status.LastError`/轮询向 UI 展示；VM 验证 §6 V5 |
| R6 | 并发/竞态 | App 用 `_suppressCrashCheck`/`_detached` 标志，`TryAttach` 在 UI/后台任务交错 | 单循环任务执行 `Step`；`StopAsync` 取消并 join 后再读取注入态；注入完成但 token 已取消时不提交并立即还原；`Status` 回调在锁外执行 | 由 fake 竞态测试覆盖；真实注入调用耗时/不可取消性决定 Stop 最坏等待（P/Invoke 同步返回） |
| R7 | 发现文件路径与自定义 `--state-dir` | Hook v4/v2 渲染器从 `%LOCALAPPDATA%\WinControlBarDeck\v2\hub.json` 与 `…\bridge.json` 读取（`V2ResolveBridgePath`，仅 `WCB_V2_BRIDGE_FILE` 可覆盖） | Hub 规范默认 state-dir 正是该目录；`--state-dir` 可改 Hub 状态目录 | **默认目录直接可用**；非默认 `--state-dir` 时现有 Hook 找不到 Hub（除非 ShellHost 环境带 `WCB_V2_BRIDGE_FILE`，而 ShellHost 由 explorer/Win+A 启动，Hub 不启动它）。需产品/集成决定（VM V8），本任务不改 Hook/App |
| R8 | Hook 自身配置仍会“软禁用” | Hook 读 `g_dataDir\config.json` 的 `enabled`（缺省 true）；`enabled=false` 时不接管 UI | Hub 原样传 DataDir=`%LOCALAPPDATA%\WinControlBar`，不读写该 config；注入成功后 Reload 信号让 Hook 重读 | 若旧 App 曾“退出接管”留下 `enabled=false`，Hub 即使 `Injected=true` 也不会看到接管 UI；排查时需看 Hook config/hook.log。属共享 hook 配置域，后续决定归属 |
| R9 | App 与 Hub 同时看护 | 现有 App 仍会在启动时 `Injector.StartWatching()` | Hub 不依赖 App，也不与 App 协调 | 过渡期两者同时运行会重复注入（Hook 用 `s_activeHookEpoch` 使旧实例自停，但 status/终止目标可能互相干扰）。阶段 3/4 集成需停用 App 注入或迁移 Hook 配置（不在本任务写范围） |
| R10 | 目标进程启动 | 不启动 ShellHost（Win+A 由用户/系统触发） | 相同：只 `GetProcessesByName("ShellHost")` 附着首个存活；无目标即 `target_not_found` 并重试 | 符合 spec §9.1；不引入服务/提权/创建进程逻辑 |
| R11 | 每用户自启真实注册表 | App 的 `StartupService` 写 HKCU `WinControlBar` 值（`src/app-v3/Services/StartupService.cs:7-8,23-43`） | Hub 用独立值 `WinControlBar.Hub`；`CurrentUserRunRegistry` 用 advapi32 P/Invoke（Core 为 `net10.0` 无 `Microsoft.Win32.Registry` 引用包）；不触碰 App 值 | P/Invoke 未在本机真实执行（禁止副作用），需 VM V10 验证；以 apphost `WinControlBar.Hub.exe` 安装自启，若经 `dotnet WinControlBar.Hub.dll` 运行则 `Environment.ProcessPath` 是 dotnet.exe，调用方应显式传已安装 exe 路径构造 `AutostartService(new CurrentUserRunRegistry(), exe, stateDir)` |
| R12 | App 正常退出行为差异 | App 普通退出只 Dispose，不还原 | Hub 的 `StopAsync/DisposeAsync` 默认终止已注入 ShellHost | 宿主关闭 Hub 时用户下次 Win+A 将得到原生面板（Hub 若仍在自启则会重新注入）；如不希望，设 `RestoreOnStop=false` 并明确由谁负责后续还原 |

## 5. 测试与构建证据

### 5.1 新测试工程 `tests/hub-hook-tests`（net10.0 console，无外部包，引用 Core）

- 文件：`hub-hook-tests.csproj`、`Program.cs`、`.gitignore`（忽略 bin/obj）。
- 覆盖（376 checks）：
  - **定位/选项**：候选顺序与去重、显式路径优先且不回退、仅 App 目录存在时回退、hub 目录优先、默认选项值（1500ms/30s/2/300ms/RestoreOnStop=true）、`FromHubOptions` 默认/`--no-hook`/显式 `--hook-dll`、默认 DataDir、端点/CLSID/ReloadEvent 常量、通过反射校验 `InitializeXamlDiagnosticsEx` 的 `DllImport("Windows.UI.Xaml.dll", Unicode)`、6 参数类型 `(string,uint,string,string,Guid,string)`、返回 `int`。
  - **构造校验**：null options/probe/injector、PollInterval≤0、ExplorerRestartWindow≤0、ExplorerRestartLimit<1、RestoreWait<0、探针进程名为空。
  - **`ExplorerRestartGuard` 纯逻辑**：基线/同 PID/首次变化/窗口内二次触发/过期滚动/limit=3/PID 0 忽略/非法构造。
  - **`--no-hook` disabled**：状态 `(false,false,null,false,null)`、不探测/不注入/不调 bridge 回调、Start/Stop/Dispose 安全 no-op。
  - **缺 DLL**：StartAsync 快速返回、固定 `hook_dll_missing`、不调用 injector/不查找目标、循环持续 tick、创建假 DLL 后自动恢复注入、日志单次且不含路径。
  - **无目标→出现**：StartAsync 快速返回 `target_not_found`、持续重试；目标出现后注入一次并校验 `(pid,dll,dataDir)`、Reload 一次、存活期间不重复注入；bridge 回调按状态读取求值、未注入时不调用；目标消失→`target_not_found`+Bridge=false；新目标出现→重注并再次 Reload；Stop 终止精确身份。
  - **重启与 PID 复用**：ShellHost 新 PID → 自动重注 + Reload；同 PID 不同 StartTime → 判定退出并重注；Dispose 只终止当前身份。
  - **失败重试/归一化/异常**：成功前 2 次失败（含任意错误文本）→ 每次重试并最终成功、Reload 只在成功时 1 次、日志含 HRESULT 与固定 code、不含注入器文本/路径；始终失败的非白名单文本归一为 `injection_failed`；注入器抛异常归一为 `injection_exception` 且循环恢复。
  - **探针异常**：`FindTarget` 抛异常→`supervisor_error`→恢复后注入；`GetExplorerPid` 抛异常跳过保护不阻塞注入；异常文本不进日志。
  - **bridge 回调异常**：抛异常→`BridgeConnected=false` 且 `LastError=null`；恢复后 true；目标失去后不调用回调且 false。
  - **explorer 保护集成（fake 时钟）**：基线注入后第一次变化不触发；窗口内第二次变化→熔断 `(false,false,null,false,"explorer_restart_guard")`、终止当时已注入目标一次、日志 `hook.guard.tripped`、后续目标/explorer 变化不再注入；Stop 后不二次杀；再次 StartAsync 返回且不注入（锁存保持）。窗口过期版本：第 2 次在 30s 外不触发，第 3 次在窗口内触发。
  - **Start/Stop 生命周期**：已取消 token 的 StartAsync 抛 OCE 且零探测零注入状态不变；并发/重复 StartAsync 只注入一次；Stop 后循环不再探测/重注（无 zombie）、二次 Stop 不重复终止；再次 StartAsync 可重注；Dispose 终止并幂等、之后 StartAsync 抛 ODE、StopAsync 无害。
  - **Stop 边界**：目标已死→不杀（`hook.restore.skipped`）；终止失败→仍清状态、日志 `restore_failed`；`RestoreOnStop=false` 完全跳过终止。
  - **竞态**：① `StopAsync` 与进行中的首次注入（注入器阻塞后返回成功）→ 不提交注入态、立即终止该目标一次、不发送 Reload、无后续重试；② `StartAsync` token 取消 → 抛 OCE、自动 Stop、终止一次、状态干净。
  - **Autostart 命令**：默认 state-dir 大小写/尾斜杠等价时省略；null 省略；自定义含空格路径规范化 + 引号；根目录 `D:\` 双反斜杠转义并用 `CommandLineToArgvW` 还原为 `D:\`；`&` 路径作为单参数还原；默认 state-dir 来自 `HubCommandLine.DefaultStateDir()`；非法 exe（null/空/空白/相对/相对目录/尾部反斜杠/非 exe/引号/换行/制表符）与非法 stateDir（空白/相对/引号+`--port` 注入/换行/制表符/引号）全部拒绝并返回固定 code、无命令；常量值精确。
  - **AutostartService（假注册表）**：构造/Query 零写零删；首次 Enable 写 REG_SZ 到 `WinControlBar.Hub`、`WinControlBar` 与其它 Run 值原样保留；二次 Enable 幂等不重写；Query 状态；exe 移动后 Query 报 stale 且 Enable 重写；自定义 state-dir 命令带引号；错误类型（文本相同）Query 报 `autostart_value_wrong_type`、Enable 覆盖为 REG_SZ；Disable 只删 Hub 值且幂等、零写；非法 exe/state-dir 不写且能保留现有值/执行删除；注册表 get/set/delete 异常折成固定 `autostart_registry_error` 不抛；生成的命令参数交给 `HubCommandLine.Parse` 能解析为 `Run` 且 `Background=true`、`StateDir` 正确。
- 运行日志（6 次独立运行，全部退出 0；`artifacts/build/hub-hook-tests.log` 记录 6 段）：`PASS: 376 checks, 0 failure(s)`。

### 5.2 构建/回归命令与结果

环境：仓库内 `.runtime\dotnet\dotnet.exe`（10.0.100），设置 `DOTNET_ROOT=.runtime\dotnet`、`DOTNET_CLI_HOME=.runtime`、`NUGET_PACKAGES=.runtime\nuget`、`DOTNET_CLI_TELEMETRY_OPTOUT=1`。

```powershell
dotnet build tests\hub-hook-tests\hub-hook-tests.csproj -c Release --nologo -v minimal
dotnet tests\hub-hook-tests\bin\Release\net10.0\hub-hook-tests.dll
dotnet build tests\hub-native-tests\hub-native-tests.csproj -c Release --nologo -v minimal
dotnet tests\hub-native-tests\bin\Release\net10.0\hub-native-tests.dll
```

- `hub-hook-tests` 构建：`已成功生成。 0 个警告 0 个错误`（完整见 `artifacts/build/hub-hook-build.log`；此次构建包含同仓库其他并行 agent 当时已落盘的 Core 文件，抓取时点全部可编译）。
- `hub-hook-tests`：6 次运行均 `PASS: 376 checks, 0 failure(s)`，退出 0（见 `artifacts/build/hub-hook-tests.log`）。
- `hub-native-tests`：`PASS: 221 checks, 0 failure(s)`，退出 0（原有基础契约无回归）。
- **未做**：未在开发机调用真实 `HookSupervisor` 生产构造函数去探测/注入本机 ShellHost（测试只走 fake 探针/注入器/桥/信号/时钟）；未调用 `AutostartService.CreateCurrentUser` 或 `CurrentUserRunRegistry` 任何方法（HKCU 未被本任务触碰）。

## 6. 需要 VM 实测的事项（本机未执行，不得当作已验证）

| 编号 | 场景 | 通过判据 |
|---|---|---|
| V1 | **真实注入（核心）**：一次性 VM，默认 state-dir，ShellHost 已由 Win+A 启动，`WinControlBar.Hub.exe` 与 `WinControlBar.Hook.dll` 同目录（或 `%ProgramFiles%\WinControlBar\` 或 `--hook-dll`） | Hub 日志/状态 `Injected=true,targetPid=ShellHost PID,LastError=null`；Hook `%LOCALAPPDATA%\WinControlBar\hook.log` 出现 `attached! PID=…`；bridge `hookConnected=true` 且控件渲染；确认不弹 UAC、不要求管理员、同用户会话 |
| V2 | 目标出现/退出/重启 | 无 ShellHost 启动 Hub → `target_not_found` 且 Hub 正常服务；之后 Win+A → 自动注入；关闭 ShellHost → 状态变为未注入/target_not_found；再 Win+A → 新 PID 自动重注且无重复控件/旧 epoch 自停 |
| V3 | 注入失败/异常 | 临时改名/替换/加锁 DLL → `hook_dll_missing` 或 `injection_failed`/`injection_exception`，Hub 不崩溃继续监听/可查 status；恢复后自动重试成功 |
| V4 | StopAsync/Dispose 恢复 | 已注入后停 Hub → 仅目标 ShellHost 被终止（别的 ShellHost/进程不受影响）、无残留 Hook 实例；再 Win+A 打开的是原生控制中心（无插件控件）；终端退出码/关闭时间有界；按需验证 `RestoreOnStop=false` 的替代行为 |
| V5 | explorer 重启保护 | 30s 内让 explorer PID 变化两次（或模拟/实测崩溃重启）→ 状态 `enabled=false,lastError=explorer_restart_guard`、停止重注、当时已注入目标的行为符合 R5 设计；Hub 重启前不恢复注入 |
| V6 | 多 ShellHost/首次存活 | 存在多个 ShellHost 时选首个存活（与 App `FirstOrDefault(!HasExited)` 一致）；首进程退出后按下一存活重注 |
| V7 | Hook `config.json enabled=false` | 旧配置软禁用下 Hub `Injected=true` 但无接管 UI；确认交互与文档 R8 一致；决定后续归属 |
| V8 | 自定义 `--state-dir` 与 Hook 发现 | 观察 Hook v4 poller 是否因仍读 `%LOCALAPPDATA%\WinControlBarDeck\v2` 而连不上（R7）；确认是否需要 `WCB_V2_BRIDGE_FILE`/Hook 改动 |
| V9 | `--no-hook`、缺 DLL | `--no-hook`：Hub 正常起、status `hook.enabled=false` 且其余字段 null/false、无注入；DLL 缺失：Hub 正常起、`enabled=true,lastError=hook_dll_missing`、不崩溃 |
| V10 | **真实每用户自启（一次性 VM 快照）** | `autostart install` 仅在 HKCU Run 写入 `WinControlBar.Hub`（REG_SZ，形如 `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`；自定义 state-dir 追加 `--state-dir "…"`）；原有 `WinControlBar`/其他值逐字节不变；注销/登录以当前用户启动 Hub 且无控制台窗口；移动 exe 后 `status` 报 `UpToDate=false` 再 `install` 更新；`remove` 只删该值、重复 `remove`/`install` 幂等；无 HKLM/服务/计划任务；重启 Hub 不自动写；含空格/`&`/根路径的引号可执行校验 |
| V11 | 过渡期与 App 共存 | App 与 Hub 同时运行/同时自启时只保留一个有效 Hook epoch、App 退出/重开不干扰；决定停用 App `HookInjectorService`/迁移 App 自启值的方案（本任务未改 App） |
| V12 | 进程资源/性能 | 纯 console 加载 `Windows.UI.Xaml.dll` 后 Hub 内存、首次注入耗时、1.5s tick 的 CPU 占用、长时间无目标空闲稳定性（无句柄/线程增长）；apphost exe 与 `dotnet` 启动差异 |
| V13 | 发布布局 | 打包后 Hub exe 同目录无 Hook DLL、回退 `%ProgramFiles%\WinControlBar\WinControlBar.Hook.dll` 生效；显式 `--hook-dll` 固定不存在的路径时不回退且报 `hook_dll_missing` |

## 7. Program / App / 安装器接入

### 7.1 Program（Host）接入 HookSupervisor

host-dev 已对齐签名；Program 仅在启用且类型就绪时构造并启动，`--no-hook` 或为空时状态回退为 disabled：

```csharp
using WinControlBar.Hub.Core.Contracts;
using WinControlBar.Hub.Core.Runtime;

HookSupervisor? hook = null;
if (!options.NoHook)
{
    HookSupervisorOptions hookOptions = HookSupervisorOptions.FromHubOptions(options);
    hook = new HookSupervisor(
        hookOptions,
        bridgeConnected: () => bridgeServer?.HookConnected ?? false, // 若 bridge 尚未构造，可先传 null/占位委托
        log: line => hostLogger?.Write(line));                       // 已脱敏固定事件串
    try
    {
        await hook.StartAsync(shutdownToken); // 快速返回；失败只体现在 hook.Status.LastError
    }
    catch (OperationCanceledException)
    {
        // 启动被取消：StartAsync 已自行 Stop 清理
    }
}

// GET /control/v1/status 的 hook 字段：
HookSupervisorStatus hookStatus = hook?.Status ?? new HookSupervisorStatus(false, false, null, false, null);

// 优雅停止（在清理 hub.json/bridge.json、释放 hub.lock 之前）：
if (hook is not null)
{
    await hook.StopAsync();
    await hook.DisposeAsync();
}
```

- 不要为 `--no-hook` 调 `StartAsync`（即使调用也安全 no-op）。
- `hook.Status.LastError` 只会是固定 code 集合，可直接映射到 status JSON 的 `hook.lastError`；不要把它与 `bridge.hookConnected` 混用：`hook.bridgeConnected` 是回调值且仅在 enabled+injected 时为 true，`bridge.hookConnected` 仍由 bridge 自身提供。
- `hook.Status` 线程安全；可在 HTTP 处理线程随时读取。`bridgeConnected` 回调会在每次 Status 读取时被调用（仅已注入时），回调内不要阻塞/抛异常（异常会被吞为 false）。
- Hub 退出时如果之前注入过 ShellHost，`StopAsync` 默认会终止该 ShellHost（见 §4 R4）；如宿主产品策略不接受，可在 `HookSupervisorOptions` 上设 `RestoreOnStop=false`。

### 7.2 AutostartService：由 App / 首次运行 / 安装器显式调用（Hub 启动绝不自动写）

建议由 Host 提供显式生命周期子命令（`Program.cs` 属 host 写范围，本任务未改；注意 `HubCommandLine.Parse` 当前会把首个非 `--` 参数报 `unexpected argument`，所以需在调用它**之前**分流 `autostart`）：

```csharp
// Program.Main 最前面（示例，需 host 实现）：
if (args.Length > 0 && args[0] == "autostart")
{
    // autostart status | install | remove [--state-dir DIR]
    // 仅此显式分支才调用 AutostartService；普通运行路径不构造真实注册表工厂
    var svc = AutostartService.CreateCurrentUser(stateDirOverride); // 或 new AutostartService(new CurrentUserRunRegistry(), installedExe, stateDir)
    AutostartState st = args.Length > 1 && args[1] == "remove" ? svc.Disable()
                        : args.Length > 1 && args[1] == "install" ? svc.Enable()
                        : svc.Query();
    // 输出 st（Installed/UpToDate/Changed/Command/ExpectedCommand/LastError），按 LastError 决定退出码
    return st.LastError is null ? 0 : 1;
}
HubCommandLineResult parsed = HubCommandLine.Parse(args);
// … 普通运行路径：不因启动、--background 或首次运行自动写注册表。
```

- **建议调用时机**：安装器完成部署/版本更新后、或 App 设置页用户显式打开“随 Windows 登录启动 Hub”时，调用 `WinControlBar.Hub.exe autostart install`（或由 App 侧执行同等逻辑）；用户关闭开关/卸载时调用 `autostart remove`。App 首次运行**不要**自动写入，除非用户在 UI 明确同意；`Query()` 可用于初始化开关显示（无写副作用）。
- **重定位**：Hub 安装路径变化或升级后再次执行 `install`/`Enable()`；它按当前 exe 与 state-dir 生成期望值，已在注册表中的旧路径会被识别（`UpToDate=false`）并被替换；`status`/`Query()` 返回 `Command`（旧的）与 `ExpectedCommand`（新的）。
- **自定义状态目录**：Hub 以 `--state-dir DIR` 运行时，`install` 应把同一个规范化 DIR 传给 `AutostartService`（`CreateCurrentUser(stateDir)`），命令追加 `--state-dir "<DIR>"`；若目录等于默认 `%LOCALAPPDATA%\WinControlBarDeck\v2` 则自动省略。注意 R7：现有 Hook 只发现默认 state-dir，非默认目录的端到端可用性尚未解决。
- **`--no-autostart` / 自动写**：本模块没有任何自动写入路径；未来若 CLI 增加 `--no-autostart`，host 只需跳过其自身的任何自动安装调用（本模块行为不变）。Hub 启动、`--background`、`StartAsync` 都不会触碰真实注册表。`AutostartService.CreateCurrentUser` 是唯一绑定真实 HKCU 的工厂；测试/非安装路径不得调用它。
- **权限模型**：只访问 HKCU，当前用户令牌即可；不请求管理员、不写 HKLM、不注册服务/计划任务；不触碰 App 的 `WinControlBar` 值。
- **实现注意**：`CreateCurrentUser` 取 `Environment.ProcessPath`（apphost exe）。若宿主经 `dotnet WinControlBar.Hub.dll` 方式运行，`ProcessPath` 是 `dotnet.exe`；安装器/App 应使用
  `new AutostartService(new CurrentUserRunRegistry(), @"C:\Program Files\WinControlBar\WinControlBar.Hub.exe", stateDir)` 显式传入已安装 Hub exe（`CurrentUserRunRegistry` 为公开类型），或直接调用已安装 exe 的 `autostart install`。

## 8. 交接边界

- 本轮未改 `Program.cs`/`Host/*`/`v4`/`legacy`/Foundation 共享文件；其他并行 agent 正在同一 `WinControlBar.Hub.Core` 工程内新增文件，集成后建议在 settled tree 重跑 `hub-hook-tests`、`hub-native-tests` 与完整 sln 构建。
- 真实 `Windows.UI.Xaml.dll!InitializeXamlDiagnosticsEx`、`%ProgramFiles%` 回退、`Local\WinControlBar_ReloadEvent` 置位、`CurrentUserRunRegistry` 的真实 HKCU 读写、Hook v4 poller 在自定义 state-dir 下的发现，均未在本机执行，交由 VM 验收（§6）。
