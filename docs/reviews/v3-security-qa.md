# v3 安全 / QA 独立评审（D5 · D6 · M1 · M2）

> 对象：`docs/PLAN-v3.md` DRAFT-1；基线 `d1e849a`。依据 `docs/TEST-REPORT-v2.md`、`src/sdk/wcb/v2/*`、`examples/fan_sim/provider_v2.py`、`src/deckhub2/*` 与 App 基线源码。

## Verdict

**Revise — DRAFT-1 不通过，7 个 blocker。** 默认关闭、仅回环、Operator 审批、生成物仅作普通 Provider 的方向成立；但 D5/D6 把“MCP 工具面约束”写成对同用户 Agent 的隔离，协议、凭据、token 存储、清单校验、审批防篡改、受管进程均未冻结到可验收。B1–B7 修订并复审前不进入 M1/M2 实现。

## Blockers

1. **B1 同用户边界不成立（过度承诺）。** `deckhub2/api.py:440-450` 将 `http_token` 明文写入 `hub.json`；`:203-211` 除 health 外全部路由仅校验这一枚可发布 token。Agent、App、Hub 同为普通用户：Agent 可绕过 MCP 直读 `hub.json` 调 publish/state，可改 `%LOCALAPPDATA%` 下草稿与已安装文件，可解 DPAPI CurrentUser 密文，可改普通 config。故 D6“不能写 staging 以外/安装目录、不能直接批准”只是对守规客户端的通道护栏。修订：信任表如实降级，唯一硬边界是 Hook/Hub 只收 catalog 内数据且 staging 永不自动执行；若保留隔离承诺，须把 Agent 与 MCP 服务置于独立受限令牌/AppContainer，并用 ACL 隔离两份 token 与安装目录。
2. **B2 只读档无只读凭据，snapshot 过滤未冻结。** A1 用可发布 token 读 Hub，MCP 入口与持 token 客户端同进程，任一泄漏即升级为可发布。`/v2/snapshot` 即 `state.py:629-651` 的 `debug_snapshot()`，含 `providers[].instance` 等内部字段。要求 Hub 增发仅可 `GET /v2/health|snapshot|catalog` 的只读 token；App 只连 `http://127.0.0.1:<port>`，禁重定向/代理，拒 Agent 传入 URL/path/header；snapshot 用字段白名单重建并剔除 `providers`、`instance`，限大小并带截断标志；状态、审计、错误、日志永不回显任何 token，以金丝雀 token 搜全部出口验收。
3. **B3 token 落盘与监听生命周期。** 删去“DPAPI 或等价 ACL”：ACL 明文不等价。冻结为 `ProtectedData.Protect(DataProtectionScope.CurrentUser)`，禁 `LocalMachine`；`mcp-secret.json` 仅 `{v,alg,blob}`，同目录临时文件原子替换，ACL 仅当前用户（+SYSTEM）；解密失败、损坏或跨机不可解一律保持关闭并提示轮换，禁止明文回退。基线经 HKCU Run `--background` 自启（`StartupService.cs:34`），关窗仅 Hide 到托盘（`MainWindow.xaml.cs:115-120`）：每进程启动一律不监听，普通 config 即使被写 `mcpEnabled:true` 亦不生效；仅本会话 Operator 手势开启，档位默认只读；托盘隐藏须有可见指示且总开关可达（或隐藏即停）；退出、轮换、关闭须取消在途调用并断开 keep-alive，旧 token/session 后续立即 401/404；端口占用明确报错不静默换端口；App 提权时拒绝启用。
4. **B4 Streamable HTTP 子集未冻结。** 须在 DRAFT-2 写成协议矩阵：支持修订（明确 `2025-06-18`、`2025-11-25`，是否兼容 `2025-03-26`）、`initialize` 回显协商、`MCP-Protocol-Version` 校验、初始化前仅 `ping`；通知（含 `notifications/initialized`）回 202 空体；`Mcp-Session-Id` 256-bit 随机、绑 token 代次，轮换即失效（或明确无状态及“撤销会话”含义）；POST 仅 `application/json`，`Accept` 须含 `application/json, text/event-stream`，不支持 SSE 则恒回单 JSON，GET/DELETE 回 405+Allow；有 `Origin` 即拒（或仅精确白名单），`Host` 仅 `127.0.0.1:<port>`/`localhost:<port>`，查询串拒；拒 batch；未知方法 `-32601`、未知工具/坏参数 `-32602`、执行失败用结果 `isError:true`、id 原样回显；工具 `inputSchema` 全量 `additionalProperties:false` 且服务端复验；头/体/嵌套深度/并发/读超时上限。不得依赖需管理员 URL ACL 的 `HttpListener`，也不得用 netsh/提权解决；用 Kestrel 显式 `Listen(IPAddress.Loopback, port)` 或自管 TcpListener，首测非管理员冷启动。
5. **B5 清单、校验与 staging 未冻结。** manifest 中的 `runtime` 属 Operator 设置、`draftRevision/hash` 属 App 审批态，均不得由 Agent 写入，后者移入 App 审批记录。manifest 闭集：`schemaVersion/id/name/description/icon?/entrypoint/sdkApi/required*`，未知字段、重复键、尾随数据、NaN 全拒；文本限长并净化控制符与 bidi 覆盖；id 必等于目录名。文件改用固定槽枚举 `manifest|entrypoint|icon|readme`，仅 `custom-control.json`、`provider.py`、可选 `icon.png`、`README.md`；`update_file` 不收文件名/路径。现正则+realpath 不足：`a..b`、`ab.`、`con/nul/com1`、大小写碰撞、`provider.py:ads`、尾空格、短名均可撞名或越界；须句柄级逐段拒绝重解析点与硬链接，`CREATE_NEW`/原子替换，配额按实际占用并加草稿总数、创建速率、图标解码上限，拒 SVG。补全状态机转移与失效规则（写入即回 `draft`，待审可作废，批准后新版本另存）。撤回“与 Hub/catalog 同源或严格镜像”：validate 只验清单、文件、单文件 AST 语法；语法检查放一次性 `-I -B` 子进程限时限内存，绝不 import/exec/写 pyc；模板与原语一律标“由 Hub 发布时判定”。
6. **B6 批准后防篡改链条不闭合。** 点“批准”时应从已打开并校验的句柄生成 App 私有批准快照，记录 `{id,revision,manifestSha,files[{slot,name,size,sha256}],runtime{absPath,version,sha256},argv,approvedAt}`；从快照而非 Agent 可写 staging 复制并边拷边校验，安装为内容寻址版本；每次启动重算全部文件与解释器哈希，不符即拒启并标“已篡改”；待审或批准期间 MCP 写入、或磁盘重算哈希变化，即作废旧审并回 `draft`；审批对话框绑定 revision，变更须刷新重看；改 runtime 路径使旧批准失效；异常退出不自动重启。如实声明：同用户可同时改安装文件与记录，上述只防错配、竞态与漂移，不是防同用户恶意篡改。
7. **B7 受管运行时过度承诺且缺关键落点。** 任意 Python 即任意用户代码，import 白名单与 AST 只是提示；审批页须明示“等同以你的身份运行任意脚本，可读 hub.json、联网、起子进程”，删去“只可 import 标准库”的安全含义。App 持管理员令牌时拒绝启用 MCP 与运行；子进程须实测 Medium IL、无启用 Administrators 组。冻结：仅解析后的绝对 `python.exe`（拒 `py.exe`/shim），`UseShellExecute=false`、`ArgumentList`、`CREATE_NO_WINDOW`；`-I -B -X utf8 -u`（`-I` 忽略 `PYTHON*` 且不把脚本目录入 `sys.path`，`import wcb.v2` 须由 App 只读 launcher 注入打包 SDK 后 `runpy`，不能靠 `PYTHONPATH`）；环境从空白名单构造（`SystemRoot/WINDIR/TEMP/TMP` 指向每运行私有目录、`PATH` 仅 System32、`WCB_V2_HUB_FILE`），不继承父环境、不传 token。用 `CREATE_SUSPENDED→AssignProcessToJobObject(KILL_ON_JOB_CLOSE)→Resume`，App 崩溃即杀整树；Stop 先可选协作信号再限时杀树，不得假设 SIGTERM 优雅退出（`fan_sim:79-85` 仅注册 SIGINT/SIGTERM，Windows 控制台事件为 SIGBREAK）；Stop 后 Hub 需等 6 s lease 过期，不得宣称即时 retire 或无残留。另需 stdout/stderr 双读防死锁、日志限长轮转、ANSI/控制符清洗、同 id 及跨控件重复 provider id 的单实例约束、运行中拒卸载/升级、卸载残留清单。

## Non-blocking recommendations

- 内嵌 App 可行，前提是 App 恒为非提权且 B3/B4 落地；若未来 App 需提权，应拆出低权 MCP helper。
- 客户端片段含 token，优先给支持环境变量注入的写法，绝不自动写其他客户端配置；剪贴板与截图同样视为明文暴露面。
- 失败鉴权限速、审计环上限、旧缓冲区清零、禁把异常头写入 EventLog/崩溃转储；MCP 设置变更不要触发 Hook reload signal。
- D7：基线 `ConfigService.Load/Save` 强类型往返会丢未知字段，须 `[JsonExtensionData]` 或显式迁移并加回归。

## Required gates/tests

- **V0 增补**：先提交并评审 `docs/spec/mcp-v3.md`（B4 协议矩阵、工具 JSON Schema、manifest v1、固定文件名与配额、状态机、批准记录、环境白名单），计划引用它；未冻结不写 M1/M2 代码。路径策略、清单校验、JSON-RPC 分派、哈希链等纯逻辑须有 C# 自动化测试，不能只靠 UI 手测。
- **M1 追加证据**：用官方 MCP SDK 客户端或两个独立客户端真实完成 initialize→tools/list→tools/call；原始 HTTP 反例覆盖 B4 每个状态码与错误码；`Get-NetTCPConnection -LocalPort 47893` 仅见 `127.0.0.1`、外网接口不可达、无防火墙规则；干净机非管理员启动；提权 App 拒绝；登录自启 `--background`、关窗到托盘、显式退出、轮换、关闭五态各测已有 keep-alive 与在途调用；DPAPI 失败与损坏；第二本地用户 icacls 读取失败；金丝雀 token 与 Hub token 不出现在响应/日志/审计/配置/截图；慢头、超大或深嵌套 JSON、并发调用、端口占用、双实例。
- **M2 追加证据**：ID/文件名矩阵（上述特殊名）、junction/symlink/硬链接、ADS、配额边界与 UTF-8 多字节、并发写冲突、磁盘直改在 validate/批准/安装后各时点重算；批准后换草稿与换 runtime 不生效；已安装文件被改后启动被拒；AST 炸弹限时；子进程环境转储无 token/无父秘密、`whoami /groups` 为 Medium IL、强杀 App 后子与孙进程 2 s 内消失、Stop 树杀 ≤5 s、20 次启停、输出洪泛不死锁、重复启动被拒、运行中卸载被拒、卸载残留清单；E2E 由测试夹具单独启动 Hub，验证 App 不拉起 Hub、Provider 仅出现在 Hub 且受 catalog 拒绝权。
