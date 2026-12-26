# Round 1 → DRAFT-2 处置记录

评审输入：`round-1-arch.md`（ARCH-01..16）、`round-1-hook.md`（H/P/X/U/J/B 系列）、`round-1-qa.md`（QA-01..18）。`docs/PLAN.md` 已更新为 v0.2 DRAFT-2；旧稿保存在 `docs/PLAN-v0.1.md`。

| 评审项 | 处置（DRAFT-2 位置） |
|---|---|
| ARCH-01 / QA-02 离线接管 | §3.2：新增 `lease_epoch`+instance 双 fencing；在线不同 instance `already_claimed`；离线过期允许新 instance 原子接管并 `lease_epoch++`；旧 epoch 全端点 `superseded`；SDK 初始 publish 可等 `retryAfterMs`；E2E recover 用新进程新 instance |
| ARCH-02 长轮询保活 | §3.2：`last_heartbeat` 仅 publish/heartbeat 更新；sweeper 不看 active_polls；SDK heartbeat 独立线程；每 provider 单 poll、全局上限 |
| ARCH-03 丢 commit/resync/已消费合并 | §3.4 整体改为每 widget 单槽 latest-wins 合并邮箱：commit 覆盖 change、poll 取走即清、无队列溢出；明确 at-most-once、新交互可覆盖未取走旧 commit；取消 resync |
| ARCH-04 / ARCH-13 / P-01/P-02 广播/句柄 | §5 放弃命名管道改用仅 loopback TCP 随机端口+bridgeToken（理由：stdlib 可取消、无句柄所有权竞态）；Hub 单 broadcaster 线程+单槽最新快照；Hook 单 Winsock owner 线程管理 socket/重连/outbox；UI 只 EnqueueEvent |
| ARCH-05 / P-03 帧上限 | §2 统一 `MAX_FRAME_BYTES=262144`、总 provider/widget 上限、字段字节/codepoint 上限；两端同限；超限不产生帧 |
| ARCH-06 / H-01/H-02/H-03 | §6.2/6.3：桥只持有纯数据 `shared_ptr<DeckMailbox>`；无后台 RunAsync/裸 this；UI 自有 DispatcherTimer 33ms 主动拉取；一次性附着，SetSite(null) 停 timer、Stop/join 客户端；不再读 m_config 非原子字段（用 g_clampEnabled 原子镜像） |
| ARCH-07 publish 清 rev | §3.3：state 必须带 `layout_revision`+`revision`；stale_layout/revision_conflict；同 revision 同体幂等返回；前面 publish 才重置 state_rev；旧 layout 事件丢弃 |
| ARCH-08 / QA-11 SDK 生命周期 | §7：明确 v1 不自动重连 Hub；lost 后停线程；心跳独立、事件 wait≤ttl/6；close/retire 幂等、回调异常处理、回调内 close 禁止 |
| ARCH-09 / U-01..U-04 交互 | §6.7 显式状态机 Idle/PointerActive/KeyboardDirty/Finishing/AwaitingResponse；AddHandler(handledEventsToo=true) 全路由；finalize 延后到下一 tick；trailing flush；键盘 250ms 空闲提交；远端写 RAII suppress；`awaitUntil` 无权威回推超时回退；范围设置先扩界 |
| ARCH-10 数据语义/精度 | §3.3：milli 定点整数运算、detail_mode auto/custom（null 恢复 auto）；order_index 仅由列表顺序生成；instance 只走 header；字符/字节双限制 |
| ARCH-11 资源上限 | §2/§4：provider/widget/poll/连接/body/frame 上限、每 Provider 令牌桶、health 统计 |
| ARCH-12 发现/隔离 | §4/§5：独立 `%LOCALAPPDATA%\WinControlBarDeck`；hub.lock 单实例；hubInstanceId；bridge.json 随机端口+一次性 token，hello 认证 |
| ARCH-14 / QA-12/13 / B-03 测试 | §9：真实 socket/pipe(现 TCP) 负向/并发/接管/溢出/慢客户端；native `deck_protocol_tests`；UIA 探针与 E2E 矩阵；时间盒 |
| X-01/X-02 行恢复 | §6.5 改为**单 DeckHost 行**：先本地构建完成再一次性插入一条 Auto 行；alive 标志；挂载活性检查；修补原始基线亮度移除（脱离仍清定义/记录实际 Append index） |
| X-03 名字/签名 | 唯一 host 名 + 索引 row 名；layout 结构化逐字段比较 |
| P-04 管道认证 | 随机 bridgeToken + hello；同用户信任边界写入文档；HTTP 仍 Bearer |
| P-05 at-most-once | §3.4/§6.7 明确不保证交付；回推超时回滚；真实硬件不在范围；skill 写明 |
| P-06 轮询/心跳 | Winsock select 20ms + stop 事件唤醒；Hub 每模型变化立刻广播；v1 无独立周期心跳但 TCP RST/close 可检测（Hub 进程死→断开） |
| J-01..03 JSON | §6.4 严格子集/UTF-8/代理/重复 key/整帧原子拒绝/数值 from_chars/C locale |
| B-01/B-02 构建/编译 | §6.1：build_hook.bat 改为优先 WCB_VSDEV/`C:\BuildTools` 回退；显式 include/hstring/AddHandler 注意；工具链已实测安装位置 |
| U-05 竖向布局 | §1 作为真机验证风险；offline/多控件/主题为附加，不阻塞最小 E2E；若裁切则限行或滚动设计 |
| U-06/ARCH-15 | detail MaxWidth55% + trimming；离线文案常量；不硬编码亮暗，主题复制前景在开发中实测 |
| ARCH-16 日志 | §4 hub.log 1MiB 轮转；fan_sim log 上限/脱敏 |
| QA-01 验收 | §1 客观表：drag 必须物理生效、状态/日志/截图/UIA（可得）三方；键盘不作通过；失败历史按 runid 目录保留 |
| QA-04 凭据/autologon | 实际只在一次性 linked clone 用用户提供的测试口令启用临时自动登录并已成功；不在工作区/最终文档/命令历史保存明文（临时脚本用完即删）；结束删除 clone。ROOT 从未启动 |
| QA-05 Python embed | 固定 3.12.10 embed zip，SHA256 `4acbed6dd1c744b0376e3b1cf57ce906f9dc9e95e68824584c8099a63025a3c3`；clone 内 `python.exe -c import` 成功。实现启动时显式把 `src` 写入 `._pth` |
| QA-07 vmtools | 已实际部署 1.3.1、doctor ok、allowed root 仅 `artifacts/test-exchange`；之后客户机内执行走 vmtools（已用 vm_powershell 安装工具链） |
| QA-08 工具链基线 | 已确认 `C:\BuildTools` MSVC 14.44.35207 + SDK 10.0.26100.0 含 winrt/cppwinrt；计划先编译未修改原始基线作为基线并记录 |
| QA-10 SDK 锁 / fan_sim | §7/§8：发送锁覆盖 revision+HTTP；fan_sim 状态都在 backend/event 锁内更新，周期循环只推同一权威 display，不复用旧实际值覆盖预览；加并发/顺序测试 |
| QA-17 live update | §1 明确移除“独立高级截图”硬要求，RPM 随 duty 变化已证明回推；可选增强 |
| QA-18 细节 | ttl/心跳取整规则；monotonic；revision 必填；见 §2/§3/§7 |

未完全照单全收：Renderer 在拖动/重建交叠时采用明确的**结构变化即取消旧交互并重建**策略（不发旧 commit），以收敛复杂度；真实硬件可靠性/自动远程重连/ack 不在 v1。将在 Round 2 由评审确认是否可接受。
