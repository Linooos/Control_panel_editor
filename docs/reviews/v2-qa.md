# Renderer v2 QA / 发布评审

评审对象：[PLAN-v2.md](../PLAN-v2.md) DRAFT-1，工作树 `5c0fabc`（基线 `47c4c0a` 之上的 docs-only 提交）。
范围：可测试验收、失败模式、v1 兼容、发布流程。本轮只新增本评审文件，未修改代码或计划，未提交、未 push。

**结论：方向可保留，当前稿不能直接作为实现与发布的验收依据。** 共 **6 BLOCKER / 8 MAJOR / 4 MINOR**。v1 基线仍绿，但全部是 v1 断言；v2 的新中心命题——直接子项几何、目录身份、fail-closed、顶部磁贴锁样式——目前都缺少可执行的通过/失败判据。环境侧另有一个独立的硬阻塞：本机没有编译器，也没有可用的测试 clone。

## 0. 本轮实测基线（只读/临时目录）

| 项 | 实测 |
|---|---|
| 工作树 | `main`，HEAD `5c0fabc`，无已跟踪改动 |
| 主机测试 | `python -m unittest tests.test_hub -v`：`Ran 7 tests ... OK`；仅覆盖 v1，无 catalog/Row/顶部磁贴测试 |
| SDK 两份副本 | `src/sdk/wcb` 与 `skill/wincontrolbar-widgets/sdk/wcb` 的 4 个 `.py` 哈希逐一相同；`__version__ = "0.1.0"` |
| v1 交付 DLL | `dist/wincontrolbar-hook/WinControlBar.Hook.dll`，548,864 bytes，SHA-256 `6C8FFFCC102AC588A0ED6ECA859D2953DECA663EC62375BD5F8297D2BE474409`，与 TEST-REPORT 一致 |
| ROOT | `E:\VM\VMWARE\Windows 11 x64 ROOT\...vmx` SHA-256 `C6CE59861B72B861082C698FF50A2213D8C7799D66DB781E218726C5939691DD`，快照 `default`、`1`，与报告一致；本轮未启动、未改 |
| clone | `vmrun.exe list`：`Total running VMs: 0`；`E:\VM\VMWARE` 下只有 ROOT；无 clone 目录 |
| 本机编译器 | `cl`、`cmake`、`msbuild`、`ninja`、`clang`、`g++` 均不在 PATH；`vswhere.exe` 不存在；未见 VS/BuildTools/Windows Kits 目录；`build_hook.bat` 指向的 VS2022 BuildTools 路径不在本机 |
| 运行态配置 | 仓库 `.runtime` 不存在；`vmtools` 根下无客户端配置；VMware MCP 本次采样连接失败，改用 `vmrun.exe` 只读核对 |
| 目录现状 | `renderer/`、`docs/renderer-runtime-tree.md` 均不存在；计划中的 `renderer/catalog/catalog.json` 尚未创建 |

---

## 一、BLOCKER

### V2Q-B01 [BLOCKER] “原生纵向容器直接子项 + 间距匹配”没有可判定的观测协议

**位置**：`PLAN-v2.md:10-13,128-133,157-160,197-199`。对照 `hook_tap.cpp:895-937,1039-1077,1406-1419`。

**问题**

1. M7 只写“是原生纵向容器的直接子项”“一致或在约定容差内”“截图无明显大空隙”。“约定容差”全文没有数值；参照节点要等 M1 才知道；“无明显大空隙”是主观判断，不能作为发布门。
2. “`WinControlBar_DeckHost` 不再存在”只否定了一个名字：改名、换成无 Name 的纵向 Panel、或只包一层仍然能过字符串检查。“树中没有纵向 StackPanel”若按类型扫描整棵子树还会误伤原生 Slider/ToggleButton 控件模板内部的 StackPanel，反之只查插件自建布局骨架才准确。
3. 仅凭 `hook.log` 现在的 `DeckHost attached widgets=N` 无法证明父子关系或几何。旧实现回退到硬编码 `volSliderX=56/volSliderW=246/volIconX=24`（`hook_tap.cpp:897-917`），如果原生音量滑条不可得，拿常量比常量会假绿。
4. `SlidersGroup` 目前只被当作 `FrameworkElement` 引用（`hook_tap.cpp:1180-1184`），其真实类型、直接子项类型、纵向方向属性是 Panel.Orientation 还是 ItemsControl/ItemsPanel 的布局属性，均未测；M7 却直接写死了“原生纵向容器”的断言。

**修订建议：在 M1 冻结测量口径，在同一个发布 DLL 内置只读布局探针**

不要让测试版与发布版分叉。建议 Hook 在布局稳定后（attach/rebuild/detach 及尺寸变化后，经 `UpdateLayout`/下一轮布局完成）写一条带稳定前缀的结构化记录，例如 `WCB_LAYOUT_PROBE {json}`，字段至少含：探针版本、被加载 DLL 的 SHA-256（由测试脚本外部记录并关联）、触发原因、窗口尺寸/DPI scale、`.container`（类型全名、Name、是否纵向及依据的属性、子项数）、`.nativeRef`（原生参照行与原生滑条的 bounds）、`.children[]`（按真实顺序：native/plugin、插件的 `provider/rowId`、根类型与 Orientation、bounds、AutomationId）、`.checks`。

**必须逐条断言的客观事实**（坐标统一为容器坐标；容差建议在 M1 后用实测抖动校准并冻结为常量，例如 ≤1.0 有效像素，不能留空）：

| 断言 | 判定式 / 方法 |
|---|---|
| 同父且直连 | 对每个插件行 `Ri`：`VisualTreeHelper.GetParent(Ri)` 与 `GetParent(nativeRefRow)` **是同一个对象**；该对象等于 M1 记录的 `directParent`；中间没有 Host、ContentPresenter 包装层 |
| 不是旧路径 | `directParent != L1Grid`；`Ri` 不是 `L1Grid.Children` 的成员；父链上不存在 `WinControlBar_DeckHost`；`L1Grid` 的 `RowDefinitions` 数量与绑定在附加前后不变 |
| 容器确实纵向 | 从 M1 实测得到的容器类型读出纵向属性（若为 Panel 则检查 Orientation=Vertical；若为 ItemsControl 则检查 ItemsPanel 及实际子项的纵向排布）。读不到就 FAIL，不猜 |
| 行高 | `abs(Ri.ActualHeight − nativeRefRow.ActualHeight) ≤ Htol`；各行高度差也在容差内。不得把 54px 或 4/2 margin 当期望值 |
| 节距 | 用 M1 中相邻原生行的 top 差得 `nativePitch`；插件相邻行 `pitch_i = top(Ri+1) − top(Ri)`，要求 `abs(pitch_i − nativePitch) ≤ Ptol`；行高对但外间距多加 6px 会被这一条抓住 |
| 间隙 | `gap=top(next)−bottom(prev)` 均等于 `nativeGap ± Gtol`；`gap ≥ 0`，无重叠。只有一行原生参照时，M1 必须给出取自原生模板属性的间距来源并记录，不能回退到代码常量 |
| 原生未被扰动 | 附加前后原生各行的 bounds 变化 ≤0.5px；子项数增量恰为插件行数；移除/重建后子项数、顺序、原生 bounds 恢复基线；不存在重复行或残留 UIA 节点 |
| 水平基准 | 原生参照存在时，插件滑条左缘 X、fill 宽度与原生滑条差 ≤1px；图标/尾部按钮按各自模板期望值；原生缺失时标记 FAIL/BLOCKED 而非用常量兜底 |
| 行是单一水平容器 | `Ri` 根节点是约定的水平布局容器；插件新建的布局容器只有这一个；行内各原语的 bounds 左→右排列、纵向中心对齐差 ≤1px、无纵向堆叠。只检查插件创建的元素，排除原生控件模板内部节点 |
| 无裁剪 | 最后一行 bottom 不超过 M1 记录的容器可视裁剪区；与下一个原生存活兄弟（Footer 等）不重叠 |

**截图只作辅助证据**：固定 VM 的窗口尺寸、主题、DPI，由探测数值主导判定；不再使用“无明显大空隙”这类措辞。M1 同时要记录**至少一个确实存在的原生参照行**；若该环境没有可参照的第二个原生行或原生滑条，M1 文档必须给出替代的原生间距取值来源并说明为何仍算“原生基准”。如果做不到，DoD #1 不具备可验收性，应由操作者重新定口径，而不是用硬编码数字关闭。

---

### V2Q-B02 [BLOCKER] catalog 的身份（版本/哈希）与错配状态机没有规范化

**位置**：`PLAN-v2.md:22,43,98,112,138,141,147,194,202,222`。对照 `bridge.py:154-165`、`deck_bridge.cpp:274-275`、`state.py:55-75`。

**问题**

1. 计划只说“一个版本号/哈希”“catalogVersion/hash”，没有定义：哈希算什么字节、什么算法、大小写、编码、BOM、换行/空白/键顺序是否影响；`catalogVersion` 的合法格式；`catalogHash` 是文件自带还是计算得出。Python 与 C++ 若各自规范化（键排序、数字格式、Unicode 归一化）稍有不同，就会产生两边都“自洽”却对不上的假错配。这是 M2 第一项工作，必须在写校验器前冻结。
2. `hello` 增加字段后的协商是单向的：v1 Hook 的 hello 没有这两个字段，现 Hub 只检查 `proto/op/token/hubInstanceId` 后忽略其他字段（`bridge.py:154-165`）；旧 Hook 的解析器又写死 `proto==1` 且 `type=="slider"`（`deck_protocol.cpp:358,391`），收到 v2 帧只会逐帧 `continue` 丢弃（`deck_bridge.cpp:204-205`），不会报错。跨版本组合会静默失联或误判，而不是得到 `renderer_catalog_mismatch`。
3. 错配发现时机不清：Provider 可在 Hook 连接前发布。计划写“拒绝依赖目录的新发布”，但未定义：已渲染的行在 Hook 以不同哈希重连后是否清除；错配只影响 v2 行还是也停 v1 行；Provider 的 SDK 用旧目录缓存发布时 Hub 怎么处理；修好文件后是否需重新 publish、要不要重启 Hub；错误码的 HTTP 状态、响应附加字段、Hook 日志与 health 字段各是什么。
4. “Hook 与 Hub 读同一文件”只在同机同路径成立；分机时两边各自安装，一致性全靠 hello 对比。

**修订建议：写进 M2/M3 规范并由共享测试向量锁定**

- **身份定义（建议）**：`catalogHash = SHA-256(实际读取的原始 UTF-8 文件字节)`，小写 64 位十六进制；在解析之前先算，坏文件也能在诊断里带哈希。严格 UTF-8，不接受 BOM、非有限数、重复 key；是否允许 CRLF 必须明确。`schemaVersion` 必须为整数 `2`；`catalogVersion` 建议限定如 `^[0-9]{4}\.[0-9]{2}\.[0-9]{2}\.[0-9]+$`（或 semver）并定最大长度。哈希只作文本身份；内容变动必须同步把 `catalogVersion` 递增作为操作规范（哈希兜底发现不一致，版本用于能力协商）。在 Python 与 C++ 放置同一组金标准向量，至少含：LF/CRLF、尾随换行、非 ASCII 注释性文本不存在（JSON 无注释）、键顺序变化、BOM、非最短 UTF-8、超大文件。
- **跨端可见性**：hello 增加强类型 `catalogVersion`/`catalogHash`；建议同时带显式 `renderer:"v2"` 或升 `proto:2`，避免“缺字段”同时表示旧 Hook 与坏 Hook。定义 `renderer_catalog_mismatch` 的统一语义（建议 HTTP 409，error 带 `expectedVersion/expectedHash/actualVersion/actualHash`，不泄露 token）。health 或只读 catalog 端点应给出 Hub 侧版本、哈希、加载状态；Hook 日志给出自身版本、哈希与判定结果。

**必须通过的错配矩阵**（每格都要有自动化或 VM 断言，不能只测一格）：

| 场景 | 期望可观测行为 |
|---|---|
| Hub=Hook：版本、哈希一致 | 正常渲染；health/日志一致；`GET /v1/catalog` 哈希等于文件实测哈希 |
| 版本相同、哈希不同 | 判为 mismatch（不能因版本字符串相同放行） |
| 版本不同、哈希相同 | 判为 mismatch 或至少拒绝 catalog 依赖发布；规则写死并测试 |
| Hook 缺失/非法字段 | 按显式协商策略处理；不得当作正常 v2 渲染；给出诊断 |
| Hook 错配重连时已有 v2 行 | 立即撤下所有 catalog 依赖行、原控制中心完整；状态可查询；修复并对齐后重连能恢复渲染（是否需 Provider 重发写入测试） |
| 错配后 Provider 新发布 | 稳定错误码，无任何部分接收、不推进 layoutRev；Hub 已下发快照字段不变 |
| 错配后旧 `Slider` 发布 | 由兼容策略（见 B04）明确：仍可用或明确拒绝，不能随机取决于字段 |
| SDK 用旧目录版本发布 | 建议 publish 带所依据的 catalog 版本/哈希；Hub 不符则拒绝并提示重新发现，不能按旧语义解释新目录 |
| 旧 Hook + 新 Hub / 新 Hook + 旧 Hub | 至少保证不静默误渲染、不崩溃；明确支持或明确拒绝。当前两端的静默行为（丢弃帧/忽略字段）不可接受为发布态 |

---

### V2Q-B03 [BLOCKER] fail-closed 与 P1 重载边界没有定义成可执行行为

**位置**：`PLAN-v2.md:22,25,101,138-143,160,202,209,222`。

**问题**

- “不部分加载”缺少验收方法；“Hub/日志给出明确诊断”未规定诊断在哪一侧、什么格式、健康状态是什么。
- 只写了 Hook 端的现象，没有写 **Hub 自身目录非法时** 是启动失败、带病启动还是只读降级；这直接决定旧 Provider、health、端口文件与测试期望。
- “P1 在 Hook 重建 UI / App 重启时读取”有两种解释：①每个 Hook 实例激活时读一次并缓存；②每次因 Row 变化重建行时重读。后者意味着改文件可能在活动拖动/快照更新期间半热生效，既非真正热重载又破坏确定性。Backlog 又写运行期无重启热重载。必须二选一并测试边界。

**修订建议：冻结为“每进程一次、不可变、全有或全无”**

- Hub 在启动时读一次；Hook 在一次 Hook 实例激活/App 进程启动时读一次并缓存为不可变模型。行重建、快照更新、窗口重开若仍属同一 Hook 实例，继续用同一缓存；不 watcher、不按 tick/按重建重读。这样“改 JSON 不重编译”仍成立，但需要的是进程重启而非运行期热载。若产品要支持按重建重读，必须另立原子切换规范，不属于 P1 主线。
- 读取语义：单个句柄完整读入一次 → 按读到的字节算哈希 → 完整解析校验 → 全部成功才一次性发布模型；任何一步失败整份作废，不保留半份，不回退到内置默认目录假装成功。

| 故障点 | 必须定义并断言 |
|---|---|
| Hook 目录坏/缺失/不可读/超限 | 原生控制中心照常显示与交互；**零** 插件行（先放一个合法模板再放一个非法模板的样例必须整份拒绝）；Hook 进程不崩、不重启循环；一条结构化拒绝日志（错误码+JSON 路径+字节哈希），不刷屏；旧行若存在必须全部清除；`linkUp`/`hookConnected` 值按规范固定并可查询 |
| Hub 目录坏 | 推荐 fail-fast：明确非零退出码+结构化错误，不写/清除会误导的发现文件，不半启动；**或者**明确降级模式及哪些端点返回何错。二选一写入 ADR，并测试旧 `Slider` 在此状态下的行为 |
| 运行中替换/删除/写一半目录 | 当前进程已渲染行不变、不崩溃、不误报；进行中的拖动不受影响；重启后才按新文件判定 |
| 单侧损坏（另一侧正常） | 两侧各自诊断；不渲染依赖目录的行；不把文件错误伪装成网络断线 |
| 两个校验器分歧 | Python 接受而 C++ 拒绝（或反之）必须被共享夹具捕获并作为缺陷，不能当普通 mismatch 放行 |

---

### V2Q-B04 [BLOCKER] v1 兼容被推迟到 M3 决定，但旧测试已白盒依赖 v1 形状

**位置**：`PLAN-v2.md:5,111,148,151,171,186-190`；`tests/test_hub.py:16-22,31-57,61-112,129-230`；`src/deckhub/model.py:100-108,156-180`；`src/deckhub/state.py:352-396`；`src/sdk/wcb/models.py`。

**问题**

1. “是否升 `/v2` 或保留 `/v1` 在 M3 明确”把数据模型、路由、SDK、事件和测试兼容一起拖到实现中期才定，是最大的返工源。M6 又已经承诺旧 `Slider` 映射 `inline-slider`，方向并非真正开放。
2. 现有 7 个主机测试不是纯黑盒：直接断言 `s.providers["local.fan"].widgets["duty"]["detail"]`、`pending_events == {}`、手工注入 `{"widget":"duty","type":"commit","value":70,...}` 经 bridge 到达；SDK 测试访问 `a._stop`。哪怕 HTTP 表面兼容，内部改成 `rows[].items[]` 也会让这些回归测试成片失败，或诱使实现者修改旧断言掩盖兼容破坏。
3. 旧契约的具体形状：publish 只接受 `slots.quick.sliders`、widget 仅 `type:"slider"`、未知字段拒绝；快照是 `widgets[]` 平铺字段；bridge 事件以 `provider + widget(id)` 寻址、`type` 仅 `change|commit`、`value` 必填数值；SDK `Event(seq, provider, widget, type, value, ts)`。v2 的 `(row, slot)`、按钮 `click`、`value?` 与这些并非天然兼容。
4. 若操作者真有“固定模板结构不可变”，旧 SDK 依赖的 `inline-slider` 就不能被目录 JSON 随意改结构；否则旧 Provider 升级目录后语义漂移。

**修订建议：M2 开始前先写一页兼容 ADR，并冻结 v1 回归套件**

- 建议保留 `/v1` 原路由、原请求体、原响应字段、原 bridge 帧作为永久兼容层；v2 作为加法（可同路由扩展，或显式 `/v2` 并把 `/v1` 请求适配到新引擎），不要删除旧端点。
- 明确映射：`Slider("duty",...)` → 哪一行（建议 row id 即旧 widget id）、哪个 slot、旧 `ev.widget=="duty"`、`patch("duty",...)`/`update({"duty":...})` 如何落到该 slot；旧的 auto/custom detail、量化、latest-wins、fencing 语义不变。新事件对旧字段是超集还是新路由，写清。
- `inline-slider` 若为旧 SDK 保留，应作为内置锁定模板，不允许目录编辑改变其必需槽位/slider 语义；可编辑的应是新模板 ID 或明确版本化的副本。
- 把当前 `tests/test_hub.py` 原样复制为冻结的 v1 合同套件（或原文件永不删改地保留通过）。如果要重构其白盒访问，逐条给出等价的新断言并保留旧套件运行，不得直接改旧断言迁就新内部结构。
- 现有 `tests/native/deck_protocol_tests.cpp`、`deck_state_tests.cpp`、`deck_bridge_tests.cpp` 继续是回归门；若旧 Hook 不再受新 Hub 支持，也在兼容矩阵中明说，并给旧 Hook 明确失败信号而非静默丢帧。
- M5 更新 `fan_sim` 为新结构后，保留一个只用 v1 SDK 的 legacy fixture provider 做端到端：预览/commit/权威回推/退出恢复/retire，证明旧写法在 v2 Hub 上仍工作。两份 SDK 副本同步校验见 MINOR。

---

### V2Q-B05 [BLOCKER] 按钮/磁贴的离散事件与 toggle 状态语义仍未定

**位置**：`PLAN-v2.md:105-110,168,179-180,220`（计划自己写“需评审后定”）。

**问题**

- v1 只支持 slider，事件槽 `pending_events[wid]` 是单槽覆盖（`state.py:391`）。Plan 说按钮若沿用单槽可能合并连点，但未决定。对真实开关/动作，两个快速点击被静默并成一个，或 toggle 点击丢失后 UI 与真实状态不一致，是功能缺陷而非小细节。
- `click` 没有数值；旧 Hub 校验要求数值、旧 SDK `Event.value` 是 float、旧桥 `SendPendingOne` 总写 `value`。新事件字段精确命名（`row` 还是 `widget`、`slot` 还是 `item`）也未冻结。
- toggle 磁贴“由 Provider 回推真实状态”未定义中间态：点击后是否乐观翻转？未确认前再点怎么算？超时/离线/禁用是否回滚？split 的 `more` 是否与主区共用状态机？没有这些，事件验收无法写。

**修订建议：M3 前冻结事件决定**

1. slider 的 `change/commit` 保持 v1 每项 latest-wins，不因按钮改造退化。
2. `click`、磁贴主区/`more`、toggle 请求视为离散事件：建议每 Provider（或每项）有界 FIFO + 单调递增本地序号，不合并；队列满时明确拒绝并诊断，不静默丢旧换新。网络层仍是 best-effort at-most-once，不新增可靠性承诺；若 MVP 坚持合并，必须把“连点可合并”写成产品语义并测试其行为，而不是留给实现者随手处理。
3. 事件 schema 冻结，例如 `{proto, op, hubInstanceId, provider, row, slot, type, value?, seq, layoutRev, leaseEpoch}`；`click`/toggle 可省略 `value` 或只由 `type` 决定。旧 `widget/type/value` 帧继续被接受。Hub 广播同带定位字段，旧 SDK 仅在旧能力下收到旧类型。
4. toggle 建议由权威状态驱动：点击只发一次“请求切换”事件（带目标状态或当前状态），UI 不自行最终提交；Provider 成功回推 `active=true/false` 后显示确认态；拒绝或超时回原态；离线/禁用时不可点或明确发不出诊断。断言：一次物理点击恰一事件；回推后 UIA/样式为 checked；无回推不会永久卡在错误 checked；快速两次点击不会导致 UI 与权威状态相反。
5. split：主区、箭头区各自命中一次只产生对应类型；分界像素两侧各点一次验证；间隙不产生事件；无任何系统 WLAN/蓝牙飞出被打开；每区有独立无障碍名称。具体几何比例待 M5B 原生实测，不在计划阶段臆造。

---

### V2Q-B06 [BLOCKER·执行] 当前环境无法编译或实机验证；M1 是未设硬门的外部依赖

**位置**：`PLAN-v2.md:124-134,195-205`。计划 L126 确实写了“v1 测试克隆已删除，需重建”，这一点不是遗漏；但未说明宿主没有 C++ 工具链，也未把 M1 恢复成功定义为阻断后续原生工作的硬门，且发布路径未覆盖产物回传（见 M-05）。

**风险**

- 本机没有 `cl`、MSBuild、CMake、Windows SDK；`build_hook.bat` 所需的 VS BuildTools 不在本机。M2 的 C++ 校验器、M4/M5 的 Hook、M5B 磁贴、M7 的 native/VM 全部只能在 clone 内完成。当前可立即验证的只有 Python 主机侧。
- clone 已删除，`.runtime` 不存在，vmtools 需重新配对安装（重新产生一次性凭据，不能入库）；guest 内的 MSVC/SDK/Python/WinControlBar 环境需重建。ROOT 有官方安装包缓存 `vendor/cache/WinControlBar-Setup-11.26300.2612.2503-x64.exe`，但把 ROOT 恢复到可编译、可交互、可注入的 clone 不是本地一条命令；本次只读观察到 ROOT 完好且未被改动。
- 如果 M1 无法完成，v2 的 DoD #1/#3/#5 都无法取证；只写代码不出实机证据等于未交付。计划没有给这条路径的停止条件或退回方案。

**修订建议**

- 把 M1 拆出 **M1.0 环境预检门**：clone 已运行且桌面会话可交互、vmtools 命令可往返、guest 内 `cl` 版本与 SDK 可编译、官方 WinControlBar 已安装且临时禁用、当前 v1 基线注入可 `hookConnected:true`；逐项归档原始输出后，才允许开始 M2(C++)/M4/M5/M5B 并声称可验收。M1.0 未绿时只推进主机 Python 单元（catalog Python 校验、路由/模型），并在进度里明确标记原生部分“未编译、未验证”。
- 每个里程碑提交附上实际运行的命令、原始日志、退出码、二进制 SHA-256；最终 v2 DLL 必须在删除 clone 前回传并保存（见 M-05）。
- 重建 clone 属于一次性隔离资产：不把邀请码/密码/token 写入计划、日志或提交；结束核对 ROOT 哈希与快照未变。

---

## 二、MAJOR

### V2Q-M01 [MAJOR] 顶部磁贴“原生种类”清单与 overlay 布局/命中不变量未成为门

**位置**：`PLAN-v2.md:33-39,173-182,220`；v1 现状 `hook_tap.cpp:1957-1977,2212-2384`（自绘 StackPanel 磁贴 + Canvas overlay 按估算 slot 放位）。

**问题**：首版“至少覆盖实际存在的普通动作、开关/状态、分裂”既是 DoD 2a 的承诺，又要等 M5B 清点才知道实际有哪些。特别地，“分裂磁贴主区与右侧箭头是两块原生独立命中目标”尚未被实测证明；若原生某类只是一个整体按钮带装饰箭头，就不存在可直接复刻的“原生 split 命中区”，计划必须在 M5B 设 go/no-go 并由操作者决定是否缩减范围或明确标注插件扩展外观，不能悄悄做成自绘却称原生。另一方面，插件磁贴只放独立 overlay 且“不改原生 ItemsSource”，那它们占据的格子从何而来、会不会盖住原生磁贴、原生网格滚动/重建后是否漂移，都没有可测约束。

**修订建议**

- M5B 先产出 `docs/quick-actions-native-kinds.md`：逐 kind 记录原生样例、实际控件/模板部件、尺寸/列宽/间距/圆角/字体/内边距、各交互态的取值、UIA 名称与模式、可命中区域及事件语义、可证明存在的最小 Win11 build。DoD 2a 改为“覆盖清点文档中确认存在且有原生证据的 kinds，至少两类且包含非普通动作”；split 是否有原生双命中区以该文档为门。
- 测试必须断言：原生磁贴数量、顺序、标题、勾选态在插件磁贴增删前后不变；插件磁贴矩形与任一原生 `GridViewItem` 可视矩形零交叠；overlay 只在插件磁贴自身区域可命中，原生磁贴点击仍由原生处理；每个插件磁贴的可视矩形等于由原生容器实测列/行网格推导出的目标格（容差 ≤1px）。原生磁贴本体的交互（包括 WLAN/蓝牙/飞行模式）不因 overlay 改变。关闭重开、网格重建、尺寸变化后不叠加、不漂移。

### V2Q-M02 [MAJOR] “样式锁死”缺可自动判定的指纹与状态验收

**位置**：`PLAN-v2.md:35-39,173-182,220`。

**问题**：“比较尺寸/圆角/间距/各交互状态与原生一致”“样式字段被拒绝”目前只有方向，没有可核对的属性清单、状态清单或容差；截图肉眼看不出 1–2px 内边距、字号、hover 亮度差。参数变化（改标题或 active）必须只改业务内容，不得顺带改变布局，这一点也没有测试。

**修订建议**

- 每个 kind 在 M5B 文档冻结“固定样式指纹”：外框宽高、圆角、边框粗细、内边距、图标字号与区域、标题字体族/字号/字重/行高、图标—标题间距、主区/箭头区比例、正常/hover/press/checked/disabled/focus 可见态的取值或稳定截图。测试从插件控件实际属性与截图两面核对，与同屏原生样例比较；随主题/强调色变化的原生画刷按运行时实际值比，不写死白色。至少覆盖默认 VM 的固定主题与缩放，并记录 DPI/主题；其他主题/缩放若不在范围，发布说明明确写“未验证”。
- 负例 API：每种 kind 提交 `style/background/foreground/color/radius/font/iconSize/width/height/padding/margin/border/template/children/xaml` 等一律拒绝并返回稳定错误码；错误类型、缺失必填业务参数、错误 kind、把底部原语强行作为磁贴提交也拒绝。Hub 与 Hook 两侧各自校验。
- 正例：仅改 `title/glyph/active` 等白名单业务参数，探针测得几何/样式指纹逐项不变；只有 `active` 引发与原生 checked 对应的视觉态切换。
- 顶部 kind 定义不进入可编辑底部目录：修改目录不能新增/改变任何顶部 kind；目录内出现 kind/模板字段的顶部请求被拒。新 kind 只随版本化插件升级，并补对应原生证据与测试。

### V2Q-M03 [MAJOR] “Provider 无法写 catalog”的检查方法、威胁边界与当前基线行为

**位置**：`PLAN-v2.md:26-30,138-143,188,203`；`src/deckhub/api.py:17,146-150,158-176,198-199`。

**现状实测（v1 基线）**：`GET/POST /v1/catalog` 无 token 返回 401 JSON；带有效 token 返回 404 JSON；`PUT/PATCH/DELETE /v1/catalog` 由标准库默认返回 **501 HTML**，而且发生在认证检查之前。它确实没有写能力，但不符合计划“`POST/PUT/PATCH/DELETE` 到 catalog 路由必须拒绝”的整齐契约，也没有稳定 JSON 错误码可供测试。

**问题**：只在业务层“不提供方法”是弱测试；需穷举传输层、路径变体、客户端可见面与文件层。另，Provider 与 Hub 常为同一 OS 用户，若目录位于用户可写路径，Provider 可直接改文件——计划 L28 已承认靠安装目录 ACL，但验收仍写“Provider 不能修改目录”，两句话必须分层表述，否则会给虚假安全保证。

**修订建议**

- **传输层矩阵**：在 `_dispatch` 或显式 `do_PUT/do_PATCH/do_DELETE/do_OPTIONS` 统一返回 JSON 错误（建议 405 + `Allow: GET` 或明确 `catalog_read_only`；未认证时先 401 或统一 405，选一种写死）。断言：对 `/v1/catalog`、尾斜杠、带查询串、大小写变体、百分号编码、`/v1/catalog.json`、`/v1/catalog/reload`、`/v2/catalog`、`/v1/providers/x/catalog` 等写请求永不为 2xx；带/不带有效 token 均不改状态。注意 `/v1/providers/catalog/publish` 是合法的 provider 名为 `catalog` 的发布，必须仍然可用且不触碰目录文件，避免路由前缀混淆。
- **语义层矩阵**：Provider 可用的 token 就是 Hub bearer token，没有独立“操作者角色”；因此所有 Provider 可达端点上不得存在目录写/重载/上传字段。用新 SDK 构造器/Publish 请求尝试注入 `styleProfile`、`kernel`、`template`、`catalogVersion`、`env`、文件路径等，按字段归属拒绝且 `layoutRev/stateRev` 不变、快照不变。`state` 补丁只能改允许的实例属性，不能改模板/顺序/长度/样式。测试后核对目录文件 SHA-256、大小、`mtime` 均未变，`GET /v1/catalog` 结果与之前完全一致。
- **客户端可见面**：`wcb.__all__`/类方法中只有只读发现，无编辑、上传、reload、set_catalog；`src/sdk` 不含对 catalog 路径的写操作；`skill` 文档不暗示可让 Agent 改目录。MCP 不注册此类工具，审查清单留证。
- **进程边界**：测试环境用的覆盖变量/参数（若有）只在操作者启动 Hub 的进程环境或显式 CLI 生效，不读请求头/请求体；另起 Provider 子进程带同名环境变量不能改变已运行 Hub 的目录或哈希。默认路径建议为安装目录绝对定位，不依赖 `cwd` 相对路径或 Provider 可改的当前目录。
- **OS 边界**：把“API 无写入口”和“同一 OS 账户可改可写文件”分开写。若安全目标包含恶意 Provider，则要求托管安装（受保护安装目录 ACL、Provider 以标准用户运行而目录仅管理员/Hub 服务账户可写），并在 VM 用低权限账户运行 Provider 验证写目录被拒；若仅是防误操作/契约边界，就明确这样表述，别用无法兑现的强安全措辞。P1 无热重载降低了运行期攻击面，Backlog 热重载必须设计成仅操作者通道，不能复用 Provider bearer token。

### V2Q-M04 [MAJOR] “只改 JSON、不重编译 Hook”的验证设计不足

**位置**：`PLAN-v2.md:22-25,43,138-143,202,209`。

**问题**：“DLL 哈希不变 + 重启后新布局生效”是必要非充分：一个未改的 DLL 若完全忽略外部 JSON、只用编译进二进制的目录，也可能碰巧显示“新布局”；只改源文件 `renderer/catalog/catalog.json` 而实际运行的是安装目录副本，会出现改了没用；若只改版本号或对旧结构无影响的字段，无法证明 Hook 真正数据驱动。

**修订建议：给出可复现 A/B 控制实验**

1. 一次性编译出 v2 Hook，保存 SHA-256、大小、mtime；在 clone 把已安装 DLL 置只读（或 ACL 拒绝写），整个实验只启动现成二进制，不调用编译器；记录构建日志时间/数量作为辅证。
2. catalog A 为有效目录。启动 Hub/Hook，用探针、截图和 `GET /v1/catalog` 记录 A 的哈希与行为，例如某 `flex-left` 参数下同一请求呈布局 A。
3. 只编辑**运行时两侧实际读取的安装副本**（Hub 与 Hook 各自路径），内容改成 B，同步递增 `catalogVersion`。优先选“同一 Provider 请求、仅目录改变→布局改变”的变化来排除 Provider 改动干扰，例如改 `flex-left` 的默认长度/顺序/允许项或某预设的固定宽度；再补一个“新增一个只由既有原语组成的新模板 ID，Provider 用新 ID 发布即可渲染”的用例，证明模板结构真由数据决定，而不是只读几个数值旋钮。不要用需要新 kernel 的变化（toggle/spinner/多滑条行不在此承诺内）。
4. 重启 Hub（读 B），重启 App/ShellHost 使新 Hook 实例读 B；Provider 重新发现并发布。断言新行为在探针与截图上出现；Hub 报告的哈希、Hook 日志哈希都等于 B 的实测 SHA-256；DLL 文件哈希、大小、mtime 与实验前逐一相同且仍只读。
5. 控制组：把目录改回 A（或等价字节），再次重启后行为回到 A，DLL 哈希仍相同。证明行为随外部目录变，而不是编译内置。
6. 负例：只改一个模板非法（保持 catalogVersion 任意），重启后整份拒绝，见 B03。
7. 以上步骤全部写入 TEST-REPORT 的 v2 章节，注明“重启生效，不是运行期热重载”；运行中改文件不生效是预期，属于 B03 的单独断言。

### V2Q-M05 [MAJOR] 发布/回滚/打包步骤缺失，最终 v2 产物可能随 clone 删除而丢失

**位置**：`PLAN-v2.md:30-31,43,192-205`。

**问题**

- M7 只写“归档日志/截图/最终 DLL 哈希”，没有写把 clone 内编译的 **v2 DLL 本体** 回传到工作区 `dist/`（或发布目录）。当前 `dist/wincontrolbar-hook/` 是 v1 DLL（已核对哈希）；clone 清理后若不回传，交付目录仍是 v1，报告与产物不一致。
- L43 只说安装时把 `renderer/catalog/catalog.json` 复制到安装目录，但任务清单没有安装/打包改动或操作步骤；Hub 与 Hook 各自从哪里解析安装目录也未指定。只改源码目录的 JSON 不会改变已安装副本。
- 只有 v1 的 TEST-REPORT；v2 若直接覆盖会丢失历史证据。缺少产物清单、回滚步骤和失败 run 的处理。

**修订建议**

- 在清理 clone 前显式回传：最终 v2 Hook DLL → `dist/wincontrolbar-hook/`（按仓库策略保持未提交或另行发布归档）；`renderer/catalog/catalog.json`、SDK 同步副本、SKILL/README/API/ARCHITECTURE 文档；测试日志、截图、构建日志放在带版本标识的新路径。核对回传哈希等于 clone 内运行中被测文件哈希。
- 增加安装/部署步骤与验证：明确 Hub 与 Hook 的目录解析顺序（安装目录绝对路径优先、是否允许操作者 CLI 指定、默认值），实际把目录文件放到安装目录并由两侧分别读取；没有这一步 M04 的 A/B 实验不成立。
- 建立发布清单：git commit、可选 tag、DLL 版本资源/SHA-256/字节数、Hub/API/SDK 版本、`schemaVersion`/`catalogVersion`/`catalogHash`，各层必须匹配；TEST-REPORT 增 v2 章节保留 v1 历史，失败或未跑的 gate 如实列为未通过，不沿用旧证据。
- 回滚预演：保留 v1 安装包/原 DLL 备份（已知哈希 `6C8F…`）；步骤为停 Hub 与 App → 恢复 v1 二进制/SDK/skill（v2 新增目录文件对 v1 无影响，可保留或移除）→ 重启 → v1 health/行/旧 Provider 正常。若 v2 改了安装器/配置格式，写清降级是否兼容。回滚不要求重编。
- 清理后检查：删除自己创建的 clone、`.runtime`、一次性凭据；扫描新证据/日志/文档无 bearer/bridge token、密码、邀请码；核对 ROOT `.vmx` 哈希与快照未变；`git status` 只含预期修改。

### V2Q-M06 [MAJOR] 目录草案尚不足以编写确定性校验器与负例

**位置**：`PLAN-v2.md:45-102,138-142,194`。

**问题**：草案里 `core.slider.props` 等是空对象，`core.icon` 却有类型；`styleProfile`、`kernel` 哪些是必填、允许值集合、`width/length` 各变体的精确键集、`align/verticalAlign/wrap/axis` 是否真的影响行为，均未定义。`fixed` 模板“结构不可变”与 JSON 可改“固定模板组合”之间的边界也未说明。没有这些，Python 与 C++ 只能各自猜，负例测试没有唯一真值；开发者也可能保留了字段但 Hook 根本不读，形成假数据驱动。

**修订建议**

- 在 M2 第一项交付一份规范性 schema 文档（字段类型、必填/可选、默认值、枚举、上下限、互斥/依赖关系、稳定错误码）并配 JSON Schema 或等价表。建议删除/禁止任何不会实际影响布局的装饰性字段：例如 v2 只允许水平不换行，则 `axis` 只接受 `"horizontal"`、`wrap` 只接受 `false`；纵向取值是非法目录而非保留配置。
- 冻结数值边界：目录文件最大字节、最多原语/模板数、ID 正则与长度、模板/行/每行项上限（不能再是模糊的“有整行预算”）、`minItems/maxItems/maxSlider/maxButtons` 与 `allowed` 的一致性（例如 `maxButtons` 不得超过白名单中按钮数能提供的上限）、滑块长度 `min/max/default` 且默认落在范围内、固定像素为正整数或有理数精度、`maxPercent` 范围等。超出即拒绝。
- 固定模板约束：slot 名、必需/可选、可否省略、顺序、重复实例限制、允许的 length 覆盖；flex-left 的 slot 名规则与唯一性、各原语出现次数与类型约束、Provider 能否用长度覆盖哪些原语。固定模板 `inline-slider` 作为旧 SDK 语义保留（见 B04）。
- 共享夹具放在 `tests/fixtures/catalog/`：Python 测试与 C++ native 测试读同一组文件与期望（至少接受/拒绝 + 主要错误类别/路径）。必含：坏 UTF-8/BOM/截断/重复 key/超深/超长；错误 schemaVersion、缺版本或哈希来源字段；未知根/原语/模板/模板字段/props 字段/布局字段；ID 非法/重复；引用不存在的原语/模板/styleProfile/kernel；在 JSON 里塞颜色、字号、CSS、XAML、脚本、绑定表达式、模板代码；固定模板缺必需 slot、重复 slot、类型不匹配；flex 超 maxItems/maxSlider/maxButtons、空 allowed、引用未允许原语；负数/零/小数像素、min>max、default 越界、NaN/Infinity、超长字符串/数组。另有一组“合法但边界”的正例（上界恰好通过、下界通过、空可选、全可选组合）。native 校验器可加类似 v1 协议的确定性字节变异不崩溃测试。
- 校验结果提供稳定错误码与 JSON 路径，日志不输出整份不可信内容；Python 为规范参考实现，C++ 独立校验与其达成同一接受集。

### V2Q-M07 [MAJOR] Native 测试要绑定生产代码；多 slot 状态机不能只靠镜像规范 + 实机抽测

**位置**：`PLAN-v2.md:141,166-170,195,201`；`docs/TEST-REPORT.md:45` 自承 `deck_state_tests.cpp` 是生产算法的可执行规范镜像，不是直接测生产函数。

**问题**：v2 从单 slider 扩到多行、多原语、按钮/toggle，状态隔离和事件顺序复杂度和 v1 不同量级。若 native 测试仍只是手写镜像，镜像与 `hook_tap.cpp` 真实实现分叉时测试仍绿；只靠 VM 物理拖动也覆盖不了并发/抢占边界。

**修订建议**

- 把目录解析/校验、模板展开为行布局 IR、原语/事件状态机抽成不依赖 WinRT 的生产模块（`.h/.cpp`），Hook 与 native 测试编译链接同一份实现；测试报告列出被链接的生产源文件。现在的 `deck_protocol.cpp` 测试方式可沿用。
- 多 slot 用例至少：同一行一个 slider 拖动时另一行 slider 的远端更新不干扰前者；行内 slider 与 button 各自状态独立；按钮快速连击不被合并、提交顺序单调；拖动中行/模板重建取消状态且无幽灵 commit；旧 layoutRev/leaseEpoch 事件被 Hub 拒绝；离线/禁用时按钮/toggle 不可产生事件，恢复后可用；新 SDK 事件字段与旧适配层两者都断言。保留并运行 v1 三套 native 测试。
- 探针/测试辅助代码不得改变布局或吞掉真实异常；生产 Hook 中探针失败不影响原生 UI。

### V2Q-M08 [MAJOR] 容量、溢出、缺失参照与多 DPI/宽度边界没有验收规则

**位置**：`PLAN-v2.md:98-101,128-133,169,199`。

**问题**：M5 写 flex-left“溢出时按模板规则处理并测试”，但模板规则未定义；多条 Row、长 detail、窄窗口、按钮长度、容器可滚动与否只提到 M1 要记录，M7 没有对应断言。旧代码在找不到原生滑条时使用常量，v2 若无条件跑几何断言可能假通过。测试只在一个默认窗口/缩放做，结论外推范围不明。

**修订建议**：冻结支持容量（最大行数/Provider 数/总项数与 v1 限制关系）和溢出策略（拒绝发布、截断省略、裁剪还是容器滚动；推荐在 Hub 校验阶段拒绝超预算并给错误码，渲染端对文本按规则省略）。VM 验收至少覆盖：最大支持行数/接近容量、多个 Provider 的稳定排序与重建、最长允许文本、最窄支持窗口、滑条最小固定长度、flex 达到上限。每类记录预期通过/拒绝，不以“崩溃就算处理”。几何断言必须要求原生参照存在；缺失时记为 BLOCKED/FAIL 并保留现场，不用硬编码兜底算通过。固定主题、DPI、窗口尺寸、build 写入测试报告，未测组合明确列出。

---

## 三、MINOR

- **V2Q-N01 自动化 ID 与无障碍名称**：v2 行/原语需要稳定的 UIA AutomationId 命名规则（例如行 `WinControlBar.Row.<provider>.<rowId>`，交互原语沿用或扩展旧 `WinControlBar.Widget.<provider>.<id>`，slot 级规则写进 API 文档），旧滑条 ID 不变；按钮/磁贴名称来自业务 label/title，split 两区名称不同，toggle 向 UIA 暴露勾选状态，禁用/离线状态可被辅助技术感知。这些 ID 同时是外部黑盒确认“行出现/消失/不重复”的抓手。
- **V2Q-N02 SDK 双副本防漂移与版本号**：当前两份 SDK 完全一致，但 M6 仍靠手工“同步副本”，容易重演漂移。加一条主机测试逐文件比较 `src/sdk/wcb` 与 `skill/wincontrolbar-widgets/sdk/wcb` 字节一致，并覆盖新增模块；`__version__` 从 `0.1.0` 升到能反映 v2 能力的版本；SKILL/README 示例只用实际导出的名字。
- **V2Q-N03 文档漂移**：`docs/ARCHITECTURE.md:8,53` 仍描述 v1 的 L1Grid `DeckHost`、`MinHeight≥54` 与旧布局；M6 虽列了 ARCHITECTURE，验收仍应逐条对照最终实现，确认不再存在“旧 Host 仍被文档/测试当预期”的矛盾；v1 TEST-REPORT 保留为历史并标明对应 DLL 哈希，v2 单独记录。
- **V2Q-N04 给操作者的离线校验入口**：计划要求操作者改 JSON 后校验，但只提 Python 函数和单元测试，没有操作命令与退出码。建议提供 `python -m deckhub.catalog --check <path>`（仅标准库、打印规范化版本/哈希/错误码与路径、有效退出 0、无效非 0），文档写清“语义变化要递增 catalogVersion、安装副本需同步更新、改后重启 Hub 与 App”。这也是 M04 A/B 实验可重复执行的工具。

---

## 四、修订后的门禁顺序（建议）

1. **G0 环境预检**：B06 的 clone/工具链/交互/injection 全绿并留证；否则只允许进行主机 Python 工作。
2. **G1 主机契约**：B04 兼容 ADR 冻结；原 v1 七测不变且绿；catalog schema+身份定义（B02/M06）完成，共享夹具 Python 侧绿；M03 路由矩阵通过。
3. **G2 Native 逻辑**：clone 内编译实际生产模块；v1 三套 native 回归 + v2 catalog/模板/状态机/桥新测试绿；构建日志与中间二进制定版。
4. **G3 VM fail-closed/错配/探针**：B01 几何断言、B03 全部故障格、B02 错配矩阵在同版本发布 DLL 上取证。
5. **G4 数据驱动证明**：M04 A/B/回退/只读 DLL/真实安装副本全部通过。
6. **G5 顶部磁贴**：M01 清单 go/no-go、M02 样式指纹与负例、B05 事件语义通过。
7. **G6 发布与回滚**：v2 DLL/目录/文档/报告归档回传，回滚实测，密钥与 clone 清理，ROOT 与最终哈希核对后提交。

**放行意见**：不接受 DRAFT-1 直接进入 M4/M5B 实现或发布；先关闭 B01–B06，再按 M01–M08 补全 MAJOR 的验收用例。B01/B05/M06 可在主机侧先形成可评审文档与 Python 原型，其余原生/VM 项以 G0 为前提。
