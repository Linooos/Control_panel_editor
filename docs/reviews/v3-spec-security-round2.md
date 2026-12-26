# v3 Spec 安全二轮快审

## Verdict

**APPROVED WITH GATES。** 首轮 4 个 blocker 均已关闭：协议仅支持 `2025-06-18`，为有状态内存 session 并恢复初始化门禁，按规范回服务端版本；档位与 runtime 不落盘恢复、每次启动只读；`create` 可为已安装 id 开新 revision；审批记录与唯一 `BuildLaunchPlan` 的完整 argv/cwd/launcher/SDK/runtime 摘要一致；无 `icon.png` 通道；日志按不可信输出定义。无剩余计划级 blocker；以下为编码前必须完成项，不重复已关闭内容。

## 必须代码前 gate

1. **协议状态码订正**：`mcp-v3 §1` 现把“无 session 头”和“错/过期 session”一律回 404；MCP 要求非 initialize 缺 session 头回 **400**，未知/过期才 404；须补“缺/错 `MCP-Protocol-Version`→400”以及初始化后重复 `initialize` 的拒绝语义到错误矩阵。
2. **AST 子进程“无网络”Job 做不到**：Job 只限内存/CPU/进程，不禁网络；首版无 AppContainer，应删“无网络”或说明另立 WFP/受限令牌计划。同时冻结本会话未选 runtime 时 validate 用哪个解释器，及跳过 `ast.parse` 时如何标注“语法未检”，不得借用任意系统 Python。
3. **`baseSha256` 与工具返回契约**：现文仍留“具体字节算法实现前冻结”，须先定公式、排序/空槽/manifest 纳入规则与测试向量；补齐 create/update/validate/request_review 返回示例及 `inputSchema` 全部长度上限（name/glyph/required/数组项数）。
4. **测试口径消歧**：`mcp-v3 §6` 哨兵 token“全部日志不出现”须限定于 App/MCP 自有日志、审计与记录；Provider stdout/stderr 属不可信输出，不纳入该断言；M2 哨兵不得主动注入子进程环境。
5. **冻结前真实客户端实测**：用目标官方/独立客户端跑通 initialize→notifications/initialized→tools/list→tools/call，确认不发送 `Origin`（否则“带 Origin 一律 403”会拒绝真实客户端），并验证 session 404 重初始化与 `MCP-Protocol-Version` 头行为。
