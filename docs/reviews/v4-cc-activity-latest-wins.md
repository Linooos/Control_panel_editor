# v4 CC 指示器 / pending 视觉 / 滑条 latest-wins 实机回归

日期：2026-12-29 20:08–21:05（guest 本地时间，Asia/Shanghai）
范围：仅改 Hook 渲染层 v4 与其 native tests；未改 Hub / 协议 / App / legacy v2；未改源码以外项目；未 git commit；未写外部信息。计划见 [`v4-cc-activity-latest-wins-plan.md`](v4-cc-activity-latest-wins-plan.md)。

## 1. 结论

| 项 | 结果 | 摘要 |
| --- | --- | --- |
| 指示器移到左下角「任务管理器」右侧；纯黑静态 `•••`，无圆圈/背景 | **PASS** | `v4_activity_mount mode=footer_host`；pending 时 footer 只多 36 px、3 个纯黑点 x1235..1248 y786..788，周围像素与 idle 完全相同；结束即隐藏 |
| 操作后 pending 不再像 offline（控件保持正常颜色） | **PASS** | pending 时 Power 按钮填充像素与 idle 完全相同 `(0,91,168)`（旧实现变为浅蓝）；Fan 滑条保持 accent 蓝 `(0,95,184)`（旧实现变灰≈131）；真实 offline/disabled 仍由原 0.5 opacity 处理 |
| 滑条 pending 期间可继续拖动，以最后一次值为准 | **PASS** | pending 中第二次拖动被接受：`v4_commit_queued desired=80`；首条 ack(60) 后 `v4_commit_promoted desired=80` 并按序发出第二条 commit(80)；UI 全过程不回弹 60，最终 provider 权威值 80；provider 依次收到 value=60 与 value=80 |
| 原生测试（VM MSVC） | **PASS** | `v4_model_tests` 505、`v4_control_tests` 512、`v4_snapshot_tests` 314、`v4_primitives_tests` 547 / 0 failures |

## 2. 代码改动（7 files）

| 文件 | 改动 |
| --- | --- |
| `src/renderer-v2/Hook/deck_v4_wait.h` | 移除 300ms 1/2/3 点 phase helper；新增固定三点常量 `kActivityDotsV4 = "•••"`（U+2022 ×3）与 `ActivityDotsTextV4()`；保留 Activity 聚合 helpers |
| `src/renderer-v2/Hook/deck_v4_renderer.cpp` | 全局指示器由 24×24 圆角 `Border`（overlay 右上）改为纯 `TextBlock`：挂到 `WinControlBar_FooterHost` 的 Children 末尾（`mode=footer_host`，Spacing4+左边距4，固定 24×24、FontSize12、Opacity 0/1、不可命中）；无 footer host 时回退 `FooterGrid` 左下（`mode=footer_left`）；主题 Light 纯黑/Dark 近白；`ActivityAttached` 检测 FooterHost 重建并重挂；去掉 phase 动画；可见期间 active 数变化也记 `v4_activity_show active=<n>`。新增 `FlushQueuedCommit()` 并在 snapshot 应用 / Tick / 事件结果后提升 queued commit；`Commit` 路径改用 `AdoptCommitLatest` 并在排队时只记 `v4_commit_queued`、不发 HTTP |
| `src/renderer-v2/Hook/deck_primitives_v4.cpp` | ① Button/StateButton/Split main+more/Trailing：视觉 `IsEnabled(...)` 改为真实可用性（`PendingAllowed()` / `MorePendingAllowed()`），pending 仅由事件处理函数的 `CanClick()/CanMainClick()/CanMoreClick()` 拦截；② Slider `IsInteractive() = PendingAllowed()`，pending 中保持原生 enabled 并且接受新手势；`FinalizeCommit` 仍产生新的 opId/gestureId 交给 renderer 排队；③ detail helper 改为 `ActivityDotsForTest()` |
| `src/renderer-v2/Hook/deck_v4_model.h` | `ItemStateV4` 新增 `has_queued_commit / queued_commit_value / queued_commit_op_id / queued_commit_gesture_id`、`HasQueuedCommit()`、`AdoptCommitLatest()`、`PromoteQueuedCommit()`；`PendingForDisplay` 含 queued；`CanSendChange` 排除 queued；更新注释 |
| `src/renderer-v2/Hook/deck_v4_model.cpp` | `ResetLocal` 清 queued；`PendingForDisplay` 含 queued；`DisplaySliderValue` 优先 `has_preview`；`ApplySnapshot` 清 pending 时保留拖动中预览 / queued 最新值；`Tick` 超时与 `OnEventResult` 拒绝同样保留拖动/queued；实现 `AdoptCommitLatest`（无主 pending/queued 立即提交；否则替换 queued 最新值与预览）与 `PromoteQueuedCommit`（槽位空闲/live snapshot pending 清除后，以当前 `state_rev` 为新 base、新 10s deadline 提升 queued 为 local pending 并返回 commit 事件） |
| `tests/native/v4_model_tests.cpp` | 新增 `TestSliderLatestWinsPending`：三连拖只保留最新 queued；旧 ack 不回弹，提升后 opId/gesture/值正确；最终 ack 落权威；旧 ack 到达时正在拖动的新手势预览/gesture 不被清；reject/timeout 提升 queued；最新值自身 reject/timeout 回权威且不重试 |
| `tests/native/v4_primitives_tests.cpp` | 固定三点断言（9 字节 U+2022×3）、移除 phase 断言；源码断言 renderer 无 overlay/无 WaitPhase/WaitMark、有 `WinControlBar_V4GlobalActivity` / `WinControlBar_FooterHost` / `ActivityDotsTextV4` / footer_host+footer_left 日志；断言 primitives 不再 `IsEnabled(CanClick())` 等、有 `PendingAllowed()` 视觉启用 |

## 3. VM 构建与原生测试

- 同步文件到 `C:\WCB\wcb`；`v4run-native.ps1`（MSVC x64 cl 20.29）通过：`ALL_NATIVE_TESTS_OK`，exit=0。
  - `v4_model_tests: PASS (505 checks)`（原 437 + 新用例）
  - `v4_control_tests: PASS (512 checks)`；`v4_snapshot_tests: PASS (314 checks)`
  - `v4_primitives_tests: 547 checks, 0 failures`
  - 日志：`artifacts/build/v6-native-tests-run2.log`（首次 `v6-native-tests-run.log` 仅因测试未 include `deck_v4_wait.h` 编译失败，补 include 后通过）
- Hook 构建：guest `src\renderer-v2\Hook\build_hook.bat x64` exit=0（仅既有 WinRT SDK `GetCurrentTime` C4002 警告）：
  - `WinControlBar.Hook.dll` **1,289,216 B**，SHA-256 **`896CFDEFC609869C2EACCFA99CC3D182F0FAB02E502DE8FF53BA1372EA166746`**；日志 `artifacts/build/v6-hook-build.log`。
  - 已备份旧 Hook 到 `C:\WCB\v6-backup\WinControlBar.Hook.a28f.dll`（`A28FC684…CC0651`）；新 DLL 已安装到 `C:\Program Files\WinControlBar` 并复算哈希一致（`artifacts/build/v6-deploy-restart.txt`）。
- 注：启动时 VM 上已有其他测试留下的部署状态；已备份 `C:\WCB\v6-backup\deployments.pre-v6.json`、`hub.pre-v6.json`，停用旧 `wifi_preview` 并为本次回归部署 `v6_latestwins`（provider `s1s2.demo`，groups `power_preview`+`fan_preview`，初始 power.checked=true / duty.value=40）。新 Hook 注入 ShellHost 后正常 Hub `--background`，`legacy=false`、`hook.injected=true`、`v4_rows_mounted sections=1 groups=2 items=7`、`v4_activity_mount mode=footer_host`。

## 4. 真实 GUI 验证

屏幕 1476×874 @96 DPI Light；CC 面板 x1105..1462，底部 y826；延迟 ack 测试 provider `C:\WCB\e2e_provider_delayed.py` 运行于 `pythonw`（PID 1524，`ACK_DELAY=4.5s`；结束后恢复原 `C:\WCB\e2e_provider.py` PID 1368）。真实鼠标输入用 vmtools `vm_mouse_click` / `vm_mouse_move` / `vm_mouse_drag`。

### 4.1 指示器位置/形态与 pending 按钮不灰

- 截图：idle [`v6-00-cc-idle.png`](../../artifacts/e2e/v6-00-cc-idle.png)、单 pending [`v6-01-single-pending-footer.png`](../../artifacts/e2e/v6-01-single-pending-footer.png)、[`v6-02-single-pending-footer-b.png`](../../artifacts/e2e/v6-02-single-pending-footer-b.png)、ack 后 [`v6-03-after-power-ack.png`](../../artifacts/e2e/v6-03-after-power-ack.png)；放大审阅的 footer 见分析记录。
- idle 时 footer 无任何新增像素。真实点击 Power（1406,626）后 pending 期间：
  - footer 仅 `x1235..1248, y786..788` 多出 36 px（与 idle 差分）；形态为 3 个点（每点约 3×3 px，`minor antialias`），最小 RGB `(0,0,0)`，周围背景像素与 idle 完全相同（如 1232,786 = (218,218,218) 同 idle），**无圆、无边框、无底色、无蓝色**。
  - 位置在「任务管理器」文字右侧（任务管理器图标+文字约 x1128..1225，点在 x1235..1248，约 10px 间隔），垂直居中于 footer 行（y786..788 位于 Task Manager 文字中线附近）。
- Power 按钮填充采样 `(1375,620)` / `(1375,632)` / `(1400,616)`：idle `(0,91,168)`；pending `(0,91,168)` **完全相同**（旧实现为 `(78,141,193)` 浅蓝）；ack 后权威 checked=false 落地为 `(0,103,192)`。
- Hook 日志：`20:41:13.233 v4_event_queued type=toggle … power opId=o1690xdd0b38:1` → `v4_pending_begin` → `20:41:13.339 v4_activity_show active=1` → `16.603 seq5 pending=0` → `16.763 v4_pending_end` → `v4_activity_hide`。日志 `artifacts/build/v6-hook-power.txt`、`v6-hook-latestwins.txt`。

### 4.2 滑条 pending 中继续拖动 → latest-wins（真实两次拖动）

测试时 Fan 初始 value=40（thumb 中心 x≈1263.5,y672）。使用 4.5s 延迟 provider，使第一个 commit ack 前有充分时间继续拖动。

1. 第一次 `vm_mouse_drag(1264,672 → 1287,672, 450ms)` → 预览 value=60，松手发 `commit=60`（opId `…:2`）。
2. 未等 ack，立即第二次 `vm_mouse_drag(1285,672 → 1306,672, 450ms)` → 预览 value=80，松手进入 queued（opId `…:3`），不立即发 Hub。
3. 首条 ack（provider 回 60）后：Hook 保持显示 80，自动提升并发送 queued commit 80；第二次 ack（80）后落定。

**Hook/Provider 日志**（`artifacts/build/v6-hook-latestwins.txt`、`v6-provider-latestwins.jsonl`、`v6-latestwins-logs.txt`）：

| 时间 (guest) | 来源 | 事件 |
| --- | --- | --- |
| 20:43:46.174 | provider | 收到第一段预览 `change=50`（中间预览） |
| 20:43:46.425 | Hook | `v4_event_queued type=commit … opId=…:2`；`v4_pending_begin item=fan_preview.duty type=commit opId=…:2` |
| 20:43:46.519 | Hook | `v4_activity_show active=1` |
| 20:43:46.551 | Hook | `v4_snapshot_seq seq=6 … pending=1` |
| 20:43:46.442→51.023 | provider | 收到 commit op2 **value=60**（delaySec=4.5）→ `patch_result … acked=true stateRev=2 snapshotSeq=7 delayActualMs=4581` |
| **20:43:47.211** | Hook | **`v4_commit_queued item=fan_preview.duty desired=80.000000 opId=…:3`**（第二次拖动在首条 pending 中完成，未发 HTTP） |
| 20:43:51.130 | Hook | `v4_snapshot_seq seq=7 … pending=0` |
| **20:43:51.289** | Hook | **`v4_commit_promoted item=fan_preview.duty desired=80.000000`** → `v4_event_queued type=commit … opId=…:3` |
| 20:43:51.539 | Hook | `v4_snapshot_seq seq=8 … pending=1`（最新 commit 在途） |
| 20:43:51.355→55.978 | provider | 收到 commit op3 **value=80** → `patch_result … acked=true stateRev=3 snapshotSeq=9 delayActualMs=4617` |
| 20:43:56.195 | Hook | `v4_snapshot_seq seq=9 … pending=0` |
| 20:43:56.211 | Hook | `v4_pending_end item=fan_preview.duty`；`v4_activity_hide` |

最终快照：`fan_preview.duty stateRev=3 value=80 ackOpId=…:3`；`power_preview.power stateRev=2 checked=false ackOpId=…:1`。`v4_activity_show` 只在 46.519 出现一次、`hide` 只在 56.211 一次——中途首条 ack/提升不闪烁、不隐藏。

**像素与截图证据**（`artifacts/e2e/v6-04-before-fan.png` … `v6-09-after-all-ack-80.png`）：

| 截图 | 阶段 | Fan thumb 中心 x（蓝像素检测） | 滑条采样颜色 `(x=1240,y=672)` | footer 黑点差分 | 说明 |
| --- | --- | ---: | --- | --- | --- |
| v6-04-before-fan | idle 40% | 1263.5 | `(0,95,184)` 蓝 | 0 | 基线 |
| v6-05-drag1-pending-60 | 第一条 pending（60） | 1284.8 | `(0,95,184)` **仍蓝** | 36 px x1235..1248,y786..788 | 不再出现旧版灰色 `≈131` |
| v6-06-after-drag2-queued-80 | pending 中第二次拖动后（80 queued） | 1305.8 | `(0,95,184)` 蓝 | 36 px 同位置 | 预览跟手到 80，仍可拖 |
| v6-07-queued-80-b | 仍在首条 pending | — | 蓝 | 36 px | 等待中 |
| v6-08-after-first-ack-still-80 | 首条 ack/提升后、二次 ack 前 | 1305.5 | `(0,95,184)` 蓝 | 36 px 同位置 | **未回弹到 60**，仍显示 80；指示器持续 |
| v6-09-after-all-ack-80 | 最终 ack 后 | 1305.5 | `(0,95,184)` 蓝 | 0 | 权威 80，指示器消失 |

- v6-01 与 idle 的差异除 footer 36 px 外，只有 y315..374 原生首个 tile 焦点环（真实点击按钮后焦点环转移，既有原生行为）以及任务栏时钟等系统区域；两行 v4 控件除 Power 的权威 checked 变化外无几何变化，pending 时 Power 像素完全不变。
- 先前旧实现（v5 回归）Power pending 填充变浅蓝、Fan pending 变灰；本候选均已消失。

## 5. 最终 guest 稳定状态

- 正常 Hub PID **624** `--background`（`legacyProviderPublish=false`，`hook.injected=true targetPid=5776`，`bridge.hookConnected=true`），安装的 Hook 为 `896CFDEF…166746`（1,289,216 B）。
- 原测试 provider `pythonw.exe` PID **1368** 运行 `C:\WCB\e2e_provider.py`（无控制台），`s1s2.demo online=true registered=true`。
- App PID **3560** 正常运行（`WinControlBar`），CC 已打开；v4 rows 活跃（Power/Fan 行，`v6_latestwins@rev2` 已重置为 power.checked=true / duty=40 的初始态，便于继续使用）。
- 测试期间部署状态改动（`wifi_preview` 被 retire、新增 `v6_latestwins@rev2`）前备份在 `C:\WCB\v6-backup\`；最终 active=`v6_latestwins@rev2`（provider `s1s2.demo`，groups `power_preview+fan_preview`）。最终截图 [`v6-10-final-state-app-cc.png`](../../artifacts/e2e/v6-10-final-state-app-cc.png)，状态日志 `artifacts/build/v6-final-state.txt`、`v6-final-restore.txt`。
- 临时 provider 延迟脚本（4.5s）留在 `C:\WCB\e2e_provider_delayed.py` 供复现；`C:\WCB\v6-backup` 含旧 Hook/旧部署/旧 hub 备份。无残留可见终端；宿主未改系统设置。

## 6. 证据索引

- 截图 `artifacts/e2e/v6-00…v6-10`：
  - [idle](../../artifacts/e2e/v6-00-cc-idle.png)、[单 pending + footer 三点](../../artifacts/e2e/v6-01-single-pending-footer.png)、[pending b](../../artifacts/e2e/v6-02-single-pending-footer-b.png)、[Power ack 后](../../artifacts/e2e/v6-03-after-power-ack.png)
  - [拖动前](../../artifacts/e2e/v6-04-before-fan.png)、[第一次拖动 pending60](../../artifacts/e2e/v6-05-drag1-pending-60.png)、[第二次拖动 queued80](../../artifacts/e2e/v6-06-after-drag2-queued-80.png)、[queued b](../../artifacts/e2e/v6-07-queued-80-b.png)、[首条 ack 后仍 80](../../artifacts/e2e/v6-08-after-first-ack-still-80.png)、[最终 ack 80](../../artifacts/e2e/v6-09-after-all-ack-80.png)、[最终 App+CC](../../artifacts/e2e/v6-10-final-state-app-cc.png)
- 日志 `artifacts/build/`：`v6-native-tests-run.log`、`v6-native-tests-run2.log`、`v6-hook-build.log`、`v6-deploy-restart.txt`、`v6-state-reset.txt`、`v6-hook-open.txt`、`v6-hook-power.txt`、`v6-provider-restart.txt`、`v6-hook-latestwins.txt`、`v6-provider-latestwins.jsonl`、`v6-latestwins-logs.txt`、`v6-final-restore.txt`、`v6-final-state.txt`
- 代码/测试 diff：见 `git diff`（未提交）；计划与状态：[`v4-cc-activity-latest-wins-plan.md`](v4-cc-activity-latest-wins-plan.md)

## 7. 限制与说明

- 仅 Light 实机验证；Dark 主题按代码用近白前景（`#F3F3F3`）保证可读，未在 Dark 实机截图。
- 按讨论确认：连续多次（>2）拖动时中间值合并，provider 只会按序看到已发出的第一笔与最终最新值；两笔场景（本次实机）两笔都会发给 provider。provider 仍可能先执行旧值，随后被最新值覆盖；最终以最新 commit 的权威 ack 为准。
- 鼠标快速拖动时 `change` 预览事件仍按既有 40ms 节流发送（pending 期间 renderer 不发 change）；不影响 commit 顺序与最终值。
- 本候选只装入 guest VM；宿主源码已改但未 commit，等待 lead 统一发布/打包。

## 8. Lead 发布收尾

上述候选已复制为 `artifacts/build/WinControlBar.Hook-v4-p5-1.dll`（SHA-256 `896CFDEFC609869C2EACCFA99CC3D182F0FAB02E502DE8FF53BA1372EA166746`，1,289,216 B），由源码提交 `462b9de59f436de78934160a7ec64ab6fb4ae37f` 纳入最终干净重建。最终 `.runtime/release-v4.zip` 为 67,698,665 B，SHA-256 `1F6A49D149F5BB59E0BF702E57859ABA43B1C425AB4D6AB4F4FFDA06CD199945`；verify 169 PASS、smoke 127 PASS。最终哈希/清单见 [RELEASE-v4.md](../RELEASE-v4.md)、[RELEASE-CHECKLIST-v4.md](../RELEASE-CHECKLIST-v4.md) 与 [TEST-REPORT-v4.md](../TEST-REPORT-v4.md)。
