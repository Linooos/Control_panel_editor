# PLAN-v3 独立架构/视觉评审

评审对象：[PLAN-v3.md](../PLAN-v3.md) DRAFT-1；基线 `d1e849a`。证据：[hook_tap.cpp](../../src/renderer-v2/Hook/hook_tap.cpp)、[deck_layout_v2.h](../../src/renderer-v2/deck_layout_v2.h)、[config.cpp](../../src/renderer-v2/Hook/config.cpp)、[TEST-REPORT-v2.md](../TEST-REPORT-v2.md)。

## Verdict

**REVISION REQUIRED**。D3 的职责划分成立：App 只做只读运维视图与操作者本地可见性偏好，不做第二个 Provider 编辑器；D6 的受管控件在协议上仍是普通 Provider。阻断来自 D1/D2/D5/D6 的表述与现有代码或实际隔离能力不符；按原文验收会产生假通过或错误的安全承诺。

## Blockers

1. **B1 · Critical · D1（L51）、Gate S1（L130）、D3（L135）与现有 Hook 冲突。** 计划称原生覆盖仅有 L1Grid 子项、RowDefinitions、自身行属性；但 `d1e849a` 的启用路径无条件调用 `EnsureOuterScrollWrapper`（4776）：把原生 `RootGridView.Template` 换成插件 `XamlReader` 载入的裸 `ItemsPresenter`（3546–3553），再包进插件 ScrollViewer 并重新挂父（3567–3599）；还改写 ScrollViewer 模式、`ItemsWrapGrid`/`ItemsPresenter` 高度（4824–4866）、`SetPagerNumberOfPages(…,1)` 并隐藏翻页器（4908–4918），写 filtered `ItemsSource`（4760–4768）及原生 `GridViewItem.RenderTransform`（4804–4810）。因此 Gate S1“不改变原生 ItemsSource/分页”对基线已不成立，`ClearV2OnUI`（1794）也只删行与 overlay，不撤销这些改写。**必须：**在 ADR 与矩阵逐项登记每处原生改写的归属（接管模式既有行为/v3 新增）、模式开关、前后值、事务与恢复；明确豁免并回归接管模式固有改写，不得再写“仅 L1Grid”。若要求彻底回退，D3 同时关闭两区域时必须撤销模板、包裹、分页、尺寸改写，并逐属性比对原生树。

2. **B2 · High · D1（L47–51）、S2（L134–138）：L1 回退尚非正式安全契约。** `ResolveV2HostOnUI` 仍优先选 Slider 到 SlidersGroup 间任意普通竖向 StackPanel（1555–1557），找不到才用 L1；未经实测的分支不应优先于已测分支。`RemoveV2RowsOnUI` 只靠 weak_ref 回写原行/span，不核父身份，也不核现值（1722–1745）：若挂载期间原生重写 Grid.Row/Span，旧值会覆盖新布局；插入的 RowDefinition 没有身份记录，却按 `m_v2L1InsertRow` 下标连续删（1734–1737），期间原生增删定义会误删原生项。XAML 访问冲突不可被 `catch` 捕获，“失败完整回滚”实际只覆盖 HRESULT/异常。**必须：**删除或同等门控未测的 StackPanel 路径；首次修改前校验命名元素唯一、宿主 build 指纹、sgRow 与行列定义结构；事务强引用每个插入的 RowDefinition，并记录原值/插件写入值，恢复仅在 parent 相同且 current==written 时执行，否则不盲写、零插件行、输出冲突码；新增“挂载中”原生行 ActualHeight/top 不变断言，而不仅看卸载后相等；压测挂载中原生改定义/span、弱引用失效、第 k 项失败及 ShellHost 重建。

3. **B3 · High · D2（L53–68）、S1（L125–130）、§5：视觉门不可验证，placeholder 仍可达。** `MakeV2LayoutMetrics` 仍注入 480/108/96 等工程占位值（2017–2047），`MakeV2TileVisual` 使用硬编码中性 palette（2054–2076），与布局头“没有隐藏的生产 fallback”相反。Gate 只查 `neutral_placeholder` 字样，改名即可规避；`可行时复用`、`安全实例化`、tile“四态+active”也没有操作定义——PLAN-v2 的 tile 无 enabled，disabled tile 并不可达。≤1 DIP 只定义在 100% DPI，未规定 125/150% 的物理像素取整误差；HC 下冻结的采样颜色也不会跟系统色变化。**必须：**按 kind×主题×DPI×输入方式冻结可达状态矩阵（含 active-hover、focus、键盘）；只允许公开 WinUI 控件/主题资源及运行期公开依赖属性采样，禁止从原生二进制/私有资源库静态提取或改原生模板；缺失或过期 token、测量为空时必须不挂载并报未验收，用故障注入证明无任何占位分支可达；颜色用 ThemeResource/SystemColors 的引用身份加有效值验证，采样常量仅可作测试断言；DPI 换算为 DIP 后比较并记录取整。

4. **B4 · High · 信任表（L36–37）、D6（L105–107）、M2（L169–170）：受管控件只在协议上是 Provider，不是 OS 隔离。** 已批准的 Python 可 import 标准库 `os/subprocess/ctypes/socket`，以同用户普通进程运行即可读取当前用户 DPAPI 保护的 `mcp-secret.json`、App 配置及用户可写目录，也能派生不受控子进程。因此“不改 App/目录/其它 Provider、无 Hook 特权”是规范要求而非技术事实；“最小环境、工作目录隔离”不限制权限。**必须：**改写威胁模型为“批准＝允许以操作者身份执行任意受管代码”，移除沙箱式承诺；若要真隔离，用 AppContainer/受限令牌加独立 ACL、仅允许到 Hub 的必要网络能力。无论哪种，首版运行器都必须：Job Object `KILL_ON_JOB_CLOSE` 回收整棵进程树并用句柄而非裸 PID；已安装副本只读，启动前重新核验全部文件哈希与重解析点；用 `-I -B` 类隔离解释器参数、显式指向打包的 wcb.v2，禁 site/usercustomize 与写 `__pycache__`；不向子进程传递 MCP/Hub 管理令牌。做不到进程树与只读快照就应把“启动/运行”移出首版。

5. **B5 · High · D5（L86–92）、M1（L152–158）：内嵌 MCP 缺少进程完整性前提。** App 内嵌本机服务的职责可以成立，但仅在 App v3 以 Medium integrity、非管理员运行时成立。若基线需要提权，监听器、令牌与草稿解析都在高权限进程内，回环绑定和当前用户 DPAPI 不能阻止同用户或已批准代码。**必须：**M1 开工前记录 App 实际完整性级别与令牌；若升权，将 MCP 和只读状态获取拆入独立非提权进程，经白名单 IPC 取投影视图。MCP 工具只返回显式 allowlist DTO，禁止透传原始 `hub.json`、配置或异常原文中可能出现的 token；M1 测试加进程完整性断言与敏感字段模糊测试。

6. **B6 · High · 基线声明 §0（L4）、V0（L120）与 TEST-REPORT-v2。** 证据账本自相矛盾：§4（L131–147）称已完成坏目录/哈希失配实机截图、A/B 及 more 事件，§5（L151、153）却称这些未执行；L59“Hook 仍未集成”也与 §4 冲突。报告还承认归档 DLL `8c8a…` 来自“只删重复诊断日志”的最终重建之前，截图并非严格对应归档二进制。V0 不能以未统一的账本作基线。**必须：**逐条核对并把 §5 收敛为真实剩余；每张证据登记 commit、源码差异、构建日志、DLL SHA；重编并归档可对应源码的二进制或把旧证据降级为临时参考，再进入 S1。

## Non-blocking recommendations

- D3 方向批准，但须补本地偏好契约：schema 与唯一写入方归 App，临时文件加原子替换并保留未知字段；Hook 读到坏/半写配置时保留上次有效值，不能像现有 `LoadHookConfig` 静默回落默认“开启”而重新露出操作者已隐藏的区域。两开关只影响本机挂载，不改 Hub 快照、lease、事件计数语义；关闭时只删本插件节点，基线原生恢复另按 B1 定义。
- App 预览明确标“非权威示意”；勿用其截图验收真实壳。若宣称与 Hook 共用 token，应由同一测量产物生成两端的只读常量并做一致性测试，否则只复用设计说明。
- Staging 工具除 `..`/链接外，还应按句柄打开并拒绝 ADS 冒号、尾点/尾空格、CON/NUL 等设备名与大小写碰撞；`ast.parse` 对不可信源码设时间/内存上限，UI 仅以纯文本显示草稿。
- D2 的原生复用结论应按元素分别记录“公开复用/实测复刻”，不要用一个 PoC 的成功覆盖全部 tile 与行按钮。

## Required gates/tests

- **V0：**B1–B6 均落到计划文本或 ADR；`docs/adr/0003-l1grid-flat-row-host.md` 含完整原生改写清单与失败码；基线账本核对完成。
- **S1：**一次性 clone 只读采样，验证对象是最终交付 DLL；每种 kind/状态/主题/DPI 有原生对照图、资源来源、几何差值表。注入缺失/过期 token、空测量、未知主题，断言零新增视觉并记录未验收码；扫描生产可达分支而非字符串。
- **S2：**挂载前/中/后三段快照（RowDefinitions 身份、Children 顺序、每个子项 Row/Span/Transform、原生 ActualHeight/top）；故障注入覆盖第 k 项挂载失败、原生插入/删除行定义、原生改行号/span、弱引用失效、100 次开关与 ShellHost 重启；关闭两开关后与进入接管模式前的基线逐项比对。
- **M1：**启动前后进程完整性；非回环/错 Host/Origin/无 token/轮换后旧会话均拒；用含哨兵 token 的假 hub/config/日志验证工具返回与审计不含秘密。
- **M2：**恶意草稿尝试读 `mcp-secret.json`、写安装目录、派生孙进程、启动前替换已安装文件，记录实际结果；未上 OS 沙箱时不得把前两项“可读可写”当沙箱测试通过，只能验证审批不自动执行与 Job Object 清场、哈希拒绝生效。最终报告按 B3 的实机证据口径，不以 App 预览或占位截图签收。
