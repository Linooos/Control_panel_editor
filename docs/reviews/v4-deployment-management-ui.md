# 已部署控件管理 UI：停用 / 回滚 / 版本历史

日期：2026-12-29（Asia/Shanghai）

范围：在控件组页“已部署”分区内接入 `HubControlClient` 已有的部署管理能力（`ListDeploymentsAsync`、`GetDeploymentAsync(id, rev)`、`RetireAsync(id, baseRevision)`、`RollbackAsync(id, baseRevision, toRevision)`），仅改 App 视图层、`ControlPreviewModel.cs` 纯逻辑、`Loc.cs`、相关测试与本报告。未改 `HubControlClient` 语义、未改审批 composer、未改 Draft store、未改 App lifecycle、未改 Hook / C# Hub / Python / MCP，未使用 VM，未 git commit，About 页保持空白。

## 1. 结论

- “已部署”分区每个 live Provider 卡片（多组时仅首卡）头部显示紧凑的 `回滚…`（仅 active revision > 1）与 `停用…` 动作；动作只在存在匹配的 active deployment 且部署列表读取成功时出现。
- `停用…`：打开确认 `ContentDialog`（标题“停用部署”，显示组名/部署 ID、Provider 名称/ID，说明“停用后，该控件会从 Control Center 和本页移除；不会删除 Provider 本身或草稿。”，主按钮“停用”、关闭按钮“取消”、`DefaultButton = Close`），确认后调用 `RetireAsync(deploymentId, currentRevision)`；成功后从本地 active 列表移除、显示“已停用：<组名>”，强制刷新 `/v4/snapshot`、部署列表与草稿状态。失败保持对话框与本地状态，映射安全短文案；`revision_conflict` 时刷新当前 revision 供重试。
- `回滚…`：打开“回滚”对话框，初始禁用确认按钮；按 `current-1` 向下最多探测 31 个保留 revision（`GetDeploymentAsync(id, rev)`，`unknown_revision` 忽略并停止），忽略 digest，仅显示“第 N 版 · 本地时间（yyyy-MM-dd HH:mm）”与可选“回滚自第 M 版”。用 `RadioButtons` 选择目标后，摘要更新为“将创建第 N+1 版并恢复第 M 版布局。”并启用“回滚到此版本”；确认调用 `RollbackAsync(deploymentId, currentRevision, targetRevision)`；成功后更新本地 active 记录、显示“已回滚：<组名> · 第 N+1 版”、强制刷新 snapshot 与部署列表（重新打开对话框即读取最新历史）。失败保持对话框；`revision_conflict` 刷新当前记录并重新加载历史，`unknown_revision` 重新加载历史并提示重选。
- Hub 未运行或旧 Hub（`manage_unavailable` / 无 `manageToken`）：部署列表读取失败时 `_deploymentsListOk=false`，`RenderV4Live` 使用空部署表，管理按钮隐藏；live 预览继续正常显示，不崩溃。列表恢复后 2 秒轮询或下次强制刷新会恢复按钮。
- 新增纯逻辑 `DeploymentManagement`，并由 `app-v4-deploy` 新增 2 项测试覆盖；`app-v4-deploy` 16/16、`app-v4-live` 20/20、`app-v4-l10n` 2032/2032、lifecycle 370/370、draft 64/64、client 18/18、mcp 55/55 + 231/231、App Release x64 0 warnings / 0 errors 全部通过。

## 2. 数据源与安全匹配

### 2.1 数据来源

| 数据 | 来源 | 频率/时机 |
|---|---|---|
| 已部署控件布局与 Provider 在线状态 | `/v4/snapshot` → `V4LiveViewBuilder.Build`（原有只读链路，未改） | 原有 1 秒轮询；部署/停用/回滚成功后强制刷新 |
| active deployment 记录（`DeploymentId`、`Revision`、`Blueprint.Provider`、`Blueprint.Groups`） | `HubControlClient.ListDeploymentsAsync()`（只返回 active，按 provider.order/provider.id/deploymentId 排序） | 加载、重试、草稿刷新、每 2 秒轮询、操作成功后强制刷新 |
| 历史 revision | `GetDeploymentAsync(id, rev)` | 打开回滚对话框时按需读取 |
| Hub 状态/已注册 Provider | `GetStatusAsync()`（原有审批流程使用） | 与列表并行加载 |

### 2.2 provider ↔ deployment 匹配（`DeploymentManagement`）

Hub 约束一个 active deployment 唯一绑定一个 Provider（`DeploymentManager` 校验 `provider_deployment_conflict`），因此页面按 Provider 匹配：

```csharp
public static HubDeploymentRecord? FindForProvider(
    IReadOnlyList<HubDeploymentRecord>? records, string? providerId,
    IReadOnlyCollection<string>? groupIds = null)
```

- 只考虑 `IsActive`（`Status == "active"`）且 `Blueprint.Provider.Id == providerId` 的记录；空/空列表/空 Provider 返回 `null`。
- 恰好 1 条匹配：直接采用。即使 snapshot 组 id 与列表 blueprint groups 暂时不同步（旧/新快照滞后），仍按 Provider 绑定定位到正确部署，使用列表返回的当前 `Revision` 作为 CAS base，不会误操作别的 Provider。
- 多条匹配（异常/陈旧数据）：仅当其中有且只有一条的 blueprint group ids 与当前 Provider 可见 group ids 相交时采用；否则返回 `null`，隐藏管理动作（安全降级）。
- 点击动作时再次用 `FindActiveById(_activeDeployments, deploymentId)` 取当前 active 记录与最新 revision；找不到则提示“该部署已停用。”并触发刷新。网络调用始终使用点击时重新解析的 `current.DeploymentId` / `current.Revision`，不使用点击渲染时的旧 revision。
- 不展示 retired 部署（`ListDeploymentsAsync` 本身不返回）；不提供 retired 的 rollback/停用入口；不提供删除草稿入口。

### 2.3 列表可用性与去重刷新

- `RefreshDeployContextAsync` 并行读 status 与 active list；列表成功时更新 `_activeDeployments`、计算 `DeploymentsSignature`（`deploymentId|revision|active/retired|providerId|groupIds…`）；签名或 `_deploymentsListOk` 变化时调用 `RerenderDeployedForDeployments()` 重新渲染 live/legacy 卡片。
- 列表失败时将 `_deploymentsListOk=false` 并重渲染（管理动作隐藏，live 预览保留）；不因管理面不可用而清空或隐藏 live 预览。
- `RefreshDeployContextNowAsync` 在部署/停用/回滚成功后递增 `_deployContextGeneration` 并复位 `_deployContextRefreshing`，使操作前已发出的轮询结果被 generation guard 丢弃，再同步刷新最新列表，避免旧列表覆盖刚完成的变更。
- `OnTick` 每 2 秒触发一次部署上下文刷新（与 1 秒 snapshot 轮询独立）；管理/审批流程用 `_manageFlowActive` / `_approvalFlowActive` 互斥，避免同时弹多个对话框。

## 3. 已部署卡片上的动作

- 位置：卡片头部右侧 `Auto` 列（`BuildDeploymentActions` 返回的水平 `StackPanel`，`Spacing=6`，按钮 FontSize 12、Padding 10/4、`MinWidth=0`、垂直居中）。与标题列 `*` 自适应，长标题换行/省略。
- 动作：
  - `回滚…`（`cg_manage_rollback_button`）：仅当 `DeploymentManagement.CanRollback(record)` 为真，即 `record.IsActive && record.Revision > 1`。`revision <= 1` 时按钮不创建。
  - `停用…`（`cg_manage_retire_button`）：匹配到 active 部署即显示。
- 多组部署：`RenderV4Live` 用 `actionsPlaced` 标记，只在该 Provider 的第一张组卡注入动作，避免同一部署重复出现按钮。
- 无匹配部署、列表失败/旧 Hub、空白 provider：不创建管理按钮。不添加“其他功能/…”等空心按钮。

## 4. 停用流程（`BeginRetireAsync` → `ShowRetireDialogAsync`）

### 4.1 对话框内容

- 标题：`cg_manage_retire_title` = “停用部署” / “Retire deployment”。
- 第 1 行：`cg_manage_retire_summary_fmt` = “将停用：{组名}（{deploymentId}）” / “Retiring: {group title} ({deploymentId})”；组名取 `Blueprint.Groups[0].Title`，空白时回退 `DeploymentId`。
- 第 2 行：`cg_manage_retire_provider_fmt` = “Provider：{名称}（{id}）” / “Provider: {name} ({id})”。
- 说明：`cg_manage_retire_body` = “停用后，该控件会从 Control Center 和本页移除；不会删除 Provider 本身或草稿。” / “After retiring, this control is removed from Control Center and this page. The Provider itself and your drafts are not deleted.”
- 内联错误文本（初始折叠）。
- 按钮：Primary“停用”/“Retire”，Close“取消”/“Cancel”，`DefaultButton = ContentDialogButton.Close`（回车默认取消，安全）。
- 内容放进禁横向滚动、可纵向滚动的 `ScrollViewer`，长名称/错误换行不裁切。

### 4.2 调用与成功

- `PrimaryButtonClick` 使用 `GetDeferral()` 保持对话框；提交中禁用 Primary；防重入 `submitting`。
- 调用：`await _deployHub.RetireAsync(current.DeploymentId, current.Revision)`（闭集 body `{"baseRevision":N}` 由客户端生成）。
- 成功（`Ok && Value != null`，返回 `status=retired` 的记录）：
  1. `_activeDeployments = MergeActiveDeployment(_activeDeployments, saved)`（inactive 记录不加入，即从本地 active 表移除该 id），更新 `_deploymentsSignature`。
  2. 显示短提示到已部署区提示行：`cg_manage_retire_success_fmt` = “已停用：{组名}”。
  3. `await RefreshAfterDeployAsync()`：等待进行中的轮询结束后强制 `FetchSnapshotAsync`，使已部署区反映 Hub 移除的 Provider/组。
  4. `await RefreshDeployContextNowAsync()`：强制重读 status + active deployments。
  5. `await RefreshDraftsAsync(force: false)`：按签名刷新草稿区，草稿保留不删。
  6. 不设置 `args.Cancel` → 对话框关闭；提示行保留。

### 4.3 失败与冲突

- 失败（网络/超时/401/403/409/422/500 等）：
  - `args.Cancel = true` 保持对话框打开；本地 `_activeDeployments` 不做任何乐观修改；snapshot 不刷新为虚假状态。
  - 错误显示在内联 `errorText`，由 `MapManageError(code)` 映射为固定短文案（见 §6），不显示 token、原始路径、服务器 message 或异常文本。
  - `deployment_retired`：映射“该部署已停用。”并禁用重试，后台刷新部署上下文。
  - `revision_conflict`：调用 `RefreshDeploymentForIdAsync(current.DeploymentId)` 重新读取该部署（GET + list，并更新 `_activeDeployments` 与 `_deploymentsSignature`）；若最新记录仍 active，则 `current = latest` 更新 base revision，提示“部署状态已变化，已刷新，请确认后重试。”，允许用户再次点击“停用”；若已 retired/不存在，则提示“该部署已停用。”并禁用重试。随后 `RerenderDeployedForDeployments()` 更新背后卡片按钮 revision。
- 异常兜底：`args.Cancel = true`，显示“操作失败，现有部署未改变。”。

## 5. 回滚流程（`BeginRollbackAsync` → `ShowRollbackDialogAsync`）

### 5.1 历史读取与探测边界

- Hub 每个槽位最多保留 32 个 revision（当前 + 31 个旧版本）。
- `DeploymentManagement.HistoryCandidateRevisions(currentRevision)` 返回候选：
  - `currentRevision <= 1` → 空。
  - 否则从 `current-1` 依次递减到 `max(1, current-31)`，最多 31 个，最新在前。示例：current=2 → [1]；current=33 → [32..2]；current=100 → [99..69]。
- 对话框 `Opened` 后执行 `LoadHistoryAsync()`：清空列表、摘要显示“选择要恢复的版本。”、状态行“正在读取历史版本…”、Primary 禁用。
- 按候选顺序逐个调用 `_deployHub.GetDeploymentAsync(current.DeploymentId, revision)`（有界最多 31 次、顺序执行、不并发轰炸 Hub）：
  - 成功：加入历史列表。
  - `unknown_revision`（404，修订未被保留）：立即停止（更旧版本必然也不存在），忽略该响应。
  - `unknown_deployment` 或其他错误：停止；若没有任何已加载记录，显示“暂时无法读取历史版本。”；若已有部分记录则显示已成功读取的保留版本（均为 Hub 有效 revision）。
- `LoadHistoryAsync` 开头记录 `targetCurrent`，完成后若 `current.Revision` 已变化（例如冲突刷新期间）则丢弃本次结果。

### 5.2 历史项展示

- 每项文本：`cg_manage_history_item_fmt` = “第 {rev} 版 · {yyyy-MM-dd HH:mm}” / “Revision {rev} · {yyyy-MM-dd HH:mm}”。
- 时间：`DeploymentManagement.FormatHistoryTime(item.ApprovedAt)` 用 `DateTimeOffset.TryParse`（Invariant + AssumeUniversal/AdjustToUniversal）解析 Hub 的 RFC3339 UTC 时间，再 `.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CurrentCulture)`；不可解析时显示“时间未知 / Time unavailable”，不展示原始长串。
- 若 `item.RollbackOf is long rollbackOf`，追加 ` · ` + `cg_manage_history_rollback_of_fmt`（“回滚自第 {0} 版” / “rolled back from revision {0}”）。
- **不显示** `Digest`、`ApprovedBy`、原始 JSON、path、token；页面源码不含 `Digest`/`digest`。
- 展示控件：`RadioButtons { MaxColumns = 1, SelectedIndex = -1 }`，每项一个字符串；`SelectionChanged` 中：
  - 有选中：`selectedTarget = history[index].Revision`；摘要更新为 `cg_manage_rollback_desc_fmt` = “将创建第 {0} 版并恢复第 {1} 版布局。”（`NextRevision(current.Revision)`、target）；隐藏错误文本；非提交中且允许重试时启用 Primary。
  - 无选中：清空 target、恢复“选择要恢复的版本。”、禁用 Primary。
- 历史为空：显示“没有可回滚的历史版本。”，Primary 保持禁用。

### 5.3 对话框

- 标题：`cg_manage_rollback_title` = “回滚” / “Roll back”。
- 初始 Primary 禁用；Primary 文案 `cg_manage_rollback_confirm` = “回滚到此版本” / “Roll back to this revision”；Close 为“取消”/“Cancel”；`DefaultButton = ContentDialogButton.Close`。
- 内容 `ScrollViewer` 限高 360 DIP、纵向自动滚动、横向禁用，31 个历史项不会把对话框撑出屏幕。

### 5.4 提交、成功与失败

- 点击 Primary 前校验 `selectedTarget` 存在、`>=1`、`!= current.Revision`，防重入 `submitting`；`GetDeferral()` 保持对话框并禁用 Primary。
- 调用：`await _deployHub.RollbackAsync(current.DeploymentId, current.Revision, target)`。
- 成功（Hub 返回新 revision、`RollbackOf = target`）：
  1. `MergeActiveDeployment(_activeDeployments, saved)` 更新本地 active 记录与签名。
  2. 显示“已回滚：{组名} · 第 {saved.Revision} 版”（标题取返回 blueprint 的第一个组名，空白回退 deploymentId）。
  3. `await RefreshAfterDeployAsync()` 强制刷新 snapshot，已部署预览恢复目标布局；`await RefreshDeployContextNowAsync()` 重读部署列表。
  4. 对话框关闭；下次打开“回滚…”会重新读取最新 revision 的历史（新的 current 与保留窗口）。
- 失败：`args.Cancel = true` 保持对话框；本地 active/快照不做乐观修改；错误内联显示。
  - `revision_conflict`：`RefreshDeploymentForIdAsync` 刷新当前记录；若仍 active，`current = latest`、提示“部署状态已变化，已刷新，请确认后重试。”并 `await LoadHistoryAsync()` 按新 current 重新列出历史，清空选择/禁用确认，等待用户重新选择后重试；若已 retired/不存在则提示“该部署已停用。”并禁用重试（`allowRetry=false`）。同时 `RerenderDeployedForDeployments()` 更新背后卡片。
  - `unknown_revision`：提示“该版本已不可用，请重新选择。”，重新加载历史并清空选择。
  - `deployment_retired`：提示“该部署已停用。”并禁用重试，后台刷新上下文。
  - 其余：`MapManageError(failure.Code)`，保持选择以便重试（若未 retired）。
- 异常兜底：显示“操作失败，现有部署未改变。”，保持对话框。

## 6. 管理错误映射（`MapManageError`）

| code | 本地化键 | zh / en |
|---|---|---|
| `no_hub_discovery`、`invalid_discovery`、`manage_unavailable`、`connect_failed`、`timeout`、`disposed`、`canceled`、`invalid_response`、`request_failed`、`unexpected_status` | `cg_manage_err_unavailable` | 后台服务未运行或不支持管理。/ The background service is not running or management is unavailable. |
| `revision_conflict` | `cg_manage_err_conflict` | 部署状态已变化，已刷新，请确认后重试。/ The deployment changed and was refreshed. Review it and try again. |
| `deployment_retired`、`unknown_deployment` | `cg_manage_err_retired` | 该部署已停用。/ This deployment is already retired. |
| `unknown_revision` | `cg_manage_err_revision_missing` | 该版本已不可用，请重新选择。/ That revision is no longer available. Choose another. |
| `provider_deployment_conflict` | `cg_manage_err_provider_conflict` | Provider 已被其他部署占用，无法回滚。/ This provider is already bound to another deployment, so it cannot be rolled back. |
| `unauthorized`、`token_role_forbidden`、`forbidden` | `cg_manage_err_unauthorized` | 后台服务拒绝了管理凭据，请重启后台服务后重试。/ The background service rejected the management credential; restart it and try again. |
| `invalid_provider_id`、`invalid_provider_title`、`invalid_order`、`invalid_approved_by`、`invalid_deployment_id`、`invalid_revision`、`invalid_request`、`invalid_draft`、`draft_not_ready`、`draft_not_validated`、`draft_validation_failed` | `cg_manage_err_validation` | 后台拒绝了该操作，请重试。/ The background service rejected the action. Try again. |
| 其他（含 422 校验、`deployment_store_failed`、未知码） | `cg_manage_err_generic` | 操作失败，现有部署未改变。/ The action failed; existing deployments were not changed. |

页面不展示 `HubControlError.Message` 原文、`Path`、token 或异常信息；`HubControlClient` 的固定映射与闭集解析未改。

## 7. 新增管理文案键（中英成对）

`cg_manage_rollback_button`、`cg_manage_retire_button`、`cg_manage_rollback_title`、`cg_manage_rollback_choose`、`cg_manage_rollback_desc_fmt`、`cg_manage_rollback_confirm`、`cg_manage_history_loading`、`cg_manage_history_empty`、`cg_manage_history_error`、`cg_manage_history_item_fmt`、`cg_manage_history_rollback_of_fmt`、`cg_manage_history_unknown_time`、`cg_manage_retire_title`、`cg_manage_retire_summary_fmt`、`cg_manage_retire_provider_fmt`、`cg_manage_retire_body`、`cg_manage_retire_confirm`、`cg_manage_retire_success_fmt`、`cg_manage_rollback_success_fmt`、`cg_manage_err_conflict`、`cg_manage_err_unavailable`、`cg_manage_err_unauthorized`、`cg_manage_err_retired`、`cg_manage_err_provider_conflict`、`cg_manage_err_revision_missing`、`cg_manage_err_validation`、`cg_manage_err_generic`（共 27 对）。英文无 CJK/全角字符，`app-v4-deploy` / `app-v4-l10n` 均校验成对与语义。

## 8. 测试与构建结果

全部使用仓库内 `.runtime\dotnet\dotnet.exe`；未运行 VM。

| 项目 | 结果 | 日志 |
|---|---|---|
| `app-v4-deploy`（16 项） | **16 passed, 0 failed** | [app-ui-tests.log](../../artifacts/build/app-ui-tests.log) |
| `app-v4-live`（20 项） | **20 passed, 0 failed** | 同上 |
| `app-v4-lifecycle` | **370/370 checks passed** | 同上 |
| `app-v4-draft` | **64 passed, 0 failed** | 同上 |
| `app-v4-client` | **18 passed, 0 failed** | 同上 |
| `app-v3-mcp` | **55/55 + 231/231 checks passed** | 同上 |
| `app-v4-l10n` | **2032/2032 checks passed** | [app-ui-l10n.log](../../artifacts/build/app-ui-l10n.log) |
| App Release x64 | **0 Warning(s), 0 Error(s)** | [app-ui-build.log](../../artifacts/build/app-ui-build.log) |

`app-v4-deploy` 新增/更新的管理测试：

1. `ui.deployment_management_helpers_and_history_bounds`：
   - `FindForProvider`：null/空表/空 Provider/Provider 不匹配/retired 忽略/单 Provider active 命中（快照组 id 不同也命中）；重复陈旧记录仅在唯一 group-id 匹配时解析，歧义/重叠/无组 id 一律返回 null。
   - `FindActiveById`：只返回 active 指定 id，忽略 retired，缺失返回 null。
   - `CanRollback`：仅 active 且 revision > 1。
   - `HistoryCandidateRevisions`：≤1 为空；2→[1]；3→[2,1]；33→31 个（32..2）；100→31 个（99..69）；`long.MaxValue` 仍 31 个。
   - `FormatHistoryTime`：UTC RFC3339 转本地 `yyyy-MM-dd HH:mm`（16 字符），null/空/非法返回空串。
   - 源码：页面无 `Digest`/`digest`，历史项只使用 `FormatHistoryTime(item.ApprovedAt)` 与 `RollbackOf`。
2. `ui.deployed_management_dialogs_and_actions`：
   - 停用对话框：标题/主按钮/取消/`DefaultButton = Close`、摘要/Provider/安全说明键；调用 `RetireAsync(current.DeploymentId, current.Revision)`；成功合并本地记录、短提示、`RefreshAfterDeployAsync`/`RefreshDeployContextNowAsync`/`RefreshDraftsAsync(force:false)`；失败 `args.Cancel = true`、映射错误、冲突刷新 `RefreshDeploymentForIdAsync`/更新 `current`/`allowRetry=false`。
   - 回滚对话框：标题/确认/取消/`DefaultButton = Close`/初始禁用；`HistoryCandidateRevisions(targetCurrent)`、`GetDeploymentAsync(current.DeploymentId, revision)`、`unknown_revision` 处理、`new RadioButtons` + `SelectionChanged`；调用 `RollbackAsync(current.DeploymentId, current.Revision, target)`；成功合并并刷新；冲突 `LoadHistoryAsync()` + 更新 `current` + 提示。
   - 动作入口：`BeginRetireAsync`/`BeginRollbackAsync` 再查 `FindActiveById`，回滚前 `CanRollback`，与审批流程互斥。
   - 旧 Hub/不可用：`RenderV4Live` 以 `_deploymentsListOk` 决定是否传入部署表，失败置 false 并重渲染。
   - 安全：页面无 `Digest`/`manageToken`/`Authorization`/`hub.json`/草稿删除调用；`MapManageError` 无 path/token 泄漏；XAML 无旧长说明；renderer 不创建按钮/对话框/网络调用。
3. `ui.source_approval_button_dialog_and_readonly_preview` 与 `ui.loc_deploy_copy_bilingual_and_about_blank` 同步更新：批准动作位于卡片头部（在只读表面之外）；管理文案键族 27 对均中英对齐、英文无 CJK/全角；页面引用的全部 Loc key 双语可解析；视图/客户端/composer 无硬编码 CJK；About 空白。

## 9. 未实机项（需部署后复验）

本轮未使用 VM、未启动 WinUI App、未截图/未跑 UIA；以下需真实机器确认：

1. **640 DIP 及 100%/125%/150% DPI**：已部署卡片头部 `回滚…` + `停用…` 两按钮与长中英文组名/Provider 名不溢出、不遮挡；358 DIP 预览表面仍在卡片内完整显示；长标题 2 行省略生效。
2. **Light/Dark 运行时切换**：外卡背景/边框、内层表面、徽标、管理按钮、两个 ContentDialog 的文本/单选列表/滚动条在主题切换后均正确；`RadioButtons` 选择态在浅/深色可读。
3. **真实 C# Hub 的停用闭环**：active deployment rev 1 与 rev>1 卡片分别显示正确按钮；点击停用 → 确认框 → Hub 返回 retired → 提示“已停用：…”→ 已部署区卡片消失、草稿仍保留、Provider 绑定释放；重启 App 后不出现已停用卡片。
4. **真实回滚闭环**：多 revision（含 `rollbackOf`）历史列表顺序/本地时间正确；选择后摘要“将创建第 N+1 版并恢复第 M 版布局。”；确认后 Hub 新建 current+1、`rollbackOf=M`、snapshot/预览恢复目标布局、卡片 revision 更新（继续显示回滚按钮）；再次打开历史包含新版本与保留窗口裁剪（>32 后只列 31 个）。
5. **冲突与错误**：另一 App/手工 API 抢先改 revision 时停用/回滚的 `409 revision_conflict` 刷新与重试；`unknown_revision` 重选；停用后回滚返回 `deployment_retired` 禁用重试；`provider_deployment_conflict`/401/超时/旧 Hub 显示对应短文案且本地状态不变。
6. **旧 Hub / Hub 停止**：live 预览仍显示、无管理按钮、无异常；Hub 恢复后 2 秒内按钮重新出现。
7. **多组部署**：同一 deployment blueprint 含多组时只有首卡显示动作，其余组卡正常预览且可滚动；无重复按钮。

## 10. 假设与残余风险

1. **列表轮询延迟**：管理按钮可用性依赖 2 秒部署上下文轮询；外部 API 改动部署后界面最多 2 秒更新（本 App 内操作成功走强制刷新，立即更新）。
2. **快照与列表瞬时不一致**：匹配以 Provider 唯一绑定为准，revision 取列表当前值；若 snapshot 与列表在极端时序下短暂不同步，按钮可能短暂出现在旧布局卡上，但调用仍针对该 Provider 的当前 active deployment，且 CAS base 为当前 revision，不会误操作其他 Provider 的部署；`revision_conflict` / `deployment_retired` 会刷新并提示。
3. **历史部分读取**：顺序探测中若某个非 404 请求失败，对话框保留之前已成功读取的较新历史并停止继续探测；若一个都没有则显示“暂时无法读取历史版本。”。这些已读记录均为 Hub 返回的有效保留版本，可安全回滚目标；重新打开对话框会重新读取。
4. **历史窗口**：探测上限 31 对应 Hub 每槽位保留 32 个修订（当前 + 31 旧）；若未来 Hub 调整保留策略，需同步 `DeploymentManagement.MaxHistoryProbe`。
5. **错误文案粒度**：`MapManageError` 对部分 422/未知码统一为通用/校验短文案；具体 error path 不展示，符合不泄露内部细节的要求。
6. **未改后端契约**：`HubControlClient`、`ApprovedDeploymentComposer`、`ControlGroupDraftStore`、Hub/Provider 协议均未改；本 UI 仅调用现有方法并按其闭集/安全错误语义处理。
7. **共享工作树**：验证在含其他并行 agent 改动的当前工作树完成；`artifacts/` 下其他未跟踪文件非本任务产物。最终集成/发布前建议在 settled tree 复跑第 8 节命令。
