# v2 证据账本（V0 基线）

日期：2026-12-26；源码基线：`main @ 91d4b37`（v2 功能源码为 `src/renderer-v2`，Hook 集成提交 `93e2aa0`；之后仅 docs/spec/ADR 变更）。

## 构建归属

| 产物 | 来源 | SHA-256 / 结果 | 证据 |
|---|---|---|---|
| 最终 v2 Hook DLL | `src/renderer-v2/Hook` 删除重复诊断日志后的最终重建，guest MSVC 19.44 + SDK 26100，`/std:c++20 /utf-8 /O2 /LD /MD` | 811,520 bytes；`8c8a042bad329418a66c4a4cdcd76737d3bf6dfe8968a1bdccea2e590551e86e` | `artifacts/build/v2-hook-final-msvc.log`；host `dist/wincontrolbar-hook-v2/WinControlBar.Hook.dll` 与 guest 构建目录取回件哈希一致 |
| v1 冻结 DLL | 原 `dist/wincontrolbar-hook` | 548,864 bytes；`6c8fffcc102ac588a0ed6eca859d2953dec663ec62375bd5f8297d2be474409` | v1 报告/基线；v2 不复用 |
| catalog 默认 | `renderer/catalog/catalog.json` | `42fc1b1fba4dbad7e41a3bb2b90a67c952de2f03ac0558fe7f0b3a46926119a0` | catalog A/B/恢复日志 |
| catalog variant ab | `artifacts/e2e/catalog.ab.json` | `ad22eeefc1e2a83a32e16063d418ee656aa422800c53f61fd7ec4c924b140bb0` | A/B/失配日志 |

## 原生模块测试（guest MSVC）

| 测试 | 结果 | 日志 |
|---|---|---|
| outbox | 6686 checks PASS | `artifacts/build/v2-msvc-build_core.log` |
| catalog | 1198 checks PASS | 同上 |
| snapshot | 987 checks PASS | `artifacts/build/v2-msvc-build_snapshot.log` |
| layout | 2632 checks PASS | `artifacts/build/v2-msvc-build_layout.log` |
| bridge | 1467 checks PASS | `artifacts/build/v2-msvc-build_bridge.log` |
| bridge 真实 Hub 集成（MSVC exe） | 1 test OK 2.443s | `artifacts/test-v2-bridge-integration-msvc.log` |

Zig 阶段日志保留于 `artifacts/build/v2-*-tests.log`；Host Hub 45、SDK 23、v1 regression 7 的日志见 `artifacts/test-v2-hub.log`、`test-v2-sdk.log`、`test-v1-regression.log`。

## 实机证据对应

实机截图/事件来自 `93e2aa0` Hook 运行期及多次回退/恢复；`8c8a…` 是随后仅删除重复 `v2_host_fallback` 日志的最终重建，安全行为等价但没有逐张重新截图。v3 的 S1/S2 重测将逐图绑定新 commit、构建日志和运行 DLL SHA；在此之前这些图只证明功能/故障路径，不证明原生视觉通过。

| 场景 | 关键证据 |
|---|---|
| 初始渲染/拖动 60/Boost 100/Auto active | `artifacts/e2e/v2-initial.png`、`v2-slider-60.png`、`v2-boost-100.png`、`v2-auto-active.png` |
| tile more 无值、不乐观、drag change/commit 序列 | `artifacts/e2e/v2-events.jsonl`（seq11–17）；`v2-slider-50-events.png` |
| 离线 TTL / 新实例恢复 | `v2-offline-row.png`、`v2-recovered-online.png` |
| 坏 catalog fail-closed / hash mismatch | `v2-bad-catalog-native-only.png`、`v2-bad-catalog-log.json`；`v2-hash-mismatch-native-only.png`、`v2-hash-mismatch-log.json` |
| catalog A/B 无重编 | `catalog.ab.json`、`provider_v2_compact.py`、`v2-catalog-ab-compact.png`、`v2-catalog-ab-old-provider-rejected.json`、`v2-catalog-ab-restored.json` |

## 尚未通过/限制

- 视觉：当前 Provider 行按钮/tile 为占位仿写，视觉验收 **FAIL / 未完成**；由 S1 重做。
- 稳定矩阵未完成项：多 Provider/FIFO 并发压力、1/4/16 tile 容量、主题/HC/DPI/触控/滚动、卸载完整截图。
- v2 原生改写归属、L1Grid 恢复风险与新 MCP/App 边界见 `docs/adr/0003-l1grid-flat-row-host.md`、`docs/PLAN-v3.md`、`docs/spec/`。
