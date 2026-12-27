# PLAN-v4 实施与验证记录

本文件只记录实际执行的 v4 工作；历史 v3/M2 证据仍见 `docs/TEST-REPORT-v3.md`，两者不混作当前 Gate 通过。未跑项明确列出。

## G0 — PLAN-v4 三路评审与签收

- DRAFT-1 三路评审：架构 initially BLOCKED（C1/C2/H1–H3）、UX/QA APPROVED WITH GATES（B/C/A 系列）。
- DRAFT-2 新增 §13 与 ADR 0004，修正 C1/C2/H1/H2/H3、UX B1–B3/C1–C4、QA B1–B6 及随后 4 点文字修订。
- 复审结论：
  - 架构：APPROVED WITH GATES，PLAN 层可签收；见 `docs/reviews/v4-architecture.md`。
  - UX：APPROVED WITH GATES，P1a 可冻结；见 `docs/reviews/v4-product-ux.md`。
  - QA：APPROVED WITH GATES，G0-QA 可签收；见 `docs/reviews/v4-security-qa.md`。
- 评审处置表：`docs/reviews/v4-resolution.md`。`mcp-v3.md` 已把 `custom_control_*` 标为退役并统一 64 位小写 hex；`PLAN-v3`、`custom-control-v3` 已标方向更新。
- 状态：**文档 G0 已签收；以下实现 Gate 仍按实际证据判定，G0 不替代实现验收。**

## P1a — 用户界面纠偏、冻结 M2 默认入口、MCP 基线补课（首轮）

### 已实现

1. **M2 默认不可达 / 不打包**
   - 主导航和路由移除“已批准的控件”；`CustomControlsPage` 从 App 编译与 XAML 项排除，源码保留。
   - `App` 不再构造 `CustomControlRuntimeService`；MainWindow 清理不再调用它；启动不读写 `runs.json`。
   - `McpRuntimeService` 不再构造 `CustomControlStore`/Installer；删除可达的 `SetDraftWritesEnabled` 升档 API；Engine 始终只读。
   - App csproj 移除 `controls-launcher.py` 与 `controls-sdk/**` 的 build/publish 内容；干净 publish 输出无 `controls` 目录。
   - `McpProtocol.ListTools` 只返回 `wcb_status/wcb_catalog_describe/wcb_snapshot_read` 三个工具；Draft 枚举不再增加旧 Python 工具；旧 `custom_control_*` 调用 `-32602 unknown_tool`。

2. **App 页面向用户重写**
   - **控件组**（导航“控件组”/“Controls”）：去掉 Hub/Catalog/哈希/seq/TTL/Hook/Provider 协议卡；有数据时按 provider 聚合卡片（可读标题 + 在线/离线 + 行/tile 外观预览）。预览 `IsHitTestVisible=false`、无焦点/点击反馈，并常驻“仅预览，不会更改设备；外观为示意，不代表最终原生效果”。加载/无法加载/重试/空态/离线/截断有用户文案；只在数据签名变化时重建，避免每秒闪动。P1a 不做每组显隐假开关。
   - **连接 Agent**（导航/标题“连接 Agent”/“Connect Agent”）：首屏只有“开启 MCP”一个开关；权限固定“仅可读取”，没有可关闭“只读/写入草稿”假开关；连接配置区直接展示 MCP JSON，默认密钥掩码，操作是“显示密钥 / 复制含密钥的配置 / 重新生成密钥”普通按钮，无指纹/工具英文列表/审计。关闭 MCP 不显示配置，提示先开启。轮换有确认对话框（说明当前连接会断开）。错误提示为可读原因，不显示内部代码。
   - **设置 → 高级与诊断**：折叠 Expander，唯一技术诊断落点；展开后显示 Hub/状态、Catalog version/hash、HookConnected/seq/TTL、Provider/Row/Tile 数量、MCP endpoint/level/tools、错误码、最近 30 条技术审计（工具/结果/耗时/fp）；旧版 Provider 行/tile 显隐两开关迁此处。overview、系统卡片、自定义按钮未改。
   - **隐藏到托盘停止 MCP**：主窗口关闭仅隐藏到托盘时 `App.Mcp.Stop()`；再显示需显式重新开启。MCP 页脚明确“隐藏到托盘或重启 App 后自动关闭”。

3. **MCP 基线补课**
   - 三个只读工具返回真实闭集 `inputSchema`（`type:object, properties:{}, additionalProperties:false`）；wcb 未知 arguments `-32602`；旧 Python 草稿工具未列出且不可调用。
   - `wcb_catalog_describe` 改显式白名单 DTO：schemaVersion/catalogVersion/catalogHash/primitives[{id,kernel,length 白名单}]/templates[{id,kind,row/allowed/limits 白名单}]/truncated；丢弃未知/行为字段（如 secretPath/xaml/evil）。
   - `wcb_snapshot_read` 改显式 DTO，剔除 `layoutRev/leaseEpoch`、instance/heartbeat；行/列/提供者/尾部项确定性裁剪到 ≤64 KiB 并置 truncated；不修改 Hub。
   - Loopback 拒绝 query/fragment（400）、错误/缺失 Accept 不包含 application/json 与 text/event-stream（406）、Origin 403、错 Host 403、重复安全头 400、超大 body 413、GET 405；新增最大连接 64；失败鉴权 10s 内 20 次后第21次 429；stop/轮换撤销 session，在途调用提交前复验 generation。
   - 配置 JSON 用 JsonNode/JsonSerializer 生成，URL 仅 `http://127.0.0.1:<port>/mcp`；显式复制含真实密钥，掩码预览显示圆点且不含真实 key；token 64 位小写 hex；DPAPI envelope 仍 fail-closed。

### 已执行验证

- **App 构建**：0 warnings / 0 errors，[v4-p1a-app.log](../artifacts/build/v4-p1a-app.log)、[v4-p1-publish.log](../artifacts/build/v4-p1-publish.log)。
- **新 v4 P1 MCP 基线测试**（替换旧的混合 M2 为主的测试程序）：**53/53 checks passed**，[test-v4-p1-mcp.log](../artifacts/test-v4-p1-mcp.log)。覆盖：
  - initialize/session、3 tools 恰好为 wcb_*、real inputSchema、旧 7 个 custom_control_* 名称全部 unknown_tool、额外参数拒绝、轮换清 token/session、审计无 token。
  - 超大 snapshot DTO ≤64 KiB+truncated、无内部计数；catalog 白名单丢 secret/evil/xaml/unknown。
  - HTTP 406 Accept、query400、Origin403、Host403、body413、GET405、dispose/rebind、20×401 后 429。
  - DPAPI 文件无明文、JSON 可解析端点/header、掩码无真实 key、运行时启动只读三工具、无 SetDraftWritesEnabled API、轮换/重启只读、提权拒绝。
- **legacy v2 回归**：`python -m unittest tests.test_v2_hub tests.test_v2_sdk tests.test_v2_app_projection` → **Ran 71 tests OK**，[test-v4-p1-legacy-v2.log](../artifacts/test-v4-p1-legacy-v2.log)。
- **干净 self-contained publish + clone 部署**（最终构建）：
  - exe SHA-256 `D7514AD99F5518D3FB1B35EF4957F7C86ADF6E6D52F04C7805C082FB4AC5330D`
  - App DLL SHA-256 `F112539C52C6C4E9B0CA24A05D648B78A4E3E9436F8D41C8D80628DD1B392990`
  - Hook SHA-256 `266295A21C8CC823D737C81C85FF802FF0A36C1FEBD6EA6E54A503CD6FA54A74`
  - catalog SHA-256 `42fc1b1fba4dbad7e41a3bb2b90a67c952de2f03ac0558fe7f0b3a46926119a0`
  - 发布目录与 guest `C:\Program Files\WinControlBar\controls` 均不存在；见 [v4-p1-mcp-probe.json](../artifacts/e2e/v4-p1-mcp-probe.json) `old_python_controls_dir:false`。
- **真机 UI 截图（Windows 11 clone，中文 Light，尺寸1476×932）**：
  - [v4-p1-overview.png](../artifacts/e2e/v4-p1-overview.png)：总览保持原样，主导航只剩控件组/连接 Agent，无“已批准的控件”；真实 CC 仍连接。
  - [v4-p1-controls-with-data.png](../artifacts/e2e/v4-p1-controls-with-data.png)：真实 Fan v2 Provider 聚合成一张卡片，含 Fan duty 行与三枚 tile；只有用户语言与“仅预览”脚注，无内部字段。
  - [v4-p1-mcp-off.png](../artifacts/e2e/v4-p1-mcp-off.png)：默认关闭、仅可读取、连接配置隐藏。
  - [v4-p1-mcp-on.png](../artifacts/e2e/v4-p1-mcp-on.png)：开启后显示可复制 MCP JSON，密钥掩码，三普通按钮，无工具列表/审计/指纹。
  - [v4-p1-advanced-diagnostics.png](../artifacts/e2e/v4-p1-advanced-diagnostics.png)：设置→高级与诊断展开后的技术状态/审计/旧显示兼容开关，与主界面隔离。
  - 注：overview/控件组/MCP 三张来自构建 DLL `52417b2d…`，advanced 来自更早 `37a0956e…`（导航旧标签）；它们与最终构建的差异是页脚/导航措辞和“隐藏到托盘停止”行为，最终构建的隐藏行为另有实测；未宣称所有截图与最终 DLL 字节级对应。
- **真机 MCP**：[v4-p1-mcp-probe.json](../artifacts/e2e/v4-p1-mcp-probe.json) 仅存脱敏摘要：
  - 从真实 UI 点“复制含密钥的配置”后，PowerShell 解析剪贴板 JSON，连接 `http://127.0.0.1:47893/mcp`，initialize 200、session 64、serverName `wincontrolbar-v4`；
  - tools 恰为 wcb_status/catalog/snapshot；三条 schema properties 数量均0；legacy `custom_control_create` rejected unknown_tool；响应不含连接 key；剪贴板后覆盖空白。
- **真机隐藏即停**：[v4-p1-hide-port.log](../artifacts/e2e/v4-p1-hide-port.log)：UI 开启 MCP 后 TCP 127.0.0.1:47893 `port_open=true`；点击关闭窗口仅隐藏到托盘后 `port_open=false`（最终构建 DLL F112…）。

### P1 Gate 仍未关闭 / 未跑项

- 仅覆盖中文 Light 有数据/默认/开启；**英文、Dark、High Contrast、125%/150% DPI/640 DIP、空态、加载失败/离线/截断的实机截图未跑**。
- 真机未逐键验证：轮换确认对话框、显示密钥后离开页面恢复掩码、复制提示/剪贴板生命周期与清理；当前实现离开页面只清显示态，未实现剪贴板内容自动清除；日志/错误/崩溃 canary 扫描未系统执行。
- 官方/独立第三方 MCP SDK 客户端互操作未跑；只验证本项目自定义 PowerShell 客户端与 C# HTTP/raw 测试，不宣称所有客户端通用。
- DepAPI/secret ACL 依赖 `%LOCALAPPDATA%` 继承，第二普通用户不可读未实测；token 安全性等价口径已统一为 hex。
- 收紧的 Accept/query/session 行为只单测 + 真机 list；真实慢在途撤销、失败鉴权429真机未跑（C#单测覆盖）。
- P1b 真实原语预览、P2 v4 控件 schema/legacy适配、P3 七原语+C++/S1/S2、P4 声明式草稿与真实预览均未开始；当前显示的是 P1a 示意预览，不是 S1 通过。
- App 程序集中仍保留冻结的 M2 `Controls` 源码类型但无运行入口/发布 payload；P5 决定归档/删除。旧 `tests/app-v3-mcp` 已改为 v4 P1 测试，历史 183 项仍在 git/旧日志中；不混计。

### P1a 补丁 — 剪贴板生命周期

- `McpPage` 记录本页最后一次“复制含密钥配置”写入的完整字符串；离开页面、关闭/隐藏到托盘导致 MCP 停止、或重新生成密钥前，比较当前剪贴板文本，仅当仍等于本 App 写入值才 `Clipboard.Clear()`；若用户已复制其他内容则不覆盖。复制提示同步说明会尝试清除且剪贴板历史仍可能保留。此行为为尽力清理，仍需后续实机剪贴板历史/锁占用矩阵验证。
- 剪贴板清理补丁通过构建与 MCP 53/53 测试。

## P2（首个契约里程碑）— v4 control-model 规范与 Python 参考校验器

- 新增 [control-model-v4.md](spec/control-model-v4.md)：定义 v4 catalog/group/item/props 闭集、七个 primitiveId、五个模板槽位、字符串/数值/图标上限、标准事件形状与权威 ack 语义，未改动 legacy v2。
- 新增 `src/deckhub2/control_v4.py`（纯标准库、无 I/O/执行）：
  - 严格 UTF-8 JSON，拒重复 key、NaN/Infinity、depth>16、model>256KiB/catalog>128KiB；
  - catalog 只允许编译注册表内 primitive/template/slot 且不能放宽 required/kind；
  - group title/id/item/slot 闭集、唯一性、模板必填/额外槽位；props 按 kind 闭集；
  - 普通文本单行拒绝 C0/C1/bidi，仅 `v4.text.text` 允许 LF（仍拒 CR/TAB）；图标 PUA 白名单；严格 bool 不接受 0/1；
  - Slider 有限数/范围/step>0/量化检查；trailing mode=toggle/click 条件字段；
  - 事件闭集：click/more/toggle/commit 带 opId，change 只带 gestureId 不带 opId，toggle bool 目标值，数值有限；
  - 明确错误码（`duplicate_key/non_finite_number/too_deep/frame_too_large/unknown_field/...`）。
- 新增 `tests/test_v4_control_model.py`，覆盖 5 个模板与 7 个 primitive 的合法样例、嵌套负例、超限、NaN/Inf/重复 key、文本控制符/bidi、glyph/枚举、Slider 范围/量化、模板槽位/数量/重复、trailing 条件、事件条件形状、catalog 编译表收窄。运行：
  - `python -m unittest tests.test_v4_control_model` → **10 test methods OK**（各 test 内含多组 subTest 向量），[test-v4-control-model.log](../artifacts/test-v4-control-model.log)。
- 未完成：v4 API/catalog 读取/加载未接 Hub；legacy→v4适配未实现；C#（App）与 C++（Hook）尚未复现同一向量；pending/ack Slider outbox 状态机未实现；共享 fixture JSON 尚未抽出供三语言读取。因此 Gate P2 未通过，仅规范/Python 校验器里程碑。
