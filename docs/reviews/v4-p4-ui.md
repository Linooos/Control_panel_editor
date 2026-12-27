# v4 P4 UI：MCP 待审草稿权限开关 + 控件组页待审草稿只读预览

日期：2026-12-27（宿主本地时间，+08:00）
范围：`src/app-v3/Views/McpPage.xaml(.cs)`、`src/app-v3/Views/SliderAreaPage.xaml(.cs)`、`src/app-v3/Views/ControlDraftPreviewLoader.cs`（新增只读加载 helper）、`src/app-v3/Services/Loc.cs`、本文件、`artifacts/*v4-p4-ui*.log`。未改 `McpRuntimeService` / `Mcp/*` / `Drafting/ControlGroupDraftStore.cs` / `Validation`；未 git commit；未写 attribution/license。

## 1. 实现摘要

### 1.1 MCP 页：正向开关「允许 Agent 写入待审草稿」

- **标签与默认值**：`McpPage.xaml` 权限卡片改为“当前权限摘要 + 正向开关”。开关 `McpDraftToggle` 的标签来自 `Loc`：zh `允许 Agent 写入待审草稿` / en `Allow Agent to write review drafts`；`IsEnabled="False"`，OnContent/OffContent 为空（不出现框架默认开/关文本），UIA 名称同标签。
- **可用条件**：`Sync()` 中仅当 `App.Mcp.IsRunning && !_busy` 时 `McpDraftToggle.IsEnabled = true`；否则强制 off + disabled。开关状态直接取自运行时 `App.Mcp.AccessLevel == McpAccessLevel.Draft`，不保存本地“已开”假象。
- **开启前确认**：用户拨到开时先把开关视觉恢复为关（`_syncing` 防重入），弹出 `ContentDialog`（默认按钮为“取消”），说明：
  - 只创建/修改待审草稿，供「控件组」页只读预览；
  - 不会执行草稿，也不会安装、启用或更改任何设备；
  - 开启会使当前已连接的 Agent 断开，需用连接配置重新连接后才能看到草稿工具；
  - 关闭 MCP、关闭此开关或重启 App 会恢复只读。
  仅当用户点确认（`ContentDialogResult.Primary`）且页面仍 loaded、MCP 仍 running 时才调用 `App.Mcp.SetDraftAuthoringEnabled(true)`。
- **关闭**：不弹确认，直接调用 `App.Mcp.SetDraftAuthoringEnabled(false)`。
- **失败/停止回退**：调用返回 false、抛异常、确认期间 MCP 被停止、页面已卸载或对话框异常时，不置为开；finally 中 `SetDraftAuthoringOffBestEffort()` 再兜底调用 `SetDraftAuthoringEnabled(false)`，随后 `Sync()` 按真实服务状态刷新为 off。停止 MCP/隐藏到托盘/重启 App 后运行时丢弃 Draft engine，新会话必为 ReadOnly，UI 同步 off/disabled。
- **真实状态摘要**（`McpPermissionSummaryText` / `McpPermissionDetailText` / `McpStatusDetailText`）：
  - MCP 未运行：`当前权限：无（MCP 未运行）` / `Current access: none (MCP is off)`，开关 off/disabled，说明开启后才可只读连接。
  - 运行且 ReadOnly：`当前权限：只读（Read only）` / `Current access: Read only`，说明仅可读取、不能写控件或更改设备。
  - 运行且 Draft：`当前权限：待审草稿写入（Draft authoring）` / `Current access: Draft authoring`，说明只保存草稿供预览、不能执行/安装/改设备，并明确“权限已变更，Agent 需要重新连接”。
  - 权限图标随状态在锁（`E72E`）与编辑（`E70F`）间切换；顶部 MCP 状态说明与开关细节也随权限切换。
- **焦点处理**：`RestoreToggleFocusIfLost` 泛化为接受目标 `Control`；开启确认/关闭操作完成后，若焦点掉到导航 chrome 且页面仍加载，则恢复焦点（对话框期间开关 disabled 时的 best-effort 恢复）。
- **不出现旧能力**：McpPage 源码/文案无 `custom_control`、`staging`、旧升档 API `SetDraftWritesEnabled`，也无旧批准/运行入口；只通过运行时现有的 `SetDraftAuthoringEnabled(bool)` 与 `AccessLevel`。

### 1.2 控件组页：待审草稿（仅预览）区域

- **位置**：`SliderAreaPage.xaml` 底部新增常驻 `SaDraftsSection`：标题「待审草稿（仅预览）」/「Review drafts (preview only)」、常驻提示「草稿仅预览，不会安装或运行。」/「Drafts are preview only — they are not installed or run.」、`刷新` 按钮、状态文本（加载中 / 空态「暂无待审草稿」/ 通用错误）与卡片面板。
- **读取时机与边界**：只在 App 打开控件组页（`OnLoaded`，强制加载）、轮询刷新（`OnTick` 成功路径，按文件签名增量判断）、点「刷新」、主区域「重试」时调用只读 loader。`OnUnloaded` 递增 generation 停止读取，后台无定时器。读取默认 `ControlGroupDraftStore.DefaultRoot`；`ControlDraftPreviewLoader.Load` 在实例化 store **之前**先 `Directory.Exists(root)` 与 `Directory.Exists(root/drafts)`，目录不存在直接返回空态，不创建任何目录、不报错。存在时通过 `new ControlGroupDraftStore(root)` → `ListDrafts()` → 逐条 `ReadDraft(id)` 取经 store 校验的已提交 Envelope 与 meta。
- **展示字段**：每张卡片展示标题、`id`、`template`、状态徽标、`validation`：
  - 状态：`draft`→草稿 / Draft；`ready_for_review`→待审 / Ready for review；其它→状态未知 / Unknown state（不过滤，全部列出）。
  - 验证：`Validation == null`→未验证 / Not validated；`Ok == true`→通过 / Passed；否则失败 / Failed（不展示内部校验路径/错误码）。
- **只读非交互预览**：按 `ControlPropsV4` 渲染全部 7 个闭集原语，全部 UI 元素及预览容器均设 `IsHitTestVisible = false`、`IsTabStop = false`；不创建任何真实 `Button`/Toggle/输入控件：
  - `v4.slider` → 数值文本（showValue 时）+ `ProgressBar`（min/max/value 已校验，仍做有限值与 max>min 防御）；
  - `v4.icon` → `FontIcon`（size 映射 small/medium/large；glyph 来自闭集校验）；
  - `v4.text` → `TextBlock`（纯文本、typography/maxLines/tone）；
  - `v4.button` / `v4.state_button` / `v4.split_state_button` → 仅 `Border` + `StackPanel` + `FontIcon` + `TextBlock` 的静态外观（checked/busy/disabled/accent/split more 的只读呈现；无 Click/Command）；
  - `v4.slider_trailing_button` → 仅 `Border` + `FontIcon` 静态外观；
  - `visible=false` 的 item 不渲染；没有可渲染项时显示「没有可预览的控件。」；未知 kind 显示通用「此控件暂不支持预览。」（闭集校验保证正常不会出现）。
- **无编辑/批准/运行入口**：草稿区域唯一按钮是「刷新」（只读动作）；卡片无编辑、批准、安装、运行、删除按钮，也无任何事件处理器/命令绑定/网络请求/设备调用。
- **错误处理**：loader 捕获全部异常并返回统一 `Error` 状态（不返回异常消息、文件路径、draft 内容或 token）；页面仅显示本地化通用文案「暂时无法读取待审草稿，请稍后重试。」/「Review drafts are unavailable right now. Try again later.」。签名轮询遇到错误时保留 `Signature=null`，下个周期重试，文件修复后自动或点「刷新」恢复。
- **不写副作用**：在 `drafts` 目录不存在但 root 存在时不创建子目录；root 缺失时完全不实例化 store。已知边界：root 与 `drafts` 已存在但 `tmp` 缺失时，store 构造函数会按其自身布局创建空 `tmp`（只在已存在的草稿根内，不创建 root；打开真实草稿区前的空环境不受影响）。

### 1.3 Loc / 文案

- 新增 zh/en 成对的 MCP 权限摘要、确认对话框、关闭提示、草稿错误文案，控件组页草稿标题/提示/刷新/加载/空态/错误/卡片字段/状态/验证/降级文案；更新 `mcp_desc`（P4 后说明可设计仅预览草稿）、`mcp_footer`（草稿权限随关闭/重启复位）、`cg_desc`（说明可预览待审草稿），并清理未使用的旧 `staging` 权限文案。未改任何保留页文案。

## 2. 自动化验证（宿主）

完整日志见 `artifacts/`（均为本轮新生成、未纳入 git）：

| 项目 | 命令/方式 | 结果 | 日志 |
|---|---|---|---|
| App x64 Release 构建 | `.runtime/dotnet/dotnet.exe build src/app-v3/WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore` | **0 warnings / 0 errors** | [v4-p4-ui-build.log](../artifacts/build/v4-p4-ui-build.log) |
| `tests/app-v3-mcp`（当前工作区，含另一 agent 最新改动） | `.runtime/dotnet/dotnet.exe run --project tests/app-v3-mcp/McpTests.csproj -c Release --no-restore` | **55/55 + 231/231 checks passed** | [test-v4-p4-ui-mcp.log](../artifacts/test-v4-p4-ui-mcp.log) |
| `tests/app-v4-l10n` 回归 | `.runtime/dotnet/dotnet.exe run --project tests/app-v4-l10n/AppV4L10nTests.csproj -c Release --no-restore` | **89/89 checks passed** | [test-v4-p4-ui-l10n.log](../artifacts/test-v4-p4-ui-l10n.log) |
| 临时控制台 harness（链接 `ControlDraftPreviewLoader.cs` + `ControlGroupDraftStore.cs` + `ControlV4Validator.cs`，不写入仓库） | 临时目录 `UiCheck.csproj`，使用临时 rootOverride | **21/21 passed** | [test-v4-p4-ui-loader.log](../artifacts/test-v4-p4-ui-loader.log) |
| 源码断言（Loc 双语 key/精确标签/占位符、McpPage/控件组页禁止项、可用条件、回退、预览无按钮/无 Click/全部原语、无异常路径输出） | 临时 Python 断言脚本 | **81/81 passed** | [test-v4-p4-ui-source.log](../artifacts/test-v4-p4-ui-source.log) |

临时 loader harness 覆盖点：
- root 不存在 → 空态、`Changed=true`、不创建 root/work 目录，签名 `""`；
- 经 store 创建草稿 → 读取到的 id/title/template/status/validation/items/props 与 Envelope 一致；未验证为 `null`；
- 相同签名二次读取 → `Changed=false`；
- `ValidateDraft` 后 → 签名变化、`ValidationOk=true`、状态仍 `draft`；
- `RequestReview` 后 → 状态 `ready_for_review` 且 `ValidationOk=true`；
- 再创建第二条未验证草稿 → 两条都列出（不过滤状态）；
- 手工放入损坏草稿 → 统一 `Error`、空 Drafts、`Signature=null`，不抛异常/不带路径；移除后恢复；
- 删除 root → 空态、`Changed=true`、不重建；已有空 `drafts` 目录 → 空态；仅有 root 无 `drafts` → 空态且不创建 `drafts`/`tmp`；root 是文件 → 空态且不破坏文件。

说明：`tests/app-v3-mcp` 当前版本与另一 agent 的未提交 MCP 改动同步（P1 55 项 + P4 231 项），本轮未修改其源码；App 构建产物包含共享工作树中另一 agent 的 MCP 未提交源码。

## 3. 未实机 / 未验证项

- **未实机**：未 publish/部署到 Windows 11 clone VM，未启动真实 App UI，未截图、未采集 UIA，因此以下仅通过编译/纯逻辑/源码断言验证，需由 lead 统一发布后实机确认：
  - MCP 页权限卡片与开关的实际 WinUI 布局/换行/主题（Light/Dark/High Contrast/DPI）；`FontWeight="SemiBold"`、`CardStrokeColorDefaultBrush` 分隔线、图标切换的视觉效果；
  - `ToggleSwitch` 在 `IsEnabled=false`、程序化 `IsOn` 同步、开关拨动后回退、打开 ContentDialog、取消/确认/ESC、焦点恢复（尤其开关在对话框期间 disabled 后焦点是否落到导航按钮）的实际行为；
  - 真实 `App.Mcp` 会话在开启/关闭草稿权限后被撤销、Agent 重连后 `tools/list` 出现/消失 6 个 `control_group_draft_*` 工具的端到端 UI 流程（协议侧已由 `tests/app-v3-mcp` 覆盖）；
  - 控件组页草稿卡片的真实渲染（ProgressBar/FontIcon/TextBlock/Border 外观、间距、长标题换行、无可见项、窄窗口）、预览区确不可点击/不可 Tab 聚焦、滚动/轮询更新时不打断滚动位置；
  - 轮询读取草稿签名（2 秒节流）在真实文件系统上的刷新时序，及 ContentDialog 与控件组页刷新互不干扰。
- **未做**：未 publish 发布包；未运行 `tests/app-v4-draft` / `tests/app-v4-model` / native 测试（本轮改动只在 UI/Loc/只读 loader；MCP 与 l10n 回归已跑）。

## 4. 风险与后续

1. **范围外遗留**：`src/app-v3/Views/SettingsPage.xaml.cs` 高级诊断仍写死 `level={(App.Mcp.IsRunning ? "read_only" : "-")}`，开启 Draft authoring 后会显示不准确；本轮按写入范围未改，建议 lead 后续改为读取 `App.Mcp.AccessLevel`（并同步映射文案）。
2. **损坏草稿的整表失败**：`ControlGroupDraftStore.ListDrafts()` 遇到任一损坏/不安全条目会整体抛错；草稿区按 fail-closed 显示通用错误，其余正常草稿也不显示，需修复/移除坏草稿后「刷新」恢复。若需“逐条隔离展示”，需要 store 侧新增容错枚举 API（另一 agent 范围）。
3. **签名轮询的边角**：签名基于 `drafts` 子目录名 + `envelope.json`/`meta.json` 的 size + mtime ticks；极端同长度同 tick 重写可能延迟到下次显式「刷新」，但「刷新」按钮/重新打开页面强制重读可兜底。错误态每 2 秒重试一次，频率与现有控件轮询一致。
4. **部分目录的副作用**：root 与 `drafts` 存在而 `tmp` 缺失时，读取会经由 store 构造函数补建空 `tmp`；root 不存在或仅有 root 无 `drafts` 时不会创建任何目录（harness 已断言）。如要求绝对零目录创建，应将 store 改为只读打开选项（范围外）。
5. **权限切换的会话影响**：开启与关闭都与既有 `McpProtocolEngine.SetAccessLevel` 语义一致（变更即清空会话/递增 token generation）；UI 已提示开启后需重连。关闭草稿权限同样会使当前 Draft 会话失效，Agent 需重新连接才能继续只读工具调用；这属于运行时既有行为，若产品期望“降档保留只读会话”需运行时侧调整。
6. **草稿预览为示意级**：按原始 props 做简单只读渲染，不等同于 P3 原生模板 parity；按 PLAN §13.4，未通过 parity 的项仍应视为示意，不影响“仅预览、不安装不运行”的边界。
7. **本地化依赖**：草稿卡片使用 `{0}`/`{1}` 格式串，若未来翻译缺失占位符会在 `string.Format` 抛错；页面 catch 会降级为草稿区通用错误（不会崩溃/泄露路径），但建议翻译评审保留占位符。
8. **构建产物包含并行改动**：App Release 构建与 MCP 测试结果包含另一 agent 当时未提交的 `Mcp/*` 改动；哈希/结果不代表提交快照。

## 5. 建议实机验收步骤（发布后）

1. **未开启 MCP / 全新用户**：打开「控件组」→ 底部显示「待审草稿（仅预览）」、常驻「草稿仅预览，不会安装或运行。」与「暂无待审草稿」；确认 `%LOCALAPPDATA%\WinControlBarDeck\control-group-drafts-v4` 未被创建。打开「连接 Agent」→ 权限摘要为“无（MCP 未运行）”，草稿开关 off 且 disabled。
2. **开启 MCP → 只读**：打开顶部 MCP 开关 → 摘要变 `Read only`，草稿开关变为可用且 off。
3. **开启草稿权限**：拨开草稿开关 → 开关回到 off 并弹确认框；点取消 → 仍 off/Read only，无权限变化。再次拨开并确认 → 摘要变 `Draft authoring`，说明提示需重新连接；用旧会话调用应被拒（需重连），重连后 `tools/list` 为 9 个工具（3 个 `wcb_*` + 6 个 `control_group_draft_*`）。
4. **待审草稿预览**：通过 MCP 依次 `control_group_draft_create` → `validate` → `request_review` 创建一条草稿；切到「控件组」→ 2 秒内或点「刷新」出现卡片，含标题、ID、模板、状态徽标（草稿/待审）与验证结果（未验证/通过/失败），预览项（滑块 ProgressBar、图标、文本、按钮/状态/分栏/trailing 静态外观）鼠标点击/悬停/键盘 Tab 均无反应、无焦点。再创建一条未验证草稿，确认两条都显示且状态区分明确。
5. **关闭草稿权限**：在 MCP 页拨关草稿开关 → 不弹确认框，摘要立即回 `Read only`；MCP 仍 running。已显示草稿数据仍在磁盘；Agent 重连后只看到 3 个只读工具。
6. **停止/重启复位**：再次开启草稿权限后关闭顶部 MCP 开关（或隐藏到托盘）→ 摘要回“无（MCP 未运行）”，草稿开关 off/disabled；重新开启 MCP → Read only；重启 App → 默认 Read only/off。
7. **错误与恢复**：在草稿根中手工制造损坏草稿 → 控件组页草稿区显示本地化通用错误（无路径/无 token/无异常文本）；移除后点「刷新」恢复卡片列表。
8. **双语**：切换 zh-CN / English 后复查 MCP 开关标签、确认框、权限摘要、草稿区标题/提示/状态/验证/错误文案，确认无旧 `custom_control_*` / 旧批准/运行入口出现。

## 6. 变更文件清单

- `src/app-v3/Views/McpPage.xaml`、`src/app-v3/Views/McpPage.xaml.cs`
- `src/app-v3/Views/SliderAreaPage.xaml`、`src/app-v3/Views/SliderAreaPage.xaml.cs`
- `src/app-v3/Views/ControlDraftPreviewLoader.cs`（新增，只读加载 + 视图模型）
- `src/app-v3/Services/Loc.cs`
- `docs/reviews/v4-p4-ui.md`（本文件）
- 证据日志：`artifacts/build/v4-p4-ui-build.log`、`artifacts/test-v4-p4-ui-{mcp,l10n,loader,source}.log`（另保留 baseline 日志 `artifacts/build/v4-p4-ui-baseline.log`）
