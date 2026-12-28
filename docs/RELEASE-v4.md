# WinControlDeck v4 发布说明（最终 RC）

- 发布标识：`wincontrolbar-v4` / `releaseVersion 4.0.0`
- 最终包构建时间：`2026-12-28T13:37:20Z`（本地 21:37）
- 源码状态：干净工作树 `HEAD=c206e5827903bc86674fb68a15ffcbc25caba333`（manifest `source.dirty=false`）
- 脚本：[build-release.ps1](../scripts/build-release.ps1)、[verify-release.ps1](../scripts/verify-release.ps1)、[smoke-release.py](../scripts/smoke-release.py)
- 检查清单：[RELEASE-CHECKLIST-v4.md](RELEASE-CHECKLIST-v4.md)
- 测试证据：[TEST-REPORT-v4.md](TEST-REPORT-v4.md)、[v4-app-theme-switch.md](reviews/v4-app-theme-switch.md)、[v4-matrix-final.md](reviews/v4-matrix-final.md)
- 构建日志：[release-v4-build.log](../artifacts/build/release-v4-build.log)、[release-v4-smoke.log](../artifacts/build/release-v4-smoke.log)

> 大体积发布包位于被忽略的 `.runtime/release-v4/` 与 `.runtime/release-v4.zip`，不入库；仓库保存脚本、文档、日志与最终 Hook。

## 1. 最终构建与校验

| 项目 | 实测值 |
|---|---|
| 构建命令 | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-release.ps1 -HookDll artifacts\build\WinControlBar.Hook-v4-p3-theme.dll -ExpectedHookSha256 B8A1916C…687E -OutputDir .runtime\release-v4 -LogFile .runtime\release-v4-build.log -CreateZip`（日志先写 `.runtime`，构建后复制到 artifacts） |
| 包目录 | `.runtime/release-v4/`，共 475 文件（473 payload + manifest + SHA256SUMS） |
| 归档 | `.runtime/release-v4.zip` **67,445,463 B**，SHA-256 `0DA003E0EEEC127759738E1235DF54DA9ADEF5E32A408FB2ABF5D4D0A9FE4A6B`，475 条目 |
| Manifest | SHA-256 `A6E0D09F808B1CE6F00E5DDA277623821FD0D138E9786FA01524EE4987718049`，`fileCount=473`，`totalBytes=177545334` |
| 只读校验 | 构建脚本调用独立校验 **100 checks PASS**；manifest/SHA256SUMS 与文件双向核对 |
| 运行时冒烟 | **18 checks PASS**：包内 Hub、`wcb.v4`、v4 catalog 4/8/5、legacy catalog、demo 注册/发布/离线、snapshot；前后 475 文件未变化 |
| 内容扫描 | 包与 zip 不含 `About/` 资源或外部项目信息；不含 `controls/`、`launcher/`、旧 `sdk/`、M2 payload、`__pycache__`、`*.pdb`、日志或凭据 |

## 2. 最终组件与 SHA-256

| 组件 | 版本 | 字节 | SHA-256 |
|---|---|---|---|
| App exe | 11.26300.2612.2503 | 553,472 | `27A3CD8CF866A22C81DD20FA6121DCC6A17B4ADF1B24CF171B87293BD3942281` |
| App DLL | 11.26300.2612.2503（assembly；MCP server `-appv4`） | 893,952 | `469A70E6DDBDD0C0FCF1DE91AF446563D663ED1C5779980154D20B146C8AE677` |
| v4 Hook | `WinControlBar.Hook-v4-p3-theme.dll` | 1,260,032 | `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E` |
| legacy v2 catalog | 2026.12.26.2 / schema 2 | 966 | `42FC1B1FBA4DBAD7E41A3BB2B90A67C952DE2F03AC0558FE7F0B3A46926119A0` |
| v4 model/catalog | schema 4 / 2026.12.27.1 | 8 primitives / 5 templates / max 5 | 随 `hub/deckhub2` 与 `sdk-v4` |
| Hub | deckhub2 2.0.0 / Python ≥3.10 | `hub/deckhub2/` | 见 manifest 逐文件 |
| SDK | wcb.v4 4.0.0 | `sdk-v4/wcb/v4/` | 见 manifest 逐文件 |
| 包内 README / 已知限制 | 4.0.0 | 4,070 / 2,061 | `54BB0E37…F838ED` / `BFFD7339…556C` |

说明：VM 实机复验使用的是同一源码提交前的工作树构建（App exe `C8F035BD…643B` / dll `C03A3B3D…26A7`，Hook `B8A1916C…687E`）；最终包由干净提交 `c206e58` 在发布脚本固定环境下重建，exe/dll SHA 因构建环境差异略不同，全部自动测试与包冒烟在最终提交上通过。

## 3. 包结构与安装

```text
app/                 self-contained x64 App + 最终 v4 Hook + renderer/catalog.json + WinUI/.NET 运行时
hub/deckhub2/        Hub（legacy /v2/* + v4 /v4/* + /v4/bridge/events）
sdk-v4/wcb/v4/       wcb.v4 Provider SDK
examples/v4_demo/    示例 Provider
resources/renderer/catalog.json
run_hub_v4.py / run_v4_demo.py / README.md / KNOWN-LIMITATIONS.md
RELEASE-MANIFEST.json / SHA256SUMS.txt
```

安装/升级/回滚步骤和运行命令见包内 `README.md`。摘要：完全退出旧 App/ShellHost/Hub/Provider，备份安装目录，将 `app\` 复制覆盖到 `C:\Program Files\WinControlBar`，核对 Hook SHA；启动 App。Hub 用 `python run_hub_v4.py`，示例 `python run_v4_demo.py --duration 30`。MCP 默认关闭且每次会话重置，开启默认只读。

## 4. 功能与安全边界

- App 控件组页只读显示实时 v4 groups（8 原语/5 模板/spacer）与待审草稿；无 v4 数据回退 legacy；不驱动设备。关于页保持空白。
- Dark/Light 运行时切换动态卡片自动重建刷新主题资源；125% DPI 实机通过。
- Hook v4 从 `hub.json` 读 readToken、`bridge.json` 读 bridgeToken；不读/不发送 Provider 写令牌。Slider 真实拖拽/轨道点击/键盘步进均产生标准 `change`/`commit` 与 pending/ack；legacy custom tiles 按 Light/Dark 主题着色。
- MCP：默认关；只读 3 工具；显式草稿权限 9 工具（3 只读 + 6 个 `control_group_draft_*`），无批准、安装、运行、停止、后端绑定、设备或命令工具；草稿目录跨进程锁串行。
- 旧 M2 控件运行时/页面/Python SDK/launcher 已从源码树退役（ADR 0006），不读取/迁移旧数据；发布包不含旧目录。
- 已知限制见 `KNOWN-LIMITATIONS.md`：High Contrast 与 DPI 150% 未验；legacy provider 被强杀且未 retire 时可能残留陈旧行；完整故障注入矩阵与统一管理器/真实硬件后端按计划另案。

## 5. 最终验证摘要（提交 d324319/c206e58）

- Python v4 **83**、legacy **71** 通过（`artifacts/test-v4-rc-python-*.log`）。
- C#：model 130、client 18、draft 64、l10n 1485、config 29、live 14、MCP 55+231 通过（`artifacts/test-v4-rc-csharp-*.log`）；官方 MCP SDK 2.4.1 互操作 readonly 12 + draft 33。
- Native guest MSVC 最终 Hook：model 374、layout 2658、control 512、snapshot 314、primitives 531，`ALL_NATIVE_TESTS_OK`（`artifacts/build/v4-hook-native-tests-msvc-theme.log`）。
- App Release x64 0 warnings / 0 errors（`artifacts/build/app-v4-rc-build.log`）。
- VM：中文/English/Dark/Light↔Dark↔Light 逐页+像素/Light Dark legacy tile/125% DPI/legacy+v4 优雅混合/20 次接管 off-on 压力通过；High Contrast NOT-RUN；legacy 强杀边界 FAIL 记录。
- 草稿锁稳定性：修复 DeleteOnClose handoff 竞态后连续 40 次 64/64；最终记录 `artifacts/test-v4-p4-draft-lock-stability.log`。
