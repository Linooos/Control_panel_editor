# Spec：WinControlBar v4 MCP 功能编辑者（Authoring）与 Provider 后端提案

状态：**当前实现（v4 P5 / MCP Authoring）**  
相关：`src/app-v3/Mcp/McpProtocol.cs`、`ControlGroupDraftTools.cs`、`V2McpBackend.cs`、`McpRuntimeService.cs`、`src/app-v3/Drafting/ControlGroupDraftStore.cs`、`ProviderBackendProposalStore.cs`、`docs/spec/control-model-v4.md`、`docs/spec/mcp-v3.md`（传输/鉴权历史基线）。

## 1. 角色与权限档位

MCP 是 **WinControlBar 的功能编辑者（feature editor）**，不是部署者：

> You are a feature editor for WindowsControlBar (WinControlBar). Read current connection/control status, create or modify previewable control-group drafts per user request, and write a matching Provider backend implementation. Provider supplies control information/state for the App, receives user input events from Hub, and performs the corresponding feature control. You may write Provider code, but you cannot approve or deploy, activate Provider auto-start, or bypass user confirmation in App.

App 启动时 MCP 默认关闭且为只读档；开启 MCP 后仍默认只读。任何授权状态只存在内存，App 重启、MCP 停止、关闭或降档都会撤销会话与草稿工具。

| 档位 | 工具数 | 工具 |
|---|---|---|
| `read_only`（默认） | 4 | `wcb_status`、`wcb_authoring_guide`、`wcb_catalog_describe`、`wcb_snapshot_read` |
| `draft` | 11 | 上述 4 个只读工具 + `control_group_draft_list/read/create/update/validate/request_review` + `provider_backend_propose` |

- 只读档不列出任何 `control_group_draft_*` 或 `provider_backend_propose`；直接调用会被引擎以 JSON-RPC `-32602` / data.code=`unknown_tool` 拒绝。
- 写草稿/写提案需要用户在 App 的 **“连接 Agent”（Connect Agent）** 界面显式开启草稿档权限并重新连接；权限是会话内存态。
- 当前档位以 `tools/list` 与 `wcb_status.structuredContent.mcp.level` / `draftToolsAvailable` 为准。
- 所有工具都不能 approve、deploy、install、execute、launch/register Provider、activate auto-start 或控制设备；草稿与提案都不会自动运行或部署。

## 2. initialize.instructions

`initialize.result` 在原有 `protocolVersion` / `capabilities` / `serverInfo` 外增加 `instructions`（字符串）。它在 initialize 时按引擎当前档位动态生成，始终包含：

1. 上述角色原文与只读/草稿档位说明（当前档位 `read_only` 或 `draft`；写草稿需 App“连接 Agent”开权限并重连）。
2. 完整工作流：`wcb_status` → `wcb_authoring_guide` / `wcb_catalog_describe` → 读取现有草稿 → `create`/`update`（CAS `baseSha256`）→ `validate` → 修错 → `request_review` → 编写 Provider → 提交地址（`provider_backend_propose`）→ 告诉用户在 App 控件组页面预览并批准部署。
3. Provider 契约：通过 `hub.json` 或 `--hub-file` 发现 Hub；只用本 Provider 自己的 Provider 写凭据完成注册、心跳、拉事件、白名单运行态 patch 与实际功能执行；不得 publish 布局/模板/静态属性，不得使用 `manageToken` 或任何其他 Provider 凭据；推荐位置 `%APPDATA%\WinControlBar\providers\<providerId>\<version>\`，用户指定自定义路径时遵从其绝对路径。
4. 内容规则：标题与控件文案使用用户语言与功能语义；不得用模板/原语技术名（如 `v4.slider_row`、`v4.button`）当标题；不写代码或长说明进控件。
5. 边界：只有 App/用户可批准、部署、回滚、停用或开启 Provider 自启；草稿与提案不自动执行。

`instructions` 与 `wcb_authoring_guide` 同源（`ControlGroupDraftTools.BuildInstructions/BuildAuthoringGuide`），仅当前档位相关字段随 `McpAccessLevel` 动态变化。

## 3. 工具输出

### 3.1 `wcb_status`

无参数、`additionalProperties:false`。读取 Hub 只读状态并返回：

```json
{
  "schemaVersion": 1,
  "appVersion": "...",
  "mcp": {
    "enabled": true,
    "level": "read_only | draft",
    "draftToolsAvailable": false
  },
  "hub": { "state": "ok|no_discovery|invalid_discovery|unavailable|unauthorized|incompatible|unknown", "...": "白名单 Hub 状态字段" }
}
```

- `mcp.level` 来自真实 `McpProtocolEngine.Level`（引擎在每次 `tools/call` 前通过可选接口 `IMcpAccessLevelAware` 同步给后端），不再硬编码。
- `mcp.draftToolsAvailable` 仅在当前档位为 `draft` 且 `ControlGroupDraftStore` 激活时为 `true`。
- 不返回 token、secret、路径或原始异常。

### 3.2 `wcb_authoring_guide`

无参数、只读档也可见。返回结构化指南：

```json
{
  "role": "<角色原文>",
  "currentAccess": "read_only | draft",
  "workflow": ["步骤 1", "..."],
  "provider": {
    "responsibilities": ["..."],
    "lifecycle": ["..."],
    "forbidden": ["..."],
    "tokens": {
      "providerWriteCredential": "...",
      "manageToken": "Forbidden ...",
      "otherProviderCredentials": "Forbidden ..."
    },
    "discovery": {
      "hubJson": "Default Hub discovery file: %LOCALAPPDATA%\\WinControlBarDeck\\v2\\hub.json",
      "argument": "--hub-file <path>",
      "loopbackOnly": true
    },
    "recommendedLocation": "%APPDATA%\\WinControlBar\\providers\\<providerId>\\<version>\\",
    "customLocation": "用户指定绝对路径时使用；自定义路径会显示警告，其可执行文件路径在批准时参与哈希",
    "addressProposalTool": "provider_backend_propose",
    "userApprovalRequired": true
  },
  "draft": {
    "schemaVersion": 1,
    "statuses": ["draft", "ready_for_review"],
    "envelopeSchema": { "required": ["draftSchemaVersion", "id", "title", "template", "items"], "draftSchemaVersion": 1, "idPattern": "^[a-z][a-z0-9_.-]{0,47}$", "titleMaxLength": 64, "itemsMin": 1, "itemsMax": 5 },
    "contentRules": ["用户语言/功能语义；不用技术名当标题；不写代码或长说明；以目录为准"],
    "tools": ["control_group_draft_list", "...", "provider_backend_propose"],
    "execution": "仅存取/校验数据；不执行、不审批、不安装、不部署、不拉起后端、不绑定 Provider、不控制设备"
  },
  "notes": ["档位/重连/权限内存态/遗留 snapshot 说明/提案与批准边界/不得写入 secrets"]
}
```

### 3.3 `wcb_catalog_describe`

不再访问 Hub 的 legacy `/v2/catalog`。返回由 `ControlGroupDraftTools` 闭集定义纯静态投影的 **v4 草稿作者目录**，无需 Hub、端口或连接；结构：

```json
{
  "schemaVersion": 1,
  "kind": "v4-authoring-catalog",
  "catalogVersion": "2026.12.27.1",
  "templates": [
    { "id": "v4.slider_row", "slots": [ { "slot": "main", "required": true, "primitives": ["v4.slider"] }, "..." ] }
  ],
  "primitives": [
    { "id": "v4.button", "kernel": "button", "props": { "type": "object", "required": [], "properties": {}, "additionalProperties": false, "anyOf": ["..."] } }
  ],
  "glyphs": ["\ue713", "..."],
  "limits": {
    "maxItemsPerGroup": 5,
    "maxTitleLength": 64,
    "maxItemIdLength": 48,
    "maxEnvelopeBytes": 65536,
    "maxDraftsTotal": 64,
    "maxTemplates": 5,
    "maxPrimitives": 8,
    "maxSlotsPerTemplate": 5,
    "maxAbsNumber": 1000000000,
    "maxArgumentCount": 64,
    "maxArgumentLength": 256,
    "maxPathLength": 1024
  }
}
```

- 闭集与 `control_group_draft_create/update` 的 `envelope` 输入 schema 共用 `PrimitiveDefs`（原语 id、kernel、props schema）与 `TemplateDefs`（模板 id、槽位、必填、允许原语），不得出现目录允许而草稿校验拒绝、或草稿允许而目录未列出的情况。
- 模板/槽位与 `ControlV4Validator.TemplateSpecs` 保持一致（5 模板 / 8 原语 / 12 glyph）。
- 该响应固定且远小于 64 KiB，无 `truncated` 语义。

### 3.4 `wcb_snapshot_read`

保留实现仅为 **legacy v2 compatibility snapshot**（Hub `/v2/app/snapshot` 的 legacy rows/tiles 只读投影）。工具描述已明确标注它不是当前 v4 控件模型，也不列出 v4 控件组或草稿；v4 作者流程应使用草稿工具与 `wcb_catalog_describe`。

## 4. Draft 工具与内容规则

`control_group_draft_*` 六个工具保持原有闭集 schema 与能力：列表摘要、读取、创建、CAS 更新、校验、标记 `ready_for_review`。它们仅操作 `%LOCALAPPDATA%\WinControlBarDeck\control-group-drafts-v4`（或注入的 store root），不会修改已部署控件、不会绑定 Provider。

作者内容规则（同时写入 instructions / guide / 工具描述）：

- 标题与控件文案使用用户语言和功能语义；不以 `v4.*` 模板/原语名做标题或标签。
- 控件内文案简短；不把代码或长说明塞进控件。
- 草稿、控件文本、提案参数内不得写入 secrets、token 或凭据。

## 5. `provider_backend_propose`（草稿档专属）

### 5.1 输入（闭集，`additionalProperties:false`）

| 字段 | 必填 | 约束 |
|---|---|---|
| `draftId` | 是 | `^[a-z][a-z0-9_.-]{0,47}$` |
| `baseSha256` | 是 | 64 位小写 hex；必须等于该草稿当前 `baseSha256` |
| `providerId` | 是 | `^[a-z][a-z0-9_.-]{0,47}$`，结束字符不得为 `.` |
| `executablePath` | 是 | 绝对本地 Windows 路径：盘符 + `:` + `\`/`/`，长度 ≤1024，不含控制字符；拒绝相对路径与 UNC/设备路径；规范化用 `Path.GetFullPath` |
| `arguments` | 否 | 字符串数组，最多 64 项；每项 1..256 字符，不含 NUL (`\0`)、CR、LF |
| `workingDirectory` | 否 | 与 `executablePath` 同样的绝对本地 Windows 路径规则（≤1024） |
| `version` | 否 | `[A-Za-z0-9._+-]{1,32}`，且不为 `.`/`..` |

工具描述明确写出：新写 Provider 推荐位于 `%APPDATA%\WinControlBar\providers\<providerId>\<version>\`；用户指定自定义位置时使用其绝对路径；自定义路径会显示警告，并在批准时对可执行文件路径做哈希；本工具只记录待用户批准的 pending backend launch proposal，从不启动、注册或安装 Provider。

### 5.2 校验与持久化

调用顺序：

1. 仅 Draft 档列出该工具；`ControlGroupDraftStore` 未激活时后端返回 `unknown_tool`；引擎/后端都做闭集参数校验（错误 `-32602` 或工具 error `invalid_argument`）。
2. 通过现有 `ControlGroupDraftStore.ReadDraft(draftId)` 确认草稿存在且可读；不存在/损坏沿用 store 错误码（如 `draft_not_found`、`draft_corrupt`）。
3. `baseSha256` 与草稿当前值做 ordinal 比较；不匹配返回工具错误 `base_sha_mismatch`（path `$.baseSha256`），不写入任何提案。
4. 不修改草稿 envelope、validation 或 status；提案写入独立 store。
5. 错误统一走 `DraftError` 白名单 `{error:{code,path?,validationCode?,validationPath?}}` + 安全文本摘要，不返回栈、不返回 store 内部路径。

提案文件：默认 `%LOCALAPPDATA%\WinControlBarDeck\provider-backend-proposals.json`（与草稿库同用户目录；可在构造时传入测试路径）。结构：

```json
{
  "schemaVersion": 1,
  "proposals": [
    {
      "draftId": "fan",
      "providerId": "local.fan",
      "executablePath": "C:\\Users\\me\\AppData\\Roaming\\WinControlBar\\providers\\local.fan\\1.2.3\\fan-provider.exe",
      "arguments": ["--hub-file", "C:\\Temp\\hub.json"],
      "workingDirectory": null,
      "version": "1.2.3",
      "proposedAt": "2026-12-30T08:00:00.0000000+00:00"
    }
  ]
}
```

`ProviderBackendProposal` 字段：`DraftId`、`ProviderId`、`ExecutablePath`、`Arguments (IReadOnlyList<string>)`、`WorkingDirectory?`、`Version?`、`ProposedAt`。  
`ProviderBackendProposalStore` API：`Save(proposal)`（按 `draftId` upsert）、`TryGet(draftId)`（`bool TryGet(string, out ...)` 与可空返回重载）、`Remove(draftId)`、`List()`；同进程 lock + 同目录临时文件写入、`WriteThrough` flush、`File.Move(..., overwrite:true)` 原子替换。读取损坏文件 fail-closed（`TryGet=false`/`List=[]`）；对损坏文件 upsert/remove 抛受控 `ProviderBackendProposalException`（`store_corrupt`），由 MCP 后端映射为安全错误，不崩溃、不覆盖原损坏文件。

静态辅助：

- `ProviderBackendProposalStore.RecommendedRoot(providerId?)`：`Environment.SpecialFolder.ApplicationData` + `WinControlBar\providers`（可选追加一个合法 `providerId`）。
- `ProviderBackendProposalStore.IsUnderRecommendedRoot(path, providerId?)`：规范化后按目录边界（含大小写不敏感、防 `..` 逃逸）判断是否位于推荐根下。
- `TryNormalizeLocalAbsolutePath(path, out normalized)`：拒绝相对、UNC/设备路径、控制字符与超长路径。

### 5.3 成功输出

`isError:false`，文本固定 `provider_backend_propose_ok`，`structuredContent`：

```json
{
  "backend": {
    "draftId": "fan",
    "providerId": "local.fan",
    "executablePath": "C:\\...\\fan-provider.exe",
    "arguments": ["--hub-file", "C:\\Temp\\hub.json"],
    "workingDirectory": "C:\\...",
    "version": "1.2.3",
    "recommended": false,
    "executableExists": true,
    "proposedAt": "2026-12-30T08:00:00.0000000+00:00"
  },
  "status": "pending_user_approval"
}
```

- `recommended`：`executablePath` 是否位于 `%APPDATA%\WinControlBar\providers\<providerId>\...` 下。
- `executableExists`：仅 `File.Exists` 提示，不代表执行或校验通过。
- 成功即写入/覆盖该 `draftId` 的 pending 提案；**不启动、不注册、不安装、不审批、不绑定** Provider。

## 6. Provider 运行时契约（摘要）

完整维护说明见 `docs/spec/provider-runtime-v1.md`。

- **发现**：`hub.json`（默认 `%LOCALAPPDATA%\WinControlBarDeck\v2\hub.json`）或 `--hub-file <path>`；仅回环。
- **职责**：向 App 提供控件信息/状态；接收 Hub 转发用户输入事件；执行对应实际功能；注册/心跳/拉事件/白名单运行态状态 patch。
- **凭据**：只使用本 Provider 自己的 Provider 写凭据（注册用空体或 `{}`）；不得使用 `manageToken`、其他 Provider 凭据、Hook 只读/bridge token。
- **禁止**：publish 布局/模板/静态属性（Provider 写凭据调用 publish 永久 403）；修改静态标签/glyph/模板等返回 422/409；调用 `/control/v1/*` 部署控制面；批准/部署/回滚/停用/开启 Provider 自启/绕过用户确认。
- **部署权威**：只有 App（用户在控件组预览后批准）能使用 `hub.json.manageToken` 调 `/control/v1/deployments/*`。草稿的 `request_review`、MCP 提案与 Provider 注册都不是部署。

## 7. 兼容性与安全边界

- MCP 传输、Bearer 鉴权、Host/Origin、会话代次、审计指纹等继续遵循 `docs/spec/mcp-v3.md`；不新增 approve/deploy/execute/launch/stop 或任意 HTTP/shell 工具。
- 旧的 `custom_control_*` 工具仍完全退役；`wcb_catalog_describe` 不再投影 legacy `/v2/catalog`。
- `wcb_snapshot_read` 仅保留为 legacy v2 兼容读取，不称为当前 v4 控件。
- 新工具不读取/返回 token；提案 store 仅保存启动提案元数据，不保存凭据。
- MCP 权限仅内存态；停止/关闭/降档清空工具与会话；草稿库与提案库分文件存放。
