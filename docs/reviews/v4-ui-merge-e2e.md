# Review：v4 UI 精简 / 多草稿合并 / 回滚 / 停用 / WinExe 无窗口自启实机验证

- 日期：2026-12-29 02:48–03:06（guest 本地时间，Asia/Shanghai）
- 范围：只在独占 VM guest 内操作；**未改源码、未 git commit、未写外部项目信息、About 保持空白**。
- 候选：`.runtime/app-native2`（lead publish，HEAD `0ff3d89`）；本次生成 `.runtime/app-native2.zip`（67,739,675 bytes，SHA-256 `EF4FC9CE1368637BD87BA449D2EBA7B07C3DB75122477396D7311D581E2F6DA9`），上传 guest 后 SHA-256 一致，解压 453 个文件。
- 证据截图：`artifacts/e2e/v4-ui-*.png`、`artifacts/e2e/v4-merge-*.png`；状态/日志：`artifacts/build/v4-ui-*`、`artifacts/build/v4-merge-*`。所有 host 归档均不含 token；`hub.json`/`bridge.json` 仅输出非敏感字段和 token 长度。
- VM 起始状态：host 检查时 VM 处于 suspended，02:46:32 用 `vmrun -T ws start ... gui` 恢复，仍是重启前旧 boot（LastBoot 02:21:51、旧 Hub 3444/App 988/Provider 3348 均在）。随后按步骤真实替换、真实重启；下文全部为重启后的新状态。

## 1. 结论

| 步骤 | 结论 | 关键证据 |
|---|---|---|
| 1 部署 + 无窗口登录自启 | **PASS** | 真实重启后不手动启动，Hub **PID 5412、Parent 2124(explorer)**、命令行仅 `--background`，WinExe GUI 子系统，无 `WindowsTerminal.exe`/`OpenConsole.exe`/可见控制台；runtime=csharp、active=1（power_preview rev1 从磁盘恢复）、hook injected/bridge connected；手动隐藏测试 Provider 后在线；Win+A 显示 `Power preview` 行。 |
| 2 UI 精简 + About 空白 | **PASS** | 控件组仅“预览 4”在上、“已部署 1”在下；圆角标签卡、大标题、小徽标、muted `ID …`；UIA/截图均无 `v4.*` 模板代码、无模板类型文字、无页面说明长段；只读预览五模板正常；rev1 已部署卡只有“停用…”无“回滚…”；About 右区全空。 |
| 3 多草稿合并 + slider ack | **PASS（核心链路）**，附 UI 数据缺陷 O2 | 点击 `fan_preview` 的“批准并部署…”，对话框 Provider 预设 `s1s2.demo`、目标行动态显示 `更新部署 power_preview · 第 2 版 · 共 2 个控件组`；提交后 Hub rev2 active、groups 2、snapshot 2 groups、Hook rows_mounted groups=2/items=7；App 两张已部署卡，动作仅首卡一组。CC 拖 Fan 滑块：`commit 70` → Provider `patch` HTTP 200 `result=acked applied=true acked=true stateRev=1` → snapshot duty=70、Hook pending 清 0、App/CC 动态值 70%。但草稿自带的后置静态 `v4.text "40%"` 仍显示 40%。 |
| 4 回滚 | **回滚动作 PASS；版本列表验收点 FAIL（O3）** | 点击“回滚…”，对话框**只列** `第 1 版 · 2026-12-29 00:33`，无 Rev2 当前行；选中后“将创建第 3 版并恢复第 1 版布局。”，主按钮启用。提交后 Hub rev3 active、`rollbackOf=1`、仅 1 组，snapshot 1 group，Hook groups=1/items=3，App 一张卡、短提示“已回滚：Power preview · 第 3 版”。 |
| 5 停用 | **PASS（核心链路）**，附 UI 缺陷 O1/O5 | 确认框文案完整、默认高亮“取消”；确认后 GET 返回 `retired` revision3，active 列表空、status active=0 retired=1 retained=3、snapshot providers=[]、Provider 仍 online/registered、Hook seq6 groups=0、CC 中 v4 两组消失；App 已部署区空态且四草稿仍在、不崩。但回到页面顶部仍显示旧提示“已部署：power_preview · 第 2 版”。 |
| 6 CLI / WinExe 冒烟 | **PASS** | 直接 PowerShell 管道逐项捕获：`--version` exit0 `WinControlBar.Hub 1.0.0`；`--help` exit0 1315 字符；autostart status/install/remove/status/install/status 全 exit0，Run 值最终恢复；全程常驻 Hub 仍只有 PID 5412、可见窗口仍只有 App，无弹窗/新终端。 |

**总评：核心流程 6/6 跑通；发现 1 个确定的 UI 状态残留缺陷（O1）、1 个可复现的重复/过期数值显示问题（O2）、1 个相对任务书字面要求的版本列表偏差（O3），另有 3 个低优先级 UX 观察（O4–O6）。**

## 2. 候选与安装核对

PE 头：候选 `WinControlBar.Hub.exe`、`WinControlBar.exe` 均为 PE32+，OptionalHeader Subsystem=**2（Windows GUI）**；旧 Hub 是 console 方案。

| 文件（`C:\Program Files\WinControlBar\`） | 旧（替换前）SHA-256 | 新（替换后）SHA-256 |
|---|---|---|
| `WinControlBar.exe` | `0B595FAE…D55F` | `14EB2991CB03005ECB215E246BFFE4F4F7E622A779AB63B41036247D97742A1F` |
| `WinControlBar.dll`（任务中所称 App hash） | `4CFDAA73…86B9` | **`EEA4711DF6B2DA2A2E8E33FEDCC6C730C86D5153BA0D9D8050CDA8EF45DE3850`** |
| `WinControlBar.Hub.exe` | `15A76C22…B2CD` | **`5BF6701DE5A5D203E1646C79A874D1BE4D8D045D7E24B5B544F706D6874C644E`** |
| `WinControlBar.Hub.dll` | `DE7351FC…A2C5` | `16D64AB65F6C8C2AC6AE59F25A058C9FBF63D301A3B9B107F9238BFD00F3BC66` |
| `WinControlBar.Hub.Core.dll` | `E0F1DD52…E709` | `1948597CEC02AD6E2DAA04BC20507FD536332323D8D526C9C29D94B49E7E827C` |
| `WinControlBar.Hook.dll`（最终 B8A） | `B8A1916C…9687E` | **`B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E`**（未变） |

- 新 App `WinControlBar.dll` ProductVersion `11.26300.2612.2503-appv3+0ff3d893200e4db95280885c1255c53bdc5f4039`；新 `WinControlBar.Hub.dll` ProductVersion `1.0.0+0ff3d893200e4db95280885c1255c53bdc5f4039`。
- 旧进程：App 988 `CloseMainWindow()` 优雅退出；测试 Provider 3348、旧 Hub 3444、旧 Hooked ShellHost 3548、隐藏的 WindowsTerminal 3380/OpenConsole 1564 停止。explorer 自动拉起新的原生 ShellHost。
- guest 备份在 `C:\WCB\v4ui-backup`（deployments/hub/bridge/log；仅 guest 内）；删除旧 `hub.json`/`bridge.json`/`hub.lock` 残留，保留 `deployments.json`（955 bytes，原 rev1 active）和 config/draft root。
- 首次 `robocopy /MIR` 返回 exit 16 未写入；随后 `Expand-Archive -Force` 直接覆盖成功，以上哈希逐个核对为新候选。证据：[基线](../../artifacts/build/v4-ui-baseline.txt)、[停止旧进程](../../artifacts/build/v4-ui-stop-old.txt)、[部署与哈希](../../artifacts/build/v4-ui-deploy2.txt)。

## 3. 步骤 1：真实重启后的无窗口登录自启

1. 02:49:44.041 host 发起；guest `shutdown.exe /r /t 0 /f` exit 0。[启动记录](../../artifacts/build/v4-ui-reboot-launch.txt)
2. 新 boot：`LastBootUpTime=2026-12-29T02:49:51.500+08:00`；explorer PID **2124** CreateTime 02:49:58，ShellHost PID **3388** 02:49:58。[重启后快照](../../artifacts/build/v4-ui-after-reboot.txt)
3. **未手动启动 Hub**。`hub.log.1`（轮转后）：`18:50:01.247Z hub_starting ... background:true, runtimeVersion:"1.0.0"` → `18:50:01.339Z hook_supervisor hook.injected pid=3388` → `18:50:01.357Z hub_started port:49675 bridgePort:49676 ... hubInstanceId:2f658ac8...`。[启动日志摘录](../../artifacts/build/v4-ui-startup-log-extract4.txt)
4. 进程：`WinControlBar.Hub.exe` PID **5412**，Parent **2124 (explorer.exe)**，CreateTime 02:50:01，ExecutablePath `C:\Program Files\WinControlBar\WinControlBar.Hub.exe`，CommandLine `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`。当时 **无 WinControlBar.exe、无 python.exe、无 WindowsTerminal.exe、无 OpenConsole.exe**；可见窗口仅 Windows 原生输入体验/Program Manager。桌面截图 [v4-ui-00-autostart-desktop.png](../../artifacts/e2e/v4-ui-00-autostart-desktop.png)：只有桌面图标和任务栏，无 App、无终端、无 Hub 路径窗口。
5. `hub.json`：pid 5412，port 49675，bridge 49676，`runtime=wincontrolbar-hub-native`、`runtimeVersion=1.0.0`、`hubInstanceId=2f658ac8da070e27afccdaf22c08463e`、三 token 长度均 64（值未输出）。Hook 日志 02:50:01.343 `attached! PID=3388 epoch=1`、02:50:01.372 `v2_bridge_authenticated`、02:50:01.739 `v4_poll_connected ... groups=1 items=3 ... linkGen=1`。
6. 手动 Provider 前 `GET /control/v1/status`（manageToken）：`runtime=csharp`、`runtimeVersion=1.0.0`、`legacyProviderPublish=false`、`bridge.hookConnected=true`、`hook.injected=true,targetPid=3388,lastError=null`、`deployments.active=1,retired=0,revisionsRetained=1`（磁盘恢复的 `power_preview` rev1，Provider 离线/未注册）；`GET /control/v1/deployments` 1 条 active rev1 groups=`power_preview`。[状态](../../artifacts/build/v4-ui-autostart-status.txt)
7. 02:52:47 WMI `Win32_Process.Create` 启动 `"C:\WCB\python\python.exe" C:\WCB\e2e_provider.py`，PID **6932**（Parent WMI 3300）。Provider 脚本 SHA-256 `29B7B9A003150A6E10641BB525DC4B79CE80AD1DFBABF1E3BB0E3EA428B54321`。日志：register 201 ok/created/online=true leaseEpoch=1；负向仍 422 `provider_metadata_forbidden`、403 `provider_publish_forbidden`。[Provider 启动与状态](../../artifacts/build/v4-ui-provider-launch.txt)、[Provider 日志摘录](../../artifacts/build/v4-merge-provider-jsonl-extract.txt)
   - 操作说明：本次 WMI 启动瞬间出现标题 `C:\WCB\python\python.exe` 的控制台窗口，随即以 `ShowWindowAsync(SW_HIDE)` 隐藏（`MainWindowHandle` 262614→0）；这是**手动启动的测试 Provider**，不是 Hub 自启。隐藏后 `GET status`：`s1s2.demo online=true registered=true leaseEpoch=1`。[隐藏日志](../../artifacts/build/v4-ui-hide-provider-console.txt)
8. Win+A 后截图 [v4-ui-01-autostart-cc-deployed.png](../../artifacts/e2e/v4-ui-01-autostart-cc-deployed.png)：右侧 Control Center 仅原生磁贴、音量条与齿轮，下面出现部署组 **Power preview**（闪电图标、滑块、数值 7、蓝色 Power 按钮），**没有任何 Windows Terminal/OpenConsole/测试 Python 控制台窗口**。这是新 WinExe 相对旧 console Hub 自启的实机差异证据。

## 4. 步骤 2：新 App UI 精简、五模板只读预览、About 空白

- 02:53:33 WMI 启动新 `WinControlBar.exe`，PID **2924**，Session 1 interactive，Responding。Overview 截图 [v4-ui-02-app-overview.png](../../artifacts/e2e/v4-ui-02-app-overview.png)：接管开关蓝色开启、“后台服务 运行中”绿点、登录自启已勾、“后台服务已连接控制中心”。

### 4.1 控件组页（rev1 active 时）

证据：[顶部](../../artifacts/e2e/v4-ui-03-controls-top.png)、[滚动中段](../../artifacts/e2e/v4-ui-04-controls-scrolled1.png)、[底部已部署](../../artifacts/e2e/v4-ui-05-controls-deployed-rev1.png)、[UIA 精确树](../../artifacts/build/v4-ui-uia-nav-controls.txt)。

- 页面只有标题“控件组”，没有页面 desc/“仅预览”说明/“待审草稿按…”长段。
- 仅两个分区，顺序正确：
  - **预览 4**（上）：`Fan preview` / `ID fan_preview` / 待审 / 批准并部署…；`Night shift (updated)` / `ID night_shift`；`Power preview` / `ID power_preview`；`Wi-Fi quick toggle` / `ID wifi_preview`。均有外层圆角卡片（UIA Group 名如 `Fan preview 待审`，约 787px 宽）、较大标题、小徽标 `待审`、muted `ID …`、右侧短按钮。
  - **已部署 1**（下）：`Native Power Demo · 在线` 绿勾，`Power preview`、`ID power_preview`、预览滑块 7 与 Power 按钮，右侧**只有“停用…”**，rev1 无“回滚…”。
- 只读表面正常渲染全部模板：
  - `fan_preview`（v4.slider_row）：风扇图标、滑块 40%、右侧 trailing 放大镜按钮与两个 `40%` 文本（另见 O2）。
  - `night_shift`（v4.action_tile）：Start night shift 蓝色按钮 + “Updated via MCP; preview only”。
  - `power_preview`（v4.slider_with_state）：Power preview 滑块 7 + Power 状态按钮。
  - `wifi_preview`（v4.split_tile）：Wi-Fi 图标/文字 + 铅笔 trailing 按钮 + “Tap chevron for more”。
  - 第四张下方为已部署组的 `v4.slider_with_state` 只读实例（同一 Power preview）。
- **不显示技术/模板文字**：对 UIA 全量文本检查 `v4.slider_row`、`v4.slider_with_state`、`滑条行`、`滑条与状态`、`操作磁贴`、`分裂磁贴`、`信息行`、`仅预览`、`待审草稿按`、`只读查看 WinControlDeck`，命中均为 **[]**（见上方 UIA 文件）。页面只显示短标签/短控件文案。
- 观察（不阻断）：预览区较窄，部分控件自带长文案被截断成省略号，如 `Night shift (…`、`Start night s…`、`Updated via…`、`Wi-Fi quick…`、`Tap chevron f…`；草稿标题和 ID 完整。

### 4.2 About

- 点击左下“关于”（真实鼠标），右侧内容区整块空白，仅左侧导航与窗口标题栏；截图 [v4-ui-06-about-blank.png](../../artifacts/e2e/v4-ui-06-about-blank.png)。**PASS**。

## 5. 步骤 3：多草稿合并到同一 Provider

### 5.1 动态批准对话框

- 02:57 在控件组顶部点击 `Fan preview` 的“批准并部署…”（物理坐标 1163,251）。截图 [v4-merge-01-approve-dialog.png](../../artifacts/e2e/v4-merge-01-approve-dialog.png)，UIA [v4-ui-uia-merge-dialog.txt](../../artifacts/build/v4-ui-uia-merge-dialog.txt)：
  - 标题：`批准并部署草稿`
  - 摘要：`草稿：Fan preview（fan_preview）`
  - **动态目标行：`更新部署 power_preview · 第 2 版 · 共 2 个控件组`**
  - `已注册的 Provider` 下拉：`s1s2.demo`；`Provider ID`=`s1s2.demo`；`Provider 名称`=`Native Power Demo`；`排序（-1000 到 1000）`=`100`。
  - 按钮：主 `批准并部署`、次 `取消`（默认焦点/高亮为取消，安全）。
- O4：对话框仍显示多行边界说明：“批准后，该只读草稿会作为已批准控件部署到后台。Provider 只能更新运行状态，不能更改布局、模板或静态属性；不会执行草稿中的脚本或代码；App 退出后，已部署控件仍由后台运行。”若 UI 精简也要求删除所有长说明，则此处仍残留。

### 5.2 提交结果

- 点击主按钮“批准并部署”（616,633）后，`approvedAt=2026-12-28T18:57:57.194Z`。Hub 结果（[after-approve](../../artifacts/build/v4-merge-02-after-approve.txt)）：
  - `GET /control/v1/deployments/power_preview`：`revision=2`、`status=active`、`digest=4df7992d4e11e5506aacbdc94a9bf2ca62a07ff88559a366e060025cf4fd9580`、无 rollbackOf；provider `id=s1s2.demo,title=Native Power Demo,order=100`。
  - `blueprint.groups` 2 个：`power_preview`（Power preview，`v4.slider_with_state`，lead/level/power 3 items）+ `fan_preview`（Fan preview，`v4.slider_row`，lead/duty/trail/value 4 items）。
  - status：`runtime=csharp, active=1, retired=0, revisionsRetained=2`，provider online/registered。
  - `/v4/snapshot` seq=2：providers 1（s1s2.demo online），groups = `power_preview` + `fan_preview`。
  - Hook 日志：`02:57:57.312 v4_snapshot_seq seq=2 groups=2 items=7 pending=0`；`02:57:57.453 v4_host_ready ...`；`02:57:57.453 v4_rows_mounted groups=2 items=7 pending=0 insertRow=1`。
- App 截图 [v4-merge-02-after-approve.png](../../artifacts/e2e/v4-merge-02-after-approve.png)：预览仍 4 张草稿（Fan preview 仍“待审”，草稿未被消耗），预览标题下有短提示 `已部署：power_preview · 第 2 版`。
- 滚动到已部署区：[v4-merge-03-deployed-two-groups.png](../../artifacts/e2e/v4-merge-03-deployed-two-groups.png) + UIA [v4-ui-uia-after-approve.txt](../../artifacts/build/v4-ui-uia-after-approve.txt)：
  - “已部署 2”；首卡 Power preview，`Native Power Demo · 在线`，右侧 **回滚… / 停用…**；
  - 第二卡 Fan preview，`Native Power Demo · 在线`，**没有回滚/停用按钮**；整页只出现一组管理按钮，不重复。两个组的标题/ID/预览正确。

### 5.3 真实拖动 Fan 滑块 → value commit → Provider 自动 ack → 快照/UI 更新

- Win+A 打开 CC，截图 [v4-merge-04-cc-two-rows.png](../../artifacts/e2e/v4-merge-04-cc-two-rows.png)：右侧同时出现 `Power preview`（7/Power）与 `Fan preview`（滑块在 40%、显示 `40% 40%`、放大镜按钮）两行，右侧没有新终端。
- 交互前快照（[before-interaction](../../artifacts/build/v4-merge-04-snapshot-before-interaction.txt)）：`fan_preview.duty` 是 `v4.slider`，enabled true，min 0/max 100/step 5/value 40/unit `%`/showValue true，stateRev 0；另有静态 `fan_preview.value` 是 `v4.text`，props.text 固定 `"40%"`，stateRev 0。
- 物理拖拽 CC 滑块：from (1262,680) → (1295,680)，1000ms/20 steps，左键。结果（[after-drag 总览](../../artifacts/build/v4-merge-05-after-drag.txt)、[provider jsonl](../../artifacts/build/v4-merge-provider-jsonl-extract.txt)）：
  - Provider 自动轮询收到：seq1 `change` duty=45、seq5 `change` duty=65、seq7 `commit` duty **value=70**, opId `od3cx275e:1`, gestureId `gd3cx275e:1`。
  - Provider 自动 `POST /v4/providers/s1s2.demo/patch/fan_preview`：`httpStatus=200, result="acked", applied=true, acked=true, stateRev=1, snapshotSeq=4, errorCode=null`；随后读取到 `duty.stateRev=1, value=70, enabled=true, pending=null`。
  - Provider 状态：`eventsSeen=3, patches=1, lastError=null`；负向检查保持 422/403。
  - Hub `/v4/snapshot` seq=4：`fan_preview.duty` `stateRev=1, props.value=70`（仍 min0 max100 step5 unit% showValue true）；`fan_preview.value` 仍 `text="40%"`。
  - Hook 日志：`02:59:28.315 v4_event_queued type=commit ... item=duty opId=od3cx275e:1`、`v4_pending_begin item=fan_preview.duty`、`02:59:28.457 seq=3 groups=2 items=7 pending=1`、`02:59:28.836 seq=4 groups=2 items=7 pending=0`、`02:59:28.978 v4_pending_end item=fan_preview.duty`。
  - CC 截图 [v4-merge-05-cc-fan-after-drag.png](../../artifacts/e2e/v4-merge-05-cc-fan-after-drag.png)：Fan 滑块明显右移，动态值 **70%**；但尾部另一段静态文字仍是 **40%**（画面 `70% 40%`）。
  - 关闭 CC 后 App 截图 [v4-merge-05b-app-deployed-fan70.png](../../artifacts/e2e/v4-merge-05b-app-deployed-fan70.png)，UIA [before-rollback](../../artifacts/build/v4-ui-uia-before-rollback.txt)：App 已部署 Fan 卡同样滑块在 70%、显示 `70%` + `40%`。权威 slider 值和快照均正确更新，自动 ack 通路 PASS；O2 是并排的独立 text item 未随状态变化。

## 6. 步骤 4：回滚 UI 与结果

### 6.1 对话框观察（含验收偏差 O3）

- 已部署区真实点击“回滚…”（1120,416）。初始截图 [v4-merge-06-rollback-dialog.png](../../artifacts/e2e/v4-merge-06-rollback-dialog.png)，UIA [rollback-dialog](../../artifacts/build/v4-ui-uia-rollback-dialog.txt)：
  - 标题 `回滚`；副标题 `选择要恢复的版本。`
  - **唯一 RadioButton：`第 1 版 · 2026-12-29 00:33`（未选）**。
  - 主按钮 `回滚到此版本` 初始禁用（灰色）；`取消` 高亮为默认。
  - **没有 Rev2 行、没有“当前”标识、没有 rollbackOf 行**。实现 `ControlPreviewModel.HistoryCandidateRevisions(currentRevision)` 只生成 `current-1 … max(1,current-31)`，有意排除当前修订；因此任务书字面“列出保留版本 Rev1/Rev2 信息（当前/可选 rollbackOf）”这一 UI 点不满足：用户看不到当前第 2 版的本地时间/当前标签。若规格仅要求列出可回滚的旧版，则当前行为自洽；仅记录实际与源码语义，不改。
- 点击/选中第 1 版（700,407）后，截图 [v4-merge-07-rollback-selected.png](../../artifacts/e2e/v4-merge-07-rollback-selected.png)，UIA [rollback-selected](../../artifacts/build/v4-ui-uia-rollback-selected.txt)：单选变蓝、摘要更新 `将创建第 3 版并恢复第 1 版布局。`、主按钮“回滚到此版本”启用。

### 6.2 提交结果

- 点“回滚到此版本”（668,487）后，[after-rollback](../../artifacts/build/v4-merge-08-after-rollback.txt)：
  - `GET /control/v1/deployments`：count=1，`power_preview revision=3 status=active rollbackOf=1 groups=[power_preview]`。
  - `GET /control/v1/deployments/power_preview`：rev3 active、`rollbackOf=1`、`approvedAt=2026-12-28T16:33:21.880Z`、`digest=14fa31fdfd4cf72a1ab56e006ba97baef37e97ec11c18e54fe48cf9adb7fd2e6`、provider s1s2.demo/Native Power Demo/order100、groups 只有 `power_preview`（Power preview，v4.slider_with_state，3 items）。
  - 历史查询：rev1 groups=[power_preview]；rev2 groups=[power_preview,fan_preview]；rev3 rollbackOf=1 groups=[power_preview]。
  - status：runtime csharp、active=1 retired=0 revisionsRetained=3、hook injected target3388、bridge connected、provider s1s2.demo online。
  - `/v4/snapshot` seq=5：providers 1 online，groups 仅 `power_preview`（3 items）。
  - Hook：`03:01:18.388 seq=5 groups=1 items=3 pending=0`；`03:01:18.454 v4_rows_mounted groups=1 items=3 pending=0`。
- 磁盘 `deployments.json`：此时 slot power_preview 为 active、currentRevision=3、revisions=rev1/rev2/rev3；最终停用后为 retired（见 §7）。
- App 截图 [v4-merge-08-after-rollback.png](../../artifacts/e2e/v4-merge-08-after-rollback.png)：已部署区“已部署 1”，短提示 `已回滚：Power preview · 第 3 版`，恢复一张 `Power preview` 卡（Native Power Demo · 在线，slider 7 + Power），因为 rev3>1 仍有“回滚…/停用…”。UIA [after-rollback](../../artifacts/build/v4-ui-uia-after-rollback.txt) 显示四张预览草稿仍在（Fan/Night shift/Power/Wi-Fi 均待审）、只有一个在线已部署组。回滚功能 PASS。

## 7. 步骤 5：停用 UI 与结果

### 7.1 确认框

- 在唯一已部署卡（rev3）点击“停用…”（1181,606）。截图 [v4-merge-09-retire-dialog.png](../../artifacts/e2e/v4-merge-09-retire-dialog.png)：
  - 标题 `停用部署`
  - `将停用：Power preview（power_preview）`
  - `Provider：Native Power Demo（s1s2.demo）`
  - `停用后，该控件会从 Control Center 和本页移除；不会删除 Provider 本身或草稿。`
  - 按钮左“停用”（未聚焦灰白）、右“取消”（**蓝色高亮为默认**）；直接 Enter/Escape 不会误停用，默认取消安全。

### 7.2 确认后的实机状态

- 点击“停用”（630,491）后 5s，[after-retire](../../artifacts/build/v4-merge-10-after-retire.txt)：
  - `GET /control/v1/deployments`：**count=0**。
  - `GET /control/v1/deployments/power_preview`：`deploymentId=power_preview, revision=3, status=retired, rollbackOf=1`，blueprint 仍保留 power_preview 单组/provider s1s2.demo。
  - status：`runtime=csharp; active=0 retired=1 revisionsRetained=3; hook.injected=True targetPid=3388 lastError=null; bridge.hookConnected=True; providers s1s2.demo online=true registered=true leaseEpoch=1`。
  - `/v4/snapshot` seq=6：keys schemaVersion/seq/providers/truncated，`providers.Count=0`，truncated=false。
  - Hook 日志：`03:02:13.395 v4_snapshot_seq seq=6 groups=0 items=0 pending=0 truncated=0`；没有新的 v4 行挂载。
  - 测试 Provider PID 6932 仍在运行且 online/registered；state `eventsSeen=3 patches=1 lastError=null`。retired 后无法再通过正常部署管理入口发布该 id（UI 已无 active 卡）；本次未额外尝试向 retired 槽 PUT 的负向探针。
- App 截图：
  - [v4-merge-10-after-retire-app.png](../../artifacts/e2e/v4-merge-10-after-retire-app.png)：已部署区标题“已部署”（无计数），短提示 `已停用：Power preview`，空态卡 `还没有控件` / `连接 Agent 后，可以在这里查看控件。`；预览草稿仍在（此屏可见 Night shift/Power/Wi-Fi 三张，Fan 在屏外）。
  - [v4-merge-12-app-after-retire-top.png](../../artifacts/e2e/v4-merge-12-app-after-retire-top.png)（停用数秒后回到顶部，最终 03:05 仍同样）：`预览 4` 及 Fan/Night shift/Power/Wi-Fi 草稿仍在；UIA [after-retire](../../artifacts/build/v4-ui-uia-after-retire.txt) 显示四个 `Group … 待审`、四个 `批准并部署…`，Fan 草稿自身仍 40%；App PID2924 Responding，不崩。
- CC 截图 [v4-merge-11-cc-after-retire.png](../../artifacts/e2e/v4-merge-11-cc-after-retire.png)：Win+A 后仅 7 个原生磁贴、音量条、齿轮，**Power preview 与 Fan preview 两行均消失**；App 仍在后面可见。

### 7.3 本步暴露的 UI 缺陷（O1）

- **停用后页面顶部仍显示旧的批准成功提示**：截图 `v4-merge-12-app-after-retire-top.png` 的预览区下仍为 `已部署：power_preview · 第 2 版`，与同页底部 `已停用：Power preview`、Hub retired、CC 无行直接矛盾。该提示在 02:58 批准后写入，经 03:01 回滚、03:02 停用、等待 >3s 乃至 03:05 最终态一直未清；`SaDeployedStatusText` 的“已停用”只更新底部另一处提示。
- 源码定位（仅阅读）：`src/app-v3/Views/SliderAreaPage.xaml.cs` 中 `ShowDeployNotice`（1700–1703）仅设置 `SaDeployStatusText` 可见；清空只出现在 `ShowLoading`（94）等初始加载路径，rollback/retire 刷新路径不清。未改源码。

## 8. 步骤 6：CLI / WinExe 冒烟

在 guest `vm_powershell`（Desktop 5.1）以直接调用并管道 `& $exe @args 2>&1 | Out-String` 捕获输出与 `$LASTEXITCODE`；同时每步列出 Hub 进程、HKCU Run 与可见窗口。[完整输出](../../artifacts/build/v4-ui-cli-smoke.txt)

| 命令 | exit | 结果（stdout） | 说明 |
|---|---|---|---|
| `WinControlBar.Hub.exe --version` | 0 | `WinControlBar.Hub 1.0.0`（25 chars 含换行，27ms） | 管道同步等待并完整捕获；无弹窗 |
| `WinControlBar.Hub.exe --help` | 0 | 1315 chars，标题、Usage/Options（`--state-dir`、`--port`、`--lease-ttl`、`--legacy-provider-publish`、`--background`、`--version`、`--help` 等）、loopback/token 说明 | 无弹窗 |
| `autostart status` | 0 | installed=true / upToDate=true / changed=false / lastError=none | 初始 |
| `autostart install` | 0 | installed=true / upToDate=true / changed=false / lastError=none | 幂等，无重复/无破坏 |
| `autostart remove` | 0 | installed=false / upToDate=false / changed=true / lastError=none | 读回 HKCU Run 值消失 |
| `autostart status` | 0 | installed=false / upToDate=false / changed=false / lastError=none | 与 remove 后一致 |
| `autostart install`（恢复） | 0 | installed=true / upToDate=true / changed=true / lastError=none | 读回 Run 值恢复 |
| `autostart status`（最终） | 0 | installed=true / upToDate=true / changed=false / lastError=none | 最终自启保持安装 |

- 每次 AFTER：Hub 进程仍**只有** PID 5412（`--background`），`WinControlBar.Hub.exe` 临时 CLI 进程均已退出，无残留；可见窗口仅 `2924|WinUIDesktopWin32WindowClass|WinControlBar`，无 ConsoleWindow/WindowsTerminal/OpenConsole；Run 值最终为 `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`。App 保持响应。**PASS**。

## 9. 剩余问题与观察（按优先级）

1. **O1（确定 UI bug，中）停用/回滚后预览顶部保留过期的“已部署 … · 第 2 版”提示。** 复现：rev1→批准 fan_preview 合并 rev2→回滚 rev3→停用；顶部旧提示不消失且与底部/后端矛盾。证据 `v4-merge-12-app-after-retire-top.png`、`v4-ui-final-state.txt`。后端 active=0/retired=1 正确；只需前端状态清理，本次未改源码。
2. **O2（UI 数据不一致，中）`fan_preview` 同屏两个百分比，ack 后一个 70% 一个仍 40%。** 起因是草稿本身同时含 `duty` slider(showValue=true,unit=%) 与静态 `value` v4.text("40%")；Provider 仅更新被操作的 `duty`，渲染器对 slider 用权威值 70，而静态 text 按设计保持 40。初始就重复 `40% 40%`，更新后为 `70% 40%`，App 与 CC 均可见（`v4-merge-04`、`05`、`05b`）。若这是示例/种子草稿，应去掉冗余 text 或让 Provider 同步；若产品想自动联动所有派生文本则当前不支持，属可见数据误导。
3. **O3（验收偏差，中）回滚对话框只列旧版第1版，不列当前第2版。** 证据 `v4-merge-06-rollback-dialog.png`/`v4-ui-uia-rollback-dialog.txt`；源码有意只枚举 older revisions。回滚动作本身成功；若任务书要求“Rev1/Rev2 都展示，含当前/rollbackOf 信息”，该 UI 点 FAIL。本次未做第二次回滚，未实测 `回滚自第 N 版` 标签在列表中的实际呈现。
4. **O4（低，文案精简残留）批准并部署对话框仍有三行边界说明。** `v4-merge-01-approve-dialog.png`。若边界说明属于必须保留的合规文案则非缺陷；若要求所有长说明都删，则此处未清理。
5. **O5（低，空态文案不准确）停用后已部署区显示“还没有控件 / 连接 Agent 后，可以在这里查看控件。”** 此时 Provider 仍在线、只是无 active 部署；文案暗示断开连接，易误解。Hub/snapshot 事实正确，不影响操作。`v4-merge-10-after-retire-app.png`。
6. **O6（低，仅观察）窄预览截断控件长文案**（`Start night s…`、`Updated via…`、`Tap chevron f…` 等）；草稿标题/ID 与功能不受影响。是否算精简后预期需产品确认。
7. 非产品问题：host 开始时 VM 为 suspended，已恢复后再做真实重启；测试 Provider 的 WMI 进程曾短暂带可见控制台，立即 `ShowWindowAsync(SW_HIDE)` 隐藏。两者均不归因于 Hub/App，也不影响上述重启后证据。

## 10. 最终 guest 状态（2026-12-29 03:05:16，[v4-ui-final-state.txt](../../artifacts/build/v4-ui-final-state.txt)）

- 真实重启后未再重启：LastBoot `2026-12-29T02:49:51.500+08:00`。
- 进程（Session 1 interactive）：
  - `WinControlBar.Hub.exe` **PID 5412**，Parent **2124 explorer**，CreateTime 02:50:01，命令行 `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`；仍只有一个常驻 Hub，CLI 冒烟未产生残留。
  - `WinControlBar.exe` **PID 2924**，Responding，Hwnd 131582，title `WinControlBar`；当前停留在“控件组”页（顶部可见 O1 过期提示）。
  - `python.exe` **PID 6932**，`"C:\WCB\python\python.exe" C:\WCB\e2e_provider.py`，控制台已隐藏；Hub status online=true/registered=true/leaseEpoch=1；测试状态 eventsSeen=3/patches=1，最后 patch acked。
  - 无 `WindowsTerminal.exe`、无 `OpenConsole.exe`；可见顶层窗口仅 `2924|WinUIDesktopWin32WindowClass|WinControlBar`。explorer 2124、ShellHost 3388。
- 自启：HKCU Run `WinControlBar.Hub = "C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`；`autostart status` installed/upToDate true。
- Hub status：ok，name wincontrolbar-hub-native，`runtime=csharp`、runtimeVersion 1.0.0、api 1、hubInstanceId `2f658ac8da070e27afccdaf22c08463e`、pid 5412、`legacyProviderPublish=false`、bridge.hookConnected=true、hook.injected=true targetPid3388 lastError null、deployments active=0 retired=1 revisionsRetained=3。
- 部署：唯一槽 `power_preview` **status=retired，currentRevision=3，revisions=[rev1, rev2, rev3(rollbackOf=1)]**；active 列表空；snapshot seq=6 providers.Count=0。`deployments.json` 在 `%LOCALAPPDATA%\WinControlBarDeck\v2\deployments.json`（保留，未删）；四张草稿仍在 draft root，Fan 草稿自身回到/保持原值 40%。
- 保留物：guest `C:\WCB\v4ui-backup` 旧状态备份、`C:\WCB\app-native2.zip`、`C:\WCB\app-native2-stage`、`C:\WCB\logs\v4-native-provider*`；host `.runtime/app-native2.zip`；证据文件见 §11。未写 host `hub.json`/`bridge.json` 含 token 内容，未修改源码，未 commit。

## 11. 证据索引

- 重启自启：`artifacts/build/v4-ui-baseline.txt`、`v4-ui-stop-old.txt`、`v4-ui-deploy2.txt`、`v4-ui-reboot-launch.txt`、`v4-ui-reboot-poll.txt`、`v4-ui-after-reboot.txt`、`v4-ui-startup-log-extract4.txt`、`v4-ui-autostart-status.txt`、`v4-ui-provider-launch.txt`、`v4-ui-hide-provider-console.txt`、`v4-ui-app-launch.txt`、`v4-merge-provider-jsonl-extract.txt`；截图 `v4-ui-00-autostart-desktop.png`、`v4-ui-01-autostart-cc-deployed.png`、`v4-ui-02-app-overview.png`。
- rev1/About：`v4-ui-uia-nav-controls.txt`；截图 `v4-ui-03-controls-top.png`、`v4-ui-04-controls-scrolled1.png`、`v4-ui-05-controls-deployed-rev1.png`、`v4-ui-06-about-blank.png`、`v4-ui-08-controls-uia-top.png`。
- 合并/ack：`v4-ui-uia-merge-dialog.txt`、`v4-merge-02-after-approve.txt`、`v4-ui-uia-after-approve.txt`、`v4-merge-04-snapshot-before-interaction.txt`、`v4-merge-05-after-drag.txt`、`v4-ui-uia-before-rollback.txt`；截图 `v4-merge-01-approve-dialog.png`、`02-after-approve.png`、`03-deployed-two-groups.png`、`04-cc-two-rows.png`、`05-cc-fan-after-drag.png`、`05b-app-deployed-fan70.png`。
- 回滚：`v4-ui-uia-rollback-dialog.txt`、`v4-ui-uia-rollback-selected.txt`、`v4-merge-08-after-rollback.txt`、`v4-ui-uia-after-rollback.txt`；截图 `v4-merge-06-rollback-dialog.png`、`07-rollback-selected.png`、`08-after-rollback.png`。
- 停用/缺陷：`v4-merge-10-after-retire.txt`、`v4-merge-11-hook-after-retire.txt`、`v4-ui-uia-after-retire.txt`；截图 `v4-merge-09-retire-dialog.png`、`10-after-retire-app.png`、`11-cc-after-retire.png`、`12-app-after-retire-top.png`。
- CLI/最终态：`v4-ui-cli-smoke.txt`、`v4-ui-final-state.txt`；截图 `v4-ui-21-final-guest-desktop.png`。
- 源码定位（只读）：`src/app-v3/Views/SliderAreaPage.xaml.cs`、`src/app-v3/Views/ControlPreviewModel.cs`、`src/app-v3/Views/V4ReadOnlyRenderer.cs`、`src/hub-native/WinControlBar.Hub/Program.cs`、`src/hub-native/WinControlBar.Hub.Core/Host/NativeConsole.cs`。

---

## Follow-up：O1/O3 修复回归

- 日期：2026-12-29 03:11–03:23（guest 本地时间，Asia/Shanghai）。
- 候选：`.runtime/app-native3`（453 文件；lead 已发布）。只读 diff 确认相对 native2 **仅 `WinControlBar.dll` 与 `WinControlBar.pdb` 两个文件变化**，其余 451 个文件哈希一致。本追补节的新最终状态取代上文 §10；上文为 native2 基线证据，保留不动。
- 仍只操作 guest/本工作树证据文件，未改源码、未 commit。只读 diff 看到 lead 尚未提交的 `Loc.cs`/`SliderAreaPage.xaml.cs`/测试修改，归 lead，不是本次改动。
- 证据前缀：截图 `artifacts/e2e/v4-polish-01…21-*.png`；日志 `artifacts/build/v4-polish-*`；最终 `v4-polish-final-state.txt`。

### F1. 新候选覆盖与 App 重启（Hub 最初保持）

- 新哈希核对：
  - `WinControlBar.dll` **`E9FB8BA583979B161E184A0CCFBE4FAE671EABDCCB09EEDFD49BF6D2B4ECC82D`**（native2 为 `EEA4711D…3850`）。
  - `WinControlBar.pdb` `893CA3917736B4729D164E217BE1CADDF83741A7087536B0831279F486F22D80`。
  - `WinControlBar.exe` 仍 `14EB2991CB03005ECB215E246BFFE4F4F7E622A779AB63B41036247D97742A1F`；`WinControlBar.Hub.exe` 仍 `5BF6701DE5A5D203E1646C79A874D1BE4D8D045D7E24B5B544F706D6874C644E`；Hook 仍 `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E`；Hub.dll/Hub.Core.dll 未变。
- host 上传新 DLL/PDB 到 `C:\WCB\app-native3`，guest 比对一致。`CloseMainWindow()` 优雅关闭 native2 App PID2924；旧 native2 APP 二进制备份到 `C:\WCB\v4ui-backup\native2-WinControlBar.dll/.pdb`，覆盖 `C:\Program Files\WinControlBar\WinControlBar.dll/.pdb`，读回哈希等于新候选。[v4-polish-deploy.txt](../../artifacts/build/v4-polish-deploy.txt)
- 此时 Hub PID5412 与测试 Provider PID6932 保持运行。启动 native3 App **PID 4092**；UIA 初始页面已显示新空态 `还没有控件` / `批准并部署后会显示在这里。`，新进程无旧成功提示。[初始 native3 控件组（已停用状态）](../../artifacts/e2e/v4-polish-02-controls-initial-retired.png)、[UIA 初始](../../artifacts/build/v4-polish-uia-initial.txt)

### F2. 先验发现：retired 槽不能由 UI 重新批准（原步骤 2 前置不成立）

- 起始 Hub 状态：`active=0, retired=1, retained=3`，唯一槽 `power_preview revision=3 status=retired rollbackOf=1`，Provider `s1s2.demo` online/registered。[基线](../../artifacts/build/v4-polish-baseline.txt)
- 在 native3 App 顶部真实点击 `Power preview` 的“批准并部署…”。对话框正常打开，目标为 `首次部署 · 第 1 版`，Provider ID/名称默认 `s1s2.demo`、order 100；截图 [v4-polish-03-approve-power-dialog.png](../../artifacts/e2e/v4-polish-03-approve-power-dialog.png)。
- 点击主按钮“批准并部署”后，对话框显示红色错误：**`该部署已停用，不能重新部署；请使用新的草稿 ID。`**，未创建任何新修订。Hub 仍 `active=0 retired=1`，槽仍 rev3 retired。截图 [v4-polish-04-approve-power-result.png](../../artifacts/e2e/v4-polish-04-approve-power-result.png)、[UIA 结果](../../artifacts/build/v4-polish-uia-power-result.txt)、[状态复核](../../artifacts/build/v4-polish-approve-retired-blocked.txt)。
- 结论：**“当前 active=0 时直接用同一 `power_preview` 重新批准部署”不可行，这是 retired 终态设计，不是 native3 回归**；UI 错误提示清楚，未崩。为继续验证修复，本次只在 guest 重置部署存储 fixture（不改源码/二进制/草稿）：
  1. Esc 关闭对话框；`CloseMainWindow` 优雅关 App PID4092。
  2. 停止旧 Hub PID5412 与旧 Hooked ShellHost PID3388；explorer 自动拉起新原生 ShellHost **6156**。
  3. 将已 retired 的 `deployments.json`（3328 bytes，SHA-256 `94A487CCD7F80E800495C90F72BD80A71A06DB8DEACF495CBABD78993AF03FF7`）归档到 `C:\WCB\v4ui-backup\deployments.retired-before-polish-reset.json`；guest `v4ui-backup` 另存旧 `hub.json`。只移走 `deployments.json`/旧 `hub.json`/`bridge.json`/`hub.lock`，**draft root、config、Program Files 均未动**。
  4. WMI 以 `--background` 启动新 Hub **PID3652**（WinExe 无窗口；新 hubInstanceId `0461c0bc03e26ce55dcf8a5f166a20a0`，port 54001）。原测试 Provider PID6932 自动感知新 hub.json 并重新注册，Hook 重新注入 ShellHost6156。新 Hub 初始 `active=0 retired=0 retained=0`、bridge/hook connected、Provider online/registered。[v4-polish-reset-hub.txt](../../artifacts/build/v4-polish-reset-hub.txt)
- 因此下文 rev1→rev2→rev3 是本轮在**干净部署存储**上由真实 App UI 新建的修订；最终 PID3652 是 WMI 重启后的运行进程（HKCU Run 仍保持安装，未改）。

### F3. 真实 UI：重新批准 `power_preview` rev1，再合并 `fan_preview` 成 rev2

- 启动 native3 App **PID5524**（Session1 interactive，Responding），UIA 选中 `NavSliderArea`。初始干净状态 `active=0 retired=0 retained=0`，四张待审草稿；截图 [v4-polish-05-controls-clean-active0.png](../../artifacts/e2e/v4-polish-05-controls-clean-active0.png)。
- 真实点击 `Power preview` 的“批准并部署…”：
  - 新对话框截图 [v4-polish-06-power-approve-dialog-clean.png](../../artifacts/e2e/v4-polish-06-power-approve-dialog-clean.png)：`草稿：Power preview（power_preview）`、`首次部署 · 第 1 版`，Provider `s1s2.demo`、order100；边界说明已是 **2 行**（O4 修复，见 F6）。
  - 点击“批准并部署”后成功（无错误）。Hub：`active=1, retained=1`，`power_preview rev1 active`、`approvedAt=2026-12-28T19:15:37.341Z`、digest `27d05151e15f1cd0b1d7d11d5300eb45e6cde40268eaef409643b7099f714afb`、provider `s1s2.demo/s1s2.demo/100`（干净存储无旧绑定，标题取默认 Provider ID）、groups 仅 `power_preview`（v4.slider_with_state 3 items）；snapshot seq2 1 provider/1 group。截图 [批准后 rev1](../../artifacts/e2e/v4-polish-07-after-power-approved-rev1.png) 显示四草稿仍在、预览下短提示 `已部署：Power preview · 第 1 版`。[Hub 复核](../../artifacts/build/v4-polish-after-power-approve.txt)
- 真实点击 `Fan preview`（其按钮位于新提示下方）的“批准并部署…”：
  - 对话框截图 [v4-polish-08-fan-merge-dialog.png](../../artifacts/e2e/v4-polish-08-fan-merge-dialog.png)，UIA [v4-polish-uia-fan-dialog.txt](../../artifacts/build/v4-polish-uia-fan-dialog.txt)：`草稿：Fan preview（fan_preview）`、动态行 **`更新部署 power_preview · 第 2 版 · 共 2 个控件组`**、Provider `s1s2.demo` 已预选/ID/name均 `s1s2.demo`/order100、边界文案 2 行。
  - 确认后 Hub：`active=1 retired=0 retained=2`，`power_preview rev2 active`、`approvedAt=2026-12-28T19:16:44.081Z`、digest `12a3fac5c563cc32a94ee2a5f74a98e6e933fa82e72ad10a9c69213b1dae2439`、groups=`power_preview:Power preview:v4.slider_with_state:3 items` + `fan_preview:Fan preview:v4.slider_row:4 items`；snapshot seq3 = 1 provider online、2 groups（3+4 items）。[Hub 复核](../../artifacts/build/v4-polish-after-fan-merge.txt)
  - App [v4-polish-09-after-fan-merged-rev2.png](../../artifacts/e2e/v4-polish-09-after-fan-merged-rev2.png) 顶部：四待审草稿 + `已部署：power_preview · 第 2 版`。
  - App 已部署区 [v4-polish-10-deployed-two-groups-rev2.png](../../artifacts/e2e/v4-polish-10-deployed-two-groups-rev2.png)：`已部署 2`；首卡 `Power preview`（`s1s2.demo · 在线`）带 `回滚…/停用…`；第二卡 `Fan preview`（`s1s2.demo · 在线`）无管理按钮；UIA [v4-polish-uia-rev2-deployed.txt](../../artifacts/build/v4-polish-uia-rev2-deployed.txt) 确认只有一组动作按钮。
  - Win+A 实拍 [v4-polish-11-cc-two-rows.png](../../artifacts/e2e/v4-polish-11-cc-two-rows.png)：CC 同时显示 `Power preview`（7/Power）与 `Fan preview`（40%滑块）两行；Hook 日志 `03:17:11.139 v4_rows_mounted groups=2 items=7 pending=0 insertRow=1 hostW=358 theme=1`。[Hook tail](../../artifacts/build/v4-polish-11-hook-tail.txt)
- 本追补轮未再次拖滑块；ack 链路未改（仅 App DLL 变化，Hook/Hub/测试 Provider 相同），前文 native2 证据仍为其回归依据。本轮 rev2 创建/两卡/CC 两行 **PASS**。

### F4. O3：回滚对话框显示当前版 + 可选旧版

- 关闭 CC（第一次 Win+A 未关掉，复核截图确认 CC 仍在；再次 Win+A 后才关闭，随后真实点击“回滚…”；前一张无效点击截图已覆盖，不保留）。
- 新对话框截图 [v4-polish-12-rollback-dialog-rev2.png](../../artifacts/e2e/v4-polish-12-rollback-dialog-rev2.png)，UIA [v4-polish-uia-rollback-rev2.txt](../../artifacts/build/v4-polish-uia-rollback-rev2.txt)：
  - 标题 `回滚`；副标题 `选择要恢复的版本。`
  - **新增独立一行 `当前：第 2 版`**（603,370，270x16）。
  - RadioButton `第 1 版 · 2026-12-29 03:15`（未选，本地时间短格式）；主按钮“回滚到此版本”禁用灰、取消高亮蓝。
- 点击选择第1版后 [v4-polish-13-rollback-selected-rev2.png](../../artifacts/e2e/v4-polish-13-rollback-selected-rev2.png)，UIA [rollback-selected](../../artifacts/build/v4-polish-uia-rollback-selected.txt)：单选选中；摘要变 `将创建第 3 版并恢复第 1 版布局。`；`当前：第 2 版` 保留；主按钮启用。**O3 的正常路径 PASS**（“当前”与唯一可选旧版同时可见）。冲突导致的 current 刷新分支本次未制造竞争，仅源码可见 `LoadHistoryAsync` 用 `targetCurrent` 重设 currentText，未实机触发。

### F5. O1：回滚成功清旧提示；停用成功清旧提示并显示新空态文案（O5）

1. **回滚提交**：点击“回滚到此版本”（668,499）。Hub：`active=1 retired=0 retained=3`；`power_preview rev3 active, rollbackOf=1, approvedAt=2026-12-28T19:15:37.341Z, digest=9ae36d229061a1b7fa6897df9cf2489a96e9fa84a7e15182681aceb6396810ec`，groups 仅 `power_preview`；历史 rev1=[power_preview]、rev2=[power_preview,fan_preview]、rev3 rollbackOf1=[power_preview]。snapshot seq4 providers1 单组3项；Hook `03:19:51.875 seq=4 groups=1 items=3 pending=0` + `03:19:51.954 rows_mounted groups=1 items=3`。[v4-polish-after-rollback.txt](../../artifacts/build/v4-polish-after-rollback.txt)
   - [v4-polish-14-after-rollback.png](../../artifacts/e2e/v4-polish-14-after-rollback.png)（成功后当前滚动中部/底部）：已部署区 `已部署 1`，新提示 **`已回滚：Power preview · 第 3 版`**，一张 Power preview 卡，滑块7/Power恢复，仍有回滚/停用（rev3>1）。
   - 滚到最上 [v4-polish-15-rollback-top-no-stale.png](../../artifacts/e2e/v4-polish-15-rollback-top-no-stale.png)：`预览 4` 后直接 Fan preview 卡，**不再有“已部署：…”旧提示**。UIA [v4-polish-uia-after-rollback.txt](../../artifacts/build/v4-polish-uia-after-rollback.txt) 中 `SaDeployStatusText` 已不在可见树，`SaDeployedStatusText=已回滚：Power preview · 第 3 版`。**O1 回滚路径 PASS**。
2. **停用**：滚到底后点击“停用…”。确认框 [v4-polish-17-retire-dialog.png](../../artifacts/e2e/v4-polish-17-retire-dialog.png)：`将停用：Power preview（power_preview）`、`Provider：s1s2.demo（s1s2.demo）`、同“从 Control Center 和本页移除，不删除 Provider/草稿”语义，取消仍默认高亮。点击“停用”确认。
   - Hub：active 列表 count=0；GET `power_preview` → `rev3 status=retired rollbackOf=1 groups=[power_preview]`；status `active=0 retired=1 retained=3`、hook injected targetPid6156、bridge connected、Provider `s1s2.demo online=true registered=true leaseEpoch=1`；snapshot **seq5 providers=0**；Hook `03:21:27.145 v4_snapshot_seq seq=5 groups=0 items=0 pending=0 truncated=0`；磁盘 `slot=power_preview status=retired currentRevision=3 revisions=rev1,rev2,rev3(rollbackOf=1)`。[v4-polish-after-retire.txt](../../artifacts/build/v4-polish-after-retire.txt)
   - App 底部（保留滚动位置）[v4-polish-18-after-retire.png](../../artifacts/e2e/v4-polish-18-after-retire.png)：已部署标题无计数、`已停用：Power preview`；空态标题 **`还没有控件`**，说明 **`批准并部署后会显示在这里。`**（O5 新文案正确），草稿仍在且不崩。
   - 滚到最上并等待 4s [v4-polish-19-after-retire-top-final.png](../../artifacts/e2e/v4-polish-19-after-retire-top-final.png)：`控件组`/`预览 4` 后直接四张草稿，**没有旧的“已部署：power_preview · 第 2 版”**。UIA [v4-polish-uia-after-retire-top.txt](../../artifacts/build/v4-polish-uia-after-retire-top.txt) 确认树中无 `SaDeployStatusText`，仅底部离屏节点 `SaDeployedStatusText=已停用：Power preview`、`SaStateTitle=还没有控件`、`SaStateDetail=批准并部署后会显示在这里。`。**O1 停用路径 PASS，O5 PASS**。

### F6. O4：精简审批边界文案（两行，不泄露模板代码）

- 停用后保持页面顶部，真实点击 `Night shift (updated)` 的“批准并部署…”打开对话框，随后 Esc 取消，未改变 active=0。[v4-polish-20-compact-dialog-cancel.png](../../artifacts/e2e/v4-polish-20-compact-dialog-cancel.png)、UIA [v4-polish-uia-compact-dialog.txt](../../artifacts/build/v4-polish-uia-compact-dialog.txt)：
  - `草稿：Night shift (updated)（night_shift）`；`首次部署 · 第 1 版`；Provider 默认 `s1s2.demo`/order100。
  - 说明全文：`批准后只读草稿将部署到后台。Provider 只能更新运行状态，不能更改布局、模板或静态属性，也不会执行草稿中的脚本或代码；App 退出后，已部署控件仍由后台运行。` UIA 边界 Text 边界框高度 **32px=2行**；无 `v4.*`、无模板类型词、无脚本/代码内容。**O4 PASS**。同样文案在 F3 的 power/fan 对话框均出现。

### F7. 追补结论与最终状态

| 回归点 | 结果 | 证据 |
|---|---|---|
| native3 仅更新 App DLL/PDB | **PASS** | installed SHA `E9FB8BA5…C82D`，其余 App EXE/Hub/Hook 哈希不变 |
| retired 槽直接重批 `power_preview` | **不可行（原步骤前置与终态设计冲突，非回归失败）** | UI 明示 `该部署已停用，不能重新部署；请使用新的草稿 ID。`；随后归档旧 store、干净 store 重启 Hub 后继续 |
| 干净 store：真实 UI 批准 power rev1 → fan 合并 rev2 | **PASS** | Hub rev1→rev2，groups 1→2，snapshot seq2→3，CC 两行、App 两卡仅首卡带动作 |
| O3 当前版与旧版同时显示 | **PASS（正常路径）**；冲突刷新未触达 | `当前：第 2 版` + `第 1 版 · 2026-12-29 03:15`；选中后文案/按钮更新 |
| O1 回滚后清旧部署提示 | **PASS** | rev3 active rollbackOf1；顶部无旧提示；底部新提示 `已回滚：Power preview · 第 3 版` |
| O1 停用后清旧部署提示；O5 新空态文案 | **PASS** | retired rev3；顶部无旧提示；底部 `已停用…` + `还没有控件` + `批准并部署后会显示在这里。` |
| O4 审批边界精简 | **PASS** | 边界 Text 32px 高（2行），无模板代码；Esc 取消无副作用 |

- **O1/O3/O4/O5 均按 lead 修改关闭**；O2（Fan 草稿 `40% 40%` 静态重复值）不在本次修复范围，native3 截图中仍可见，继续作为早先 O2 观察保留；O6 窄预览截断文案同样不在范围，未变。无新增产品缺陷。
- **最终 guest 状态（2026-12-29 03:23:27，[v4-polish-final-state.txt](../../artifacts/build/v4-polish-final-state.txt)）**：
  - LastBoot 仍 `2026-12-29T02:49:51.500+08:00`（本轮未重启 OS）。
  - `WinControlBar.Hub.exe` **PID3652**（Parent WMI 3300，WMI 干净-store 重置后手动 `--background` 启动；WinExe 无窗口），hubInstanceId `0461c0bc03e26ce55dcf8a5f166a20a0`，port 54001。HKCU Run 仍为 `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`，未卸载/未改。ShellHost PID6156。
  - native3 App **PID5524** Responding，hwnd131252，位于“控件组”页顶部；截图 [v4-polish-21-final-controls-top.png](../../artifacts/e2e/v4-polish-21-final-controls-top.png) 可见四待审草稿区域、无旧部署提示、对话框已取消。/About 未改仍空白。
  - 测试 Provider PID6932 在线 `registered=true online=true leaseEpoch=1`，控制台仍隐藏。其测试状态文件 `lastError` 保留重置瞬间 `404 unknown_provider`（旧 Provider 自动重注册前写入，脚本未自动清该字段）；Hub 实时状态、重新批准/合并/回滚/停用全链路正常，非产品失败。
  - 最终状态：`runtime=csharp, active=0, retired=1, revisionsRetained=3`；active 列表空；`power_preview rev3 retired rollbackOf=1`；snapshot `seq=5 providers.Count=0`；Hook `groups=0 items=0`；磁盘 retained `rev1, rev2, rev3(rollbackOf=1)`。[最终状态日志](../../artifacts/build/v4-polish-final-state.txt)
  - 可见窗口仅 `5524|WinUIDesktopWin32WindowClass|WinControlBar`，无 WindowsTerminal/OpenConsole/ConsoleWindow/python。
  - guest 备份 `C:\WCB\v4ui-backup` 仍保留：旧 native2 DLL/PDB、重置前 retired store、旧 hub 等；host `.runtime/app-native3` 未修改，`.runtime/app-native2.zip` 仍为前轮归档。

### F8. 追补证据索引

- 安装/先验：`artifacts/build/v4-polish-baseline.txt`、`v4-polish-deploy.txt`、`v4-polish-launch-app.txt`、`v4-polish-uia-initial.txt`、`v4-polish-approve-retired-blocked.txt`、`v4-polish-uia-power-result.txt`；截图 `v4-polish-01-app-overview.png`、`02-controls-initial-retired.png`、`03-approve-power-dialog.png`、`04-approve-power-result.png`。
- 重置/重批准/合并：`v4-polish-reset-hub.txt`、`v4-polish-launch-app2.txt`、`v4-polish-uia-after-rev1.txt`、`v4-polish-after-power-approve.txt`、`v4-polish-after-fan-merge.txt`、`v4-polish-uia-fan-dialog.txt`、`v4-polish-uia-rev2-deployed.txt`、`v4-polish-11-hook-tail.txt`；截图 `05-controls-clean-active0.png`、`06-power-approve-dialog-clean.png`、`07-after-power-approved-rev1.png`、`08-fan-merge-dialog.png`、`09-after-fan-merged-rev2.png`、`10-deployed-two-groups-rev2.png`、`11-cc-two-rows.png`。
- 回滚：`v4-polish-uia-rollback-rev2.txt`、`v4-polish-uia-rollback-selected.txt`、`v4-polish-after-rollback.txt`、`v4-polish-uia-after-rollback.txt`、`v4-polish-uia-bottom-before-retire.txt`；截图 `12-rollback-dialog-rev2.png`、`13-rollback-selected-rev2.png`、`14-after-rollback.png`、`15-rollback-top-no-stale.png`、`16-after-rollback-bottom.png`。
- 停用/O4/最终：`v4-polish-after-retire.txt`、`v4-polish-uia-after-retire-mid.txt`、`v4-polish-uia-after-retire-top.txt`、`v4-polish-uia-compact-dialog.txt`、`v4-polish-final-state.txt`；截图 `17-retire-dialog.png`、`18-after-retire.png`、`19-after-retire-top-final.png`、`20-compact-dialog-cancel.png`、`21-final-controls-top.png`。
