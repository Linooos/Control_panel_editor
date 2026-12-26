# Spec：v3 自定义控件（受管 Provider 草稿/审批/运行）

> **状态更新（2026-12-27）**：本规范的 Python Provider 运行时、审批与受管执行路线暂缓，由 `docs/PLAN-v4.md` 取代；本文保留为历史实验实现依据，不再是后续任务指引。

状态：**DRAFT-1（M2 编码前须复审冻结）**

## 1. 定义与信任

自定义控件是 Operator 明确批准的、由 Agent 协助生成的普通 Provider 进程；不是 Hook 插件、不新增原生 kernel、不写 catalog/XAML/样式。**批准＝允许以当前用户身份运行任意 Python 脚本**；可读同用户文件/联网/派生子进程。MCP/staging/审批记录用于防误操作与漂移，不是 OS 沙箱。首版无 AppContainer/管理员提权。

## 2. 文件布局与路径策略

```text
%LOCALAPPDATA%\WinControlBar\v3\
  mcp-secret.json
  mcp-settings.json
  approval-store.json
  audit? (首版仅内存)
%LOCALAPPDATA%\WinControlBarDeck\authoring\<id>\<draft-revision>\
  custom-control.json
  provider.py
  README.md?           # 纯文本
%LOCALAPPDATA%\WinControlBarDeck\custom-controls\<id>\<revision-hash>\
  ... approved immutable snapshot ...
```

- ID 正则 `^[a-z0-9][a-z0-9._-]{1,47}$` 且 ≠ `.`/`..`；禁止 Windows 保留设备名（CON/PRN/AUX/NUL/COM1-9/LPT1-9，忽略大小写及扩展名）；禁止尾点/尾空格、ADS 冒号、路径分隔符；不接受 Unicode 规范化/大小写碰撞别名。
- 每层用目录句柄/受控路径逐段打开并检查 reparse point/符号链接/junction/硬链接计数；草稿总目录不得是链接；工具只接收 ID/slot，不接收路径。
- 槽固定：manifest=`custom-control.json`、entrypoint=`provider.py`、readme=`README.md`。**首版图标只允许 manifest 的 glyph，不开放 `icon.png` 写入通道/二进制槽**；未来若加图片上传另立 spec。创建 `CREATE_NEW`，修改临时文件同目录 flush 后原子替换并保留旧内容供回滚（回滚副本位于独立回收区，不占草稿配额）；不跟随链接；读取/写入按句柄限长。
- 配额：≤3 文件；provider.py ≤128 KiB、README ≤32 KiB、manifest ≤16 KiB、总 ≤256 KiB；活动草稿 ≤32（每家 id 只一个活动 draft；废弃/历史回收副本单独上限64）；每控件创建/修改速率有界；编码严格 UTF-8 无 BOM；文本禁 C0/C1 控制符（换行/制表允许）和 bidi override；拒 SVG/可执行二进制。

## 3. Manifest v1（闭集，无重复 key）

```json
{
  "schemaVersion": 1,
  "id": "local.compact.fan",
  "name": "Compact fan",
  "description": "optional <=256 chars",
  "icon": {"glyph": "\ue9ca"},
  "entrypoint": "provider.py",
  "sdkApi": 2,
  "required": {"templates": ["flex-left"], "primitives": ["icon.lead","slider.main","button.icon"]}
}
```

- 所有字段必填除 `description/icon/required`；首版 `icon` 仅 `{glyph}` 且 glyph 长度/控制字符受限；未知字段/重复 key/NaN/超长拒绝。
- `entrypoint` 首版固定为 `"provider.py"`；`sdkApi=2`。`required` 仅说明期望模板/原语，供审批页展示，不代表 Hub 保留；真实合法性由 Hub 发布时按当前 catalog 判定。
- runtime（解释器绝对路径/版本/SHA/argv）、draftRevision、文件哈希、批准状态均不属于 manifest，Agent 不可写。

## 4. 状态机与草稿工具

```text
(none)→draft→draft(validated? no)→ready_for_review→approved→installed→running→stopped
                    ↘changes_requested↗             ↘failed(code)
approved/installed 的任一新版本→create 产生新 draft revision；旧安装版本保留
```

- `create`：全新 id 创建 revision 1；若已有 `approved/installed` 且无活动草稿，则创建 `revision=max+1` 的新草稿目录，旧版本/旧审批保留；若已有 draft/ready/validating 则拒绝。运行中可创建新草稿，但只有 Stop 后 Operator 才能安装新版本。
- 任何 MCP 写（update）只允许作用于当前活动 revision 的 `draft` / `changes_requested`；写入成功后回到 `draft`。`ready_for_review` 若要修改先作废回 `draft`；`approved` / `installed` 后不可改该版本，只能 create 新 revision 草稿。若操作者审批过程中文件变化，重算 hash 使审批过期。
- App 的状态分开显示：草稿/待审/已批准未安装/已安装未运行/运行中/已停止/异常退出(code)/篡改/校验失败；Hub `online=false` 不等于本地进程 stopped。
- `custom_control_update_file` 用 baseSha256 CAS；写后返回新 hash。validate 只做 schema/槽/大小/路径/Python `ast.parse`（不 compile 执行/import/写 pyc），在一次性 `-I -B` 子进程限时（5s）/内存/输出；**该一次性运行器无网络限制能力，Job 只限进程/内存/CPU，不宣称无网络**。仅当 Operator 在本次 App 会话已选定 runtime 解释器才运行 AST；未选则跳过并返回 `syntaxCheck:"not_run_no_runtime"`，不借用系统 Python，审批页显式标“语法未检”；失败进 validation 记录，不进审批通过。模板/原语不在此判定。
- request_review 只置状态并通知 App；无 approve/install/launch。

## 5. 批准快照、安装与防漂移

Operator App 审批 UI：

1. 独立解析/校验 manifest/文件，展示 name/id、文件清单大小/SHA256、入口、runtime 绝对路径/版本/SHA、authority warning。
2. 点击批准时从 App 已打开的 staging 句柄读取快照，生成 App 私有 `approvalRecord`：

```json
{"id":"...","revision":3,"approvedAt":"ISO8601",
 "sdk":{"api":2,"payloadVersion":"3.x","payloadSha256":"..."},
 "runtime":{"absolutePath":"C:\\...\\python.exe","version":"3.13.x","sha256":"..."},
"argv":["<runtime>","-I","-B","-X","utf8","-u","<app-launcher.py>","--sdk","<payload>","--control","<id>","--revision-dir","<installed-dir>","--entry","provider.py","--hub-file","<discovery>"],
"cwd":"<installed-dir>",
"launcherSha256":"...",
 "files":[{"slot":"manifest","name":"custom-control.json","size":...,"sha256":"..."}, ...],
 "manifestSha256":"..."}
```

3. 仅从该已校验快照复制到内容寻址安装目录 `custom-controls/<id>/<revision>-<hash>/`，边写边校验；目录 ACL 当前用户只读（运行器不改，App 安装时临时解 ACL）；不直接复制 Agent 可写 staging。
4. 后续启动前重新计算所有安装文件/runtime 文件 SHA 与快照比对，不符 `tampered` 拒启；App 崩溃/重启后若记录缺失不运行。
5. 安装保留内容寻址版本；新版本批准安装后当前指针切换，旧版本仅作只读历史不归运行记录；卸载默认删该 id 全部安装版本/记录。同 id 同时最多一个当前批准版本、一个实例；不同 id 声明相同 provider 由 Hub lease 自然拒绝，但 App 运行前检查可选。

注：同用户恶意代码可改安装文件/审批记录；上述防错配、竞态、漂移，不宣称抗同用户攻击。

## 6. Runtime 探测与进程管理

- Operator 在设置中选择真实解释器（文件选择器），App 记录 canonical absolute path；拒绝 `py.exe` launcher、WindowsApps Store 占位、目录、脚本。探测以 `python.exe -I -B -c "import sys,json; print(json.dumps(...))"` 不含草稿，超时 5s，取 version(>=3.10)/executable/SHA256；失败禁用批准/启动并给可读原因。
- 随 App 分发只读 `wcb.v2` SDK payload（纯 Python 文件 + manifest/version/hash），版本与协议在构建时生成；启动器 `launcher.py` 为 App 私有只读 Python 文件（SHA256 固定），将 payload 目录显式加入 `sys.path` 后用 runpy 指向安装入口。
- **唯一 `BuildLaunchPlan(approvalRecord)`** 构造实际启动参数：`[runtimeAbs, "-I","-B","-X","utf8","-u",<launcherAbs>,"--sdk",<payloadDir>,"--control",<id>,"--revision-dir",<installedDir>,"--entry","provider.py","--hub-file",<discovery>]`，工作目录固定 `<installedDir>`。批准记录保存这一完整 `argv` 数组、`cwd`、launcherSha256、sdkPayloadSha256、runtime路径/SHA；运行器只按记录执行，启动前重新计算各文件/SDK/launcher SHA 并与记录相等，失败拒绝，不实时自由增删参数。`UseShellExecute=false`，`ArgumentList` 逐项，不拼 shell；入口不接收任意参数。
- 环境从空白白名单重建：`SystemRoot`, `WINDIR`, `PATH=%SystemRoot%\System32`, `TEMP/TMP=<per-run private>`, `WCB_V2_HUB_FILE=<...hub.json>`, 可选 `PYTHONIOENCODING=utf-8`；不继承父环境/token/DPAPI 数据。MCP/Hub 管理 token 不主动注入；自定义控件自己读同用户文件属于已知风险。
- App 必须 Medium integrity、非管理员才允许批准/安装/启动（提权时这些操作全部禁用并说明）。子进程用 `CREATE_SUSPENDED`、分配 Job Object `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`（含进程树）并设置合理进程内存上限，再 Resume。Stop：先写协作文件/可选控制台 Ctrl 事件，等 2s 后 `TerminateJobObject`，总 ≤5s；App 崩溃/强杀 Job 句柄关闭自动回收子/孙进程。AST 校验子进程同样用 Job+内存/CPU 时限（**不含网络隔离**）。日志 stdout/stderr 双读防死锁，环形最近 200 行/行 ≤4KiB，去 ANSI/控制符，总文件上限 256KiB 滚动。
- **日志是不可信输出**：已批准代码可能自行读取同用户 Hub token 或解密 `mcp-secret.json` 并把秘密打印到 stdout/stderr。App 只保证不主动注入 MCP token、不记录自己持有的 token，并对已知 token 明文尽力清洗；不能保证持久化日志绝不含秘密。UI 标注第三方不可信日志；报告证据使用测试哨兵/脱敏摘要，不对同用户任意代码宣称秘密不落盘。
- 正常 Stop 后 Hub 仍保留离线前 lease 到约 6s；UI 显示“进程已停止，Hub 租约到期后离线”；不假装立刻退役。
- 崩溃/异常退出不自动重启；运行状态/退出码/日志尾部落 `runs.json` 供重开显示。卸载先拒运行中；删除安装版本及运行记录，Provider lease 自然过期离线；不删 staging 除非明确“删除草稿”。

## 7. UI 必要文案与验收

- 审批/启动两处常驻：“将以当前 Windows 用户权限运行生成的 Python 代码；不是沙箱，代码可访问你的个人文件、凭据/密钥并联网。”；不出现“仅标准库＝安全隔离”的误导。提权 App 时禁用审批/安装/启动。
- 批准与启动为分离按钮且非默认焦点；批准页显示文件/SHA/runtime/argv；修改草稿或 runtime 路径使旧批准失效重新审批。
- 测试覆盖见 PLAN-v3 §5/§8.9；包括路径矩阵、配额、并发 CAS、审批后改磁盘拒绝、强杀 App 回收进程树、日志洪泛、环境转储无 token、真实 Hub E2E、无 Python 干净机错误态。
