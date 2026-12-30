# WinControlDeck v4 发布说明（原生 C# Hub + 薄 App）

- 产品版本：**`0.0.1`**（唯一来源：仓库根 [`version.json`](../version.json)；GitHub Release tag 为 `v0.0.1`）
- 发布通道：`wincontrolbar-v4`（当前 v0.0.1 最终实测见下方“0.1”；第 1–6 节保留产品版本 `4.0.0` 的历史基线）
- 发布形态：**原生 C# 纯运行时 Hub（`WinControlBar.Hub.exe`）+ 薄 WinUI App；App-only 部署；用户侧零 Python 依赖、无需单独安装 .NET**
- 以下第 1–6 节为历史基线（产品版本 `4.0.0`）实测，对应旧构建：`2026-12-29T17:14:20Z`（本地 `2026-12-30 01:14:20+08:00`）
- 历史基线源码状态：`HEAD=e0d40bf35357a0148ff38826d510defb8f8e9a33`，构建时工作树 `dirty=false`（干净提交；本文件与构建日志的最终记录随后作为文档证据提交，不改变已构建包的源码提交标识）
- 脚本：[build-installer.ps1](../scripts/build-installer.ps1)（一键生成 MSI）、[build-release.ps1](../scripts/build-release.ps1)、[verify-release.ps1](../scripts/verify-release.ps1)、[smoke-release.py](../scripts/smoke-release.py)、[包模板](../scripts/templates)

> 大体积发布包与本地构建/验证日志位于被忽略的本地目录（`.runtime/`、`artifacts/`），不入库；仓库保存脚本与项目文档。

## 0. 产品版本与 App 内更新（v0.0.1 起）

- **版本单一来源**：根 `version.json`（`{ "version": "0.0.1" }`）。`WinControlBar.App.csproj` 求值时解析它，写入 `ProductVersion`/`Version`/`InformationalVersion`（`0.0.1`）、`AssemblyVersion`/`FileVersion`（`0.0.1.0`），并关闭 `IncludeSourceRevisionInInformationalVersion`。App 通过 `Services/AppVersion.cs` 读取并规范化：`Current = "0.0.1"`、`Display = "v0.0.1"`；关于页与设置页版本均动态显示，不再硬编码。MSI `ProductVersion` 用数值 `0.0.1`，由 `build-installer.ps1`/`build-release.ps1` 从 `version.json` 解析，`-ReleaseVersion x.y.z` 仍可覆盖候选构建；`WinControlBar.Installer.wixproj` 无参回退 `0.0.1`。
- **不改内部版本**：Native Hub 的 runtime API 版本保持 `1.0.0`（`WinControlBar.Hub --version` 输出不变），v4 schema 保持 4，legacy catalog 与 v4 catalog 版本不变。`manifest.release` 仍为发布通道名 `wincontrolbar-v4`；`manifest.releaseVersion`/`manifest.app.projectVersion` 来自脚本解析的 `version.json`。
- **手动更新检查**：设置页“软件更新”卡片固定请求 GitHub 官方仓库的 `releases/latest`，匿名、无 cookie/token、15 秒元数据超时、响应上限 1 MiB；拒绝 draft/prerelease 与非稳定 `v?x.y.z` tag，忽略 v0 基线，按数值比较。只接受官方仓库 `releases/download/` 的 MSI（固定名优先，兼容版本限定名）与 `.sha256` 资产 URL；要求 SHA-256 来自 `.sha256` 资产（≤16 KiB）或 GitHub asset digest，缺失/非法/不一致一律失败关闭。
- **下载与安装**：下载目标 `%LOCALAPPDATA%\WinControlBar\updates\<version>\WinControlBar-Setup-x64.msi`，先写 `.part`，校验大小（≤250 MiB 且等于 Release 声明值）与 SHA-256 后原子替换并写 `.sha256`；已有文件哈希匹配可复用，不匹配则替换。仅在下载校验成功后弹出默认“取消”的确认框，用户确认后以 `msiexec /i <msi> /passive /norestart` 启动安装并退出 App；启动失败保留 App 显示友好错误。发布 Release 时需上传 `WinControlBar-Setup-x64.msi` 及 `WinControlBar-Setup-x64.msi.sha256`（或保证 GitHub asset digest 存在），tag 为 `vX.Y.Z`。
- **验证**：纯 BCL 的 `UpdatePolicy`/`UpdateModels`/`UpdateService` 由 `.runtime/update-tests` 控制台 harness 覆盖版本/tag、数值比较、URL 白名单、资产选择、校验和解析、HTTP 状态/超时/大小限制、下载/替换/拒绝安装与 `msiexec` 参数；日志 `.runtime/version-update-tests.log`。App 编译与 MSI 构建记录见本地 `artifacts/build/app-update-build.log` 与 `artifacts/build/updater-installer-build.log`。

## 0.1 v0.0.1 最终包实测（当前）

- 源码状态：`HEAD=5fee0f2e72e9a3708369c3fc7b7a915f384ec7f2`，构建时工作树 `dirty=false`；`builtAtUtc=2026-12-30T09:25:06Z`（本地 `2026-12-30 17:25:06+08:00`）。本节的最终文档提交不改变已构建包内记录的源码提交。
- 构建命令：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -SkipHookBuild -HookDll artifacts\build\WinControlBar.Hook-v4-p5-1.dll -IncludeZip -DotnetExe .runtime\dotnet\dotnet.exe`（exit 0；日志 `.runtime/final-v001-build.log`，ignored）。

| 产物 | 最终实测 |
|---|---|
| 包目录 `.runtime/release-v4/` | **457 文件** = 455 payload + `RELEASE-MANIFEST.json` + `SHA256SUMS.txt`；目录合计 177,834,103 B，payload 177,659,299 B |
| 归档 `.runtime/release-v4.zip` | **67,881,076 B**，**457 条目**，SHA-256 `97E655DEE685F52F8D65874A5D3D51252D2C26EF0F5EBEF3422BA16D9BB1E69E` |
| Manifest `RELEASE-MANIFEST.json` | SHA-256 `CF254F8DB85B6E39C2D2EE6B4F6EFB8F2555A94163D83A24914D31A8E1042614`，`manifestSchemaVersion=2`，`releaseVersion=0.0.1`，`fileCount=455`，`totalBytes=177659299` |
| MSI `dist/WinControlBar-Setup-x64.msi` | **56,241,602 B**，SHA-256 `09415196010F4F1019F422955FA01206B6940BC1CC299B4C17C8B3BB24E76556`；同名 `.sha256` 与之一致；COM 读取 `ProductName=WinControlBar`、`Manufacturer=Linooos`、`ProductVersion=0.0.1`，UpgradeCode 保持原 GUID |
| 只读校验 | 独立 `verify-release.ps1 -ExpectedHookSha256 896C…6746` **172 checks PASS**、0 fail（`.runtime/final-v001-verify.log`，ignored） |
| 原生 Hub 冒烟 | `python scripts\smoke-release.py` **127 checks PASS**、0 fail（`.runtime/final-v001-smoke.log`，ignored）；冒烟前后包文件数保持 457 |

最终包组件：

| 组件 | 版本 | 字节 | SHA-256 |
|---|---|---|---|
| App `app/WinControlBar.exe` | 0.0.1（FileVersion 0.0.1.0） | 325,120 | `8552E078127D4951316574181875CF204681770E8A2B87EDA861B35957880FAC` |
| App `app/WinControlBar.dll` | 0.0.1（assembly；MCP server version 同为 0.0.1） | 972,800 | `60DBAA8F7F04F72978598A343F92C75D21B176D763E2883C49CA174CAC930B33` |
| App `app/WinControlBar.deps.json` | 0.0.1 | 33,220 | `655003E0E47EE9D4022E1F9B8022A4E7E98558489A4A3CB080BF8F3601CECDC6` |
| App `app/WinControlBar.runtimeconfig.json` | 0.0.1 | 430 | `691EEA4ACC165EFF0FC8F4900D38C7D2091887703F41BC108D301DF24F08469D` |
| v4 Hook `app/WinControlBar.Hook.dll` | `WinControlBar.Hook-v4-p5-1` | 1,289,216 | `896CFDEFC609869C2EACCFA99CC3D182F0FAB02E502DE8FF53BA1372EA166746` |
| Native Hub `app/WinControlBar.Hub.exe` | 1.0.0（内部 runtime API，不随产品版本变化） | 162,304 | `072FDAEEA9C7F6939E5750B17F854D9F43CD7AAAB347CF8299F0538768E1FDE0` |
| Native Hub `app/WinControlBar.Hub.dll` | 1.0.0 | 14,848 | `798BDA9BFE838E41EEA07C5A7D81FBB76950ECD19DA616F684669CF2B189C873` |
| Native Hub `app/WinControlBar.Hub.Core.dll` | 1.0.0 | 474,624 | `078885AC849D5632E7B4D32D5FE037979C34978A5183EF85525E71F0D9C09CAF` |
| Native Hub `app/WinControlBar.Hub.deps.json` | 1.0.0 | 28,135 | `CF2550B032B161484F556443FC2350F6A583A3EC4D995084E7051336E59A81C3` |
| Native Hub `app/WinControlBar.Hub.runtimeconfig.json` | 1.0.0 | 430 | `691EEA4ACC165EFF0FC8F4900D38C7D2091887703F41BC108D301DF24F08469D` |
| legacy v2 catalog `app/renderer/catalog.json` | 2026.12.29.1 / schema 2 | 1,386 | `10E5E97057042CA6706AFBF45F61E79136EE1F859A2738BAE24DD68A57CFC08A` |
| GPLv3 `app/LICENSE.txt` | GPL-3.0-only | 35,147 | `8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903` |
| 包内 `README.md` | 0.0.1 | 16,746 | `D70ED2D3DC1BFE98BE658D3B89D896A4AF9ED206A0B88CA8FC3584A1773B2A34` |
| 包内 `KNOWN-LIMITATIONS.md` | 0.0.1 | 5,527 | `7E443192B933292B4DA35F3C136EC5869B90A31F2E1542B3AB9123E029B46C77` |
| 用户图标 `app/WinControlBar.ico` | 用户提供蓝白开关，保持未重绘 | 41,895 | `91AEE467EBEDE02017101545E3655B385F3CFE6042D313C1D2AA6C57D7C4F7DD` |

版本与功能核对：

- 同一提交的 App 程序集 `FileVersion=0.0.1.0`、`ProductVersion=0.0.1`；MSI `ProductVersion=0.0.1`；manifest `app.projectVersion=0.0.1`、`app.mcpServerVersion=0.0.1`、`releaseVersion=0.0.1`；内部 Hub runtime API 仍为 `1.0.0`，v4 schema 仍为 4，legacy catalog 仍为 `2026.12.29.1`。Hub 冒烟、catalog 4/8/5、Provider 注册/权限、部署 snapshot、退出清理等仍全部通过。
- **MCP 功能编辑者**：`initialize.result.instructions` 描述角色、Provider 职责、工作流和审批边界；只读档 4 工具（含 `wcb_authoring_guide`），草稿档 11 工具（含 `provider_backend_propose`）；`wcb_catalog_describe` 返回 v4 作者目录；`wcb_status.level` 返回真实档位。MCP 集成 harness **61 checks PASS**。
- **受管 Provider**：App 审批显示后端路径/位置/缺失警告，部署成功后计算 SHA-256 并写 Hub runtime；Hub Supervisor 自动启动、8s 启动超时、总计 3 次尝试、1s/2s 退避、30s 健康复位、hash 不匹配 `needs_approval`、耗尽 `failed` 时 snapshot `groups:[]`，App 显示本地化状态与失败重试。App Provider/UI harness **220 checks PASS**；Hub 状态机/Store harness **157 checks PASS**、真实 Hub 进程+Provider e2e **192 checks PASS**、HubApplication 生命周期 **28 checks PASS**；归档 Hub v4/native/legacy/Hook 套件分别 2094/227/2393/376 PASS（host 归档 1044 项中 2 项为本机已安装 legacy catalog 的环境漂移）。
- **版本与更新**：纯 BCL 更新 harness **203 checks PASS**（检查状态、稳定 tag 比较、官方 URL/资产/校验和、fake HTTP 下载与原子替换、取消、损坏/错哈希拒绝、`msiexec` 参数）；GitHub 公开 `releases/latest` 当前返回 404（尚无 Release），真实资产下载、UAC 安装与跨版本升级尚未执行。
- **图标**：遵循用户“别改我的图标”，本次最终发布没有修改 `src/WinControlBar/WinControlBar.ico`、`docs/assets/wincontrolbar-icon.png`、logo、README 或截图；最终包内 ico 与用户选定的蓝白开关图哈希一致。
- **验收边界**：最终自动构建/校验/冒烟、MCP/更新/Provider 纯逻辑与 Hub 真实进程验证均通过。本次主机 VM 因 `VMAuthdService` 未运行且当前会话无法提权启动而未完成最终包的 VM 安装、Settings 更新卡及 Provider 状态/重试的可视点击验收；相关 Review 记录保存在本地 ignored `local_archive/docs/reviews/`，不把未执行的实机检查写成通过。

## 1. 历史基线包构建与校验（产品版本 4.0.0 实测）

| 项目 | 实测值 |
|---|---|
| 构建命令 | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -SkipHookBuild -HookDll artifacts\build\WinControlBar.Hook-v4-p5-1.dll -IncludeZip -DotnetExe .runtime\dotnet\dotnet.exe`：调用 `build-release.ps1` 生成 App/Hub 发布目录与 zip，再以 WiX Toolset v5 生成 MSI；日志 `.runtime/icon-installer-final.log` 同步到 `artifacts/build/release-v4-build.log` |
| 构建结果 | exit 0；App `net10.0-windows` win-x64 self-contained publish，Hub `net10.0-windows` win-x64 self-contained publish 到独立临时目录后**只复制 5 个文件**到 `app/`，随后删除 Hub 临时目录与重复运行时/PDB |
| 包内 Hub 可运行性 | 构建脚本清空 `DOTNET_ROOT*` 后以同步重定向进程执行 `app/WinControlBar.Hub.exe --version` → `WinControlBar.Hub 1.0.0`（exit 0），证明共享 App 自带 .NET 运行时；WinExe GUI 子系统下 `Invoke-Capture` 改用 `ProcessStartInfo` 管道并等待退出，不再被 PowerShell 异步返回误导 |
| 包目录 | `.runtime/release-v4/`，共 **457 文件** = 455 payload + `RELEASE-MANIFEST.json` + `SHA256SUMS.txt`；目录合计 177,661,885 B，payload 177,486,972 B |
| 归档 | `.runtime/release-v4.zip` **67,821,803 B**，**457 条目**，SHA-256 `7B7BD6A8AD2B7E77B24D8F600ABDFB69A4B2B2A70DAD76851C12355BAFCA5EF4` |
| Manifest | SHA-256 `32B33A5A7059F9902BCCBF972E7DE05D7534956A531068EE03DF3297C7F29633`，`manifestSchemaVersion=2`，`fileCount=455`，`totalBytes=177486972` |
| 只读校验 | 独立 `verify-release.ps1` **172 checks PASS**（exit 0）：manifest 闭集字段与组件、Hub 元数据、逐文件 bytes/SHA-256、SHA256SUMS、共享运行时、无 Python payload、GPLv3 文本与作者/仓库归属、无凭据/日志/PDB |
| 原生 Hub 冒烟 | `python scripts\smoke-release.py --package-dir .runtime\release-v4` **127 checks PASS**（exit 0）：启动 READY、`hub.json`、catalog 4/8/5、status `csharp`、Provider 注册 201、publish 403、Provider 调管理 API 403、`PUT` 部署 201、snapshot 闭集与 `online:true`、Ctrl+Break 退出码 0 且清理发现文件、包目录 457 文件前后 SHA-256 完全一致 |
| 内容扫描 | 包内 `.py/.pyc/.pyo/.pdb/.log` 数量 0；顶层旧 `hub/`、`sdk-v4/`、`examples/`、`resources/`、`controls/`、`launcher/`、`sdk/` 均不存在；`app/LICENSE.txt` 为 GNU GPLv3 完整文本；包内 README/KNOWN 含作者 Linooos、源码仓库与 GPLv3 归属，无额外未知 URL；无凭据或 64-hex 文本泄漏 |

> 冒烟脚本由开发/构建机的 Python 驱动，仅用标准库 `http.client` 与进程控制；被测包本身不调用 Python。

## 2. 最终包组件与 SHA-256

| 组件 | 版本 | 字节 | SHA-256 |
|---|---|---|---|
| App `app/WinControlBar.exe` | 11.26300.2612.2503（含新项目图标） | 325,632 | `A2DAF76F0B49C99E3009DDD17AF7831D399695E9E6F68933A3B4F59EAF910B44` |
| App `app/WinControlBar.dll` | 11.26300.2612.2503（assembly；含关于页；MCP server `-appv4`） | 847,360 | `2205F51745600330F3B0D84BA7A12C1060FFA07D096DE2007C6721301CFEF7E3` |
| v4 Hook `app/WinControlBar.Hook.dll` | `WinControlBar.Hook-v4-p5-1` | 1,289,216 | `896CFDEFC609869C2EACCFA99CC3D182F0FAB02E502DE8FF53BA1372EA166746` |
| Native Hub `app/WinControlBar.Hub.exe` | 1.0.0（WinExe GUI 子系统） | 162,304 | `AF57B5E7BAE0A804FB5701DB632DA5D8CA71683CC1FA1901324D9ACD73F687DD` |
| Native Hub `app/WinControlBar.Hub.dll` | 1.0.0 | 14,848 | `3D0ADB5E805E9084BFD89074BD645A35EEC5B1166CF333A822B247632573D14A` |
| Native Hub `app/WinControlBar.Hub.Core.dll` | 1.0.0 | 429,056 | `60158E68F4AF72CE5ED879927D3427BF95BA80B9EAD14098FDE1BA81BC13C035` |
| Native Hub `app/WinControlBar.Hub.deps.json` | 1.0.0 | 28,135 | `CF2550B032B161484F556443FC2350F6A583A3EC4D995084E7051336E59A81C3` |
| Native Hub `app/WinControlBar.Hub.runtimeconfig.json` | 1.0.0 | 430 | `691EEA4ACC165EFF0FC8F4900D38C7D2091887703F41BC108D301DF24F08469D`（与 App runtimeconfig 相同） |
| App `app/WinControlBar.deps.json` | 11.26300.2612.2503 | 33,246 | `BA005D51A80D896817677066C76CAFF36509982223F5BB4E11BB982F0B552121` |
| App `app/WinControlBar.runtimeconfig.json` | net10.0 / included `Microsoft.NETCore.App 10.0.0` | 430 | `691EEA4ACC165EFF0FC8F4900D38C7D2091887703F41BC108D301DF24F08469D` |
| legacy v2 catalog `app/renderer/catalog.json` | 2026.12.29.1 / schema 2 | 1,386 | `10E5E97057042CA6706AFBF45F61E79136EE1F859A2738BAE24DD68A57CFC08A` |
| GPLv3 `app/LICENSE.txt` | GPL-3.0-only | 35,147 | `8CEB4B9EE5ADEDDE47B31E975C1D90C73AD27B6B165A1DCD80C7C545EB65B903` |
| 包内 `README.md` | 4.0.0（原生 Hub 版） | 15,585 | `9B7D82C7EA6BE32CE3CD993EE4FCB9F942A785F989A535E2E601B65170337898` |
| 包内 `KNOWN-LIMITATIONS.md` | 4.0.0 | 5,527 | `7E443192B933292B4DA35F3C136EC5869B90A31F2E1542B3AB9123E029B46C77` |
| v4 model / catalog | schema 4 / `2026.12.27.1`；8 primitives / 5 templates；maxItemsPerGroup 5 / maxSlotsPerTemplate 5 | 编译内置于 `WinControlBar.Hub.Core.dll` | 见 manifest `models.v4` 与 `protocols.v4` |

说明：

- Manifest 的 `runtime`/`hub`/`protocols.v4` 记录 `hub: "csharp"`、`hubVersion: "1.0.0"`、`runtimeName: "wincontrolbar-hub-native"`、`deployment: "app-only"`、`hubDeployment: "app-shared-dotnet-runtime"`、`pythonRequired: false`、`dotnetInstallRequired: false`、`legacyV2RoutesRetained: true`、`legacyProviderPublishDefault: false`、`providerPublish: "permanently-forbidden"`、`deploymentAuthority: "app-only-manage-token"`。
- 旧 manifest 的 Python `sdk` / `hub/deckhub2` 字段与组件（`hub-main`、`hub-runtime-v4`、`sdk-v4`、`example-v4-demo`、`resource-catalog-v2` 等）已移除；`manifestSchemaVersion` 升级为 2，校验脚本同步。

## 3. 包结构与安装

```text
app/                                 自包含 x64 App + 最终 v4 Hook + renderer/catalog.json
  WinControlBar.exe / .dll / .deps.json / .runtimeconfig.json / .ico
  LICENSE.txt                         GNU GPLv3 完整协议文本（关于页许可信息）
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

**推荐安装方式：MSI 安装程序**（`installer/WinControlBar.Installer.wixproj` + `installer/Package.wxs`，WiX Toolset v5）：

- 一条命令构建：`powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1`，流程为原生 Hook（可 `-SkipHookBuild` 复用已有产物）→ `build-release.ps1` 生成 `.runtime\release-v4\app` → WiX 打包；最终产物 `dist\WinControlBar-Setup-x64.msi` 与 `.sha256`（4.0.0 实测 56,188,365 B，SHA-256 `6bbf7a97af913160e80736f7d4ca8be4d23d665747887a52549738e8fcdbaa6a`）。
- per-machine x64，默认安装到 `C:\Program Files\WinControlBar`，由用户确认 UAC；提供 `WixUI_InstallDir` 向导；安装结束以 `--background` 启动 Hub（交互与静默均启动），交互模式还启动 App；创建开始菜单快捷方式、写入当前用户 HKCU Run 登录自启、注册“应用和功能”ARP。
- `KillProcesses` 自定义动作在 `InstallValidate` 前结束 `WinControlBar.exe`、`WinControlBar.Hub.exe`、`ShellHost.exe`，解决运行中安装/升级/卸载的文件占用；不结束用户 Provider 进程（`ShellHost.exe` 由 Windows 自动重新拉起）。
- 支持同 `UpgradeCode` 的原位升级（`MajorUpgrade AllowSameVersionUpgrades`）。卸载移除程序文件、快捷方式、HKCU 自启和 ARP，保留 `%LOCALAPPDATA%` 用户数据；安装目录可能残留空子目录。
- 实机验证（Win11 build 26300）：全新静默安装 exit 0、453 个文件哈希与 release `app/` 一致（含 `LICENSE.txt` 35,147 B）；运行中维护安装与 4.0.0→4.0.1 升级 exit 0，旧 App/Hub 被结束并替换文件；卸载 exit 0 且快捷方式/自启/ARP 清理；从安装目录启动 Hub/App 成功，状态 `runtime=csharp`，已部署 Provider `online:true`。旧 Inno Setup ARP 项与旧手工安装目录需先自行卸载/清理。ARP Publisher/作者为 Linooos。

## 4. 生命周期、控制面与权限语义

- **App（薄控制面）**：MCP/Agent 接入、草稿、导入导出、预览、审批、blueprint 生成与部署/升级/回滚/停用均在 App 内。默认非驻留（`minimizeToTray=false`、`showTrayIcon=false`），关闭主窗口即退出 App、停止 MCP；不杀 Hub、不杀 Hub 管理的 ShellHost。启动 Hub 仅传 `--background`，不传 token/端口/状态目录；成功后按默认偏好安装每用户自启。
- **控件组页（精简预览 + 已部署管理）**：页面只保留 **预览** 与 **已部署** 两个分区。每个控件组以独立圆角标签卡呈现，标题为控件组自身的功能名称，附短小的草稿状态或 Provider 在线行与短操作按钮；页面不显示模板原语名称、`v4.*` 代码或长篇技术说明。待审草稿与已部署组共用只读模板预览（真实水平几何，不产生交互或设备写）。ready + valid 的草稿可“批准并部署…”：若所选 Provider 尚无部署则首次部署 rev1；若已绑定 active deployment，则将新组并入同一 blueprint（同 `group.id` 原地替换，否则追加，保留其它组、顺序与状态）并递增 revision，上限 16 组。已部署卡可“回滚…”（列出当前版与保留的可选旧版，调用 rollback 生成新 revision）与“停用…”（retire 后从 Control Center 和本页移除，不删除 Provider 或草稿）；成功后会清除旧审批提示并刷新权威状态。
- **模板 Row 框架与固定高度**：v4 五个内置固定模板使用 Row 框架：`slider_row`/`slider_with_state` 42 DIP、`info_row` 60 DIP（保留多行）、`action_tile`/`split_tile` 48 DIP；根元素固定高度，子控件垂直居中，高度不进入 blueprint/snapshot/props。legacy v2 catalog `2026.12.29.1` 的 `inline-slider`、`flex-left` 与新增 `flex-fill` 同样固定 Row 42 DIP。未来自由放置的 Canvas 模板只保留“仅约束整体画布宽高”的扩展边界，本版未实现。
- **legacy `flex-fill` 与严格拒绝**：`flex-left`/`flex-fill` 共用 `kind:"flex"` 与 allowed/limits，新增 `justify:"start"` / `"space-between"`。两项均拒绝无正余量的行（必要宽度 `>=` 可用宽 → `row_no_room`）；`flex-fill` 要求每项固定宽度（`fill` 滑块行明确诊断拒绝），n>1 时首尾贴边、n−1 个空白均分正余量，n=1 时左右各半居中；`flex-left` 保持左对齐/固定 8 DIP。固定模板 `inline-slider` 保持原宽松规则。
- **已部署 Provider 大组**：Control Center 与 App“已部署”区均按 Provider 聚合全部 Group 为一个视觉大组；同 Provider 组间紧密排列无分割线，不同 Provider 大组之间为 1 DIP 主题分割线。App 每 Provider 仅显示一次在线/标题行及回滚/停用动作；草稿预览仍按草稿卡平铺。
- **全局活动提示、pending 外观与滑条 latest-wins**：移除所有交互原语内部的等待标记/列；唯一静态 `•••` 由 v4 renderer 作为纯 `TextBlock` 追加到 Control Center 底部 `WinControlBar_FooterHost`（任务管理器右侧，无底色/描边/圆角，不参与测量、不可点击；Light 纯黑、Dark 近白；无轮换动画）。任一可交互 item `busy` 或 pending/queued 即显示，直到最后一个活动结束才隐藏；多个控件可同时 pending 并各自 ack/超时，无全局输入锁。只有真实 offline/disabled/busy 才使控件变淡；pending 保持原颜色和几何，按钮仍由逻辑守卫拒绝重复点击。滑块在 commit pending 期间保持可用：新手势实时跟手，只在本机保留最新待发值；旧 commit ack/reject/timeout 释放槽后立即以新 opId 补发最新值，旧 ack 不拉回界面，最终按最新权威 ack（含 provider 钳制/取整）落定；最新值自身失败/超时不无限重试。Provider 可能先看到已发出的旧值，随后以最新值覆盖。
- **Hub（纯运行时）**：`WinControlBar.Hub.exe` 持有 Provider 租约/状态/事件队列、不可变部署存储（`deployments.json`，CAS revision、rollback、retire）、只读 `/v4/catalog`、`/v4/snapshot`、管理 `/control/v1/*`、Hook bridge 事件入口、proto2 legacy 桥、Hook 注入与 1.5 秒周期看护、状态 API。Hub 不运行 MCP、不存草稿、不做预览或审批、不调用 LLM。
- **首次与重启**：App 启动 Hub（`--background`）后，Hub 查找并注入已存在的 `ShellHost`（不启动它）；Win+A 打开控制中心即可被接管。Hub 重启只恢复已批准的不可变部署；pending、事件队列、租约与内存序号从 blueprint 初始状态重新开始。
- **关闭 App 后**：Hub、Hook、Provider 与已批准并部署的控件继续运行；MCP/Agent 的只读或草稿连接全部停止，不能生成草稿、预览、审批或部署；重新打开 App 后 MCP 回到默认关闭/只读状态，需要时重新授权草稿。后台常驻 Agent Gateway 不在本版本范围。
- **Provider 边界**：Provider 使用 `hub.json.token` 仅可注册（空体或 `{}`；带 `title/order` 等返回 422 `provider_metadata_forbidden`）、维护 online/租约、提交白名单运行时状态 patch、拉取事件。`POST /v4/providers/{id}/publish` 任意方法/请求体永久 `403 provider_publish_forbidden`；Provider 写凭据访问 `/control/v1/*` 返回 `403 token_role_forbidden`；修改静态 prop 返回 `422 state_field_forbidden`，修改 slot/kind 返回 409。已注册但未部署的 Provider 不产生可见控件。
- **App-only 部署**：只有 App 使用 `manageToken` 调用 `PUT /control/v1/deployments/{id}`（首建 201，升级 200）、rollback/retire 并持久化成功的 blueprint 才会被激活并出现在 snapshot；Provider 标题/顺序/分组/静态属性全部来自该部署。已部署 Provider 在注册并持有租约后 `online:true`。
- **Hook 边界**：`WinControlBar.Hook.dll` 只读 `hub.json.readToken` 与 `bridge.json.bridgeToken`，只消费只读 snapshot/catalog 并回传标准事件；不读 `manageToken` 或 Provider 写凭据，不执行脚本/XAML。
- **可选 Hub 开关**：`--background`（登录自启/App 启动模式；WinExe GUI 子系统，不创建或显示控制台/终端窗口，不写 stdout/stderr）、`--no-hook`（关闭 Hook 看护，仅排障）、`--legacy-provider-publish`（**默认关闭**，仅启用冻结的 legacy `/v2/providers/*` 写入；永不影响 v4 发布禁令与管理 API 权限）。CLI 的 `--version/--help/autostart` 在终端或重定向管道中正常输出；所有选项只能启动时指定，HTTP 不可改配置。

## 5. 安全边界与已知限制

- 仅本机 `127.0.0.1` 回环监听；每进程随机生成 Provider 写凭据 / 只读凭据 / 管理凭据 / bridge 凭据（256-bit hex），发现与状态文件仅当前用户 ACL；日志不记录凭据/请求响应体。普通回环 HTTP 无 TLS，属本机同用户信任模型，不防同用户恶意软件。
- MCP 默认关闭；开启后默认只读（v0.0.1 为 4 个只读工具，含 `wcb_authoring_guide`）；显式草稿权限增加 6 个待审草稿工具与 `provider_backend_propose`，均无批准、部署、安装、启动 Provider 或设备控制工具；关闭/重启回到只读/关闭。
- legacy v2 只读与桥接保持兼容，legacy provider 写入默认关闭；Windows 11 上热态混合与最终 `flex-fill` 实机已有记录。C# Hub 冷启动首轮如 legacy Provider 在自然 retire 前未显示，定位为 Hook 首次刷新/latest-only mailbox 消费时序（C# Hub 经 bridge 在 publish 后约 107ms 已发出非空帧；恢复 v4 正常）；不阻塞 v4 主路径，后续需在 Hook 侧处理。旧 provider 被强杀且未 retire 时可能残留陈旧 legacy 行，属既有边界。
- High Contrast（测试镜像缺主题包）、触屏/笔/多指针按用户决定本轮不做；DPI 125% 与 Light/Dark 已有实机记录，DPI 150% 在测试镜像 Settings 中不可选、写注册表仍被系统钳制在 125%，故未取得 150% 实测结论。最终行高/Provider 分组/全局徽标/legacy flex-fill 的 VM 实测为 Light/100%；Dark/高 DPI 新几何仅有主题资源与自动测试覆盖。详见包内 `KNOWN-LIMITATIONS.md`。
- App“关于”页已实现：参照其他页面卡片样式，显示应用图标、WinControlBar 名称/版本/说明、作者 Linooos；“仓库源地址”栏含 `https://github.com/Linooos/Control_panel_editor`；GNU GPLv3 许可说明与全文链接；底部“参阅”栏含源仓库 GitHub 链接。链接由系统默认浏览器打开；`app/LICENSE.txt` 随包提供完整 GPLv3 文本，MSI 同步安装。
- **VM 实机 E2E 已完成**：原生 Hub 启动、Hook 注入、控件模板预览、App-only 审批部署、Provider 状态 ack、真实拖拽/点击、关闭 App 后 Hub/Provider/Hook 继续、重开 App、每用户自启开关，以及 App 总览“启动后台服务”按钮首次真实拉起与 Hub 重启后部署恢复均已实测。
- **取消 App 窗口后的真实重启自启与接管**：两次真实重启验证 HKCU Run 自动拉起 Hub、部署恢复、Hook 注入；WinExe 修复后再次真实重启，Hub 由 explorer 启动、无任何 Windows Terminal/控制台窗口、App 未自启；native 模式退出接管还原原生磁贴、重新接管恢复 v4 行，Hub/ShellHost/App PID 不变。
- **新 UI、多组合同部署与回滚/停用实机回归**：真实 App UI 验证两分区/卡片/无技术模板代码；第二张草稿并入已有 Provider 部署形成 rev2 两组且 CC 两行、滑块 commit ack 70%；回滚生成 rev3 `rollbackOf=1` 仅保留一组；停用后 Hub active=0、snapshot 无 Provider、CC 与 App 已部署区移除、草稿保留；加载项回归确认回滚对话框显示“当前：第 N 版”、回滚/停用后旧审批提示被清除、空态与精简审批文案正确。

## 6. 验证摘要

- 发布包由 `scripts/build-installer.ps1 -IncludeZip`（内部调用 `build-release.ps1 -CreateZip` 与 WiX）构建，`scripts/verify-release.ps1` 只读校验 **172 checks PASS**，`scripts/smoke-release.py` 原生 Hub 冒烟 **127 checks PASS**。
- 发布包共 457 个文件（455 payload），归档 `release-v4.zip` 为 67,821,803 B（SHA-256 `7B7BD6A8AD2B7E77B24D8F600ABDFB69A4B2B2A70DAD76851C12355BAFCA5EF4`）；包内 `app/` 为自包含 App + 原生 C# Hub + v4 Hook + legacy catalog + GPLv3 `LICENSE.txt` + 新项目图标 `WinControlBar.ico`，无 Python 文件、无凭据/日志/PDB。MSI `WinControlBar-Setup-x64.msi` 为 56,188,365 B（SHA-256 `6BBF7A97AF913160E80736F7D4CA8BE4D23D665747887A52549738E8FCDBAA6A`）。
- **新项目图标 VM 实测**：图标由用户提供的蓝白开关图生成 9 帧多尺寸 `WinControlBar.ico`（41,895 B，SHA-256 `91AEE467EBEDE02017101545E3655B385F3CFE6042D313C1D2AA6C57D7C4F7DD`）。候选 MSI 静默覆盖安装通过，安装目录 453 文件、ico/exe/dll 哈希均与 manifest 一致；标题栏、任务栏和关于页均显示新蓝白开关，旧橙色双开关已消失。README 顶部已加入新项目图标，界面截图位于 `docs/assets/screenshots/`：`app-overview-zh.png`、`app-controls-zh.png`、`app-about-zh.png`（1026×713 App 窗口裁剪）与 `control-center-zh.png`（360×519 真实 Control Center 面板）。完整裁剪/安装记录在本地 ignored `local_archive/docs/reviews/v4-icon-readme-vm.md`、`artifacts/build/icon-*`、`artifacts/e2e/icon-*`。最终包由源码提交 `e0d40bf` 干净重建；VM 候选与最终包行为源码一致，二进制哈希因提交元数据不同而变化。
- **关于页 VM 实测（Light，中文/English）**：真实点击关于页，43 个 UIA 项全部可见无裁切；应用图标、WinControlBar 名称/版本/说明、作者 Linooos、仓库源地址 URL、GNU GPLv3 许可标题/说明/全文链接、参阅栏源仓库链接均正确。真实点击三个链接均调用系统默认打开外链，目标分别为源仓库 URL（两次）及 `https://github.com/Linooos/Control_panel_editor/blob/main/LICENSE`；UIA 三个 Hyperlink 均启用可 Invoke。VM 默认浏览器关联到 VMware Tools 的 `VMwareHostOpen.exe` 提示，故未在 guest 内实际浏览网页；安装目录 `LICENSE.txt` 35,147 B 与仓库逐字节一致。证据保存在本地 ignored `artifacts/e2e/about-*.png`、`artifacts/build/about-*` 与 `local_archive/docs/reviews/v4-about-page-vm.md`。
- 构建/冒烟实测：Hub `--version` 输出 `WinControlBar.Hub 1.0.0`；`hub.json.runtime = "wincontrolbar-hub-native"`、`/control/v1/status.runtime = "csharp"`、`GET /v4/catalog` 返回闭集 4/8/5；Provider `register` 返回 201、`publish` 返回 `403 provider_publish_forbidden`、Provider 调 `/control/v1/status` 返回 `403 token_role_forbidden`；App-only `PUT /control/v1/deployments/smoke.deploy` 返回 201 且 snapshot 显示部署组与 `online:true`；`CTRL_BREAK_EVENT` 后退出码 0、清理 `hub.json`、包目录前后 SHA-256 一致。
- 功能范围与限制见 `KNOWN-LIMITATIONS.md`；运行、安装与故障排查见包内 `README.md`。
