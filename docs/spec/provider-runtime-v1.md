# Spec：Provider 运行时与后端提案审批模型（v1 摘要）

状态：维护摘要；完整控件/部署/角色契约见 `docs/spec/hub-runtime-csharp-v1.md`、`docs/spec/control-model-v4.md`、`docs/spec/mcp-v4-authoring.md`。

## 1. Provider 职责

Provider 是用户态外部进程，作为 WinControlBar 控件的后端：

1. 向 App 提供控件信息与运行态状态（供已部署控件显示）。
2. 从 Hub 接收用户输入事件（按钮/开关/滑块等）。
3. 执行与控件对应的实际功能控制（例如控制风扇、音量、亮度等）。
4. 以本 Provider 自己的 Provider 写凭据完成：注册（空体或 `{}`）、心跳/租约续期、拉取事件、按控件 kind 白名单 patch 运行态字段（enabled/busy/checked/value/status/statusText/errorCode 等）。

Provider **不是**发布者或审批者：

- `Provider 写凭据` 调 `/v4/providers/{id}/publish` 永久 `403 provider_publish_forbidden`；不可 publish 布局/模板/静态属性。
- 不可使用 `manageToken`（仅 App 部署控制面使用）或其他 Provider 的凭据。
- 不得批准/部署/回滚/停用部署，不得开启 Provider 自启，不得绕过 App 中的用户确认。
- 仅修改白名单运行态字段；试图改静态标签/glyph/模板/结构等返回 `422 state_field_forbidden` / `409`。

## 2. Hub 发现

- 默认 `hub.json`：`%LOCALAPPDATA%\WinControlBarDeck\v2\hub.json`。
- 或显式 `--hub-file <path>` 指向其他 discovery 文件。
- 仅回环 `127.0.0.1`；凭据不写日志、不写草稿、不进控件文本。

## 3. 推荐目录与自定义路径

新编写 Provider 的默认推荐位置：

```
%APPDATA%\WinControlBar\providers\<providerId>\<version>\
```

- `<providerId>` 与 MCP `provider_backend_propose.providerId` 同规则：`^[a-z][a-z0-9_.-]{0,47}$`，不以 `.` 结尾。
- `<version>` 为可选版本标签：`[A-Za-z0-9._+-]{1,32}`，不为 `.`/`..`。
- 若用户明确指定自定义位置，则使用用户给出的绝对本地 Windows 路径（盘符开头，拒绝相对路径与 UNC/设备路径）。自定义路径不强制搬移，但会在 App 批准界面显示警告，并在批准时对可执行路径做哈希。
- 用户自定义路径由用户负责放置文件；MCP 仅提案，不下载、不创建、不复制可执行文件。

## 4. 提案 → 审批模型

1. Agent 在草稿档调用 `provider_backend_propose`，提交 `draftId + baseSha256 + providerId + executablePath (+ arguments / workingDirectory / version)`。
2. 后端用 `ControlGroupDraftStore.ReadDraft(draftId)` 确认草稿存在且 `baseSha256` 匹配；不修改草稿。
3. 提案写入 `%LOCALAPPDATA%\WinControlBarDeck\provider-backend-proposals.json`，按 `draftId` upsert；返回 `status:"pending_user_approval"` 与 `recommended` / `executableExists` 提示。
4. 此阶段仅落盘记录：**不启动进程、不注册 Provider、不写自启、不绑定到已部署控件**。
5. 用户在 App 控件组页面预览草稿并显式批准部署；是否同时批准/启用该后端提案、以及自启，仍需用户单独确认（不得由 MCP 或 Provider 代劳）。审批模型应在批准时对实际路径（规范化后的可执行文件路径）做哈希绑定，自定义路径展示警告。
6. Provider 只有在 App/用户批准后由运行时启动，再使用自己的写凭据注册与心跳。

## 5. 失败与边界

- 草稿不存在/损坏：沿用草稿 store 错误码（如 `draft_not_found`、`draft_corrupt`）。
- `baseSha256` 不匹配：`base_sha_mismatch`，不写提案。
- 提案库损坏：读取 fail-closed（无条目）；写入返回受控错误，原文件不被覆盖。
- 提案/草稿内不得写入 secrets、token、凭据或可执行脚本源码；`executableExists` 只作提示，不代表可执行文件可信。
- MCP 不提供 approve/deploy/install/execute/launch/stop/backend-register 或任意 HTTP/shell 工具。

## 6. Hub 受管 Provider 启动信息与监督（Provider Runtime Supervisor v1）

本节为 Hub 端实现契约（源码：`src/hub-native/WinControlBar.Hub.Core/Runtime/ProviderRuntime*.cs`、`ProviderSupervisor.cs`、`ProviderAttemptMachine.cs`），对应 App 的受管 Provider 启动信息管理、自动启动、重试与失败隐藏。

### 6.1 归属与持久化

- Provider 是外部用户态进程。启动信息只能由 App 使用 `hub.json.manageToken` 登记；Provider 写凭据/readToken 不能读写这些接口（`403 token_role_forbidden`）。
- Hub **不扫描、不发现**磁盘上的 Provider；只接受 App 传入的绝对 `program`、`arguments`、`workingDirectory`、`version` 与审批时绑定的 `sha256`。
- 配置持久化在状态目录 `<state-dir>/provider-runtime.json`，与 `deployments.json` 完全独立，不改变 `deployments.json` 结构。
- 文件为闭集 schema、`schemaVersion: 1`、按 `providerId` 排序、原子写（同目录临时文件 + 替换）并沿用状态目录/临时文件的当前用户 ACL。根字段仅 `schemaVersion`、`providers`；每项仅 `providerId`、`program`、`arguments`、`workingDirectory`、`version`、`sha256`、`enabled`、`updatedAt`，加载时要求全部出现且 `enabled == true`。
- 文件缺失视为无受管配置；任何 I/O、JSON、闭集、语义或重复 ID 错误一律 fail-closed 为空配置（不执行任何 Provider、不阻止 Hub 启动），日志只记录固定事件 `provider_supervisor`/`detail: store.invalid`。之后的合法 PUT 会原子覆盖修复文件。
- 只有配置了启动信息且被至少一个 **active deployment** 引用的 Provider 才由 Supervisor 拉起；无配置的 Provider 保持原有手工行为（不启动、不隐藏 offline）。部署 retire、删槽或无 active 引用时停止 Hub 自己拥有的进程。

### 6.2 控制 API（仅 manageToken）

所有路径均为回环 HTTP `/control/v1/*`，需要 `Authorization: Bearer <manageToken>`；无凭据 `401 unauthorized`，Provider/read/bridge 角色 `403 token_role_forbidden`。错误统一为 `{"error":{"code":"...","message":"...","path"?: "$.field"}}`。

| 方法与路径 | 请求 | 成功响应 |
|---|---|---|
| `GET /control/v1/provider-runtime` | 无 body | `200 {"providers":[RuntimeEntry...]}`（仅已配置项，按 `providerId` 排序） |
| `GET /control/v1/providers/{providerId}/runtime` | — | `200 {"ok":true,"runtime":RuntimeEntry}`；未配置 `404 runtime_not_configured` |
| `PUT /control/v1/providers/{providerId}/runtime` | JSON body（见下） | `200 {"ok":true,"runtime":RuntimeEntry}` |
| `DELETE /control/v1/providers/{providerId}/runtime` | — | `200 {"ok":true}`；幂等，未配置也返回 200 |
| `POST /control/v1/providers/{providerId}/runtime/retry` | 空 body 或 `{}` | `200 {"ok":true,"runtime":RuntimeEntry}`；未配置 `404 runtime_not_configured` |

`RuntimeEntry`（闭集，不包含 token）：

```json
{
  "providerId": "fan.provider",
  "program": "C:\\Users\\me\\AppData\\Roaming\\WinControlBar\\providers\\fan.provider\\1.0.0\\provider.exe",
  "version": "1.0.0",
  "state": "starting",
  "attempt": 1,
  "maxAttempts": 3,
  "lastError": "startup_timeout",
  "updatedAt": 1767076800.123,
  "managed": true
}
```

- `version`：App 传入的版本字符串，未提供时为 `null`。
- `state`：`stopped | starting | online | restarting | failed | needs_approval`。
- `attempt`：当前重试预算内已开始的尝试次数（0..3）；online 满 30 秒后归零；`needs_approval` 在未执行前不消耗尝试次数；`failed` 时等于 3。
- `lastError`：仅非空时出现，固定错误码见 6.4。
- `updatedAt`：该启动配置最近一次 PUT 的 UTC Unix 秒（浮点）。
- `managed`：恒为 `true`；未配置的 Provider 不出现在列表中。

`PUT` 请求闭集字段：

| 字段 | 必填 | 规则 |
|---|---|---|
| `program` | 是 | 非空绝对本地路径（`Path.IsPathFullyQualified`），规范化后存储；不含 NUL/CR/LF/控制字符；不能指向目录名或根目录 |
| `sha256` | 是 | 恰好 64 位**小写**十六进制 SHA-256，绑定审批时的可执行文件内容 |
| `arguments` | 否 | 字符串数组；最多 32 项，每项最多 256 字符，不含 NUL/CR/LF；禁止 `--hub-file` 或 `--hub-file=...`（由 Hub 统一追加） |
| `workingDirectory` | 否 | 非空绝对路径，最多 4096 字符，不含控制字符 |
| `version` | 否 | 非空字符串，最多 64 字符，不含控制字符 |

任何未知字段（包括 `providerId`/`enabled`/`updatedAt`）返回 `422 unknown_field`。缺少必填字段 `422 missing_field`。字段类型错误 `422 invalid_type`。其余校验错误码：`invalid_json`、`duplicate_key`、`non_finite_number`、`too_deep`（严格 JSON），`invalid_provider_id`（`^[a-z0-9][a-z0-9._-]{0,47}$`），`invalid_program`，`invalid_sha256`，`invalid_arguments`，`invalid_working_directory`，`invalid_version`；body 超过 262144 字节 `413 payload_too_large`。持久化失败 `500 provider_runtime_store_failed`，此时不改变内存配置或运行状态。

`PUT` 语义：先原子持久化新配置，再停止/替换该 Provider 旧的 Hub 自有进程、重置其尝试/失败/隐藏状态并立即按 active 引用 reconcile（通常返回 `starting`，若尚无需启动则 `stopped`，若可执行校验失败则 `needs_approval`）。`retry` 仅在 `failed`/`needs_approval`/`stopped` 时重置成功状态并立即 reconcile；在 `online`/`starting`/`restarting` 时为无副作用 no-op 并返回当前状态。`DELETE` 先原子保存删除结果，再停止 Hub 自有进程树并撤销其租约，清除失败隐藏；绝不停止或撤销外部手工启动的同 id Provider。

### 6.3 可执行校验与进程启动

- 每次尝试启动前检查：`program` 存在（否则 `executable_missing`）、是普通文件且非目录/重解析点（否则 `executable_not_file`）、可读（否则 `executable_unreadable`）、流式 SHA-256 与配置 `sha256` 完全一致（否则 `executable_hash_mismatch`）。校验失败不执行新文件，状态进入 `needs_approval` 并保持到手动 retry、PUT、DELETE 或 Hub 重启。
- `ProcessStartInfo` 固定 `UseShellExecute=false`、`CreateNoWindow=true`；`FileName` 为配置的 `program`；`WorkingDirectory` 使用存在且有效的配置目录，否则回退为可执行文件所在目录；环境继承默认环境。
- 参数逐项加入 `ArgumentList`（绝不拼接命令行/shell）：先按配置顺序加入 `arguments`，再追加标准 `--hub-file` 与 `<state-dir>/hub.json` 的绝对路径。不向 Provider 传任何 token/`manageToken`；`hub.json` 尚未发布时暂缓启动且不消耗尝试次数。
- 所有 Hub 自有 Provider 进程被分配进一个 Windows Job Object（`JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` 尽力而为）；`Dispose`/Hub 优雅停止时逐一对自有进程执行 `Kill(entireProcessTree: true)` 并等待退出（最多 3 秒/进程），然后关闭 Job Object；Hub 被强杀时由 OS 关闭 Job 句柄自动终止自有 Provider。外部手工 Provider 不在 Job 中，绝不被杀。
- 日志经 `HubLogger` 脱敏，仅记录有界结构化字段（`provider.* id=<providerId> pid=<pid> attempt=<n> error=<code> state=<state>`），不打印参数、token 或错误异常明文。

### 6.4 状态机、重试与健康重置

默认常量：`startupTimeout = 8s`、`maxAttempts = 3`（总尝试次数）、失败后退避 `1s`（第 1 次失败后）、`2s`（第 2 次失败后）、`healthyReset = 30s`（持续 online 的阈值）。状态机为纯逻辑类 `ProviderAttemptMachine`，可由测试时钟驱动。

- **stopped**：无 active 引用、未开始或手动重置。有 active 引用 + 受管配置时进入校验/启动。
- **starting**：已消耗一次尝试并启动自有进程。收到 V4 lease 的 register/online 确认（当前尝试开始后租约序号前进且 `online=true`）→ `online`；超过 `startupTimeout` 未确认 → 杀掉自有进程树、撤销租约、记 `startup_timeout` 失败。
- **online**：以 V4Runtime register/lease 在线状态为准。自有进程提前退出记 `process_exited`；自有进程仍存活但租约断开（心跳超时或主动 online=false）记 `lease_lost` 并杀掉自有进程树；持续 online ≥ `healthyReset` 时把 `attempt` 归零，之后再断开按新预算重试。
- **restarting**：失败后等待退避；到点后自动开始下一次尝试（若 active 引用仍在）。此状态与 `starting` 均**不隐藏**控件组。
- **failed**：重试预算耗尽（第 3 次尝试失败/退出/租约丢失）。不再自动重试，必须手动 `retry`、`PUT runtime`、`DELETE` 或 Hub 重启。此状态隐藏控件组（见 6.6）。
- **needs_approval**：可执行校验失败（缺失/非普通文件/不可读/哈希不匹配）。不执行新文件、不自动重试；`retry`/`PUT`/Hub 重启后重新校验。此状态隐藏控件组。
- **外部手工 Provider 优先**：若不存在 Hub 自有进程，而 V4Runtime 中该 id 已有 `online=true` 的注册租约，则不启动新进程，状态置为 `online`、`attempt=0`；外部租约消失后再按受管配置尝试启动。Supervisor 只对自有进程撤销租约，不干扰外部 Provider。

固定 `lastError` 码：`executable_missing`、`executable_not_file`、`executable_unreadable`、`executable_hash_mismatch`、`startup_timeout`、`process_exited`、`lease_lost`、`spawn_failed`。不包含路径、命令行或异常文本。

### 6.5 与 Hub 生命周期和 V4Runtime 的接线

- `HubApplication` 在 HTTP 监听、bridge/Hook 启动且 `hub.json` 发布（Hub ready）后创建并 `Start()` Supervisor；正常前台与 `--background` 都启用，测试中无配置时不产生额外启动行为。
- 后台 ticker（250ms）顺序执行 `v4.Tick(now)`、`legacy.Tick(now)`、`providerSupervisor.Tick(now)`；`Tick` 从 `DeploymentManager.ListActive()` 获取 active Provider 集合，并通过 `V4Runtime.GetProviderStatuses()` 获取租约在线状态。活跃部署变化最多在一个 tick（约 250ms）内被协调。
- `HubApplication.StopAsync/DisposeAsync` 先停止 ticker，再同步 `ProviderSupervisor.Dispose()` 终止并等待所有自有 Provider 进程树，之后才关闭 HTTP/bridge 并删除 `hub.json`。
- V4 lease 语义保持不变：register/online/poll/patch 成功时推进内部 `RegistrationSeq`（仅供 Supervisor 判断新尝试是否获得新确认），在线仍由 lease TTL 判定；Supervisor 对自有进程退出/停止调用 `RevokeProviderLease(providerId)` 使陈旧租约立即下线。

### 6.6 失败隐藏投影（v4 snapshot 契约）

- `V4Runtime` 新增线程安全 `SetProviderHidden(providerId, bool)`（并暴露 `IsProviderHidden`）。Supervisor 在 Provider 状态进入/离开 `failed` 或 `needs_approval` 时调用；状态变化会使 `snapshot.seq` 前进，Hook 下一次轮询即可看到。
- 当某 active deployment 的 Provider 被隐藏时，`GET /v4/snapshot` 与 `GET /v4/snapshot?provider={id}` 对该 Provider 仍保留 entry 的 `id`、`title`、`order` 及位置，但输出 **`online: false` 且 `groups: []`**；不输出启动路径、`lastError`、状态或任何错误明文。
- 处于 `starting`、`restarting`（含自动重试等待）或 `online` 时**不隐藏**：仍输出原 `groups`，`online` 按 V4 lease 判定（离线时 Hook 按既有规则 dim）。手动下拉 retry 后离开隐藏态即恢复 groups 投影；register/online 成功后 `online: true`。
- 隐藏只影响 v4 snapshot 投影，不改变 `/control/v1/provider-runtime`（App 可从中读取 `state`/`attempt`/`lastError` 展示失败详情与重试入口）。未配置 Provider、DELETE 后回到手工行为的 Provider 均不隐藏。
