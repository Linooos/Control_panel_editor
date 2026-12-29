# Spec：Hub Runtime C# v1（纯运行时 Hub 与 App 部署契约）

> 状态：**Accepted / implementing（v1 契约）**。配套架构决定见 [ADR 0007](../adr/0007-pure-runtime-hub-and-app-control-plane.md)。  
> 适用对象：`src/hub-native/` 下的 C# 原生 Hub（`WinControlBar.Hub.Core` 与 `WinControlBar.Hub`）及其后续实现/测试 agent。  
> 兼容参考：Python Hub（`src/deckhub2/`）、`wcb.v4` Provider SDK（`src/sdk/wcb/v4/`）、v4 Hook（`src/renderer-v2/Hook/deck_v4_poll.cpp`、`deck_snapshot_v4.cpp`）、App `V4HubClient`/`V2HubClient`。Python 现有行为不在本任务中修改。

本文只定义线缆协议、进程/发现、权限边界、部署模型和验收向量。凡是标为“必须/禁止”的字段与错误码，后续实现和测试应逐字遵循；模型/枚举只能按本文闭集。

---

## 1. 角色与凭据总览

| 角色 | 持有凭据 | 允许 | 禁止 |
|---|---|---|---|
| App 控制面 | `manageToken`（仅 App 管理客户端） | `/control/v1/*` 全部管理接口；读取/展示 status | 调用 Provider 路由；把管理 token 给 Provider/Hook/Gateway |
| 只读消费者（App 快照读取、v4 Hook） | `readToken` | `GET /v4/catalog`、`GET /v4/snapshot`、`GET /v2/catalog`、`GET /v2/app/snapshot` | 所有写路由、`/control/v1/*`、Provider 事件轮询 |
| Provider | 写凭据 `token` | `POST/GET /v4/providers/{id}/register|online|patch/{gid}|events`；兼容用 `GET /v4/catalog`、`GET /v4/snapshot`；legacy `/v2/*` 写路由仅在显式开关开启时 | `/control/v1/*`；`/v4/providers/{id}/publish`；修改静态属性/布局；`POST /v4/providers/{id}/events`（见 §6） |
| Hook 事件入口 | `bridgeToken`（只从 `bridge.json` 读） | `POST /v4/bridge/events?provider={id}`（请求头 `X-WCB-Bridge-Token`）；legacy proto2 TCP bridge | 其余所有 HTTP 路由、管理接口 |
| 未认证 | 无 | `GET /v2/health` | 其余所有路由 |

所有凭据都是每次 Hub 进程启动随机生成的 256-bit 小写十六进制串（64 字符）；`hubInstanceId` 为 128-bit（32 字符）。文件本身是同用户可读凭据：安全边界是**本机同用户信任**，不防同用户恶意软件；但必须防止跨用户、网络、浏览器和不同角色凭据之间的误用/越权。

---

## 2. 进程、状态目录、单实例与发现

### 2.1 可执行文件与状态目录

- 运行时进程：`WinControlBar.Hub.exe`（`WinControlBar.Hub` 项目，`net10.0-windows`，BCL-only，不引入 NuGet 依赖）。
- 默认状态目录：`%LOCALAPPDATA%\WinControlBarDeck\v2`（`Environment.SpecialFolder.LocalApplicationData`）；`--state-dir DIR` 可覆盖（取绝对路径）。
- 仅支持 Windows；仅绑定 IPv4 回环 `127.0.0.1`，绝不监听 `0.0.0.0`、`::` 或外部网卡。

### 2.2 命令行与选项

已知参数（未知参数/缺值/非法值 -> stderr 一行错误，退出码 `2`，不创建/修改发现文件）：

| 选项 | 默认 | 语义 |
|---|---|---|
| `--state-dir DIR` | `%LOCALAPPDATA%\WinControlBarDeck\v2` | 状态/发现/部署存储根目录 |
| `--catalog-file FILE` | 现有 legacy 路径：`%ProgramFiles%\WinControlBar\renderer\catalog.json`（若不可用则 legacy catalog 不可用） | legacy v2 只读 catalog；`LegacyCatalog.cs` 的解析/序列化/错误码与 native `deck_catalog_v2` 一致（含 template `frame` 与 flex `justify`），失败 fail-closed |
| `--v4-catalog-file FILE` | 编译内置 v4 catalog（版本 `2026.12.27.1`） | 可选 v4 catalog，只允许收窄编译能力；须满足 Control Model v4，≤128 KiB；启动时非法则退出码 `2` |
| `--port N` | `0` | HTTP 端口；`0` 表示 OS 分配随机回环端口；合法 `0..65535` |
| `--lease-ttl SEC` | `6.0` | Provider 租约 TTL；有限数，`0.5..300.0`（pending 固定 10 秒，不由此改变） |
| `--no-bridge` | off | 关闭 TCP proto2 bridge、不写 `bridge.json`；v4 `/v4/bridge/events` 返回 `403 bridge_disabled` |
| `--legacy-provider-publish` | **off** | 仅显式开启冻结的 legacy `/v2/providers/*` 写能力；绝不影响 v4 Provider 发布禁令 |
| `--log-file FILE` | `<state-dir>\hub.log` | 日志文件路径；与 `--no-log-file` 互斥 |
| `--no-log-file` | off | 不写日志文件（仍可写 stderr，除非 `--background`） |
| `--no-hook` | off | 不启动 Hook 注入/看护（`IHookSupervisor`，后续实现）；状态中 `hook.enabled=false` |
| `--hook-dll FILE` | `<hub-exe-dir>\WinControlBar.Hook.dll` | 未来 Hook 注入 DLL 路径；只能来自进程启动参数，HTTP API 不可改 |
| `--background` | off | 每用户登录自启保留参数；不弹控制台/不写 stdout，仍按日志选项运行 |
| `--version` | — | 输出版本行并退出 `0`，不访问状态目录 |
| `--help`, `-h` | — | 输出帮助并退出 `0`，不访问状态目录 |

基础阶段（当前提交）只实现选项解析与 `--version/--help`；未实现的运行模式必须返回非零退出码（`3`）并明确提示，不能假装已启动或写发现文件。后续模块填充运行时；可执行文件版本至少包含 `WinControlBar.Hub 0.1.0-foundation`（`HubCommandLine.VersionLine`）。

### 2.3 单实例锁

- `<state-dir>\hub.lock`：以独占写共享模式（Windows 上 `FileShare.None` 等价字节锁）打开并持有整个进程生命周期；不要用“文件存在”判断存活。
- 已被其他进程持有 -> 本进程退出码 `2`，stderr `already_running`；不得覆盖对方的 `hub.json`/`bridge.json`，不得切换端口。
- 非正常退出由 OS 自动释放锁；残留的发现文件由下一个成功启动的实例原子覆盖。

### 2.4 发现文件与权限

`hub.json` 必须保持现有发现消费者兼容。所有字段都必须存在（包括 null 值）；示例：

```json
{
  "api": 2,
  "proto": 2,
  "hubInstanceId": "0123456789abcdef0123456789abcdef",
  "url": "http://127.0.0.1:8765",
  "port": 8765,
  "token": "<64-lower-hex provider write token>",
  "readToken": "<64-lower-hex>",
  "manageToken": "<64-lower-hex>",
  "pid": 12345,
  "startedAt": 1766966400.125,
  "leaseTtlSec": 6.0,
  "schemaVersion": 2,
  "catalogVersion": "2026.12.27.1",
  "catalogHash": "<64-lower-hex or null>",
  "catalogAvailable": true,
  "runtime": "wincontrolbar-hub-native",
  "runtimeVersion": "0.1.0"
}
```

| 字段 | 类型 | 说明/来源 |
|---|---|---|
| `api` | int | 固定 `2`（`wcb.v4.Hub.discover` 要求） |
| `proto` | int | 固定 `2`（与现有 Python `hub.json` 一致） |
| `hubInstanceId` | string 32 hex | 每次启动随机 |
| `url` | string | 精确 `http://127.0.0.1:<port>` |
| `port` | int | 实际绑定的 HTTP 端口，`1..65535` |
| `token` | string 64 hex | **Provider 写凭据**；`wcb.v4.Hub.discover` 读取为 `token` 并发 `Authorization: Bearer`。兼容既有 SDK，不命名为其他字段 |
| `readToken` | string 64 hex | 只读凭据；App `V4HubClient`/v4 Hook 读取 |
| `manageToken` | string 64 hex | **新增**；仅 App 管理 API 使用 |
| `pid` | int | Hub 进程 PID |
| `startedAt` | number | Unix epoch 秒（可含小数） |
| `leaseTtlSec` | number | 与进程 `--lease-ttl` 一致 |
| `schemaVersion` | int/null | **legacy v2 catalog** 的 schemaVersion（兼容 Python 字段；没有 legacy catalog 时为 `null`；不是 v4 schema） |
| `catalogVersion` | string/null | legacy v2 catalog 版本 |
| `catalogHash` | string/null | legacy v2 catalog SHA-256 |
| `catalogAvailable` | bool | legacy v2 catalog 是否可用 |
| `runtime` | string | 附加字段，固定 `wincontrolbar-hub-native` |
| `runtimeVersion` | string | 附加字段，Hub 版本 |

`bridge.json` 在 `--no-bridge` 未开启时写出；`bridgeToken` 为独立随机 64 hex：

```json
{
  "proto": 2,
  "api": 2,
  "hubInstanceId": "0123456789abcdef0123456789abcdef",
  "host": "127.0.0.1",
  "port": 8766,
  "bridgeToken": "<64-lower-hex>",
  "schemaVersion": 2,
  "catalogVersion": "2026.12.27.1",
  "catalogHash": "<64-lower-hex or null>"
}
```

注意：`schemaVersion/catalogVersion/catalogHash` 与 `hub.json` 一样指 legacy v2 catalog；v4 Hook 只读取 `bridge.json` 的 `bridgeToken`，v4 Hook 的 `hub.json` 读取 `port/readToken/hubInstanceId`。发现的兼容核对：

- `wcb.v4.Hub.discover(path, verify=True)` 读取 `api==2`、`url`、`token`、`hubInstanceId`、可选 `port` 与 url 一致；随后用 `token` 请求 `GET /v4/catalog`（因此 catalog 允许 Provider 写 token 只读访问）。
- `wcb.v2`/legacy bridge 读取 `host/port/bridgeToken/hubInstanceId/proto/api/...`。
- 不得删除/改名上述任何现有字段；`manageToken/runtime/runtimeVersion` 只是追加。

**写出、权限、清理**：

- 仅在 HTTP 监听成功、bridge 决定完成（或 disabled）后原子写 `hub.json`；如果 bridge 启用，先写 `bridge.json` 再写 `hub.json`（避免发现指向不存在的 token）。写临时文件同目录、`Flush(true)`、再原子替换（`File.Move(tmp, final, overwrite:true)` 或 `File.Replace`）；发现文件 ≤64 KiB。
- 状态目录、`hub.json`、`bridge.json`、`hub.lock`、`deployments.json`（及临时文件）的 ACL：断开继承，仅当前用户 SID 完全控制（Windows ACL `SetAccessRuleProtection(true, false)` 并只保留当前用户；不得给 `Everyone`/`Users`/`Authenticated Users`）。非 Windows 测试或无法设置 ACL 时必须失败关闭，不降级为默认共享权限。POSIX 端口使用 `0600` 文件/`0700` 目录。
- 优雅停止时仅删除仍属本进程 `hubInstanceId` 的 `hub.json`/`bridge.json`，再释放锁；绝不删除继任实例的发现文件。非正常退出可留下旧发现文件。

### 2.5 日志

- 默认 `<state-dir>\hub.log`；约 1 MiB 轮转到 `.1`；`--no-log-file` 禁用文件日志。
- 只记录时间、事件名、路由路径（去 query）、方法、状态码、耗时、计数等；**绝不记录** `Authorization`、`X-WCB-Bridge-Token`、`token`/`readToken`/`manageToken`/`bridgeToken` 值、请求/响应体、Provider 事件内容或秘密 query。错误/异常文本也要先按全部 token 值替换为 `[redacted]`。
- 访问日志的路径不得包含凭据；错误响应不回显内部异常栈、绝对路径或 token。

---

## 3. HTTP 基础与认证

### 3.1 通用规则

- 监听 `http://127.0.0.1:<port>`；HTTP/1.1 或 HTTP/1.0 请求；不支持 TLS（本机回环明文，凭据文件 ACL 保护）。
- 请求必须带 `Host: 127.0.0.1:<port>`（缺失/不匹配 -> `403 invalid_host`）；任何带 `Origin` 头的请求 -> `403 origin_forbidden`；响应无 CORS 头。
- 响应统一 `Content-Type: application/json; charset=utf-8`、`Cache-Control: no-store`、`X-Content-Type-Options: nosniff`；不跟随/不发出重定向。
- 错误形状统一为：

```json
{"error":{"code":"<stable_code>","message":"<human text>","path":"$.optional","limit":16}}
```

`message` 不是稳定契约；`code`、HTTP 状态、可选 `path` 与表中列出的附加字段是稳定契约。
- 请求体（含部署请求）硬上限 `262144` 字节（256 KiB）；`Content-Length` 缺失 -> `411 length_required`；非法/负 `Content-Length` -> `400 bad_request`；超限 -> `413 payload_too_large`；不支持 chunked（可拒绝 `411 length_required` 或 `400 bad_request`）。
- 需要 JSON 体的路由必须 `Content-Type: application/json`（允许 `; charset=utf-8` 等参数），否则 `415 unsupported_media_type`。
- 对 `/v4/*` 与 `/control/v1/*` 的 JSON 体使用严格解析（§3.3）：错误码 `invalid_json`、`duplicate_key`、`non_finite_number`、`too_deep` 均为 `422`，`payload_too_large` 为 `413`；`ControlV4Validator` 的模型错误为 `422`（`frame_too_large` 为 `413`）。Legacy `/v2/*` 写路由沿用 Python：`invalid_json` 为 `400`。
- 允许的方法与实际路由不匹配时返回 `405 method_not_allowed` 并带 `Allow`（未知路径 `404 not_found`）。已存在路由的一般顺序：匹配 path -> 认证/角色（401/403）-> 方法校验（405）-> 请求体/限额 -> 业务。为保持 Python 现有行为，`/v4/catalog`、`/v4/snapshot`、`/v4/bridge/events` 的**非允许方法先返回 405**（先于认证）；Provider `/v4/providers/{id}/publish` 例外地由 §5.4 固定为认证后任何方法均 403。

### 3.2 认证

- Bearer 头格式严格 `Authorization: Bearer <token>`（大小写敏感 scheme 接受标准 `Bearer`；token 精确匹配、常数时间比较）。
- 未带/格式错误/不认识的 token -> `401 unauthorized`。
- 识别为另一角色（例如把 `readToken` 用于 Provider 写路由，或把 Provider `token`/`readToken` 用于 `/control/v1`，或把 `manageToken` 用于 `/v4/*`）-> `403 token_role_forbidden`。
- Bridge 事件入口只认 `X-WCB-Bridge-Token: <bridgeToken>`；其他头/凭据一律不认。
- 任何路由都不得因为 token 在另一个角色中有效而放行；`/v4/providers/{id}/publish` 使用有效 Provider 写 token 时返回 `403 provider_publish_forbidden`（见 §6.4）。

### 3.3 严格 JSON 门（`StrictJson`）

本仓库基础已实现 `WinControlBar.Hub.Core.Json.StrictJson.Parse/Validate`；后续 HTTP 层必须复用它：

- raw bytes 必须严格 UTF-8（无效字节 -> `invalid_json`），拒绝 BOM（首字符 U+FEFF -> `invalid_json`）。
- RFC 8259 语法；拒绝注释、尾随逗号、单引号、前导零、未转义控制字符、尾随数据；缺失/空体 -> `invalid_json`。
- 非有限数字 token `NaN`、`Infinity`、`-Infinity` -> `non_finite_number`。
- 对象重复键在**每一层**拒绝（含 `"\u0061"` 与 `"a"` 等价转义后的重复）-> `duplicate_key`。
- 最大嵌套深度与 `ControlV4Validator` 一致（根深度 0，深度 >16 -> `too_deep`）。
- 最大字节数由调用方传入；HTTP 体默认 256 KiB，catalog 128 KiB，发现文件 64 KiB。
- 通过严格门后再交给闭集字段/模型校验；未知字段、缺失字段、类型错误等不能靠忽略字段继续执行。

### 3.4 资源上限

| 项 | 上限 / 规则 |
|---|---|
| HTTP 请求体 | 262144 bytes |
| 并发 HTTP 连接 | 64；超出直接 `503 service_unavailable`（不进入业务） |
| v4 catalog 输入 | 128 KiB、depth≤16、primitives≤128、templates≤64、slots/template≤5；只能收窄编译能力 |
| 注册 Provider | 32（进行中的注册/在线资格）；`provider_limit` |
| active deployments / snapshot providers | ≤32 个不同 `providerId`；`provider_limit` |
| 每个部署 groups | 1..16；总 active groups ≤64；`too_many_groups` |
| 每 group items | 1..5；validator 限制 |
| 模型/部署 blueprint 帧 | 256 KiB（请求体上限同时约束） |
| Provider 事件队列 | 每个 Provider 的事件队列 + 所有 slider lane 合计 ≤1024；满 -> `429 event_queue_full`，不消耗 opId/不改状态/seq/pending |
| seen opId LRU | 每个 Provider 4096；超过淘汰最旧，重放仍须在保留窗口内拒绝 |
| pending 超时 | 10 秒；sweeper 约每 250 ms tick；超时清除 pending/preview，不自动重试 |
| deployment revisions | 每个 `deploymentId` 最多保留 32 个修订（含当前；超出淘汰最旧非当前）；槽位最多 64（含 retired）；保留历史之外的 rollback -> `404 unknown_revision` |
| snapshot | 编码后 ≤256 KiB；确定性截断，`truncated=true`；见 §7 |
| `/control/v1` 非状态响应 | 每条记录 ≤256 KiB（一个 blueprint 已受请求体限制）；列表最多 32 active |

---

## 4. App 管理 API：`/control/v1/*`

前提：只有 `manageToken` 可访问；其他 token -> `403 token_role_forbidden`（缺失/未知 -> `401 unauthorized`）。请求/响应均为 `application/json`。响应 record 中的 token 永不出现在这里。  
**管理 API 不提供运行时配置修改**：端口、状态目录、catalog、日志、legacy 开关只能通过进程启动参数设置。App 用 `GET status` 读取状态，用 OS 进程句柄（`hub.json.pid`）启动/停止 Hub，不通过 HTTP 让 Hub 自重启。

### 4.1 `GET /control/v1/status`

成功 `200`，无 secrets。示例：

```json
{
  "ok": true,
  "name": "wincontrolbar-hub-native",
  "runtime": "csharp",
  "runtimeVersion": "0.1.0",
  "runtimeApiVersion": 1,
  "hubInstanceId": "0123456789abcdef0123456789abcdef",
  "pid": 12345,
  "startedAt": 1766966400.125,
  "uptimeSec": 12.345,
  "stateDir": "C:\\Users\\user\\AppData\\Local\\WinControlBarDeck\\v2",
  "port": 8765,
  "leaseTtlSec": 6.0,
  "legacyProviderPublish": false,
  "bridge": { "enabled": true, "port": 8766, "hookConnected": false },
  "hook": { "enabled": true, "injected": false, "targetPid": null, "lastError": null },
  "deployments": { "active": 1, "retired": 0, "revisionsRetained": 3 },
  "providers": [
    { "id": "fan.provider", "online": true, "registered": true, "leaseEpoch": 3, "leaseExpiresAt": 1766966412.3 }
  ],
  "catalog": {
    "v4Available": true,
    "v4Version": "2026.12.27.1",
    "v4Hash": "<64-lower-hex>",
    "legacyAvailable": false
  }
}
```

- `providers` 为“已注册 Provider ∪ active deployments 绑定的 Provider”，按 `id` 排列；未注册的部署 Provider：`online:false, registered:false, leaseEpoch:null, leaseExpiresAt:null`。`leaseExpiresAt` 为 Unix epoch 秒（online 且注册时）或 `null`。
- `bridge.enabled=false` 时 `port:0, hookConnected:false`；`hook` 在基础阶段/`--no-hook` 下 `enabled:false, injected:false, targetPid:null, lastError:null`。
- 不包含任何 token、Authorization、bridgeToken、请求体、文件凭据或内部堆栈。

### 4.2 部署对象（闭集）

一个 deployment 是 **provider-scoped 的不可变已批准 blueprint**。多个 active deployments 各自绑定不同 `providerId`，共同组成可见 snapshot；不在一个部署里混合多个 Provider。

**不可变 record 响应形状**：

```json
{
  "deploymentId": "fan-controls",
  "revision": 2,
  "status": "active",
  "approvedAt": "2026-12-28T12:00:00Z",
  "approvedBy": "local-operator",
  "digest": "<64-lower-hex>",
  "activatedAt": 1766966400.125,
  "rollbackOf": 1,
  "blueprint": {
    "provider": { "id": "fan.provider", "title": "Fan Controls", "order": 100 },
    "groups": [
      {
        "id": "power",
        "title": "Power",
        "template": "v4.action_tile",
        "items": [
          {
            "id": "toggle",
            "slot": "action",
            "kind": "v4.button",
            "stateRev": 0,
            "props": { "label": "Power", "glyph": "\ue713" }
          }
        ]
      }
    ]
  }
}
```

闭集与约束：

| 字段 | 约束 |
|---|---|
| `deploymentId` | `\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z`（1..64，路径安全）；记录创建后不可改 |
| `revision` | 整数 `1..2^63-1`；每次 upgrade/rollback 递增；不可原地改内容 |
| `status` | 仅 `"active"` 或 `"retired"`（当前槽状态；历史修订读取时也反映当前槽状态） |
| `approvedAt` | 必填 string，RFC3339 **UTC** 格式：`YYYY-MM-DDTHH:MM:SS[.1..7 fractional]Z`；仅作 App 审批声明/审计，不是 Hub 鉴权依据 |
| `approvedBy` | 可选 string，1..128 Unicode scalar，单行纯文本，无控制/Bidi；响应中省略该字段当且仅当未提供 |
| `digest` | `revision` 的 SHA-256 小写 hex；覆盖不可变字段 `deploymentId, revision, approvedAt, approvedBy(若有), blueprint` 的规范紧凑 JSON（UTF-8、无空白、对象键按序数排序，数字取已验证值）；不含 `status/activatedAt/rollbackOf`。v1 不把 digest 用作 CAS 输入，仅审计/幂等识别；任何不可变字段变化必须改变 digest |
| `activatedAt` | Hub 接收该修订成为 current 时的 Unix epoch 秒（number）；回滚产生的新修订取当前时间 |
| `rollbackOf` | 仅 rollback 产生的新修订存在：目标历史 `revision`（正整数）；其他响应省略 |
| `blueprint` | 闭集对象，仅 `provider`,`groups` |
| `blueprint.provider` | 闭集 `id,title,order`；`id` 匹配 `^[a-z0-9][a-z0-9._-]{0,47}$`；`title` 1..64 scalar 单行纯文本；`order` 整数 `-1000..1000` |
| `blueprint.groups` | 数组 1..16；每项是 Control Model v4 的完整 group（闭集 `id,title,template,items`，经共享 `ControlV4Validator.ValidateGroup`）；group id 在本部署内唯一；每项 template/kind 必须在有效 v4 catalog 内 |
| 初始 state | group item 的 `stateRev`（≥0 的 64-bit 整数）和可选 `ackOpId` 按 v4 模型合法即可；部署激活时成为该项初始权威状态，pending 为空，不伪造 ack |

不在 record 里的请求字段：`baseRevision` 仅出现在 `PUT`/rollback/retire 请求中。

首次部署/升级请求体（`PUT /control/v1/deployments/{deploymentId}`）闭集：

```json
{
  "deploymentId": "fan-controls",
  "revision": 2,
  "baseRevision": 1,
  "approvedAt": "2026-12-28T12:00:00Z",
  "approvedBy": "local-operator",
  "blueprint": { "provider": { "id": "fan.provider", "title": "Fan Controls", "order": 100 }, "groups": [] }
}
```

- 必填：`deploymentId,revision,baseRevision,approvedAt,blueprint`；可选：`approvedBy`；**未知字段 -> `422 unknown_field`**。
- `deploymentId` 必须等于路径参数，否则 `422 deployment_id_mismatch`（`path="$.deploymentId"`）。
- 请求必须满足 `revision == baseRevision + 1`；`baseRevision` 为 `0..2^63-1`，`revision` 为 `1..2^63-1`；序列不一致 -> `422 invalid_revision`（`path="$.revision"`）。
- Host 校验、严格 JSON、v4 模型校验、catalog 能力检查、全部业务 CAS/冲突检查都在任何内存/磁盘激活之前完成。

### 4.3 `PUT /control/v1/deployments/{deploymentId}` — 部署/升级

- 201：该 `deploymentId` 槽位首次部署成功（`revision=1, baseRevision=0`）。
- 200：active 槽位按 CAS 升级到下一 revision 成功。
- 响应：`{"ok":true,"deployment":{...record...}}`。

**CAS 与槽位规则**（同一 Hub 进程内互斥执行；先持久化成功再激活内存态）：

1. 槽位不存在：要求 `baseRevision=0, revision=1`；否则 `409 revision_conflict`，附加 `currentRevision: 0`。创建 active 槽位。
2. 槽位 active：要求 `baseRevision == currentRevision` 且 `revision == currentRevision+1`；否则 `409 revision_conflict`，附加 `currentRevision`。不提供隐式重复提交幂等（网络重试先 GET 确认；错误提交不会改状态）。
3. 槽位 retired：`409 deployment_retired`；本 v1 不允许复活已 retired 的 `deploymentId`，重新部署请用新 id（旧槽位仅供 GET/审计）。
4. `providerId` 已被另一个 active 槽位绑定 -> `409 provider_deployment_conflict`，附加 `providerId`、`deploymentId`。
5. 激活后总 active deployments（即不同 provider）超过 32 -> `422 provider_limit`（`limit:32`）；总 active groups 超过 64 -> `422 too_many_groups`（`limit:64`）。只统计 active，retired 不计入。
6. 槽位创建数超过 64（含 retired）-> `422 deployment_limit`（`limit:64`）；同一槽位历史超过 32 条时淘汰最旧的非当前修订。
7. 持久化失败 -> `500 deployment_store_failed`，不得激活内存态、不得改变 snapshot/seq。

**成功激活的运行时效果**：

- snapshot provider/group/item 从新 record 的 blueprint 重建；Provider 标题、顺序、分组、静态 props 全部取部署记录。
- 该 `providerId` 的所有 group tracker 重置为 blueprint 初始状态；pending/preview、slider lane、该 Provider 的待取事件队列清空（部署升级可能删除 group/item，旧事件失效）；`leaseEpoch`/在线状态不变（租约仅在注册/online/过期时变化）。若升级/回滚把槽位从旧 `providerId` 改绑到新 `providerId`，**旧 Provider 与新 Provider 的运行时 tracker/pending/lane/事件队列都清空**（旧 Provider 不再拥有这些组，新 Provider 从 blueprint 初始状态开始）。
- 若 Provider 尚未注册：snapshot 暴露其组且 `online:false`；Provider 注册后变为在线。
- 若 Provider 已注册且租约有效：snapshot 暴露组且 `online:true`。
- `snapshotSeq` 递增；记录写入持久化存储后回 201/200。

### 4.4 `GET /control/v1/deployments` 与 `GET /control/v1/deployments/{deploymentId}`

- `GET /control/v1/deployments`：200 `{"deployments":[...records...]}`，仅 **active** 槽位的当前修订，按 `(blueprint.provider.order, blueprint.provider.id, deploymentId)` 升序。无 active 时为空数组。
- `GET /control/v1/deployments/{deploymentId}`：200 `{"deployment":record}`，返回当前修订（active 或 retired 均可）；槽位从未存在 -> `404 unknown_deployment`。
- 可选查询 `?revision=N`（仅一个、正整数，否则 `400 bad_request` 或 `422 invalid_revision`）：返回该槽位保留的历史修订 N；不存在/已淘汰 -> `404 unknown_revision`。record 的 `status` 仍反映当前槽位状态。
- 其他查询参数 -> `400 bad_request`。

### 4.5 `POST /control/v1/deployments/{deploymentId}/rollback`

请求闭集：`{"baseRevision": <int>, "toRevision": <int>}`；两者必填、1..2^63-1、`toRevision != baseRevision`（否则 `422 invalid_revision`），未知字段 `unknown_field`。

- 槽位不存在 -> `404 unknown_deployment`；槽位 retired -> `409 deployment_retired`。
- `baseRevision != currentRevision` -> `409 revision_conflict` 附加 `currentRevision`。
- `toRevision` 不在该槽位保留历史中 -> `404 unknown_revision`。
- 校验历史修订的 blueprint 在当前 catalog 下仍合法；若 catalog 已收窄导致其非法 -> `422 unknown_template`/`unknown_primitive`，不激活。
- 回滚同样检查 provider 冲突（历史修订可能绑定不同 provider）与 active 限额；冲突码同 §4.3。
- 成功：创建新 revision = current+1，`blueprint/approvedAt/approvedBy` 复制目标历史修订，`rollbackOf=toRevision`，`digest` 对新 record 不可变字段计算，`activatedAt` 为当前时间；200 `{"ok":true,"deployment":record}`；运行时效果同 §4.3 激活（重置该 Provider 的 tracker/pending/队列，snapshotSeq 递增）。

### 4.6 `POST /control/v1/deployments/{deploymentId}/retire`

请求闭集：`{"baseRevision": <int>}`；必填、1..2^63-1；未知字段 `unknown_field`。

- 槽位不存在 -> `404 unknown_deployment`；已 retired -> `409 deployment_retired`；`baseRevision != currentRevision` -> `409 revision_conflict` 附加 `currentRevision`。
- 成功：当前槽位 `status="retired"`（当前 revision 保留，历史保留；`deploymentId` 永不再 active）；释放 `providerId` 绑定；清空该 Provider 的 tracker/pending/lanes/events；从 snapshot 移除其 provider/groups；snapshotSeq 递增；200 `{"ok":true,"deployment":record}`。

---

## 5. Provider 运行时 API：`/v4/providers/{providerId}/*`

Provider 使用 `hub.json.token` 作为 `Authorization: Bearer`。`providerId` 必须匹配 `^[a-z0-9][a-z0-9._-]{0,47}$`，否则 `422 invalid_provider_id`。所有写路由可选请求头 `X-WCB-Epoch`（非负十进制整数；格式错 `422 invalid_epoch`，与当前 `leaseEpoch` 不等 -> `409 superseded` 附加 `leaseEpoch`）；普通 SDK 不发送该头。

Provider API **永不改变 blueprint**；Provider 的注册/在线/状态/事件只影响 Provider 注册表、租约和当前激活 item 的运行时状态。没有 active deployment 绑定的 Group/Item 不存在于 Provider 可操作面。

### 5.1 注册与租约

`POST /v4/providers/{providerId}/register`

- 请求体可为空（Content-Length 0）或严格 JSON 对象 `{}`。**任何字段**（包括旧 SDK 可能发送的 `title`,`order`）-> `422 provider_metadata_forbidden`（`path="$.<field>"`，message 指出 App 拥有标题/顺序）。不应用任何元数据修改。
- 成功：返回 `ok:true, provider, online:true, created:<bool>, snapshotSeq, leaseEpoch, leaseTtlSec, leaseExpiresAt`；新注册 `201`，已存在 `200`。**不返回 `title`/`order`**。
- 新 Provider：`leaseEpoch=1`（若之前有 retired epoch 记录则沿用“已退休 epoch +1”），`online=true`，`lastSeen=now`；已注册数量达到 32 -> `422 provider_limit`（`limit:32`）。
- 已存在且 online（未过期）：仅刷新 `lastSeen`，`leaseEpoch` 不变。
- 已存在但 offline/租约过期：授予新租约 `leaseEpoch += 1`，清 pending/preview/lane/事件队列，`online=true`，刷新 `lastSeen`。
- 租约过期检查是惰性的（任意调用时先按 `now > lastSeen + leaseTtlSec` 过期）并由 tick 后台执行；惰性发现过期后首次 authorize 返回 `409 lease_expired`，显式 offline 时 `409 provider_offline`。

`POST /v4/providers/{providerId}/online`

- 请求闭集：`{"online": <bool>}`；缺/多字段/非 bool -> 422 标准字段错误。
- 未注册 -> `404 unknown_provider`。
- 响应：`ok:true, provider, online, changed, snapshotSeq, leaseEpoch, leaseTtlSec, leaseExpiresAt`。
- `online:false`：在线 -> 置 offline、清 pending/previews/lane/事件队列、`leaseExpiresAt:null`；已 offline -> `changed:false`、保持 offline。`online:true`：已 online 未过期仅刷新 `lastSeen`、同 epoch；offline/过期则 `leaseEpoch += 1`、清队列/pending、`online:true`、刷新。
- 过期规则、epoch fencing 与 Python `ControlV4Runtime` 一致。

### 5.2 拉取事件

`GET /v4/providers/{providerId}/events[?after=N]`

- 要求 Provider 已注册且有 live lease（否则 404/409 现有语义）；`after` 可选非负整数，其他 -> `422 invalid_after` / `400 bad_request`。
- 只返回该 Provider 的事件队列 + 所有 slider lane 中按全局 `seq` 升序合并的信封；drain（取走即清空队列与 lanes）语义；`after` 只保留 `seq > after`，但同样清空已排队项（同 Python `poll_provider_events(drain=True)`）。
- 响应：`{"events":[{"seq":<int>,"provider":"<id>","ts":<unix seconds number>,"event":{...}}],"cursor":<last seq or after/null>,"leaseEpoch":<int>,"leaseTtlSec":<number>,"leaseExpiresAt":<number>}`。
- 信封 `event` 为 v4 标准事件（§6.2）；`change` 仅预览、`commit` 永不丢；slider lane 合并规则沿用 `SliderEventLane`（同 gesture 连续 `change` 后者覆盖前者；`commit` 移除自身 gesture 已排队 `change` 并追加，不能被后续 `change` 覆盖或重排）。
- 拉取刷新 `lastSeen`；Provider 为唯一消费者。

### 5.3 状态补丁

`POST /v4/providers/{providerId}/patch/{groupId}`

请求体是完整 v4 item（闭集 `id,slot,kind,stateRev,ackOpId?,props`），必须通过 `ControlV4Validator.ValidateItem`，且：

1. Provider 必须已注册且有 live lease（`404 unknown_provider` / `409 provider_offline` / `409 lease_expired` / `409 superseded`；这些先于组/体校验的优先级与 Python `patch_item` 一致：先 authorize，再解析/校验 body）。
2. 该 `groupId` 必须属于**当前 active deployment 且绑定此 Provider**；否则 `404 group_not_deployed`（即使 body 无效也先按 authorize→group 顺序；若 group 不存在/未部署不解析 schema）。若组存在、item `id` 不在部署该组 -> `404 unknown_item`。
3. schema 校验通过后与部署基线比较：
   - `slot` 与现有 item 不同 -> `409 slot_changed`；
   - `kind` 不同 -> `409 kind_changed`；
   - **任何静态 prop** 的增/删/改（与部署 blueprint 中该 item 的 props 比较，包括 `visible`、`label`、`glyph`、`tone`、`size`、`variant`、`automationName`、`typography`、`maxLines`、`min/max/step/unit/showValue`、`mode`、`moreGlyph`、`moreEnabled`、`width/grow` 等非白名单字段）-> `422 state_field_forbidden`，`path="$.props.<field>"`，附加 `field`。若请求省略基线中的静态 prop 或多出静态 prop 同样拒绝。
   - **禁止通过 patch 改变 group 结构/模板/Provider 元数据**；这些字段不属 item endpoint，未知字段按 `unknown_field` 拒绝；新增/删除 group 只能通过 App 部署 API（或永久禁止的 publish 路径）。

**运行时状态白名单（精确、按 kind 交集）**：

| kind | Provider 可改的 `props` 字段 |
|---|---|
| `v4.button` | `enabled`, `status`, `statusText`, `errorCode`（button 无 `busy`） |
| `v4.state_button` | `enabled`, `busy`, `checked`, `status`, `statusText`, `errorCode` |
| `v4.split_state_button` | `enabled`, `busy`, `checked`, `status`, `statusText`, `errorCode` |
| `v4.slider` | `enabled`, `busy`, `value`, `status`, `statusText`, `errorCode` |
| `v4.slider_trailing_button` | `enabled`, `checked`（仅 `mode=="toggle"` 时合法）, `status`, `statusText`, `errorCode` |
| `v4.text` | `text`（运行时显示文本） |
| `v4.icon` | **无**（所有 props 静态） |
| `v4.spacer` | **无**（所有 props 静态） |

`visible` 不在任何白名单内（静态，App 所有）；`automationName`、颜色/tone、字体、layout/min/max/step、mode、moreEnabled 等均静态。`checked/value/text` 的状态语义必须仍满足 v4 类型/枚举/量化规则（例如 slider value 在 `[min,max]` 且按 step 量化、text 仍受文本约束）；schema 先由共享 validator 校验。Provider 提交完整 item 时应保留所有静态 props（从 snapshot 读取当前 item 后只改白名单字段、`stateRev` 与可选 `ackOpId`）。

**`stateRev` / `ackOpId` 与响应**（沿用 ADR 0004 与 Python AuthorityTracker）：

- 当前权威 `stateRev` 为 R：
  - `stateRev < R`：HTTP `409`，body 为与成功同形状的 `ok:false, applied:false, result:"stale", provider, groupId, itemId, stateRev:R, acked:false, item:<当前权威>, pending:<当前 pending或null>, snapshotSeq, lease...`（SDK 映射为 `RevisionConflictError`/`stale_revision`；不改变任何状态，不消费 ack）。普通错误信封不用于 stale。
  - `stateRev == R`：幂等重复，HTTP `200`，`ok:true, applied:false, result:"duplicate"`，保留当前权威 item 完整不变（即使 body 内容不同，也不能改状态/清 pending），`stateRev:R`。静态字段检查仍先执行（见第 3 步），静态被改是该 `422 state_field_forbidden` 而非 duplicate。
  - `stateRev > R`：保存该完整 item 为新权威；若存在 pending 且 `ackOpId == pending.opId` -> `result:"acked"`、`acked:true`、清 pending（即使本 patch 同时使 item 非交互，ack 优先）；否则若新 item 非交互（`visible=false`/`enabled=false`/`busy=true`/`status="offline"`）-> `result:"invalidated"`、清 pending 与该 item 的 slider lane；否则 `result:"accepted"`（无 pending）或 `"updated_pending"`（保留 pending）。`applied:true`；`ackOpId` 不匹配 pending 时仍按普通协议字段保存/转发，但不清 pending。
- 成功/重复/stale 响应均含 `ok, applied, result, provider, groupId, itemId, stateRev, acked, item, pending, snapshotSeq, leaseEpoch, leaseTtlSec, leaseExpiresAt`；`pending` 为 `null` 或 `{opId,type,desired,deadline}`。
- 该路径是唯一能回显 ack 的地方；不提供独立 ack 接口，不伪造 ack/pending。

错误优先级（实现/测试按此）：路由/认证/角色 -> Provider 存在/租约 authorize（404/409）-> `group_not_deployed`（404）-> 严格 JSON/schema 422/413 -> `unknown_item`（404）-> `slot_changed`/`kind_changed`（409）-> `state_field_forbidden`（422）-> stateRev/Authority 结果。

### 5.4 永久禁止 Provider 发布

`POST /v4/providers/{providerId}/publish`（以及该 path 的任何 HTTP method）

- 使用有效 Provider 凭证也必须返回 **`403 provider_publish_forbidden`**，固定错误形状，**无论**请求体、HTTP method、Provider 是否注册、`--legacy-provider-publish` 是否开启、是否存在部署；不得解析/修改任何 group，不查 provider 是否存在（先认证，后直接拒绝）。
- 该路径既不能创建也不能替换/删除 group/template/item；SDK `publish_group` 未来清理/标记禁用（本任务不改 SDK）。任何变体路径（如末尾斜线、不同 HTTP method）都不得绕过；未匹配的未知 `/v4/providers/...` 路径按 404；该 path 的所有方法统一 403 `provider_publish_forbidden`。

### 5.5 禁止 Provider 伪造 Renderer 事件入口

`POST /v4/providers/{providerId}/events`：Provider 写 token 不能在此注入事件；合法认证后返回 `403 provider_event_ingress_forbidden`（不得改状态/入队）。事件只能由 Hook bridge 凭据经 §6 进入；Provider 只用 `GET .../events` 拉取。

---

## 6. Hook bridge 事件入口：`/v4/bridge/events`

### 6.1 入口与认证

`POST /v4/bridge/events?provider={providerId}`

- 仅接受 `X-WCB-Bridge-Token: <bridgeToken>`；其他 auth -> `401 unauthorized`/`403 token_role_forbidden`；空/缺失/错误 -> `401 unauthorized`。
- Query 必须恰有一个非空 `provider`，否则 `400 bad_request`；Provider id 非法 -> `422 invalid_provider_id`；重复 query 参数/未知 query -> `400 bad_request`。
- `--no-bridge` 时 -> `403 bridge_disabled`。
- `Content-Type: application/json`；体是单个 v4 标准事件（见下），严格 JSON（§3.3）。

### 6.2 事件闭集（与 Control Model v4 §5 完全一致）

- `schemaVersion` 必须 `4`；`type` ∈ `click,toggle,more,change,commit`；`groupId,itemId` 为 v4 合法 id。
- `click`,`more`：`{schemaVersion,type,groupId,itemId,opId}`。
- `toggle`：`{schemaVersion,type,groupId,itemId,opId,value:<bool>}`（目标值）。
- `change`：`{schemaVersion,type,groupId,itemId,gestureId,value:<number>}`（无 `opId`）。
- `commit`：`{schemaVersion,type,groupId,itemId,gestureId,opId,value:<number>}`。
- `opId`/`gestureId` 匹配 `^[A-Za-z0-9:_.-]{1,64}$`；未知字段/缺失字段/错误类型/越界数值由共享 validator 与 authority 拒绝。

### 6.3 处理顺序与入队语义

1. 认证 / query / bridge enabled -> 严格 JSON + v4 event schema（422/413）-> Provider 必须已注册且有 live lease（`404 unknown_provider`/`409 provider_offline`/`409 lease_expired`；入口不刷新 `lastSeen`）-> group 属于该 Provider 当前 active deployment（否则 `404 group_not_deployed`）-> item 存在（否则 `404 unknown_item`）。
2. 幂等/重放：`opId` 必填事件（click/toggle/more/commit）若已在 Provider 的 seen LRU 中 -> `409 replay`（附加 `opId`）；被拒绝的事件不消耗 opId；接受后记录，LRU 4096。
3. 队列满：Provider 的 events + 所有 slider lanes ≥1024 -> `429 event_queue_full`（`limit:1024`，可带 `Retry-After: 1`）；先于任何 pending/opId/seq 变更检查。
4. 状态/Authority 校验（沿用 Python `AuthorityTracker` 与 `SliderEventLane`）：
   - item 不可见 -> `not_visible`；`enabled=false` -> `disabled`；`busy=true` -> `busy`；`status="offline"` 或 Provider offline -> `offline`；已有 toggle/commit pending -> `pending`；不支持的 kind/type 组合 -> `unsupported_event`；toggle 目标与当前 checked 相同 -> `no_change`；slider 非数值/非有限/超 1e9 -> `invalid_number`；超范围 -> `value_out_of_range`；不按 step 量化 -> `not_quantized`；其他非法值 -> `invalid_value`。错误状态码：`invalid_number/value_out_of_range/not_quantized/invalid_value` -> 422，其余上述 authority 冲突 -> 409（未知 group/item 为 404）。
   - `toggle` 仅允许 `v4.state_button`、`v4.split_state_button`、`v4.slider_trailing_button(mode=toggle)`，创建该 item 的唯一 pending；`commit` 仅允许 `v4.slider`，创建/更新 pending；`click/more` ephemeral 不阻塞 Split 主/次区，`more` 需 `split_state_button` 且 `moreEnabled!=false`；`change` 仅 slider，读取当前合法范围/量化后入 slider lane；`commit` 入 lane 并移除同 gesture 已排队 `change`。
   - 事件 seq 为全局单调 `event_seq`（从 1 开始）；`change` 同 gesture 连续合并保留最新 `seq/ts`（信封合并），`commit` 不丢。
5. 成功 `200`：`{"ok":true,"accepted":true,"provider":"...","groupId":"...","itemId":"...","type":"...","seq":<int>,"event":{...}}`，若带 `opId` 则加 `opId`；`event` 是规范化后的标准事件。`toggle/commit` 引起 snapshot pending/权威状态变化时 `snapshotSeq` 递增；`click/more/change` 不改变 snapshot（预览由 Renderer 本地持有）。

### 6.4 Pending、ack、超时与失效

- pending 仅在 Hub 内存/AuthorityTracker 中；snapshot 的 item 带 `pending:{opId,type,desired,deadline}`（deadline 为 Hub 单调时钟秒，opaque number；Renderer 不跨 Hub 重启复用）。`deadline = now + 10.0`。
- 只有 Provider 的权威 patch（新 `stateRev` 且 `ackOpId` 匹配）清除 pending；值相等不会伪造 ack；`ackOpId` 匹配优先于 non-interactive invalidation。
- sweeper tick（约 250 ms）过期 lease（清 offline、pending、lanes、events 并 snapshotSeq 递增）；过期 pending（清 pending，不重试事件，snapshotSeq 递增）。`tick` 可返回 expired 列表用于日志/测试。
- Provider offline、lease 过期、注册/online 的新 epoch、部署升级/回滚/retire 都清理受影响 pending/preview/lane/events（见各节）。
- Provider 拉取事件仍需 live lease，并刷新 `lastSeen`；事件是 best-effort/at-most-once，不宣称可靠投递；真实硬件幂等由 Provider 负责。

---

## 7. 只读 v4 API 与快照兼容

### 7.1 `GET /v4/catalog`

- 认证：`readToken` 或 Provider 写 `token`（兼容 `wcb.v4.Hub.discover(verify=True)`）；其他角色 -> 403 `token_role_forbidden`；都不是 -> 401。
- 返回有效 v4 catalog 文档本身（闭集 `schemaVersion:4,catalogVersion,primitives,templates`）；默认编译版本 `2026.12.27.1`；若配置了 `--v4-catalog-file` 且窄化，则只返回/接受该窄化集合。响应 ≤128 KiB；非 GET -> 405 `method_not_allowed`（Allow: GET）。
- `catalogHash`（状态/日志）为文档 canonical JSON（UTF-8、无空白、键按序数排序）的 SHA-256，与 Python 同构。

### 7.2 `GET /v4/snapshot[?provider={providerId}]`

- 认证：`readToken` 或 Provider 写 `token`（兼容 SDK `Provider.snapshot()`/`Hub.snapshot()`）；其他角色 -> `403 token_role_forbidden`；都不是 -> 401。非 GET -> 405（Allow: GET）。未知 query 参数/多值 -> `400 bad_request`。
- 返回 **严格闭集** 的 v4 snapshot（现有 Hook `parse_snapshot_v4` 要求顶层/对象闭集，不得加 deployment/token 等字段）：

```json
{
  "schemaVersion": 4,
  "seq": 12,
  "providers": [
    {
      "id": "fan.provider",
      "title": "Fan Controls",
      "order": 100,
      "online": true,
      "groups": [
        {
          "id": "power",
          "title": "Power",
          "template": "v4.action_tile",
          "items": [
            {
              "id": "toggle",
              "slot": "action",
              "kind": "v4.button",
              "stateRev": 0,
              "props": { "label": "Power", "glyph": "\ue713" }
            }
          ]
        }
      ]
    }
  ],
  "truncated": false
}
```

- 顶层闭集 `schemaVersion,seq,providers,truncated`；Provider 闭集 `id,title,order,online,groups`；Group 闭集 `id,title,template,items`；Item 闭集 `id,slot,kind,stateRev,ackOpId?,props,pending?`；Pending 闭集 `opId,type,desired,deadline`。
- `providers` 来源仅为 **active deployments**，按 `(blueprint.provider.order, blueprint.provider.id)` 升序；`title/order/id` 取部署 record，**不是** Provider 注册元数据。`providers` 数量≤32。
- `online`：该 providerId 已注册且租约有效（`true`）否则 `false`；未注册部署 Provider 仍显示组（blueprint 初始 item 状态），`online:false`。
- Groups/items 顺序：部署 blueprint 的数组顺序（group 内 item 按验证后顺序/部署顺序）；首次激活 item 为 blueprint 初始权威状态；之后由 Provider 合法 patch 更新。`pending` 只在该 item 有当前 toggle/commit pending 时出现。
- `seq` 为 Hub 全局 `snapshotSeq`（从 0 开始；任何可见状态变化递增：部署激活/回滚/retire、注册/online/lease 过期、应用权威 patch、ack/invalidated、pending 创建/超时、tick 引起的状态变化等；纯读/错误/被拒绝事件不递增；具体增量步骤可确定性测试）。
- `?provider={id}` 仅返回该 Provider（仍保持顶层形状）；该 id 不是任何 active deployment 的 provider -> `404 unknown_provider`（仅注册未部署也 404）。
- 编码后若 >262144 bytes：设 `truncated=true`，按确定性规则先反复删除最后一个 Provider 的最后一个 group，仍超限再删除末尾 Provider；绝不改运行时状态/队列。正常限制下 active groups≤64 且帧≤256KiB 时不应截断业务合法部署；截断仅作为硬上限保护。

### 7.3 App 读兼容

- `V4HubClient` 只读 `hub.json` 的 `port`/`readToken`，GET `/v4/catalog` 与 `/v4/snapshot`；新字段不影响解析。
- Hook v4 poller 使用 `readToken` GET snapshot；事件 POST 只带 `X-WCB-Bridge-Token`；Hub 不要求 Hook 持有 Provider 写 token。Hook 轮询频率与 `--no-bridge` 关系遵循既有行为。

---

## 8. Legacy v2 兼容路由

Legacy v2 与 v4 状态/队列/snapshot 完全隔离（不读不写对方对象）。`--legacy-provider-publish` 默认 **false**；该开关不回退 v4 Provider 发布禁令。

### 8.1 只读/桥接（始终支持，受凭证控制）

| 方法/路径 | 认证 | 行为 |
|---|---|---|
| `GET /v2/health` | 无 | Python 同形 health JSON（`ok:true, name, api:2, catalogAvailable, schemaVersion/catalogVersion/catalogHash, catalogError?`） |
| `GET /v2/catalog` | `readToken` 或 Provider `token` | legacy v2 catalog（legacy 不可用 -> `503 catalog_unavailable`；非 GET -> `405 catalog_read_only`） |
| `GET /v2/app/snapshot` | `readToken` only | legacy v2 App 白名单投影 `schemaVersion:1,seq,capturedAt,hookConnected,catalog,leaseTtlSec,providers,rows,tiles,truncated`；≤~256 KiB；不混入 v4 |
| `GET /v2/snapshot` | Provider `token` only | legacy debug snapshot（含 `hookConnected,catalogAvailable`），不混入 v4 |
| legacy TCP proto2 bridge | `bridgeToken`（hello frame） | 与 Python `BridgeServer` 冻结线缆兼容；只发布 legacy snapshot/处理 legacy 事件；`--no-bridge` 时不监听/不写 bridge.json |

Legacy v2 catalog（默认 `catalogVersion 2026.12.29.1`）的每个模板声明 `frame: {mode:"row", heightDip}`；`flex` 模板额外声明 `justify: "start" | "space-between"`，并提供 `flex-fill`（space-between）模板。frame/justify 仅属于 catalog 模板：`GET /v2/catalog` 归一化文档保留它们，`GET /v2/snapshot`、`GET /v2/app/snapshot` 的 row/item 不新增高度或 justify 字段。布局器按 justify 生成共享几何（`row_no_room` / `row_fill_slider_not_allowed` 行级诊断见 `docs/API-v2.md`），细节与测试见 `docs/reviews/v4-legacy-rowframes-flexfill.md`。

### 8.2 Legacy Provider 写路由（默认全部禁止）

匹配 `/v2/providers/{pid}/(publish|state|heartbeat|events|retire)` 且使用有效 Provider `token`：

- `--legacy-provider-publish` **未开启**：**任何**这些路径/方法统一 `403 legacy_provider_publish_forbidden`，不修改 legacy 状态、不创建/替换 group，不解析 body。
- `--legacy-provider-publish` **开启**：冻结的 Python v2 语义（`docs/API-v2.md`/`src/deckhub2/state.py`）：`POST publish` 创建/替换 legacy 行/tiles；`POST state` 更新 `KERNEL_PATCH_FIELDS`；`POST heartbeat`/`retire` 租约；`GET events` 长轮询/拉取（带 `wait`）。具体字段/错误码沿 Python 行为，不在 v4 snapshot 出现，也不接受 v4 blueprint。
- `--legacy-provider-publish` 只能通过启动参数设定；`/control/v1` 不提供开关修改。legacy 写路由的返回形状/错误码为 legacy `ApiError`，不套用 v4 新错误码（除固定 gate `legacy_provider_publish_forbidden`）。

---

## 9. 生命周期：Hook 注入/看护、每用户自启、进程控制

### 9.1 Hook 注入/看护（后续模块；接口 `IHookSupervisor`）

- 目标：从 App `HookInjectorService` 迁移到 Hub；注入只有本地进程启动配置决定，**无 HTTP 端点可改变 Hook DLL 路径、目标进程或执行注入**。
- 目标进程：名为 `ShellHost` 的存活进程（取首个存活；与现有行为一致），目标周期约 1.5 秒检查一次；目标退出/消失后自动重新注入；保持 explorer 重启保护/状态上报（后续实现可参考现有 App 服务，不修改现有 App 源码）。
- 注入调用与常量（与现有实现一致）：`Windows.UI.Xaml.dll!InitializeXamlDiagnosticsEx("VisualDiagConnection1", (uint)targetPid, "", HookDllPath, CLSID C4B1A920-6E54-4B3D-9A1F-802411260001, DataDir)`；`HookDllPath` 默认 `<hub-exe-dir>\WinControlBar.Hook.dll` 或 `--hook-dll`；DataDir 使用现有 `%LOCALAPPDATA%\WinControlBar`。`HookDllPath` 必须是本地已存在文件，不从请求/管理 API 读取。
- `--no-hook` 禁用 supervisor；`HookSupervisorStatus`（`enabled,injected,targetPid,bridgeConnected,lastError`）映射到 status API 的 `hook`。注入失败/未找到目标只更新状态与脱敏日志，不崩溃 Hub。
- 阶段说明：当前基础提交仅提供 `IHookSupervisor`/状态模型；实际 P/Invoke/看护由后续 Hook 生命周期 agent 实现。

### 9.2 每用户登录自启（后续模块）

- 仅当前用户 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`，值名 **`WinControlBar.Hub`**（不要改写现有 App 的 `WinControlBar` 值）；类型 REG_SZ，命令形如 `"C:\path\WinControlBar.Hub.exe" --background`；若使用非默认状态目录，追加 `--state-dir "<path>"`。不使用 HKLM、计划任务 SYSTEM、Windows 服务或提权。
- 计划由 Hub 生命周期命令（例如 `WinControlBar.Hub.exe autostart install|remove|status`，后续实现）或安装器/App 调用完成；幂等安装/卸载；只写/删上述值，不碰其他 Run 项。基础提交不实现注册表写入。

### 9.3 App 对 Hub 进程的控制

- App 读取 `hub.json.pid` 获得 PID；启动用自身安装的 `WinControlBar.Hub.exe`（工作目录/参数可控）；停止用 OS 进程 API（先优雅关闭如 `CloseMainWindow`/Ctrl+C，超时再终止）。Hub 不提供 HTTP `stop/restart/config` 端点；不允许 HTTP 管理调用改变端口/state-dir/catalog/log/token。
- App 关闭不停止 Hub（若由 App 启动且需要保持常驻，Hub 进程不挂 Job 自动终止或由 Hub 自启；由 App 生命周期策略决定）。Hub 退出时按 §2.4 清理自身发现文件、持久化部署保持（不因退出删除 `deployments.json`）。

---

## 10. 错误码与 HTTP 状态表

通用（所有新路由；legacy v2 写保留其旧形状）：

| 状态 | code | 触发 |
|---|---|---|
| 400 | `bad_request` | 非法 query/Content-Length 等 |
| 411 | `length_required` | JSON 请求缺少 Content-Length |
| 413 | `payload_too_large` | HTTP 体 >262144；`frame_too_large` 为共享 validator 大帧（413） |
| 415 | `unsupported_media_type` | 非 application/json 的 JSON 体 |
| 401 | `unauthorized` | 缺失/未知/格式错误凭据 |
| 403 | `token_role_forbidden` | 有效但角色不符的凭据 |
| 403 | `invalid_host` / `origin_forbidden` | Host 非本机监听地址/带 Origin |
| 404 | `not_found` | 未知路由 |
| 405 | `method_not_allowed` | 路由不支持的方法（带 Allow） |
| 500 | `internal_error` | 未预期内部错误（不泄栈/秘密） |
| 503 | `service_unavailable` | 连接超额 |

控制面 `/control/v1`：

| 状态 | code | 触发 |
|---|---|---|
| 422 | `invalid_id` | deploymentId 格式非法 |
| 422 | `deployment_id_mismatch` | body 与 path deploymentId 不同 |
| 422 | `invalid_revision` | revision/base 不合法/非 base+1/rollback 同 revision |
| 422 | `invalid_timestamp` | approvedAt 非 UTC RFC3339 |
| 422 | `invalid_text` / `text_too_long` | approvedBy/Provider title 控制字符/超长 |
| 422 | `invalid_number` | order/整数范围/类型不符 |
| 422 | `missing_field` / `unknown_field` / `invalid_type` | 闭集字段错误 |
| 422 | `too_many_groups` | groups 非 1..16 或激活后总 active groups>64（extra `limit:64`） |
| 422 | `duplicate_id` | deployment 内重复 group id |
| 422 | `unknown_template` / `unknown_primitive` | 有效 catalog 不允许；共享 validator 的同类码/路径映射 |
| 422 | 其他 ControlV4 校验码 | `invalid_glyph/invalid_spacer/not_quantized/value_out_of_range/invalid_enum/unknown_slot/missing_slot/invalid_kind/...`，带映射后的 `path` |
| 404 | `unknown_deployment` | GET/rollback/retire 槽位不存在 |
| 404 | `unknown_revision` | GET?revision/rollback 目标不在保留历史 |
| 409 | `revision_conflict` | CAS baseRevision/revision 不匹配；extra `currentRevision` |
| 409 | `deployment_retired` | 对 retired 槽位 PUT/rollback/retire |
| 409 | `provider_deployment_conflict` | 同一 providerId 已被另一 active deployment 绑定；extra `providerId`,`deploymentId` |
| 422 | `deployment_limit` / `provider_limit` | 槽位>64 / active providers>32 |
| 500 | `deployment_store_failed` | 持久化失败（不激活） |

Provider `/v4/providers` 与 bridge：

| 状态 | code | 触发 |
|---|---|---|
| 422 | `invalid_provider_id` | path provider id 非法 |
| 422 | `provider_metadata_forbidden` | register 请求包含任何字段 |
| 422 | `invalid_epoch` | `X-WCB-Epoch` 非非负整数 |
| 422 | `provider_limit` | 已注册 Provider 达 32（extra `limit:32`） |
| 404 | `unknown_provider` | Provider 未注册（online/poll/patch/events/bridge 事件等） |
| 404 | `group_not_deployed` | group 不在该 Provider 当前 active deployment；patch/事件前置 |
| 404 | `unknown_item` | item id 不在已部署 group |
| 409 | `provider_offline` / `lease_expired` | Provider 离线/租约过期（extra `leaseEpoch`） |
| 409 | `superseded` | epoch fencing 不匹配（extra `leaseEpoch`） |
| 409 | `slot_changed` / `kind_changed` | patch 改 slot/kind |
| 422 | `state_field_forbidden` | patch 增删改任何静态 prop；extra `field` |
| 409 | `stale_revision`（patch stale 响应体 `result:"stale"`） | stateRev 小于当前；沿用 patch 非错误信封响应 |
| 409 | 其他 authority 冲突 | `replay`（extra `opId`）、`pending`、`not_visible`、`busy`、`offline`、`disabled`、`unsupported_event`、`no_change` |
| 422 | authority 数值/值错误 | `invalid_number`、`value_out_of_range`、`not_quantized`、`invalid_value` |
| 429 | `event_queue_full` | 队列≥1024（extra `limit:1024`，可带 `Retry-After: 1`） |
| 422 | `invalid_after` | events `after` 非非负整数 |
| 403 | `provider_publish_forbidden` | **任何**有效 Provider 凭证调用 publish |
| 403 | `provider_event_ingress_forbidden` | Provider 凭证 POST `/v4/providers/{id}/events` |
| 403 | `bridge_disabled` | `--no-bridge` 时访问 `/v4/bridge/events` |
| 403 | `legacy_provider_publish_forbidden` | 默认关闭时访问 legacy `/v2/providers/*` |

严格 JSON：`invalid_json`/`duplicate_key`/`non_finite_number`/`too_deep` 为 422（legacy v2 JSON 体 `invalid_json` 沿用 400）。`ControlV4Validator` 的 `frame_too_large` 为 413。

---

## 11. 验收向量（后续实现/测试 agent 必须覆盖）

### 11.1 发现/认证/安全

1. 新 Hub 启动写出 `hub.json`；`wcb.v4.Hub.discover(path, verify=True)` 成功（`api==2`, `url`/`port` 一致, `GET /v4/catalog` 用 `token` 通过，catalog `schemaVersion==4`）。
2. 现有 v4 Hook 发现字段（`port`、`readToken`、`hubInstanceId`）与 `bridge.json.bridgeToken` 解析通过；`hub.json` 不含缺失字段/null 异常；`url` 精确回环。
3. `hub.json`/`bridge.json` 权限仅当前用户；原子写（并发读取不出现半文件）；第二次启动同 state-dir 退出码 2 且不覆盖原发现；优雅停止不删继任文件。
4. 角色负向：缺/错 token 401；`readToken` 调 register/online/patch/poll/control -> 403 `token_role_forbidden`；Provider `token` 调 `/control/v1/status`/deploy -> 403；`manageToken` 调 `/v4/*`/`/v2/*` -> 403；`bridgeToken` 调其余 -> 403；所有 token 不出现在日志/status。
5. 非回环 Host/带 Origin 请求被 403；`--no-bridge` 无 `bridge.json` 且 bridge 事件 403 `bridge_disabled`。

### 11.2 部署/生命周期（App 控制面）

1. 首次 PUT `fan-controls rev1 base0` -> 201 active record；snapshot 立即暴露 `fan.provider` 的组（未注册时 `online:false`）；Provider register 后 snapshot `online:true`、组/静态字段来自部署，而不是 register。
2. 第二次 PUT `rev2 base1`（修改静态 label/title/order、增删 item 或加 group）-> 200；snapshot 仅显示 rev2，旧组/旧 item/pending 清除；`?revision=1` 取回不可变旧记录；旧 provider patch 对已删除 group/item 得 `group_not_deployed`/`unknown_item`。
3. CAS 负向：无槽位 base1/rev2 -> 409 `revision_conflict`（`currentRevision:0`）；active 槽位 base0/re1 或跳号或过期 base -> 409 带 currentRevision；不改变 snapshot/seq/持久化。PUT retired 槽位 -> 409 `deployment_retired`。
4. 两个 active 槽位绑定同一 providerId -> 409 `provider_deployment_conflict`；不同 providerId 可共存，按 order/id 排序出现在 snapshot；active 总数>32 或 groups 总数>64 拒绝且不部分激活。
5. rollback：rev1 -> rev2 -> rollback(base2,to1) 得 rev3 active，`rollbackOf:1`、blueprint 同 rev1；`base` 不匹配 409；未知历史 404 `unknown_revision`；retire 后不能 rollback/PUT；retire 清槽位/移除 snapshot 且释放 providerId，另一个槽位可重新绑定该 providerId（需在 retire 之后）。
6. 部署持久化：重启 Hub 后 active 记录恢复、snapshot 重组、item 回到 blueprint 初始状态/pending 空/队列空/seq 重置；损坏 `deployments.json` 不部分激活且不删除原文件；保存失败 500 `deployment_store_failed` 不激活、不 bump seq。
7. 闭集/校验：未知字段、重复键、缺字段、错误 revision 序列、`deploymentId` 不一致、非 UTC `approvedAt`、控制/Bidi 标题、非法 provider id/order、空组/>16 组、重复 group id、未知模板/原语/静态模板错误、窄化 catalog 拒绝均按 §10 返回且零状态变化。

### 11.3 Provider 权限与状态

1. Provider `register()`（body `{}`）成功并得到 lease；带 `title/order` 的 register（旧 SDK 构造）-> 422 `provider_metadata_forbidden`，不改变部署标题/顺序/组。
2. Provider 任何 `POST /v4/providers/{id}/publish`（合法/非法/空 body、注册/未注册、flag on/off）-> 403 `provider_publish_forbidden`，group/快照/seq/模板不变。
3. 已注册但未部署 Provider patch/事件 -> 404 `group_not_deployed`；部署存在但 group id 属于别的 Provider -> 404；未注册 patch -> 404 `unknown_provider`；offline/过期 -> 409 `provider_offline`/`lease_expired`；错误 epoch -> 409 `superseded`。
4. 每个 kind 的 state 白名单正向量：button（enabled/status/statusText/errorCode）、state_button/split（+busy/checked）、slider（+busy/value）、trailing（+checked）、text（text）成功并进 snapshot；修改 `visible,label,glyph,tone,size,variant,automationName,typography,maxLines,min,max,step,unit,showValue,mode,moreGlyph,moreEnabled,width,grow` 或增删静态 prop -> 422 `state_field_forbidden`（path+field），状态不变；icon/spacer 无状态可改；button 传 `busy` -> schema `unknown_field`；trailing click 带 checked -> schema `unknown_field`。
5. stateRev 语义：新 rev 应用；同 rev 重复（即便 body 不同/含 ack 不匹配）-> 200 `duplicate` 不改状态/pending；小 rev -> 409 stale 响应体（SDK 抛 `RevisionConflictError` 且 `current_state_rev` 正确）；`ackOpId` 匹配 pending 的新 patch 清 pending 并返回 `acked`；不匹配不伪造 ack；同 patch 新 rev 使 item 非交互且无 matching ack -> `invalidated`。
6. 事件端：有效 bridge token POST click/toggle/change/commit/more 被接受；Provider 写 token POST `/v4/providers/{id}/events` -> 403 `provider_event_ingress_forbidden`；错误 bridge token -> 401；`--no-bridge` -> 403；非法 event/schema -> 422 不消费 opId/不改 seq；replay -> 409；队列满 -> 429 且 pending/seq/opId 不变。
7. Slider lane：同 gesture 连续 change 合并、commit 后不被 change 覆盖、commit 保留顺序；poll drain/after/cursor/lease 字段与 SDK `poll_events`/`drain` 兼容。
8. pending 超时（可控 now/tick 测试）-> 清 pending、不自动重试、snapshotSeq 增加；Provider offline/epoch bump/部署激活清 pending/lane/events。

### 11.4 Legacy、Snapshot 与回归

1. 默认 flag off：`/v2/health`、`/v2/catalog`（read/write）、`/v2/app/snapshot`（仅 read）、`/v2/snapshot`（write）、proto2 bridge 读取可用；所有 `/v2/providers/*` 有效 write token 请求 -> 403 `legacy_provider_publish_forbidden`；v4 snapshot 无 legacy 数据。
2. 显式 `--legacy-provider-publish`：legacy publish/state/heartbeat/retire/events 按 Python 冻结行为工作，legacy snapshot 出现 legacy 行/瓦片，但 v4 snapshot 仍完全不混入；v4 publish 仍 403。
3. 混合 v2/v4 快照读取互不污染；`--catalog-file` 缺失/损坏时 legacy `catalogAvailable:false`，v4 catalog 仍可用；`--v4-catalog-file` 非法启动失败退出 2。
4. 快照闭集由 Hook `parse_snapshot_v4` 与 App `V4SnapshotParser` 两侧都能解析：顶层/Provider/Group/Item/Pending 字段精确；`truncated` 截断确定性且不改状态；`?provider=` 只过滤不改变 seq/内容。
5. 进程/生命周期 smoke（后续）：`--version`/`--help` 退出 0 不创建 state；非法参数退出 2 不写发现；日志文件轮转、无秘密；`--no-hook` status hook disabled；Hook supervisor/自启由专门 agent 测试。

---

## 12. 基础提交与后续模块映射

- 基础已落盘（见 [foundation review](../reviews/hub-native-foundation.md)）：
  - `WinControlBar.Hub.Core/Validation/ControlV4Validator.cs`（App validator 副本，仅命名空间改 `WinControlBar.Hub.Core.Validation`）；
  - `Json/StrictJson.cs`、`Models/HubOptions.cs`、`Models/HubApiException.cs`、`Models/DiscoveryModels.cs`、`Models/DeploymentModels.cs`、`Runtime/CatalogCapabilities.cs`、`Runtime/ProviderPatchPolicy.cs`、`Runtime/DeploymentValidator.cs`；
  - `Contracts/RuntimeContracts.cs`（`IV4Runtime`,`ILegacyRuntime`,`IRuntimeHttpHost`,`IBridgeServer`,`IDeploymentStore`,`IDeploymentManager`,`IHookSupervisor`）；
  - `WinControlBar.Hub/Program.cs`（选项解析/版本/帮助骨架）与 `tests/hub-native-tests`（221 checks）。
- 后续并行模块建议（互不修改同一文件）：
  1. **Core store/deployment manager**：`DeploymentStore`、CAS/rollback/retire、digest、持久化恢复；
  2. **V4 runtime**：Provider 注册/租约、deployment 激活后的 tracker/lane/AuthorityTracker 移植、snapshot/catalog、Provider/bridge 路由处理与错误映射；
  3. **Legacy runtime/bridge**：v2 冻结状态、只读投影、proto2 TCP bridge、flag gate；
  4. **HTTP host + discovery/lifecycle**：`HttpListener`/`TcpListener` 回环 host、认证角色、Host/Origin、ACL/原子发现/单实例锁/日志、status；
  5. **Hook supervisor + autostart**：P/Invoke 注入、看护、HKCU Run 生命周期命令；
  6. **Integration tests**：独立 state-dir/临时端口 E2E、真实 `wcb.v4` SDK 兼容（discover verify、register、patch、poll）、Hook snapshot parser、App V4HubClient 读取、负向权限矩阵。
