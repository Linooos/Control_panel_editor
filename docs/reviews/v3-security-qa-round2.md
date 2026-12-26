# v3 安全 / QA 二轮复审（DRAFT-2 §8.4–8.9）

> 对象：`docs/PLAN-v3.md` DRAFT-2；首轮见 `docs/reviews/v3-security-qa.md`（7 blocker）。

## Verdict

**APPROVED WITH GATES — 首轮 B1–B7 全部关闭，无剩余计划级 blocker。** DRAFT-2 把首轮的过度承诺改为如实威胁模型和可验收条款；以下 gates 是硬性验收条件，不是建议。`docs/spec/mcp-v3.md`、`custom-control-v3.md` 未冻结并复审前，不写 M1/M2 生产代码。

## B1–B7 关闭判定

- **B1 关闭（§8.4）。** 明确批准＝以当前用户身份执行任意脚本，MCP 白名单/审批只约束守规客户端，首版不声称 OS 沙箱；硬边界只剩 catalog 声明式数据与 staging 永不自动执行。非阻断：M2 第 1 条“只可 import 标准库”须降为 lint/打包规则，报告不得再把它写成权限边界。
- **B2 关闭（§8.6）。** Hub v3 增发只读 `readToken`，仅 GET health/catalog/`/v2/app/snapshot`；新投影白名单构造，不透传 `debug_snapshot` 的 `providers[].instance`；App 与 MCP 共用投影，禁代理/重定向。Gate：Hub 侧负测 readToken 调 publish/state/retire/events 必须失败；哨兵 `token`、`bridgeToken`、`readToken` 搜遍 App/MCP 响应、审计、日志均不出现。
- **B3 关闭（§8.5/§8.7）。** DPAPI CurrentUser、`{v,alg,blob}`、独立 ACL、原子替换、失败即关闭可轮换；每次启动默认关闭，HKCU `--background` 不自启监听；仅本会话手势开启且默认只读；托盘有可见状态、真正退出先停服务；提权 App 拒绝启用。Gate：关闭/轮换/降档后已有 keep-alive 与在途调用不得再提交草稿或返回数据（提交前复验令牌代次）；端口占用明确报错、不静默换端口。
- **B4 关闭（§8.7 spec-first）。** 计划已列 JSON-only 子集、202 通知、会话绑代次、GET/DELETE 405、无 batch、错误矩阵、Kestrel/TcpListener 显式回环等硬约束，其余由 V0 冻结。Acceptable 仅因 spec 先于 M1 编码。复审 spec 必须确认：协议修订与协商、Origin/Host 精确规则、Session 生命周期、工具 schema 与服务端复验、请求限制与超时。
- **B5 关闭（§8.8）。** 所有权字段分离、manifest 闭集、固定槽位且工具不收路径、句柄级拒重解析点/链接/ADS/尾点空格/保留名/大小写碰撞、配额含草稿数与速率、AST 只在限时的一次性 `-I -B` 子进程。Gate：spec 写出全部长度/字节/文件数上限及状态转移表（谁触发 `validating`、写入何时回 `draft`）；实现须从磁盘重算哈希，不信任缓存的 MCP revision；validate 结果须标注“catalog/原语未校验”。
- **B6 关闭（§8.8）。** `approvalRecord` 绑文件、runtime 与 argv；从已校验的读取快照复制到内容寻址安装副本；启动前重算安装文件与解释器哈希，变化拒启；任何 MCP 写入作废旧审；明确只防竞态/漂移。Gate：批准后换草稿、直改磁盘、审批对话框期间改动、安装后改文件、改 runtime 路径五类均实测拒绝或要求重审。
- **B7 关闭（§8.8）。** 真实 `python.exe`（拒 shim/占位/`py.exe`）、不执行草稿探测；`-I -B -X utf8 -u` + App 私有 launcher 注入只读 SDK、空白名单环境、Job `KILL_ON_JOB_CLOSE`、`CREATE_SUSPENDED` 后入 Job、崩溃回收、Stop ≤5s、区分 Hub lease TTL、单实例、双读日志均已写入。Gate：明确并实测“Operator 手动以管理员启动 App 时 Run 被拒或子进程确为 Medium IL”（不得只写“非提权”）；环境转储无 token/父进程秘密；强杀 App 子与孙进程回收；AST 子进程内存上限由 Job 实施；带空格/中文路径与非 ASCII 环境在干净机实测。

## 非阻断建议

- 清理前文残留旧措辞（D5“或等价 ACL”、M2“只可 import 标准库”“不 elevated”），统一以 §8 为准，避免报告引用自相矛盾。
- 审计为内存环，崩溃即失；若 G1 要展示“连接审计”，注明仅会话内，或另行持久化脱敏结果码。
- 最终交付报告须逐条附本 gates 的证据（命令、日志、截图、哈希），并醒目标注“批准即同用户任意代码”。
