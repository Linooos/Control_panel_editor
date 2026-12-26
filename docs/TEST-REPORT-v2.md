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

## 3. Renderer v2 纯模块（已用 Zig C++ 编译验证；Hook 仍未集成）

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

## 4. 尚未完成 / 阻塞

- **G0 未通过**：应用户许可已从 ROOT 快照1 重新创建并启动一次性 clone `E:\VM\VMWARE\WCB-Eval-v2-20261226`；但宿主没有该 Windows 客户机的会话密码/既有 vmtools 配置，无法注入工具、安装工具链或交互登录，因此尚未 dump 运行树/原生样本。下一轮需提供 guest `pc` 的可用凭据或预先配置自动登录/工具链。
- **Hook 生产集成进行中**：当前 `dist/wincontrolbar-hook/WinControlBar.Hook.dll` 仍是 v1（SHA-256 `6C8FFFCC…74409`）。v2 已隔离到 `src/renderer-v2/Hook` 开发，不覆盖 v1；尚未生成/验证 v2 DLL，不得把 v1 DLL 配 v2 Hub 使用。
- **原生几何/样式调整未验证**：尚未实际移除/替换 v1 DeckHost 后的新扁平行，也没有新截图；旧截图仅属于 v1。
- **尚无 v2 VM E2E**：真实拖动、按钮多槽 FIFO、离线/epoch、坏目录、哈希失配、原生磁贴 kind 样式/命中、只改 JSON 不重编 DLL 的 A/B 均待 G0 与实际构建后执行。
- SDK docs/Skill 与示例尚未更新到 v2；当前 README/API/Skill 仍描述 v1。`wcb.v2` 可由源码测试参考。

## 5. 下一步恢复条件

需要可用的隔离 Windows VM 凭据（或预装 MSVC/Windows SDK 的 Windows 环境），从 ROOT 快照 `1` 新建 disposable clone；按 `PLAN-v2.md` M1 完成 G0，随后集成并编译 v2 Hook、运行 native/v2 E2E、回传 v2 DLL 与证据后再更新发布说明。在此之前 Host 侧 v2 是可运行、可测试的独立后端/SDK，但不是完整可部署的 v2 UI 产品。
