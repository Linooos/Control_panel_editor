# PLAN-v3 App UX / 稳定性独立评审

评审对象：`docs/PLAN-v3.md` DRAFT-1；基线 `main @ d1e849a`。抽查 `src/WinControlBar/src/WinControlBar.App`、`src/renderer-v2/Hook`、`src/deckhub2`。

## Verdict

**Revise — DRAFT-1 不通过，5 个 blocker。** 方向成立：App v3 隔离、滑条区域只读运维+本地显示开关、MCP 默认关闭、审批与运行分离。`src/app-v3` 尚未创建，本评审针对计划与既有源码的冲突，修订并复审前不进入 A1/M1/M2；S1/S2 由架构评审另判。重叠处：`v3-security-qa.md` B3/B4/B7、`v3-architecture.md` B4/B5。

## Blockers

1. **B1 配置层达不到 D7，reload 有竞态。** `ConfigService.cs:61-80` 解析失败/为空就 `new AppConfig()` 并立即 `Save(false)`，静默覆盖并丢 `customActions`、`tileOrder`；`Save()`（82-92）用 `File.WriteAllText` 原地截断、无异常处理，磁盘满或 ACL 失败会在 UI 线程抛出崩溃。`AppConfig` 无 `JsonExtensionData`，未知字段下次保存即丢。Hook `hook_tap.cpp:5006-5044` 每秒按 mtime 读同一 `config.json`，`LoadHookConfig`（`config.cpp:273`）读失败返回默认值并被采用，与 App 非原子写相交会让接管/行/按钮闪变。**必须**：MCP、审批、审计、密钥不进 `config.json`；该文件只追加 `v2ProviderRowsEnabled/TilesEnabled` 两个缺省 true 的布尔；保存改临时文件+原子替换+备份，读失败不覆盖并可恢复；保存失败回滚开关并就地报错；v3 与 v1 App 不得并存写同一文件；Hook 解析失败保留上一份有效配置；S2 的重载链路对 v2 overlay 幂等，开关变化不重建原生列表。

2. **B2 App↔Hub 只读契约未冻结，D3 有字段拿不到且易误读。** App 只能从 `hub.json` 取端口与 `http_token`（`deckhub2/api.py:440-450`），该文件仅优雅停止时删除（523-532），崩溃/强杀后是陈旧文件。`/v2/health` 无鉴权，仅 api/catalog 字段（376-384）。A1 依赖的 `/v2/snapshot` 在 `API-v2.md` 无记载，实际返回 `debug_snapshot()` 诊断包 `{snapshot:{…connected:true…},providers:[…instance…],ttl,hookConnected,catalogAvailable}`：`snapshot.connected` 恒 true，不代表 Hook/控制中心已连接；按普通 snapshot 解析或据此显示“已连接”都会错。D3 的“离线原因”不存在：`sweep()` 只置 `online=false`，retire/未连接者直接消失，无 lastHeartbeat/reason。模板/原语完整定义只在需 Bearer 的 `/v2/catalog`，A1 未列。**必须**：冻结 App 专用只读投影（新只读端点或 `?view=app`，带 schemaVersion），白名单字段，页面与 MCP `wcb_status/wcb_snapshot_read` 共用，不透传 `instance` 等 debug 字段；`hookConnected` 单独呈现；离线原因要么 Hub 增字段，要么只写“离线（心跳超时或未连接/已退役）”，不猜“已崩溃”；纳入 `/v2/catalog` 按 hash 缓存。状态机写死：无 hub.json/坏 JSON/连接拒绝/超时/401/503/版本不符/正常；每次轮询与重连重读 hub.json 并核 api、hubInstanceId；超时 1–2 s、响应上限、后台执行；Hub 重启 401 自动恢复并提示。

3. **B3 受管子进程与 App 关窗/退出/崩溃生命周期未定义。** D5“关闭时立即停止监听”语义不清：主窗口 X 在 `MinimizeToTray=true` 时只 `Hide()`（`MainWindow.xaml.cs:115-124`），进程、监听、子进程都继续；`ExitApplication()`（138-152）先 `CleanupBeforeExit()` 再 `Close()`，`Closing` 会再调一次，新服务须幂等或收敛到单点。M2 没写运行中 Provider 在关窗到托盘、正常退出、崩溃/强杀、注销关机时终止还是留孤儿：留孤儿则重开 App 无 PID 归属可停（PID 复用），随 App 死则要确认 6 s lease 后离线灰显。**必须**：Job Object `KILL_ON_JOB_CLOSE` 回收整棵进程树；退出时停服并等待；持久化运行记录，重启只显示“上次异常结束/退出码”且不自动重启；托盘提示与菜单显示“MCP 运行中 · N 个控件运行中”并可停止；运行中拒卸载/换版本；状态机冻结为草稿/待审/已批准未安装/已安装未运行/运行中/已停止/异常退出(码)/Hub 不可见，不把 Hub `online=false` 当控件已停止。线程与令牌细则见 `v3-security-qa.md` B3、B7。

4. **B4 Python runtime 与打包 `wcb.v2` 的交付和失败态没说明，M2 在干净机器不可复现。** 计划只说 runtime 由 Operator 设置、只可 import 标准库与“打包的 wcb.v2”；仓库现只有 `src/sdk/wcb/v2` 源码，`examples/fan_sim/provider_v2.py` 靠 `sys.path.insert(.../src/sdk)` 导入；App 安装包不含 Python，也没有打包的 SDK 产物或版本校验。Win11 的 `python.exe` 可能是 Store 占位；解释器缺失、版本不符、SDK 不存在时“启动”显示什么完全空白。**必须**：冻结运行前置：文件选择器指定真实解释器绝对路径，用不执行草稿的方式探测版本并记录路径/SHA，与审批绑定；构建产出只读 `wcb.v2` 副本随 v3 分发并带 API/协议版本，启动器按安全评审 B7 的隔离参数注入；探测失败禁用“启动”并说明修复路径，不弹商店、不回落系统 `python`；审批/运行页如实写“以当前用户身份运行，非沙箱”，删去会被读成安全的措辞。

5. **B5 v3 的复制、打包与产品身份会与 v1 冲突。** 基线 csproj 用 `..\..\WinControlBar.ico`、`..\..\build\native\$(HookArch)\WinControlBar.Hook.dll`，`build.bat` 按旧目录；复制到 `src/app-v3/` 后不重写无法构建，新产物须显式携带已验的 v2 Hook（`dist/wincontrolbar-hook-v2`），不能捡到 v1 或缺失 DLL。`App.xaml.cs:29` 单实例 `Local\WinControlBar_SingleInstance`、窗口名、`StartupService` 的 HKCU Run 值 `WinControlBar` 都与 v1 相同：不改则 v3 被旧实例挡下，改了则与 v1 并存抢写同一 config（B1）。**必须**：D4 补冻结的部署/身份表（exe 名与版本、窗口标题/AppUserModelID、单实例与自启值、配置/日志/私有状态/密钥/审计路径、随附 Hook DLL 来源与 SHA、与 v1 是替换还是并存及迁移回滚）；`%LOCALAPPDATA%\WinControlBar\config.json` 必须沿用（Hook 固定路径），v3 私有文件放其子目录；A1 先交无行为变化的干净 clone 构建、启动与旧功能回归证据。

## Non-blocking recommendations

- **预览与开关语义**：A1.3 的“一致 token”须落成冻结数值表/ADR，Hook 与 App 预览共用并有并排截图；S1 未过关时预览只标“App 内示意，不驱动控制中心”，显示 seq 与更新时间，不给可拖滑块或 hover 暗示。本机关闭显示时写“Hub 在线，本机已隐藏”，不要画成离线；`wcb_status` 若不含本机可见性，文案应注明这是 Hub 视角。
- **页面生命周期与 i18n**：新增“滑条区域”“MCP 与自定义控件”导航项，同步 `MainWindow.ApplyLanguage` 与 `SelectionChanged`；页面每次导航均新建实例，Loaded 订阅、Unloaded 退订并取消轮询/CTS，禁止静态事件留根。`Loc.T` 缺 key 静默返回 key 本身，补中英 key 对齐检查。
- **长文本与空/错态**：Hub 已限 title 32 码点、label 32、detail 64；真正超长的是 App 的路径、SHA、错误、客户端配置。单行用 `CharacterEllipsis`+ToolTip/复制，说明 Wrap，JSON 等宽并仅自身横向滚动；长文本不得挤掉开关。空/错态须逐项设计：无 hub.json、坏 JSON、401、catalog 无效、无 Provider、全离线、本机隐藏、端口冲突、无效解释器、配额拒绝、校验失败、崩溃退出码、审计截断；就地 InfoBar，不弹窗风暴。
- **刷新、主题、无障碍**：刷新 1 s 级并失败退避 2→5→15 s，HttpClient 复用、后台解析、离开页面即停；Light/Dark/HC、100/125/150%、640 DIP 宽与键盘焦点实测，状态不只靠颜色。MCP 服务用 `TcpListener`/Kestrel 显式绑 `127.0.0.1`，不用普通用户常被 URL ACL 拒绝的 `HttpListener`。
- **MCP/审批交互**：token 默认掩码，仅复制/轮换时显示，含 token 的客户端片段不进日志/审计；审计用内存环形上限（如最近 200 条：时间/tool/结果码/耗时）；降档、轮换、关闭立即断开旧会话并刷新 UI。每次进程启动 MCP 一律从关闭开始，不继承上次开启、不随开机自启。批准后草稿被改，审批页标“已改动，原批准不适用”并禁用启动；批准与启动分开，均不用默认焦点；展示 diff、入口 SHA、解释器绝对路径、参数、cwd、SDK 版本；日志限行数、可暂停滚动、可复制并清洗 ANSI/控制符。
- **重置与托盘**：Settings“恢复默认”会重置含两个新开关的全部配置，确认文案需列出影响或另设“恢复默认显示”；托盘 tooltip/菜单带 MCP 与运行计数；退出顺序固定为停受管进程→停 MCP→释放端口→原 Injector 清理。

## Required gates/tests

- **A1 配置兼容/耐久**：v1 基线 config 启动 v3 正常；两开关经 reload 生效且 Hook 重启后仍生效；截断 config、只读/满盘、写中杀进程下旧文件不丢，有备份恢复与可见错误；100 次“保存×Hook 每秒读”无半态、无重复行；v1 App 读 v3 配置后的字段丢失有记录；重置默认的确认与结果截图。
- **A1 Hub 只读状态（真实 deckhub2）**：覆盖无 hub、无 hub.json、坏 hub.json、陈旧端口、Hub 重启 401、版本不符、坏 catalog、空、在线、离线 TTL、retire、恢复；断言 UI 不把 `snapshot.connected` 当 Hook 连接，`hookConnected=false` 时预览不暗示控制中心正在显示；超时、响应超限、畸形 JSON 不崩不卡 UI；401 后自动恢复。
- **A1 界面证据**：Light/Dark（HC 如支持）×100/125/150%×640 DIP 宽的新页与总览 v2 简状态截图；中/英切换；键盘与焦点走查；源码与事件检查确认无 catalog/业务值写入口。
- **回归与打包**：干净 clone 构建 v3 成功并随包 v2 Hook；旧页面（总览/系统卡片/自定义按钮/设置）、注入接管、重置/退出接管、托盘、关闭到托盘、第二实例、登录自启均回归；Exit 后 `netstat` 无 MCP 监听、无受管 Provider 残留；强杀 v3 后按 Job Object 断言子进程回收，重启只显示“上次异常结束”。
- **M1/M2 界面**：开/关、端口占用、档位切换、token 复制/轮换、片段复制；关闭与退出后端口释放、旧 token 失效；重启 App 后 MCP 默认关闭；审计上限与脱敏抽查。无 Python 干净机：无效/Store 占位/版本不符解释器均有可读错误且启动禁用；指定有效解释器后批准→安装→显式启动→真实 Hub/Control Center 出现行与磁贴→Stop（含约 6 s lease 的中间状态文案）→Remove 无残留；批准后改草稿 UI 标红且不能启动；运行中退出/卸载/改 runtime 被拒并解释；崩溃退出码与日志可见、不自动重启。
