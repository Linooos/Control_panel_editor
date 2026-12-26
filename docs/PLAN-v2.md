# Renderer v2 执行计划：数据驱动目录 + 原生纵向容器内的扁平水平行

状态：DRAFT-1（需求与架构已对齐，待按阶段执行）  
基线：`47c4c0a chore: import WinControlDeck v1 baseline`  
目标：把 v1 的“单个 DeckHost 纵向栈”重构为原生控制面板风格的可组合行；模板/原语定义用可读 JSON 存储，改定义不重编译 Hook；Provider 只能提交受限数据，不能修改模板或原语。

## 0. 已确定的设计决策

1. **布局扁平化**
   - 原生滑条区域是纵向容器；插件向它直接插入水平行，作为原生音量行的兄弟节点。
   - 删除 `WinControlBar_DeckHost` 这层纵向 `StackPanel`，不再向 `L1Grid` 插行、移 `Grid.Row/RowSpan`。
   - 行内禁止纵向嵌套。一个 widget/row Self-contained 地占据一行。
   - 行高、垂直位置、间距以原生音量行/滑条实测值为基准；不再自造 `MinHeight=54` 和上下 margin 导致额外空隙。
2. **两层 UI 模型，全部归渲染插件所有**
   - **原语（primitive）**：插件预定义的小控件，有固定外观/样式和受限属性，如图标、单滑条、图标按钮、只读文本；以后可有开关、下拉。
   - **模板（template）**：把原语组织成一行的规则。 
     - 固定模板：结构不可变，例如 `inline-slider`。
     - 灵活模板：Provider 可从白名单原语中选择、排序、设置允许的长度，例如 `flex-left`。
   - 固定模板由同一批原语组合而成，不单独实现另一套视觉。
   - Provider/应用层 Agent 只能选择已注册模板、使用已注册原语和允许字段；不能写模板代码、XAML、CSS、脚本、嵌套容器或运行期加载实现。
3. **数据驱动，但不假装一切皆数据**
   - 目录使用 UTF-8 JSON（不引入 XML）：单一文件、一个版本号/哈希，原子读取和校验。
   - JSON 可改变：原语预设（基于已有 kernel）、允许属性、宽度/长度范围与默认值、模板结构、固定模板组合、灵活模板白名单/数量限制。
   - JSON **不能**创造新的行为 kernel。新增一种真正的新控件（例如 Toggle）仍需更新插件 C++、Hub 校验、SDK 类型和测试；但同一 kernel 的新预设、新模板、长度调整不需要重编译 Hook。
   - 加载方式：P1 在 Hook 重建 UI / App 重启时读取即可，不需要重编译；运行期热重载只作为后续可选阶段，不阻塞主线。
4. **模板/原语文件不是 Provider 可写配置**
   - 不提供 MCP 写工具、HTTP 写接口、SDK 管理方法或 Provider 可调用的文件编辑路径。
   - 目录由操作者作为插件安装内容管理，默认放安装目录（写保护由安装目录 ACL 决定）；Provider 只能读取公开的只读能力描述或通过 SDK 使用类型化构造器。
   - Hub 提供只读 catalog 能力信息；`POST/PUT/PATCH/DELETE` 到 catalog 路由必须拒绝，不作为管理后台。
5. **Git 工作流**
   - 当前工作区已初始化 Git；之后每个独立修改步骤一个小提交，提交前跑相应测试，不提交凭据/`.runtime`/大体积外部缓存。
   - 不向远端 push，除非操作者明确要求。
6. **顶部 Quick Actions 使用原生磁贴种类，样式锁死，不做自定义模板组合**
   - `TogglesGroup / RootGridView` 是原生 3 列磁贴网格；单元、列宽、行列间距、圆角、背景、状态动画全部按原生 `GridViewItem`/按钮实测实现。原生磁贴保持原生 `QuickActionViewModel`，插件自有磁贴只放与原生网格同步的独立 overlay 层。
   - Provider 可以插入插件提供的多种**原生磁贴种类**，不是只允许 button。插件按运行时原生控件归纳对应的固定 kernel（至少覆盖实际存在的普通动作磁贴、开关/状态磁贴、分裂磁贴；具体清单由 M1/M5B 实测确定），每种 kernel 的样式与之一一绑定。
   - 每种磁贴允许自定其业务参数（按该种类白名单：例如图标、标题、开关的 active 状态、是否有分裂箭头等）；不能修改样式。背景、圆角、边框、字体、图标/标题排版、尺寸、间距、内边距、hover/press/focus/checked 等状态外观、分裂区域比例均为插件固定原生复刻，不接收 Provider 样式字段。
   - 不支持把原语自由拼成磁贴，也不支持宽磁贴/自定义形状/自定义模板。Provider 只能选择已提供的原生磁贴种类并填该类型的参数；新种类只能作为插件 kernel 扩展，不能让 Provider 或目录脚本创造新外观。
   - WLAN/蓝牙等原生磁贴继续保留、不替换。插件自有分裂磁贴的箭头事件只回传 Provider，不能假称能直接控制系统 WLAN/蓝牙飞出菜单。
   - 顶部磁贴种类/样式绑定不放进可编辑的底部滑条模板 JSON；顶部只开放固定的类型参数 schema，样式不可配置。

## 1. 目录文件草案（执行前可细化，但方向冻结）

源文件建议位置：`renderer/catalog/catalog.json`（安装时复制到插件安装目录 `renderer/catalog.json`，Hook 与 Hub 读同一文件）。

```json
{
  "schemaVersion": 2,
  "catalogVersion": "2026.12.26.1",
  "primitives": {
    "core.icon": {
      "kernel": "icon",
      "props": { "glyph": { "type": "glyph", "required": true } },
      "width": { "kind": "fixed", "value": 24 }
    },
    "core.slider": {
      "kernel": "slider",
      "styleProfile": "native.volume.slider",
      "props": { "value": {}, "min": {}, "max": {}, "step": {}, "unit": {}, "detail": {}, "enabled": {} },
      "length": { "default": "fill", "min": 96, "allowFixed": true },
      "events": ["change", "commit"]
    },
    "core.button.icon": {
      "kernel": "button",
      "styleProfile": "native.qs.trailing-icon-button",
      "props": { "glyph": {}, "label": {}, "enabled": {} },
      "width": { "kind": "fixed", "value": 40 },
      "events": ["click"]
    },
    "core.text.detail": {
      "kernel": "text",
      "styleProfile": "native.qs.detail",
      "props": { "text": {} },
      "width": { "kind": "auto", "maxPercent": 40 }
    }
  },
  "templates": {
    "inline-slider": {
      "kind": "fixed",
      "layout": { "axis": "horizontal", "align": "left", "wrap": false },
      "row": [
        { "slot": "lead", "primitive": "core.icon", "required": false },
        { "slot": "main", "primitive": "core.slider", "required": true, "length": "fill" },
        { "slot": "detail", "primitive": "core.text.detail", "required": false }
      ]
    },
    "flex-left": {
      "kind": "flex",
      "layout": { "axis": "horizontal", "align": "left", "wrap": false, "verticalAlign": "center" },
      "allowed": ["core.icon", "core.slider", "core.button.icon", "core.text.detail"],
      "limits": { "minItems": 1, "maxItems": 4, "maxSlider": 1, "maxButtons": 2 }
    }
  }
}
```

约束：

- ID 使用 ASCII、版本化；未知字段拒绝；引用必须存在；模板展开后不能有循环或无限容量。
- 样式只能引用插件内置 `styleProfile`，JSON 不允许颜色/字体/任意 XAML/CSS/脚本/表达式/绑定代码。
- 长度使用有效像素或 `fill`，有最小/最大和整行预算；按钮/图标宽度一般固定，滑条可 `fill` 或受限固定长度。
- 文件解析失败、schema 不匹配、引用非法时 **fail closed**：动态行不渲染，原生控制中心不受影响，Hub/日志给出明确诊断；不部分加载。
- 以上 JSON 目录仅服务底部原生滑条区域。顶部磁贴不在此目录内，不提供可组合模板/样式；它从插件提供的原生磁贴种类中选择，只填该种类的业务参数，外观与行为样式固定。

## 2. 协议、状态与事件（v2 目标）

- `Row`：`{ id, template, items:[{ slot, primitive, ...props }] }`；固定模板可由 SDK 生成同样结构或使用固定模板便捷形态。
- 每个交互原语在行内用稳定 `slot` 寻址，例如 `duty`、`boost`、`more`；row 内唯一。
- 状态更新按 `(rowId, slot)`；快照广播包含模板/原语类型、布局参数（长度）及可交互值。
- 事件：滑条 `change/commit`，按钮 `click`；事件携带 `row`、`item/slot`、`type`、`value?`、`layoutRev`、`leaseEpoch`。
- 保留 v1 租约 fencing、layout/state revision、latest-wins 事件槽与 at-most-once 边界；按钮若沿用单槽要明确快速连点可能合并，必要时为 click 提供单调序号或独立小队列（需评审后定）。
- 兼容策略：SDK 的旧 `Slider(...)` 映射为 `inline-slider`；新接口为 `Row/FlexRow` + `Icon/Slider/Button/Text` 原语。是否升 `/v2` 或保留 `/v1` 路由在阶段 M3 明确写进 ADR/API 文档。
- 桥 hello 增加 `catalogVersion/hash`；Hub 与 Hook 目录版本不一致时拒绝依赖目录的新发布并给出 `renderer_catalog_mismatch`，不静默错配。

## 3. 任务清单

### M0 — 基线与工作流（本阶段已完成一部分）

- [x] 建立 v1 可运行基线、测试、文档。
- [x] 初始化 Git 仓库并提交 v1 baseline（`47c4c0a`）。
- [x] 写入本计划。
- [ ] 每个后续阶段独立提交；提交信息使用 `feat(renderer): ...` / `feat(hub): ...` / `test: ...` 等。
- [ ] 在 `main` 上按阶段打轻量标签（可选：`v2-m1-catalog` 等）；不 push。

### M1 — 重建隔离验证环境并读真实运行树（必须先行）

- [ ] 从 ROOT 快照重新创建一次性 linked clone（v1 测试克隆已按清理约定删除）；安装 vmtools、构建工具、Python、官方 WinControlBar；核对 ROOT 未变。
- [ ] 在 clone 安装当前 v1 基线与诊断 DLL/Hook，打开控制中心后记录真实运行树：
  - `SlidersGroup` 的实际类型（Panel/Grid/ItemsControl/其他）；
  - 原生音量行的直接父子关系、子项、ActualHeight、Margin/Padding、VerticalAlignment；
  - 原生音量滑条和右侧按钮的实际宽度/间距；
  - `L1Grid` 行关系与滚动/裁剪约束。
- [ ] 将观测记录写入 `docs/renderer-runtime-tree.md`，其中包含成功插入直接子项的 PoC 证据。
- [ ] 判定直接插入点：优先 `SlidersGroup` 的直接子项容器；若它不是可修改的 Panel，则取包含原生音量行的最近纵向容器。**不得退回 v1 的 L1Grid 纵向 Host 方案。**
- [ ] 清理时仅删除自己创建的 clone 和私有运行配置，归档必要证据。

### M2 — 目录格式、验证器与共享规则

- [ ] 定义 `schemaVersion/catalogVersion/catalogHash`、ID/字段/长度/数量/文本限制。
- [ ] 新增 `renderer/catalog/catalog.json` 可读默认目录（先包含 icon/slider/text/button 与 `inline-slider`、`flex-left`）。
- [ ] 在宿主侧实现纯 Python 的 catalog 读取/规范化/校验/哈希函数及单元测试。
- [ ] 在 C++ 侧实现严格 catalog 解析/校验（复用/扩展现有 `deck_protocol` 的 JSON 能力，不引入不安全解析），包括坏 JSON、重复 key、未知字段、坏引用、超限、版本不符测试。
- [ ] 确保 Provider/SDK 没有任何修改目录的接口；Hub 不暴露写路由/MCP 写工具。
- [ ] 如存在环境变量/显式测试参数，只能由操作者测试进程设置，不写入 Provider 可见的 Hub API。

### M3 — Hub/协议升级：Row + Items + Catalog

- [ ] 新数据模型：row/template/items；按模板验证原语、字段、数量、长度、重复 slot。
- [ ] 实现 v2 API/快照/state patch/event 路由；决定并记录协议版本兼容策略。
- [ ] Hub 启动读取 catalog 并发布只读能力信息（版本、模板/原语清单）；不提供写接口。
- [ ] 更新租约/layoutRev/stateRev/fencing 到新模型，保持现有并发安全性质。
- [ ] Hub/SDK 测试：合法组合、固定模板、flex-left 逆序/长度、非法原语/嵌套/超大长度/未知模板拒绝、旧 Slider 兼容。

### M4 — Renderer 目录加载与扁平行框架

- [ ] 删除 `m_deckHost`/`m_deckHostL1`/L1Grid RowDefinition 移位逻辑，改为管理“直接插入到原生纵向容器的水平行列表”。
- [ ] 每行由模板布局 kernel 生成单一水平容器；禁止行内出现纵向 StackPanel/嵌套布局。
- [ ] 行高、垂直间距、左右基准以 M1 实测的原生音量行为准；无自造 54px 下限或多余上下 margin。
- [ ] 插入/重建/移除可逆：保存直接父容器与子项身份；原生项不再需要 row/span 移位修复；parent 更换时清理旧引用/状态。
- [ ] 初次只实现固定 `inline-slider` 的纯水平行（`icon → slider → detail`），验证视觉间距与交互。
- [ ] 数据更新（value/detail/enabled/online）只修改行内属性，不重建布局；模板/items/length/顺序变化才重建。
- [ ] 窗口重开、App/ShellHost 重启、epoch 自停、离线/恢复保持 v1 已验证行为。

### M5 — 灵活模板 `flex-left` 与原语实现

- [ ] `core.icon`：固定 FontIcon；glyph 校验与无障碍名称。
- [ ] `core.slider`：克隆原生音量滑条样式；支持受限 `length: fill | N`；交互状态机改为按行内 slot 独立运行。
- [ ] `core.text.detail`：固定排版只读文本；宽度由模板/内容上限约束。
- [ ] `core.button.icon`：仿原生音量右侧按钮；发出 `click`，支持 enabled，不开放颜色/尺寸样式。
- [ ] `flex-left`：按 Provider 给定顺序从左到右生成列/水平项；限制最多 1 个 slider、2 个 button、总项数上限；溢出时按模板规则处理并测试。
- [ ] 固定 `inline-slider` 由同批原语构建，视觉与 flex-left 共享实现。
- [ ] 更新 `examples/fan_sim` 使用新结构（可展示 slider + 两个按钮的真实事件），退出恢复行为保持。

### M5B — 顶部 Quick Actions：原生磁贴种类 + 锁死样式

- [ ] 读取并记录原生 `RootGridView`/`GridViewItem` 的列宽、行高、间距、圆角矩形 ToggleButton/Button 样式；确认 overlay 与原生磁贴位置同步方式沿用原始基线安全路径。
- [ ] 清点原生磁贴实际种类及对应控件/状态：普通动作按钮、Toggle/开关状态、分裂（如 WLAN/蓝牙）等；记录每种的实际视觉和事件语义，确定首版可提供种类清单（不能凭空发明非原生外观）。
- [ ] 定义顶部固定种类 schema：`{id, kind, glyph, title, ...该 kind 的参数}`；例如 toggle 类可有 `active`，split 类可声明主区/右侧箭头；未知 kind/字段/样式/长度/任意子控件全部拒绝。顶部与底部模板原语域互不通用。
- [ ] 每种 kind 绑定唯一原生复刻固定模板；参数可自定但不能改样式。背景、圆角、边框、图标/标题排版、字号、内边距、尺寸、hover/press/focus/checked 状态、分裂宽度比例均由该固定模板实现，不接收 Provider 样式字段。
- [ ] 至少实现首版清点出的多种原生类型（不是只支持 button）：普通动作磁贴 `click`；toggle 磁贴携带 active 并在主区交互产生事件，由 Provider 回推真实状态；split 磁贴主区产生主事件、右侧固定箭头区产生 `more`。两块命中区域互不重叠且有无障碍名称。
- [ ] split/toggle 行为只服务 Provider 自有业务，不控制系统 WLAN/蓝牙，不打开系统飞出菜单；原生 WLAN/蓝牙/飞行模式磁贴保持不动。
- [ ] 磁贴插入/删除/重排只影响插件 overlay 槽位，不改原生 `ItemsSource`；关闭重开和布局重建不叠加。
- [ ] VM 测试：在原生网格中显示不同种类的插件原生风格磁贴，比较尺寸/圆角/间距/各交互状态与原生一致；验证业务参数变化生效、样式字段被拒绝、split 主区/右箭头事件分别命中。顶部不使用可编辑 JSON 模板修改外观。

### M6 — SDK、只读发现与 Skill/文档

- [ ] SDK 新类型：`Row`/灵活模板与 `Icon/Slider/Button/Text` 构造器；旧 `Slider` 便捷 API 兼容。
- [ ] SDK 事件对象增加 `row/item` 寻址；patch API 支持指定 slot；回调内 close 规则、心跳/事件线程不变。
- [ ] SDK 可只读获取 Hub 报告的活动 catalog/version，供 Agent 选择已有模板；**无目录编辑/上传/重载方法**。
- [ ] 更新 `SKILL.md`、`docs/API.md`、`docs/ARCHITECTURE.md`、README，明确 Provider 只能使用内置模板/原语和受限长度。
- [ ] 将新 SDK 副本同步到 `skill/wincontrolbar-widgets/sdk/`。

### M7 — 测试、实机验收与发布

- [ ] 主机测试：catalog 校验、Hub API、SDK 多原语/多事件、固定/灵活模板、目录不可写、版本错配。
- [ ] Native：catalog parser/validator、模板展开、水平行渲染/删除生命周期、按 slot 状态机、按钮事件、坏目录 fail-closed、不重编译改 JSON 的加载测试。
- [ ] VM E2E（真实 ShellHost + 物理拖动/点击）：
  - [ ] `WinControlBar_DeckHost` 不再存在；插件行是原生纵向容器的直接子项，和原生音量行同父。
  - [ ] 树中没有插件创建的纵向 StackPanel；行是单一水平容器。
  - [ ] 实测新增行高度/上下间距与原生音量行一致或在约定容差内；截图无明显大空隙。
  - [ ] `inline-slider` 拖动 change/commit、detail 更新、离线/恢复/重开稳定。
  - [ ] `flex-left` 按 `[icon, slider, button1, button2]` 顺序显示；按钮点击事件命中正确 slot；禁用/重建正常。
  - [ ] 仅改 catalog JSON（例如调整模板组合/按钮实例/默认长度），**DLL 哈希不变**，重启后新布局生效；坏 JSON 时原生 UI 正常且动态行不加载。
  - [ ] 尝试从 Provider/SDK 修改目录不存在任何入口；Hub 写路由拒绝。
- [ ] 归档测试日志/截图/最终 DLL 哈希，更新 `docs/TEST-REPORT.md`。
- [ ] 清理 clone 与 `.runtime` 秘密，核对 ROOT 哈希，提交最终 Git 变更。

### Backlog（不属于本次主线）

- [ ] 运行期无重启热重载 catalog（原子切换+活动交互保护+Hub/Hook 同步）。
- [ ] `toggle`、`select`、spinner、多滑条行等新 kernel（需单独评审交互和协议）。
- [ ] 按用户/主题覆盖 catalog 的只读主题包机制。
- [ ] 真正外部硬件 Provider 的安全回执/重试/权限模型（与 UI 模板分离）。

## 4. 完成定义

v2 完成必须同时满足：

1. 视觉结构是原生纵向容器内的平级水平行，不再有纵向 Host/内容栈和额外 L1 行间距。
2. `inline-slider` 与 `flex-left` 共用插件原语；Provider 只能提交受限数据，不能提供布局代码或修改目录。
2a. 顶部磁贴提供多种与原生一致的内置种类（不只 button），Provider 选择 kind 并填该 kind 的白名单业务参数；所有外观/布局/状态样式锁死为原生复刻且不可编辑，不支持组合模板；非 split/toggle 等未声明参数拒绝，split 分区与 toggle 状态事件正确。
3. 改模板/原语预设只需改并校验 JSON，不重编译 Hook DLL；新行为 kernel 仍走版本化插件升级。
4. Hub、SDK、Hook 对 catalog 的版本/限制一致，错误目录 fail-closed。
5. 自动化测试、真实 ShellHost E2E、文档、Git 小步提交完整。
