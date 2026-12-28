# v4 App 侧 P1/P4 边界补完与实证测试

日期：2026-12-28（+08:00）

范围：App 侧边界与测试；未使用 VM、未 git commit、未引入任何外部项目信息。未改 `McpPage`、`Mcp/*`、`Drafting/ControlGroupDraftStore.cs`、`V4HubClient.cs`、`WrapPanel.cs`、Hook/Python/Hub/MCP 后端、发布脚本或发布文档。共享工作树中的 `src/renderer-v2/Hook/deck_primitives_v4.cpp` 改动来自并行 agent，本任务未触碰。

## 1. 结论

本轮完成 v4 live 视图二次 fail-closed、草稿加载器权限异常修复、草稿整表 Error 安全断言、英文/硬编码文案审计、ThemeResource/可读性源码收紧与无副作用契约测试。App Release x64 全量重建 **0 warnings / 0 errors**；全部指定 C# 测试通过。

## 2. 改动文件

| 文件 | 改动 |
|---|---|
| `src/app-v3/Views/V4LiveViewBuilder.cs` | 对 DTO 重新走 `ControlV4Validator.ValidateGroup` 校验 props/id/slot/title/枚举/数值/文本；增加 provider/group id 去重与格式/标题检查；pending 增加 `opId`、互斥字段、有限数/量化/目标 kind 检查 |
| `src/app-v3/Views/ControlDraftPreviewLoader.cs` | 用 `File.GetAttributes` 严格探测目录，权限/IO 异常不再被 `Directory.Exists` 吞成 Empty，统一落入无详情 Error |
| `src/app-v3/Views/SliderAreaPage.xaml.cs` | 草稿刷新 `finally` 增加 generation 守卫，旧页面/旧代际不能清掉新刷新互斥 |
| `src/app-v3/Views/V4ReadOnlyRenderer.cs` | 移除全部硬编码颜色/自建 `SolidColorBrush`，缺失资源时保留主题默认；tile 增加 `MaxWidth=300`；标题/文本 `MaxLines+CharacterEllipsis`；行/tile 的合法超大 spacer 做渲染级宽度钳制（64/32 DIP）避免 640 DIP 下横向挤压 |
| `src/app-v3/Services/Loc.cs` | 仅补 `ca_dlg_save` 的 en-US：“Save”（关闭既有 P1 缺口），zh/en 键集达到 295/295 完全对齐 |
| `tests/app-v4-live/Program.cs` | 6 → 13 项测试；新增边界/重复/非法 props/pending/权限/损坏/文案/主题/可读性/无副作用断言 |
| `tests/app-v4-l10n/Program.cs` | 765 → 1423 项 checks；新增全英文键无 CJK/全角标点、键集对齐、`ca_dlg_save`、预览/loading/empty/error 精确双语、9 个 UI 源文件硬编码扫描、About 空白断言 |
| `docs/reviews/v4-app-edge.md` | 本报告 |
| `artifacts/build/app-edge-*.log` | 本轮测试与构建日志 |

未改 `AboutPage.xaml/.cs`；验证其仍仅为空白根 Grid，无文字/图片/链接或附加资源。

## 3. 边界行为与修复

### 3.1 v4 live 视图（`V4LiveViewBuilder`）

- **空/缺失输入**：`null` snapshot、`Providers=null`、空 providers 均产出空视图，不抛异常；`ChooseDisplay` 在“有可用快照但无内容”时走 Empty，在完全无快照时走 Error。
- **provider**：跳过 `null`、非法/重复 id、超长/控制符/双向文本标题、越界 order；缺失/空白标题保留为空标题，`V4ReadOnlyRenderer` 显示本地化 `cg_unnamed`（“未命名控件”/“Unnamed control”）。离线 `Online=false` 保留。
- **全坏组/部分坏组**：坏组被丢弃；同一 provider 的合法组保留。全坏组时保留 provider 占位并显示本地化 `cg_group_empty`（“暂无可用控件”/“No controls available”），不显示空白、不显示内部错误码或非法数据。`null` provider 条目被跳过。
- **重复**：同 provider 重复 group id 只保留首个；重复 item id、重复 slot、`null` item、空 items、空 group title 使该组整组 fail-closed；重复 provider id 只保留首个。
- **props 校验修复**：此前已知 kind 的非 slider 项只做槽位/kind 检查，非法 props 可能进入视图。现在把 DTO 投影重新交给权威 `ControlV4Validator.ValidateGroup`，覆盖必填项、闭集字段、枚举、glyph 白名单、文本长度/控制符、slider 有限数/范围/量化、spacer 0..480/非负/固定 0 等。`480` 合法被接受，`480.001`/负数/NaN/Infinity 整组拒绝。
- **pending**：未知类型、错误目标 kind、click trailing 带 toggle pending、commit 非 slider、desired 越界/未量化、`opId` 非法、Deadline 非有限、commit/toggle 字段混用均整组拒绝；不保留任何 pending 元数据。
- **未知 kind/模板/缺必填槽/错 kind** 沿用并加强，整组 fail-closed。
- **截断**：`Truncated` 标志原样透传，页面使用既有本地化 `cg_truncated`。
- 视图永远只持有/展示权威 checked 与 slider 文本，pending 仅作等待胶囊，不读取 `Desired*` 替换权威值。

### 3.2 草稿加载器与草稿区 UI

- **目录不存在/无草稿**：缺失 root/drafts 或 root 为普通文件 → `Empty`，不创建 root；空白 rootOverride → 通用 `Error`。
- **权限异常修复**：`Directory.Exists` 会把 `UnauthorizedAccessException` 吞成 false，导致被拒绝访问的 drafts 目录被误显示为“暂无待审草稿”。改为 `File.GetAttributes` 严格探测，权限/IO 异常进入外层 catch → 整表 `Error`；ACL 拒绝测试验证 Error，恢复权限后 Loaded。
- **部分/全部损坏**：任一草稿损坏即使其他草稿健康，`ListDrafts` 抛错，整表 `Error`，**不渲染任何健康或半成品卡片**（保持整表 fail-closed）。
- **bad JSON / unknown fields / 超限**：测试在同步更新 meta `baseSha256` 后覆盖 envelope，确保真正进入 schema 校验而非仅命中哈希不匹配；坏 JSON、`provider`/`truncated` 未知字段、超过 64 KiB 上限均整表 Error。
- **不暴露路径/异常**：`ControlDraftLoadResult` 仅 `State/Changed/Signature/Drafts` 四个属性；无 Message/Path/Error 详情；`Signature` 不含 root 绝对路径；Error 时 `Drafts` 为空、`Signature=null`；页面 `RenderDraftsState` 在任何非 Loaded 状态先清空卡片，Error 仅设置 `L("cg_drafts_error")`，无异常/路径拼接。
- **恢复**：修复损坏文件后下一次加载恢复 Loaded。
- **generation 修复**：`RefreshDraftsAsync` 的 `finally` 只有 `gen == _draftsGeneration` 才清 `_draftsRefreshing`，防止离开页面/重新加载时旧任务破坏新任务互斥。

### 3.3 文案与主题/可读性

- `SliderAreaPage.xaml/.cs`、`V4LiveViewBuilder.cs`、`V4ReadOnlyRenderer.cs`、`ControlDraftPreviewLoader.cs`、`AboutPage.xaml/.cs`、`McpPage.xaml/.cs` 扫描：无任何 CJK 硬编码；C# 中可见文案赋值无“非空字面量”（除空串清空）；XAML 无静态非空 `Text/Content/...` 属性；renderer 不向 `NewText` 传字面量，`NewIcon` 仅 PUA glyph。McpPage P4 新文案全部经 `Loc`，P4 英文字符串无 CJK/全角标点。
- `Loc.cs`：zh/en 均 **295 键**、键集完全一致；全部 en 值非空、非键名、无 CJK/全角标点；`ca_dlg_save="Save"` 已补。新增精确断言覆盖“仅预览”（`cg_preview_note`、`cg_drafts_title`、`cg_drafts_note`）、loading、empty、error、draft empty/loading/error。
- About：`AboutPage.xaml` 仅空白 `Grid x:Name="AboutRoot"`，无文字/图片/按钮/链接/URL/附加字样；code-behind 仅 `InitializeComponent`，被测试锁定。
- Theme/HC：`V4ReadOnlyRenderer.cs` 不再含 `Microsoft.UI.Colors.*`、`new SolidColorBrush` 或硬编码浅色 fallback；全部通过 `ThemeBrush(key)` 从 `Application.Current.Resources` 查主题资源，缺失时不设置本地 Brush、继承 WinUI 默认主题样式。覆盖卡片/边框/主次文本/强调/accent 文本/控件填充与描边/Subtle/成功/警告/危险等主题键。
- DPI/640 DIP：tile 仍为 300 DIP（640 DIP 扣页面/卡片内边距后内容宽约 528 DIP，可容纳 300 DIP tile），新增 `MaxWidth=300`、tile title/group/provider title 2 行 + `CharacterEllipsis`、`v4.text maxLines` 透传 `TextTrimming.CharacterEllipsis`、tile 内 label 限宽 276、状态文字限宽、info row grow 文本限 276；合法但超大的 spacer 在渲染层钳制（行 64 DIP、tile 32 DIP），builder 仍接受规范上限 480 DIP。源码断言检查页面无固定数值宽、水平滚动禁用、文本换行。
- 无副作用契约：`V4LiveViewBuilder`/`V4ReadOnlyRenderer`/`ControlDraftPreviewLoader` 无网络/进程/设备/注册表/剪贴板/文件写/事件订阅调用；loader 仅 `ListDrafts()` + `ReadDraft()`；页面仅 `_v4Hub.FetchSnapshotAsync` 与既有 `_hub.FetchAsync`，仅有 `Loaded/Unloaded/_timer.Tick` 三个订阅与 XAML 两个 chrome 按钮；`V4HubClient` 仅 GET、无重定向、禁用代理。

## 4. 自动化结果（全部实跑）

| 项目 | 命令 | 结果 | 日志 |
|---|---|---|---|
| `app-v4-live` | `.runtime\dotnet\dotnet.exe run --project tests\app-v4-live\AppV4LiveTests.csproj -c Release --no-restore` | **13 passed, 0 failed, 13 total** | [app-edge-tests.log](../../artifacts/build/app-edge-tests.log) |
| `app-v4-draft` | 同上工程 `ControlGroupDraftStoreTests.csproj` | **63 passed, 0 failed, 63 total** | 同日志 |
| `app-v4-client` | 同上工程 `AppV4ClientTests.csproj` | **18 passed, 0 failed, 18 total** | 同日志 |
| `app-v3-mcp` | 同上工程 `McpTests.csproj` | **55/55 + 231/231** | 同日志 |
| `app-v4-l10n` | `.runtime\dotnet\dotnet.exe run --project tests\app-v4-l10n\AppV4L10nTests.csproj -c Release --no-restore` | **1423/1423 checks passed** | [app-edge-l10n.log](../../artifacts/build/app-edge-l10n.log) |
| App Release x64 | `.runtime\dotnet\dotnet.exe build src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore --no-incremental` | **0 warnings / 0 errors** | [app-edge-build.log](../../artifacts/build/app-edge-build.log) |

`app-v4-live` 13 项：`loc.v4_live_keys_bilingual`、`loc.v4_edge_draft_copy_bilingual`、`live.view_model_templates_primitives_spacer_pending`、`live.fail_closed_and_legacy_fallback_selection`、`live.boundaries_all_bad_duplicates_props_pending`、`live.source_readonly_and_render_contract`、`live.source_theme_readability_and_tile_bounds`、`live.source_no_write_device_process_network_calls`、`live.source_ui_copy_audit_and_about_blank`、`draft.loader_spacer_blank_and_other_primitives`、`draft.source_spacer_no_placeholder`、`draft.loader_fail_closed_states_and_corruption`、`draft.loader_permission_denied_fail_closed`。

## 5. 未测项（需后续 VM agent 实机矩阵）

- 未启动真实 WinUI App/未部署 VM/未截图/未跑 UIA：Light/Dark/High Contrast、英文界面、125%/150% DPI 与 640 DIP 下的真实 tile 换行/标题省略/状态胶囊/长单位/超大 spacer 视觉未实机确认。
- 草稿区真实渲染的 Error/Empty/Loading 切换、权限拒绝后的 UI 文案与刷新按钮状态未实机确认（已由纯逻辑/源/ACL 测试覆盖）。
- 真实 Hub/provider 的离线、恢复、截断、全坏组、未知 pending、轮询重建、滚动/焦点保持未实机确认。
- 未做真实 Dark/HC 对比度采样；仅源码级移除硬编码浅色并保留主题资源。
- 未运行发布/publish，未跑 Python/Hook 测试。

## 6. 残余风险与注意事项

1. **tile 仍为 300 DIP 固定宽**：为不破坏现有实机布局，仅加 `MaxWidth`、文本截断与 spacer 渲染钳制；`WrapPanel` 以无限宽测量子项且不在本次写范围，窗口窄于约 356 DIP 时仍可能横向挤压。640 DIP/125%/150% DPI（逻辑宽不变）下 300 DIP tile 可容纳。
2. **spacer 视觉钳制**：规范允许 fixed/grow spacer 宽达 480 DIP；视图层接受但渲染层在行/tile 内分别限制到 64/32 DIP 以避免 640 DIP 溢出。若产品要求在宽屏按 480 DIP 精确绘制 spacer，需要后续按可用宽度做响应式布局或改 `WrapPanel`。
3. **主题资源查找**：`ThemeBrush` 在 `Application.Current.Resources` 找不到键时不设本地 Brush、走 WinUI 默认样式；应实机确认 Dark/HC 下全部关键资源在 Application 级可解析。
4. **view 层校验开销**：`V4LiveViewBuilder` 对每个组重建临时 JSON 调权威 validator，再序列化签名；上限 64 组/256 KiB 下应可接受，但极端规模在 UI 线程每秒执行，需实机观察。
5. **草稿读路径 tmp 目录**：root+drafts 存在但 tmp 缺失时 `new ControlGroupDraftStore` 仍会补建 tmp（既有行为，未改）；权限测试使用临时目录 ACL，在标准 Windows 宿主通过。
6. **共享工作树**：测试/构建期间 Hook 文件被其他 agent 修改；结果对应当时共享树快照，App 侧测试不依赖该 Hook。最终发布前建议 lead 在 settled tree 复跑。
7. **全坏组占位**：全坏组 provider 仍显示为“暂无可用控件”卡片而非整体 Empty；这是保留“provider 存在但无可显示组”的显式失败关闭行为，若产品希望完全隐藏该 provider 可再调整。
