# v4 P5 真实 GUI 实机回归（VM / native4 集成候选）

日期：2026-12-29 17:52–18:30（guest 本地时间，Asia/Shanghai）
范围：仅操作独占 VM guest（Windows 11，DESKTOP-IQO7D3H，1476×874 @96 DPI，Light 主题，App/Hub 均为 WinExe）。未改仓库源码，未 git commit，未写外部信息；报告中不含 token/凭据。
结论：**Phase A1/A2/A3/A4、Phase B 全部 PASS**（CC 注入控件的 UIA 树不可读，相关项用「真实屏幕像素测量 + 截图人工复核 + Hook/Provider 日志」验证，限制见 §8）。**未发现阻塞发布的真实缺陷**；有 1 条轻量日志观察（§8.3）。

## 1. 候选、安装与基线

- 候选：`.runtime/app-native4.zip`，67,755,365 B，SHA-256 `527C54EEC8C459478AA6D1F2FCD7FBDF9897F5BA97F10FC54360A4E3726EF07E`（host 与 guest `C:\WCB\app-native4.zip` 复算一致）。
- guest 解压到 `C:\WCB\app-native4-stage`：453 文件；关键文件哈希与 lead 提供值一致，随后 `/MIR` 安装到 `C:\Program Files\WinControlBar`，**安装后复算一致**：

| 文件 | 字节 | SHA-256 |
| --- | ---: | --- |
| `WinControlBar.exe` | 553,472 | `BF7771462AE58221FD94DB2F43FFC64471214EDDCBC38F876DA8B0B5F5E13C3B` |
| `WinControlBar.dll` | 1,069,056 | `4FE3EB73B9BA7964DF063D5EE76C5A41CCA23BB9D88C2D96A5F89417EA8F8484` |
| `WinControlBar.Hub.exe` | 162,304 | `9A0841CE848F974EBE6678F005BE6F65C189D499CAC4BA7189947D434634EEDB` |
| `WinControlBar.Hub.Core.dll` | 429,056 | `48B5D6EFC94D3F0147A7EAB15E254FBDF065DE95E34C8DFCCE27196F41124EC6` |
| `WinControlBar.Hook.dll` | 1,286,656 | `A28FC6845CF6E39C036B0CE040FB3C90A03008BF7B877CECDE01ECDDF8CC0651` |
| `renderer\catalog.json` | 1,386 | `10E5E97057042CA6706AFBF45F61E79136EE1F859A2738BAE24DD68A57CFC08A`（与仓库 `renderer/catalog/catalog.json` 相同；version `2026.12.29.1`） |

  catalog 完整哈希：`10E5E97057042CA6706AFBF45F61E79136EE1F859A2738BAE24DD68A57CFC08A`（version `2026.12.29.1`）。日志：`artifacts/build/v5-stage-verify.json`、`v5-install.json`、`v5-install-stop.json`。

- 基线（重启后未清理的 native3 运行态）：旧 App PID 5524、旧 Hub PID 3652（`--background`，catalog `2026.12.26.2`）、旧测试 provider PID 6932（`C:\WCB\e2e_provider.py`，`s1s2.demo`）、旧 `ShellHost.exe` PID 6788。截图 `artifacts/e2e/v5-00-baseline-old.png`。
- 安装：先 `CloseMainWindow` App，停止旧 App/Hub/测试 provider/旧 ShellHost；旧安装备份至 `C:\WCB\v5-backup\WinControlBar.native3`（453 文件）；旧状态 `deployments.json`/`hub.json`/`hub.log*` 归档到 `C:\WCB\v5-backup\`；清除旧 `deployments.json`，保留 `%LOCALAPPDATA%\WinControlBarDeck\v2\bridge.json` 与 `control-group-drafts-v4\drafts`（4 草稿）。
- 新 Hub（正常 `--background`）由 WMI `Win32_Process.Create` 在交互桌面启动：PID 2668；Hub 自动注入新 Hook 到 explorer 拉起的 `ShellHost.exe` PID 2560。Hook 日志确认 `v2_catalog_loaded … catalogVersion=2026.12.29.1 catalogHash=10e5e970…c08a`、`v2_bridge_authenticated`、`v4_poll_connected`、`v4_rows_mounted sections=3 groups=5 items=16 …`、`v4_activity_mount mode=overlay`。
- 测试 provider 使用延迟 ack 变体 `C:\WCB\e2e_provider_delayed.py`（原 `e2e_provider.py` 备份在 `C:\WCB\v5-backup\e2e_provider.orig.py`；SHA-256 `4BDDBEF4A2C28FD4CA2BCDE61E6314FE5B571F1C4C99D558B8A76EB081D06404`）。以 `pythonw.exe` 经 WMI 启动（无可见控制台）；`s1s2.demo` 注册 `http=201 created=true online=true leaseEpoch=1`。

### 1.1 通过 control API 建立的部署测试态

用 guest 内读取 `hub.json` 的 `manageToken`（未输出）调用 `/control/v1/deployments`；模型 JSON 均通过校验：

| deploymentId | 修订 | Provider（title / order / 状态） | groups |
| --- | --- | --- | --- |
| `power_preview` | rev1（201，仅 power）→ rev2（200，合并 fan） | `s1s2.demo` / Native Power Demo / 100 / **online** | `power_preview` (`v4.slider_with_state`: lead icon, level slider 0..10 value7, state_button Power checked=true) + `fan_preview` (`v4.slider_row`: lead icon, duty slider 0..100 step5 value40 unit%, trailing toggle, value text "40%") |
| `offline_tiles` | rev1（201） | `offline.demo` / Offline Demo / 200 / **offline（不启动）** | `night_shift` (`v4.action_tile`: badge icon, caption, button "Start night shift") + `wifi_preview` (`v4.split_tile`: split_state_button Wi-Fi checked=true+more, caption) |
| `status_info` | rev1（201） | `status.demo` / Status Demo / 300 / **offline（不启动）** | `system_info` (`v4.info_row`: lead icon, text "All systems ready", button "Details" subtle, grow spacer) |

部署后 `/v4/snapshot`：`seq=5, truncated=false`，3 providers / 5 groups / 16 items，A online、B/C offline。日志 `artifacts/build/v5-deploy.json`、`v5-hook-after-deploy.json`。

## 2. 结论总表

| 项 | 结果 | 摘要 |
| --- | --- | --- |
| A1 App 只读预览固定高 + 已部署 Provider 大组 | **PASS** | 4 草稿卡高度 165/171/165/171 = 123+模板帧(42/48/42/48)；已部署 3 大组，Provider A 两组同容器且名称/在线/动作仅头部一次；B/C 独立容器；1px 分割线仅在跨 Provider 处，实测 y=544、y=538；无尾线 |
| A2 Control Center Provider 大组/分割线/固定高度 | **PASS**（像素测量） | A rows 42/42，B tile rows 48/48，C info_row 60；同 Provider 组距 4 px，跨 Provider 分割线 1 px 上下各 8 px；控件垂直中心偏差≤1.5 px；UIA 不可读见 §8.1 |
| A3 全局指示器 + 并发 pending + 布局不变 | **PASS**（像素测量） | 唯一 24×24 徽标 x1429..1452,y110..133，1/2/3 点每 300ms 循环；Power toggle 与 Fan commit 同时 pending（Hook `pending=2`、Provider 两 worker 重叠 1.40s、均 ack）；控件几何/行位置全程不变；仅控件 pending 调色与滑条预览变化；ack 后数值更新、徽标消失 |
| A4 管理回归（回滚/停用真实点击） | **PASS** | 回滚 rev3→rev4(rollbackOf=2) 成功、App 显示“已回滚：Power preview · 第 4 版”、草稿仍 4、无旧 O1 提示；停用 offline provider 成功（`offline_tiles retired`）、“已停用：Night shift”、已部署计数 5→3、卡片移除、Hook remount `sections=2 groups=3` |
| B legacy v2 flex-fill 实机 | **PASS**（像素测量） | 新 catalog 2026.12.29.1 + legacy enable 下 provider 发布 3 行成功；三行 42 px 连续；fill-4 四控件单元 24/160/36/36，三个 gap 均 34.0 px，首左=row.x、末右=row.right；fill-1 单控件居中（leading=trailing=161）；fixed row 42、8/8 间距；Boost click 与 Auto duty change/commit 事件到 provider；retire 后 v4 rows 恢复 |
| Dark 主题 CC 视觉 | **NOT-RUN**（可选） | Light 验证；Dark 未切主题 |
| 100% 以外 DPI / 文本缩放 | **NOT-RUN** | 仅 96 DPI/100% |

## 3. Phase A1 — App 只读预览固定高度 + 已部署 Provider 大组

App 以 WMI 启动（`WinControlBar.exe`，PID 5496，窗口类 `WinUIDesktopWin32WindowClass`，`AutomationElement.FromHandle` 可读完整 UIA 树，`descendants=104`）。通过 UIA `SelectionItemPattern.Select(NavSliderArea)` 进入「控件组」页并最大化（窗口 rect `-8,-8,1492,842`）。

### 3.1 预览 4 草稿卡（固定高度、无垂直裁切）

UIA 顶层读数（`artifacts/build/v5-app-uia-preview-top.txt`、`v5-app-uia-preview-wifi.txt`；截图 `artifacts/e2e/v5-app-preview-drafts-top.png`、`v5-app-preview-drafts-wifi.png`）：

| 草稿卡（UIA Group） | 模板 | UIA Group rect（scroll 位置） | 高度 | 推导模板帧高 |
| --- | --- | --- | ---: | ---: |
| `Fan preview 待审` | `v4.slider_row` | 213,159 1239×165（top） | 165 | 165−123=**42** |
| `Night shift (updated) 待审` | `v4.action_tile` | 213,336 1239×171（top） | 171 | 171−123=**48** |
| `Power preview 待审` | `v4.slider_with_state` | 213,519 1239×165（top）；scroll31 时 213,132 1239×165 | 165 | 165−123=**42** |
| `Wi-Fi quick toggle 待审` | `v4.split_tile` | 213,309 1239×171（scroll31，完整可见） | 171 | 171−123=**48** |

- 四卡表头结构相同，固定 123 px（标题/ID/徽标/批准按钮等）+ 固定模板帧高，因此 slider 模板 165、tile 模板 171；`SaPreviewCountText="4"` 全程保持。
- 截图人工复核：四张卡的标题、ID、状态徽标、批准按钮、预览面均完整；预览滑块/按钮垂直居中、无上下裁切、无重叠。长草稿文案在固定宽度下按既有 `MaxLines=1` 策略横向省略（如 tile 按钮 `Start night s...`、caption `Updated via...`），非高度裁切。

### 3.2 已部署区按 Provider 大组（UIA）

滚动到已部署区（`artifacts/build/v5-app-uia-deployed-A.txt`、`v5-app-uia-scroll100.txt`；截图 `v5-app-deployed-providers-A.png`、`v5-app-deployed-providers-B-C.png`）：

- 「已部署」标题 `SaDeployedSectionTitle`，计数 `SaDeployedCountText="5"`（= active groups 数）。
- **Provider A `Native Power Demo`（online）**：UIA Group `213,125 1239×406`；头部文本 `"Native Power Demo · 在线"` 仅一次（`241,143 1070×16`）；头部右侧动作 `回滚…` `1323,138 55×26` 与 `停用…` `1384,138 55×26` 各仅一份。容器内嵌套两组：
  - `Power preview` Group `226,176 1213×165`（`ID power_preview` 可见）；
  - `Fan preview` Group `226,353 1213×165`；
  - 两组间距 `353−(176+165)=12 px`；容器顶部内边距 51 px（含头部）、底部 13 px。卡内不再重复 Provider 在线行（仅组标题/ID）。
- **Provider B `Offline Demo`（offline）**：UIA Group `213,108 1239×418`（scroll100 完整）；头部文本 `"Offline Demo · 离线"` 一次；仅一个 `停用…` 按钮 `1384,121 55×26`（rev1 无回滚，故无 `回滚…`）；嵌套 `Night shift` `226,159 1213×171`、`Wi-Fi quick toggle` `226,342 1213×171`，间距 12 px；离线态卡片/文本弱化（视觉 + UIA `IsEnabled` 仍 True，内容可读）。
- **Provider C `Status Demo`（offline）**：UIA Group `213,551 1239×247`；头部 `"Status Demo · 离线"` 一次 + 单个 `停用…` `1384,564 55×26`；嵌套 `All systems` `226,602 1213×183`（60+123）。
- 容器间：A 底 531 → B 顶 556（gap 25）；B 底 526 → C 顶 551（gap 25）。截图 `v5-app-deployed-providers-A.png` 在 A/B 间隙处 `y=544` 实测 1 px 主题线（RGB 234 于底色 249），`v5-app-deployed-providers-B-C.png` 在 B/C 间隙 `y=538` 实测 1 px 线；上下留白约 12 px（1 px 线 + 12/12，像素取整 ±1）。顶部 A 上方与底部 C 下方无线（单 Provider 不产生上下尾线）。截图人工确认仅 2 条分割线（3 大组）。
- `ID` 行与动作未错配：后续 A4 回滚/停用验证了 `回滚…` 绑定 power_preview、`停用…` 绑定 offline_tiles（见 §6）。

## 4. Phase A2 — Control Center Provider 大组 / 分割线 / 固定高度

**UIA 限制**：注入后的 CC 顶层 `ControlCenterWindow`（ShellHost PID 2560）经 `AutomationElement.FromHandle` 仅返回窗口本体（`Quick settings`，rect `1092,0,384,826`），`FindAll(Descendants)` 返回 **0**；关联 `DesktopWindowXamlSource`/`WorkerW` 子窗同样 0；经 WMI 交互 PowerShell 亦相同。故本节采用真实屏幕截图逐像素测量；96 DPI 下 1 DIP=1 px。证据：`artifacts/e2e/v5-cc-provider-groups-light.png`、`artifacts/build/v5-uia-handle.json`、`v5-uia-fg.json`、`v5-uia3.json`。

可见 CC 面板 x=1105..1462（宽 358 px，与 Hook 日志 `v4_host_ready width=358 contentLeft=17 contentWidth=324 sliderX=56 sliderW=244` 一致；内容列 x=1122..1445 宽 324）。背景色 227（黑色桌面透过 Mica），控件/文字按非背景墨迹外接框量测。

| 行（provider.group） | 模板 | 推导 frame 顶..底（高） | 中心 y | 关键墨迹/控件 y 范围与中心 | 相对行中心偏差 |
| --- | --- | --- | ---: | --- | --- |
| A.Power preview | `v4.slider_with_state` | 411..453 (**42**) | 432.0 | lead glyph y424..439 中心432；slider 簇 y421..442 中心432；内置值“7”y429..436 中心433；Power 按钮 y414..449 中心432（高36） | 0 / 0 / +1.0 / 0 |
| A.Fan preview | `v4.slider_row` | 457..499 (**42**) | 478.0 | lead glyph y470..485 中心478；slider 簇 y467..488 中心478；trailing 按钮 y462..493 中心478（32×32）；两处“40%”文字墨迹中心 479–479.5 | 0 / 0 / 0 / +1.0~+1.5（文字墨迹含基线） |
| B.Night shift | `v4.action_tile` | 516..564 (**48**) | 540.0 | action 按钮 y516..563=48 高，中心540；badge 图标 y534..545 中心540；标题/caption 墨迹中心 540.5–542.5（含下伸部） | 0 / 0 / +0.5~+2.5（g/p/y 下伸部） |
| B.Wi-Fi quick toggle | `v4.split_tile` | 568..616 (**48**) | 592.0 | split 按钮整体 x1197..1340 w144, y568..615 h48 中心592；标题/caption 墨迹中心 592.5–594.5 | 0 / +0.5~+2.5（下伸部） |
| C.All systems | `v4.info_row` | 633..693 (**60**) | 663.0 | lead glyph y655..670 中心663；Details subtle 按钮底框 y645..680 h36 中心663；文本/Details 墨迹中心 663.5–666（含 y 下伸部） | 0 / 0 / +0.5~+3（文本含下伸部） |

- **行高**：由控件固有高度与居中关系反推并相互闭合：Power 按钮 36 → 行 42（上下各 3 px）；Fan slider/trailing 32 → 行 42（上下各 5 px）；tile 按钮本身 48 → 行 48；info 按钮 36 居中于 60（上下各 12 px）。同 Provider 行间：`457−453=4 px`（A）；`568−564=4 px`（B）。跨 Provider：Fan 底 499 → 分割线 507 → Night 顶 516（8 px + 1 px + 8 px）；Wi-Fi 底 616 → 分割线 624 → info 顶 633（8+1+8）。info 行底 693 → 下一原生音量行内容约 720（原生区域不受影响）。
- **分割线**：仅 y=507 与 y=624 两条，各 1 px 高，x=1122..1445（324 px，内容列宽），色 RGB≈206/207（底色 227）；其上下的离线/在线行间距对称 8 px。A 两行间无线；B 两行间无线（差值 4）。另有 y=410 一条全宽 356 px 的浅线（RGB≈214），位于原生区与 v4 区之间，属既有原生/宿主边界，非插件 Provider 分割线；离线 B/C 行保持 dim 但仍保留分割线（截图可见）。
- **横向**：Power 按钮蓝色区域 x1367..1445（79 px 蓝色墨迹，圆角边缘外扩 1 px 内；右边界紧贴内容右缘 1446−1）、下方 Fan trailing 按钮 x1414..1445（32）、tile action x1184..1311（128）、split 按钮 x1197..1340（144）、info Details 底框 x1379..1445..；它们右对齐于内容列右缘 1445/1446，无越界/裁切。
- 结论：**PASS（Light）**。Dark 未运行。截图：[v5-cc-provider-groups-light.png](../../artifacts/e2e/v5-cc-provider-groups-light.png)。

## 5. Phase A3 — 全局指示器、控件内无等待动画、并发不强制单飞行

### 5.1 真实输入与时间线

- 先通过 `PUT /control/v1/deployments/power_preview` rev3（base=2）重置 A 的运行时权威状态：snapshot seq=10，`power.checked=true stateRev=1`、`duty.value=40 stateRev=1`（`artifacts/build/v5-reset-A-rev3.txt`）。
- CC 打开并保持前台；延迟 ack provider（`ACK_DELAY=3.0s`）在线。使用 vmtools 交互鼠标：`vm_mouse_click(1406,432)` 点击 Power（主 `state_button` toggle），光标移至中性 (700,300)；约 1.1s 后 `vm_mouse_drag(1264,478 → 1287,478, duration_ms=650, steps=14)` 拖动 Fan 主滑条并释放，光标再移回中性。全程以 `vm_screenshot` 约每 150ms 连拍 66 帧（`artifacts/build/v5-activity-r2-times.txt`、`v5-activity-metrics.txt`；关键阶段帧与合成图见 `artifacts/e2e/v5-activity-*`；原始 66 帧为临时测试产物，不纳入版本库）。
- 说明：第一次演练用 guest 内 PowerShell `SetCursorPos` 合成拖拽未命中滑条（无产品缺陷；已改用 vmtools `vm_mouse_drag` 后成功），正式数据均为上段 vmtools 交互。

### 5.2 并发证据（Provider / Hook 日志）

Provider（`artifacts/build/v5-activity-provider-log.txt`；时间 UTC）：

| 事件 | seq | 收到时间 | worker 开始 | 延迟后 POST patch 结果 | 完成/回读 |
| --- | ---: | --- | --- | --- | --- |
| Power `toggle`（opId `oa00x78628a:3`, value=false） | 7 | 10:14:32.016413 | 10:14:32.016720 | `10:14:35.063071` http200 `result=acked applied=true acked=true stateRev=2 snapshotSeq=13 delayActualMs=3046` | snapshot_after_patch `power.checked=false, stateRev=2` |
| Fan `commit`（opId `oa00x78628a:4`, value=60, gesture `ga00x78628a:2`，前有 change 45/50） | 12 | 10:14:33.678708 | 10:14:33.679072 | `10:14:36.727662` http200 `result=acked applied=true acked=true stateRev=2 snapshotSeq=14 delayActualMs=3048` | snapshot_after_patch `duty.value=60, stateRev=2` |

- 第二个事件在第一个 ack（35.063）之前 **1.385 s** 已被 provider 收到并启动独立 worker；两 worker 重叠 33.679→35.079 = **1.400 s**，并发处理、互不阻塞，均被接受并 ack。
- Hook 日志（`artifacts/build/v5-activity-hook-log.txt`）：
  - `18:14:31.736 v4_event_queued type=toggle … power opId=…:3` → `v4_pending_begin item=power_preview.power type=toggle`
  - `18:14:31.810 v4_activity_show active=1`
  - `18:14:32.099 v4_snapshot_seq seq=11 groups=5 items=16 pending=1`
  - `18:14:33.649 v4_event_queued type=commit … fan_preview item=duty opId=…:4` → `v4_pending_begin item=fan_preview.duty type=commit`
  - **`18:14:34.023 v4_snapshot_seq seq=12 groups=5 items=16 pending=2`**
  - `18:14:35.172 v4_snapshot_seq seq=13 … pending=1` → `18:14:35.251 v4_pending_end item=power_preview.power`
  - `18:14:37.071 v4_snapshot_seq seq=14 … pending=0` → `18:14:37.102 v4_pending_end item=fan_preview.duty` → **`v4_activity_hide`**
  - `v4_activity_mount mode=overlay` 在挂载时已记录（18:20/18:22/18:29 多次挂载日志）。本次过渡日志只出现 `active=1` 与 `hide`，未单独打印 `active=2`（见 §8.3）；`pending=2` 快照与截图证明双 pending 状态真实存在。

### 5.3 唯一全局徽标（像素）

Phase A 正式 run 中 App 在 CC 后方（面板顶 y≈102）。徽标实测：

- 唯一徽标矩形 **x=1429..1452, y=110..133（24×24 px）**，位于 L1Grid/行区域之外（y110–133，远高于首行 y411），在 CC 右上角；与 idle 差分的所有像素都局限在 24×24 内（386/387 px）。不出现在任何按钮/滑条内部。
- 点数随帧变化（每帧间隔约150ms，300ms 周期）：accent 点像素群 1 点=9 px（x1440..1442）、2 点=18 px（x1438..1440 & 1442..1444）、3 点=27 px（x1436..1438, 1440..1442, 1444..1446）；点色均值 RGB≈100,158,212，白底圆 (255,255,255)。帧序列示例：a01(3点)→a03(1点)→a05(2点)→b06(2点)→b09(3点)→…→b24(2点)→b25(0，隐藏)。徽标相册：[v5-cc-activity-badge-phases.png](../../artifacts/e2e/v5-cc-activity-badge-phases.png)。
- 时间对齐：首帧可见徽标在 host 223ms（点击开始后）；最后可见徽标帧 b24 host 5449ms；b25 host 5589ms 起徽标像素归零；对应 Hook `v4_activity_hide` 18:14:37.102。期间即使第一个 Power ack 完成（b12 起 Power 恢复 settled 色），徽标仍因 Fan pending 保持显示，直至两者全部结束才消失。

### 5.4 布局/控件不变（像素，对比 idle 截图 `v5-cc-idle-after-reset.png`）

| 状态（代表帧） | 与 idle 在 CC 区域的差分像素：徽标矩形 / Power 按钮区域 / Fan 滑条+文字区域 / **其它** | 说明 |
| --- | --- | --- |
| 单 pending：仅 Power（a04, 1点；a05/a07, 2点） | 386（或387） / 2726 / **0** / **0** | Fan 行及以下所有行像素与 idle 完全相同；徽标+Power 按钮 pending 调色之外零变化 |
| 双 pending：Power+Fan（b04 1点；b06 2点；b09 3点） | 386（或387） / 2726 / 1000 / **0** | Fan 行仅滑条预览（灰态+新 thumb+内置值 60%）；其余未知区域 0 |
| Power 已 ack、Fan 仅 pending（b17, 2点） | 387 / 2631 / 1000 / **0** | Power 呈 settled unchecked 色；Fan 仍灰态 pending；徽标仍在 |
| 全部 ack 后（b30） | 0 / 2631 / 659 / **0** | 徽标隐藏；Power unchecked、Fan 60% 权威态；与 idle 的差异均来自最终状态 |

- 不同徽标相位帧之间：`a04 vs a07` 差分仅 19 px，全部位于徽标 24×24 内，之外 **0 px**；`b04 vs b06` 19 px、`b06 vs b09` 29 px，均仅在徽标点形，之外 **0 px**。即 1/2/3 点动画时所有控件像素完全一致。
- 控件几何（跨所有阶段逐帧一致）：
  - Power 按钮 accent 蓝掩码 bbox 始终 `x1367..1445, y414..449`（79×36）；高亮墨迹（min>225）始终在 `x1378..1435, y426..439` 内（idle 105 px；pending 121 px；settled 105 px），glyph 与 “Power” 标签全程可见，无消失/新增等待列。
  - Fan 滑条簇（track+thumb）非背景 bbox 始终 `x1213..1335, y467..488`（idle/单 pending 538 px；双 pending 590 px；settled 537 px）；内置数值文字墨迹 bbox 始终 `x1353..1375, y475..482`（内容由 “40%”→“60%”，框不变）；模板 `value` 文本槽 bbox 始终 `x1382..1407, y475..483`（未被测试 provider patch，保持 “40%”）。无任何行/控件位移或尺寸变化（0 px）。
- 视觉：Power 在 pending 时由深 accent 蓝变浅（填充采样 idle RGB 5,94,170 → pending 78,141,193），Fan 滑条 pending 时变灰（蓝→灰 RGB≈131），thumb 已到新预览位置、内置值实时显示 60%；文字/图标不消失、无额外等待图标、行高和列宽不变。ack 后 Power 呈 unchecked accent（5,106,193），Fan 恢复蓝色并保持 60%，徽标透明/隐藏。
- 截图索引：单 pending [1点](../../artifacts/e2e/v5-cc-single-pending-1dot.png) / [2点](../../artifacts/e2e/v5-cc-single-pending-2dot.png) / [3点](../../artifacts/e2e/v5-cc-single-pending-3dot.png)；双 pending [1点](../../artifacts/e2e/v5-cc-dual-pending-1dot.png) / [2点](../../artifacts/e2e/v5-cc-dual-pending-2dot.png) / [3点](../../artifacts/e2e/v5-cc-dual-pending-3dot.png)；[仅 Fan pending](../../artifacts/e2e/v5-cc-fan-only-pending-2dot.png)；[全部 ack 后](../../artifacts/e2e/v5-cc-after-all-ack-idle.png)；四阶段合成图 [v5-activity-phases-montage.png](../../artifacts/e2e/v5-activity-phases-montage.png)。完整数值表：`artifacts/build/v5-activity-metrics.txt`。

## 6. Phase A4 — 既有管理回归（真实点击）

1. **回滚**：关闭 CC，App 滚动到已部署区；UIA 读取 `回滚…` 按钮 rect `1323,138 55×26`，`vm_mouse_click(1350,151)` → App UIA 出现 ContentDialog「回滚」，标题/正文“选择要恢复的版本。当前：第 3 版”，RadioButton“第 2 版 · 2026-12-29 17:57”“第 1 版 · …”，PrimaryButton“回滚到此版本”初始 disabled，`取消` 可点（截图 `v5-manage-rollback-dialog.png`，UIA `v5-app-uia-rollback-dialog.txt`）。
   - 真实点击第 2 版 radio `(650,401)` → 文案变为“将创建第 4 版并恢复第 2 版布局。”，PrimaryButton 变 enabled（截图 `v5-manage-rollback-rev2-selected.png`）。
   - 真实点击“回滚到此版本” `(668,522)` → 2.5s 后：
     - App：`SaDeployedStatusText="已回滚：Power preview · 第 4 版"`；已部署计数仍 5；`Native Power Demo 在线` rect `213,154 1239×406`，`回滚…`/`停用…` 各一次（`1323,167`、`1384,167`）；嵌套 `Power preview` `226,205`、`Fan preview` `226,382` 两张 165 高卡；无错误/旧 O1 文案；`SaPreviewCountText="4"`（草稿仍 4 张）。（`v5-app-uia-after-rollback.txt`，截图 [v5-manage-after-rollback.png](../../artifacts/e2e/v5-manage-after-rollback.png)）
     - API：`power_preview` revision=4 active `rollbackOf=2`，`approvedAt=2026-12-29T09:57:17.227Z`，digest `4f98fe8dd5ee21eb5baaebda575e912e5ba16078145a463e46218be3ba4f0bb1`，groups `power_preview,fan_preview`；snapshot seq=15，A 恢复 rev2 初始态（power stateRev1 checked=true；duty value=40）；Hook 日志 `18:19:37.322 v4_snapshot_seq seq=15 groups=5 items=16 pending=0`。（`v5-after-rollback-state.txt`）
2. **停用 offline provider**：真实点击 Offline Demo 头部的 `停用…` `(1411,611)` → ContentDialog「停用部署」文案“将停用：Night shift（offline_tiles）/ Provider：Offline Demo（offline.demo）…不会删除 Provider 本身或草稿”，PrimaryButton“停用”（截图 `v5-manage-retire-dialog.png`，UIA `v5-app-uia-retire-dialog.txt`）。真实点击 `(628,491)` → 2.5s 后：
   - App：`SaDeployedStatusText="已停用：Night shift"`，已部署计数 `5→3`；`Offline Demo` 及其两张卡从 App 树/画面移除；剩余 `Native Power Demo 在线`（2 组）与 `Status Demo 离线`（1 组，`All systems` 卡 183 高）；`SaPreviewCountText="4"` 草稿仍在；无错误旧提示。（`v5-app-uia-after-retire.txt`，截图 [v5-manage-after-retire-offline.png](../../artifacts/e2e/v5-manage-after-retire-offline.png)）
   - API：active=`power_preview@rev4, status_info@rev1`；`offline_tiles status=retired revision=1`；snapshot seq=16 providers=`s1s2.demo[online, power_preview+fan_preview]; status.demo[offline, system_info]`。
   - Hook：`18:20:24.786 v4_snapshot_seq seq=16 groups=3 items=11 pending=0` → `v4_rows_mounted sections=2 groups=3 items=11 …` → `v4_activity_mount mode=overlay`（大组/行计数随 3 providers/5 groups → 2/3 正确重挂）。（`v5-after-retire-state.txt`）

## 7. Phase B — Legacy v2 flex-fill 实机

### 7.1 重启与 catalog 检查

- 停 App(PID 5496)、延迟 provider(pythonw 3644)、正常 Hub(2668) 与 ShellHost(2560)，保留 `deployments.json`（7,817 B，含 A rev4 + C rev1 + retired B）。explorer 拉起新 `ShellHost.exe` PID 6584。
- 安装目录 `renderer\catalog.json` SHA-256 = `10E5E97057042CA6706AFBF45F61E79136EE1F859A2738BAE24DD68A57CFC08A`（1386 B），与仓库 `renderer/catalog/catalog.json` 一致（`v5-phaseB-stop.json`）。
- WMI 交互启动 `"…\WinControlBar.Hub.exe" --background --legacy-provider-publish`：PID 7116；`/control/v1/status`：`legacyProviderPublish=true`，`hook.injected=true,targetPid=6584,bridge.hookConnected=true`，`deployments={active:2,retired:1,revisionsRetained:6}`，providers `s1s2.demo:offline, status.demo:offline`，catalog v4Available/legacyAvailable 均 true。Hook 日志：attach + catalog gate ok `2026.12.29.1`，`v4_poll_connected … providers=2 groups=3 items=11`。Win+A 打开 CC：v4 rows 恢复（A/B 因 provider 离线灰显），截图 `artifacts/e2e/v5-legacy-00-v4-restored-cc.png`。（`v5-legacy-hub-start.json`）

### 7.2 Provider 与发布

- guest `C:\WCB\legacy_flexfill_provider.py`（SHA-256 `01FAB60761587EDC8923D7F4F942786BBFD8BB2A0DCEB8295711566FB85DCD43`；SDK `C:\WCB\wcb\src\sdk`；`pythonw.exe` 经 WMI 启动，PID 4700）。`Hub.discover()` 默认 hub.json；`hub.provider("local.flexfill.v2", title="Flex Fill v2", order=30)`。
- `Hub.catalog()` 读到 `catalogVersion=2026.12.29.1 catalogHash=10e5…c08a`；`provider.publish(rows=[…], tiles=[])` 成功：`leaseEpoch=1 layoutRevision=1 stateRev=0 acceptedRows=3`。三行模型（SDK 签名 `Text(slot,text)` 两参；未改 SDK）：
  - `Row("fill-4","flex-fill",(Icon("lead","\ue9ca"), Slider("duty","Fan duty",20,100,5,40,"%",160), Button("boost","\ue945","Boost"), Button("reset","\ue777","Reset")))`
  - `Row("fill-1","flex-fill",(Button("solo","\ue945","Center"),))`
  - `Row("fixed-1","inline-slider",(Icon("lead","\ue9ca"), Slider("main","Auto duty",20,100,5,55,"%","fill"), Text("detail","55%")))`
- Hook 日志（首次即成功，无冷首轮重试）：`18:23:16.331 v4_unmounted_legacy_priority` → `v2_l1_fallback_attached rows=3 insertRow=1` → **`v2_rows_built rows=3 hostW=358.000000 frameHeight=42.000000 nativeStyle=1 nativeSample=1 palette=engineering_placeholder`**。（`v5-legacy-provider-start.txt`、`v5-legacy-flexfill-logs.txt`）
- 截图：[v5-legacy-flexfill-light.png](../../artifacts/e2e/v5-legacy-flexfill-light.png)。CC 面板 x=1105..1462；原生全宽分隔线 y=566 之上/下为原生区，三行位于 y=567..693。视觉：fill-4 首控件（温度计）贴内容左缘、Reset 图标靠内容右缘，滑条+Boost 均匀分布；fill-1 仅一个居中 ⚡ 图标；fixed-1 满宽 fill 滑条与右对齐 “55%”，行高一致。

### 7.3 像素几何数值（详见 `artifacts/build/v5-legacy-metrics.txt`、`v5-legacy-elements-raw.txt`）

- **行高/行中心**：Hook `frameHeight=42.000000 rows=3`；实际各行 icon/按钮 glyph 墨迹中心 y=588.0 / 630.0 / 672.0，步距 42.0 → frame 顶分别为 **567 / 609 / 651**，高各 **42**，连续无间隙（行间无额外分割线；y=566 为原生线）。三行控件墨迹均在各自 frame 内，无溢出/裁切。
- **fill-4（space-between）**：Hook 常量 `kV2IconWidthDip=24.0`、`kV2ButtonWidthDip=36.0`，slider 固定 160 → 单元宽 24+160+36+36=256，`available=hostW=358`，三个 gap=(358−256)/3=**34.0 px**（leading=trailing=0）。

| 控件 | 计算单元 x 区间（中心） | 实测墨迹 bbox | 墨迹中心/特征 |
| --- | --- | --- | --- |
| icon.lead | 1105..1129 (1117.0) | x1112..1120, y580..595 | cx1116.0（−1.0）；cy588.0 |
| slider duty（固定160） | 1163..1323 (1243.0) | 簇 x1164..1322, y577..595；label “Fan du…” x1164..1206（MaxWidth=44.8 省略）；track/thumb x1214..1295；内置值“40%”x1302..1322 | cx1243.0；簇 cy586.5（−1.5）；label cy588.5；值 cy589.0 |
| Button boost ⚡ | 1357..1393 (1375.0) | x1369..1380, y580..595（glyph 12×16） | cx1374.5（−0.5）；cy588.0 |
| Button reset ↺ | 1427..1463 (1445.0) | x1437..1452, y580..595（glyph 16×16） | cx1444.5（−0.5）；cy588.0 |

  单元间空隙：1163−1129=**34**，1357−1323=**34**，1427−1393=**34**（三者完全相等）。首单元左 x=1105=row.x；末单元右 x=1463=row.right；首个墨迹 x1112、末个墨迹 x1452 均在各自单元内。行中心 588.0，控件墨迹中心偏差最大 1.5 px。
  - 注：任务描述中的“button 约32”与实现常量 36 不同；实测 ink 中心仅与 36 宽单元吻合（若按 32 宽，末按钮中心会偏 14.5 px），按 36 计算空格严格相等，判定为任务估算误差而非实现缺陷。
- **fill-1（单控件）**：button 36；leading=trailing=(358−36)/2=**161.0**；单元 x=1266..1302，中心 1284.0；实测 ⚡ 墨迹 x1278..1289（cx1283.5，Δ−0.5）、y622..637（cy630.0，Δ0.0）。左单元空白 161、右单元空白 161；墨迹左右边距 173/174 px（12 px 宽 glyph 半像素取整），单控件水平居中。左右空白相等。
- **fixed-1（inline-slider，固定 8 px 间距，fill slider）**：
  - 单元：icon 24 `[1105..1129)` | gap 8 | slider.main fill 254 `[1137..1391)` | gap 8 | text.detail 64 `[1399..1463)`；合计 24+8+254+8+64=358。实测：icon 墨迹 x1112..1120（cy672.0, Δ0）；slider 簇整体墨迹 x1137..1390（label “Auto duty” x1137..1189 完整显示；track/thumb x1196..1363；内置值“55%” x1371..1390）；detail “55%” x1441..1462，右缘 1462=单元右 1463−1；两处 gap 实测 1137−1129=8、1399−1391=8。
  - 垂直（行中心 672.0）：icon cy672.0(0)；label “Auto” cy672.5(+0.5)、“duty” cy674.0(+2.0，y 下伸部墨迹偏移)；内置值 cy673.0(+1.0)；detail cy672.5(+0.5)；原生 slider track/thumb 簇墨迹 y660..679、cy670.0(**−2.0**)。最大偏差 **2.0 px**，满足 ≤1–2 px；所有墨迹在行内。
- **可选事件验证**：真实点击 Boost `(1375,588)` → provider 事件 `seq=1 row=fill-4 item=boost type=click`；真实拖动 Auto duty thumb `(1270,669)→(1320,669)` → provider `change` 60/65/70/75/80 与 `commit value=80 seq=7 row=fixed-1 item=main`（`v5-legacy-flexfill-logs.txt`）。测试 provider 不 patch fixed-1，滑条随后回权威 55%（状态截图 `v5-legacy-flexfill-after-events.png`），符合预期。
- **自然 retire 与恢复**：写入 stop-file 后 provider 完成 `retiring reason=stop_file` → `retired ok=true` → `closed`，进程 PID 4700 退出；Hook 日志 `18:27:49.504 v4_host_ready …` → `v4_rows_mounted sections=2 groups=3 items=11 pending=0 …` → `v4_activity_mount mode=overlay`。截图 [v5-legacy-after-retire-v4-restored.png](../../artifacts/e2e/v5-legacy-after-retire-v4-restored.png) 确认 CC 恢复显示 v4 两段（A 灰显因 provider 尚未重启、C info row）。`v5-legacy-retire.txt`。
- 结论：**PASS**。

## 8. 观察、限制与未运行项

1. **注入 CC 的 UIA 不可读（环境/可访问性限制，非功能失败）**：`AutomationElement.FromHandle(ControlCenterWindow HWND)` 仅得窗口 `Quick settings`，Descendants=0；`DesktopWindowXamlSource`/`WorkerW` 子 HWND 同样 0；WMI 交互 powershell 直跑亦同。`FindWindow("ControlCenterWindow")` 在本机返回 0，而 `GetForegroundWindow()`/按 PID 枚举给出正确 HWND 及 rect。App 自身 UIA 正常（104 节点）。因此 A2/A3/B 的 CC 控件与行为用「真实 screen 截图（vm_screenshot）+ 像素坐标/颜色测量 + Hook/Provider/HTTP 日志」验证，未假称获得 CC 内部 UIA rect。
2. **主题/DPI**：仅 Light、96 DPI（100%）实测；Dark 主题与 125%/150% DPI 未运行（可选）。App 预览长文本按既有策略省略显示（不影响高度/居中）。
3. **日志观察（非阻塞）**：A3 并发期间 Hook 只打印了 `v4_activity_show active=1`（进入 pending）与最终 `v4_activity_hide`，未在中途单独特打印 `active=2`；但 `v4_snapshot_seq … pending=2`、Provider 两个 worker 重叠 1.40s、截图徽标持续显示且两控件均 pending，行为符合设计。如后续需要按 active 计数审计日志，可另外评估是否补充 transition 日志；不阻塞发布。
4. **Pending 调色**：pending 时 Power 按钮与 Fan 滑条以更浅/灰的 pending 样式显示（颜色改变），但 glyph/label/列宽/行高/外接框完全不变，无控件内等待动画或等待列；与设计“保留 disabled/opacity/pending 重入保护”一致。
5. 首次 guest PowerShell 合成拖拽未触发滑条（仅测试手法问题），正式数据用 vmtools `vm_mouse_drag` 成功；见 §5.1。
6. 测试 provider 只对 `fill-4.duty` commit 做 patch；Phase A 中 `fan_preview` 的独立文本槽“value”保持 40% 而滑条自身显示 60%，是测试部署夹具未联动该只读文本，不是产品错误。Phase B 的 `fixed-1` 同样不 patch。真实 legacy 标签 `Button(label)` 仅作为 UIA 名称，不绘制在行内（v2 设计）。
7. 未改源码、未提交 git；guest 最终只保留候选安装与测试数据，原 native3 备份/状态在 `C:\WCB\v5-backup`。

## 9. 最终 guest 稳定状态（见 `artifacts/build/v5-final-state.txt`）

- 进程（交互 session 1）：`ShellHost.exe` PID 3784；**`WinControlBar.Hub.exe` PID 6224**，WMI/explorer 启动命令 `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`（**无 legacy flag**，WinExe，mainWindowHandle=0）；`pythonw.exe` PID 3852 `C:\WCB\e2e_provider.py`（无控制台窗口，mainWindowHandle=0）；`WinControlBar.exe` PID 5028（App 正常窗口，标题 WinControlBar，Responding）。`pythonw`/Hub 无可见窗口；无 WindowsTerminal/OpenConsole/可见测试控制台。
- `/control/v1/status`：`runtime=csharp version=1.0.0 legacyProviderPublish=False`，`hook.injected=True targetPid=3784`，`bridge.hookConnected=True`；catalog `v4Available=true v4Version=2026.12.27.1`、`legacyAvailable=true`；providers `s1s2.demo:online=True registered=True`，`status.demo:online=False`；deployments `{active:2, retired:1, revisionsRetained:6}`。
- active deployments：`power_preview@rev4`（provider s1s2.demo，groups `power_preview+fan_preview`；rollbackOf=2）；`status_info@rev1`（status.demo offline，group `system_info`）；retired：`offline_tiles rev1`。4 张草稿保留；GPO 配置、`%LOCALAPPDATA%\WinControlBarDeck\v2` 与 drafts 保留。
- Hook：正常 Hub 注入后 `v4_rows_mounted sections=2 groups=3 items=11 pending=0`；Win+A 打开 CC 显示 A 在线激活行（Power preview/Fan preview 蓝色可用）、分割线、C 离线 dim info 行（All systems/Details）。最终截图 [v5-final-state-app-cc.png](../../artifacts/e2e/v5-final-state-app-cc.png)。

## 10. 证据索引

**E2E 截图（`artifacts/e2e/`）**
- A1 App：[预览顶部（Fan/Night/Power）](../../artifacts/e2e/v5-app-preview-drafts-top.png)、[预览 Wi-Fi 卡完整](../../artifacts/e2e/v5-app-preview-drafts-wifi.png)、[已部署 A 大组 + B 开头](../../artifacts/e2e/v5-app-deployed-providers-A.png)、[已部署 B/C 底部](../../artifacts/e2e/v5-app-deployed-providers-B-C.png)
- A2 CC：[Provider 大组/分割线 Light](../../artifacts/e2e/v5-cc-provider-groups-light.png)
- A3：[单 pending 1点](../../artifacts/e2e/v5-cc-single-pending-1dot.png) / [2点](../../artifacts/e2e/v5-cc-single-pending-2dot.png) / [3点](../../artifacts/e2e/v5-cc-single-pending-3dot.png)；[双 pending 1点](../../artifacts/e2e/v5-cc-dual-pending-1dot.png) / [2点](../../artifacts/e2e/v5-cc-dual-pending-2dot.png) / [3点](../../artifacts/e2e/v5-cc-dual-pending-3dot.png)；[仅 Fan pending](../../artifacts/e2e/v5-cc-fan-only-pending-2dot.png)；[全部 ack 后](../../artifacts/e2e/v5-cc-after-all-ack-idle.png)；[四阶段合成](../../artifacts/e2e/v5-activity-phases-montage.png)；[徽标点相位相册](../../artifacts/e2e/v5-cc-activity-badge-phases.png)；[idle 重置后](../../artifacts/e2e/v5-cc-idle-after-reset.png)
- A4：[回滚对话框](../../artifacts/e2e/v5-manage-rollback-dialog.png)、[选择第2版](../../artifacts/e2e/v5-manage-rollback-rev2-selected.png)、[回滚后 App](../../artifacts/e2e/v5-manage-after-rollback.png)、[停用对话框](../../artifacts/e2e/v5-manage-retire-dialog.png)、[停用 offline 后 App](../../artifacts/e2e/v5-manage-after-retire-offline.png)
- B：[legacy 三行 Light](../../artifacts/e2e/v5-legacy-flexfill-light.png)、[事件后](../../artifacts/e2e/v5-legacy-flexfill-after-events.png)、[retire 后 v4 恢复](../../artifacts/e2e/v5-legacy-after-retire-v4-restored.png)、[legacy Hub 下 v4 恢复基线](../../artifacts/e2e/v5-legacy-00-v4-restored-cc.png)
- 终态：[App + CC（正常 Hub）](../../artifacts/e2e/v5-final-state-app-cc.png)

**日志/状态（`artifacts/build/`）**
- 安装：`v5-guest-baseline.json`、`v5-stage-verify.json`、`v5-install-stop.json`、`v5-install.json`、`v5-hub-start.json`、`v5-provider-start.json`、`v5-deploy.json`、`v5-hook-after-deploy.json`
- A1/A4 App UIA 与状态：`v5-app-uia-preview-top.txt`、`v5-app-uia-preview-wifi.txt`、`v5-app-uia-deployed-A.txt`、`v5-app-uia-scroll100.txt`、`v5-app-uia-before-rollback.txt`、`v5-app-uia-rollback-dialog.txt`、`v5-app-uia-rollback-rev2-selected.txt`、`v5-app-uia-after-rollback.txt`、`v5-app-uia-retire-dialog.txt`、`v5-app-uia-after-retire.txt`、`v5-after-rollback-state.txt`、`v5-after-retire-state.txt`
- A2 UIA 限制佐证：`v5-uia-handle.json`、`v5-uia-fg.json`、`v5-uia3.json`、`v5-enumsh.json`、`v5-fg.json`
- A3：`v5-reset-A-rev3.txt`、`v5-activity-r2-times.txt`、`v5-activity-hook-log.txt`、`v5-activity-provider-log.txt`、`v5-activity-metrics.txt`、`v5-activity-logs-official.txt`；关键阶段帧/合成图在 `artifacts/e2e/v5-activity-*`，原始连拍帧为临时产物不入库
- B：`v5-phaseB-stop.json`、`v5-legacy-hub-start.json`、`v5-legacy-provider-start.txt`、`v5-legacy-flexfill-logs.txt`、`v5-legacy-elements-raw.txt`、`v5-legacy-metrics.txt`、`v5-legacy-retire.txt`
- 终态：`v5-final-hub-start.json`、`v5-final-app-start.json`、`v5-final-state.txt`
