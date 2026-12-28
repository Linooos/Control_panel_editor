# WinControlDeck v4 发布检查清单

- 适用：`wincontrolbar-v4` / `releaseVersion 4.0.0`
- 本批源码：干净工作树 `17c8266eff371424deaf8900b81752de99775d0b`（构建后文档/日志提交仅记录证据）
- 工具：[build-release.ps1](../scripts/build-release.ps1)、[verify-release.ps1](../scripts/verify-release.ps1)、[smoke-release.py](../scripts/smoke-release.py)、[templates/](../scripts/templates)

## A. 自动测试 — 已在本轮最终树实跑

- [x] Python v4：`python -m unittest discover -s tests -p "test_v4*.py"` → **83 tests OK**（`artifacts/test-v4-final-python-v4.log`）
- [x] Python legacy v2：`test_v2_hub + test_v2_sdk + test_v2_app_projection` → **71 tests OK**（`artifacts/test-v4-final-python-legacy.log`）
- [x] C#：model 130、client 18、draft 63、l10n 765、config 29、live 6、MCP 55+231；日志 `artifacts/test-v4-final-csharp-*.log`
- [x] 官方 Python MCP SDK 2.4.1 Streamable HTTP 互操作：readonly 12/12 + draft 33/33（`artifacts/test-v4-p4-robust-interop.log`；本地 venv `.runtime/mcp-interop-venv`）
- [x] Native guest MSVC：v4_model 374、v2_layout 2658、v4_control 512、v4_snapshot 314、v4_primitives 494 → ALL_NATIVE_TESTS_OK（`artifacts/build/v4-hook-native-tests-msvc-s1s2.log`）
- [x] App Release x64：0 warnings / 0 errors（`artifacts/build/app-final-build.log`）

## B. 原生/实机证据

- [x] 最终 Hook：`WinControlBar.Hook-v4-p3-s1s2.dll` 1,254,400 B，SHA-256 `09D166AD…DC9BD`；日志 `artifacts/build/v4-hook-msvc-s1s2.log`
- [x] pending 时钟修复：Power 延迟 6s ack，Hook `pending_begin 33.748 → pending=1 → pending_end 40.102`（约 6.35s，无提前 timeout）；provider `acked_toggle value=true`；截图 `v4-s1-pending-fixed.png`/`v4-s1-after-ack-fixed.png`，日志 `v4-s1-hook-final.log`/`v4-s1-provider-events-final.jsonl`
- [x] Light/disabled/busy/offline/spacer hidden/width+grow+长文本实机截图：`v4-s1-light-*.png`、`v4-s1-spacer-*.png`
- [x] 100 次 Run 点击压力：sent=100，provider ephemeral=66，Hook pending_end=66，timeout=0，无崩溃；`v4-s2-stress.log`/`v4-s2-hook.log`/`v4-s2-provider-events.jsonl`
- [x] App/ShellHost 重启后重新挂载 5 组 19 项并恢复事件
- [x] App 实时 v4 控件组只读显示（`v4-app-live-controls.png`）；独立“关于”页为空（`v4-about-blank.png`），发布包无对应资源
- [x] 草稿预览 `v4.spacer` 为透明空白；`app-v4-live` 6/6、l10n 765/765
- [ ] High Contrast、125%/150% DPI、真实 Dark 截图
- [ ] 物理 Slider Thumb 拖拽（脚本尝试未命中）；cancel/capture-lost/键盘仅单测
- [ ] legacy v2 + v4 同屏混合真实 Provider；完整故障注入/第 k 行回滚/冲突恢复；100 次挂载-卸载
- [ ] MCP stdio / GET SSE / DELETE 终止；官方 SDK 仅验证 Streamable HTTP JSON-response 子集

## C. 发布构建与包校验

- [x] `build-release.ps1` exit 0；干净 worktree `source.dirty=false`；manifest `builtAt=2026-12-28T10:18:22Z`
- [x] 强制覆盖 v4 Hook 并核对预期 SHA；普通 publish 带出的旧 Hook 被替换；包内无第二份 Hook
- [x] manifest：15 组件、473 payload 文件、177,632,942 B，SHA-256 `9761DFCC22BD45A85D0D9D2AAF4F1B1872D8108C86D0791825D11C77BA77282F`
- [x] 独立只读校验：**100 checks PASS**（构建内嵌）
- [x] 运行时冒烟：**18 checks PASS**（`artifacts/build/release-v4-smoke.log`）
- [x] zip：67,477,902 B，475 条目，SHA-256 `CF4CE11181F1693C3E5CEAE8DE427836E31E0DF3D4E13E852DF69E9CA577BF34`
- [x] 包目录/zip 内无 `controls/`、`launcher/`、旧 `sdk/`、旧 payload、`__pycache__`、`*.pdb`、日志、配置/密钥；无 `About/` 或附加文本资源
- [x] 最终包只读验证/冒烟不写包目录（前后 475 文件一致）

## D. 收尾记录

- [x] 最终源码/测试/脚本/文档中已清除附加关于文本，只保留空白 About 页
- [x] 历史提交未发现相关字样；本轮未重写既有历史
- [x] 发布大包与 zip 位于 `.runtime/`（忽略），仓库保存脚本/文档/日志/最终 Hook DLL
- [x] 未 git push（本仓库无 remote）
