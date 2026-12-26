# Renderer v2 评审：WinUI / C++/WinRT 渲染视角

- 评审对象：`docs/PLAN-v2.md`（DRAFT-1，工作树 HEAD `5c0fabc`，相对 `47c4c0a` 只有文档新增）。
- 对照实现：原始基线 `24H2/src/WinControlBar.Hook/hook_tap.cpp`、原始基线 `24H2/README.md`、本项目 v1 Hook、`docs/ARCHITECTURE.md`、`docs/TEST-REPORT.md` 与 `artifacts/e2e/` 的已有实机截图。
- 方法：只读源码、计划与已有证据。本次没有启动 VM、没有构造 WinRT 对象、没有改源码或计划。下文凡涉及未观测到的运行时类型，均标为“未知/假设”，不是结论。
- 结论：**方向正确，但当前版本不应直接进入 M4。** 先解除 1 个 BLOCKER（直接插入原生容器的前提未验证却被冻结），并补齐 Catalog 规范、原生仿制基准、顶部磁贴与生命周期设计；否则很容易把 v1 的“多一层 + 空隙”换成更难清理的“原生树内列不生效/被裁剪/被原生重建冲掉”。

| 编号 | 级别 | 阶段 | 一句话 |
|---|---|---|---|
| B-1 | BLOCKER | M1 → M4 | 把“向原生纵向容器直接插行”写成已定事实，但没有类型、可写性、布局增长或 PoC 证据；失败路径被“不得退回”堵死 |
| M-1 | MAJOR | M2/M3 | Catalog 草案不能严格校验，也没把“原生样式锁死”和“可加载/可哈希/版本匹配”写成规范 |
| M-2 | MAJOR | M4/M5 | 应删的是 v1 自造外框/间距，不是已验证有效的原生 Style 克隆；inline-slider 的水平预算与可见标题未定义 |
| M-3 | MAJOR | M5B | “原生磁贴种类”实际只能是插件自有的原生风格复刻；三种 kind 是假设，原始基线手绘 overlay 不足以作为样式基准 |
| M-4 | MAJOR | M4 | 直接子项更暴露于原生重建；v1 的驻留检查、原生锚点识别与亮度/overlay 双轨插入不能原样带过去 |
| M-5 | MAJOR | M1/M7 | 验收矩阵缺原生基线、主题/DPI/多行/负向/恢复测试，且“一致”没有可判定容差 |
| M-6 | MAJOR | M3/M5 | `click/more`（及 toggle 产生的离散事件）继续走 latest-wins 单槽会吞快速连点，需单独定协议 |
| m-1..m-5 | MINOR | — | 基线哈希、术语、同用户威胁模型、快照解析器复用、日志证据 |

---

## 0. 先分清已证事实与未证假设

### 0.1 原始基线与 v1 实际证明了什么

| # | 事实 | 证据 |
|---|---|---|
| F1 | 原始基线亮度条**没有**向 `SlidersGroup.Children` 插入任何东西。它把新 `Grid` 行放进 `L1Grid`：先在 `L1Grid.RowDefinitions` 插 Auto 行、平移其它子项的 `Grid.Row/RowSpan`，再 `l1.Children().Append(row)`。 | 原始基线 `hook_tap.cpp:1716-1853`，特别是 `1744-1776`、`1813-1846`；README 第 38 行也明说 “inside `L1Grid`”。 |
| F2 | 原始基线只在 `FindNativeSlider(sg)` 中递归遍历 `SlidersGroup` 的后代来取 `Slider.Style()`；全文件没有任何 `SlidersGroup.Children()`、`InsertAt`、`Orientation`、`Spacing` 或运行时类型判断。 | 原始基线 `hook_tap.cpp:1705-1714`、`1726-1737`。 |
| F3 | 原生滑条不是 `SlidersGroup` 的直接子项这一假设没有依据：`FindNativeSlider` 最多递归 20 层；亮度代码还要从滑条父级向上爬至多 3 层找同级 `FontIcon`。这只能证明“`SlidersGroup` 存在且包含原生滑块”，不能证明它本身是可直接加行的纵向 `Panel`。 | 原始基线 `hook_tap.cpp:1705-1714`、`1751-1768`。 |
| F4 | 原始基线亮度条为了挤进原有布局用了硬编码补偿：`Height(42)`、`Margin(0,12,0,-14)`，以及可配置宽度默认 `56/246/24`。这说明原生区域并未被证明能自然容纳额外行。 | 原始基线 `hook_tap.cpp:1741-1743,1772-1776`；本项目 v1 `hook_tap.cpp:897,919-951,2397-2535` 仍保留该亮度实现。 |
| F5 | v1 `DeckHost` 的纵向堆叠与空隙来自插件自身：纵向 `StackPanel host`、每行 `Grid MinHeight(54)` + `Margin(0,4,0,2)`、行内再有纵向 `StackPanel content` 装“标题行 + 滑条”。这不是原生行结构。 | 本项目 v1 `hook_tap.cpp:919-937,947-982,1029-1035`。 |
| F6 | v1 的滑条本体**不是手绘**：它取原生 `Slider.Style()`，复制 `Padding/Foreground/Width`。已有实机截图证明在测试的浅色主题下轨道几何与原生一致。 | v1 `hook_tap.cpp:895-917,984-1000`；`artifacts/e2e/first-open.png`、`after-drag-commit.png` 像素测量见 §2.1。 |
| F7 | 原始基线顶部“自定义磁贴”是手绘复刻：`StackPanel + Border`、写死的 ARGB（0x10/0x19/0x0B，渐变边框 0x26/0x1D）、手写 `PointerEntered/Pressed/Released` 命中。`SampleNativeUncheckedStyle` 只定义未调用；没有键盘/焦点/Narrator 控件语义，也没有 toggle/checked/split 实现。 | 原始基线 `hook_tap.cpp:1299-1397`（全文件仅定义处出现）、`1531-1703`，尤其 `1575-1589,1598-1624,1626-1665`。 |
| F8 | 原生 `RootGridView.ItemsSource` 只能放真正的 `ControlCenter.QuickActionViewModel`；非原生对象直插会访问冲突。插件项只能在独立同步 `Canvas` overlay 上。 | 原始基线 README 第 23-26 行；原始基线 `EnsureOuterScrollWrapper`、`ApplyConfigOnUI` 第 2187-2196、2220-2239 行。 |
| F9 | 计划自己仍把关键观测列为未完成 TODO。 | `PLAN-v2.md:9-13` 把布局扁平化与直接插入写入“已确定的设计决策”；`124-135` 的 M1 又把 `SlidersGroup` 实际类型、父子关系、尺寸、裁剪及“成功插入的 PoC”全部留为 `[ ]`。 |

### 0.2 对 v1 截图的客观测量（1476×768 原始图）

对 `artifacts/e2e/first-open.png` 与 `after-drag-commit.png` 做像素扫描（物理截图像素，不推断 VM 缩放）：

| 项目 | v1 插件“风扇”行 | 原生音量行 |
|---|---|---|
| 可见轨道水平范围 | x=1161–1404 | x=1161–1404（相同） |
| 轨道像素行（中心线） | y=558–561（559.5） | y=622–625（623.5） |
| 轨道粗细 | 4 px | 4 px |
| 左侧图标墨迹 | x≈1132–1140，y≈548–562 | 扬声器墨迹 x≈1129–1145，y≈622–632 |
| 额外的标题/数值行 | 墨迹 y≈528–538（“风扇”“2400 RPM”位于轨道上方） | 无 |
| 卡片内部水平范围 | x≈1105–1462（约 358 px） | 同左 |

可得出三点：

1. **原生 `Style` 克隆在浅色、该 DPI 下把轨道画对了**：起止 x、粗细、蓝色进度与灰色剩余段一致。v2 不应丢掉这个已验证的手段而改为硬编码画轨道。
2. **真正的毛病是纵向组成**：两轨道中心线相距 **64 px**，且插件轨道上方多了一行标题墨迹；原生行只有图标、轨道、右侧原生控件。视觉上的“大空隙”与 F5 的自造 `MinHeight/Margin/纵向 content` 吻合。
3. 原生轨道右端到卡片右内缘只有约 **58 px**（1404→1462），而这 58 px 内还放了扬声器/混音/箭头等原生小控件（墨迹约在 x≈1425–1440）。这正是 v2 `inline-slider` / `flex-left` 必须正面处理的水平预算，草案里的 `button fixed 40` 与 `detail maxPercent:40` 都还没有和它对齐。

> 限制：截图只有浅色主题、一个分辨率、一个原生音量滑块；日志没有记录 `Style()` 是否非空、是否使用默认样式、暗色/高对比下的表现。上表不能外推为“v1 所有主题/DPI 都已验证”。

---

## BLOCKER

### B-1 直接插入原生纵向容器仍是假设，却被写成冻结前提，且没有可接受的失败路径

**问题**

`PLAN-v2.md:9-13` 把“原生滑条区域是纵向容器；插件向它直接插入水平行，作为原生音量行的兄弟节点”写成已确定事实。但同一份计划 `124-135` 的 M1 还要从零确认 `SlidersGroup` 的实际类型、原生行直接父子关系、布局/裁剪，并取得“成功插入直接子项的 PoC 证据”。在没有任何运行树证据前，M4（`153-161`）已经要求删除 `m_deckHost/m_deckHostL1` 与所有旧逻辑；M7（`197-199`）也把“直接子项、同父、无插件纵向 StackPanel”写成完成条件。这是把待验证假设当成验收前提。

**为什么这是阻断级运行时风险**

原始基线代码（F1–F4）只证明 `SlidersGroup` 是一个有名字的元素、其子树中能找到 `Slider`。它的运行时类型可能是多种情况，处理方式完全不同：

| `SlidersGroup`/原生行宿主的可能形态 | 直接插行的后果 | 需要的动作 |
|---|---|---|
| 原生就是纵向 `StackPanel`（或自定义 `Panel`，QI 到可写 `Children` 且按垂直方向排列、Auto 高度） | 最理想：`Children().Append/InsertAt` 后由面板自然重排；仍须验证增长、裁剪、命中与重建 | 仍需 G0 PoC，不可跳过 |
| `Grid` 或带固定行定义的布局 | 直接 `Append` 的子项默认落在 Row 0，与现有行重叠或被裁剪；要按行放就得加 `RowDefinition`/改 `Grid.Row`，正是计划禁止的旧方案 | 不能声称“直接兄弟即生效” |
| `ItemsControl`/`ListViewBase`/`ItemsRepeater`/模板化自定义 `Control` | `Children()` 不是可写集合，或写入的不是生成器管理的项；可能无效、被下一次原生更新清掉，或直接抛异常/崩溃 | 禁止修改其子集合 |
| `ControlCenter` 私有子类且仅暴露为不透明对象 | `try_as<Panel/StackPanel/Grid>()` 失败或行为非标准；C++/WinRT 没有安全契约可依赖 | 无公开受支持插入面 |
| 类型是 `StackPanel`，但原生行不直接归它管（中间还有行包装、模板边框或可替换页面） | 插进 `SlidersGroup` 可能只落在某个包装层旁边，不参与行流局部布局 | 必须找“原生行的直接父”并单独验证 |

此外还有三个独立风险，不是类型对上就自动消失：

- **尺寸增长/裁剪**：原生卡片的 `L1Grid`、外层卡片或窗口高度由系统布局管理。原始基线只加过一行并且用负 margin 硬塞（F4）；v2 要加 0..N 行。原生容器是否随内容 `DesiredSize` 长高、是否把 footer 向下推、是否被固定高度裁剪、是否超出屏幕底部，全部未测。
- **命中与输入**：新子项是否在原生容器裁剪/命中测试范围内、是否会被原生透明层遮挡、是否与原生 `Slider` 的指针捕获/键盘焦点冲突，未测。
- **原生更新**：原生 `ControlCenter.dll` 可能按自己的状态重建/重排子项；它是否容忍未知子项未知。若它直接清空/替换容器，插件行会消失；若它按索引假设子项个数，可能异常。

**建议**

1. **把 §0.1 从“决策”改为“待验证假设 H1”**：目标（可有可无的自造纵向 Host、与原生行同节奏）冻结，具体宿主选择由 G0 证据决定。M4 的删除动作加前置条件：`G0 PASS` 且产品行 PoC 已合并验证，否则不删 v1。
2. **保留产品级回退**：M4–M7 完成前 v1 仍可发布/回滚（独立提交、tag 或编译/运行时开关均可）。若 G0 no-go，保持 v1 的底部滑条功能并回到架构评审；不要为了“不得退回 v1”硬改成另一个未验证的 L1 变体。回退不是把 v1 当 v2 的最终方案，而是避免无渲染器可用。
3. **M1 先做只读诊断转储**。对 `L1Grid → … → 每个原生 Slider` 记录：深度/索引、`Name`、**运行时类名**（如 `winrt::get_class_name`/`GetRuntimeClassName`，不要只看 `element.Type` 字符串）、父对象、子数、`Actual/Desired Width/Height`、`Min/Max/Width/Height`、`Margin/Padding`、对齐、`Visibility/Opacity/IsHitTestVisible/Clip`、`Grid.Row/RowSpan`、若 `StackPanel` 则 `Orientation/Spacing`、相对 `L1Grid` 的 `TransformToVisual` 坐标、`LayoutInformation.GetLayoutSlot`。对每个节点探测能 QI 到哪些公开类型：`Panel/StackPanel/Grid/ItemsControl/ItemsControlBase/UserControl/ContentControl/Control/FrameworkElement`。对每个原生滑块：运行时类型、`Style()` 是否为空、`Template()` 是否为空、模板部件名称/位置/可见状态、`ActualWidth/Padding`、可见轨道与右侧控件的边界。分别记录顶部/底部所有原生控件，不只第一个命名的元素。M1 的“实时运行树”只存在于 VM 内，应把原始、可复现的转储摘录写入 `docs/renderer-runtime-tree.md`。
4. **独立诊断 PoC，不先写产品行**：诊断构建只插入一个带醒目颜色、带名字的 `Border/Grid`（如 `WinControlBar_Probe`，建议 ≥48 px 高）到候选宿主，`UpdateLayout` 后读取其实际矩形并截图，随后精确移除。候选按证据顺序：原生行的直接父（若支持纵向追加）→ `SlidersGroup`（若它本身就是可写纵向 Panel）；不要盲改不透明祖先。PoC 的通过条件（G0）：

| 门 | 必须观察到 | 失败处理 |
|---|---|---|
| G1 类型/可写 | 目标 QI 到公开 `Panel` 子类，`Children` 可追加且不抛异常；不是模板生成/数据绑定拥有的集合 | no-go |
| G2 可见几何 | UpdateLayout 后探针 `ActualHeight>0`、宽度等于内容区，相对坐标在原生行下方/指定顺序位置，完全在父裁剪内 | no-go |
| G3 增长与多行 | 原生卡片/父容器随探针增长并正确下移 footer；0/1/2/4/声明的最大行数在最小支持分辨率与最大支持缩放下不重叠、不裁剪、不出卡 | 若只支持更少行，把上限写成明确产品约束并重新评审，不默认支持无限行 |
| G4 可逆 | 移除探针后原生子项顺序、数量、坐标在容差内恢复原值（保存基线截图与坐标），无残留空白/异常高 | no-go 或先修恢复逻辑 |
| G5 生命周期 | 关闭重开、主题切换、原生动态磁贴增删（`VectorChanged`）、静置后探针仍在且唯一，无重复/错位；原生重建时能识别消失并重挂 | 未过不算通过 |
| G6 交互 | 产品行接入后，真实鼠标/触摸拖动插件滑块产生正确事件；键盘可聚焦调节；原生音量仍可拖、滚轮/键盘正常、右侧按钮仍可点 | 未过不算通过 |
| G7 共存 | 亮度（若保留）、footer 按钮、顶部 overlay（若有）同开时仍满足 G2–G6 | 未过则收敛功能组合/迁移亮度 |

5. 只有 G0 全过才进入 M4 并删除 v1 旧路径；若只过一部分，按实际能力收敛范围（例如只允许固定数量行）并修订计划，而不是留隐藏的负 margin/fixed height 补丁。原始基线亮度条那种 `Height(42)+Margin(0,12,0,-14)` 的补偿不应被复制到 v2 行。

---

## MAJOR

### M-1 Catalog 草案既不能严格锁死原生样式，也还不是可加载规范

**问题**

`PLAN-v2.md:45-94` 只是示意；若照此直接实现 M2–M4，会在四处失守：

1. **`props` 基本是空对象，无法验证。** `core.slider.props` 的 `value/min/max/...`、`core.button.icon.props` 的 `glyph/label/enabled`、`core.text.detail.props.text` 都没有类型、必填、范围或长度；`core.icon` 只声明 `glyph` 必填。Provider 可传什么类型、是否有限数、文本多长、是否带控制字符/换行/双向控制符，全未定义。`core.slider` 还把实例数据/运行状态（`value/min/max/enabled/detail`）与“原语目录定义”混在一起；`enabled` 又同时受快照的 `online/enabled` 影响，容易形成两个真相源。
2. **`kernel`/`styleProfile` 只是自由字符串，未规定封闭注册表与配对规则。** “样式只能引用插件内置 `styleProfile`”是意图，不是可执行约束。需要明确：哪些 kernel 已编译、每个 kernel 允许哪些 profile、非法配对（例如把 slider kernel 指到按钮风格）如何拒绝、`styleProfile` 是否可由 Provider/目录新增。若目录能把任意合法字符串写进 `styleProfile`，就不是“锁死”。
3. **模板语言没有把“永远水平、不嵌套、预算有限”编码成结构约束。** `axis/wrap/verticalAlign` 出现在数据里只是取值约定；一旦被改成 `vertical`/`wrap:true` 校验器是否拒绝未说明。`flex-left` 的 `overflow` 只说“按模板规则处理并测试”，草案里没有该规则。`fill` 的最大值、多个 `fill`/零 `fill` 时如何分配、`auto/maxPercent` 相对谁计算、可用宽度不足时是拒绝整行还是截断/收缩，均未定义。原语的 `width/length` 与模板槽位的 `length/width` 还存在两处所有权重叠。
4. **数值是猜测，不是原生实测。** `icon width 24`、`button width 40`、`text maxPercent 40`、`length min 96`、`maxItems 4` 没有任何 M1 测量支撑（见 §0.2 的约 58 px 右侧区）。它们会被误当成“原生默认值”写进测试。`events` 若也是目录数据，同样不应由 JSON 改变已编译 kernel 的事件语义（例如删掉 `commit` 只会令 Hub/Hook 不一致）。

**还缺少“可加载”的完整契约**

- **解析器复用不是现成的。** `deck_protocol.h` 只导出快照 DTO 与 `ParseDeckSnapshotUtf8`；严格 JSON 值树在 `.cpp` 内部匿名实现且绑定快照字段。M2 需要抽出可复用的严格 JSON 读取层或为 catalog 写独立解析器，不能把快照解析器硬改造成多用途。
- **哈希对象未定义。** 对原始字节还是规范化文本做 SHA-256？若文件内还写 `catalogHash` 会自引用；建议文件内只有 `schemaVersion/catalogVersion`，`catalogHash = SHA-256(exact bytes read)` 由加载器计算并报告。UTF-8 BOM、CRLF、重复 key、尾随数据、大小/深度/条目上限都要写成规范。
- **版本不一致的行为不对称。** 计划只说 Hub 拒绝“依赖目录的新发布”。若 Hook 已按旧目录渲染，而 Hub 已读到新目录：旧行是否撤下？Hook 在匹配到同名但新语义模板前是否继续显示旧行？需要双向 hello/对称 fail-closed。顶部种类编译在 DLL 里，不受 catalog hash 覆盖；旧 Hook 不认识 Hub 新允许的 kind 时也会静默错配，需单独的渲染器/能力版本或 `tileKindRevision` 握手。
- **Python 与 C++ 两套校验器容易漂移。** “Hub 读同一文件并各自校验”要求两边对每个边界输入给出相同 accept/reject、相同规范化值与相同错误码；目前没有共享测试向量设计。

**建议：规范形态（示意，可按团队命名微调）**

```json
{
  "schemaVersion": 2,
  "catalogVersion": "2026.12.26.1",
  "primitives": {
    "core.icon": {
      "kernel": "icon",
      "styleProfile": "native.row.leading-icon",
      "props": {
        "glyph": { "type": "glyph", "required": true },
        "label": { "type": "text", "required": true, "maxCodePoints": 48 }
      }
    },
    "core.slider": {
      "kernel": "slider",
      "styleProfile": "native.volume.slider",
      "props": {
        "label": { "type": "text", "required": true, "maxCodePoints": 48 },
        "value": { "type": "number", "required": true },
        "min": { "type": "number", "required": true },
        "max": { "type": "number", "required": true },
        "step": { "type": "number", "required": true, "exclusiveMin": 0 },
        "unit": { "type": "text", "maxCodePoints": 8 },
        "detail": { "type": "text", "maxCodePoints": 32 },
        "enabled": { "type": "bool", "default": true }
      }
    },
    "core.button.icon": {
      "kernel": "button",
      "styleProfile": "native.row.trailing-icon-button",
      "props": {
        "glyph": { "type": "glyph", "required": true },
        "label": { "type": "text", "required": true, "maxCodePoints": 48 },
        "enabled": { "type": "bool", "default": true }
      }
    },
    "core.text.detail": {
      "kernel": "text",
      "styleProfile": "native.row.detail",
      "props": { "text": { "type": "text", "required": true, "maxCodePoints": 32 } }
    }
  },
  "templates": {
    "inline-slider": {
      "mode": "fixed",
      "slots": [
        { "slot": "lead", "accepts": ["core.icon"], "required": false, "width": "profile" },
        { "slot": "main", "accepts": ["core.slider"], "required": true, "width": "fill", "minDip": 96 },
        { "slot": "detail", "accepts": ["core.text.detail"], "required": false, "width": "profile" }
      ]
    },
    "flex-left": {
      "mode": "flex",
      "accepts": ["core.icon", "core.slider", "core.button.icon", "core.text.detail"],
      "limits": {
        "minItems": 1, "maxItems": 4,
        "maxPerKernel": { "icon": 1, "slider": 1, "button": 2, "text": 1 }
      },
      "overflow": "reject_row"
    }
  }
}
```

配套规范要求：

1. **编译期注册表是上界，JSON 只能收窄不能扩大。** `kernel ∈ {icon, slider, button, text,…}` 是插件编译期封闭枚举；`styleProfile` 是编译期封闭 profile ID，注册表给出它所属 kernel、允许的原生锚点/回退模板、固定外观 token（颜色来源、字体族/字号/字重、图标大小、圆角、边框、内边距、最小命中区、状态视觉）。原语必须满足 `profile ∈ registeredProfiles[kernel]`。目录可以新增一个“已有 kernel + 已有 profile”的预设 ID、允许属性子集、默认值和布局范围，但不能定义新视觉 token。JSON 中任何颜色、字体、圆角、XAML/CSS/脚本/表达式/绑定/模板体/任意 `style` map 一律以未知字段拒绝。
2. **Provider 实例语法中根本不存在样式键。** `Row.items[].props` 只按所选原语的类型化 schema 校验；`background/color/fontSize/width/height/padding/cornerRadius/opacity/styleProfile/template/children/$ref/xaml` 等全部 `unknown_property`。Provider 选模板/原语 ID、填业务参数；是否允许滑条固定长度由模板标记为可调时才可以出现在行参数中，且有编译期绝对上限。
3. **结构只表达水平扁平行。** `axis/wrap` 不应是可编辑值：模板天然是单一非换行水平行，校验器拒绝任何嵌套子项、原语引用模板、模板相互引用。每行展开后槽位数、同内核重复数、总宽/最小宽都受编译期硬上限和目录上限双重限制。明确 `fill` 语义（仅一个 slider 可 fill，占可用宽度扣固定项与间距；不低于 min）；`overflow` 首版建议对 Provider 发布时就拒绝不可满足的固定宽度，运行期容器过窄则整行不挂载并报诊断，不裁剪/不溢到卡片外。若需要降级，必须写成确定性规则并逐项测试。
4. **校验分两层。** 结构层可用严格 JSON Schema（`additionalProperties:false`、`enum`、`pattern`、范围）作为文档/编辑器校验；运行时仍需语义校验（ID 唯一、引用存在、profile/kernel 配对、limits 交叉校验、展开预算）。只靠 JSON Schema 不够。所有层共享稳定错误码，例如 `catalog_size_exceeded / catalog_parse_error / catalog_unknown_field / catalog_bad_ref / catalog_limit_exceeded / catalog_profile_mismatch / catalog_version_unsupported`。
5. **加载与哈希是确定性的。** 建议硬上限起步：文件 ≤64 KiB、嵌套 ≤8、原语 ≤32、模板 ≤32、ID `^[a-z][a-z0-9]*(\.[a-z0-9]+)*$` 且长度有界、glyph 仅允许规定范围的单个 Unicode 标量或白名单、文本 UTF-8 码点/字节双上限、拒绝控制字符和非法代理。一次打开读到内存缓冲，先校验大小/UTF-8/严格 JSON（重复 key、尾随数据、非有限数均拒），对同一缓冲算 SHA-256 并解析，不二次读盘。`catalogVersion` 格式与是否单调递增可规定，但**匹配以 hash 为准**，version 只作诊断/能力展示。P1 只在这些时点加载：Hook 附加、它重建自己的 UI 代次、App/ShellHost 重启；不监听 catalog 热改。
6. **双向 fail-closed。** Hook 与 Hub 各自报告 `(catalogVersion, catalogHash)`；不一致或任一方 invalid 时，Hub 拒绝新发布，Hook 撤下/不挂载依赖该目录的行并给出 `renderer_catalog_mismatch`/`renderer_catalog_invalid`，不能保留旧目录渲染却声称目录已切换。顶部 kind 另带编译期 `rendererCapabilitiesRevision`（或等价字段）参与握手；不匹配时对应新 kind 不发布。
7. **一致性测试向量。** 在仓库放共享 `valid/*.json`、`invalid/*.json` 与期望（accept/reject、错误码、规范化摘要、hash）；Python/C++ 都跑同一套。至少覆盖：空/截断、BOM、重复 key、尾随垃圾、非 UTF-8、超限、循环引用不可能化、坏 `styleProfile`、kernel/profile 错配、未知字段、非法 glyph、超长文本、垂直/嵌套字段注入、过度展开、合法改模板/默认长度。Native 侧再加“只改合法 JSON、DLL 文件哈希不变、新布局生效；改坏后原生 UI 不受影响且动态行全无”的 VM 用例。
8. **明确“目录可写”的边界。** 目录不是 Provider 的写接口，但同一 OS 用户运行的 Provider 进程理论上可直接写文件；安装目录 ACL 只在安装位置确实不允许该用户写时才是边界。文档应承诺“Hub/SDK/MCP 无写路径、Provider 提交被严格校验”，不要把同用户恶意进程隔离当作已由 ACL 证明。

---

### M-2 应删的是 v1 自造外框与间距，不是已验证的 Style 克隆；目标构成与水平预算必须先写清

#### 2.1 保留并强化“复用原生 Style”的路线

§0.2 已证明 v1 的滑条轨道视觉来自原生 `Style`，在测试环境画得一致。更可靠的仿原生做法不是自己描边/配色，而是：

- **继续复用同一原生 `Slider.Style` 对象**（只读，不修改原生对象），让模板里的 `ThemeResource` 随系统主题/强调色变化；不要复制其内部颜色常量为插件私有值。上面的 v1 代码只对 `Style()` 判空后使用，若为空就静默落到 WinUI 默认样式；必须改为记录并验证：`Style()` 非空、`ApplyTemplate()` 后 `Template()` 非空、实际轨道几何/拇指存在且匹配 profile。无法满足时按编译期 profile 的已验证回退处理或 fail-closed，不能让动态行偷偷变成另一套外观。
- **锚点必须排除插件自己的节点。** 在挂载任何插件行之前采集原生锚点；用本次捕获的原生滑块身份/名字排除 `WinControlBar.*` 前缀及自己创建的所有元素。容器里可能有不止一个原生滑块（例如硬件支持时的原生亮度滑块与音量滑块），`FindNativeSlider` 的“第一个后代”不保证永远是期望的那一个。M1 要记录每个原生滑块的运行时类型、右侧是否有按钮、是否处于禁用/无设备状态，再决定以哪一条作为样式/几何锚点。
- **保留的 Style 只解决控件本体外观，不自动解决行排版。** 图标、detail、按钮、间距、行高仍需下面的实测基准与固定模板。

#### 2.2 v2 的可见构成与 v1 功能取舍

草案原语只有 `icon/slider/button/text.detail`，没有可见标题 label。但 v1 实机明确显示“风扇”标题和“2400 RPM”，`ARCHITECTURE.md:53` 也把它作为功能。若 `inline-slider` 只做 `icon → slider → detail`：

- “风扇”这个人类可读名称消失，只剩字形；很多业务量没有通用 Fluent glyph，纯图标不可辨认，也影响无障碍。
- 要么接受“单行原生音量行风格、无可见标题（title 只做 AutomationName/ToolTip）”，要么新增固定样式的只读 `core.text.label` 并把它计入宽度预算/行高；不能既不显示又声称保持 v1 信息层级。建议首选：协议要求每个可交互原语带必填 `label` 作为无障碍名和 tooltip；MVP `inline-slider` 保持单行无可见标题，若产品需常显标题再加编译好的 `core.text.label` 原语并重新校准。**visible title 是产品决策，必须在 M5 前确定。**

#### 2.3 水平预算要按原生实测，不可用 guesses

原生轨道左右边界已经给出强约束：卡片内约 358 px，轨道 x=1161–1404，左侧图标/留白约 56 px，右侧剩约 58 px（且原生另有自己的小控件）。因此：

- `inline-slider` 的 `core.text.detail` 若放在轨道右侧，首版应使用编译期 profile 的 trailing 区槽宽（约对应实测值），长文本省略并提供完整 tooltip/无障碍文本；或明确允许滑条缩短到 min，二者取其一并测试。草案 `maxPercent:40` 若指整行 40%≈143 px，会把轨道压短近 85 px，视觉上已不是原生音量行宽度。
- `flex-left` 的 `[icon, slider, button1, button2]`：两个按钮若各 40 px 就已超过原生 trailing 余量，滑条必然变短。可以仍算“同一样式语言的紧凑行”，但计划应写明 `flex-left` 只保证控件外观/行节奏一致，不保证与原生音量行同轨道长度；`inline-slider` 才承诺轨道起止对齐。`core.button.icon` 的宽度/内边距/命中区必须取原生右侧按钮实测，不能沿用草案的 40 或 footer 手绘按钮的 `Height(36)/radius(4)/透明背景`（原始基线 `hook_tap.cpp:1902-1935` 是另一套手工样式，不是原生音量按钮克隆）。
- `detail` 禁用/离线文案（v1 为“Provider 离线”）也要纳入长度预算与省略测试，不能只在短数字时对齐。

#### 2.4 行高/间距取实测，去掉自造补偿

- 原生-only 基线要单独截图/记录：先测只有原生控件时 `SlidersGroup` 每个直接子项的实际布局槽、轨心、容器上下内边距/间距、footer 分隔线位置。v1 的 64 px 轨心间距是在已有自造行状态下得到的，不能倒推为原生 pitch。
- v2 行不设 `MinHeight(54)`、不设自造上下 margin；让原生控件自然高度形成行。如果 profile 需要固定行高/内边距，其数值来自原生行槽位，而不是写死 54/42。两个插件相邻行、插件行与原生相邻行的轨心 pitch 应与原生行之间 pitch 相同（在约定容差内）。只有同容器确实出现多个原生行时才能直接测原生 pitch；否则从原生单行实际高度与容器 spacing 推导并说明。
- 禁止负 margin 抵消。原始基线亮度条的 `Margin(...,-14)` 是 v1 空隙/重叠的来源之一；若保留亮度功能，应把它迁到同一个原生行引擎/同一节奏，而不是让 `BuildBrightnessSliderUI` 继续在 `L1Grid` 另搞一套。
- 测试“没有插件创建的纵向 StackPanel”时，应限定为**插件编写的布局容器**（`WinControlBar.*` 命名空间下的行/内容包装）。`Slider/Button` 的原生 `ControlTemplate` 内部可能有自己的面板结构，不应被测试误判；反过来，也不能把 v1 的 `content` 纵向 StackPanel藏进模板里继续用。

---

### M-3 顶部“原生磁贴种类”只能是插件自有的原生风格复刻；三种 kind 尚是无证据假设

**1）能力边界与命名**

F8 是硬约束：绝不能把插件对象、包装对象或仿制控件塞进 `RootGridView.ItemsSource`，也不能实例化 `ControlCenter.QuickActionViewModel` 充当原生磁贴。因此计划里的“原生磁贴种类”准确含义是：**插件 DLL 内编译的、以某类已观测原生磁贴为外观锚点的固定 kernel（原生风格复刻磁贴）**。它们不是系统原生控件，不会注册到系统、不打开系统飞出菜单、不控制 WLAN/蓝牙。建议文档统一改称“原生风格磁贴 / 内置固定磁贴 kernel”，避免实现者误以为可以拿真实系统磁贴类型来 `new`。

允许 plug-in 扩展的正确方式：每个 `kindId` 在 DLL 中有编译期注册项，至少包含：允许的实例属性 schema、固定模板 ID、事件语义（click/toggle/more…）、无障碍模式；Provider 只能选择 Hub/Hook 协商后可见的 kind 并填参数；目录 JSON 与 Provider 都不能注册/改样式。`kind` 可能是“动作 + 是否双态 + 是否带固定 more 区”的固定变体，若原生观察表明确实如此，API 可以内部复用同一模板组合，但暴露给 Provider 的仍是固定 kind 名，不开放任意组合。

**2）种类清单必须由运行树得出，不能先承诺“至少三种”**

计划 `34-37,176-179` 已说“具体清单由 M1/M5B 实测”，但同时又写“至少覆盖普通动作、开关/状态、分裂”。现有证据只够支持假设：

| 计划中的 kind | 原始基线实际证据 | 评审判断 |
|---|---|---|
| 普通动作按钮 | `FindAnyNativeButton` 只找运行时 `wuxc::Button` 且 `ActualWidth>=60`；这是启发式采样，不是种类清点 | 可能存在，需实际观察 |
| Toggle/状态 | `FindUncheckedToggleButton` 只认未选中 `ToggleButton`；`SampleNativeUncheckedStyle` 从未调用；无选中/禁用/焦点视觉数据 | 存在可 QI 的 `ToggleButton` 是线索，不代表所有开关磁贴都同模板 |
| 分裂（如 WLAN/蓝牙） | README 只说原生有 WLAN/蓝牙等卡片；Hook 中没有 split kernel、没有双命中区实现；截图只看到部分磁贴右侧有 `>` | 很可能是“主按钮 + 独立次级按钮/模板内元素”的组合，但具体控件、命中边界、事件未知 |

因此 M5B 应先产出原生磁贴清单（VM 中逐块记录）：视觉标签、运行时类名、子树里的 `ButtonBase` 派生类型及个数、`Style()/Template()` 是否为空、各状态截图与边界、是否带次级箭头、可用时关闭其中几个再看动态磁贴。首版只提供实测存在且能达标复刻的 kind；不能因为协议写了三种就硬造第三种外观。

**3）样式复刻的具体可靠做法**

原始基线 `BuildCustomTilesInPagerUI`（F7）只是手绘按钮壳的 PoC：白色半透明 ARGB 写死、无主题字典、Pointer 事件自己算位移、没有键盘焦点/控件模式，`SampleNativeUncheckedStyle` 甚至没用于它。把这段扩成 toggle/split 会放大问题。建议按优先级：

1. **优先复用原生真实样式对象/模板**：对每个确认的原生 kind，取实机上原生内部 `ButtonBase`（`ToggleButton`/`Button`）的 `Style`/`ControlTemplate`。只有在运行时类型与 style `TargetType` 兼容、模板不依赖私有附加属性/私有事件处理器、能在普通 `ToggleButton`/`Button` 上实际实例化并通过状态对照时，才直接把该 Style 作为插件控件的固定样式。原始基线能 QI 到公开 `ToggleButton` 是积极信号，但不等于样式可移植，必须实测。
2. **否则使用插件编译的固定 `ControlTemplate`**：每种 kind 一份，由真实 `Button`/`ToggleButton`（或保留原生控件语义的轻量自定义控件）驱动 `VisualStateManager` 的 Normal/PointerOver/Pressed/Disabled/Checked/Focus 等状态，颜色/画刷/字体全部引用 WinUI 主题资源或按实测建立的 Light/Dark/HighContrast 主题字典，不在代码里写死浅色 ARGB。视觉 token 绑定在编译期 profile，Provider 与目录都无权访问。
3. **达不到就不发布该 kind**：若某状态（如 checked 动效、High Contrast、键盘焦点环）无法与原生达到约定容差，首版宁可不提供该 kind，也不允许出现“看起来像按钮但状态不对”的半仿制。复刻程度以可测验收表说明；例如只承诺静态几何/颜色/状态外观一致，若未复用原生动画模板则不承诺逐帧动画一致，必须写明。

**4）交互与无障碍**

- 用真正的 `Button`/`ToggleButton` 承接输入，不手写 `PointerReleased` 当按钮；这样自动获得 Tab/方向键焦点、Enter/Space、Invoke/Toggle 自动化模式、Narrator 朗读、焦点视觉与禁用语义。`AutomationProperties.Name` 给主区和箭头区各自不同的本地化名称（例如“风扇主操作/开关风扇”“风扇更多选项”），并设置稳定 `AutomationId`。
- split 的主区与箭头区应是模板里两个真实、边界不相交的控件；箭头宽度/位置来自原生实测。鼠标命中、触摸、键盘焦点顺序都要验证。`more` 只回调 Provider 业务，不调用系统飞出菜单。toggle 同理不触碰系统设置。
- toggle 的 `active` 是权威状态：原生 `ToggleButton` 点击会自行翻转 `IsChecked`。建议复用 v1 滑条的 `AwaitingResponse` 思路：允许乐观翻转并发送期望新值，带 `(layoutRev, leaseEpoch)` fencing 与超时回滚到 Provider 权威值；收到匹配权威状态才确认。或者首版不做乐观、始终显示权威状态。不能“UI 已翻、Provider 拒绝后永久不同步”。

**5）动态重绘与 overlay 同步**

- 顶部每个插件磁贴应有稳定 `id → 控件实例/状态` 映射。`glyph/title/active` 业务更新只改属性（`FontIcon.Glyph`、`TextBlock.Text`、`IsChecked`），不整层重建；只有磁贴列表/kind/顺序等结构变化才重建。重建、删除、关闭时取消该磁贴 pending 状态，旧事件不得回写新实例。沿用 v1 对滑条的 in-place 更新原则，不要把 Provider 每次状态推送变成原生树抖动。
- 原始基线 overlay 只在 `ScrollViewer.ViewChanged` 与 `ApplyConfigOnUI` 时 `SyncOverlayTilePositions`，位置来自一次 `MeasureGridMetrics` 缓存的 `baseX/baseY/strideX/strideY/cols`。v2 必须补：原生磁贴增删/动态硬件磁贴（`VectorChanged`）、容器尺寸变化、DPI/文本缩放/主题切换、页面重开时重新量测；用一个幂等、限频的 `RecomputeOverlayLayout()`，不要依赖过期 stride。滚动时继续用现有合成同步路径。
- 若需要与原生磁贴交错，现有 `TranslateTransform` 让位逻辑、panel 高度重写、外层 `ScrollViewer` 包裹都要保持可逆并且每次动态布局后重算；这是原始基线已验证路径但仅针对旧的自定义动作。对 v2 的最小风险方案是**不修改原生 `ItemsSource`、不隐藏/重排/替换原生磁贴**，插件磁贴只占追加的 overlay 槽；若产品坚持交错，把“原生项平移后可逆、动态数量变化不漂移”列为单独高风险验收项。任何时候都不能为了“原生种类”去改原生 ItemsSource。

---

### M-4 底部行的替换/重绘/父子生命周期必须重新设计，并先处理双轨插入

**1）v1 的驻留判断不足以直接迁移**

v1 `ConsumeDeckMailboxOnUI` 仅用 `m_deckHost && m_deckHostL1 == l1 && DeckParentIs(m_deckHost, l1) && layoutEqual` 判断是否已挂载；它检查 host 的父，不检查各行是否仍分别属于该 host/原生容器。`m_deckHostL1` 是对原生 `Grid` 的强引用，外部替换原生树后旧树可能被我们强引用滞留。v1 只在 `RemoveDeckHostOnUI` 里对弱引用+当前父校验后恢复 L1 行属性；这套逻辑随 v2 删除旧 Row 移位后，需要新的等价严谨性，不能退化成只剩 host 父检查。直接作为原生子项后，原生重建/清空子项会更直接地摘掉我们的行。

建议的底部行所有权模型：

- 每条已挂载插件行持有：稳定 `rowId`、行根强引用、各 slot 控件与事件状态；对原生父容器只保留弱引用或可立即释放的引用，另存挂载时的容器身份/代次与原生锚点（原生滑块的弱身份）。
- 每次 UI tick/更新先解析当前 live `SlidersGroup` 与原生锚点，验证：容器仍是当前树中的同一对象且能连到当前 `L1Grid`；每个行根 `GetParent == 已挂载容器`；行根仍在预期相对顺序。任一不满足即视为 detached：先取消该行所有交互/pending（`alive=false`、不再发旧 commit），释放旧根与旧父引用，再对新容器重建；不要对已不属于当前 live 树的旧对象写属性。
- 重建事务化：先完整构造新行与状态，再在 UI 线程挂载；中途异常只撤掉本次已插入的插件行并逆序回滚，不碰任何原生子项；同名 `WinControlBar.*` 只清自己的已跟踪身份，不按名字误删别人。挂载/卸载期间设置渲染器重入保护，忽略由自身修改引发的树通知，避免 `ScheduleApply` 风暴。
- 关闭/重开、App/ShellHost 重启、epoch 自停、离线/恢复保持 v1 已验证行为：离线可保留灰显行或按既定策略，恢复/重开不重复、不叠加；若原生在关闭时销毁页面，旧行应被识别为已随旧树消失并释放，而不是继续更新不可见控件。

**2）更新分类要显式，业务更新不能重建布局**

建议在 ADR/代码注释固定以下分类：`value`（仅在 Idle 或权威确认规则允许时写，沿用抑制写回与超时回滚）、`detail/online/enabled/opacity 状态`、`glyph/title/a11yName`（原地改属性）不重建；`template、有序 items/slots、原语种类、布局长度模式/值、顺序、layoutRev/leaseEpoch 结构变化` 才重建受影响行/全部。滑条的 `min/max/step` 可在不重建情况下更新，但改变当前值时必须走同一权威状态机。事件携带当前 `rowId/slot/template/layoutRev/leaseEpoch`，已取消/已替换的旧行即使残存事件回调也因 `alive=false`/代次不符被忽略。v1 的 `PumpDeckInteractionsOnUI`/`FinalizeDeckInteraction` 是单滑条实现，v2 应把状态机泛化到每个交互 slot，而不是复制粘贴多份。

**3）原生锚点排除与亮度功能双轨**

- 如 M-2 所述，v2 插件行一旦进入原生 `SlidersGroup` 的子树，之后任何 `FindNativeSlider(sg)`/遍历测量若不过滤 `WinControlBar.*`，就可能把插件滑条（含更宽的行样式）当“原生样本”克隆，形成自引用漂移。特别是保留的 `BuildBrightnessSliderUI()` 在每次 config/UI 重建时都会调用 `FindNativeSlider(sg)`；若插件行仍在树中，结果取决于遍历顺序。必须改成先捕获并持有原生锚点集合，或导航时显式跳过带插件名前缀的节点及其后代。
- 计划 M4 只写删除 `m_deckHost/m_deckHostL1/L1Grid` 移位逻辑，却没有交代 v1 里仍然存在的另一套 `L1Grid` 插入：`BuildBrightnessSliderUI`（`Height(42)`、负 margin、RowDefinition 移位）。如果 v2 行进入原生容器而亮度继续走旧轨，两个系统同时改不同层：亮度可能重新引入顶部空隙/高度假设，且其 `FindNativeSlider` 受污染。需要明确产品对 `brightnessMode` 的取舍：建议若保留亮度，将其作为一个受控内部行迁入同一原生行引擎/同一测量与生命周期管理（不走 Provider 协议）；至少必须把“亮度 on + 动态行”纳入 G0/G7 实机验收，不能默认互不影响。

---

### M-5 VM PoC 与验收矩阵不足以判定“原生一致”，回退条件要写成可执行门

B-1 已给出 M1 的 G0 门。这里补齐后续验收的缺口：

1. **先有原生-only 基线，再有插件版本。** 同一 VM、同一主题/DPI/分辨率先截原生控制中心（顶部/底部各状态）并记录布局槽；否则“与原生一致”没有参照。v1 报告只有插件已插入后的图，不能替代基线。
2. **矩阵至少覆盖**：Light / Dark / High Contrast（至少一个 HC 主题）；100%/125%/150%/200% 缩放；产品声明支持的最小与最大窗口/分辨率；插件行数 0、1、2、计划上限；原生滑块仅音量/有多个原生滑块（若 VM 能提供）；provider online/offline/disabled；键盘 Tab/方向键、鼠标 hover/press/drag/release/cancel、触摸/笔若支持。每类控件/kind 逐状态对照原生；仅浅色一张图通过不算。
3. **容差写成数字**。例如：静态几何（轨道起止 x、轨心 y、行 pitch、控件外框）相对实测基准误差 ≤1 px（同一 DPI 下）；颜色按同主题原生渲染值对照（可设每通道容差）；字体排印按字体族/字号/行高/前景色资源核对；动效若未复用原生动画模板，则明确不承诺逐帧一致，只验证状态终态与无残留。没有容差，“比较一致”无法客观判定。
4. **负向与恢复用例**：坏 catalog（语法/类型/引用/未知样式/超限）→ 原生 UI 完全正常、动态行一个都没有、诊断含错误码与位置、无部分挂载；合法改 JSON（例如 `inline-slider` 增/删可选 detail、改 `flex-left` 按钮数上限内的组合或滑条默认长度）→ DLL 字节哈希不变、重启/重开后生效；Hub/Hook 目录哈希不一致 → 双向拒绝且不显示过期行；顶部 capability 不匹配 → 新 kind 拒绝。
5. **故障注入生命周期**：插件拖动中 Provider 布局变化/离线/重连新 lease；关闭重开；App/ShellHost 重启/新 epoch；原生动态磁贴数量变化；原生父容器被替换（诊断构建可强制重建页面）后自动清理旧行、无强引用泄漏、无重复行；退出/恢复后原生滑条可拖、原生磁贴可点、可重排（若原本可重排）、滚动无偏移。顶部 overlay 关闭后原生 `RenderTransform`、模板、panel 高度全部还原。
6. **明确的 go/no-go 回退**：G0 类型/可见/增长任一失败 → 不进入 M4，保留 v1；行数只能做到 1 行 → 计划必须把产品上限改为 1 并重审，而非默认“数组长度”；主题/DPI 某些状态不达标 → 该控件/kind 不上线或降级为已声明不支持，不能静默错误渲染；catalog invalid/mismatch → 动态行全部关闭但原生照常。这些条件应写入计划而不只是测试报告末尾。

---

### M-6 离散点击/切换不能沿用 latest-wins 单槽

`PLAN-v2.md:110` 已注意到按钮快速连点可能合并，但仍未决定。v1 latest-wins 槽是为连续 `change` 设计的“只关心最新值”；`click/more` 每个都是独立业务动作，合并两次点击会让 Provider 漏执行一次（例如“+1”两次只加一次，或开/关成对点击被吞）。建议：

- 滑条连续 `change` 仍 latest-wins；`commit` 保留现有一次终值语义与 fencing。
- `click/more` 等离散事件各带单调递增 `seq`（至少按 `(provider,row,slot)` 或全局），进入与 latest-wins 槽分离的有界 FIFO/每 slot 小队列；队列满不得静默覆盖，应拒绝/回执过载或合并为明确的“overflow”信号让 Provider 自行对账。SDK 回调按序交付；跨重连不重发旧事件仍保持 at-most-once。
- toggle 主区事件建议携带期望新 `active`（bool）与 `seq`；UI 乐观回滚规则见 M-3。即使首版只做 `click`，把 `seq` 字段与排序规则先定好，避免 M6 SDK 再改签名。

---

## MINOR

- **m-1 基线引用漂移**：计划第 4 行基线写 `47c4c0a`，当前 HEAD 为 `5c0fabc`（`git diff --stat 47c4c0a..HEAD` 只有 `README.md` 与 `docs/PLAN-v2.md` 文档变更，代码未变）。建议计划引用“v1 代码基线 47c4c0a；计划修订来自后续 docs 提交”，或在定稿时更新。
- **m-2 术语统一**：`PLAN-v2.md` 同时用“原生磁贴种类 / 原生复刻 / 仿原生”；建议统一为“原生风格复刻（插件内置固定 kernel）”，避免被读成真实系统控件或可自由设计的新外观。“固定模板”也建议注明是“Provider 不可改结构，操作者可用目录重新定义其组合”，避免与 M2“JSON 可改固定模板组合”矛盾。
- **m-3 `enabled/online` 单一真相**：Catalog 只声明实例字段；运行期可用性由快照统一决定并在文档定义组合规则（建议 `effective = online && enabled && lease有效`），不要让目录默认值覆盖运行态。
- **m-4 日志/可诊断性**：Hook 日志每次附加打印 renderer 版本、catalogVersion/hash、所选 insertion parent 的运行时类名/实际尺寸、原生锚点几何/Style 是否非空、挂载/卸载原因与恢复校验结果。v1 现有 `artifacts/e2e/hook.log` 没有样式命中或测量记录，导致评审只能靠截图像素反推；v2 的验收证据应包含这些结构化日志。
- **m-5 文档同步**：`docs/ARCHITECTURE.md:8,53` 仍描述 v1 DeckHost/几何；M4 真正落地时与 `TEST-REPORT` 一并更新，并在测试报告明确列出未覆盖主题/DPI/上限，而非只写“通过”。

---

## 建议的修订与推进顺序

1. **先改计划措辞与门禁**：§0.1 的直接插入改为待验证 H1；B-1 G0 写成 M4 入口条件；保留 v1 发布回退直至 M7；产品行上限由 G3 实测决定。
2. **M1 产出两份证据**：`docs/renderer-runtime-tree.md`（完整原生树/类型/几何/样式，含原生-only 基线与探针实测坐标）与 v1 视觉差距定量表。VM 证据不足时直接停在 M1，不往下写产品代码。
3. **M2 前定稿 Catalog 规范**：把 M-1 的封闭注册表、类型化 props、布局预算、哈希/握手语义落成版本化 schema 文档 + 共享合法/非法向量；再实现 Python/C++ 校验器。所有数值默认值由 M1 测量标注来源。
4. **M4/M5 按 M-2/M-4 重写验收**：先 `inline-slider` 单行，验证原生 Style、轨心/pitch、detach/rebuild、亮度共存；再加 label 决策与 flex-left；再做顶部 M5B，按实际清点结果发布 kind，不预先把三种假设写死。
5. **M7 按 M-5/M-6 扩展矩阵**，把错误目录/哈希不匹配/父容器重建/连点队列纳入通过条件后再删旧路径、更新架构与测试报告。
