# v4 P4 实机验证报告：最新构建部署 + P1 本地化 + P4 草稿权限/预览真实 Agent E2E

- 日期：2026-12-28 00:35–01:02（+08:00）
- 目标：Windows 11 IoT Enterprise clone VM `WCB-Eval-v2-20261226`（DESKTOP-IQO7D3H，1476×874 @96dpi，中文/浅色），既有 P3 v4 Hook + Hub/v4 provider 环境
- 结论：**已执行项全部 PASS；无阻塞。** 未改源码、未 git commit、未破坏 guest 旧备份
- 证据：[脱敏摘要 JSON](../e2e/v4-p4-draft-e2e.json) · [完整实机日志](../../artifacts/test-v4-p4-live.log) · [发布日志](../../artifacts/build/v4-p4-live-publish.log) · 26 张截图 `artifacts/e2e/v4-p4-*.png`

## 0. 结果总览

| 项目 | 结果 |
|---|---|
| 1. 清理 publish 目录、self-contained 发布、覆盖最终 Hook、部署 guest、确认 hash | **PASS** |
| 2. P1 l10n 实机：EN 默认按钮标题 / 切回 zh / EnergySaverAcOnly / 诊断 On/Off / 截图 | **PASS** |
| 3. P4 UI：MCP 默认 off→只读；Draft 开关确认框；取消保持只读；确认后 Draft authoring；旧会话撤销；真实 HTTP MCP `tools/list`=9、create/update/validate/request_review | **PASS** |
| 4. 控件组页待审草稿仅预览卡片（7 原语，无批准/安装/运行按钮/功能）；root 只含 JSON | **PASS** |
| 5. 关闭 Draft / 关闭 MCP / 重启 App 回到只读 3 工具、开关 off；草稿持久化仍可见 | **PASS** |
| 6. 最终恢复中文/正常状态、最终构建运行中、证据落盘 | **PASS** |
| 产品缺陷（本次新发现） | **无**（另有 3 条观察/既有边界，见 §7） |
| 未测项 | 见 §8（不在本任务范围/未跑） |

## 1. 构建与部署

### 1.1 清理发布与最终 Hash

- 先删除旧 `.runtime/app-v3-publish`（原 361 项），再执行：
  `.runtime\dotnet\dotnet.exe publish src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o .runtime\app-v3-publish`
  → exit 0，**0 warnings / 0 errors**，361 项，无 `controls` 目录。
- **注意**：干净 publish 默认从 `dist\wincontrolbar-hook-v2` 带入的 Hook 是旧版 `8C8A042B…`（811,520 B）。按任务要求用 `artifacts/build/WinControlBar.Hook-v4-p3-final.dll`（`B5EFEE6E…`，1,225,216 B）覆盖发布目录 `WinControlBar.Hook.dll` 后再打包。
- 打包 zip `artifacts/test-exchange/v4-p4-live-app.zip`：67,421,002 B，sha256 `257C063B73305E09742931FE696683A1E7DD211A8644401EBB6BD645409D4674`。

| 文件 | publish（覆盖 Hook 后） SHA-256 | 字节 |
|---|---|---|
| WinControlBar.exe | `B0851904BF62813E3A2B78ADA0DCD54B0C96CBE25BA68216CCE5AE953BBE0EED` | 553,472 |
| WinControlBar.dll（App） | `51E81AF789B5E090E7F856E3B52C6CDA8D8C91E4A34553D5DF54B476124A3E93` | 938,496 |
| WinControlBar.Hook.dll | `B5EFEE6E407DD5B3939E822DA76B8D668F9A951BDBE54B8E7C64CA0B17BA7467` | 1,225,216 |
| renderer\catalog.json | `42FC1B1FBA4DBAD7E41A3BB2B90A67C952DE2F03AC0558FE7F0B3A46926119A0` | 966 |
| WinControlBar.deps.json | `BA005D51A80D896817677066C76CAFF36509982223F5BB4E11BB982F0B552121` | 33,246 |
| WinControlBar.runtimeconfig.json | `691EEA4ACC165EFF0FC8F4900D38C7D2091887703F41BC108D301DF24F08469D` | 430 |

### 1.2 部署到 guest `C:\Program Files\WinControlBar`

- vmtools `vm_copy_host_to_guest` → `C:\WCB\p4-live-app.zip`（guest sha256 与 host 一致，sha256-per-file 校验）。
- 新建独立备份 `C:\WCB\p4-live-backup\`：旧 exe `D51FE552…`、旧 App dll `B78975CD…`、deps/runtimeconfig/pdb。
- 停止旧 App（pid 6536）→ `Expand-Archive` 到 `C:\WCB\p4-live-stage` → `robocopy /E /XF WinControlBar.Hook.dll`：Files 448 total / 6 copied / 442 skipped / 0 failed，Dirs 93 skipped，exit 1（成功）。
- **Hook 说明**：部署前 guest `WinControlBar.Hook.dll` 已是任务指定的 `B5EFEE6E…` 且正被 explorer.exe 加载；与 publish 最终 Hook 字节相同，故 robocopy 排除该文件，hash 前后均为 `B5EFEE6E…`。旧 DLL 备份未触碰：`WinControlBar.Hook.official.bak`（08BE8362…，408,064 B）、`WinControlBar.Hook.pre-p3v4.dll`（266295A2…，828,416 B）、`WinControlBar.Hook.v2.dll`（63762A85…，796,672 B）逐字节保持。
- 部署后 guest 安装目录 exe/dll/Hook/catalog hash 全部与上表一致；`controls` 目录不存在。通过 `explorer.exe` 以普通用户完整性启动新 App。
- Hook 重连日志：`v4_poll_connected seq=18 providers=1 groups=5 items=14 pending=0`、`v4_rows_mounted groups=5 items=14`；重启后再次连接（`groups=5 items=14`），Control Center 仍显示 P3 的 Fan / Fan state / Action / WiFi / All systems ready 5 组，见 [v4-p4-after-restart-control-center.png](../e2e/v4-p4-after-restart-control-center.png)。
- 旧配置迁移：启动后 `config.json` 四个内置默认动作写入 `defaultTitleKey=screenshot|lock|screenoff|taskmgr`，标题仍中文（截屏/锁屏/熄屏/任务管理器）。

## 2. P1 本地化实机验证（PASS）

| 验证项 | 实测（UIA 文本 + 截图） | 证据 |
|---|---|---|
| 旧 config 迁移 | 启动后在 zh 下补写 4 个 `defaultTitleKey`，中文标题不变 | 日志 §1.2、§3 |
| English：Custom Buttons 默认标题 | `Screenshot` / `Lock` / `Screen off` / `Task Manager`；config `language=en-US` 且四标题同步 | [v4-p4-l10n-en-custom-buttons.png](../e2e/v4-p4-l10n-en-custom-buttons.png) |
| English：Overview 预览/底栏 | `Energy saver (AC only)`、`Screenshot`、`Lock`、`Task Manager`；Detach 按钮完整显示 | [v4-p4-l10n-en-overview.png](../e2e/v4-p4-l10n-en-overview.png) |
| English：EnergySaverAcOnly | 标题 `Energy saver (AC only)`；说明 `Reduce energy use when running on AC power (Microsoft.QuickAction.EnergySaverAcOnly)`；开关 UIA 名同标题 | [v4-p4-l10n-en-tiles.png](../e2e/v4-p4-l10n-en-tiles.png) |
| English：诊断 On/Off | 展开 Advanced & diagnostics：`Show legacy Provider rows…` = **On**；`Show legacy Provider tiles…` 点成 Off 时显示 **Off**（截图），再恢复 On；UIA toggle=Off/On 记录一致 | [v4-p4-l10n-en-diagnostics.png](../e2e/v4-p4-l10n-en-diagnostics.png)、[v4-p4-l10n-en-diagnostics-off.png](../e2e/v4-p4-l10n-en-diagnostics-off.png) |
| English：大小写 | Settings 显示 `Remember scroll position`；UIA `RememberPosTitleText` 同 | [v4-p4-l10n-en-settings.png](../e2e/v4-p4-l10n-en-settings.png) |
| 切回 zh 恢复 | config `language=zh-CN`；Custom Buttons 恢复 `截屏 / 锁屏 / 熄屏 / 任务管理器`（保留 defaultTitleKey）；Settings `保留位置`；诊断显示 `开` | [v4-p4-l10n-zh-restored-actions.png](../e2e/v4-p4-l10n-zh-restored-actions.png)、[v4-p4-l10n-zh-diagnostics.png](../e2e/v4-p4-l10n-zh-diagnostics.png) |

## 3. P4 UI 开关与确认对话框（PASS）

| 步骤 | 实测 | 证据 |
|---|---|---|
| 初始（MCP off） | 端口 47893 关闭；MCP 开关 Off；权限摘要 `当前权限：无（MCP 未运行）`；Draft 开关 Off 且禁用（直接 UIA：enabled=False，最终状态复验）；连接配置隐藏 | [v4-p4-mcp-off.png](../e2e/v4-p4-mcp-off.png) |
| 未开启 Draft 时打开控件组 | 显示 `待审草稿（仅预览）`、`草稿仅预览，不会安装或运行。`、`暂无待审草稿`；**draft root 未被创建**；草稿区唯一按钮 `刷新` | [v4-p4-controls-empty.png](../e2e/v4-p4-controls-empty.png) |
| 打开 MCP | 开关 On；权限 `当前权限：只读（Read only）`；说明 `仅可读取：Agent 不能写入控件，也不能更改设备。`；Draft 开关 Off（可用）；端口 47893 开放；**draft root 仍不存在** | [v4-p4-mcp-on-readonly.png](../e2e/v4-p4-mcp-on-readonly.png) |
| 点开 Draft 开关 | 开关回到 Off 并弹 `ContentDialog`：标题 `允许 Agent 写入待审草稿？`；正文含“不会执行草稿，也不会安装、启用或更改任何设备”“开启会使当前已连接的 Agent 断开…”“关闭 MCP、在此关闭开关或重启 App 后，会恢复为只读”。按钮：`允许写入待审草稿`（Primary，rect 490,494,245×32）、`取消`（Close/默认焦点，rect 743,494,244×32） | [v4-p4-draft-confirm-dialog.png](../e2e/v4-p4-draft-confirm-dialog.png) |
| 点「取消」 | 弹窗关闭；权限仍 `只读（Read only）`；Draft 开关 Off；draft root 仍不存在 | [v4-p4-draft-cancelled-readonly.png](../e2e/v4-p4-draft-cancelled-readonly.png) |
| 再次点开并「允许写入待审草稿」 | 权限 `当前权限：待审草稿写入（Draft authoring）`；顶部状态 `允许写入待审草稿；不会执行、安装或更改设备。`；权限说明明确“权限已变更，Agent 需要重新连接”；Draft 开关 On；draft root 被创建 | [v4-p4-mcp-draft-on.png](../e2e/v4-p4-mcp-draft-on.png) |

## 4. 真实 HTTP MCP E2E（PASS）

方法：在 App 点「复制含密钥的配置」→ guest PowerShell 读取剪贴板 JSON 后立刻 `Set-Clipboard ' '`，用真实 `Invoke-WebRequest`（`http://127.0.0.1:47893/mcp`，Accept `application/json, text/event-stream`，Bearer 取自剪贴板，不回显）完成 initialize/tools/list/tools/call；token 全程未写文件或日志。

- **只读档（Draft 开启前）**：initialize 200，session 64 字符，server `wincontrolbar-v4` / `11.26300.2612.2503-appv4`，protocol `2025-06-18`；`tools/list` = **3**：`wcb_status`、`wcb_catalog_describe`、`wcb_snapshot_read`，均 closed schema；调用 `control_group_draft_list` 与旧 `custom_control_create` 均被拒（JSON-RPC `-32602 Unknown tool`）；`wcb_status` 正常。
- **开启 Draft 后**：
  - 旧 session（只读阶段 s0）`tools/list` → **HTTP 404，`-32600 Unknown or expired session`**（已被撤销）。
  - 重新 initialize → `tools/list` = **9**：3 个 `wcb_*` + `control_group_draft_list/read/create/update/validate/request_review`，全部 `additionalProperties:false`、`type:object`。
  - `control_group_approve` / `install` / `run` / `custom_control_create` 全部 `-32602 Unknown tool`。
- **声明式草稿（不含 stateRev）**：4 条草稿均 `ready_for_review` 且 `validation.ok=true`；回读和列表一致；所有 envelope 检查 `stateRev/ackOpId/pending` 均为 false；响应体不含 token。

| id | 模板 | items（原语） | 结果 |
|---|---|---|---|
| `night_shift` | v4.action_tile | 3：`v4.icon`, `v4.text`, `v4.button` | create(draft, base `611ead1d…3571`) → **update**(`title="Night shift (updated)"`，`caption="Updated via MCP; preview only"`，新 base `da4ed672…b33a`) → validate ok → request_review `ready_for_review`；用旧 base 再 update → `isError=true, code=base_sha_mismatch` |
| `fan_preview` | v4.slider_row | 4：`v4.icon`, `v4.slider`, `v4.slider_trailing_button`, `v4.text` | create → validate ok → request_review `ready_for_review` |
| `power_preview` | v4.slider_with_state | 3：`v4.icon`, `v4.slider`, `v4.state_button` | create → validate ok → request_review `ready_for_review` |
| `wifi_preview` | v4.split_tile | 2：`v4.split_state_button`, `v4.text` | create → validate ok → request_review `ready_for_review` |

> 测试脚本自身小坑（非产品缺陷）：首次发送 PUA 图标字符时 PowerShell 5.1 用 ISO-8859-1 编码请求体导致 `invalid_glyph`；把 U+E000–U+F8FF 转义为 `\uXXXX` 并以 UTF-8 bytes 发送后全部通过。第一次失败未产生任何草稿/目录残留。

## 5. 控件组页草稿仅预览（PASS）

- 进入「控件组」并点击 `刷新`（[v4-p4-controls-drafts-top.png](../e2e/v4-p4-controls-drafts-top.png)、[v4-p4-controls-drafts-mid.png](../e2e/v4-p4-controls-drafts-mid.png)）：
  - 四张卡片均为「待审」徽标 + `验证：通过` + 标题/ID/模板：
    - **Fan preview**：风扇图标 → `40%` → ProgressBar → 尾部放大镜静态按钮 → `40%` 文本。
    - **Night shift (updated)**：闪电图标 → `Updated via MCP; preview only` → 蓝色静态按钮 `Start night shift`。
    - **Power preview**：闪电图标 → `7` → ProgressBar → 蓝色静态 `✓ Power` 状态按钮。
    - **Wi-Fi quick toggle**：蓝色静态 `✓ Wi-Fi`＋more 图标（split 外观）→ `Tap chevron for more`。
  - **7 原语全部覆盖**：`v4.button`、`v4.state_button`、`v4.split_state_button`、`v4.icon`、`v4.text`、`v4.slider`、`v4.slider_trailing_button`。
  - **无任何批准/安装/运行入口**：页面 UIA 中唯一可点击按钮为 `SaDraftsRefreshButton`（刷新）；无批准/安装/运行/编辑/删除按钮；预览由 Border/TextBlock/ProgressBar/FontIcon 构成（`IsHitTestVisible=false`、`IsTabStop=false`）。
  - **真实点击无效果**：在 `Start night shift` 静态预览（545,287）点击后，UIA 内容完全一致，无弹窗/新窗口/审计事件、卡片未变（[v4-p4-controls-preview-click-noop.png](../e2e/v4-p4-controls-preview-click-noop.png)）。
- **root 审计**（`%LOCALAPPDATA%\WinControlBarDeck\control-group-drafts-v4`）：
  - 目录 6 个：`drafts`、`tmp`、`drafts\{fan_preview,night_shift,power_preview,wifi_preview}`。
  - 文件 **8 个，全部 `.json`**：每草稿 `envelope.json`（467–643 B）+ `meta.json`（218–220 B）；`non_json_files=0`、`exe_or_script_files=0`。
  - 抽查 `night_shift/envelope.json`：顶层 `draftSchemaVersion,id,title,template,items`，item 为 `id,slot,kind,props`，无 `stateRev/ackOpId`；`meta.json`：`state=ready_for_review, validation.ok=true, baseSha256=da4ed672…b33a`。

## 6. 关闭 / 重启复位（PASS）

| 步骤 | 实测 | 证据 |
|---|---|---|
| 关闭 Draft 开关（不弹确认） | 立即回 `只读（Read only）`；开关 Off；MCP 仍运行（端口开）；draft root 保留 8 个 JSON。旧 Draft 会话 s1 调用 `tools/list` → **404 -32600 已撤销**；新 initialize 后 `tools/list`=**3**，`control_group_draft_list` → `-32602 Unknown tool` | [v4-p4-mcp-draft-off.png](../e2e/v4-p4-mcp-draft-off.png)、[v4-p4-controls-after-draft-off.png](../e2e/v4-p4-controls-after-draft-off.png) |
| 关闭 MCP 总开关 | 权限 `无（MCP 未运行）`；两个开关 Off（Draft 禁用）；连接配置隐藏；**端口 47893 关闭**；草稿磁盘文件仍在 | [v4-p4-mcp-stopped.png](../e2e/v4-p4-mcp-stopped.png) |
| 重启 App（新 pid 3040） | 默认 MCP Off / 权限无 / Draft Off / 端口关；draft root 仍有 8 文件 | [v4-p4-mcp-after-restart-off.png](../e2e/v4-p4-mcp-after-restart-off.png) |
| 重启后开启 MCP | 直接回 `只读（Read only）`、Draft Off（可用）、端口开；重启前会话 s2 → **404 已撤销**；新会话 `tools/list`=**3**；`control_group_draft_list` → `-32602`；草稿在控件组仍可见（4 张待审卡片） | [v4-p4-mcp-after-restart-readonly.png](../e2e/v4-p4-mcp-after-restart-readonly.png)、[v4-p4-controls-after-restart.png](../e2e/v4-p4-controls-after-restart.png) |
| P3 环境未破坏 | Hook 仍 v4：`v4_poll_connected … groups=5 items=14`；Control Center 5 组可见；Hub(6916)/provider(4168) 仍在运行 | [v4-p4-after-restart-control-center.png](../e2e/v4-p4-after-restart-control-center.png) |

全部 4 次探针 `response_body_contained_token=false`；脱敏摘要 JSON 中 `Authorization/Bearer` 字符串 0 处；最终剪贴板为空。

## 7. 最终状态

- App 运行中（pid 3040，Responding，最终构建）：中文 `zh-CN`、「总览与预览」页、MasterToggle On、`已连接 ShellHost.exe (PID 1852)`、MCP Off（端口 47893 关闭；McpEnableToggle Off；McpDraftToggle Off 且 IsEnabled=False）。
- 配置：`language=zh-CN`；四个自定义按钮 `截屏/锁屏/熄屏/任务管理器` 均带正确 `defaultTitleKey`。
- 草稿持久化：4 条待审草稿留在 draft root（8 个 JSON），重启后仍可见。
- 最终截图：[v4-p4-final-restored-zh.png](../e2e/v4-p4-final-restored-zh.png)。

## 8. 观察 / 既有边界 / 未测项

**观察（不构成本次 P4 失败，未改源码）：**

1. **发布默认 Hook 仍旧**：csproj 仍从 `dist\wincontrolbar-hook-v2` 复制旧 Hook（`8C8A042B…`）；本轮按指示手工覆盖为 `B5EFEE6E…`。正式打包流程应固化最终 Hook 来源，否则直接 publish 会回退旧 Hook。
2. **控件组页顶部仍是 legacy v2 读取**：`SliderAreaPage` 上半区仍用 `V2HubClient`，在“只有 v4 provider”的 P3 环境中显示 `还没有控件 / 连接 Agent 后，可以在这里查看控件。`。这是 P1a/P2 已知边界（App 页尚未切到 v4 snapshot），非 P4 草稿区问题；草稿区工作正常。
3. **只读档调用草稿工具返回 JSON-RPC `-32602 Unknown tool`**（而不是结构化 `isError`）——因为该档位只暴露 3 个工具；符合预期但记录。
4. **关闭 Draft 权限也撤销当前会话**（404 -32600），与 UI 提示“权限已变更，需要重新连接”一致。
5. **VM 启动渲染怪癖**：`explorer.exe` 启动后窗口 UIA 已完整但画面短暂空白，首次点击/激活后正常绘制；属 clone 环境启动现象，不计产品失败。

**未测项（本任务未要求 / 未执行）：**

- 官方/第三方 MCP SDK 客户端互操作（仍仅本项目自定义 PowerShell HTTP 客户端）。
- 损坏草稿、离线、截断、轮询期间滚动位置、ContentDialog ESC/焦点恢复细节、Dark/High Contrast/DPI 缩放、英文界面下的 P4 文案（本轮 P4 流程在恢复后的中文界面执行；英文 P1 已截图）。
- 隐藏到托盘自动停止 MCP / 草稿权限在托盘停止后的表现（P1 已测隐藏停 MCP；本轮只测显式关闭 MCP 与重启）。
- 多实例并发写草稿的跨进程锁（运行时设计已知限制）。
- 草稿预览与 P3 原生模板的视觉 parity（当前为示意级只读预览，符合 P4 范围）。

## 9. 复现入口

- 发布：`dotnet publish src/app-v3/WinControlBar.App.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o .runtime/app-v3-publish`，随后用 `artifacts/build/WinControlBar.Hook-v4-p3-final.dll` 覆盖 `WinControlBar.Hook.dll`。
- guest 探针：`C:\WCB\p4_mcp_probe.ps1 -Mode readonly|draft_on|after_off|after_restart`；UIA 助手 `C:\WCB\p4_uia.ps1`；输出 `C:\WCB\p4_out\*.json`、`C:\WCB\p4_uia_*.txt`。
- 证据文件：
  - [v4-p4-draft-e2e.json](../e2e/v4-p4-draft-e2e.json)（60,269 B，含 26 张截图 sha256 清单）
  - [test-v4-p4-live.log](../../artifacts/test-v4-p4-live.log)
  - [v4-p4-live-publish.log](../../artifacts/build/v4-p4-live-publish.log)
  - 截图：`artifacts/e2e/v4-p4-l10n-*.png`（9）、`v4-p4-mcp-*.png`、`v4-p4-controls-*.png`、`v4-p4-draft-confirm-dialog.png`、`v4-p4-after-restart-control-center.png`、`v4-p4-final-restored-zh.png` 等。
