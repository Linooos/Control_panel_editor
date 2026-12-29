# WinControlDeck v4 发布检查清单（原生 C# Hub + 薄 App）

- 适用：`wincontrolbar-v4` / `releaseVersion 4.0.0`；**原生 C# Hub + 薄 App，App-only 部署，用户侧零 Python**
- 最终包源码：`HEAD=462b9de59f436de78934160a7ec64ab6fb4ae37f`，构建时 `dirty=false`，构建于 `2026-12-29T13:11:52Z`（本地 `2026-12-29 21:11:52+08:00`）
- 工具：[build-release.ps1](../scripts/build-release.ps1)、[verify-release.ps1](../scripts/verify-release.ps1)、[smoke-release.py](../scripts/smoke-release.py)、[templates/](../scripts/templates)
- 日志：[release-native-build.log](../artifacts/build/release-native-build.log) / [release-v4-build.log](../artifacts/build/release-v4-build.log)、[release-native-verify.log](../artifacts/build/release-native-verify.log) / [release-v4-verify.log](../artifacts/build/release-v4-verify.log)、[release-native-smoke.log](../artifacts/build/release-native-smoke.log) / [release-v4-smoke.log](../artifacts/build/release-v4-smoke.log)
- 发布说明：[RELEASE-v4.md](RELEASE-v4.md)；专项评审：[v4-release-native-hub.md](reviews/v4-release-native-hub.md)、[v4-cc-activity-latest-wins.md](reviews/v4-cc-activity-latest-wins.md)、[v4-p5-vm-verification.md](reviews/v4-p5-vm-verification.md)

## A. 本轮打包与只读校验（实跑）

- [x] `build-release.ps1 -CreateZip` exit 0；默认 Hook 为 `artifacts/build/WinControlBar.Hook-v4-p5-1.dll`，`-ExpectedHookSha256` 匹配 `896CFDEF…66746`；包内无第二份 Hook
- [x] staging 清空后重新发布 self-contained x64 App（`net10.0-windows`，win-x64，0 警告/0 错误由构建输出确认）；删除 App PDB
- [x] Native Hub 以 `dotnet publish src/hub-native/WinControlBar.Hub/WinControlBar.Hub.csproj -c Release -r win-x64 --self-contained true` 发布到独立临时目录；**只复制** `WinControlBar.Hub.exe/.dll/.Core.dll/.deps.json/.runtimeconfig.json` 到 `app/`；临时目录（含 Hub 自己的 `coreclr.dll` 等运行时与 PDB）已删除，包内只有一份 `coreclr.dll`/`hostpolicy.dll`
- [x] 清空 `DOTNET_ROOT*` 后包内 `app/WinControlBar.Hub.exe --version` exit 0 → `WinControlBar.Hub 1.0.0`（`Invoke-Capture` 对 WinExe GUI 可执行改用同步重定向进程并等待退出）；VM 实机验证 `--version/--help/autostart status/install/remove` 在终端管道输出正常、无窗口弹出
- [x] `app/` 内 `WinControlBar.Hub*` 文件恰为 5 个；App 自带 runtime（coreclr/hostfxr/hostpolicy/WinUI/WAR）完整；Hub runtimeconfig 与 App 同为 `net10.0` + included `Microsoft.NETCore.App 10.0.0`，无独立 framework 下载引用
- [x] `renderer/catalog.json` 与源 `renderer/catalog/catalog.json` hash 一致（`10E5E970…FC08A`，legacy 2026.12.29.1 / schema 2；含 frame/justify 与 `flex-fill`）
- [x] 包内文档已改写为原生 Hub 版：首次启动后台服务/每用户 Run 自启、关 App 后继续、MCP/Agent 随 App 停止与恢复只读、Provider 仅注册/上报/拉取事件、仅 App 审批部署生效、`--background/--no-hook/--legacy-provider-publish`、无 Python/.NET 单独安装、安全边界与已知限制更新
- [x] 包结构：`app/` + `README.md` + `KNOWN-LIMITATIONS.md` + `RELEASE-MANIFEST.json` + `SHA256SUMS.txt`；**不存在** `hub/`、`sdk-v4/`、`examples/`、`resources/`、`run_hub_v4.py`、`run_v4_demo.py`、`controls/`、`launcher/`、`sdk/`
- [x] 包内 `.py/.pyc/.pyo/.pdb/.log` 数量 0；docs/catalog 不含 Python Hub/旧 SDK payload 引用；无 About 命名文件/资源、无外部 URL/项目/许可/归属信息
- [x] manifest（schema 2）包含 `runtime.hub=csharp`、`runtime.deployment=app-only`、`hub.version=1.0.0`、`hub.executable/assembly/coreAssembly/depsJson/runtimeConfigJson`、`providerPublish=permanently-forbidden`、`deploymentAuthority=app-only-manage-token`、`models.v4`（4/8/5，max 5/5）；旧 `sdk` 与 Python 组件已移除
- [x] 最终包：456 文件（454 payload + manifest + SHA256SUMS），payload 178,126,136 B；manifest SHA-256 `17769CE5BEDB43B7CB0F178916CB282205A8E2BE1653348F07BC35A54B54B51E`；`SHA256SUMS.txt` 覆盖除自身外全部文件并含 manifest
- [x] 独立只读校验 **169 checks PASS**；含 reparse/重复路径、组件 bytes/SHA、全文件清单双向核对、SHA256SUMS、x64/managed PE、共享 runtime、禁止路径、凭据扫描
- [x] zip：67,698,665 B，456 条目，SHA-256 `1F6A49D149F5BB59E0BF702E57859ABA43B1C425AB4D6AB4F4FFDA06CD199945`

## B. 原生 Hub 运行时冒烟（实跑，127 checks PASS）

- [x] 临时状态目录（包外）启动 `app/WinControlBar.Hub.exe --state-dir <tmp> --no-hook --no-bridge --no-log-file --port 0 --catalog-file <pkg>/app/renderer/catalog.json`，读取 READY 行（非 `--background`），不打印 token
- [x] 等待 `hub.json`：`api/proto=2`、`runtime="wincontrolbar-hub-native"`（发现文件值；控制 API 为 `runtime="csharp"`）、`runtimeVersion=1.0.0`、pid/port/url 匹配、`hubInstanceId` 32 hex、`token/readToken/manageToken` 均 64-hex 且互异、`catalogAvailable=true` 且 catalogVersion/catalogHash 匹配打包文件；`--no-bridge` 无 `bridge.json`、`--no-log-file` 无 `hub.log`
- [x] `GET /v4/catalog`（readToken）200：闭集键 `schemaVersion/catalogVersion/primitives/templates`；schema 4、catalogVersion `2026.12.27.1`、8 primitives、5 templates、`v4.action_tile` action 槽必填且支持 `v4.button`；manifest 限额 5/5
- [x] 角色负向：catalog 无 token 401、manageToken 403；snapshot 无 token 401、manageToken 403；status 用 readToken 403（Provider 写 token 亦 403 `token_role_forbidden`）
- [x] 初始 `GET /control/v1/status`（manageToken）200：闭集键，`ok=true`、`name=wincontrolbar-hub-native`、`runtime=csharp`、`runtimeVersion=1.0.0`、`runtimeApiVersion=1`、`providers=[]`、`deployments.active=0`、`legacyProviderPublish=false`、`bridge.enabled=false`、`hook.enabled=false`、v4/legacy catalog 可用；响应无 token
- [x] 初始 `GET /v4/snapshot`（readToken）200：闭集顶层、schema 4、`providers=[]`、`truncated=false`、seq 非负
- [x] Provider `POST /v4/providers/smoke.provider/register` body `{}` → **201**，闭集响应含 `ok/provider/online/created/leaseEpoch=1/leaseTtlSec=6.0/leaseExpiresAt`，无 title/order
- [x] Provider 写 token `POST /v4/providers/smoke.provider/publish`（合法组与 `{}`）均 403 `provider_publish_forbidden`；snapshot 仍无 provider（未部署不显示）
- [x] Provider 写 token `GET /control/v1/status` → 403 `token_role_forbidden`；Provider/readToken `PUT /control/v1/deployments/...` 均 403 `token_role_forbidden`
- [x] manageToken `PUT /control/v1/deployments/smoke.deploy`（revision 1 / baseRevision 0 / UTC `approvedAt` / `approvedBy=release-smoke` / provider `smoke.provider` title `Smoke Provider` order 100 / 1 个 `v4.action_tile` group `smoke` / button `go` slot action label Go glyph `\ue713`）→ **201** active，记录含 digest/activatedAt/blueprint，无 rollbackOf
- [x] 部署后 `GET /v4/snapshot`：seq 增长、`truncated=false`、恰好 1 个 provider `smoke.provider` `online=true`；provider/group/item 均闭集键；group `smoke` template `v4.action_tile`；item `go` slot action kind `v4.button` stateRev 0 props `{label:"Go",glyph:"\ue713"}`（无 pending/ackOpId）
- [x] `GET /control/v1/deployments` 1 条 active rev1；部署后 status `deployments.active=1/retired=0/revisionsRetained=1`，provider `smoke.provider` online/registered leaseEpoch 1 leaseExpiresAt>0；Provider 写 token 带 `?provider=` 只读 snapshot 正常
- [x] `CTRL_BREAK_EVENT`（`CREATE_NEW_PROCESS_GROUP`）优雅退出：exit 0，Hub 删除自身 `hub.json`；Hub stdout/stderr 不含任何 token
- [x] 冒烟前后包目录 456 文件大小 + SHA-256 完全一致

## C. 专项测试

- [x] 原生 Hub：`hub-native-tests` 227、`hub-v4-tests` 2094、`hub-host-tests` 1044、`hub-hook-tests` 376、`hub-legacy-tests` 2393 checks（[foundation](reviews/hub-native-foundation.md)、[v4 runtime](reviews/hub-native-v4-runtime.md)、[host](reviews/hub-native-host.md)、[hook supervisor](reviews/hub-native-hook-supervisor.md)、[legacy/bridge](reviews/hub-native-legacy-bridge.md)、[runtime fixes](reviews/hub-native-runtime-fixes.md)）
- [x] 薄 App 生命周期/控件组 UI/部署管理：`app-v4-lifecycle` 370/370；`app-v4-live` 21/21；`app-v4-l10n` 2060/2060；`app-v3-config` 45/45；`app-v4-deploy` 21/21；`app-v4-draft` 64/64；`app-v4-client` 18/18；`app-v3-mcp` 55/55 与 231/231；App/Hub Release 0 警告 0 错误（最终日志 `app-next-*`、`v5-hub-*`、`hub-fix-*`；[v4-app-thin-lifecycle.md](reviews/v4-app-thin-lifecycle.md)、[v4-app-rowframes-providergroups.md](reviews/v4-app-rowframes-providergroups.md)、[v4-controls-ui-plan.md](reviews/v4-controls-ui-plan.md)、[v4-deployment-management-ui.md](reviews/v4-deployment-management-ui.md)、[v4-multigroup-deployment.md](reviews/v4-multigroup-deployment.md)）
- [x] 原生 C++（guest MSVC）：v2 catalog 1336、layout 4291、snapshot 987、outbox 5018；v4 model 437、control 512、snapshot 314、primitives 544 全 PASS；Hook 构建 exit 0（[v4-legacy-rowframes-flexfill.md](reviews/v4-legacy-rowframes-flexfill.md)、[v4-hook-rowframes-groups-global-activity.md](reviews/v4-hook-rowframes-groups-global-activity.md)）
- [x] 早期 v4 模型/客户端/Hook 原生测试与 VM 证据见 [TEST-REPORT-v4.md](TEST-REPORT-v4.md)

## D. VM 实机与最终干净构建

- [x] **干净提交后重建**：`build-release.ps1 -CreateZip`（`dirty=false`）成功，verify 169 PASS、smoke 127 PASS；最终 hashes 已更新到 `RELEASE-v4.md` 与本节
- [x] 从安装目录实际启动 `WinControlBar.Hub.exe --background`：原生进程运行、`hub.json` `runtime=wincontrolbar-hub-native`、status `runtime=csharp`、Hook 注入 ShellHost 并显示已连接（`docs/reviews/v4-native-e2e.md`）
- [x] App 关闭（默认非驻留，X 即退出）后 Hub 进程仍在、`/control/v1/status` 仍 200、已部署控件与 Provider 继续；App 无 47893 监听/无托盘残留；重开 App 显示 Hub 运行中并可继续管理
- [x] 真实 Hook 注入：Hub 启动后注入 ShellHost，Hook `v4_poll_connected`、Control Center 渲染部署组；App 不再额外启动自身注入 watcher（自动化+实机无重复注入）
- [x] HKCU `WinControlBar.Hub` 自启安装/幂等/移除/查询；仅写当前用户 Run，无 secrets、不改旧 `WinControlBar`；App 总览开关可删/装
- [x] **真实重启后的每用户自启**：重启登录后未手动启动，Hub 由 explorer 通过 Run 自动拉起、runtime=csharp、active=1 从磁盘恢复、Hook 注入 ShellHost 并连接、App 与 Python 未自启；修复 WinExe 后再次重启，Hub 为 GUI 子系统且**无 Windows Terminal/控制台或可见窗口**（[v4-native-remaining.md](reviews/v4-native-remaining.md) §2、[v4-ui-merge-e2e.md](reviews/v4-ui-merge-e2e.md) §3）
- [x] **native 模式退出/重新接管**：真实点击后 config true→false→true，退出接管时 Hook 还原原生拖拽/磁贴，重新接管在同一 Hub/ShellHost 上重新挂载 v4 行，Hub/ShellHost/App PID 不变（[v4-native-remaining.md](reviews/v4-native-remaining.md) §3）
- [x] **控件组 UI 精简**：仅“预览”“已部署”两分区；每个控件组独立圆角标签卡，大标题=组功能名、小 muted ID、短状态徽标/Provider 行，无模板原语名称、无 `v4.*` 代码、无长说明；About 空白（[v4-ui-merge-e2e.md](reviews/v4-ui-merge-e2e.md) §4、`v4-ui-03-controls-top.png`、`v4-ui-06-about-blank.png`）
- [x] **同 Provider 多草稿合并**：真实 App UI 第二张草稿并入已有部署，对话框显示 `更新部署 power_preview · 第 2 版 · 共 2 个控件组`，Hub rev2 active 两组、snapshot/Hook 两组；Fan 滑块 commit 后 Provider patch ack、动态值 70%（[v4-ui-merge-e2e.md](reviews/v4-ui-merge-e2e.md) §5、`v4-merge-03/04/05*.png`、`v4-polish-08..11-*.png`）
- [x] **已部署回滚**：对话框显示当前版与可选旧版（native3 回归截图 `当前：第 2 版` + `第 1 版`），提交后 Hub rev3 active `rollbackOf=1` 仅保留一组，CC 恢复一行、App 一卡、新提示“已回滚…”，顶部无旧审批提示（[v4-ui-merge-e2e.md](reviews/v4-ui-merge-e2e.md) §6、Follow-up、`v4-polish-12..16-*.png`）
- [x] **已部署停用**：确认框安全默认取消；确认后 Hub retired rev3、active=0、snapshot providers=[]、Hook 移除两行、App 空态与四草稿保留、Provider 仍在线；旧审批提示已清，空态显示“批准并部署后会显示在这里。”（[v4-ui-merge-e2e.md](reviews/v4-ui-merge-e2e.md) §7、Follow-up、`v4-polish-17..19-*.png`）
- [x] **native legacy v2 混合**：显式 `--legacy-provider-publish` 下热态两轮 201 publish、legacy 行/磁贴/状态显示、retire 后恢复 v4 均 PASS；冷启动首轮曾出现 publish 已接受但有效窗口内未显示，C# Hub bridge 探针证明非空帧约 107ms 已发出，定位 Hook 侧首次刷新/latest-only mailbox，未改 Hook，列已知边界（[v4-native-remaining.md](reviews/v4-native-remaining.md) §4、[hub-native-runtime-fixes.md](reviews/hub-native-runtime-fixes.md) §2）
- [x] **v4 Row 固定高度与垂直居中**（[v4-p5-vm-verification.md](reviews/v4-p5-vm-verification.md) §3–4）：App UIA 草稿帧 42/48/42/48 与模板元数据一致，已部署/预览含 info_row 60；CC 像素实测 A 两组 slider rows=42、offline tile rows=48、info row=60；中心偏差 ≤1.5px，内容不撑高行。
- [x] **Provider 大组与分割线**：App 已部署 A 两 groups 同一大容器、Provider 头在线行/回滚/停用仅一次，跨 Provider 1px 线且无首尾线；CC 同 Provider 组距 4px 无分割线，跨 Provider分割线 y=507/624 各1px、上下各8px；offline B/C 保持大组和 dim 行（`v5-app-deployed-providers-*`、`v5-cc-provider-groups-light.png`）。
- [x] **全局等待徽标 / 不强制单飞行 / 布局不变（v5 迭代，v6 已改为静态底部三点并取消 pending 变灰）**：延迟 ack provider 实测 toggle 与 slider commit 重叠：Provider 两个 worker 重叠 1.385s，均 ack，Hook `pending=2→1→0`；唯一 24×24 徽标 1/2/3 点周期（9/18/27 accent px），位于顶层 overlay，不占行流；目标控件 x/y/w/h 全程不变；最后一个 ack 后徽标消失（§5、`v5-activity-*`、`v5-activity-metrics.txt`）。
- [x] **最新 CC 交互 v6**（[v4-cc-activity-latest-wins.md](reviews/v4-cc-activity-latest-wins.md) §4）：指示器改为任务管理器右侧纯黑静态 `•••`，无圆/底色/边框，idle 无新增像素，footer 差分仅 36 px（3 个约 3×3 的点）；Power pending 填充保持 `(0,91,168)`、Fan pending 保持 accent 蓝 `(0,95,184)`，不再像 offline 变浅/变灰；真实延迟 provider 下第一拖 60 发 commit、pending 中第二拖 80 仅 queued，首条 ack(60) 后界面仍 80 并以新 opId 自动提升发送 80，二次 ack 后落定权威 80，footer 三点全程一次 show/一次 hide。v6 native：`v4_model` 505、`v4_control` 512、`v4_snapshot` 314、`v4_primitives` 547/0 全 PASS；最终 Hook 即该 VM 候选 `896CFDEF…66746`（1,289,216 B）。
- [x] **Provider 头管理动作回归**：回滚 rev3→rev4 `rollbackOf=2`，App 新提示/草稿保留；停用 offline `offline_tiles retired`，计数 5→3，Hook `sections=2 groups=3` 重挂成功（§6、`v5-manage-*`）。
- [x] **legacy `flex-fill` 实机**：catalog `2026.12.29.1`，三行均 42px、连续 stride42；fill-4 单元 24/160/36/36、三 gap 均 34.0px、首左=1105=row.x、末右=1463=row.right；fill-1 左右各 161px 居中；fixed-1 24+8+254+8+64=358、gap8；真实事件到 Provider，retire 恢复 v4（§7、[v4-legacy-rowframes-flexfill.md](reviews/v4-legacy-rowframes-flexfill.md)、`v5-legacy-flexfill-light.png`）。
- [x] 真实 Provider 通过 App 审批确认框部署（`power_preview` → `s1s2.demo`，revision 1）；Provider `publish` 403、改静态 `label` 422、调管理 API 403；Hook 渲染组；toggle/滑块 commit ack 与状态更新；Provider 注册仅 `{}`（带 title 422）
- [x] App 总览“启动后台服务”首次拉起：真实点击后 <0.5s 出现 `WinControlBar.Hub.exe --background` 子进程（由 App 启动、无窗口），`runtime=csharp`、`hook.injected=true`、部署从磁盘恢复 active=1、Provider 自动重注册、Overview 变运行中；随后重启事件闭环、CC 重开正常（[v4-native-e2e.md](reviews/v4-native-e2e.md) §3.10，`artifacts/e2e/v4-native-20..23-*`）
- [x] Hub 优雅停止后 App“启动后台服务”按钮首次拉起、ShellHost 自行退出后 Hub 自动重新注入、重开 App/CC 恢复（[v4-native-e2e.md](reviews/v4-native-e2e.md) §3.9–3.10）
- [ ] App 完整安装包升级/回滚旧包：自动测试与真实 UI revision 回滚已覆盖；替换安装新版 App/Hub 的完整升级流程未单独实机；Hub 重启后部署恢复与回滚新 revision 已实机
- [ ] DPI 150%：测试镜像 Settings 仅提供 100%/125%，强制注册表仍被钳到 125%（DPI 120），环境不可达；125% PASS。High Contrast、触屏/笔/多指针按用户决定本轮不做
- [ ] legacy Provider 冷态首轮未在 retire 前显示（Hook 侧 latest-only mailbox/首次刷新边界，见上）；被强杀且未 retire 的陈旧行属既有边界；草稿损坏/截断 UI 与完整故障注入矩阵仅逻辑/源码测试
- [ ] 最终 P5 新几何/Provider 分割线/全局徽标/legacy flex-fill 的 VM 实测仅 Light/100%；Dark、125% 及其它 DPI 的新几何由主题资源和自动测试覆盖，未逐项实机。CC 注入窗口 UIA 不可读，CC 几何以截图像素+Provider/Hub/Hook 日志实测，App 以 UIA+截图实测。
- [ ] 全局徽标日志仅打印 `active=1` 初始 show 与最终 hide，实测并发 `pending=2` 可见于 Hook snapshot 日志/Provider 两个 worker/截图徽标持续；未单独打印 `active=2` 过渡日志（观察项，不影响功能）。

## E. 收尾

- [x] 关于页保持空白；包内与新增文档无外部项目/许可/归属信息；未改写历史 docs
- [x] 已本地提交；未 push（无 remote）；大包位于 `.runtime/` 忽略目录
- [x] 冒烟测试脚本不写字节码、temp 状态目录位于包外并在结束后清理；日志只保留汇总，无 token
