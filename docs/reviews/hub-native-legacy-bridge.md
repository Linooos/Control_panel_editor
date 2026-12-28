# Review：C# Native Hub Legacy v2 Runtime 与 proto2 TCP Bridge

- 日期：2026-12-28
- 范围：阶段 3（`Legacy/**`、`Bridge/**`、独立 `tests/hub-legacy-tests`）
- 关联：[Hub Runtime C# v1 Spec §2/§8/§10/§11](../spec/hub-runtime-csharp-v1.md)、[ADR 0007](../adr/0007-pure-runtime-hub-and-app-control-plane.md)、[Foundation Review](hub-native-foundation.md)
- 未修改：foundation 共享文件、`Program.cs`、Host/V4/Deployment/Hook 文件、Python `src/deckhub2`、App、Hook、SDK；未 git commit；无外部项目信息。

## 1. 结论

legacy v2 冻结运行时与 proto2 TCP bridge 已在 C# Core 中完成并与 v4 状态彻底隔离，接口已与 Host 现有接线对齐：

- `WinControlBar.Hub.Core` 独立构建：0 警告 / 0 错误。
- `tests/hub-legacy-tests`（net10.0 console，无外部包，引用 Core）构建：0 警告 / 0 错误。
- 测试：`PASS: 2305 checks, 0 failure(s)`，包含真实回环 TCP 客户端握手、事件帧、替换连接与断连测试。
- 证据日志：
  - [hub-legacy-build.log](../../artifacts/build/hub-legacy-build.log)
  - [hub-legacy-tests-build.log](../../artifacts/build/hub-legacy-tests-build.log)
  - [hub-legacy-tests.log](../../artifacts/build/hub-legacy-tests.log)

## 2. 已落盘文件

| 文件 | 作用 |
|---|---|
| `Core/Legacy/LegacyJson.cs` | Legacy JSON DOM/解析/序列化：保留对象键序、HTTP body 重复键 last-wins、整数/浮点 token 区分、Decimal 精度、非有限常量处理、严格 UTF-8、`ensure_ascii=False` 紧凑输出、毫秒级整数化输出。 |
| `Core/Legacy/LegacyHttp.cs` | legacy `ApiError` 形状（`{"error":{"code","message",...extra}}`，null extra 省略）、`Allow`/`Retry-After` 头转换、内容类型/`Cache-Control: no-store`/`X-Content-Type-Options: nosniff`、固定 gate 403 形状、大小写不敏感请求头查找。 |
| `Core/Legacy/LegacyCatalog.cs` | Python `catalog.py` 移植：丢失/目录/超大/BOM/坏 UTF-8/非法 JSON/重复键/深度/闭集类型/版本/primitive/template fixed+flex/limits/length pin 校验与稳定错误码/JSON path；raw bytes SHA-256；规范化 document；默认 `%ProgramFiles%\WinControlBar\renderer\catalog.json`。 |
| `Core/Legacy/LegacyModel.cs` | Python `model.py` 移植：glyph/text/kernel props、slider milli 量化（half-up）、rows/tiles 校验与规范化、长度解析/钉住、slider bounds、state patch 全量预校验（原子）。 |
| `Core/Legacy/LegacyRuntime.cs` | `LegacyRuntime : ILegacyRuntime`：catalog 一次性加载、health/catalog/app/debug 投影、provider publish/state/heartbeat/retire/events、租约/TTL/epoch/takeover/retire tombstone、rate limit、全局限额、事件队列（slider latest-wins + discrete FIFO）、长轮询/单 poll/接管唤醒、`Tick(now)` 过期清理、线程安全锁与 snapshot sink。 |
| `Core/Legacy/AssemblyInfo.cs` | 仅 `InternalsVisibleTo("hub-legacy-tests")`，用于 App 投影截断的纯函数测试。 |
| `Core/Bridge/LegacyBridgeServer.cs` | `LegacyBridgeServer : IBridgeServer`：127.0.0.1 TCP proto2；hello token/instance/proto/contract/schema/catalogVersion/catalogHash 校验；2s hello 超时；静默关闭 / 单帧 reject；帧 ≤262144；未认证连接上限 8；latest-wins snapshot 槽与 writer；替换活动连接并关闭旧连接；事件回调；日志节流/256 条环形缓冲；安全停止。 |
| `tests/hub-legacy-tests/*.cs`、`.csproj` | 独立 console harness（`Harness.cs`、`CatalogTests.cs`、`ModelTests.cs`、`StateTests.cs`、`EventTests.cs`、`HttpTests.cs`、`BridgeTests.cs`）。 |

## 3. 对外接口（Host 已按此接线）

- `WinControlBar.Hub.Core.Legacy.LegacyRuntimeOptions`：`HubInstanceId`、`LeaseTtlSec`、`ProviderPublishEnabled`（直接来自 `HubOptions.LegacyProviderPublish`）、`CatalogFile`（null → legacy 默认路径）、`SnapshotSink (byte[] frame, long seq)`、`HookConnected () => bridge?.HookConnected ?? false`、`Log`。
- `LegacyRuntime(LegacyRuntimeOptions options, ILegacyClock? clock = null)` 及便捷构造；属性 `ProviderPublishEnabled/CatalogAvailable/SchemaVersion/CatalogVersion/CatalogHash/CatalogError`、`SnapshotSink`、`HookConnectedProvider`、`GetSnapshotFrame()`（给 bridge `SnapshotProvider`）、`OnHookEvent(LJson)`（给 bridge `EventSink`）、`Stop()`（唤醒 long-poll）。
- `HandleProviderRequest(method, providerId, action, query, headers, rawBody)`：Host 完成 Bearer 认证与默认关闭 gate 后传原始 query/headers/body；runtime 自行处理 legacy 的 method 405+Allow、`X-WCB-Instance`/`X-WCB-Epoch` 422、Content-Type 415、JSON 400 `invalid_json`、256KiB 413、wait query、状态机与 legacy 错误/头。runtime 在 `ProviderPublishEnabled=false` 被直接调用时也返回固定 403 `legacy_provider_publish_forbidden`，不解析 body、不改状态（纵深防御）。
- `GetHealth()`：Python 同形 `ok/name/api/catalogAvailable/schemaVersion/catalogVersion/catalogHash`，不可用时附 `catalogError{code,path,message[,line]}` 且三元组为 null；`CatalogAvailable/SchemaVersion/CatalogVersion/CatalogHash` 直接供 `hub.json`/`bridge.json` 写发现。
- `LegacyBridgeOptions`：`HubInstanceId/BridgeToken/CatalogAvailable/SchemaVersion/CatalogVersion/CatalogHash/Port(0)/SnapshotProvider/EventSink/Log/HelloTimeout(2s)/MaxUnauthenticatedConnections(8)/MaxFrameBytes(262144)`；`Port` 为实际回环端口，`HookConnected` 实时状态，`RecentLogs` 环形缓冲快照。
- `SubmitLegacySnapshotAsync(frameUtf8, seq)` 接收无换行 compact UTF-8 snapshot JSON（可容忍尾随 `\n`，内部拒绝内部换行/超限并记 `bridge_snapshot_too_large`），内部 latest-wins 发送。Host 不写 bridge 帧，只写 `bridge.json`。

## 4. 行为覆盖（对照 Python legacy 测试）

- Catalog：有效哈希/规范化、raw 字节变体、默认/窄化/固定长度配置、文件缺失/不可读/超限/恰好上限、BOM/坏 UTF-8/空/截断/尾随/NaN/深度/重复键/控制字符、root 闭集/schemaVersion 类型与版本/catalogVersion 标签、primitive kernel/length/ID/数量、fixed/flex 全闭集与 limits/length pin/错误路径。
- Model：fixed inline slider 槽位顺序/默认 label/unit/可选槽/必填缺失、flex 顺序/长度/上下限/白名单窄化、row/item/tile 全部拒绝项、glyph/text/bidi/控制字符、slider 量化/钳制/小数、模态 manifest 字段与原子性（失败不改 snapshot/seq/provider）。
- State：patch changed 顺序/字段与 body 闭集、幂等重放缓存、`revision_conflict`/`stale_revision`/`stale_layout` extras、rev 跳号、无效 patch 原子回滚、slider 量化；republish noop/状态重置/eventEpoch/layoutRev 清理；takeover/`already_claimed`/`superseded`/epoch fence/retire tombstone 幂等与新 lineage；rate limit 429（`Retry-After`/`retryAfterMs`、不推进状态、heartbeat 不限速、refill 后恢复）；rows/tiles/primitives/providers/slider-slot/discrete-slot 全局限额及原子拒绝。
- Events：slider 每槽 latest-wins（commit 可被后续 change 覆盖）与量化；discrete 每槽 FIFO 上限 16、全局 pending 256 淘汰策略、tile click/more 独立槽；长轮询唤醒/超时/单 poll 所有权/接管唤醒 409；事件帧完整拒绝矩阵与计数；toggle active 仅由 `/state` 权威变更；离线清理 pending、拒绝事件、同 epoch heartbeat 恢复且不重放。
- HTTP/投影：health/catalog；App 白名单投影（字段闭集、排序、capturedAt、hookConnected 回调、无 instance/hubInstanceId/内部计数泄漏、离线 online=false）与 256KiB 确定性截断（丢尾 tiles 再丢尾 rows、不可压缩返回 503、不改输入）；debug 投影全部字段；catalog 不可用时 fail-closed 且不热加载；Provider 请求错误顺序与头；gate off 全 403 且零解析/零状态。
- Bridge：hello 成功与首帧身份；catalog mismatch（hash 零/翻转/大写、version、schemaVersion 类型/缺失/null）、unsupported_proto（proto/contract/op）、静默关闭（错误 token/非 ASCII/instance/坏 JSON/非对象）；拒绝不影响原活动连接；匹配新 hello 替换并关闭旧连接、新连接收到当前 seq 快照；事件帧经 sink 进入 runtime 并可在 `/v2/providers/{id}/events` 拉取；状态 patch 推送新 snapshot；断连清理 `HookConnected`；catalog unavailable reject；hello 超时（静默/半帧）；帧上限（认证前关闭、认证后丢弃继续）；未认证连接上限；latest-wins/旧 seq 丢弃/outbound 超限日志；`runtime.Stop()` 唤醒 long-poll 与 bridge 幂等停止。测试通过真实 loopback `TcpClient` 按 C++ `deck_bridge_v2` 线缆帧规范握手。

## 5. 未迁移 / 边界说明

- Legacy v2 本身没有 v4 的 `ackOpId`/pending/commit 队列语义；legacy 中 Provider 对点击/滑块的确认等价于消费 `/events` 后提交权威 `/state` patch（toggle active 仅由 `/state` 改变），已按冻结 Python 行为实现并测试。
- legacy v2 没有单独的 register/online 端点：首次 `publish` 即注册并授予 epoch 1；对应行为由 `publish` + `heartbeat` + `/state` + `retire` + `events` 覆盖。所谓 `ProviderPublishEnabled` 控制的就是 `/v2/providers/{id}/(publish|state|heartbeat|events|retire)` 全组；默认关闭时由 Host 先行 gate，runtime 自身同样拒绝。
- HTTP 服务器/认证角色/Host/Origin/单实例锁/发现文件 ACL/日志轮转由 Host 模块负责，不在本模块重复实现；本模块返回带基础响应头的原始 JSON 响应供 Host 直出。
- `LegacyRuntime.GetDebugSnapshot()` 仅返回 JSON，不包含任何 token；未引入外部项目信息。
- Host 集成观察（未修改 Host 文件，已通知 host-dev）：`RuntimeHttpHost.DispatchLegacyAsync` 对 `/v2/app/snapshot` 目前先认证后校验方法，而 Python `api.py` 是先对非 GET 返回 405 `method_not_allowed`（Allow: GET）再认证；其余 `/v2/catalog`、`/v2/snapshot` 与 Python 顺序一致。

## 6. 复现命令

```powershell
$env:DOTNET_ROOT = (Resolve-Path .runtime/dotnet).Path
$env:DOTNET_CLI_HOME = (Resolve-Path .runtime).Path
$env:NUGET_PACKAGES = (Resolve-Path .runtime/nuget).Path
& .runtime/dotnet/dotnet.exe build src\hub-native\WinControlBar.Hub.Core\WinControlBar.Hub.Core.csproj -c Release --nologo -v minimal
& .runtime/dotnet/dotnet.exe build tests\hub-legacy-tests\hub-legacy-tests.csproj -c Release --nologo -v minimal
& .runtime/dotnet/dotnet.exe tests\hub-legacy-tests\bin\Release\net10.0\hub-legacy-tests.dll
```
