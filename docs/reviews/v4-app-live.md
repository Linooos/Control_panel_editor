# v4 App 控件组实时展示与草稿 spacer 修复

日期：2026-12-28（+08:00）

范围：`src/app-v3/Views/SliderAreaPage.xaml.cs`、新增 `src/app-v3/Views/V4LiveViewBuilder.cs` / `V4ReadOnlyRenderer.cs`、`src/app-v3/Views/ControlDraftPreviewLoader.cs`、`src/app-v3/Services/Loc.cs`（仅新增 `cg_v4_pending`、`cg_v4_busy` 两条双语键）、新增 `tests/app-v4-live/**`、本文件、`artifacts/build/app-v4-live*.log`。未改 `V4HubClient.cs`（现有只读 GET 客户端已满足要求）、`McpPage`、`Mcp/*`、`McpRuntimeService`、`Drafting/ControlGroupDraftStore.cs` 或 Hook/Python；未运行 VM、未 git commit、未写 attribution/license。

## 1. 实现摘要

### 1.1 控件组页同时轮询 v4 与 legacy v2

- `SliderAreaPage` 持有 `V2HubClient` 与 `V4HubClient`，同一 `DispatcherTimer`（1 秒）触发；每次刷新并行调用 `_hub.FetchAsync(ct)` 与 `_v4Hub.FetchSnapshotAsync(ct)`，仅使用 loopback GET 与 discovery 的 `readToken`。成功轮询间隔 1 秒；无响应退避 2/5/15 秒；离开页面 `OnUnloaded` 停止 timer、取消并释放 `CancellationTokenSource`。
- `_refreshing` 防重入；`_generation` 在 `OnLoaded`/`OnUnloaded` 递增，异步返回先校验 `_loaded && gen == _generation`，旧页面/旧代际结果不会覆盖新页面。
- 新增纯逻辑 `V4LiveViewBuilder`：
  - 把已校验的 `V4SnapshotView` 转成 UI 无关的只读视图模型；按 `provider.order` 升序、同序按用户标题稳定排序；保留 provider 标题/在线状态/空组/分组顺序。
  - 视图层再次按模板 SLA 做 fail-closed：未知模板、缺必填槽、重复槽/id、错 kind、非法 spacer、非法 slider 数值、非法 pending 均跳过坏组或坏 item，不崩溃；不需要在页面重新解析 props JSON。
  - `ChooseDisplay` 决定展示源：有 v4 provider 时 `Live` 优先；否则有 legacy v2 内容时 `Legacy`；两者均为可解析的空快照时 `Empty`；没有任何可用快照时 `Error`。legacy-only 环境仍走原有 v2 卡片/示意路径。
  - 签名（`ComputeSignature`）只包含展示相关数据，不含 `seq`/token/端口/hash；签名未变化时页面不重建控件组视觉，避免无谓打断滚动/焦点。
- 页面不展示 token、端口、seq、hash、provider/group ID、模板 ID、stateRev、ackOpId 或 errorCode。v4 模式复用现有页头/状态卡/预览提示/截断提示；`truncated=true` 显示“控件较多，部分内容未显示”。provider 离线时状态文字+图标显示“离线”，预览整体降透明度；无分组显示“暂无可用控件”；加载/错误/空态沿用本地化通用文案与“重试”按钮。

### 1.2 只读示意渲染：8 原语 + 5 模板

- 新增 `V4ReadOnlyRenderer`，全部预览元素经统一静态工厂创建并设置 `IsHitTestVisible=false`、`IsTabStop=false`；只使用 `Border`/`Grid`/`StackPanel`/`TextBlock`/`FontIcon`/`ProgressBar`/`WrapPanel` 等展示元素，不创建 `Button`/`ToggleButton`/`Slider` 等交互控件，无事件订阅、无 Command、无网络/进程/设备调用，无动画。
- 8 原语：
  - `v4.button` / `v4.state_button` / `v4.split_state_button`：静态表面、图标、文本、checked 标记、split more 区与 `moreEnabled` 透明度；`checked` 只取权威值。
  - `v4.icon`、`v4.text`：尺寸/排版/色调映射，长文本换行，`maxLines` 生效。
  - `v4.slider`：始终显示权威 `value` + `unit` 与 `ProgressBar`（min/max 防御性校验），**不显示 pending 的目标值**。
  - `v4.slider_trailing_button`：静态图标按钮外观，toggle checked 只取权威值。
  - `v4.spacer`：透明无内容；`visible=false` 不渲染不占位；固定宽用 `Width/MinWidth`，`grow=true` 放入 Grid Star 列并用 `MinWidth` 保留基准宽度；不可命中、不可聚焦。
- 5 模板均消费可选 `spacer` 槽：
  - `v4.slider_row`：lead / spacer / main / value / trail；
  - `v4.slider_with_state`：lead / spacer / main / value / state；
  - `v4.info_row`：lead / spacer / text / action；
  - `v4.action_tile` / `v4.split_tile`：badge / title / spacer / action，可选 label；tile 组用项目已有 `Controls.WrapPanel` 排列，卡片固定宽 300 DIP，长按钮文案限宽换行。
- pending：存在 `Pending` 时只在控件下方追加静态等待胶囊（时钟图标 + `cg_v4_pending`，不改变 checked/slider 权威值，不显示“已确认”）；模型 `busy=true` 且无 pending 时显示 `cg_v4_busy` 静态胶囊；`statusText` 只作小字纯文本展示，不展示 `errorCode` 或自由错误文案。
- 视觉沿用现有 `ThemeResource`（`CardBackgroundFillColorDefaultBrush`、`CardStrokeColorDefaultBrush`、`TextFillColorSecondaryBrush`、`AccentFillColorDefaultBrush`、`SystemFillColor*` 等），用户可见文案来自 `Loc`，不出现协议/内部标识。

### 1.3 草稿预览 spacer 修复

- `ControlDraftPreviewLoader.cs` 新增纯分类模型 `ControlDraftPreviewModel.Describe` / `ControlDraftPreviewNode`：显式识别 `v4.spacer` 为 `Spacer`（而非默认不支持），携带 `Visible`、`SpacerWidth`（0..480 钳制）、`SpacerGrow`；其余 7 原语映射与原来一致。
- `SliderAreaPage.BuildDraftItem` 改为按分类模型分派；`v4.spacer` 调用新增 `BuildDraftSpacer`：
  - `grow=true`：透明 `Border` 放入 `Grid` 的 `Star` 列，`MinWidth` 保留基准宽度；
  - 固定宽：透明 `Border` 设置 `Width/MinWidth`；
  - `visible=false` 由 `node.Visible` 直接返回 `null`；
  - 该分支不创建任何 `TextBlock`、不调用 `Loc`、不含占位文案（不再出现“此控件暂不支持预览”），父预览容器保持 `IsHitTestVisible=false` / `IsTabStop=false`。
- 其余 7 原语继续走原有 `BuildDraftSlider/Icon/Text/Button/TrailingButton`，外观与非交互行为不变。

### 1.4 Loc

仅新增两条成对键（靠近现有 `cg_*`）：

| key | zh-CN | en-US |
|---|---|---|
| `cg_v4_pending` | 等待确认… | Waiting for confirmation… |
| `cg_v4_busy` | 处理中… | Working… |

未改其它既有键；新渲染器的全部 `L(...)` 键均存在于双语表。

## 2. 自动化验证（宿主）

全部日志位于 `artifacts/build/`，均为本轮新生成的 `app-v4-live*.log`：

| 项目 | 命令 | 结果 | 日志 |
|---|---|---|---|
| 新 v4 App live/loader/source 测试 | `.runtime\dotnet\dotnet.exe run --project tests\app-v4-live\AppV4LiveTests.csproj -c Release` | **6 passed, 0 failed** | [app-v4-live-tests.log](../../artifacts/build/app-v4-live-tests.log) |
| App x64 Release 构建 | `.runtime\dotnet\dotnet.exe build src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore` | **0 warnings / 0 errors** | [app-v4-live-build.log](../../artifacts/build/app-v4-live-build.log) |
| `tests/app-v4-l10n`（含并行 agent 的 Loc 扫描） | `.runtime\dotnet\dotnet.exe run --project tests\app-v4-l10n\AppV4L10nTests.csproj -c Release --no-restore` | **765/765 checks passed** | [app-v4-live-l10n.log](../../artifacts/build/app-v4-live-l10n.log) |
| `tests/app-v4-client` | `.runtime\dotnet\dotnet.exe run --project tests\app-v4-client\AppV4ClientTests.csproj -c Release --no-restore` | **18 passed, 0 failed**（18/18） | [app-v4-live-client.log](../../artifacts/build/app-v4-live-client.log) |
| `tests/app-v4-draft`（含并行 agent 并发/租约测试） | `.runtime\dotnet\dotnet.exe run --project tests\app-v4-draft\ControlGroupDraftStoreTests.csproj -c Release --no-restore` | **63 passed, 0 failed**（63/63） | [app-v4-live-draft.log](../../artifacts/build/app-v4-live-draft.log) |
| `tests/app-v3-mcp` | `.runtime\dotnet\dotnet.exe run --project tests\app-v3-mcp\McpTests.csproj -c Release --no-restore` | **55/55 + 231/231 checks passed** | [app-v4-live-mcp.log](../../artifacts/build/app-v4-live-mcp.log) |

`tests/app-v4-live` 覆盖点：
1. `loc.v4_live_keys_bilingual`：两条新键中英文存在、英文无 CJK。
2. `live.view_model_templates_primitives_spacer_pending`：构造包含 5 模板 / 8 原语 / 固定与 grow spacer / visible=false spacer / 多个 provider 的 snapshot 模型；断言 provider 顺序、在线离线、空 provider 保留、8 原语与 5 模板齐全、grow 基准宽、visible=false 元数据、slider 权威值/单位为 `40%` 而非 pending `45`、state_button/trailing 在 `Pending.DesiredToggle=true` 时权威 checked 仍为 false、split checked 权威 true、签名稳定/随权威值变化。
3. `live.fail_closed_and_legacy_fallback_selection`：未知模板、缺必填槽、重复槽、错 kind、非法 spacer、非法 pending 等组均被跳过且保留同 provider 的合法组；`ChooseDisplay` 覆盖 live 优先、legacy 回退、空与错误全组合。
4. `live.source_readonly_and_render_contract`：源码断言 `V4HubClient` 仅 GET `/v4/snapshot`、无写方法/token；页面只有一个 timer/重入/代际/取消生命周期，仅两个既有 chrome 按钮/click handler，不把内部字段写进 UI；渲染器覆盖 5 模板与 8 原语，无交互控件/事件/命令/网络/进程/设备调用，统一 `UIElement` 静态工厂，`IsHitTestVisible=false`/`IsTabStop=false`，不读取 `Pending.Desired*`，只用权威 checked/slider 文本，无 `stateRev/ackOpId/seq/errorCode/item.Id` 展示，使用 ThemeResource 与 WrapPanel/Grid Star。
5. `draft.loader_spacer_blank_and_other_primitives`：缺失 root 不创建目录；经真实 store 创建 fixed/grow/hidden 三条含 `v4.spacer` 草稿，`ControlDraftPreviewLoader.Load` 正常加载并识别为 `Spacer`，宽度/grow/可见性正确，其它 7 原语映射不变，签名未变时 `Changed=false`。
6. `draft.source_spacer_no_placeholder`：`BuildDraftItem` 明确分派 `ControlDraftPreviewKind.Spacer -> BuildDraftSpacer(node)` 且位于 default 前；`BuildDraftSpacer` 使用透明 Border + Grid Star 列，方法体内无 `TextBlock`/`.Text`/`L(`/`cg_draft_unsupported`/`"spacer"`；其它 7 原语构建调用仍保留。

说明：运行上述测试/构建时共享工作树中已包含其他并行 agent 的未提交改动（如 Draft store 并发租约、MCP 互操作、Hook 文件等），因此结果对应当时的树快照；本任务未修改这些文件。

## 3. 未测 / 未验证项

- **未实机**：未部署 VM、未启动真实 App、未截图/采集 UIA；以下仅由编译、纯逻辑和源码断言验证，需 lead 统一发布后实机确认：
  - 控件组页真实 WinUI 布局：provider 卡片/分组卡片间距、tile `WrapPanel` 在 640–1040 逻辑宽与 125%/150% DPI 下是否换行美观；长标题/长按钮标签/长单位文本换行是否裁切；
  - Light/Dark/High Contrast 下 ThemeResource 取值与离线透明度、pending 胶囊颜色对比度；
  - 真实 v4 Hub+provider 下 1 秒轮询的滚动保持、焦点保持、离线/恢复/截断/错误/空态切换视觉效果；
  - 控件组页不可点击/不可 Tab 聚焦的实际行为（尤其 ProgressBar 与 pending 胶囊）；
  - 真实草稿卡片中 fixed/grow spacer 的透明空白在垂直预览流中的观感（确认不再出现不支持文本，且空白间距合理）。
- **未做**：未运行 App 实机 E2E、未执行发布/publish、未改 Hook/Python；`V4HubClient` 的既有整帧严格校验保持不变（坏 item 会令客户端返回 `Incompatible`，页面按无可用内容回退 legacy 或错误态）；视图层的跳过坏组/secondary fail-closed 仅对已解析 DTO 生效，两者分层互补。

## 4. 风险与注意事项

1. **tile 固定宽度**：`action_tile`/`split_tile` 卡片固定 300 DIP 以适配 `WrapPanel` 测量；极窄窗口（小于约 360 逻辑像素）或合法但超大的固定 spacer（规范上限 480 DIP）仍可能出现横向挤压/裁切，建议实机在最小窗口与 DPI 缩放下复核，必要时应改 tile 自适应宽度策略。
2. **slider 值显示策略**：按任务要求，实时 v4 示意预览始终显示权威 value/unit（即使 `showValue=false`）；草稿预览保留原有 `showValue` 行为。若后续要求严格遵循 `showValue`，需另行确认产品口径。
3. **轮询/重建**：签名排除 `seq` 后仅数据变化才重建 UI；但 `V4LiveViewBuilder.Build` + JSON 签名在 UI 线程每秒执行（上限约 64 组 / 256 KiB），正常规模开销很小，极端大快照下建议实机观察；失败退避 2/5/15 秒。
4. **草稿 spacer 观感**：当前草稿预览是原有垂直原语流，固定/增长 spacer 以透明空白行（高 1 DIP + StackPanel 间距）呈现；若希望草稿预览也按模板横排布局，需要另行重排（超出本次最小修复范围，且会改变其它 7 原语既有外观）。
5. **并行工作树**：本次测试/构建日志与共享工作树中其他 agent 未提交改动对应；最终发布前由 lead 在 settled tree 上复跑构建与测试。

## 5. 变更文件

- `src/app-v3/Views/SliderAreaPage.xaml.cs`（仅 code-behind；XAML 未改）
- `src/app-v3/Views/V4LiveViewBuilder.cs`（新增）
- `src/app-v3/Views/V4ReadOnlyRenderer.cs`（新增）
- `src/app-v3/Views/ControlDraftPreviewLoader.cs`
- `src/app-v3/Services/Loc.cs`（仅新增 `cg_v4_pending` / `cg_v4_busy`）
- `tests/app-v4-live/AppV4LiveTests.csproj`、`tests/app-v4-live/Program.cs`（新增）
- `docs/reviews/v4-app-live.md`（本文件）
- `artifacts/build/app-v4-live-{tests,build,l10n,client,draft,mcp}.log`
