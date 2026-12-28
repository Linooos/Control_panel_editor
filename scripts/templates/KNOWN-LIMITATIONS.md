# 已知限制

本包是 WinControlDeck v4 发布包，不代表所有长期计划项均已完成。逐项测试证据见仓库 `docs/TEST-REPORT-v4.md` 与相关评审报告。

1. **关于页为空白占位**：独立的“关于”导航项存在，页面内容按产品决定保持空白，不附带外部项目信息。
2. **原生主题与 DPI**：Light、Dark、运行时 Light→Dark→Light 及应用后重启逐页对比通过；DPI 125% 实机通过。High Contrast 在测试镜像缺少主题包，未验证；DPI 150%、触屏/笔/多指针未验证；更完整的 hover/pressed/focus 视觉矩阵仍有限。
3. **App 控件组页为只读示意**：v4 实时 snapshot 与待审草稿均以只读示意显示，不驱动设备，也不等同于 Hook 原生模板的逐像素效果；无实时 v4 内容时回退 legacy v2 展示。动态卡片在主题切换时重建，可能重置列表内键盘焦点，不丢数据。
4. **P4 草稿是声明式草稿与只读预览**：没有审批、安装、运行、后端绑定；不支持自定义模板或布局 DSL；跨进程写入通过草稿目录锁串行化，超时返回 `store_busy`。
5. **S2 边界**：legacy v2 + v4 混合在 legacy 优雅退出后自动恢复 v4；若 legacy provider 被强杀且未 retire，Hub/Control Center 可能残留陈旧 legacy 行直到 Hub 状态重置，此为已知遗留问题，非崩溃。
6. **旧 M2 运行时已从源码树退役**：P5 删除旧控件页面/安装器/受管进程/Python SDK/launcher；本发布包不含旧 `controls/`、`launcher` 或旧 SDK payload；旧用户数据不读取、不迁移、不自动删除。
7. **平台**：仅 Windows 11 x64；ARM64 App/Hook 未支持（构建显式拒绝）。
8. **MCP 客户端兼容范围**：已用官方 Python MCP SDK 2.4.1 验证 Streamable HTTP JSON-response 只读与草稿流程；未验证 stdio 或 GET SSE/DELETE 终止。
9. **长期计划项**：统一控件管理器、后台宿主/系统服务、真实硬件适配与 Agent 自定义布局 DSL 仍按计划留待另案 ADR。
