# WinControlDeck v4 发布包（原生 C# Hub + 薄 App）

本目录是可校验的 WinControlDeck v4 发布包。运行时由**原生 C# 后台服务**与**薄 WinUI App** 组成，用户侧不需要安装 Python，也不需要单独安装 .NET 运行时。

## 1. 包内容

- `app/`：自包含 x64 App 与全部运行文件：
  - `WinControlBar.exe`、`WinControlBar.dll`：薄 App（界面、MCP/Agent 接入、草稿、预览、审批与部署控制面）；
  - `WinControlBar.Hook.dll`：最终 v4 Hook（只读渲染器）；
  - `WinControlBar.Hub.exe`、`WinControlBar.Hub.dll`、`WinControlBar.Hub.Core.dll`、`WinControlBar.Hub.deps.json`、`WinControlBar.Hub.runtimeconfig.json`：原生 C# 后台服务（Hub），与 App 位于同一目录并**共享 App 自带的 .NET 运行时**；
  - `renderer/catalog.json`：legacy v2 只读兼容 catalog（v4 catalog 编译内置于 Hub）；
  - `LICENSE.txt`：GNU 通用公共许可证第 3 版（GNU GPLv3）完整文本；
  - App 自带的 .NET / Windows App SDK 运行时与资源文件。
- `README.md`、`KNOWN-LIMITATIONS.md`：本说明与已知限制；
- `RELEASE-MANIFEST.json`、`SHA256SUMS.txt`：组件版本、逐文件字节数与 SHA-256 校验。

本包不包含旧式脚本版后台服务、脚本 SDK、示例 Provider 或启动脚本，也不需要任何脚本运行时说明。Provider 是用户自行提供的外部普通用户态进程（可用任意语言实现），不属于本包。

## 2. 安装或升级（替换部署）

1. **退出 App**：关闭 `WinControlBar` 主窗口并确认进程已退出（新默认关闭窗口即退出 App，不再驻留托盘；若旧配置启用了旧托盘模式，请从托盘退出）。
2. **停止旧后台服务与 Provider**：确认没有旧的 `WinControlBar.Hub.exe` 进程（可在任务管理器结束，或在 PowerShell 执行 `Stop-Process -Name WinControlBar.Hub -ErrorAction SilentlyContinue`）；退出旧 Provider 进程。若升级前控制中心（ShellHost）仍打开，建议先关闭控制中心；新 Hub 会在下次打开时重新注入更新后的 Hook。
3. **备份**：将当前安装目录（默认 `C:\Program Files\WinControlBar`）复制到安装目录之外的备份目录。若计划回滚，同时备份 `%LOCALAPPDATA%\WinControlBarDeck\v2`。
4. **覆盖安装**：将本包 `app\` 下的全部内容复制到安装目录，覆盖同名文件。确认 `WinControlBar.exe` 同目录下直接存在上述 **5 个** `WinControlBar.Hub.*` 文件，不要创建额外子目录。
5. **校验**：对照 `RELEASE-MANIFEST.json` 核对安装目录中的 `WinControlBar.Hook.dll`、`WinControlBar.Hub.exe`、`WinControlBar.Hub.dll`、`WinControlBar.Hub.Core.dll`、`WinControlBar.Hub.deps.json`、`WinControlBar.Hub.runtimeconfig.json` 的 SHA-256，以及 `renderer\catalog.json`。
6. **启动 App**：运行 `WinControlBar.exe`。首次运行按下一节启动后台服务。

> 升级只替换安装目录文件；用户数据、草稿和已批准部署保存在用户目录，不会因替换文件被删除。旧 Hub 的残留发现文件会在新 Hub 成功启动后原子覆盖；残留的 `hub.lock` 句柄会随旧进程退出自动释放。

### 2.1 应用内更新（v0.0.1 起）

- 打开 App 的 **设置 → 软件更新**，点击 **检查更新**。App 只查询本仓库在 GitHub Releases 上标记为 latest 的稳定正式版本（不会选择 draft 或 prerelease），并与当前版本数值比较。
- 发现新版本后点击 **下载并安装**。安装包只从本仓库官方 Release 资产下载到 `%LOCALAPPDATA%\WinControlBar\updates\<version>\WinControlBar-Setup-x64.msi`，先写入 `.part`，校验文件大小与 SHA-256（Release 提供的 `.sha256` 资产或 GitHub asset digest）通过后才会保留；校验来源缺失或不匹配时不会安装。
- 下载校验完成后会再次弹出确认框（默认按钮为“取消”）。确认后 App 退出并调用 `msiexec /i <msi> /passive /norestart`，由 Windows 安装器按既有 MSI 升级流程替换程序文件，可能请求管理员权限。取消确认不会退出或安装。后台服务、已部署控件与用户数据不因退出 App 被删除。
- 若检查更新失败、未找到稳定版本或校验失败，设置页只显示简短提示，可稍后重试；不会自动在后台检查或安装。

## 3. 首次运行与日常使用

1. 打开 App，进入 **总览 → 后台服务 → 启动后台服务**。App 以 `WinControlBar.Hub.exe --background` 启动原生 Hub（无控制台窗口，不挂随 App 退出的作业）。
2. 首次启动成功后，默认启用“**登录 Windows 后自动启动后台服务**”。App 调用 `WinControlBar.Hub.exe autostart install`，仅写入当前用户注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `WinControlBar.Hub` 值，命令指向带引号的 Hub 可执行文件并附带 `--background`。不需要管理员权限，不写 HKLM、不建服务、不建计划任务。可在总览或设置页关闭该开关。
3. 打开控制中心（Win+A）后，Hub 定位并注入已运行的 `ShellHost`，把 `WinControlBar.Hook.dll` 注入其中；Hook 只消费 Hub 的只读 snapshot/catalog 并回传标准事件。Hub 约每 1.5 秒看护一次，目标退出后自动重新注入。
4. **关闭 App 后**：后台服务、Hook、已批准并部署的控件和 Provider 继续运行；已部署的不可变 blueprint 持久化在 `%LOCALAPPDATA%\WinControlBarDeck\v2\deployments.json`，不依赖 App 进程。App 不会在退出时停止 Hub 或结束由 Hub 管理的控制中心进程。
5. **重新打开 App**：总览继续显示后台服务状态，可刷新状态、启动（若未运行）或切换登录自启；MCP、Agent 接入、草稿、预览、审批、部署、升级、回滚和停用都在 App 内进行。

### 3.0 控件组页与本版布局

- 控件组页只保留 **预览** 与 **已部署** 两个分区；每个控件组以标签卡显示组标题、弱化 ID 和简短状态。待审草稿与已部署组共用只读模板预览，不显示模板原语代码或长说明。
- **预览**下的草稿可批准部署；同一 Provider 的第二张草稿会自动并入其已有部署（同一 blueprint 多组，revision 递增），不会重复创建冲突部署。**已部署**按 Provider 聚合为大组，同组内保留全部控件组卡，不同 Provider 大组间以细分隔线区分；回滚/停用动作位于 Provider 大组头部，每个 Provider 只出现一次。
- v4 固定模板高度由模板 Row 框架统一：`slider_row`/`slider_with_state` 42 DIP、`info_row` 60 DIP（保留多行信息）、`action_tile`/`split_tile` 48 DIP，内容垂直居中。legacy v2 catalog `2026.12.29.1` 的 `inline-slider`、`flex-left` 与 `flex-fill` 也采用 42 DIP Row 框架；`flex-fill` 将正余量均分到项间，单项时左右均分居中。
- 拖动/点击后的等待提示只显示在 Control Center 底部「任务管理器」右侧的**唯一静态 `•••`**中（无底色/描边，Light 黑、Dark 近白），不占任何控件布局；没有全局输入锁，多个控件可同时等待并各自完成，提示在最后一个活动结束后消失。pending 时控件保持正常颜色（只有真正离线/禁用/忙碌才变淡）；滑条在等待 ack 期间仍可继续拖动，Hook 合并为最新值并在槽位释放后补发，最终以 provider 权威 ack 为准。

### 3.1 控制面与运行面的边界

- **App 是唯一审批与部署主体**：App 读取 `hub.json` 中的 `manageToken`，通过仅限管理角色的 `/control/v1/*` 部署/升级/回滚/停用 blueprint。MCP、Agent、草稿、预览、人工/Operator 审批都在 App 进程内；**只有 App 审批并部署的 blueprint 才会生效**并出现在 v4 snapshot 中。草稿或预览本身不会改变运行时布局。
- **Provider 只能上报与处理事件**：Provider 使用 `hub.json` 的 `token`（Provider 写凭据）注册身份、维持租约/在线状态、上报白名单内的运行时状态、拉取事件。Provider **不能**发布、新增、替换或修改任何控件组、布局、模板、Provider 标题/顺序或静态属性：
  - `POST /v4/providers/{id}/publish` 对任何方法和请求体永久返回 `403 provider_publish_forbidden`；
  - Provider 写凭据调用 `/control/v1/*` 返回 `403 token_role_forbidden`；
  - `register` 只接受空体或 `{}`，携带标题/顺序等元数据返回 `422 provider_metadata_forbidden`；
  - 只有当前激活部署中的 group/item 才能被 patch，且只允许运行时状态白名单字段，修改 `label`、`glyph`、`visible` 等静态属性返回 `422 state_field_forbidden`。
- **只有激活部署可见**：已注册但未部署的 Provider 不在 snapshot 中；先部署后注册时 snapshot 显示该 Provider 的已部署控件且 `online:false`，注册并持有租约后变为 `online:true`。Provider 标题、顺序、分组和静态属性全部来自 App 部署的 blueprint。
- **Hook 只读**：Hook 从 `hub.json` 读取 `readToken`、从 `bridge.json` 读取 `bridgeToken`，只读 snapshot/catalog 并向 bridge 入口提交标准事件；不读取、不发送 `manageToken` 或 Provider 写凭据。
- **App 关闭后的 Agent 语义**：MCP 服务随 App 退出而停止，Agent 的只读或草稿连接全部断开，不能生成新草稿、预览、审批或部署已批准内容。重新打开 App 后 MCP 按默认安全状态恢复（默认关闭；手动开启后仅只读，不保留上次的草稿写入授权），需要时再显式开启草稿权限。后台常驻的 Agent Gateway 不在本版本范围内。

## 4. 原生 Hub 命令行（可选，排障或手动运行）

App 启动后台服务时固定使用 `--background`。以下命令仅用于排障、开发或手动运行；所有选项只能在进程启动时指定，HTTP 管理接口不能修改。

```powershell
# 查看版本与全部选项
.\WinControlBar.Hub.exe --version
.\WinControlBar.Hub.exe --help

# 与登录自启相同的无控制台后台模式（App 启动后台服务时使用）
.\WinControlBar.Hub.exe --background

# 可选：不启动 Hook 注入/看护（仅排障；此时控制中心不会被自动接管）
.\WinControlBar.Hub.exe --background --no-hook

# 可选：默认关闭的旧版 v2 Provider 写入兼容开关（仅在明确需要旧版兼容时使用）
.\WinControlBar.Hub.exe --background --legacy-provider-publish

# 查看/安装/移除当前用户登录自启（只操作 HKCU Run 的 WinControlBar.Hub 值）
.\WinControlBar.Hub.exe autostart status
.\WinControlBar.Hub.exe autostart install
.\WinControlBar.Hub.exe autostart remove
```

- `--background`：每用户登录自启使用的模式；不弹控制台、不写 stdout，仍按日志选项运行；与 App 的启动按钮一致。
- `--no-hook`：关闭 Hook 注入与看护（默认开启看护，仅在排障/无控制中心环境使用）；状态接口回报 `hook.enabled=false`。
- `--legacy-provider-publish`：**默认关闭**。开启后只启用冻结的 legacy `/v2/providers/*` 写入兼容；不影响 v4 的永久 Provider 发布禁令，也不改变“只有 App 部署 blueprint 生效”的规则。不建议日常开启。
- 其他可用选项：`--state-dir DIR`（默认 `%LOCALAPPDATA%\WinControlBarDeck\v2`）、`--catalog-file FILE`（legacy v2 兼容 catalog）、`--v4-catalog-file FILE`（收窄 v4 catalog）、`--port N`、`--lease-ttl SEC`、`--no-bridge`、`--log-file FILE`、`--no-log-file`、`--hook-dll FILE`。
- `autostart install|remove|status [--state-dir DIR]`：幂等安装/卸载/查询当前用户 Run 值；不会修改其他 Run 项，也不会改写旧版 App 的 `WinControlBar` 值。
- 默认状态目录下同一时间只允许一个 Hub 实例；重复启动以退出码 2 结束且不覆盖现有发现文件。Hub 只监听 `127.0.0.1` 回环地址。

## 5. 数据目录与升级保留

- App 配置与日志：`%LOCALAPPDATA%\WinControlBar\config.json`（及 `.bak` 等兼容文件）
- MCP 凭据（DPAPI 保护）：`%LOCALAPPDATA%\WinControlBar\v3\mcp-secret.json`
- 声明式草稿：`%LOCALAPPDATA%\WinControlBarDeck\control-group-drafts-v4`
- Hub 状态与发现：`%LOCALAPPDATA%\WinControlBarDeck\v2`
  - `hub.json`、`bridge.json`：本次 Hub 进程的发现文件与凭据（仅当前用户 ACL 可读写；含本机凭据，不要外发）
  - `deployments.json`：已批准部署的持久化记录（重启后恢复）
  - `hub.log`（约 1 MiB 轮转，不含凭据）、`hub.lock`（单实例锁）
- 登录自启：`HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 的 `WinControlBar.Hub` 值
- 旧 M2 控件数据不读取、不迁移、不删除。

升级时先退出 App 并停止旧 Hub；替换安装目录文件不会删除上述用户数据。升级后已批准部署继续生效；Hub 重启后，仅存在于内存的 pending、事件队列、租约与运行态状态会清空，部署的 item 从 blueprint 初始状态重新开始，Provider 需重新注册并上报状态。

## 6. 回滚

1. 退出 App，并用任务管理器或 `Stop-Process -Name WinControlBar.Hub -ErrorAction SilentlyContinue` 停止当前 Hub；退出 Provider。若需要，先备份 `%LOCALAPPDATA%\WinControlBarDeck\v2`。
2. 将备份的安装目录内容复制回安装目录（至少恢复 `WinControlBar.exe`、`WinControlBar.dll`、`WinControlBar.Hook.dll`、`WinControlBar.deps.json`、`WinControlBar.runtimeconfig.json`、`renderer\catalog.json` 以及备份中其他 App/Hub 文件；若回滚到不含原生 Hub 的旧包，请同时移除安装目录中本包新增的 5 个 `WinControlBar.Hub.*` 文件）。
3. 重启 App（旧包按其自身方式启动后台）。若控制中心仍加载着新 Hook，退出控制中心或注销并重新登录后再打开。
4. 回滚到旧版本后，旧版本不会自动开启 MCP 或监听端口；如旧包不识别较新的 `deployments.json`，请使用第 1 步备份的状态目录恢复或经备份后清理。新版本再次安装时会覆盖恢复。

## 7. 安全边界摘要

- 本机同用户信任模型：Hub 仅绑定 `127.0.0.1`，每次启动随机生成 Provider 写凭据、只读凭据、管理凭据和 bridge 凭据；发现文件与状态目录仅当前用户 ACL 可访问；日志不记录凭据、请求体或响应体。普通回环 HTTP 无 TLS，不要将发现文件或端口暴露给其他用户/主机。
- 角色分离：`manageToken` 只用于 App 管理 API；`readToken` 只读 catalog/snapshot；Provider 写凭据只能注册/状态/事件；`bridgeToken` 只用于 Hook 事件入口；任何角色越权一律拒绝。
- Provider 是不可信的外部普通用户态代码：只能注册身份、上报运行时状态白名单字段、拉取事件，不能发布或修改布局；Provider 拥有本用户权限，安全边界不防范同用户恶意软件。
- Hook 仅渲染受限原语与模板，不执行脚本/XAML/任意代码，不持有管理或 Provider 写凭据。
- MCP 默认关闭；开启后默认只读（3 个只读工具）。显式允许 Agent 写草稿后只增加待审草稿工具，没有批准、安装、运行、停止、部署、设备或命令工具；关闭或重启 App 回到只读/关闭。
- 兼容开关 `--legacy-provider-publish` 默认关闭；即便开启也不会放宽 v4 Provider 发布禁令或管理 API 权限。
- App“关于”页显示应用图标、名称/版本、作者 **Linooos**、仓库源地址 `https://github.com/Linooos/Control_panel_editor`、GPLv3 开源许可说明与参阅链接；点击链接由系统默认浏览器打开。完整 GNU GPLv3 文本随本包 `app/LICENSE.txt` 提供，源码仓库同上。

## 8. 故障排查

- 总览显示后台服务未运行：点击“启动后台服务”；确认安装目录存在 `WinControlBar.Hub.exe` 及其同目录 `WinControlBar.Hub.dll`、`WinControlBar.Hub.Core.dll`、`.deps.json`、`.runtimeconfig.json`。
- 控制中心没有接管：确认后台服务运行中且未被 `--no-hook` 启动；按 Win+A 打开控制中心以启动 ShellHost；查看总览中的接管状态。Hub 日志位于 `%LOCALAPPDATA%\WinControlBarDeck\v2\hub.log`（不含凭据）。
- Agent 无法连接：MCP 只在 App 打开时可用，且默认关闭；在 App 的“连接 Agent”页手动开启，默认只读。
- Provider 无法改变控件：这是设计边界；控件布局必须由 App 审批并部署。Provider 仅可注册、上报运行时状态与拉取事件。

完整发布说明、检查清单与测试记录见仓库 `docs/RELEASE-v4.md`、`docs/RELEASE-CHECKLIST-v4.md`、`docs/TEST-REPORT-v4.md`。
