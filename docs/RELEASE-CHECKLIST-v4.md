# WinControlDeck v4 发布检查清单（最终 RC）

- 适用：`wincontrolbar-v4` / `releaseVersion 4.0.0`
- 最终包源码：干净 `c206e5827903bc86674fb68a15ffcbc25caba333`；构建于 `2026-12-28T13:37:20Z`
- 工具：[build-release.ps1](../scripts/build-release.ps1)、[verify-release.ps1](../scripts/verify-release.ps1)、[smoke-release.py](../scripts/smoke-release.py)、[templates/](../scripts/templates)

## A. 自动测试（最终提交实跑）

- [x] Python v4：`discover -p "test_v4*.py"` → **83 OK**；legacy v2 → **71 OK**（`artifacts/test-v4-rc-python-*.log`）
- [x] C#：model **130**、client **18**、draft **64**、l10n **1485**、config **29**、live **14**、MCP **55+231** 通过（`artifacts/test-v4-rc-csharp-*.log`）
- [x] 官方 Python MCP SDK 2.4.1 互操作：readonly **12/12**、draft **33/33**（`artifacts/test-v4-p4-robust-interop.log`）
- [x] 草稿锁稳定性：新实现连续 **40 次 64/64**（最终 12 连记录 `artifacts/test-v4-p4-draft-lock-stability.log`；旧映射 A/B 失败保留）
- [x] App Release x64：**0 warnings / 0 errors**（`artifacts/build/app-v4-rc-build.log`）

## B. Native 与实机

- [x] 最终 Hook `WinControlBar.Hook-v4-p3-theme.dll`：1,260,032 B，SHA-256 `B8A1916C…687E`；guest MSVC model 374 / layout 2658 / control 512 / snapshot 314 / primitives 531 → `ALL_NATIVE_TESTS_OK`
- [x] Slider 物理右拖/左拖/轨道点击/键盘步进：`change` 序列 + `commit` + `acked_commit=true`，pending 正常；Run/Power 回归（`docs/reviews/v4-p3-drag.md`、`artifacts/e2e/v4-drag-*`）
- [x] pending 时钟修复：Power 延迟 6s ack，pending 约 6.35s 内保持，无提前 timeout（`v4-s1-pending-fixed.png`、`v4-s1-hook-final.log`）
- [x] Light disabled/busy/offline、spacer hidden/组合/长文本截图：`v4-s1-*.png`
- [x] legacy custom lock/screenshot tiles Light 对比度修复；Light→Dark→Light 主题重建；像素 min 228→26、244→26（`v4-theme-*.png`、`docs/reviews/v4-p3-theme.md`）
- [x] App Dark→Light 残影修复：7 页 Light 恢复与基线 `mean_abs_diff≤0.0004`；Controls 标题区域白字残影消失；`v4-theme-app-*`、`artifacts/build/vm-theme-app-pixel-metrics.txt`
- [x] English：App Overview/Controls/MCP/About、CC v4 标签；About 空白（`v4-matrix-03..09`, `v4-theme-app-16/26`）
- [x] DPI 125% 实际 `GetDpiForWindow=120`，Controls/Overview/CC 可读无横向裁切；恢复 100%（`v4-theme-app-dpi125-*.png`、`v4-theme-app-27-final-restored-light-zh-100.png`）
- [x] legacy v2 + v4 混合：legacy 优先自动卸载 v4；legacy 优雅退出 12s 后自动重挂 5 组 19 项（`v4-matrix-15-*`、`v4-matrix-hook.log`）
- [x] 压力：20 个接管 off/on 周期（+20 stop、+40 mount 日志），无崩溃（`v4-matrix-16-*`）
- [ ] High Contrast：guest 缺高对比主题包，复制 `hcblack.theme`/`OpenThemeAction`/`SPI_SETHIGHCONTRAST` 无效 — **NOT-RUN**
- [ ] DPI 150%、触屏/笔/多指针、真实 hover/pressed/focus 全矩阵 — **NOT-RUN / 有限**
- [ ] legacy provider 被强杀且未 retire：Hub/CC 残留陈旧 legacy 行，v4 未自动恢复 — **已知 FAIL 边界**
- [ ] 草稿损坏/截断 UI 实机与完整故障注入矩阵 — 仅纯逻辑/源码测试 + Offline 旁证
- [ ] S2 100 次挂载/卸载/长时句柄泄漏曲线 — 仅 20 周期 off/on + 100 次点击事件压力

## C. 发布包校验

- [x] `build-release.ps1` exit 0；manifest `source.commit=c206e58…`、`dirty=false`、`builtAtUtc=2026-12-28T13:37:20Z`
- [x] Hook 强制覆盖为 `B8A1916C…687E` 并核对预期 SHA；包内无第二份 Hook
- [x] manifest：473 payload 文件 / 177,545,334 B，SHA-256 `A6E0D09F…718049`；组件版本/逐文件 hash 齐全
- [x] 独立只读校验 **100 checks PASS**；smoke **18 checks PASS**（`artifacts/build/release-v4-smoke.log`）
- [x] zip：67,445,463 B，475 条目，SHA-256 `0DA003E0EEEC127759738E1235DF54DA9ADEF5E32A408FB2ABF5D4D0A9FE4A6B`
- [x] 包目录与 zip 无旧 `controls/`、`launcher/`、旧 `sdk/`、M2 payload、`__pycache__`、`*.pdb`、日志、凭据；无 `About/` 或外部项目信息
- [x] 包只读验证/冒烟前后 475 文件内容一致

## D. 收尾

- [x] 关于页保持空白；无外部项目信息引入；既有历史未重写，相关字样扫描为 0
- [x] P5：删除 17 个冻结 M2 文件、更新 ADR 0006/评审/计划/测试报告
- [x] 工作树干净，无 remote、未 push；大包在 `.runtime/` 忽略
