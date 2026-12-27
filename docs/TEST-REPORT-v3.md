# Renderer v3 / PLAN-v3 实施与验证记录

> **口径更正（2026-12-27，PLAN-v4 评审）**：本报告是历史 v3/M2 实验记录，其中“投影不含内部 epoch counters”不准确（rows/tiles 仍含 layoutRev/leaseEpoch）；catalog MCP 输出当时并非白名单 DTO；183/183 等累计 checks 混合了已冻结的 Python M2/运行时测试，不能当作 PLAN-v4 P1–P4 安全或兼容验收。后续 v4 证据另记 TEST-REPORT-v4.md。

本文件只记录已经实际执行的 v3 工作；未执行项不写成通过。基线证据见 `docs/EVIDENCE-v2.md`。

## 2026-12-26 · V0 文档与评审

- 提交 `aa18e5c`：PLAN-v3 复审签收后的 DRAFT-2、ADR 0003、MCP 自定义控件 spec、v2 证据账本。
- 首轮三路评审均 REVISE；DRAFT-2 §8 修订后三路均 APPROVED WITH GATES（`docs/reviews/v3-*round2.md`）。
- ADR/spec 首轮复核：架构 3 blockers、安全 4+ blockers；针对文档修订后（栈/恢复只称待验、日志按不可信输出、唯一 BuildLaunchPlan、有状态 MCP 会话、revision 新草稿、baseSha256 测试向量、AST 不声称无网络等）两路再评为 APPROVED WITH GATES，剩余为实现前测试 gate，不是已完成承诺。

## S2（进行中）· 只接受 L1Grid 宿主并强化行事务

源码改动仅 `src/renderer-v2/Hook/hook_tap.cpp`；未修改 frozen v1，未声称 S2 全部门已过。

### 已实现

1. `ResolveV2HostOnUI` 删除普通竖向 StackPanel 优先发现分支，只接受唯一 `L1Grid` + `SlidersGroup` + 原生 Slider 锚点，校验 sgRow、宽度；失败码 `v2_l1_refused:*`。
2. 恢复记录改为强类型 `{weak element, original, written}`；插入 `RowDefinition` 使用强引用 vector（不再是下标计数/连续 RemoveAt）。
3. 卸载先预检所有存活元素仍在 L1Grid 且当前行/跨行等于插件写入值，再恢复；按每个 RowDefinition 对象 `IndexOf` 移除；异常/不匹配置 `v2_l1_tainted`，后续不再挂载，保留 conflict 日志。
4. 挂载失败回滚同样仅在父身份/当前值匹配时还原，并按对象身份移除已插入定义；冲突则 taint。
5. 原 `InsertRow` 下标计数和 `pair<weak_ref,int>` 已移除。

### 已实测

- 真实 Win11 clone，源码经 vmrun 上传到 guest `C:\WCB\wcb\src\renderer-v2\Hook\hook_tap.cpp`。
- guest MSVC 19.44 + SDK 10.0.26100.0 `/std:c++20 /utf-8 /O2 /LD /MD` 编译配置全部成功；仅有既有 winrt 头 `C4002 GetCurrentTime` warning；日志 [v3-s2-hook-msvc.log](../artifacts/build/v3-s2-hook-msvc.log)。
- candidate DLL 大小 **811,008 bytes**，SHA-256 **`9A404F76E1064ADD29F2E74F885DFA807F029E30A70586FA0FEE7FD43B01F21D`**；归档 [WinControlBar.Hook-v3-s2-candidate.dll](../artifacts/build/WinControlBar.Hook-v3-s2-candidate.dll)。未覆盖最终 v2 dist，待完整 gate 后再定版。
- clone 中停旧进程、复制 candidate 到安装位，重启真实官方 `WinControlBar.exe`；catalog 默认 hash `42fc1b1f…26119a0` 保持一致（尝试重新拷 catalog 被 ACL 拒绝，但现有安装文件 SHA 已核对正确）。
- VM 重启后宿主网络为 link-local，本次转用 vmrun guest 交互控制与截图，不影响 clone 内 loopback Hub/Provider。
- Hook 实际日志（[v3-s2-hook.log](../artifacts/e2e/v3-s2-hook.log)）：

```text
v2_catalog_loaded ... catalogVersion=2026.12.26.2 ... catalogHash=42fc1b1f...26119a0
v2 Hook catalog gate=ok
v2_bridge_started
v2_bridge_authenticated
... AdviseVisualTreeChange OK
... Subclassed ControlCenterWindow
... v2_l1_fallback_attached rows=1 insertRow=1
... v2_rows_built rows=1 hostW=358.000000 ... palette=engineering_placeholder
... v2_tiles_built count=3 ... style=neutral_placeholder
```

- 截图 [v3-s2-hardened.png](../artifacts/e2e/v3-s2-hardened.png)：真实 AeroFlyout 中 Fan duty 滑块 40%、Boost/Reset 按钮、Auto/Boost/Quiet 三个 Provider tiles 与原生 tiles/系统音量同时可见；没有旧普通 StackPanel 路径，走 hardening 后 L1Grid 分支。截图同样直观显示仍为 placeholder 字体/按钮/tile，视觉验收尚未通过。

### 尚未验证（不声明完成）

- 本次 candidate 的拖动/点击事件回归（只重新确认挂载渲染与认证）。
- 卸载恢复、退出接管恢复、原 row/span/RowDefinitions 逐项 before/after 相等截图或标签。
- 原生挂载中修改行/增删定义、第 k 项失败、weak_ref 失效、重复开合 100 次等故障注入自动测试。
- S1 原生视觉、App v3/A1、MCP/M1/M2 尚未开始生产实现。

## A1/M1 支撑（已实现并测试）· Hub 只读凭据与 App 专用投影

修改 `src/deckhub2/api.py`、`docs/API-v2.md`，新增 `tests/test_v2_app_projection.py`：

- Hub 启动生成独立 `read_token`；discovery `hub.json` 写 `readToken`，与写 `token`、bridgeToken 三者不同；日志 redact 列表包含三种秘密。
- `GET /v2/app/snapshot` 只接受 `readToken`（写 token/bridge token/无 token 均 401），非 GET 在鉴权前 405。`/v2/snapshot` 仍只写 token；publish/state 等仍只写 token。`/v2/catalog` 兼容旧 token 并接受 readToken。
- App 投影白名单根：`schemaVersion=1, seq, capturedAt UTC Z, hookConnected, catalog{available,version,hash}, leaseTtlSec, providers[{provider,title,online}], rows, tiles, truncated`；不含 token、instance、heartbeat、pending、debug 计数。
- `hookConnected` 实际取 bridge 活动连接；本次测试为 false，不把 snapshot 的 connected 当 Hook 状态。
- 紧凑 JSON 超过 256 KiB 时确定性移除尾部 tiles、再尾部 rows 并标 `truncated:true`；只读不改 Hub state。
- 已测：`tests/test_v2_app_projection.py` 3 tests（凭据/角色/405/日志脱敏、live rows/tiles 白名单/离线、截断/不变性）；与既有 `test_v2_hub.py`、`test_v2_sdk.py` 合计 **Ran 71 tests in 12.778s, OK**，日志 [test-v3-hub-regression.log](../artifacts/test-v3-hub-regression.log)、[test-v3-app-projection.log](../artifacts/test-v3-app-projection.log)。

这是 Hub 侧支撑，不是 A1 App UI 或 MCP 服务完成；App v3 构建、MCP HTTP 服务/UI、native 视觉、卸载恢复仍待实现/实测。

## S2（续）· Hook 配置坏写保留上次有效值

修改 `src/renderer-v2/Hook/config.h`、`config.cpp`、`hook_tap.cpp`：

- 新增 `TryLoadHookConfig(path, out)`：整份 JSON 必须闭合根对象且无尾随非空白；截断、缺失或不完整返回 false，不修改 out。
- Watcher 热重载先解析到临时 `HookConfig`；失败仅写 `config_reload_rejected kept_last_valid=1`，不递增 generation、不调用 `ApplyConfigOnUI`，保留上次有效 operator 配置；后续有效写入可正常恢复重载。
- 重新在 clone 中 MSVC 编译：仅既有 winrt `C4002 GetCurrentTime` warning；新 candidate **813,568 bytes**，SHA-256 `2C93B78C054F6CEBF3F392FE02FA4D378F76DF86FB64F95B805F1787191DFC24`；[DLL](../artifacts/build/WinControlBar.Hook-v3-s2b-candidate.dll)、[构建日志](../artifacts/build/v3-s2b-hook-msvc.log)。
- 真实 clone 部署该二进制（从安装位取回哈希核对一致）并重启，日志确认 authenticated、`v2_l1_fallback_attached`、rows=1、tiles=3。
- 实测：先备份 guest `config.json`，把它改成 15 字节截断 `{"enabled":true`；约 1 秒内 Hook 日志出现 `config_reload_rejected kept_last_valid=1`，没有 `Reloaded`/卸载行；打开真实 Control Center 截图仍显示 Fan duty、Boost/Reset 与 3 个 Provider tiles（[v3-s2-config-rejected.png](../artifacts/e2e/v3-s2-config-rejected.png)、[Hook log](../artifacts/e2e/v3-s2-config-rejected-hook.log)）。恢复原 config 文件（1707 bytes）后日志 `Reloaded config.json` 并重新挂载 rows=1/tiles=3，无重复（最终日志来自恢复后追加）。测试后 guest 配置已恢复有效，无 `.s2bak` 残留。
- 该实测覆盖“坏配置不回落默认、不卸载现有动态内容”。其余卸载恢复/fault injection仍待 S2 Gate；A1 ConfigService 与 App 打包见后续记录。

## A1（基础，已完成编译/单测）· 隔离 App v3 与耐久配置

- 从冻结基线复制到 `src/app-v3/`，不修改 `src/WinControlBar`。csproj 修正 ico 相对路径，只携带 `dist/wincontrolbar-hook-v2/WinControlBar.Hook.dll`（构建输出核对 SHA-256 `8c8a042b…551e86e`，811,520 bytes，不是 v1）；ARM64 在无 v2 Hook 时显式构建拒绝。
- 用本地下载到被忽略 `.runtime/dotnet` 的 .NET SDK 10.0.100 构建：`dotnet build src/app-v3/WinControlBar.App.csproj -c Release -p:Platform=x64` **0 warnings / 0 errors**；输出 `WinControlBar.exe` SHA-256 `933c8269…e9fff7`、`WinControlBar.dll` 598,016 bytes、随包 v2 Hook 811,520 bytes。日志 [v3-app-baseline.log](../artifacts/build/v3-app-baseline.log)。首次因 AppIcon 仍指旧 `..\..\WinControlBar.ico` 失败，已改为 `..\WinControlBar\WinControlBar.ico` 后重编成功；未把失败版当完成。
- `AppConfig` 新增 `v2ProviderRowsEnabled` / `v2ProviderTilesEnabled`，缺省 true；`AppConfig` 和 `CustomActionItem` 都加 `JsonExtensionData` 保留未知字段。
- `ConfigService`：可注入隔离 dataDir 供测试；损坏/空 config 不自动覆盖，优先从上一有效 `.bak` 恢复并记录 `LastLoadError`；保存写同目录临时文件、flush(true)、备份当前有效版本、原子替换并带短暂共享冲突重试；失败返回 false、记录 `LastSaveError`、保留原文件、清临时文件；`ResetDefaults` 保存失败恢复原 Current。
- 新测试工程 `tests/app-v3-config`：实际运行 **29/29 checks passed**（默认与迁移、两个新开关持久化、未知顶层和自定义按钮嵌套字段保留、坏主文件从 .bak 恢复且不覆盖证据、无备份不覆盖、备份失败回滚、100 次保存与并发读取无半 JSON/无永久占用失败）。日志 [test-v3-app-config.log](../artifacts/test-v3-app-config.log)。
- 尚未做：将 App v3 替换部署到 clone、旧页面/托盘/接管/自启/退出回归、UI 开关/状态页、真实 401/503/超时状态；本项是基础，不声称 A1 Gate 完成。

## A1/S2（进行中）· 滑条区域状态页与 Operator 可见性开关

### 实现

- App v3 新增 `Services/V2HubClient.cs`：只读 discovery `readToken` + 回环 `/v2/app/snapshot`；1.8s 超时、禁代理/重定向、响应上限、schemaVersion=1；状态区分 NoDiscovery/InvalidDiscovery/Unauthorized/Incompatible/Unavailable/Ok；不写日志、不发写 token、不代启动 Hub。
- 新增 `Views/SliderAreaPage.xaml(.cs)` 与导航项“滑条区域”：
  - 显示 Hub 只读投影状态、catalog version/full hash、独立 hookConnected、seq、leaseTtl、Provider 列表；
  - 只读 App 预览 rows/tiles（slider 以不可交互 ProgressBar 示意，明确标“App 内只读示意，不驱动真实 Control Center”）；
  - Operator 开关 `v2ProviderRowsEnabled` / `v2ProviderTilesEnabled`，保存失败时回滚 UI 开关并显示错误；
  - Loaded/Unloaded 管理 1s 定时刷新、失败 2/5/15s 退避、generation 防离开页面后更新；中英 Loc 键补齐。
- Hook config 解析新增两布尔（缺省 true）；`ApplyConfigOnUI` 更新原子可见性并仅清理/重渲染插件 rows/tiles，不退出接管、不删原生 Slider；Render 分别按开关隐藏本插件行或 overlay。
- App self-contained publish 验证：`dotnet publish -r win-x64 --self-contained true` 输出含 coreclr 与 `renderer\catalog.json`（SHA-256 `42fc1b1f…26119a0`），修复先前普通 build 缺 .NET Desktop Runtime 以及 package 初始未带 catalog 的问题。最终 publish 0 warnings/0 errors；日志 [v3-app-selfcontained.log](../artifacts/build/v3-app-selfcontained.log)。
- Hook 重新构建：candidate **814,592 bytes**，SHA-256 `416EE8F7BED8BA9453DED3D2B86862B79CFB815D622A2FA7086606E1A9BA3C58`；[DLL](../artifacts/build/WinControlBar.Hook-v3-s2c-candidate.dll)、[日志](../artifacts/build/v3-s2c-hook-msvc.log)。

### 真机 E2E（App v3 + Hub readToken + Hook candidate）

- clone 临时将官方 App 目录移到 `C:\WCB\WinControlBar.before-appv3`，部署自包含 App v3（exe SHA-256 `7a4786a2…c9fc708`、Hook `416ee8f7…63c58`）；普通 framework-dependent build 首次启动提示缺 .NET Desktop Runtime，未当作通过；改用 self-contained publish 后真实 App 启动并显示新导航项。首次 publish 未带 catalog 导致 Hook `catalog_missing` 拒绝，补 csproj 打包并核对后恢复 gate ok/auth。clone 安装位 catalog 用同二进制手动复制补齐；最终 publish 已验证自带。
- Hub 使用新 `readToken` 源码（部署 guest 的 `deckhub2/api.py`），`hook.log` 确认 catalog gate ok、bridge authenticated。
- 截图 [v3-app-slider-area-online.png](../artifacts/e2e/v3-app-slider-area-online.png)：页面真实显示 Hub 在线、catalog `2026.12.26.2` 与完整 hash、Hook 是、seq/lease、Fan v2（local.fan.v2）在线、两个开关默认开。
- 向下滚动截图 [v3-app-slider-area-preview.png](../artifacts/e2e/v3-app-slider-area-preview.png)：真实投影显示 Fan duty 40%（只读 ProgressBar）+ Boost/Reset，以及 Auto(toggle-split inactive)、Boost(action)、Quiet(toggle inactive) 三 tile 的 App 示意。
- 点击关闭 Rows 后 [v3-app-slider-area-rows-off.png](../artifacts/e2e/v3-app-slider-area-rows-off.png) 页面标题改“本机已隐藏；Hub 仍在线”；打开真实 Flyout [v3-hook-rows-hidden.png](../artifacts/e2e/v3-hook-rows-hidden.png)：Fan duty 行消失，原生音量与控件保留，Provider tiles 仍在（当前可见 Auto/Boost）。
- 再关闭 Tiles [v3-hook-rows-tiles-hidden.png](../artifacts/e2e/v3-hook-rows-tiles-hidden.png)：真实 Flyout 不再有 Provider 行/磁贴，只剩原生磁贴、原生系统音量；App 两开关均关闭，仍显示 Provider online。
- 再开启两开关后 [v3-hook-visibility-restored.png](../artifacts/e2e/v3-hook-visibility-restored.png)：真实 Flyout 恢复 Fan duty 40%、Boost/Reset、Auto/Boost tiles；guest 最终 `config.json` 两字段 true（[v3-config-restored.json](../artifacts/e2e/v3-config-restored.json)）。

### 仍未通过/新发现

- **视觉/布局缺陷**：真实 Control Center 本次可见的 Provider tile 只有 Auto 与 Boost，App/Hub 投影有 3 个（含 Quiet）。此前 v2 截图同样只见两枚；不能称“三枚均实机可见”，需在 S1/tile 矩阵诊断是宽度截断还是 row_no_room/Canvas 裁剪。当前仍是 placeholder 样式，S1 未通过。
- App 仅完成中文实机截图；英文切换、Light/Dark/HC、DPI/640 DIP、键盘/焦点、无 Hub/401/坏 JSON/timeout/503/离线/恢复等页面状态未逐项实测。
- App 旧页面/托盘/自启/退出/第二实例回归、配置保存失败 UI 实机、Hook 卸载/退出接管恢复、S2 故障注入、M1/M2 尚未完成。

## S1/tile 容量（已定位并修复静默裁剪）· 第 6 轮

### 根因

真实 Flyout 当前原生/operator 已占 7 个 3 列槽位，Provider 发布 3 个 tiles。旧布局纯函数只按 `tileExistingSlots + emitted` 算行列坐标，不检查可见高度，Plan 会生成 idx 9 → row 3,col 0（y=288，超出 288px 可见 Canvas）；legacy `BuildV2TilesOnUI` 把第三个 Quiet 建在 Canvas 外，因此 Hub/App 看到 3 个而真实 Flyout 只见 Auto/Boost。不是 Quiet 丢失或 Hub 快照缺失，是 Hook 布局静默生成越界元素。

### 修复

- `V2LayoutMetrics` 新增 `tileMaxRows`：0 表 legacy 纯几何测试 unbounded；负值 invalid_metrics；>0 为最大可见行数。
- `PlanV2Layout` 对超出可见行的 online tile 不发射，逐项写 `V2LayoutDiagnostic{code:"tile_no_room", provider:<provider>, row:<tileId>}`（tile-scoped diagnostic 复用 row 字段承载 tile id），其他 items 非致命继续。
- Hook `RenderV2ModelOnUI` 根据真实 `gvH`、测得 cellHeight/vertical pitch 计算 `floor((gvH-cellH)/pitchY+eps)+1`，钳制 1..64 注入 `tileMaxRows`。不修改原生 GridView，只停止越界 overlay。
- `tests/native/v2_layout_tests.cpp` 新增实际场景（existingSlots=7, cols=3, maxRows=3, 3 tiles → 只发 idx7/8，tile2 生成 `tile_no_room`）及满页 existingSlots=9 → 0 tiles、3 diagnostics；补齐负 tileMaxRows invalid_metrics。

### 证据

- MSVC 纯布局测试：`PASS: 2658 checks, 0 failure(s)`，[v3-layout-capacity-msvc.log](../artifacts/build/v3-layout-capacity-msvc.log)。
- Hook 重新 MSVC 构建：candidate **815,104 bytes**，SHA-256 `7B89B4980CD700AB774246AE6B4D77160F999728889E8D9C2795AFBF1E0F305D`；[v3-s3-hook-msvc.log](../artifacts/build/v3-s3-hook-msvc.log) / [candidate DLL](../artifacts/build/WinControlBar.Hook-v3-s3-candidate.dll)。
- 部署该候选到 clone，Hub readToken + App v3 正常；Hook 真实日志：

```text
v2_bridge_authenticated
v2_layout_diagnostics 12:tile_no_room;12:local.fan.v2;9:fan.quiet;
v2_l1_fallback_attached rows=1 insertRow=1
v2_tiles_built count=2 ... canvas=324x288 style=neutral_placeholder
```

即 Quiet 被明确诊断为无可见空间，不再越界构建/静默消失；截图 [v3-s3-tile-capacity.png](../artifacts/e2e/v3-s3-tile-capacity.png) 显示可见 Auto 与 Boost、Fan duty 行与原生控件；完整日志 [v3-s3-tile-capacity-hook.log](../artifacts/e2e/v3-s3-tile-capacity-hook.log)。

### 边界

- 此修复只消除越界绘制并给出可诊断容量，不把 3 个 tiles 全塞进满页；若产品要求更多可见 Provider tiles，需要 Operator 隐藏部分原生/operator tiles、分页/翻页扩展或另行设计，当前未实现。
- `tileMaxRows=0` legacy 无界仅用于旧纯函数测试；Hook 实测注入正数。S1 视觉、其它 DPI/主题/多 Provider 容量、M1/M2 仍未完成。

## M1（核心，未接 UI）· 本机 MCP 协议 / 回环 HTTP / DPAPI 秘密与只读工具骨架 · 第 7 轮

### 实现

- `src/app-v3/Mcp/McpProtocol.cs`：MCP 2025-06-18 JSON-response 子集；仅支持修订；initialize 成功签发内存 32-byte session；未收到 `notifications/initialized` 前 tools 返回 `-32002`；缺 session 400、未知/过期 404、缺/错协议头或重复 initialize 400；固定 `Mcp-Session-Id` 绑 token generation；token 轮换/档位变化清 session；token 比较用 SHA-256 + FixedTimeEquals；工具调用闭集、未知/审批类工具拒绝；字符串/数字 id 回显；错误码 -32700/-32600/-32601/-32602/-32603/-32002；内存审计环 200 条仅时间/tool/结果/耗时/不可逆 token 指纹前 8 hex。
- `src/app-v3/Mcp/LoopbackMcpServer.cs`：TcpListener 仅 `IPAddress.Loopback`；默认端口配置由调用者传入；HTTP/1.1 POST `/mcp` JSON-only；Host 仅 `127.0.0.1:port`/`localhost:port`；任何 Origin 403；重复安全头拒绝；GET/DELETE 405 Allow POST；未知路径 404；非 JSON 415；无/坏长度 411/异常；body>256KiB 413；错误 token 401 WWW-Authenticate；并发信号量 4，超过 429；输入完整读取后才分发，通知 202 空体；响应 no-store。首版工具 `wcb_status`、`wcb_catalog_describe`、`wcb_snapshot_read`；Draft 档在 M2 spec 实现前 tools 列表为空。
- `src/app-v3/Mcp/V2McpBackend.cs` + `V2HubClient.FetchCatalogAsync`：状态/快照/目录都只经 App 同一 readToken 回环投影；返回显式 JSON DTO/错误码，不返回 token/path/discovery/debug 字段；无写工具/任意 HTTP/shell。
- `src/app-v3/Mcp/McpSecretStore.cs`：直接 P/Invoke crypt32 DPAPI CurrentUser（无额外 NuGet 包），密文 envelope `{v:"1",alg:"dpapi-currentuser",blob}`；临时文件 WriteThrough + flush + 替换；缺文件/坏 JSON/base64/算法降级/篡改密文全部 fail-closed，不回落明文。
- **尚未接入 App UI 或启动入口**：当前类已编译进 App v3 程序集但没有被实例化/监听；MCP 仍默认关闭，需下一轮 UI/生命周期/实测才可称 M1 Gate 通过。

### 测试（.NET SDK 10.0.100 构建）

- App v3 `dotnet build -c Release -p:Platform=x64`：0 warnings / 0 errors；[v3-app-mcp-core.log](../artifacts/build/v3-app-mcp-core.log)。
- 新测试工程 `tests/app-v3-mcp` 真实启动 TcpListener ephemeral port + HttpClient/raw TcpClient/DPAPI：**62/62 checks passed**，[test-v3-mcp-core.log](../artifacts/test-v3-mcp-core.log)。
  - 覆盖错 token 401、initialize 协商/回支持版本、未初始化 tools 拒、ping、协议头缺失/错误、通知 202、三只读工具、id 回显、工具额外参数/approve 类拒绝、未知方法、parse error、batch、session 缺/未知/重复、token 轮换旧凭据/旧 session、换档清 session、审计无原 token。
  - HTTP 覆盖无鉴权、Origin403、init/session 返回、通知202空体、tools/list/call、GET/DELETE405、错路径404、text/plain415、超300KiB413、raw 错 Host403、重复 Authorization400、审计无原 token、Dispose 端口拒绝并可重新绑定。
  - Secret 覆盖 missing、rotate/DPAPI roundtrip、磁盘无明文、再次轮换、坏 JSON/base64/算法降级/tampered blob fail-closed。
- 测试过程中首版 HTTP header reader 会连同后续 body 一次读入本地 buffer 造成请求挂起；已改为精确读到 `\r\n\r\n` 不吞 body，再跑全绿。

### 仍未完成

- App UI 的 MCP 开关/端口/token 查看复制轮换/只读档显示/审计/会话计数；服务生命周期与托盘/退出、按需启动、默认关闭。
- 正式 MCP 客户端联调（本测试用 HttpClient/raw；不是官方 SDK）；真实 Hub+App 端到端工具调用。
- Draft 档工具、staging/manifest/审批/安装/受管运行（M2）尚未实现；当前没有任何 Agent 写文件工具。
- S1 视觉、S2 卸载/故障注入、A1 其它状态/回归仍待。

## M1（只读档已接 App UI / 真机）· MCP 页面、生命周期与 App-hosted 只读调用 · 第 8 轮

### 实现

- `McpRuntimeService`：App 启动只构造、绝不自动监听；每次启用必由本次 UI 手势；非管理员检查失败/提权时 `elevated_app_refused`；启动时只读 DPAPI secret，不存在/损坏则新轮换；端口占用显式 `port_unavailable`；关闭幂等释放端口并清 session；轮换 token 后旧 token/session 立即失效；只读/显式复制 token 与临时客户端配置；审计/工具查询。Draft 档未实现前 tools 列表为空且 UI 不暴露升档。
- App/MainWindow 接线：`App.Mcp` 静态实例；清理只执行一次并先 `Stop()` 释放监听，处理重复 Closing。
- 新 `McpPage.xaml(.cs)` + 导航“MCP 与自定义控件”+中英 Loc：
  - 默认关闭状态、端点、只读档说明；
  - 开关启用/关闭；token 默认掩码 + 指纹前8（不是 token 明文），显式“显示”才查看；剪贴板复制 token/客户端配置；轮换 token；只读三工具说明；最近审计最多24行显示（服务端内存环200）；失败 InfoBar 只显示安全代码；
  - 明确文案：Draft/自定义控件写入尚未开放、开机/`--background` 不自动启用。
- 用 self-contained publish 重新打包并部署 clone：exe SHA-256 `6a25a481…f1b7046`、App dll `ef3ba2e6…84ba3ef`、随包 Hook tile-capacity candidate `7b89b498…f305d`、catalog `42fc1b1f…26119a0`；真实运行并确认之前的 Hub/Hook/滑块区域仍正常（[v3-app-mcp-ui-publish.log](../artifacts/build/v3-app-mcp-ui-publish.log)）。

### 真机 E2E

- [v3-app-mcp-off.png](../artifacts/e2e/v3-app-mcp-off.png)：真实 App 首次进入 MCP 页默认关闭、无端点、token 隐藏、写工具不可用、按钮禁用。
- 点击唯一启用开关后 [v3-app-mcp-on.png](../artifacts/e2e/v3-app-mcp-on.png)：显示 `MCP 正在本机运行（只读档）`、Endpoint `http://127.0.0.1:47893/mcp`、token 为掩码+fingerprint、三只读工具、Draft 未开放。
- 从真实 UI 点击“复制 Token”，guest 内 PowerShell 仅于内存取剪贴板（不写文件/不回显 token）调用 App 实际监听的 MCP：

```json
{"token_length":64,"unauth_status":401,"init_status":200,"sid_length":64,
 "notify_status":202,"tools":["wcb_status","wcb_catalog_describe","wcb_snapshot_read"],
 "list_status":200,"call_status":200,"isError":false,"hub_state":"ok",
 "hookConnected":true,"level":"read_only","response_contains_token":false}
```

  归档 [v3-mcp-runtime-probe.json](../artifacts/e2e/v3-mcp-runtime-probe.json) 仅包含脱敏摘要，无 token/Authorization；剪贴板随后覆盖为空白。真实 `wcb_status` 返回当前 Hub `ok` 且 `hookConnected=true`，证明从 App 监听到真实只读投影链路已通。
- 点击关闭后 [v3-app-mcp-stopped.png](../artifacts/e2e/v3-app-mcp-stopped.png) 回默认关闭；guest TCP connect 127.0.0.1:47893 失败（`port_open=false`），端口已释放。
- 单元/回环生命周期测试扩展到 **84/84 checks passed**，含提权拒绝、默认关闭、真实 HTTP 初始化/tools/call wcb_status(no Hub safe state)、token 轮换旧会话401、配置脱敏、端口占用报错、Stop 幂等/端口重绑定、DPAPI token 重启复用；[test-v3-mcp-runtime.log](../artifacts/test-v3-mcp-runtime.log)。
- App v3 构建 0 warnings / 0 errors：[v3-app-mcp-ui.log](../artifacts/build/v3-app-mcp-ui.log)。

### 仍未完成

- 正式第三方/官方 MCP SDK 客户端互操作尚未跑；当前是真实 App HTTP + PowerShell `Invoke-WebRequest` 客户端与单元 raw/HttpClient 测试。
- 托盘显示 MCP/运行控件计数与托盘快捷停止、关闭到托盘时的运行提示、重启 App 后“曾运行”记录、轮换/错误等 UI 状态截图、英文/主题/DPI 等未全测。
- Draft 档、staging 写入工具、manifest、审批、安装、受管 Python 运行与 Job Object（M2）尚未实现，当前 Agent 不能通过 MCP 写任何文件/启动进程。
- S1 视觉/S2 故障注入等仍未完成。

## M2（仅 staging 核心，尚未接 UI/运行）· 草稿文件状态机与 Draft 工具 · 第 9 轮

### 实现

- `src/app-v3/Controls/CustomControlStore.cs`：
  - 固定槽 `manifest/provider/readme` ↔ `custom-control.json/provider.py/README.md`；create 只在 `authoring/<id>/<revision>/` 写 manifest + Python 骨架，readme 可选。
  - 冻结 `WCB.v3.draft.base.v1\0` + 小端长度/字节公式计算 baseSha；测试向量 `2dee61325537d99bc5b4c15de03af659a72c4fe0e9fbe727e9f398fc270e60ef` 已核对。
  - ID ASCII 小写正则/长度、保留设备名、尾点/空格/冒号拒绝；根目录与现有文件检查 reparse point；`EnsureRegularFile` 用 `GetFileInformationByHandle` 拒 hard link count>1。
  - 文本严格 UTF-8、按槽大小上限、拒 bidi override/C0 控制符（允许 CR/LF/TAB）/C1；写入临时文件 WriteThrough flush 后原子替换；元数据独立 `control-state.json` 原子写。
  - CAS `baseSha256` 更新；写后回 draft 并清 validation；manifest 校验闭集、重复 key、schema/id/name/description/icon glyph/entrypoint/sdkApi/required templates≥1≤16/primitives≥1≤32、provider 存在；不合法进 `changes_requested` 且不能 request_review；合规后 request_review → `ready_for_review`，之后编辑回 draft 重新验证。
  - **未执行生成的 Provider/Python 代码**；AST 语法检查未实现，validate 明确返回 `syntaxCheck:"not_run_no_runtime"`。无审批/安装/受管运行/删除/升档功能。
- `McpProtocol` Draft 档工具表增加 6 个：`custom_control_list/read/create/update_file/validate/request_review`，仍无 approve/install/launch/stop/delete/execute；read-only 模式仍只有 3 个 wcb_* 只读工具；wcb_* 继续拒绝任何 arguments。
- `V2McpReadBackend` 可选接 `CustomControlStore`，Draft 调用只做 staging；未配置 store 返回 `control_store_not_configured`；控制异常映射 tool `isError:true` 的 code，不泄露路径/栈/原文。
- **尚未接线**：App 运行时仍用只读 engine，没有把 Draft 档暴露给 UI，也没有创建正式 staging root/自定义控件审批列表；Agent 目前通过实际 App MCP 只能读、不能写草稿。

### 测试

- App v3 编译 0 warnings / 0 errors：[v3-app-controls-staging.log](../artifacts/build/v3-app-controls-staging.log)。
- 扩展 `tests/app-v3-mcp`：**119/119 checks passed**，[test-v3-controls-staging.log](../artifacts/test-v3-controls-staging.log)。新增覆盖冻结向量、非法/保留 ID、重复 draft 拒绝、固定文件名/base读、CAS stale/更新清 validation、readme 加入、manifest 正常与未知字段失败、未验证不能 request_review、review后编辑回 draft 并需重验，以及通过真实协议 engine tools/list（9 tools 只读+草稿）和 tools/call 完成 create→update→validate→request_review，approve 名被 -32602 拒绝；原 84 项 MCP/运行时测试保持通过。

### 未完成 / 风险

- 无 AST 检查，无真正受管 Python 运行、approvalRecord、安装内容寻址副本、launcher、Job Object、日志/环境白名单。
- UI 审批/拒绝/运行/停止/卸载、Draft 档显式升档授权、staging root 接线尚未实现。
- 安全边界：已实现路径/配额/CAS/状态核心和测试，但未完成真实 junction/symlink/硬链接/并发/磁盘篡改全套攻防；未达到 M2 Gate，不能对外宣称可安装自定义控件。
- M1 托盘计数、正式 MCP SDK 联调、S1/S2 仍未完成。

## M2（staging 档已接运行时/UI，不含审批运行）· 显式草稿写入开关 · 第 10 轮

- `McpRuntimeService` 构造默认只读、App 每次启动不升档；Start 初始化真实 staging root `%LOCALAPPDATA%\WinControlBarDeck\authoring` 与 App 私有 stateDir，并以带 `CustomControlStore` 的只读后端创建 engine。
- `SetDraftWritesEnabled(bool)` 仅在服务运行且 store 可用时有效；显式升 Draft 后 tools 从 3 变 9（+6 staging 工具），engine 清空全部 session；降回只读同样清 session；Stop/重启后必回只读。不会因 token 轮换把只读升为 Draft。无 approve/install/launch 任何入口。
- `McpPage` 增加显式开关“允许 Agent 写入 staging 草稿”：MCP 未运行时禁用；开启后显示 Draft 档说明，仍提示无安装/运行权限；停止/重启恢复关闭。默认仍只读。
- 测试：`tests/app-v3-mcp` 扩至 **128/128 checks passed**，[test-v3-controls-wired.log](../artifacts/test-v3-controls-wired.log)；App v3 构建 0 warnings/0 errors，[v3-app-controls-wired.log](../artifacts/build/v3-app-controls-wired.log)。
  - 新增：运行中显式升 Draft 成功、停止/提权实例不能升档、3→9 工具且无 approve/launch、真实 HTTP Draft session `custom_control_create` 成功仅写注入的临时 authoring 根、未知 `custom_control_approve` 被拒、显式降档后回 3 工具、Stop 后重启回只读即使之前曾升档。
- **未在 clone 重新部署此最新构建**：第 8 轮的实机截图/探针仍是上一 UI 构建（只有只读）；Draft 开关的实机截图与真实 Agent 草稿调用待补。原 119 项 storage 测试和 84 项前序测试语义保留并扩到128。
- 仍未实现：AST 语法检查、审批记录、安装副本、受管 Python/Job Object、运行/停止/卸载 UI；当前 Draft 仅允许写 staging 草稿和请求审核，不能安装或执行。M2 Gate 未关闭。

## S1（原生测量，不改 UI）· 只读实时树探针 · 第 11 轮

- 在 `hook_tap.cpp` 添加仅诊断开关触发的只读 native probe（环境变量 `WCB_V2_NATIVE_PROBE=1` 或测试文件 `C:\\WCB\\native_probe.flag`），遍历真实 `RootGridView` 前 4 项并记录 ActualWidth/Height、Margin/Padding、BorderThickness、FontSize/Weight、SolidColorBrush 颜色/透明度和 Border CornerRadius；正常发布无 env/flag 时不输出不修改视觉树。
- 在 clone 真实 Control Center 实测得到 [v3-s1-native-probe.log](../artifacts/e2e/v3-s1-native-probe.log)（56 条 probe）：
  - `GridViewItem`：96×88 DIP，Margin `6,4,6,4`，Padding 0，BorderThickness 0，字体 14/400。
  - 内部 `ListViewItemPresenter`/`Border`/`ContentControl`：96×88，内部 Border radius 0（视觉圆角由 presenter/template 决定，不能从该 Border 属性推断）。
  - `PaginatedToggleButton`：96×48，Padding 0，BorderThickness 1，实际主题 `theme=1`；背景透明 `179:255,255,255`，前景 `228:0,0,0`；普通 Button 96×24 同类边框/透明背景。
  - 这证明现 placeholder 的 visual token/尺寸并非原生：native tile slot 是 96×88 + 6/4 margin，native segmented button 高 48、不是当前粗边框灰底模板。
- 编译成功，探针候选 [WinControlBar.Hook-v3-s1probe.dll](../artifacts/build/WinControlBar.Hook-v3-s1probe.dll)（828,416 bytes，SHA-256 `F53C4028893B6BB689441507042EE96575B2E907DA6D9488EDD77CDC408AEEE4`），clone 实测通过。
- **本轮只采集，不冒充视觉修复**：placeholder 视觉仍未改成原生，CornerRadius 和字体实际渲染还需进一步模板/视觉采样；S1 Gate 未通过。

## S1（首版实测视觉，未关闭 Gate）· Provider tile 采用原生测量色板 · 第 12 轮

- `MakeV2TileVisual` Light 改为测量得到的 native 控件 tokens：normalBg `ARGB(0xB3,255,255,255)`、normalFg `ARGB(0xE4,0,0,0)`；active/背景/边框改为中性色，不再使用早期自创蓝色 active 和低透明灰底；圆角 6→4（WinUI 常用圆角，仍未从 presenter 精确测得）。Dark 保留原保守 fallback，未声称对齐。`v2_tiles_built ... style=native_probe_measured_v1`。
- clone 真实渲染 MSVC 构建成功 [v3-s1-visual-msvc.log](../artifacts/build/v3-s1-visual-msvc.log)；部署重跑日志 `v2_tiles_built count=2 theme=1 canvas=324x288 style=native_probe_measured_v1`，见 [v3-s1-native-visual-hook.log](../artifacts/e2e/v3-s1-native-visual-hook.log)。
- 实机截图 [v3-s1-native-visual.png](../artifacts/e2e/v3-s1-native-visual.png)：Provider Auto/Boost 不再是明显灰底占位块，呈原生相近白底细边、圆角、图标+标题布局；两枚可见 tile 与原生其余控件协调明显改善，Fan duty 仍在 tile 上方。
- 候选归档 [WinControlBar.Hook-v3-s1-visual.dll](../artifacts/build/WinControlBar.Hook-v3-s1-visual.dll)：828,416 bytes，SHA-256 `266295A21C8CC823D737C81C85FF802FF0A36C1FEBD6EA6E54A503CD6FA54A74`。
- **S1 未完成**：active/pressed/hover/focus、disabled、半选 Split、dark/HC、DPI/字体缩放、精确圆角/边框与源生模板仍未经全量测量/截图；视觉采样的 activeBg/边框为推断而非实测，不能标 S1 Gate 通过。M2 审批运行、M1 托盘/正式 SDK、S2 恢复故障矩阵仍待。

## M2（审批记录/安装副本核心，未接 UI、不执行）· 第 13 轮

- `CustomControlStore` 新增：从 `ready_for_review + validationOk` 读取固定槽到内存快照 `ControlApprovalCandidate`，重算 baseSha；`MarkInstalled` 清活动 draft、记录 installedRevision/base，旧 revision 保留，同 id 可再 `create` 下一 revision。
- `ControlInstaller`：
  - 提权回调拒绝 `elevated_refused`；验证 runtime/launcher 文件绝对路径、非 reparse、SHA256 一致，SDK payload 目录确定性 SHA256（`WCB.v3.sdk.payload.v1`）一致、Api=2。
  - 复制的是已校验的 staging 内存字节快照，不是再次打开 Agent 可写 staging；逐文件 WriteThrough + 重新 SHA 校验；先写 `.tmp-*` 后 rename 为内容寻址目录 `installed/<id>/<revision>-<baseSha>/`。
  - 生成唯一构造的 `BuildLaunchPlan`：runtime、`-I -B -X utf8 -u`、launcher、`--sdk/--control/--revision-dir/--entry/--hub-file`；保存 argv、cwd、文件/SHA、manifest SHA、launcher/payload/runtime SHA 的 App 私有 `approval-store.json`（原子写）。
  - `VerifyInstalled` 重算 runtime/SDK/launcher/安装文件哈希与文件集合，重建 argv 比较；漂移/篡改拒绝。
- **未做**：真实 Python runtime 探测/版本约束、真正 SDK payload/launcher 文件、进程启动/Job Object/内存 CPU 限额/环境白名单/Stop/日志、UI 审批与运行按钮。`ControlInstaller` 已编译进 App 程序集但未接线，无人能经 UI/MCP 批准或启动；Draft 工具仍无 approve/install。
- **安全边界**：reparse 检查只针对目标目录自身及其安装/SDK 子项，不逐级拒绝系统祖先（测试机 `C:\Users` 本身为 reparse）；同用户恶意代码可改审批记录/安装文件仍属 spec 已知风险。审批/安装状态不自动运行。

### 测试

- App v3 构建 0 warnings / 0 errors：[v3-app-approval-install.log](../artifacts/build/v3-app-approval-install.log)。
- `tests/app-v3-mcp` **144/144 checks passed**：[test-v3-approval-install.log](../artifacts/test-v3-approval-install.log)。新增 16 项用 scratch fake runtime/launcher/SDK 文件验证：提权拒绝、批准生成内容寻址记录/argv/hashes、固定文件复制、draft 安装后失效、同 id 新 revision 保留旧安装、记录持久化、完好验证、安装文件篡改拒绝、批准后改 staging 不影响安装副本、runtime 漂移拒绝、SDK SHA 错拒绝、argv 篡改拒绝；原有 128 项保持通过。fixture 不代表真实 Python 探测或真实运行 E2E。

## M2（Runtime 探测与只读 SDK payload/launcher，未接 UI/受管启动）· 第 14 轮

- 新增 `ControlRuntimeProbe`：仅接受绝对路径真实 `python.exe`，拒目录/缺失/reparse/`py.exe`/`WindowsApps` Store 占位；`UseShellExecute=false`、固定 `-I -B -c` 内置无草稿脚本、空白白名单环境（SystemRoot/WINDIR/PATH System32）、stdin 关闭、stdout/stderr 各自并发有界读取（4KiB 字符）、5s 超时 `Kill(entireProcessTree:true)`；要求 CPython >=3.10、返回的 sys.executable 与选中路径一致；返回路径/版本/二进制 SHA256。超时/输出溢出/退出非零/非 JSON/非 CPython 均明确错误码。**没有 Job Object/内存 CPU 硬限或网络隔离**，spec 的 AST 子进程同样待接。
- 新增 App 随包只读 payload `src/app-v3/controls-sdk/`：8 个纯 Python `wcb` v1/v2 文件（来自 src/sdk，不含 pycache）+ manifest.json（api2/payloadVersion3.0.0/sdkVersion2.0.0）；`controls-launcher.py` 为独立 launcher。csproj 以 `controls/sdk/**` 与 `controls/launcher.py` 放入 build/publish（已核实 build 输出两份存在）。
- Launcher：`-I` 下显式把只读 payload 插入 sys.path[0]、安装 revisionDir sys.path[1]；只接受 `provider.py`，设置 WCB_CONTROL_ID/REVISION_DIR/HUB_FILE，chdir 到安装目录并 `runpy.run_path` 执行入口。未接受任意额外参数/shell；不是沙箱，同用户 Python 可读同用户数据。

### 测试

- App v3 编译 0 warnings / 0 errors：[v3-app-runtime-probe.log](../artifacts/build/v3-app-runtime-probe.log)。
- `tests/app-v3-mcp` **155/155 checks passed**：[test-v3-runtime-probe.log](../artifacts/test-v3-runtime-probe.log)。
  - 真实 CPython 3.14（uv 解压的真实 python.exe，非 `.local\bin` shim）Probe 通过并给版本/路径/SHA；null 相对路径拒绝、fake `python.exe` 拒绝。测试中 uv shim 执行失败说明 shim 不应作为选中 runtime；生产选择与 UI 仍待接。
  - 从 BuildLaunchPlan 真实启动 `-I -B -X utf8 -u` launcher：退出 0，安装 provider 成功 `from wcb.v2 import Hub`，输出 JSON 证明 sys.path payload、control id、cwd、hub file 正确传入；之前测试发现把 argv[0] runtime 重复传入会报错，已按 `FileName=argv[0] + ArgumentList=argv.Skip(1)` 校正。155 项包含原 staging/approval/MCP 全部继续通过。
- **未接线**：设置 UI 文件选择器、RuntimeProbe 选后会话绑定、审批 UI、受管启动/Job Object/Stop/日志/环境完整白名单、运行状态均未实现；无人可 ApproveAndInstall 或启动控件。Launcher 单独被执行验证不等同受管进程管理或真实 Hub 控件的 E2E。
- 安全边界：probe 输出/错误只返回固定 code；第三方代码运行仍须单独审批；当前无受管内存/CPU 硬限和网络隔离；同用户风险不宣称防住。

## M2（受管子进程核心，仍未接 UI）· 第 15 轮

- 新增 `ManagedControlRuntime.cs`：
  - `ControlProcessLauncher.Start` 再次检查提权/`VerifyInstalled`/argv/runtime/cwd；每次创建 App 私有 run dir/temp，日志 `control.log`。
  - `CreateProcessW` + `CREATE_SUSPENDED | CREATE_UNICODE_ENVIRONMENT | CREATE_NO_WINDOW`，stdin=NUL，stdout/stderr 独立继承管道；空白白名单环境仅 SystemRoot/WINDIR/PATH(System32)/TEMP/TMP(private)/WCB_V2_HUB_FILE/PYTHONIOENCODING；不继承父环境或 token。
  - `CreateJobObject` + ExtendedLimit：`KILL_ON_JOB_CLOSE`、ProcessMemory 256MiB、JobMemory 512MiB；创建进程后 Assign 成功才 ResumeThread，失败清理句柄/终止。API 无 shell，argv 逐项按 Windows 引号规则构造。
  - stdout/stderr 双并发泵，单行/块截断 2048 chars，去 ANSI 及控制符；内存环最多 200 行；滚动文件 256KiB active，超限移 `.old`，再次超限替换旧文件（实际最多 active+old 两份，不宣称无限历史）。
  - StopAsync：写 per-run `stop.requested` 协作提示，等最多 2s，再 TerminateJobObject，再等最多 3s，总共≤5s；操作者主动停标记 Stopped。Dispose 终止 job/closes handles。异常退出保存 exit code、状态 Failed，不自动重启。
- **未接线**：无审批/启动/停止 UI，无运行记录/runs.json/托盘/卸载；MCP 仍无 approve/run/stop 工具；当前用户无法通过 App 启动生成控件。第三方代码信任警告/退出状态 UI 等后续。
- **未覆盖/风险**：未实测 App 强杀/崩溃后 job 自动回收（仅在进程内 Stop 验证）、内存上限超限、日志洪泛/滚动、并发启动/卸载运行中、真实 Hub 上线 provider 接收 events；未捕获全部继承句柄（按 CreateProcess bInheritHandles=true + 管道默认非继承，未用 PROC_THREAD_ATTRIBUTE_HANDLE_LIST 严格限定）；未做 CPU 时间硬限；网络无隔离，同用户密钥仍可被第三方读取。AST 校验仍未实现。

### 测试

- App v3 编译 0 warnings/0 errors：[v3-app-managed-runtime.log](../artifacts/build/v3-app-managed-runtime.log)。
- `tests/app-v3-mcp` **168/168 checks passed**：[test-v3-managed-runtime.log](../artifacts/test-v3-managed-runtime.log)。
  - 以真实 CPython + 实际 `wcb.v2` payload/launcher + 完整 create→update→validate→request_review→ApproveAndInstall 创建受管记录，实际 CreateProcess 挂起→Job 分配→恢复执行。
  - provider 输出环境 JSON 后 exit 7：状态 Failed/exitCode7，无自动重启；日志含白名单 WCB_V2_HUB_FILE/TEMP，不含父进程哨兵 `WCB_TEST_SECRET_TOKEN`/值；cwd 为内容寻址安装目录。
  - provider 启动 grandchild sleep60：日志泵得到 grandchild pid；StopAsync <5s，状态 Stopped，grandchild 经 job 终止；提权 launcher 拒绝启动。
- 修正测试发现的 Stop 后状态被非零终止码覆盖为 Failed，操作者主动 Stop 明确置 Stopped。原 155 项继续通过。

## M2（会话协调 Service，仍未接 UI）· 第 16 轮

- 新增 `CustomControlRuntimeService`，将定制目录授权的 Store、Approval/Installer、ProcessLauncher 为一个 App 级服务：
  - 注入可选 authoring/state/installed/hub/payload/launcher/run roots 供测试；正式默认使用 `%LOCALAPPDATA%\WinControlBarDeck\authoring`、`custom-controls`、`v2\hub.json`、App `controls\sdk`、`controls\launcher.py`、`%LOCALAPPDATA%\WinControlBar\v3\runs`。
  - Runtime 只在本 App 会话显式 `SelectRuntimeAsync` 后生效（调用 Probe），无持久自动选择。
  - `Approve` 仅 Medium 且已选 runtime，无运行实例时调用 Installer，绑定当前 runtime 与随包 SDK/launcher SHA。
  - `Start` 仅 Medium、已选 runtime、同一 id 无 Running 实例、存在 approval 且记录 runtime 路径/SHA 与当前选中的相等；否则 `runtime_not_selected`/`already_running`/`approval_missing`/`runtime_changed_reapproval_required` 等。
  - 启动记录按 id 保留最后进程以读取状态/log/exit；StopAsync 调用受管 Stop；Shutdown 停止并 Dispose 所有实例。
  - 改选不同 runtime 后旧 approval 启动被拒，要求重新审批。
- App 构造 `App.Controls` 并 MainWindow 退出清理先 `Shutdown()` 后停 MCP；仍没有页面调用 Select/Approve/Start/Stop，实际 UI 无人可操作，MCP 也无批准/运行工具。
- 尚未实现：审批/运行页、Runtime 文件选择器、警告文案/批准与启动分离按钮、runs.json 持久化、卸载/运行中拒卸载、日志查看 UI、托盘状态。
- 边界：服务不自动运行任何控件；启动前仍验证安装/runtime/SDK/launcher SHA；runtime 切换仅使选中旧 runtime 的启动失败，不删除旧审批副本；同用户篡改风险如 spec。

### 测试

- App v3 编译 0 warnings/0 errors：[v3-app-control-service.log](../artifacts/build/v3-app-control-service.log)。
- `tests/app-v3-mcp` **179/179 checks passed**：[test-v3-control-service.log](../artifacts/test-v3-control-service.log)。
  - 未选 runtime 时 Approve `runtime_not_selected`；无效 runtime probe fail closed；真实 CPython 选择成功；提权实例 Approve/Start 都 `elevated_refused`。
  - 正常选中 runtime → Approve 安装→ Start 启动真实 Python provider 输出 SERVICE_PROVIDER_OK→正常退出0→状态 Stopped/日志捕获。
  - 同 id 运行中二次 Start `already_running`；切到另一真实 CPython 后旧 approval Start `runtime_changed_reapproval_required`；未知 id Stop 无异常。
  - 之前 staging/install/probe/managed 168 项全部保持通过。

## M2（审批/运行页面首版接线与实机空态）· 第 17 轮

- 新增 `Views/CustomControlsPage.xaml(.cs)` 与导航“已批准的控件”（中英 Loc）：
  - 常驻警告明确“以当前 Windows 用户权限运行生成的 Python 代码；不是沙箱，代码可访问个人文件、凭据/密钥并联网”；提权时 Warning InfoBar 与 Approve/Start 禁用。
  - Runtime 会话卡片：显示 `AbsolutePath/Version/SHA`；`FileOpenPicker` 仅 `.exe`，经 `InitializeWithWindow` 绑定窗口；选择后调 `SelectRuntimeAsync`，坏路径错误 InfoBar。
  - 草稿/待审卡片：显示 id/revision/state/三槽文件大小+SHA/baseSha/validation/syntaxCheck；只有 `ready_for_review` 显示独立“批准并安装（不会启动）”按钮，调用 service Approve。
  - 已安装卡片：显示 runtime 路径/版本/SHA、完整 argv、cwd、launcher/payload SHA、安装文件大小/SHA；独立“启动（普通用户代码）/停止”按钮（非默认焦点）；显示真实受管进程状态/PID/exit，不可信第三方日志提示及最近 40 行脱敏/截断内存尾部。
  - StateChanged 合并重建列表；500ms timer 只刷新运行状态/日志，不抢焦点或重建按钮。
- App/MainWindow 已引用新页面；Service 已接 Runtime select/Approve/Start/Stop。仍不能通过 MCP approve/run；无卸载、runs.json、托盘点、错误态/提权实机、完整批准/启动 UI 点击截图待补。
- self-contained 重新 publish 并部署 clone，实测新 App exe SHA `636c6961…41d4dd`、dll `c0a134c8…82230`、随包 Hook `266295a2…54a74`、catalog `42fc1b1f…6119a0`；`controls\sdk\wcb\v2\__init__.py` 与 `controls\launcher.py` 均随 publish 输出。
- 真机截图 [v3-controls-ui-empty.png](../artifacts/e2e/v3-controls-ui-empty.png)：实际 WinUI 页面显示常驻第三方代码警告、未选 runtime/空草稿/空安装卡片、独立选择按钮；页面无崩溃；Hub/Hook 与真实 Control Center 仍正常。**本轮未在真机做文件选择器选 runtime/批准/启动点击**，这些由 179 项自动化实际 CPython 服务测试覆盖服务逻辑，UI 点击仍需后续验证。
- 构建 0 warnings/0 errors：[v3-app-controls-ui.log](../artifacts/build/v3-app-controls-ui.log)、[v3-app-controls-ui-publish.log](../artifacts/build/v3-app-controls-ui-publish.log)。

## M2（runs.json 历史与卸载核心/UI，新构建未重新部署 clone）· 第 18 轮

- `CustomControlRuntimeService` 新增：
  - App 私有 `state/runs.json`（原子写）：Start 记录 id/pid/state running/startedAt；进程退出更新 state stopped/failed、exitCode/exitedAt；Stop 更新；重开 App 可显示上次运行状态但**不自动重启/不恢复选中 runtime/进程句柄**。加载时发现上次仍为 running/starting 的残留记录改 `failed + app_exit_unknown`（该分支尚未单测，仅代码路径）。
  - `GetRun/Runs` 返回副本；`Uninstall(id,out error)` 拒绝提权与 Starting/Running，调用 Installer 删除该 id 全部已安装目录与 approval 记录、store ForgetInstalled、移除进程/run 记录；无运行中拒卸载 UI 按钮。
  - `ControlInstaller.Uninstall` 删除内容寻址目录和 approval；`CustomControlStore.ForgetInstalled` 移除已安装状态记录（无活动 draft 时），不删除 staging 草稿。
- `CustomControlsPage` 已装卡片新增“卸载”按钮并显示持久化 run 状态/exit/error；构建通过但**尚未重新 publish/deploy clone**（clone 当前为第17轮页面，没有卸载按钮）。仍无真机点击完整批准/启动/卸载流程、无托盘入口、无卸载确认对话框。
- 风险/未完成：安装目录文件未设置只读 ACL（普通同用户可改，校验能检测漂移）；卸载删除失败错误映射；runs.json 不含日志尾部持久副本（日志仍在 run 目录 control.log）；App 崩溃期间写 runs 仍 running 的恢复未实测；不自动重试/重启。

### 测试

- App v3 编译 0 warnings/0 errors：[v3-app-runs-uninstall.log](../artifacts/build/v3-app-runs-uninstall.log)。
- `tests/app-v3-mcp` **183/183 checks passed**：[test-v3-runs-uninstall.log](../artifacts/test-v3-runs-uninstall.log)。
  - 运行中 Uninstall 返回 `control_running`；正常退出后 run 记录 state=stopped/exit0/exitedAt 非空。
  - 重新构造 service（同一 state 目录）能读回 stopped 历史，同时 SelectedRuntime 为空、无活动进程引用，证明重开不自动启动。
  - 停止后 Uninstall 成功：approval 记录、run 记录、已安装内容寻址目录均删除。
  - 测试发现并修复 runs.json 序列化为数组却按字典读取导致重开丢历史；改回稳定 id→record 映射后 183 全绿。
