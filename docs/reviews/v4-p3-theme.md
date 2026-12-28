# V4 P3 — legacy custom tile（锁屏/截屏）Light 主题对比度修复与实机验证

日期：2026-12-28（Asia/Shanghai）
范围：`hook_tap.cpp` 的 legacy custom action 叠层瓦片 + 新增纯逻辑主题头与测试；未改 App / Python Hub / SDK。这是 `v4-p3-drag.md` 之外的独立后续修复；最终 Hook 同时包含滑块拖拽/键盘修复（`49EB…`）与本主题修复。

## 1. 结论

| 项 | 结果 |
| --- | --- |
| 问题 | `custom:lock` / `custom:screenshot`（客户端配置中的自定义动作瓦片）在 **Light** Control Center 上白色图标几乎融入浅色卡片，视觉上像被禁用/灰掉；原生瓦片正常。 |
| 根因 | `hook_tap.cpp::BuildCustomTilesInPagerUI` 硬编码了深色主题配色（底色/悬停/按下/边框全是低透明白，图标前景 `fgWhite`，label 未设主题前景）。 |
| 修复后最终 DLL | **1,260,032 bytes / SHA-256 `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E`** |
| 原生测试（guest MSVC） | **ALL_NATIVE_TESTS_OK**：model 374 / layout 2658 / control 512 / snapshot 314 / primitives **531**（原 512，新增 19 checks）。 |
| 实机 Light | **通过**：锁屏/截屏图标由近白（min 亮度 228，近乎卡片背景 227）变为深色（min 26，与原生 27 一致）；卡片/瓦片/边框与原生观感一致。 |
| 实机 Light→Dark→Light | **通过**：运行时两次主题切换均自动重建叠层并输出 `custom_tiles_built theme=dark count=2` / `theme=light count=2`；Dark 配色与原生一致。 |

归档文件：

- `artifacts/build/WinControlBar.Hook-v4-p3-theme.dll`
- `artifacts/build/v4-hook-msvc-theme.log`
- `artifacts/build/v4-hook-native-tests-msvc-theme.log`
- `artifacts/e2e/v4-theme-00-before-light-matrix.png`（修复前 Light 基线，取自矩阵截图 `v4-matrix-00-after-deploy.png`）
- `artifacts/e2e/v4-theme-01-light-after-fix.png`（修复后 Light，初次挂载）
- `artifacts/e2e/v4-theme-02-dark-after-switch.png`（运行时切 Dark）
- `artifacts/e2e/v4-theme-03-light-after-back.png`（运行时切回 Light）
- `artifacts/e2e/v4-theme-04-tiles-before-zoom.png` / `v4-theme-05-tiles-after-zoom.png`（同区域 2× 放大对比）
- `artifacts/e2e/v4-theme-hook.log`（本次 Hook 日志，含三次 `custom_tiles_built`）

## 2. 根因证据（修复前）

- 客户端 `config.json` 的 `tileOrder` 为：`Accessibility, EnergySaverAcOnly, BlueLightReduction, ProjectL2, custom:lock, NearShare, custom:screenshot`；发灰的两个正是 `custom:lock` 与 `custom:screenshot`，由 legacy 自定义动作叠层绘制，不是原生 tile。
- `BuildCustomTilesInPagerUI` 原实现：
  - `bgNormal = FromArgb(0x10, 0xFF, 0xFF, 0xFF)`、`bgHover = 0x19 白`、`bgPress = 0x0B 白`；
  - `borderGrad` 上下边为 `0x26 / 0x1D` 白；
  - `CreateCustomIconVisual(act, surface, 16.0, fgWhite)`，`fgWhite = Colors::White()`；
  - `label` 未设置前景色。
- 对修复前 Light 截图 `v4-theme-00-before-light-matrix.png` 采样：
  - 原生「投影」图标区最低亮度 **27**；
  - 自定义「锁屏」图标区最低亮度 **228**（附近卡片背景 **227**）→ 白色图标不可见；
  - 自定义瓦片内部 **230–234**，而原生瓦片内部 **246–252**、卡片背景 **241** → 自定义瓦片表面反而比卡片更暗。

## 3. 修复内容

### 3.1 新增纯逻辑头 `src/renderer-v2/Hook/deck_custom_tile_theme.h`

`namespace wcb::custom_tile`：

- `PaletteForTheme(bool light)` 返回 `fg / bg_normal / bg_hover / bg_press / border_top / border_bottom`（ARGB）。
  - **Light**：`fg = 0xE4,0,0,0`（与 v4 Light fg 同 alpha 的深色）；`bg_normal = 0x8C 白`（55%）、`bg_hover = 0xB3 白`（70%）、`bg_press = 0x59 白`（35%）；`border_top = 0x1A 黑`、`border_bottom = 0x12 黑`。
  - **Dark**：与原实现逐字节一致（`fg = 0xFF 白`，`bg 0x10/0x19/0x0B 白`，`border 0x26/0x1D 白`）。
- `CompositeOver / RelativeLuminance / ContrastRatio`（纯 C++，无 WinRT）用于测试与对比度计算。
- 代表性计算结果：Light 卡片 `#F1F1F1` → 瓦片约 `249`、前景约 `27`，对比度 tile **16.36**、card **15.25**、hover **16.65**、press **15.94**；旧白字在浅色卡片上仅 **1.13**；Dark 在 `#2B2B2B` 卡片上 **11.55**。

### 3.2 `src/renderer-v2/Hook/hook_tap.cpp`

- `BuildCustomTilesInPagerUI`：
  - 读取 `hostGrid.ActualTheme()`；仅 `Light` 走 Light 调色板，其余（`Dark`/异常回退）走原 Dark 调色板；
  - 用调色板生成 `bgNormal / bgHover / bgPress / borderGrad(gsTop/gsBot) / fgBrush`；
  - 图标 `CreateCustomIconVisual(act, surface, 16.0, fgBrush)`；
  - `label.Foreground(fgBrush)`；
  - 新增日志 `custom_tiles_built theme=light|dark count=N`。
- 主题切换刷新：
  - 成员 `m_builtCustomUiTheme`、`m_customTileThemeAnchor/Token/Hooked`；
  - `BuildCustomTilesInPagerUI` 订阅 `hostGrid.ActualThemeChanged`，回调 `ScheduleApply(16)`（走既有 dispatcher → `ApplyConfigOnUI`）；
  - `ApplyConfigOnUI` 的重建条件改为 `m_builtCustomUiGen != curGen || customUiDetached || m_builtCustomUiTheme != gv.ActualTheme()`，重建后更新 `m_builtCustomUiTheme`；
  - `RemoveCustomUIOnUI` / `RestoreAllOnUI` 中调用 `UnhookCustomTileThemeOnUI()` 并重置主题状态，避免悬空 token/重复订阅。
- Footer 按钮（任务管理器等）原就使用系统默认主题前景/图标路径，不在此 bug 内，未改动。

### 3.3 测试 `tests/native/v4_primitives_tests.cpp`

- 新增 `TestCustomTileThemePalette()`（19 checks）：
  - Dark 六个颜色逐字节保持原值；
  - Light `fg` 为 0xE4 黑、底色为白且 hover > normal > press、边框为深色细线；
  - Light 在 `#F1F1F1` 卡片上 normal/hover/press 前景对比度均 ≥ 7；
  - 回归断言旧 Dark 白前景在 Light 卡片上对比度 < 2；
  - Dark 在 `#2B2B2B` 卡片上白前景对比度 ≥ 10。
- primitives：512 → **531 checks**。

## 4. 构建与部署（未重启 Hub/provider）

- 上传至 guest `C:\WCB\wcb`：`hook_tap.cpp`、`deck_custom_tile_theme.h`（新增）、`tests/native/v4_primitives_tests.cpp`；与宿主 SHA-256 一致。
- 构建：`C:\WCB\build_s1s2.cmd` → `BUILD_EXIT=0`，`DLL_LEN=1260032`，`DLL_SHA256=B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E`（日志仅有既有 cppwinrt 头 `C4002` 警告）。
- 测试：`C:\WCB\test_s1s2.cmd` → `TESTS_FAIL=0`，`ALL_NATIVE_TESTS_OK`（见归档测试日志）。
- 部署：仅停止 `WinControlBar.exe` 与 `ShellHost.exe`，复制 DLL 到 `C:\Program Files\WinControlBar\WinControlBar.Hook.dll`，重新启动 App；**未停止或重启 `python`（Hub `5124` / provider `6656`）与 `hubstate`**，部署前后 PID 保持 5124/6656。新 `ShellHost.exe` PID 5644、`WinControlBar.exe` PID 3148；Hook 连接 `v4_poll_connected seq=8 providers=1 groups=5 items=19`。
- 部署前 guest `hook.log` 备份为 `C:\WCB\logs\hook-before-theme.log`，未清空 provider 日志。
- 部署前系统主题：`AppsUseLightTheme=1`、`SystemUsesLightTheme=1`（Light 基线）。

## 5. 实机验证

### 5.1 Light 基线（初次挂载）

Hook 日志（`artifacts/e2e/v4-theme-hook.log`）：

```text
[20:21:57.881] Applied unified slot order: native=5 custom=2 knownMeta=6
[20:21:57.907] custom_tiles_built theme=light count=2
[20:21:57.919] v4_rows_mounted groups=5 items=19 pending=0 insertRow=1 hostW=358.000000 theme=1
```

截图 `v4-theme-01-light-after-fix.png`、放大图 `v4-theme-05-tiles-after-zoom.png`：锁屏/截屏为深色图标、深色标签、浅白瓦片表面与细边，视觉与原生瓦片一致。

像素采样（同一 1476×874 截图，区域与修复前一致）：

| 区域 | 修复前（Light） | 修复后（Light） | 说明 |
| --- | --- | --- | --- |
| 自定义 lock 图标区 min 亮度 | **228** | **26** | 原生 投影 图标 min 27 |
| 自定义 screenshot 图标区 min 亮度 | **244（近乎不可见）** | **26** | 原生 投影 图标 min 27 |
| 自定义 lock 图标区 mean | 233.0 | 230.5 | 修复后为深色图标笔画 |
| 自定义 screenshot 图标区 mean | 246.7 | 235.0 | 修复后为深色图标笔画 |
| 自定义 lock 标签 min / mean | 52 / 214.9 | 52 / 214.9 | 原本已是主题默认深色，现显式同 fgBrush |
| 自定义 screenshot 标签 min / mean | 40 / 227.2 | 40 / 227.2 | 深色可读（对比度约 9:1+） |
| 自定义 lock 瓦片内部 RGB | 234–240（比卡片暗） | **248 / 245** | 卡片背景 241，原生瓦片 252 |
| 自定义 screenshot 瓦片内部 RGB | 246 | **250** | 原生瓦片 246–252 |

结论：custom lock/screenshot 从“白图标近乎不可见”变为与原生一致的深色可读；瓦片表面由暗于卡片变为与原生近白表面一致。标签颜色与修复前相同（原本未坏），观感略轻于原生来自字号/笔画抗锯齿，但为深色且可读。

### 5.2 运行时 Light → Dark → Light

切换方法（guest 内 PowerShell）：写 `HKCU\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize` 的 `AppsUseLightTheme` / `SystemUsesLightTheme`，并向 `HWND_BROADCAST` 发送 `WM_SETTINGCHANGE`（lParam `ImmersiveColorSet`）。未重启 App/ShellHost/Hub/provider。

Hook 日志连续记录（`artifacts/e2e/v4-theme-hook.log`）：

```text
[20:21:57.907] custom_tiles_built theme=light count=2
[20:21:57.919] v4_rows_mounted groups=5 items=19 pending=0 ... theme=1
[20:23:24.245] OuterScrollMetrics: tiles=7 rows=3/3 extH=288.0 vpH=288.0 contentH=288.0 innerSv=0 fits1=1
[20:23:24.251] custom_tiles_built theme=dark count=2
[20:23:24.333] v4_rows_mounted groups=5 items=19 pending=0 ... theme=2
[20:24:33.845] OuterScrollMetrics: tiles=7 rows=3/3 extH=288.0 vpH=288.0 contentH=288.0 innerSv=0 fits1=1
[20:24:33.851] custom_tiles_built theme=light count=2
[20:24:33.885] v4_rows_mounted groups=5 items=19 pending=0 ... theme=1
```

- **Dark**（`v4-theme-02-dark-after-switch.png`）：Control Center 全暗；自定义锁屏/截屏恢复白色图标与白字、深色半透明表面。像素采样：自定义 lock 图标 max **255** / mean **66.9**、screenshot max **255** / mean **70.6**，原生 投影 max 250 / mean **74.2**；自定义瓦片内部 RGB **56**，原生瓦片 **55**，卡片背景 **47**；自定义标签 mean 63.9 / 67.2，原生标签 68.6。
- **切回 Light**（`v4-theme-03-light-after-back.png`）：`custom_tiles_built theme=light count=2`，图标 min 回到 **26**，瓦片内部 248/250，与初次 Light 基线一致（图标区 min 26、自定义 lock 标签 min 52 等均与 5.1 相同）。
- 主题切换只重建叠层与 v4 rows，Hub/provider 未受影响（PID 不变）。

## 6. 未覆盖 / 说明

- App 自身的 Dark→Light 残留问题由另一 agent 修复，本报告只对 Hook（legacy custom tile 与 v4 deck）负责，未修改 App。
- 高对比度（HC）主题未在本次单独验证：`hostGrid.ActualTheme()` 返回 Light/Dark；HC 下前景/底色是否应由系统 HighContrast 刷接管属于既有设计限制，本次未扩展。
- 自定义图片图标（`iconLightPath/iconDarkPath`）沿用 `CreateCustomIconVisual` 既有主题切换逻辑；本次实机用的是内置 glyph（锁屏/截屏均为内置）。
- 未改动 footer 按钮与原生 tile 的布局/排序逻辑。

## 7. 结束时 guest 状态

- VM `WCB-Eval-v2-20261226` running；已恢复 **Light 基线**：`AppsUseLightTheme=1`、`SystemUsesLightTheme=1`；Control Center 保持打开并显示 Light 主题 v4 deck + 修复后的自定义瓦片。
- 进程：`WinControlBar.exe` PID 3148（Session 1，Overview 页）、`ShellHost.exe` PID 5644（加载最终主题版 Hook）、Hub `python` PID 5124、provider `python` PID 6656（部署期间未重启，未改 `hubstate`）。
- 已部署最终 Hook：`C:\Program Files\WinControlBar\WinControlBar.Hook.dll` = **1,260,032 bytes / SHA-256 `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E`**。
- Guest 源码/测试与宿主修改一致；构建/测试日志在 `C:\WCB\logs\`；Hook 日志在 `C:\Users\pc\AppData\Local\WinControlBar\hook.log`（并已归档）。
- VM 已释放，可交给 lead/其他 agent 继续。
