# Renderer v2 二轮评审：DRAFT-2（`3f9b177`）

- 评审范围：仅复核修订后的 `docs/PLAN-v2.md`（148 行）是否关闭首轮 renderer 评审的计划级 BLOCKER；不改代码、计划或其他评审文件。
- 结论：**APPROVED WITH G0 GATES。** 未发现仍需阻断计划本身的 BLOCKER；DRAFT-2 已把关键未知从“既定事实”改成硬门与 no-go。批准的是**计划方向与门禁结构**，不是任何运行时结论；下列 gate 未过时 M4/M5 不得开工或不得宣告对应能力。

## 1. 逐项复核

| 关注点 | DRAFT-2 位置与判断 | 结论 |
|---|---|---|
| 运行树硬门 / 失败停止不伪装 | `12-15` 明说尚未测量、不得当作已证实；类型不可写时先找直接可修改 `Panel`，仍不行则停止 M4/M5、保留 v1，不退回自造 L1 Host。`100-104` M1 要求 dump、空水平行 PoC、pass/fail；无环境/无样本记为未通过，不跳写证据；`144` 完成定义要求失败 no-go，不伪造。 | 计划层足够，关闭首轮 B-1。 |
| 原生 `Slider.Style` 重用 | `89` 明确 slider kernel 克隆原生已验证的 `Slider.Style`（静态轨道视觉，label 作可访问名/提示，detail 独立）；`122` 要求按 slot 状态机且采样时排除自身元素。保留了首轮实测有效的路线，没有改为手绘轨道。 | 计划层足够；细节作为 gate G0-C。 |
| Catalog 仅收窄 | `18-19` 编译期能力表是唯一上界，JSON 只能收窄，不能新增 kernel/字段/事件/样式或写 `axis/wrap/align`、任意 `styleProfile` 映射；`44` 严格要求语法/引用/上限及 Python/C++ 同向量；`53-55` 配额、长度只在 kernel 声明范围、放不下整行不挂载 `row_no_room`、patch 边界；`61-90` 草案已去掉任意外观 token。 | 计划层足够，关闭首轮 M-1/Catalog 阻断。 |
| 顶部 kind 实测后才宣告 | `14` 无可靠原生样本不得宣称原生复刻；`25` `action/toggle/toggle-split` 只是计划用名，最终 ID 以 M1 清单为准，实际不存在的类型不宣告；`103`、`129` 再重复样本门；`28-30` toggle 只随权威 active、不乐观翻转，split `click/more` 分离且不碰本地 `ExecuteCustomAction`/系统 WLAN、蓝牙。 | 计划层足够，采纳首轮 M-3 的方向。 |
| 几何探针 / 移除恢复 | `15` 机器可读探针只在日志/不进 Provider API，含 parent 类型/身份、子索引、原生与新增行 ActualHeight/top/pitch/横向基准、原生未移位校验；`13` 空测试行删除且不改原生 ItemsSource/Transform/row-span；`58` 脱离树构建、失败逆序撤本次新增项、不碰原生兄弟、按 `parent==savedParent` 与对象身份移除；`121-123,140` 删除旧 Host 路径、事务管理、G0 几何断言、remove 恢复。 | 计划层足够，但把“空行可逆”升级为多行/交互/容差 gate（见 G0-A）。 |
| 离散事件 / 旧路径 | `49` per-slot 有界 FIFO、不合并快速点击、单调 seq、溢出 dropped；`34-37` v1 冻结、v2 独立 proto/路径、握手拒绝不踢旧连接、不可混跑。 | 计划层足够。 |

## 2. G0 实施门（批准所附带；均属现有硬门的可执行化，不是新增计划 blocker）

### G0-A 类型、增长、交互、恢复四项一起过

M1 仅“插入一个空水平测试行→能删除”不足以证明产品路径成立：空行没有原生 Slider 的命中、焦点或内容高度，也不能证明多行增长不裁剪。G0 记录至少：

1. 目标 QI 到可写纵向 `Panel` 或原生行直接可写父；`Parent/Identity/ChildIndex` 与真实运行时类名入日志；任何 `Grid`/模板生成控件不得冒充可直接追加的宿主。
2. 用有真实高度的测试行（最终再以产品 `inline-slider` 复核）验证 0/1/2 及计划上限行：原生卡片/footer 正确增长，无重叠、裁剪、超出卡片；若只能 1 行，必须回写产品上限并重审，不能默认 `MAX_ROWS_*` 都能显示。
3. 实际鼠标拖动新行滑条与原生音量、键盘焦点/调节、原生右侧按钮命中、关闭重开/主题切换后不重复。
4. 删除全部测试行后，原生子项顺序/数量/坐标恢复在冻结容差内；任何一步不满足即记录 G0 FAIL，按 `14` 停止 M4/M5、保留 v1。探针原值/恢复值必须留原始日志，不只写 PASS。

### G0-B 旧亮度共存必须先有明确处置（计划文字目前最薄的一处）

DRAFT-2 已写清移除 `DeckHost/L1Grid row-shift`（`121`）与采样排除自身（`122`），但没有点名 v1 中**独立存在**的 `brightnessMode`/`BuildBrightnessSliderUI` 旧 L1 插入（`Height(42)+Margin(0,12,0,-14)`、RowDefinition 移位）。它不因删除 `m_deckHost` 自动消失。若 v2 行挂入原生容器的同时旧亮度仍走 L1Grid，仍可能出现负 margin、双轨生命周期和 `FindNativeSlider(SlidersGroup)` 采样污染。因此 M4 开工前设 gate：

- 二选一并写入实现记录：v2 生产路径**停用/移除**旧亮度 L1 插入；或将保留的亮度行迁入同一原生行引擎（内部固定功能，不走 Provider/catalog）。
- G0 探针/后续 E2E 必须分别在 legacy brightness off/on 下跑 G0-A；若旧亮度仍存在且开启时任何增长/恢复/采样断言失败，不得删除旧路径或切换生产 Hook。
- 所有取原生 `Style`/几何的遍历先捕获真正原生锚点并排除 `WinControlBar.*`（含旧亮度自建行）。

这是 G0 的放行条件，不要求现在重写计划；若修订计划，最小只需在 M4 第一条后补一句“旧亮度 `BuildBrightnessSliderUI` 在 v2 中停用/迁移，并在 G0 以 on/off 回归”。

### G0-C 原生样式复用要证明“真的来自原生且各主题成立”

- 每次挂载前确认锚点 `Style()` 非空、`ApplyTemplate()` 后 `Template()` 非空；记录样式来源对象身份/几何，不静默落回默认 WinUI 外观。
- Light/Dark/High Contrast 至少各验证一次轨道/拇指/禁用状态；v1 截图只证明浅色一个 DPI。若某主题下原生 Style 不随动，按编译期固定 profile 处理或停用该外观，不能谎称已克隆。
- 滑条采样只从本次捕获的原生滑块出发，排除插件前缀与后代的任何 `Slider`；这一条对后续任何 remeasure 代码都生效。

### G0-D 顶部：先清点，再按 kind 分别放行；并验证追加容量

- M1 须逐块记录原生磁贴实际运行时类型、内部 `ButtonBase` 树、状态样本、是否有次级箭头与命中边界。`action/toggle/toggle-split` 中只有观察到可靠样本、且 Style/Template 能在插件自有真实 `Button/ToggleButton` 上复现的类型才在 M5B 宣告可用；没有样本的 kind 保持“未宣告”，不能用说明文档中的计划用名对外返回能力。
- 每 kind 单独过样本/样式/状态门：checked、hover、press、focus、disabled、High Contrast；未达约定容差就不提供该 kind。toggle 不乐观翻转、split 两真实互斥命中区已有规则，验收按此测。
- **补充 gate：追加容量。** `24` 同时承诺 Provider 磁贴只追加在原生/操作者项之后且“不改原生 items、Transform、分页或尺寸”。原始基线 README 指出原生内部 ScrollViewer 是固定 2 行/192 px 分页；当 Provider 磁贴数超过原生空闲显示容量时，仅靠 overlay 不改任何尺寸/分页能否显示新增行必须实测。M5B/PoC 要给出：原生 6 磁贴时追加 1/4/16 个 overlay 的可视、滚动、命中、关闭还原结果；若必须扩大/包裹外层滚动视图或调整高度，应把该动作限定在插件 overlay 外层并证明原生项未被改写/残留，否则收紧每 provider/总量上限。此项影响 M5B 实现方式，不阻断 M1–M4，也不是已证矛盾。

### G0-E Catalog 并行开发不越过 M1 测量

- `0.2` 能力表、封闭字段、只收窄原则与 v2 独立协议已够开工 M2；catalog 草案中的长度 `96..480`、固定宽度等只是占位范围，`54` 已注明“实际常量 M1 后冻结”。M2 测试应针对“声明能力/校验/哈希”，不得把这些示意数字写成原生几何断言。
- M4 前冻结：默认目录结构、每 kernel 的 manifest/patch 字段表、错误码、`row_no_room` 规则；Python/C++ 对同一 fixtures 的 accept/reject 类别与 hash 必须一致。任何 catalog 无法表达的固定原生 style/token 只存在编译期表里，不出现在 JSON。

## 3. 结论

DRAFT-2 已把首轮 BLOCKER 转为**可失败、可停止、可保留 v1** 的硬门，Catalog“仅收窄”、Style 重用、顶部实测后宣告也达到可执行程度。**APPROVED WITH G0 GATES**：G0-A～E 全部作为阶段放行/宣告条件，其中 G0-B（旧亮度）建议补一句文字，G0-A/G0-D 把首轮 VM 矩阵落成实际 gate；这些不需再改架构，不构成计划 blocker。
