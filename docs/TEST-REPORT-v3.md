# Renderer v3 / PLAN-v3 实施与验证记录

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
