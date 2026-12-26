# Round 1 — QA 与可复现性评审

- 评审对象：`docs/PLAN.md`（WinControlDeck v0.1，DRAFT-1）。
- 评审角色：QA 与可复现性；只读检查源码、`vmtools/SKILL.md`、`vmtools/references/TOOLS.md`、`WITH_VMWARE_MCP.md`、`SECURITY.md`、`install.ps1` 及现有侦察产物。除本文件外未写工作区，未启动、重启、克隆、快照或修改任何 VM，未安装软件。
- 只读基线：`vmrun list` 仅返回 `E:\VM\VMWARE\WCB-Eval-20261226\WCB-Eval-20261226.vmx`；ROOT 快照仍为 `default`、`1`；clone 快照数为 0。此结果只说明当时电源/快照列表，不等于 clone 的交互桌面、vmtools 或构建环境已验证。
- 结论：**核心方案值得做，但当前稿不能直接冻结。** 有 5 个 blocker；其中“离线后新实例无法恢复”和“Python embeddable 启动方式不成立”是与 DoD 直接冲突的确定性问题，桥接背压/停机与临时自动登录方式则会在收口阶段造成挂起或边界风险。建议先关闭 blocker、执行一次“工具链 + 最小竖切片”探针，再冻结其余细节。

分级口径：

- **Blocker**：不改就无法客观验收、按稿运行必然失败/可能挂起，或存在凭据/ROOT 边界风险。
- **Major**：很可能导致 E2E 不稳定、证据不可信或回归漏检，冻结前必须有明确改法。
- **Minor**：清晰度、可维护性或非关键体验，可与实现并行修。

## 逐条发现

### QA-01 [Blocker] DoD 的 UI 验收仍是“目视/应该/可选”，且把真实拖动降级为键盘

**证据**：§1 要求“能看到…拖动滑条后…文案刷新…灰显/离线”；§9.3 第 6–9 步写的是“视觉确认”“应灰显”“截图可选”，第 7 步规定拖拽失败时尝试键盘方向键。`vm_mouse_drag` 的 `ok` 只表示输入已派发，不表示滑块值改变。现有计划没有定义 passed/failed 的可计算条件，也没有利用已计划的 `AutomationId`。

**影响**：键盘可完成值变更，但不能证明“真实拖动”；截图存在也不能证明 Provider 收到了正确事件。最终容易出现“产物齐了，但无法判定是否真正达标”。

**可执行修改**：

1. 给行和详情文本也加稳定标识，例如 `WinControlBar.DeckRow.<key>`、`WinControlBar.WidgetDetail.<key>`；保留既有 slider 的 `WinControlBar.Widget.<provider>.<id>`。
2. 在 VM 里先做一个 5 分钟 UIA 探针（客户机管理员/交互 PowerShell，`UIAutomationClient`，按 `AutomationId` 查找并输出 JSON：`found/isEnabled/RangeValue/Current.BoundingRectangle/Name`）。不假设 ShellHost 内 WinRT 控件一定对当前权限的 UIA 可见；探针结果本身入库。若 UIA 不可见，则明确降级为“原始截图人工判读 + Hub/Provider 客观断言”，不要把人工结论伪装成自动通过。
3. `artifacts/e2e/<run-id>/result.json` 的必需检查至少如下，任一项失败即该 run `failed`：

| 检查 | 客观判据 |
|---|---|
| 初始可见 | Hub snapshot `local.fan/duty` 为 40、`2400 RPM`；UIA（若可用）找到且可见、`IsEnabled=true`、范围值为 40、详情文本精确为 `2400 RPM`；保留 `01-initial.png`。 |
| 真实拖动生效 | 仅用 `vm_mouse_drag` 从实测 thumb 区域作一次物理拖动；`change` 至少 1 条、`commit` 至少 1 条，最后一条 `commit` 的值 `v*` 等于 Provider 最终实际值。`v* != 40`、为 5 的倍数且在 `[20,100]`；Hub snapshot、UIA 当前值与详情均为 `v*` / `800+40*v* RPM`；保留 `02-after-drag.png`。不要断言 `change` 的确切条数——节流允许合批。 |
| 离线 | 强制终止 Provider 后，在 `TTL+2s` 内 snapshot `online=false`；UIA 若可用则 slider `IsEnabled=false`，详情为 `Provider 离线`；对灰显滑条再拖一次不产生新事件；保留 `04-offline.png`。 |
| 恢复 | 新 Provider 进程在 5 秒内 publish 成功，snapshot `online=true`；UIA 恢复启用、值 40、详情 `2400 RPM`；保留 `05-reconnected.png`。 |
| 无重复 | 关闭再打开控制中心，同一个 slider `AutomationId` 的 UIA 节点数为 1；若 UIA 不可用，两张原始截图 + Hook 日志行数辅助判定。 |

4. 键盘只作为独立的辅助用例；物理拖动未生效就是验收失败，不能改写成“键盘通过”。重试仅允许基于新截图修正坐标，次数有上限（例如 2 次），失败尝试及最终结果都保留。

### QA-02 [Blocker] “离线后由新 SDK 实例重新 publish 恢复”与 instance 规则直接冲突

**证据**：§4.4 规定已存在 Provider 时 publish 必须 instance 匹配，不匹配即 `409 superseded`；sweeper 只把 `online` 置 false，不清除 instance 或记录。§6 每个 `hub.provider()` 生成新的 `uuid4` instance，且 404 后不自动 republish。§9.3 第 9 步却要求“停 Provider → 离线 → 重启 Provider（SDK 新实例）→ 恢复”。一个被强杀、来不及 `retire` 的 Provider 会留下旧 instance，新进程必然收到 409，永远无法恢复。

**影响**：DoD 的离线/恢复链路按稿不可达；实现者可能误用“替换在线 Provider”来绕过，反而破坏 instance 防抢占语义。

**可执行修改**：

- 明确状态机：Provider **在线**时不同 instance 的 publish 仍返回 409；Provider **已租约过期/离线**时，允许持有新 instance 的进程重新 publish 并取得所有权。替换时一次性重置 `instance`、`state_rev`、事件队列/游标，设置 `online=true`、`last_seen=now`、布局 revision 递增。旧 instance 随后的 heartbeat/state/events/**retire** 均须 409 `superseded`（尤其旧进程的 `retire` 绝不能删掉新 Provider）。同一 instance 的重复 publish 仍按“更新 manifest”处理。
- 若不想改状态机，唯一诚实替代是给 SDK/`fan_sim` 显式持久化并复用 `instance`；但进程被杀后重启仍须人工保证同一个 id，普适性更差，不推荐。
- 必加回归：I1 publish → 强杀 → TTL 过期且快照 offline → I2 publish 返回 200、恢复 online → I1 的 heartbeat/patch/retire 全被拒且 I2 状态不受影响 → I2 在线时 I3 publish 仍 409 → I2 自己再次 publish 为 200。

### QA-03 [Blocker] 桥接 broadcast 的顺序、背压与停机路径均未闭合，可能阻塞 Hub 或退出挂起

**证据**：§4.6/§4.7 让变更方直接调用 `bridge.broadcast(snapshot)`，在 `write_lock` 内同步 `WriteFile`。仅靠该锁无法保证“先构造的旧快照先发”：线程 A 生成 seq=1 后被抢占，线程 B 生成并发出 seq=2，A 恢复后再发 seq=1，Hook 可看到 seq 回退。若调用方持有 Hub 状态锁，或同步写阻塞在对端不读的管道上，所有 HTTP/心跳都会一起卡住。`Stop()` 只写“关闭监听句柄唤醒阻塞”，但读线程此时阻塞在**已连接实例**的 `ReadFile` 上，关闭监听句柄不保证取消它。C++ 消费端也没有“丢弃非递增 seq”。

**可执行修改**：

- 改为桥接自己的单写线程 + **仅保留最新快照的待发槽**：在 Hub 锁内只做不可变快照构造并发布 `(generation, snapshot)`，不在锁内做任何管道 I/O；写线程唤醒后取最新值写出。旧中间快照可跳过，但已写出的快照 seq 必须严格递增。Hook 端同时丢弃 `seq <= last_seq` 的帧。
- 写路径要有超时/可取消性（overlapped I/O 或等价机制）；对端停止读取时断开该连接并回到等待新连接，而不是永久阻塞写线程。连接后首帧发送当时最新快照；重连不能补发过期帧。
- 停机必须能取消**当前连接**上的阻塞 ReadFile 并关闭监听实例（例如显式中断当前连接/取消对应线程的同步 I/O，或统一改为 overlapped I/O）；不能只关监听句柄。写线程与 accept/read 线程都要有截止时间地 join。
- `test_bridge.py` 必加：① 8 线程并发产生变更时，客户端观察到的 seq 严格递增，最终帧等于 Hub 最终状态；② 连接一个只连接不读取的客户端，连续变更多次后，HTTP patch 仍在 1 秒量级返回、`Stop()` 在 2 秒内完成；③ 客户端停在半行/空闲连接时 `Stop()` 在 2 秒内完成；④ 断开重连只收到最新快照，不收到回放的旧快照；⑤ 写入中途断开的错误不会把异常抛到 HTTP 请求线程。阈值可放宽，但不能只断言“最终能退出”。

### QA-04 [Blocker] 用“写 Winlogon 自动登录”作为 vmtools 前置，缺少安全的凭据处理和明确的授权/停止边界

**证据**：§9.1 第 1 步计划通过 `.reg`/`cmd` 写 Winlogon、`vmrun reset` 后进入桌面，并说临时密码只存在 clone。`vmtools/SKILL.md` 明确要求安装来自**交互登录用户的管理员 PowerShell**；`install.ps1` 将 `\VmAgent` 注册为该交互用户、AtLogOn、最高权限。`WITH_VMWARE_MCP.md` 要求凭据被拒零重试，自动登录设置只能由用户明确授权时处理。计划没有说明密码从何而来、如何避免进入脚本/参数/历史/产物。Windows 内置 AutoAdminLogon 的 `DefaultPassword` 是可还原的明文注册表值，不是安全保管。

**影响**：自动登录本身在一次性测试 clone 上可以是有边界的测试手段，但若用真实用户口令或把含密码的 reg/cmd 留在工作区，就会突破“密码不得入库”；若自动登录失败还反复 reset，会烧掉大量时间并仍然没有桌面。计划没有区分“已有可用桌面”和“需要恢复桌面”。

**可执行修改**：

- 先只读确认当前 clone 是否已有未锁定交互桌面；有就直接部署，不做 reset。桌面锁定/不存在时，首选由操作者在 VMware 控制台手动登录一次。登录后保持会话完成安装与 E2E，不把自动登录作为 DoD 的固定步骤。
- 只有操作者明确要求且确认仅作用于 disposable clone 时，才把它作为恢复手段：使用专为该 clone 创建的临时测试账号/凭据，不复用真实用户密码；密码只在受保护的内存/stdin 或经授权的系统密钥机制中传递，不写入任何工作区文件、命令行参数、转录、日志或截图。先校验 VMX 规范路径和 MAC 不是 ROOT。清理时删除整套 clone，并检查工作区没有登录脚本/转储残留。
- 每次自动登录只尝试一次并核验桌面；失败则走人工登录或记录 `blocked: no interactive desktop`，不进入 reset 循环。UI 证据缺失时仍可做后台主机测试，但不得宣称通过 VM E2E。
- 在计划里把“密码/令牌不进入仓库、`artifacts/`、最终压缩包和对话”的检查写成可执行的收口步骤，而不是只写原则。

### QA-05 [Blocker] Python embeddable 不按 `PYTHONPATH` 启动；版本也未固定到补丁和哈希

**证据**：§9.1 第 4 步只写“官方 embeddable Python 3.12 zip”；§9.3 第 3 步写“工作目录/ PYTHONPATH 指向 `C:\WCB\app\src\deckhub` 的父目录”。官方 Windows embeddable 包带有 `python312._pth`；该文件存在时 Python 自动进入隔离模式，环境变量（包括 `PYTHONPATH`）被忽略。只解压后设环境变量，`python -m deckhub` 很可能报 `No module named deckhub`。同时 `--hub-file`、discovery 和 SDK 都是 Python 侧实现，启动不了就整条 E2E 归零。

**可执行修改**：

- 选一个确定的 Python 3.12.x embeddable ZIP，记录官方 URL、SHA-256、解压后 `python.exe` 版本；下载后校验哈希再解压到 `C:\WCB\python`。
- 安装脚本显式编辑 `C:\WCB\python\python312._pth`，加入 `C:\WCB\app\src`（或把包放到 `_pth` 已声明的确定位置），再运行 `C:\WCB\python\python.exe -c "import sys,deckhub,ctypes,unittest,http.client; print(sys.version); print(deckhub.__file__)"` 和 `python -m deckhub --help`。两个命令的 stdout 进构建证据；不依赖 pip、用户 site 或外部 PATH。
- 主机测试是 3.14，客户机是 3.12：主机端请以 `ast.parse(..., feature_version=(3,10))`/ruff 类静态检查之外，至少在 VM 用 3.12 跑一次 SDK/fan_sim 的最小 unittest 或等价 smoke，避免 3.13/3.14 才有的行为掩盖问题。

## Major / Minor

### QA-06 [Major] E2E 证据固定文件名会覆盖失败历史，且缺少脱敏/防泄漏的收口定义

**证据**：§9.3 使用固定的 `01-initial.png` … `05-reconnected.png`；§9.4 只说“脱敏日志”“不入交付物”，没有结果结构、运行 ID 或自动检查。`hub.json` 含真实 bearer token，`invite.json`/`client.json` 也含秘密；一次误拷贝整个 `runtime` 或 `.runtime` 就会泄漏。

**可执行修改**：

- 每次运行写 `artifacts/e2e/<UTC时间>-<短runid>/`；原始截图不改名、不覆盖；`result.json` 记录 run id、UTC 时间、OS build、屏幕物理分辨率/工作区、Python/PS 版本、官方安装器与自编译 DLL 的 SHA-256、每项检查的 `expected/observed/status/evidence`。
- 只收允许清单：原始 PNG、UIA/结果 JSON、经结构化过滤的 snapshot、Hub/Provider/hook 日志、构建日志、哈希清单。明确禁止复制 `hub.json`、invite、client.json、带 Authorization 的请求日志；日志记录器与 SDK 本身先保证不打印 token。
- 收口时从临时秘密文件读取实际 token（只在内存中，不打印），扫描 `artifacts/` 与待交付目录是否出现该值、`Authorization: Bearer`、`DefaultPassword` 等；任何命中即停止打包。`.runtime` 不进入交付目录，并在最终删除后检查不存在。

### QA-07 [Major] vmtools 安装上下文、交换目录与回退策略不一致

**证据**：§9.1 第 2 步只写“以 pc 运行 install.ps1”，但安装脚本需要当前交互用户的高权限上下文，任务也注册给该用户；§9.2 要用 vmtools 把工作区 `src` 同步到客户机，而配置的 `--allow-root` 只有 `artifacts/test-exchange`，vmtools 的宿主侧拷贝源/目标必须在 allowed roots 内，直接以工作区源码为源会被拒。计划又写“失败回退 vmrun”，但 skill 的硬规则是安装成功且可达后，客户机内部日常执行和文件传输均走 vmtools；`DESKTOP_LOCKED` 时应停下 GUI 部分，不是换 vmrun 继续操作桌面。

**可执行修改**：

- 写一个只负责引导的步骤：vmrun 把 `vmtools.zip` 和安装包装入 clone → 在已登录的交互管理员会话中解压/安装（记录实际会话和安装日志）→ 重新取证 `\VmAgent` 为 Running、vmtools `doctor` 成功。`AdvertiseHost` 用复位后实际 guest NAT IP，并复核 host `client.json` 指向同一地址。
- invite 经 vmrun 从客户机取到宿主机私有的 `.runtime\vmtools\invite.json`；用 host CLI `configure --config .runtime\vmtools\client.json --allow-root artifacts/test-exchange --force`。之后所有入/出 clone 的源码、构建包、截图、日志先落到 `artifacts/test-exchange/{inbox,outbox}` 再搬运，不把整个工作区或 `.runtime` 加入 allowed roots。
- 删除“doctor 成功后仍日常回退 vmrun”的表述。仅 bootstrap 或 vmtools 不可达时的诊断/恢复使用 vmrun，且遵守 skill 的有界重试；`DESKTOP_LOCKED`/`DESKTOP_UNAVAILABLE` 时后台任务继续，GUI 证据如实记 blocked 并请操作者解锁。

### QA-08 [Major] 构建工具安装路径与原始基线脚本硬编码冲突，且未先做“原版可编译”探针

**证据**：`build_hook.bat` 第 14 行硬编码 `C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\Tools\VsDevCmd.bat`，而计划把工具装到 `C:\BuildTools`，又只写追加源文件，没有说明改定位逻辑。计划也未给出精确组件、安装退出码 3010 的处理和时间上限。原始基线本身没有 `.vcxproj`，因此能否只靠所选 workload 找到 C++/WinRT 头并成功 `cl /LD` 目前是未验证假设。

**可执行修改**：

- 先做 Phase 0：在 clone 里用确切安装器参数装 MSVC v143 x64 工具集、Windows 11 SDK 以及其 `cppwinrt` 头；记录安装器版本/签名和实际组件。退出码 0/3010 均记录，先不重启，只要文件齐就尝试编译。
- 要么直接装到默认 BuildTools 路径以复用原脚本，要么修改 `build_hook.bat` 用 `vswhere`/`VsDevCmd.bat` 的确定位置定位；二选一写死在计划中。安装后首先编译**未修改的24H2 基线**，记录 `cl` 版本、SDK 版本、退出码、DLL 架构和导出，作为工具链基线；未通过不得继续把失败归因于 Deck 代码。
- 给 M0 设 60 分钟硬上限。失败则保留 `install.log`/构建日志，报告“无原生构建产物”的缺口；不要靠多次重复安装或虚构 DLL 绕过。

### QA-09 [Major] 事件队列的 `resync_required` 没有协议出口，复杂合并策略缺少可判定语义

**证据**：§4.4 设置 `resync_required`，§4.6 在溢出时置位；但 `GET .../events` 的响应字段未定义，SDK 只返回/回调 `Event(seq,widget,type,value)`，没有任何地方读取或清除该标志。相邻 change 合并、commit 不丢、再次溢出丢任意事件等规则组合复杂，却只写“测试事件顺序/合并/溢出”。

**可执行修改**：

- 把 events 的成功响应固定为例如 `{"ok":true,"events":[...],"cursor":N,"resync":false}`；发生“非尾部 change 被丢弃”时本次响应带 `resync:true` 并随后清零。SDK 暴露 `Provider.last_resync` 或回调/返回值，文档说明收到后应刷新权威状态。若 v1 不打算消费它，就删掉标志和相应复杂度。
- 主机测试必须有可计算 oracle：满队列丢最旧 change 后 `resync` 恰好为 true；仅尾部 change 被新 change 替换不计 resync；commit 永不丢；游标只前进；消费后 resync 清除；慢消费者不导致内存增长。时间紧时，v1 可退回简单有界 deque + 丢最旧 + 明确 resync，延后“替换/合并”优化，不影响 DoD。

### QA-10 [Major] SDK patch 的 revision 锁范围不明；fan_sim 的预览更新会被 0.5 秒轮询覆盖

**证据**：§6 只写“锁内 `state_rev+=1`，POST state 带 revision；stale/superseded 不自动重试”，未说明 HTTP POST 是否也在同一临界区。若只锁递增，线程 1 取到 rev=1、线程 2 取到 rev=2 并先到达，则后发出的旧 patch 得 409，最终值取决于网络顺序。fan_sim 又让事件线程在 `change` 时 patch 预览值，同时主循环每 0.5s 用 backend 的旧 duty/rpm patch，两者可交错，拖动中/松手后可能出现 RPM 文案回跳或未处理 409，E2E 会抖动。

**可执行修改**：

- SDK 对每个 Provider 用一把发送锁覆盖“校验/递增 revision + 完整 POST + 结果处理”，使发往 Hub 的 revision 与实际到达顺序一致；或改成单一发送队列。明确同进程多线程 patch 的最终状态是最后一个取得发送锁的调用。`Provider.close/retire` 与发送的互斥也写清。
- 加一个真实 HTTP 的并发测试：两线程各做 N 次 patch，不出现预期外 409，最终 Hub 状态等于最后一次成功调用，revision/state_rev 匹配。用测试钩子延迟其中一个请求即可暴露“只锁递增”的 bug。
- fan_sim 在存在未提交 preview 时暂停周期性的“实际值”patch，或把预览状态与 backend 实际值分开计数，commit 完成后才恢复周期推实际值；主循环不要拿着锁睡觉。单测按顺序注入 change 45→change 55→commit 60（在 commit 的模拟延迟前后触发周期推），最终必须稳定为 duty=60、rpm=3200，最终日志/快照不回退到 2400。

### QA-11 [Major] Windows 上“优雅退出”不能靠强杀测试；Hub 重启/SDK 失联的 v1 决策仍未冻结

**证据**：§7.1 依赖 SIGINT/SIGTERM/KeyboardInterrupt 的 finally 执行 `restore_auto/retire/close`，但 §9.3 想用 vmtools 停止进程来验证离线；`vm_processes kill`/`taskkill /F` 是强制终止，不运行 Python finally，Windows 上也不能依赖向另一控制台进程发 SIGTERM 一定触发处理器。SDK `close()` 只 join 1 秒，但事件线程可能阻塞在最长约 15 秒的长轮询 HTTP 上；§4.4 对 Hub 重启后 SDK 是否自动重连仍写“评审决定”。

**可执行修改**：

- 明确两条独立路径：① **离线用例**用强制终止，不期待 finally，靠新实例回收（QA-02）；② **优雅清理用例**通过 `--duration` 自然结束，或增加受控的本地停止信号/文件，验证 `restore_auto=40`、`retire`、`exit` 日志和 UI 行移除。Provider 的 finally 分层 `try`，Hub 不可达时 `retire` 失败也必须继续 `close` 和写 `exit`。
- v1 冻结为：Hub 重启不自动重建 Provider 状态；旧 SDK 遇 404 标 `lost`、停止 heartbeat/event 线程并让 `close()` 有界返回；E2E 若重启 Hub，则同时重启 Provider。主机测试覆盖：404 后不再持续请求；关闭后活动长轮询在约 1 个 wait 窗口内收尾；Hub 新进程原子覆盖陈旧 `hub.json`，`discover()` 对连不上的旧文件抛 `DiscoveryError` 而非返回“可用”。自动重连/自动重发可列 v1.1。

### QA-12 [Major] 主机测试还停留在分类清单，缺少可执行的负向/恢复/并发/安全断言

**证据**：§8 仅列五个文件名和主题；“全绿”没有列出边界、失败后无副作用、停止时延、日志脱敏等断言。§4.8 有方向但未形成可逐项打勾的矩阵。

**可执行修改**：冻结以下最小自动化集合，全部针对真实 socket/真实命名管道，不以只调用内部函数代替：

| 组 | 必须覆盖的断言 |
|---|---|
| 输入负向 | 每路由缺/错/畸形 token→401；`/health` 例外；错 Content-Type；缺失/非法/多值 Content-Length；body 恰好上限与 +1；非法 UTF-8；NaN/±Inf；bool 当 number；label/title/detail/glyph/unit 恰在边界与 +1；widget 16/17；重复 id；非法 step/min/max/type/slot；未知字段。 |
| 原子/无副作用 | 多字段 patch 中一项非法时全部不生效，`state_rev`、`snapshot_seq`、队列、广播均不变；重复 publish 失败保留旧 manifest；stale/等值 revision 409；未知 widget 404；`visible=false` 不进入快照；空 `detail` 自动格式化。 |
| 租约/事件 | TTL 过期只广播一次 offline；心跳复活；活动长轮询期间不被误判离线；retire 立即唤醒 waiter 且随后 404；游标不回退；队列溢出/合并/resync 如 QA-09；stale/unknown/非滑块/非有限值 UI 事件被拒。 |
| 并发 | 多线程 patch + heartbeat + snapshot + publish/retire 不抛 500、不死锁；观察到的 snapshot seq 严格递增、HTTP 返回的状态来自某个完整提交而非半更新；并发 patch 的最终值与 SDK 发送顺序一致（QA-10）。 |
| 桥接 | QA-03 的并发/不读客户端/半行/重连/停止时延；另测多行一次读入、多段拼成一行、超长行丢弃至下一换行后恢复正常、畸形/未知字段帧不影响后续合法帧。 |
| SDK/示例 | discovery 缺失/坏 JSON/不可达/陈旧文件；真实 Hub 下自动心跳保持在线需用 `TTL>=3s`（0.3s TTL 配 1s 最小心跳间隔只适合直接 API 测试）；`on_event` 抛异常不杀事件循环；并发 patch；close/retire 幂等；`--duration` 正常退出；强制终止留下 offline。`--log` 每行是合法 JSON 且线程安全。 |
| 安全/证据 | 除 health 外全部认证；SDK 绕过代理；绑定地址仅 127.0.0.1；token 不在 stdout/stderr/日志/异常文本；正常退出删除自己的 `hub.json`；构建产物/测试结果目录未出现秘密标记。 |

### QA-13 [Major] C++ 解析器/客户端没有任何独立于 E2E 的测试，主机“全绿”覆盖不到风险最高的原生代码

**证据**：主机无 MSVC，因此 §8 的主机测试只覆盖 Python；C++ 的 `ParseDeckSnapshotUtf8` 承担转义/Unicode/数字/深度/截断处理，唯一验证却是把 DLL 注入 ShellHost 的完整 E2E。解析错误可能直接变成控制中心崩溃，而日志只能看到结果。

**可执行修改**：

- 增加一个很小的 native console test（同一 `cl`、C++20 编 `deck_protocol.cpp` + 测试 main），在 VM 中编译运行并把输出/退出码入库。共享 golden 向量至少覆盖：Hub 真实生成的中文/带引号或反斜杠标签、`\uXXXX`/代理对、负数/小数/指数、空 widgets、`connected:false`、截断、错误转义、NaN/缺失 seq/超深/超长；断言返回 `optional`/错误而不崩溃。
- 对 `DeckBridgeClient` 的分帧（半行、多行、超长、重连）可通过 mini server 或至少 QA-03 的 E2E 重连覆盖。若时间不够，这是应保留的少数 native 单测之一；不需要为它引入完整测试框架。

### QA-14 [Major] 只保护 HTTP，不保护命名管道的本地事件注入；默认 DACL 未作为安全边界审查

**证据**：HTTP 全部校验 Bearer，但 §4.7 的 `CreateNamedPipeW` 未指定 SecurityAttributes；任何能打开该 pipe 的本机进程都可向 Hub 发送伪造的 change/commit。`PIPE_REJECT_REMOTE_CLIENTS` 只挡远端，不挡本机。SDK/计划声称事件来自“当前 Hook”，实际身份只靠管道可连接。

**可执行修改**：

- v1 明确威胁模型：只信任同用户的本机进程；不把 UI 事件当作可信硬件命令。若这不可接受，需增加 Hook 与 Hub 的共享一次性握手秘密（不建议在收口期临时加协议）。
- 至少为 pipe 显式设置只含当前用户 SID、SYSTEM、Administrators 的 DACL，并保留 `PIPE_REJECT_REMOTE_CLIENTS`；创建失败走明确错误。加一个能验证非授权本地用户连接被拒的测试（若制作第二测试用户成本高，可先做 ACL 只读核对并标注未动态验证）；同时测试超长/畸形事件只影响发送者、不挤爆 Hub。

### QA-15 [Major] 回退、清理和 ROOT 完整性校验只有原则，没有 fail-safe 顺序和可核验判据

**证据**：§9.4 写最终 `vmrun stop` + `deleteVM` 并“确认 ROOT 关键文件未修改”，§11 写保留回退；但没有说明构建/部署/拖拽失败时由谁执行清理、clone 删不掉怎么办、哪些证据必须先拷出、如何证明删的是 clone 而不是 ROOT，也没有定义“ROOT 关键文件未改”的测量方式。

**可执行修改**：

- 所有 VM 操作脚本用 `try/finally` 记录阶段状态；退出码非零不吞。清理顺序固定为：尽力正常停 Hub/Provider → 收集并核对必需证据与哈希 → 停止 clone（先软停并有界等待，必要时硬停）→ 对**解析后的绝对路径、VMX 名称、MAC**三重断言目标是 `WCB-Eval-20261226` 后再 `deleteVM` → 确认该目录消失、`vmrun list` 不再有 clone → 删除 `.runtime` 秘密。任一步失败如实记录 `cleanup_failed` 和残留路径，不宣称已清理。
- ROOT 检查前置/后置都做：`vmrun list` 从未出现 ROOT、`listSnapshots` 仍只有 `default`/`1`、ROOT 的 `.vmx` SHA-256 和只读元数据与评审前快照一致；把结果写入环境证据。不要对 ROOT 做 snapshot/revert/delete。
- 回退分两级：DLL 已部署但 UI 异常时，clone 内停止测试进程并用备份的原版 Hook DLL 还原，验证原生面板恢复或直接停 clone；工作区源码/文档从不被 VM 回写（只经 exchange 收日志/产物）。失败 run 的证据目录保留，不回滚删除；只在成功打包并完成秘密扫描后整理交付索引。

### QA-16 [Major] 缺少时间盒、Go/No-Go 门和明确砍单顺序，按现有细节容易先做硬化再发现 E2E 不通

**证据**：§10 顺序把完整 Hub/状态机/桥/SDK/大量校验放在 VM 工具链和最小渲染之前，§4–§7 又包含事件合并、resync、精确节流、键盘 commit、复杂生命周期等大量非最小必要逻辑；§9 未给出任一阶段超时后的决策。

**可执行修改**：先冻结 blocker，再按“可运行竖切片优先”排期；M0 与 M1 可并行。建议预算（上限，不是工期承诺）：

| 阶段 | 建议上限 | 必须产出/停止条件 |
|---|---:|---|
| M0 工具链/部署 spike | 60 min | 交互桌面可用；vmtools doctor 成功；embeddable Python 能 import；**未修改原始基线**可编译出 DLL。任一关键项失败即停止原生 DoD 并报告缺口，不无限安装/登录重试。 |
| M1 主机后端竖切片 | 90 min | model/API/auth/lease、pipe 基本收发、SDK、fan_sim、最小真实 HTTP/管道测试通过。 |
| M2 最小 Renderer | 90 min | 在 clone 编译修改后的 Hook，注入后初始状态在控制中心可见并有第一张证据。 |
| M3 真实交互闭环 | 90 min | 物理拖动→change/commit→回推 UI；强杀离线；新实例恢复；验收 JSON 通过。 |
| M4 收口 | 60 min | 回归、文档、哈希/脱敏、删除 clone 与 ROOT 核对。 |

- **必须（DoD 核心）**：M0 基线与真实运行环境；认证的 Hub 状态/租约/基础事件；可用且可停的桥；真实拖动 commit/回推/离线/恢复；单 provider 一次真实 E2E 证据；清理和防泄漏。M1–M3 合计超过约 4.5 小时仍无“真实拖动生效”，应冻结增强项，只保留修复该闭环和诚实报告所需工作。
- **可延后**：Hub 重启后的 SDK 自动重发；复杂事件合并优化；键盘 commit；独立“数值不变但 RPM 变化”的展示；亮度/自定义 tile 与 Deck 多组合 E2E；更丰富的错误恢复。延后项必须是文档明确的限制，不是静默缺失。
- **最小真实收口**：一个 provider/一个 slider，在真实 26H2 控制中心完成一次物理拖动并由 Provider 回推最终值；强杀转灰显离线；新实例恢复；原始截图、UIA（可得时）/Hub/Provider 三方证据闭合；build/test/hash 可复现；无泄漏、ROOT 未动、clone 已删。先保住这条链，再加精度和性能。

### QA-17 [Minor] E2E“实时数据刷新”示例没有对应的确定性驱动，容易变成伪造或随缘截图

**证据**：§9.3 第 8 步要求“证明数值变化而滑条值不变”，但 fan_sim 的模型 `rpm=800+duty*40` 在 duty 不变时 RPM 不可能变化；“温度导致”只是举例，并未在示例中实现。

**可执行修改**：二选一。① 明确把独立 live-update 截图列为非阻塞增强并移除要求；DoD 的“回推状态后文案刷新”已由拖动后的最终 `detail` 证明。② 若保留，给模拟后端加一个明确标注的确定性输入（如 `--rpm-bias`/测试脚本在固定后台 duty 时施加一次偏移），导出 `03-live-update.png` 并断言 slider value 不变、detail 由 2400 变为指定 RPM、Provider 日志有对应 patch；不要由测试脚本直接改 Hub 状态冒充 Provider 采样。

### QA-18 [Minor] 若干数值/时间/接口细节应写死，避免测试与实现的边界解释不同

**证据**：§4.8 建议用 TTL=0.3s 加速，但 §6 自动心跳间隔是 `max(1, ttl/3)`，自动心跳测试不能用 0.3s TTL；§4.3 的 patch `revision` 可省略，意味着不经过 SDK 可无条件覆盖，语义要明确；租约计算写的是 `now-last_seen`，未指定单调时钟。

**可执行修改**：租约/sweeper 用 `time.monotonic()`，对外仍输出 UTC；自动心跳主机测试用 TTL 3–4s 并观察至少 2 个 TTL 后仍在线，短 TTL 仅用于直接 API 过期测试；文档明确“不带 revision 即无条件 patch”是否是有意设计，若是加对应测试，若不是则对已存在状态强制要求 revision。这些都是小改动，不应挤占 M2/M3 的排障预算。

## 收口建议（给 Lead 的决策摘要）

1. 先修 QA-02、QA-03、QA-05——它们不是文档措辞，而是确定的协议/启动/并发问题；同时按 QA-04/QA-07 把 vmtools 引导缩成一次性、无明文秘密、已登录桌面内完成的有界步骤。
2. 把 QA-01 的客观判据和 QA-06 的证据结构先写进计划，再实现 E2E；否则最后无法判断“灰显/恢复/拖动”是否真的通过。
3. 把 QA-16 的竖切片作为主计划：M0 基线先行，真实拖动漫游尽早跑通；事件合并、自动重连、键盘、独立 live-update 等都可后置。当前方案“能做”，但按全文同时做完再验收会把工具链和 UI 集成的风险堆到最后，收口概率偏低。
