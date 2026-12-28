# WinControlDeck v4 发布说明

- 发布标识：`wincontrolbar-v4` / `releaseVersion 4.0.0`
- 本批构建时间：`2026-12-28T10:18:22Z`（本地 18:18）
- 源码状态：干净工作树，`HEAD=17c8266eff371424deaf8900b81752de99775d0b`（`manifest.source.dirty=false`）
- 构建/校验脚本：[build-release.ps1](../scripts/build-release.ps1)、[verify-release.ps1](../scripts/verify-release.ps1)、[smoke-release.py](../scripts/smoke-release.py)
- 检查清单：[RELEASE-CHECKLIST-v4.md](RELEASE-CHECKLIST-v4.md)
- 持续测试证据：[TEST-REPORT-v4.md](TEST-REPORT-v4.md)
- 实际构建日志：[release-v4-build.log](../artifacts/build/release-v4-build.log)、[release-v4-smoke.log](../artifacts/build/release-v4-smoke.log)

> 说明：完整发布包与大体积产物位于被忽略的 `.runtime/release-v4/` 与 `.runtime/release-v4.zip`，不入库；仓库仅保存脚本、文档、日志与最终 Hook 产物。本批文档/日志提交不改变已构建包的源码提交标识。

## 1. 实际构建结果

| 项目 | 实测值 |
|---|---|
| 构建命令 | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-release.ps1 -HookDll artifacts\build\WinControlBar.Hook-v4-p3-s1s2.dll -ExpectedHookSha256 09D166AD…DC9BD -OutputDir .runtime\release-v4 -LogFile .runtime\release-v4-build.log -CreateZip` |
| 输出目录 | `.runtime/release-v4/`（475 文件：473 payload + manifest + SHA256SUMS） |
| 归档 | `.runtime/release-v4.zip`，**67,477,902 B**，SHA-256 `CF4CE11181F1693C3E5CEAE8DE427836E31E0DF3D4E13E852DF69E9CA577BF34` |
| Manifest | SHA-256 `9761DFCC22BD45A85D0D9D2AAF4F1B1872D8108C86D0791825D11C77BA77282F`，`fileCount=473`，`totalBytes=177632942` |
| 只读校验 | 构建内嵌独立校验 **100 checks PASS**；包内容与 manifest/SHA256SUMS 双向一致 |
| 运行时冒烟 | **18 checks PASS**：包内 Hub 启动、`wcb.v4` 导入/发现、v4 catalog 4/8/5、legacy catalog、demo 注册/发布/离线、snapshot 含 slider/state，节点前后 475 文件无变化 |
| 特殊内容扫描 | 包与 zip 中无 `About/` 或附加文本资源；项目关于页为空白 |

## 2. 关键组件与 SHA-256

| 组件 | 版本 | 字节 | SHA-256 |
|---|---|---|---|
| App exe | 11.26300.2612.2503 | 553,472 | `23BD36C2AF00C9CB28DE98740AE173B5ABB1A7711F327F7B9D34BFDE2E61C8B3` |
| App DLL | 11.26300.2612.2503-appv4（MCP serverInfo）/ csproj `-appv3` | 987,648 | `432FF65C312DB5739DC90FBCED27E2A5A32A74F46F63CF3993DD2FC04049C3FC` |
| v4 Hook | `WinControlBar.Hook-v4-p3-s1s2.dll` | 1,254,400 | `09D166AD6D9E808E0F6BCFDD85E38D8851CAFE56D224E1881911DAAD093DC9BD` |
| legacy v2 catalog | 2026.12.26.2 / schema 2 | 966 | `42FC1B1FBA4DBAD7E41A3BB2B90A67C952DE2F03AC0558FE7F0B3A46926119A0` |
| v4 model/catalog | schema 4 / 2026.12.27.1 | 8 primitives / 5 templates / max 5 slots/items | 随 Hub/SDK 源 |
| Hub | deckhub2 2.0.0（Python ≥3.10） | `hub/deckhub2/` | 逐文件见 manifest |
| SDK | wcb.v4 4.0.0 | `sdk-v4/wcb/v4/` | 逐文件见 manifest |

全部 473 个 payload 文件的大小与 SHA-256 见 `.runtime/release-v4/RELEASE-MANIFEST.json` 与 `SHA256SUMS.txt`。

## 3. 包结构

```text
app/                 self-contained x64 App + v4 Hook + renderer/catalog.json + WinUI/.NET 运行时
hub/deckhub2/        本地 Hub（/v2/* + /v4/*）
sdk-v4/wcb/v4/       wcb.v4 Provider SDK
examples/v4_demo/    v4 示例 Provider
resources/renderer/catalog.json
run_hub_v4.py        包内 Hub 入口（默认使用包内 catalog）
run_v4_demo.py       使用包内 SDK 运行示例
README.md            安装/升级/回滚/安全边界
KNOWN-LIMITATIONS.md 已知限制
RELEASE-MANIFEST.json / SHA256SUMS.txt
```

排除：旧 `controls/`、`launcher/`、旧 `sdk/`、M2 Python payload、`__pycache__`、`*.pdb`、日志、配置/密钥与数据库文件。安装步骤与示例启动命令以包内 `README.md` 为准。

## 4. 兼容性与数据目录

- 平台：Windows 11 x64（24H2/26H2）；ARM64 构建显式拒绝。
- 协议：legacy `/v2/*` 保持；v4 `/v4/*` 与 `/v4/bridge/events`（仅桥接令牌，不接受 provider 写令牌）。
- MCP：默认关闭，每次进程会话重置；开启默认只读 3 工具；显式草稿权限为 9 工具（3 只读 + 6 个 `control_group_draft_*`），无批准/安装/运行/设备工具。
- 数据：App 配置 `%LOCALAPPDATA%\WinControlBar\`；草稿 `%LOCALAPPDATA%\WinControlBarDeck\control-group-drafts-v4\`；Hub/发现 `%LOCALAPPDATA%\WinControlBarDeck\v2\`。升级不删除用户数据，旧 M2 数据不读取/不迁移。
- 回滚：退出 App/Hub/Provider，恢复安装目录备份后启动；不会自动开启 MCP。

## 5. 验证摘要（最终树）

- Python：v4 **83 tests OK**；legacy v2 **71 tests OK**。
- C#：v4 model **130**、client **18**、draft **63**、l10n **765**、config **29**、live **6**、MCP baseline **55** + draft **231**；官方 Python MCP SDK 2.4.1 互操作 readonly 12 + draft 33。
- Native guest MSVC：v4_model **374**、v2_layout **2658**、v4_control **512**、v4_snapshot **314**、v4_primitives **494**；ALL_NATIVE_TESTS_OK。
- App：Release x64 0 warnings / 0 errors；实机验证实时 v4 控件组只读显示、空白关于页、Power 延迟 6s ack 的 pending 状态、100 次 Run 点击压力与重启恢复。
- 未关闭限制：High Contrast、125%/150% DPI、真实 Dark 截图、物理 Thumb 拖拽、legacy+v4 同屏混合及完整故障注入矩阵未系统验收；详见 `KNOWN-LIMITATIONS.md` 与 `TEST-REPORT-v4.md`。不宣称 S1/S2 全量 Gate 关闭。
