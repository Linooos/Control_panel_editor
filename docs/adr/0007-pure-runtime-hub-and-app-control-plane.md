# ADR 0007：纯运行时 Hub 与 App 控制面

- 状态：**已接受（Accepted），实施中（implementing）**
- 日期：2026-12-28
- 关联：[ADR 0004](0004-v4-control-model-versioning-and-authority.md)、[ADR 0005](0005-v4-http-routes-and-legacy-isolation.md)、[Control Model v4](../spec/control-model-v4.md)、[Hub Runtime C# v1 契约](../spec/hub-runtime-csharp-v1.md)

## 背景

现有 v4 把 Provider 的运行时上报（`register`、`online`、`patch`、`events`）与控件组的定义/发布混在同一个 Provider 写凭据后：Provider 可以 `publish_group` 新增或替换完整布局。下一阶段要由 App 统一承担 MCP、草稿、预览、审批和不可变 blueprint 的生成，而 Hub 移向 C# 原生实现，并负责长期驻留的运行面（Provider 租约、事件队列、快照、Hook 注入/看护、每用户登录自启）。

如果不先切分控制面与运行面，会有两类问题：

1. **权限倒置**：Provider 或 Agent 直接决定布局/静态控件属性，审批结果不可作为唯一事实源；修改 Provider 代码即可绕过 App 的批准。
2. **生命周期耦合**：如果 Hub 承载 MCP/草稿/审批，那么关闭 App 就等于关闭整个控制服务；反过来，如果 Hub 不持有已批准部署，关闭 App 后已部署控件就失去运行依据。

本 ADR 记录已讨论并确认的边界；具体线缆字段、路由、错误码见 [hub-runtime-csharp-v1.md](../spec/hub-runtime-csharp-v1.md)。

## 决定

### 1. 四个平面，职责单向

| 平面 | 归属 | 只负责 | 明确不负责 |
|---|---|---|---|
| 控制/设计面 Control / Design plane | **App**（C# WinUI） | MCP 接入、草稿、导入/导出、预览、人工/Operator 审批、blueprint 生成、安装/自启/启动 Hub、部署与回滚指令 | 不直接改运行时状态、不接触 Provider 写凭据、不在渲染进程内执行 |
| 运行面 Runtime plane | **Hub**（C#，`WinControlBar.Hub`） | Provider 注册/租约/在线状态/事件队列/权威状态、部署存储与 CAS、激活不可变部署、生成只读 snapshot/catalog、loopback HTTP + bridge、Hook 注入/看护、每用户登录自启、状态 API | 不运行 MCP、不存草稿、不做预览、不做审批、不调用 LLM、不读取 App 草稿/审批库、不替 App 决定布局 |
| 设备面 Device plane | **Provider**（普通用户态进程，可 Python） | 注册身份、维持租约/在线状态、上报运行时状态、拉取并处理事件、驱动真实或模拟设备 | **不发布、不新增、不替换、不修改任何控件组、布局、模板、Provider 标题/顺序或静态属性**；不拥有管理 API |
| 渲染面 Render plane | **Hook**（`WinControlBar.Hook.dll`） | 只消费只读 snapshot/catalog，渲染受限原语与模板；通过 bridge 提交标准事件 | 不定义布局、不管理部署、不做审批、不读取管理凭据、不执行任意脚本/XAML/代码 |

依赖方向只能是：App 生成并部署 blueprint → Hub 校验、持久化并激活 → Provider 只能上报已部署 item 的运行时状态 → Hook 读取激活快照并提交事件 → Hub 校验后入队 → Provider 拉取事件并可选地以新状态/`ackOpId` 确认。Provider 永远不能反向定义布局；Hook 永远不能反向修改 blueprint。

### 2. App 是唯一部署/升级/停用主体

1. Hub 新增**仅 App 持有**的管理凭据 `manageToken`，只用于 `/control/v1/*`；现有 Provider 写凭据 `token`、只读凭据 `readToken`、Hook bridge 凭据 `bridgeToken` 均不能调用管理 API。
2. 部署内容是一个**已批准的不可变 blueprint**：Provider 绑定（`id/title/order`）与 v4 `groups/items` 作为整体由 App 提交。Hub 重新做完整闭集/模板/原语/catalog/限额校验，不信任 App 的校验结果。
3. 部署记录不可原地修改。升级、回滚都会产生新的单调 `revision`（CAS），停用只是把当前槽标记为 `retired`；历史修订仅用于审计与回滚。
4. `providerId` 的标题、顺序、分组和静态属性全部由激活部署决定。Provider 的 `register` 只声明身份和在线/租约，不接受标题、顺序或组；`patch_item` 只能改运行时状态白名单，修改任何静态 prop 一律 `state_field_forbidden`。
5. Provider 的 v4 `publish_group` 入口被永久禁用：`/v4/providers/{id}/publish` 固定返回 403 `provider_publish_forbidden`，不解析、不修改 group。现有 `wcb.v4` SDK 不在本基础任务中改动，后续清理/标记禁用 `publish_group`，测试与示例改用 App 部署 API。
6. 只有激活部署会出现在 v4 snapshot 中。未部署但已注册的 Provider 不产生可见控件；部署先于 Provider 注册时，snapshot 仍暴露该 Provider 的已部署组并把 `online` 标为 `false`，Provider 注册并持有租约后转为 `online:true`。

### 3. App 关闭后的语义

1. **已部署的运行继续**：已批准的部署经 `IDeploymentStore` 原子持久化；Hub、Provider、Hook 均不依赖 App 进程. 关闭 App 窗口/退出 App 不会撤销部署、清空状态或停止 Hub；Hook 由 Hub 注入和看护。
2. **Agent 接入随 App 结束**：MCP server、草稿生成、预览和审批都在 App 内。App 退出后 Agent 不再能接入、生成新草稿或部署；重新打开 App 后继续。这是本 ADR 期望的边界，而不是把 MCP 移进 Hub 的理由。
3. **未来要求 App 关闭后 Agent 仍常驻**：另立 ADR 拆出独立的 **Agent Gateway**。该 Gateway 只能使用 App 授权的受限会话，可读取状态/提交草稿或变更请求，**不拥有部署、升级、停用、静态属性修改权限**，也不持有 `manageToken`；审批与部署仍须回到 App 或另一个明确批准的授权主体。不得把管理 API 或 `manageToken` 发给 Gateway。
4. Hub 重启只恢复持久化的不可变部署；pending、事件队列、租约、内存序号属于运行态，重启后从 blueprint 初始状态重新开始，不伪造 ack/事件。

### 4. Hub 承担的驻留职责

1. **发现与本地认证**：默认状态目录 `%LOCALAPPDATA%\WinControlBarDeck\v2`（或 `--state-dir`）；原子写当前用户 ACL 的 `hub.json`/`bridge.json`，保持现有 Python 兼容字段；`hub.lock` 单实例锁；仅回环监听；凭据不写日志。
2. **运行时服务**：Provider 注册/租约/在线状态/心跳、权威状态与 pending/ack、事件队列（provider events 与 slider 两道优先级/合并规则沿用 v4 authority）、只读 `/v4/catalog` 与 `/v4/snapshot`、`/v4/bridge/events` Hook 事件入口。
3. **Hook 注入/看护**：原 App 的 `HookInjectorService` 职责移入 Hub 的 `IHookSupervisor`（后续实现）：定位 `ShellHost`、调用 `InitializeXamlDiagnosticsEx` 注入 `WinControlBar.Hook.dll`、目标退出后恢复、状态上报。Hub 的 HTTP API 不提供改变 Hook DLL 路径或注入任意进程的接口。
4. **每用户登录自启**：仅当前用户 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `WinControlBar.Hub` 值，命令为带引号的 Hub 可执行文件＋`--background`（自定义状态目录时附带 `--state-dir`）；无机器级服务、不提权。安装/卸载由后续 Hub 生命周期命令或安装器完成，App 可调用；本基础任务只定义接口。
5. **状态/控制 API**：App 管理 API 提供无凭据的运行时状态（不含 token/路径秘密）；App 通过 `hub.json.pid` 和操作系统进程句柄启动/停止 Hub，**不经 HTTP 让 Hub 自重启**。

### 5. Legacy v2 兼容策略

1. Python Hub 保持不变，作为行为参考；C# Hub 的目标是移除未来运行时对 Python 的依赖，不要求本阶段修改 Python。
2. C# Hub 始终保留 legacy `/v2/*` 只读/桥接兼容（`/v2/health`、`/v2/catalog`、`/v2/app/snapshot`、`/v2/snapshot` 读取面及 proto2 TCP bridge），legacy 数据与 v4 数据完全隔离，互不混入对方的 snapshot。
3. legacy Provider 写入（`/v2/providers/{id}/publish|state|heartbeat|events|retire`）默认全部关闭，显式传 `--legacy-provider-publish` 才启用冻结语义；该开关只为兼容旧 v2，不是新控制面的发布渠道，也不影响 `/v4/providers/{id}/publish` 的永久 403。
4. App 只能部署 v4 blueprint；legacy 只读投影只用于旧 Hook/旧 App 兼容，不参与新布局编辑、审批或迁移。

### 6. 拒绝的替代方案

- **把 MCP/草稿/审批塞进 Hub**：否决。会让 Hub 变成 Agent 工具宿主与审批数据库，扩大攻击面并破坏 App 关闭语义。
- **继续让 Provider 发布 group，只靠 App“约定”审批**：否决。审批结果无法成为唯一事实源，绕过程序即可改布局。
- **Provider 注册时携带完整组并自动发布**：否决。注册只证明身份，不证明审批。
- **在 Hub 内给 Provider 增加管理 token 或让 App 复用 Provider 写 token**：否决。角色必须分离为 `readToken` / `token`(provider write) / `manageToken` / `bridgeToken`。
- **把 Agent Gateway 直接做成 Hub 的常驻 MCP 端点**：本阶段否决；若未来需要，另立 ADR 的无部署权限 Gateway。

## 后果

- **正面**：审批边界清晰；Provider SDK 权限收窄；App 可自由退出/升级而不中断已部署控件；C# Hub 可以独立实现、测试和常驻自启；v4 快照形状保持对现有 Hook/App 消费者兼容。
- **成本**：需要 App 端管理客户端与真实部署/回滚 UI/MCP 工具（后续任务）；现有 `wcb.v4` Provider 示例中的 `publish_group` 必须迁移为 App 部署脚本；Legacy v2 运行时与 Hook supervisor 仍需移植实现。
- **未决/后续**：SDK 清理、App 管理客户端、C# runtime/legacy/bridge/Hook supervisor 模块、真实部署 E2E 与权限负向测试按 [hub-runtime-csharp-v1.md](../spec/hub-runtime-csharp-v1.md) 的验收向量推进；本 ADR 不决定未来 Agent Gateway 的具体协议或桌面安装器形态。

