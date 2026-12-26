# v3 Spec 安全 / QA 复核（`mcp-v3`、`custom-control-v3`）

> 对象：`docs/spec/mcp-v3.md`、`docs/spec/custom-control-v3.md` DRAFT-1；承接 `v3-security-qa-round2.md` 的 gates。

## Verdict

**REVISION REQUIRED — 4 个 blocker；定点修订后可冻结。** 信任口径与凭据/路径/审批大方向正确，但协议阶段、档位授权、新版本工作流、批准命令各有自相矛盾，按现文编码会越权或走不通。

## Blockers

1. **无状态与初始化门禁矛盾，版本协商不合规（不可实现）。** `mcp-v3 §1` 同时写“无 `Mcp-Session-Id` 或在途不记状态”和“initialize 前只允许 ping”，无会话无法判定阶段；MCP 规定不支持客户端请求版本时应回“服务端支持的版本”而非 initialize error，且“支持列表”未列明。修订：冻结为有状态会话（256-bit `Mcp-Session-Id`，绑 token 代次，DELETE/404 语义）或纯无状态（删初始化门禁，仅校验 `MCP-Protocol-Version`）；列明支持修订并按规范回退。
2. **档位与 runtime 路径存于普通文件且未规定每次启用默认只读（越权）。** `§2` 把权限档位、允许 runtime 路径放 Agent 可改的 `mcp-settings.json`，`§1` 只写“手势开启”。改写文件后 Operator 一次“开启”即可静默获得草稿写权或换解释器。修订：档位不跨进程恢复，每次启用固定只读；升草稿与选 runtime 只能本会话 UI 显式操作；设置文件仅为偏好，不构成授权。
3. **批准/安装后无创建新版本的工具路径（不可实现）。** `custom-control §4` 写入仅允许 `draft/changes_requested`，`mcp-v3 §4.2` 的 `create` 对已存在 id 拒绝；状态图与 `§5` 却承诺 approved/installed/running 后“新版本→新 draft、旧安装保留”。需定义新 revision 草稿的建立者与入口（Agent 工具或 Operator 派生）、旧草稿/安装的去留。
4. **批准记录 argv 与实际启动不自洽（审批完整性）。** `custom-control §5` 的 `argv` 有 `--control`，却无 `§6` 必需的 `--sdk`、`--hub-file`，且未绑定 launcher 文件 SHA。若执行记录 argv 则启动失败；若用实时设置拼参则实际命令≠所展示命令。修订：唯一 argv 构造器冻结完整参数并原样展示/执行；记录补 launcher、SDK payload 与安装目录摘要，启动前重验。

## M1/M2 编码前必须解决的缺项

- **M1**：冻结 `initialize`/`tools/list`/`tools/call` 完整请求响应 schema、空/错 `MCP-Protocol-Version` 处理、错误码—HTTP 映射；明确 401/403/406/413/429 与失败鉴权限速；“指纹”定义为 `SHA-256(token)` 前缀而非 token 前 8 位；用目标真实客户端确认其不发送 `Origin` 后再保留“一律 403”。
- **M2**：定义 `baseSha256` 的覆盖对象（建议全草稿清单摘要）及 create/update/validate 返回字段，否则 CAS 与校验结果不可用；`approval-store.json`、`runs.json` 同用临时文件+原子替换+备份，损坏保持关闭/可读错误；旧内容回滚存 App 私有区，不占草稿“≤4 文件”配额；明确预期解释器未配置时 AST 校验用哪个 `python.exe`（否则标“语法未检”）及 Job 内存上限。
- **M2**：manifest 补 `name`、`sdkApi`、`required` 子字段长度/闭集；`icon.png` 无写入工具，删除 image 图标选项或定义上传；提权 App 时不仅禁 MCP，还须拒批准/运行；Job 需 `CREATE_SUSPENDED→入 Job→Resume`，并冻结子进程工作目录与 launcher、SDK 路径。
