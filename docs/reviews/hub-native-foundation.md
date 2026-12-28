# Review：C# Native Hub 基础（契约与可编译骨架）

- 日期：2026-12-28
- 范围：任务 A（ADR/契约）+ 任务 B（`src/hub-native/` 基础工程、共享模型校验骨架、console 测试）
- 关联：[ADR 0007](../adr/0007-pure-runtime-hub-and-app-control-plane.md)、[Hub Runtime C# v1 Spec](../spec/hub-runtime-csharp-v1.md)
- 未修改：任何现有 App 源码/Views、`src/deckhub2` Python、`src/sdk/wcb`、Hook/native 渲染器、About 页；未 git commit；无外部项目/许可/归属信息。

## 1. 结论

基础已可独立编译、可跑测试：本地 .NET SDK 10.0.100 构建 0 警告/0 错误，console harness `221 checks, 0 failure(s)`。契约文档把 App-only 部署/升级/回滚/停用、Provider-only 运行时状态补丁、Hook 事件入口、legacy 默认关闭策略、完整路由/字段/错误码表和后续验收向量写成可直接实现的闭集规范。

运行时实现尚未开始：`WinControlBar.Hub.exe` 目前只解析参数并输出 `--version/--help`；其余运行模式返回退出码 3，不写发现文件、不监听端口。这是有意的基础边界，避免伪装成可用 Hub。

## 2. 已落盘文件

### 2.1 契约文档

- [ADR 0007：纯运行时 Hub 与 App 控制面](../adr/0007-pure-runtime-hub-and-app-control-plane.md)
  - 记录四平面（App 控制/设计、Hub 运行、Provider 设备、Hook 渲染）；App 是唯一部署/升级/停用主体；拒绝 MCP/草稿/审批进 Hub；App 关闭后已部署运行继续，Agent 接入随 App 结束；未来常驻 Agent 另拆无部署权限 Gateway；legacy 策略；Hub 负责 Hook 注入/看护/每用户自启。
- [Hub Runtime C# v1 Spec](../spec/hub-runtime-csharp-v1.md)
  - §2 发现/CLI/单实例/ACL/原子写/日志；§3 认证/角色/严格 JSON/资源上限；§4 `/control/v1` 状态与部署全套 schema/CAS/rollback/retire；§5 Provider register/online/poll/patch 与状态白名单/publish 永久 403；§6 bridge 事件入口；§7 快照闭集与兼容；§8 legacy 默认关闭；§9 Hook 注入/自启/进程控制；§10 错误码表；§11 验收向量；§12 后续模块划分。

### 2.2 C# 工程

| 文件 | 作用 |
|---|---|
| `src/hub-native/WinControlBar.Hub.Native.sln` | 解决方案（Core、Hub exe、tests 三项目） |
| `src/hub-native/WinControlBar.Hub.Core/WinControlBar.Hub.Core.csproj` | `net10.0` classlib，仅 BCL，`TreatWarningsAsErrors` |
| `src/hub-native/WinControlBar.Hub.Core/Validation/ControlV4Validator.cs` | 现有 App validator 的副本；命名空间改为 `WinControlBar.Hub.Core.Validation`，其余逐行一致（`Compare-Object` 仅 2 行差异：namespace 与新头部注释） |
| `src/hub-native/WinControlBar.Hub.Core/Json/StrictJson.cs` | 严格 UTF-8/RFC8259 门：BOM、重复 key（含 `\u` 转义等价）、NaN/Infinity/-Infinity、深度、尾随数据、大小上限 |
| `src/hub-native/WinControlBar.Hub.Core/Models/HubApiException.cs` | 稳定错误模型（`StatusCode,Code,Path,Extra`） |
| `src/hub-native/WinControlBar.Hub.Core/Models/HubOptions.cs` | `HubOptions` + `HubCommandLine.Parse` + 帮助/版本文本；`--state-dir/--catalog-file/--v4-catalog-file/--port/--lease-ttl/--no-bridge/--legacy-provider-publish/--log-file/--no-log-file/--no-hook/--hook-dll/--background/--version/--help` |
| `src/hub-native/WinControlBar.Hub.Core/Models/DiscoveryModels.cs` | `HubDiscoveryDocument`/`BridgeDiscoveryDocument` 的精确现有字段 + 新增 `manageToken/runtime/runtimeVersion` |
| `src/hub-native/WinControlBar.Hub.Core/Models/DeploymentModels.cs` | `ProviderBinding`,`DeploymentBlueprint`,`DeploymentRecord`,`DeploymentPutRequest`,`RollbackRequest`,`RetireRequest`,`DeploymentSlotState`,`DeploymentStoreState` |
| `src/hub-native/WinControlBar.Hub.Core/Runtime/CatalogCapabilities.cs` | 有效 v4 catalog 能力集合（默认全集或从 `ControlCatalogV4` 收窄） |
| `src/hub-native/WinControlBar.Hub.Core/Runtime/ProviderPatchPolicy.cs` | `StateFieldsFor(kind)` 精确白名单、`FindStaticDifference`、`EnsureStaticFieldsUnchanged`（`422 state_field_forbidden` + `path` + `field`） |
| `src/hub-native/WinControlBar.Hub.Core/Runtime/DeploymentValidator.cs` | `ValidatePut/ValidateRollback/ValidateRetire`：严格 JSON、闭集、Provider 绑定、revision 序列、UTC 时间、纯文本规则、16 组上限、group id 唯一、共享 `ControlV4Validator.ValidateGroup`、catalog 能力检查、错误路径映射 |
| `src/hub-native/WinControlBar.Hub.Core/Contracts/RuntimeContracts.cs` | `IV4Runtime`,`ILegacyRuntime`,`IRuntimeHttpHost`,`IBridgeServer`,`IDeploymentStore`,`IDeploymentManager`,`IHookSupervisor`/`HookSupervisorStatus`,`HubHttpResponse` |
| `src/hub-native/WinControlBar.Hub/WinControlBar.Hub.csproj` | `net10.0-windows` console exe，引用 Core |
| `src/hub-native/WinControlBar.Hub/Program.cs` | CLI 骨架：help/version 退出 0，参数错 2，未实现运行 3 |
| `tests/hub-native-tests/hub-native-tests.csproj` + `Program.cs` | 纯 console/assert harness（无 xUnit/外部包），覆盖选项、StrictJson、发现 DTO、部署校验、Provider patch 策略 |
| `src/hub-native/.gitignore`, `tests/hub-native-tests/.gitignore` | 忽略新工程的 `bin/obj`（不动根 `.gitignore`） |

日志证据：[hub-native-foundation-build.log](../../artifacts/build/hub-native-foundation-build.log)、[hub-native-foundation-tests.log](../../artifacts/build/hub-native-foundation-tests.log)。

## 3. 关键契约决定（实现时不要漂移）

1. **两种新/旧命名空间分离**：App 管理 API 为新 `/control/v1/*`（只认 `manageToken`），Provider 沿用 `/v4/providers/*`（Bearer `hub.json.token`），Hook 事件用 `/v4/bridge/events` + `X-WCB-Bridge-Token: bridge.json.bridgeToken`。`readToken` 只做 `GET /v4/catalog`,`/v4/snapshot`（以及 legacy 只读投影）；为兼容既有 `wcb.v4`，`token` 仍可 GET `/v4/catalog`/`/v4/snapshot`（包括 SDK `discover(verify=True)` 与 `Provider.snapshot()`）。
2. **部署模型**：`deploymentId` 为槽位，revision 单调不可变；每个槽位绑定一个 Provider 的 `id/title/order` 与 1..16 个 v4 group。多个 active 槽位必须绑定不同 Provider，共同组成 snapshot；Provider 标题/顺序/分组全部来自 active deployment，不来自 register。
3. **App-only 变更**：PUT 部署/升级（`baseRevision=current`, `revision=baseRevision+1`）、POST rollback（产生新 revision 复制历史 blueprint）、POST retire（永久 retired，释放 Provider 绑定）。首次 201，其余成功 200。无隐式重试幂等、无 HTTP 配置/重启端点。
4. **Provider 边界**：register 只接受空/`{}`（带字段 -> 422 `provider_metadata_forbidden`）；patch 必须是已部署 Provider/group/item 的完整 v4 item，静态 props 一律不可变（`422 state_field_forbidden`），仅白名单运行时字段可改；`/v4/providers/{id}/publish` 恒 403 `provider_publish_forbidden`；Provider 写 token 不能 POST 事件入口（403 `provider_event_ingress_forbidden`）。
5. **状态白名单**（方案文档 §5.3 同表）：button=`enabled,status,statusText,errorCode`；state_button/split=+`busy,checked`；slider=+`busy,value`；trailing=`enabled,checked,status,statusText,errorCode`；text=`text`；icon/spacer 无。`visible` 不在任何白名单中。
6. **Legacy 策略**：`--legacy-provider-publish` 默认 off；v2 只读与 proto2 bridge 始终保留，所有 legacy `/v2/providers/*` 有效 write token 请求在 off 时统一 403 `legacy_provider_publish_forbidden`；开启时仅 legacy v2 冻结行为，v4 发布仍恒 403，v2/v4 状态/snapshot 不混合。
7. **发现**：`hub.json` 保留 Python 全部字段；`schemaVersion` 等 catalog 字段仍指 legacy v2 catalog（无则 null），不是 v4 schema；新增 `manageToken`。`bridge.json` 保留 Python 全部字段。`bridgeToken` 独立且只用于 bridge 事件/hello。发现文件当前用户 ACL、原子写、单实例 `hub.lock`。

## 4. 测试与构建证据

命令（通过仓库内 `.runtime\dotnet\dotnet.exe`，设置 `DOTNET_ROOT/.runtime/dotnet`、`DOTNET_CLI_HOME/.runtime`、`NUGET_PACKAGES/.runtime/nuget`、`DOTNET_CLI_TELEMETRY_OPTOUT=1`）：

```powershell
dotnet build src\hub-native\WinControlBar.Hub.Native.sln -c Release --nologo -v minimal
dotnet tests\hub-native-tests\bin\Release\net10.0\hub-native-tests.dll
```

- 构建：`已成功生成。 0 个警告 0 个错误`（完整日志见上）。
- 测试：`PASS: 221 checks, 0 failure(s)`（完整日志见上）。
- CLI smoke：
  - `--version` -> `WinControlBar.Hub 0.1.0-foundation`，退出 0；
  - `--help` -> 正常帮助，退出 0；
  - `--port 99999` -> stderr `WinControlBar.Hub: --port must be an integer in 0..65535`，退出 2；
  - `--no-bridge`（基础运行）-> stderr `runtime foundation only; Hub runtime modules are not implemented yet.`，退出 3。
- 覆盖点：
  - CommandLine：默认/全量显式参数、`--opt=value`、help/version、各范围/未知/缺值/冲突错误；
  - StrictJson：合法对象、重复键（含转义/嵌套）、NaN/±Infinity、尾逗号/尾随数据/前导零/控制字符/坏 UTF-8/BOM/空体、深度 17 接受/18 拒绝、超限；
  - Discovery DTO：`hub.json` 全部兼容字段 + `manageToken`，`bridge.json` 字段；
  - DeploymentValidator：合法部署（含小数秒 `approvedAt`）、未知字段/缺字段/重复键/id 不一致/非法 revision/时间/标题换行/Bidi/Provider id/order/空组/重复 group id/坏模板/validator 路径映射/窄化 catalog 拒绝模板与原语/rollback/retire 闭集；
  - ProviderPatchPolicy：8 种 kind 白名单精确匹配、各 kind 允许状态变化、静态 `min/visible/label/glyph/tone/typography/width` 拒绝、`state_field_forbidden` 形状与 `field` 附加字段。

## 5. 后续模块交接边界（避免文件冲突）

后续 agent 可在不同新文件实现，尽量不要重写上述共享模型/严格 JSON 门（若必须增强，先改契约并同步测试）：

1. **DeploymentStore/Manager**：实现 `IDeploymentStore`（默认 `<state-dir>\deployments.json`，原子/ACL/损坏 fail-closed 不部分激活）与 `IDeploymentManager`（校验→CAS/冲突/限额→持久化→激活→返回 record）；`DeploymentValidator` 已完成请求闭集，但 store 加载仍需验证持久化记录。注意 `DeploymentRecord.Digest` 规范、回滚复制字段、retire 永久语义、激活时清理旧/新 Provider runtime（由 runtime 提供回调/接口）。
2. **V4Runtime 模块**：在 `WinControlBar.Hub.Core/Runtime/` 新文件实现 `IV4Runtime`；移植/对齐 Python `ControlV4Runtime` + `AuthorityTracker` + `SliderEventLane`，把 provider 分组来源改为 active deployment（由部署管理器/快照提供）；`ProviderPatchPolicy` 可直接复用做静态检查；deploy/rollback/retire 接入 active 状态重置/清理。`GET /v4/catalog` 默认编译 catalog 版本 `2026.12.27.1`；可加 `ControlV4Catalog` builder 但不要改 App validator 表。
3. **LegacyRuntime/Bridge**：新文件在 `Legacy/` 或 `Runtime/` 实现 `ILegacyRuntime`；读取 `--catalog-file`（缺失/非法 `catalogAvailable:false`），只读投影兼容 Python；`--legacy-provider-publish` gate 在 host 层/legacy 层明确；proto2 bridge 实现 `IBridgeServer`，与 v4 HTTP 隔离；当前阶段不要求完整移植，但接口已留。
4. **HTTP Host/Discovery/Lifecycle**：新文件实现 `IRuntimeHttpHost`（可用 `HttpListener` 或自写回环 TCP HTTP；注意 `HttpListener` 前缀 ACL/回环限制与 Host/Origin、连接上限）；认证角色矩阵、路由分派、严格 JSON、错误映射、状态端点、原子发现/ACL/单实例锁/日志脱敏。Program 接入启动/停止信号。**不要**添加 `/control/v1` 配置/重启/任意 Hook 注入端点。
5. **HookSupervisor/Autostart**：新文件实现 `IHookSupervisor`（P/Invoke `InitializeXamlDiagnosticsEx` 常量同 spec §9.1，异步看护、状态）与 HKCU Run `WinControlBar.Hub` 命令（spec §9.2）；不要改现有 App Hook 服务。
6. **集成/E2E 测试**：在 `tests/hub-native-tests` 增补或新测试项目；用临时 state-dir/临时端口，覆盖 spec §11；真实 `wcb.v4` SDK 兼容测试可使用 Python 侧只读调用（不改 SDK）验证 discover(verify=True)、Provider register/patch/poll；现有 App/Hook 消费者回归由对应 agent 跑。

## 6. 不确定点/需集成时确认

没有阻塞性契约空白；以下是实现阶段需按 spec 具体落地的工程选择，已在契约中给足约束，不需要回头改 ADR：

1. **`manageToken` 文件位置**：已决定放 `hub.json`（与 `token/readToken` 同权限模型、App 无需额外文件），这是同用户读权限；若未来威胁模型要求“只读 App 无法拿管理 token”，需另拆凭据存储，不在 v1 范围。
2. **首次部署/升级幂等**：v1 严格 CAS，不做隐式重复 PUT 幂等；客户端网络重试前先 GET 当前 revision（spec §4.3）。
3. **v4 catalog 编译默认实现**：基础 `CatalogCapabilities.CompiledDefault` 为全集占位，`/v4/catalog` 的实际默认文档（`2026.12.27.1`）由 V4Runtime 模块从编译表生成；App 的 validator 默认表与 core 副本一致，需保持同步测试/审查（当前只差命名空间）。
4. **`IV4Runtime` 返回 `HubHttpResponse`**：接口采用原始 JSON 响应字节以保持线缆兼容与测试灵活性；内部实现可另建类型化服务层再序列化。若实现时调整接口签名，只需同步本文件 §12 与 host 调用方，不改变线缆契约。
5. **legacy `/v2/*` 冻结行为移植工作量**：契约已明确开关与隔离，但本次基础未移植 legacy runtime/proto2 bridge；这是后续独立模块，不应以“v2 写暂停”等临时变通修改本契约。
