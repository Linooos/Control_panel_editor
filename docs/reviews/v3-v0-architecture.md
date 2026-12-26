# V0 ADR/Spec 跨层复审

对象：[ADR 0003](../adr/0003-l1grid-flat-row-host.md)、[mcp-v3.md](../spec/mcp-v3.md)、[custom-control-v3.md](../spec/custom-control-v3.md)、[TEST-REPORT-v2.md](../TEST-REPORT-v2.md) 及 PLAN-v3 §8。

## Verdict

**REVISION REQUIRED**。ADR 的宿主决策与事务契约已吸收 §8.2，TEST-REPORT 清理与 §8.1 一致；但 ADR 证据表述仍与报告冲突，两份 spec 各有一处跨层承诺不一致，冻结前必须修正。

## Blockers

1. **高｜ADR“运行时证据”L26、L77 过度声称已通过卸载/退出接管恢复。** TEST-REPORT-v2 §5 明确“DPI 缩放与卸载恢复截图”尚未执行，现有截图只覆盖行渲染、交互、离线/恢复与重启。ADR 据此把 L1Grid 恢复记为已验证，会让 S2 被误读为仅需补截图。**必须改：**L26 限定为已实测的渲染/交互/离线恢复/重开；卸载、退出接管、冲突回滚与逐项还原明确标“契约已定、Gate S2 待验”，L77 只能写设计回退路径，不得写已证明完全回原生。

2. **高｜custom-control-v3 §6 L91 的日志秘密保证不成立，并与 PLAN §8.4/§8.8 冲突。** 同用户任意代码可读取 Hub 写 token、解密 `mcp-secret.json`，再打印到 stdout/stderr；App 捕获并落盘就会把秘密写进日志。“子进程本来就不会收到 token”只说明未注入，不能推出输出不含 token。**必须改：**区分“不向子进程传入管理凭据”与“日志可能含其自行读到的任何秘密”。要么明确运行日志/尾部属不可信数据、不承诺秘密零出现，仅保证不记录注入的 MCP token 并对已知 token 明文做尽力清洗；要么不持久化原始输出。同步修正 PLAN §8.8“日志清洗”和 M2“哨兵 token 全出口”的验收口径，不能把已批准代码主动打印 token 计为 App 泄漏或要求技术上不可达的保证。

3. **中｜批准记录 argv 与真实启动命令不一致。** custom-control-v3 §5 L74 记录 `--control…--entry`，§6 L88–89 实际还传 `--sdk <payload>`、`--hub-file <discovery>`；批准页展示/哈希的命令不是将执行的命令。**必须改：**批准快照保存与启动完全同一 argv 构造结果（含 launcher、sdk、hub-file 绝对路径或不可变占位解析规则），并作为启动前逐项相等断言。

mcp-v3 §1 L8“回显服务端首选”与“不支持修订返回 initialize error”需择一并写协商矩阵；L11 无状态倾向与 PLAN §8.7 的 `Mcp-Session-Id` 绑定要求应统一为“首版无状态”或“实现会话并绑定 generation”，在 M1 规格冻结门关闭。

## Required gates

- ADR 更正后随 V0 复审；V0 仍只许无行为 app-v3 复制构建与故障注入设施。`8c8a…` 重编归档、逐图 commit/源码/日志/SHA 账本完成前旧证据仅临时参考。
- 两份 spec 去掉 DRAFT 状态前逐条关闭上述 blocker，并由 M1/M2 负例测试验证；否则不得开始对应生产代码。
