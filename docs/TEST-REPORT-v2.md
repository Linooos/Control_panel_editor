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

## 3. Renderer v2 模块（已写，未编译验证）

新增：

- `src/renderer-v2/deck_catalog_v2.h/.cpp`：严格 catalog parser/validator、编译期 kernel 能力表、SHA-256（自实现）、稳定错误码/path/line、fail-closed。
- `src/renderer-v2/deck_outbox_v2.h/.cpp`：滑块 latest-wins 与离散 per-slot FIFO、总量/每槽上限、round-robin、clear/generation、并发锁。
- `tests/native/v2_catalog_tests.cpp`、`v2_outbox_tests.cpp`：源码级测试用例。
- `renderer/catalog/catalog.json`：默认目录。

提交：`ada8d9e feat(renderer): add v2 catalog validator and multi-slot outbox modules`。

**状态限制**：本轮宿主无 MSVC/Windows SDK，且上一轮隔离 clone 已按清理约定删除；`.runtime` vmtools 凭据也已清除。故这些 C++ 文件尚未实际编译/运行，不能视为已验证；报告不会把源码测试算作 PASS。

本轮还尝试把 VS Build Tools 以非管理员方式安装到 `.runtime/toolchain`：bootstrapper 下载成功但安装未落盘（宿主用户非管理员，无法提权），没有产生可用 `cl.exe`；该目录被 `.gitignore` 排除，不属于交付。

## 4. 尚未完成 / 阻塞

- **G0 未通过**：未重新取得可用 VM 凭据/构建工具链，未重建 clone，未 dump 运行树、原生纵向容器类型、几何间距或原生磁贴样本。
- **Hook 生产集成未完成**：当前 `dist/wincontrolbar-hook/WinControlBar.Hook.dll` 仍是 v1（SHA-256 `6C8FFFCC…74409`）。尚未把 v2 catalog/outbox/rows/tiles/hello-proto2 接入新的 Hook 源码并生成 v2 DLL；不得把 v1 DLL 配 v2 Hub 使用。
- **原生几何/样式调整未验证**：尚未实际移除/替换 v1 DeckHost 后的新扁平行，也没有新截图；旧截图仅属于 v1。
- **尚无 v2 VM E2E**：真实拖动、按钮多槽 FIFO、离线/epoch、坏目录、哈希失配、原生磁贴 kind 样式/命中、只改 JSON 不重编 DLL 的 A/B 均待 G0 与实际构建后执行。
- SDK docs/Skill 与示例尚未更新到 v2；当前 README/API/Skill 仍描述 v1。`wcb.v2` 可由源码测试参考。

## 5. 下一步恢复条件

需要可用的隔离 Windows VM 凭据（或预装 MSVC/Windows SDK 的 Windows 环境），从 ROOT 快照 `1` 新建 disposable clone；按 `PLAN-v2.md` M1 完成 G0，随后集成并编译 v2 Hook、运行 native/v2 E2E、回传 v2 DLL 与证据后再更新发布说明。在此之前 Host 侧 v2 是可运行、可测试的独立后端/SDK，但不是完整可部署的 v2 UI 产品。
