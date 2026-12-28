# v4 多组部署：App 审批合并到同一 Provider 的 active deployment

日期：2026-12-29（Asia/Shanghai）

范围：在现有 `app-ui-groups` UI 改动之上，仅补齐“把多个草稿组合到同一 Provider 的同一个 active deployment（多 group blueprint）”的审批/发布能力。改动文件：`src/app-v3/Drafting/ApprovedDeploymentComposer.cs`、`src/app-v3/Views/SliderAreaPage.xaml.cs`、`src/app-v3/Services/Loc.cs`、`tests/app-v4-deploy/Fixtures.cs`、`tests/app-v4-deploy/Program.cs`、本报告与 `artifacts/build/app-merge-*.log`。未改 `HubControlClient` 线缆协议/序列化、Draft store、App lifecycle、Hub/Hook/Python/About/MCP；未运行 VM，未 git commit，未调整页面其他布局。

## 1. 结论

- `ApprovedDeploymentComposer` 新增纯模型 `DeploymentTarget`、`DeploymentApprovalInput.ExistingDeployment`、`FindActiveForProvider(...)` 与 `ResolveTarget(draft, providerId, activeDeployments)`。审批同一 Provider 的第二张草稿时，目标自动落到该 Provider 的 active deployment，以其现有 groups 为基线：相同 `group.id` 原地替换，新 id 追加末尾，其它组原样保留并通过 `ControlV4Validator` 复核。
- 目标槽位规则确定且可测：
  1. active deployment 的 `deploymentId == draft.Id`（同槽位）优先；
  2. 否则操作者选择的 `ProviderId` 已绑定某个 active deployment 时合并到该部署；
  3. 否则新建槽位 `deploymentId = draft.Id`、`baseRevision=0`、`revision=1`、`groups=[draft group]`。
- App 侧先校验 16 组上限：追加第 17 组返回本地 `too_many_groups`；相同 id 替换不增计数。现有组的 `id/title/template/items/stateRev/ackOpId/props` 与 record 完全一致；新草稿组仍以 `stateRev:0` 写入。
- 审批对话框改为基于 `_activeDeployments` + 当前 Provider ID 动态解析 target，显示简短合并提示（新建 / 更新并合并 / 替换同 id 组）；Provider Combo/输入改变时只更新未被用户改过的 title/order 默认值，并即时刷新提示。提交使用实际 target 的 `DeploymentId/BaseRevision/ExistingDeployment`；`revision_conflict` 刷新的是 `target.DeploymentId` 的最新部署并重算 target 提示后允许重试。成功提示在合并/更新时显示部署 ID 与新版本，新建时沿用组名与新版本。
- 回归结果：`app-v4-deploy` 20/20、`app-v4-live` 20/20、`app-v4-l10n` 2050/2050、`app-v4-lifecycle` 370/370、`app-v4-draft` 64/64、`app-v4-client` 18/18、`app-v3-mcp` 55/55 + 231/231、App Release x64 0 warnings / 0 errors。

## 2. Composer 目标选择与合并规则

### 2.1 `DeploymentTarget` / `ResolveTarget`

```csharp
public static DeploymentTarget? ResolveTarget(
    ControlDraftRecord? draft,
    string? providerId,
    IReadOnlyList<HubDeploymentRecord>? activeDeployments)
```

返回字段：`DeploymentId`、`BaseRevision`、`NextRevision`、`IsMerge`、`ReplacesGroup`、`GroupCount`、`ExceedsGroupLimit`、`Existing`（目标 `HubDeploymentRecord`，新建时为 null）。`DeploymentApprovalInput` 新增 `HubDeploymentRecord? ExistingDeployment`；UI 与测试直接使用 helper 返回的 `DeploymentId/BaseRevision/Existing` 构造输入，Composer 再校验输入与 `ExistingDeployment` 一致（`deploymentId` 不一致 -> `invalid_deployment_id`；`BaseRevision != existing.Revision` 或 existing revision 不在 `1..long.MaxValue-1` -> `invalid_revision`；非 active -> `deployment_retired`）。

| 顺序 | 条件 | 目标 | Base / Next | 组行为 |
|---|---|---|---|---|
| a | active 列表中存在 `deploymentId == draft.Envelope.Id` | 该部署（同槽位优先于 Provider 绑定；允许改绑到合法新 Provider，冲突由 Hub 返回 `provider_deployment_conflict`） | `current` / `current+1` | 现有 groups 为基线；按 `group.id`（ordinal）替换或追加 |
| b | 否则所选 `ProviderId` 命中 active 列表中的 Provider 绑定 | 该 Provider 的 active deployment（`deploymentId` 用 existing 的，而非草稿 id） | `current` / `current+1` | 同上；第二张草稿选同一 Provider 即合并，不再撞 `provider_deployment_conflict` |
| c | 以上都不满足（含列表为空、列表不可用、所选 Provider 未绑定） | 新槽位 `deploymentId = draft.Id` | `0` / `1` | `[draft group]`；若 `draft.Id` 恰为 retired 槽位，Hub 返回 `deployment_retired`，沿用既有错误映射 |

补充确定性规则：

- 只考虑 `record.IsActive`（`status == "active"`）；retired 记录被忽略，`FindActiveForProvider` 也不匹配 retired/空 provider。若陈旧列表出现重复 Provider 绑定，取列表顺序中第一条 active 记录（Hub 正常保证唯一）。
- `ReplacesGroup = existing.Blueprint.Groups` 中存在 `group.Id == draft.Id`；`GroupCount = existingCount + (ReplacesGroup ? 0 : 1)`。`GroupCount > ControlV4Validator.MaxGroupsPerProvider`（16）时 `ExceedsGroupLimit=true`。
- `FindActiveForProvider(activeDeployments, providerId)` 同时供 UI 预填“已绑定 Provider 的部署标题/排序默认值”，保证 UI 与 helper 同源。
- 草稿 id 非法或 existing revision 溢出/小于 1 时 `ResolveTarget` 返回 null；UI 显示本地输入错误，不发送请求。

### 2.2 现有 groups 的保留与合并

- `Compose(draft, input)` 在既有校验（ready_for_review、validation.ok、草稿 schema、provider id/title/order、base revision、approvedBy/approvedAt、草稿 group 重新闭集序列化并经 `ControlV4Validator.ValidateGroup` 复核）之后：
  - 无 `ExistingDeployment`：`groups = [validated]`，行为与原单组逻辑一致（支持显式合法 `DeploymentId`/`BaseRevision` 的旧调用）。
  - 有 `ExistingDeployment`：`Blueprint.Groups` 必须为 1..16 且非空；`existingGroups.Count > 16` 或“不替换且已满 16”直接返回 `too_many_groups`（`$.blueprint.groups`）。
- 每个现有 `ControlGroupV4` 经 `SerializeExistingGroup` 重新写成闭集 v4 group JSON（写出 `id/title/template/items`，每项写出 `stateRev`、可选 `ackOpId` 与完整非空 props），再交给 `ControlV4Validator.ValidateGroup`。校验结果必须保持原 `id/title/template`、item 数量与每个 item 的 `stateRev`，否则 `invalid_existing_deployment` / `validation_failed`。
- 合并循环按现有顺序处理：若现有组 id 等于草稿组 id（ordinal），在该位置放入新草稿的 `validated` group；否则放入重新验证后的现有组。未命中替换时，新组追加到列表末尾。重复的现有组 id 返回 `duplicate_id`（因此相同 id 只能通过替换出现一次）。
- 现有组的 `stateRev`（例如 2）、`ackOpId` 与全部静态 props 原样进入新 revision 的 blueprint；新草稿组 item 仍固定 `stateRev:0` 且无 `ackOpId`。
- 构造 `DeploymentPutRequest` 后再校验总请求序列化字节 ≤ `ControlV4Validator.MaxFrameBytes`（256 KiB），超出返回 `payload_too_large`，不发送请求。
- `DeploymentRequestJson` 与 `HubControlClient` 未改动：请求仍为闭集 `deploymentId,revision,baseRevision,approvedAt,approvedBy,blueprint{provider{id,title,order},groups[...]}`，`Groups` 仍是 `IReadOnlyList<ControlGroupV4>`。

## 3. 示例：两张草稿合并到 `fan.provider` 的同一部署

### 3.1 第一次审批（`fan_preview`）

草稿 `fan_preview`（`v4.slider_row`）在 Provider `fan.provider` 未绑定任何 active deployment 时：

- `ResolveTarget` -> `DeploymentId=fan_preview, BaseRevision=0, NextRevision=1, IsMerge=false, ReplacesGroup=false, GroupCount=1, Existing=null`。
- 请求（`DeploymentRequestJson.Serialize` 结果节选；props 完整写出）：

```json
{
  "deploymentId": "fan_preview",
  "revision": 1,
  "baseRevision": 0,
  "approvedAt": "2026-12-29T02:30:00.000Z",
  "approvedBy": "local-operator",
  "blueprint": {
    "provider": { "id": "fan.provider", "title": "Fan Controls", "order": 100 },
    "groups": [
      {
        "id": "fan_preview",
        "title": "Fan preview",
        "template": "v4.slider_row",
        "items": [
          { "id": "lead", "slot": "lead", "kind": "v4.icon", "stateRev": 0,
            "props": { "visible": true, "glyph": "\ue9ca", "size": "medium", "tone": "default" } },
          { "id": "duty", "slot": "main", "kind": "v4.slider", "stateRev": 0,
            "props": { "visible": true, "enabled": true, "busy": false, "automationName": "Fan duty",
                       "min": 0, "max": 100, "step": 5, "value": 40, "unit": "%", "showValue": true } },
          { "id": "trail", "slot": "trail", "kind": "v4.slider_trailing_button", "stateRev": 0,
            "props": { "visible": true, "enabled": true, "glyph": "\ue777", "checked": false, "mode": "toggle" } },
          { "id": "value", "slot": "value", "kind": "v4.text", "stateRev": 0,
            "props": { "visible": true, "text": "40%", "typography": "value", "tone": "default" } },
          { "id": "gap", "slot": "spacer", "kind": "v4.spacer", "stateRev": 0,
            "props": { "visible": true, "width": 24, "grow": false } }
        ]
      }
    ]
  }
}
```

Hub 返回 `201 {"ok":true,"deployment":{... "deploymentId":"fan_preview","revision":1,"status":"active","blueprint":{...上述 provider 与 groups...}}}`。

### 3.2 第二次审批（`power_preview` 选择同一 Provider）

`_activeDeployments` 含 `fan_preview`（rev 1，provider `fan.provider`，groups `[fan_preview]`）。审批 `power_preview`（`v4.action_tile`）时对话框初始 Provider 为默认注册且已绑定的 `fan.provider`：

- `ResolveTarget` -> `DeploymentId=fan_preview, BaseRevision=1, NextRevision=2, IsMerge=true, ReplacesGroup=false, GroupCount=2, Existing=<fan_preview rev1>`。
- 请求：

```json
{
  "deploymentId": "fan_preview",
  "revision": 2,
  "baseRevision": 1,
  "approvedAt": "2026-12-29T02:31:00.000Z",
  "approvedBy": "local-operator",
  "blueprint": {
    "provider": { "id": "fan.provider", "title": "Fan Controls", "order": 100 },
    "groups": [
      {
        "id": "fan_preview",
        "title": "Fan preview",
        "template": "v4.slider_row",
        "items": [ "…与第 1 版 fan_preview 组的 items 完全一致（含 stateRev）…" ]
      },
      {
        "id": "power_preview",
        "title": "Power preview",
        "template": "v4.action_tile",
        "items": [
          { "id": "action", "slot": "action", "kind": "v4.button", "stateRev": 0,
            "props": { "visible": true, "enabled": true, "label": "Reset", "glyph": "\ue777", "variant": "accent" } },
          { "id": "badge", "slot": "badge", "kind": "v4.icon", "stateRev": 0,
            "props": { "visible": true, "glyph": "\ue9ca", "size": "medium", "tone": "default" } },
          { "id": "label", "slot": "label", "kind": "v4.text", "stateRev": 0,
            "props": { "visible": true, "text": "Action label", "typography": "caption", "tone": "default" } },
          { "id": "gap", "slot": "spacer", "kind": "v4.spacer", "stateRev": 0,
            "props": { "visible": true, "width": 10, "grow": true } }
        ]
      }
    ]
  }
}
```

Hub 返回：

```json
{
  "ok": true,
  "deployment": {
    "deploymentId": "fan_preview",
    "revision": 2,
    "status": "active",
    "approvedAt": "2026-12-29T02:31:00.000Z",
    "approvedBy": "local-operator",
    "digest": "<64-lower-hex>",
    "activatedAt": 1766966400.125,
    "blueprint": {
      "provider": { "id": "fan.provider", "title": "Fan Controls", "order": 100 },
      "groups": [ "<fan_preview group，原样保留>", "<power_preview group，追加末尾>" ]
    }
  }
}
```

之后再审批修改后的 `fan_preview`：`ReplacesGroup=true`、`GroupCount=2`、`base=2, rev=3`，`fan_preview` 在原位置替换为 v2，`power_preview` 不动；只改 `power_preview` 时同理，`fan_preview` v2 保持不动。若已有记录的其它组带 `stateRev:2` / `ackOpId:"op-1"` / 任意静态 props，合并请求中逐字段保持不变（经 Hub JSON 解析往返测试）。

## 4. UI 审批对话框改动（`SliderAreaPage.xaml.cs`）

### 4.1 打开前上下文

- `FetchDeployContextForDraftAsync` 仍并行读取 `status` 与 active deployment 列表；列表成功时保存完整 `_activeDeployments`（含 groups/provider），不再只提取同 id 的单条记录。
- 列表失败时对草稿自身 id 调用 `GetDeploymentAsync(draftId)`：若返回 active，则 `MergeActiveDeployment` 合入 `_activeDeployments`；若返回 retired，维持既有 `deployment_retired` 错误提示；若 `unknown_deployment` 或列表/GET 暂不可用，则按无 active 处理，对话框以新建槽位流程打开。旧 Hub/未运行 Hub 仍由 `status` 失败路径显示 `cg_deploy_unavailable`，不打开对话框。已部署管理按钮的 `_deploymentsListOk` 逻辑未改。

### 4.2 初始 Provider 与动态 target

- 初始化优先级：
  1. `DeploymentManagement.FindActiveById(_activeDeployments, draftItem.Id)` 命中：预填该部署 `blueprint.provider` 的 `id/title/order`；
  2. 否则 `registered[0]`（默认注册 Provider）通过 `ApprovedDeploymentComposer.FindActiveForProvider(_activeDeployments, defaultProviderId)` 命中 active 部署：预填该部署的 `title/order`，Provider ID 为默认注册项；
  3. 否则新建：`providerId = 默认注册项或空`、`title = providerId`、`order = 100`。
- `providerCombo.SelectionChanged` 与 `providerIdBox.TextChanged` 统一调用局部 `ApplyProviderChange`：
  - `RefreshProviderDefaults(providerId)`：若该 Provider 已绑定 active deployment，默认 `title/order` 取该部署绑定；否则 `title = providerId`、`order = 100`。仅当 title 为空或仍等于 `lastDefaultTitle` 时更新 title，仅当 order 为空或仍等于 `lastDefaultOrder` 时更新 order；用户手改后的 title/order 不被覆盖。程序同步 `providerIdBox.Text` 时用 `syncingProviderFields` 防止递归触发。
  - `RefreshTargetDisplay()`：`ResolveTarget(draftRecord, providerIdBox.Text.Trim(), _activeDeployments)` 重新计算并更新目标提示行。

### 4.3 目标提示与提交

`FormatTargetLine(DeploymentTarget?, draftTitle)`：

| 场景 | 本地化键 | 文案 |
|---|---|---|
| 新建 | `cg_deploy_new_revision_fmt` | 首次部署 · 第 1 版 / First deployment · revision 1 |
| 合并且追加新组 | `cg_deploy_update_revision_fmt` | 更新部署 {0} · 第 {1} 版 · 共 {2} 个控件组 / Update deployment {0} · revision {1} · {2} groups |
| 同 id 组替换 | `cg_deploy_replace_revision_fmt` | 更新部署 {0} · 第 {1} 版 · 替换“{2}” / Update deployment {0} · revision {1} · replace "{2}" |
| 本地 16 组拒绝 | `cg_deploy_err_too_many_groups` | 最多 16 个控件组，无法再添加新组。/ At most 16 control groups are allowed; a new group cannot be added. |

- 提示仅一行（沿用 `TextWrapping=Wrap`、FontSize 13），无模板 ID、原始 JSON、baseRevision/blueprint 等内部字段；原边界说明保留。草稿摘要仍为 `草稿：{title}（{id}）`。
- 提交时先解析排序，再重新 `ResolveTarget` 得到实际 `target`（并更新提示行），构造：

```csharp
new DeploymentApprovalInput
{
    DeploymentId = target.DeploymentId,
    ProviderId = providerId,
    ProviderTitle = titleBox.Text.Trim(),
    ProviderOrder = order,
    BaseRevision = target.BaseRevision,
    ExistingDeployment = target.Existing,
    ApprovedAt = DateTimeOffset.UtcNow,
    ApprovedBy = ApprovedDeploymentComposer.DefaultApprovedBy,
}
```

- 成功（200/201）：
  - `_activeDeployments = MergeActiveDeployment(_activeDeployments, saved)`；
  - 新建（`!target.IsMerge`）提示 `cg_deploy_success_fmt`，`{0}` 用返回部署首组标题（回退 `DeploymentId`），`{1}` 为新 revision；合并/更新（`target.IsMerge`）`{0}` 用 `saved.DeploymentId`，`{1}` 为新 revision（如“已部署：fan_preview · 第 2 版”）；
  - 继续 `_ = RefreshDeployContextNowAsync()` 与 `await RefreshAfterDeployAsync()` 强制刷新部署列表与 `/v4/snapshot`，已部署区自动显示同 Provider 的多组卡片，管理动作仍只在首卡。
- `revision_conflict`：`await RefreshDeploymentForIdAsync(target.DeploymentId)`（不是 `draft.Id`）刷新该目标槽位并更新 `_activeDeployments`；之后重新 `ResolveTarget(draftRecord, providerIdBox.Text.Trim(), _activeDeployments)` 更新提示行（例：新建槽位冲突时发现已有同 id active，提示切换为更新/替换；合并冲突时 base/next 前进到最新 revision），显示 `cg_deploy_err_conflict` 并在 `finally` 恢复 Primary 按钮允许重试。其它错误（`provider_deployment_conflict`、`deployment_retired`、认证/超时/422 等）沿用既有 `MapDeployError` 短文案。
- `MapDeployError` 将 `too_many_groups` 明确映射到 `cg_deploy_err_too_many_groups`（不再落入通用校验文案）。审批按钮仍仅 `CanApproveAndDeploy`（ready_for_review 且 validation.ok）；预览表面保持全只读，无新交互控件/布局。

## 5. 改动文件

| 文件 | 改动 |
|---|---|
| `src/app-v3/Drafting/ApprovedDeploymentComposer.cs` | 新增 `DeploymentTarget`、`DeploymentApprovalInput.ExistingDeployment`、`FindActiveForProvider`、`ResolveTarget`、`BuildMergedGroups`、`SerializeExistingGroup`；`Compose` 支持 existing groups 合并/替换/追加、16 组上限、一致性校验与总帧长检查 |
| `src/app-v3/Views/SliderAreaPage.xaml.cs` | `FetchDeployContextForDraftAsync` 保留完整 active 列表；`ShowApproveDialogAsync` 动态解析 target/Provider 默认、三态提示、按 target 提交与 CAS 刷新、合并成功提示；`FormatTargetLine`；`MapDeployError` 新增 `too_many_groups` |
| `src/app-v3/Services/Loc.cs` | 更新 `cg_deploy_new_revision_fmt`/`cg_deploy_update_revision_fmt` 中英文案；新增 `cg_deploy_replace_revision_fmt`、`cg_deploy_err_too_many_groups` 中英成对键 |
| `tests/app-v4-deploy/Fixtures.cs` | 新增 `InputForTarget`、`ValidInfoGroup`、`RecordFromGroups`、`RecordFromHubJson`、`RoundTripRecord` 夹具（经 `HubControlJson.ParseDeploymentList` 走真实 record 解析） |
| `tests/app-v4-deploy/Program.cs` | 新增 4 项测试；同步更新审批 UI 源码断言与本地化断言 |
| `docs/reviews/v4-multigroup-deployment.md` | 本报告 |
| `artifacts/build/app-merge-*.log` | 构建/测试日志（deploy/live/l10n/lifecycle/draft/client/mcp/build） |

未改动：`HubControlClient.cs`、`ControlPreviewModel.cs`、`V4ReadOnlyRenderer.cs`、`ControlGroupDraftStore.cs`、`V4HubClient.cs`、`src/hub-native/**`、`src/renderer-v2/**`、`src/sdk/**`、MCP、About、App lifecycle。`ControlPreviewModel.cs` 与 `SliderAreaPage.xaml` 等在工作树中显示为已修改，是上一项 `app-ui-groups` 的既有未提交改动，本轮未触碰。

## 6. 测试与构建结果

全部使用仓库内 `.runtime\dotnet\dotnet.exe`；未运行 VM。

| 项目 | 结果 | 日志 |
|---|---|---|
| `app-v4-deploy`（20 项，其中新增 4 项） | **20 passed, 0 failed** | [app-merge-deploy.log](../../artifacts/build/app-merge-deploy.log) |
| `app-v4-live`（20 项） | **20 passed, 0 failed** | [app-merge-live.log](../../artifacts/build/app-merge-live.log) |
| `app-v4-l10n` | **2050/2050 checks passed** | [app-merge-l10n.log](../../artifacts/build/app-merge-l10n.log) |
| `app-v4-lifecycle` | **370/370 checks passed** | [app-merge-lifecycle.log](../../artifacts/build/app-merge-lifecycle.log) |
| `app-v4-draft` | **64 passed, 0 failed** | [app-merge-draft.log](../../artifacts/build/app-merge-draft.log) |
| `app-v4-client` | **18 passed, 0 failed** | [app-merge-client.log](../../artifacts/build/app-merge-client.log) |
| `app-v3-mcp` | **55/55 + 231/231 checks passed** | [app-merge-mcp.log](../../artifacts/build/app-merge-mcp.log) |
| App Release x64（`WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore --no-incremental`） | **0 Warning(s), 0 Error(s)** | [app-merge-build.log](../../artifacts/build/app-merge-build.log) |

新增/更新的 `app-v4-deploy` 测试：

1. `composer.merge_target_resolution_rules`：`ResolveTarget` 对 null/坏草稿 id/空列表/新建（base0→1, count1）/同 id active 优先于 Provider 绑定/所选 Provider 绑定合并（base current→current+1, count+1）/另一 Provider 各自绑定/未绑定或未注册 Provider 新建/同 id 组替换不增计数/重复 Provider 记录取列表首条 active/retired 忽略/revision 0 与 `long.MaxValue` 返回 null/`FindActiveForProvider` 边界。
2. `composer.merge_two_drafts_same_provider`：`fan_preview`（`v4.slider_row`）首次 rev1 base0；`power_preview`（`v4.action_tile`）选同一 `fan.provider` 得到 `deploymentId=fan_preview, base=1, rev=2, groups.Count=2, 顺序 [fan_preview, power_preview]`，`fan_preview` 组 JSON 与 rev1 逐节点相等；record 经 Hub JSON parser 往返后，再更新 `fan_preview` 得 rev3 base2 替换原位置且 `power_preview` 逐节点不变；再更新 `power_preview` 得 rev4 base3 替换且 `fan_preview` v2 不变；所有请求重组后仍通过 `ControlV4Validator`，无 `draftSchemaVersion`，新组 item `stateRev=0`。
3. `composer.merge_preserves_groups_limits_and_mismatch`：Hub JSON 往返的多组 record（`stateRev:2`、`ackOpId:"op-1"` 与 `v4.action_tile` 静态 props）合并新组后，未修改组在 wire JSON 中与原始组逐节点相等且 stateRev/ackOpId/props 保留，新组无 ack 且 stateRev=0；16 组时追加第 17 组 `ExceedsGroupLimit=true` 且 Compose 本地拒绝 `too_many_groups`，替换 `g05` 保持 16 组顺序唯一并允许；15+1=16 允许；已有 >16 组拒绝；已有重复组 id 拒绝 `duplicate_id`；合并时坏 provider/标题/排序、BaseRevision 与 DeploymentId 不一致、已有 revision 0、retired existing、非法 existing group 分别映射既有错误；同槽位改绑合法新 Provider 保留 groups；合法未注册 Provider 新建成功。
4. `ui.approval_dialog_merges_existing_provider_groups`：源码断言 dialog 不再使用 `hadExisting/currentBase/FormatRevisionLine`；初始解析使用 `FindActiveById(_activeDeployments, draftItem.Id)`、`FindActiveForProvider(_activeDeployments, defaultProviderId)` 与 `registered[0]` 默认；Provider Combo/输入变化调用 `ApplyProviderChange/RefreshProviderDefaults/RefreshTargetDisplay`，仅当标题/排序仍为默认时更新（`titleWasDefault/orderWasDefault`、`lastDefaultTitle/lastDefaultOrder`）；提交写入 `target.DeploymentId/BaseRevision/ExistingDeployment`；`FormatTargetLine` 使用新/合并/替换三键与 `target.GroupCount`/`NextRevision`；`revision_conflict` 调用 `RefreshDeploymentForIdAsync(target.DeploymentId)` 并重新 `ResolveTarget` 刷新提示；成功提示按 `target.IsMerge` 选择部署 ID；`FetchDeployContextForDraftAsync` 保留完整列表/合并 GET 回退；`too_many_groups` 显式短文案；对话框无模板 ID/内部字段；审批门槛仍 ready+validation ok。
5. 原有 `ui.source_approval_button_dialog_and_readonly_preview` / `ui.loc_deploy_copy_bilingual_and_about_blank` 同步更新：保留新/更新/替换键与默认 Provider 断言，新增 4 个中英键精确文案与英文无 CJK/全角校验。

## 7. 未实机项（后续 VM 验证）

本轮未运行 VM、未启动 WinUI App、未截图/UIA；以下留待实机：

1. 真实 C# Hub + 已部署 `fan.provider` 的 active deployment 上，审批第二张草稿（不同 `group.id`）真实走 `PUT /control/v1/deployments/{existing}` 返回 200，新 revision 的 blueprint 同时包含旧组与新组；`/v4/snapshot` 展示同一 Provider 下多组，已部署区只首卡显示 `回滚…/停用…`。
2. 再次审批修改后的旧组草稿：真实替换同 id 组且其它组保留；若旧组 item 带非零 `stateRev`/`ackOpId`，Hub 对其余组初始状态、Provider 运行时 tracker/pending/lane 按规范重建（注意升级会重置该 Provider 全部 tracker，属 Hub 既有行为）。
3. 真实 Hub 上 Provider 改绑/冲突：同槽位改为另一未绑定 Provider 成功；改为已绑定 Provider 返回 `provider_deployment_conflict` 并显示既有短文案；旧 draft.Id 为 retired 返回 `deployment_retired`。
4. 外部并发写入导致 `409 revision_conflict` 时，对话框刷新 target.deploymentId 最新 revision/组数/替换提示并重试成功；新建槽位冲突时提示从“首次部署”切换为“更新部署/替换”。
5. 16 组上限在真实 Hub 的界面路径：追加第 17 组本地显示“最多 16 个控件组…”且不发请求；替换已有组成功；总 active groups >64 时 Hub `too_many_groups` 既有 422 文案。
6. 640 DIP / 100%/125%/150% DPI 与 Light/Dark 主题下，动态提示行（长部署 ID/组名）、Provider 切换后的 title/order 默认更新、合并/新建成功提示与错误行不裁切、不覆盖用户手改 title/order。
7. 多 Provider/多部署并存时列表顺序、同一 Provider 多组刷新后预览卡顺序与 `Rollback/Retire` 对话框仍针对正确部署、草稿保留。

## 8. 风险与假设

1. **一致性由 helper 与 Composer 双重保证**：UI 提交时重新 `ResolveTarget` 并把 `ExistingDeployment` 交给 Composer；Composer 校验 `DeploymentId/BaseRevision` 必须与 `ExistingDeployment` 一致，防止陈旧 UI 构造错 base。若对话框打开期间后台轮询改变了列表，提交前会重解析到最新 target；提示行在提交/冲突时同步刷新（后台轮询本身不主动改对话框提示，最长 2 秒滞后，但不会导致错误请求）。
2. **重复 Provider 记录陈旧列表**：Hub 保证 Provider 唯一绑定；若客户端列表因异常含多条同 Provider active 记录，`FindActiveForProvider` 取列表首条，`DeploymentManagement.FindForProvider` 的歧义保守逻辑仍用于已部署区管理按钮。
3. **替换提示使用草稿标题**：替换同 id 组时提示“替换“{draftTitle}””；若草稿改名，提示显示新组标题而非旧标题，提交内容与提示一致。
4. **现有组再验证失败按 App 拒绝**：hub 返回的 record 本应已通过 parser；若手工/损坏 DTO 进入 Composer（测试或未来调用方），现有组再序列化/验证失败会返回 `validation_failed`/`invalid_existing_deployment`，不会丢组继续提交。
5. **请求总大小**：多组合并后请求仍受 256 KiB 帧上限约束，Composer 在发送前本地拒绝 `payload_too_large`；Hub 端仍有自身请求体与总 active groups(64)/provider(32)/槽位(64) 限额，按既有错误码映射。
6. **Hub 线缆协议未变**：使用既有 `PUT /control/v1/deployments/{id}` 与 `IReadOnlyList<ControlGroupV4>`，无新增字段/端点；`HubControlClient` 未改。旧 Python Hub 无 `manageToken` 时审批按既有“后台服务未运行或不支持部署”处理，不会进入合并流程。
7. **共享工作树**：测试/构建在含上一项 `app-ui-groups` 未提交改动的当前工作树完成；最终集成前建议在 settled tree 复跑第 6 节命令。日志均为本任务 `artifacts/build/app-merge-*`。
