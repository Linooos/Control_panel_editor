# v4 P1 已部署 App — 真机 UI 矩阵补充验证（EN / Dark / 640 DIP / UIA）

日期：2026-12-27 19:40–20:08（宿主机本地时间）
范围：只做验证与取证；未修改任何源码、未提交 git。写入仅限 `artifacts/e2e/v4-p1-*.png`、`artifacts/logs/`、本文件。

## 1. 被测对象与环境

- 环境：Windows 11 clone `WCB-Eval-v2-20261226`（Desktop `DESKTOP-IQO7D3H`，用户 `pc`），单显示器 **1476×874 @ 96 DPI**，工作区 1476×826；App 窗口 1040×720（物理像素 = DIP，位于 218,53）。
- 已部署二进制（guest `C:\Program Files\WinControlBar`，与宿主机 `.runtime/app-v3-publish` 字节一致）：
  - `WinControlBar.exe` SHA-256 `D7514AD99F5518D3FB1B35EF4957F7C86ADF6E6D52F04C7805C082FB4AC5330D`
  - `WinControlBar.dll` SHA-256 `F112539C52C6C4E9B0CA24A05D648B78A4E3E9436F8D41C8D80628DD1B392990`
  - `WinControlBar.Hook.dll` SHA-256 `266295A21C8CC823D737C81C85FF802FF0A36C1FEBD6EA6E54A503CD6FA54A74`
  - 注意：宿主机 `src/app-v3/bin/.../WinControlBar.dll` 已是更新的 19:22 构建（`26A5A5C6…`），**未部署**到该 clone；本报告所有结论只对应上列已部署二进制。源码对照以产生该二进制的 `4c08510` 为准。
- 初始状态：App 运行中（PID 4664），页面为 中文 Light「设置」；Hub（deckhub2）运行，无 Provider 进程；MCP 关闭；`AppsUseLightTheme=1`、`SystemUsesLightTheme=1`；HighContrast Flags=126（未开启）。
- 驱动方式：宿主机 → 仓库自带 `vmtools`（`vmtools/scripts/vmtools.ps1` + `.runtime/vmtools/client.json`）在 guest 内发真实鼠标/键盘/滚动/截图；证据收集脚本见 `artifacts/logs/v4-p1-ui-*.ps1`。未在证据或日志中写入任何凭据/MCP 密钥。

## 2. 矩阵结果（逐项 PASS / FAIL / NOT-RUN）

| # | 项目 | 结论 | 证据 |
|---|---|---|---|
| 1 | 设置内切换 English 并截 Overview / Controls / MCP / Settings | **PASS（功能）**，同时发现下方 EN 本地化缺陷 | 见 §3 全部 `*-en*.png` |
| 1a | English · Overview | PASS（可读、布局大体正常）；BUG EN-1 按钮裁切；EN-2 中文残留 | `v4-p1-overview-en.png` |
| 1b | English · Controls 空态（Hub 在、无 Provider） | PASS：「No controls yet / Connect an Agent to view controls here.」 | `v4-p1-controls-en-empty.png` |
| 1c | English · Controls 有数据（真实 Fan v2 Provider） | PASS：Fan v2 / Online / Fan duty 40% / Boost / Reset / Auto · Boost · Quiet / 预览脚注全部英文 | `v4-p1-controls-en-with-data.png`、`v4-p1-controls-en-dark.png`、`v4-p1-controls-en-640.png` |
| 1d | English · Connect Agent 关/开 | PASS：关态提示启用 MCP；开态显示脱敏 MCP JSON（Bearer 仅圆点）与 Show key / Copy config with key / Regenerate key；端口 47893 实测 open | `v4-p1-mcp-en-off.png`、`v4-p1-mcp-en-on.png` |
| 1e | English · Settings | PASS：标题/卡片/开关说明/按钮/版本行均为英文 | `v4-p1-settings-en.png`、`v4-p1-settings-en-dark.png` |
| 1f | 英文切换后重启仍保持 | NOT-RUN（未为语言持久化重启 App；结束时 `config.json.language` 已回到 `zh-CN`） | — |
| 2 | Dark 主题（当前 App） | **PASS（经 Windows 系统 App 主题）**；App 内无主题控件 | 见 §2.1 与 `*-en-dark.png` |
| 2a | Dark · Controls / MCP / Overview / Settings | PASS：Mica/卡片/按钮/代码块均随主题变暗，未观察到对比度或不可读问题；EN-1/EN-2 在 Dark 同样存在 | `v4-p1-overview-en-dark.png`、`v4-p1-controls-en-dark.png`、`v4-p1-mcp-en-dark.png`、`v4-p1-settings-en-dark.png` |
| 3 | 窗口 640 DIP（最小宽度） | **FAIL（布局缺陷 BUG-640-1）**：四页标题首字母均被左上角导航按钮压住/重叠；内容区重排本身正常 | `v4-p1-overview-en-640.png`、`v4-p1-settings-en-640.png`、`v4-p1-controls-en-640.png`、`v4-p1-mcp-en-640.png`；放大裁切 `artifacts/logs/v4-p1-ui-zoom-640-*.png` |
| 3a | 高对比度（High Contrast） | NOT-RUN：本次时间窗内未执行；初始 `HighContrast.Flags=126`（关），未改动 | — |
| 3b | 125% / 150% DPI 缩放 | NOT-RUN（阻塞）：VM 仅 1476×874 @96 DPI 单屏；改 Windows 缩放需注销/重登交互会话，会中断 VmAgent 通道并影响共享 clone，未强行切换 | — |
| 4 | UIA / 键盘可达性 | **PASS（功能可达）**，但有无障碍名称与焦点缺陷（BUG-A11Y / BUG-FOCUS） | `artifacts/logs/v4-p1-uia-en-*.txt`、`v4-p1-ui-focus-mcp-en.txt`、`v4-p1-ui-kbd-toggle-off.png` |
| 4a | 主要按钮/开关可到达 | PASS：MCP 页 Tab 顺序实测（见 §4）；UIA 中主要 Button 均 `focusable=True + InvokePattern`，Toggle 均 `focusable=True + TogglePattern` | 同上 |
| 4b | Controls 预览不可交互 | **PASS** | `v4-p1-uia-en-controls-data.txt` 与点击后 `…-afterclick.txt` 完全一致；见 §4.3 |
| 4c | Show key / Copy config with key / Regenerate key 的功能/对话框/剪贴板 | NOT-RUN（仅验证可达与 InvokePattern；未在本次重新执行以免暴露真实密钥） | — |
| 5 | 其他页补充（仅取证，不扩矩阵） | 观测：EN 下 Custom Buttons 与 System Tiles 存在默认中文（BUG EN-2） | `v4-p1-custom-buttons-en.png`、`v4-p1-tiles-en.png` |
| 6 | 错误态/加载态/离线/截断 | NOT-RUN（仅覆盖空态与在线有数据；未停 Hub、未制造损坏投影） | — |

### 2.1 Dark 切换方法与事实

- 部署构建的 `AppConfig` 无主题字段，`App.xaml`/代码中无 `RequestedTheme`，`MainWindow` 只设 `MicaBackdrop`；应用跟随 Windows 的 App 主题。**「应用设置里切主题」不适用（无控件）**。
- 本次通过 guest 注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize\AppsUseLightTheme: 1 → 0` 并广播 `WM_SETTINGCHANGE("ImmersiveColorSet")`；App **无需重启**即实时切为 Dark（19:58）。测试后已改回 1 并广播，App 实时恢复 Light（`SystemUsesLightTheme` 全程保持 1）。

## 3. 英文截图索引（均为 1476×874 整屏，含桌面，不含任何密钥明文）

| 文件（`artifacts/e2e/`） | 内容 |
|---|---|
| `v4-p1-settings-en.png` | Settings 顶部（English 已生效），Light，1040×720 |
| `v4-p1-overview-en.png` | Overview，Light；可见「Detach Ta」裁切、混合语言 tile |
| `v4-p1-controls-en-empty.png` | Controls 空态（无 Provider），Light |
| `v4-p1-controls-en-with-data.png` | Controls 有数据（Fan v2），Light |
| `v4-p1-mcp-en-off.png` / `v4-p1-mcp-en-on.png` | Connect Agent 关/开，Light |
| `v4-p1-custom-buttons-en.png`、`v4-p1-tiles-en.png` | 补充取证：EN 下默认中文按钮名与「节能模式」回退 |
| `v4-p1-overview-en-dark.png`、`v4-p1-controls-en-dark.png`、`v4-p1-mcp-en-dark.png`、`v4-p1-settings-en-dark.png` | English + Dark |
| `v4-p1-overview-en-640.png`、`v4-p1-settings-en-640.png`、`v4-p1-controls-en-640.png`、`v4-p1-mcp-en-640.png` | English + Light + 窗口 640×720（minimal 导航） |
| `v4-p1-settings-zh-restored.png`、`v4-p1-restored-final.png` | 恢复 zh-CN / Light / 1040×720 / MCP off 后的 Settings 与 Connect Agent |

辅助裁切/日志（`artifacts/logs/`）：`v4-p1-ui-crop-overview-detach.png`（Detach 裁切）、`v4-p1-ui-crop-640-overview-title.png` / `…settings-title.png` 与 `v4-p1-ui-zoom-640-*.png`（640 标题重叠）、`v4-p1-ui-kbd-toggle-off.png`（键盘触发后焦点跳到汉堡按钮，整屏仅此一张含该时刻状态）。

## 4. UIA / 键盘证据细节

### 4.1 Connect Agent 页 Tab 遍历（English, Light, 1040×720；`v4-p1-ui-focus-mcp-en.txt`）

从页面内容起点连续 10 次 Tab，UIA `FocusedElement` 记录（名称中 `\uXXXX` 为原日志的 ASCII 转义）：

1. `TogglePaneButton`（Button，name=`关闭导航`，`keyboardFocusable=True`，InvokePattern）
2. `NavMcp`（ListItem，name=`Connect Agent`，SelectionItemPattern）
3. `SettingsItem`（ListItem，name=`设置`，SelectionItemPattern）
4. `McpEnableToggle`（Button，**name 为空**，TogglePattern）
5. `McpRevealButton`（Button，name=`Show key`，InvokePattern）
6. `McpCopyConfigButton`（Button，name=`Copy config with key`，InvokePattern）
7. `McpRotateButton`（Button，name=`Regenerate key`，InvokePattern）
8–10. 回到 `TogglePaneButton` → `NavMcp` → `SettingsItem`（后续再 Tab 回到 toggle，循环）

键盘激活实测：焦点在 `McpEnableToggle` 时按 **Space** → MCP 立即关闭，`127.0.0.1:47893` 从 open 变为 closed，页面回到关态；但紧随其后 UIA 焦点已是 `TogglePaneButton`（不是开关），且带中文 tooltip「关闭导航」（`v4-p1-ui-kbd-toggle-off.png`）。此时再按 Space 触发的是汉堡按钮 → 导航折叠为图标栏（`v4-p1-ui-kbd-toggle-on-focus.png`），不是再次切换 MCP。随后用鼠标重新展开导航并重新开启 MCP（端口 open），最终测试结束时已再关闭并确认 closed。

### 4.2 其他页 UIA 可达性（`v4-p1-uia-en-overview.txt`、`v4-p1-uia-en-settings.txt`）

- Overview：`MasterToggle`（TogglePattern，focusable，**name 空**）；`ResetHookBtn` name=`Reset Takeover`（InvokePattern，rect 636,392,116×32）；`DetachHookBtn` name=`Detach Takeover`（InvokePattern，rect **760,392,69×32**）；「Open Control Center」外层 Button **name 空**（InvokePattern，子 Text 有名称）；`PreviewGridView` 的 `PreviewTileItem` 为 ListItem（可拖拽重排，属设计行为，不是本次所说 Controls 非交互预览）。
- Settings：`LangCombo`（ComboBox，**name 空**，ExpandCollapse/Selection）、`AutoStartToggle`/`TrayToggle`/`ShowTrayToggle`/`RememberPosToggle`（Button+TogglePattern，**name 均空**）；`OpenDataDirBtn`/`ResetDefaultsBtn`/`ExitAppBtn` 名称与 InvokePattern 正常；`AdvancedDiagExpander`（ExpandCollapse）；`DiagRowsToggle`/`DiagTilesToggle`（有 Header，故 name 正确，TogglePattern）；`DiagRefreshButton`（InvokePattern）。
- 对照：中文界面下同一批控件可达性相同，缺陷为语言无关的 UIA 命名缺失。

### 4.3 Controls 预览不可交互（PASS）

- `v4-p1-uia-en-controls-data.txt`：Fan v2 卡片组内仅有 `Text`（Fan v2/Online/Fan duty 40%/Boost/Reset/Auto/Boost/Quiet）和 `ProgressBar`（RangeValuePattern，非可写交互），**无 Button / Toggle / Invoke / Selection / 可聚焦子项**；预览脚注为 `Text`。
- 鼠标真实点击预览「Boost」（685,263）后重新抓取 UIA：`v4-p1-uia-en-controls-data-afterclick.txt` 与点击前**逐字节相同**，无状态/焦点/文本变化，无设备事件。
- 源码对照（`4c08510:src/app-v3/Views/SliderAreaPage.xaml.cs` 第 201 行）：预览根 `new StackPanel { …, IsHitTestVisible = false, Opacity = online ? 1.0 : 0.55 }`；图标 `IsTabStop=false`，进度条 `IsHitTestVisible=false, IsTabStop=false`。与实测一致。

## 5. 发现的 UI 缺陷（仅记录，未修）

### BUG EN-1（中）Overview 英文主操作按钮被裁切
- 位置：English，Light/Dark，默认窗口 1040×720（距 640 DIP 还远）。
- 现象：Engine Status 卡片第三枚按钮显示为「Detach Ta」，右侧文字与边框被卡片/列边缘截断（`v4-p1-overview-en.png`，裁切 `artifacts/logs/v4-p1-ui-crop-overview-detach.png`）。
- 量化：UIA `DetachHookBtn` rect=760,392,**69×32**，其 UIA Name 却是完整 `Detach Takeover`；同排 `ResetHookBtn` 为 116×32。中文「退出接管」不触发；640 DIP 单列重排时英文三按钮均完整显示（`v4-p1-overview-en-640.png`），说明是 1040 双列布局下左列/卡片宽度不足所致（对应 `OverviewPage.xaml` 的 Engine 卡按钮区/两列布局）。

### BUG EN-2（中）English 模式多处中文残留 / 未本地化
1. **默认自定义按钮标题**：Overview 预览与 Custom Buttons 页在 English 下仍显示「截屏」「锁屏」「熄屏」「任务管理器」（`v4-p1-overview-en.png`、`v4-p1-custom-buttons-en.png`）。`AppConfig.CreateDefaultCustomActions()` 把默认 `Title` 硬编码为中文，且 title 作为用户数据保存，切语言不会翻译；英文环境首次安装也会得到中文默认名。同页外框/按钮/说明均已是英文，混排明显。另同一行 `[builtin] screenshot` 等内部标识直接暴露给用户（轻微观感问题）。
2. **系统卡片「节能模式」**：System Tiles 页及 Overview 预览中 `Microsoft.QuickAction.EnergySaverAcOnly` 在 English 下仍为中文「节能模式」，说明回退为通用 `Discovered from current Control Center (Microsoft.QuickAction.EnergySaverAcOnly)`（`v4-p1-tiles-en.png`、`v4-p1-overview-en.png` UIA `\u8282\u80fd\u6a21\u5f0f`）。`Loc.TileTitle/TileDesc` 的英文映射缺少 `EnergySaverAcOnly`（同列表的 Accessibility/Night light/Nearby sharing/Project 已正确英文）。
3. **Advanced & diagnostics 旧版显示兼容开关**：English 下两个 ToggleSwitch 的 On 文本仍是中文「开」（19:54 在 English→Settings→Advanced & diagnostics 展开态直接观测并记录；该临时整屏帧随后被后续截图覆盖，未另存最终 e2e 图，但同一窗口/同一构建可稳定复现：展开 EN 的 Advanced & diagnostics 即可看到）。原因是这两个 ToggleSwitch 未像主设置那样清空 OnContent/OffContent，WinUI 默认框架文案跟随 OS 显示语言（zh-CN）。同页标题/说明/Header 均已是英文。
4. **WinUI 框架文案与自动化名称**：EN 下 `TogglePaneButton` 的 tooltip/UIA Name 仍为「关闭导航」（`v4-p1-ui-kbd-toggle-off.png`、`v4-p1-uia-en-*.txt`）；`SettingsItem` 视觉已是「Settings」，但 UIA Name 仍为「设置」（`\u8bbe\u7f6e`）；滚动条 UIA 名称仍为中文（垂直/垂直小幅下降…）。属框架默认字符串随 OS 语言/内容更新后自动化名称未同步；按 app 级本地化验收口径应记为缺口。

### BUG A11Y-1（中）大量核心开关/下拉/按钮缺少无障碍名称
- English（中文同样结构）UIA 实测 name 为空：`McpEnableToggle`、`MasterToggle`、`AutoStartToggle`、`TrayToggle`、`ShowTrayToggle`、`RememberPosToggle`、`LangCombo`、Overview「Open Control Center」外层 Button。
- 视觉标签是独立 TextBlock，未通过 `AutomationProperties.Name`/`Header`/`LabeledBy` 关联到控件；屏幕阅读器只能读“开关/按钮”而读不出用途。对照组：`DiagRowsToggle`/`DiagTilesToggle` 用 Header，名称正确；`ResetHookBtn`/`DetachHookBtn`/MCP 三按钮/设置按钮均有名称。

### BUG 640-1（中）640 DIP 最小窗口下导航按钮与页面标题重叠
- 方法：Win32 `SetWindowPos` 将 App 窗口改为 640×720 @96 DPI（=640 DIP），Light+English；NavigationView 进入 minimal 模式（左栏隐藏，仅浮出汉堡按钮）。四页截图均复现。
- 现象：悬浮汉堡 `≡` 与页面标题首字母重叠——Overview「Control Center Takeover」的 C、Settings 的 S、Controls 的 C、Connect Agent 的 C 顶部笔画被 `≡` 压住（放大证据 `artifacts/logs/v4-p1-ui-zoom-640-overview-title.png`、`…settings-title.png`；原图 `v4-p1-*-en-640.png`）。观感为“≡ettings / ≡ontrol”。
- 其余 640 宽度检查：标题下卡片/开关/按钮正常重排；Overview 单列显示，Engine 三按钮完整；Controls 的 Fan v2 卡片与三按钮完整；Connect Agent 的 MCP JSON 与三按钮完整；Settings 各卡片/按钮完整（仅标题行冲突）。这是 **FAIL** 项，不是不可用（功能仍可操作）。

### BUG FOCUS-1（低-中）键盘切换 MCP 开关后焦点丢失到汉堡按钮
- 现象：`McpEnableToggle` 聚焦并按 Space 关闭 MCP 后，焦点立即变为 `TogglePaneButton`（见 §4.1 与 `v4-p1-ui-kbd-toggle-off.png`）。键盘用户若继续按 Space 会折叠导航，而不是停留在「Agent 连接」开关；需重新 Tab 穿过导航项。疑似开关所在卡片/配置区在状态切换时重建导致原焦点元素销毁。未验证 Tab 反向/Enter 是否同样（开关只响应 Space）。

### 文案瑕疵（低）
- 「Remember Scroll Position」采用 Title Case，其余设置标题为句首大写（Start silently at sign-in / Keep running in background / Show tray icon）；英文页脚「the App restarts」大小写与「应用/App」混用不统一。不影响功能。

## 6. 未跑/缺口（与 §2 对应）

- High Contrast、125%/150% DPI（原因见 §2 3a/3b）。
- zh-CN × Dark 组合、English × Dark × 640 组合未单独截图（Dark 仅英文 1040；640 仅英文 Light）。
- Controls 的加载中、Hub 不可用/投影损坏/离线 Provider/行或 tile 截断等错误与边界态未造景；仅覆盖空态（无 Provider）与在线有数据（Fan v2，1 行 3 tiles）。
- 语言持久化重启、MCP 三项按钮的实际动作/轮换确认框/剪贴板生命周期、设置页「重置默认配置/打开目录/退出」未执行（本次只验证 UIA 可达）。
- UIA 无障碍名称问题未做 Narrator 实听，仅 UIA 树取证。

## 7. 恢复状态（测试结束实测）

| 项 | 恢复值 / 验证 |
|---|---|
| App 语言 | `%LOCALAPPDATA%\WinControlBar\config.json` → `"language": "zh-CN"`；界面导航/设置/连接 Agent 全中文（`v4-p1-settings-zh-restored.png`、`v4-p1-restored-final.png`） |
| 主题 | `AppsUseLightTheme=1`、`SystemUsesLightTheme=1`；App 实时回到 Light |
| 窗口 | Win32 `GetWindowRect` = (218,53) **1040×720**；导航恢复展开（`v4-p1-restored-final.png`） |
| MCP | 回到初始 **off**：TCP `127.0.0.1:47893` → closed；配置区隐藏（`v4-p1-restored-final.png`） |
| 进程 | App PID 4664 `Responding=True`；Hub（deckhub2）保持运行；本次启动的 Provider（PID 556 已到期；PID 3384 已显式停止）无残留 |
| VM | 保持运行（由 suspend 状态 resume，未强制关机/重启）；未修改 guest 源文件或已安装 App |
| 仓库 | `git status` 仅新增本文件与 `artifacts/e2e|logs` 下 `v4-p1-*` 证据/辅助脚本；源码零改动 |

## 8. 结论

- 英文切换、Dark 跟随系统主题、Controls 空态/有数据、MCP 关/开、主要控件 UIA/键盘可达、Controls 预览非交互均**实测通过**。
- 640 DIP 可用但存在标题与导航按钮重叠（FAIL 项）；英文界面存在一处明显裁切（Overview「Detach Takeover」）与多处默认中文残留；UIA 无障碍命名缺口较大。
- 建议 P1 后续修复优先级：EN-1 裁切 → EN-2 本地化（默认按钮标题/EnergySaverAcOnly/诊断开关 OnContent）→ 640 标题重叠 → A11Y 名称 → FOCUS-1。以上均只记录，未在本次修改。
