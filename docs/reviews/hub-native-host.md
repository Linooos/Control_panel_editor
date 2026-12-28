# Review：C# Native Hub HTTP Host、发现与控制 API

- 日期：2026-12-28
- 范围：阶段 3 的纯运行时 Hub 回环 HTTP Host、discovery/单实例/ACL、认证与路由、`/control/v1` 管理 API、日志、CLI/进程生命周期及独立集成测试。
- 关联：[Hub Runtime C# v1 Spec](../spec/hub-runtime-csharp-v1.md)、[基础 Review](hub-native-foundation.md)
- 未修改：App、Python Hub、SDK、Hook/native 渲染器、foundation 共享模型/契约，以及其他 agent 的 `Core.Runtime`/`Core.Legacy`/`Core.Bridge` 文件；未 git commit。

## 1. 结论

Host 与生命周期已实现并接入真实模块，可独立构建、运行、发现和退出：

- 构建：`0 个警告，0 个错误`（[hub-host-build.log](../../artifacts/build/hub-host-build.log)）。
- 集成测试：`PASS: 1041 checks, 0 failure(s)`（[hub-host-tests.log](../../artifacts/build/hub-host-tests.log)），包含真实进程 CLI smoke、真实 `wcb.v4` 与 `wcb.v2` Python SDK smoke。
- Ctrl+Break 优雅退出 smoke：退出码 0，删除自身 `hub.json`，日志记录 `hub_stopping`/`http_stopped`/`hub_stopped`（[hub-host-signal-smoke.log](../../artifacts/build/hub-host-signal-smoke.log)）。
- 未改动的 foundation 测试回归：`PASS: 221 checks, 0 failure(s)`。

`WinControlBar.Hub.exe` 不再返回“未实现”。未使用 `--no-hook` 时启动真实的 `HookSupervisor`；若目标或 DLL 不可用，状态如实报告未注入和固定错误码，不会伪造 Hook 已连接。

## 2. 落盘文件

### 2.1 Host（`WinControlBar.Hub.Core/Host/`）

| 文件 | 作用 |
|---|---|
| `RuntimeHttpHost.cs` | 基于 `TcpListener` 的回环 HTTP/1.1/1.0 服务；只绑定 `127.0.0.1`。实现连接上限 64、keep-alive、`Content-Length`、超时、256 KiB body 上限、拒绝 chunked/代理/`CONNECT`/绝对 URI/Upgrade、严格 `Host`/`Origin` 门、`HEAD` 无 body、固定错误信封、路由/角色矩阵与 runtime/legacy/control 分派。 |
| `DiscoveryPublisher.cs` | 单实例 `hub.lock`（持有 `FileShare.None` 句柄，不靠文件存在判断）、状态目录/文件当前用户 ACL（断继承、只保留当前用户 SID）、原子写 `bridge.json` → `hub.json`、按 `hubInstanceId` 仅清理自身 discovery、释放锁。 |
| `HubRuntimeIdentity.cs` | 每进程随机 `hubInstanceId`(128-bit) 与四个独立 256-bit 小写十六进制 token；常量时间比较由 Host 执行。`ToString` 不输出 token。 |
| `HubLogger.cs` | 线程安全 JSON 行日志、约 1 MiB 轮转 `.1`、stderr（`--background` 关闭）与可选文件；对全部 token 值（含大写变体）和 state-dir 做脱敏；访问日志只含无 query 的去敏路径。不接收请求/响应 body、Authorization 或 bridge header。 |
| `ControlApiService.cs` | `/control/v1/status` 闭集状态、部署列表/读取、PUT 部署/升级（201/200）、rollback/retire（200）、严格 body 校验、CAS 调用串行化、部署 record 闭集序列化、无 secrets。 |
| `HubApplication.cs` | 组合 store/manager/v4/legacy/真实 proto2 bridge/可选真实 HookSupervisor/HTTP host；启动顺序、discovery 发布、250 ms tick、有限并发清理、优雅停止与启动失败回滚。 |
| `HubWireJson.cs`、`HubQuery.cs`、`HubHostMetadata.cs` | 紧凑 JSON/错误/Allow/Retry-After 输出、canonical hash 兜底、严格 query 解码、legacy catalog/health 元数据读取、状态用非敏感 DTO。 |

### 2.2 可执行文件

- `src/hub-native/WinControlBar.Hub/Program.cs`
  - 保留 `--version` / `--help` 与所有既有 CLI 解析（通过 `HubCommandLine.Parse`）。
  - 运行前先验证 `--v4-catalog-file`（失败退出码 2，不创建/修改状态目录），再启动 `HubApplication`。
  - 单实例冲突：stderr `already_running`，退出码 2，不覆盖 discovery。
  - 就绪后 stdout 打印兼容行：`WCB-HUB2-READY <state-dir> port=<port> catalog=<available|unavailable>`；`--background` 不写 stdout。
  - 注册 `Console.CancelKeyPress`（Ctrl+C/Ctrl+Break）、`ProcessExit` 与 `SIGTERM/SIGINT/SIGQUIT` 的 `PosixSignalRegistration`；退出时先取消 tick、唤醒 legacy、停 HTTP/bridge/Hook，再清理自身 discovery、释放锁、写 `hub_stopped`。
  - `--background` 对仅由本进程拥有的控制台做 best-effort 隐藏，共享终端不隐藏。

### 2.3 集成测试

- `tests/hub-host-tests/hub-host-tests.csproj`、`Program.cs`、`TestInfrastructure.cs`（console，无外部包）。
- 使用真实 `DeploymentStore`/`DeploymentManager`/`V4Runtime`/`LegacyRuntime`/`LegacyBridgeServer`/`HookSupervisor` 与真实 `WinControlBar.Hub.exe` 进程；只对 Hook/bridge 状态做必要的测试替身。

## 3. 接线方式（供 lead 集成）

核心入口：

```csharp
HubApplication app = await HubApplication.StartAsync(
    options,                  // HubOptions (HubCommandLine.Parse 结果)
    catalog,                  // V4Catalog.Default 或 V4Catalog.FromFile(options.V4CatalogFile)
    identity: null,           // 默认随机
    consoleLogger: !options.Background);
// app.Port / app.BridgePort / app.ReadyLine / app.Identity
await app.DisposeAsync();     // 或 StopAsync()
```

`HubApplication` 内部接线：

- `DeploymentStore(options.StateDir)` → `DeploymentManager(store, catalog)` → `V4Runtime(manager, catalog, options.LeaseTtlSec, onInternalError: log)`。
- `LegacyRuntime(LegacyRuntimeOptions{HubInstanceId, LeaseTtlSec, ProviderPublishEnabled=options.LegacyProviderPublish, CatalogFile=options.CatalogFile, HookConnected=..., Log=...})`。
- `!options.NoBridge`：`LegacyBridgeServer(LegacyBridgeOptions{Port=0, BridgeToken, SnapshotProvider=legacy.GetSnapshotFrame, EventSink=legacy.OnHookEvent, ...})`；回填 `legacy.SnapshotSink` 与 `legacy.HookConnectedProvider`。
- `!options.NoHook`：`HookSupervisor(HookSupervisorOptions.FromHubOptions(options), bridgeConnected: () => bridge?.HookConnected ?? false, log: ...)`。
- `RuntimeHttpHost(..., bridgeServer: bridge, hookSupervisor: hook, providerStatuses: () => v4.GetProviderStatuses().Select(...), deploymentCounts: () => new HubDeploymentCounts(manager.ActiveDeploymentCount, manager.RetiredDeploymentCount, manager.RetainedRevisionCount))`。
- 绑定 HTTP → 启动 bridge → 启动 Hook → `DiscoveryPublisher.Publish(host.Port, bridge?.Port, legacyCatalogInfo)`（内部先写 `bridge.json` 再写 `hub.json`）→ 启动 ticker。

`RuntimeHttpHost` 亦可用单独的 `ControlApiService` 与自定义 `IV4Runtime`/`ILegacyRuntime`/`IDeploymentManager`/`IDeploymentStore` 构造，便于测试或后续替换。

## 4. 权限与协议实现要点

1. **角色隔离**
   - `readToken` 与 Provider 写 `token` 可 `GET /v4/catalog`、`GET /v4/snapshot`；其他角色 403 `token_role_forbidden`。
   - Provider 路由只认 Provider `Bearer`；`/v4/providers/{id}/publish`（含末尾斜线、任意方法）认证后恒 403 `provider_publish_forbidden`；Provider 向 `/events` POST 恒 403 `provider_event_ingress_forbidden`。
   - `/v4/bridge/events` 只认 `X-WCB-Bridge-Token`；Provider Bearer 打此入口返回 403 `provider_event_ingress_forbidden`；read/manage/bridge Bearer 返回 403 `token_role_forbidden`；缺失/错误 401。
   - `/control/v1/*` 只认 `manageToken`；状态/部署 record 不含任何 token。
   - `/v2/app/snapshot` 先拒绝非 GET（405 `method_not_allowed`, `Allow: GET`）再认证，与既有 Python 测试对齐；`/v2/catalog` 非 GET 先 405 `catalog_read_only`；`/v2/snapshot` 先 Provider 认证。
2. **Provider API**
   - 支持 `register`（空体/`{}`）、`online`、`events` GET（`after`）、`patch/{groupId}` POST；`X-WCB-Epoch` 非负十进制严格解析为 422 `invalid_epoch`，不匹配交 runtime 返回 409 `superseded`。
   - `/v4/providers/{id}/events`、`/snapshot?provider=`、`/bridge/events?provider=` 的非法 provider id 返回 422 `invalid_provider_id`。
3. **Control API**
   - PUT 首次 201、升级 200；rollback/retire 200；CAS 失败保留 `currentRevision` 等 runtime/manager 提供的附加字段。
   - `GET ...?revision=N` 的历史记录 `status` 覆盖为当前槽位状态（retired 后历史也为 retired）。
   - 列表按 `(provider.order, provider.id, deploymentId)` 排序。
   - 未提供任意配置修改、HTTP restart/stop 或 Hook 注入端点。
4. **Legacy**
   - 默认 `ProviderPublishEnabled=false`：所有 `/v2/providers/{id}/(publish|state|heartbeat|events|retire)` 有效 Provider token 请求在认证后、方法/body 解析前统一 403 `legacy_provider_publish_forbidden`。
   - `--legacy-provider-publish` 开启时由 Host 校验方法/读取原始 body 后交 `ILegacyRuntime.HandleProviderRequest`；Host 不预解析 legacy JSON/query，不改变 v4 的永久 publish 禁令。
   - v2/v4 snapshot/状态互不混入。
5. **HTTP 安全与资源**
   - 仅 `127.0.0.1`；`ExclusiveAddressUse`；无 TLS/重定向/CORS。
   - 严格 `Host: 127.0.0.1:<实际端口>`，缺失/多值/不匹配 403 `invalid_host`；任何 `Origin` 403 `origin_forbidden`。
   - 拒绝 `Transfer-Encoding`、`Upgrade`、`CONNECT`、绝对 URI 目标与 `Forwarded`/`Via`/`Proxy-*`/`X-Forwarded-*` 头。
   - body 上限 262144；缺失 `Content-Length`（JSON body 必需路由）411，非法/负值 400，超限 413；JSON 路由要求 `application/json`（允许参数），否则 415。
   - keep-alive 复用连接；未消费 body 时响应后 `Connection: close` 并有限 drain 以避免 reset；64 并发连接上限，超额直接 503 `service_unavailable`。
   - 读请求行/头/体/write 均有超时；请求头/行/数量有界；小请求管线由缓冲读保持一致。
6. **Discovery/ACL/日志**
   - 状态目录及 `hub.json`/`bridge.json`/`hub.lock` Windows ACL 仅当前用户且断继承（测试读取 DACL 校验）；非 Windows 使用 `0700`/`0600`，无法设置时失败关闭。
   - 写临时文件同目录、`Flush(true)`、去继承 ACL 后原子覆盖；`hub.json` 所有约定字段（含 null）均由 DTO 输出。
   - 停止只删 `hubInstanceId` 等于自身的文件；`hub.lock` 保留但句柄释放（与 Python 一致，下一次启动可用）。
   - 日志脱敏 token/state-dir，不记录 body/query/Authorization/bridge header；约 1 MiB 轮转 `.1`。

## 5. 测试覆盖（`hub-host-tests`）

`PASS: 1041 checks, 0 failure(s)`，主要覆盖：

- **Discovery/ACL**：`hub.json` 全部字段（api/proto/url/port/四 token/pid/startedAt/leaseTtl/legacy catalog 字段/null/runtime/version）、`bridge.json` 字段；Windows ACL 仅当前用户；无临时文件残留；单实例拒绝且不覆盖 discovery；停止清理自身文件、保留 foreign `hub.json`；删除自身 bridge；锁可复用；`legacy schemaVersion=2` 等字段透传。
- **认证矩阵**：缺失/错误/lowercase bearer/错误 scheme；read/provider/manage/bridge 在 `/v4/*`、`/v2/*`、`/control/v1/*` 的允许/403 角色矩阵；publish 任意方法/末尾斜线/未知 provider 恒 403；provider POST events 403；bridge token 仅 header 接受；Provider Bearer 打 bridge 入口 403；`X-WCB-Epoch` 格式/stale；`patch` 正/负向；`/v2/app/snapshot` 非 GET 先 405。
- **Control 生命周期**：首次 201、升级 200、CAS 冲突 `currentRevision`、provider 绑定冲突、422 闭集/严格 JSON/时间/限额、rollback 生成新 revision + `rollbackOf`、历史状态映射、retire 永久性、provider 释放后重新部署、status 计数与 provider 状态（含未注册部署 provider 的 null 字段）、无 secrets。
- **协议/限额**：Host/Origin/代理/绝对 URI/TE/CONNECT/畸形行/HTTP2 拒绝；Content-Length 411/400/413（含真实超大 body、空体 invalid_json）；Content-Type 415 与 `; charset=utf-8` 接受；严格 JSON `invalid_json/duplicate_key/non_finite_number/too_deep`；register 空体无 CL；keep-alive 两次请求 + `Connection: close` EOF；OPTIONS 无 CORS；24×8 并发请求；64 空闲连接占满后第 65 个连接 503，释放后恢复。
- **Legacy**：默认 gate 任意方法/action 403；开启后非法 JSON/方法/query 进入真实 legacy runtime 的错误语义；v4 publish 仍 403；v2/v4 snapshot 隔离。
- **日志**：不出现四 token、query 秘密、body marker、Authorization/bridge header；路径去 query；`Sanitize` 去 token/state-dir；轮转 `.1` 生效且无秘密。
- **完整组合/真实进程**：`HubApplication` 真实 bridge 端口与 TCP 连接、discovery/ACL/status、单实例、停止清理、启动端口冲突回滚；CLI `--version/--help`、非法参数/非法 v4 catalog 退出 2 且不建 state、前台就绪行/health/status/单实例 2、`--background` 无 stdout 且可发现、默认 HookSupervisor 对缺失 `--hook-dll` 如实报告 `enabled=true, injected=false, lastError=hook_dll_missing`。
- **真实 SDK smoke**：Python `wcb.v4.Hub.discover(verify=True)`、catalog/snapshot、register/online/poll、publish_group 403、metadata register 422；Python `wcb.v2.Hub.discover`、health、legacy publish gate 403。
- **进程信号**：外部 Python 以新进程组启动真实 exe，发送 `CTRL_BREAK_EVENT`；退出 0、删除 `hub.json`、日志出现 `hub_stopping/http_stopped/hub_stopped`。

## 6. 未测/集成注意

1. **Ctrl+C / SIGTERM 独立信号**：Ctrl+Break 已端到端验证；Ctrl+C 共用 `Console.CancelKeyPress` 取消路径，`SIGTERM/SIGINT/SIGQUIT` 已注册 `PosixSignalRegistration`，未在 Windows 自动化中分别发送验证。
2. **真实 Hook 注入 E2E**：Program 默认启动真实 `HookSupervisor`；缺失 `--hook-dll` 的 CLI 测试确认了状态与错误码，不进行实际 ShellHost 注入。真实注入/恢复由 `hub-hook-tests` 与 VM 验证覆盖。
3. **Legacy 数据面完整状态机**：Host 测试覆盖 gate、方法/query 透传与隔离；开启开关后的完整发布/状态/租约语义由 `LegacyRuntime`/`LegacyBridgeServer` 模块及其 2305 项测试覆盖。
4. **窄化 catalog 的部署拒绝**：Program 启动前用 `V4Catalog.FromFile` 验证并以无效文件退出 2；`ControlApiService` 从 runtime `GetCatalog()` 能力集校验部署。具体窄化文档拒绝某些 template/primitive 的向量由 v4 runtime/validator 测试覆盖，host 测试未另造窄化 catalog 文件。
5. **通用 HTTP 限速**：未新增 spec 未定义的通用按请求限速/429 规则；实现的是连接上限 64（503）、body/头/超时上限以及 runtime/legacy 自带的事件队列/legacy 限速。避免引入未约定错误码破坏客户端。
6. **WinExe/安装包**：`WinControlBar.Hub.csproj` 仍为 console `Exe`（不在本任务文件范围）；`--background` 已不写 stdout、关闭 console logger，并对独占控制台做 best-effort 隐藏。若发布要求无控制台子系统，由安装/发布侧统一决定 `OutputType=WinExe`（需同时验证 CLI stdout 重定向）。
7. **默认状态目录与 Hook 发现**：按 Hook 维护者提示，现有 Hook v4 poller 默认仅发现 `%LOCALAPPDATA%\WinControlBarDeck\v2\hub.json|bridge.json`；非默认 `--state-dir` 的 Hook E2E 需安装/环境变量配合，不影响本 Host 的 discovery/API。

## 7. 构建与测试命令（可复现）

```powershell
$env:DOTNET_ROOT = (Join-Path $PWD '.runtime\dotnet')
$env:DOTNET_CLI_HOME = (Join-Path $PWD '.runtime\dotnet-home')
$env:NUGET_PACKAGES = (Join-Path $PWD '.runtime\nuget')
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
.\.runtime\dotnet\dotnet.exe build src\hub-native\WinControlBar.Hub.Native.sln -c Release --no-incremental --nologo -v minimal
.\.runtime\dotnet\dotnet.exe build tests\hub-host-tests\hub-host-tests.csproj -c Release --no-incremental --nologo -v minimal
.\.runtime\dotnet\dotnet.exe tests\hub-host-tests\bin\Release\net10.0-windows\hub-host-tests.dll
```

日志：

- [hub-host-build.log](../../artifacts/build/hub-host-build.log)
- [hub-host-tests.log](../../artifacts/build/hub-host-tests.log)
- [hub-host-signal-smoke.log](../../artifacts/build/hub-host-signal-smoke.log)
