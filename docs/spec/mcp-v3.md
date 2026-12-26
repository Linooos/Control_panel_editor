# Spec：WinControlBar v3 本机 MCP 与只读投影

状态：**DRAFT-1（M1 编码前须复审冻结）**

## 1. 协议与传输

- 传输：MCP Streamable HTTP，使用 JSON 响应子集；首版不支持 SSE 流、server-initiated requests、batch。
- 协议修订：首版支持列表仅 `["2025-06-18"]`。`initialize` 携带客户端 requested `protocolVersion`；在列表内则回显，否则按 MCP 协商规则在 result 中回服务端支持值 `2025-06-18`（不直接抛 initialize error；不接受的客户端自行断开）。后续请求头 `MCP-Protocol-Version` 必须等于该会话协商值。
- 工作阶段与 session：首版为**有状态内存会话**。只有 `initialize` 可在无 `Mcp-Session-Id` 时调用；成功 response header 返回 256-bit 随机 `Mcp-Session-Id`，会话状态 `initialized=false` 并绑 token generation、协商协议版本。此后 POST 缺少 `Mcp-Session-Id` header → HTTP 400（JSON-RPC error -32600 可选 data.code=`session_required`）；格式无效/未知/已过期/已撤销 session → HTTP 404；在已初始化会话再次 `initialize` → HTTP 400 / JSON-RPC -32600（不得重建 session）。`initialized=false` 时只允许 `notifications/initialized`（202 空体，置 initialized=true）与 `ping`；`tools/list`、`tools/call` 等返回 JSON-RPC error `-32002 Server not initialized`。初始化后客户端仍可 `ping`。初始化后每个 POST 缺/错 `MCP-Protocol-Version` → HTTP 400（-32600）；其值必须是会话协商的 `2025-06-18`。
- 端点：`/mcp`，POST `Content-Type: application/json`；响应 `application/json`。`Accept` 须包含 `application/json` 与 `text/event-stream`（客户端标准要求）；服务端始终用单 JSON 响应，不产生 SSE。
- GET `/mcp` → 405 `Allow: POST`；DELETE → 405。session 仅内存、进程退出/关闭/轮换/降档即清除，不落盘；旧 session 后续请求 404。session 上限 16，新建淘汰最旧/空闲并断开；绑定 token 代次。
- 请求头：`Authorization: Bearer <token>`、`MCP-Protocol-Version`（初始化后必须匹配协商值）。带 `Origin` 一律 403；无 CORS。`Host` 只允许 `127.0.0.1:<port>`/`localhost:<port>`（测试同）。查询串/用户信息拒绝。
- 限制：请求头总量 ≤16 KiB、单请求体 ≤256 KiB、JSON 嵌套 ≤24、并发 ≤4、读/写超时 10s；超限 400/413/429/408，不返回部分执行。一次请求失败不得留下半写草稿（写工具原子替换）。
- 监听：Kestrel/TcpListener 显式 `Listen(IPAddress.Loopback, port)`；不使用需 URL ACL 的 `HttpListener`。端口占用显式错误，不自动换端口。App 非提权（Medium IL）才允许启用；每次 App 启动默认关闭，仅本会话 Operator 手势开启。

## 2. 认证与秘密

- token 256-bit CSPRNG，Base64Url 编码；响应/日志/审计只显示指纹前 8 hex 或掩码。
- 秘密存 `%LOCALAPPDATA%\WinControlBar\v3\mcp-secret.json`，DPAPI `ProtectedData.Protect(CurrentUser)`；文件闭集 `{v:"1",alg:"dpapi-currentuser",blob:"<base64>"}`；同目录临时文件+原子替换；ACL 当前用户+SYSTEM。解密失败/损坏/跨机 → 服务保持关闭并提示轮换，不回退明文。
- 设置文件中只可存非授权展示配置（服务端口等）与秘密密文；**启用状态、权限档位、被批准 runtime 路径不得从 `mcp-settings.json` 或普通 config 恢复**。每进程启动默认关闭+只读档；每会话开启后档位默认只读，升到草稿档、选择/更换 runtime 路径必须由本次 Operator UI 显式操作，仅存内存授权态。任何文件即使被普通编辑器写入 `enabled/level/runtime` 也不生效。权限档位改动/轮换/关闭撤销现有 session，下一请求失败；在途调用检查 generation。
- 审计：内存环形 200 条：时间(UTC ISO)、tool、结果码、耗时、token 指纹=`SHA-256(token)` UTF-8 hex 前 8 字符（不可逆、不等同 token 前缀）。不得记 token、Authorization、全文错误栈、草稿全文。失败鉴权按来源/IP 本机全局令牌桶限速（如 20 次/10s，超出 429）避免本地暴力尝试。
- JSON-RPC request `{jsonrpc:"2.0",id:string|number,method,params?}`；成功 `{jsonrpc:"2.0",id,result}`；错误 `{jsonrpc:"2.0",id,error:{code,message,data?:{code}}}`；notification 无 id 回 202。id 原样回显；batch 拒绝 HTTP 400/-32600。initialize result 固定 `{protocolVersion,capabilities:{tools:{listChanged:false}},serverInfo:{name:"wincontrolbar-v3",version}}`。tools/list 返回已启用档位允许的工具与全 inputSchema；call result 按 MCP `content/structuredContent/isError`。

## 3. JSON-RPC 错误

- 标准：Parse error -32700；Invalid Request -32600；Method not found -32601；Invalid params -32602；Internal -32603。
- 工具执行失败用 result `{content:[{type:"text",text:<安全摘要>}],isError:true,structuredContent:{error:{code,path?}}}`，不把未处理异常返回。
- HTTP：无/错 token 401；Host/Origin 拒绝 403；超限 413/429；端口未开启连接拒绝。初始化请求不因未 initialized 被拒。

## 4. 工具

所有 inputSchema 为闭集 `additionalProperties:false`、长度/枚举/pattern 限制，服务端复验。

### 4.1 只读档（默认）

| 工具 | 输入 | 输出（显式白名单） |
|---|---|---|
| `wcb_status` | `{}` | `schemaVersion:1, appVersion, mcp:{enabled,level,sessions?}, hub:{state,apiVersion,protocol,connected?,hookConnected,catalogAvailable,catalogVersion?,catalogHash?,leaseTtl?}`；不含 token/path/原始错误 |
| `wcb_catalog_describe` | `{}` | catalogVersion/hash、原语 ID/kernel/长度范围、模板 ID/kind/槽位或 limits；超过上限截断带 `truncated:true` |
| `wcb_snapshot_read` | `{}` | App 专用投影 `app/snapshot` 白名单 DTO；不含 providers[].instance/internal timing；≤64KiB；truncated 标志 |
| `custom_control_list` | `{}` | 草稿摘要 id/name/status/revision/hash/更新时间、安装批准摘要（无 token） |
| `custom_control_read` | `{id}` | 固定槽文件列表大小/SHA、manifest 安全摘要；单文件文本 ≤32KiB 可返回，超出提示 Operator 打开目录/截断 |

App 用独立只读 Hub token 向 `http://127.0.0.1:<port>` 请求；禁代理/重定向；不接收 Agent 提供 URL/path/header。

### 4.2 草稿档（Operator 显式升档）

| 工具 | 输入 | 行为 |
|---|---|---|
| `custom_control_create` | `{id,name,description?,iconGlyph?}` | 为全新 id 或无活动草稿的已安装 id 创建下一 revision 草稿 `authoring/<id>/<revision>/` 与 manifest/provider.py 模板；旧安装版本保留；该 id 已有 draft/ready 时拒绝 |
| `custom_control_update_file` | `{id,slot:"provider"|"manifest"|"readme",content,baseSha256}` | 只允许固定槽；CAS 冲突拒绝；写成功当前 revision 回 draft；已批准/安装旧 revision 不改；不写 runtime/revision/approval |
| `custom_control_validate` | `{id,baseSha256}` | 清单/文件/路径/大小/AST 语法检查；结果只读保存为 validation，不回写源码；不执行代码/import/写 pyc |
| `custom_control_request_review` | `{id,baseSha256}` | 置 ready_for_review，通知 App inbox；不批准 |

固定文件名规则、配额、路径转义见 `custom-control-v3.md`。MCP 绝不提供 approve/install/launch/stop/delete_installed 或任意 HTTP/shell。

`baseSha256` **冻结算法**：`SHA256("WCB.v3.draft.base.v1\0" || for slot in ("manifest","provider","readme") if present: uint16_le(len(slotAscii)) || slotAscii || uint64_le(len(bytes)) || bytes)`，小写 hex；`manifest`=`custom-control.json`、`provider`=`provider.py`、`readme`=`README.md`，内容为磁盘当前原始字节；空/缺槽不入选，出现未知槽/链接工件拒绝。测试向量：仅 manifest=`{}` 与 provider=`print(1)\n`（无 readme）→ `2dee61325537d99bc5b4c15de03af659a72c4fe0e9fbe727e9f398fc270e60ef`。审批库/运行记录原子临时文件替换+备份；不占草稿文件配额。

`inputSchema` 最终上限：`id` 正则+2..48；`name` 1..64 Unicode scalar（无首尾空白/控制/bidi）；`description` ≤256 scalar；`iconGlyph` 1..8 scalar（无控制/bidi）；`slot` 枚举 `manifest|provider|readme`；`content` 按槽上限（manifest 16KiB/provider 128KiB/readme 32KiB）UTF-8；`baseSha256` 必须 64 位小写 hex。`required` 在 manifest 中为 `{templates:[1..16 个模板 id 闭集字符], primitives:[1..32 个原语 id]}`，无未知字段，均只作文档声明。

成功返回固定 `structuredContent`：create/update → `{id,revision,baseSha256,state}`；validate → 再加 `validation:{ok,code?,path?}`（不包含源码/完整异常）；request_review → 同 update 且 `state:"ready_for_review"`。`revision` 正整数，`state` 枚举见自定义控件 spec。

## 5. App 只读 Hub 契约（与 MCP 共用）

Hub discovery 新增独立 `readToken`（32-byte hex）；仅可 `GET /v2/health`、`GET /v2/catalog`、`GET /v2/app/snapshot`。写 token 继续仅用于 Provider 写端点。读取请求须 Bearer readToken。

`/v2/app/snapshot` 根：

```json
{"schemaVersion":1,"seq":0,"capturedAt":"ISO8601",
 "hookConnected":true,"catalog":{"available":true,"version":"...","hash":"..."},
 "leaseTtlSec":6.0,
 "providers":[{"provider":"local.fan.v2","title":"Fan v2","online":true}],
 "rows":[],"tiles":[]}
```

- rows/tiles 只含展示所需字段，投影版本独立于 wire；不返回 `instance`、last_heartbeat、内部 epoch counters 等。
- `hookConnected` 来自 Hub 实际活动连接；`snapshot.connected` 的概念不暴露。
- Provider `online=false` 只在 TTL 后呈现；retire/删除就从列表消失。不提供未定义的离线 reason。
- 响应 ≤256 KiB；超限截断列表带 `truncated:true`；未知 schemaVersion 客户端标不兼容不解析。

## 6. 服务生命周期与测试

- App 启动/ `--background` 默认关闭；托盘提示 MCP/运行控件计数；Exit：停受控进程→停 MCP 并释放端口→原清理（幂等）。
- 测试：原始 HTTP 全反例（含缺 session 400、未知 session 404、缺/错协议头 400、重复 initialize 拒绝）；官方/两个独立 MCP 客户端实际跑 initialize→notifications/initialized→tools/list→tools/call（确认普通客户端可无 Origin）；非回环访问失败/无监听其他接口；无 token、错误 Host/Origin、轮换/降档/关闭后旧 token/inflight 失败；端口占用；双 App 实例；金丝雀 token 只在**被测 App/MCP 自有通道**（HTTP 响应、审计、App 自身日志、崩溃摘要）断言不出现，MCP 服务不向被测进程注入子 Provider；受控子进程 stdout/stderr 为第三方不可信输出另行按 custom spec 测试，不纳入此金丝雀承诺；慢头、大/深 JSON、并发、超限；DPAPI 损坏；不同 Windows 用户 ACL 不能读；提权 App 拒绝启用。
