# v4 控件组页 UI 重做方案与落地记录（两分区 · 组名为王 · 外标签卡）

日期：2026-12-29（Asia/Shanghai）

范围：仅 App 视图层与文案、相关测试、本报告与部署管理报告、`artifacts/build/app-ui-*` 日志。未使用 VM、未 git commit、未修改 Hook / C# Hub / Python / MCP / Draft store / 审批 composer / App lifecycle，未触碰 About 页（保持空白），未引入外部信息。

## 1. 用户反馈原文要点

1. “之前说过用控件代表功能语义，尽量少啰嗦，现在控件组的新 ui 又有了这个问题，待审草稿就是个预览，有必要写那么多解释么”（当前页面存在页面长说明、每区大段说明、“仅预览：…”、“待审草稿按…”，以及“验证：通过”等重复信息）。
2. “为什么把具体控件原语的名字加粗放大？后面还写原语的代码？这里是控件组，写控件组的名字，让用户直接能快速分别哪个控件是什么功能，不是让你写技术细节的”。
3. “待审草稿也可以省区，就预览、已部署两个分区即可。”
4. “不同工具组之间视觉区分太弱，像我发图 2 做参照，在一个控件组外套一个标签框来设计”。
5. 同时完成上文未完成列表第 1 项：已部署控件的停用 / 回滚管理 UI。

## 2. 当前 UI 问题分析

对照截图 `artifacts/e2e/v4-native-03-controls-light.png` 与旧实现（`SliderAreaPage.xaml(.cs)`、`V4ReadOnlyRenderer.cs`）：

1. **说明文字压过控件本身**：页面标题下有 `cg_desc` 长句；草稿分区标题是“待审草稿（仅预览）”，标题下还有 `cg_drafts_note` 长说明；已发布区有 `cg_preview_note` 长说明；每个草稿还有“验证：通过”和“组件 ID：… · 名称：…”两行。用户打开页面只想“认控件、看预览、必要时批准”，这些文字把信息层级拉平，页面显得啰嗦。
2. **标题抓错重点**：旧条目第一行把模板类型名（“滑条行”“操作磁贴”）加粗放大，后面跟原语代码 `v4.slider_row`，第二行才是“组件 ID + 名称”。用户看到的视觉重点是技术分类而不是“这个控件组叫什么、做什么”。
3. **分区命名与顺序不符合心智**：草稿被叫成“待审草稿（仅预览）”，已发布区没有独立标题；用户要求只保留“预览”（草稿）与“已部署”（live）两个分区，且预览在上、已部署在下。
4. **条目区分度弱**：每个 group 直接平铺在页面背景上，只有内部 358 DIP 预览表面自带边框；多个组之间没有外层“标签框”，扫描时缺少分组边界，也没有地方放该组自己的动作。
5. **已部署控件没有管理入口**：客户端早已实现 `RetireAsync` / `RollbackAsync` / `GetDeploymentAsync(id, rev)`，但页面只有草稿的“批准并部署…”，已部署控件无法停用或回滚（未完成列表第 1 项）。

## 3. 设计与文案规则

### 3.1 页面结构：只保留两个分区

- 页面标题仅“控件组”（`cg_title`）。
- 两个分区，固定顺序：
  1. **预览**（`cg_section_preview` → “预览” / “Preview”）：待审草稿卡片，右上保留“刷新”与部署提示行。
  2. **已部署**（`cg_section_deployed` → “已部署” / “Deployed”）：live 控件卡片（或旧 v2 legacy 回退卡片 / 空态 / 错误态）、管理动作提示行。
- 分区标题为 18 DIP SemiBold，标题旁可带一个 12 DIP 次要色数量（如 `预览 4`、`已部署 1`），加载/空/错误时不显示数量，避免干扰。
- 删除：`SaDescText`（页面长说明）、`SaPreviewNote`、`SaDraftsNote`、`SaDraftsTitle`（旧“待审草稿（仅预览）”标题）。旧键 `cg_desc`、`cg_preview_note`、`cg_drafts_title`、`cg_drafts_note`、`cg_draft_meta_fmt`、`cg_draft_validation_*`、`cg_entry_identity_fmt` 等从 `Loc.cs` 删除。
- 草稿 loading / empty / error 文案缩短为：“正在加载预览…” / “暂无草稿” / “暂时无法读取草稿，请稍后重试。”（英文 Loading preview… / No drafts yet / Drafts are unavailable right now. Try again later.）。
- 已部署 loading / empty / error / 截断沿用原有短句，仍保证状态正确。

### 3.2 组名为王的信息层级

每个条目（草稿与已部署共用）头部：

| 层级 | 内容 | 样式 |
|---|---|---|
| 主标题 | 控件组名称：草稿取 `draft.Title`（回退“未命名草稿”），live 取 `group.Title`（回退“未命名控件”） | 16 DIP SemiBold，主文字色，可换行、最多 2 行、省略号 |
| 状态（可选） | 草稿小徽标：“草稿”/“待审”/“状态未知”；live 在顶部小号 muted 行显示 Provider 名称 + 在线点 + 在线/离线 | 11 DIP 徽标 / 11.5 DIP 次要色 |
| 次要标识 | `ID <group id>`（如 `ID power_preview`、`ID fan_preview`）；缺失时 `ID 未知 ID` | 11.5 DIP 次要色，单行省略 |
| 动作（右侧） | 草稿：仅 ready + 验证通过时的“批准并部署…”；已部署：“回滚…”（仅 revision > 1）与“停用…” | 12 DIP 紧凑按钮，`MinWidth=0`，不抢标题空间 |

- **不显示**：模板类型名（滑条行/操作磁贴…）、原语代码（`v4.slider_row` 等）、`v4.*` 任何字符串、验证结果、模板标签、内部元数据（stateRev/ackOpId/seq/digest 等）。模板本地化键仅保留在 `ControlPreviewTemplates` 内部用于分类测试，不进入 UI。
- 预览表面内部仍按 Hook 真实外观绘制行内组标题（`slider_row` / `slider_with_state` / `action_tile` / `split_tile`，`info_row` 按 Hook 不重复标题）。这是“控件实际长什么样”，不是技术细节；用户已确认可保留。因此卡片里可能看到组名在头部一次、在 358 DIP 实际预览表面内一次。

### 3.3 每个控件组外套独立标签框

`V4ReadOnlyRenderer.BuildPreviewEntry(entry, actions)` 渲染统一外卡：

- 外层 `Border`：`CornerRadius = 10`、`BorderThickness = 1`、`Padding = 16`、`HorizontalAlignment = Stretch`；背景 `CardBackgroundFillColorDefaultBrush`（回退 `LayerFillColorDefaultBrush`），边框 `CardStrokeColorDefaultBrush`（回退 `ControlStrokeColorDefaultBrush`），Light/Dark 均由主题资源决定，无硬编码颜色。
- 头部 `Grid`：`*`（信息）+ `Auto`（动作）。信息列包含可选的 Provider 小号行、组名 + 徽标行、`ID …` 行；动作列由页面注入（草稿批准按钮或已部署管理按钮组），垂直居中靠右。外卡/头部容器保持可命中，所有静态文本、徽标与预览表面由 `Static<T>` 或 `NewText/NewBorder/NewStack/NewGrid` 设为不可命中、不可聚焦；只有页面注入的按钮可交互。
- 预览表面为第二层：保持与 Control Center 对齐的 358 DIP 固定宽度、17 DIP 内边距、8 DIP 圆角、`CardBackgroundFillColorSecondaryBrush` 内层背景、只读五模板水平模拟；`IsHitTestVisible=false`、`IsTabStop=false`，无按钮/滑块/事件/命令/网络/设备调用。
- 条目间距：`SaDraftsPanel` / `SaGroupsPanel` Spacing = 12；预览区与已部署区分区间距 22（≥20）。
- 主题切换：保留 `ActualThemeChanged` 订阅/退订、`RefreshThemedContent`（清 `_renderedMode/_renderedSignature` 后 `RenderCurrentState`）、`EnsureThemeFresh` 与 `OnTick` 兜底；live、legacy 与草稿卡片一起重建，所有 Brush 每次构建实时查询。

### 3.4 动作规则

- 草稿：仅 `entry.CanApproveAndDeploy`（`ready_for_review` + `validation.ok == true`）时在卡片头部显示“批准并部署…”；其余状态无动作。批准确认框、Provider 默认值、边界说明、CAS 冲突处理与部署逻辑保持；确认框摘要精简为“草稿：名称（ID）”，不再列模板类型/代码；revision 行改为“首次部署：第 1 版 / 更新到第 N+1 版（当前第 N 版）”。
- 已部署：每个 Provider 对应其唯一 active deployment；管理动作仅放在该 Provider 的第一张组卡头部（多组同部署不重复）。`回滚…` 仅在 active revision > 1 时显示；`停用…` 始终可见。不添加“其他功能/…”等占位按钮。
- 短提示：
  - 部署成功：“已部署：Power preview · 第 1 版”（`cg_deploy_success_fmt`）。
  - 停用成功：“已停用：<组名>”。
  - 回滚成功：“已回滚：<组名> · 第 N 版”。

### 3.5 新增/保留文案键（中英成对，英文无 CJK/全角）

| 键 | zh-CN | en-US |
|---|---|---|
| `cg_section_preview` | 预览 | Preview |
| `cg_section_deployed` | 已部署 | Deployed |
| `cg_entry_id_fmt` | ID {0} | ID {0} |
| `cg_provider_line_fmt` | {0} · {1} | {0} · {1} |
| `cg_drafts_loading` | 正在加载预览… | Loading preview… |
| `cg_drafts_empty` | 暂无草稿 | No drafts yet |
| `cg_drafts_error` | 暂时无法读取草稿，请稍后重试。 | Drafts are unavailable right now. Try again later. |
| `cg_deploy_summary_fmt` | 草稿：{0}（{1}） | Draft: {0} ({1}) |
| `cg_deploy_new_revision_fmt` | 首次部署：第 1 版 | First deployment: revision 1 |
| `cg_deploy_update_revision_fmt` | 更新到第 {0} 版（当前第 {1} 版） | Update to revision {0} (current revision {1}) |
| `cg_deploy_success_fmt` | 已部署：{0} · 第 {1} 版 | Deployed: {0} · revision {1} |

（管理动作与对话框文案见 `v4-deployment-management-ui.md`。）

## 4. 实现落点

| 文件 | 改动 |
|---|---|
| `src/app-v3/Views/SliderAreaPage.xaml` | 两分区结构（预览在上、已部署在下）；移除 `SaDescText`、`SaPreviewNote`、`SaDraftsNote`、`SaDraftsTitle`；新增 `SaPreviewSectionTitle` / `SaDeployedSectionTitle` / 数量文本 / `SaDeployedStatusText`；`SaStateCard` 移入已部署区；面板间距 12、分区间距 22 |
| `src/app-v3/Views/SliderAreaPage.xaml.cs` | `ApplyLanguage` 只设置短标题；`ShowLoading/ShowError/ShowEmpty` 适配两分区；`RenderV4Live` 为每个 provider 解析 active deployment 并构建卡片动作；`RenderDraftsState` 将批准按钮作为卡片头部动作注入；审批摘要/成功提示精简；主题刷新与轮询逻辑保留；新增部署管理流程（见部署管理报告） |
| `src/app-v3/Views/V4ReadOnlyRenderer.cs` | 删除模板类型/模板代码/验证结果/长身份文案的元数据头；新增 `NewCard`、`BuildCardHeader`、`BuildProviderLine`、`BuildProviderEmptyCard`；统一 `BuildPreviewEntry(entry, actions)` 外卡 + 头部 + 预览表面；五模板几何与只读模拟保持不变 |
| `src/app-v3/Views/ControlPreviewModel.cs` | 新增纯逻辑 `DeploymentManagement`（provider↔deployment 匹配、active 查询、可回滚判断、历史候选上限 31、本地时间格式化）；原 entry/group/模板分类与草稿权威校验不变 |
| `src/app-v3/Services/Loc.cs` | 删除旧长说明/模板元数据文案键；新增短分区、ID、Provider 行、管理动作/对话框/错误文案键；中英一一对应 |
| `tests/app-v4-live/Program.cs`、`AppV4LiveTests.csproj` | 测试 19 → 20 项：更新分区/卡片/文案/源码断言，新增 `preview.two_sections_card_layout_and_copy_hierarchy`；引入 `HubControlClient.cs` 链接以编译 `DeploymentManagement` |
| `tests/app-v4-deploy/Program.cs` | 测试 14 → 16 项：更新批准入口源码断言，新增 `ui.deployment_management_helpers_and_history_bounds` 与 `ui.deployed_management_dialogs_and_actions`，补充管理文案键族与语义检查 |
| `tests/app-v4-l10n/Program.cs` | 更新第 11 节两分区/短文案/部署摘要/管理文案精确断言，移除已删除键断言 |

## 5. 验证结果

所有命令使用仓库内 `.runtime\dotnet\dotnet.exe`；完整输出见日志。

| 项目 | 结果 | 日志 |
|---|---|---|
| `app-v4-live` | **20 passed, 0 failed** | [app-ui-tests.log](../../artifacts/build/app-ui-tests.log) |
| `app-v4-deploy` | **16 passed, 0 failed** | 同上 |
| `app-v4-lifecycle` | **370/370 checks passed** | 同上 |
| `app-v4-draft` | **64 passed, 0 failed** | 同上 |
| `app-v4-client` | **18 passed, 0 failed** | 同上 |
| `app-v3-mcp` | **55/55 + 231/231 checks passed** | 同上 |
| `app-v4-l10n` | **2032/2032 checks passed** | [app-ui-l10n.log](../../artifacts/build/app-ui-l10n.log) |
| App Release x64（`WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore --no-incremental`） | **0 Warning(s), 0 Error(s)** | [app-ui-build.log](../../artifacts/build/app-ui-build.log) |

`app-v4-live` 新增/更新的关键断言：

- 两分区顺序（`SaPreviewSection` 在 `SaDeployedSection` 前）与标题；“控件组”之外无页面长说明、无 `SaPreviewNote/SaDraftsNote/SaDraftsTitle`；每个卡片使用 12 间距、外层卡片圆角 10 / 内边距 16 / 1 px 边框 / 主题背景与边框；分区间距 22。
- 卡片头：组名 16 SemiBold（Wrap + MaxLines 2 + 省略号）、`ID {0}` 小号次要色单行、草稿徽标、Provider 紧凑在线/离线行；renderer 不含模板名/`v4.*` 模板代码/验证文案。
- 共享渲染：`BuildPreviewEntry(entry, actions)` 内部先 `BuildCardHeader` 后 `BuildPreviewSurface`；预览表面仍为 358 DIP / 17 DIP 内边距 / 8 圆角、五模板只读、不可命中/不可聚焦、无按钮/事件/命令/网络/设备；pending/busy 仍为静态标记、权威 checked/value 不变。
- 草稿仅 `CanApproveAndDeploy` 注入批准动作；已部署卡片由 `DeploymentManagement.FindForProvider` 匹配后注入管理动作，多组 provider 只在首卡放动作；`回滚…` 受 `CanRollback`（active 且 revision > 1）控制，`停用…` 存在；无占位动作。
- 主题：`ActualThemeChanged` 订阅/退订、重建行、无静态 Brush 缓存、页面无硬编码颜色；About 页保持空 `<Grid x:AboutRoot />`。

`app-v4-l10n`：`cg_*` 键族中英齐备、英文无 CJK/全角；两分区标题、ID 格式、短状态、部署摘要与成功提示、管理文案精确匹配；`SliderAreaPage.xaml(.cs)`、`V4ReadOnlyRenderer.cs`、`ControlPreviewModel.cs`、`ControlDraftPreviewLoader.cs` 无硬编码 CJK 可见文案。

## 6. 未实机项与残余风险

1. **640 DIP / 100%–150% DPI 实机视觉未跑**：本轮未使用 VM、未启动 WinUI 截图。按源码计算 640 宽窗口扣除 188 DIP 导航与页面/卡片内边距后，卡片内容区约 372 DIP，可容纳 358 DIP 预览表面；头部 `* + Auto` 且按钮 `MinWidth=0`，长组名可换行 2 行省略。仍需实机确认中英文长标题、双按钮不溢出/不遮挡。
2. **Light/Dark 运行时切换实机未看**：主题资源与重建链路保持，颜色全部走 `ThemeBrush`/`ThemeResource`；实机需确认外卡 `CardStrokeColorDefaultBrush` 在浅/深色的清晰度与内层表面区分度（若偏弱可换更强描边键，本轮未改设计 token）。
3. **真实 Hub 三态未实机**：（a）草稿/待审/失效草稿；（b）live 在线/离线、多组同部署、长 Provider 名；（c）旧 Hub 无 manageToken / Hub 停止时管理按钮隐藏但 live 预览仍显示。以上由模型/源码测试覆盖，实际窗口截图待补。
4. **预览表面内组名与卡片头组名重复**：为保留 Control Center 真实外观，行/磁贴模板内部仍绘制组标题，因此同一卡片刻两次组名；这是需求允许的“实际控件样子”，如后续产品希望去重，可移除 `BuildSurfaceTitle` 调用（改动仅一处）。
5. **共享工作树**：验证在含其他并行 agent 改动的当前工作树完成（例如 `artifacts/` 下其他未跟踪产物）；最终集成前建议在 settled tree 复跑本报告第 5 节命令。
