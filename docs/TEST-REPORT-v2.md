# Renderer v2 执行状态与测试报告

日期：2026-12-26  
计划：`docs/PLAN-v2.md` DRAFT-2 + round2 gate clarification（commit `ad9f662`）

## 1. 评审

- 首轮三路独立评审：`docs/reviews/v2-arch.md`、`v2-renderer.md`、`v2-qa.md`。
- DRAFT-2 修订后二轮签收：`v2-arch-round2.md`、`v2-renderer-round2.md`、`v2-qa-round2.md`。
- 结论：计划层面 **APPROVED WITH IMPLEMENTATION / G0 GATES**；没有剩余计划级 blocker。
- 明确保留的硬门：真实运行树/原生样式 G0、相关源码可编译、VM 实机几何与交互证据。计划批准不等于这些门已通过。

## 2. 已实现并验证的 Host 侧

### `src/deckhub2`（新独立 v2 后端）

- Catalog 启动时一次读取、原始字节 SHA-256、128 KiB、严格 UTF-8/JSON、catalog 只收窄编译期 kernel 能力；失败整份拒绝，`catalogAvailable:false` 且动态发布/state 503，不热重载。
- v2 rows（`inline-slider` 固定模板 / `flex-left` 有界组合）、原语 `icon.lead`/`slider.main`/`text.detail`/`button.icon`、tiles `action`/`toggle`/`toggle-split`。
- lease/epoch/layoutRev/stateRev fencing、manifest-only 与可 patch 字段分离、配额/限流。
- 滑块每 `(provider,row,slot)` latest-wins；`click/more` 每槽独立 FIFO 16、全局 pending 256、Hub seq 排序、无值事件不伪造值。
- proto2 bridge hello 携带 schema/version/hash；失配结构化 reject 且不替换 active；首帧快照身份再次校验。
- 只读 `/v2/catalog`；Provider/SDK 无 catalog 修改入口。

验证命令与结果：

```text
PYTHONPATH=src;src/sdk python -m unittest tests.test_v2_hub -q
Ran 45 tests in 2.226s — OK
```

日志：[test-v2-hub.log](../artifacts/test-v2-hub.log)。

### `wcb.v2`（新 SDK，legacy `wcb` 未改）

- `Row.fixed/flex`、`Icon/Slider/Button/Text/Tile`、`Hub.discover/api2/只读catalog`、Provider 发布/心跳/长轮询/state/retire/close。
- 发送与 Hub 冻结 wire 一致：row item `{slot,primitive,props,length?}`，tiles 直接数组；patch 按 row/slot 与 tile active。
- 事件逐条派发不合并；离散点击无 value；无非授权 catalog 写 API。

```text
PYTHONPATH=src;src/sdk python -m unittest tests.test_v2_sdk -q
Ran 23 tests in 10.352s — OK
```

日志：[test-v2-sdk.log](../artifacts/test-v2-sdk.log)。SDK 集成 smoke 还验证了实际 `deckhub2 + catalog.json` 发布 2 行 + 3 tiles、按钮自动 disabled patch、两次同 slot click 未合并、commit 带值、toggle click/more 与 retire。

### v1 冻结回归

```text
PYTHONPATH=src;src/sdk python -m unittest tests.test_hub -q
Ran 7 tests in 2.194s — OK
```

日志：[test-v1-regression.log](../artifacts/test-v1-regression.log)。Legacy `src/deckhub`、`src/sdk/wcb` 与 v1 Hook 源码未修改。

### v2 Provider 示例

新增 `examples/fan_sim/provider_v2.py`：发布一个 `flex-left` 行（icon + slider + 两个按钮）以及 `action/toggle/toggle-split` 三个磁贴，展示预览、commit、按钮与权威 toggle patch。已对真实 `deckhub2 + renderer/catalog/catalog.json` 实跑 1.5 秒：publish 201、事件 long-poll、state 200、retire 200，退出恢复 40。

## 3. Renderer v2 纯模块（历史过程：先 Zig 验证，后已用 MSVC 与 Hook 集成见第4节）

新增：

- `src/renderer-v2/deck_catalog_v2.h/.cpp`：严格 catalog parser/validator、编译期 kernel 能力表、SHA-256（自实现）、稳定错误码/path/line、fail-closed。
- `src/renderer-v2/deck_outbox_v2.h/.cpp`：滑块 latest-wins 与离散 per-slot FIFO、总量/每槽上限、round-robin、clear/generation、并发锁。
- `tests/native/v2_catalog_tests.cpp`、`v2_outbox_tests.cpp`：源码级测试用例。
- `renderer/catalog/catalog.json`：默认目录。

提交：`ada8d9e feat(renderer): add v2 catalog validator and multi-slot outbox modules`。

**验证更新**：应用户允许，在工作区 `.runtime/pytools` 安装了便携 Zig 0.17.1（不写系统环境），用 `zig c++ -std=c++20` 实际编译运行两份纯 C++ 模块测试并修复发现的问题：

- outbox：修复入队时把路由字段 move 到 channel key 导致发送帧为空，现 `v2_outbox_tests: PASS (4649 checks)`；
- catalog：修复 `ValidateTemplate` 未写入 template id、错误路径解引用指针；测试中的尾随 NUL 构造与非法 ID 期望亦按冻结 ID 规则修正，现 `v2_catalog_tests: PASS (1198 checks)`。

日志：[v2-outbox-tests.log](../artifacts/build/v2-outbox-tests.log)、[v2-catalog-tests.log](../artifacts/build/v2-catalog-tests.log)。

**限制**：这是 MinGW/Zig C++20 目标编译结果，不是 MSVC/C++/WinRT 构建；Windows SDK/cppwinrt 与 Hook 集成仍无法在此工具链下验证。

### 纯布局规划器 + 正式 MSVC 编译验证

- 新增 `src/renderer-v2/deck_layout_v2.h/.cpp` 与 `tests/native/v2_layout_tests.cpp`：几何全部由调用者 `V2LayoutMetrics` 注入（零值无效，不冒充原生量测）；固定 icon/button、text 测量/百分比上限/fallback、slider fill/fixed 取剩余并 clamp 到 kernel/preset 边界且总宽不超可用宽、不足整行 `row_no_room` 不挂载且其它行不受影响、离线保留/禁用、tile 按在线项连续编号且固定网格坐标。实际 `PASS: 2632 checks, 0 failure(s)`，日志 [v2-layout-tests.log](../artifacts/build/v2-layout-tests.log)。
- 已修复新 clone：从 ROOT 快照1 链接克隆；用户提供 guest 密码后启用临时自动登录，桥接网络取得 DHCP，安装 VmAgent 1.3.1 并导入私有 host 配置（凭据不入库）。在 guest 内以公开 bootstrapper 安装 **MSVC 19.44.35230 + Windows SDK 10.0.26100.0**，VsDevCmd 下 `cl` 可用。
- 在 guest 内用正式 **MSVC x64 `/std:c++20 /utf-8`** 编译运行纯模块，全部通过：

| 模块测试 | MSVC 结果 | 证据 |
|---|---|---|
| outbox | `v2_outbox_tests: PASS (6686 checks)` | [v2-msvc-build_core.log](../artifacts/build/v2-msvc-build_core.log) |
| catalog | `v2_catalog_tests: PASS (1198 checks)` | 同上 |
| snapshot | `v2_snapshot_tests: PASS (987 checks)` | [v2-msvc-build_snapshot.log](../artifacts/build/v2-msvc-build_snapshot.log) |
| layout | `PASS: 2632 checks, 0 failure(s)` | [v2-msvc-build_layout.log](../artifacts/build/v2-msvc-build_layout.log) |
| bridge | `v2_bridge_tests: PASS (1467 checks)` | [v2-msvc-build_bridge.log](../artifacts/build/v2-msvc-build_bridge.log) |

- MSVC 发现并已修：`deck_bridge_v2.cpp` 的 `numeric_limits<int64_t>::min()` 被 Windows `min` 宏污染，改为 `(std::numeric_limits<int64_t>::min)()`；含字面 UTF-8 的测试构建必须加 `/utf-8`（已写入新构建约定）。Zig outbox 为 4649 checks，MSVC 为 6686，差异来自 `#ifdef _MSC_VER` 分支/源版本，均 PASS。

### v2 bridge 客户端（已用 Zig 编译并跑 fake + 真 Hub）

- `src/renderer-v2/deck_bridge_v2.h/.cpp`：proto2 hello 带 schema/catalog 三元组与 contract；首快照二次核验后才开 outbox/linkUp；reject/身份失配结构化终态且清队列；单 IO owner、帧上限、idle 不断、epoch 自停、重连清旧事件、Stop 幂等。
- `tests/native/v2_bridge_tests.cpp`：`zig c++ -std=c++20 -O2 -Wall -Wextra ... -lws2_32 -lshell32 -lole32` 无告警，实际 `v2_bridge_tests: PASS (1467 checks)`，日志 [v2-bridge-tests.log](../artifacts/build/v2-bridge-tests.log)。
- `tests/test_v2_bridge_integration.py`：启动真实 `deckhub2` 临时 Hub/catalog，原生客户端对真实 proto2 服务完成认证、slider commit 量化、button/tile click/more、>2.3s idle 同连接、state 推送新快照、epoch 自停、`rejectedEvents==0`；`Ran 1 test in 2.460s — OK`，日志 [test-v2-bridge-integration.log](../artifacts/test-v2-bridge-integration.log)。

**未完成边界**：bridge 交付的是已验身份的最新快照原始 JSON 行；rows/tiles 的完整快照解析、布局与原语创建、Hook WinRT/XAML 集成仍待做。v2 native bridge 目前作为独立测试 executable 运行，未编入 Hook DLL。

### v2 snapshot 解析器（已用 Zig 编译并跑真实 Hub 输出）

- `src/renderer-v2/deck_snapshot_v2.h/.cpp`：解析真实 `deckhub2` 的 proto2 bridge 快照（根 `proto/schemaVersion/catalogVersion/catalogHash/hubInstanceId/seq/connected/rows/tiles`；row 含 `layoutRev/leaseEpoch`、items 含 `kernel/props/state/length`；tile action 无 active、toggle/toggle-split 必有 active）；严格 JSON/UTF-8/重复 key/闭集/文本/milli/step/grid/配额，无 WinRT/Win32 依赖。
- 提供 `ValidateV2SnapshotIdentity` 与 `ValidateV2SnapshotAgainstCatalog`；解析失败不改 `out`。
- `tests/native/v2_snapshot_tests.cpp` 含真实 Hub full/offline/empty/no-catalog/debug-envelope fixtures，Zig C++20 `-Wall -Wextra` 构建无 warning，实际 `v2_snapshot_tests: PASS (987 checks)`。日志：[v2-snapshot-tests.log](../artifacts/build/v2-snapshot-tests.log)。
- 未包含的测试：tile 负例矩阵、全局配额触发、身份/目录 helper 的正式 native 断言（临时 smoke 通过，但需补正式测试）；仍未接入 bridge/Hook。

### v2 SDK 文档/Skill（部分 M6）

- 新增 [API-v2.md](API-v2.md)、[SKILL-v2.md](../skill/wincontrolbar-widgets/SKILL-v2.md)，同步 `wcb.v2` 与 API 副本到 Skill 目录；明确 Provider 只能填白名单业务参数、不能写目录/样式/模板，tile active 仅权威回推。

本轮还尝试把 VS Build Tools 以非管理员方式安装到 `.runtime/toolchain`：bootstrapper 下载成功但安装未落盘（宿主用户非管理员，无法提权），没有产生可用 `cl.exe`；该目录被 `.gitignore` 排除，不属于交付。

## 4. 真实 clone 的 v2 Hook 编译与 E2E（已执行）

- 用户提供 guest `pc` 登录凭据后，应用到一次性 clone；为验证设置临时自动登录、桥接网络与 VmAgent，凭据/邀请均只留在 `.runtime` 被忽略，不入库。正式安装公开缓存的官方 WinControlBar 11.26300.2612.2503 baseline 后，将 v2 Hook 部署到 `C:\Program Files\WinControlBar\WinControlBar.Hook.dll`，catalog 部署到默认 `renderer\catalog.json`（SHA-256 `42fc1b1f…26119a0`）。
- v2 Hook 隔离源码在 `src/renderer-v2/Hook/`，legacy `src/WinControlBar` 和 `dist/wincontrolbar-hook` 的 v1 未改。新 `build_hook.bat` 在 guest 用 **MSVC 14.44.35207 cl 19.44** + WinSDK 26100、C++20 `/utf-8 /O2 /LD /MD` 实际构建成功，产物 `dist/wincontrolbar-hook-v2/WinControlBar.Hook.dll`：
  - size **811,520 bytes**
  - SHA-256 **`8c8a042bad329418a66c4a4cdcd76737d3bf6dfe8968a1bdccea2e590551e86e`**
  - 构建日志 [v2-hook-final-msvc.log](../artifacts/build/v2-hook-final-msvc.log)
- Hook 实际启动日志：`WinControlBar.Hook v2 (renderer-v2/proto2) attached`、catalog gate ok（同一 hash）、`v2_bridge_authenticated`、`v2_rows_built rows=1 hostW=358 nativeStyle=1`、`v2_tiles_built count=3`。未连接任何 v1 `/v1`。
- 真实 guest 内运行 `deckhub2` + 便携 Python 3.13 + 示例 Provider `local.fan.v2`（1 个 flex-left 行 + action/toggle/toggle-split 3 tiles），打开原生 Win+A 快速设置：
  1. **初始渲染**：底部 Fan duty 滑块（20..100, 40%）、Boost/Reset 按钮；顶部 Auto（toggle-split 带右箭头）、Boost（action）与原生 WLAN/蓝牙/夜间/投影/电源等磁贴并存，原生项未被改；[v2-initial.png](../artifacts/e2e/v2-initial.png)。
  2. **真实鼠标拖动**：滑块从 40% 拖至 60%；Provider 收到 commit 回推权威值，Hub `/v2/snapshot` 为 `value=60`，UI 显示 60%；[v2-slider-60.png](../artifacts/e2e/v2-slider-60.png)。
  3. **行内按钮 click**：点击 Boost 后 Provider 回推 `value=100`，Hub 权威快照与 UI 均显示 100%；[v2-boost-100.png](../artifacts/e2e/v2-boost-100.png)。
  4. **顶部 toggle-split 主区 click**：点击 Auto 后 Provider 回推 `fan.auto active=true`，Hub 快照与 UI 蓝底 active 状态更新；[v2-auto-active.png](../artifacts/e2e/v2-auto-active.png)。
  - 权威快照摘录保存在 [v2-authoritative-snapshot.json](../artifacts/e2e/v2-authoritative-snapshot.json)。

### 追加实机回归（事件日志 / 右箭头 / 离线 TTL / 新实例恢复）

- `examples/fan_sim/provider_v2.py` 增加可选 `--event-log`，原始 Provider 收件记录保存在 [v2-events.jsonl](../artifacts/e2e/v2-events.jsonl)（脱敏 seq/provider/row/tile/item/type/value）。
- 点击 toggle-split 右侧独立箭头：Provider 收到 `{"seq":11,"tile":"fan.auto","item":"more","type":"more","value":null}`；权威 `active` 保持 `false`，没有乐观翻转。
- 新 Provider 取得 lease 后拖动滑块：依次收到 change 30/35/40/45/50 节流样本，最终 `commit=50`，UI 与权威快照 50%；[v2-slider-50-events.png](../artifacts/e2e/v2-slider-50-events.png)。
- 强停 Provider 并越过 6s lease TTL：Hub 快照 `online=false`，slider 保留最后权威值 50；UI 行保留但灰显禁用，3 个 Provider tiles 全部从 overlay 移除，原生 tiles/系统控件不变；[v2-offline-row.png](../artifacts/e2e/v2-offline-row.png)。
- 启动新 Provider 实例：Hub `online=true / leaseEpoch=3 / layoutRev=3 / value=40 / tiles_online=3`；UI 恢复唯一一行（无重复）和恰好 3 个 tiles，按钮恢复可交互；[v2-recovered-online.png](../artifacts/e2e/v2-recovered-online.png)。
- **启动坏目录 fail-closed**：临时把安装目录 `renderer\catalog.json` 替换为截断 JSON 后重启 WinControlBar/ShellHost。Hook 日志为 `v2_catalog_rejected code=catalog_invalid_json path=$ line=1 column=20 ... rawSha256=f7b7d8…`、`v2 Hook catalog gate=rejected_zero_dynamic`，没有 `v2_bridge_starting`；实机 Control Center 保持原生 tiles/音量，无 Provider rows/tiles 或崩溃；[v2-bad-catalog-native-only.png](../artifacts/e2e/v2-bad-catalog-native-only.png)、[v2-bad-catalog-log.json](../artifacts/e2e/v2-bad-catalog-log.json)。随后恢复 catalog（SHA-256 `42fc1b1f…26119a0`）并重启，日志恢复 `v2_catalog_loaded` / gate ok / bridge authenticated。
- **改 JSON 不重编 DLL 的 A/B**：保留同一 v2 DLL 二进制，只换成 [catalog.ab.json](../artifacts/e2e/catalog.ab.json)（`catalogVersion=2026.12.26.ab`，`flex-left.maxItems 4→3`、`maxButtons 2→1`，SHA-256 `ad22eeef…0bb0`），同时重启 Hub/Hook；Hook 实际加载新版本/新 hash 并认证成功。原 4 项 2 按钮 Provider 发布被 Hub 拒绝 `422 item_limit: flex template accepts 1..3 items`（[rejected log](../artifacts/e2e/v2-catalog-ab-old-provider-rejected.json)）；改发 [compact Provider](../artifacts/e2e/provider_v2_compact.py)（icon+slider+1 reset button，1 个 action tile）后 `publish 201`，实机显示 `Compact duty 40%`、单 Reset 按钮及单个 "Reset compact" 磁贴，无需重编/替换 DLL；[v2-catalog-ab-compact.png](../artifacts/e2e/v2-catalog-ab-compact.png)、[A/B log](../artifacts/e2e/v2-catalog-ab-compact-log.json)。测试后已恢复默认 catalog/hash 并重启，日志确认 gate ok + bridge authenticated（[restored log](../artifacts/e2e/v2-catalog-ab-restored.json)）。
- **真实 UI 哈希/版本失配**：Hook 保持默认 catalog（`2026.12.26.2 / 42fc1b1f…`），Hub 用 `catalog.ab`（`2026.12.26.ab / ad22eeef…`）启动，实际 proto2 bridge 日志记录 `bridge_hello_rejected code=catalog_mismatch`；Hook 记录 `v2_bridge_rejected code=catalog_mismatch detail=hub_reject` 并进入终态，不替换/渲染动态内容；Control Center 原生 tiles、系统音量保持正常，无 Provider 行/tiles 或崩溃；[v2-hash-mismatch-native-only.png](../artifacts/e2e/v2-hash-mismatch-native-only.png)、[v2-hash-mismatch-log.json](../artifacts/e2e/v2-hash-mismatch-log.json)。恢复匹配 Hub/catalog 并重启 WinControlBar 后重新 `v2_bridge_authenticated`（[restored](../artifacts/e2e/v2-hash-mismatch-restored.json)）。

### 运行时发现与架构偏差（必须披露）

- G0 运行树表明 `SlidersGroup` 内原生滑块链为 `GridViewItem → ItemsStackPanel → ItemsPresenter → ScrollContentPresenter → … → SlidersGroup`；**不存在计划假设的安全普通纵向 StackPanel**。`ItemsStackPanel` 是 GridView 的内部 items panel，直接 append 普通行会触发 `0xc0000005 Unexpected parameters` ShellHost 崩溃。试错版本未作为交付，最终已明确排除该路径，并 reboot 验证干净启动。
- 最终安全实现：找不到普通纵向 StackPanel 时 fail-open 到原 **L1Grid**，在 SlidersGroup 行前插入 N 个 Auto RowDefinition，保存原行号/跨行并下移，再把每个水平行作为 **L1Grid 的直接子元素/平级 sibling** 放入各自行；无 DeckHost、无嵌套纵向 StackPanel。移除时逆序按身份移除行、还原原行号/跨行并移除插入的 RowDefinition。没有改动原生 GridView ItemsSource/Transform/分页。
- 因此结果**不是**“直接 append 到原生 SlidersGroup 内部纵向容器”的字面方案，而是实测后选定的 L1Grid 平级行回退方案。若必须改原生 ItemsStackPanel，需要另行设计 ItemsControl 容器级扩展；当前安全证据不支持该做法。
- Tile overlay 使用中性复刻样式（圆角、半透明 active 蓝底、独立更多区），**非测得原生像素级样本**；布局度量仍为工程占位参数，未声称与原生逐像素相同。安全宿主与最终二进制通过实测；最后一处只删除重复诊断日志的最终源码重建后 DLL 已归档，运行中截图来自同一功能版本（诊断日志差异不影响行为）。

## 5. 仍未完成/限制

- 已确认完成：更多区 `more` 实测（见事件日志 seq11）、坏目录/哈希失配实机原生 UI、catalog JSON A/B、离线 TTL 与新实例恢复；不再列为未完成。
- 尚未执行完整矩阵：多 Provider/并发 FIFO 压力、锁定/浅深/高对比主题、1/4/16 tile 容量上限实测、四类原生 tile kind 精确视觉对照、滚动/DPI/触控边缘、DPI 缩放与卸载恢复截图。
- 最终源码/归档证据归口：功能与 A/B 实机来自 `93e2aa0` 的集成源码与后续仅改动测试/profile 的提交；最终归档 DLL `8c8a…` 为删除重复诊断日志后的重建，业务行为一致但截图未逐张绑定到该最终二进制。v3 的 V0 将重编同源码归档并建立逐图/commit/SHA 账本。
- Visual 状态：按钮/tiles 仍为 `neutral_placeholder` 仿写，不作为原生视觉验收通过；已由 PLAN-v3 承接整改。旧 `v1` DLL/源码保留；未 push 远端。
