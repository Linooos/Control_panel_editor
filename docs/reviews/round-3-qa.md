# Round 3 — QA 最终签收复审

- 对象：`docs/PLAN.md` v0.3 DRAFT-3（冻结候选，SHA-256 `B885583202A13D257253A4A28851AA14961105726D09218DA82ED84DCDB3F612`）；旧版 `PLAN-v0.2.md`、`round-2-qa.md` 及实际准备证据。
- 范围：只读复审；未修改 PLAN、源码或测试，未启动/停止/修改 VM。仅写本文件。
- **最终 Verdict：APPROVED TO IMPLEMENT WITH TEST GATES。** Round 2 的 QA2-01..07 在计划契约层全部关闭；没有新 Blocker。当前仍是“已冻结的计划 + 已完成的工具链准备”，不是实现验收通过。G1–G4 的产品证据必须按下方 gates 重新产生；准备阶段的日志不能替代最终测试。

## 1. Round 2 发现核对（QA2-01..07）

| 项 | 状态 | 复审依据 | 必须保留的验证 gate |
|---|---|---|---|
| QA2-01 接管时在途长轮询 | **CLOSED** | §3.1 `poll_owner:(epoch,token)`；§3.2 接管时 `poll_owner=None`、`notify_all`、旧 poll 检查 epoch/instance 返回 409，`finally` 仅 owner 匹配才清；同 epoch 新请求替换旧 owner。§3.2/§6 SDK 将 `poll_in_progress/too_many_polls/rate_limited` 视为瞬时并退避，只有 superseded/404/401 等才 lost。 | G1 必测：I1 的 GET 已挂起→停心跳/过期→I2 接管；I2 的 events 无需等旧 wait 超时即可成功；旧 poll 得 409、不消费 I2 事件、不清 I2 registration；SDK 收到一次 `poll_in_progress` 不置 lost。 |
| QA2-02 fan_sim TOCTOU | **CLOSED** | §6 `publish_gate=RLock` 覆盖“读/改状态 + patch”；`change` 仅改 preview 字段并把 `detail` 发成“预览 … RPM”，**不 patch authoritative value**；commit 在 gate 外 sleep、醒来后 gate 内一次完成 confirmed 更新与 patch；周期线程 preview active 时跳过。与 §5.6/§1 的 per-widget await 语义一致。 | G1 必测 barrier：周期线程读 preview 后被暂停→事件线程完成 commit→恢复旧周期动作；最终必须 confirmed=60/rpm=3200，不允许旧预览 patch 后写。常规预览应为旧权威 value + `预览` detail，commit 后才改 value。 |
| QA2-03 限流与 30Hz 写突发 | **CLOSED** | §3.3 cap=240、refill=120/s，明显高于 30Hz 拖动 + 2Hz 周期 + heartbeat；SDK 对 429 有界重试 ≤2 次并尊重 Retry-After，state revision 幂等使重试安全；明确要求持续 5s 30Hz 测试。 | G1 必测持续 5s（建议 8s）30Hz change/state 写并混入 heartbeat/commit，无非预期 429、无 lost、最终一致；另测人为耗尽桶→429→等待恢复与 SDK 重试上界。 |
| QA2-04 change 要求与 at-most-once 冲突 | **CLOSED** | §1 drag 现在只强制至少 1 条 `commit`；`change`/预览明确 best-effort、不参与 pass/fail。§1 reflect 与 §6 预览仅为“预览 … RPM”，最终 detail 由 commit 后权威 patch 产生。 | G3：健康路径须看到最终 commit 且值/读数/Hub/截图一致；未观察到 change 不得判失败；不得把预览文本当作权威完成证据。 |
| QA2-05 TCP 未认证连接替换有效 Hook | **CLOSED** | §4 acceptor 将新连接作为独立未认证对象，不触碰 active；2s 内 hello token+hubInstance+proto 验证成功后才在 `conn_lock` 下替换 active；失败/超时只关新连接。`socket.timeout` 仅空闲，按 stop/绝对 deadline continue。 | G2 bridge harness 必测：有效 Hook 已认证并持续收帧时，注入错误 token、错误 hubInstance、半行超时、反复连接/断开；有效连接不得 EOF/丢后续帧；只有正确新连接才替换。 |
| QA2-06 hubInstanceId 根校验/旧 outbox | **CLOSED** | §5.2 `hubInstanceId` 为 32hex 必需根字段；§5.3 配置/快照校验 hubInstanceId，切换/断线清 outbox、清帧与 hello 状态，`linkUp` 仅在有效快照后 true；§3.4/§5.2 事件行带 hubInstanceId，Hub 必须匹配；§4 bridge.json 同字段。 | G1/G2 必测模拟 Hub 重启后 `layoutRev=leaseEpoch=1` 重置：旧 Hub id 的排队事件被 Hub 拒绝且 Hook 切换时已清空；错误/缺失/截断 hubInstanceId 的帧整帧拒绝并保留旧 latest。 |
| QA2-07 recover 判据含糊 | **CLOSED** | §1 recover 明确新进程新 instance、等待/重试 `already_claimed`、≤TTL+3s、`leaseEpoch=旧+1`、snapshot `online=true,value=40,detail=2400 RPM,layoutRev>=1`、旧 session 409；`recover-input` 明确可选附加。 | G3：最终截图/UIA（可得）+snapshot 必须为 40/2400 新 epoch；可选二次拖动只能作为额外证据，缺失不影响核心 recover 判定。 |

**结论**：七项均为计划层 CLOSED；其中 QA2-01、02、03、05 的自动化用例是签收时约定的实施 gate，不是文档再欠项。

## 2. 实际准备证据核对

### 2.1 Baseline 原始基线编译

- `artifacts/build/baseline-build.log` 实际存在（512 bytes，UTF-16LE；与 `artifacts/test-exchange/outbox/baseline-build.log` 同尺寸/时间）。解码可见编译源 `config.cpp`、`hook_tap.cpp`，SDK 头 `C:\Program Files (x86)\Windows Kits\10\include\10.0.26100.0\cppwinrt\winrt/impl/Windows.UI.Xaml.Media.Animation.0.h(2309): warning C4002`，随后“正在生成代码…”“正在创建库 config.lib 和对象 config.exp”，末行 `BUILD_EXIT=0`。
- 因此**可以确认**：使用 SDK 10.0.26100.0 C++/WinRT 头编译未修改原始基线源码返回 0，有一个可解释的基线 warning（不应当作 Deck 回归；最终构建应记录 warning 对比）。原 QA-08 的“先证明未改原始基线可编译”已履行。
- **证据完整性边界**：该小日志本身不含 cl 完整版本横幅、完整命令、输出 DLL 路径、PE 架构/导出或哈希；工作区目前也没有 baseline DLL 可供复审者重算。MSVC 14.44.35207 与 DLL SHA-256 `957EE849…66F3` 是 Lead 报告值，本轮无法从日志原文独立复核全值。建议 G2 冻结/原件导出时把完整 build stdout、`cl` 版本、PE 检查（x64、`DllGetClassObject/DllCanUnloadNow`）与 DLL SHA-256 放入 `artifacts/build/baseline/`。此项是归档 gate，不否定已完成的 exit 0 编译。

### 2.2 vmtools / VM / ROOT

- 磁盘记录 `.runtime/vmtools/doctor.json`：`ok=true`、service 1.3.1、`all_local_tools_present=true`、证书 pin、allowed root 仅 `artifacts/test-exchange`；`config-out.json` 同样确认该唯一 root。结论与 Round 2 相同：部署/权限边界已实测，秘密仍只在 `.runtime`，收口必须删除并扫描。
- `vmrun listSnapshots` 只读核对：ROOT 仍 `default`、`1`；clone snapshots 0。ROOT `.vmx` bytes=4164、mtimeUtc `2026-12-23T18:21:04.1157104Z`、SHA-256 `c6ce59861b72b861082c698ff50a2213d8c7799d66db781e218726c5939691dd`，与计划 cleanup 基线完全一致。
- **时效性说明**：本次只读采样时 `vmrun list` 一度返回 0 台运行，clone 目录下 lock/vmx mtime 正在变化，与本稿§7“clone running auto-login”存在瞬时快照差异，可能是并行电源操作/过渡；磁盘 doctor 记录本身生成于此前。由于本轮是计划签收，不据此判失败；G1 开工和 G3 E2E 前必须重新做一次当前电源/桌面/`doctor` 探活并留存当次输出，不沿用旧 `doctor.json` 冒充实时结果。

### 2.3 前轮遗留状态

- QA-08 基线编译现已有 exit0 证据，可视为完成；仅补完整工具链/DLL 归档。
- QA-06 证据白名单/自动秘密扫描、QA-12 测试矩阵、QA-15 fail-safe 清理、QA-16 时间盒仍作为 G1–G4 退出门。v0.3 §7 已给预算：G1≤90min、G2≤60min、G3≤120min、文档清理≤45min；若超时按“保留失败证据、如实报告缺口”执行。

## 3. 冻结文本的小修（不阻断实施）

1. §3.2 同 instance+epoch 的“相同 manifest 200 no-op”仍写 `heartbeat? 刷新 last_heartbeat=now，可`。请落成肯定语义：**no-op 也刷新 last_heartbeat**（发布本身是会话活动，避免返回 200 却仍被判离线）。
2. §3.2 同 epoch、不同 manifest 的“poll registration保留? … superseded？”请定稿为：**保留当前 `poll_owner=(epoch,token)`，不清 pending waiter 的 owner；pending 已清，其继续等待新事件；不返回 superseded**（epoch 未变）。实现/测试按此唯一解释，避免旧 poll 被误唤醒清除或同 epoch 出现两个 poll。
3. §5.7 “if time falls short document / maybe if time”与 §5.1/§1“native protocol/bridge harness 实际运行”的强制口径不一致。请以本签收为准：**三组 native tests 及 QA2-01/02/03/05 定向用例是 gate；未跑只能记录测试缺口，不能宣称 full DoD 通过**，但可交付最小区分“实现进度”和“签收状态”。

## 4. 最终签收条件（Gates）

**APPROVED TO IMPLEMENT WITH TEST GATES**，允许立即进入 G1，不再改架构；冻结后只修实现缺陷与下列验证，不增功能。

- **G1 Host gates**：model/API 负向与原子性；SDK send_lock + stale revision 一次重试；429 重试/5s30Hz；QA2-01 在途 poll 接管；QA2-02 barrier；状态/发现/限流/清理。真实 socket，独立临时 state-dir。
- **G2 Native gates**：完整 baseline/toolchain 归档；最终 DLL x64/导出/hash；`deck_protocol_tests`、`deck_bridge_tests`（含 QA2-05 未认证不得扰有效连接、QA2-06 重启 fencing）、`deck_state_tests` 实际编译运行并留退出码/输出。
- **G3 E2E gates**：§1 initial→commit-only drag→reflect→强制终止 offline→新 instance/新 epoch recover(40/2400)→reopen/重注入无重复无互踢；截图、UIA（可得时含探针原始结果）、Provider/Hub/Hook 日志与 result.json 闭合。物理输入不可用键盘或直调 API 替代。
- **G4 收口 gates**：最终测试报告、API/架构/skill 与实现一致；证据/哈希/脱敏清单；自动扫描实际 HTTP token、bridge token、invite/password 标记；clone 删除成功且 ROOT hash/mtime/snapshot 不变；`.runtime` 删除。任何 gate 失败保留失败 run，不用计划文本或旧准备日志覆盖。

**签收结论：通过，可实施；完整 DoD 仍待 G1–G4 的真实测试与 VM E2E 证据。**
