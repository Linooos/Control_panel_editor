# AGENTS.md — WinControlBar 开发与维护交接

本文件面向接手项目的开发者或 AI Agent，记录当前 v4 实现的技术结构、文档/代码位置、必须保持的约定，以及构建、验证和更新流程。面向最终用户的简洁说明见 `README.md`。

## 1. 项目概况

- 项目：**WinControlBar**（发布标识 `wincontrolbar-v4`，`releaseVersion 4.0.0`）
- 作者：**Linooos**
- 源码仓库：<https://github.com/Linooos/Control_panel_editor>
- 许可：**GNU GPL v3**，仓库根 `LICENSE` 为标准全文；应用发布物内为 `app/LICENSE.txt`。
- 平台：Windows 11 x64；App UI 主要覆盖 24H2–26H2 的控制中心。
- 当前产品形态：一个常驻的本地后台服务负责已部署控件运行时，一个薄桌面应用负责配置/草稿/预览/审批/部署，一个只读渲染器注入 Windows 控制中心负责显示和采集交互，第三方扩展以独立用户态进程接入。

## 2. 组件与信任边界

| 组件 | 主要源码 | 职责 |
|---|---|---|
| App | `src/app-v3` | 总览与后台服务控制、系统卡片/自定义动作设置、控件组预览/审批/部署/回滚/停用、MCP 接入、登录自启开关、关于页。 |
| Native Hub | `src/hub-native` | 纯运行时：Provider 注册/租约/在线、状态/事件队列、不可变部署存储、CAS revision、rollback/retire、只读 snapshot/catalog、回环 HTTP、legacy v2 兼容与 bridge、Hook 注入/看护、HKCU Run 自启 CLI。 |
| Hook | `src/renderer-v2` | 注入 ShellHost 的只读渲染器；消费 snapshot/catalog，绘制 v4 控件组与 legacy v2 行/磁贴，提交输入事件到 bridge。 |
| Provider | 用户/第三方进程；仓库仅有 `examples/v4_demo/provider.py` | 注册身份、维持在线、上报白名单运行时状态、拉取事件；不能发布或修改布局/静态属性。 |

关键安全约定（不要削弱）：

- **只有 App 是部署主体**：App 用 `hub.json.manageToken` 调 `/control/v1/deployments/*` 部署/升级/回滚/停用。Provider 写凭据调 `/v4/providers/{id}/publish` 永久 `403 provider_publish_forbidden`，调 `/control/v1/*` 为 `403 token_role_forbidden`。
- Provider `register` 只接受空体或 `{}`；携带 title/order 等返回 `422 provider_metadata_forbidden`。Provider 只能 patch 运行时状态白名单字段（enabled/busy/checked/value/status/statusText/errorCode 等，按 kind）；改静态布局/标签/glyph/模板等返回 `422 state_field_forbidden` 或 409。
- Hook 只使用 `readToken` 与 `bridgeToken`；不得让 Hook 读取 `manageToken` 或 Provider 写凭据。
- 仅绑定 `127.0.0.1`，随机每进程凭据，发现/状态文件限当前用户 ACL；日志和发布物不得写入 token/凭据。
- App 默认薄：`minimizeToTray=false`、`showTrayIcon=false`，关闭窗口即退出并停止 MCP；不杀 Hub/Hook/Provider。MCP/Agent 仅在 App 打开时可用（后台常驻 Agent Gateway 是未做的独立架构）。

## 3. 当前功能与关键实现约定

### 3.1 控件组页面（App）

- 页面只有两个分区：**预览**（待审草稿）与**已部署**。每个控件组用独立圆角标签卡，突出控件组标题；ID 弱化；短状态徽标。**不要在 UI 中显示模板原语名称、`v4.*` 代码或长篇技术说明。**
- 草稿预览和 live 预览共用只读渲染（`V4ReadOnlyRenderer`，真实几何、不可交互）。
- 批准并部署由 `Drafting/ApprovedDeploymentComposer.cs` 生成闭集 blueprint。规则：
  - 同草稿 ID 已有 active deployment 时优先复用其槽位；
  - 否则若所选 Provider 已绑定 active deployment，则**合并**到该部署：同 `group.id` 原地替换，新 id 追加，保留其它组/顺序/状态，revision+1；
  - 否则新建部署 rev1。每组最多 5 项，每部署最多 16 组。
- 已部署按 Provider 聚合成大组：同 Provider 全部组放在一个容器内，Provider 在线/标题行与“回滚…/停用…”动作只出现一次（大组头部）；不同 Provider 大组间 1 DIP 主题色分隔线。草稿预览不按 Provider 聚合。
- 回滚/停用成功必须清除旧审批提示（`ClearDeployNotice`）；回滚框显示“当前：第 N 版”和保留的旧版；停用后空态是“还没有控件 / 批准并部署后会显示在这里。”。这些是曾修复过的回归点。

### 3.2 v4 模板 Row 框架与高度

- v4 模板是编译闭集，8 个原语 / 5 个模板；schemaVersion 4，catalogVersion `2026.12.27.1`。每模板最多 1 个 item/slot，总 items/group ≤5。
- 模板：`v4.slider_row`、`v4.slider_with_state`、`v4.action_tile`、`v4.split_tile`、`v4.info_row`；均有可选 `spacer` 槽（`v4.spacer`: visible/width/grow）。
- 当前五个模板是 Row 框架，**高度是渲染层模板元数据，不进入 blueprint/snapshot/props**：
  - `slider_row`=42，`slider_with_state`=42，`info_row`=60（容纳多行信息），`action_tile`=48，`split_tile`=48 DIP。
  - 根元素固定 `Height`，子控件在框架内垂直居中；不能让子项把行撑高。
  - C++ 契约在 `Hook/deck_v4_model.h` 的 `TemplateFrameV4 / TemplateFrameForV4`；App 镜像在 `Views/ControlPreviewModel.cs` 的 `ControlPreviewTemplates / TemplateFrameHeight`。改动时两处与文档 `docs/spec/control-model-v4.md` 同步。
- 未来“自由放置 Canvas 模板”只预留扩展边界（只固定整体画布宽高）；本版未实现，未知模板必须 fail-closed。

### 3.3 legacy v2 模板与 flex-fill

- legacy catalog：`renderer/catalog/catalog.json`，version **`2026.12.29.1`**，schema 2。同时被 C++ Hook 和 C# Hub Legacy 读取，catalog 文件/hash 必须与两端解析一致。
- 模板：
  - `inline-slider`：fixed，Row 42 DIP，左对齐，原宽松宽度规则。
  - `flex-left`：flex，`justify:"start"`，Row 42 DIP。
  - `flex-fill`：flex，`justify:"space-between"`，Row 42 DIP，允许集/limits 同 flex-left（1..4 items，maxSlider 1，maxButtons 2）。
  - frame 形式：`{"mode":"row","heightDip":42}`；未知 mode/非法高度/非法 justify 必须原子拒绝。
- 灵活模板宽度规则（从 `deck_layout_v2.cpp/.h` 与 `Hook/hook_tap.cpp` 执行）：
  - 可用宽 `W`、可见项固定宽 `w_i`、`S=Σw_i`。
  - 两个 flex 模板都收紧为必要宽 `>= W` 拒绝 `row_no_room`：flex-left 固定项+8 DIP gap+fill slider 最小宽；flex-fill `S>=W`。
  - flex-fill 每项必须有确定宽度；`length:"fill"` 滑块行以 `row_fill_slider_not_allowed` 诊断拒绝（其他行不受影响）。
  - flex-fill n>1：首项贴左、末项贴右，n−1 个空白均分 `(W-S)/(n-1)`，不叠加额外 gap；n=1：左右各 `(W-w1)/2`。
  - flex-left 保持 start、固定 gap 8 DIP、fill slider 语义。
- legacy v2 写入默认关闭；`--legacy-provider-publish` 仅显式兼容。热态混合/`flex-fill` 已 VM 实测；**冷启动首轮若 legacy 行在 provider 自然 retire 前未出现**是已知 Hook latest-only/首次刷新边界，Hub 探针已证明发布后约 107ms 已发非空帧，不要把此问题误修到 Hub 里去扣留 retire 空帧。

### 3.4 Provider 大组（Hook / Control Center）

- `deck_v4_renderer.cpp` 中每个非空 Provider 是一个顶层 section：同 Provider 组间距 4 DIP、无分割线；后续 section 前有 1 DIP 主题色线、约上下各 8 DIP；单 Provider 无线；空 Provider 不生成；离线 Provider 保留 section 并 dim 组行。
- 扁平 `groups` 继续用于状态/事件查找；挂载/卸载/回滚/`L1Grid` 原生行位移计数按 **section** 数量而非 group 数量。修改挂载逻辑时务必保留 `RowsAttached`、taint/rollback 校验。

### 3.5 全局活动提示、pending 与 latest-wins

- 各交互原语内部**没有**等待圆点/等待列；所有 glyph、标签、滑块列宽在 pending 时保持稳定。
- 唯一指示器：`deck_v4_renderer.cpp` 的宿主 `TextBlock`，追加到 `WinControlBar_FooterHost`（“任务管理器”右侧、固定 24×24 占位、仅 Opacity 切换、不可命中；fallback `FooterGrid` 左下）。固定显示 `•••`，**无轮换/动画/底色/边框/圆角**；Light 纯黑、Dark 近白。
- 聚合条件：任意显示中可交互 item `busy` 或 `PendingForDisplay()`（含 queued commit/more）→ 显示；最后清空才隐。多个 item 可并发 pending，**无全局输入锁**。
- 视觉与逻辑分离：只有真实 offline/disabled/busy 才把原生控件设为禁用并变淡；pending 保持正常颜色。按钮/状态/split/trailing 的重复点击由事件处理器逻辑守卫拦截；split 主/次段独立。
- 滑块 latest-wins：commit pending 期间仍可拖动；`deck_v4_model` 保存单个 queued 最新值（`AdoptCommitLatest / PromoteQueuedCommit`），只在首条 ack/reject/timeout 释放 Hub 单 pending 槽后按序发送最新 queued commit，新 opId/gestureId；旧 ack 不把 UI 拉回，最终采用最新权威 ack（provider 钳制/取整）；最新值自身失败/超时不无限重试。renderer 用 `FlushQueuedCommit` 在 snapshot 应用/Tick/结果时提升。
- 语义上限：provider 可能先看到已经发出的旧 commit 和最终最新 commit；中间被覆盖的值不发送。不要声称支持撤回已发送值。

### 3.6 关于页 / 归属 / 许可

- `Views/AboutPage.xaml(.cs)`：与其他页面一致的卡片风格，展示 `WinControlBar.ico`、名称、简介、版本、作者 **Linooos**、仓库源地址、GPLv3 说明与全文链接、参阅栏 GitHub 链接；中英文通过 `Loc.cs` 的 `about_*` 键切换。
- 链接常量在 `AboutPage.xaml.cs`：`RepositoryUrl = https://github.com/Linooos/Control_panel_editor`，`LicenseUrl = RepositoryUrl + "/blob/main/LICENSE"`。使用 `HyperlinkButton.NavigateUri` 由系统默认浏览器打开。
- 根 `LICENSE` 是完整 GNU GPLv3；`WinControlBar.App.csproj` 将它作为 `LICENSE.txt` 复制到发布/安装目录。MSI `Package.wxs` 的 Manufacturer/SummaryInformation 为 **Linooos**。
- 发布物内 README/KNOWN 必须保留作者、仓库 URL、GPLv3 归属；`scripts/verify-release.ps1` 会检查这些和 `app/LICENSE.txt` 与根 LICENSE 一致，并拒绝未知 URL。旧“关于页保持空白/包内无外部信息”的要求已被用户明确取代。

### 3.7 项目图标与 README 截图

- 当前应用图标由用户提供（蓝白开关图）。原图保存在 `docs/assets/wincontrolbar-logo.png`（1030×536 RGBA），README 顶部直接展示它。
- 为保证 Windows 图标为正方形，裁剪透明画布内实际图形后居中放入透明正方形：`docs/assets/wincontrolbar-icon.png`（1024×1024）；`src/WinControlBar/WinControlBar.ico` 包含 16/20/24/32/40/48/64/128/256 共 9 个帧，41,895 B，SHA-256 `91aee467ebede02017101545e3655b385f3cfe6042d313c1d2aa6c57d7c4f7dd`。App csproj 的 `ApplicationIcon` 与输出 `WinControlBar.ico` 使用该文件；标题栏/任务栏/关于页和 MSI 安装的 exe 图标随重新编译更新。
- README 截图位于 `docs/assets/screenshots/`：`app-overview-zh.png`、`app-controls-zh.png`、`app-about-zh.png` 为 1026×713 的 App 窗口裁剪；`control-center-zh.png` 为 360×519 的真实 Control Center 面板裁剪。原始大图与裁剪坐标保存在本机 ignored `artifacts/e2e/icon-*`、`artifacts/screenshots/raw/` 和 `local_archive/docs/reviews/v4-icon-readme-vm.md`。若改 UI 后需重拍，保持 Light/中文、无凭据/调试信息、无激活水印。

## 4. 目录与代码地图

```text
src/app-v3/                     App（WinUI，C#）
  Views/OverviewPage.*          总览：接管、后台服务启动/状态、自启开关
  Views/SettingsPage.*          语言、后台服务/托盘等设置
  Views/SliderAreaPage.xaml.cs  控件组：预览/已部署、审批、回滚、停用、通知与刷新
  Views/ControlPreviewModel.cs  预览数据模型、模板本地化名、frame 高度常量
  Views/V4ReadOnlyRenderer.cs   共享只读模板渲染、Provider 大组/分割线
  Views/DeployedProviderGroupModel.cs  按 Provider 聚合已部署数据
  Views/ControlDraftPreviewLoader.cs   草稿加载与 fail-closed
  Views/V4LiveViewBuilder.cs    live snapshot -> 只读视图模型
  Views/AboutPage.xaml(.cs)     关于页
  Views/McpPage.* / Services/*  MCP、Hub 客户端/生命周期、Loc.cs 中英文表
  Drafting/ApprovedDeploymentComposer.cs  审批合并/目标解析/blueprint 闭集生成
src/hub-native/                Native Hub（C#，仅 BCL）
  WinControlBar.Hub/Program.cs  入口；WinExe GUI 子系统；--background/CLI
  WinControlBar.Hub.Core/
    Host/                       HTTP Host、NativeConsole、发现文件、自动启动等
    Runtime/                    V4Runtime、V4Authority、ProviderPatchPolicy、部署存储、V4Catalog
    Legacy/                     legacy v2 runtime/catalog/model、bridge
    Bridge/LegacyBridgeServer    proto2 bridge + latest pending 队列
    Models/Validation/Json      闭集校验与序列化
  HubOptions.cs                 Version = 1.0.0、默认状态目录/命令行
src/renderer-v2/               Hook（C++）
  Hook/hook_tap.cpp             Hook 注入/原生页面接入、legacy v2 行/磁贴/主题
  Hook/deck_v4_renderer.cpp     v4 行构建、Provider sections、全局 dots、事件/pending flush、L1 挂载
  Hook/deck_primitives_v4.*     v4 原语；无控件内等待标记；pending 视觉正常
  Hook/deck_v4_model.*          v4 状态机、TemplateFrameV4、ProviderSection、queued commit
  Hook/deck_v4_wait.h           固定 `•••` 与活动聚合 helper
  Hook/deck_control_v4.* / deck_snapshot_v4.* / deck_v4_poll.*  契约校验、快照、轮询
  Hook/deck_v4_theme.h          主题 token
  deck_catalog_v2.*             legacy catalog 解析/frame/justify/flex-fill
  deck_layout_v2.*              legacy 宽度/严格拒绝/高度计划
  deck_snapshot_v2.* / deck_outbox_v2.* / deck_bridge_v2.*   legacy 快照/SDK 协议/桥
renderer/catalog/catalog.json   legacy v2 catalog（必须与两端解析/hash 同步）
installer/Package.wxs           WiX v5 MSI：per-machine Program Files、KillProcesses、自启、快捷方式、ARP
installer/WinControlBar.Installer.wixproj
scripts/build-installer.ps1    一键 Hook -> release app -> MSI
scripts/build-release.ps1      自包含 App/Hub + Hook + legacy catalog -> 发布目录/zip/manifest
scripts/verify-release.ps1     只读发布校验（ASCII-only，兼容 Windows PowerShell 5.1）
scripts/smoke-release.py       Hub 运行时冒烟（仅构建机用 Python，被测包不需要）
scripts/templates/             包内 README/KNOWN-LIMITATIONS 模板
examples/v4_demo/provider.py   当前 v4 Provider 示例
docs/                          保留的 13 份项目文档（见下）
skill/                         WinControlBar widgets skill 文档与 SDK 副本
```

本地忽略目录（不随 clone 获取）：

- `artifacts/`：历史构建/测试日志、实机截图（如 `artifacts/e2e/about-*.png`、`v6-*`）。
- `local_archive/`：历史 `tests/`、`examples/fan_sim/`、旧 docs（`reviews/`、`PLAN*.md`、旧 `TEST-REPORT*`、`RELEASE-CHECKLIST-v4.md` 等）。本工作机上已归档的实机报告包括 `v4-p5-vm-verification.md`、`v4-cc-activity-latest-wins.md`、`v4-about-page-vm.md` 等。
- `external_tools/`：VMware vmtools、VM 辅助脚本。`.runtime/`：本地 dotnet/nuget/cache、release 输出。`dist/`：当前本地 MSI 输出。不要在干净 clone 的构建说明中假设这些一定存在。

## 5. 文档位置（仓库内保留）

- `README.md`：面向用户的简洁介绍/使用/安装/编译/参阅。
- `docs/ARCHITECTURE.md`：总体架构说明。
- `docs/API.md`、`docs/API-v2.md`：v4 控件/事件 API 与 legacy v2 SDK/模板规则。
- `docs/spec/control-model-v4.md`：v4 原语/模板/验证/Row 框架/提交显示语义。
- `docs/spec/custom-control-v3.md`、`docs/spec/mcp-v3.md`、`docs/spec/hub-runtime-csharp-v1.md`：自定义控件、MCP、Hub HTTP/角色/部署契约。
- `docs/adr/0003`–`0007`：L1Grid 宿主层、v4 模型版本与权威、HTTP/legacy 隔离、M2 退役、纯运行时 Hub + App 控制面。
- `docs/RELEASE-v4.md`：当前发布包构建/组件/hash/MSI/关于页与验证摘要；每次最终构建后刷新。
- 其他评审、计划、测试报告、旧版说明不再跟踪，仅在本机 `local_archive/`。新 Agent 如需背景请先看上述保留文档与本文件。

## 6. 构建

### 6.1 环境

- Windows 10 19041+ / Windows 11 x64。
- Visual Studio 2022 Build Tools：MSVC v143 x64 + Windows SDK；`src/renderer-v2/Hook/build_hook.bat` 默认查找 `C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\Tools\VsDevCmd.bat` 或 `C:\BuildTools\...`，可用 `WCB_VSDEV` 覆盖。
- .NET SDK 10.0.100 x64：脚本默认 `.runtime\dotnet\dotnet.exe`；`build-installer.ps1` 支持 `-DotnetExe` 并回退 PATH。`build-release.ps1` 可用 `-DotnetExe`。
- Python 3.10+：只用于 `smoke-release.py` 与示例 Provider。首次 restore WiX/Windows App SDK 需联网，缓存 `.runtime/nuget`。

### 6.2 常用命令（仓库根执行，也可绝对路径从任意目录调用）

```powershell
# 一条命令：Hook -> release app -> MSI（推荐）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1

# 复用已有 Hook / 同时输出 release zip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -SkipHookBuild -IncludeZip
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1 -SkipHookBuild -HookDll artifacts\build\WinControlBar.Hook-v4-p5-1.dll -IncludeZip

# 仅 release 包（需要显式 Hook 或脚本默认路径）
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\build-release.ps1 -HookDll dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll -OutputDir .runtime\release-v4 -CreateZip

# 只读验证 / 运行时冒烟
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts\verify-release.ps1 -PackageDir .runtime\release-v4
python scripts\smoke-release.py --package-dir .runtime\release-v4
```

- `build-installer.ps1` 使用 `dotnet build installer\WinControlBar.Installer.wixproj --no-incremental`，避免 MSI 参数变更误用缓存；产出 `dist\WinControlBar-Setup-x64.msi` 与 `.sha256`。
- 单独调 App/Hub 编译器时需设置 `DOTNET_ROOT=.runtime\dotnet`、`DOTNET_CLI_HOME=.runtime`、`NUGET_PACKAGES=.runtime\nuget`、`DOTNET_CLI_TELEMETRY_OPTOUT=1`。Hub solution：`src\hub-native\WinControlBar.Hub.Native.sln`；App：`src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore`。
- 历史原生测试项目/脚本在 `local_archive/tests`，不属于新 clone。其中一部分旧断言仍可能假定“关于页空白”或旧 activity 位置/状态外观，已被后续需求取代；使用前核对当前契约。当前仓库自带的验证入口是 `verify-release.ps1` + `smoke-release.py` + 真实 VM UI 验收。
- 当前最终实测基线（可能随后续改动改变）：verify **172 checks PASS**、smoke **127 checks PASS**、包内 457 文件（455 payload）。Hook 与 App/Hub 哈希以现场生成的 `RELEASE-MANIFEST.json` 为准。

## 7. MSI / 发布行为

- `Package.wxs` 为 per-machine x64，`C:\Program Files\WinControlBar`，需 UAC；`Manufacturer="Linooos"`。安装创建开始菜单快捷方式、HKCU Run `WinControlBar.Hub`、ARP；结束后启动 Hub `--background`，交互安装还会启动 App（静默不打开 App）。
- `KillProcesses` 在 `InstallValidate` 前结束 `WinControlBar.exe`、`WinControlBar.Hub.exe`、`ShellHost.exe`（Windows 自动重拉 ShellHost）；不结束 Provider。
- 卸载清理程序文件、快捷方式、HKCU 自启、ARP，默认保留 `%LOCALAPPDATA%` 用户数据；可能残留空子目录。旧手工复制或旧 Inno Setup 安装需先自行退出/卸载清理。
- 当前 Hook 产物基线：`artifacts\build\WinControlBar.Hook-v4-p5-1.dll`，1,289,216 B，SHA-256 `896cfdefc609869c2eaccfa99cc3d182f0fab02e502de8ff53ba1372ea166746`。新 clone 中不存在 artifacts，必须自行编译 Hook 并显式传 `-HookDll`。发布版本/文件名变化时同步更新 `scripts/build-release.ps1` 默认值、README/AGENTS/RELEASE 文档与 manifest 预期。
- `verify-release.ps1` 必须保持 Windows PowerShell 5.1 可解析：脚本内容只使用 ASCII（中文匹配用 `\uXXXX`），不要直接写中文字符/中文全角标点或无 BOM UTF-8。
- 发布包必须无 `.py/.pyc/.pdb/.log`、无凭据；`app/LICENSE.txt` 与根 `LICENSE` 同 hash；README/KNOWN 模板需含作者 Linooos、仓库 URL、GPLv3 归属，未知 URL 会被校验拦截。About 页面属于正常产品内容，不应再禁止。

## 8. 常见维护流程与检查点

### 改 App UI/文案

1. 改 `src/app-v3` 对应页面/模型；所有可见文案在 `Services/Loc.cs` 加 zh/en 两个键。
2. 遵循既有精简风格：控件组卡主标题是功能组名，避免模板内部名/代码/长说明；颜色用 ThemeResource；不要破坏回滚/停用/通知清理逻辑。
3. 编译 App：`dotnet build src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore`；再用 `build-installer.ps1 -SkipHookBuild` 出包。
4. About 页改动保持三链接、作者 Linooos、GPLv3 说明与 `LICENSE.txt` 复制。

### 改 Hook / v4 模板 / 行为

1. 同步检查 `deck_v4_model.h`（契约/状态）、renderer、primitives；高度同步 App `ControlPreviewModel` 与 `docs/spec/control-model-v4.md`。
2. 若改 snapshot/事件 schema，还要改 C# v4 validator/catalog、`docs/spec/...`、fixture/SDK 等，本轮未跟踪的旧测试不一定可编译，需另建验证。
3. 用 `src\renderer-v2\Hook\build_hook.bat x64` 重新生成 `dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll`；VM 中可在安装目录替换后观察 Hook 日志（`v4_rows_mounted`、`v4_activity_mount`、`v4_commit_queued/promoted` 等）。
4. 保持：pending 不改变几何/颜色；只有真实 offline/disabled/busy 变淡；全局 dots 只在 footer；并发 pending 不禁止；latest-wins 不撤回已发旧值。

### 改 legacy v2/catalog

- 同步改 `renderer/catalog/catalog.json`、`src/renderer-v2/deck_catalog_v2.*`、`deck_layout_v2.*`、`Hook/hook_tap.cpp`、`src/hub-native/WinControlBar.Hub.Core/Legacy/LegacyCatalog.cs`；提升 catalogVersion 并更新引用/测试；保持 frame fail-closed 与 flex-fill 规则。发布 verify 校验 manifest catalog hash。

### 改发布/打包

1. 干净提交后再执行最终构建（manifest `dirty=false`）；若尚未提交，manifest 会记录 dirty 和 dirtyPaths，应标明候选而非最终。
2. `build-installer.ps1 -IncludeZip` 同时更新 `.runtime/release-v4`、zip、MSI；`verify-release.ps1` 与 smoke 的日志保存在本地 ignored 目录。
3. 更新 `docs/RELEASE-v4.md` 的提交、构建时间、文件数/字节、zip/manifest/组件/MSI 的 SHA-256 与功能说明。
4. GitHub 推送等操作需由用户明确要求；不要改写已有历史或强推。

## 9. 已知限制 / 未完成项

- 最终新几何/关于页实机只在 Light 100% 验证；Dark 按主题资源/近白 dots 代码实现，未逐项截图。High Contrast、触屏/笔/多指针按用户决定不做；DPI 150% 环境不可达（125% 已有旧记录）。
- legacy v2 冷启动首轮在自然 retire 前可能不显示（Hook 首次刷新/latest-only  mailbox 边界）；legacy provider 强杀未 retire 可能留陈旧行。
- 全局 dots 对多 pending 聚合只打印初始 show 与最终 hide；实测用 snapshot `pending=2→1→0`/provider worker 重叠/截图证实，功能正常。
- Provider 是外部普通用户态进程，本包不附带 Provider SDK/示例运行时；后台常驻 Agent Gateway、Provider Supervisor、统一控件管理器、未来自由 Canvas 模板等仍是后续方向。
- MSI 未做 Authenticode 签名，SmartScreen 可能提示未知发布者；交互向导安装流程未完整自动化点击（静默安装/维护/升级/卸载实机通过）。卸载后可能残留空目录。
- 旧测试/评审仅在本地 `local_archive`，无 remote clone 不可得；不要假设它们与最新“关于页已实现/latest-wins/footer dots”需求完全同步。

## 10. 接手检查清单

1. `git status`、`git log -5` 确认分支/远端与最近改动；不要提交/推送 ignored 的 `.runtime`、`dist`、`artifacts`、`local_archive`、`external_tools`。
2. 读 `docs/RELEASE-v4.md`、`docs/spec/control-model-v4.md`、相关源码（本文件第 4 节）。
3. 修改后至少编译受影响工程；发布相关改动执行 `build-installer.ps1 -IncludeZip`、`verify-release.ps1`、`smoke-release.py`，并在真实 Windows 11 上目视/交互验收 UI（截图/UIA 可存 `artifacts/` 本地）。
4. 保持 About 页、`LICENSE`、作者/仓库归属与 README 用户说明一致。
