# WinControlDeck v4 发布说明（原生 C# Hub + 薄 App，发布候选）

- 发布标识：`wincontrolbar-v4` / `releaseVersion 4.0.0`
- 发布形态：**原生 C# 纯运行时 Hub（`WinControlBar.Hub.exe`）+ 薄 WinUI App；App-only 部署；用户侧零 Python 依赖、无需单独安装 .NET**
- 本文对应候选包构建：`2026-12-28T16:32:49Z`（本地 `2026-12-29 00:32:49+08:00`）
- 源码状态：`HEAD=ed8675a64ce50dcdf7aeded211b9a49390704049`，构建时工作树 `dirty=true`（`dirtyCount=18`，含本轮 scripts/docs 改动与并行任务产物；见 manifest `source.dirtyPaths`）。**这是提交前候选包**：lead 提交后干净重建（`dirty=false`）并更新本节与第 1/2 节 hash。
- 脚本：[build-release.ps1](../scripts/build-release.ps1)、[verify-release.ps1](../scripts/verify-release.ps1)、[smoke-release.py](../scripts/smoke-release.py)、[包模板](../scripts/templates)
- 检查清单：[RELEASE-CHECKLIST-v4.md](RELEASE-CHECKLIST-v4.md)
- 专项评审：[v4-release-native-hub.md](reviews/v4-release-native-hub.md)、[v4-app-thin-lifecycle.md](reviews/v4-app-thin-lifecycle.md)、[hub-native-foundation.md](reviews/hub-native-foundation.md)、[hub-native-host.md](reviews/hub-native-host.md)、[hub-native-v4-runtime.md](reviews/hub-native-v4-runtime.md)、[hub-native-hook-supervisor.md](reviews/hub-native-hook-supervisor.md)、[hub-native-legacy-bridge.md](reviews/hub-native-legacy-bridge.md)
- 测试证据：[TEST-REPORT-v4.md](TEST-REPORT-v4.md)
- 构建/校验/冒烟日志：[release-native-build.log](../artifacts/build/release-native-build.log)（同 [release-v4-build.log](../artifacts/build/release-v4-build.log)）、[release-native-verify.log](../artifacts/build/release-native-verify.log)（同 [release-v4-verify.log](../artifacts/build/release-v4-verify.log)）、[release-native-smoke.log](../artifacts/build/release-native-smoke.log)（同 [release-v4-smoke.log](../artifacts/build/release-v4-smoke.log)）

> 大体积发布包位于被忽略的 `.runtime/release-v4/` 与 `.runtime/release-v4.zip`，不入库；仓库保存脚本、文档、日志与最终 Hook 产物。

## 1. 候选包构建与校验（本轮实测）

| 项目 | 实测值 |
|---|---|
| 构建命令 | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-release.ps1 -ExpectedHookSha256 B8A1916C…687E -OutputDir .runtime\release-v4 -LogFile artifacts\build\release-native-build.log -CreateZip`（`-HookDll` 默认已改为 `artifacts/build/WinControlBar.Hook-v4-p3-theme.dll`） |
| 构建结果 | exit 0；App `net10.0-windows` win-x64 self-contained publish，Hub `net10.0-windows` win-x64 self-contained publish 到独立临时目录后**只复制 5 个文件**到 `app/`，随后删除 Hub 临时目录与重复运行时/PDB |
| 包内 Hub 可运行性 | 构建脚本清空 `DOTNET_ROOT*` 后执行 `app/WinControlBar.Hub.exe --version` → `WinControlBar.Hub 0.1.0-foundation`（exit 0），证明共享 App 自带 .NET 运行时 |
| 包目录 | `.runtime/release-v4/`，共 **456 文件** = 454 payload + `RELEASE-MANIFEST.json` + `SHA256SUMS.txt`；目录合计 178,228,053 B，payload 178,052,252 B |
| 归档 | `.runtime/release-v4.zip` **67,669,703 B**，**456 条目**，SHA-256 `B0F2DF988B0211CF2C8C11274CD2972A3727F5DBC35AEC3E9901A0DC2F67B893` |
| Manifest | SHA-256 `718C362EDA718099DDFE51821062390CA21C7D798EECFE46683DBF41512081CE`，`manifestSchemaVersion=2`，`fileCount=454`，`totalBytes=178052252` |
| 只读校验 | 独立 `verify-release.ps1` **169 checks PASS**（exit 0）：manifest 闭集字段与组件、Hub 元数据、逐文件 bytes/SHA-256、SHA256SUMS、共享运行时、无 Python payload、无 About/外部信息、无凭据/日志/PDB |
| 原生 Hub 冒烟 | `python scripts\smoke-release.py --package-dir .runtime\release-v4` **127 checks PASS**（exit 0）：启动 READY、`hub.json`、catalog 4/8/5、status `csharp`、Provider 注册 201、publish 403、Provider 调管理 API 403、`PUT` 部署 201、snapshot 闭集与 `online:true`、Ctrl+Break 退出码 0 且清理发现文件、包目录 456 文件前后 SHA-256 完全一致 |
| 内容扫描 | 包内 `.py/.pyc/.pyo/.pdb/.log` 数量 0；About 命名条目 0；顶层旧 `hub/`、`sdk-v4/`、`examples/`、`resources/`、`controls/`、`launcher/`、`sdk/` 均不存在；无外部 URL/项目/许可/归属信息；无凭据或 64-hex 文本泄漏 |

> 冒烟脚本由开发/构建机的 Python 驱动，仅用标准库 `http.client` 与进程控制；被测包本身不调用 Python。

## 2. 候选包组件与 SHA-256

| 组件 | 版本 | 字节 | SHA-256 |
|---|---|---|---|
| App `app/WinControlBar.exe` | 11.26300.2612.2503 | 553,472 | `0B595FAE065D90A3CD4326A350B42F59C21B0DC9C00E5551E86FFA9E8DD4D55F` |
| App `app/WinControlBar.dll` | 11.26300.2612.2503（assembly；MCP server `-appv4`） | 1,034,240 | `4CFDAA73C2ED1220C78945E46DC828900DD7F2DCD2C854FA3F319522FE6986B9` |
| v4 Hook `app/WinControlBar.Hook.dll` | `WinControlBar.Hook-v4-p3-theme` | 1,260,032 | `B8A1916C1F24AFCD9E51919944E1F0320191FDB35975507CE150C379FB89687E` |
| Native Hub `app/WinControlBar.Hub.exe` | 0.1.0-foundation | 162,304 | `15A76C223572E3326AC48CE05C9A706583812BC5A020F521E9C66AE002E8B2CD` |
| Native Hub `app/WinControlBar.Hub.dll` | 0.1.0-foundation | 14,336 | `DE7351FC4E70941A4B556C302F07F340975E03C8ABE1B049F978E6059D8FA2C5` |
| Native Hub `app/WinControlBar.Hub.Core.dll` | 0.1.0-foundation | 423,936 | `E0F1DD52012C0C2BD84447BDF3BED28F3E9D1332B9BBE20604BEC87CBE39E709` |
| Native Hub `app/WinControlBar.Hub.deps.json` | 0.1.0-foundation | 28,135 | `8D37AA81E3ADC594A78A7F5EEF5594B9737CAF548DC7B59C743A847BCFF072F8` |
| Native Hub `app/WinControlBar.Hub.runtimeconfig.json` | 0.1.0-foundation | 430 | `691EEA4ACC165EFF0FC8F4900D38C7D2091887703F41BC108D301DF24F08469D`（与 App runtimeconfig 相同） |
| App `app/WinControlBar.deps.json` | 11.26300.2612.2503 | 33,246 | `BA005D51A80D896817677066C76CAFF36509982223F5BB4E11BB982F0B552121` |
| App `app/WinControlBar.runtimeconfig.json` | net10.0 / included `Microsoft.NETCore.App 10.0.0` | 430 | `691EEA4ACC165EFF0FC8F4900D38C7D2091887703F41BC108D301DF24F08469D` |
| legacy v2 catalog `app/renderer/catalog.json` | 2026.12.26.2 / schema 2 | 966 | `42FC1B1FBA4DBAD7E41A3BB2B90A67C952DE2F03AC0558FE7F0B3A46926119A0` |
| 包内 `README.md` | 4.0.0（原生 Hub 版） | 13,670 | `DD5EDCAAE9095E9B8009A0D34B80BF0A2536F9B8ADA1BF9205371517757D5F6D` |
| 包内 `KNOWN-LIMITATIONS.md` | 4.0.0 | 3,498 | `0415269670808109FFD7C852F98F16D77BA166F3FA740626602A19B0587FA248` |
| v4 model / catalog | schema 4 / `2026.12.27.1`；8 primitives / 5 templates；maxItemsPerGroup 5 / maxSlotsPerTemplate 5 | 编译内置于 `WinControlBar.Hub.Core.dll` | 见 manifest `models.v4` 与 `protocols.v4` |

说明：

- 本轮构建的 App exe/dll SHA-256 与上一版干净构建（`27A3CD8C…` / `469A70E6…`）不同，源于工作树源码/构建环境变化；App 版本号不变。待 lead 提交后干净重建会再次生成最终 exe/dll/manifest/zip hash，以最终构建日志为准。
- Manifest 的 `runtime`/`hub`/`protocols.v4` 记录 `hub: "csharp"`、`hubVersion: "0.1.0-foundation"`、`runtimeName: "wincontrolbar-hub-native"`、`deployment: "app-only"`、`hubDeployment: "app-shared-dotnet-runtime"`、`pythonRequired: false`、`dotnetInstallRequired: false`、`legacyV2RoutesRetained: true`、`legacyProviderPublishDefault: false`、`providerPublish: "permanently-forbidden"`、`deploymentAuthority: "app-only-manage-token"`。
- 旧 manifest 的 Python `sdk` / `hub/deckhub2` 字段与组件（`hub-main`、`hub-runtime-v4`、`sdk-v4`、`example-v4-demo`、`resource-catalog-v2` 等）已移除；`manifestSchemaVersion` 升级为 2，校验脚本同步。

## 3. 包结构与安装

```text
app/                                 自包含 x64 App + 最终 v4 Hook + renderer/catalog.json
  WinControlBar.exe / .dll / .deps.json / .runtimeconfig.json / .ico
  WinControlBar.Hook.dll             最终 v4 Hook（只读渲染器）
  WinControlBar.Hub.exe             原生 C# Hub 可执行
  WinControlBar.Hub.dll             Hub 入口程序集
  WinControlBar.Hub.Core.dll        Hub 核心程序集（校验/运行时/存储/Host/桥/看护）
  WinControlBar.Hub.deps.json       Hub 依赖清单（复用 App 自带 .NET 运行时）
  WinControlBar.Hub.runtimeconfig.json
  renderer/catalog.json             legacy v2 兼容 catalog
  coreclr.dll / hostfxr.dll / hostpolicy.dll / Microsoft.ui.xaml.dll / resources.pri / ...
README.md
KNOWN-LIMITATIONS.md
RELEASE-MANIFEST.json
SHA256SUMS.txt
```

**不再包含**：`hub/deckhub2/`、`sdk-v4/`、`examples/v4_demo/`、`resources/`、`run_hub_v4.py`、`run_v4_demo.py`、旧 `controls/`、`launcher/`、旧 `sdk/`；包内无任何 `.py` 文件，也不要求用户安装 Python 或 .NET。

安装/升级/回滚摘要（详细步骤见包内 `README.md`）：

1. 退出 App（新默认关闭窗口即退出）、停止旧 `WinControlBar.Hub.exe` 与旧 Provider；关闭控制中心以便更新后的 Hook 重新注入。
2. 备份旧安装目录（默认 `C:\Program Files\WinControlBar`）；将本包 `app\` 内容覆盖复制到安装目录，确认 5 个 `WinControlBar.Hub.*` 文件与 `WinControlBar.exe` 位于同一目录（不建子目录）。
3. 按 `RELEASE-MANIFEST.json` 核对 Hook、Hub、App 与 `renderer\catalog.json` 的 SHA-256。
4. 启动 `WinControlBar.exe` → **总览 → 后台服务 → 启动后台服务**。App 以 `WinControlBar.Hub.exe --background` 启动 Hub；成功后默认执行 `WinControlBar.Hub.exe autostart install`，仅写当前用户 `HKCU\...\Run\WinControlBar.Hub`。

## 4. 生命周期、控制面与权限语义

- **App（薄控制面）**：MCP/Agent 接入、草稿、导入导出、预览、审批、blueprint 生成与部署/升级/回滚均在 App 内。默认非驻留（`minimizeToTray=false`、`showTrayIcon=false`），关闭主窗口即退出 App、停止 MCP；不杀 Hub、不杀 Hub 管理的 ShellHost。启动 Hub 仅传 `--background`，不传 token/端口/状态目录；成功后按默认偏好安装每用户自启。
- **Hub（纯运行时）**：`WinControlBar.Hub.exe` 持有 Provider 租约/状态/事件队列、不可变部署存储（`deployments.json`，CAS revision、rollback、retire）、只读 `/v4/catalog`、`/v4/snapshot`、管理 `/control/v1/*`、Hook bridge 事件入口、proto2 legacy 桥、Hook 注入与 1.5 秒周期看护、状态 API。Hub 不运行 MCP、不存草稿、不做预览或审批、不调用 LLM。
- **首次与重启**：App 启动 Hub（`--background`）后，Hub 查找并注入已存在的 `ShellHost`（不启动它）；Win+A 打开控制中心即可被接管。Hub 重启只恢复已批准的不可变部署；pending、事件队列、租约与内存序号从 blueprint 初始状态重新开始。
- **关闭 App 后**：Hub、Hook、Provider 与已批准并部署的控件继续运行；MCP/Agent 的只读或草稿连接全部停止，不能生成草稿、预览、审批或部署；重新打开 App 后 MCP 回到默认关闭/只读状态，需要时重新授权草稿。后台常驻 Agent Gateway 不在本版本范围。
- **Provider 边界**：Provider 使用 `hub.json.token` 仅可注册（空体或 `{}`；带 `title/order` 等返回 422 `provider_metadata_forbidden`）、维护 online/租约、提交白名单运行时状态 patch、拉取事件。`POST /v4/providers/{id}/publish` 任意方法/请求体永久 `403 provider_publish_forbidden`；Provider 写凭据访问 `/control/v1/*` 返回 `403 token_role_forbidden`；修改静态 prop 返回 `422 state_field_forbidden`，修改 slot/kind 返回 409。已注册但未部署的 Provider 不产生可见控件。
- **App-only 部署**：只有 App 使用 `manageToken` 调用 `PUT /control/v1/deployments/{id}`（首建 201，升级 200）、rollback/retire 并持久化成功的 blueprint 才会被激活并出现在 snapshot；Provider 标题/顺序/分组/静态属性全部来自该部署。已部署 Provider 在注册并持有租约后 `online:true`。
- **Hook 边界**：`WinControlBar.Hook.dll` 只读 `hub.json.readToken` 与 `bridge.json.bridgeToken`，只消费只读 snapshot/catalog 并回传标准事件；不读 `manageToken` 或 Provider 写凭据，不执行脚本/XAML。
- **可选 Hub 开关**：`--background`（登录自启模式，无控制台）、`--no-hook`（关闭 Hook 看护，仅排障）、`--legacy-provider-publish`（**默认关闭**，仅启用冻结的 legacy `/v2/providers/*` 写入；永不影响 v4 发布禁令与管理 API 权限）。所有选项只能启动时指定，HTTP 不可改配置。

## 5. 安全边界与已知限制

- 仅本机 `127.0.0.1` 回环监听；每进程随机生成 Provider 写凭据 / 只读凭据 / 管理凭据 / bridge 凭据（256-bit hex），发现与状态文件仅当前用户 ACL；日志不记录凭据/请求响应体。普通回环 HTTP 无 TLS，属本机同用户信任模型，不防同用户恶意软件。
- MCP 默认关闭；开启后默认只读（3 个只读工具）；显式草稿权限只增加待审草稿工具，无批准、部署、安装、运行、停止或设备工具；关闭/重启回到只读/关闭。
- legacy v2 只读与桥接保持兼容，legacy provider 写入默认关闭；旧 provider 被强杀且未 retire 时可能残留陈旧 legacy 行，属既有边界。
- High Contrast 因测试镜像缺主题包仍为 NOT-RUN；DPI 150%、触屏/笔/多指针未验证；125% DPI 与 Light/Dark 已有实机记录。详见包内 `KNOWN-LIMITATIONS.md`。
- App“关于”页保持空白，包与文档无外部项目/许可/归属信息。
- **本轮未在 VM 上执行真实 App 启动按钮/Hook 注入/登录自启/关闭 App 后继续运行等实机 E2E**（由 lead/VM 任务负责）；本轮的实跑证据是打包、169 项只读校验与 127 项原生 Hub 运行时冒烟。

## 6. 验证证据（本轮实跑 + 既有专项记录）

本轮（发布脚本切换为原生 Hub）实跑：

- `build-release.ps1` exit 0；`app/WinControlBar.Hub.exe --version` 在清空 `DOTNET_ROOT*` 后输出 `WinControlBar.Hub 0.1.0-foundation`；verify **169 checks PASS**；smoke **127 checks PASS**；zip 打包 exit 0。
- 冒烟实测：`hub.json.runtime = "wincontrolbar-hub-native"`、`runtimeVersion = "0.1.0-foundation"`、`manageToken` 存在且与 `token`/`readToken` 互异；`/control/v1/status.runtime = "csharp"`；`GET /v4/catalog` 返回闭集 4/8/5；初始 status `providers=[]`；新 Provider `register` 返回 **201**（非 200，遵循 spec §5.1）；`publish` → `403 provider_publish_forbidden`；Provider 调 `/control/v1/status` → `403 token_role_forbidden`；`PUT /control/v1/deployments/smoke.deploy` rev1 base0 → 201 active；snapshot 闭集显示 `smoke.provider` `online:true`、group `smoke`（`v4.action_tile`）、item `go`（`v4.button`，`props={label:"Go",glyph:"\ue713"}`）；`CTRL_BREAK_EVENT` 后 exit 0 并删除自身 `hub.json`；Hub stdout/stderr 不含任何 token；456 个包文件前后 SHA-256 一致。
- 说明：`--no-bridge --no-log-file --no-hook` 用于隔离冒烟，因此本轮冒烟未覆盖 TCP proto2 桥与真实 Hook 注入/日志文件。

既有专项测试（来自各评审记录，本轮未重跑）：

- 原生 Hub：`hub-native-tests` 221 checks、`hub-v4-tests` 2094 checks、`hub-host-tests` 1041 checks、`hub-hook-tests` 376 checks、`hub-legacy-tests` 2305 checks（见 [hub-native-foundation.md](reviews/hub-native-foundation.md)、[hub-native-v4-runtime.md](reviews/hub-native-v4-runtime.md)、[hub-native-host.md](reviews/hub-native-host.md)、[hub-native-hook-supervisor.md](reviews/hub-native-hook-supervisor.md)、[hub-native-legacy-bridge.md](reviews/hub-native-legacy-bridge.md)）。
- 薄 App 生命周期与后台 Hub 控制面：`app-v4-lifecycle` 370/370、`app-v4-live` 19/19、`app-v4-l10n` 1848/1848、`app-v3-config` 45/45、`app-v4-deploy` 14/14、`app-v4-draft` 64/64、`app-v4-client` 18/18、`app-v3-mcp` 62/62 与 windows 55+231；App/Hub Release 构建 0 警告 0 错误（见 [v4-app-thin-lifecycle.md](reviews/v4-app-thin-lifecycle.md)）。
- 早期 v4 模型/客户端/Hook 原生测试与 VM 证据仍见 [TEST-REPORT-v4.md](TEST-REPORT-v4.md)。
