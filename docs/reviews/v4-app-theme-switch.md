# v4 App 运行时系统主题切换残影修复

日期：2026-12-28（Asia/Shanghai）

范围：App 视图层代码与 C# 源码/逻辑断言；未使用 VM、未 git commit、未改 About（保持空白）、`Services/Loc.cs`、`V4HubClient`、Draft store、Hook/Python/Hub/MCP 后端及外部项目信息。已读基线 `docs/reviews/v4-matrix-final.md`，本报告针对其 §3.4 / §4 第 1 项记录的 Dark→Light 运行时残影。

## 1. 结论

根因定位为：App 在代码里通过 `Application.Current.Resources` 查询主题资源并把返回的 `Brush` 直接赋给元素的本地 `Foreground`/`Background`/`BorderBrush`；这是**构建当时的主题刷子快照**，不是 XAML `{ThemeResource}` 的实时引用。`SliderAreaPage` 的 v4 live/legacy/草稿视图只在首次加载或数据签名变化时构建，主题变化既不触发重建，`_renderedMode`/`_renderedSignature` 去重也不会感知主题，导致 Dark 下创建的文字前景 Brush 被长期保留。

修复采用“**主题变化时重建动态视觉树**”的稳健策略：

- `SliderAreaPage` 在 Loaded/Unloaded 订阅/退订 `ActualThemeChanged`，收到事件后清掉渲染去重状态，重建当前 live/legacy 状态与草稿区；同时在轮询 tick 与 `RenderIfChanged` 中比较 `_renderedTheme != ActualTheme`，即使事件漏掉也会在下一拍补重建。
- `TilesPage`、`OverviewPage`、`CustomActionsPage` 同样改为 Loaded 订阅、Unloaded 退订，并在主题变化时重建各自带有显式主题 Brush/主题图标的动态卡片。
- `OverviewPage` 状态点由硬编码 `LimeGreen`/`Orange` 改为成功/警告主题 Brush，初始 XAML 也改为 `ThemeResource`。
- `V4ReadOnlyRenderer` 无静态 Brush 缓存，仅补充注释明确 `ThemeBrush` 的返回值为快照；重建时每次重新查询。
- `SettingsPage`、`McpPage` 只有 XAML `ThemeResource`，无代码侧 Brush 快照；`AboutPage` 仍只有空白根 Grid。

## 2. 根因诊断

### 2.1 WinUI 主题资源行为

- XAML 的 `{ThemeResource ...}` 是实时资源引用，系统主题 Light↔Dark 切换时由框架重新解析，因此 `SliderAreaPage.xaml`、`SettingsPage.xaml`、`McpPage.xaml` 等静态 XAML 的背景/文案能正常变暗或变亮。
- C# 中 `Application.Current.Resources.TryGetValue(key, out value)` / `Resources[key]` 只返回**查询时**活动主题对应的资源对象；把它赋给 `TextBlock.Foreground`、`FontIcon.Foreground`、`Border.Background` 后是本地值，不会变成 `ThemeResource` 绑定。运行时切换主题必须重新查询并重建/重设这些本地属性，或改用 XAML `ThemeResource`。
- 因此即使 `FrameworkElement.ActualTheme` 已随系统变化，代码里保存的旧 `Brush` 仍指向旧主题颜色。`RequestedTheme` 是否变化不是本缺陷的关键；App 没有用 `RequestedTheme` 固定主题，且 XAML 侧在运行时切换后已更新，证明 `ActualTheme` 变化链路存在。

### 2.2 控件组页为何只有文字残影

- `V4ReadOnlyRenderer` 的 `ThemeBrush(key)` 本身没有静态缓存；问题在于 `BuildProviderCard` / `BuildGroupCard` / `BuildItem` 在 `RenderV4Live` 里被调用一次后，所有 `Foreground`/`Background`/`BorderBrush` 都以本地 Brush 快照存在。
- `SliderAreaPage.RenderIfChanged` 只比较 `_renderedMode` 与数据签名（`v4|...`、`v2|...`、`empty`、`error`），签名不含主题；`OnLoaded` 之外的轮询或 `OnTick` 不会因主题变化重建。页面此前没有订阅 `ActualThemeChanged`，也没有主题状态记录。
- 同理，legacy 分组卡片（`RenderSnapshot`）与草稿预览（`RenderDraftsState`）中手工赋值的 `Foreground = ThemeBrush(...)`、`Background = ThemeBrush(...)` 都是旧主题快照。
- 证据：`artifacts/e2e/v4-matrix-12-dark-zh-controls-cc.png` 中 Dark 下标题文字与卡片正常；恢复到 Light 后的 `artifacts/e2e/v4-matrix-17-final-restored-light.png` 中，页面/卡片侧已是 249 灰度附近的 Light 背景，而 provider/group 标题像素仍含 249–255 的近白色（Dark 截图中同一区域是 50–255，白字明显）；蓝色强调按钮与 XAML 默认样式的草稿标题仍可读，说明出问题的是动态构建的显式 Brush，不是整个窗口未切换主题。
- 次要同类风险：`TilesPage.RenderTileList`、`CustomActionsPage.Populate`、`OverviewPage.BuildPreview`/`RefreshStatus` 都有显式主题 Brush 或按 `ActualTheme` 选择的主题图标；本轮一并纳入生命周期订阅与重建。

## 3. 修改内容

| 文件 | 修改 |
|---|---|
| `src/app-v3/Views/SliderAreaPage.xaml.cs` | 增加 `_renderedTheme`、`_themeSubscribed`；Loaded 订阅 `ActualThemeChanged`，Unloaded 退订；新增 `OnActualThemeChanged`、`EnsureThemeFresh`、`RefreshThemedContent`、`RenderCurrentState`；主题变化时清 `_renderedMode`/`_renderedSignature` 并重建 live/legacy/empty/error 当前状态与草稿区；`RenderIfChanged` 与 `OnTick` 增加主题新鲜度检查作为漏事件兜底 |
| `src/app-v3/Views/TilesPage.xaml.cs` | Loaded 订阅 / Unloaded 退订 `ActualThemeChanged`；主题变化时 `RenderTileList()`，让卡片、图标底框、次文案重新解析主题 Brush |
| `src/app-v3/Views/OverviewPage.xaml.cs` / `.xaml` | 将 `ActualThemeChanged` 从构造器匿名订阅迁移到 Loaded/Unloaded 生命周期；主题变化时 `RefreshStatus()` + `BuildPreview()`；状态点改用 `SystemFillColorSuccessBrush`/`SystemFillColorCautionBrush`（保留缺失资源时灰色兜底），XAML 初始 `Fill` 改为 `ThemeResource TextFillColorSecondaryBrush` |
| `src/app-v3/Views/CustomActionsPage.xaml.cs` | 将构造器匿名 `ActualThemeChanged` 订阅迁移到 Loaded/Unloaded；主题变化时 `Populate()`，重建卡片 Brush 与按 `ActualTheme` 选中的图标 |
| `src/app-v3/Views/V4ReadOnlyRenderer.cs` | 补充 `ThemeBrush` 注释，明确返回的是当前主题 Brush 快照，调用方必须在主题变化时重建；无静态 Brush 缓存、无事件订阅、无新增交互控件 |
| `tests/app-v4-live/Program.cs` | 新增第 14 项 `live.source_theme_runtime_refresh_and_no_brush_cache`：断言各页主题事件订阅/退订、SliderAreaPage 去重清理与 live/legacy/draft 重建路径、ActualTheme 兜底、Overview 状态色资源化、Tiles/CustomActions 重建、renderer 无静态 Brush 缓存、About 空白；更新 SliderAreaPage 的事件订阅计数断言 |
| `tests/app-v4-l10n/Program.cs` | 第 12 节纳入 `TilesPage.xaml.cs`/`OverviewPage.xaml.cs`/`CustomActionsPage.xaml.cs`/`SettingsPage.xaml.cs` 的文案与 CJK 扫描；新增第 13 节运行时主题刷新契约、XAML 颜色属性必须为 `ThemeResource`/绑定/`Transparent`、无硬编码十六进制颜色，以及 About 保持空白；checks 增至 1485 |

未改 `App.xaml(.cs)`、`MainWindow.*`、`Services/Loc.cs`、`AboutPage.*`；`SettingsPage.xaml.cs` 与 `McpPage.xaml.cs` 无显式 Brush 代码，无需修改。

## 4. 自动化验证（全部本轮实跑）

| 项目 | 命令 | 结果 | 日志 |
|---|---|---|---|
| `app-v4-live` | `.runtime\dotnet\dotnet.exe run --project tests\app-v4-live\AppV4LiveTests.csproj -c Release --no-restore` | **14 passed, 0 failed**（含新增主题运行时刷新项） | [app-theme-tests.log](../../artifacts/build/app-theme-tests.log) |
| `app-v4-draft` | 同上 `tests\app-v4-draft\ControlGroupDraftStoreTests.csproj` | **64 passed, 0 failed** | 同上 |
| `app-v4-client` | 同上 `tests\app-v4-client\AppV4ClientTests.csproj` | **18 passed, 0 failed** | 同上 |
| `app-v3-mcp` | 同上 `tests\app-v3-mcp\McpTests.csproj` | **55/55 + 231/231 checks passed** | 同上 |
| `app-v4-l10n` | `.runtime\dotnet\dotnet.exe run --project tests\app-v4-l10n\AppV4L10nTests.csproj -c Release --no-restore` | **1485/1485 checks passed** | [app-theme-l10n.log](../../artifacts/build/app-theme-l10n.log) |
| App Release x64 | `.runtime\dotnet\dotnet.exe build src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore --no-incremental` | **0 warnings / 0 errors** | [app-theme-build.log](../../artifacts/build/app-theme-build.log) |

本轮日志为 UTF-8，无 guest 凭据/token。

## 5. 未实机项与后续复验

本轮按分工不使用 VM（另一个 agent 正在进行 Hook 实机复验），因此**未**在本机或 VM 启动新的 WinUI App 做真实截图；以下需 lead/VM agent 在部署本轮 App 改动后实测：

1. 冷启动 Light → 运行时切 Dark → 运行时切回 Light，停留在“控件组”页不离开：确认 provider/group 标题、值文本、次文本、按钮/状态胶囊、草稿卡片的文字/背景/边框/图标全部随主题恢复可读；对照截图参考 `v4-matrix-17-final-restored-light.png` 与全新 Light 基线 `v4-matrix-01-zh-controls-light.png`。
2. 在“系统卡片”“总览与预览”“自定义按钮”“设置”“连接 Agent”“关于”页分别保持打开并做 Light→Dark→Light，确认无显式 Brush 残影与状态点颜色残留；重进页面后仍正常。
3. 连续多次 Light↔Dark 快速切换、以及 App 后台/重新显示后切换主题，确认 SliderAreaPage 的 `ActualThemeChanged` 触发重建、`OnTick` 的 `_renderedTheme != ActualTheme` 兜底不造成重复闪烁或异常请求；轮询中的数据刷新不被主题重建破坏。
4. Dark 下首次进入控件组（从头重建）与 Light 下首次进入的对比度回归；如 VM 有可用 High Contrast 包，再补 High Contrast 切换观察（本轮仅 Light/Dark 目标）。
5. 确认 About 页仍纯空白（`v4-matrix-02`/`06` 基线）。

## 6. 假设与残余风险

1. **事件假设**：修复依赖 Page 的 `FrameworkElement.ActualThemeChanged` 在系统运行时主题变化时触发，并在其回调中 `Application.Current.Resources` 已返回新主题 Brush（WinUI 官方推荐的主题切换刷新方式）。若 VM 实测发现 Page 事件不触发，SliderAreaPage 还有轮询 tick 的 `_renderedTheme != ActualTheme` 兜底；其余页面需要在 `MainWindow` 根元素或 `UISettings.ColorValuesChanged` 再加一层转发重建。本轮未引入 `UISettings`，避免后台线程 UI 更新和额外复杂度，且矩阵截图已证明 XAML `ThemeResource` 侧发生了运行时主题变化。
2. **重建焦点/滚动**：主题切换时动态卡片被重建（而非逐元素改色），理论上会重置动态列表内的键盘焦点；滑条/草稿区外层面板/滚动容器保持，数据字段不丢失、不触发网络写入。日常打开页面不重建。
3. **构建产物对应共享工作树**：测试与构建时工作树包含其他并行 agent 的 P5/Controls 退休改动（如 `Controls/*` 删除、Loc 改动、Draft store 改动等）；本轮只改 Views 与两份测试源码，App build 验收针对共享树当前状态；最终发布前建议在 settled tree 复跑本节命令。

## 7. VM 实机复验（2026-12-28 20:35–21:33 +08:00）

在 VM 上从工作树发布最新 App（含本修复 + P5 退役）并覆盖最终 Hook，guest 实际安装 SHA-256：

| 文件 | 字节 | SHA-256 |
|---|---:|---|
| `WinControlBar.exe` | 553,472 | `C8F035BDDC3B7D5CE454FEEDA8C2620368C628140960C75DEDFC8FC3566CB43B` |
| `WinControlBar.dll` | 893,952 | `C03A3B3D8D77AE6E20A71FFD2CCA50A06CD09315AEA1540D0BBCA8712D5526A7` |
| `WinControlBar.Hook.dll` | 1,260,032 | `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E` |
| `resources.pri` | 1,357,456 | `4685D580CEE007DE3496402DB599F264BDD2E2E83EBBE7D06CC97715B6F1E0A6` |

日志：`artifacts/build/vm-theme-app-publish.log`、`artifacts/build/vm-theme-app-pixel-metrics.txt`、`artifacts/build/guest_theme_app_hashes.txt`。

### 7.1 Light → Dark → Light 运行时复验

- 冷启动 Light 基线（Overview/Controls/Tiles/CustomActions/MCP/Settings/About 7 页截图）：`artifacts/e2e/v4-theme-app-00*`、`02-*`、`11`–`16`。
- 运行时切 Dark：Hook `theme=2`，App Controls/Overview 与 Control Center 全深色可读；截图 `v4-theme-app-03-dark-controls.png`、`04-dark-controls-cc.png`、`05*`。
- **运行时切回 Light（核心回归）**：Controls 标题、值文本、说明、按钮/状态胶囊、草稿卡片全部恢复深色文字与浅色背景，无白底白字；其余 6 页逐一截图确认与 Light 基线一致；Control Center 的 legacy custom lock/screenshot 磁贴恢复深色图标可读。截图 `v4-theme-app-06-light-controls-clean-after-return.png`、`07-light-controls-cc-after-return.png`、`21`–`26-after-light-*.png`。
- 像素/区域对比（`vm-theme-app-pixel-metrics.txt`）：
  - 7 个 App 页面整页与 Light 基线对比：`mean_abs_diff ≤ 0.0004`；Controls `changed_pixels>8 = 28 (0.0042%)`，其余页面为 0。
  - Controls provider 标题区：旧构建 Light 恢复后 `min=249 / dark_px(<100)=0`（白底白字）；新构建 Light 基线与 Light 恢复后均 `min=27 / dark_px=219`；Dark 下 `min=50 / light_px(>230)=180`。
  - Controls “Fan control”标签区：旧构建 `min=225 / dark_px=0`；新构建 Light 基线与恢复后均 `min=26 / dark_px=213`。
  - Control Center legacy lock 磁贴：旧 Hook Light 下 `min=227 / dark_px=0`（白底白图标）；新 Hook Light 基线与恢复后均 `min=26 / dark_px=50`，Dark 下 `min=52 / light_px=50`。
- 结论：**Dark→Light 残影已修复**，7 页与 Hook legacy 磁贴通过实机与像素验收。

### 7.2 DPI 125% 实机

- 通过 Settings → Display 选择 125% 后即时生效：guest `vm_guest_info dpi=120`、`GetDpiForWindow(WinControlBar)=120`、`PerMonitorSettings DpiValue=1`（`AppliedDPI` 注册表值仍为 96，不作为有效判据）。
- 125% 下 App Controls 与 Overview 可读、无横向裁切；实际 Control Center 5 组 v4 行正常、legacy 磁贴可见。截图 `artifacts/e2e/v4-theme-app-dpi125-controls-live.png`、`v4-theme-app-dpi125-overview.png`、`v4-theme-app-dpi125-overview-cc.png`。
- 未做 150%；测试后已恢复 100% DPI、Light 主题、中文界面与 App/Hub/provider 运行态（`artifacts/e2e/v4-theme-app-27-final-restored-light-zh-100.png`）。

### 7.3 仍保留的限制

- High Contrast 在 guest 缺主题包仍 NOT-RUN（见 `v4-matrix-final.md` §3.5）。
- DPI 150% 未测；125% 仅验证 Controls/Overview/Control Center，未系统检查所有对话框。
- 主题快速反复切换、锁屏/后台恢复后的主题事件未逐项专项；本轮验证一次完整 Light→Dark→Light 并逐页留证。
