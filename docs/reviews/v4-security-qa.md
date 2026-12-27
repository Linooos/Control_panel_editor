# v4 安全 / QA 评审（P0 文档冻结）

- 日期：2026-12-27
- 审阅基线：`ed89fb5`（当前 HEAD；仓库尚无 P1–P4 实现）
- 范围：`docs/PLAN-v4.md`、`docs/spec/mcp-v3.md`、`docs/spec/custom-control-v3.md`（仅作历史依据）、`docs/TEST-REPORT-v3.md` 及相关当前源码/测试
- 方法：只读审阅。按任务约束只新增本文件，未修改源码/测试，未重新构建或执行测试；下文“已测”均指现有报告/日志，不是本次复测结果。

## 1. 结论

**APPROVED WITH GATES。**

P0 的架构方向成立，建议按现方向推进：Renderer 只做有限原生原语与标准输入输出；MCP 默认关闭、默认只读；Python M2 不进入主流程；MCP 创建的是声明式草稿而不是可执行 Provider；业务状态与设备调用留在外部 Provider/后端。`PLAN-v4` §1.3、§2 D1–D3、§4.2、§6.3–§6.6 对这些边界的表述比 v3 清楚，也正确撤回了对 Python 沙箱/S1 单截图通过的过度承诺。

但当前只是方向批准，不是“可立即按原样编码验收”。下面 B1–B6 是必须在对应阶段关闭的阻断项；其中 B1、B2 是 **P1 合并前**的门，不是留到后续再补的文档债。原因是当前 v3 基线里 M2 页面/草稿路径仍是活入口，而 `mcp-v3` 仍把旧的 Python `custom_control_*` 工具当正式工具；若不先切断，P1 的“冻结/只读”只存在于 PLAN 文字中。

## 2. 阻断项（按阶段）

### B1 — [阻断 P1] M2 的“冻结/退役”没有落成可达性边界，文档也仍互相冲突

**引用：** `PLAN-v4.md` §1.3（L26）、§5.5（L200–204）、§6.5（L222）、§9 P1（L266）、P5（L294）；对照 `mcp-v3.md` §4.2（L46–55）。

- `mcp-v3.md` 仍是“DRAFT-1（M1 编码前须复审冻结）”，并把 `custom_control_list/read/create/update_file/validate/request_review` 六个 Python 草稿工具列为 Draft 档正式工具；`PLAN-v4` 没有像对 `custom-control-v3.md` 那样明确标记 `mcp-v3` §4 的这些工具已退役/被取代。结果是同一工具名和权限在两份“有效”规格中含义不同。
- 当前源码仍是活路径：主导航和路由仍暴露“已批准的控件”（`src/app-v3/MainWindow.xaml:61–65`、`MainWindow.xaml.cs:181`），页面仍可调用 `App.Controls.Approve/Start`（`Views/CustomControlsPage.xaml.cs:103–107` 及后续启动按钮）；`App` 仍构造 M2 服务（`App.xaml.cs:53`），其构造函数会读取并在需要时重写 `runs.json`（`Controls/CustomControlRuntimeService.cs:42–56`）。
- MCP 路径也仍保留旧写入面：`McpRuntimeService.Start` 构造 `CustomControlStore` 并把它接入 backend（`Mcp/McpRuntimeService.cs:85–90`），`SetDraftWritesEnabled(true)` 一行即可把工具面从 3 个变成 9 个（同文件 L194–203）；现有测试直接验证并使用了这条路径（`tests/app-v3-mcp/Program.cs:235–240,268–273`）。P1 若不删掉这个开关/store 接线，旧 Python 草稿写入仍然可达。
- 发布包也仍携带 `controls-launcher.py` 与 `controls/sdk/**`（`src/app-v3/WinControlBar.App.csproj:43–52`），测试工程还编译全部 M2 Controls 类（`tests/app-v3-mcp/McpTests.csproj:10–23`）。保留源码/历史测试可以，但需要明确“哪些产物绝不能进入发布包/主流程”。

**关闭条件：**

1. 给 `mcp-v3.md` 加权威性说明或另出 v4 MCP spec：只保留传输/认证/会话/限额基线；明确 `custom_control_*`（含 list/read）在 v4 全部退役，或明确仅保留历史阅读、不进入当前工具表；不得把旧工具名直接改义后复用。
2. P1 验收写成可执行条件：发布版 App 中无该导航/路由；启动入口不构造 M2 服务；MCP 启动不构造 `CustomControlStore`；页面/测试不再有可达的 `SetDraftWritesEnabled` 开关；无 `custom_control_*` 工具可被 `tools/list` 或 `tools/call` 发现；发布包不含 Python launcher/SDK（若决定保留，必须书面豁免并说明原因）。
3. 旧 M2 源码、旧草稿、安装/运行记录不被删除；只做“不可达/不打包/不执行”。P5 删除或归档另案决定。

### B2 — [阻断 P1/P4] “沿用 `mcp-v3` 安全基线”的实际完成度低于计划口径

**引用：** `PLAN-v4.md` §6.1（L218）、§10（L303）、§12（L325）；对照 `mcp-v3.md` §1–§2、§4、§6。

`PLAN-v4` 把 `mcp-v3` 的传输/安全测试视为可沿用的基线，但当前实现至少有以下偏差；在把它们修好或正式改写进 v4 基线前，不能把“沿用既有安全测试”当作已完成承诺：

1. **工具 schema 与闭集复验不完整。** `mcp-v3` §4（L32）要求完整 `inputSchema`（闭集、长度/枚举/pattern）且服务端复验；当前 `McpProtocol.cs:285–306` 对每个工具都返回空 `properties:{}`，需要参数的旧 `custom_control_*` 也是如此；`V2McpBackend.cs:42–47,62–113` 只读取自己认识的字段，不拒绝未知字段（只有 `wcb_*` 在 `McpProtocol.cs:322–323` 被拒绝多余参数）。现有协议测试只断言工具数量/名称（`Program.cs:55–56,90–91`），没有 schema 断言。P4 的新声明式工具必须一开始就返回完整闭集 schema 并由服务端复验。
2. **只读输出不是显式白名单 DTO，也没有 MCP 层字节上限。** `wcb_catalog_describe` 把 Hub catalog 文档原样 clone 返回（`V2McpBackend.cs:147–154`；客户端允许读到 1 MiB，Hub 自身 catalog 上限为 128 KiB），不是 `mcp-v3` §4.1（L39–40）的“ID/kernel/范围/模板槽位或 limits + `truncated`”。`wcb_snapshot_read` 直接序列化整个 `V2AppSnapshotView`（`V2McpBackend.cs:160–161`），没有 64 KiB 的 MCP 输出截断；其 rows/tiles 还带 `layoutRev`/`leaseEpoch`（`Services/V2HubClient.cs:40–49`、`src/deckhub2/api.py:425–426`、`src/deckhub2/state.py:87,98–99`），与 `mcp-v3` §4.1/§5 的“内部 timing/epoch 计数不暴露”表述不一致。
3. **撤销的“在途检查”没有实现。** `mcp-v3` §2（L20）要求档位/轮换/关闭撤销现有 session 且在途调用检查 generation。当前 `McpProtocolEngine.ProcessAsync` 只在查找 session 时检查 generation，进入 `tools/call` 后直接 `await _backend.InvokeAsync`（`McpProtocol.cs:308–346`）；`SetDraftWritesEnabled` 只清 session（`McpRuntimeService.cs:194–203`），`StopAsync` 虽会取消 listener 并最多等活跃任务 2 s，但已进入同步 `InvokeDraft` 的调用没有提交点复验 generation/档位，仍可能落盘（`McpRuntimeService.cs:114–127`、`V2McpBackend.cs:62–113`、`LoopbackMcpServer.cs:48–63`）。旧 Draft 写入可能在降档/停止后仍落盘；P4 的草稿写入同样不能有这一窗口。需要提交点前复验 generation/档位，并由 stop/downgrade 取消或等待在途请求。
4. **失败鉴权限速与严格请求面缺失。** `mcp-v3` §2（L21）要求失败鉴权按来源/IP 限速（如 20 次/10s，超出 429）；当前 `LoopbackMcpServer.cs` 没有鉴权失败令牌桶，无限流器；请求目标带查询串仍会通过（同文件 L133–134 仅取 `?` 前路径，未拒绝 query），`Accept` 也不校验。并发信号量只包住读完 body 后的处理，成功前每连接仍会先启任务并读慢头（有 10 s/16 KiB 限制，但没有并发连接上限）。这些应在 v4 的 P1 网络安全 gate 中闭环，或在 v4 spec 中明确批准偏离并补相应反例。
5. **DPAPI envelope 与 ACL 口径要对齐。** `McpSecretStore.TryRotate` 写入临时文件并原子替换，Envelope 校验也 fail-closed，这部分成立；但源码没有设置 `mcp-v3` §2（L19）所称的“当前用户 + SYSTEM”显式 ACL，也没有说明继承 ACL 的实测结论。若依赖 `%LOCALAPPDATA%` 继承，请在规格中写清并实测第二本地用户不可读；否则需补 ACL。当前 token 是 64 个十六进制字符，而 `mcp-v3` 写 Base64Url；安全性等价，但规格与实现应统一。

**关闭条件：** P1 前完成只读工具 DTO/字节上限、限速/请求面、在途撤销与文档口径；P4 编码前完成新工具完整 schema、服务端 unknown-field 拒绝及对应反例。不得仅以当前 183 项累计 check 代替这些门的测试证据。

### B3 — [阻断 P2] 原语/模板输入边界只有原则，还没有可实现的闭集契约

**引用：** `PLAN-v4.md` §2 D1–D2（L53–66）、§3.1（L100–104）、§3.2（L106–122）、§4.2（L136–140）、§9 P2（L272–277）、§10（L299–301）。

方向（编译原语、JSON 只传状态、内置模板、槽位白名单、不允许脚本/XAML/任意样式）正确，且 §10 已列出缺失槽位/多余槽位/类型错/节点限制/重复 id/危险文本等反例。但 `PLAN-v4` 没有给出足以实现和验收的数值边界；P2 若直接开工，容易把限制留给实现者临时决定，导致 Hub 与 Hook 的接受集不一致。

P2 编码前必须有一份 v4 contract/spec（可在 P2 产出，但须先评审）冻结：

1. **版本与闭集形状：** primitive kind、template id、slot、group/item id、event、状态字段的完整表；每个对象未知字段一律拒绝；模板定义只来自编译注册表/随包不可变 catalog，Provider 只能引用，不得携带模板、布局树、样式或 `tpl`/`xaml`/`css`/`style`/brush 类字段。catalog 可收窄编译常量，不得放宽（可沿用 `src/deckhub2/constants.py:1–4` 的“catalog 只能收窄编译 kernel 上界”模型）。
2. **精确上限：** 请求/响应/快照字节数、嵌套深度、provider/group/row/item 数量、槽位数、文本/标签/状态/automationName/图标标识的长度与字符规则（拒绝 C0/C1 控制符、bidi override、超长组合字符等）；图标优先使用固定字形/系统图标 ID，不接受路径、字体族、图片或外部资源。
3. **数值与事件规则：** slider 的 `min/max/step/value` 必须为有限数且在绝对上限内，`step > 0`；非法值、超界、量化失败、双击、拖动取消、重复/陈旧 patch、离线/busy/disabled 的语义要按 `PLAN` §10 给出确定结果而不是“实现自定”。事件参数长度/类型/枚举、请求版本、去重窗口和 Provider 权威回写规则要冻结。
4. **模板/事件绑定不得成为执行面：** 模板只能把槽位绑定到标准事件与有限值；不得包含 URL、shell/命令行、脚本、DLL/类型名、自由 SQL、任意设备路径或可调用端点。`status` 是有限枚举，不能驱动 Renderer 自动业务转移；`statusText`/标题等只作为纯文本展示，不解析 HTML/Markdown/脚本。
5. **双层执行边界：** Hub/校验层与 Hook/C++ 层都按同一 schema 拒绝非法数据（不能只信 Hub），非法模板/实例渲染为只读错误/降级卡且不产生事件、不崩溃、不部分渲染可交互控件。App 预览也只能用已编译模板/原生控件，禁止把草稿/Provider 字符串交给 `XamlReader.Load`、WebView、动态程序集加载或样式解析器；现有 `CustomActionsPage.xaml.cs:70–96` 的静态内置 XAML 不应被误删，但必须与不可信输入流隔离。
6. **阶段边界：** §4.2（L139）所称“后续如确需 Agent 自定义组合”的受限声明式布局应另立 spec/gate；不能把它默认并入 P2/P4 或先以实验开关放行。

### B4 — [阻断 P4] 声明式草稿缺独立规格和“无执行权”的可证伪验收

**引用：** `PLAN-v4.md` §6.3–§6.6（L220–223）、§9 P4（L286–290）、§10 MCP（L303）。

计划把“Python 可执行草稿”改为“声明式草稿”，但尚未定义草稿本身是什么、存哪里、由谁演进状态、如何证明它不会执行：

1. **独立 schema 与存储隔离。** 需另立 v4 declarative draft spec：闭集 JSON、模板 id + 槽位填充 + 有限展示属性 + 事件意图；不得有模板定义、布局代码、样式表、脚本、可执行文件槽或任意路径。采用新的版本化草稿目录/命名空间，不得复用旧 `wincontrolbarDeck\authoring` 或旧 `custom_control_*` 名，以免旧 Python 草稿被误当声明式草稿或被自动迁移。定义 revision/CAS、配额、原子写、错误码、状态机（建议止于 `draft`/`validation_failed`/`ready_for_review`）和保留期；旧 v3 草稿保持原样且不可见。
2. **“无执行权”要有机制与测试双重证明。** 新草稿路径不得接旧 `CustomControlStore`/Installer/RuntimeService；工具表不得有 approve/install/run/stop/device/http/shell 路径；校验只能做 schema/资源/引用检查，不 import/compile/execute，不启动 Python/launcher。除权限负例（unknown tool 被拒）外，还要有金丝雀测试：create/update/validate/request_review 全流程后 Hub 写入计数为 0、Provider/设备调用为 0、进程创建为 0、Hook bridge/seq 不变化、catalog 与配置哈希不变化、安装/批准记录不出现。
3. **预览不得驱动真实设备。** App 预览使用本地编译预览控件和测试替身事件接收器，不向 Hub 发事件、不调用 Provider、不写真实控件配置；常驻“预览，不驱动真实设备”标识。`PLAN` §5.3（L172）和 §11（L312）要求二选一并在测试固定，P4 需给出该选择的明确实现与 E2E 断言，而不只是 UI 文案。
4. **写作权限的命名与开关。** P1 阶段尚未有声明式工具时，不应存在可打开的“写入草稿”开关；P4 的写入档须是本次会话显式确认、切换即撤销 session、关闭/重启必回只读。不要把“只读”画成可关闭的鉴权开关；用正向命名（如“允许写入待审草稿”）并在确认框中写明“仍不能批准、安装或运行”。

### B5 — [阻断 P2/P3 发布] 兼容与回滚尚无执行矩阵，且存在两处迁移陷阱

**引用：** `PLAN-v4.md` §1.2（L21）、§9 P2–P5（L274–295）、§10 运行时兼容（L304）、§11（L309–315）、§12（L321–330）。

`PLAN` 已明确保留 Hub/Provider/Hook 真实能力、`wcb.v2` 只做向后兼容增量、legacy `Slider/Button/Tile` 映射和旧样例回归，这是对的；但下列内容还不足以在真实机器上发布和回滚：

1. **三件套版本矩阵。** 需要冻结 App、Hook DLL、catalog 的兼容组合、升级顺序、版本不匹配时的降级行为（尤其是 Hook catalog hash gate 拒绝时不能半渲染），以及旧 Provider / 旧 `inline-slider`/`flex-left` 模板在新增七原语期间继续工作的证据。P3 不能拆掉旧渲染路径后再验证新原语；应先让新旧路径按 schema/catalog 版本并存并可切换/回退，直至 S1/S2 与真实 clone 全部通过。
2. **MCP 破坏性变更。** 删除旧 `custom_control_*` 与 Python 预览是客户端可见的破坏性变更，需要明示工具版本/迁移说明，并用新名字承载声明式草稿；不要让旧客户端把新工具误认为旧工具，也不要默默返回旧缓存或继续接受旧调用。
3. **草稿数据不碰撞。** 新声明式草稿必须使用新目录/新 schema 版本；旧 JSON/Python 草稿不能被自动读取为 v4 草稿。卸载/回滚不得删除旧用户数据；P5 的删除决定需另做迁移评估（`PLAN` §1.3 已要求保留数据契约）。
4. **回滚目标与安全后果。** 需要指明回滚到哪个具体版本/哈希（发布前基线、前一 P1/P3/P4 构建），验证配置、`mcp-secret.json`、readToken、旧 Provider、旧草稿与安装记录在升级/回滚后仍可读且不自动启动/监听。注意：直接回滚到当前 v3 构建会重新暴露 M2 页面和旧草稿工具；计划必须将其列为已知回滚后果，或指定不含该暴露面的回滚构建。
5. **S2 前置条件。** P3 验收写“卸载恢复/故障注入不回归（S2 仍需矩阵）”，而当前 `TEST-REPORT-v3.md:46–51,110–114,205–209` 明确 S2 仍未完成。不能在 S2 矩阵未通过时把“不回归”当既有能力；P3 Gate 需要 S1+S2 的真实 clone 证据，或显式降级 P3 发布范围。

### B6 — [阻断 P1 验收] 凭据展示/复制口径自相矛盾，且复制面缺生命周期测试

**引用：** `PLAN-v4.md` §5.4（L183–186）与 §10 App UI（L302）；`mcp-v3.md` §6（L85）。

- §5.4 明确“默认 token 掩码，用户可显示/一键复制完整 JSON；复制内容含真实凭据，不写日志”；§10 却写“复制 JSON 脱敏”。若测试按后者验收，会与产品规格冲突；若按前者验收，则“脱敏”只适用于默认展示/脱敏预览，不能描述完整 JSON 复制。必须拆成两个状态和两个断言。
- 复制完整 JSON/token 是一次导出明文凭据的操作，不是普通剪贴板文案。Windows 剪贴板可能被剪贴板历史、云同步或同用户其他进程读取；计划只承诺“不写日志”，没有说明生命周期。需要明确：默认页面展示与日志/审计/错误/诊断/崩溃摘要都不含 token；只有用户直接手势才能显示或复制完整值；复制后是否有“含真实凭据”的明确提示、离开页面/隐藏窗口/关闭服务/轮换时重置显示，以及是否尽力清空剪贴板（仅在剪贴板仍是本 App 写入的值时，不覆盖用户替换的内容）。不要求取消一键复制，但不能把它宣传成“脱敏复制”。
- 当前 `McpPage.xaml.cs:178–186` 直接调用 `Clipboard.SetContent`，`McpRuntimeService.cs:169–176` 用字符串拼接生成含 `type:"http"` 的 `mcpServers` 配置；现有测试只检查字符串包含 endpoint/token（`Program.cs:237–240`），未验证 JSON 可解析、转义、URL 仅回环、剪贴板/日志/崩溃面不泄漏，也未验证真实 MCP 客户端互操作。`TEST-REPORT-v3.md:207` 已承认官方/第三方客户端尚未联调。应按 `mcp-v3` §6 用至少一个官方/目标客户端和两个独立客户端实测，且不要声称同一份 `mcpServers` JSON 对所有客户端通用；不同客户端的远端 HTTP 配置格式可能不同，需列明已验证客户端/版本。

## 3. 必要澄清（不改变方向，但应在相应阶段前落文）

### C1 — [P1，高] 默认关闭/只读在托盘、隐藏与提权状态下的语义

**引用：** `PLAN-v4.md` §5.4（L183–184）、§6.1（L218）、§9 P1（L266–269）；`mcp-v3.md` §6（L84–85）。

- “每次启动 App 重置”需定义为每次**进程**启动；从托盘隐藏再显示不是重启，不应重新开启或重置。反过来，当用户点关闭按钮仅隐藏到托盘时，MCP 仍在后台监听——必须在“隐藏即停 MCP”与“继续运行但托盘有持续可见指示 + 一键停止”之间选定并测试，不能静默后台监听。当前 `MainWindow.xaml.cs:119–128` 是判 `MinimizeToTray` 后直接隐藏，`TEST-REPORT-v3.md:207–208` 明确托盘效果/计数未做。
- `PLAN` §5.4 要求提权/不可用时“明确禁用与可读原因”；服务层现有 `elevated_app_refused` 拒绝（`McpRuntimeService.cs:63–73`，测试 `Program.cs:225–227`）成立，但 P1 验收还需覆盖 UI 初始即禁用开关、显示用户可读原因，而不是先让用户点击再弹出英文错误码。
- “只读默认开启，关闭后可写草稿”的控件文案容易让用户以为在关闭鉴权；应正向命名写入权限，只在 P4 新工具可用时开放。

### C2 — [P1/P4，中] 测试矩阵需要有阶段阈值、证据索引与明确的不适用规则

**引用：** `PLAN-v4.md` §7（L232–233）、§9（L257–305）、§10（L297–305）。

§10 覆盖类别正确，但多数只是条目，不是可判定的验收表。每个 Gate 应指定：必跑用例集合、期望结果、自动化/实机/截图分类、证据路径（日志、截图、探针 JSON、哈希）、负责人/阶段；P1–P4 各自应达到“要求用例 100% 通过，任何跳过/降级需书面签字”，不能把“clone 不支持 150%”或“未装某客户端”写成通过。建议把每个反例的期望 HTTP/JSON-RPC/错误码/schema 错误码写死，避免“未崩溃”被当成安全通过。

### C3 — [P0/P4，中] 威胁模型措辞要限定在“守规客户端/工具面”，不要暗示同用户隔离

**引用：** `PLAN-v4.md` §1.3（L30）、§6（L218–223）、§10（L303）；`custom-control-v3.md` §1、§5、§6 对同用户风险的说明仅作历史依据。

同用户进程可以读取同用户文件、Hub discovery/readToken，必要时也可解密 CurrentUser DPAPI 密文。因此 v4 的保证应是“Renderer/App 不解释 Agent 内容；MCP 工具面/默认关闭/只读/无执行工具限制守规客户端；Provider 仍是外部代码，不由本流程变成受信任代码”，不能写成“Agent 无法绕过”或“无任意代码”而不限定范围。P4 的声明式草稿也应按此表述；同用户恶意代码不在本设计的隔离承诺内。

## 4. 对现有报告/基线宣称的核对（哪些可能被夸大）

`TEST-REPORT-v3.md` 对未完成项的自我披露总体诚实，尤其明确写了 S1、S2、M2 Gate 未关闭、官方 MCP 客户端未跑、Draft 最新构建未重新部署（L46–51、207–209、235–247、258、266）。以下是容易被二次汇总放大的具体点：

| 现有说法 | 源码/测试证据 | 评审意见 |
|---|---|---|
| L59：投影不含“内部 epoch counters” | `src/deckhub2/api.py:425–426` 直接复制 `snap["rows"]/["tiles"]`；`state.py:87,98–99` 的 row/tile 含 `layoutRev`、`leaseEpoch`；`test_v2_app_projection.py:126–130` 的禁止列表没有检查这两个键 | 应改为“已剔除 instance、heartbeat、pending、debug eventEpoch 等字段；`layoutRev/leaseEpoch` 仍在 rows/tiles 中”。要么在 v4 的 MCP DTO 中剔除，要么正式把 revision 字段列为可暴露字段。 |
| L154–155：“状态/快照/目录都只经……显式 JSON DTO” | catalog 分支是 `JsonNode.Parse(res.Document.Value.GetRawText())` 后原样返回（`V2McpBackend.cs:147–154`）；`V2HubClient.cs:171` 允许读到 1 MiB；无 64 KiB/截断处理 | 状态和快照有模型类，但 catalog 不是白名单 DTO；这是 MCP 输出最小化与上限的实际缺口。 |
| L153/L230：工具调用闭集、真实 `tools/list` | `McpProtocol.cs:285–306` 返回空 inputSchema；Draft 工具的额外字段不被 `OptString` 拒绝；测试只数工具名/数量 | 对 `wcb_*` 无参数的工具和 approve 类未知工具，现有测试成立；不能扩展成“全部工具 schema/闭集已验证”。P4 新工具必须补齐。 |
| L366（以及 L202 等累计 `checks passed`）：183/183 项 | `artifacts/test-v3-runs-uninstall.log` 确实为 183/183；但测试工程仍编译/打包 M2 Python 运行时并测试旧草稿工具（`McpTests.csproj:10–23`、`Program.cs:235–240,268–299`）；没有官方客户端、UI 剪贴板、失败鉴权限速、在途撤销、新协议 schema 的覆盖 | 数字真实，不等于 v4 安全验收通过；它是混合了历史 M2 实验代码的累计断言数。引用时应标注“v3 基线 183 项，本文件未复跑”。 |
| v4“无任意代码/CSS/XAML” | PLAN 的边界限定在 Renderer 不执行 Agent 提供内容；App 仍运行自己的 C#/静态 XAML，外部 Provider 仍可执行任意代码；现有 `CustomActionsPage.xaml.cs:70–96` 使用内置常量 XAML | 计划本身基本准确；报告和 UI 不应省略“Renderer/App 不执行未信任内容、Provider 在外部”这些限定，以免被理解为整个系统无代码执行。 |

另：`TEST-REPORT-v3.md:207` 的“官方/第三方 MCP 客户端互操作尚未跑”、L246 的“128 项构建未重新部署 clone”、L258/L266 的 S1 未完成、L110–114/L205–209 的 S2 未完成，都是重要的反面边界，汇总到发布说明时必须保留，不能被“183/183”或若干截图覆盖。

## 5. 测试矩阵是否可验收

**结论：可验收性方向成立，但按当前 `PLAN` §10 原文还不能直接作为关门清单；补齐下列测试和阈值后才可验收。**

已具备的正面内容：原语契约/视觉状态矩阵、模板负例、App 状态与复制、MCP 权限负例、真实 clone 兼容与卸载恢复都被点名；§7 明确不以单张截图宣布 S1 通过，§1.3/§11 也明确不把 Python 标准库当安全边界。这些应保留。

必须补充（按 Gate 执行，详见下一节）：

1. **M2 不可达负例：** 启动/`--background`/托盘恢复、发布包清单、MCP `tools/list`/`tools/call`、旧 `custom_control_*` 调用拒绝、无 `runs.json` 启动写入、无 Python 子进程。
2. **MCP 生命周期：** 首次启动默认关闭、开启手势、降档/轮换/停止/退出对 keep-alive 与慢在途调用的撤销、重启只读、提权 UI 禁用、端口占用、DPAPI 损坏、失败鉴权 429；当前测试仅覆盖其中一部分。
3. **MCP 协议与输出最小化：** 完整 inputSchema、未知字段拒绝、全白名单输出、catalog/snapshot 字节上限与 `truncated`、查询串拒绝、`Accept` 行为、慢头/大/深/并发；失败码逐项断言。
4. **凭据复制：** 默认掩码、脱敏预览、显式完整复制、JSON 转义/解析、剪贴板清理与提示、App 日志/审计/错误/崩溃摘要金丝雀、至少两个独立客户端 + 目标官方客户端。
5. **声明式草稿无副作用：** 在 create/update/validate/request_review 后断言无 Hub 写入、无进程创建、无设备/Provider 调用、无 Hook 状态变化、无 catalog/config 哈希变化；App 预览无网络事件；非法声明只读降级。
6. **模板/原语输入边界：** 对每个 primitive/template 字段做闭集、类型、有限数、零/负 step、极值、文本控制符/bidi/超长、重复 id/槽位、超限节点/深度、陈旧 patch/重复事件的自动化向量；Hub 与 Hook 各验一次；危险字段（`xaml/css/style/brush/script/url/command/dll` 等）必须被拒绝而不是被忽略。
7. **兼容/回滚：** old provider 样例、v2 catalog/template、Hook hash gate 拒绝、升级/回滚后的配置/DPAPI token/旧草稿/已安装记录、回滚后的 M2 暴露面；以及 S1/S2 在真实 clone 的证据索引。

## 6. 非阻断建议

1. 用独立按钮（显示、复制 token、复制完整配置、轮换）而不是把凭证操作伪装成 `ToggleSwitch`；这能避免“关闭鉴权”的误解。显示/复制后自动超时隐藏；离开页面/隐藏窗口/停止/轮换时重置显示；仅在剪贴板仍等于本 App 写入值时尽量清空并提示剪贴板可能被历史/云同步保留。
2. `BuildClientConfigJson` 改用 `JsonSerializer` 并固定 `http://127.0.0.1:<port>/mcp`，不要让任何输入参与 endpoint/header 拼装；页面复制配置前显示“完整配置含真实 Bearer token”。如要支持多客户端，提供明确的客户端预设而不是声称单一 JSON 通用。
3. 复用 v2 的“编译上界、catalog 只能收窄”模式（`src/deckhub2/constants.py`）；把 v4 原语/模板/草稿上限写成检查清单并在 Hub/Hook/App 三处做同一套向量测试。另建议对 `XamlReader.Load`、`Assembly.Load*`、`Process.Start`、WebView/脚本引擎等 API 做 CI 静态清单审查，确认不可从 Provider/草稿数据到达。
4. 保留 `TEST-REPORT` 的诚实口径：继续明确区分“服务逻辑测试”“UI 真机点击”“clone E2E”“官方客户端互操作”。发布评审引用检查数时同时给出覆盖范围与未跑项。
5. 短期把 `mcp-v3.md` 标为“部分被 PLAN-v4 取代”，避免下一位实现者按 §4.2 的旧工具表重新接线；或者直接产出 v4 MCP spec 并在旧文件顶部链接过去。两者选一，不要留双权威。

## 7. 可执行 Gate 清单

> 以下为后续阶段执行/验收用；本次只读审阅未运行。每项“通过”必须附命令输出、截图、探针 JSON 或日志哈希；“未做/不适用”不得算通过。

### G0 — P0 文档冻结

- [ ] **G0-1（B1/B2）** 更新 `mcp-v3.md` 的权威状态或新增 v4 MCP spec：保留的传输/认证/会话/限额基线与退役的 `custom_control_*` 工具分节明确；全文不再把 Python 草稿工具列为当前工具。通过：搜索 `custom_control_create` 等旧工具不再出现在任何“当前/默认/Draft 可用工具”表；新旧 spec 文件互相引用失效范围。
- [ ] **G0-2（B1/B3/B4/B5）** 在 `PLAN` 或评审决议中写清：P1 只做不可达冻结；声明式模板/草稿规范归属 P2/P4；自定义模板布局独立 gate；回滚目标构建与 M2 回归风险；S1/S2 未通过前不发布。

### G1 — P1 合并前（MCP 默认关闭/只读、冻结、App 信息架构）

- [ ] **G1-1（B1）** 发布版不可达 M2：启动后的导航树无“已批准的控件”，无路由到 `CustomControlsPage`；`App` 构造路径不实例化 `CustomControlRuntimeService`；App 启动前后 `runs.json` 哈希不变；`McpRuntimeService.Start` 不实例化 `CustomControlStore`，不存在可调用的 `SetDraftWritesEnabled`；发布目录无 `controls/launcher.py`、`controls/sdk/**`（或书面豁免）。通过：源码引用检查 + 发布目录清单 + 启动探针 + 实机截图；旧 M2 文件保留。
- [ ] **G1-2（B2/B6）** MCP 只读面收敛：真实 `tools/list` 恰为 3 个 `wcb_*` 工具；`custom_control_*`/approve/install/run/stop/device/http/shell 调用均被拒绝；每个工具 `inputSchema` 与规格一致；catalog/snapshot 改为显式 DTO 并可核对键集合/字节上限/`truncated`。通过：原始 HTTP + 客户端实测；对 `layoutRev/leaseEpoch` 等敏感/内部字段有明确保留或剔除结论。
- [ ] **G1-3（B2/C1）** 生命周期：普通启动和 `--background` 均无监听；仅本次 UI 手势开启；提权 UI 初始禁用且有可读原因；隐藏到托盘时已实现“停服务”或“托盘持续指示 + 一键停止/打开”；退出释放端口；重启回只读；配置中无 `enabled/level/draft` 等可恢复字段。通过：`Get-NetTCPConnection`/TCP 探针、退出/重启测试、截图、配置 diff。
- [ ] **G1-4（B2）** 撤销与限速：慢在途调用期间降档/轮换/停止/退出后，写入提交点被取消或拒绝；旧 token/session 与 keep-alive 失败；失败鉴权超阈值返回 429；带 query、错 Origin/Host、重复安全头、超限/深/慢请求均按表拒绝。通过：新增自动化用例及原始 HTTP 结果。
- [ ] **G1-5（B6）** 凭据复制：默认视图和复制预览脱敏，无自动明文展示；显式“显示/复制完整配置”有明确提示；输出 JSON 可解析且只含回环 endpoint、正确 header；App 自有日志/审计/错误/诊断/崩溃摘要无 canary token；剪贴板清理/标记行为符合决议；`mcp-v3 §6` 的目标客户端互操作通过并登记客户端/版本。通过：UI 自动化/实机截图 + 日志扫描 + 客户端记录。
- [ ] **G1-6（B5）** 升级/回滚基线：从当前 v3 构建升级后旧配置/旧 Hub discovery/`mcp-secret.json` 可读且不会自动启用；明确回滚构建和哈希，实测回滚后端口/页面/旧功能；若回滚会恢复 M2，记录为明确已知风险或改选回滚构建。

### G2 — P2 契约与验证器

- [ ] **G2-1（B3）** 评审通过 v4 primitive/template schema：逐原语闭集字段、数值/文本/ID 上限、状态/事件语义、去重/陈旧规则、模板只能引用编译注册表、无任意样式/布局/脚本字段。通过：schema 文件 + 示例向量 + 评审签字。
- [ ] **G2-2（B3）** 双层负例与模糊向量：Hub 与 Hook 对缺槽/多槽/错类型/重复 id/超大/超深/NaN/Inf/零负 step/控制符/bidi/危险字段全部拒绝且不产生事件；正常样例、legacy `inline-slider`/`flex-left` 和版本不匹配行为有结果。通过：新增自动化/静态测试日志；不把“忽略未知字段”算通过。

### G3 — P3 原语与兼容

- [ ] **G3-1（B3/B5）** S1/S2 真机矩阵完成：七原语适用状态 × Light/Dark/HC × clone 实际支持缩放，截图证据索引齐全；未测缩放/组合明确列缺口；卸载恢复、故障注入、真实 Hub/Provider/Control Center 正常。通过：截图/日志/测量记录；不得以单张截图或占位样式关闭 S1。
- [ ] **G3-2（B5）** 新旧渲染路径并存/切换策略落地，旧 Provider 样例回归；发布包（App+Hook+catalog）有匹配哈希清单和回滚包；回滚到前一构建后旧 Provider/config 正常、无自动监听/启动、无数据丢失。通过：实机升级/回滚日志与前后哈希。

### G4 — P4 声明式草稿与预览

- [ ] **G4-1（B1/B4）** 独立的 v4 declarative draft spec 通过：新目录/schema、新工具名、闭集字段、上限、CAS/原子写、状态机、无旧 `authoring`/`custom_control_*` 复用；工具表无 approve/install/run/stop/device 工具，完整 inputSchema，未知字段拒绝；无 Python/launcher 路径；`PLAN §6.5` 旧工具保持退役。通过：规范 + schema + 工具清单断言 + 旧工具调用拒绝。
- [ ] **G4-2（B4/C3）** 无执行/无副作用金丝雀：对声明式草稿执行 create→update→validate→request_review，断言 Hub 写入/事件/seq 无变化、设备/Provider 调用 0、新进程 0、catalog/config/Hook 状态哈希不变、无批准/安装记录；App 预览本地状态变化但无网络写入且始终标“预览，不驱动真实设备”。通过：插桩测试/进程树/Hub 审计/哈希对比 + 实机截图。
- [ ] **G4-3（B3/C3）** 静态与运行时防注入：草稿/Provider 输入不可达 `XamlReader.Load`、动态程序集/脚本、样式解析、任意 URL/命令/路径；App 预览仅使用编译模板/原生控件；负例确认不能以 `tpl/xaml/css/style/brush/script/url/command/dll` 绕过。通过：代码可达性审查 + 负例测试。

### G5 — 发布前总门

- [ ] **G5-1（B5/C2）** 版本兼容/回滚矩阵、威胁模型与未跑项清单进入发布说明；`PLAN-v4` §10 全部条目有阶段阈值/负责人/证据路径；汇总报告保留“未跑 ≠ 通过”，不以累计 check 数替代验收。
- [ ] **G5-2（全部）** 在真实非提权 clone 执行一次完整 P1–P4 回归：默认关闭/只读、启停/托盘、官方与独立客户端、凭据复制 canary、旧 Provider/旧 App 回滚、S1/S2、声明式草稿无执行；全部 Gate 绿或经书面风险签收后才可撤下对应临时开关/旧路径。

## 8. 审阅边界

- 本报告只覆盖上述 P0 计划与其安全/QA 可验收性，不评审视觉设计细节、营销文案或未来统一后端/服务架构本身。
- 本次未执行构建/测试，未验证真机截图；数字与“已测”均为仓库现有记录与源码对照。
- 建议负责人对 B1/B2/B6 先给书面处置（修订规格或调整验收），再进入 P1；B3/B4 在 P2/P4 编码前关闭；B5 在 P3 发布前关闭。 

---

## 9. DRAFT-2 复审（QA B1–B6 / G0）

**结论：APPROVED WITH GATES。** QA 的 B1–B6 已在 DRAFT-2 的计划/文档层关闭；G0 的 QA 复核为**有条件通过**——改准下面 4 处文字后即可签收，无需重开方向评审。G0 整体仍待架构、UX 两路确认；G1–G5 的实现验收尚未执行，不因本轮文档修订而关闭。

### 逐项关闭依据

- **B1 关闭（文档层）**：`PLAN-v4.md` §13.6（L405）明确 P1 移除 M2 的导航/路由/托盘/快捷入口，不构造 `CustomControlRuntimeService`，不读/写 `runs.json`；`McpRuntimeService` 不构造 store/installer/launcher、无可达 `SetDraftWritesEnabled`，发布包不含 Python launcher/SDK。`mcp-v3.md` 顶部与 §4.2（L46–48）已将六个旧 `custom_control_*` 工具全部退役；P4 使用全新的 `control_group_draft_*` 工具族与独立目录。
- **B2 关闭（计划层）**：`PLAN-v4.md` §13.6（L406–407）将真实闭集 `inputSchema`、服务端未知字段复验、显式白名单/≤64 KiB 截断、去除 `layoutRev/leaseEpoch`、query/fragment 与 `Accept` 校验、失败鉴权限速、并发连接上限、提交点 generation/权限复验与在途撤销、继承 ACL 实测都写入 P1 Gate；具体实现仍须按 G1 取证。
- **B3 关闭（计划层）**：`PLAN-v4.md` §13.3（L363–386）已固定七个 primitiveId、闭集 props/事件、五个编译模板 id、ID/文本/数值/数量/深度上限、危险键及 Hub+Hook 双层 fail-closed。仍需按下方文字修订消除 `style` 与公共字段的歧义，并在 P2 形成正式 schema/向量。
- **B4 关闭（计划层）**：`PLAN-v4.md` §13.4（L388–393）与 §13.7 P4（L418）明确只实例化内置编译模板、填槽位值；禁止模板/布局/样式/脚本/事件目标/设备绑定；新目录/schema/工具族不与旧 Python store 混用；真实预览需 P3 parity，否则只保留示意；无执行/无副作用金丝雀列入 P4 Gate。
- **B5 关闭（计划层）**：`PLAN-v4.md` §13.1（L344–351）与 ADR 0004 §1 冻结 legacy v2、定义 v4 独立版本/命名空间和兼容矩阵；§13.6（L410）规定 P1 是首个冻结 M2 的发布、旧 v3 回滚会重新暴露 M2 须披露、P1+ 使用独立回滚包，升级/回滚不损旧配置与数据。P2/P3 仍需按实施 Gate 实测。
- **B6 关闭（计划层）**：`PLAN-v4.md` §13.5（L397–398）与 §13.6（L409）已把掩码预览与“复制含连接密钥的配置”拆为两个明确状态，改用普通按钮，不显示指纹；完整 JSON 由 `JsonSerializer` 生成、导出提示含真实密钥、说明剪贴板留存并尽力清理，日志/审计/错误/诊断/崩溃摘要做 canary；并承诺记录实际验证的客户端名称/版本。`TEST-REPORT-v3.md` 顶部口径更正与 `v4-resolution.md` “历史报告口径更正”也已同步。
- **G0-QA**：旧工具退役、P1 范围、基线补课、威胁模型、回滚原则和报告更正均已有落点；以下文字修正属于签收前编辑，不重开 B1–B6。

### 需改的准确文字

1. **`PLAN-v4.md` §13.3：`style` 既允许又被禁止（P2 前必须改）。** L373 将 `style` 列为 `v4.text` 的闭集 props，L386 又把 `style` 列入必须拒绝的危险键（`xaml/css/style/brush/script/url/command/dll/tpl/expression`）。建议把 `v4.text` 的有限排版属性改名为 `textStyle` 或 `typography`（枚举），并将 L386 改为“任意通用 `style`/样式对象、CSS、brush、模板/脚本覆盖字段”；否则 P2 无法同时实现这两条闭集规则。
2. **`PLAN-v4.md` §13.3：闭集 props 表与公共模型字段未对齐（P2 前必须改）。** L367–376 表头称 `props` 为闭集（除 `id/kind/stateRev` 外），但表中没有 `status/statusText/errorCode`，而 L361 仍把 `busy/status` 定义为 Provider 模型、L382 又规定 `status` 长度上限；`ackOpId`/`opId` 也未说明属于 item、props、event 还是 ack 层。请增加一节“公共模型/ack envelope 字段”（或明确从 §13.2/§13.3 删除这些字段），并与原 §3.1 的通用字段表对齐。
3. **`PLAN-v4.md` §13.3 L382：控制符策略措辞有歧义。** “拒绝 C0/C1 控制符（不含 tab/LF/CR 的展示文本策略统一禁止换行）”无法确定 TAB/LF/CR 是允许还是拒绝。建议改为：“拒绝 C0/C1 控制符与 bidi 控制符；首批展示文本一律单行（禁止 CR/LF）；TAB 是否允许须在 P2 schema 中按字段明确；如需多行仅在 P2 schema 中逐字段声明。”并统一字数口径为 Unicode scalar。
4. **`mcp-v3.md` 两处历史文字需收口。** §2 L20 仍写 token 为 Base64Url，与 `PLAN-v4.md` §13.6 的“64 位小写 hex”冲突（虽顶部已声明 PLAN 优先）；建议 L20 直接改为“当前实现为 64 位小写 hex（256-bit CSPRNG）；历史 Base64Url 表述不再适用”。§4.2 标题已标退役，但 L52–56 仍保留旧 `baseSha256`/`inputSchema`/`structuredContent` 正文；请在这几段前加“以下为 v3 Python 草稿历史算法/接口记录，不适用于 v4，不构成当前规范或验收依据”，或删除，避免被误读为仍有效。

---

## 10. G0-QA 签收确认（文字修订后）

**G0-QA 可签收。** 已核对 `PLAN-v4.md` §13.3：`v4.text` 的有限排版属性已改为 `typography`，不再与危险键 `style` 冲突；L379 已把 `stateRev`、`ackOpId`、`opId`/`gestureId` 及可交互原语的 `status`/`statusText`/`errorCode` 归属单独列为不属于 props 的公共模型/协议元数据；L384 已明确仅 `v4.text.text` 允许 LF（CRLF 规范化、无 CR/TAB），其余文本字段单行并拒绝 TAB/CR/LF。`mcp-v3.md` L20 已统一为 64 位小写 hex，§4.2 L52 已加“仅历史记录”标题。先前 4 点均已关闭，无剩余 G0-QA 阻断；QA B1–B6 保持关闭，G1–G5 实现 Gate 与 G0 的架构/UX 确认仍独立待办。
