# WinControlDeck v4

WinControlDeck 是控制中心的可定制控件层：**原生 C# 常驻后台服务（Hub） + 薄 WinUI App + 只读 Hook 渲染器 + 用户态 Provider**。用户侧发布包不依赖 Python，也不要求单独安装 .NET 运行时；Hub、App 与 Hook 均随包提供。

## 作者与许可

- **作者 / Author**：Linooos
- **源码仓库**：[Linooos/Control_panel_editor](https://github.com/Linooos/Control_panel_editor)
- **开源许可**：GNU General Public License v3.0（GNU GPLv3），完整协议见 [LICENSE](LICENSE)；App“关于”页也提供仓库、许可与作者信息。

## 架构

```text
App（薄 WinUI 控制面）                 Hub（C# 原生后台服务，常驻）              Hook（WinControlBar.Hook.dll）
MCP / 草稿 / 预览 / 审批 / 部署  ──manageToken──>  部署存储 CAS / Provider 租约 / 事件队列
                                                   快照与 catalog / 回环 HTTP / 桥 / Hook 注入看护
                                                          ▲                         │
                                                   Provider 写凭据              只读快照 + bridge 事件
                                                          │                         ▼
                                                   Provider（外部用户态进程，可任意语言）
```

| 平面 | 归属 | 职责 |
|---|---|---|
| 控制/设计面 | **App**（`WinControlBar.exe`） | MCP 接入、草稿、导入导出、预览、审批、blueprint 生成、部署/升级/回滚、启动 Hub 与登录自启开关 |
| 运行面 | **Hub**（`WinControlBar.Hub.exe`，C#） | Provider 注册/租约/状态/事件、不可变部署存储、只读 snapshot/catalog、回环 HTTP、legacy 只读兼容、Hook 注入与看护、每用户登录自启 |
| 设备面 | **Provider**（外部普通用户态进程） | 注册身份、维持租约、上报运行时状态白名单字段、拉取事件；**不能发布或修改控件布局/静态属性** |
| 渲染面 | **Hook**（`WinControlBar.Hook.dll`） | 只消费只读 snapshot/catalog 渲染受限原语与模板；通过 bridge 提交事件；不持有管理或 Provider 写凭据 |

要点：

- **只有 App 审批并通过 `/control/v1/deployments` 部署的 blueprint 生效**。Provider 写凭据调用 `/v4/providers/{id}/publish` 永久返回 `403 provider_publish_forbidden`，调用 `/control/v1/*` 返回 `403 token_role_forbidden`。
- **关闭 App 后**：Hub、Hook、Provider 与已批准控件继续运行；MCP/Agent 的只读与草稿连接随 App 退出而停止，下次打开 App 恢复默认安全状态（MCP 默认关闭，手动开启后仅只读）。
- **原生 Hub 部署形态**：发布包把 5 个 Hub 文件（`WinControlBar.Hub.exe`、`.dll`、`.Core.dll`、`.deps.json`、`.runtimeconfig.json`）放在 `app/` 根目录，与 App 共享其自包含 .NET 运行时；不复制 Hub 的重复运行时或 PDB。

相关契约详见 [ADR 0007](docs/adr/0007-pure-runtime-hub-and-app-control-plane.md) 与 [Hub Runtime C# v1 规格](docs/spec/hub-runtime-csharp-v1.md)。

## 仓库目录

| 路径 | 内容 |
|---|---|
| [src/app-v3](src/app-v3) | 薄 WinUI App：控制面、总览/后台服务生命周期、MCP、草稿/预览/审批与部署 UI |
| [src/hub-native](src/hub-native) | 原生 C# Hub：`WinControlBar.Hub.Core`（校验、部署存储、v4/legacy 运行时、proto2 bridge、HTTP Host、Hook 看护、自启）与 `WinControlBar.Hub` 可执行入口 |
| [src/renderer-v2](src/renderer-v2) | Hook 原生渲染器源码（v4 原语/模板、快照消费、事件回传） |
| [src/deckhub2](src/deckhub2)、[src/sdk](src/sdk)、[examples](examples) | 行为参考用的 Python 版 Hub/SDK/当前 v4 Provider 示例（`examples/v4_demo/provider.py`）；**不进入 v4 发布包**，用户侧无需 Python |
| [renderer/catalog](renderer/catalog) | legacy v2 兼容 catalog |
| [installer](installer) | WiX Toolset v5 MSI 安装程序工程（per-machine x64，默认安装到 `C:\Program Files\WinControlBar`） |
| [scripts](scripts) | 一键 MSI 构建（`build-installer.ps1`）、发布打包、独立只读校验、原生 Hub 冒烟脚本与包内文档模板 |
| [docs](docs) | 项目文档：架构、API、ADR、协议规格与[发布说明](docs/RELEASE-v4.md) |

本地保留但不入库的开发材料（已在 `.gitignore` 中忽略）：`artifacts/`（历史构建/测试日志与实机证据）、`local_archive/`（历史计划、评审与旧版测试/示例归档）、`external_tools/`（VMware `vmtools` 等外部工具）、`.runtime/`（本地工具链、缓存与打包输出）。

## 发布包与校验

发布包生成到被忽略的 `.runtime/release-v4/` 与 `.runtime/release-v4.zip`（不入库）。包结构：

```text
app/                      自包含 x64 App + 最终 v4 Hook + renderer/catalog.json + 5 个原生 Hub 文件 + 共享 .NET 运行时
README.md                 包内安装/使用/生命周期/安全说明
KNOWN-LIMITATIONS.md      已知限制
RELEASE-MANIFEST.json     组件版本、Hub/模型/协议元数据、source 状态、逐文件 bytes/SHA-256
SHA256SUMS.txt            逐文件 SHA-256（含 manifest）
```

发布包**不包含** Python Hub、SDK、示例 Provider、旧 M2 控件或启动脚本。App“关于”页与 `app/LICENSE.txt` 随包提供作者 Linooos、源码仓库、GPLv3 许可说明与参阅链接。

### 从新克隆的仓库从头构建（MSI）

前置条件（Windows 10 19041+ / Windows 11 x64）：

- Visual Studio 2022 Build Tools：MSVC v143 x64 C++ 工具链 + Windows 11 SDK（`build_hook.bat` 默认查找 `C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\...\VsDevCmd.bat` 或 `C:\BuildTools\...\VsDevCmd.bat`；其他安装位置先设置 `WCB_VSDEV` 指向 `VsDevCmd.bat`）。
- .NET SDK **10.0.100**（x64）：`scripts\build-installer.ps1` 与 `build-release.ps1` 默认使用仓库内 `.runtime\dotnet\dotnet.exe`，也可用 `-DotnetExe` 指定（`build-installer.ps1` 还会回退到 PATH 上的 `dotnet`）。把 SDK 安装/解压到 `.runtime\dotnet`，或给已安装的 `C:\Program Files\dotnet` 建目录联接 `.runtime\dotnet`。
- Python 3.10+（仅 `scripts/smoke-release.py` 与示例 Provider 使用；编译/运行发布包本身不需要 Python）。
- 首次 `dotnet restore` 需要 NuGet 访问（Windows App SDK、WiX Toolset SDK/UI 扩展等包），缓存位于被忽略的 `.runtime\nuget`。

```powershell
# 在仓库根目录（也可在任意当前目录用脚本绝对路径）执行一条命令：
# Hook 编译 -> 发布 app/ -> WiX 打包，最终产物 dist\WinControlBar-Setup-x64.msi
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1

# 可选：只复用已有 Hook（dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -SkipHookBuild

# 可选：同时输出 release zip / 只读校验 / 冒烟
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -IncludeZip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\verify-release.ps1 -PackageDir .runtime\release-v4
python scripts\smoke-release.py --package-dir .runtime\release-v4
```

`build-installer.ps1` 的所有路径相对仓库根解析，支持 `-ReleaseVersion`（默认 `4.0.0`）、`-DotnetExe`、`-HookDll`、`-SkipHookBuild`、`-IncludeZip`。它会先调用 `scripts\build-release.ps1` 生成 `.runtime\release-v4\app\`（自包含 App + 原生 C# Hub + Hook + `renderer\catalog.json` + 共享 .NET 运行时），再用 `.runtime\dotnet\dotnet.exe` 以非增量方式构建 `installer\WinControlBar.Installer.wixproj`（WiX Toolset v5，带 `WixUI_InstallDir` 安装界面）。

最终产物：`dist\WinControlBar-Setup-x64.msi` 与 `dist\WinControlBar-Setup-x64.msi.sha256`（本机 4.0.0 实测：56,114,637 B，SHA-256 `1ec595014dae937dd4e22337d72863f1372934170734b7f6519128b337f7454e`；安装包内含 `LICENSE.txt`）。构建中间产物位于被忽略的 `build\`、`dist\` 与 `.runtime\`。

### MSI 安装、升级与卸载

- **权限与范围**：per-machine x64 安装到 `C:\Program Files\WinControlBar`；双击 MSI 或执行 `msiexec /i` 时由 Windows 弹出 UAC，用户确认提升权限后继续。不要求 App 必须在 Program Files 运行，便携目录仍可手动使用，但 MSI 是推荐的安装方式。
- **交互安装**：双击 `WinControlBar-Setup-x64.msi`，按向导完成；安装结束自动以 `--background` 启动 Hub，再启动 `WinControlBar.exe`。MSI 会创建开始菜单快捷方式 `WinControlBar`、写入当前用户登录自启 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\WinControlBar.Hub = "<安装目录>\WinControlBar.Hub.exe" --background`，并注册“应用和功能”卸载项 `WinControlBar 4.0.0`。
- **静默安装**：`msiexec /i dist\WinControlBar-Setup-x64.msi /qn /norestart`；静默安装同样会自动启动 Hub（`--background`），但不会自动打开 App；随后运行开始菜单快捷方式即可（或直接运行 `C:\Program Files\WinControlBar\WinControlBar.exe`）。安装日志可加 `/l*v install.log`。
- **覆盖/升级**：安装前 MSI 会强制结束正在运行的 `WinControlBar.exe`、`WinControlBar.Hub.exe` 并结束 `ShellHost.exe`（Windows 会自动重新拉起 `ShellHost`），因此运行中安装、升级、卸载不会被文件占用卡住。后续版本使用相同 `UpgradeCode` 和更高的 MSI `ProductVersion`（如 `-ReleaseVersion 4.0.1`）即可原位升级并清除旧版本文件。该停止动作只结束这三个进程，不会结束用户自己的 Provider 进程。
- **卸载**：在“设置 → 应用 → 已安装的应用”卸载 `WinControlBar`，或执行 `msiexec /x dist\WinControlBar-Setup-x64.msi /qn /norestart`。卸载会停止上述进程、移除程序文件、快捷方式、HKCU 自启项与 MSI ARP 项；用户数据（`%LOCALAPPDATA%\WinControlBar`、`%LOCALAPPDATA%\WinControlBarDeck`）默认保留。卸载后 `C:\Program Files\WinControlBar` 可能残留不含文件的空子目录。
- **从旧版手工复制/旧 Inno 安装迁移**：先退出 App/停止旧 Hub，并运行旧版卸载程序或删除旧安装目录，再安装 MSI。MSI 只会覆盖版本更高的文件；若旧手工目录里留有同版本号但不同构建的二进制，可能出现 `Won't Overwrite; Existing file is of an equal version`。旧 Inno 的 ARP 项不会由 MSI 自动移除。
- **已验证（Win11 build 26300 实机）**：全新静默安装 exit 0，453 个文件与 `.runtime\release-v4\app` 哈希一致（含 `LICENSE.txt` GPLv3），快捷方式/HKCU 自启/ARP（Publisher Linooos）正确，安装结束 Hub 已从新目录以 `--background` 运行；运行中同版本维护与 4.0.0→4.0.1 升级均 exit 0，旧 App/Hub 被结束并替换文件；卸载 exit 0，程序文件、快捷方式、自启与 MSI ARP 均移除；打开 App 后 `/control/v1/status.runtime=csharp`，已部署 Provider `online:true`。

冒烟脚本在独立临时状态目录以 `--no-hook --no-bridge --no-log-file --port 0 --catalog-file <pkg>/app/renderer/catalog.json` 启动包内 `WinControlBar.Hub.exe`，覆盖发现文件、v4 catalog（4/8/5）、管理状态、Provider 注册、Provider 发布永久 403、App-only 部署与 snapshot 闭集，并用 `CTRL_BREAK_EVENT` 验证优雅退出；全过程不打印任何凭据，且核对包目录字节不变。

首次启动后台服务与登录自启、App 关闭后的行为、Provider/Hook 权限边界与故障排查见包内 `README.md`（模板：[scripts/templates/README-RELEASE.md](scripts/templates/README-RELEASE.md)）及 [docs/RELEASE-v4.md](docs/RELEASE-v4.md)。

## 开发与测试入口

- 当前 Provider 测试/示例：`examples/v4_demo/provider.py`（v4 slider + state button，带权威 ack；用法见脚本头部说明）。
- 发布包校验：`scripts/verify-release.ps1 -PackageDir .runtime\release-v4`；发布包冒烟：`python scripts\smoke-release.py --package-dir .runtime\release-v4`。
- 本地开发环境可使用 `.runtime\dotnet\dotnet.exe` 构建 `src/` 下的工程；历史测试工程与评审记录已移至本地忽略目录 `local_archive/` 和 `artifacts/`，不随仓库发布。
