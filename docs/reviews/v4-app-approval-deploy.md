# v4 App 审批与部署客户端 / UI（App 为唯一审批主体）

日期：2026-12-28（Asia/Shanghai）

范围：仅修改 App 侧审批/部署能力、控件组页草稿条目操作区、本地化文案、相关测试、本报告与 `artifacts/build/app-deploy-*` 日志。未 git commit，未运行 VM，未改 About 页（保持空白），未改 Hook / Python / C# Hub / Draft store / MCP 后端 / Overview / App lifecycle，未向 MCP 或 Provider 新增任何审批/部署接口。`V4ReadOnlyRenderer.cs` 未改动，预览表面保持全只读不可交互。

## 1. 结论

已实现 App 控制面的审批与部署闭环：

- 新增 `HubControlClient`：只读本地 `hub.json` 的 `url/port/manageToken`，仅访问 `http://127.0.0.1:<port>/control/v1/*`，禁用代理与自动重定向，严格超时、响应上限、严格闭集 JSON，错误只含固定 `code/message/path` 与可选 `currentRevision`，不暴露 token、原始异常或服务器自由文本。
- 新增 `ApprovedDeploymentComposer`：仅接受 `ready_for_review` 且 `validation.ok` 的草稿，App 侧再次用 `ControlV4Validator.ValidateGroup` 复核完整 group，将 `stateRev:0` 写入 deployment blueprint items，生成闭集 `DeploymentPutRequest`；不修改 Draft store schema。
- 控件组页草稿条目：仅待审且验证通过的草稿在只读预览表面之外显示“批准并部署…”按钮；确认对话框展示草稿标题/ID/模板、Provider ID/名称/排序、首次部署或更新 revision、以及审批边界说明；提交走 `HubControlClient`，成功后刷新状态、active deployments 并强制重新读取 snapshot，CAS 冲突刷新当前 revision 后让操作者确认重试。
- 旧 Python Hub（`hub.json` 无 `manageToken`）或未运行的 Hub：按钮仍显示，点击后给出本地化“后台服务未运行或不支持部署”提示，不崩溃、不影响预览。
- 新增 `tests/app-v4-deploy` 14 项测试全部通过；现有 `app-v4-live` 18 项、`app-v4-l10n` 1763/1763、`app-v4-draft` 64 项、`app-v4-client` 18 项、`app-v3-mcp` 55/55 + 231/231、App Release x64 0 warnings / 0 errors 全部通过。

## 2. 改动文件

| 文件 | 改动 |
|---|---|
| `src/app-v3/Services/HubControlClient.cs`（新增） | 管理 API 客户端、安全 DTO、严格 JSON 解析器、闭集请求 JSON 写入器 `DeploymentRequestJson` |
| `src/app-v3/Drafting/ApprovedDeploymentComposer.cs`（新增） | 纯逻辑审批/部署请求生成、revision 计划、草稿复核与闭集字段校验 |
| `src/app-v3/Views/ControlPreviewModel.cs` | 仅新增 `ControlPreviewEntry.CanApproveAndDeploy` 与 `ControlPreviewBuilder.IsApprovableDraft` |
| `src/app-v3/Views/SliderAreaPage.xaml` | 新增 `SaDeployStatusText` 状态提示 TextBlock（无静态文字/颜色，沿用 ThemeResource） |
| `src/app-v3/Views/SliderAreaPage.xaml.cs` | 草稿条目条件批准按钮、确认 ContentDialog、Provider 默认/输入、部署提交、CAS 冲突刷新、状态/部署后台加载与提示 |
| `src/app-v3/Services/Loc.cs` | 新增 24 个 `cg_deploy_*` 中英成对键 |
| `tests/app-v4-deploy/**`（新增） | `AppV4DeployTests.csproj`、`Program.cs`、`Fixtures.cs`、`FakeControlServer.cs`，14 项测试 |
| `tests/app-v4-live/Program.cs` | 仅更新因新增批准按钮/对话框事件订阅而变化的源码断言 |
| `docs/reviews/v4-app-approval-deploy.md` | 本报告 |

未改动：`V4ReadOnlyRenderer.cs`、`ControlDraftPreviewLoader.cs`、`ControlDraftPreviewLoader` 的只读模型、`Drafting/ControlGroupDraftStore.cs`、`Services/V4HubClient.cs`、`src/hub-native/**`、`src/renderer-v2/**`、`src/sdk/**`、MCP 代码、Overview/App lifecycle。

## 3. 管理 API 映射（`HubControlClient`）

所有请求：`Authorization: Bearer <hub.json.manageToken>`，`Accept: application/json`；JSON 请求体带 `Content-Type: application/json; charset=utf-8`。目标仅 `http://127.0.0.1:<hub.json.port>`。

| 客户端方法 | HTTP | 路径 | 成功状态 | 说明 |
|---|---|---|---|---|
| `GetStatusAsync()` | GET | `/control/v1/status` | 200 | 解析非敏感 `HubStatusView`（name/runtime/runtimeVersion/runtimeApiVersion/hubInstanceId/pid/startedAt/uptimeSec/leaseTtlSec/legacyProviderPublish/port/bridge/hook/deployments/providers/catalog）；明确丢弃 `stateDir` 与 `hook.lastError` |
| `ListDeploymentsAsync()` | GET | `/control/v1/deployments` | 200 | 解析 active deployment 列表（最多 32 条，按服务端顺序），返回 validated `ControlGroupV4` blueprint |
| `GetDeploymentAsync(id, revision?)` | GET | `/control/v1/deployments/{id}` 或 `?revision=N` | 200 | `revision` 可选正整数；解析 `{"deployment": record}` |
| `DeployAsync(DeploymentPutRequest)` | PUT | `/control/v1/deployments/{id}` | 200、201 | 首次 201 / 升级 200 均接受；解析 `{"ok":true,"deployment":record}` |
| `RollbackAsync(id, baseRevision, toRevision)` | POST | `/control/v1/deployments/{id}/rollback` | 200 | 请求体闭集 `{"baseRevision":N,"toRevision":M}` |
| `RetireAsync(id, baseRevision)` | POST | `/control/v1/deployments/{id}/retire` | 200 | 请求体闭集 `{"baseRevision":N}` |

本轮 UI 只暴露 `DeployAsync`；rollback/retire 仅作为客户端方法与测试能力，未在页面添加按钮。

### 3.1 发现与传输安全

- `hub.json` 最多 64 KiB；拒绝 BOM、非法/重复键、非对象、非严格整数、`api != 2`、端口不在 `1..65535`、`url` 不等于 `http://127.0.0.1:<port>`。
- 没有 `manageToken`、为 `null` 或为空字符串 -> 返回 `manage_unavailable`（旧 Python Hub / 未开启管理能力的 Hub），**不发送任何 HTTP 请求**。`manageToken` 非 64 位小写 hex -> `invalid_discovery`。
- 本客户端独占读取 `manageToken`；现有 `V4HubClient`/`V4LiveViewBuilder` 等只读路径不接触管理凭据。
- `SocketsHttpHandler`：`UseProxy=false`、`Proxy=null`、`AllowAutoRedirect=false`、`AutomaticDecompression=None`、`UseCookies=false`、`ConnectTimeout=min(requestTimeout, 1500ms)`、`HttpClient.Timeout`（默认 3000ms，可由构造参数覆盖）、`MaxResponseContentBufferSize=256 KiB`；流式读取同样限制 256 KiB。
- 请求路径只允许以 `/control/v1/` 开头、不含 `://`/`#`/换行；解析后的 URI 再次校验 scheme=`http`、host=`127.0.0.1`、port 等于发现端口。
- 响应严格 JSON：拒绝 BOM、重复键、未配对代理项、非法 UTF-8、`JsonDocument` 语法错误、非有限数、深度超限；DTO 全部闭集校验（未知字段、缺失字段、类型错误、越界整数、非法 id/title/glyph 等均拒绝）。deployment record 中每个 group 再经 `ControlV4Validator.ValidateGroup` 校验，item `stateRev` 不得为负。
- 错误对象 `HubControlError` 仅包含：`Code`（安全蛇形标识，非法字符回退为按状态码映射的固定 code）、`Message`（客户端固定映射文案，不使用服务端 message）、`Path`（仅接受 `$`/`.name`/`[n]` 形式且 ≤256 字符，否则丢弃）、`HttpStatus`、`CurrentRevision`（仅安全非负整数）。
- 客户端无任何日志/Console/Debug/Trace 输出；异常只映射为本地固定 code（`timeout`/`canceled`/`connect_failed`/`disposed`/`request_failed` 等）；释放后调用返回 `disposed`。

## 4. `ApprovedDeploymentComposer` 规则

输入：`ControlDraftRecord` + `DeploymentApprovalInput`（`ProviderId`、`ProviderTitle`、`ProviderOrder`、`DeploymentId?`、`BaseRevision`、`ApprovedAt?`、`ApprovedBy?`）。输出 `DeploymentComposeResult { Ok, Request?, Error? }`，错误仅含固定 `Code`、安全 `Path`、可选 `ValidationCode`。

校验顺序与拒绝码：

1. `draft == null` / `Envelope == null` / `input == null` -> `invalid_draft`
2. `Status != ready_for_review` -> `draft_not_ready` (`$.state`)
3. `Validation == null` -> `draft_not_validated`；`!Validation.Ok` -> `draft_validation_failed`
4. `DraftSchemaVersion != 1` -> `invalid_draft`
5. 草稿 `Envelope.Id` 必须匹配 deploymentId 规则 `\A[A-Za-z0-9][A-Za-z0-9._-]{0,63}\z`，否则 `invalid_deployment_id`（**不会静默改名**；即使显式传入合法 `DeploymentId` 也不能掩盖非法草稿 id）；`DeploymentId` 未提供时默认等于草稿 id，显式提供时也校验同一规则
6. `ProviderId` 匹配 `\A[a-z0-9][a-z0-9._-]{0,47}\z` -> 否则 `invalid_provider_id`
7. `ProviderTitle` 1..64 Unicode scalar、非空非空白、单行纯文本（无控制符/C1/Bidi/U+2028/U+2029）-> 否则 `invalid_provider_title`
8. `ProviderOrder` 属于 `-1000..1000` -> 否则 `invalid_order`
9. `BaseRevision` 属于 `0..long.MaxValue-1`，`Revision = BaseRevision + 1` -> 否则 `invalid_revision`
10. `ApprovedBy` 默认 `"local-operator"`，1..128 scalar 单行纯文本 -> 否则 `invalid_approved_by`
11. `ApprovedAt` 默认当前 UTC，格式化 `yyyy-MM-ddTHH:mm:ss.fffZ`
12. 将草稿 envelope 重新序列化为闭集 group JSON（**不含 `draftSchemaVersion`**，item 固定 `stateRev:0`，完整写出非空 props 字段），调用 `ControlV4Validator.ValidateGroup(groupBytes)`；任何异常/校验失败/身份不一致/items 数量不一致/stateRev≠0 -> `validation_failed`（`ValidationCode`/安全 `Path` 透传共享校验器）
13. 生成 `DeploymentPutRequest`：`DeploymentId`、`Revision`、`BaseRevision`、`ApprovedAt`、`ApprovedBy`、`Blueprint{Provider, Groups=[validated group]}`。

`ResolveRevision(long? currentActiveRevision)`：`null` -> base 0 / next 1；`N>=0 && N<long.MaxValue` -> base N / next N+1；负数或溢出 -> `null`（拒绝）。UI 从 active deployment 列表找到同 `deploymentId` 的当前 revision 作为 `BaseRevision`，从而 `Revision=current+1`。

### 4.1 请求示例（由 composer 生成、经 `DeploymentRequestJson.Serialize` 写出）

```json
{
  "deploymentId": "draft_info",
  "revision": 1,
  "baseRevision": 0,
  "approvedAt": "2026-12-28T12:00:00.000Z",
  "approvedBy": "local-operator",
  "blueprint": {
    "provider": { "id": "fan.provider", "title": "Fan Controls", "order": 100 },
    "groups": [
      {
        "id": "draft_info",
        "title": "Draft info",
        "template": "v4.info_row",
        "items": [
          {
            "id": "lead",
            "slot": "lead",
            "kind": "v4.icon",
            "stateRev": 0,
            "props": { "visible": true, "glyph": "\ue9ca", "size": "medium", "tone": "default" }
          }
        ]
      }
    ]
  }
}
```

（示例省略了其余 items；实际写出全部 items 与全部非空 props 字段。）请求顶层/blueprint/provider/group/item 均为闭集，无 `draftSchemaVersion`、无 `ackOpId`（草稿无 ack）。`DeploymentRequestJson.Serialize` 供客户端 `Put` 与测试使用；Draft store 的 envelope 文件在审批前后字节不变，实测不含 `stateRev` 字段。

## 5. 控件组页 UI 流程

### 5.1 草稿条目批准按钮

- `ControlPreviewBuilder.FromDraft` 为草稿条目设置 `DraftStatus`、`DraftValidationOk`；新增 `CanApproveAndDeploy = Source==ReviewDraft && DraftStatus=="ready_for_review" && DraftValidationOk==true`。已发布条目、`draft` 状态（即使验证通过）、未验证（`null`）、验证失败（`false`）均不显示按钮。
- `RenderDraftsState` 对每个条目先调用未改动的 `V4ReadOnlyRenderer.BuildPreviewEntry(entry)`，仅当 `entry.CanApproveAndDeploy` 时在预览表面之外追加一个 `Button`（`Content=L("cg_deploy_button")`）。页面源码中 `new Button` 仅此一处；渲染器无任何按钮/事件/输入控件/弹窗，预览表面继续全部 `IsHitTestVisible=false`、`IsTabStop=false`。
- 预览区布局、模板绘制、主题重建逻辑全部复用：`RefreshThemedContent → RenderCurrentState → RenderDraftsState` 会连同批准按钮一起重建并解析当前主题/语言；主题资源未缓存任何静态 Brush。
- 旧 v2 snapshot 回退 `RenderSnapshot/BuildGroupCard/...` 未改动。

### 5.2 打开确认对话框前

- `OnLoaded` / `Retry_Click` 会在后台与 snapshot 读取并行调用 `RefreshDeployContextAsync()`（`GetStatusAsync` + `ListDeploymentsAsync`）；失败只忽略，不阻塞预览，不影响草稿/已发布条目渲染。
- 点击“批准并部署…”时，`BeginApproveDeployAsync` 重新校验草稿条目仍为 `ready_for_review` 且 `ValidationOk==true`，并行强制读取 status + active deployments；列表失败时再尝试 `GetDeploymentAsync(draftId)` 判定是否已有同 id 槽位（`unknown_deployment` 视为新槽位；retired -> `deployment_retired`）。
- 若 status 获取失败（未运行、旧 Hub 无 `manageToken`、超时、连接失败、协议错误等），在草稿区 `SaDeployStatusText` 显示本地化提示 `cg_deploy_unavailable`（“后台服务未运行或不支持部署。”），不打开对话框、不崩溃、不修改任何草稿或部署。

### 5.3 确认 ContentDialog

- 标题：`批准并部署草稿` / `Approve and deploy draft`。
- 内容（`ScrollViewer` 包裹 `StackPanel`，文本 `TextWrapping=Wrap`，横向滚动禁用）：
  - 摘要：草稿标题、草稿 ID、模板本地化名 + 原始模板 id（如 `信息行 (v4.info_row)`）。
  - revision 行：无 active 同 id 部署显示 `首次部署：revision 1`；当前 active 同 `deploymentId` 显示 `更新到 revision {N+1}（当前 revision {N}）`。
  - 边界说明（`cg_deploy_boundary`）：
    - 中：“批准后，该只读草稿会作为已批准控件部署到后台。Provider 只能更新运行状态，不能更改布局、模板或静态属性；不会执行草稿中的脚本或代码；App 退出后，已部署控件仍由后台运行。”
    - 英：“After approval, this read-only draft is deployed to the background service as an approved control. Providers can update runtime state only and cannot change the layout, templates, or static properties. Draft scripts or code are never executed. Approved controls keep running in the background after the App exits.”
  - Provider 绑定输入：
    - 已注册 Provider 列表来自 `status.providers` 中 `registered==true` 的条目（保持 Hub 返回顺序，默认第一项）；有注册项时显示 `ComboBox` + `TextBox`，无注册项时隐藏 ComboBox 并显示手动输入提示（`providerId` 由用户输入）。
    - `Provider ID` TextBox、`Provider 名称` TextBox、`排序（-1000 到 1000）` TextBox。
    - 新建槽位默认：`providerId = first registered`（列表为空则空）、`title = providerId`、`order = 100`；修改 providerId 时若名称仍为空或仍等于默认值则同步为 providerId，用户手动改过名称后不再覆盖。
    - 若存在同 id active deployment：预填该部署的 `blueprint.provider`（id/title/order），并显示更新 revision 行。
  - 内联错误文本（初始折叠）。
- 按钮：`批准并部署` / `Approve and deploy`（Primary）与 `取消` / `Cancel`（Close），默认按钮为取消；提交中禁用 Primary，`GetDeferral()` 保持对话框直到请求完成。

### 5.4 提交结果与 CAS 冲突

- 点击确认时解析排序为 `int`（`NumberStyles.AllowLeadingSign` + InvariantCulture），构造 `DeploymentApprovalInput`（`ApprovedBy = "local-operator"`、`ApprovedAt = UtcNow`、`BaseRevision = 当前 active revision 或 0`），先调用 `ApprovedDeploymentComposer.Compose`；本地校验失败时 `args.Cancel = true` 保持对话框并显示对应本地化错误，不发送请求。
- 调用 `_deployHub.DeployAsync(request)`：
  - 成功（200/201）：用返回 record 更新内存 active 列表，显示 `已批准并部署：{id}（revision {N}）。`，后台刷新 status/deployments，并调用 `RefreshAfterDeployAsync` → `await RefreshAsync(force: true)` 重新读取 `/v4/snapshot`（必要时等待进行中的轮询完成），从而已发布区域反映新 blueprint；草稿存储不被修改。
  - `revision_conflict`：`args.Cancel = true`，调用 `RefreshDeploymentForIdAsync` 重新读取该 id 的部署（必要时 GET + list），把对话框的当前 revision 与“更新到 revision N+1”文案刷新为最新值，并提示“部署状态已变化，已刷新当前 revision，请确认后重试。”；操作者再次点击确认即以新 base 提交。
  - 其他失败（`deployment_retired`、`provider_deployment_conflict`、422 校验/字段错误、401/403、超时等）：`args.Cancel = true` 保持对话框，按固定 code 映射本地化错误文案；草稿文件、现有部署均未改变（服务端明确拒绝或网络失败，不做本地乐观更新）。
  - 本地异常/未知错误：固定 `cg_deploy_error_generic`，不泄露异常文本。

## 6. 错误文案映射

| code | 本地化 key | 中文 / English |
|---|---|---|
| `no_hub_discovery` / `invalid_discovery` / `manage_unavailable` / `connect_failed` / `timeout` / `disposed` / `canceled` | `cg_deploy_unavailable` | 后台服务未运行或不支持部署。/ The background service is not running or does not support deployment. |
| `revision_conflict` | `cg_deploy_err_conflict` | 部署状态已变化，已刷新当前 revision，请确认后重试。/ The deployment state changed; the current revision was refreshed. Review it and try again. |
| `deployment_retired` | `cg_deploy_err_retired` | 该部署已停用，不能重新部署；请使用新的草稿 ID。/ This deployment is retired and cannot be redeployed; use a new draft ID. |
| `provider_deployment_conflict` | `cg_deploy_err_provider_conflict` | 该 Provider 已被另一个部署绑定，请选择其他 Provider 或停用旧部署。/ This provider is already bound to another deployment; choose another provider or retire the old deployment. |
| `unauthorized` / `token_role_forbidden` / `forbidden` | `cg_deploy_err_unauthorized` | 后台服务拒绝了管理凭据，请重启后台服务后重试。/ The background service rejected the management credential; restart it and try again. |
| `invalid_draft` / `draft_not_ready` / `draft_not_validated` / `draft_validation_failed` / `validation_failed` | `cg_deploy_err_draft` | 草稿未通过复核或状态已变化，请刷新草稿后重试。/ The draft failed re-validation or changed state; refresh the drafts and try again. |
| `invalid_provider_id` / `invalid_provider_title` / `invalid_order` / `invalid_approved_by` / `invalid_deployment_id` / `invalid_revision` / `invalid_request` | `cg_deploy_invalid_input` | 请检查 Provider ID、名称和排序。/ Check the Provider ID, name, and order. |
| `unknown_field` / `missing_field` / 其他 422 校验码 / `payload_too_large` 等 | `cg_deploy_err_validation` | 后台拒绝了部署内容，请检查草稿和 Provider 设置。/ The background service rejected the deployment. Check the draft and provider settings. |
| 其他/未知 code | `cg_deploy_error_generic` | 部署失败，现有部署未改变。/ Deployment failed; existing deployments were not changed. |

对话框/页面提示不显示 token、绝对路径、服务器 message 或原始异常；`HubControlError.Path` 只在客户端对象内作为受控诊断字段存在，UI 未展示。

## 7. 本地化与主题

- 新增 24 个 `cg_deploy_*` 键，zh-CN / en-US 成对存在，英文无 CJK / 全角标点：
  `cg_deploy_button`、`cg_deploy_dialog_title`、`cg_deploy_confirm`、`cg_deploy_cancel`、`cg_deploy_close`、`cg_deploy_summary_fmt`、`cg_deploy_new_revision_fmt`、`cg_deploy_update_revision_fmt`、`cg_deploy_boundary`、`cg_deploy_provider_pick`、`cg_deploy_provider_manual`、`cg_deploy_provider_id`、`cg_deploy_provider_name`、`cg_deploy_provider_order`、`cg_deploy_unavailable`、`cg_deploy_invalid_input`、`cg_deploy_success_fmt`、`cg_deploy_error_generic`、`cg_deploy_err_conflict`、`cg_deploy_err_retired`、`cg_deploy_err_provider_conflict`、`cg_deploy_err_validation`、`cg_deploy_err_unauthorized`、`cg_deploy_err_draft`。
- 新增 XAML 文本块和代码创建的对话框控件均不写死颜色/宽度；`SaDeployStatusText` 使用 `{ThemeResource TextFillColorSecondaryBrush}`，对话框使用 WinUI 默认主题样式；页面 XAML 仍无硬编码 hex 颜色、无固定数字 Width。
- About 页仍只有空 `<Grid x:Name="AboutRoot" />`，无文字/图片/链接/URL/署名；未修改。

## 8. 测试与构建结果

所有命令使用仓库内 `.runtime\dotnet\dotnet.exe`，日志在 `artifacts/build/app-deploy-*.log`。

| 项目 | 结果 | 日志 |
|---|---|---|
| 新增 `app-v4-deploy`（`tests/app-v4-deploy/AppV4DeployTests.csproj`） | **14 passed, 0 failed**，构建 0 warnings / 0 errors | [app-deploy-tests.log](../../artifacts/build/app-deploy-tests.log)、[app-deploy-tests-build.log](../../artifacts/build/app-deploy-tests-build.log) |
| `app-v4-live`（18 项，源码断言更新） | **18 passed, 0 failed** | [app-deploy-live.log](../../artifacts/build/app-deploy-live.log) |
| `app-v4-l10n` | **1763/1763 checks passed** | [app-deploy-l10n.log](../../artifacts/build/app-deploy-l10n.log) |
| `app-v4-draft` | **64 passed, 0 failed** | [app-deploy-draft.log](../../artifacts/build/app-deploy-draft.log) |
| `app-v4-client` | **18 passed, 0 failed** | [app-deploy-client.log](../../artifacts/build/app-deploy-client.log) |
| `app-v3-mcp` | **55/55 + 231/231 checks passed** | [app-deploy-mcp.log](../../artifacts/build/app-deploy-mcp.log) |
| App Release x64（`WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore --no-incremental`） | **0 Warning(s), 0 Error(s)** | [app-deploy-build.log](../../artifacts/build/app-deploy-build.log) |

### 8.1 `app-v4-deploy` 14 项覆盖

1. `composer.all_five_templates_closed_json`：五种模板合法 `ready_for_review` 草稿生成 deployment 请求；ID/template/items/slots/kinds/props 完整保留；`stateRev=0`；无 `draftSchemaVersion`；逐层闭集键与 props 语义相等；显式合法 deploymentId 覆盖及默认规则。
2. `composer.store_flow_and_draft_schema_untouched`：真实 `ControlGroupDraftStore` create → validate → request_review 流程；未待审拒绝；compose 前后 envelope 字节与 hash 不变且 envelope 无 `stateRev`；preview model 门控一致。
3. `composer.rejects_bad_state_validation_provider_order_id`：null/草稿状态/未验证/验证失败/坏 schema 版本/坏草稿 id/显式坏 deploymentId/坏 provider id/坏 title/order 边界/负或溢出 baseRevision/坏 approvedBy/错量化/未知模板/空 items/null item/额外静态 prop/NaN/缺必填 slot 全部拒绝且安全 path。
4. `composer.revision_plan_and_overflow`：null/0/N/Max-1/Max/负数 revision 计划；base=5 → rev=6。
5. `client.discovery_old_hub_and_loopback_only`：缺失文件、旧 Hub 无 `manageToken`（`manage_unavailable`，0 请求）、空 token、外部 IP、localhost、port 不一致、非法 token、api 错、port 越界、坏 JSON、重复键、超 64 KiB、BOM；恶意发现均不发请求。
6. `client.status_headers_and_no_secrets`：GET 方法/路径/`Authorization: Bearer manageToken`/Host；status 全字段解析与 provider 顺序；DTO 无 token/stateDir、序列化不含任何凭据或本机路径。
7. `client.deploy_put_201_and_200`：PUT 路径/方法/Content-Type/Bearer；201 与 200 均接受；请求体与闭集序列化完全一致；无 `draftSchemaVersion`；item `stateRev=0`；升级 revision 字段。
8. `client.get_list_rollback_retire`：GET list/get/`?revision=N`；POST rollback/retire 精确 body；404 `unknown_deployment`；本地非法 id/revision 拒绝且 0 请求。
9. `client.error_mapping_token_safe`：401/403/409/422/404/500 映射；`currentRevision` 与安全 path 保留；非法 code/path/负 revision 回退；服务端 message/token 回显被丢弃；非 JSON/重复键错误体回退；所有错误对象序列化不含 token/秘密路径，Message 固定映射。
10. `client.redirect_proxy_and_strict_json`：302 不跟随且只发一次原请求；设置 `HTTP_PROXY/HTTPS_PROXY/ALL_PROXY` 仍直连成功；BOM、重复键、未知字段、错误类型、NaN、deployment 信封额外字段均 `invalid_response`。
11. `client.timeout_cancel_dispose_oversize`：超时映射 `timeout` 且耗时受限，之后客户端可恢复；取消映射 `canceled` 且可恢复；dispose 后 `disposed` 且 0 请求；超 256 KiB 成功响应 `response_too_large`，超大错误体按状态映射。
12. `ui.preview_model_approval_gate`：五种模板 ready+ok 才 `CanApproveAndDeploy`；draft 状态、validation null/false、已发布条目均不显示。
13. `ui.source_approval_button_dialog_and_readonly_preview`：按钮在 `if (entry.CanApproveAndDeploy)` 内、位于预览表面之外、页面仅一个 `new Button`；renderer 无按钮/事件/弹窗且全部 `IsHitTestVisible=false`/`IsTabStop=false`；对话框结构/文案 key/Provider 默认/CAS/刷新/无 rollback/retire UI；客户端与 composer 源码安全/纯逻辑/接口契约断言。
14. `ui.loc_deploy_copy_bilingual_and_about_blank`：新增 24 键中英对齐、英文无 CJK/全角；边界文案中文含“批准后/只读草稿/Provider 只能更新运行状态/不能更改布局/不会执行草稿中的脚本或代码/App 退出后/仍由后台运行”，英文含对应语义；页面引用的所有 Loc key 双语可解析；新文件无硬编码 CJK；无字面可见文案；About 空白。

## 9. 未实机项（需部署后复验）

本轮未运行 VM、未启动 WinUI App、未截图/未跑 UIA；以下需实机确认：

1. 640 DIP 宽度 / 125% DPI（以及 100%/150%）下草稿条目的批准按钮、`SaDeployStatusText`、ContentDialog 内容不横向裁切；长 Provider 名、长错误文本换行/滚动正常。
2. Light/Dark 与运行时主题切换：按钮、状态提示、ContentDialog 内 TextBox/ComboBox/错误文本/滚动条均正确随主题显示；对话框在主题切换期间的行为（一般对话框打开时无法切换，但关闭后重建按钮仍随主题刷新）。
3. 真实 C# Hub（`/control/v1` 实现）下：首次部署 201、升级 200、同 id active 自动 base/next、CAS 冲突（另一 App/手工 PUT 抢先）刷新重试、Provider 冲突/retired/401（错误 token）/422 显示对应文案；部署后 snapshot 重新读取并出现在已发布区域。
4. 旧 Python Hub 无 `manageToken` 时点击批准按钮只显示“后台服务未运行或不支持部署”，预览/草稿刷新无异常；Hub 未运行时同样提示且 1 秒轮询恢复后按钮仍可用。
5. 真实草稿库（混合 draft/ready/验证失败/未验证/损坏表）下仅待审+通过草稿出现批准按钮；点击后确认对话框草稿摘要/默认 Provider 注册项来自真实 status。
6. 中英文实际界面截图：对话框标题/摘要/边界说明/Provider 标签/按钮/内联错误/成功状态提示；英文无中文残留。
7. 审批成功或失败期间关闭页面/退出 App 无 UI 异常；成功后重新进入页面状态提示与已发布列表一致。

## 10. 风险与假设

1. **严格 status 闭集**：`HubControlClient.ParseStatus` 按当前 Hub `ControlApiService.GetStatus` 字段全集解析；若未来 Hub 增删字段需同步更新客户端（版本不兼容将安全返回 `invalid_response`，不会崩溃或泄露）。
2. **更新时 Provider 预填**：同 `deploymentId` 已 active 时对话框预填现有部署的 provider id/title/order（避免无意改变绑定/标题/排序）；新建时按需求默认第一个 registered Provider、title=providerId、order=100。
3. **显式 deploymentId 覆盖**：`ApprovedDeploymentComposer` 支持传入显式合法 `DeploymentId`（默认草稿 id），但草稿 id 本身非法时仍明确报错且不静默改名；当前 UI 始终使用草稿 id，不提供改名输入。
4. **无乐观更新**：部署成功前不修改 `_activeDeployments`/草稿；成功后以 Hub 返回 record 更新 active 列表并强制重新读取 snapshot；若 App 在请求过程中退出，请求可能已在 Hub 生效，下次加载以 Hub 状态为准。
5. **页面持有的客户端**：页面长期持有一个 `HubControlClient`（与现有 `V4HubClient` 相同模式，不随 OnUnloaded 释放），页面重新加载不重建；`Dispose` 供测试/未来生命周期接入使用。
6. **未在 UI 暴露 rollback/retire**：客户端已实现并有测试，但本轮按范围不提供按钮；后续可在 Overview/部署管理 UI 接入。
7. **共享工作树**：测试/构建在含其他并行 agent 改动的当前工作树完成（例如 `src/hub-native/**`）；最终集成前建议在 settled tree 复跑第 8 节命令。
