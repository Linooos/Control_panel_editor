# v4 P1 UI 复审缺陷修复记录（640 DIP / EN 裁切 / UIA 名称 / MCP 焦点）

日期：2026-12-27 20:12–20:34（宿主机本地时间，+08:00）
写入范围：`src/app-v3/**`（含新增 `Controls/WrapPanel.cs`）、`artifacts/test-v4-p1-fixes.log`、本文件；实机证据临时放在 `artifacts/test-exchange/p1fix/`。未改后端/MCP 源码/测试工程/项目文件，未 git commit，未写 attribution/license。

## 1. 改动摘要

| # | 缺陷 | 改动文件 | 修复方式 |
|---|---|---|---|
| 1 | 640 DIP 最小窗口下左上 `TogglePaneButton` 压住各页标题 | `src/app-v3/MainWindow.xaml.cs` | 在 `NavigationView` 进入 `Minimal` 显示模式（窗口宽度 `< 720` DIP）时，仅给 `ContentFrame` 加顶部 `48` DIP 安全区；`Expanded`/`Compact` 模式保持 0 Margin，1040×720 原布局不变。通过 `DisplayModeChanged` + `SizeChanged` + `Loaded` 同步。 |
| 2 | English Overview `Detach Takeover` 被裁成 “Detach Ta” | `src/app-v3/Controls/WrapPanel.cs`（新）、`src/app-v3/Views/OverviewPage.xaml` | 新增极简 `WrapPanel`（水平排布，放不下时整项换行；`HorizontalSpacing`/`VerticalSpacing`）。Overview Engine 卡三按钮容器由横向 `StackPanel` 改为 `WrapPanel`，按钮保持自然宽度、不压缩文字；中文 1040 三按钮仍单行，英文 1040 变成两行完整显示。 |
| 3 | 必填控件 UIA `Name` 为空 | `McpPage.xaml.cs`、`OverviewPage.xaml`/`.xaml.cs`、`SettingsPage.xaml.cs`、`TilesPage.xaml.cs`、`CustomActionsPage.xaml.cs` | 在 `ApplyLanguage()` / 动态构建处调用 `AutomationProperties.SetName`，名称直接复用同一控件的可见标题/标签的既有本地化 key（中英文自动同步，无需新增 Loc 文案）。点名项：`McpEnableToggle`、`MasterToggle`、`AutoStartToggle`/`TrayToggle`/`ShowTrayToggle`/`RememberPosToggle`、`LangCombo`、Open Control Center（新增 `x:Name="OpenControlCenterBtn"`）；同类补齐：`DiagRowsToggle`/`DiagTilesToggle`（与 Header 同步）、Tiles 页与 Custom Buttons 页动态 Toggle、`MaxRowsCombo`/`BrightnessModeCombo`、Custom Buttons 的 `Placement` ComboBox 与图标 Edit/Delete 按钮。 |
| 4 | MCP 开关按 Space 关闭后焦点跳到 Hamburger | `src/app-v3/Views/McpPage.xaml.cs` | 根因：`Sync()` 在操作期间执行 `McpEnableToggle.IsEnabled = !_busy`，禁用焦点控件导致焦点被移到 `TogglePaneButton`。修复：不再在 busy 期间禁用开关；`Toggled` 中若 `_busy` 则只 `Sync()` 回显真实状态，不发起并发操作；并增加保守的焦点恢复兜底 `RestoreToggleFocusIfLost(priorFocus)`：仅当页面仍加载（`_loaded && XamlRoot != null`）、之前焦点确实在开关上（记住原 `FocusState`）、现在焦点已离开且落在导航 chrome/页面外（未抢走用户主动移到本页其他控件的焦点）时，用原 `FocusState` 调回 `McpEnableToggle.Focus`。 |

### 1.1 各项设计说明

- **640 安全区**：`MinimalNavigationSafeTop = 48` 覆盖四页及冻结页以外的所有 Frame 页面，一处生效；只在 minimal 叠加模式需要，Compact（720–980 DIP）下汉堡按钮位于 48 DIP 图标栏内，内容列本身已让开，不加安全区；≥980 DIP Expanded 内容起始于 188 DIP 导航栏右侧，保持原样。
- **Detach 换行**：`WrapPanel.MeasureOverride` 以可用宽度对子项贪心排布，`Measure` 子项用无限宽获取自然尺寸，`Arrange` 以 `DesiredSize` 定位并返回 `finalSize`；仅当一行放不下才换行，放得下时坐标/间距与横向 `StackPanel Spacing=8` 等价。宽度不足时首行 “Open Control Center” + “Reset Takeover”，第二行 “Detach Takeover”，按钮宽度完整（不再依赖卡片裁剪）。
- **UIA 名称与本地化**：例如 `MasterToggle -> Loc.T("ov_enable_title")`、`McpEnableToggle -> Loc.T("mcp_status_title")`、`LangCombo -> Loc.T("st_lang_label")`、四个设置开关分别取 `st_autostart_title` / `st_tray_title` / `st_show_tray_title` / `st_remember_pos_title`、`OpenControlCenterBtn -> ov_open_cc`。因此切语言后 Loaded/ApplyLanguage 重设名称与界面一致；动态 Toggle 取当前项标题（`tile.Title` / `act.Title`），随语言重建时同步。
- **MCP 焦点**：因为开关保持 `IsEnabled=true`，键盘/鼠标焦点不会因禁用被移走；`_busy` 期间的二次输入被 `Sync()` 还原视觉状态，不改变服务状态。兜底只在“原焦点在开关 + 页面仍加载 + 当前焦点不在本页内控件”同时满足时触发，避免异步操作期间抢用户已移动的焦点。

## 2. 验证结果

完整命令/输出/数值见 [artifacts/test-v4-p1-fixes.log](../artifacts/test-v4-p1-fixes.log)。

### 2.1 构建与回归（宿主本地 SDK）

- `build src/app-v3/WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore`：**0 warnings / 0 errors**。
- `tests/app-v3-mcp`：**53/53 checks passed**（未改 MCP 源码；MCP 测试工程不编译 Views/XAML，UI 改动由下方实机验证覆盖）。
- 自包含 publish + zip + `vm_copy_host_to_guest` + guest `robocopy` 部署成功；新 `WinControlBar.dll` SHA-256 `B78975CD…E3F418`、`WinControlBar.exe` `D51FE552…BAF57A` 与 host publish 一致（`Hook.dll` 新旧相同，因 ShellHost 占用跳过覆盖）。

### 2.2 实机最小验证（已有 clone VM `WCB-Eval-v2-20261226`，Win11 26300，1476×874 @96 DPI，English Light）

| 验证项 | 实测结果 | 证据 |
|---|---|---|
| 640 DIP 标题重叠 | **PASS**：`SetWindowPos 640×720` 后 minimal 模式；UIA `TogglePaneButton` rect `230,104,40×36`（底 140），Settings `StTitleText` rect `250,159,576×38`（顶 159，较汉堡底低 19px）；Overview/Controls/Connect Agent 标题均完整显示在 ≡ 下方；1040×720 时 Overview 标题 rect 仍为 `439,111,407×38`，未加安全区 | `artifacts/test-exchange/p1fix/14-settings-en-640.png`、`15-overview-en-640.png`、`16-controls-en-640.png`、`17-mcp-en-640.png` |
| English Detach 裁切 | **PASS**：1040×720 English 下按钮换行，`OpenControlCenterBtn` `456,392,172×32`、`ResetHookBtn` `636,392,116×32`、`DetachHookBtn` `456,432,126×32`（缺陷时为 `760,392,69×32`）；中文 1040 三按钮仍单行且位置正常 | `artifacts/test-exchange/p1fix/07-overview-en.png`（EN）、`06-resumed.png`（zh 1040） |
| UIA 名称 | **PASS**：Overview `MasterToggle="Enable WinControlBar Takeover"`、`OpenControlCenterBtn="Open Control Center"`；MCP `McpEnableToggle="Agent connection"`；Settings `LangCombo="Language"`、`AutoStartToggle="Start silently at sign-in"`、`TrayToggle="Keep running in background"`、`ShowTrayToggle="Show tray icon"`、`RememberPosToggle="Remember Scroll Position"`；Tiles 页动态开关 name=卡片标题且 `MaxRowsCombo`/`BrightnessModeCombo` 有名称；Custom Buttons 动态开关 name=`act.Title`，`Placement` 与 Edit/Delete 均有名称 | UIA dump 摘要见 `artifacts/test-v4-p1-fixes.log` §4.3（临时 dump 文件已清理） |
| MCP 键盘空间键焦点 | **PASS**：English 640×720 Connect Agent，Tab 聚焦 `McpEnableToggle` 后按 Space：`toggle_state=On, enabled=True, port 47893 open`，焦点仍在 `McpEnableToggle`；再按 Space 关闭：`toggle_state=Off, enabled=True, port 47893 closed`，焦点仍是 `McpEnableToggle`（非 `TogglePaneButton`） | `artifacts/test-exchange/p1fix/18-mcp-kbd-off-focus.png`（焦点环在开关上） |
| 状态恢复 | App 恢复 `zh-CN`、MCP off（47893 closed）、窗口 `218,53,1040×720`、新二进制运行中（PID 2092，Responding）；Light 未改 | `artifacts/test-exchange/p1fix/19-restored-zh-1040.png` |

说明：部署过程中曾用 `vm_powershell`（管理员）`Start-Process` 启动 App，高完整性进程收不到 vmtools 低完整性 `SendInput`（导致最初点击/按键无效与早期空白截屏）；改用 `explorer.exe` 以普通用户完整性启动后按键、鼠标、截屏均正常，最终验证全部在普通完整性进程上完成。此为测试启动方式问题，不是产品缺陷。

## 3. 未处理 / 未验证项

### 3.1 按任务约定不在本次处理（保留记录）

- English 下默认自定义按钮标题仍显示中文（“截屏/锁屏/熄屏/任务管理器”）：`AppConfig.CreateDefaultCustomActions()` 持久化中文 Title，属 EN-2 既有数据；因此 Custom Buttons 页动态开关的 UIA name 在 English 下也随 `act.Title` 显示中文，与可见卡片标题一致。
- 系统卡片 `EnergySaverAcOnly` 英文回退中文“节能模式”（`Loc.TileTitle/TileDesc` 映射缺失）未改。
- 诊断区 `ToggleSwitch` 的 OnContent/OffContent 框架中文“开”未改（本次只补 UIA Name/Header 同步）。
- WinUI 框架自带中文 tooltip/UIA 名称（`TogglePaneButton`「关闭导航」、`SettingsItem`「设置」等）未改。
- High Contrast、125%/150% DPI 缩放未验证/未改。
- “Remember Scroll Position” Title Case 文案瑕疵未改。

### 3.2 未实机覆盖的项

- 中文界面 640 DIP 与中文 Overview 的逐页截图未重新采集（同一代码路径；已用中文 1040 Overview 与英文 640 四页验证；UIA geometry 为英文 Settings 640）。
- 未复跑完整 UI 矩阵（Dark、Controls 有数据/空态全量、MCP Show key/Copy/Rotate 实际动作、语言下拉切换持久化等）；本次只做本任务相关最小实机验证。
- `RestoreToggleFocusIfLost` 兜底分支在本次实机中未被触发（根因修复后焦点未丢）；是否在其他焦点异常路径触发仅做代码审查，未单独造景验证。
- `DiagRowsToggle`/`DiagTilesToggle` 的 UIA name 在 Expander 展开态未单独 dump（ApplyLanguage 无条件设置，与 Header 同一 key；此前 Header 已保证有名称）。
- 自定义 `WrapPanel` 的换行布局在超窄卡片宽度（远小于 390 DIP）和 RTL 下未测试；当前仅用于 Overview Engine 卡按钮行，英文 1040 与中文 1040/640、英文 640 已实机覆盖。

## 4. 变更文件清单

- `src/app-v3/MainWindow.xaml.cs`（minimal 模式顶部安全区）
- `src/app-v3/Controls/WrapPanel.cs`（新增，水平换行 Panel）
- `src/app-v3/Views/OverviewPage.xaml`（`WrapPanel`、`OpenControlCenterBtn` 命名、xmlns）
- `src/app-v3/Views/OverviewPage.xaml.cs`（MasterToggle / OpenControlCenterBtn UIA 名称）
- `src/app-v3/Views/McpPage.xaml.cs`（McpEnableToggle UIA 名称、busy 不禁用开关、焦点兜底）
- `src/app-v3/Views/SettingsPage.xaml.cs`（LangCombo + 四个设置开关 + 两个诊断开关 UIA 名称）
- `src/app-v3/Views/TilesPage.xaml.cs`（Tiles 动态开关、两个 ComboBox UIA 名称）
- `src/app-v3/Views/CustomActionsPage.xaml.cs`（动态开关、Placement ComboBox、Edit/Delete 按钮 UIA 名称）
- `artifacts/test-v4-p1-fixes.log`、`docs/reviews/v4-p1-fixes.md`
- 实机证据（临时目录，未入库）：`artifacts/test-exchange/p1fix/*.png`（已删除大体量 publish/zip 暂存）
