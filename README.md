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
| [src/deckhub2](src/deckhub2)、[src/sdk](src/sdk)、[examples](examples) | 行为参考用的 Python 版 Hub/SDK/示例源码；**不进入 v4 发布包**，用户侧无需 Python |
| [renderer/catalog](renderer/catalog) | legacy v2 兼容 catalog |
| [scripts](scripts) | 发布打包、独立只读校验、原生 Hub 冒烟脚本与包内文档模板 |
| [docs](docs) | ADR、协议规格、评审记录、[发布说明](docs/RELEASE-v4.md)、[检查清单](docs/RELEASE-CHECKLIST-v4.md)、[测试报告](docs/TEST-REPORT-v4.md) |
| [tests](tests) | 原生 Hub 与 App 的 C# console 测试工程（校验、部署、运行时、Host、Hook、legacy、App 生命周期/预览/部署/l10n） |
| [artifacts/build](artifacts/build) | 最终 Hook 构建产物、测试与发布日志；[artifacts/e2e](artifacts/e2e) 为实机证据 |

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

开发/构建机上提供 `.runtime/dotnet` SDK 后可执行：

```powershell
# 打包（默认使用 artifacts/build/WinControlBar.Hook-v4-p5-1.dll），并执行独立只读校验
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-release.ps1 -CreateZip

# 只读校验已有包
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\verify-release.ps1 -PackageDir .runtime\release-v4

# 原生 Hub 运行时冒烟（开发/构建机上的 Python 仅作测试驱动；被测包运行时不依赖 Python）
python scripts\smoke-release.py --package-dir .runtime\release-v4
```

冒烟脚本在独立临时状态目录以 `--no-hook --no-bridge --no-log-file --port 0 --catalog-file <pkg>/app/renderer/catalog.json` 启动包内 `WinControlBar.Hub.exe`，覆盖发现文件、v4 catalog（4/8/5）、管理状态、Provider 注册、Provider 发布永久 403、App-only 部署与 snapshot 闭集，并用 `CTRL_BREAK_EVENT` 验证优雅退出；全过程不打印任何凭据，且核对包目录字节不变。

安装/升级/回滚、首次启动后台服务与登录自启、App 关闭后的行为、Provider/Hook 权限边界与故障排查见包内 `README.md`（模板：[scripts/templates/README-RELEASE.md](scripts/templates/README-RELEASE.md)）及 [docs/RELEASE-v4.md](docs/RELEASE-v4.md)。

## 开发与测试入口

测试工程为无外部测试框架依赖的 C# console harness，由仓库内 `.runtime\dotnet\dotnet.exe` 构建运行；具体命令、断言数量和日志路径见各评审报告与 [测试报告](docs/TEST-REPORT-v4.md)：

- 原生 Hub 基础契约、v4 运行时/部署、Host/控制面、Hook 看护/自启、legacy/bridge：`tests/hub-native-tests`、`tests/hub-v4-tests`、`tests/hub-host-tests`、`tests/hub-hook-tests`、`tests/hub-legacy-tests`
- App 生命周期、预览/部署、MCP、l10n：`tests/app-v4-lifecycle`、`tests/app-v4-live`、`tests/app-v4-deploy`、`tests/app-v4-draft`、`tests/app-v3-mcp`、`tests/app-v4-l10n`
- 最近一次发布包的打包、校验与冒烟证据：[docs/reviews/v4-release-native-hub.md](docs/reviews/v4-release-native-hub.md)、[docs/reviews/v4-p5-vm-verification.md](docs/reviews/v4-p5-vm-verification.md)
