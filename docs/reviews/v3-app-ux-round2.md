# PLAN-v3 二轮复审（App UX / 稳定性）

评审对象：`docs/PLAN-v3.md` DRAFT-2 §8（§8.5–8.8 优先于前文）；首轮见 `v3-app-ux.md`。

## Verdict

**APPROVED WITH GATES — 首轮 B1–B5 在计划层全部关闭，无新增 blocker。** §8.5–8.8 对部署/配置、只读投影、MCP 与受管运行给出可执行规范。`docs/spec/mcp-v3.md`、`docs/spec/custom-control-v3.md`、ADR 0003 尚未落盘，按 §8.9 作为 V0/M1/M2 前置门槛，不构成本轮 blocker；DRAFT-1 中“保持未知字段/失败可回退”等宽松表述不再作为验收口径。

## 首轮 Blocker 关闭情况

- **B1 配置 → 关闭（§8.5）**：替换式部署沿用同单实例与 config 路径；`AppConfig` 加 `JsonExtensionData`；损坏/空/半写不覆盖，保留 `.bak` 或旧有效文件并显示可读错误；同目录临时文件+原子替换+备份；保存失败回滚 UI 开关并就地报错；仅两个缺省 true 的开关进 `config.json`，v3 私有状态移入 `WinControlBar\v3\`；Hook 解析失败保留上次有效值，App 唯一写者。首轮“丢 `customActions`、半写被 Hook 默认值采用、磁盘失败崩 App”三条均已正面消解。
- **B2 Hub 只读 → 关闭（§8.6）**：独立 `readToken` 仅可读 health、catalog、`/v2/app/snapshot`；带 `schemaVersion` 的白名单 DTO 剔除 `instance`/内部 timing，页面与 MCP 共用并限大小/截断；`hookConnected` 独立显示；离线只写“离线/未连接/已退役”可证状态；状态机覆盖无发现文件、坏 JSON、旧端口/拒绝、超时、401、503、版本不符，1 s 轮询与 2/5/15 s 退避、禁代理/重定向、后台解析、离页取消。`snapshot.connected` 误读与虚构“离线原因”均被排除。
- **B3 生命周期 → 关闭（§8.5、§8.8）**：关窗仅隐藏时托盘 tooltip/menu 显示“MCP 运行中/N 个控件运行中”并可一键关闭；真正 Exit 顺序为停受管进程树→停 MCP 释放端口→原清理；Job Object `KILL_ON_JOB_CLOSE`、CREATE_SUSPENDED→Assign→Resume、Stop 限时杀整树 ≤5 s、App 崩溃由 Job 回收；运行记录持久化，重开只显示上次退出码/异常结束且不自动重启；UI 区分“进程已停止”与约 6 s lease 后 Hub 离线。`ExitApplication` 双重清理的幂等留作 gate。
- **B4 Runtime → 关闭（§8.8）**：Operator 选真实 `python.exe` 绝对路径，拒绝 Store 占位/shim/`py.exe`；用不执行草稿的方式探测版本/SHA 并绑定审批；缺失/不符禁用启动；随包只读 `wcb.v2` 副本带版本/协议信息，不依赖宿主 PYTHONPATH；隔离参数、私有 launcher 注入 SDK、环境白名单且不传任何 token。干净机无 Python 的失败态可落地。
- **B5 复制/身份 → 关闭（§8.5）**：v3 是安装位替换而非与 v1 并存；同产品身份、单实例名、HKCU Run 值、config/日志/托盘语义；部署前备份旧目录，复制时携带 `dist/wincontrolbar-hook-v2` 已验 DLL 而非旧 native 路径；旧 App 关闭后部署，回滚用备份。首轮相对路径失效与并存抢写两个冲突均消除。

## 非阻断观察

- 回滚到 v1 备份后，v1 会忽略并在下次保存丢弃两个新开关；再升级回 v3 时显示偏好恢复默认开启。属可接受降级，须写入回滚说明并实测。
- §8.6 字段清单未列 `leaseTtl`/`ttl`（首轮 D3/A1 提到 leaseTtl）；若页面展示租约秒数，应在 `app/snapshot` 或 discovery 契约中明确来源，不得用 UI 常量猜。
- MCP 审计不存完整路径只约束审计；审批记录仍须展示入口 SHA 与 runtime 绝对路径。

## Required gates

1. **G-A1-配置耐久**：安全环境注入截断、半写、只读、满盘、写中杀进程与 100 次“保存×Hook 每秒读”；断言旧 `customActions`/`tileOrder` 保留、`.bak` 可恢复、Hook 保留上次有效值、保存失败回滚且不崩；`.bak` 不被当作第二份活配置读取；回滚 v1→再升级 v3 的开关结果截图。
2. **G-A1-Hub 契约**：`readToken` 对 publish/state/retire/events 全拒；App 与 MCP 全部出口（日志、Store、审计、错误、工具返回）模糊测试无写 `token`；真实 Hub 覆盖缺失/坏发现文件/陈旧端口/重启 401/503 坏 catalog/空/在线/离线 TTL/retire/恢复；DTO 白名单、`schemaVersion` 不符拒绝、截断标志与超时；`hookConnected=false` 时预览不得宣称 Control Center 正在显示。
3. **G-A1-打包与退出**：干净 clone 由 `src/app-v3` 构建并随包 v2 Hook；替换部署与备份回滚脚本实跑；旧页面、接管、托盘、关闭到托盘、自启、第二实例回归；`--background` 启动时 MCP 为关；Exit 与托盘“停止并退出”均验证端口释放、受管进程树清空、清理恰好一次。
4. **G-M2-运行界面**：缺失/Store 占位/shim 三类解释器禁用启动并给出原因与修复入口；打包 SDK 版本/哈希、入口、解释器 SHA 均入审批并篡改拒启；强杀 App 后子/孙进程被 Job 回收；重启只显示上次退出码；Stop 后约 6 s 内明确显示“进程已停止，Hub 仍在线至租约到期”，且审批/运行页保留 §8.4 的醒目“同用户代码、非沙箱”说明。
