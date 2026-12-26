# PLAN-v3 DRAFT-2 二轮架构复审

评审对象：[PLAN-v3.md](../PLAN-v3.md) DRAFT-2 §8；[TEST-REPORT-v2.md](../TEST-REPORT-v2.md) 当前修订。首轮见 [v3-architecture.md](v3-architecture.md)。

## Verdict

**APPROVED WITH GATES**。§8 已明确对前文冲突处优先，首轮六个阻断项在计划层面全部关闭；批准的是 DRAFT-2 的受控实施，不是对现有 Hook 视觉、最终二进制或托管代码隔离的验收。实现前仍须完成下列 V0 产物。

## 原 Blockers 复核

1. **B1 关闭。** §8.1 不再声称原生 GridView 未动，逐项承认继承自接管模式的 Template、外层 ScrollViewer、尺寸、分页、filtered ItemsSource、RenderTransform 改写；v3 只允许自身节点 overlay，不新增同类改写。ADR 必须列出每项归属/模式/恢复动作；两开关只退出 Provider 视觉，完整恢复只在退出接管时验收。Gate S1 的“不改变 ItemsSource/分页”应读作“v3 不新增”。
2. **B2 关闭。** §8.2 删除未测 StackPanel 优先路径，限定唯一 L1Grid 锚点与结构指纹；插入定义用强引用，恢复要求父身份及现值等于插件写入值，否则报 `v2_l1_restore_conflict`；承认 XAML 访问异常不在恢复承诺内，并补挂载前/中/后与故障注入矩阵，覆盖首轮要求。
3. **B3 关闭。** §8.3 冻结实际可达状态（tile 无 disabled）、DPI 按 DIP 归一、HC 用系统主题资源；只许公开 API/运行期只读采样，缺测量或未验收 token 即 `v2_visual_unmeasured` 不挂视觉，堵住改字符串规避。须把状态表和实测 token 表作为 S1 交付物，不以说明文字代替。
4. **B4 关闭（信任表述边界）。** §8.4 如实声明批准＝同用户任意代码，可读 Hub token 与用户文件、派生子进程；不再称沙箱。§8.8 的 Job Object、挂起创建后入 Job、只读安装快照、启动前重算文件/解释器 SHA、隔离 Python 参数，是把运行器做成可审计而非防同用户恶意代码。审批页醒目披露与 M2 实测报告是硬门；将来若需真隔离另立 AppContainer/受限令牌计划。
5. **B5 关闭。** §8.7 要求记录完整性并拒绝提权 App 启用，服务与敏感解析不留 high integrity；若实测基线只能提权运行，则 M1 不得启用嵌入方案，须先拆分非提权进程，不能让“记录后照做”替代拒绝。§8.6 只读投影及独立 readToken 与该边界一致。
6. **B6 关闭（计划层）。** TEST-REPORT-v2 §3、§5 已去掉与 §4 冲突的“未执行/未集成”表述，more 事件与 A/B、坏目录改为已执行，仍存视觉占位与未测矩阵；归档 `8c8a…` 与逐图绑定不足已披露，由 V0 重编归档并建立 commit/源码/日志/SHA 账本。在账本完成前旧证据只作临时参考，不得签署 S1 或回归通过。

## Required gates

- **V0 退出：** ADR 0003 原生改写账本、TEST-REPORT-v2 证据账本（每图对应提交与二进制）、`docs/spec/mcp-v3.md`、`docs/spec/custom-control-v3.md` 完成并复审；V0 仅许无行为变化的 app-v3 复制构建与故障注入基础设施。
- **S1：** 逐 kind/状态/主题/DPI 对照数值与截图；注入缺失 token、未知主题、空测量，证明无占位 palette/metrics 可达；核对原生 Template/ItemsSource/RenderTransform/pager 相对接管基线零新增改写。
- **S2：** 原生中途改行/span、增删 RowDefinition、weak_ref 失效、第 k 项失败、100 次开关、ShellHost 重启；两开关关闭只删插件节点，退出接管后逐项等于原始状态。
- **M1：** 进程完整性检查失败即拒绝启用；哨兵 token 全出口（DTO、审计、异常、日志）不泄露；旧会话撤销与端口释放。
- **M2：** 审批页任意代码风险可见；Job 回收孙进程、强杀 App 后清场；篡改安装副本或解释器拒启；验证“可读 `mcp-secret.json`”属如实披露的已知能力，不得计为隔离通过。

## 非阻断编辑项

§2 信任表、D1、D6、Gate S1 及 §6 仍留有旧措辞，与 §8 并存易被断章引用。建议在 V0 前出 DRAFT-3 合并正文、删除被取代句，并把风险段“最小环境/不是可信内核”改为与 §8.4 一致的“同用户任意代码、仅约束守规 MCP 与发布通道”。这不改变本轮批准。
