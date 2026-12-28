# Review：v4 Native C# Hub + 薄 App + Hook 端到端实机验证（VM）

- 日期：2026-12-29（Asia/Shanghai）
- 范围：在独占 Windows 11 VM 上部署当前发布物，实机验证 C# native Hub 启动与 Hook 注入、薄 App 启动/关闭/重开生命周期、控件组模板预览、Provider 注册与永久禁发布、App 确认对话框真实审批部署、Control Center 事件 → Provider 白名单 patch → 权威快照/Hook UI/App 预览闭环、HKCU 自启 CLI 与总览开关；追加验证 App 总览“启动后台服务”按钮在 Hub 优雅停止后的首次真实拉起（§3.10）。
- 约束遵守：未修改任何源码；未 git commit；未写外部项目/归属/许可信息；About 保持空白；未把任何 token、manageToken、密码写入日志或本报告。
- 被测 HEAD：`ed8675a`；部署包由 lead 在 2026-12-29 00:22 发布的 `.runtime/app-native`（453 个文件）直接打包，未重新 publish。

## 1. 结论

**全部主路径 PASS（真实 UI 提交，未使用 API fallback）。**

| 步骤 | 结果 | 摘要 |
|---|---|---|
| 1. 部署原生包、备份、清理旧 discovery、关闭托盘驻留 | PASS | 453 文件 /MIR 覆盖，哈希逐一匹配；旧 Program Files（448 文件）、旧 discovery、旧 App 配置均已备份；旧 draft root 保留；`minimizeToTray=false`、`showTrayIcon=false`。 |
| 2. Native Hub 启动 + Hook 注入 | PASS | Hub `--background` 启动后 `runtime=csharp`、三角色 token 均为独立 64-hex；自动注入 ShellHost PID 3448，`hook.injected=true`、`bridge.hookConnected=true`，Hook 日志 `v4_poll_connected seq=0`。 |
| 3. 新 App 启动与 Overview 后台服务卡片 | PASS | App 显示“后台服务 运行中”“关闭本窗口不会停止后台服务”“后台服务已连接控制中心”；未监听 47893。 |
| 4. 控件组模板预览 / About 空白 | PASS | 4 张既有草稿全部按真实模板外观渲染（滑条行、操作磁贴、滑条与状态、分裂磁贴），右上“待审/验证：通过”；About 页完全空白。 |
| 5. Provider 仅注册 + 负向权限 | PASS | `POST register {}` → 201，`online=true`、`leaseEpoch=1`，响应不含 title/order；带 `title` → 422 `provider_metadata_forbidden`；`POST publish` → 403 `provider_publish_forbidden`（部署前后均验证）。 |
| 6. App 真实 UI 审批部署 | PASS | 点击 `power_preview` 的“批准并部署…”，真实 ContentDialog 中把 Provider 名称改为 `Native Power Demo`（ID `s1s2.demo`、排序 100），点击“批准并部署”；Hub 产生 deployment `power_preview` rev 1，snapshot seq=2，Hook 挂载 `groups=1 items=3`，App 上部出现“Native Power Demo · 在线 · Power preview”预览。 |
| 7. 事件闭环（toggle + slider commit） | PASS | 实机点击 Power 状态按钮 → toggle 被 Provider ack（`stateRev=1`、`snapshotSeq=4`）；实机拖动 slider → change 预览 + commit 被 ack（`value=1`、`stateRev=1`、`snapshotSeq=6`），Hook 出现 pending begin→end，App 与 CC 的数值同步为 1。App 退出后再次拖动同样 ack（`value=9`、`stateRev=3`、`snapshotSeq=10`）。 |
| 8. 薄 App 生命周期 | PASS | 点击 App 窗口 X 后 `WinControlBar.exe` 2.5s 内退出（计数 0），无托盘残留；Hub 同 PID 824 存活且 `uptimeSec≈592`；Hook/部署/Provider 在线；按 Win+A 可在无 App 时打开 CC 并继续交互；App MCP 47893 无监听。重开 App 后 App/ Hub 各 1 个，`hubInstanceId` 不变、`hub_starting` 仍 1 条、无新 `attached!`。 |
| 9. 每用户自启 CLI + 总览复选 | PASS | CLI `status/install/install/remove/remove/status/bogus` 输出与退出码均符合约定；只写 HKCU Run `WinControlBar.Hub`（REG_SZ：`"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`），无 secrets。总览取消/勾选复选框真实驱动 `autostart remove/install`，配置 `hubAutoStart` 同步。最终保留为已安装。 |
| 10. App 总览“启动后台服务”首次拉起（follow-up，§3.10） | PASS | App 退出后对旧 native Hub 发送 Ctrl+C，Hub 优雅停止、清理发现文件并终止其注入的 ShellHost；重新打开 App，Overview 显示“未启动”与可点击的“启动后台服务”。真实点击后 **<0.5s 内** 出现子进程为 App 的 `WinControlBar.Hub.exe --background`（PID 6808，新 instance `a291beda…`），无可见窗口，`runtime=csharp`，`hook.injected=true`、`bridge.hookConnected=true`，deployments 从磁盘恢复 active=1，Provider 自动重注册，Overview 变“运行中”；App 未启动 Python Hub。 |
| 可选：Controls 深色主题 | 未测 | 时间用于主路径实机验证；浅色中文已实测。 |
| 未测：登录/注销后真实自启拉起 | 未测 | Run 项已写入并经 CLI/总览复选验证，但未注销重登。 |

## 2. 被测二进制的确切哈希

| 文件 | SHA-256 | 字节 |
|---|---|---|
| `WinControlBar.exe` | `0B595FAE065D90A3CD4326A350B42F59C21B0DC9C00E5551E86FFA9E8DD4D55F` | 553472 |
| `WinControlBar.dll` | `4CFDAA73C2ED1220C78945E46DC828900DD7F2DCD2C854FA3F319522FE6986B9` | 1034240 |
| `WinControlBar.Hook.dll` | `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E` | 1260032 |
| `WinControlBar.Hub.exe` | `15A76C223572E3326AC48CE05C9A706583812BC5A020F521E9C66AE002E8B2CD` | 162304 |
| `WinControlBar.Hub.dll` | `DE7351FC4E70941A4B556C302F07F340975E03C8ABE1B049F978E6059D8FA2C5` | 14336 |
| `WinControlBar.Hub.Core.dll` | `E0F1DD52012C0C2BD84447BD3FBED28F3E9D1332B9BBE20604BEC87CBE39E709` | 423936 |

- 部署 zip：`.runtime/app-native.zip`，`sha256=E5050DDD467DEBB0436FAE93832F407A3C50DF96DF08BB6A99A017BBB662DBE0`，67,724,668 字节，453 个条目；无 `About*`、`hub.py`、`deckhub2`、`sdk/`。
- `.runtime/app-native` 中的 5 个 Hub 文件与 `.runtime/hub-native-publish` 对应文件哈希全部一致；该目录 App 为 00:22 publish 产物。
- 宿主机可执行 `WinControlBar.Hub.exe --version` → `WinControlBar.Hub 0.1.0-foundation`，exit 0。

## 3. 分步证据

### 3.1 部署与清理

- 旧 guest 状态（部署前）：`python.exe` PID 6640 为旧 `deckhub2` Hub、PID 5656 为旧 `v4_demo_s1s2.py` Provider、旧 `WinControlBar.exe` PID 5068 已运行；`ShellHost.exe` PID 2032 已加载 Hook；默认 `%LOCALAPPDATA%\WinControlBarDeck\v2` 仅有旧 Python Hub 的 `hub.json`/`bridge.json`（无 `manageToken`/`runtime`）。
- 部署脚本实际动作（`C:\WCB\logs\v4-native-deploy.log` → [v4-native-deploy.log](../../artifacts/build/v4-native-deploy.log)）：
  1. `taskkill /F` 停 `WinControlBar`、`WinControlBar.Hub`、`python`、`ShellHost`（旧 ShellHost 退出；系统/explorer 随后自动拉起新 ShellHost PID 3448，时间 00:28:02，旧 Hook 实例随旧 ShellHost 消失）。
  2. `robocopy` 备份旧 Program Files 到 `C:\WCB\WinControlBar.before-native`（448 文件；此前不存在同名备份）。
  3. 备份旧 discovery 为 `hub.json.before-native`、`bridge.json.before-native`，删除活动 `hub.json`/`bridge.json`/`hub.log*`；旧 draft root `control-group-drafts-v4` 未触碰。
  4. 备份 App 配置到 `C:\WCB\config.app.before-native.json`；写回 `minimizeToTray=false`、`showTrayIcon=false`，保留 `language=zh-CN` 等。
  5. `Expand-Archive` 到 `C:\WCB\native-stage`（8.34s，453 文件），校验 App/Hub 哈希后 `robocopy /MIR` 到 `C:\Program Files\WinControlBar`（robocopy exit 1 = 已复制文件）；校验安装后 453 文件、6 个关键哈希全部一致、`about_exists=False`、`renderer\catalog.json` 存在。
- 既有 4 张草稿的 `meta.json` 均为 `state=ready_for_review`、`validation.ok=true`：`fan_preview`(v4.slider_row)、`night_shift`(v4.action_tile)、`power_preview`(v4.slider_with_state)、`wifi_preview`(v4.split_tile)。审批部署后四者状态字节未变。

### 3.2 Native Hub 启动与 Hook 注入

- **环境注记**：经 `vm_powershell` 的 `Start-Process` 启动的进程会在该次工具调用结束时被作业对象回收（首次尝试 Hub PID 1628 未生成任何发现文件/日志）。改用 `Invoke-CimMethod Win32_Process Create` 后，Hub/App/Provider 均脱离 job、在用户会话 Session 1（`pc`）稳定存活。这不是产品缺陷，后续 VM 自动化应沿用 WMI 或等价 detached 方式。
- 启动命令：`"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background --catalog-file "C:\Program Files\WinControlBar\renderer\catalog.json"`（WorkingDirectory=`C:\Program Files\WinControlBar`）。
- Hub PID 824；`hub.json` 字段：`api=2, proto=2, port=49888, runtime=wincontrolbar-hub-native, runtimeVersion=0.1.0-foundation, catalogVersion=2026.12.26.2, catalogAvailable=true`；`token/readToken/manageToken` 长度均 64、均为小写 hex 且三者互不相同（仅校验，不落盘/不打印）。`bridge.json`：`host=127.0.0.1, port=49889, hubInstanceId` 与 `hub.json` 一致、`bridgeToken` 64-hex。
- `GET /control/v1/status`（manageToken）：`ok=true, runtime=csharp, runtimeApiVersion=1, pid=824, legacyProviderPublish=false`；启动 4 秒时 `hook.enabled=true, injected=true, targetPid=3448, lastError=null`，`bridge.enabled=true, hookConnected=true`，`deployments.active=0`，`providers=[]`。
- `hub.log`：`hub_starting`（background=true, noHook=false）→ `http_listening port=49888` → `hook_supervisor detail="hook.injected pid=3448"` → `hub_started`。
- `hook.log` 新行：`[00:29:00.283] WinControlBar.Hook v2 (renderer-v2/proto2) attached! PID=3448 epoch=1`，读取新 `bridge.json`/`hub.json`，`v4_poll_connected seq=0 providers=0 groups=0 items=0 pending=0 linkGen=1 truncated=0`。旧 Hook 日志（22:33，PID 2032）留在同一 `hook.log` 历史中，未被新 Hub 使用。
- Win+A 打开原生 Control Center（[v4-native-01-cc-empty.png](../../artifacts/e2e/v4-native-01-cc-empty.png)）：空状态，无任何旧插件分组，说明没有连到旧 Python Hub 数据。未要求 UAC/管理员，未弹控制台窗口。

### 3.3 新 App 启动与 Overview

- WMI 启动 `"C:\Program Files\WinControlBar\WinControlBar.exe"` → PID 3784，Session 1，`MainWindowTitle=WinControlBar`，响应正常。
- Overview 截图：[v4-native-02-overview.png](../../artifacts/e2e/v4-native-02-overview.png)。可见：
  - “后台服务”卡片：绿点“运行中”；说明“后台服务负责看护控制中心与已部署控件。关闭本窗口不会停止后台服务。”；“启动后台服务”按钮为禁用（已运行）；“刷新状态”可用；复选“登录 Windows 后自动启动后台服务”默认勾选（此时尚未写 Run，见 §3.8）；MCP 说明“连接 Agent 与草稿仅在 App 打开时可用；关闭 App 后 Agent 会断开，已部署控件与后台服务继续运行。”
  - “接管与看护状态”：绿点“后台服务已连接控制中心。”；“打开控制中心 / 重新接管 / 退出接管”可用。
- 监听端口：仅 Hub 的 `127.0.0.1:49888`（管理/只读/Provider HTTP）与 `127.0.0.1:49889`（bridge），属于 PID 824；**无 47893、App PID 3784 无任何监听**。
- 此时 App 不重复注入：`hook.log` 无第二次 `attached!`，Hook 仍只挂在 PID 3448；`hub.log` 仅 1 条 `hub_starting`。

### 3.4 控件组页与 About

- 首次进入控件组（[v4-native-03-controls-light.png](../../artifacts/e2e/v4-native-03-controls-light.png)、向下滚动后 [v4-native-04-controls-light-bottom.png](../../artifacts/e2e/v4-native-04-controls-light-bottom.png)）：
  - 顶部“还没有控件 / 连接 Agent 后，可以在这里查看控件。”（部署前正确）。
  - “待审草稿（仅预览）”：4 张草稿逐条显示“中文模板名 + v4 模板 id”“组件 ID · 名称”、只读模板外观预览（实际 358px 宽度的 Control Center 模板容器）、“待审/验证：通过”徽标，以及每张下方的“批准并部署…”按钮。草稿未被执行/安装。
  - 具体外观：`fan_preview` 显示 “Fan preview” + 图标 + 蓝色滑条 40% + 文本“40% 40%” + 放大镜 trailing 按钮；`night_shift` 显示磁贴图标、蓝色主按钮“Start night s…”与右侧说明；`power_preview` 显示 “Power preview” + 滑条数值 7 + 蓝色 Power 状态按钮；`wifi_preview` 显示分裂状态按钮（Wi‑Fi + 铅笔 trailing）。
  - 观察（非阻断）：`night_shift` 的 label “Night shift (updated)”、按钮 “Start night shift”、caption “Updated via MCP; preview only” 以及 `wifi_preview` 的 “Wi‑Fi quick toggle”/“Tap chevron for more” 在 358px 容器内被省略号截断（`Night shift (…`、`Start night s…`、`Wi‑Fi quick…`、`Tap chevron f…`）。这是沿用真实模板宽度和单行省略的结果，与最终蓝本文本长度有关；如希望草稿预览完整显示名称，需另行评估模板/草稿文案长度，不属于 native Hub 功能失败。
- About：点击侧栏“关于”，内容区全空白（[v4-native-18-about-blank.png](../../artifacts/e2e/v4-native-18-about-blank.png)），无仓库/作者/许可/链接/外部项目信息；安装目录亦无 `About` 目录/文件。
- 说明：WinUI 3 内容不在该进程顶层窗口的 UIA `Descendants` 树中（仅枚举到标题栏按钮），因此 UI 操作采用 vmtools 真实鼠标/键盘坐标与逐次截图核对，而非 UIA 控件调用。

### 3.5 Provider 注册与负向权限（测试用 Python Provider，仅 E2E）

- 说明：`C:\WCB\e2e_provider.py`（源件留档 [v4-native-provider.py](../../artifacts/build/v4-native-provider.py)）只是测试用“设备 Provider”，不进入 release/安装包；运行时从 guest `hub.json` 读取 `port/token`，不打印/不记录 token。通过 WMI 启动：PID 3892，Session 1。其控制台窗口曾遮挡 App，已用 `ShowWindowAsync(SW_HIDE)` 隐藏，进程未受影响。脚本自身日志/状态：[v4-native-provider.jsonl](../../artifacts/build/v4-native-provider.jsonl)、[v4-native-provider-state.json](../../artifacts/build/v4-native-provider-state.json)。
- 注册前负向：`POST /v4/providers/s1s2.demo/register` body `{"title":"Provider owned title","order":1}` → `422 {"error":{"code":"provider_metadata_forbidden",...}}`，`path="$.title"`；未注册成功。
- 永久禁发布（部署前）：`POST /v4/providers/s1s2.demo/publish` body `{"groups":[]}` → `403 {"error":{"code":"provider_publish_forbidden","message":"provider publishing is permanently forbidden"}}`。
- 真实注册：`POST /v4/providers/s1s2.demo/register` body `{}`（仅 Bearer `hub.json.token`）→ `201`，`ok=true, created=true, online=true, leaseEpoch=1`，响应 `hasTitle=false, hasOrder=false`。Hub `/control/v1/status.providers`：[{id:`s1s2.demo`, registered:true, online:true, leaseEpoch:1}]。
- Provider 持续每 0.6s `GET /v4/providers/s1s2.demo/events` 维持租约；部署前 events 为空；全程无 `lease_expired`/`offline`，最终 `leaseEpoch=1` 未变（App 退出、重启期间均在线）。
- 部署后负向（[v4-native-permission-checks.txt](../../artifacts/build/v4-native-permission-checks.txt)）：
  - `POST /v4/providers/s1s2.demo/publish` → `403 provider_publish_forbidden`（与部署前一致）。
  - `POST /v4/providers/s1s2.demo/patch/power_preview`：从 snapshot 取 `power` 权威 item，仅把静态 `props.label` 改为 `"HACKED LABEL"`、`stateRev+1` → `422 {"error":{"code":"state_field_forbidden","message":"Provider patch may not change static field 'label'","path":"$.props.label","field":"label"}}`。
  - 同 endpoint，item 外加顶层 `blueprint` 字段 → `422 {"error":{"code":"unknown_field","path":"$.blueprint"}}`。
  - 用 Provider 写 token `PUT /control/v1/deployments/evil` → `403 {"error":{"code":"token_role_forbidden",...}}`，未创建部署。
  - 这批拒绝后 snapshot 的 seq/权威值未变（当时 seq=6，`power.label=Power`、`power.stateRev=1`、`level.value=1`）。

### 3.6 App 真实 UI 审批并部署 `power_preview`

- Provider 在线后，在控件组页点击 `power_preview` 的“批准并部署…”（真实鼠标点击，UI 坐标 480,542；未调用管理 API fallback）。
- 确认 ContentDialog（[v4-native-05-approval-dialog.png](../../artifacts/e2e/v4-native-05-approval-dialog.png)、填写后 [v4-native-05b-approval-dialog-filled.png](../../artifacts/e2e/v4-native-05b-approval-dialog-filled.png)）：
  - 标题“批准并部署草稿”；草稿 `Power preview (power_preview)` · 模板 `滑条与状态 (v4.slider_with_state)`；“首次部署：revision 1”；边界说明“批准后，该只读草稿会作为已批准控件部署到后台。Provider 只能更新运行状态，不能更改布局、模板或静态属性；不会执行草稿中的脚本或代码；App 退出后，已部署控件仍由后台运行。”
  - “已注册的 Provider” ComboBox 自动列出并默认选中 `s1s2.demo`（证明 Provider 注册先于打开对话框且已注册列表生效）；Provider ID 预填 `s1s2.demo`；名称预填 `s1s2.demo`；排序 100。
  - 用真实点击 + `Ctrl+A` + 键盘输入把 Provider 名称改为 `Native Power Demo`，Provider ID 保持 `s1s2.demo`、排序保持 100；点击“批准并部署”。
- 提交后（[v4-native-06-after-ui-approve.png](../../artifacts/e2e/v4-native-06-after-ui-approve.png)）：页面提示“已批准并部署：power_preview（revision 1）。”并刷新；该截图处于滚动中段，随后滚回顶部（[v4-native-07-controls-published-light.png](../../artifacts/e2e/v4-native-07-controls-published-light.png)）：
  - 已发布区显示 Provider 标题 `Native Power Demo`、右侧绿色“✓ 在线”；分组 `滑条与状态 v4.slider_with_state`、`组件 ID: power_preview · 名称: Power preview`；同一模板外观预览 + 说明“仅预览：上方控件按 Control Center 实际外观只读模拟，不会更改或驱动你的设备。”
  - 下方仍是“待审草稿（仅预览）”与 4 张草稿（含已被部署的 `power_preview` 草稿本身，草稿状态未变，这符合“已发布+待审草稿统一模板预览”的设计）。
- Hub 侧核对（[v4-native-after-approve.txt](../../artifacts/build/v4-native-after-approve.txt)）：
  - `deployments.active=1, retired=0`；`GET /control/v1/deployments` 返回唯一记录：`deploymentId=power_preview, revision=1, status=active, approvedBy=local-operator, approvedAt=2026-12-28T16:33:21.880Z, digest=cbb8c2e6e1c3debb7ebffe23af4c30253c9b93cc4c545fced275062dde8f2c07, activatedAt=1798475601.9068627`；`blueprint.provider={id:s1s2.demo,title:"Native Power Demo",order:100}`；`blueprint.groups=[{id:power_preview,title:"Power preview",template:"v4.slider_with_state",items:[lead(v4.icon), level(v4.slider,min0,max10,step1,value7,showValue true), power(v4.state_button,variant accent,label Power,checked true)]}]`，全部 `stateRev=0`。
  - `GET /v4/snapshot`（readToken）：`seq=2, truncated=false`，provider `s1s2.demo` title `Native Power Demo` order 100 online true，group `power_preview` items 3（无 pending）。
  - 草稿目录四张 `meta.json` 仍为 `ready_for_review / validation.ok=true`（字节未变）。
- Hook 侧：`hook.log` 新增 `v4_snapshot_seq seq=2 groups=1 items=3 pending=0 truncated=0` → `v4_host_ready …` → `v4_rows_mounted groups=1 items=3 pending=0 insertRow=1 hostW=358.000000 theme=1`。
- 实机 Control Center（[v4-native-08-cc-deployed-light.png](../../artifacts/e2e/v4-native-08-cc-deployed-light.png)）：Win+A 打开后，右下 Control Center 底部真实出现 `Power preview ⚡ [滑条] 7 [Power]` 分组（位于音量条之上），与 App 预览和蓝图一致。

### 3.7 事件闭环：toggle 与 slider commit

App 运行期间（CC 打开）：

1. **toggle（点击 Power 状态按钮，真实鼠标 1412,677）**
   - Provider 收到：`seq=1, type=toggle, groupId=power_preview, itemId=power, opId=od78x167bab2:1, value=false`（由 checked=true 取反）。
   - Provider 从 `GET /v4/snapshot?provider=s1s2.demo` 取权威 item 副本，仅改 `props.checked=false`、`stateRev=1`、`ackOpId=该 opId`，`POST /v4/providers/s1s2.demo/patch/power_preview` → `200, result="acked", applied=true, acked=true, stateRev=1, snapshotSeq=4`。
   - 之后 snapshot：`power stateRev=1, pending=null, checked=false`；`level` 仍 `stateRev=0,value=7`。
   - Hook 日志：`v4_event_queued type=toggle … opId=od78x167bab2:1` → `v4_pending_begin item=power_preview.power` → `v4_snapshot_seq seq=4 groups=1 items=3 pending=0` → `v4_pending_end item=power_preview.power`。
   - 视觉说明：该草稿的 `v4.state_button` 静态属性为 `variant="accent"`；按 `ControlPreviewStyle.ResolveButtonTone`（variant=accent 优先）与 Hook `ResolveButtonPalette`（accent_button 的 normal/checked 同一调色板），**checked 改变不会改变该按钮的蓝色外观**，因此截图前后颜色相同是设计与蓝本属性使然，不是未刷新。证据以权威快照、pending 日志和后续 slider 数值更新为准。
   - 日志：[v4-native-after-toggle.txt](../../artifacts/build/v4-native-after-toggle.txt)、截图 [v4-native-09-cc-after-toggle.png](../../artifacts/e2e/v4-native-09-cc-after-toggle.png)。

2. **slider commit（在 CC 中从 x=1285 拖到 x=1245，y=677，900ms/18 步）**
   - Provider 收到：`seq=5 change gestureId=gd78x167bab2:1 value=3`（ephemeral，仅记录不 patch）；随后 `seq=8 commit gestureId=gd78x167bab2:1 opId=od78x167bab2:2 value=1`。
   - Provider patch → `200, result="acked", applied=true, acked=true, stateRev=1, snapshotSeq=6`；snapshot：`level stateRev=1, value=1, pending=null`，`power stateRev=1, checked=false`。
   - Hook：`v4_event_queued type=commit … opId=od78x167bab2:2` → `v4_pending_begin item=power_preview.level` → `v4_snapshot_seq seq=5 groups=1 items=3 pending=1` → `v4_snapshot_seq seq=6 … pending=0` → `v4_pending_end item=power_preview.level`。
   - 实机 UI（[v4-native-10-cc-after-slider-drag.png](../../artifacts/e2e/v4-native-10-cc-after-slider-drag.png)）：App 已发布预览的滑条滑块移到最左附近、数值由 7 变 **1**；Control Center 底部同组滑条数值同步为 **1**。证明 App 预览与 Hook 都依据权威 snapshot 更新，而非仅本地乐观值。
   - 日志：[v4-native-after-slider.txt](../../artifacts/build/v4-native-after-slider.txt)。

3. **测试期间额外观察**：在随后一次自动化 PowerShell 检查期间（00:37:28–29），Hook 又发出一次未计划的 `change value=5` + `commit value=6`（`gestureId=gd78x167bab2:2`, `opId=od78x167bab2:3`）；Provider 正常 patch 并 ack（`stateRev=2, snapshotSeq=8`）。疑似 PowerShell 进程短暂抢焦点/指针交互副作用，属测试噪声，不是协议错误；它进一步表明滑块对指针/焦点变化敏感，自动化操作后应及时把鼠标移出 CC 区域。最终权威值以第 4 段为准。

4. **App 退出后（见 §3.8）再次拖动 CC 滑块（x=1270 → x=1292）**
   - Provider 收到 `seq=16 change value=8`、`seq=18 commit value=9 opId=od78x167bab2:4 gestureId=gd78x167bab2:3`；patch → `200 acked applied=true stateRev=3 snapshotSeq=10`。
   - 最终 snapshot（`seq=10`）：`lead stateRev=0`；`level stateRev=3, value=9, pending=null`；`power stateRev=1, checked=false, pending=null`。截图 [v4-native-13-cc-event-after-app-exit.png](../../artifacts/e2e/v4-native-13-cc-event-after-app-exit.png) 显示无 App 窗口的桌面 + CC 中 “Power preview … 9”。
   - 全程 Provider 共见 7 个事件信封（toggle×1、change×3、commit×3），成功 patch×4；日志 [v4-native-provider.jsonl](../../artifacts/build/v4-native-provider.jsonl)、[v4-native-after-app-exit-event.txt](../../artifacts/build/v4-native-after-app-exit-event.txt)。

### 3.8 薄 App 生命周期

- **关闭**：在 App 运行、CC 打开状态下，点击 App 自身标题栏右上角 `X`（1228,70）。
  - 2.5s 后（[v4-native-after-app-exit.txt](../../artifacts/build/v4-native-after-app-exit.txt)）：`AppProcessCount=0`（PID 3784 退出），`HubProcessCount=1`，`ShellHostProcessCount=1`，`ProviderPythonCount=1`；Hub 仍为 PID 824，`uptimeSec=591.923`；`hubInstanceId=6d6da6a6cf0156bba2f8330de76313f4` 不变；`hook.injected=true targetPid=3448 bridge.hookConnected=true`；`deployments.active=1`、Provider `online=true leaseEpoch=1`；`hub.log` 的 `hub_starting` 计数仍为 **1**（无自动重启/双 Hub）。未见托盘图标或托盘进程残留。
  - 监听：App 退出后 `47893` 与 App PID 的原监听均不存在；Hub 仍监听 49888/49889。退出前 App 运行期间也从未监听 47893（MCP 默认关闭，未开启）。
  - 焦点切换使 CC 随 App 关闭而收起；随后仅用 Win+A 重新打开 CC（无 App 进程），[v4-native-12b-cc-open-app-exited.png](../../artifacts/e2e/v4-native-12b-cc-open-app-exited.png) 显示桌面 + CC 中已部署的 Power preview（值 6）。接着按 §3.7 第 4 段拖动滑块，Provider 在 `AppCount=0 HubCount=1` 下照常收到事件并完成 ack，Hook 日志出现 pending begin/end、snapshotSeq 10，CC 显示值 9（[v4-native-13-cc-event-after-app-exit.png](../../artifacts/e2e/v4-native-13-cc-event-after-app-exit.png)）。证明关闭 App 后后台 Hub/Hook/Provider/部署控件继续工作。
  - 注：[v4-native-12-cc-after-app-exit.png](../../artifacts/e2e/v4-native-12-cc-after-app-exit.png) 是点击 X 后 2.5s 的桌面截图（CC 已随聚焦窗口切换自动收起），保留仅作时序对照。
- **重开**：WMI 再次启动 `WinControlBar.exe` → 新 PID 4328（[v4-native-after-app-relaunch.txt](../../artifacts/build/v4-native-after-app-relaunch.txt)）。
  - `AppCount=1, HubCount=1`；Hub 仍 PID 824、`hubInstanceId` 不变、`uptimeSec=668`；`hub_starting_lines=1`；`hook.targetPid=3448`、`hook.injected=true`、`bridge.hookConnected=true`；`hook.log` 中 00:30 之后无任何新 `attached!`（`hook_attached_after_0030=0`），说明 App 重开未触发自己的 Hook 注入，也未重复注入。
  - 监听仍只有 Hub 49888/49889，无 47893。
  - Overview 重开截图 [v4-native-14-overview-relaunch.png](../../artifacts/e2e/v4-native-14-overview-relaunch.png)：后台服务“运行中”、接管“已连接控制中心”、复选已勾选；右侧 CC 中部署控件仍在（值 9）。
  - 控件组页重开截图 [v4-native-15-controls-relaunch.png](../../artifacts/e2e/v4-native-15-controls-relaunch.png)：已发布 `Native Power Demo` 在线、预览数值 9；待审草稿 4 张仍列出，可继续审批。

### 3.9 每用户自启：CLI 与 App 总览复选

CLI 证据：[v4-native-autostart-cli.txt](../../artifacts/build/v4-native-autostart-cli.txt)。

| 动作 | 输出摘要 | 退出码 | HKCU Run |
|---|---|---|---|
| 启动后、任何 install 前（App 总览复选默认已勾） | `status`: installed=false / upToDate=false / changed=false / lastError=none | 0 | 空（启动 Hub/App **不会**自动写 Run） |
| `autostart install` | installed=true / upToDate=true / changed=true / lastError=none | 0 | 仅新增 `WinControlBar.Hub`（REG_SZ）：`"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background` |
| `autostart status` | installed=true / upToDate=true / changed=false / lastError=none | 0 | 同上 |
| 再次 `autostart install` | installed=true / upToDate=true / changed=false / lastError=none（幂等） | 0 | 不变 |
| `autostart remove` | installed=false / upToDate=false / changed=true / lastError=none | 0 | 删除 `WinControlBar.Hub`，Run 值列表为空（不影响其他值/旧 `WinControlBar` 仍不存在） |
| 再次 `autostart remove` | installed=false / upToDate=false / changed=false / lastError=none | 0 | 仍为空 |
| `autostart bogus` | `WinControlBar.Hub: autostart action must be install, remove, or status` | 2 | 未触碰 |

- Run 值仅含可执行文件路径 + `--background`，无 `--state-dir`、端口、token、密码；旧 App 的 `WinControlBar` Run 值原本不存在且全程未被创建。
- **App 总览复选真实联动**：
  - 取消勾选（点击 470,457）→ [v4-native-16-overview-autostart-off.png](../../artifacts/e2e/v4-native-16-overview-autostart-off.png)：描述变为“关闭后，后台服务不会随 Windows 登录自动启动。”；配置文件 `hubAutoStart=False`；Run 值列表为空。
  - 再次勾选 → [v4-native-17-overview-autostart-on.png](../../artifacts/e2e/v4-native-17-overview-autostart-on.png)：配置 `hubAutoStart=True`；Run 出现 `WinControlBar.Hub`（REG_SZ，同上值）；AppCount=1 HubCount=1。
- 未执行注销/重登验证实际登录拉起；最终将 Run 值保留为 **已安装**，与默认偏好 `hubAutoStart=true` 一致。

### 3.10 Follow-up：App Overview“启动后台服务”按钮首次拉起（真实 UI 点击）

- **前置：关闭 App 并优雅停止旧 native Hub**
  - 真实点击 App 窗口 X 关闭 PID 4328（`AppCount=0`），Hub PID 824 按设计继续运行。
  - 通过 guest 侧 `FreeConsole → AttachConsole(824) → SetConsoleCtrlHandler(NULL,true) → GenerateConsoleCtrlEvent(CTRL_C_EVENT,0)` 向 Hub 的（无窗口）控制台发送 Ctrl+C。Hub 优雅退出，日志依次为 `16:53:38.816Z hub_stopping` → `http_stopped` → `hook_supervisor detail="hook.restore.terminated pid=1592"` → `16:53:39.352Z hub_stopped`（[v4-native-startbutton-stop-attempt.txt](../../artifacts/build/v4-native-startbutton-stop-attempt.txt)）。Hub 自行删除自己的 `hub.json`/`bridge.json`，保留 `deployments.json`/`hub.lock`/`hub.log`；`HubCount=0`、`AppCount=0`、`PythonCount=1`（仅测试 Provider 3892）。
  - Hub 停止时终止了它注入的 ShellHost 1592；系统/explorer 随即在 00:53:39 拉起全新的 `ShellHost.exe` PID 6396（无 Hook）。**额外观察**：在此之前 ShellHost 3448 曾自行退出/被替换，Hub 在 `00:50:54.297 hook.target.exited pid=3448` 后自动 `hook.injected pid=1592`，Hook 日志 `attached! PID=1592 epoch=1` 与 `v4_poll_connected seq=10 providers=1 groups=1 items=3 pending=0` 成功，证明目标重启后的自动重注也工作。
  - 停机约 72s 期间测试 Provider 持续尝试读取已删除的 `hub.json`，写入 70 条 `loop_exception`（`FileNotFoundError`，无 secrets），进程保持存活；恢复后自动重注册（见下）。
- **未启动状态（截图 20）**
  - WMI 重新启动 `WinControlBar.exe` → PID **2464**（00:54:07）。此时 `HubCount=0`，`%LOCALAPPDATA%\WinControlBarDeck\v2` 无活动 `hub.json`/`bridge.json`，仅 Provider 一个 python 进程，App 无 47893 监听（[v4-native-startbutton-before.txt](../../artifacts/build/v4-native-startbutton-before.txt)）。
  - [v4-native-20-overview-not-running.png](../../artifacts/e2e/v4-native-20-overview-not-running.png)：Overview“后台服务”为琥珀色“未启动”；“启动后台服务”按钮为可用蓝色强调态；“刷新状态”可用；自启复选保持勾选（Run 仍为之前已安装的 `WinControlBar.Hub`）；“接管与看护状态”显示“后台服务未运行，启动后可自动看护控制中心。”，“重新接管/退出接管”禁用，“打开控制中心”可用。App 没有因无 discovery 而回退启动 Python Hub 或自带 Injector。
- **真实点击“启动后台服务”（截图 21–22）**
  - 鼠标点击 Overview 启用中的“启动后台服务”按钮（523,418）；点击返回后立即在 guest 以 200ms 间隔轮询（相对该轮询脚本启动的时刻，脚本紧随点击之后开始，工具调用往返另计约几百 ms）：
    - `hubProcess = 0.04s`、`hub.json = 0.05s`、`status runtime=csharp = 0.11s`（此刻 `hook.injected=true`、`bridge.hookConnected=false`）、**`hook.injected && bridge.hookConnected && provider.online` 全部满足 = 0.32s**；远低于 8s 上限（[v4-native-startbutton-after.txt](../../artifacts/build/v4-native-startbutton-after.txt)）。
  - **新进程**：`WinControlBar.Hub.exe` PID **6808**，`ParentProcessId=2464`（正是 App 进程），Session 1，`CreationDate=2026-12-29 00:54:51`，命令行精确为 `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`（无 token/端口/state-dir/catalog/密码参数）。`MainWindowHandle=0`、`MainWindowTitle=''`、`Responding=true`；`EnumWindows` 枚举该 PID 顶层窗口数 **0**，无可见控制台窗口（存在 1 个 `CREATE_NO_WINDOW` 的无窗口 `conhost.exe` 子进程，属正常实现，屏幕无任何控制台窗口）。
  - **新发现/状态**：`hub.json` 新 `pid=6808`、`port=52153`、`runtime=wincontrolbar-hub-native`、`runtimeVersion=0.1.0-foundation`、`hubInstanceId=a291beda9a77efdbbc9ea148cabd2c69`（与旧 `6d6da6a6…` 不同）；`token/readToken/manageToken` 均 64-hex 且互不相同；`bridge.json` `port=52154`、`hubInstanceId` 匹配。`/control/v1/status`（新 manageToken）：`ok=true, runtime=csharp, runtimeApiVersion=1, pid=6808, legacyProviderPublish=false, bridge={enabled:true,port:52154,hookConnected:true}, hook={enabled:true,injected:true,targetPid:6396,lastError:null}, deployments={active:1,retired:0,revisionsRetained:1}, providers=[{id:s1s2.demo,registered:true,online:true,leaseEpoch:1}], catalog.v4Available=true`（[v4-native-startbutton-hub-status.json](../../artifacts/build/v4-native-startbutton-hub-status.json)）。
  - **Hub 日志**：`16:54:51.789Z hub_starting`（`background=true,noHook=false`）→ `http_listening port=52153` → `hook_supervisor detail="hook.injected pid=6396"` → `hub_started … bridgePort=52154 … hubInstanceId=a291beda…`。随后因持续快照轮询，`hub.log` 在 00:57:08 达到约 1 MiB 正常轮转为 `hub.log.1`（1,048,683 字节）；两次启动/停止/hook 生命周期行均在 `hub.log.1` 中（[v4-native-startbutton-lifecycle-logs.txt](../../artifacts/build/v4-native-startbutton-lifecycle-logs.txt)）。
  - **Hook 重新注入/连接**：`hook.log` 新增 `[00:54:51.862] WinControlBar.Hook v2 (renderer-v2/proto2) attached! PID=6396 epoch=1` → 读取新 `renderer/catalog.json` 通过 gate → `Subclassed ControlCenterWindow` → `v2_bridge_starting … bridge.json epoch=1` → `v2_bridge_started`/`v4_poller_started`/`v4_renderer_started`；出现一次瞬态 `v4_poll_error code=hub_json_unavailable`（新 Hub 先写 bridge.json 后写 hub.json 的短暂窗口）→ `[00:54:52.079] v2_bridge_authenticated` → `[00:54:52.255] v4_poll_connected seq=1 providers=1 groups=1 items=3 pending=0 linkGen=1 truncated=0`。由于系统已拉起 ShellHost 6396，无需再按 Win+A 即完成注入。
  - **部署恢复**：新 Hub 从持久化 `deployments.json`（955 字节，00:33:21 写入）恢复 active deployment `power_preview` rev 1；snapshot 重组为 `seq=1, providers=1, title="Native Power Demo", online=false→true, groups=1 (power_preview), items=3`，item 回到 blueprint 初始状态（`lead stateRev=0`, `level stateRev=0 value=7`, `power stateRev=0 checked=true`、无 pending），符合 spec §11.2“重启 Hub 后 active 记录恢复、snapshot 重组、item 回到 blueprint 初始状态/pending 空/队列空/seq 重置”。Provider 停机时保留旧进程；新 Hub 起来后其首次 `GET events` 得 `404 unknown_provider`，于 16:54:52.127 自动 `re_register → 201 leaseEpoch=1`，0.32s 内 `online=true`。
  - **未启动 Python Hub / 无额外监听**：全过程 `PythonCount=1`，唯一 python 为 PID 3892 `"C:\WCB\python\python.exe" C:\WCB\e2e_provider.py`（测试 Provider），无 `deckhub2`/`hub.py`/新 python；仅 `WinControlBar.Hub.exe` PID 6808 监听 `127.0.0.1:52153` 与 `127.0.0.1:52154`；无 47893、无 App PID 监听。
  - **Overview 变运行中**：[v4-native-21-overview-running-after-start.png](../../artifacts/e2e/v4-native-21-overview-running-after-start.png) 显示绿点“运行中”，“启动后台服务”变灰禁用，“刷新状态”可用，“接管与看护状态：后台服务已连接控制中心。”，接管操作按钮恢复可用；Win+A 打开 CC（[v4-native-22-cc-after-hub-restart.png](../../artifacts/e2e/v4-native-22-cc-after-hub-restart.png)）右下真实出现 `Power preview ⚡ [滑条] 7 [Power]`，与恢复后的蓝图初始值一致。
- **重启后事件闭环复查（额外）**
  - 观察期间（截图 22 之后）记录到 8 次 toggle 输入（`opId=o18fcx17f678c:1..8`，时间 16:55:39.767–16:55:49.468，约每 1.3s 一次），并伴随 App 被切到“控件组”页、CC 收起；这些不是本 follow-up 脚本显式发出的输入（来源无法确认，按 VM 输入噪声处理）。8 次全部被 Provider `ack`（`power.stateRev` 1→8，`snapshotSeq` 至 17），Hook 每次都完整记录 `v4_event_queued → v4_pending_begin → v4_snapshot_seq pending=1/0 → v4_pending_end`，说明新 Hub + 新注入 Hook + 重新注册 Provider 的事件闭环实际可用。
  - 随后脚本真实按 Win+A 重开 CC（[v4-native-22b-cc-reopened-after-restart.png](../../artifacts/e2e/v4-native-22b-cc-reopened-after-restart.png)），并从滑条滑块 (1279,677) 拖到 (1252,677)（900ms/18 步）：Provider 收到 `change seq=9 value=6`、`change seq=12 value=3`、`commit seq=13 value=3 gestureId=g18fcx17f678c:1 opId=o18fcx17f678c:9`；patch 返回 `200 result=acked applied=true acked=true stateRev=1 snapshotSeq=19`；snapshot `level stateRev=1 value=3 pending=null`、`power stateRev=8 checked=true`，Hook 日志 `v4_event_queued type=commit … opId=o18fcx17f678c:9` → `pending_begin` → `v4_snapshot_seq seq=18 pending=1` → `seq=19 pending=0` → `pending_end`。[v4-native-23-cc-after-restart-event.png](../../artifacts/e2e/v4-native-23-cc-after-restart-event.png) 中 App 控件组页已发布预览与 CC 底部滑条数值同步为 **3**。Provider 累计 `eventsSeen=18`、`patches=13`（[v4-native-startbutton-post-restart-event.txt](../../artifacts/build/v4-native-startbutton-post-restart-event.txt)、[v4-native-startbutton-provider.jsonl](../../artifacts/build/v4-native-startbutton-provider.jsonl)）。
- **测试 Provider 隔离确认**
  - guest 临时脚本只位于 `C:\WCB\e2e_provider.py`（`C:\WCB` 下，安装目录之外），由 `C:\WCB\python\python.exe` 启动，仅用于 E2E 模拟设备端 Provider。
  - `C:\Program Files\WinControlBar` 仍为 453 个发布文件；按扩展名 `.py` 或名称 `e2e_provider|deckhub2|python` 扫描安装目录，匹配数 **0**。`.runtime/app-native.zip` 条目中匹配 `.py|e2e_provider|python` 的数量 **0**。宿主机证据副本仅 `artifacts/build/v4-native-provider.py`（未跟踪的测试证据），不在 `src/`、`dist/` 或发布包中。最终 `python.exe` 仅 PID 3892 一个，命令行只含 `C:\WCB\e2e_provider.py`。

## 4. 发现与残余风险

1. **未发现阻断性功能缺陷；未改源码。** 新 native Hub、HookSupervisor 注入、App 审批部署、事件闭环、薄 App 生命周期、自启 CLI、App 总览“启动后台服务”首次拉起在 VM 实际环境全部按契约工作。
2. **轻微 UI/文档不一致（仅观察，未修）**：审批 ContentDialog 中视觉高亮（蓝色 accent）落在右侧“取消”按钮，左侧“批准并部署”为白底描边；而 `docs/reviews/v4-app-approval-deploy.md` §5.3 写的是“批准并部署（Primary）与取消（Close），默认按钮为取消”。源码 `SliderAreaPage.xaml.cs:852-854` 确实设置 `PrimaryButtonText=批准并部署/CloseButtonText=取消/DefaultButton=Close`，默认键行为安全（Enter 走取消），但蓝底视觉可能让用户误以为“取消”是主操作。建议 lead 决定是调整主题样式还是更新文档描述；功能不受影响。
3. **预览文本截断**：如 §3.4 所述，`night_shift` 与 `wifi_preview` 的较长 label/按钮/caption 在 358px 模板内以省略号截断；这是按真实 Control Center 外观如实呈现，若产品期望草稿名完整可见，需要调整蓝本文案或模板，不属于渲染错误。
4. **toggle 视觉不变（按设计）**：`power_preview` 的 `v4.state_button` 使用 `variant=accent`，checked 变化不改变按钮底色/前景（App `ResolveButtonTone` 与 Hook `ResolveButtonPalette` 均如此），因此不能用该按钮颜色判断状态；本轮用权威快照 `checked=false`、`stateRev=1`、ack 与 pending 日志证明闭环。若产品希望 accent 状态按钮在 checked 变化时有明显反馈，需要另行设计状态指示（当前蓝图模板与渲染器一致，无 bug）。
5. **环境/自动化注意**：`vm_powershell` 的作业对象会回收其启动的 GUI/后台进程，必须用 WMI `Win32_Process.Create`（或 vmrun runProgramInGuest）启动持久进程；WMI 启动的 python.exe 会带控制台窗口遮挡屏幕，需 `ShowWindowAsync(hwnd,0)` 隐藏或改用 pythonw；自动化 PowerShell 抢焦点可能导致 Hook 滑块出现未计划的 commit（已记录并正常 ack），操作后应将指针移出 CC 再把 CC 关闭/保持。均非产品缺陷。另：用 guest 内 P/Invoke `AttachConsole + GenerateConsoleCtrlEvent(CTRL_C_EVENT,0)` 可以真实触发 native Hub 的 `hub_stopping/hub_stopped` 优雅停止（§3.10），无需强杀。
6. **命名差异**：实机 `hub.json.runtime` 为 `"wincontrolbar-hub-native"`（`runtimeVersion="0.1.0-foundation"`），`/control/v1/status.runtime` 为 `"csharp"`；App 两者均识别为 native（Overview 正常、未启动自己的 Injector）。与 spec §2.4/§4.1 一致；仅提醒不要把 hub.json 的 runtime 预期写成 `"csharp"`。
7. **未测项**：Controls 深色主题（可选）；注销/登录后 Hub 真实自启；`--state-dir` 非默认路径与 Hook 发现（R7 已知边界）；MCP 开启后的 47893 行为（本轮确认默认关闭且无监听）。
8. **日志规模与轮转**：`hub.log` 因 App 与 Hook 高频轮询 `/v4/snapshot`，首次运行 14 分钟约 4470 行 / 513 KB；follow-up 结束时累计超过 1 MiB，Hub 正常轮转到 `hub.log.1`（1,048,683 字节）并新开 `hub.log` 继续写请求日志。未见 token/Authorization/bridgeToken 泄漏（见 §5 扫描）。
9. **重启语义（符合 spec）**：Hub 优雅停止再启动后，active deployment 从 `deployments.json` 恢复，但 Provider 运行时补丁状态（slider 值、checked、stateRev）按 spec §11.2 回到 blueprint 初始值（本次 `7 / true / stateRev=0`，`snapshotSeq` 重置为 1）；Provider 需重新注册（自动重注册成功）。这不是状态丢失 bug，如产品希望跨 Hub 重启保留设备运行状态需另行扩展持久化。
10. **follow-up 观察噪声**：§3.10 中 8 次非本脚本直接发出的 toggle 与 App 切页来源未确认（疑为 VM 上其他输入/回放），均正常 ack；不影响启动按钮结论，最终状态以显式 slider 交互后的 `level=3, stateRev=1`、`power stateRev=8 checked=true` 为准。

## 5. 安全/脱敏自检

- 对 guest 5 个日志（`v4-native-provider.jsonl`、`v4-native-provider-state.json`、`v4-native-deploy.log`、`hook.log`、`hub.log`）逐文件扫描 `hub.json.token`、`readToken`、`manageToken`、`bridge.json.bridgeToken` 四个真实值，`tokenHits=0`（见 [v4-native-final-state.txt](../../artifacts/build/v4-native-final-state.txt) 与 follow-up [v4-native-startbutton-final-state.txt](../../artifacts/build/v4-native-startbutton-final-state.txt) “token leak scan”；follow-up 用新 Hub 的四个 token 重新扫描，provider jsonl 61,268 字节、provider state 904 字节、deploy log 3,267 字节、hook.log 35,390 字节、hub.log 66,460 字节，均 `tokenHits=0`）。
- 对宿主机 `artifacts/build/v4-native-*` 全部证据文件扫描 64 位小写 hex，只出现 3 个公开非敏感哈希：deployment digest `cbb8c2e6…`、catalog v4Hash `5a8c37c6…`、legacy catalog hash `42fc1b1f…`（来自 hook.log 旧行）；无 token 形态值。
- 本报告与所有证据文件不包含 guest 登录口令、hub token、bridgeToken；WMI/vmtools 复用会话既有凭据，未写入任何文件。
- About 页面/安装目录保持空白；未写外部项目信息；未修改源码；未 git commit。

## 6. 结束时 guest 状态

- 以下为 follow-up（§3.10）结束时的运行态，00:58:40 采样（[v4-native-startbutton-final-state.txt](../../artifacts/build/v4-native-startbutton-final-state.txt)）；原 §3.1–§3.9 的 Hub PID 824 / App PID 4328 已在 follow-up 中经“App 正常关闭 + Hub Ctrl+C 优雅停止”退出。
- `WinControlBar.Hub.exe` PID **6808** 运行中 —— 由 App 的“启动后台服务”按钮首次拉起（`ParentProcessId=2464`，命令行仅 `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`），`hubInstanceId=a291beda9a77efdbbc9ea148cabd2c69`，端口 `52153`/bridge `52154`，uptime 约 229s（00:58:40 采样），`deployments.active=1`（`power_preview` rev 1，持久化恢复），Provider `s1s2.demo` 在线（`leaseEpoch=1`），Hook 注入 `ShellHost.exe` PID **6396** 且 `bridge.hookConnected=true`，`lastError=null`；无可见窗口。
- `WinControlBar.exe` PID **2464** 运行中（WMI 启动，00:54:07），当前停在“控件组”页，显示已发布 Native Power Demo 预览（滑条值 3）+ 4 张待审草稿；Control Center 已用 Win+A 打开，右下显示同一组值 3。App 进程只有 Hub 这一个子进程，无 Python Hub，无 47893 监听。
- 测试 Provider `C:\WCB\python\python.exe C:\WCB\e2e_provider.py` PID **3892** 运行中并持续 poll events；控制台窗口已隐藏；仅在 `C:\WCB`（安装目录之外），日志/状态在 `C:\WCB\logs\v4-native-provider.*`；累计 `eventsSeen=18`、`patches=13`（重启后自动重注册并完成 8 次 toggle + 1 次 slider commit ack）。安装目录 `C:\Program Files\WinControlBar` 453 文件，`.py`/测试 Provider 匹配 0。
- 自启：HKCU `…\Run\WinControlBar.Hub` = `"C:\Program Files\WinControlBar\WinControlBar.Hub.exe" --background`（REG_SZ）已安装；`config.hubAutoStart=true`；`config.minimizeToTray=false`、`showTrayIcon=false`、`language=zh-CN`。
- `%LOCALAPPDATA%\WinControlBarDeck\v2` 现有：`hub.json`、`bridge.json`、`hub.lock`、`deployments.json`、`hub.log`、`hub.log.1`、`hub.json.before-native`、`bridge.json.before-native`。
- 备份与保留：`C:\WCB\WinControlBar.before-native`（旧 Program Files 448 文件）、`C:\Users\pc\AppData\Local\WinControlBarDeck\v2\hub.json.before-native`、`bridge.json.before-native`、`C:\WCB\config.app.before-native.json`；旧 draft root 未改；`C:\WCB\app-native.zip`、`C:\WCB\native-stage` 保留便于复核。

### 回退到旧 guest 状态（如需）

```powershell
# 1) 停新 App/Hub/测试 Provider（不杀 vmagent/node）
taskkill /IM WinControlBar.exe /F
taskkill /IM WinControlBar.Hub.exe /F
taskkill /IM python.exe /F
# 2) 移除新 Hub 自启值
& 'C:\Program Files\WinControlBar\WinControlBar.Hub.exe' autostart remove
# 3) 还原 Program Files、旧 discovery 与旧 App 配置
robocopy 'C:\WCB\WinControlBar.before-native' 'C:\Program Files\WinControlBar' /MIR
Copy-Item 'C:\Users\pc\AppData\Local\WinControlBarDeck\v2\hub.json.before-native' 'C:\Users\pc\AppData\Local\WinControlBarDeck\v2\hub.json' -Force
Copy-Item 'C:\Users\pc\AppData\Local\WinControlBarDeck\v2\bridge.json.before-native' 'C:\Users\pc\AppData\Local\WinControlBarDeck\v2\bridge.json' -Force
Copy-Item 'C:\WCB\config.app.before-native.json' 'C:\Users\pc\AppData\Local\WinControlBar\config.json' -Force
# 4) 旧 Python Hub/旧 App 启动（原端口/token 将重新生成；必要时重启 ShellHost）
```

## 7. 证据索引

- 截图（`artifacts/e2e/`）：
  - [v4-native-01-cc-empty.png](../../artifacts/e2e/v4-native-01-cc-empty.png) — 原生 Hub 初次 Win+A，空 CC
  - [v4-native-02-overview.png](../../artifacts/e2e/v4-native-02-overview.png) — 新 App Overview 后台服务卡片 / Hook 已连接
  - [v4-native-03-controls-light.png](../../artifacts/e2e/v4-native-03-controls-light.png)、[v4-native-04-controls-light-bottom.png](../../artifacts/e2e/v4-native-04-controls-light-bottom.png) — 4 张草稿模板预览/批准按钮
  - [v4-native-05-approval-dialog.png](../../artifacts/e2e/v4-native-05-approval-dialog.png)、[v4-native-05b-approval-dialog-filled.png](../../artifacts/e2e/v4-native-05b-approval-dialog-filled.png) — 审批确认框与填写后的 Provider 名称
  - [v4-native-06-after-ui-approve.png](../../artifacts/e2e/v4-native-06-after-ui-approve.png)、[v4-native-07-controls-published-light.png](../../artifacts/e2e/v4-native-07-controls-published-light.png) — UI 提交成功提示 / 已发布 Native Power Demo
  - [v4-native-08-cc-deployed-light.png](../../artifacts/e2e/v4-native-08-cc-deployed-light.png) — Control Center 实际挂载 Power preview
  - [v4-native-09-cc-after-toggle.png](../../artifacts/e2e/v4-native-09-cc-after-toggle.png)、[v4-native-10-cc-after-slider-drag.png](../../artifacts/e2e/v4-native-10-cc-after-slider-drag.png) — toggle 后 / slider 拖动后（值 1，App 与 CC 同步）
  - [v4-native-12b-cc-open-app-exited.png](../../artifacts/e2e/v4-native-12b-cc-open-app-exited.png)、[v4-native-13-cc-event-after-app-exit.png](../../artifacts/e2e/v4-native-13-cc-event-after-app-exit.png) — App 退出后仅 CC 仍运行并完成 slider 交互（值 9）
  - [v4-native-14-overview-relaunch.png](../../artifacts/e2e/v4-native-14-overview-relaunch.png)、[v4-native-15-controls-relaunch.png](../../artifacts/e2e/v4-native-15-controls-relaunch.png) — App 重开后的 Overview 与控件组页
  - [v4-native-16-overview-autostart-off.png](../../artifacts/e2e/v4-native-16-overview-autostart-off.png)、[v4-native-17-overview-autostart-on.png](../../artifacts/e2e/v4-native-17-overview-autostart-on.png) — 总览自启复选关/开
  - [v4-native-18-about-blank.png](../../artifacts/e2e/v4-native-18-about-blank.png) — About 空白
  - [v4-native-19-final-state.png](../../artifacts/e2e/v4-native-19-final-state.png) — 最终保留状态（控件组页）
  - [v4-native-20-overview-not-running.png](../../artifacts/e2e/v4-native-20-overview-not-running.png) — follow-up：Hub 优雅停止后新开 App，“后台服务 未启动”，启动按钮可点
  - [v4-native-21-overview-running-after-start.png](../../artifacts/e2e/v4-native-21-overview-running-after-start.png) — follow-up：真实点击“启动后台服务”后，Overview 变“运行中”，按钮禁用，Hook 已连接
  - [v4-native-22-cc-after-hub-restart.png](../../artifacts/e2e/v4-native-22-cc-after-hub-restart.png) — follow-up：App 按钮拉起的 Hub 重新注入 Hook，Win+A 后 CC 显示恢复的 Power preview（初始值 7）
  - [v4-native-22b-cc-reopened-after-restart.png](../../artifacts/e2e/v4-native-22b-cc-reopened-after-restart.png) — follow-up：重启后再次按 Win+A 的 CC
  - [v4-native-23-cc-after-restart-event.png](../../artifacts/e2e/v4-native-23-cc-after-restart-event.png) — follow-up：新 Hub 上 slider 拖动 ack 后，App 控件组预览与 CC 同步为 3
- 日志/JSON（`artifacts/build/`）：
  - [v4-native-final-state.txt](../../artifacts/build/v4-native-final-state.txt)、[v4-native-hub-status.json](../../artifacts/build/v4-native-hub-status.json) — 最终进程/哈希/状态/脱敏扫描
  - [v4-native-deploy.log](../../artifacts/build/v4-native-deploy.log) — 部署日志
  - [v4-native-after-approve.txt](../../artifacts/build/v4-native-after-approve.txt) — 部署记录、snapshot、Hook、草稿状态
  - [v4-native-after-toggle.txt](../../artifacts/build/v4-native-after-toggle.txt)、[v4-native-after-slider.txt](../../artifacts/build/v4-native-after-slider.txt) — 事件闭环证据
  - [v4-native-permission-checks.txt](../../artifacts/build/v4-native-permission-checks.txt) — Provider 负向权限（含错误 body）
  - [v4-native-after-app-exit.txt](../../artifacts/build/v4-native-after-app-exit.txt)、[v4-native-after-app-exit-event.txt](../../artifacts/build/v4-native-after-app-exit-event.txt)、[v4-native-after-app-relaunch.txt](../../artifacts/build/v4-native-after-app-relaunch.txt) — 薄 App 生命周期
  - [v4-native-autostart-cli.txt](../../artifacts/build/v4-native-autostart-cli.txt) — 自启 CLI + UI 复选联动
  - [v4-native-provider.jsonl](../../artifacts/build/v4-native-provider.jsonl)、[v4-native-provider-state.json](../../artifacts/build/v4-native-provider-state.json)、[v4-native-provider.py](../../artifacts/build/v4-native-provider.py) — 测试 Provider 日志/状态/源件
  - [v4-native-hook-tail.log](../../artifacts/build/v4-native-hook-tail.log)、[v4-native-hub-log-key.log](../../artifacts/build/v4-native-hub-log-key.log) — Hook 尾日志与 Hub 关键日志
  - [v4-native-uia-controls-light.txt](../../artifacts/build/v4-native-uia-controls-light.txt) — UIA 可见性记录（仅标题栏可枚举）
  - follow-up（§3.10）：[v4-native-startbutton-stop-attempt.txt](../../artifacts/build/v4-native-startbutton-stop-attempt.txt)、[v4-native-startbutton-before.txt](../../artifacts/build/v4-native-startbutton-before.txt)、[v4-native-startbutton-after.txt](../../artifacts/build/v4-native-startbutton-after.txt)、[v4-native-startbutton-final-state.txt](../../artifacts/build/v4-native-startbutton-final-state.txt)、[v4-native-startbutton-hub-status.json](../../artifacts/build/v4-native-startbutton-hub-status.json)、[v4-native-startbutton-lifecycle-logs.txt](../../artifacts/build/v4-native-startbutton-lifecycle-logs.txt)、[v4-native-startbutton-hook-tail.log](../../artifacts/build/v4-native-startbutton-hook-tail.log)、[v4-native-startbutton-post-restart-event.txt](../../artifacts/build/v4-native-startbutton-post-restart-event.txt)、[v4-native-startbutton-provider.jsonl](../../artifacts/build/v4-native-startbutton-provider.jsonl)、[v4-native-startbutton-provider-state.json](../../artifacts/build/v4-native-startbutton-provider-state.json)
