# WinControlDeck v4 发布检查清单（原生 C# Hub + 薄 App 候选包）

- 适用：`wincontrolbar-v4` / `releaseVersion 4.0.0`；**原生 C# Hub + 薄 App，App-only 部署，用户侧零 Python**
- 候选包源码：`HEAD=ed8675a64ce50dcdf7aeded211b9a49390704049`，构建时 `dirty=true`（`dirtyCount=18`，脚本/文档改动未提交），构建于 `2026-12-28T16:32:49Z`（本地 `2026-12-29 00:32:49+08:00`）
- 工具：[build-release.ps1](../scripts/build-release.ps1)、[verify-release.ps1](../scripts/verify-release.ps1)、[smoke-release.py](../scripts/smoke-release.py)、[templates/](../scripts/templates)
- 日志：[release-native-build.log](../artifacts/build/release-native-build.log) / [release-v4-build.log](../artifacts/build/release-v4-build.log)、[release-native-verify.log](../artifacts/build/release-native-verify.log) / [release-v4-verify.log](../artifacts/build/release-v4-verify.log)、[release-native-smoke.log](../artifacts/build/release-native-smoke.log) / [release-v4-smoke.log](../artifacts/build/release-v4-smoke.log)
- 发布说明：[RELEASE-v4.md](RELEASE-v4.md)；专项评审：[v4-release-native-hub.md](reviews/v4-release-native-hub.md)

## A. 本轮打包与只读校验（实跑）

- [x] `build-release.ps1 -CreateZip` exit 0；默认 Hook 为 `artifacts/build/WinControlBar.Hook-v4-p3-theme.dll`，`-ExpectedHookSha256` 匹配 `B8A1916C…687E`；包内无第二份 Hook
- [x] staging 清空后重新发布 self-contained x64 App（`net10.0-windows`，win-x64，0 警告/0 错误由构建输出确认）；删除 App PDB
- [x] Native Hub 以 `dotnet publish src/hub-native/WinControlBar.Hub/WinControlBar.Hub.csproj -c Release -r win-x64 --self-contained true` 发布到独立临时目录；**只复制** `WinControlBar.Hub.exe/.dll/.Core.dll/.deps.json/.runtimeconfig.json` 到 `app/`；临时目录（含 Hub 自己的 `coreclr.dll` 等运行时与 PDB）已删除，包内只有一份 `coreclr.dll`/`hostpolicy.dll`
- [x] 清空 `DOTNET_ROOT*` 后包内 `app/WinControlBar.Hub.exe --version` exit 0 → `WinControlBar.Hub 0.1.0-foundation`；`--help` exit 0 并列出 `--state-dir/--no-hook/--legacy-provider-publish/--background`
- [x] `app/` 内 `WinControlBar.Hub*` 文件恰为 5 个；App 自带 runtime（coreclr/hostfxr/hostpolicy/WinUI/WAR）完整；Hub runtimeconfig 与 App 同为 `net10.0` + included `Microsoft.NETCore.App 10.0.0`，无独立 framework 下载引用
- [x] `renderer/catalog.json` 与源 `renderer/catalog/catalog.json` hash 一致（`42FC1B1F…119A0`，legacy 2026.12.26.2 / schema 2）
- [x] 包内文档已改写为原生 Hub 版：首次启动后台服务/每用户 Run 自启、关 App 后继续、MCP/Agent 随 App 停止与恢复只读、Provider 仅注册/上报/拉取事件、仅 App 审批部署生效、`--background/--no-hook/--legacy-provider-publish`、无 Python/.NET 单独安装、安全边界与已知限制更新
- [x] 包结构：`app/` + `README.md` + `KNOWN-LIMITATIONS.md` + `RELEASE-MANIFEST.json` + `SHA256SUMS.txt`；**不存在** `hub/`、`sdk-v4/`、`examples/`、`resources/`、`run_hub_v4.py`、`run_v4_demo.py`、`controls/`、`launcher/`、`sdk/`
- [x] 包内 `.py/.pyc/.pyo/.pdb/.log` 数量 0；docs/catalog 不含 Python Hub/旧 SDK payload 引用；无 About 命名文件/资源、无外部 URL/项目/许可/归属信息
- [x] manifest（schema 2）包含 `runtime.hub=csharp`、`runtime.deployment=app-only`、`hub.version=0.1.0-foundation`、`hub.executable/assembly/coreAssembly/depsJson/runtimeConfigJson`、`providerPublish=permanently-forbidden`、`deploymentAuthority=app-only-manage-token`、`models.v4`（4/8/5，max 5/5）；旧 `sdk` 与 Python 组件已移除
- [x] 候选包：456 文件（454 payload + manifest + SHA256SUMS），payload 178,052,252 B；manifest SHA-256 `718C362E…2081CE`；`SHA256SUMS.txt` 覆盖除自身外全部文件并含 manifest
- [x] 独立只读校验 **169 checks PASS**；含 reparse/重复路径、组件 bytes/SHA、全文件清单双向核对、SHA256SUMS、x64/managed PE、共享 runtime、禁止路径、凭据扫描
- [x] zip：67,669,703 B，456 条目，SHA-256 `B0F2DF988B0211CF2C8C11274CD2972A3727F5DBC35AEC3E9901A0DC2F67B893`

## B. 原生 Hub 运行时冒烟（实跑，127 checks PASS）

- [x] 临时状态目录（包外）启动 `app/WinControlBar.Hub.exe --state-dir <tmp> --no-hook --no-bridge --no-log-file --port 0 --catalog-file <pkg>/app/renderer/catalog.json`，读取 READY 行（非 `--background`），不打印 token
- [x] 等待 `hub.json`：`api/proto=2`、`runtime="wincontrolbar-hub-native"`（发现文件值；控制 API 为 `runtime="csharp"`）、`runtimeVersion=0.1.0-foundation`、pid/port/url 匹配、`hubInstanceId` 32 hex、`token/readToken/manageToken` 均 64-hex 且互异、`catalogAvailable=true` 且 catalogVersion/catalogHash 匹配打包文件；`--no-bridge` 无 `bridge.json`、`--no-log-file` 无 `hub.log`
- [x] `GET /v4/catalog`（readToken）200：闭集键 `schemaVersion/catalogVersion/primitives/templates`；schema 4、catalogVersion `2026.12.27.1`、8 primitives、5 templates、`v4.action_tile` action 槽必填且支持 `v4.button`；manifest 限额 5/5
- [x] 角色负向：catalog 无 token 401、manageToken 403；snapshot 无 token 401、manageToken 403；status 用 readToken 403（Provider 写 token 亦 403 `token_role_forbidden`）
- [x] 初始 `GET /control/v1/status`（manageToken）200：闭集键，`ok=true`、`name=wincontrolbar-hub-native`、`runtime=csharp`、`runtimeVersion=0.1.0-foundation`、`runtimeApiVersion=1`、`providers=[]`、`deployments.active=0`、`legacyProviderPublish=false`、`bridge.enabled=false`、`hook.enabled=false`、v4/legacy catalog 可用；响应无 token
- [x] 初始 `GET /v4/snapshot`（readToken）200：闭集顶层、schema 4、`providers=[]`、`truncated=false`、seq 非负
- [x] Provider `POST /v4/providers/smoke.provider/register` body `{}` → **201**，闭集响应含 `ok/provider/online/created/leaseEpoch=1/leaseTtlSec=6.0/leaseExpiresAt`，无 title/order
- [x] Provider 写 token `POST /v4/providers/smoke.provider/publish`（合法组与 `{}`）均 403 `provider_publish_forbidden`；snapshot 仍无 provider（未部署不显示）
- [x] Provider 写 token `GET /control/v1/status` → 403 `token_role_forbidden`；Provider/readToken `PUT /control/v1/deployments/...` 均 403 `token_role_forbidden`
- [x] manageToken `PUT /control/v1/deployments/smoke.deploy`（revision 1 / baseRevision 0 / UTC `approvedAt` / `approvedBy=release-smoke` / provider `smoke.provider` title `Smoke Provider` order 100 / 1 个 `v4.action_tile` group `smoke` / button `go` slot action label Go glyph `\ue713`）→ **201** active，记录含 digest/activatedAt/blueprint，无 rollbackOf
- [x] 部署后 `GET /v4/snapshot`：seq 增长、`truncated=false`、恰好 1 个 provider `smoke.provider` `online=true`；provider/group/item 均闭集键；group `smoke` template `v4.action_tile`；item `go` slot action kind `v4.button` stateRev 0 props `{label:"Go",glyph:"\ue713"}`（无 pending/ackOpId）
- [x] `GET /control/v1/deployments` 1 条 active rev1；部署后 status `deployments.active=1/retired=0/revisionsRetained=1`，provider `smoke.provider` online/registered leaseEpoch 1 leaseExpiresAt>0；Provider 写 token 带 `?provider=` 只读 snapshot 正常
- [x] `CTRL_BREAK_EVENT`（`CREATE_NEW_PROCESS_GROUP`）优雅退出：exit 0，Hub 删除自身 `hub.json`；Hub stdout/stderr 不含任何 token
- [x] 冒烟前后包目录 456 文件大小 + SHA-256 完全一致

## C. 既有专项测试（来自各评审记录，本轮未重跑）

- [x] 原生 Hub：`hub-native-tests` 221、`hub-v4-tests` 2094、`hub-host-tests` 1041、`hub-hook-tests` 376、`hub-legacy-tests` 2305 checks（[foundation](reviews/hub-native-foundation.md)、[v4 runtime](reviews/hub-native-v4-runtime.md)、[host](reviews/hub-native-host.md)、[hook supervisor](reviews/hub-native-hook-supervisor.md)、[legacy/bridge](reviews/hub-native-legacy-bridge.md)）
- [x] 薄 App 生命周期：`app-v4-lifecycle` 370/370；`app-v4-live` 19/19；`app-v4-l10n` 1848/1848；`app-v3-config` 45/45；`app-v4-deploy` 14/14；`app-v4-draft` 64/64；`app-v4-client` 18/18；`app-v3-mcp` 62/62 与 windows 55+231；App/Hub Release 0 警告 0 错误（[v4-app-thin-lifecycle.md](reviews/v4-app-thin-lifecycle.md)）
- [x] 早期 v4 模型/客户端/Hook 原生测试与 VM 证据见 [TEST-REPORT-v4.md](TEST-REPORT-v4.md)

## D. VM 实机与最终干净构建（待办，交给 lead/VM 任务）

- [ ] **干净提交后重建**：lead 提交本轮 scripts/docs 后执行 `build-release.ps1 -CreateZip`（`dirty=false`），重新跑 verify/smoke，更新 `RELEASE-v4.md` 与本节 hash（当前为 dirty 候选：App exe `0B595FAE…` / dll `4CFDAA73…` / manifest `718C362E…` / zip `B0F2DF98…`）
- [ ] 从安装包实际启动 `WinControlBar.exe` → 总览 → “启动后台服务”，确认 `--background` 进程出现、无控制台、8 秒内可发现且状态 `runtime=csharp`
- [ ] App 关闭（默认非驻留，X 即退出）后 Hub 进程仍在、`/control/v1/status` 仍 200、已部署控件与 Provider 继续；MCP 断开，重开 App 恢复默认关闭/只读且可继续管理
- [ ] 真实 Hook 注入/看护：Win+A 启动 ShellHost 后注入 `WinControlBar.Hook.dll`、总览状态映射、ShellHost 退出自动重注、legacy 优雅混合、退出接管不杀 Hub 管理的 ShellHost
- [ ] HKCU `WinControlBar.Hub` 自启写入/幂等/UNINSTALL 移除/注销登录后拉起；确认不改旧 `WinControlBar` 值、不写 HKLM/服务/计划任务
- [ ] App 安装目录升级/回滚：升级后 `deployments.json` 恢复、pending/队列清空；回滚旧包按 README 恢复可用
- [ ] 真实 Provider 通过 App 审批部署到 Hook 渲染与事件闭环（另一 agent VM E2E），含非法 publish/越权负向
- [ ] High Contrast（镜像缺主题包）— **NOT-RUN**；DPI 150%、触屏/笔/多指针、完整 hover/pressed/focus 视觉矩阵 — **NOT-RUN/有限**
- [ ] legacy Provider 被强杀且未 retire 的陈旧行 — **已知 FAIL 边界**；草稿损坏/截断 UI 与完整故障注入矩阵仅逻辑/源码测试

## E. 收尾

- [x] 关于页保持空白；包内与新增文档无外部项目/许可/归属信息；未改写历史 docs
- [x] 未 git commit、未 push；大包位于 `.runtime/` 忽略目录；本轮只修改允许写范围（scripts、RELEASE-v4/CHECKLIST、README、新增 review/测试报告追加、artifacts/build、.runtime）
- [x] 冒烟测试脚本不写字节码、temp 状态目录位于包外并在结束后清理；日志只保留汇总，无 token
