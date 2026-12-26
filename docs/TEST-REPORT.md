# 测试与验收报告

日期：2026-12-26。所有动态验证均在从 ROOT 快照 `1` 链接克隆的一次性 VM 或本机用户态测试进程内执行；ROOT 从未启动或修改。凭据和 vmtools 令牌不写入本报告或交付目录。

## 1. 交付物校验

| 项 | 值 |
|---|---|
| 最终 Hook DLL | `dist/wincontrolbar-hook/WinControlBar.Hook.dll`，548,864 bytes |
| 最终 Hook SHA-256 | `6C8FFFCC102AC588A0ED6ECA859D2953DECA663EC62375BD5F8297D2BE474409` |
| 最终 DLL 在克隆机安装目录的哈希 | 同上，重启后运行并 `hookConnected:true` |
| 基线（未改原始基线 Hook，clone 内编译） | 408,064 bytes，SHA-256 `957EE849D043F997F71947FF91AFC0A70133693B5EBFE029D7E748AB2FD666F3` |
| ROOT `.vmx` 基线 SHA-256 | `c6ce59861b72b861082c698ff50a2213d8c7799d66db781e218726c5939691dd`，验收清理时再次核对未变 |
| 构建日志 | [final-hook-build.log](build/final-hook-build.log)、[baseline-build.log](build/baseline-build.log) |

最终 DLL 由 clone 内 MSVC 14.44.35207 / Windows SDK 10.0.26100.0 以 C++20 x64 重新编译；唯一无害编译器警告来自 SDK cppwinrt 头文件的既有 `GetCurrentTime` 宏参数警告。

## 2. 主机侧自动测试（通过）

命令：`python -m unittest tests.test_hub -v`。最终输出保存在 [test-host.log](../artifacts/test-host.log)：`Ran 7 tests ... OK`，退出码 0。

覆盖内容：

- 固定 milli / HALF_UP / step 网格 / 自定义与 auto detail；ASCII id、布尔/数值类型、双向控制、NUL、重复 id、widget 上限拒绝。
- 租约 fencing：首发布 201/epoch1；同 manifest no-op；在线 `already_claimed` 带 retry；旧 epoch `superseded`；过期离线后新实例接管并递增 epoch/layout；旧 epoch 写入被拒。
- state：revision 递增、幂等返回、同 rev 不同内容冲突、stale layout 带 current 字段、按 provider 令牌桶 `rate_limited`。
- Hook event mailbox latest-wins、layout 替换清 pending、已带 seq/cursor 的 long-poll 基本行为。
- 真实回环 HTTP/TCP 集成：未授权 401、坏 bridge hello 被关、合法 hello 后 `hookConnected:true`、认证连接收到当前快照、事件回传触发 SDK 回调、连接断开 reflected false、重连收最新快照、SDK patch preview/commit/auto detail、retire。
- 两进程争用：新实例等待 lease 过期后 epoch2 接管并广播新值；旧进程停止后失效。

另运行 `python examples/fan_sim/provider.py --self-test`（[fan-sim-selftest.log](../artifacts/fan-sim-selftest.log)）：仿真后端预览只改预览 RPM 与 detail、不改 confirmed duty，commit 后才生效，退出恢复 40%/2400 RPM。

> 主测试用 Python unittest；没有引入第三方测试框架。测试中的 HTTP 日志来自本机临时端口，不包含生产 token。

## 3. Native C++ 测试（三套均通过）

在 clone 内用 MSVC 实际编译并运行，日志：[native-tests.log](build/native-tests.log)（`NATIVE_ALL_PASS`，退出码 0）。

| 可执行 | 结果 | 覆盖 |
|---|---|---|
| `protocol.exe` | PASS | 合法快照（中文标签、PUA glyph、小数/整数、序列号、connected:false）；20 个负例：截断、非对象、重复 key、NaN、`1e9999` 溢出、非有限、越界/非网格 value、错误类型、非法 UTF-8、字符串内原始控制符、超 32 层嵌套；每个前缀截断测试；500 次确定性字节变异不崩溃；milli JSON 格式（0/整数/小数/负数/0.001） |
| `state.exe` | PASS | 可执行规范模型：按下不动释放下一 tick→Idle 无幽灵事件、随后远端刷新/新拖动恢复；拖动 release 只提交一次最新值；Awaiting 忽略无关值、匹配确认、超时回滚；键盘 250ms 与 LostFocus；新按下抢占 Finishing 旧提交；第二活动指针忽略；离线取消且不再发事件 |
| `bridge.exe` | PASS | 实际 `DeckBridgeClient` 对回环 TCP 假 Hub：hello 字段/token、认证后首帧才 linkUp、>350ms 空闲不断（另实跑 E2E 远超 2s）、快照解析更新 mailbox、event 出站格式与值；服务端断开后 linkUp false 且不能把旧事件加入新代次；重连收新快照且旧 event 不重发；仅递增全局 epoch、不设 stop、无 UI timer 时 I/O 线程自停；`Stop()` 幂等有界 |

**范围说明**：`deck_state_tests.cpp` 是生产算法的可执行规范镜像，不是把 WinRT `hook_tap.cpp` 的私有方法直接单测；真实 Hook 的同一状态路径另有下面的物理拖动/离线/重启 E2E。`deck_bridge_tests.cpp` 与 `deck_protocol_tests.cpp` 链接的是实际生产 `.cpp`。

## 4. 隔离 VM 端到端（真实 ShellHost 注入）

环境：从 ROOT 快照1链接克隆 `WCB-Eval-20261226`（NAT 192.168.224.130，8 vCPU/8 GB，Win11 build 26300.9168），安装官方 WinControlBar 11.26300.2612.2503。安装包提供的原 Hook 408,064 bytes 已备份后替换为最终 DLL。Clone 内用 embeddable Python 3.12.10 运行最终 Hub、SDK 和 `examples/fan_sim`；未使用真实硬件。

配置 `config.json`：enabled=true、brightnessMode=off、customActions=[]、无隐藏 tile，仅显示原生磁贴 + 我们的 DeckHost。

| 验收 | 操作 | 客观结果 / 证据 |
|---|---|---|
| 首次显示 | 启动 Hub + fan_sim（epoch1/layoutRevision1）+ App，Win+A 打开 | [first-open.png](../artifacts/e2e/first-open.png)：6 个原生磁贴下新增 **一行**“风扇”，detail `2400 RPM`；Hook 日志 `DeckHost attached widgets=1`、bridge 日志 valid_snapshot widgets=1；health `hookConnected:true`。 |
| 物理拖动→预览/最终提交 | vmtools `vm_mouse_drag` 左键 (1225,558)→(1330,558)，900ms/24 步 | [after-drag-commit.png](../artifacts/e2e/after-drag-commit.png)：detail `3800 RPM`、thumb 右移。Provider [fan.log](../artifacts/e2e/fan.log) 记录 preview requested 45/50/55/60/65/70/75 → RPM 2600..3800，随后 **一次 commit requested=75, duty=75, rpm=3800**。periodic 权威回推使 UI 稳定在 3800。 |
| 强杀 offline / TTL | 强杀提供者进程（PID 已仅在 guest 日志），等待 8 秒（TTL6s + sweeper） | [offline-ttl.png](../artifacts/e2e/offline-ttl.png)：该行整体灰显、滑条禁用、detail 变为 `Provider 离线`，原生控件仍在。 |
| 新进程离线接管恢复 | 重新启动 fan_sim 新进程 | [recover-epoch2.png](../artifacts/e2e/recover-epoch2.png)：恢复在线可用，detail `2400 RPM`、thumb 回 40%；日志 `published duty=40 rpm=2400 leaseEpoch=2 layoutRevision=2`。 |
| 关闭重开稳定/不重复行 | Win+A 关闭再打开，等快照 | [reopen-stable.png](../artifacts/e2e/reopen-stable.png)：仍只有一行“风扇”，显示 2400 RPM；Hook 日志再次 `DeckHost attached widgets=1`，无重复行。 |
| 最终 DLL 重载 | 在 clone 重启 App/ShellHost 后用最终哈希 DLL 重载 | health：`providerCount:1, activePolls:1, hookConnected:true`；Hook 日志最后启动包含 `Deck bridge client started`。 |

证据目录含 [hook.log](../artifacts/e2e/hook.log)、[hub.log](../artifacts/e2e/hub.log)、[fan.log](../artifacts/e2e/fan.log) 与五张原始 1476×768 屏幕截图。未使用或伪造 UIA 自动化结果；视觉验收为上述真实 VM 物理截图，拖动通过物理注入的鼠标事件而非直接调 API 改值。

## 5. 已知限制与未覆盖项

- v1 仅支持 `quick.sliders` 的 slider 与内联 detail；不支持 toggle、button、独立 readout、多 slot、真实硬件驱动。
- 事件等待为 best-effort at-most-once；不保证每个 change 都被 Provider 看到，commit 也可能在网络/进程中断时丢失，无应用层 ack。
- 不自动重新发现/恢复 Hub 进程重启（Provider 进入 lost，需上层重启进程）；不实现自动跨 Hub 重启恢复 session。
- UI 使用 WinRT 普通 typed pointer 事件（`PointerPressed/PointerReleased` 等）而非低层 AddHandler handledEventsToo；实际 mouse drag 已成功，但极快手势/触摸笔在其它 Win11 版本仍应回归。
- 离线 Provider 的后端退出时若无法/未 retire，会一直占有该 provider id 直到 TTL 过期；期间新进程按设计 `already_claimed` 重试。
- Clone 仅用于一次性隔离测试，完成后已停止并删除；未保留凭据、邀请码或本机运行配置。
