# 已知限制

本包是 WinControlDeck v4 的原生 C# Hub + 薄 App 发布包。逐项测试证据见仓库 `docs/TEST-REPORT-v4.md`、`docs/RELEASE-v4.md` 与 `docs/reviews/v4-release-native-hub.md`。

1. **关于页与开源许可**：关于页显示 WinControlBar 图标、名称/版本、作者 Linooos、仓库源地址、GNU GPLv3 许可说明和参阅链接；链接由系统默认浏览器打开，离线时文字与许可说明仍显示。完整 GPLv3 协议文本随应用 `app/LICENSE.txt` 提供；源码仓库：`https://github.com/Linooos/Control_panel_editor`。
2. **原生主题与 DPI**：Light、Dark 运行时切换及 125% DPI 已有实机记录；最终布局回归在 Light/100% 取得像素实测，Dark/高 DPI 的最终行高与分割线对比度由主题资源和自动测试覆盖但未逐项实机；High Contrast 在测试镜像缺少主题包，仍为未验证（NOT-RUN）；DPI 150%、触屏/笔/多指针以及完整 hover/pressed/focus 视觉矩阵未验证或覆盖有限。
3. **后台服务与 Hook 看护**：Hub 是 Windows GUI 子系统程序，由 App 总览按钮或当前用户 `HKCU\...\Run\WinControlBar.Hub` 以 `--background` 无窗口启动，不使用系统服务、计划任务或提权。App 不提供独立的“停止后台服务”按钮；需要停止时请在任务管理器中结束 `WinControlBar.Hub.exe` 或注销登录。强制结束可能暂时留下旧的 `hub.json`/`bridge.json`，下次成功启动新实例会覆盖。
4. **App 关闭后的语义**：关闭 App 后 Hub、Hook、Provider 与已批准部署继续运行；MCP/Agent 接入、草稿、预览与审批随 App 退出而停止，重新打开 App 后 MCP 回到默认关闭/只读状态（不保留草稿写权限）。后台常驻的独立 Agent Gateway 不在本版本范围内。
5. **Hub 重启只恢复部署**：`deployments.json` 持久化已批准的不可变 blueprint；pending、待取事件、租约、slider 预览与 `snapshotSeq` 只存在于内存，Hub 重启后不恢复、不伪造确认；已部署 item 从 blueprint 初始状态开始，Provider 需重新注册并上报状态。
6. **Provider 权限边界**：Provider 只能注册身份、维持租约/在线、上报运行时白名单字段并拉取事件；不能发布、新增、替换或修改控件组/布局/模板/Provider 标题与顺序/静态属性；`/v4/providers/{id}/publish` 永久返回 `403 provider_publish_forbidden`。本包不附带 Provider SDK 或示例 Provider，Provider 由用户自行提供，按普通用户权限运行。
7. **旧 legacy v2 兼容**：默认仅保留只读与桥接兼容路由，`--legacy-provider-publish` 默认关闭。即使开启，也只冻结恢复旧 v2 Provider 写入，不改变 v4 的 App-only 部署规则；旧版本 Provider 被强杀且未正常 retire 时，legacy 行可能残留到 Hub 状态重置，属于既有遗留边界而非崩溃。catalog `2026.12.29.1` 的 `inline-slider`、`flex-left` 与新增 `flex-fill` 采用 42 DIP 固定 Row 框架；`flex-fill` 均匀分配项间空白、单项居中，要求每项固定宽度并拒绝无正余量或 `fill` 滑块行；`flex-left` 同样要求正余量。Windows 11 上该兼容模式已有热态实机记录；C# Hub 冷启动首轮若 legacy 控件在 Provider 自然 retire 前未出现，属于 Hook 侧首次刷新/latest-only mailbox 边界，打开控制中心后重试或重新发布即可恢复，不阻塞 v4 的 App-only 部署。
8. **旧 M2 控件运行时已退役**：源码树与发布包均不含旧 M2 控件页面、安装器、受管进程、Python SDK 或启动脚本；旧用户数据不读取、不迁移、不自动删除。
9. **平台**：仅支持 Windows 11 x64；ARM64 App/Hub/Hook 未支持（构建显式拒绝）。
10. **MCP 客户端兼容范围**：已用官方 MCP SDK 验证 Streamable HTTP JSON-response 的只读与草稿流程；未验证 stdio 传输以及 GET SSE/DELETE 会话终止。
11. **安全模型**：仅本机同用户信任边界；回环 HTTP 明文，不防同用户恶意软件或管理员级攻击；发现文件与日志不应外发。
12. **控件组布局与活动提示边界**：v4 固定模板使用 Row 框架：`slider_row`/`slider_with_state` 42 DIP、`info_row` 60 DIP、`action_tile`/`split_tile` 48 DIP，内容在框架内垂直居中；高度不进入 blueprint/snapshot。已部署控件按 Provider 分为大组，不同大组间显示分割线。等待指示为底部「任务管理器」右侧唯一的无底色静态 `•••`（Light 黑色、Dark 近白；不轮换、不占控件布局）；**不强制全局单飞行**，多个控件可同时 pending，指示器显示到最后一个操作完成。v4 控件仅在真实 offline/disabled/busy 时降淡；pending 不改变颜色或几何，仍以逻辑守卫防按钮重复提交。滑块在 commit pending 期间可继续拖动，Hook 只保留最新期望值排队，旧 commit ack/失败/超时释放槽位后立即发送最新值；provider 可能先收到之前已发出的旧值，最终以最新 commit 的权威 ack（含钳制/取整）为准，最新值自身失败/超时不无限重试。未来自由放置的 Canvas 模板（仅约束整体画布宽高）只保留扩展边界，本版未实现。
13. **长期计划项**：统一控件管理器、系统服务形态的后台宿主、真实硬件适配器、自由 Canvas 模板与 Agent 自定义布局 DSL 留待后续 ADR；本包不包含 64 位以外的二进制或任何脚本运行时 payload。
