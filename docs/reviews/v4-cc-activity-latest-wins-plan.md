# v4 Control Center 指示器 / 控件 pending 视觉 / 滑条 latest-wins 实施计划

日期：2026-12-29  
状态：**已完成并实机通过**（2026-12-29 21:05，结果见 `docs/reviews/v4-cc-activity-latest-wins.md`）。仅改 Hook 渲染层（v4）与其原生测试；未改 Hub / 协议 / App / legacy v2；未 git commit。

## 1. 需求汇总（已与用户讨论确认）

### 1.1 全局活动指示器
- 位置：Control Center 底部左侧，紧挨「任务管理器」按钮右侧（该按钮由 Hook footer 自定义动作 `footer` placement 生成）。
- 形态：**直接显示三个点 `•••`，纯黑（Light），无外围圆圈、无背景、无边框**；不再是 24×24 圆角徽标。
- 动画：固定显示三个点，**不再做 1→2→3 点轮换**。
- 显示逻辑不变：只要有任一在线/可见/启用的控件处于 `busy` 或 pending（含 queued commit）就显示；全部清除后隐藏。不可点击、不拦截输入。
- 主题：Light 纯黑；Dark 自动用浅色（近白，保证深色底可见）。
- 挂载：优先追加到 `WinControlBar_FooterHost`（任务管理器按钮所在横向 StackPanel）末尾、垂直居中、与按钮间距约 8px；若该宿主暂不存在，回退到 `FooterGrid` 左下。仅切 Opacity，不切换 Visibility，避免 footer 抖动。FooterHost 重建后自动重新挂载。
- 日志保持 `v4_activity_mount mode=footer_host|footer_left`、`v4_activity_show active=<n>`（可见期间 active 数变化也记录）、`v4_activity_hide`。

### 1.2 pending 视图不再像 offline
- 目标：操作一次后等待 ack 期间，控件保持正常外观（Power 按钮保持正常强调色，Fan 滑条保持蓝色），不再变浅/变灰/像 offline。
- 根因：pending 时内层 WinUI Button / 原生 Slider 被 `IsEnabled(false)` 以拦截重复操作，触发 WinUI disabled 视觉。
- 方案：把“逻辑拦截”与“视觉启用”拆开：
  - 视觉 `IsEnabled` 只反映真实 `offline / !enabled / busy`（沿用原 0.5 透明/禁用样式）。
  - pending 仅由事件处理函数做逻辑拦截，不改变按钮/滑条的正常颜色和几何。
  - 真实 offline/disabled/busy 行为不变。
- 控件内仍无任何等待图标/等待列/文案消失。

### 1.3 滑条 pending 期间可继续拖动：latest-wins
- 允许在上一 `commit` 仍 pending 时继续拖动同一滑条；预览/数值始终跟手，不钉住、不拒绝手势。
- 松手时：
  - 若当前没有 pending：立即发 `commit`（原行为）。
  - 若已有 commit pending 或已有 queued 值：**只保留最新期望值**（替换旧 queued），不立即发第二个 commit；当前预览继续显示最新值。
- 当在途 commit 收到 ack 后：
  - 若期间有更新值：不把界面回退到旧 ack 值，立即用新的 opId/gestureId 按顺序发出最新值 `commit`；pending 保持显示。
  - provider 可以先看到旧值再看到最新值（已确认允许）；只有两次拖动时两次都会按先后发给 provider；多于两次时中间值合并，只保证第一笔已发出的和最后最新值。
  - 最新值的 ack 到达后落到权威值并清除 pending。若 provider 对最新值钳制/取整，最终以 provider 权威 ack 为准。
- 前一笔被 reject（POST 非 accepted）或本地 10s 超时：
  - 若已有更新值：丢弃旧值，发送最新值一次；
  - 若没有更新值：按原逻辑回到权威值（不重试）。
  - 最新值自身超时/reject：回到最后权威值，不无限重试。
- 旧 ack 在用户正拖新手势时到达：保留当前手势/预览，不打断、不回弹；松手后立即提交新值。
- 其它控件/其它 item 并发语义不变；toggle 按钮 pending 期间仍忽略重复点击（只改外观不变灰）。

## 2. 工作分解与分工（本会话 agent 直接执行；无子代理）

| WP | 内容 | 主要文件 | 验收 |
| --- | --- | --- | --- |
| WP1 | 指示器移 footer、静态黑三点、无圆角背景 | `deck_v4_renderer.cpp`, `deck_v4_wait.h`, `v4_primitives_tests.cpp` | 源码断言 + VM 截图显示在任务管理器右侧；无圆圈/蓝点；等待期间 `•••` 黑点稳定显示，结束后隐藏 |
| WP2 | pending 视觉保持正常（Button/StateButton/Split/Trailing/Slider） | `deck_primitives_v4.cpp` | 源码/单测断言 + VM 截图：pending 时 Power 按钮/滑条颜色不灰；offline/disabled 仍变淡 |
| WP3 | 滑条 latest-wins 状态机与渲染接线 | `deck_v4_model.h/.cpp`, `deck_primitives_v4.cpp`, `deck_v4_renderer.cpp` | 单测覆盖：pending 可第二次拖动；queued 被最新值覆盖；ack 后自动发最新值；旧 ack/在拖动手势不打断；reject/timeout 提升最新值；最终权威值落定 |
| WP4 | 原生测试更新与新增 | `tests/native/v4_model_tests.cpp`, `tests/native/v4_primitives_tests.cpp` | VM MSVC 全量 v4 native tests PASS；源码断言锁定无圆圈、静态三点、无 waiting ring、pending 不禁用视觉 |
| WP5 | VM 构建、部署、真实 GUI 回归 | guest `C:\WCB\wcb`、`C:\Program Files\WinControlBar` | Hook 构建成功；native4 对应新 DLL 部署；真实 CC：指示器位置/三点黑、无 disabled 变灰、双次拖动后 provider 收到旧→新值并最终落最新值；最终正常 Hub 状态稳定 |

## 3. 关键实现要点

### 3.1 指示器
- `deck_v4_wait.h`：用 `kActivityDotsV4 = "•••"`（UTF-8 U+2022 ×3）替换 1/2/3 相位 helper；保留 `ActivityItemV4`、`ItemContributesActivityV4`、`CountActivityItemsV4`。
- `deck_v4_renderer.cpp`：`activity_indicator` 改为 `xc::TextBlock`（Name `WinControlBar_V4GlobalActivity`），固定 Width 24/Height 24/Opacity 0/Visible，不可命中，FontSize 12，黑/白按主题，Margin-left 4 使 FooterHost Spacing4 合计约 8。
- 挂载顺序：`find_named("WinControlBar_FooterHost")` (StackPanel) → append 到其 Children；否则 `FooterGrid`，列 0、左对齐、VerticalAlignment Center、Margin left 8。检查 FooterHost 被重建时重新挂载。
- `UpdateActivityIndicator`：静态文本不再每 tick 改相位；active 变化时在可见期间也记录 `v4_activity_show active=<n>`。

### 3.2 pending 视觉
- `ButtonVisual::Refresh`：`m_button.IsEnabled(PendingAllowed())`；`OnClick` 仍 `!CanClick()` 拦截。
- `StateButtonVisual::Refresh`：main `IsEnabled(PendingAllowed())`，more `IsEnabled(MorePendingAllowed())`；主/次点击仍各自 pending 拦截。
- `TrailingVisual::Refresh`：`IsEnabled(PendingAllowed())`。
- `SliderVisual`：`IsInteractive() = PendingAllowed()`（不再看 `m_pending`）；`OnValueChanged`/`OnPointerPressed` 允许 pending 期间新手势；`FinalizeCommit` 始终发出新 commit 给 renderer 排队。
- `refresh` 的 `m_root.Opacity` 仍只受 `m_offline || !enabled` 控制。

### 3.3 模型 latest-wins
- `ItemStateV4` 新增 queued 字段：`has_queued_commit`, `queued_commit_value`, `queued_commit_op_id`, `queued_commit_gesture_id`。
- `PendingForDisplay()` 含 `has_queued_commit`；`DisplaySliderValue()` 优先最新 preview（`has_preview`）。
- 新 API：
  - `AdoptCommitLatest(now, op_id, gesture_id, value, EventV4* out, bool* queued, err)`：无 pending/queued 时同原 AdoptCommit 并返回 `queued=false`；若已有 pending 或 queued，则成功替换 queued 最新值并返回 `queued=true`（`out` 为空壳/不发送），预览更新为最新值。
  - `PromoteQueuedCommit(now, EventV4* out)`：当 `!local_pending && !dragging && has_queued_commit` 且无 live snapshot pending 时，将其提升为新的 local pending（新 opId/gestureId、pending_base_rev=当前 item.state_rev、deadline=now+10s），返回可发送 commit 事件并清空 queued。
- `ApplySnapshot` 清除本地 pending 时：若 `dragging` 不清 gesture/preview；若 `has_queued_commit` 保留预览为 queued 值；否则按原逻辑清 preview。随后 renderer 调用 Promote。
- `Tick` / `OnEventResult(rejected)`：清 pending 后若有 queued 保留 preview 供 Promote；无 queued 按原逻辑回权威。
- `ResetLocal` 清空 queued；真正 offline/disabled/busy 仍丢弃 pending/queued/preview。
- `CanSendChange()` 增加 `!has_queued_commit`（pending 期间不向 provider 发临时 change；本地预览仍跟手）。
- `BeginSliderGesture`/`DiscardSliderGesture` 更新为 pending 允许、起始值取当前显示值、丢弃时恢复到 queued/pending/authority 当前应显示值（保持模型纯逻辑与测试一致）。
- `deck_v4_renderer.cpp`：
  - `OnPrimitiveEvent(Commit)` 调用 `AdoptCommitLatest`；若返回 `queued=true` 只更新视觉，不 Enqueue；否则按原路径 Enqueue。
  - 新增 `FlushQueuedCommit(V4ItemUi&, provider_id, group_id, now)`：调用 `PromoteQueuedCommit` 得到事件后 `EnqueueEvent`；若 Enqueue 失败则 `OnEventResult(op,false)` + force sync。
  - 在 `ApplyModelToGroups` 每 item `ApplySnapshot` 后、`ApplyEventResult` 后、`TickStates` 每 item 后调用 Flush。视觉在 `UpdateItemVisual` 中按最新 state 刷新。
- Hub 单 pending 槽（`V4AuthorityTracker.RequestCommit` 对 pending 抛 `pending`）不变；通过 Hook 排队保证不发送会被拒的第二笔。Provider 依次看到第一笔 ack 后的最新 commit。

## 4. 验证矩阵

1. VM 原生测试：`v4_model_tests`、`v4_control_tests`、`v4_snapshot_tests`、`v4_primitives_tests` 全部 PASS；新增断言与用例：
   - 动画 helper：固定三点 `•••`，不再有 1/2/3 相位。
   - 源码：renderer 含 `WinControlBar_V4GlobalActivity`、`WinControlBar_FooterHost`、`kActivityDotsV4`；不含 `WinControlBar_V4ActivityOverlay`；primitive 的 pending 不再 `IsEnabled(CanClick())` 等。
   - 模型：`TestSliderFlow` 更新为 pending 可再次手势；新增 `TestSliderLatestWinsPending`（+queued、多值覆盖、ack 提升、旧 ack 拖动中不打断、reject/timeout 提升、最终权威）。
2. VM 构建 Hook：`build_hook.bat x64`，记录 DLL 大小/SHA-256，部署到 `C:\Program Files\WinControlBar`，同步源码到 `C:\WCB\wcb` 备份旧 DLL。
3. 真实 GUI（复用上一轮 VM 部署状态；保留 4 草稿；Hub `--background` 正常；provider 延迟 ack 测试版）：
   - 截图 footer：任务管理器右侧黑 `•••` 无圆圈；idle 不显示。
   - 点击 Power、拖 Fan：截图确认 Power/Fan 不变灰；dragging 跟手；重复拖动（如 40→60 pending，期间再拖 80→50）最终显示 50；provider 日志显示先收到 60、后收到 50（按序）；最终 ack 落 50；指示器全程在 footer、三点静态、最终消失。
   - 像素量化：footer 指示器位置/字形/颜色；pending 时 Power 填充色与 idle 一致；Fan 滑条仍蓝；控件 bbox 不变。
4. 记录报告 `docs/reviews/v4-cc-activity-latest-wins.md`，截图 `artifacts/e2e/v6-*`，日志 `artifacts/build/v6-*`。不 git commit。

## 5. 风险与回退
- FooterHost 由 legacy footer 构建逻辑重建：需验证 `find_named("WinControlBar_FooterHost")` 有效及重建后重挂；失败则回退 FooterGrid 左下。
- 原生 Slider 在 pending 时保持启用，靠 primitive 事件守卫 + renderer 排队防重复；需真实拖动验证第二次手势捕获正常、不会产生原生异常视觉。
- 旧 ack 在拖动中到达：模型保留 preview/gesture；若出现闪回/错值，优先保证用户正在拖动的预览不被覆盖并补充测试。
- 所有改动保留旧 API 兼容（`AdoptCommit` 仍为严格立即提交），出问题可仅回退 Slider 新路径或指示器挂载。
