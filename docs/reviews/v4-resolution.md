# PLAN-v4 三路评审处置（DRAFT-2）

日期：2026-12-27  
对象：`docs/PLAN-v4.md` DRAFT-2、`docs/adr/0004-v4-control-model-versioning-and-authority.md`、`docs/spec/mcp-v3.md` 退役说明。

| 来源 | 编号 | 处置 | 落点 |
|---|---|---|---|
| 架构 | C1 版本不可原地兼容 | 冻结 legacy v2；v4 独立版本/命名空间与兼容矩阵；新 ADR | PLAN §13.1、ADR 0004 §1 |
| 架构 | C2 权威态无确认机制 | opId/stateRev/ack、pending 与 busy 分离、10s 无自动重试、Slider gesture/commit 不被 change 覆盖、失效边界 | PLAN §13.2、ADR 0004 §2 |
| 架构 | H1 原语/模板未冻结 | 规范 primitiveId/首批闭集 props/事件、五个首批模板、数量/文本/数值上限、双层拒绝 | PLAN §13.3 |
| 架构 | H2 真实预览归属 | P1a 只做不可交互示意预览；真实预览需 P3 共享模型/C++ parity 后另做 | PLAN §13.4 |
| 架构 | H3 草稿范围越界 | P4 只实例化内置编译模板并填槽位；不定义模板/布局 DSL；新目录/schema/`control_group_draft_*` 与 Python store 隔离 | PLAN §13.4 |
| UX | B1 P1 只读开关无能力 | P1 固定仅可读取，只有一个开启 MCP 开关；P4 才出现正向“允许 Agent 写入待审草稿” | PLAN §13.5 |
| UX | B2 凭据伪开关与指纹 | 凭据用普通按钮，无 ToggleSwitch 伪语义；无指纹；完整导出与掩码预览分离 | PLAN §13.5、§13.6 |
| UX | B3 标题/空态/预览过度承诺 | P1 标题“连接 Agent”，不承诺创建；空态去连接 Agent；示意预览明示非最终原生 | PLAN §13.5 |
| UX | C1 组映射/每组开关 | P1 按 provider 聚合 rows/tiles，标题取可读 title；不做每组开关/假开关 | PLAN §13.5 |
| UX | C2 预览状态 | 固定不可交互只读示意；加载/无来源/空/离线文字+图标；签名稳定更新 | PLAN §13.5 |
| UX | C3 保留页例外 | P1 不改 overview/system cards/custom buttons；术语规则只及重写页/新高级 | PLAN §13.5 |
| UX | C4 诊断落点 | 固定设置→高级与诊断，MCP 页不重复审计 | PLAN §13.5 |
| QA | B1 M2 冻结边界 | P1 移除导航/路由/托盘入口；App 不构造 M2 服务；Mcp 不构造 store；发布不含 launcher/sdk；旧工具退役 | PLAN §13.6、mcp-v3 顶部/§4 |
| QA | B2 MCP 基线缺口 | P1 补真实 schema、显式 DTO/64KiB 截断、去内部计数、拒绝 query、限速/连接/在途复验；版本/ACL/token 口径 | PLAN §13.6 |
| QA | B3 原语输入边界 | 闭集与数值/文本/资源上限写入 §13.3；P2 共享向量双校验 | PLAN §13.3、§13.7 |
| QA | B4 声明式草稿无执行证明 | 新 spec/目录/工具族；模型无行为字段；无执行金丝雀/无副作用/E2E 列为 G4 | PLAN §13.4、§13.7 |
| QA | B5 兼容/回滚 | legacy 并存、发布 manifest、回滚包风险声明、P1 前不出 v4 中间包 | PLAN §13.1、§13.6 |
| QA | B6 凭据复制口径 | 明确区分掩码预览/含密钥导出、剪贴板/清空/提示/canary/客户端验证 | PLAN §13.6 |

## 阶段结论

- G0：文档已按三路评审修订；等待三路复审确认后签收。
- P1 只做范围收窄与 MCP 基线补课，不做真实原语预览、不暴露草稿写开关、不构造 M2。
- P2/P3/P4 按 §13.7 Gate 执行；P3 前需 S1/S2 证据，P4 需独立 spec 与无执行金丝雀。

## 历史报告口径更正

- `TEST-REPORT-v3.md` 所称“投影不含内部 epoch counters”不准确：现有 rows/tiles 仍带 `layoutRev/leaseEpoch`；P1 的 MCP 显式 DTO 必须重新定义并验证字段白名单。
- “catalog 是显式 DTO”不准确：当前实现原样返回 catalog；P1 改为白名单/上限。
- “183/183”包含历史 Python M2/运行时测试，不是 v4 安全验收；不应用于声称 P1–P4 Gate 通过。
