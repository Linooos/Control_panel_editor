# V4 P3 — 滑条拖拽 / 键盘步进实机验证与修复

日期：2026-12-28（Asia/Shanghai）
范围：仅 Hook 渲染层（`deck_primitives_v4.*`、`deck_v4_renderer.*`）、原生纯逻辑测试及实机证据；未改 App / Python Hub / SDK / 其它 docs。

## 1. 结论

| 项 | 结果 |
| --- | --- |
| 基线 `09D166AD…DC9BD`（1,254,400 bytes）真实鼠标拖动 | **失败（产品 bug）**：provider 只收到 `change`（65→100），无 `commit`；拇指/数值停在本地预览。轨道点击同样只有 `change 5.0`，无 `commit`。 |
| 修复后最终 DLL | **通过**：真实物理拖拽（右、左各一次）、轨道点击、键盘 Right 步进、Run 按钮、电源 toggle 均产生预期 provider 事件与 ack；Hook `pending_begin → snapshot → pending_end` 完整。 |
| 最终源码/二进制 | 4 个源码文件修改；Hook 重编译 1,255,936 bytes，SHA-256 `49EB17580829BFF908A7B7E7248C32C2848A9A1ACD86BB6420F4EE3B3B60E9C2`。 |
| 原生测试（guest MSVC） | **通过**：model 374 / layout 2658 / control 512 / snapshot 314 / primitives 512（原 494，新增 18 checks），`ALL_NATIVE_TESTS_OK`。 |
| 未测/限制 | 见 §8（失焦/取消的实机注入、触屏/笔、第二滑条实机拖拽、pending 超时矩阵等未在本次重跑）。 |

归档：

- `artifacts/build/WinControlBar.Hook-v4-p3-drag.dll`（1,255,936 bytes，SHA-256 `49EB17580829BFF908A7B7E7248C32C2848A9A1ACD86BB6420F4EE3B3B60E9C2`）
- `artifacts/build/v4-hook-msvc-drag.log`
- `artifacts/build/v4-hook-native-tests-msvc-drag.log`
- `artifacts/e2e/v4-drag-*`（截图、Hook 日志、provider 事件，见 §6）

## 2. 环境与输入方法

- VM：`WCB-Eval-v2-20261226`（`vmrun list` 为 running；guest `pc` 交互会话 1）。
- 控制/取证通道：vmtools 1.3.1 CLI（`.runtime/vmtools/client.json`，证书固定）。guest 凭据未写入任何日志或文件。
- 输入注入：**vmtools 的 `vm_mouse_drag` / `vm_mouse_click` / `vm_press_key`**（guest 代理用 Windows `SendInput` 绝对坐标）。显示器 0，物理像素 1476×874；录屏截图同分辨率（`vm_screenshot`）。未使用 `SetCursorPos`/`mouse_event` 旧脚本。
- 坐标（打开真实控制中心后；App 内的右侧预览不是目标）：
  - App 首页「打开控制中心」按钮：`(523, 378)`
  - Control Center 浮层内 Deck：Duty 滑条行 `y=507`，轨道约 `x=1220..1310`；60% 拇指中心 `(1272, 507)`，100% 约 `x=1300`，5% 约 `x=1225`。
  - Level 滑条行约 `y=541`（本次未单独实机拖拽）。
  - Run 按钮 `(1314, 584)`；电源 toggle `(1407, 544)`；Details `(1415, 674)`（未点）。
- 复现步骤：重启 guest `WinControlBar.exe`（由 VmAgent 的交互会话 PowerShell `Start-Process` 启动，窗口正常出现在 session 1 桌面）→ 点「打开控制中心」→ 等 `hook.log` 出现 `v4_rows_mounted groups=5 items=19`（首帧约需数秒）→ 注入拖拽/点击/按键 → 读取 guest `C:\Users\pc\AppData\Local\WinControlBar\hook.log` 与 `C:\WCB\logs\v4-s1s2-provider-events.jsonl`。

> 备注：此前 `(1272,507)->(1298,507)` 的 `SetCursorPos + mouse_event` 未产生事件，是因为旧脚本的输入/时序与 Hook 无关紧要——用 `vm_mouse_drag`（SendInput）在**未修改的 09D** 上可复现同样的“有 change、无 commit”，因此问题确定在 Hook 侧，不是坐标或注入脚本。

## 3. 根因（基线 09D 的临时诊断，已移除）

在未改逻辑的源码上仅加入文件日志（`C:\WCB\logs\v4-drag-diag.log`，临时文件，最终源码中已删除；以下为当次实测原文摘录）：

```text
[1737] ValueChanged item=duty raw=65.000 syncing=0 valid=1 dragging=0 down=0 dirty=0 interactive=1 preview=0 pv=0.000 leftDown=1
[1737] BeginGesture item=duty pointer=0 start=60.000000 gid=g13c4x3dc48f:1
[1861] ValueChanged item=duty raw=70.000 ... dragging=1 down=0 dirty=1 ... leftDown=1
...
[2566] ValueChanged item=duty raw=100.000 ... dragging=1 down=0 dirty=1 ... leftDown=0
[2568] PointerCaptureLost enter item=duty dragging=1 down=0 dirty=1
[2568] PointerCaptureLost decide item=duty stillInContact=0 leftDown=0 decision=Ignore
```

- **`PointerPressed` / `PointerReleased` 根本没有打印**：这两个事件被原生 `Slider`（内部 Thumb/Track）的类处理器消费并标记 handled，直接挂在 `m_slider.PointerPressed(...)` / `PointerReleased(...)` 的处理器在 ShellHost 中不会触发。
- 第一次 `ValueChanged` 时 `m_dragging==false`，`OnValueChanged` 调用 `BeginGesture(false, …)`，手势被当成“键盘式”（`pointer_down=0`）。
- 释放时 `PointerCaptureLost` **确实到达**（`stillInContact=0`），但 `DecideCaptureLost(true, false, false, true, true)` 因 `pointer_down==0` 返回 `Ignore` → 永不 `FinalizeCommit`，所以只有 `change` 没有 `commit`，预览卡在 100。
- 轨道点击同因：`ValueChanged raw=5.0` 时物理左键已抬起（`leftDown=0`）→ 归为键盘式 → 随后 `PointerCaptureLost decision=Ignore` → provider 只有 `change 5.0`，无 `commit`。
- 对照：`KeyUp` 直接订阅**能**触发。在卡住的拖拽预览后按 Left，日志显示 `KeyUp → FinalizeCommit emit q=100`，provider 立即收到 `commit 100`、`acked_commit acked=true`，Hook `v4_pending_begin → v4_pending_end`。说明事件上报/桥/ack 链路本身正常。
- 另外发现：Duty 声明 `step=5`，但原生 `Slider` 方向键按 `RangeBase::SmallChange`（默认 1.0）步进（实测 `raw=99`），再被量化回 100/原位 → 键盘步进无效。需要把 `SmallChange/LargeChange` 设为声明步长。

### 尝试过但不可行的路线

- `AddHandler(UIElement::PointerPressedEvent(), handler, handledEventsToo=true)`：
  - `handler.as<IInspectable>()` → `E_NOINTERFACE (0x80004002)`。C++/WinRT delegate 只实现 `IUnknown/IDelegate`，不实现 `IInspectable`。
  - 用 `detach_abi` 把裸 delegate 指针包成 `IInspectable` 再 `AddHandler` → `E_INVALIDARG (0x80070057)`（"参数错误"），ShellHost/原生 Slider 不接受该 handler。
  - 两次都是临时构建实测；最终源码不包含 AddHandler 或回退日志。

## 4. 修复内容

| 文件 | 修改 |
| --- | --- |
| `src/renderer-v2/Hook/deck_primitives_v4.cpp` | ① 新增 `PhysicalLeftDown()`（`GetAsyncKeyState(VK_LBUTTON)`，`#pragma comment(lib,"user32.lib")`）。首次 `ValueChanged` 且无手势时用 `SliderGesturePointerFromButton(PhysicalLeftDown())` 决定 `pointer_down`：拖拽起始时按键为下 → `pointer_down=1`，且在整个手势期间保持为真（最后一个 `ValueChanged` 可能在按键抬起后才派发）。<br>② `DecideCaptureLost` 新表：`!dragging → Ignore`；`still_in_contact → pointer_down ? Restore : Ignore`；`!still_in_contact → (dirty && interactive) ? Commit : Restore`。即指针已离开时，若手势脏且可交互则提交——既覆盖正常拖拽释放，也覆盖轨道点击在释放瞬间才产生 `ValueChanged`（起始被误归为键盘式）的场景；纯键盘手势不拥有指针捕获，不会收到该事件。<br>③ 键盘步长：`ApplyRangeAndSync()` 内设置 `SmallChange/LargeChange = SliderKeyboardStep(step)`（非法/非正回退 1.0）。<br>④ `SliderVisual::on_tick()` 兜底：`dragging && pointer_down && !PhysicalLeftDown()` 时调用 `OnPointerReleased()`（提交或恢复），防止某路径缺失 `PointerCaptureLost`。键盘手势不在 tick 中提交。<br>⑤ 保留原有 `PointerPressed/PointerReleased/PointerCaptureLost/PointerCanceled/KeyUp/LostFocus/ValueChanged` 直接订阅（在会正常冒泡的宿主上仍有效；状态机幂等）。 |
| `src/renderer-v2/Hook/deck_primitives_v4.h` | `PrimitiveVisual` 新增 `virtual void on_tick() {}`（默认 no-op）。 |
| `src/renderer-v2/Hook/deck_v4_renderer.cpp` | `OnTick()` 在 `UpdateAllVisuals` 后遍历所有 item 的 visual 调用 `on_tick()`（try/catch 隔离）。 |
| `tests/native/v4_primitives_tests.cpp` | 更新 capture-lost 决策表（含 `(true,false,false,true,true)==Commit`、`(true,false,true,true,true)==Ignore` 等）；新增 `TestKeyboardStepHelpers()`（步长合法/回退 + 量化后确实移动一个 step）。primitives：494 → **512 checks**。 |

未修改 `deck_v4_model.*`、`deck_control_v4.*`、`deck_snapshot_v4.*`、`hook_tap.cpp`、App/Hub/SDK 或其它 docs。无 git commit。

## 5. 构建与测试（guest MSVC）

- 上传 4 个源码文件到 `C:\WCB\wcb\...`（与宿主修改后文件 SHA-256 一致），执行 `C:\WCB\build_s1s2.cmd` 与 `C:\WCB\test_s1s2.cmd`。
- 构建：`BUILD_EXIT=0`；`DLL_LEN=1255936`；`DLL_SHA256=49EB17580829BFF908A7B7E7248C32C2848A9A1ACD86BB6420F4EE3B3B60E9C2`；日志仅有一条既有的 cppwinrt 头 `C4002` 警告。
- 原生测试（`artifacts/build/v4-hook-native-tests-msvc-drag.log`）：
  - `v4_model_tests: PASS (374 checks)`
  - `v2_layout_tests: PASS: 2658 checks, 0 failure(s)`
  - `v4_control_tests: PASS (512 checks)`
  - `v4_snapshot_tests: PASS (314 checks)`
  - `v4_primitives_tests: 512 checks, 0 failures`
  - `ALL_NATIVE_TESTS_OK` / `TESTS_FAIL=0`

## 6. 实机验证（最终 DLL `49EB…E9C2`）

证据文件：

| 文件 | 内容 |
| --- | --- |
| `artifacts/e2e/v4-drag-00-baseline-09d-after-drag.png` | 修复前 09D：拖拽后本地显示 100%、provider 仍 60（无 commit） |
| `artifacts/e2e/v4-drag-00-baseline-09d-after-trackclick.png` | 修复前 09D：轨道点击后本地显示 5%、provider 仍 60（无 commit） |
| `artifacts/e2e/v4-drag-01-open.png` | 打开 Control Center，Duty 60%，Rows 已挂载 |
| `artifacts/e2e/v4-drag-02-after-drag-right.png` | 右拖后 Duty 100%，无卡住 spinner |
| `artifacts/e2e/v4-drag-03-after-drag-left.png` | 左拖后 Duty 40% |
| `artifacts/e2e/v4-drag-04-after-trackclick.png` | 轨道点击后 Duty 5% |
| `artifacts/e2e/v4-drag-05-after-keyboard.png` | 键盘 Right 后 Duty 10%，数值文本更新 |
| `artifacts/e2e/v4-drag-06-after-buttons.png` | Run 点击、电源 toggle 打开后的界面 |
| `artifacts/e2e/v4-drag-hook.log` | 本次完整 Hook 日志（47 行，含新 ShellHost 挂载与每次 pending） |
| `artifacts/e2e/v4-drag-provider-events.jsonl` | 本次 provider 日志（含启动/发布/envelope/ack/轮询错误） |

### 6.1 逐项结果

| # | 操作（vmtools SendInput） | provider 事件摘要 | Hook 日志摘要 | 结果 |
| --- | --- | --- | --- | --- |
| 1 | **真实拇指右拖**：`vm_mouse_drag (1272,507)→(1300,507), 900ms, 14 steps, left`（60%→100%） | `envelope seq1-7 type=change duty 65,70,75,80,85,90,95`；`seq9 commit 100.0 opId=o78cx47525c:1`；`acked_commit op ...:1 value=100.0 acked=true` | `19:14:33.772 v4_event_queued type=commit … opId=o78cx47525c:1`；`v4_pending_begin item=fan.duty type=commit`；`19:14:34.150 v4_snapshot_seq seq=8 groups=5 items=19 pending=0`；`19:14:34.260 v4_pending_end item=fan.duty` | **通过** |
| 2 | **反向拇指左拖**：`(1300,507)→(1256,507), 900ms, 14 steps`（100%→40%） | `seq10-20 change 95,90,85,80,75,70,65,60,55,50,45`；`seq22 commit 40.0 op ...:2`；`acked_commit ...:2 value=40.0 acked=true` | `19:14:49.719 queued type=commit ...:2 → pending_begin → snapshot seq=10 pending=0 → pending_end` | **通过** |
| 3 | **轨道点击**：`vm_mouse_click (1230,507)`（→5%） | `seq24 commit 5.0 op ...:3`；`acked_commit ...:3 value=5.0 acked=true`（该次 change 5.0 与 commit 被 outbox latest-wins 合并，provider 只见 commit 5.0） | `19:15:04.756 queued commit ...:3 → pending_begin → snapshot seq=11 pending=1 → seq=12 pending=0 → pending_end` | **通过** |
| 4 | **键盘步进**：先点击当前拇指 `(1225,507)` 给焦点，再 `vm_press_key Right`（5%→10%） | `seq26 commit 10.0 op ...:4`；`acked_commit ...:4 value=10.0 acked=true` | `19:15:21.169 queued commit ...:4 → pending_begin → snapshot seq=14 pending=0 → pending_end` | **通过（单步）**；连续第二次 Right 在 pending 窗口内发送，此时滑条按设计 `IsEnabled(false)` 并失焦，未送达；见 §8 |
| 5 | **Run 按钮回归**：`vm_mouse_click (1314,584)` | `seq27 click action.run op ...:5`；`ephemeral click` | `v4_event_queued type=click ... → v4_event_result accepted=1 ...:5 → v4_pending_end` | **通过** |
| 6 | **电源 toggle 回归**：`vm_mouse_click (1407,544)` | `seq28 toggle fanstate.power value=true op ...:6`；`acked_toggle ...:6 value=true acked=true` | `queued toggle ... → pending_begin → snapshot seq=16 pending=0 → pending_end` | **通过** |

说明：Hook 的提交/ack 流程在 #1/#2 中 ack 快于首个 snapshot，因此 `v4_snapshot_seq` 直接显示 `pending=0`（`pending_begin`/`pending_end` 仍完整）；#3 捕获到了 `pending=1 → pending=0` 中间快照。provider 侧 send/commit 仅保留每个 envelope 最新槽位，最终 `change 100`（#1）与 `change 5`（#3）分别被紧随的 `commit` 覆盖，故 seq 出现跳号，属预期 latest-wins 行为，不是事件丢失故障。

### 6.2 修复前的对照（09D，同输入）

- `vm_mouse_drag (1272,507)→(1300,507), 900ms, 14 steps` → provider `seq1-8 change 65,70,75,80,85,90,95,100`，**无 commit、无 ack**；截图 `artifacts/e2e/v4-drag-00-baseline-09d-after-drag.png` 显示 100% 但 provider 状态仍 60。
- `vm_mouse_click (1230,507)` → provider `seq9 change 5.0`，**无 commit**；截图 `artifacts/e2e/v4-drag-00-baseline-09d-after-trackclick.png` 显示 5% 但 provider 仍 60。
- 这两次之后在旧构建上按 Left → `KeyUp → FinalizeCommit q=100`，provider `commit 100 acked=true`，证明链路正常（仅手势释放路径坏）。

## 7. 修改前后关键行为对比

| 场景 | 09D 基线 | 最终 DLL |
| --- | --- | --- |
| 真实拖拽释放 | change 有、commit 无、预览卡住 | change 序列 + commit + ack + pending 正常清理 |
| 轨道点击 | change 有、commit 无 | commit（数值被量化到 step）+ ack |
| 键盘 Right/Left | KeyUp 能 commit，但原生步长 1 被量化回原位（在步点上无变化） | 步长 = 声明 step（5），5%→10% commit + ack |
| 指针释放时按键已抬起的末尾 ValueChanged | 手势 `pointer_down` 永远 false | 首次变化时按键为下 → `pointer_down` 保持 true；或按键已抬但 capture-lost 到达 → `Commit` |
| 按钮/ toggle | 正常 | 回归通过（Run click accepted、power toggle ack） |

## 8. 未测 / 限制 / 风险

- **未实机覆盖**：
  - 键盘手势进行中的失焦/取消不伪造 commit（`OnLostFocus → RestoreDisplayAfterGesture`、`PointerCanceled`、按住指针期间强制 capture 丢失 → `Restore`）仅由代码路径与纯逻辑 `DecideCaptureLost` 表覆盖，本次未做真实 alt-tab/锁屏注入。
  - 第二滑条（Level，`step=1`，y≈541）及 Level 滑条的键盘操作未单独实机重跑；与 Duty 共用同一 `SliderVisual` 和相同挂载路径。
  - 触屏/笔、多指针、右键、左键交换、HiDPI 其它缩放、暗色主题未测。
  - pending 超时/拒绝/`drop_ack`/`ack_delay` 的完整矩阵本次未重跑（本次未修改 model/pending 逻辑；s1s2 既有测试与日志仍保留）。
- **已知行为**：
  - 提交 pending 期间滑条 `IsEnabled(false)`（既有设计，用于防重复手势），焦点会丢失；因此**连续快速按键**中落在 pending 窗口内的后续键不会生效（本次第二次 Right 即如此），需等 ack（约 0.2–0.4s）后重新聚焦。若产品要求连按累积，需要另行修改 pending 策略（超出本次范围）。
  - 拖拽起始识别依赖 `GetAsyncKeyState(VK_LBUTTON)`（物理左键）；极端情况下若用户在按住滑条外某键/多鼠标时按方向键，可能把键盘手势误判为指针手势；正常鼠标操作与本次所有实测路径不受影响。
  - 极快的轻点若既没有在按键期间产生 `ValueChanged`，也没有 `PointerCaptureLost`，则不会提交（不会伪造值）；正常轨道点击已实测有 capture-lost 并提交。
- **未归档的临时物**：临时诊断日志 `C:\WCB\logs\v4-drag-diag.log` 及临时构建 DLL 均已被最终部署覆盖/删除；最终源码不含诊断代码（`DragDiag`/`chrono` 检索 0 命中）。

## 9. 结束时 guest 状态（可继续使用）

- VM：`WCB-Eval-v2-20261226` running；显示会话 1 已登录；Control Center 打开并显示 v4 deck。
- 进程：`WinControlBar.exe` PID 3468（Session 1，窗口 WinControlBar）、`ShellHost.exe` PID 1932、Hub `python` PID 3772（`-m deckhub2 --state-dir C:\WCB\v4hubstate --catalog-file C:\WCB\app\renderer\catalog.json`）、demo provider `python` PID 4188（`C:\WCB\wcb\artifacts\v4_demo_s1s2.py --lang zh`）。
- 已部署 Hook：`C:\Program Files\WinControlBar\WinControlBar.Hook.dll` = **1,255,936 bytes / SHA-256 `49EB17580829BFF908A7B7E7248C32C2848A9A1ACD86BB6420F4EE3B3B60E9C2`**。
- Guest 源码：`C:\WCB\wcb\src\renderer-v2\Hook\deck_primitives_v4.{cpp,h}`、`deck_v4_renderer.cpp`、`C:\WCB\wcb\tests\native\v4_primitives_tests.cpp` 已与宿主修改后文件一致（`deck_primitives_v4.cpp` SHA-256 `074608ADC1C33C586A284F01BEBAF4AA37F2F5394FE0BBD35B91F43B3DD5DCC9`）。
- Demo 当前状态：Duty=10%，Power=on，Level=4，WiFi=true。Guest 日志：`C:\WCB\logs\v4-s1s2-provider-events.jsonl`、`C:\Users\pc\AppData\Local\WinControlBar\hook.log`。

## 10. 后续：legacy custom tile Light 主题修复（最终 Hook 已替换）

后续针对 `custom:lock` / `custom:screenshot` 在 Light Control Center 发灰的问题，修复了 `hook_tap.cpp` 的自定义动作叠层配色并新增 `deck_custom_tile_theme.h`。滑块拖拽/键盘修复代码未回退，仍包含在最终 Hook 中。详见 `docs/reviews/v4-p3-theme.md`。

- 最终 Hook：`artifacts/build/WinControlBar.Hook-v4-p3-theme.dll`，**1,260,032 bytes / SHA-256 `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E`**（已部署到 guest；本文 §6 的 49EB 证据仍对应当次拖拽构建，项 1–6 的拖拽/键盘逻辑在最终二进制中保留）。
- 最终原生测试：model 374 / layout 2658 / control 512 / snapshot 314 / primitives **531**，`ALL_NATIVE_TESTS_OK`。
- 最终 guest 状态与 Light→Dark→Light 证据见 `docs/reviews/v4-p3-theme.md` §7。
