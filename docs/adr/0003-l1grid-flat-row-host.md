# ADR 0003：Provider 行采用 L1Grid 平级行宿主

- 状态：Accepted for v3（纳入 PLAN-v3 Gate S2）
- 日期：2026-12-26
- 依据：真实 clone `WCB-Eval-v2-20261226`，Win11 build 26300；v2 Hook `src/renderer-v2/Hook/hook_tap.cpp`

## 决策

Provider 底部行不再尝试插入 `SlidersGroup` 内 `ItemsStackPanel`。解析器只接受唯一的原生 `L1Grid`、`SlidersGroup` 与一个非插件 `Slider` 锚点，在 `SlidersGroup` 当前行前插入独立 `RowDefinition`，把每个水平 Provider 行作为 **L1Grid 的直接子元素** 放进各自行。原生 `SlidersGroup` 和系统音量滑块原样保留。

不构造旧 v1 的纵向 DeckHost，也不为未实测的普通 StackPanel 分支保留优先路径。

## 运行时证据

实测原生祖先链（由滑块向上）：

```text
Grid → ContentPresenter → QuickActionContentControl → Grid → AccessibleItemContainer
→ ContentPresenter → ContentControl → ListViewItemPresenter → GridViewItem
→ ItemsStackPanel → ItemsPresenter → ScrollContentPresenter → Grid → Border
→ ScrollViewer → Border → GridView(RootGridView) → ContentPresenter
→ ContentControl(SlidersGroup)
```

- `ItemsStackPanel` 是 GridView 的内部 items panel。追加普通行触发 ShellHost `0xc0000005 Unexpected parameters`；该分支已删除，不作为回退。
- L1Grid 回退方案在真实 ShellHost 中已通过行渲染、拖动、按钮、tile、离线/恢复和重启测试；**卸载/退出接管/冲突回滚/逐项还原目前是已定义契约，Gate S2 尚待验证**，不宣称已实测通过。它不保证与原生 Slider 列表共享虚拟化/滚轮内部行为。

## 原生改写清单（不是 v3 新产生）

基线 WinControlBar 的“接管模式”本来就会改写下列原生项；ADR 只如实登记，v3 不再增加同类改写：

| 原生项 | 基线接管行为 | 归属 | 关闭/退出 |
|---|---|---|---|
| `RootGridView.Template` | 换成 XAML 载入的裸 `ItemsPresenter` | v1 继承 | 保存的原 Template 恢复 |
| RootGridView 父级 | 包进插件外层 ScrollViewer/Grid | v1 继承 | 原父/索引/行列/尺寸恢复 |
| ScrollViewer 模式/尺寸、ItemsWrapGrid/ItemsPresenter 高度 | 根据布局指标调整 | v1 继承 | 基线恢复流程 |
| Pager / 页数 | 隐藏并把 real pages 压到 1 | v1 继承 | 基线恢复流程 |
| 原生 `ItemsSource` | 接管时换为 filter/order 的 IObservableVector | v1 继承 | 保存的原 ItemsSource/token 恢复 |
| 原生 GridViewItem.Transform / 可见性 | 按 operator slot/order 调整 | v1 继承 | 基线恢复流程 |
| L1Grid RowDefinitions / 原生元素 Grid.Row/Span | v2 只临时插入 Provider 行所需定义并下移 | v2 新增 | S2 事务恢复 |
| 原生 SlidersGroup 子项 | **不修改** | — | 永远不由 v2 写入 |
| L1Grid 直接子项 | v2 只增删自身行 | v2 新增 | 按对象身份移除 |
| 顶部原生 GridView 上方 | v2 overlay Canvas 追加 Provider tiles | v2 新增 | 只删自身 overlay/tile 元素 |

因此“关闭 Provider rows/tiles 开关”只撤销 v2 新增项，原生接管仍继续；“退出接管”才走基线恢复。不得用 Provider 开关冒充退出接管。

## L1Grid 事务契约

挂载前：

1. 唯一找到 L1Grid、SlidersGroup、原生非插件 Slider；`sgRow = Grid.GetRow(SlidersGroup)`。
2. 校验 RowDefinitions 数、目标行、列数、已有子项；拒绝未知模板/重叠异常；记录结构指纹。失败 `v2_l1_refused`，零修改。
3. 行数上限：原有行定义 + 本次 Provider 行数 ≤ 256。

挂载：

1. 全部行先在本地构建成功；失败不碰 L1Grid。
2. 对非插件、行号 ≥ sgRow 的子项保存弱引用、原 row、原 span；写入 row/span + N（插件写入值）。跨行且跨过插入点的保存原 span。
3. 每个新 RowDefinition 使用 `Auto`，保存强引用和插入位置；每个行 root 设置 ColumnSpan=全部列、Grid.Row=sgRow+i，Append 后核对直接父容器为 L1Grid。
4. 任意一步 WinRT/HRESULT 失败：按身份移除已 Append 的行，恢复本次已写的原行/span（仅当前值仍为写入值时），按强引用移除本次插入的定义；记录失败码。
5. 挂载中不改原生子项 ActualHeight/Width；只允许 Grid.Row 的确定性下移。

卸载：

1. 取消所有交互，逐项失效状态。
2. 只按 root 对象身份/当前父为 L1Grid 移除本插件行。
3. 恢复原 row/span 仅当对象仍存活、当前直接父仍为该 L1Grid、且当前值仍等于插件写入值；否则保留原值并写 `v2_l1_restore_conflict`。
4. 对每个插入的 RowDefinition 用强引用在该集合中查找并删除；不按旧下标盲删。若强引用对象已不在集合，报告冲突不删其它定义。
5. 全部恢复成功才置正常；任何冲突保持可见诊断并禁止再次挂载直到结构重新校验通过。

XAML/WinUI 线程访问违反可能直接终止进程，不能靠 C++ `catch` 恢复；实现必须只在 UI 线程访问，并以失败注入覆盖可捕获的 HRESULT 路径。

## 稳定边界与版本

- 已实测：Win11 build 26300，24H2–26H2 基线应用，Provider 行渲染、拖动、按钮、tile、离线 TTL/恢复、重启；证据见 `artifacts/e2e/v2-*.png` 与 `docs/EVIDENCE-v2.md`。卸载/退出接管的完整恢复尚未截图验证，列为 S2 Gate。
- 未验证：其它 build、其它 DPI/主题/高对比、多 Provider 配额上限、第三方同时改 L1Grid。每个新 build 必须重新跑结构探针；指纹异常 fail-closed 零动态，不伪装成功。
- 回退：移除 v2 Hook 并恢复官方 DLL/目录是部署级回退路径；退出接管依赖基线恢复，但当前仍需 S2 实测确认，不作为已验证承诺。
