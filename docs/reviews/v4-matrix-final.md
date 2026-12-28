# v4 实机矩阵收尾报告（S1 / P1 / P4）

- 日期：2026-12-28（Asia/Shanghai）
- 基线：`95e7a052a65e91f7f36457573f5570200c8a55ec`（`95e7a05`）
- 范围：guest VM 实机矩阵、证据归档、小问题判定；**未修改源码、未修改 About 页、未 git commit**。
- 凭据：本报告与日志均不含 guest 凭据或 token。

> 后续复验补记（2026-12-28 21:33）：本报告记录的 Dark→Light App 残影已在后续提交修复并经 VM 逐页/像素复验；DPI 125% 也在后续尝试中生效并完成截图。两项最终结果以 [v4-app-theme-switch.md](v4-app-theme-switch.md) §7 为准；High Contrast 与 legacy 强杀残留仍未关闭。

## 1. 结论总览

| 矩阵项 | 结果 | 摘要 |
|---|---|---|
| 最新 App + 最终 Hook 部署 | **PASS** | App 为新发布构建；最终 Hook SHA-256 匹配；Hook 实机 `v4_rows_mounted groups=5 items=19`。 |
| 中文 App 控件组 / 只读 live / 草稿 / About | **PASS** | 控件组在线显示 `S1S2 V4 Demo` 已发布预览 + 待审草稿 `Fan preview`；关于页空白。 |
| English（App Overview/Controls/MCP/About） | **PASS** | 干净 Hub 下 `language=en-US`、provider `--lang en`，App 英文无 CJK 错误，About 空白；CC v4 标签英文（系统原生磁贴仍随 OS 语言中文）。 |
| Dark 主题 | **PASS** | Dark 下 Hook `theme=2`，App Overview/Controls + 实际 Control Center 全深色、可读、无浅色卡片残留。 |
| Light 恢复（Dark→Light 运行时切换） | **FAIL（新发现残余）** | 切回 Light 后 App 控件组预览卡片内文字仍白/近白，白底几乎不可读；全新 Light 启动基线正常。 |
| High Contrast | **NOT-RUN（阻塞）** | guest 缺 `Ease of Access Themes` 目录/主题；复制 WinSxS `hcblack.theme` + `OpenThemeAction`、`SPI_SETHIGHCONTRAST` 均未生效。 |
| DPI 125% / 150% | **NOT-RUN（未生效）** | Settings Display 菜单可见 125%，选择后 `AppliedDPI=96`、`PerMonitorSettings` 空、`GetDpiForWindow(App)=96`；未重启/注销，150% 未做。 |
| S2 legacy v2 + v4 混合（优雅退出） | **PASS** | legacy 优先：`v4_unmounted_legacy_priority`、`v2_rows_built rows=1`、`v2_tiles_built count=2`；12s 自然到期后自动 `v4_rows_mounted groups=5 items=19`，无崩溃。 |
| S2 legacy 强杀（未 retire） | **FAIL（残余边界）** | 强杀 `provider_v2.py` 后 CC 中 legacy 行残留/灰显，v4 超过 2 分钟未自动恢复；清空并重建 Hub 后恢复。 |
| 压力（接管开关 off/on） | **部分 PASS** | 20 个 off/on 周期（40 次点击）：日志 `renderer stopped (config disabled)` +20；`v4_rows_mounted` +40；最终 `enabled=true`、App/ShellHost/CC 正常。**非 100 次挂载/卸载**。 |
| 错误/损坏/截断 UI | **部分观察 / NOT-RUN** | 中途一次 provider 重启用时观察到 App Controls `Offline` + 预览禁用（旧数据不崩）；未做草稿文件破坏/刷新与截断 UI。 |

## 2. 构建、哈希与部署

### 2.1 构建

- 在 `95e7a05` 干净状态下执行：

```powershell
.dotnet\dotnet.exe publish src\app-v3\WinControlBar.App.csproj -c Release -r win-x64 `
  --self-contained true -p:Platform=x64 -p:WindowsAppSDKSelfContained=true `
  -p:WindowsPackageType=None -o .runtime\app-matrix --no-restore
```

- 发布日志：`artifacts/build/vm-matrix-app-publish.log`。
- 发布后用最终 Hook 覆盖 `.runtime\app-matrix\WinControlBar.Hook.dll`。
- 说明：发布完成（19:22:46）后，工作区出现并发改动（P5 相关，`Controls/*` 删除、`Loc.cs`/csproj 等 19:24 后修改及 `artifacts/build/p5-tests-*`）；**本次部署产物对应发布时的 95e7a05 干净状态，不含后续 P5 工作区改动**。

### 2.2 guest 已部署文件（最终状态日志核对一致）

| 文件 | 字节 | SHA-256 |
|---|---:|---|
| `WinControlBar.exe` | 553,472 | `5111FAD87EC8DB0D84FF6BCC045B67BF09C4460E26DD82A1896863A08DB6A101` |
| `WinControlBar.dll` | 990,720 | `3FB10D0B4596A7C77ECE47AB8BF0FBB88D5DBB148A597EC2168A0D62D5F5AD2B` |
| `WinControlBar.Hook.dll` | 1,255,936 | `49EB17580829BFF908A7B7E7248C32C2848A9A1ACD86BB6420F4EE3B3B60E9C2` |
| `resources.pri` | 1,357,456 | `8FAE24D1A25EBAB09097CF8FCE046A96CEC3C226CA45D44876B0C9817C9B6EC1` |

- 部署方式：停止 WinControlBar/ShellHost/python；`C:\WCB\app-matrix.zip` 在 guest 解压 staging；旧目录移至 `C:\WCB\WinControlBar.before-matrix` 后替换为 staging。
- 旧 `About` 目录在 guest 不存在；新安装中 `dir_about=False`。部署文件数 448。
- 实机 Hook 日志：`v4_poll_connected ... providers=1 groups=5 items=19`，`v4_rows_mounted groups=5 items=19 ... theme=1`。

## 3. 逐项实机结果与证据

### 3.1 中文基线（Light，全新启动）

- 总览+CC 初始：`artifacts/e2e/v4-matrix-00-after-deploy.png`；App Overview 中文、CC 实际显示 5 组 v4 行（风扇控制、风扇状态、快捷操作、无线网络、系统信息）。
- 控件组：`artifacts/e2e/v4-matrix-01-zh-controls-light.png`。
  - `S1S2 V4 Demo` 在线，只读预览全部 5 组可见（风扇控制 60%、风扇状态 4/电源、系统信息、快捷操作/运行、无线网络/WiFi）。
  - 下方“待审草稿（仅预览）”显示 `Fan preview` 与“待审”标记。
- 关于页：`artifacts/e2e/v4-matrix-02-zh-about-blank.png` —— 右侧内容区纯空白，无任何文字/图像。
- 控制中心 Light 基线：`artifacts/e2e/v4-matrix-10-zh-light-cc.png`。

### 3.2 English

- `%LOCALAPPDATA%\WinControlBar\config.json` 的 `language` 改为 `en-US`；provider 以 `--lang en` 启动。
- 第一次仅替换 provider/重启 App 时，Hub 中旧 registration 尚在，新 provider 以 `created=false` 注册后退出，App Controls 显示 `S1S2 V4 Demo EN / Offline` + 旧中文禁用预览（`v4-matrix-04-en-controls.png`，作为离线态旁证）。
- 随后清空 `C:\WCB\v4hubstate` 并重启 Hub + provider(`--lang en`) + App 后正常：
  - Overview 英文：`artifacts/e2e/v4-matrix-03-en-overview.png`、`v4-matrix-07-en-overview-online.png`（重启后的 Overview）。
  - MCP/Connect Agent 英文：`artifacts/e2e/v4-matrix-05-en-mcp.png`。
  - About 空白：`artifacts/e2e/v4-matrix-06-en-about-blank.png`。
  - 实际 CC：`artifacts/e2e/v4-matrix-08-en-overview-cc.png` —— App Overview 英文；CC v4 行为英文（Fan control、Fan state、Power、Quick action、Run、WiFi、More options、All systems ready、Details）。顶部原生 Windows 磁贴仍为中文（OS 显示语言 zh-CN，不是 App 文本）。
  - Controls 在线英文：`artifacts/e2e/v4-matrix-09-en-controls-online.png` —— `S1S2 V4 Demo EN` 在线，标题 `Controls`、草稿 `Review drafts (preview only)` / `Ready for review`，v4 预览均英文。
- 测试后恢复 `zh-CN` + provider `--lang zh`，并重新启动 App 与 Hub，中文基线继续通过。

### 3.3 Dark 主题

- 设置 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize`：
  - `AppsUseLightTheme=0`、`SystemUsesLightTheme=0`
  - 广播 `WM_SETTINGCHANGE` + `"ImmersiveColorSet"`。
- Hook 日志由 `theme=1` 更新为 `v4_rows_mounted ... theme=2`（无重启 App，实时跟随）。
- 截图：
  - `artifacts/e2e/v4-matrix-11-dark-zh-overview-cc.png`：App Overview + CC 全深色，文字/开关/滑块/卡片清晰。
  - `artifacts/e2e/v4-matrix-12-dark-zh-controls-cc.png`：App Controls 深色 + 实际 CC；v4 live 只读预览和待审草稿可见，无浅色卡片残留，均可读。
- Dark 切换本身 **PASS**。

### 3.4 Dark→Light 运行时恢复（新发现 FAIL）

- 恢复 `AppsUseLightTheme=1`、`SystemUsesLightTheme=1` + `WM_SETTINGCHANGE` 后：
  - Hook 正确回到 `theme=1`，日志 `v4_rows_mounted ... theme=1`（20:09:49.690）。
  - 但最终截图 `artifacts/e2e/v4-matrix-17-final-restored-light.png` 显示 App“控件组”卡片内多数字体（`S1S2 V4 Demo`、`风扇控制`、`自动 (auto)`、各信息行标题/说明等）仍为白/近白色，背景已切回浅色，**对比度极低、几乎不可读**；蓝色按钮文字仍可见。
  - 对比全新 Light 启动截图（`v4-matrix-01-zh-controls-light.png`、`v4-matrix-10-zh-light-cc.png`）完全正常，说明是**运行时 Dark→Light 切换后 App 主题/画刷未正确刷新**的残余问题，而非初始主题资源。
  - 未在本轮修改源码；留在 VM 供 lead 的对比度补丁复验（观察时 VM 保持 Light + App 运行）。

### 3.5 High Contrast（NOT-RUN，尝试已记录）

- 初始系统：`HKCU\Control Panel\Accessibility\HighContrast\Flags=126`，`High Contrast Scheme` 为空；当前主题 `C:\Users\pc\AppData\Local\Microsoft\Windows\Themes\Custom.theme`。
- 发现 guest 镜像缺失高对比主题目录：`C:\Windows\Resources\Ease of Access Themes` 不存在/为空；`C:\Windows\Resources\Themes` 只有 `aero.theme`。
- 在 WinSxS 找到 `hcblack.theme`（2601 字节，路径 `...\amd64_microsoft-windows-classic_31bf3856ad364e35_10.0.26100.1_none_8e4d9719773d4211\hcblack.theme`）：
  1. 复制到 `C:\Windows\Resources\Ease of Access Themes\hcblack.theme`，调用 `rundll32.exe themecpl.dll,OpenThemeAction`；6s 后 `CurrentTheme` 仍为 `Custom.theme`，Flags 仍 126，无画面变化。证据：`artifacts/e2e/v4-matrix-hc-attempt1.png`。
  2. P/Invoke `SystemParametersInfo(SPI_SETHIGHCONTRAST=0x0042, ..., SPIF_UPDATEINIFILE|SPIF_SENDCHANGE)` 分别传 `"High Contrast Black"`、`"hcblack"`，返回值 `True`（err=203/0），但注册表 Flags/High Contrast Scheme 不变、无画面变化，且脚本在第二次调用后以 `0xC0000409` 退出。证据：`artifacts/e2e/v4-matrix-hc-attempt2.png`（与 attempt1 等长字节）。
  3. Settings → Accessibility 搜索 `contrast` 能看到 `Contrast theme settings` / `Choose a contrast theme` 建议项（`v4-matrix-hc-settings5.png`），但点击后落到 Accessibility 主页，页面无 Contrast themes 入口（`v4-matrix-hc-settings6/7/8.png`），与主题包缺失一致。
- 清理：已删除临时复制的 `hcblack.theme` 与空 `Ease of Access Themes` 目录；未改 Flags/主题状态。
- 结论：**高对比度未能在本 guest 启用，矩阵项 NOT-RUN**；不是产品崩溃结论。

### 3.6 DPI 125% / 150%（NOT-RUN，未生效）

- 初始：`AppliedDPI=96`，`Win8DpiScaling=0`，`HKCU\Control Panel\Desktop\PerMonitorSettings` 为空，`vm_guest_info` display dpi=96，App `GetDpiForWindow=96`。
- 尝试：Settings → System → Display，Scale 菜单显示 `100% (Recommended)` / `125%`（`artifacts/e2e/v4-matrix-dpi-settings2.png`、`v4-matrix-dpi-scale-menu.png`）；点击 `125%` 选项后：
  - 回到桌面/App 界面，但 `AppliedDPI` 仍 96、`PerMonitorSettings` 仍空、`Win8DpiScaling=0`、`GetDpiForWindow(App)=96`、`vm_guest_info` dpi=96。
  - 证据：`artifacts/e2e/v4-matrix-dpi-after-click125.png`、`v4-matrix-dpi-now.png`。
- 预计需要注销/重启或写 `PerMonitorSettings` 后重登；为不无限占用 VM（lead 等待 Hook 对比度编译复验），未进行重启/注销，未尝试 150%。
- 结论：**DPI 矩阵项 NOT-RUN**，guest 保持 100%/96 DPI 原状。

### 3.7 S2 legacy v2 + v4 混合

- 环境：v4 Hub + `s1s2.demo` 运行，App/CC 打开且 v4 rows mounted。
- 启动 legacy：`C:\WCB\python\python.exe C:\WCB\app\provider_v2.py --hub-file C:\WCB\v4hubstate\hub.json --duration 12 --event-log C:\WCB\logs\matrix-legacy-v2-events.jsonl`（通过 `cmd /c` 隐藏运行）。
- 混合态：
  - Hook 日志：`v2_layout_diagnostics 12:tile_no_room;12:local.fan.v2;9:fan.quiet;` → `v4_unmounted_legacy_priority` → `v2_l1_fallback_attached rows=1 insertRow=1` → `v2_rows_built rows=1 ...` → `v2_tiles_built count=2 theme=2`。
  - 截图 `artifacts/e2e/v4-matrix-13-dark-legacy-mixed.png`：CC 显示 legacy v2 的 Auto / Boost 两个磁贴、`Fan duty 40%` 滑块及两个小圆按钮；App 控件组仍显示 v4 live 预览（在线），无崩溃。legacy 优先符合预期。
- 优雅退出（自然到期 12s）：
  - 约 12.3s 后 Hook 自动记录 `v4_rows_mounted groups=5 items=19 pending=0 insertRow=1 ... theme=2`（19:57:16.969）。
  - 截图 `artifacts/e2e/v4-matrix-15-dark-graceful-recovery.png`（恢复后 v4 rows 实际可见）。
  - **PASS**。
- 强杀边界：
  - 早期测试中用 `Stop-Process -Force` 强杀 `provider_v2.py`，未走 `retire()`；CC 中 legacy `Fan duty` 变为灰显但行仍残留，Hook 未再记 `v4_rows_mounted`，v4 在 3s/12s/更长（>2 分钟）均未自动恢复；截图 `v4-matrix-14-hardkill-legacy-stale-3s.png`、`-12s.png`、`-still.png`。
  - 重新清空 Hub 状态并重启 App/Hub 后恢复；全新启动时 `v4-matrix-14b-dark-clean-mount.png` 正常。
  - 结论：优雅退出 **PASS**；强杀/未 retire 的 legacy 残留是残余边界问题（非崩溃）。

### 3.8 压力测试（接管开关 off/on）

- 先验证单次：点击 App 总览“启用 WinControlBar 接管”开关 (797,253)，关闭后 Hook `v4 renderer stopped (config disabled)` / `RestoreAllOnUI restored native drag + original ItemsSource`；再开启后 `v4_rows_mounted` 恢复。证据 `v4-matrix-stress-toggle-off2.png`、`v4-matrix-stress-toggle-on2.png`。
- 自动压力：20 个周期 = 40 次点击（每周期关 0.95s → 开 1.4s），全程约 50s：
  - 压力前 `v4_rows_mounted=14`；压力后 `54`（**+40**，每次重新接管通常会记 2 条 mounted：首次 host ready + 二次布局/重载）。
  - `v4 renderer stopped (config disabled)`：`1 → 21`（**+20**，与 20 次关闭精确一致）。
  - 最终 `config.enabled=true`；`WinControlBar`、`ShellHost` 存在且 `Responding=True`；CC 仍显示 v4 5 组行；无崩溃/无未应答。
  - 截图 `artifacts/e2e/v4-matrix-16-dark-post-stress.png`。
- 结论：**部分 PASS**（20 个 off/on 周期，符合 fallback 20-30 次；**并非 100 次挂载/卸载**，未测长时内存/句柄泄漏曲线）。

### 3.9 错误 / 离线 / 损坏 / 截断（部分观察，其余 NOT-RUN）

- 离线 UI 旁证：第一次英文 provider 重启时 `v4-matrix-04-en-controls.png` 显示 `S1S2 V4 Demo EN` + `Offline`，预览控件全部禁用/淡化，App 不崩；由于旧 provider 数据残留，预览文字仍为中文旧值（未作为英文通过依据）。
- 未执行草稿文件损坏 + 刷新测试；未执行截断快照 UI 专项；不冒称通过。

## 4. 残余问题与建议

1. **P1/P4 对比度（高优先）**：Dark→Light 运行时切换后 App 控件组文字白底几乎不可读，证据 `v4-matrix-17-final-restored-light.png`；全新 Light 启动正常。`v4-matrix-17` 当前 VM 实机仍可复现，VM 已保持 Light+运行态与状态证据供 lead 的补丁复验。
2. **High Contrast 未测**：guest 缺高对比主题包，SPI/主题文件均无法启用；需恢复/安装高对比主题包后在具备签名登录会话的镜像复测。Hook 对比度修复需另找可用 HC 环境或安装主题后验证。
3. **DPI 未测**：需要注销/重启或离线注入 PerMonitorSettings；本轮未做，避免长期占用 VM。可在后续专门窗口完成 125%/150%。
4. **S2 legacy 强杀残留**：强杀未 retire 时 Hub/CC 残留 legacy 行，v4 不自动恢复；优雅退出正常。建议后续在 Hub lease 过期清理或 Hook 忽略离线 legacy 行方向处理（本轮未改代码）。
5. **压力覆盖有限**：20 周期 off/on（+20 stop、+40 mount 日志），非 100 次挂载/卸载；每次重新接管有两条 mounted 日志，属重复计数/重挂行为，未见功能故障但值得关注。
6. **构建快照**：本次部署为 95e7a05 干净状态产物；并发 P5 改动未纳入。若最终交付需 P5，需要重新发布并复跑受影响矩阵项。
7. **未改 About 页（保持空白）、未引入任何外部项目文字、未 git commit**。

## 5. 证据文件清单

### 5.1 日志（已从 guest 拷贝）

- `artifacts/build/vm-matrix-app-publish.log` — dotnet publish 输出。
- `artifacts/build/vm-matrix-final-state.log` — 最终 guest 进程、已装哈希、主题/DPI/config 投影、Hook 计数。
- `artifacts/build/vm-matrix-app-launch.log` — App 启动日志/运行时配置。
- `artifacts/e2e/v4-matrix-hook.log` — guest `hook.log` 全量（注意含部署前旧进程残留行；压力增量按测试前后差值计算）。
- `artifacts/e2e/v4-matrix-provider-events.jsonl` — 最终 zh provider 事件。

### 5.2 截图（`artifacts/e2e/`）

- 中文基线：`v4-matrix-00-after-deploy.png`、`01-zh-controls-light.png`、`02-zh-about-blank.png`、`10-zh-light-cc.png`。
- 英文：`03-en-overview.png`、`04-en-controls.png`（首次重启离线旁证）、`05-en-mcp.png`、`06-en-about-blank.png`、`07-en-overview-online.png`（重启后 Overview）、`08-en-overview-cc.png`、`09-en-controls-online.png`。
- Dark：`11-dark-zh-overview-cc.png`、`12-dark-zh-controls-cc.png`。
- Light 恢复对比度残余：`17-final-restored-light.png`。
- High Contrast 尝试：`v4-matrix-hc-attempt1.png`、`hc-attempt2.png`、`hc-settings.png` 至 `hc-settings8.png`。
- DPI 尝试：`v4-matrix-dpi-settings1.png`、`dpi-settings2.png`、`dpi-scale-menu.png`、`dpi-after-click125.png`、`dpi-now.png`。
- S2/压力：`13-dark-legacy-mixed.png`、`14-hardkill-legacy-stale-3s.png`、`-12s.png`、`-still.png`、`14b-dark-clean-mount.png`、`15-dark-graceful-recovery.png`、`16-dark-post-stress.png`、`stress-toggle-off2.png`、`stress-toggle-on2.png`。

## 6. VM 交接状态（已释放）

- App（新发布 5111FAD8…）运行中；Hook 为最终 `49EB1758…`；Hub（`C:\WCB\v4hubstate`）+ demo provider `s1s2.demo --lang zh` 运行中。
- App config：`enabled=true`、`language=zh-CN`、`maxVisibleRows=5`。
- Windows：Light 主题（`AppsUseLightTheme=1`、`SystemUsesLightTheme=1`），Hook 最新 `v4_rows_mounted ... theme=1`。
- High Contrast：Flags=126、Scheme 空、未启用；临时 `hcblack.theme` 已移除。
- DPI：100%（AppliedDPI=96，PerMonitorSettings 空）。
- 备注：最终截图 `v4-matrix-17` 中 App Controls 白底白字为待修残余；VM 可直接由 lead 接管做 Hook 对比度修补复验。
