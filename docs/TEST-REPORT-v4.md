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

### P2 续 — 共享 fixture 与权威/pending 参考状态机

- 新增 `tests/fixtures/control_v4_shared.json`：完整 7 primitive/5 template catalog、6 合法 group、29 非法 group、5 合法 event、8 非法 event。Python 测试直接加载它；C#/C++ 正在按同一 fixture 实现并对照。
- Python 参考测试扩展到 11 test methods（含共享 fixture）；期间修正 fixture 两处：duplicate-slot 第二项 id 改 `duty2`，too-many-items 补到 5 项。最新日志 [test-v4-control-model.log](../artifacts/test-v4-control-model.log)。
- 新增 `src/deckhub2/control_v4_authority.py` 纯参考状态机（无 I/O）：
  - `AuthorityTracker`：按 item `stateRev` 接受/丢弃 stale/duplicate；权威 patch 带匹配 `ackOpId` 才清 pending，绝不从值相等伪造 ack；pending 与 provider `busy` 分离；toggle/commit 默认 10s 超时，超时回最后权威值且不自动重试；disabled/busy/offline/not-visible 拒事件；offline 清 pending；Button click/Split more 为无阻塞 ephemeral 请求，不阻塞 Split 主 pending；Slider 量化/边界校验；kind 变化拒绝。
  - `SliderEventLane`：同手势连续 change 合并；commit 移除本手势未发 change 并被固定保留；后续手势 change 仅排队其后、不覆盖 commit；drain 后晚到 change 不重写已发 commit。
- 新增 `tests/test_v4_control_authority.py`：**11 tests OK**，[test-v4-control-authority.log](../artifacts/test-v4-control-authority.log)。覆盖 toggle 非乐观/错 ack/匹配 ack/旧 ack、超时不重试、disabled/busy/offline/visible、Split more 独立、commit pending/量化/ack、stale patch、kind change，以及 Slider lane 合并/固定 commit/顺序 drain。
- 仍未完成：Hub/Outbox 实际代码尚未用该参考状态机；C#/C++ 校验器尚在并行实现；v4 API/catalog 加载/legacy 适配未做。Gate P2 仍未通过。

### P2 续 — C# / C++ 同源校验器与三语言共享向量

- **C# 参考实现**：`src/app-v3/Validation/ControlV4Validator.cs`（纯 BCL，无 WinUI 依赖）+ `tests/app-v4-model/ControlV4ModelTests.csproj` / `Program.cs`。
  - 提供 ParseGroup/ValidateGroup/ParseGroups/ValidateGroups/ParseCatalog/ValidateCatalog/ParseEvent/ValidateEvent/ValidateItem 与强类型模型。
  - 严格 UTF-8 JSON、重复 key、NaN/Infinity、depth、字节上限、bool/int 区分、全部 props/模板/事件规则；113 项独立检查。
  - 对共享 fixture（catalog/6 合法 group/29 非法 group/5 合法 event/8 非法 event）全量一致；对 Python 共 10,284 差分输入，10,283 同结果；唯一差异为超过 Python 4300 位上限的大整数分别被禁止但报 `invalid_json`/`invalid_number`，两边均拒绝。
  - 运行结果：**113 passed, 0 failed**；日志 [test-v4-csharp-model.log](../artifacts/test-v4-csharp-model.log)。App 工程将 validator 编入并构建 **0 warnings/0 errors**。
- **C++ 参考实现**：`src/renderer-v2/Hook/deck_control_v4.h/.cpp`（纯 C++17/20，无 WinRT/第三方依赖）+ `tests/native/v4_control_tests.cpp`。
  - validate_group_json/validate_groups_json/validate_catalog_json/validate_event_json；严格 RFC8259 解析和与 Python/C# 相同闭集/边界规则。
  - 455 assertions；共享 fixture 全项 mismatches=0；与 Python 对照 2,056 结构化/变异 + 6,400 随机/字节变异，接受/拒绝/错误码一致。
  - 宿主机 Zig 0.17.1 C++17 零警告 PASS；VM MSVC C++20 `/W4 /O2` 零警告 PASS；日志 [v4-control-native.log](../artifacts/build/v4-control-native.log)。尚未把该 cpp 加入 Hook DLL 构建/渲染路径，仅验证纯校验模块。
- **规范差异收敛**：CRLF 规范改为不归一化、直接拒绝（仅 LF 允许）；Python `_number` 对超大整数/非有限 ratio 补 fail-closed（invalid_number/not_quantized）；C++ 在超深且语法残缺时可能先报 too_deep 而 Python 先报 invalid_json（均拒绝）。
- 最终本轮复盘：
  - Python 模型+权威/滑块 lane：**22 tests OK**，[test-v4-p2-python.log](../artifacts/test-v4-p2-python.log)。
  - C#：**113/113**。
  - C++：Zig/VM MSVC 各 **455 checks PASS**。
  - App 构建 0 warnings/0 errors。
- **仍未完成**：v4 API/catalog 加载与 Hub 实际接入、legacy→v4 适配、v4 Hub/outbox 用参考状态机、C++ validator 接入 DLL/事件持久化、跨语言共享 fixture 的 CI 固定入口。Gate P2 未通过，下一步进入 Hub v4 adapter/加载与 authority 接线。

### P2 续 — Hub v4 运行时核心与 HTTP `/v4/*`（并行 agent 实现，lead 复审修正）

- 新增 `src/deckhub2/control_v4_runtime.py`，修改 `src/deckhub2/api.py`（仅新增 `/v4/*`，legacy `/v2/*` 未改）；新增 `tests/test_v4_hub_runtime.py`。
- 能力：
  - 内置编译默认 v4 catalog（2026.12.27.1）或严格 load bytes/dict/path；catalog 收窄校验。
  - 独立 `ControlV4Runtime`：providers/groups 配置、publish_group 全量校验、patch_item 权威更新、handle_event 归属/重放/AuthorityTracker/SliderEventLane、poll_provider_events、tick 超时、snapshot_v4 白名单 DTO + 256KiB 裁剪。
  - HTTP `/v4/catalog`、`/v4/snapshot?provider=`、`POST /v4/providers/<id>/register|online|publish`、`/patch/<gid>`、`GET/POST /v4/providers/<id>/events`；认证沿用既有 write/read token，不改 legacy 发现契约。
  - provider opId 4096 LRU 重放拒绝；toggle/commit pending；click/more ephemeral；slider change/commit lane。
- **Lead 复审发现并交回修复**：
  1. ADR 失效边界未落实：原 tracker 在权威 patch 令 visible=false/enabled=false/busy=true/status=offline 时不清 pending。已修为返回 `invalidated` 并清 pending；匹配 ack 优先返回 `acked`；runtime 视为 applied 并清该 item slider lane。拒绝 disabled/busy/offline 事件，重新启用可接受新 opId，无自动重试。
  2. 事件队列/滑块 lane 无上限：新增 `MAX_QUEUED_EVENTS=1024`（provider events + lane items 总和）；满时 `event_queue_full` 429，拒绝不消耗 opId/不改 seq/pending；排空后恢复。
  - 修复后新增 5 tests；最终 `python -m unittest tests.test_v4_hub_runtime` → **26 tests OK**（agent 运行结果），日志 [test-v4-hub-runtime.log](../artifacts/test-v4-hub-runtime.log)。
- Lead 独立复跑：
  - `python -m unittest tests.test_v4_hub_runtime tests.test_v4_control_model tests.test_v4_control_authority` → **48 tests OK**，[test-v4-p2-all.log](../artifacts/test-v4-p2-all.log)。
  - legacy 回归首次组合跑遇到既有 HTTP 限速测试一次时序失败，单测与整套重跑 **71 tests OK**，[test-v4-p2-legacy.log](../artifacts/test-v4-p2-legacy.log)；不视为 v4 路由行为回归但保留偶发现象说明。
- **仍未完成/风险**：
  - v4 provider 仅 `online` 布尔，无租约 TTL/leaseEpoch/fencing；`publish_group` 变化替换会重建 tracker 清 pending（documented；相同内容 no-op 保留）。
  - 未做 legacy v2→v4 数据适配器，也未把 v4 接入现有 Hook/App 投影；C++ validator 未加入 Hook DLL；v4 API 正式 ADR/OpenAPI 尚未成文。
  - 事件队列满错误码/HTTP状态、queue 性能（每次 O(n) 统计）需后续规模化测试；无真实跨进程 v4 Provider/Hook E2E。
  - Gate P2 仍未通过。

### P2 续 — wcb.v4 Provider SDK、C++ snapshot wire DTO、ADR 0005

- 新增 `docs/adr/0005-v4-http-routes-and-legacy-isolation.md`，记录 `/v4/*` 路由、认证、错误状态映射、独立状态、队列上限与未决 lease/token 项。
- 新增 Python SDK `src/sdk/wcb/v4/`（纯标准库 `http.client`，禁代理/重定向、无自动重试；`Hub.discover/connect/provider/register/publish_group/patch_item/poll_events/drain/online`；结构化 errors 含 status/code/path/limit；helpers 构造 item/group）与 `examples/v4_demo/provider.py`。
  - `tests/test_v4_sdk.py` 使用临时 state 启动真实 deckhub2 Hub 随机端口：**13 tests OK**，[test-v4-sdk.log](../artifacts/test-v4-sdk.log)。覆盖 discovery、catalog、显式连接、代理绕过、register、dict/bytes publish、helpers、422校验、stale/conflict、toggle ack、commit/preview lane、drain/cursor、offline/online、replay、429 event_queue_full、401/404/422错误映射、重定向/严格JSON/超时/响应上限。
  - 真实 Hub 示例冒烟：toggle ack true/stateRev2、commit ack true/value30、退出 online(false) 返回0。legacy 71 tests OK（agent 运行）。
- 新增 C++ snapshot wire DTO `deck_snapshot_v4.h/.cpp` + `v4_snapshot_tests.cpp`：严格解析 `ControlV4Runtime.snapshot_v4` 白名单 DTO，复用 `deck_control_v4` 校验 group/item，pending 独立不入 props，失败 fail-closed。Zig C++17/C++20 零警告，**307 checks PASS**，并与真实 Python Hub snapshot（含 pending/truncated）交叉验证通过；日志 [v4-snapshot-native.log](../artifacts/build/v4-snapshot-native.log)。MSVC 未跑；未接 Hook DLL/桥/渲染。
- 新增 P1 UI 矩阵报告 `docs/reviews/v4-p1-ui-matrix.md` 与 18 张 EN/Dark/640 截图、UIA/焦点/裁切日志。结果：
  - PASS：English 主要页面、Dark（系统 App 主题）、Controls 空态/真实数据、MCP off/on 脱敏、UIA/键盘可达主控件、Controls 预览点击后 UIA 树不变（不可交互）。
  - FAIL：640 DIP 汉堡按钮压住页面标题首字母；英文 Overview `Detach Takeover` 被裁切；EN 有既有中文残留（默认自定义按钮名/系统 UIA/tooltip）；部分 UIA Name 为空、MCP Space 关后焦点跳汉堡按钮。
  - NOT-RUN：High Contrast、125/150% DPI（共享单屏需注销，不强行）、错误/加载/离线/截断、Show/Copy/Rotate 实际动作、语言持久化重启、zh-CN×Dark 等。
  - 结束后已恢复 zh-CN/Light/1040×720/MCP off/端口 closed。证据索引见报告。
- 上述 SDK/snapshot/UI 矩阵提交证据；P1 UI 修复在另一个 agent 进行中，P2 Gate 仍未关闭。

### P1 复审缺陷修复（agent 实现，lead 复审构建/测试）

- 修复 640 DIP 最小导航时标题与汉堡重叠：`MainWindow` 仅 `NavigationViewDisplayMode.Minimal` 给 `ContentFrame` 顶部加 48 DIP 安全区；Expanded/Compact 保持 0。
- 修复英文 `Detach Takeover` 裁切：新增纯 Panel `src/app-v3/Controls/WrapPanel.cs`，Overview Engine 按钮改 WrapPanel；放不下整按钮换行，中文仍单行。
- 补齐必填 UIA Name：`McpEnableToggle、MasterToggle、OpenControlCenterBtn、LangCombo、四个 Settings Toggle、Diagnostics两个 Toggle、Tiles/Custom 动态 Toggle、MaxRowsCombo、BrightnessModeCombo、Placement、Edit/Delete` 使用同一可见本地化标题。
- 修复 MCP Space 关闭后焦点跳到汉堡：busy 时不再禁用 `McpEnableToggle`，Toggled _busy 只回显真实状态；页面仍加载且焦点跌出本页时保守恢复原 FocusState。
- Lead 独立复跑：
  - App build x64 Release **0 warnings/0 errors**，[v4-p1-fixes-build.log](../artifacts/build/v4-p1-fixes-build.log)。
  - `tests/app-v3-mcp` **53/53 checks passed**，[test-v4-p1-mcp.log](../artifacts/test-v4-p1-mcp.log)。
- 实机验证（agent）：640×720 四页标题在汉堡下方无重叠；EN Overview Detach 126×32 完整，两行；UIA 名称中英对应；Tab 聚焦 MCP Toggle，Space 连续两次 On→open / Off→closed 且焦点仍在开关；已恢复 zh-CN/Light/1040×720/MCP off/端口 closed，新二进制运行。截图证据 `artifacts/e2e/v4-p1-fix-*.png`（9 张），详细 [v4-p1-fixes.md](../docs/reviews/v4-p1-fixes.md)、[test-v4-p1-fixes.log](../artifacts/test-v4-p1-fixes.log)。
- 未处理（记录已知）：EN 默认自定义按钮中文标题/EnergySaverAcOnly 英文回退、诊断 OnContent 中文、WinUI 系统中文 tooltip/UIA、High Contrast/DPI 缩放、完整矩阵重跑、兜底焦点恢复分支未单独造景。P1 Gate 仍有这些剩余项。

### P1 后续 — 英文默认按钮/节能卡片/诊断开关本地化

- 新增 `src/app-v3/Services/DefaultActionLocalization.cs`；`CustomActionItem.DefaultTitleKey` 保留未知字段兼容，出厂默认（screenshot/lock/screenoff/taskmgr）标题随语言切换，用户改标题/类型/目标后粘性保留；旧 config 按固定 id+builtin target+中英默认标题迁移；App 启动与语言切换调用；ResetDefaults 使用 OS 默认语言生成对应标题。Hook 仅在标题实际变化时重载。
- `Loc` 增加 `EnergySaverAcOnly/EnergySaver` 英文标题/描述；`ConfigService.GetMergedTiles` 对 discovered-only 也走本地化映射；诊断开关显式本地化 On/Off；英文 `Remember scroll position` 大小写统一。
- 新增 `tests/app-v4-l10n`：**89/89 checks passed**；`tests/app-v3-config` **29/29**；`tests/app-v3-mcp` **53/53**；App 构建 **0 warnings/0 errors**。日志 [test-v4-p1-l10n.log](../artifacts/test-v4-p1-l10n.log)，设计/人工验收步骤 [v4-p1-l10n.md](../docs/reviews/v4-p1-l10n.md)。
- **未部署 VM 实机**：本轮仅宿主自动化和构建，尚未在 clone 截图英文默认按钮/节能卡片/诊断 On Off；中文默认按钮数据过渡已由逻辑测试而实机未跑。

### P2 — App 只读 v4 客户端与真实 Hub 集成

- 新增 `src/app-v3/Services/V4HubClient.cs`：只读 `readToken`，GET `/v4/catalog` 与 `/v4/snapshot`；discovery `WCB_V4_HUB_FILE→WCB_V2_HUB_FILE→LocalAppData` 容错；禁代理/重定向；限制 64KiB discovery/256KiB snapshot/128KiB catalog；状态 NoDiscovery/InvalidDiscovery/Unauthorized/Unavailable/Incompatible/Ok；强类型 `V4SnapshotView/V4ProviderView/V4GroupView/V4ItemView/V4PropsView/V4PendingView`；group/item/props 走 `ControlV4Validator`，pending 独立闭集并验证类型/kind/量化。
- 新增 `tests/app-v4-client`：**18 passed / 0 failed**，覆盖 ok snapshot/catalog、坏 discovery、只带 write token、401/503/500/连接失败/超时/取消、302 不跟随、响应超限与边界、未知字段/版本、pending 非法、token 不泄露。日志 [test-v4-csharp-client.log](../artifacts/test-v4-csharp-client.log)。
- `tests/app-v4-client/live_hub_check.py` 真实 Python Hub + wcb.v4 SDK 发布 group 并产生 toggle/commit pending，C# 客户端 readToken 读取 catalog/snapshot 成功；日志确认仅 GET catalog/snapshot；[test-v4-csharp-client-live.log](../artifacts/test-v4-csharp-client-live.log)。
- 未接 App 页面渲染（P1 App 仍读取 legacy v2 投影，不显示 v4 groups）；只读客户端已准备供 P3/v4 UI 使用。当前客户端只接受全局 snapshot，不带 `?provider=` 过滤。
- 本轮结束前 P2 Gate 仍差：legacy v2→v4 适配策略实施、v4 lease/TTL/fencing（当前仅 online 布尔）、Hook v4 snapshot 实际接入 DLL/bridge/渲染、真实 App v4 展示与 P3 原语。不得宣称 Gate P2 完成。

### P2 收尾续 — Provider TTL/leaseEpoch fencing + legacy→v4 适配器

- `ControlV4Runtime` 增加默认 10s TTL（Hub 传入 legacy `lease_ttl` 实际默认6s），`leaseEpoch` 单调/tombstone 保持；register/online/有效 publish/patch/poll 续租；显式 offline/过期递增 epoch；`tick`/懒过期清 pending/lane/events 并 online=false；可选 `epoch`/HTTP `X-WCB-Epoch` fencing，不匹配 `superseded` 409；过期首写 `lease_expired`，随后 `provider_offline`。snapshot provider 仍仅 `{id,title,order,online,groups}`，不暴露租约内部字段；HTTP 响应带 leaseEpoch/TTL/expiresAt。无效 epoch 参数、边界时刻、旧 epoch 各方法均测。
- 新增 `control_v4_adapter.py`：`legacy_snapshot_to_v4(v2_snapshot)->(v4_snapshot, diagnostics)` 纯函数：
  - `inline-slider`→`v4.slider_row`；`flex-left` 单 slider 且≤1 icon/≤1 button/≤1 text→`v4.slider_row`（button→trailing click）；无 slider 单 button→`v4.action_tile`、icon+text→`v4.info_row`；tiles action/toggle/toggle-split→对应 v4 button/state/split。
  - 2 buttons/2 icons 等不可表达 flex 整组跳过 `unsupported_flex_shape`，不半渲染；glyph 不在白名单回退并 warning；stateRev 由 layoutRev+规范化内容 CRC32 生成投影指纹，不伪造 ack/pending；输出白名单并256KiB裁剪。
  - 真实 fan 样例：auto/boost/quiet 可映射，fan row 双按钮被明确跳过（现有五模板无对应双按钮槽，保留 legacy 路径；是否新增模板待后续）。
- Lead 修正 SDK 测试以匹配新租约语义：offline 后 `drain()` 应抛 provider_offline（之前期望空列表是旧行为）。
- 验证（lead 重跑）：
  - `tests.test_v4_hub_runtime + test_v4_adapter + control_model + authority + test_v4_sdk` → **78 tests OK**，[test-v4-p2-closure-all.log](../artifacts/test-v4-p2-closure-all.log)。
  - legacy 71 tests OK，[test-v4-p2-legacy.log](../artifacts/test-v4-p2-legacy.log)。
- 风险：过期后首个 online/register 谁先到谁取得新 epoch（同用户 bearer token 下非强身份）；不带 epoch 的写不做比较；纯 snapshot 读不懒过期依赖 sweeper；适配器仅 snapshot 投影，未做 v4→legacy 事件路由；双按钮 legacy row 在 v4 模板缺失。

### P4 前半 — 声明式控件组草稿纯存储

- 新增 `src/app-v3/Drafting/ControlGroupDraftStore.cs`（namespace `WinControlBar.App.Drafting`），独立根 `%LOCALAPPDATA%\WinControlBarDeck\control-group-drafts-v4`，与冻结旧 authoring 完全隔离。
  - Envelope 闭集：`draftSchemaVersion:1,id,title,template,items[{id,slot,kind,props}]`，复用 ControlV4Validator，不受理 stateRev/ack/pending/脚本/样式/URL/事件绑定；envelope≤64KiB、草稿≤64、meta≤16KiB。
  - API：List/Read/Create/Update(CAS baseSha256)/Validate/RequestReview；state draft→validation失败记录→ready_for_review，任何更新回 draft 清验证；规范化字节 SHA，原子 WriteThrough+Flush/Move；损坏/非规范/meta不匹配 `draft_corrupt` fail-closed；id/保留名/ADS/尾点/大小写/reparse 路径检查；无 approve/install/run/enable/start/stop/device 方法。
- 新增 `tests/app-v4-draft`：**54 passed / 0 failed**，[test-v4-draft-store.log](../artifacts/test-v4-draft-store.log)。Lead 独立重跑 54/54 且 App build 0 warnings/errors。
- 未接：MCP `control_group_draft_*` 函数与闭集 inputSchema、Draft 权限正向前端开关、App 草稿预览/审阅 UI、跨进程文件锁（单实例锁内串行；多实例同时写可能后写覆盖，仍以 base hash 拒绝 stale 但无严格跨进程 CAS）；无真正草稿 E2E。P4 Gate 未过。

### P4 续 — MCP 声明式草稿工具与 App UI 预览

- **MCP 工具面**（`ControlGroupDraftTools.cs`、`McpProtocol.cs`、`V2McpBackend.cs`、`McpRuntimeService.cs`）：
  - Read-only 仍恰为 3 个 `wcb_*` 空对象闭集 schema；Draft 档显式升档后为 9 工具：新增 `control_group_draft_list/read/create/update/validate/request_review`，全部带真实闭集 inputSchema（envelope/items/props anyOf 闭集、id/baseSha pattern/maxLength、required/additionalProperties:false）；引擎层先复验未知/缺失/类型/重复参数，后端/second validator 再验 envelope。
  - `list` 返回 summary 闭集（id,title,template,baseSha256,status,updatedAt,validation?，无 envelope/items，<2KiB），`read`/write 返回 `{draft:{envelope,baseSha256,status,validation,updatedAt}}`；错误仅 code/path/validationCode/ValidationPath，无 token/绝对路径/原始异常。
  - `McpRuntimeService.SetDraftAuthoringEnabled(bool)` 正向能力：仅运行中有效；首次 enable 才惰性创建独立 v4 `ControlGroupDraftStore`（只读启动零 draft 目录副作用）；失败 `draft_store_unavailable` 保持 ReadOnly/已有 session；关闭/Stop 清 store 并撤销 session；重启默认只读；无 `Process.Start`/命令执行/旧 M2 store/旧工具。
  - Tests：P1 baseline **55/55** + P4 integration **231/231**；包括真实 HTTP create/list/read/update CAS/validate/request_review、未验证拒绝、update 回 draft、旧工具/approve/install/run/stop/device 拒绝、只读无目录/启用建目录/停后重建/伪造旧 authoring root fail-closed、输出扫描无路径/token、无执行产物。日志 [test-v4-p4-mcp.log](../artifacts/test-v4-p4-mcp.log)。
- **App UI**（`McpPage`、`SliderAreaPage`、`ControlDraftPreviewLoader.cs`、`Loc.cs`）：
  - MCP 页新增正向开关“允许 Agent 写入待审草稿 / Allow Agent to write review drafts”：默认关、仅运行时可用、开启前确认（说明仅写待审草稿、不执行/安装/改设备、当前 Agent 会断开需重连）、取消/失败/停止/卸载回 off，权限摘要真实显示 Read only/Draft authoring。
  - 控件组页新增“待审草稿（仅预览）”区：仅在默认 draft root/drafts 存在时读取，不存在不创建目录；显示草稿标题/模板/状态/校验结果和 7 原语非交互只读示意；无编辑/批准/安装/运行；常驻“草稿仅预览，不会安装或运行”；损坏草稿 fail-closed 统一文案。
  - Lead 修正 `SettingsPage` 高级诊断 MCP level 不再硬编码 read_only，Draft 时显示 `draft_authoring`。
  - Agent 验证：App build 0 warnings/errors；P4 UI loader harness 21/21；source assertions 81/81；l10n 89/89；lead 重跑 App build 0 warnings/errors、MCP 55/55+231/231、draft 54/54、l10n 89/89、client 18/18。
  - 报告 [v4-p4-ui.md](../docs/reviews/v4-p4-ui.md)；日志 `test-v4-p4-ui-loader.log`、`test-v4-p4-ui-source.log`、`test-v4-p4-ui-l10n.log`、`test-v4-p4-mcp.log`、`build/v4-p4-ui-build.log`。
- **未实机**：P4 MCP 工具/权限 UI 与草稿预览尚未 publish/deploy clone、未做真实 Agent → 草稿 → App 截图 E2E；预览仅为示意不等同 P3 原生模板；无审批/安装/运行/后端绑定；list summary/只读零目录/权限会话重置已自动测试。P4 Gate 仍未完整关闭。

### P3 — v4 Hook 原生原语首次真实集成与 E2E

- 新 C++/WinRT 模块：
  - `deck_v4_model.h/.cpp`：v4 状态模型/typed props/event JSON（纯 C++，v4_model_tests 289 PASS）。
  - `deck_v4_poll.h/.cpp`：WinHTTP 350ms 轮询 sibling `hub.json` + readToken GET `/v4/snapshot`；读 `bridge.json` bridgeToken POST `/v4/bridge/events?provider=`；不读取/记录 provider write token。
  - `deck_primitives_v4.h/.cpp`：7 原语视觉工厂与本地交互：Button/StateButton/SplitStateButton/Icon/Text/Slider/SliderTrailingButton；原生 WinUI 控件，不加载 XAML/脚本；Slider 本地预览+change/commit、按钮目标值不乐观更新、pending 用静态“…”标记（放弃 ProgressRing 调试降级）、split more 独立 pending、reset_preview。
  - `deck_v4_renderer.h/.cpp`：五模板 L1Grid 独立事务行、legacy priority 自动卸载/恢复、primitive event/ack/pending 更新、RowsAttached 修正（为修复每120ms重建误判，判断已下移 SlidersGroup row=sgRow+groups）。
  - `hook_tap.cpp` 接入 v4 UI timer(120ms)/start/shutdown/RemoveCustomUI/legacy priority；`build_hook.bat` 加入新 cpp/winhttp。
- Hub additive security route：`POST /v4/bridge/events?provider=<pid>`，仅 `X-WCB-Bridge-Token`（bridge.json 中的 bridge token，constant-time）认证；write/read bearer 均不可用；仅给 Hook 转发标准 Renderer event，不绕过 runtime 归属/opId/Authority 检查。16 route checks PASS。
- 实际修复的根因：
  1. 首次创建 v4.slider 时 ShellHost AV：primitives 多个 Visual 成员用 `{nullptr}` 未赋值即解引用；改默认构造激活并收敛 Slider 事件绑定/移除不必要 WinRT 属性后解决；实机无崩溃。
  2. v4 每 120ms 重建：RowsAttached 错把已下移的 SliderGroup 当前 row 与原始 sgRow 比较；改 sgRow+groups.size 后稳定 mounted_count=1。
- 最终 MSVC 编译（guest build_hook.bat x64，exit0）：
  - `WinControlBar.Hook-v4-p3-final.dll` 1,225,216 bytes，SHA-256 `B5EFEE6E407DD5B3939E822DA76B8D668F9A951BDBE54B8E7C64CA0B17BA7467`，已归档。
  - 日志 [v4-hook-msvc.log](../artifacts/build/v4-hook-msvc.log)、[v4-hook-native-tests-msvc.log](../artifacts/build/v4-hook-native-tests-msvc.log)。
- Native 测试（guest MSVC 最终源码）：v4_model **289 PASS**、v2_layout **2658 PASS**、v4_control **455 PASS**、v4_snapshot **307 PASS**、v4_primitives **428 PASS**。
- 真机 E2E（clone 最终 DLL）：
  - Hub v4 provider（5 模板/5 groups/14 items）发布；Hook 日志 `v4_rows_mounted groups=5 items=14 insertRow=1 hostW=358 theme=1`，mounted_count=1 稳定；截图 [v4-p3-final-control-center.png](../artifacts/e2e/v4-p3-final-control-center.png)、[v4-p3-final-interacted.png](../artifacts/e2e/v4-p3-final-interacted.png) 可见 5 模板/7 原语：Fan slider、Fan state、Action Run、WiFi split、All systems ready/Details。
  - 闭环事件（最终日志 [v4-p3-final-hook.log](../artifacts/e2e/v4-p3-final-hook.log)、provider记录 [v4-p3-provider-events.jsonl](../artifacts/e2e/v4-p3-provider-events.jsonl)）：
    - Power toggle(false) → provider ack → snapshot rev3 checked=False。
    - duty slider commit 100.0 → ack → snapshot rev3 value=100。
    - trail toggle ack；level slider commit 7 ack；Run click ephemeral；split more ephemeral 均达 provider/处理。
- **P3/S1/S2 仍未完全关闭**：
  - Info row Details 按钮两次点击未达 provider（同 Button 的 Run 成功，疑右侧裁剪/命中区）；未解决。
  - 物理 Thumb 拖拽未复现，仅轨道点击 commit 成功；Change 实时预览/键盘/取消路径仅单测。
  - pending 使用静态“…”而非动画 spinner；disabled/busy/offline/超时恢复/legacy 同屏优先级只单测/代码路径，未实机逐项。
  - 仅 Light 主题、中文环境、默认 DPI；Dark/HC/125/150% 未跑；S1 未关闭。
  - S2 故障注入/100次开关/退出接管/ShellHost重启/冲突回滚未完成。
  - 4 个 fan v4 行渲染在 Control Center 出现明显横向裁剪/紧凑（截图中右侧文字 `auto`、`Quick action` 等可见/部分），尚未达到原生视觉验收；不宣称 S1 通过。
  - 与 legacy v2 同屏只做优先级代码/单测；真实 legacy 与 v4 混合 Provider 未完全验证。
- 最终提交与最终 DLL/截图为准；调试阶段 crash/重建日志仅作取证保留。

### P4 实机 E2E — 最新 App + 最终 v4 Hook 已部署 clone

- 报告 [v4-p4-live.md](../docs/reviews/v4-p4-live.md)，脱敏摘要 [v4-p4-draft-e2e.json](../artifacts/e2e/v4-p4-draft-e2e.json)，日志 [test-v4-p4-live.log](../artifacts/test-v4-p4-live.log)，26 张截图 `artifacts/e2e/v4-p4-*.png`。
- 部署 hash（清理 publish 后，用 `WinControlBar.Hook-v4-p3-final.dll` 覆盖旧 dist Hook）：exe `B0851904…E0EED`，App DLL `51E81AF7…4A3E93`，Hook `B5EFEE6E…17BA7467`，catalog `42FC1B1F…`；`controls` 不存在，guest 旧备份未改。
- P1 l10n 实机 PASS：English 默认按钮 Screenshot/Lock/Screen off/Task Manager；切回 zh 恢复中文；EnergySaverAcOnly 英文标题/描述正确；诊断 On/Off；`Remember scroll position`。见 `v4-p4-l10n-*.png`。
- P4 实机 PASS：
  - MCP off/readonly 3 工具；Draft 开关确认框，取消保持转只读，确认后摘要 Draft authoring；旧 session 404 被撤销，新 session 9 工具全部闭集 schema；approve/install/run/custom_control_* 均 unknown_tool。
  - 真实 HTTP MCP 草案：night_shift(v4.action_tile) create→update→validate→request_review，旧 base 更新 `base_sha_mismatch`；fan_preview(v4.slider_row 4 items)、power_preview(v4.slider_with_state)、wifi_preview(v4.split_tile) 均 ready_for_review、validation ok。
  - App 控件组页 4 张待审草稿卡片覆盖 7 原语；预览点击后 UIA 完全不变，无编辑/批准/安装/运行入口；draft root 仅 8 个 JSON 文件，无 exe/脚本。
  - 关 Draft→只读、s1 撤销；关 MCP→47893 closed；重启 App→默认 off，再开启只读 3 工具、旧 session s2 撤销、草稿持久化仍可见。最终中文 Overview、MCP off、端口关闭、剪贴板空，Hook `groups=5 items=14` 正常。
- 仍注意：普通 publish 会从 dist 带入旧 Hook，正式发布脚本需固化最终 Hook；控件组上半区仍读 legacy v2（v4-only 环境显示空），未接 v4 实时控件组；第三方 SDK、Dark/HC/DPI、损坏草稿/离线/截断、托盘隐藏停 Draft、英文 P4 文案未补测。

### P3 增补 — `v4.spacer` 空白透明布局原语与原生列几何对齐

- 契约：新增第 8 原语 `v4.spacer`（kernel `spacer`），props 闭集 `visible(bool, default true), width(0..480 DIP, optional, default0), grow(bool, default false)`；必须 `width>0` 或 `grow=true`，否则 `invalid_spacer`；宽度越界 `value_out_of_range`；无交互/automation/status/事件/pending/ack。
- 五个模板均新增可选 `spacer` 槽（仅允许 `v4.spacer`，非必填）；`MAX_SLOTS_PER_TEMPLATE` 与 `MAX_ITEMS_PER_GROUP` 4→5。Python/C#/C++ 三语言 validator/constants、C++ snapshot headers、SDK helpers/README、草稿/C# client/MCP schemas/fixture均同步。
- 共享 fixture：8 primitives/5 templates；validGroups 8（spacer_fixed width24、spacer_grow action_tile），invalidGroups 42（13 个 spacer 负例：负宽/481/空props/grow类型/额外字段/错误槽/重复槽等）。
- Hook 消费：`SpacerVisual` 透明 Border、不可命中/无焦点/无 automation/无事件，fixed width 或 Star-grow；五模板接入；几何对齐改用 native RootGridView 内列：`contentLeft=17, contentWidth=324, sgX=0,sgW=358, sliderX=56,sliderW=244,gvX=17,gvW=324`；rows Width=324/Margin.Left=17，不再横跨358；resize重测重挂；tile行改 Grid防溢出。
- 最终 Hook DLL `WinControlBar.Hook-v4-p3-spacer.dll`：1,237,504 bytes，SHA-256 `566772B37D1F4320959B317B22E7656F7EBDB6AC67CFCAFAD22E93112F502F95`。
- 测试：
  - Python 全量 v4：**83 tests OK**（日志 test-v4-spacer-python-all.log）。
  - C# app-v4-model **130/130**、client **18/18**、draft **55/55**、MCP **55/55+231/231**，App build 0 warnings/errors。
  - Native guest MSVC：model **312 PASS**、v2_layout **2658 PASS**、control **512 PASS**（fixture valid8/invalid42 mismatch0）、snapshot **314 PASS**、primitives **428 PASS**；Zig 也通过。
- 实机：5 组 19 项（含5 spacer）显示；auto/Quick action/Details 不再右裁剪；Info Details 点击成功到达 provider（`info/details click opId ...`）；Run click、Power toggle ack、duty slider commit 85 acked 均验证；截图 `artifacts/e2e/v4-spacer-final.png`、`v4-spacer-rows.png`；事件 `v4-spacer-provider-events.jsonl`，日志 `v4-spacer-hook.log`、build `v4-hook-msvc-spacer.log`/`v4-hook-native-tests-msvc-spacer.log`/`v4-hook-spacer-report.log`。
- Lead 归档最终 DLL 并复算 hash 一致。
- 未复验：spacer `visible=false` 动态切换与 `width+grow` 并发仅解析/代码路径，无专门截图；物理 thumb 拖拽、legacy 优先级混合同屏仍未实机；Dark/HC/DPI、S1/S2 完整矩阵仍未完成；App 草稿示意预览未单独渲染 spacer（会走占位文本分支）。S1/S2 Gate 仍未关闭。

### 最终收尾轮 — App 实时 v4 展示、P4 稳健性、P3 交互状态与 S2 精简验证

#### App 实时控件组与空白 About

- `SliderAreaPage` 并行只读轮询 `/v4/snapshot` 与 legacy v2：v4 有内容时优先显示真实 v4 groups（按 provider 聚合），无 v4 内容回退 legacy；离开页面取消请求/防代际旧结果；不显示 token/端口/seq/hash。
- 新增 `V4LiveViewBuilder` 与 `V4ReadOnlyRenderer`：五模板、八原语（含透明 fixed/grow/hidden spacer）、权威 slider 值、pending 静态“等待确认…”/busy“处理中…”，不乐观改 checked；全部 `IsHitTestVisible=false`/`IsTabStop=false`，无交互回调/设备/网络写；错误/截断 fail-closed。
- 实机（最终发布候选 App，新 v4 Hook）：控件组页显示 `S1S2 V4 Demo` 在线与 5 个模板/8 原语全部内容，下方待审草稿区独立；截图 `artifacts/e2e/v4-app-live-controls.png`、总览 `v4-app-final-overview.png`。草稿预览 `v4.spacer` 已改为透明空白，不再走占位文本（自动化断言）。
- 独立“关于”导航页按最新产品要求**保持空白**：`AboutPage` 仅空 Grid；不打包任何归属/许可资源，不包含相关文字或链接。实机空白截图 `artifacts/e2e/v4-about-blank.png`；`app-v4-l10n` 765/765 验证其余双语文案，`app-v4-live` 6/6。

#### P4 草稿跨进程串行、精确 schema 与官方 SDK 互操作

- `ControlGroupDraftStore`：六个公开操作统一经 `tmp/store.lock` 跨进程独占租约（`FileShare.None` + `DeleteOnClose`，有界 jitter 退避 5s→闭集 `store_busy`，上限 30s）；create/update CAS 与 meta/envelope 写入原子串行，reader 不读半写；reparse/junction/目录替换拒绝；持锁进程强杀由 OS 回收。
- 新增 8 项并发测试（含真实子进程）：6 进程 CAS 单胜者、6 进程 create 单胜者、64 配额并发、3 写+2 读混合 384 读、持锁超时恢复、强杀恢复、锁路径替换拒绝；`app-v4-draft` **63/63**。
- MCP 草稿 item schema 增加 8 条按 kind 的 `if/then` props 闭集细化（保留 anyOf 兼容），服务端校验未变；官方 Python MCP SDK `mcp==2.4.1` Streamable HTTP 互操作：readonly **12/12**、draft **33/33**；使用 `jsonschema` 验证合法通过、kind/props 错配/未知字段拒绝；token 未泄漏。日志 `artifacts/test-v4-p4-robust-*.log`，报告 [v4-p4-robustness.md](reviews/v4-p4-robustness.md)。

#### P3 Hook 状态/主题/等待与 pending 时钟修复

- 源码：新增 `deck_v4_theme.h`（Light/Dark tokens 与对比度计算）与 `deck_v4_wait.h`（等待三点相位，静态安全文本更新，不依赖 ProgressRing）；模型新增 `PlanSpacerLayoutV4`（隐藏 spacer 宽度归零/grow 隐藏时 slider 回 Star）；primitives 在 commit pending 时禁交互、capture-lost/cancel/键盘手势处理；renderer 动态调整 spacer 列宽、pending begin/end/timeout 日志、失败签名节流。
- **实机发现并修复真实 bug**：Hook 曾把 Hub snapshot `pending.deadline`（`time.monotonic()` 秒）乘以 1000 与 renderer 的 Unix epoch 毫秒比较，导致 pending 被瞬间判超时（实测 0.49s 清掉）。现不再跨时钟基准采纳该值，只使用本地 Begin/Adopt 时启动的 10s deadline；真正的 ack 仍会权威收敛。新增单测覆盖 Hub monotonic deadline 不缩短本地 pending、匹配 ack 清除。
- 最终 Hook：`artifacts/build/WinControlBar.Hook-v4-p3-s1s2.dll`，**1,254,400 B**，SHA-256 `09D166AD6D9E808E0F6BCFDD85E38D8851CAFE56D224E1881911DAAD093DC9BD`；guest MSVC native：`v4_model **374**`、`v2_layout **2658**`、`v4_control **512**`（fixture 8/42 mismatch0）、`v4_snapshot **314**`、`v4_primitives **494**`，ALL_NATIVE_TESTS_OK。日志 `artifacts/build/v4-hook-msvc-s1s2.log`、`v4-hook-native-tests-msvc-s1s2.log`。
- 实机 S1 状态（新 Hook + demo provider 模式文件控制真实 snapshot）：
  - Light 中文默认：`v4-s1-light-zh.png`。
  - disabled：`v4-s1-light-disabled.png`（Run/Details/Power/Trail 等禁用态，不崩）。
  - busy：`v4-s1-light-busy.png`（静态等待点、交互禁用）。
  - offline：`v4-s1-light-offline.png`（控件整体离线禁用；恢复 online 后控件与事件恢复，provider 日志 `offline_changed offline=false`）。
  - spacer `visible=false`+固定/grow 隐藏：`v4-s1-spacer-hidden.png`（布局重排不重建崩溃）。
  - spacer `width+grow` 并存 + 长文本：`v4-s1-spacer-combined-longtext.png`（Quick action 截断、info 两行省略，无溢出）。
  - **延迟 ack pending 修复验证**：点击 Power 后 provider 延迟 6s；`v4-s1-pending-fixed.png` 显示等待点，`v4-s1-after-ack-fixed.png` 为 ack 后状态；日志 `v4-s1-hook-final.log` 显示 `v4_pending_begin 18:08:33.748 → snapshot pending=1 → pending_end 18:08:40.102`（约 6.35s，无 timeout），`v4-s1-provider-events-final.jsonl` 显示 `acked_toggle power value=true acked=true`。
- 实机 S2 精简：
  - App/ShellHost 退出并由最终候选重新启动后，Hook 重新 `v4_rows_mounted groups=5 items=19`，事件闭环恢复。
  - 100 次连续点击 Run（~7.5s）：`v4-s2-stress.log sent=100`；provider 记录 **66** 个 ephemeral click、Hook **66** 次 `pending_end`、`pending_timeout=0`、`v4_rows_mounted=2`（两次 App 会话），无崩溃；其余点击在 pending 期间被门控未发送（符合约束）。证据 `v4-s2-hook.log`、`v4-s2-provider-events.jsonl`、`v4-s2-after-stress.png`。
- **仍未完成/未通过（不得宣称 S1/S2 全关闭）**：
  - 物理 Slider Thumb 拖拽在本轮脚本尝试中未产生 provider 事件（坐标/注入路径未命中），仍只有轨道点击与单测覆盖；cancel/capture-lost/键盘仅单测。
  - Dark 仅 token 对比度计算，未做真实 Dark 截图；High Contrast、125%/150% DPI、hover/pressed/focus 全矩阵未跑；等待点为静态安全文本/相位，无动画证明。
  - legacy v2+v4 同屏混合实机未跑（仍代码/单测优先级）；故障注入第 k 行/冲突回滚未实机；100 次仅为 Run 点击压力，不是 100 次挂载/卸载或开关 App。

#### 最终自动回归（本轮实跑）

- Python v4 `discover test_v4*.py`：**83 tests OK**（`artifacts/test-v4-final-python-v4.log`）；legacy v2 `test_v2_hub+sdk+app_projection`：**71 tests OK**（`artifacts/test-v4-final-python-legacy.log`）。
- C#：`app-v4-model **130/130**`、`app-v4-client **18/18**`、`app-v4-draft **63/63**`、`app-v4-l10n **765/765**`、`app-v3-config **29/29**`、`app-v4-live **6/6**`、`app-v3-mcp **55/55 + 231/231**`；日志 `artifacts/test-v4-final-csharp-*.log`。官方 MCP SDK 互操作沿用本轮 `artifacts/test-v4-p4-robust-interop.log`。
- App Release x64：**0 warnings / 0 errors**（`artifacts/build/app-final-build.log`）；最终自包含发布输出 `artifacts/build/app-final-publish.log`，无 About 资源目录。
- 关于页按要求保持空白；相关附加资源与字样已从源码、测试、脚本、文档与构建产物移除。最终提交不修改既有历史提交。

## P5 — 退役冻结 M2 控件运行时源码

- 决策：新增 [ADR 0006](adr/0006-retire-frozen-m2-python-controls.md)，M2 控件页面/Python 运行时/安装审批/受管进程/launcher/SDK 从当前工作树移除，历史仅通过版本历史保留；v4 声明式草稿与只读预览为唯一方向，不重新引入审批/安装/运行 Python 后端的当前能力；未来统一管理器/真实后端另案 ADR。
- 删除 17 个文件（3,228 行、139,574 字节）：`Views/CustomControlsPage.xaml(.cs)`、`Controls/ControlInstaller.cs`、`ControlRuntimeProbe.cs`、`CustomControlRuntimeService.cs`、`CustomControlStore.cs`、`ManagedControlRuntime.cs`、`controls-sdk/`（9 文件）与 `controls-launcher.py`；保留 `Controls/WrapPanel.cs` 及 v4 正常代码。
- 清理：`WinControlBar.App.csproj` 移除旧页面的 `Page Remove`/`Compile Remove`；`Loc.cs` 移除仅旧 M2 使用的 23 对文案键（`nav_customcontrols`、`controls_*`）；`mcp_legacy_*` 无残留键。`App.xaml.cs`、`McpRuntimeService`、`V2McpBackend`、Draft store、`V4HubClient`、MCP 工具语义、About 页面与发布脚本未改。
- 引用扫描：活动 `src/` 对已删除类型/页面/SDK/launcher 与旧文案键命中 0；`tests/app-v3-mcp` 负向断言字符串与 `scripts/verify-release.ps1` 禁用 leaf 模式按预期保留；构建 DLL 无旧类型名，构建输出无 `controls` 目录。证据 [p5-ref-scan.log](../artifacts/build/p5-ref-scan.log)。
- 实跑（Review 详见 [v4-p5-m2-retirement.md](reviews/v4-p5-m2-retirement.md)）：
  - `app-v4-live` **13/13**、`app-v4-client` **18/18**、`app-v4-l10n` **1377/1377**（删除旧键后减少 46 项检查）、`app-v3-mcp` **55/55 + 231/231**、`app-v3-config` **29/29**、`app-v4-model` **130/130**。
  - `app-v4-draft` 最终 **63/63**；初跑及首次复跑曾各出现 1 次既有 `concurrency.multiprocess_readers_never_observe_partial_update` 瞬时 `store_io_error`（62/63），随后连续 3 次 63/63；未改 Draft store，保留失败日志并列为既有稳定性风险。
  - 附加 Python 回归：legacy v2 **71 tests OK**、v4 **83 tests OK**。
  - App Release x64 构建 **0 warnings / 0 errors**。日志均位于 `artifacts/build/p5-*.log`。
- 残余：历史 `docs/TEST-REPORT-v3.md` 与旧评审仍记载 M2 名称（历史证据，非活动引用）；旧用户本机 M2 数据不读取、不迁移、不自动删除；未做 VM/真机或重新发布。

## 最终 RC 收尾 — 真实拖拽、主题切换残影、跨进程锁稳定性与实机矩阵

本节覆盖此前阶段记录中已由后续修复关闭的项目；未关闭项仍按本节口径列明。

### 1. Slider 物理拖拽与键盘（原“未复验”关闭）

- 实机用 vmtools SendInput 复现并确认产品 bug：`PointerPressed/PointerReleased` 被原生 Slider 类处理器吞掉，首次 `ValueChanged` 将拖拽记为键盘手势，释放 `PointerCaptureLost` 因 `pointer_down=0` 被忽略，导致只有 `change` 无 `commit`；同时原生 `SmallChange` 默认 1.0 令步长 5 的方向键无效。
- 修复：`deck_primitives_v4.*` 通过物理键状态识别指针手势、更新 capture-lost 决策（已离开接触且 dirty+interactive 时提交/取消相应恢复）、`SmallChange/LargeChange=step`、visual `on_tick()` 释放兜底；renderer tick 调用。
- 最终 Hook（本阶段）：`WinControlBar.Hook-v4-p3-drag.dll` 1,255,936 B，SHA `49EB…E9C2`；native primitives 494→512。实机右拖/左拖产生 `change` 序列 + `commit` + `acked_commit=true`、轨道点击 commit 5 ack、键盘 Right 5%→10% commit ack、Run/Power 回归通过；证据 [v4-p3-drag.md](reviews/v4-p3-drag.md)、`artifacts/e2e/v4-drag-*`。

### 2. App 边界、英文与主题资源

- `V4LiveViewBuilder` 二次走权威 `ControlV4Validator`，拒重复 provider/group/item、非法 pending/标题/props；`ControlDraftPreviewLoader` 修复 `Directory.Exists` 吞权限异常为 Empty；草稿整表损坏/权限拒绝 fail-closed。`V4ReadOnlyRenderer` 去除硬编码颜色、tile `MaxWidth=300`/省略、长文本截断与渲染级 spacer 上限。`ca_dlg_save` 英文补齐；[v4-app-edge.md](reviews/v4-app-edge.md)。
- **运行时 Dark→Light 残影修复**：代码查询 `Application.Current.Resources` 得到本地 Brush 快照；`SliderAreaPage`/`TilesPage`/`OverviewPage`/`CustomActionsPage` 改为生命周期订阅 `ActualThemeChanged` 重建，SliderArea 另有 tick 主题兜底；Overview 状态点改用主题资源。[v4-app-theme-switch.md](reviews/v4-app-theme-switch.md)。
- VM 实机复验（20:35–21:33）：部署最新 App（exe `C8F035BD…643B`、dll `C03A3B3D…26A7`、Hook `B8A1916C…687E`）。Light→Dark→Light 后 7 个 App 页面与 Light 基线逐页截图/像素对比：Controls 标题区旧构建 `min=249,dark_px=0` → 新构建 `min=27,dark_px=219`；7 页 `mean_abs_diff≤0.0004`、Controls 仅 0.0042% 像素差>8；其余页无残影。证据 `artifacts/e2e/v4-theme-app-*`、`artifacts/build/vm-theme-app-pixel-metrics.txt`，报告追加 §7。

### 3. Hook legacy custom tiles Light 对比度

- 发现 legacy 自定义锁屏/截屏瓦片在 Light 主题硬编码白色图标，几乎融入浅底。新增 `deck_custom_tile_theme.h`（Light/Dark 调色与对比度计算），`hook_tap.cpp` 按 `hostGrid.ActualTheme()` 生成前景/底色/边框并同步 label/icon，订阅 `ActualThemeChanged` 重建，Dark 保持原值。
- 最终 Hook：`WinControlBar.Hook-v4-p3-theme.dll` **1,260,032 B**，SHA-256 `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E`；guest MSVC native primitives 512→531，全部 `ALL_NATIVE_TESTS_OK`。实机像素：Light custom lock 图标 `min 228→26`、截图图标 `244→26`；Light→Dark→Light 日志 `custom_tiles_built theme=light→dark→light`，所有页面恢复一致。[v4-p3-theme.md](reviews/v4-p3-theme.md)。

### 4. 草稿跨进程锁稳定性（P4）

- P5 并行测试暴露偶发 `store_io_error`。根因：DeleteOnClose 令牌在释放交接窗口产生 `ERROR_ACCESS_DENIED` 被旧映射当 IO 错误；独立探针约千分之一命中。修复：`ProbeLockPath` 三态、`AcquireStoreFileLock` 对 IOException/UnauthorizedAccess 有界退避重试并复验路径安全、超时 `store_busy`；新增 churn 回归测试。`app-v4-draft` 63→**64/64**，连续 40 次整套通过（最终 12 连跑记录 `artifacts/test-v4-p4-draft-lock-stability.log`）；AB 旧映射失败保留。[v4-p4-robustness.md](reviews/v4-p4-robustness.md)。

### 5. VM 实机矩阵

报告 [v4-matrix-final.md](reviews/v4-matrix-final.md)：

- PASS：中文基线、English（Overview/Controls/MCP/About 英文，CC v4 标签英文；系统原生磁贴随 OS 中文）、Dark（Hook theme=2 + App 全深色）、Dark→Light（修复后复验见上）、legacy v2+v4 混合优雅退出（legacy 优先卸载 v4，12s 自动恢复 5 组 19 项）、S2 压力 20 个接管 off/on 周期（+20 stop/+40 mount 日志，非 100 次挂载）、DPI 125%（实际 DPI 120；Controls/Overview/CC 可读无横向裁切；未做 150%）。
- 部分 PASS / 限制：强杀未 retire 的 legacy provider 后 Hub/CC 保留陈旧 legacy 行，v4 超过 2 分钟未自动恢复（需 Hub lease/清理策略后续处理，非崩溃）；错误/损坏/截断仅取得 Offline 旁证，完整 UI 矩阵未实机。
- NOT-RUN：High Contrast（guest 缺主题包，复制 `hcblack.theme`/`OpenThemeAction`/`SPI_SETHIGHCONTRAST` 均未生效）；DPI 150%；触屏/笔/多指针/高对比全状态。
- S1/S2 不再宣称全量关闭：主要交互/主题/125% DPI/混合优雅路径已实证，HC、150%、强杀遗留与更长压力仍开放。

### 6. P5 与最终自动回归

- P5 已退役并删除 17 个冻结 M2 文件（详见 [v4-p5-m2-retirement.md](reviews/v4-p5-m2-retirement.md) 与 ADR 0006）；App 不再编译任何 M2 runtime/store/installer/managed process 类。
- 最终 RC 在提交 `d324319` 的干净树实跑（2026-12-28 21:17）：Python v4 **83 tests OK**、legacy **71 tests OK**；C# model **130**、client **18**、draft **64**、l10n **1485**、config **29**、live **14**、MCP **55+231**；App Release x64 **0 warnings / 0 errors**。日志 `artifacts/test-v4-rc-*.log`、`artifacts/build/app-v4-rc-build.log`。
- 关于页继续为空白，历史与工作树无被移除的项目信息。

## 原生 C# Hub + 薄 App 发布候选打包验证（2026-12-29）

- 范围：发布打包/只读校验/原生 Hub 运行时冒烟/包内说明从 Python Hub 切换为原生 C# Hub（`WinControlBar.Hub.exe`，5 个文件放 `app/` 共享 App 自带 .NET runtime）+ 薄 App；用户侧零 Python 依赖、无需单独安装 .NET。不改 App/Hub/Hook/Python 源码，不提交。详见 [v4-release-native-hub.md](reviews/v4-release-native-hub.md)、[RELEASE-v4.md](RELEASE-v4.md)、[RELEASE-CHECKLIST-v4.md](RELEASE-CHECKLIST-v4.md)。
- 候选构建：`HEAD=ed8675a64ce50dcdf7aeded211b9a49390704049`，`dirty=true`（`dirtyCount=18`），`builtAtUtc=2026-12-28T16:32:49Z`；默认 Hook `WinControlBar.Hook-v4-p3-theme.dll` SHA-256 `B8A1916C…687E`。
  - 包目录 `.runtime/release-v4/`：456 文件（454 payload + manifest + SHA256SUMS），payload 178,052,252 B；manifest schema 2，SHA-256 `718C362EDA718099DDFE51821062390CA21C7D798EECFE46683DBF41512081CE`。
  - zip `.runtime/release-v4.zip`：67,669,703 B，456 条目，SHA-256 `B0F2DF988B0211CF2C8C11274CD2972A3727F5DBC35AEC3E9901A0DC2F67B893`。
  - 组件：Hub exe 162,304 B `15A76C22…E8B2CD`；Hub dll 14,336 B `DE7351FC…8FA2C5`；Hub Core 423,936 B `E0F1DD52…BE39E709`；Hub deps 28,135 B `8D37AA81…FF072F8`；Hub/App runtimeconfig 430 B `691EEA4A…F08469D`；App exe 553,472 B `0B595FAE…D4D55F`；App dll 1,034,240 B `4CFDAA73…E6986B9`；Hook 1,260,032 B `B8A1916C…FB89687E`；catalog 966 B `42FC1B1F…119A0`。
- 实跑结果（本轮）：
  - `build-release.ps1 -CreateZip` exit 0；清空 `DOTNET_ROOT*` 后包内 `app/WinControlBar.Hub.exe --version` → `WinControlBar.Hub 0.1.0-foundation`；Hub 临时 publish 目录只复制 5 个文件到 `app/` 并删除，包内仅一份 `coreclr.dll`/`hostpolicy.dll`，`app/WinControlBar.Hub*` 恰为 5 个文件。
  - `verify-release.ps1` **169 checks PASS**（exit 0）：manifest/组件/协议/Hub 原生元数据、逐文件与 SHA256SUMS、共享 runtime 一致性、无 Python 文件或旧路径、无 About 命名条目/外部信息、无凭据/日志/PDB。
  - `smoke-release.py` **127 checks PASS**（exit 0）：临时状态目录启动 `--no-hook --no-bridge --no-log-file --port 0 --catalog-file <pkg>/app/renderer/catalog.json`；catalog 4/8/5；`hub.json.runtime=wincontrolbar-hub-native`、status.runtime=`csharp`、manageToken 存在且互异；状态 `providers=[]`；Provider register 201；publish 403 `provider_publish_forbidden`；Provider 调 `/control/v1/status` 与 `/control/v1/deployments` 403；manageToken PUT 部署 201 active；snapshot 闭集 1 provider `smoke.provider` `online=true`、group `smoke`（`v4.action_tile`）、item `go`（`v4.button`，`{label:"Go",glyph:"\ue713"}`）；`CTRL_BREAK_EVENT` exit 0 并删除自身 `hub.json`；Hub 输出无 token；包目录 456 文件前后 SHA-256 完全一致。
  - 日志：`artifacts/build/release-native-build.log`、`release-native-verify.log`、`release-native-smoke.log`（同步覆盖/新增 `release-v4-build.log`、`release-v4-verify.log`、`release-v4-smoke.log`）。
- 本轮未实机验证：真实 App 启动按钮/`--background`/Hook 注入看护/HKCU 自启写入与登录拉起/关闭 App 后继续运行/升级回滚/真实 Provider→Hook 闭环，留 VM/lead；High Contrast、DPI 150%、legacy 强杀陈旧行等已知边界仍按 `KNOWN-LIMITATIONS.md`。候选包为 dirty 构建，lead 提交后需干净重建并更新 hash。

## 原生 C# Hub + 薄 App 初版实机验收（2026-12-29 00:25–01:01；被末节最终验收取代）

- 上述候选段为迁移中记录；最终提交 `6fda224` 将 Hub 版本定为 `1.0.0`，干净树重建包：`.runtime/release-v4.zip` 67,669,432 B，SHA-256 `83F9DCF9BFE6C081AE55C19B9964B9918ECD3B55C05355256CBF2AB82A98855F`；manifest `dirty=false`，SHA-256 `8909763680BC90C474ED87926EC212BF1E6D9C72D1FDD2D495181CEE336C546C`；verify 169 PASS、smoke 127 PASS。
- 构建/测试：native Hub solution 0 warnings/errors；`hub-native-tests` 221、`hub-v4-tests` 2094、`hub-legacy-tests` 2305、`hub-host-tests` 1041、`hub-hook-tests` 376 全 PASS；App 侧 `app-v4-deploy` 14、`app-v4-lifecycle` 370、`app-v4-live` 19、`app-v4-l10n` 1848、`app-v4-draft` 64、`app-v4-client` 18、`app-v3-config` 45、`app-v3-mcp` 55+231、model 130；App Release build 0 warnings/errors。日志 `artifacts/build/hub-rc2-*`、`hub-rc-*`、`app-rc-*`。
- VM 实机（[v4-native-e2e.md](reviews/v4-native-e2e.md)）：
  - App 从随包原生 Hub 启动 `--background`，无 Python Hub；`hub.json.runtime=wincontrolbar-hub-native`、status.runtime=csharp、Hook 自动注入 ShellHost 并连接。
  - 新控件组预览：4 张待审草稿按模板实际外观显示（模板类型/组件 id/名称元数据头 + 358 DIP 水平预览表面），含真实模板几何与只读；About 空白。
  - Provider 仅注册/拉事件/状态 patch：`register {"title":…}` → 422 `provider_metadata_forbidden`；`publish` 部署前后 403 `provider_publish_forbidden`；改静态 `label` 422 `state_field_forbidden`；Provider token 调管理 API 403。
  - App 真实确认框审批部署 `power_preview` → `s1s2.demo`（rev1，approvedBy=local-operator）：界面点击“批准并部署”，Hub 产生 active deployment、snapshot `seq=2`、Hook `v4_rows_mounted groups=1 items=3`，Control Center 实际显示该组；草稿仍保持待审只读。
  - 事件闭环：UI Power toggle → ack checked=false；拖拽 slider → change/commit → Provider 白名单 patch ack → App 预览和 CC 更新（最终值 9）；Provider 共见 7 事件、4 次成功 patch。
  - 薄 App 生命周期：点击 X 后 `WinControlBar.exe` 退出（默认非驻留，无托盘、无 MCP 47893 监听）；Hub 同 instance 继续运行，Hook/Provider 在线；无 App 时仍可在 Control Center 拖拽 slider → Provider ack；重开 App 显示 Hub 运行中/已发布+草稿且不重复注入。
  - 首启“启动后台服务”：Hub 停止并清理 discovery 后重开 App，Overview 显示“未启动”且按钮可用；真实点击后 <0.5s 出现由 App 启动的 `WinControlBar.Hub.exe --background` 子进程（无窗口），`runtime=csharp`、Hook 重新注入连接、磁盘部署恢复 active=1、Provider 自动重注册、Overview 变“运行中”；重启后 CC 重新显示并能继续事件 ack。
  - 自启：`WinControlBar.Hub.exe autostart status/install/remove` 幂等；仅 HKCU Run 值 `WinControlBar.Hub` = `"…\WinControlBar.Hub.exe" --background`，无 secrets、不改旧 `WinControlBar`；Overview 开关可安装/删除。注销重登后的实际自动拉起未单独测试。
  - 观察/未测：审批确认框蓝色强调落在右侧“取消”安全默认（Primary/Close 视觉顺序与文档描述略异，不影响功能）；accent 状态按钮 checked 前后同调色板（按设计）；未重测 native-only VM 的 Dark/125%/legacy 混合/完整故障矩阵；DPI 150%、High Contrast 仍 NOT-RUN；legacy v2 provider 写入默认关闭，显式 --legacy-provider-publish 为兼容选项。

## 发布迭代验收：UI 精简 / 合并 / 回滚停用 / 无窗口自启（2026-12-29 02:48–03:24；已被末节 P5 取代）

本节为最终状态；以上候选/初版段保留为过程记录。

- 最终包：源码 `ef42e4dd46b77ddc9127efd18b33c8e29b704a4d`，`dirty=false`，`builtAtUtc=2026-12-28T19:27:46Z`；`.runtime/release-v4.zip` **67,681,163 B**、456 条目，SHA-256 `9262FF63DB27F75E906E5B0C7404FB3AE7080845ABAE1D463D774069635859A7`；manifest SHA-256 `E6A0698B1D24117F93EEFAF1C542E0419A5C5891DFFAB544C8981E7D846F4F76`，payload `178,086,157 B` / 454 files；verify **169 PASS**、smoke **127 PASS**（exit 均 0）。日志 `artifacts/build/release-v4-*.log` 与 `release-native-*.log`。
- 最终包组件：App exe `C221918FAFB10F9BA548B8A9037BAB5810D4C6E31B1E8B1A7FAD472796E99EF0`（553,472 B）；App dll `A5DEC3B5D2EB768C3C51DF013D0DB983F029CAB871039FC0DA448D55C6411C70`（1,063,936 B）；Hub exe `6EBC0B4EF5BEC1DD1D97C3A325D7DA349374B51DA95F403B8C51DC9E30CBB6F8`（162,304 B）；Hub dll `D9E1AC78FAFA449D823B8B75C1EBCA30FEC65C04DE3E39F00F1B005057A8F1D7`（14,848 B）；Hub Core `99359E85C3FCDA6EC1EB8CA1D08905ED4400442FB85FC1BFD8D426191715F678`（427,008 B）；Hook `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E`（1,260,032 B）。包内 `.py/.pyc/.pdb/.log` 与 About 命名条目均 0，外部标识扫描 0。
- 自动测试最终复跑：native `hub-native-tests` 227、`hub-v4-tests` 2094、`hub-host-tests` 1044、`hub-hook-tests` 376、`hub-legacy-tests` 2328；App `app-v4-live` 20/20、`app-v4-deploy` 20/20、`app-v4-l10n` 2060/2060、`app-v4-lifecycle` 370/370、`app-v4-draft` 64/64、`app-v4-client` 18/18、`app-v3-mcp` 55/55 + 231/231；App Release x64 0 warnings/0 errors。日志 `artifacts/build/hub-rc2-*`、`hub-fix-*`、`app-polish-*`。
- **控件组 UI 重做**（[v4-controls-ui-plan.md](reviews/v4-controls-ui-plan.md)、[v4-deployment-management-ui.md](reviews/v4-deployment-management-ui.md)）：只保留“预览”“已部署”两个分区；每个控件组独立圆角标签卡，以组标题为主、ID 小号弱化、短状态徽标/Provider 行；删除页面长说明、模板原语类型/代码/长解释。待审草稿与已部署共用只读模板预览。真实 VM 截图中页面无模板技术文字，About 空白。
- **部署管理与多组合同部署**（[v4-deployment-management-ui.md](reviews/v4-deployment-management-ui.md)、[v4-multigroup-deployment.md](reviews/v4-multigroup-deployment.md)）：已部署卡显示“停用…”（每 Provider 首卡一组动作）与 rev>1 的“回滚…”；同 Provider 的第二张草稿自动合并到其已有 active deployment，其它组保留。VM：`power_preview` rev1 → 选择 `fan_preview` 合并 rev2 两组，对话框 `更新部署 power_preview · 第 2 版 · 共 2 个控件组`，Hub/snapshot/Hook/App 均两组；Fan 滑块 commit → Provider patch ack → 动态值 70%。
- **回滚/停用 VM 验证与修复回归**（[v4-ui-merge-e2e.md](reviews/v4-ui-merge-e2e.md)）：回滚由 rev2 → 新 rev3 `rollbackOf=1`，仅保留一组，CC 一行、App 一卡；停用后 retired rev3、active=0、snapshot `providers=[]`、CC/页面移除、草稿保留、Provider 仍在线。首轮发现 O1（停用后预览区残留旧“已部署：…第2版”提示）、O3（回滚框未标当前版本）、O4（审批说明偏长）、O5（空态仍提示连接 Agent）；修复后 native3 真实 UI 回归：回滚框显示 `当前：第 2 版` 与可选 `第 1 版`；回滚/停用后顶部旧提示消失且 UIA 中 `SaDeployStatusText` 不再出现；空态为“还没有控件 / 批准并部署后会显示在这里。”；审批说明缩为两行。证据 `v4-polish-12..21-*.png`、`artifacts/build/v4-polish-*`。
- **O2 说明**：`fan_preview` 测试草稿自身同时包含动态 `duty` 滑块与静态 `v4.text("40%")`，所以显示“动态值 + 草稿写死的 40%”；ack 后 snapshot、Hook 与 App 动态值均为 70%，静态 40% 是测试草稿内容，不是同步错误。O6 窄预览对长内置文案显示省略号，标题和 ID 完整。
- **WinExe 无窗口自启与 CLI**：`0ff3d89` 将 Hub 改为 GUI 子系统并增加 `NativeConsole`；真实重启后 explorer 自动拉起 Hub，无 `WindowsTerminal/OpenConsole` 或可见窗口；重新打开 CC 显示部署组。VM 中 `--version`（`WinControlBar.Hub 1.0.0`）、`--help`、`autostart status/install/remove` 重定向输出全部 exit 0、不弹窗。最终 `ef42e4d` 修复 `build-release.ps1 Invoke-Capture` 对 GUI exe 的同步捕获后，最终包 clean build 成功。
- **其余 VM 项**（[v4-native-remaining.md](reviews/v4-native-remaining.md)、[hub-native-runtime-fixes.md](reviews/hub-native-runtime-fixes.md)）：两次真实重启自启与部署恢复 PASS；native 退出/重新接管 PASS（PID 不变、原生/恢复显示）；legacy v2 热态两轮 PASS（publish/lease/retire、legacy 行/磁贴到 v4 恢复）；冷首轮未在 retire 前显示，定位为 Hook 侧首次刷新/latest-only mailbox 消费时序，C# Hub bridge 探针显示 publish 后约 107ms 已推非空帧，未改 Hook，列已知边界。DPI 125% PASS；DPI 150% 因镜像只提供 100/125、强制注册表仍被钳到 125% 而环境不可达；High Contrast/触屏/笔/多指针本轮不做。
- **最终包与 VM 候选差异**：VM native3 使用 App DLL `E9FB8BA5…C82D`（修复候选，源码 `64869b3`）；之后 `ef42e4d` 只改发布脚本，最终包由干净提交重建，App DLL `A5DEC3B5…1C70`。App 行为源码相同，二进制哈希差来自程序集版本/构建元数据；最终包自身 verify/smoke 已通过。

## P5 迭代验收：Row 模板高度 / flex-fill / Provider 大组 / 全局活动徽标（v5，2026-12-29；被末节 v6 取代）

本节为最新最终状态；以上各节保留为历史迭代记录。实现与证据报告：[v4-legacy-rowframes-flexfill.md](reviews/v4-legacy-rowframes-flexfill.md)、[v4-hook-rowframes-groups-global-activity.md](reviews/v4-hook-rowframes-groups-global-activity.md)、[v4-app-rowframes-providergroups.md](reviews/v4-app-rowframes-providergroups.md)、[v4-p5-vm-verification.md](reviews/v4-p5-vm-verification.md)。

### 1. 最终包

- 源码 `65c0acd434e91713bb9ae358b45705617f3a5a47`，`dirty=false`，`builtAtUtc=2026-12-29T10:38:09Z`；`.runtime/release-v4.zip` **67,697,063 B**、456 条目，SHA-256 `9CF0601AE0746BD81686FEAE94DB0389BA9AA0C60AB6B9FF8AED683B45E3B9EA`；manifest SHA-256 `A18C89361940EB2CF17D661C9ED68C9B0F6C3E01477EE820041954D11F6870EF`，payload `178,122,843 B` / 454 files；verify **169 PASS**、smoke **127 PASS**（exit 均 0），日志 `artifacts/build/release-v4-*.log`、`release-native-*.log`。
- 组件：App exe `5F4D1A93F0F99F5DFA92E7D6396F8DF95D3620B48ACAF5641CBFC8D553DE2F07`（553,472 B）；App dll `6EC65E0DBE1D24D0A8FCE79FC3AE40B441AE79F9DA1B75432ED3F66443760CA0`（1,069,056 B）；Hub exe `5DD0E9B927C099F1B2C9CD59BE580B4C0B1C419060028368CFE8091655D00E11`（162,304 B）；Hub dll `AA11B71A416E1B64F1B51DDFEB65F6E6D2EA947538E9E8DB88BB10524F16B760`（14,848 B）；Hub Core `EAB69747FD0066FF31BB8555D5786B8DC1A56008A2B8C3F2EB735BABCEB263DE`（429,056 B）；Hook `A28FC6845CF6E39C036B0CE040FB3C90A03008BF7B877CECDE01ECDDF8CC0651`（1,286,656 B，`WinControlBar.Hook-v4-p5`）；legacy catalog `10E5E97057042CA6706AFBF45F61E79136EE1F859A2738BAE24DD68A57CFC08A`（1,386 B，version `2026.12.29.1`）。包内 `.py/.pyc/.pdb/.log`、About 命名条目、外部标识命中均 0。

### 2. 自动测试汇总

- Hub .NET：`hub-native-tests` 227、`hub-v4-tests` 2094、`hub-host-tests` 1044、`hub-hook-tests` 376、`hub-legacy-tests` **2393**，全 PASS；solution/host 0 warnings/errors。日志 `artifacts/build/v5-hub-*.log`。
- App：`app-v4-live` **21**、`app-v4-deploy` **21**、`app-v4-l10n` **2060**、`app-v4-lifecycle` **370**、`app-v4-draft` **64**、`app-v4-client` **18**、`app-v3-mcp` 55+231，全 PASS；App Release x64 0 warnings/0 errors。日志 `artifacts/build/app-next-*.log`。
- 原生 C++（guest MSVC）：`v2_catalog` **1336**、`v2_layout` **4291**、`v2_snapshot` **987**、`v2_outbox` **5018**；`v4_model` **437**、`v4_control` **512**、`v4_snapshot` **314**、`v4_primitives` **544**，全 PASS。Host Zig 参考 `v2_outbox` 5898。集成 Hook 构建 exit 0（仅既有 WinRT C4002 warning）。

### 3. 功能与实机结果（最终集成候选）

- **P2 固定 Row 高度**：v4 模板元数据/App 预览/Hook 统一为 `slider_row`42、`slider_with_state`42、`info_row`60、`action_tile`48、`split_tile`48 DIP。高度不入 blueprint/snapshot/props。App UIA 草稿帧高度与元数据一致；CC 像素实测 42/42/48/48/60，控件中心相对行中心偏差 ≤1.5 px（包含字体墨迹）。未来自由 Canvas 框架只保留扩展边界，未实现。
- **P1 legacy Row frame / `flex-fill`**：catalog `2026.12.29.1`，三模板 frame row/42；`flex-left` justify start，`flex-fill` space-between；未知 frame mode/非法高度/非法 justify 原子拒绝；flex 严格 `>=` 拒绝与 fill-slider 诊断。VM Light 像素：三行 42px stride 42；fill-4 单元 24/160/36/36、三 gap 均 34.0px、首尾贴边；fill-1 左右各 161px；fixed 24+8+254+8+64=358；真实 click/commit 到 Provider，retire 后 v4 恢复。
- **P3 Provider 大组**：v4 Hook 每非空 Provider 一个顶层 section，同 Provider group gap 4px 无分割线，跨 Provider 1px 主题线上下各 8px，单 Provider 无多余线，离线保持大组和 dim；挂载/卸载/回滚行数按 section 计数。App 已部署按 Provider 大组，Provider 在线行/回滚/停用每个一次，跨大组 1px 线无尾线；草稿预览不变。VM 实测两处 Provider 管理动作（回滚 rev3→rev4、停用 offline）成功。
- **P4 全局活动徽标**：五个交互原语无控件内等待标记/列；唯一 24×24 DIP 徽标由 renderer 挂在顶层 overlay/固定槽，不参与行流测量；只有 busy/pending 汇总与最后一枚清零控制显隐。**未强制单飞行**：延迟 ack Provider 实测 Power toggle 与 Fan slider commit 两 pending 重叠，两个 worker 重叠 1.385s 后各自 ack；Hook snapshot `pending=2→1→0`，徽标在最后才隐藏；控件位置/尺寸全程不变，仅 disabled 颜色与滑块本地预览按原语义变化，1/2/3 点周期 9/18/27 accent px。`active=2` 未单独打印日志为轻量观察项。
- **VM 覆盖/限制**：最终 P5 UI/模板/全局徽标/legacy flex-fill 实测为 Light、100% DPI；CC 注入窗口 UIA 子元素不可读，CC 指标用真实截图像素+Provider/Hub/Hook 日志，App 用 UIA+截图。Dark/125% 新几何仅主题资源/自动测试覆盖，未逐项实机。此轮之前已通过的 WinExe 无窗口登录自启、App 薄生命周期、合并/回滚/停用等仍有效。
- **候选与最终包**：VM native4 候选 App DLL `4FE3EB73…F8484`、Hub Core `48B5D6EF…24EC6`、Hook `A28FC684…0651`、catalog `10E5E970…FC08A`；最终提交 `65c0acd` 仅追加发布模板/脚本默认文件名并干净重建，App/Hub 因程序集版本元数据变为表中哈希，Hook/catalog 不变；最终包自身 verify/smoke 已通过。

## 最终 v6 验收：底部静态三点 / pending 正常着色 / 滑条 latest-wins（2026-12-29 20:08–21:05）

本节为最新最终状态；v5 及更早各节保留为历史迭代记录。实现/计划/证据：[v4-cc-activity-latest-wins.md](reviews/v4-cc-activity-latest-wins.md)、[v4-cc-activity-latest-wins-plan.md](reviews/v4-cc-activity-latest-wins-plan.md)。

### 1. 最终包

- 源码 `462b9de59f436de78934160a7ec64ab6fb4ae37f`，`dirty=false`，`builtAtUtc=2026-12-29T13:11:52Z`；`.runtime/release-v4.zip` **67,698,665 B**、456 条目，SHA-256 `1F6A49D149F5BB59E0BF702E57859ABA43B1C425AB4D6AB4F4FFDA06CD199945`；manifest SHA-256 `17769CE5BEDB43B7CB0F178916CB282205A8E2BE1653348F07BC35A54B54B51E`，payload `178,126,136 B` / 454 files；verify **169 PASS**、smoke **127 PASS**（exit 均 0）。日志 `artifacts/build/release-v4-*.log`、`release-native-*.log`。
- 组件：App exe `163E1A7AE142915ED6768A05097A09F4A0DABEC787FD7865E60560E8ADA8BEE2`（553,472 B）；App dll `9E63774CFFF61466A6C7491546598C2B761607CF05591E0298ACE5EF895D9464`（1,069,056 B）；Hub exe `CF1998B0E3E73EA8948F0FBB2E9D32D431AA3B718F17CFBFD40DB47F680C3F4C`（162,304 B）；Hub dll `42FFCB26159593103C293BE46A4C8733C52DB4A116288DCB0B4F9D539A6F4878`（14,848 B）；Hub Core `75AE43B69C08BC64A3671EA18B4297EB2CA5A6F7DCD615C0FB0A6A2E685EDF77`（429,056 B）；Hook `896CFDEFC609869C2EACCFA99CC3D182F0FAB02E502DE8FF53BA1372EA166746`（1,289,216 B，`WinControlBar.Hook-v4-p5-1`）；legacy catalog `10E5E97057042CA6706AFBF45F61E79136EE1F859A2738BAE24DD68A57CFC08A`（1,386 B，`2026.12.29.1`）。包内 `.py/.pyc/.pdb/.log`、About 名称条目、外部标识命中均 0。
- 最终 Hook 与 VM 实测 v6 候选是同一二进制产物（从 guest 安装目录复制到 `artifacts/build/WinControlBar.Hook-v4-p5-1.dll`，哈希 `896CFDEF…66746`）；最终提交只改发布默认文件名、模板/文档并干净重建 App/Hub，其哈希因程序集版本元数据变化；最终包自身 verify/smoke 通过。

### 2. 自动测试（v6）

- 仅改 Hook v4 源码/native tests，未改 Hub 协议/App/legacy；此前 Hub/App 测试与 v6 无关且仍全部通过。
- VM MSVC：`v4_model_tests` **505**（新增 latest-wins 用例）、`v4_control_tests` **512**、`v4_snapshot_tests` **314**、`v4_primitives_tests` **547 / 0 failures**；`ALL_NATIVE_TESTS_OK`；Hook 构建 exit 0（仅既有 WinRT SDK C4002 warning）。日志 `artifacts/build/v6-native-tests-run2.log`、`v6-hook-build.log`。
- `TestSliderLatestWinsPending` 覆盖：三连拖仅保留最新 queued；旧 ack 不回弹并提升新 opId/gesture/值；最终 ack 落权威；旧 ack 到达时正在拖动的新手势预览不被清；reject/timeout 提升 queued；最新值自身 reject/timeout 回权威且不重试。UI 源码断言：无旧 overlay/phase helper，存在 FooterHost/固定三点，按钮视觉 IsEnabled 不随 pending 变 false。

### 3. VM 真实 GUI（Light/100%，1476×874）

- **指示器**：旧右上 24×24 圆角徽标移除；新实现是追加到 `WinControlBar_FooterHost` 的纯 `TextBlock`，固定 24×24 占位、仅 Opacity 切换、无命中，位于任务管理器右侧。idle 与 pending 像素差分 footer 仅 x1235..1248,y786..788 的 36 px：3 个约 3×3 的纯黑点（最小 RGB 0,0,0），无背景/边框/圆/蓝色，邻近背景与 idle 相同；Dark 代码用近白 `#F3F3F3`（未实机 Dark），无轮换动画。verify 结束恢复 idle 无残留。
- **pending 不再像 offline**：Power 按钮 pending 填充 `(0,91,168)` 与 idle 完全相同（旧版浅蓝 `(78,141,193)`）；Fan pending 保持 accent 蓝 `(0,95,184)`（旧版灰≈131）；资格变化只在真实 offline/disabled/busy。按钮仍由逻辑守卫防重复，split 主/次独立保留。
- **latest-wins 实机**（延迟 4.5s provider，真实鼠标）：第一次拖 40→60 松手发 commit 60 op2→pending；首条 ack 前第二次拖 60→80，Hook 记录 `v4_commit_queued desired=80 opId=…:3` 不发 HTTP；provider 先收到并 ack 60（stateRev2/seq7）；Hook `v4_commit_promoted desired=80` 发 commit 80 op3；provider 收到并 ack 80（stateRev3/seq9）。截图像素 thumb 中心 1263.5→1284.8→1305.8；首条 ack 后 v6-08 仍 1305.5/显示 80 且底部三点仍在；最终 v6-09 仍 80、三点消失；最终快照 `duty stateRev=3 value=80 ackOpId=…:3`。`v4_activity_show active=1` 仅 46.519 一次、`hide` 仅 56.211 一次，中途不闪烁。
- **语义边界**：Provider 可能按序收到已发出的旧值 60 和新值 80，最终以最新权威值为准；中间更多拖动值只在 Hook 本机覆盖 queued，不发送中间 commit；最新值自身失败/超时回权威且不无限重试。鼠标 change 预览事件仍按既有节流规则，pending 期间 renderer 不发 change，不影响 commit 排队顺序。仅 Light 实机；Dark 颜色按代码未截图；无 Hub/协议/App/legacy 改动。
