# v4 App 控件组页预览界面重做（已发布控件 + 待审草稿）

日期：2026-12-28（Asia/Shanghai）

范围：仅修改 App 视图层、`Services/Loc.cs`、`tests/app-v4-live/**`、`tests/app-v4-l10n/**`、本报告与 `artifacts/build/app-preview-*` 日志。未使用 VM、未 git commit、未改 About 页（保持空白）、未改 Hook/Python/MCP 后端/Draft store/`V4HubClient`/发布脚本，未引入任何外部项目信息。共享工作树中 `src/hub-native/**` 等其他 agent 的改动与本轮无关。

## 1. 目标与结论

用户反馈：控件组页的已发布控件与待审草稿预览没有像“总览预览”那样模拟控件在 Control Center 中的实际样子；需要垂直滚动列表，每条为“模板类型 + 组件 id/名称/标题 + 水平模板预览容器”，待审草稿与已发布控件使用同一个模板渲染器，不再在草稿区竖排原语。

本轮完成：

- 新增 UI 无关的统一预览模型 `ControlPreviewEntry` / `ControlPreviewGroup`，已发布 group 与草稿记录都映射为同一结构；草稿重新序列化后强制通过权威 `ControlV4Validator.ValidateGroup`，再走与 live 相同的 item 投影，任何模板/身份/属性/验证失败均 fail-closed，不显示半成品。
- `SliderAreaPage` 保留原垂直 `ScrollViewer` 与全部加载/空/错/重试/截断/刷新/草稿 loading/empty/error 状态；已发布区改为紧凑 Provider 标题行（名称 + 在线/离线，不再用厚重大卡片包住整个 provider），其下每个 group 一条平铺预览条目。
- `V4ReadOnlyRenderer` 重写为统一只读模板预览渲染器：每条先画两行元数据头（本地化模板名、原模板 id 次要文字、组件 id 与名称；草稿追加草稿/待审徽标与验证结果），再画 358 DIP 宽的水平模板预览表面，真实水平布局五种模板。
- 全部预览元素 `IsHitTestVisible=false` / `IsTabStop=false`，只使用 `Border` / `Grid` / `StackPanel` / `TextBlock` / `FontIcon` 与自绘轨道/thumb，不创建真实 `Button` / `Slider` / `ToggleButton` 等交互控件，无事件/handler/设备/网络/写入调用；pending/busy 仅为静态等待胶囊，checked/value 只取权威字段。
- 主题颜色全部通过每次重建实时查询 `Application.Current.Resources` 的 `ThemeBrush`，无静态 Brush 缓存、无硬编码颜色；保留 `ActualThemeChanged` 重建与 `_renderedTheme != ActualTheme` 兜底，主题切换时已发布条目与草稿条目一起重建。
- 文案更新为“已发布控件与待审草稿均为 Control Center 外观的只读预览，不驱动设备；草稿不会安装或运行”，新增中英成对模板类型名与字段标签；英文无 CJK/全角标点。
- 测试扩充至 live 18 项，并全量通过 l10n / draft / client / mcp 与 App Release x64 构建（0 warnings / 0 errors）。

## 2. 统一预览条目模型

文件：`src/app-v3/Views/ControlPreviewModel.cs`（新增，纯逻辑，无 WinUI 依赖）。

| 类型 | 字段/职责 |
|---|---|
| `ControlPreviewSource` | `Published` / `ReviewDraft` |
| `ControlPreviewTemplateKind` | `Unsupported`、`SliderRow`、`SliderWithState`、`ActionTile`、`SplitTile`、`InfoRow` |
| `ControlPreviewTemplates` | 模板 id ↔ kind 闭集映射、本地化键（`cg_tpl_*`）、仅已知模板返回原模板 id |
| `ControlPreviewGroup` | `Id`、`Title`、`Template`、`TemplateKind`、已校验的 `Items: V4LiveItemView[]`、`Previewable`、`HasVisibleControls` |
| `ControlPreviewEntry` | `Source`、published 的 `ProviderId/ProviderTitle/ProviderOnline/ProviderOrder`、draft 的 `DraftStatus/DraftValidationOk`、共享 `Group` 及转发属性 |
| `ControlPreviewStyle` | 纯展示决策：按钮 tone（仅 variant + 权威 checked）、trailing tone、等待态 Loc key、权威 slider ratio |
| `ControlPreviewBuilder` | `FromPublished`、`FromLive`、`FromDraft`、`FromDrafts` |

草稿映射链路（`FromDraft`）：

1. 先校验 id（`[a-z][a-z0-9_.-]{0,47}`）、title（非空白、无控制符/双向文本、≤64 scalar）与模板闭集；无效时使用安全空值显示本地化回退，不把原始非法字符带入 UI。
2. 记录 `ValidationOk == false` 直接不可预览；`ValidationOk == null`（未验证）或 `true` 且 envelope 通过权威校验时可预览。
3. 用 `Utf8JsonWriter` 严格重建封闭 group 文档（`id/title/template/items`，item 加 `stateRev:0`，props 全字段逐一写出，非有限数会抛出并 fail-closed），调用 `ControlV4Validator.ValidateGroup(groupBytes)`。
4. 把验证后的 `ControlGroupV4` 转成 `V4GroupView`，再调 `V4LiveViewBuilder.BuildGroupForPreview`，与 live 共用同一套槽位规则、二次权威 schema 校验和 item 投影（slider 量化/范围、spacer 0..480、glyph/枚举/闭集 props 等）。
5. 只有完整通过的条目才有 `Items` 和 `Previewable=true`；未知模板、坏 props、校验失败、坏 id/title、空草稿都得到 `Previewable=false` 且 `Items` 为空，渲染器显示“不支持预览 / 无可用控件”。有效 envelope 但所有控件 `visible=false` 仍 `Previewable=true`、`HasVisibleControls=false`，显示“暂无可用控件”。

`V4LiveViewBuilder` 仅新增：`V4LiveProviderView.Id`、`V4LiveGroupView.Id`（供元数据头显示组件 id/分组），以及 `BuildGroupForPreview(V4GroupView)` 封装；原有 live fail-closed / pending 校验逻辑未改。`ControlDraftPreviewLoader` 删除旧 `ControlDraftPreviewKind/Node/Model` 原语分类代码，保留只读加载、严格目录探测、整表 Error 与无路径/异常泄露。

草稿渲染不再走页面里的 `BuildDraftCard/BuildDraftItem/BuildDraftSlider/BuildDraftIcon/BuildDraftText/BuildDraftButton/BuildDraftTrailingButton/BuildDraftSpacer`；`RenderDraftsState` 直接循环 `_draftEntries` 调 `V4ReadOnlyRenderer.BuildPreviewEntry(entry)`。已发布区由 `RenderV4Live` 动态生成 `FromPublished(provider, group)` 后调同一个 `BuildPreviewEntry`。legacy v2 回退（`RenderSnapshot/BuildGroupCard/...`）原样保留。

## 3. 布局尺寸与 Hook / Control Center token 对齐

参考：`src/renderer-v2/Hook/deck_v4_renderer.cpp`、`deck_primitives_v4.cpp`、`deck_v4_theme.h`，以及实测截图基线 `artifacts/e2e/v4-theme-app-06-light-controls-clean-after-return.png`、`v4-drag-02-after-drag-right.png`。

### 3.1 表面几何

| 项 | App 预览取值 | Hook / 实测依据 |
|---|---|---|
| 模板预览表面宽 | `PreviewSurfaceWidth = 358` DIP | Control Center L1 host 实测约 358 DIP |
| 表面左右内边距 | `PreviewSurfacePadding = 17` DIP | 内部内容宽 324 DIP（358 − 2×17） |
| 内部内容宽 | `PreviewContentWidth = 324` DIP | Hook 传 `contentWidth ≈ 324` |
| tile 行宽 | `TileSurfaceWidth = 300` DIP | 用户要求 action/split 磁贴约 300 DIP；旧 300 DIP tile 宽度延续 |
| 行高 | `RowHeight = 36` DIP | Hook slider/info row `MinHeight(36)` |
| tile 行高 | `TileHeight = 48` DIP | Hook action/split row `MinHeight(48)` |
| 表面圆角 | 8 DIP；内控件 4 DIP | 外层贴合 App 卡片圆角；Hook `MakeSurface` / button `CornerRadius(4)` |
| 行/tile 列间距 | 6 DIP | Hook `kRowGap = 6.0` |
| 行标题最大宽 | 88 DIP；font 12、单行省略 | Hook `kRowTitleMax = 88`、`MakeTitleBlock` 12 |
| tile 标题最大宽 | 72 DIP；font 12、单行省略 | Hook `kTileTitleMax = 72` |
| action tile 按钮 | 128 × 48 DIP | Hook `v4.action_tile` action `Width(128)` / `Height(48)` |
| split tile 控件 | 144 × 48 DIP，主段 star + more 段 30 DIP + 1 DIP 分隔线 | Hook `v4.split_tile` action `Width(144)`；split primitive `moreCol 30`、divider 1×(上下 6 margin) |
| slider_with_state 状态按钮 | 高 36、最小宽 56 DIP | Hook row state `Height(36)` / `MinWidth(56)` |
| info row action 按钮 | 高 36、最小宽 64 DIP | Hook info action `Height(36)` / `MinWidth(64)` |
| trailing 图标按钮 | 32 × 32 DIP，glyph 16 | Hook trailing `32×32`、`MakeGlyphIcon(16)`；按钮 glyph 16 |
| 按钮文字/内边距 | 13 DIP SemiBold，水平/垂直内边距 10/6，content 间距 6 | Hook `MakeButtonLabel(13)`、`StyleHitButton(10,6,10,6)`、`Spacing(6)` |
| slider 主体 | 最小宽 96、高 32；轨道区最小宽 80；内部数值文本 12 DIP、右对齐、左 margin 8、MinWidth 32 | Hook `SliderVisual` `MinWidth(96)`、`m_slider.MinWidth(80)`、`valueText 12/Margin 8/MinWidth 32` |
| slider 在 grow spacer 下 | 固定宽 120 DIP；否则 star | Hook `slider_row/with_state`：grow spacer 时 `mfe.Width(120)` + auto 列，否则 star |
| 图标 | small 12 / medium 16 / large 20 | Hook `IconSizeFor` |
| 文本排版 | title 15 SemiBold / body 13 / caption 11 / value 13 SemiBold | Hook `TextVisual::TypographyFor` |
| info row grow 文本 | 最大宽 168 DIP；非 grow star 且 MinWidth 48 | Hook info row `MaxWidth(168)` / `MinWidth(48)` |
| tile caption | grow 最大宽 84，否则 star 省略；文本最大宽 120 | Hook tile label `MaxWidth(84)`（grow）否则 star |
| spacer 渲染上限 | 行 64 DIP / tile 32 DIP，grow 用 star + MinWidth | 延续 App 边界安全，防止合法 480 DIP spacer 在 640 DIP 窗口挤出横向裁切 |

### 3.2 五模板水平布局

1. `slider_row`：`标题（Hook 行内标题） → lead icon → spacer（fixed/grow/hidden） → slider（轨道 + 填充 + thumb + 数值%，`showValue=false` 隐藏） → value 文本（右对齐最大 96） → trailing 32×32 图标按钮`。pending/busy 仅在对应 item 下方追加静态等待胶囊/状态文本，不改变权威数值。
2. `slider_with_state`：同一 `BuildSliderTemplate(withState:true)`，顺序 `标题 → lead → spacer → slider → state 按钮（高 36、最小宽 56） → value 文本`；与 Hook 源码顺序一致（spacer 在 slider 前，grow 时把 slider/state 推向右，贴近实测 CC 截图“风扇状态”一行）。
3. `action_tile`：300 DIP 横向行 `标题 → spacer → action 按钮（128×48） → badge 图标 → caption label`；强调按钮用 `AccentFillColorDefaultBrush` + `TextOnAccentFillColorPrimaryBrush`，圆角 4、描边/填充接近 Hook；非强调标准按钮用 `ControlFillColorDefaultBrush` + `ControlStrokeColorDefaultBrush`，subtle 用 `SubtleFillColorSecondaryBrush`，danger 用 `SystemFillColorCriticalBrush`，standard checked（split/state）用 `Checked` tone（subtle 填充 + 描边），accent checked 保持 accent。
4. `split_tile`：同一 `BuildTileTemplate(split:true)`，split 控件 144×48 单边框内 `主段（Star，居中 glyph+label，内边距 10/6/6/6） + 1 DIP 分隔线（上下 6 留白） + more 段（30 DIP，居中 12 DIP moreGlyph，`moreEnabled=false` 时 0.5 透明度）`；前面同样有标题、spacer、badge、caption。
5. `info_row`：`lead icon → spacer → text（grow 时 MaxWidth 168，否则 star 且 MinWidth 48，maxLines 透传 1..3） → Details/action 按钮（高 36、最小宽 64，右对齐）`；按 Hook 不在行内重复组标题（组标题已在元数据头）。

### 3.3 元数据头与 Provider 标题行

- Provider 标题行：`BuildProviderHeader` 为单行 Grid：名称（15 SemiBold，单行省略）+ 成功/离线图标 + 在线/离线文案（12 次要色），无卡片背景/边框/大内边距；`Provider Groups=0` 时显示 `cg_group_empty` 次要文本。
- 条目元数据头（`BuildMetadataHead`，无外层卡片）两行：
  - 第 1 行：本地化模板类型名（13 SemiBold，单行省略）+ 原模板 id（11 次要色，如 `v4.slider_row`，仅已知闭集显示）；草稿条目最右追加 `草稿` / `待审` 徽标（待审用 accent）。
  - 第 2 行：`组件 ID：<id> · 名称：<title>`（12 次要色，最多 2 行 + 省略号；id/title 缺失时回退 `未知 ID` / `未命名控件` / `未命名草稿`）；草稿条目最右追加 `验证：通过/未验证/失败`（11 次要色，右对齐单行）。
  - 不显示 token/seq/hash/stateRev/ackOp/errorCode；模板 id 仅已知五模板显示。
- 预览表面本身是唯一带背景/边框的圆角容器（`CardBackgroundFillColorSecondaryBrush` 优先、缺失时回退 `CardBackgroundFillColorDefaultBrush`；`CardStrokeColorDefaultBrush` 1 DIP；圆角 8；内边距 17；宽 358，左对齐；离线已发布条目表面 0.6 透明度）。条目根无卡片包装。

### 3.4 主题与只读/等待态

- 渲染器仍只通过 `ThemeBrush(key)` 每次构建时查询 `Application.Current.Resources`，无 `Microsoft.UI.Colors.*`、无 `new SolidColorBrush`、无静态 Brush/字典缓存；资源缺失时不设置本地 Brush、交给 WinUI 默认主题样式。
- 使用的主题键：`CardBackgroundFillColorDefaultBrush/SecondaryBrush`、`CardStrokeColorDefaultBrush`、`TextFillColorPrimaryBrush/SecondaryBrush`、`AccentFillColorDefaultBrush`、`AccentTextFillColorPrimaryBrush`、`TextOnAccentFillColorPrimaryBrush`、`ControlFillColorDefaultBrush`、`ControlStrokeColorDefaultBrush`、`SubtleFillColorSecondaryBrush`、`SystemFillColorSuccessBrush/CautionBrush/CriticalBrush`。
- 所有元素由 `Static<T>` 统一设置 `IsHitTestVisible=false`、`IsTabStop=false`；渲染器无 `new Button/Slider/ToggleButton/...`、无 `Click/Tapped/... +=`、无 `Command=`、无 `Storyboard/DoubleAnimation/DispatcherTimer`、无网络/设备/进程/文件写调用。
- pending/busy：`WrapWithStatus` 在 item 下加静态胶囊（pending 用 `cg_v4_pending` + caution 色，busy 用 `cg_v4_busy` + 次要色）与 `statusText`；`AuthoritativeChecked` / `AuthoritativeSliderValue` / `AuthoritativeSliderText` 是渲染唯一来源，不读取 `DesiredToggle` / `DesiredValue`，不使用 `Props.Checked` 作为状态颜色依据。
- `SliderAreaPage` 保留 `OnLoaded` 订阅 / `OnUnloaded` 退订 `ActualThemeChanged`、`OnActualThemeChanged → RefreshThemedContent`、清 `_renderedMode/_renderedSignature`、`RenderCurrentState` 同时重建 live/legacy 与草稿区、`EnsureThemeFresh` 与 `OnTick` 兜底。

## 4. 文案变更（`Loc.cs`）

更新：

- `cg_desc`：中“已发布控件与待审草稿均以 Control Center 外观只读预览，不驱动设备。”；英“Published controls and review drafts are shown as read-only previews in their Control Center appearance; nothing here drives your devices.”
- `cg_preview_note`：中“仅预览：上方控件按 Control Center 实际外观只读模拟，不会更改或驱动你的设备。”；英“Preview only: the controls above are a read-only simulation of their Control Center appearance and never change or drive your devices.”
- `cg_drafts_note`：中“待审草稿按与已发布控件相同的 Control Center 模板外观只读预览；草稿不会安装或运行。”；英“Review drafts use the same read-only Control Center template preview as published controls; drafts are never installed or run.”

新增中英成对键：

| 键 | zh-CN | en-US |
|---|---|---|
| `cg_tpl_slider_row` | 滑条行 | Slider row |
| `cg_tpl_slider_with_state` | 滑条与状态 | Slider with state |
| `cg_tpl_action_tile` | 操作磁贴 | Action tile |
| `cg_tpl_split_tile` | 分裂磁贴 | Split tile |
| `cg_tpl_info_row` | 信息行 | Info row |
| `cg_tpl_unknown` | 未知模板 | Unknown template |
| `cg_entry_identity_fmt` | 组件 ID：{0} · 名称：{1} | Component ID: {0} · Name: {1} |
| `cg_unknown_id` | 未知 ID | Unknown ID |
| `cg_preview_unsupported` | 不支持预览 | Preview unavailable |
| `cg_preview_no_controls` | 无可用控件 | No controls available |

英文全部无 CJK / 全角标点；`cg_*` 键在 zh/en 映射中成对存在。About 页未改，仍只有空白 `Grid x:Name="AboutRoot"`，无文字/图片/链接/URL/署名。

## 5. 测试与构建

| 项目 | 结果 | 日志 |
|---|---|---|
| `app-v4-live`（`tests/app-v4-live/AppV4LiveTests.csproj`） | **18 passed, 0 failed** | [app-preview-tests.log](../../artifacts/build/app-preview-tests.log) |
| `app-v4-draft`（`tests/app-v4-draft/ControlGroupDraftStoreTests.csproj`） | **64 passed, 0 failed** | 同上 |
| `app-v4-client`（`tests/app-v4-client/AppV4ClientTests.csproj`） | **18 passed, 0 failed** | 同上 |
| `app-v3-mcp`（`tests/app-v3-mcp/McpTests.csproj`） | **55/55 + 231/231 checks passed** | 同上 |
| `app-v4-l10n`（`tests/app-v4-l10n/AppV4L10nTests.csproj`） | **1559/1559 checks passed** | [app-preview-l10n.log](../../artifacts/build/app-preview-l10n.log) |
| App Release x64（`WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore --no-incremental`） | **0 Warning(s), 0 Error(s)** | [app-preview-build.log](../../artifacts/build/app-preview-build.log) |

`app-v4-live` 18 项：

1. `loc.v4_live_keys_bilingual`
2. `loc.v4_edge_draft_copy_bilingual`
3. `loc.v4_preview_copy_and_template_keys_bilingual`（新增文案与模板键中英对齐、英文无 CJK/全角）
4. `live.view_model_templates_primitives_spacer_pending`（并校验 provider/group id 与 `FromLive` 统一 entry）
5. `live.fail_closed_and_legacy_fallback_selection`
6. `live.boundaries_all_bad_duplicates_props_pending`
7. `preview.unified_live_draft_entry_model`（新增：live/draft 共享 entry/group 字段；五模板分类与本地化名；草稿固定/grow/hidden spacer；pending/busy 不乐观；坏模板/坏 props/坏数值/坏 id/title/验证失败 fail-closed 且无部分 items；单个坏草稿不影响其他草稿）
8. `preview.five_template_layout_metadata_and_style`（新增：五模板 switch、358/17/324/300/36/48 几何、Hook 按钮/滑块/trailing 尺寸、五模板列顺序、spacer grow 星列、metadata 本地化模板名/原 id/两行 id-title/草稿状态与验证、非法条目先 fail-closed、统一 entry 无来源分支）
9. `preview.draft_shared_renderer_no_vertical_primitives`（新增：页面/loader 移除旧草稿竖排原语渲染；草稿区与已发布区都用 `BuildPreviewEntry`；草稿模板视觉无 source 分支；不可预览走 `cg_preview_unsupported`/`cg_preview_no_controls`；legacy v2 回退仍在）
10. `live.source_readonly_and_render_contract`（更新：统一 renderer 覆盖五模板/八原语、无交互控件/事件/命令/网络/设备、静态工厂、权威状态、pending、无内部元数据、无 WrapPanel）
11. `live.source_theme_readability_and_preview_geometry`（更新：无硬编码颜色/自建 Brush、主题键、五模板表面/元数据几何与截断、spacer 钳制、640 DIP 文本上限）
12. `live.source_theme_runtime_refresh_and_no_brush_cache`（保留：`ActualThemeChanged` 订阅/退订、去重清理、live/legacy/draft 重建、`ActualTheme !=` 兜底、renderer 无静态 Brush 缓存、About 空白）
13. `live.source_no_write_device_process_network_calls`（保留并纳入 `ControlPreviewModel.cs` 纯文件审计、只读 store API、严格目录探测、Error 无异常文本）
14. `live.source_ui_copy_audit_and_about_blank`（保留并纳入 `ControlPreviewModel.cs` 无硬编码 CJK/非空字面 UI 文案；模板键经 `ControlPreviewTemplates.LocalizationKey` 全枚举双语解析；About 空白）
15. `draft.loader_spacer_blank_and_shared_mapping`（更新：loader 草稿经 `FromDraft` 映射；fixed/grow/hidden spacer；五模板草稿覆盖八种原语）
16. `draft.source_unified_renderer_and_spacer`（更新：旧 `ControlDraftPreviewModel/Kind` 移除；共享 `BuildSpacerElement` 处理 hidden/grow/fixed、透明无占位文本；草稿 loading/empty/error 文案与 Error 重置 `_draftEntries`）
17. `draft.loader_fail_closed_states_and_corruption`（保留）
18. `draft.loader_permission_denied_fail_closed`（保留）

`app-v4-l10n` 更新第 11 节新增 `cg_desc`/模板名/字段标签/fail-closed 文案中英精确断言与 `cg_*` 键族检查；第 12 节扫描纳入 `ControlPreviewModel.cs`（无硬编码 CJK/字面量）；第 13 节主题契约保留且通过（renderer 每轮查询资源、无静态 Brush 缓存、无硬编码 hex、About 空白）。

## 6. 改动文件

- `src/app-v3/Views/ControlPreviewModel.cs`（新增）：统一 entry/group/source/template 模型、纯样式决策、live/draft 映射与草稿权威校验。
- `src/app-v3/Views/V4ReadOnlyRenderer.cs`（重写）：统一只读模板渲染器（Provider 标题行、两行 metadata head、358 DIP 预览表面、五模板水平布局、自绘只读 slider/button/split/badge/wait pill）。
- `src/app-v3/Views/V4LiveViewBuilder.cs`：新增 provider/group id 与 `BuildGroupForPreview`；原有校验逻辑未动。
- `src/app-v3/Views/SliderAreaPage.xaml/.cs`：已发布区改紧凑 provider 行 + 共享 entry 渲染；草稿区改共享 entry 渲染；移除旧草稿竖排原语构建代码；保留状态/轮询/主题刷新/legacy v2 回退。
- `src/app-v3/Views/ControlDraftPreviewLoader.cs`：删除旧 `ControlDraftPreviewKind/Node/Model`；保留只读加载与错误映射。
- `src/app-v3/Services/Loc.cs`：更新 `cg_desc`、`cg_preview_note`、`cg_drafts_note`，新增 10 个中英模板/字段/fail-closed 键。
- `tests/app-v4-live/AppV4LiveTests.csproj` / `Program.cs`：纳入 `ControlPreviewModel.cs`；14 → 18 项测试。
- `tests/app-v4-l10n/Program.cs`：新增文案/键/源文件审计。
- `docs/reviews/v4-controls-preview-redesign.md`：本报告。
- `artifacts/build/app-preview-tests.log`、`app-preview-l10n.log`、`app-preview-build.log`：本轮日志。

## 7. 未实机项（需 lead 部署后复验）

按分工本轮未使用 VM、未启动 WinUI App / 未截图 / 未跑 UIA；以下需部署本轮 App 后实机确认：

1. 640 DIP 及常见窗口宽度 / 100%、125%、150% DPI 下：Provider 紧凑行、两行 metadata 头、358 DIP 预览表面与 300 DIP tile 行无横向裁切；长 id/title、长 caption、value 文本省略号生效。
2. Light/Dark 与运行时 Light→Dark→Light：358 表面、五模板按钮/滑块/轨道/thumb/边框/文字/等待胶囊/草稿徽标全部随主题正确刷新，无旧 Brush 残影；缺失主题资源键时是否按 WinUI 默认样式可读。
3. 真实 Hub 的 5 模板 provider groups（不同数据组合：有/无 lead/value/badge/label、grow/fixed/hidden spacer、长标题/长单位、忙碌/离线/禁用/待确认 commit 与 toggle）实际视觉与 Control Center 并排对比；确认 slider 轨道/thumb 位置与 value% 在 0%、100%、中间值正确。
4. 真实草稿库：草稿/待审/未验证/验证失败/超长标题/空库/损坏/权限拒绝的 UI 展示；确认草稿区不再出现竖排原语；确认损坏草稿在整表 Error 与可预览草稿隔离之间的实际表现（store 当前整表 fail-closed 行为未改）。
5. 旧版 v2 回退（无 v4 provider 仅有 legacy rows/tiles）仍显示既有摘要卡片，主题切换正常。
6. 页面滚动位置/焦点/重建在每次 1 秒轮询、刷新与主题切换时无异常抖动；legacy 与 v4 切换不闪烁。

## 8. 假设与残余风险

1. **固定 358 DIP 表面**：按 Control Center L1 host 实测固定宽绘制；若窗口内容区窄于约 358 DIP（极端窄窗/大字号缩放），仍可能横向挤压；页面 `HorizontalScrollBarVisibility=Disabled` 保持，未做响应式缩放。
2. **视觉为近似模拟**：Hook 使用真实 WinUI `Slider`/`Button`/token ARGB（如 Light bg 0xB3FFFFFF、checked 0x26000000），App 预览受“只用 ThemeResource/实时查询、无硬编码颜色”约束，改用 App 现有主题资源键与自绘轨道/thumb/按钮边框；浅/深色具体明暗、按钮 hover 无关（静态）、split 标准 checked 的灰度与 Hook token 可能存在细微色差，需实机对照。
3. **Hook 标题重复**：为贴近 Control Center 的实际行外观，`slider_row/slider_with_state/action_tile/split_tile` 在预览表面内也绘制组标题（Hook 行为），因此与元数据头的名称/标题重复一次；`info_row` 按 Hook 不绘制行内标题。如产品希望表面不再重复标题，可移除 `BuildSurfaceTitle` 调用。
4. **草稿校验开销**：`FromDraft` 每个草稿做一次严格序列化 + 权威 `ValidateGroup` + `BuildGroupForPreview` 二次校验；上限 64 草稿 × 每草稿 64 KiB 量级。`FromDrafts` 仅在 `RefreshDraftsAsync` 发现草稿签名变化并加载成功时执行一次，结果缓存在 `_draftEntries`，主题重建只复用缓存条目、不重复校验；数据签名不变时不重建。
5. **主题资源键依赖**：`CardBackgroundFillColorSecondaryBrush`/`CardBackgroundFillColorDefaultBrush`/`ControlFillColorDefaultBrush` 等键沿用上一轮实机已验证可解析的集合；若某键在特定 Windows 版本缺失，`ThemeBrush` 返回 null 并回退默认样式（表面 fallback 到 default 卡背景；按钮无背景时仍可读但弱化）。
6. **草稿 id/title 回退**：非法草稿 id/title 不在 UI 展示原文，改为 `未知 ID` / `未命名草稿` 并整体不可预览；验证失败草稿保留合法安全 id/title 用于识别，但 surface 明确显示“不支持预览 / 无可用控件”。
7. **共享工作树**：测试与构建时工作树包含其他并行 agent 的 `src/hub-native/**` 等改动；本轮验证针对当前共享树状态，最终发布前建议在 settled tree 复跑第 5 节命令。
