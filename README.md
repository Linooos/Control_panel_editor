# WinControlDeck v4

WinControlDeck 是控制中心的可定制控件层：**原生 C# 常驻后台服务（Hub） + 薄 WinUI App + 只读 Hook 渲染器 + 用户态 Provider**。用户侧发布包不依赖 Python，也不要求单独安装 .NET 运行时；Hub、App 与 Hook 均随包提供。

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
| [scripts](scripts) | 发布打包、独立只读校验、原生 Hub 冒烟脚本与包内文档模板 |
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

发布包**不包含** Python Hub、SDK、示例 Provider、旧 M2 控件或启动脚本，也不包含 About 页面内容或外部项目信息。

### 从新克隆的仓库从头构建

前置条件（Windows 10 19041+ / Windows 11 x64）：

- Visual Studio 2022 Build Tools：MSVC v143 x64 C++ 工具链 + Windows 11 SDK（`build_hook.bat` 默认查找 `C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\...\VsDevCmd.bat` 或 `C:\BuildTools\...\VsDevCmd.bat`；其他安装位置先设置 `WCB_VSDEV` 指向 `VsDevCmd.bat`）。
- .NET SDK **10.0.100**（x64）：`scripts/build-release.ps1` 固定使用仓库内 `.runtime\dotnet\dotnet.exe`。把 SDK 安装/解压到 `.runtime\dotnet`（或给已安装的 `C:\Program Files\dotnet` 建目录联接 `.runtime\dotnet`）。
- Python 3.10+（仅 `scripts/smoke-release.py` 与示例 Provider 使用；编译/运行发布包本身不需要 Python）。
- 首次 `dotnet restore` 需要 NuGet 访问（Windows App SDK 等包），缓存位于被忽略的 `.runtime\nuget`。

```powershell
# 1) 编译原生 Hook（输出 dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll）
cd src\renderer-v2\Hook
.\build_hook.bat x64
cd ..\..\..

# 2) 以新编译的 Hook 打包自包含 App + 原生 C# Hub + catalog，并生成 .runtime\release-v4 与 release-v4.zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-release.ps1 `
  -HookDll dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll -OutputDir .runtime\release-v4 -CreateZip

# 3) 只读校验已有包（当前发布包 169 checks PASS）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\verify-release.ps1 -PackageDir .runtime\release-v4

# 4) 原生 Hub 运行时冒烟（127 checks PASS；被测包运行时不依赖 Python）
python scripts\smoke-release.py --package-dir .runtime\release-v4
```

产物：`.runtime\release-v4\app\` 内为自包含安装内容（`WinControlBar.exe`、`WinControlBar.Hook.dll`、5 个 `WinControlBar.Hub.*` 文件、`renderer\catalog.json` 与共享 .NET 运行时），直接复制到 `C:\Program Files\WinControlBar` 即可安装；`.runtime\release-v4.zip` 为同一包的归档。构建中间产物位于被忽略的 `build\hook-v2\`、`dist\` 与 `.runtime\`。

冒烟脚本在独立临时状态目录以 `--no-hook --no-bridge --no-log-file --port 0 --catalog-file <pkg>/app/renderer/catalog.json` 启动包内 `WinControlBar.Hub.exe`，覆盖发现文件、v4 catalog（4/8/5）、管理状态、Provider 注册、Provider 发布永久 403、App-only 部署与 snapshot 闭集，并用 `CTRL_BREAK_EVENT` 验证优雅退出；全过程不打印任何凭据，且核对包目录字节不变。

安装/升级/回滚、首次启动后台服务与登录自启、App 关闭后的行为、Provider/Hook 权限边界与故障排查见包内 `README.md`（模板：[scripts/templates/README-RELEASE.md](scripts/templates/README-RELEASE.md)）及 [docs/RELEASE-v4.md](docs/RELEASE-v4.md)。

## 开发与测试入口

- 当前 Provider 测试/示例：`examples/v4_demo/provider.py`（v4 slider + state button，带权威 ack；用法见脚本头部说明）。
- 发布包校验：`scripts/verify-release.ps1 -PackageDir .runtime\release-v4`；发布包冒烟：`python scripts\smoke-release.py --package-dir .runtime\release-v4`。
- 本地开发环境可使用 `.runtime\dotnet\dotnet.exe` 构建 `src/` 下的工程；历史测试工程与评审记录已移至本地忽略目录 `local_archive/` 和 `artifacts/`，不随仓库发布。
