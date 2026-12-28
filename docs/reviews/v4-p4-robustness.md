# v4 P4 稳健性补完报告：跨进程草稿 CAS/锁、MCP inputSchema、P4 本地化审计、官方 MCP SDK 互操作

- 日期：2026-12-28 15:53–16:12（+08:00）
- 范围：仅源码与测试；**未**使用 VM、**未** git commit
- 约束遵守：未改 Hook/Python/V4HubClient/SliderAreaPage/ControlDraftPreviewLoader；`Loc.cs` 未由本 agent 改动（app-v4-live 自行新增 `cg_v4_pending`/`cg_v4_busy`，本报告只读校验）
- 结论：**四项任务全部完成，相关测试与 App x64 Release 构建全部通过；无阻塞。** 另列 8 条残余边界/观察（见 §6）

## 0. 结果总览

| # | 项目 | 结果 | 关键证据 |
|---|---|---|---|
| 1 | 跨进程草稿 CAS / 互斥锁 | **PASS** | `tests/app-v4-draft`: **63/63**（新增 8 项并发测试，含真实子进程竞争）；CAS 单胜者、create 单胜者、配额 64 不超、读写并发 0 撕裂/0 错误 |
| 2 | MCP `inputSchema` 精确化（kind↔props） | **PASS** | 8 条 `allOf/if/then` 条件；`tests/app-v3-mcp`: **55/55 + 231/231**；官方 SDK 探针用 `jsonschema` 验证合法接受/错配拒绝 |
| 3 | P4 英文/错误/损坏/空/加载 UI 审计 + 测试 | **PASS（审计项）** | `mcp_*` 54 键、`cg_*` 34 键中英齐全、en 无 CJK；`McpPage` 补 `Loc.LanguageChanged` 实时切换；`tests/app-v4-l10n`: **765/765**；草稿列表失败路径 fail-closed 且不暴露路径/token（2 条 app-v4-live 侧观察见 §3.3/§6） |
| 4 | 官方/第三方 MCP 客户端互操作 | **PASS（官方 SDK）** | 官方 `mcp==2.4.1`（本地 `.runtime/mcp-interop-venv`）：readonly **12/12**、draft **33/33**；token 未进入输出/结果/日志 |
| 5 | 构建与日志 | **PASS** | App x64 Release 全量重建：**0 warnings / 0 errors**；日志见 §5 |

## 1. 跨进程草稿 CAS 与互斥锁（任务 1）

### 1.1 设计（`src/app-v3/Drafting/ControlGroupDraftStore.cs`）

- **租约对象**：`tmp/store.lock`（固定纯文件名，位于已校验的 `tmp/` 下）上的独占句柄：`FileStream(OpenOrCreate, ReadWrite, FileShare.None, FileOptions.DeleteOnClose)`。该文件**从不读取、不写入、不信任其内容**，只是内核互斥的会合点。
- **互斥语义**：六 public 操作（`ListDrafts/ReadDraft/CreateDraft/UpdateDraft/ValidateDraft/RequestReview`）在 `lock(_gate)` 内统一先获取跨实例/跨进程租约，方法结束（含异常）释放：
  - **写操作**：`UpdateDraft` 的「读当前 → 校验 `baseSha256` → 校验新信封 → 写 envelope → 写 meta」整段在租约内，因此 CAS 检查与提交原子一致；`ValidateDraft/RequestReview` 的读-判-写同样串行化；`CreateDraft` 的重名检查、64 配额检查、staging/`Directory.Move` 也在租约内（并发 create 不可能越配额）。
  - **读操作**：`ReadDraft/ListDrafts` 也获取同一独占租约，因此不会在 `UpdateDraft` 的 envelope/meta 两次原子替换之间读到「新 envelope + 旧 meta」而误报 `draft_corrupt` 或读到半写内容。
  - 同实例线程仍由既有 `_gate` 串行；同进程多实例与多进程由文件租约串行。
- **有界退避与超时**：1ms 起、×2 增至 20ms 上限，另加 0–2ms 抖动；默认总超时 `DefaultLockTimeoutMs = 5000`，构造可选参数 `TimeSpan? lockTimeout`（上限 `MaxLockTimeoutMs = 30000`；≤0 或 NaN 视为立即尝试）。超时抛出闭集错误码 **`store_busy`**（`ControlDraftStoreException` 消息不含路径；MCP 后端经 `SafeCodeOrNull` 映射为 `isError=true, error.code="store_busy"`）。
- **路径安全（保留并加强）**：
  - 每次尝试先 `EnsureLayout()`（拒绝 root/drafts/tmp 的 reparse/非目录）与 `EnsureNoReparseChain(lockPath, includeSelf:false)`；
  - 以 `TryReadAttributes(lockPath)` 预先拒绝 reparse point、目录或其它非普通文件（`path_unsafe`）；
  - 打开句柄后再 `ReadAttributes` 复核目录/重解析属性，避免检查与打开之间被替换；
  - 锁文件名为固定普通名，不接受外部 id/路径片段，无 ADS（`:`）、大小写别名或尾点输入面；Windows 路径别名（大小写/8.3/相对路径）最终指向同一 `store.lock` 文件，仍互斥。
- **崩溃/残留恢复**：`DeleteOnClose` 在持有进程死亡或正常关闭时由内核删除租约文件并释放句柄；正常释放另做 `File.Exists + File.Delete` 兜底（若后继已抢到租约，删除因 sharing 被拒并留给后继关闭时清理）。若崩溃留下 0 字节 `store.lock`，下一次获取用 `OpenOrCreate` 正常打开并在关闭时清除，**不会被误判为已加锁**。竞争中的后继在旧持有者关闭后重新 `OpenOrCreate` 创建新文件，不存在「删除旧文件与后来者打开」的竞态裂缝（删除被独占共享模式阻止）。
- **未降低的安全/配额/fail-closed**：未新增 public 方法（反射测试仍只允许 6 个 public 方法）；未引入进程/脚本/网络原语（静态禁用词扫描通过）；64KiB 信封、64 草稿配额、16KiB meta、双字节上限、canonical 字节 SHA、`draft_corrupt`/`path_unsafe`/`quota_exceeded`/`base_sha_mismatch` 等既有错误语义全部保持；只读启动/Draft 关闭不创建草稿目录的行为不变（`McpRuntimeService` 未改，MCP 测试断言仍通过）。

### 1.2 新增并发测试（`tests/app-v4-draft/Program.cs`，+8 项，子进程模式 `--worker`）

| 测试 | 验证内容 |
|---|---|
| `concurrency.same_process_multiple_stores_serialize_cas` | 同进程 8 个独立 `ControlGroupDraftStore` 实例并发 `UpdateDraft` 同一 base：仅 1 个成功，其余仅 `base_sha_mismatch`/`store_busy`；最终内容与磁盘 envelope SHA 均为胜者；`tmp` 为空 |
| `concurrency.multiprocess_update_cas_single_winner` | 6 个真实子进程同一 barrier 并发 CAS：1 胜 5 败（`base_sha_mismatch` 或 `store_busy`）；envelope/meta/读取三方一致；仅 2 个 JSON 文件 |
| `concurrency.multiprocess_create_race_single_winner` | 6 个子进程并发创建同一 id：1 胜，其余 `draft_exists`/`store_busy`；仅 1 个目录，胜者信封 SHA 与磁盘一致且校验通过 |
| `concurrency.multiprocess_quota_enforced_under_lock` | 预置 63 条后 2 个子进程并发抢最后 1 个配额：仅 1 条成功，另一条 `quota_exceeded`/`store_busy`；总数严格 64、无第 65 个目录 |
| `concurrency.multiprocess_readers_never_observe_partial_update` | 3 写子进程 CAS 循环 + 2 读子进程循环 `ReadDraft/ListDrafts` 2.4s：最终日志 `okWrites=279 mismatches=4 busyWrites=0 writeErrors=0 reads=384 readErrors=0`；0 `draft_corrupt`/0 撕裂；结束时 `tmp` 空且仅 2 个 JSON 文件 |
| `concurrency.busy_lock_fails_closed_then_recovers` | 子进程以普通独占句柄持有 `tmp/store.lock`；父进程（250ms 超时）对 Read/Update/Create/List 全部得 `store_busy`，每次等待有界；状态未变；释放后首个操作成功并清掉残留锁文件 |
| `concurrency.killed_lock_holder_recovers_via_os_handle_close` | 强杀持锁子进程：OS 关闭句柄后租约立即释放（残留 0 字节文件可被下一次操作正常打开并清理），Read/Update 成功，`tmp` 空 |
| `concurrency.lock_path_unsafe_objects_rejected` | 把 `tmp/store.lock` 换成目录或 junction：Read/Update/Create/List 全部 `path_unsafe`，junction 目标目录零写入；移除后恢复 |

旧 55 项测试（布局/损坏/路径/保留名/配额/反射/仅 JSON 文件/临时目录清空等）全部保持通过 → **63/63**。

## 2. MCP `inputSchema` 精确化（任务 2）

文件：`src/app-v3/Mcp/ControlGroupDraftTools.cs`

- 新增 `KindPropsBranches` 作为唯一来源，同时生成：
  - 既有 `props` 的 `anyOf` 8 个闭集分支（保留给忽略 `if/then` 的旧客户端，行为向下兼容）；
  - `ItemSchema` 新增 `allOf`：8 条 `{ if: { properties: { kind: { enum: [K] } }, required: ["kind"] }, then: { properties: { props: <K 专属闭集 props schema> } } }`。
- 8 种 `kind` 与 props 精确配对，逐项对齐 `ControlV4Validator.PropsByKind` 与各 kind 的必填语义：
  - `v4.button`：Interactive + `variant,glyph,label`，`required:[]`，`anyOf:[required glyph | required label]`；
  - `v4.state_button`：上者 + `checked,busy`；
  - `v4.split_state_button`：上者 + `moreGlyph,moreEnabled`；
  - `v4.icon`：`visible,glyph,size,tone,automationName`，required `[glyph]`；
  - `v4.text`：`visible,text,typography,tone,maxLines,automationName`，required `[text]`；
  - `v4.slider`：Interactive + `busy,min,max,step,value,unit,showValue`，required `[min,max,step,value]`；
  - `v4.slider_trailing_button`：`anyOf` 两支 —— `mode=click`（required `[mode,glyph]`，无 `checked`）与 `mode=toggle`（required `[mode,glyph,checked]`）；
  - `v4.spacer`：`visible,width,grow`，required `[]`。
- 所有对象层仍 `additionalProperties:false`；根 `required/properties`、id/slot/envelope/items/模板/数值上限未变；**只收紧描述、不增加执行能力**，服务端 `TryValidateArguments`/后端执行逻辑完全未改。
- 测试同步（`tests/app-v3-mcp/Program.cs`）：
  - `AuditSchemas` 增加 `AuditKindPropsConditionals`：逐条校验 `if` 只 pin 一个 kind、`then` 只细化 `props`、8 个 kind 恰好各覆盖一次、条件分支通过既有闭集/类型审计；
  - `AuditKindPropsShape` 按 kind 精确核对 props 属性集、required、按钮 `glyph|label` 的 anyOf、trailing 的 click/toggle 两分支（含 `checked` 禁/必填）；
  - 官方 SDK 探针用 `jsonschema 4.26.0 (Draft202012Validator)` 对真实 `tools/list` 返回的 `inputSchema` 做语义验证：合法 create 参数通过；`v4.icon` + 仅 `text` props 被拒（错配）；`props.xaml` 被拒（闭集）；顶层多余参数被拒。

## 3. P4 英文 / 错误 / 损坏 / 离线 / 截断 UI 审计（任务 3）

### 3.1 `McpPage`

- `ApplyLanguage/Sync/UserError/ShowDraftError` 的全部可见文案（标题、说明、状态、权限三态、Draft 开关说明、确认对话框标题/正文/按钮、连接配置、显示/隐藏/复制/轮换、错误提示、复制/轮换提示、底部说明）均经 `Loc.T`（`L(...)`），本轮核对全部键在 zh/en 均存在且 en 无 CJK；错误码到文案映射覆盖 `elevated_app_refused`/`port_unavailable`/`server_start_failed`/`secret_*`/通用与 `mcp_draft_err`。
- 修改 `src/app-v3/Views/McpPage.xaml.cs`（+7 行）：`OnLoaded` 订阅 `Loc.LanguageChanged`、`OnUnloaded` 退订，新增 `OnLanguageChanged` 经 DispatcherQueue 调 `ApplyLanguage`，与其余页面一致，MCP 页驻留时切换语言也会即时重译。
- 无硬编码英/中文案进入 UI（`"••••••••••••••••"` 为密钥掩码、`"<redacted-token>"` 为构建配置时的占位符，均非遗漏文案）；`SettingsPage` 的 MCP 行属「高级与诊断」技术信息（`running/endpoint/level/tools` 与审计日志），静态标签已本地化。

### 3.2 `Loc.cs` 与 l10n 测试

- `Loc.cs` 当前 zh 294 键 / en 293 键；`mcp_*` **54 键**在 zh/en 成对齐全，`cg_*` **34 键**（含 app-v4-live 新增 `cg_v4_pending`/`cg_v4_busy`）成对齐全；所有 `mcp_*`/`cg_*` 的英文值非空、非键名、**不含 CJK**，中文值非空。本 agent **未改 `Loc.cs`**，无需补 P4/MCP 遗漏英文。
- `tests/app-v4-l10n/Program.cs` 新增第 11 节（+114 行，纯只读）：
  1. 解析 `Loc.cs` 的 `GetZh`/`GetEn` 两张映射；校验 `mcp_*`、`cg_*` 键集合成对、英文无 CJK、值非空；
  2. 只读扫描 `McpPage.xaml.cs`、`SliderAreaPage.xaml.cs`（app-v4-live 负责，只读）、`SettingsPage.xaml.cs` 中所有字面量 `L("...")`/`Loc.T("...")` 键，要求在中英两图均能解析且 en 无 CJK、zh 非键名——后续任何 P4 新文案若只加中文或漏键会直接失败；
  3. 对权限三态、Draft 确认对话框（不执行/回只读/需重连）、Draft 失败保持只读、草稿加载/空/错误/验证失败/状态未知等英文与中文关键文案做精确断言（锁定语义，防止误改成弱化措辞）。
  - 结果：**765/765 checks passed**（日志见 §5）。

### 3.3 草稿列表状态审计（只读，不改 app-v4-live 文件）

对象：`src/app-v3/Views/ControlDraftPreviewLoader.cs`（16:04:48 快照）+ `SliderAreaPage.xaml.cs` 草稿渲染段（`RenderDraftsState`，16:05:24 快照）。

| 状态/场景 | 行为（审计结论） |
|---|---|
| 加载中 | `ControlDraftLoadState.Loading` → `cg_drafts_loading`（中英）；仅 Loading 时禁用刷新按钮 |
| 空（Draft 从未开启/无草稿/root 不存在） | 不构造 store、不创建 root；`cg_drafts_empty`；无路径/token |
| 全部损坏 / 部分损坏 | `store.ListDrafts()` 任一草稿损坏即抛 `draft_corrupt` → loader 整体 `Error`，UI 只显示通用 `cg_drafts_error`（「暂时无法读取待审草稿，请稍后重试。」/“Review drafts are unavailable right now. Try again later.”），**不显示任何损坏详情、路径、token、异常消息**；**fail-closed** ✓ |
| 不可读/IO/超时/Busy | 同一 `catch` → `Error` 通用文案；`_draftSignature=null` 使下一次轮询重新读取并可自动恢复 |
| 非规范/哈希不符/meta 不一致 | 由 store 校验拒绝 → 同上 Error；不渲染半成品卡片 |
| 数据内容 | 标题/ID/模板为纯文本 `TextBlock`（不解释标记）；预览只读（`IsHitTestVisible=false`）；loader 不读取任何密钥/token、不触网、不执行 |
| 语言 | 所有状态/徽标/验证/回退文案（`cg_*`）走 `Loc.T`，中英齐全；en 无 CJK（l10n 测试保障） |

**仅记录、未修（app-v4-live 范围）：**
1. 部分损坏时整表进入 Error，健康草稿也被一并隐藏（无逐卡隔离/降级）；这是 fail-closed 的可接受取舍，但 UX 上无法从 UI 得知「仅一条坏」。
2. loader 在 `root` 与 `drafts` 已存在但 `tmp` 缺失时会 `new ControlGroupDraftStore(root)`，构造器会补建 `tmp`（UI 读路径的轻微目录副作用；**root 不存在时绝不创建 root**，也不违反 MCP 只读启动懒加载）。
3. 本 agent 未运行 VM 实机 UI；English/损坏/离线/截断实机截图与交互留待 lead / app-v4-live 验证。

**范围外既有 l10n 缺口（未改，仅报告）：** `Loc.cs` 中 zh 有 `ca_dlg_save`（“保存”），GetEn 无对应键 → 英文下 `CustomActionsPage` 编辑弹窗主按钮会显示字面键名。属 P1 自定义按钮页、非 P4/MCP；按写入范围未触碰，建议 P1 l10n 跟进补 `"ca_dlg_save" => "Save"`。

## 4. 官方 / 第三方 MCP 客户端互操作（任务 4）

- **环境**：系统 Python 3.14.7 起初 `import mcp` 失败（未装）；未改全局环境，在仓库运行时目录创建 **`.runtime/mcp-interop-venv`**（本地 venv，`uv pip install mcp jsonschema`）：**官方 MCP Python SDK `mcp==2.4.1`** + `jsonschema==4.26.0`（pypi 可访问）。重建命令：`python -m venv .runtime/mcp-interop-venv && uv pip install --python .runtime/mcp-interop-venv/Scripts/python.exe mcp jsonschema`。
- **探针与宿主**（新增，均不打印 token）：
  - `tests/app-v3-mcp/Program.cs` 增加 `--serve` 互操作宿主模式：启动真实 `McpRuntimeService`（临时 secret 路径、临时草稿根、ephemeral loopback 端口、`elevatedCheck=()=>false`），`--draft` 时显式 `SetDraftAuthoringEnabled(true)`；token 经临时工作目录 handoff JSON 交给探针（仅管道/私有临时文件，stdout 只打印 `READY <port>`，退出删除 handoff）。
  - `tests/app-v3-mcp/interop_mcp_sdk.py`：使用官方 SDK `mcp.client.streamable_http.streamable_http_client` + `mcp.client.session.ClientSession`（非自写 HTTP 客户端）连接 App 端点；`jsonschema` 对真实 `inputSchema` 做语义校验；全程对回显做 token 泄漏检查。
  - `tests/app-v3-mcp/run_mcp_sdk_interop.ps1`：依次跑 readonly / draft 两个宿主，收集输出、二次检查探针输出无 token（命中则 `token_leak_in_probe_output=True` 并失败），清理临时目录。
- **结果（`mcp 2.4.1`，日志 `artifacts/test-v4-p4-robust-interop.log`）**：
  - **readonly：12/12 PASS** — `initialize` 成功，`serverInfo.name=wincontrolbar-v4`，协商 `protocolVersion=2025-06-18`（SDK 握手请求的是其 `LATEST_HANDSHAKE_VERSION=2025-11-25`，服务端降级协商，SDK 的 `HANDSHAKE_PROTOCOL_VERSIONS` 接受 2025-06-18）；`tools/list` = 3 个 `wcb_*`；`wcb_status` 经 SDK 调用成功（`content.text=wcb_status_ok`，`structuredContent.mcp.enabled=true`）；`control_group_draft_list/create`、`custom_control_create` 均被 `-32602 Unknown tool` 拒绝；结果中无 token。
  - **draft：33/33 PASS** — `tools/list` = 3 读 + 6 草稿（顺序一致，无 legacy/approve/install/run 等工具名）；9 个 schema 根均 `type:object, additionalProperties:false`；`jsonschema` 合法参数通过、kind↔props 错配（`v4.icon` + 仅 `text`）拒绝、`props.xaml` 拒绝、顶层多余参数拒绝；`create → read → update(base1→base2) → 旧 base update → isError base_sha_mismatch → validate(ok) → request_review(ready_for_review) → list(summary 无 envelope)` 全通；`id="../escape"`、多余参数 → `-32602`；`control_group_draft_approve`/`custom_control_create` → `-32602 Unknown tool`；结果中无 token；`token_leak_in_probe_output=False`。
- **说明/边界**：App 端点是 MCP Streamable HTTP 的 JSON-response 子集（无 GET SSE 流、无 DELETE 终止、仅协议 2025-06-18），SDK 2.4.1 对 `DELETE /mcp`→405 与无 SSE 正常容忍；未测 stdio（App 设计不提供）、未逐个测其它第三方客户端或要求服务端主动 SSE 推送的客户端。

## 5. 测试与构建命令 / 日志

全部在 app-v4-live 最后编辑（16:05:24）后的树快照上执行：

| 命令 | 结果 | 日志 |
|---|---|---|
| `.runtime\dotnet\dotnet.exe run --project tests/app-v4-draft/ControlGroupDraftStoreTests.csproj -c Release` | 63 passed, 0 failed | [test-v4-p4-robust-draft.log](../../artifacts/test-v4-p4-robust-draft.log) |
| `.runtime\dotnet\dotnet.exe run --project tests/app-v4-l10n/AppV4L10nTests.csproj -c Release` | 765/765 checks | [test-v4-p4-robust-l10n.log](../../artifacts/test-v4-p4-robust-l10n.log) |
| `.runtime\dotnet\dotnet.exe run --project tests/app-v3-mcp/McpTests.csproj -c Release` | P1 55/55 + P4 231/231 | [test-v4-p4-robust-mcp.log](../../artifacts/test-v4-p4-robust-mcp.log) |
| `powershell -NoProfile -ExecutionPolicy Bypass -File tests/app-v3-mcp/run_mcp_sdk_interop.ps1` | readonly 12/12 + draft 33/33；`INTEROP_RESULT: PASS` | [test-v4-p4-robust-interop.log](../../artifacts/test-v4-p4-robust-interop.log) |
| `.runtime\dotnet\dotnet.exe build src/app-v3/WinControlBar.App.csproj -c Release -p:Platform=x64 --no-incremental` | Build succeeded, **0 Warning(s), 0 Error(s)** | [v4-p4-robust-build.log](../../artifacts/build/v4-p4-robust-build.log) |
| 汇总 | 见文件 | [test-v4-p4-robust-summary.log](../../artifacts/test-v4-p4-robust-summary.log) |

## 6. 残余风险 / 未完成事项（如实记录）

1. **VM 实机未跑（非本 agent 范围）**：P4 英文界面、损坏草稿、离线/截断、暗色/高对比、DPI 与真实 UIA 未由本 agent 实机验证；按分工由 lead / app-v4-live 后续执行。本报告仅源码/单测/宿主侧 HTTP 证据。
2. **`ValidateTool` 两步非单一快照**：`V2McpReadBackend.InvokeDraft` 的 `ValidateTool` 分支先 `store.ValidateDraft(id, base)` 再 `store.ReadDraft(id)`，两次各自拿锁；两步之间若有并发 `UpdateDraft`（同进程多线程或另一进程），返回的 `draft` 可能是更新后的提交（validation 已被清空）而校验结果对应旧 base。两步各自一致、无越权（validation 不是 approval，update 本就清 validation），但非严格线性化；如需严格快照需给 store 增组合 API（会改动 public 反射契约，本次未做）。
3. **读操作需要 `tmp/` 临时写权限**：为阻止读到 envelope/meta 跨提交，`ReadDraft/ListDrafts` 也取独占租约并在 `tmp/` 创建瞬时 `store.lock`；若草稿根在只读介质或 ACL 拒绝写 `tmp/`，读会 fail-closed 为 `store_io_error`（此前可纯读）。在 App 自有的 `%LOCALAPPDATA%` 可写目录无影响。
4. **同用户恶意进程可持锁 DoS**：同用户进程可长期占住 `store.lock`，使操作在 5s 有界超时后返回 `store_busy`；符合 PLAN §13.6 不宣称隔离同用户恶意进程的威胁模型，不构成写入绕过（拿不到租约不会写）。
5. **无 delete API**：`ControlGroupDraftStore` 没有删除方法，任务所述「delete 等修改」的保护覆盖现有全部修改操作（Create/Update/Validate/RequestReview）；未来若加删除必须复用同一租约。
6. **预览 UI 的两条观察**（app-v4-live 文件，仅报告未修）：部分损坏时整表 Error 隐藏健康草稿；loader 在 root+drafts 存在但 tmp 缺失时会补建 tmp。
7. **范围外 l10n 缺口**：`ca_dlg_save` 仅 zh 定义、en 缺失（`CustomActionsPage` 编辑弹窗按钮；非 P4/MCP），未在本次改动范围。
8. **互操作探针依赖本地 venv**：`.runtime/mcp-interop-venv` 是本机 `.runtime` 产物（不入库）；无该 venv 时需按 §4 重建，或仅跑 `tests/app-v3-mcp` 的 C# 断言。App MCP 仅实现 Streamable HTTP JSON-response 子集与协议 2025-06-18，主动 SSE/新协议专属能力客户端未覆盖。

## 7. 本次改动文件（p4-robust）

- `src/app-v3/Drafting/ControlGroupDraftStore.cs` — 跨进程/跨实例文件租约、有界退避超时 `store_busy`、崩溃/残留/路径安全处理；六操作全部在租约内
- `src/app-v3/Mcp/ControlGroupDraftTools.cs` — `ItemSchema` 新增 8 条 kind↔props `allOf/if/then` 精化，`PropsUnion` 由同一 `KindPropsBranches` 生成
- `src/app-v3/Views/McpPage.xaml.cs` — `Loc.LanguageChanged` 订阅/退订与实时重译
- `tests/app-v4-draft/Program.cs` — `--worker` 子进程模式 + 8 项并发/锁测试
- `tests/app-v3-mcp/Program.cs` — kind↔props 条件 schema 审计；`--serve` 互操作宿主
- `tests/app-v4-l10n/Program.cs` — 第 11 节 P4/MCP 中英键覆盖与只读源码扫描
- `tests/app-v3-mcp/interop_mcp_sdk.py`（新） — 官方 MCP Python SDK 探针（readonly/draft）
- `tests/app-v3-mcp/run_mcp_sdk_interop.ps1`（新） — 两档宿主 + 探针编排与 token 泄漏检查
- `docs/reviews/v4-p4-robustness.md`（新，本文件）
- `artifacts/test-v4-p4-robust-{draft,l10n,mcp,interop,summary}.log`、`artifacts/build/v4-p4-robust-build.log`（新）

## 8. 追加（P5 并行测试，2026-12-28 19:34–20:05）：草稿锁偶发 `store_io_error` 根因与修复

- **现象**：`tests/app-v4-draft` 的 `concurrency.multiprocess_readers_never_observe_partial_update` 初跑/复跑偶发 `store_io_error`（62/63；`artifacts/build/p5-tests-app-v4-draft-initial-fail.log` reader 命中、`p5-tests-app-v4-draft-rerun1-fail.log` writer 命中），随后数轮又通过。
- **根因（已用独立探针复现）**：锁获取对 `tmp/store.lock` 使用 `OpenOrCreate + FileShare.None + DeleteOnClose`。高竞争下竞争者除了收到 `IOException 0x80070020`（ERROR_SHARING_VIOLATION，原逻辑会重试），还会收到 `UnauthorizedAccessException 0x80070005`（ERROR_ACCESS_DENIED）：holder 释放时 DeleteOnClose 令牌处于 delete-pending 交接窗口，`CreateFile` 可返回 ACCESS_DENIED。探针 4 进程×5s×~300µs 持有：每进程约 3.4–3.7k 成功、41–43k sharing violation、**350–390 次 ACCESS_DENIED**。旧代码 `catch (UnauthorizedAccessException) { throw Error("store_io_error"); }` 立即失败且不重试；对令牌路径的 `File.GetAttributes` 瞬时错误同样直接映射 `store_io_error`。该窗口命中率不高，于是在数百次操作的读写并发测试中表现为偶发 1 次失败。
- **修复（保留 DeleteOnClose 协议的最小改动；不改 public API/配额/路径/超时语义）**：
  - 新增 `ProbeLockPath` 三态分类（PlainOrMissing / Unsafe / Unreadable），打开前、打开后均用它检查；目录/reparse 对象仍立即 `path_unsafe`；
  - `AcquireStoreFileLock` 把开锁时的 `IOException` 与 `UnauthorizedAccessException` 都当作有界竞争（jittered backoff ≤ `_lockTimeoutMs`）；捕获 Unauthorized 后再 `ProbeLockPath`，若确为被替换的目录/junction 仍报 `path_unsafe`；到达 deadline 统一 `store_busy`；
  - 打开后属性读取瞬时失败（Unreadable）释放令牌并按同一有界预算重试，不再抛 `store_io_error`；其余 `store_io_error` 站点未动。
- **回归测试**：新增 `concurrency.reader_only_lock_token_churn_has_no_spurious_errors`（6 个子进程纯读高频锁令牌 churn 1.8s）。旧映射 A/B 实测 `reads≈1128 errors=1 first=store_io_error`（且同轮 rw 测试也失败；见 [test-v4-p4-draft-lock-stability-ab-old-mapping.log](../../artifacts/test-v4-p4-draft-lock-stability-ab-old-mapping.log)）；修复后 `reads≈1118–1147 errors=0`。测试套件由 63 项增至 **64 项**。测试 worker 另加 env 门控 `WCB_DRAFT_DIAG_LOG`（未设置时零副作用）用于未来捕获异常栈。
- **稳定性（修复后二进制，源/测试 sha256 见日志头）**：**40 次连续整套运行全部 64/64 PASS，0 失败** —— 诊断期 28 次（8+20 连跑，带诊断 env，0 失败）+ 最终 12 次逐 run 记录于 [test-v4-p4-draft-lock-stability.log](../../artifacts/test-v4-p4-draft-lock-stability.log)。日志逐 run 记录 `INFO rw`（如 `okWrites=291 mismatches=2 busyWrites=0 writeErrors=0 reads=339 readErrors=0`）与 `INFO lock-churn`（`reads≈1125 errors=0`）。
- **一次误导性日志的说明**：19:46 首轮“修复后”10 连跑曾记录 4/10 失败；原因是随后做 A/B 对照时 `Copy-Item` 恢复了源码但保留旧 mtime，MSBuild 增量误判“已是最新”而未重编，实际仍运行旧映射二进制。clean 重编（产物时间 19:49:35）后 40 连跑 0 失败；该旧 10 连跑日志已被最终 12/12 稳定日志覆盖，旧映射失败证据单独保留在 `-ab-old-mapping.log`。
- **关于改用长期存在的 lock 文件**：固定不删的 `tmp/store.lock` 会直接撞坏 `tests/app-v3-mcp` 现有断言（`tmp directory empty after create`、`draft root holds only the two JSON state files`、最终文件清单，`tests/app-v3-mcp/Program.cs` 约 592/829/966–978 行），该测试不在本轮允许改动范围；`tests/app-v4-draft` 也有多处 `tmp` 为空/仅两份 JSON 断言。鉴于 DeleteOnClose + ACCESS_DENIED 重试已 40 连跑 0 失败，本轮保留最小修复；若坚持持久占位锁，需要同时放开 app-v3-mcp/预览层的目录布局断言，或将锁移出草稿根（引入路径别名与全局残留权衡），建议另行决策。
- **其他套件回归**：`tests/app-v3-mcp` 55/55 + 231/231，`tests/app-v4-l10n` 当前树 1377/1377，`tests/app-v4-draft` 64/64（`artifacts/test-v4-p4-robust-draft.log` 已刷新）。
