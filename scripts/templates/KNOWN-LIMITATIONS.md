# 已知限制

本包是 WinControlDeck v4 发布包，不代表所有长期计划项均已完成。逐项测试证据见仓库 `docs/TEST-REPORT-v4.md` 与相关评审报告。

1. **关于页为空白占位**：独立的“关于”导航项存在，但页面内容按产品决定保持空白。
2. **原生 S1/S2 仍有限制**：已验证 Light/Dark、静态 busy/disabled/offline、pending 延迟确认、spacer 切换、长文本截断、基础重启恢复；High Contrast、125%/150% DPI、物理 Thumb 拖拽、100 次开关压测及完整故障注入矩阵未形成完整验收证据。
3. **App 控件组页为只读示意**：v4 实时 snapshot 与待审草稿均以只读示意显示，不驱动设备，也不等同于 Hook 原生模板的逐像素效果；无实时 v4 内容时回退 legacy v2 展示。
4. **P4 草稿是声明式草稿与只读预览**：没有审批、安装、运行、后端绑定；不支持自定义模板或布局 DSL；跨进程写入通过草稿目录锁串行化，超时返回 `store_busy`。
5. **旧 M2 Python 运行时源码仍留在仓库**：P5 再决定归档或删除；本发布包不包含旧 `controls/`、`launcher` 或旧 SDK payload。
6. **平台**：仅 Windows 11 x64；ARM64 App/Hook 未支持（构建显式拒绝）。
7. **示例 Provider 文案**：`examples/v4_demo/provider.py` 的部分默认中文标题存在源文件编码遗留，不影响协议与功能。
8. **MCP 客户端兼容范围**：已用官方 Python MCP SDK 2.4.1 验证 Streamable HTTP JSON-response 只读与草稿流程；未验证 stdio 或 GET SSE/DELETE 终止。
