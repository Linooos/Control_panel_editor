# Review：v4 发布打包/校验/冒烟切换到原生 C# Hub + 薄 App

- 日期：2026-12-29
- 关联：[ADR 0007](../adr/0007-pure-runtime-hub-and-app-control-plane.md)、[Hub Runtime C# v1 Spec](../spec/hub-runtime-csharp-v1.md)、[v4-app-thin-lifecycle.md](v4-app-thin-lifecycle.md)、[RELEASE-v4.md](../RELEASE-v4.md)、[RELEASE-CHECKLIST-v4.md](../RELEASE-CHECKLIST-v4.md)
- 写范围：`scripts/**`、`docs/RELEASE-v4.md`、`docs/RELEASE-CHECKLIST-v4.md`、`docs/reviews/v4-release-native-hub.md`、`docs/TEST-REPORT-v4.md`（追加）、`README.md`、`artifacts/build/release-*`、`.runtime/release-v4*`。未修改 App/Hub/Hook/Python 源码、测试、其他评审或历史文档；未 git commit / push；未写外部项目信息；未使用 VM。

## 1. 结论

发布打包/校验/冒烟/包内说明已从“Python Hub + 随包脚本 SDK/示例”切换为“**原生 C# Hub + 薄 App，App-only 部署，用户侧零 Python 依赖、无需单独安装 .NET**”。本轮真实执行了打包、只读校验与原生 Hub 运行时冒烟：

- **构建**：`build-release.ps1 -CreateZip` exit 0；默认 Hook 改为 `artifacts/build/WinControlBar.Hook-v4-p3-theme.dll`，SHA-256 仍为 `B8A1916C…687E` 并核对通过。
- **Native Hub 部署形态**：Hub 独立 self-contained publish 到包外临时目录后，**只复制** `WinControlBar.Hub.exe`、`WinControlBar.Hub.dll`、`WinControlBar.Hub.Core.dll`、`WinControlBar.Hub.deps.json`、`WinControlBar.Hub.runtimeconfig.json` 到 `app/`；临时目录连同 Hub 自己的 `coreclr.dll` 等运行时与 PDB 全部删除，包内只有一份共享 `coreclr.dll`/`hostpolicy.dll`。清空 `DOTNET_ROOT*` 后包内 Hub `--version` 正常输出 `WinControlBar.Hub 0.1.0-foundation`。
- **候选包**（`HEAD=ed8675a64ce50dcdf7aeded211b9a49390704049`，`dirty=true`，`dirtyCount=18`，构建时间 `2026-12-28T16:32:49Z`）：
  - 456 文件 = 454 payload + manifest + SHA256SUMS；payload 178,052,252 B。
  - Manifest SHA-256 `718C362EDA718099DDFE51821062390CA21C7D798EECFE46683DBF41512081CE`（`manifestSchemaVersion=2`，`fileCount=454`）。
  - Zip 67,669,703 B，456 条目，SHA-256 `B0F2DF988B0211CF2C8C11274CD2972A3727F5DBC35AEC3E9901A0DC2F67B893`。
  - Native Hub：exe 162,304 B `15A76C22…E8B2CD`；dll 14,336 B `DE7351FC…8FA2C5`；Core 423,936 B `E0F1DD52…BE39E709`；deps 28,135 B `8D37AA81…FF072F8`；runtimeconfig 430 B `691EEA4A…F08469D`（与 App runtimeconfig 同 hash）。
  - App exe 553,472 B `0B595FAE…D4D55F`；App dll 1,034,240 B `4CFDAA73…E6986B9`；Hook 1,260,032 B `B8A1916C…FB89687E`；`app/renderer/catalog.json` 966 B `42FC1B1F…119A0`。
- **只读校验**：`verify-release.ps1` **169 checks PASS**（exit 0），覆盖 manifest 闭集/组件、Hub 原生元数据、逐文件 bytes/SHA、SHA256SUMS、共享 runtime、禁止旧 Python/legacy 路径与引用、无 About/外部信息、无凭据/日志/PDB。
- **运行时冒烟**：`smoke-release.py` **127 checks PASS**（exit 0），通过标准库 HTTP 验证 catalog（schema 4 / 8 primitives / 5 templates）、管理状态（`runtime=csharp`、`providers=[]`、无 token）、Provider 注册 201、Provider publish 永久 403、Provider 调管理 API 403、manageToken PUT 部署 201、snapshot 闭集且 `online:true`、deployments 列表与状态、`CTRL_BREAK_EVENT` 优雅退出（exit 0、清理 `hub.json`）、包目录 456 文件前后 SHA-256 完全一致、输出不含 token。
- **文档**：包内 `README.md` / `KNOWN-LIMITATIONS.md` 与仓库 `RELEASE-v4.md` / `RELEASE-CHECKLIST-v4.md` / 根 `README.md` 已改为原生 Hub + 薄 App 版本；包内与新增文档不含旧 Python payload 路径、外部 URL/项目/许可/归属或 About 内容。
- **候选性质**：工作树含本轮未提交 scripts/docs 与并行产物，manifest 如实记录 `dirty=true`；lead 提交后需干净重建并更新 hash（文档已明确标注）。

## 2. 改动清单

| 文件 | 改动 |
|---|---|
| `scripts/build-release.ps1` | 默认 `-HookDll` 改为 theme Hook；保留 `-ExpectedHookSha256` 校验；清 staging；新增 Hub publish 阶段（`dotnet publish src/hub-native/WinControlBar.Hub/WinControlBar.Hub.csproj -c Release -r win-x64 --self-contained true -o <包外临时目录>`），校验 5 个必需产物后只复制 5 个文件到 `app/`；删除临时目录与所有 PDB；断言 `app/WinControlBar.Hub*` 恰为 5 个；清空 `DOTNET_ROOT*` 验证包内 Hub `--version` 输出与源常量一致；移除 Python Hub/SDK/examples/resources/launchers 复制逻辑；断言包内无 `.py/.pyc/.pyo/.pyw` 与 PDB；manifest schema 升为 2：`runtime`/`hub`/`protocols.v4`/`components` 改为原生 Hub + App-only 元数据，移除 `sdk` 字段与旧 Python 组件；日志/摘要增加 Hub 文件 hash。 |
| `scripts/verify-release.ps1` | 改为新包结构校验：manifest schema 2 与旧 `sdk` 字段缺失；`runtime.hub=csharp`、`deployment=app-only`、`pythonRequired=false`、`dotnetInstallRequired=false`；`hub` 元数据（name/runtime/runtimeName/version/deployment/runtimeSharing/路径/providerPublish/deploymentAuthority 等）；协议 v4 runtime/deploymentMode；`models.v4` 4/8/5 与 limits 5/5；旧 Python 组件 id 必须不存在；required 组件换为 13 项（含 `native-hub-exe/assembly/core/deps/runtimeconfig`）；`app/WinControlBar.Hub*` 恰为 5 文件；app 内无嵌套 `hub/`/`native-hub/`；全包仅一份 `coreclr.dll`/`hostpolicy.dll`；Hub runtimeconfig 与 App 同为 `net10.0` + included `Microsoft.NETCore.App` 版本一致且无 `framework` 引用；Hub deps 引用 Hub dll + Core dll；x64 PE 检查覆盖 App exe/dll、Hook、Hub exe/dll，Core 为合法 managed PE（AnyCPU）；顶层只允许 `app/README.md/KNOWN-LIMITATIONS.md/manifest/SHA256SUMS`；显式禁止旧顶层路径、任何路径段 `hub/sdk-v4/examples/controls/launcher/launchers/sdk/native-hub/__pycache__`、任何 `.py/.pyc/.pyo/.pyw/.pdb/.log`；文档/catalog 不得引用旧 Python payload；无 About 命名条目、文档/manifest 无 URL/项目/许可/About 文本；凭据扫描补充 `manageToken`/`deployments.json` 等。 |
| `scripts/smoke-release.py` | 完全重写为原生 Hub 冒烟：不再 import 包内 SDK、不再运行包内 Python 脚本；用 `app/WinControlBar.Hub.exe --version/--help` 与 `--state-dir <temp> --no-hook --no-bridge --no-log-file --port 0 --catalog-file <pkg>/app/renderer/catalog.json` 启动（非 background 以读 READY 行）；清空 `DOTNET_ROOT*`/`PYTHONPATH`；线程读 stdout/stderr 防阻塞；校验 READY/hub.json/端口/pid/发现文件/tokens 格式与互异（不打印 token）；标准库 `http.client` 严格请求与闭集 JSON 断言；覆盖 catalog、snapshot、status、角色负向、register、publish 403、Provider 调管理 API 403、manageToken 部署 201、部署后 snapshot/deployments/status、Provider 读 snapshot；`CREATE_NEW_PROCESS_GROUP` + `CTRL_BREAK_EVENT` 优雅停止并断言 exit 0/清理 `hub.json`；断言 Hub 输出不含 token；包目录前后 456 文件大小+SHA-256 快照一致。 |
| `scripts/templates/README-RELEASE.md` | 全面重写：包内容仅为 `app/`（含同目录 5 个 Hub 文件共享 App runtime）+ 文档/manifest/sums；安装/升级/回滚；首次打开 App 总览→后台服务→启动→默认每用户 Run 自启；关闭 App 后 Hub/Hook/已批准控件继续、重开 App 管理；MCP/Agent/草稿/审批在 App 内，App 关闭后 Agent 只读/草稿断开、重开恢复默认安全状态（MCP 关闭/只读）；Provider 只能注册/上报/拉取事件，不能发布/改控件；仅 App 审批并部署 blueprint 生效；Hook 只读；`--background`、`--no-hook`、`--legacy-provider-publish`（默认关闭）等 CLI；数据目录与升级保留；安全边界与故障排查；无 Python/单独 .NET 安装要求。 |
| `scripts/templates/KNOWN-LIMITATIONS.md` | 全面更新：High Contrast NOT-RUN、DPI 150%/触屏等未验证、125% 记录；后台服务/Hook 看护未在 VM 实机验证、无停止按钮、强制结束残留发现文件下次覆盖、自启需 VM 复验；App 关闭语义；Hub 重启仅恢复部署（pending/队列/租约/seq 清空）；Provider 权限边界且包不含 SDK/示例；legacy 默认只读兼容与强杀陈旧行；M2 退役；Windows 11 x64；MCP 兼容范围；同用户信任模型；长期计划项。 |
| `docs/RELEASE-v4.md` | 重写为原生 Hub 候选发布说明：候选包 dirty 状态与后续干净重建提示；实际构建/校验/冒烟数字与组件 hash；新包结构；生命周期/控制面/权限语义；安全边界；实跑证据与既有测试记录。 |
| `docs/RELEASE-CHECKLIST-v4.md` | 重写为原生 Hub 候选检查清单：A 打包/只读校验实跑、B 冒烟 127 项、C 既有专项测试（未重跑）、D VM 实机/最终干净构建待办（含 High Contrast/150%/legacy 强杀未关闭）、E 收尾。 |
| `README.md`（根） | 重写为原生 C# Hub + 薄 App 的架构/角色/仓库目录/发布包结构与构建校验冒烟命令；移除旧 Python `run_hub` 快速开始；说明 `src/deckhub2`、`src/sdk`、`examples` 仅行为参考且不入包。 |
| `docs/reviews/v4-release-native-hub.md` | 本报告。 |
| `docs/TEST-REPORT-v4.md` | 末尾追加“原生 C# Hub + 薄 App 发布候选打包验证（2026-12-29）”一节。 |
| `artifacts/build/release-native-*.log`、`release-v4-{build,verify,smoke}.log` | 本轮构建、169 项校验、127 项冒烟完整日志；`release-v4-build.log`/`release-v4-smoke.log` 已覆盖为原生版，新增 `release-v4-verify.log`。 |
| `.runtime/release-v4/`、`.runtime/release-v4.zip` | 新候选包与归档（忽略目录，不入库）；替换旧包。 |

## 3. 脚本契约与实现要点

### 3.1 build-release.ps1

- 保持 Windows PowerShell 5.1 / PowerShell 7 兼容（脚本为纯 ASCII）；`Set-StrictMode -Version 2.0`、`$ErrorActionPreference='Stop'`。
- 旧 Hub/SDK/示例/资源复制全部删除；模板不再需要 Python 启动脚本或 SDK 初始化文件。
- Publish 环境保持原样：`DOTNET_ROOT=.runtime\dotnet`、`DOTNET_CLI_HOME=.runtime\dotnet-home`、`NUGET_PACKAGES=.runtime\nuget`、遥测关闭。
- App publish 参数保持原样：`-c Release -p:Platform=x64 -r win-x64 --self-contained true -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -o <staging>/app`。
- Hub publish 输出到 `.runtime/hub-publish-stage-<guid>`（不在包内，结束/异常 finally 清理）；复制后检查 `WinControlBar.Hub*` 集合严格等于 5 个文件。
- 验证包内 Hub 独立可运行时不依赖开发机 SDK：临时移除进程级 `DOTNET_ROOT`/`DOTNET_ROOT_X64`/`DOTNET_ROOT(x86)`，执行 `app/WinControlBar.Hub.exe --version` 并断言等于 `WinControlBar.Hub <HubCommandLine.Version>`，随后恢复环境变量。
- Manifest schema 2 关键字段：
  - `runtime`: `hub=csharp`、`hubVersion=0.1.0-foundation`、`hubRuntimeName=wincontrolbar-hub-native`、`deployment=app-only`、`hubDeployment=app-shared-dotnet-runtime`、`pythonRequired=false`、`dotnetInstallRequired=false`。
  - `hub`: exe/dll/core/deps/runtimeconfig 路径、`deployment=app-only`、`runtimeSharing=app-self-contained-dotnet`、`legacyV2RoutesRetained=true`、`legacyProviderPublishDefault=false`、`providerPublish=permanently-forbidden`、`deploymentAuthority=app-only-manage-token`。
  - `protocols.v4`: `runtime=csharp`、`runtimeVersion=0.1.0-foundation`、`deploymentMode=app-only`、`providerPublish=permanently-forbidden`；`protocols.legacyV2.catalogPath=app/renderer/catalog.json`。
  - `components`: `app-exe/app-assembly/hook/app-deps/app-runtimeconfig/app-catalog-v2` + `native-hub-exe/native-hub-assembly/native-hub-core/native-hub-deps/native-hub-runtimeconfig` + `release-readme/known-limitations`，共 13 项；旧 `sdk` 字段与旧组件 id 移除。
- `models.v4` 从 `V4Catalog.cs`/`ControlV4Validator.cs` 解析：schema 4、8 primitives、5 templates、maxItemsPerGroup 5、maxSlotsPerTemplate 5；`hub.version/runtimeName` 从 `HubOptions.cs` 解析；未改源码。

### 3.2 verify-release.ps1

- 只读、不写包；不依赖包内脚本运行时。
- PE 检查修正：`WinControlBar.Hub.Core.dll` 为 AnyCPU（PE32）托管程序集，并非 x64 PE；因此 App exe/dll、Hook、Hub exe/dll 做 x64 PE 校验，Core 做有效 managed PE（0x14C/0x8664）校验。这是本轮校验首跑发现的唯一误判，已修正并复跑全通过。
- 显式禁止的路径段包括 `hub/sdk-v4/examples/controls/launcher/launchers/sdk/custom-controls/authoring/native-hub/__pycache__`；显式禁止顶层 `hub/sdk-v4/examples/resources/run_hub_v4.py/run_v4_demo.py/controls/launcher/launchers/sdk`；任何位置的 `.py/.pyc/.pyo/.pyw/.pdb/.log` 均失败。
- 共享 runtime 校验：包内仅 `app/coreclr.dll` 与 `app/hostpolicy.dll` 各一份；Hub runtimeconfig 的 `includedFrameworks` 必须含 `Microsoft.NETCore.App`、无 `framework` 键、`tfm` 与 App 相同、`Microsoft.NETCore.App` 版本与 App 相同。
- About/外部信息：包内任何路径段含 `about` 失败；`README.md`/`KNOWN-LIMITATIONS.md`/`RELEASE-MANIFEST.json` 出现 `http(s)://`、代码托管域名、许可证/Copyright/版权所有/项目主页/原作者、独立单词 `About`/`AboutPage` 均失败。脚本含中文正则，已改为 `\uXXXX` 转义以保持纯 ASCII，兼容 Windows PowerShell 5.1 按 ANSI 读取无 BOM 脚本的限制。
- 凭据/日志文件名扫描新增 `manageToken`/`manage_token`/`deployments.json`；文本 64-hex 检查排除 manifest/SHA256SUMS 与 `app/` 下非 runtimeconfig/renderer 的二进制/JSON 清单。

### 3.3 smoke-release.py

- 仅用 Python 标准库（`http.client`、`subprocess`、`queue`、`signal` 等）；`sys.dont_write_bytecode = True`，`PYTHONDONTWRITEBYTECODE=1`；不向包内写入任何文件。
- 运行环境移除 `DOTNET_ROOT*`、`PYTHONPATH`、`PYTHONHOME`，设 `DOTNET_MULTILEVEL_LOOKUP=0`；cwd 为临时状态目录，避免任何相对路径产物落在包内。
- 默认 `--no-bridge --no-log-file --no-hook --port 0`，显式传 `--catalog-file <pkg>/app/renderer/catalog.json` 使 legacy v2 catalog 可用并与 manifest 校验；不传 `--legacy-provider-publish`（验证默认关闭）。
- 启动方式为普通控制台模式（非 `--background`）以读取 `WCB-HUB2-READY <state-dir> port=<n> catalog=available`；测试仍断言 `hub.json` 字段完整与 control status。
- 响应体严格 JSON 解析并核对闭集键：catalog 顶层 4 键、snapshot 顶层/provider/group/item 各键、status 顶层与 `bridge`/`hook`/`deployments`/`providers[]` 键、register 响应键、deployment record 键（首建无 `rollbackOf`）、deployments 列表键。
- 停止使用 `subprocess.CREATE_NEW_PROCESS_GROUP` + `Popen.send_signal(signal.CTRL_BREAK_EVENT)`，等待 15s；实测 exit 0 且 Hub 自行删除 `hub.json`。finally 中兜底强杀（若有），随后清理状态目录并对比包快照。
- 失败输出仅打印断言标签/异常类型，不打印任何 token；若附 Hub 输出尾部会先将 token 值替换为 `[redacted]`。

## 4. 实测证据

### 4.1 日志

- [release-native-build.log](../../artifacts/build/release-native-build.log)（同 [release-v4-build.log](../../artifacts/build/release-v4-build.log)）：build exit 0；最后摘要含 manifest/zip/Hook/App/Hub/Core/catalog hash。
- [release-native-verify.log](../../artifacts/build/release-native-verify.log)（同 [release-v4-verify.log](../../artifacts/build/release-v4-verify.log)）：`RELEASE VERIFY: PASS (169 checks)`，exit 0。
- [release-native-smoke.log](../../artifacts/build/release-native-smoke.log)（同 [release-v4-smoke.log](../../artifacts/build/release-v4-smoke.log)）：`127 [PASS]`，exit 0。

### 4.2 关键实测输出

- 构建日志：
  - `Packaged native Hub --version OK without DOTNET_ROOT: WinControlBar.Hub 0.1.0-foundation`
  - `Hub stage produced its own runtime (not copied): coreclr.dll count=1`
  - `Hub files in app/ : WinControlBar.Hub.Core.dll, WinControlBar.Hub.deps.json, WinControlBar.Hub.dll, WinControlBar.Hub.exe, WinControlBar.Hub.runtimeconfig.json`
  - `Final Hook SHA-256: b8a1916c1f24afcd9e51919944e1f0320191fdb35975507ce150c379fb89687e (1260032 bytes)`
  - `Manifest SHA-256 : 718c362eda718099ddfe51821062390ca21c7d798eecfe46683dbf41512081ce`
  - `Payload files/bytes: 454 / 178052252`
  - `Zip archive: .runtime/release-v4.zip (67669703 bytes, sha256 b0f2df988b0211cf2c8c11274cd2972a3727f5dbc35aec3e9901a0dc2f67b893)`
- 校验摘要：`files: 456 (178052252 payload bytes)`、`hook sha: b8a1…687e`、`hub exe: 15a76c22…e8b2cd`；全部 169 项 PASS（包括 `app/WinControlBar.Hub.Core.dll is a valid managed PE image (AnyCPU/x64)`、`app/ carries exactly the five native Hub files (no Hub runtime/PDB duplicates)`、`no Python source or bytecode files anywhere in package`、`no About-named files or resources in package`、`package docs/manifest contain no external URLs, project, license or About-page info`、`no token / credential patterns in text files`）。
- 冒烟摘要：127 PASS；关键行：
  - `native Hub started and printed WCB-HUB2-READY`
  - `hub.json runtime is wincontrolbar-hub-native`
  - `control status runtime is csharp`
  - `GET /v4/catalog` 8 primitives / 5 templates / schema 4
  - `POST /v4/providers/smoke.provider/register with provider token returns 201`
  - `Provider POST /v4/providers/smoke.provider/publish returns 403` + `provider_publish_forbidden`
  - `Provider token GET /control/v1/status returns 403` + `token_role_forbidden`
  - `manageToken PUT /control/v1/deployments/smoke.deploy rev1 returns 201`
  - `snapshot provider comes from deployment and is online (registered)`
  - `snapshot item props equal the approved blueprint props`
  - `Hub handled CTRL_BREAK_EVENT and exited` / `Hub graceful exit code is 0` / `Hub removed its own hub.json discovery on graceful shutdown`
  - `Hub stdout/stderr output contains none of the token values`
  - `package files before/after: 456`

### 4.3 与任务书字面的差异（按实际契约）

1. **`hub.json.runtime`**：任务书要求断言 `runtime=csharp`；实际 spec §2.4 与 Hub `DiscoveryPublisher` 写出的 `hub.json.runtime` 是 `wincontrolbar-hub-native`，而 `/control/v1/status.runtime` 才是 `csharp`。未改源码；冒烟同时断言 `hub.json.runtime == "wincontrolbar-hub-native"` 与 `status.runtime == "csharp"`。
2. **Provider 首次注册状态码**：任务书写 `-> 200`；spec §5.1 与 `V4Runtime.RegisterProvider` 实际对新注册返回 **201**（已存在才 200）。冒烟严格断言首次注册 201。
3. **`GET /v4/catalog` 的 limits**：catalog 闭集顶层只有 `schemaVersion/catalogVersion/primitives/templates`，没有 `limits` 字段；limits 位于 manifest `models.v4`（maxItemsPerGroup=5、maxSlotsPerTemplate=5），冒烟对此断言并验证 catalog 内容。
4. **Core.dll 架构**：`WinControlBar.Hub.Core.dll` 为 AnyCPU 托管 PE32，不是 x64 PE；verify 单独用 managed PE 校验，其余 App/Hook/Hub exe/dll 仍严格 x64 PE。
5. **可选开关**：冒烟以 `--no-bridge --no-log-file --no-hook` 隔离运行，因此未在冒烟中覆盖 proto2 TCP bridge、bridge.json/bridgeToken、日志轮转与真实 Hook 注入；这些由既有 `hub-legacy-tests`/`hub-host-tests`/`hub-hook-tests` 与后续 VM 实机负责。

## 5. 未完成项与风险

| 编号 | 风险/未完成项 | 说明与后续 |
|---|---|---|
| R1 | **候选包为 dirty 构建** | `HEAD=ed8675a…` 但 scripts/docs 未提交且工作树有其他 agent 产物，manifest 记录 `dirty=true,dirtyCount=18`；本轮 App exe/dll hash 与上一版干净构建不同。lead 提交后必须干净重建，更新 `RELEASE-v4.md`/检查清单/本报告中的 App exe/dll、manifest、zip 与文件字节数。 |
| R2 | **VM 实机 E2E 未在本任务执行** | 真实 App 点击“启动后台服务”+ `--background`、关闭 App 后 Hub/Hook/控件继续、MCP 断开与重开恢复、HKCU 自启写入/登录拉起、Hook 注入/看护/退出接管、升级/回滚与 Provider→Hook 真实闭环均未在本轮跑；由 lead/VM agent 按检查清单 D 节验证。 |
| R3 | **共享 runtime 的版本耦合** | Hub 不携带自己的运行时，依赖 App publish 的 `coreclr.dll/hostfxr.dll/hostpolicy.dll` 与 `Microsoft.NETCore.App 10.0.0`；verify 已核对两份 runtimeconfig 的 tfm/includedFramework 版本一致，但未来升级 App 目标框架或 Windows App SDK 时需同步重建并校验。 |
| R4 | **构建机需要 `.runtime/dotnet`，冒烟驱动需要 Python** | 用户侧零 Python/无需单独 .NET；但 scripts 的 build 依赖仓库本地 SDK 路径 `.runtime\dotnet\dotnet.exe`，smoke 由构建/开发机 Python 标准库驱动。这是测试工具依赖，不是包运行时依赖。 |
| R5 | **`--no-bridge/--no-log-file/--no-hook` 冒烟范围** | 未覆盖 TCP bridge、bridge.json/bridgeToken、日志文件与真实 Hook supervisor/autostart install；后者会写真实 HKCU，本任务刻意未触碰注册表。 |
| R6 | **旧脚本模板仍在仓库** | `scripts/templates/run_hub_v4.py`、`run_v4_demo.py`、`sdk_wcb_init.py` 未删除（任务允许范围未要求删除，但构建脚本已不再引用/复制它们）；若 lead 希望彻底清理可在后续提交删除，注意同步 manifest/verify 无引用。 |
| R7 | **既有未验证/已知边界** | High Contrast（镜像缺主题包）NOT-RUN；DPI 150%、触屏/笔/多指针未验证；legacy provider 强杀未 retire 的陈旧行仍为已知边界；详见 `KNOWN-LIMITATIONS.md`。 |

## 6. 复现命令

```powershell
# 1) 打包 + zip（默认 theme Hook；ExpectedHookSha256 可选）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-release.ps1 `
  -ExpectedHookSha256 B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E `
  -OutputDir .runtime\release-v4 -LogFile artifacts\build\release-native-build.log -CreateZip

# 2) 独立只读校验
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\verify-release.ps1 `
  -PackageDir .runtime\release-v4 `
  -ExpectedHookSha256 B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E `
  | Tee-Object artifacts\build\release-native-verify.log

# 3) 原生 Hub 运行时冒烟
python scripts\smoke-release.py --package-dir .runtime\release-v4 `
  | Tee-Object artifacts\build\release-native-smoke.log
```

本轮实测退出码：构建 0、校验 0、冒烟 0。
# 最终状态补记

上述候选包（`ed8675a`、`dirty=true`、Hub `0.1.0-foundation`）以及随后 `6fda224`、`ef42e4d`、`65c0acd` 的中间包均为迭代过程记录。最终包由提交 `462b9de` 在干净工作树重建（`dirty=false`，`builtAtUtc=2026-12-29T13:11:52Z`）：WinExe GUI Hub `1.0.0` 无窗口自启、控件组 UI/部署管理与多组合并、Row 模板固定高度、legacy `flex-fill`、Provider 大组与分割线、底部任务管理器右侧静态 `•••`、pending 正常着色与滑条 latest-wins 合并均包含；最终 Hook `WinControlBar.Hook-v4-p5-1.dll` SHA-256 `896CFDEFC609869C2EACCFA99CC3D182F0FAB02E502DE8FF53BA1372EA166746`（1,289,216 B），verify **169 PASS**、smoke **127 PASS**。最终 hashes/包结构见 [RELEASE-v4.md](../RELEASE-v4.md)；VM 实机证据见 [v4-cc-activity-latest-wins.md](v4-cc-activity-latest-wins.md)、[v4-p5-vm-verification.md](v4-p5-vm-verification.md)、[v4-ui-merge-e2e.md](v4-ui-merge-e2e.md)、[v4-native-e2e.md](v4-native-e2e.md)、[v4-native-remaining.md](v4-native-remaining.md)。
