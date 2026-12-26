# V0 ADR/Spec 二轮复审

## Verdict

**APPROVED WITH GATES**。首轮三项阻断均已核实关闭，无剩余 blocker。

- **ADR 0003**：L26、L75、L77 已把卸载、退出接管、冲突回滚与完整还原限定为“契约已定、Gate S2 待验”；实测范围与 TEST-REPORT-v2 §5 一致，不再宣称恢复已验证。
- **custom-control-v3 §5–§6**：批准记录与 `BuildLaunchPlan` 使用同一完整 argv（含 sdk、revision-dir、hub-file、cwd 及 launcher/SDK/runtime 哈希），运行器只执行记录并逐项核验；L94 明确日志为第三方不可信输出，只保证不主动注入 MCP token、不记录自持 token、对已知明文尽力清洗，不再承诺同用户代码打印的秘密不落盘。PLAN §8.8/§8.9 与风险段口径一致。
- **mcp-v3 §1**：已统一为仅支持 `2025-06-18`、有状态内存 session、绑定 token generation、`initialize` result 回支持版本；GET/DELETE 405、降档/轮换撤销与默认只读重启不恢复授权均已写清，与 PLAN §8.7 一致。

## Remaining gates

1. 两份 spec 仍为 DRAFT-1：M1/M2 编码前完成协议测试向量（session 生命周期、404/-32002、baseSha256）与复审冻结；未冻结前只允许 V0 无行为构建及故障注入基础设施。
2. S2 必须实测卸载/退出接管/冲突恢复并逐项比对；此前不得引用为已通过。
3. `8c8a…` 同源码重编归档与逐图 commit/源码/日志/SHA 账本仍是 S1 前置门；旧证据仅临时参考。
4. 报告与旧矩阵仍有个别概括性“token 不出现在日志”表述，应按 §8.4/§8.9 读作仅限 App 自持 token 与注入面，并由 M2 哨兵测试验证。
