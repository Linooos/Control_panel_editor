# Review：C# 纯运行时 Hub v4 模块（部署存储/管理、v4 运行时、catalog）

- 日期：2026-12-28
- 范围：阶段 3 —— `DeploymentStore` / `DeploymentManager` / `V4Runtime` / `V4Catalog`（含 authority/lane 移植、部署 JSON/digest）与独立测试工程 `tests/hub-v4-tests`
- 依据：[Hub Runtime C# v1 Spec](../spec/hub-runtime-csharp-v1.md) §4/§5/§6/§7/§10/§11、[ADR 0007](../adr/0007-pure-runtime-hub-and-app-control-plane.md)、[foundation review](hub-native-foundation.md)
- 未修改：共享模型 `Models/*`、`Json/StrictJson.cs`、`Validation/ControlV4Validator.cs`、`Runtime/DeploymentValidator.cs`、`ProviderPatchPolicy.cs`、`CatalogCapabilities.cs`、`Contracts/RuntimeContracts.cs`；未修改 `Program.cs`、`Host/*`、`Bridge/*`、`Legacy/*`、`HookSupervisor`/`Autostart`（由其他并行 agent 落盘）；未修改 App/Python/Hook；未 git commit；未写入外部项目/许可/归属信息。

## 1. 结论

v4 纯运行时模块已完成并可独立/随 Host 编译：

- Core 单独构建、`hub-v4-tests` 构建、`WinControlBar.Hub.Native.sln`（已包含 Host/Legacy/Bridge/Hook 并行改动）构建均为 **0 警告 / 0 错误**。
- `tests/hub-v4-tests`：**PASS: 2094 checks, 0 failure(s)**（独立 console harness，无外部包）。
- 既有 `tests/hub-native-tests` 回归：**PASS: 221 checks, 0 failure(s)**（foundation 契约/校验未退化）。
- Host 集成对齐：`Host/HubApplication.cs`、`Host/ControlApiService.cs`、`Host/RuntimeHttpHost.cs`、`Program.cs` 已按本模块公开构造/方法接入；完整 solution 编译通过。
- 默认 v4 catalog `2026.12.27.1` 的 canonical SHA-256 与 Python `compiled_default_catalog()` 一致：`5a8c37c6ddaa480ae8e695a14d0b346e144b331dcc8aa46cccbe21df45198b88`。

## 2. 新增文件

| 文件 | 作用 |
|---|---|
| `src/hub-native/WinControlBar.Hub.Core/Runtime/DeploymentJson.cs` | 有序 JSON 树/线缆序列化；canonical JSON（键按序数排序）与 SHA-256；deployment record 线缆写入；digest 计算；请求校验往返序列化 |
| `src/hub-native/WinControlBar.Hub.Core/Runtime/V4Catalog.cs` | 编译默认 catalog 文档、窄化 catalog 文件/字节加载与校验、canonical hash、`CatalogCapabilities`；`V4ErrorMapping` |
| `src/hub-native/WinControlBar.Hub.Core/Runtime/DeploymentStore.cs` | `<state-dir>/deployments.json` 持久化：原子写、当前用户 ACL、严格 JSON、闭集/模型/digest 重校验、限额、损坏/越界 fail-closed |
| `src/hub-native/WinControlBar.Hub.Core/Runtime/DeploymentManager.cs` | `IDeploymentManager`：请求重校验、CAS、唯一 provider 绑定、active 限额、rollback/retire、历史裁剪、持久化成功后再提交、`Changed` 通知 |
| `src/hub-native/WinControlBar.Hub.Core/Runtime/V4Authority.cs` | `AuthorityTracker` / `SliderEventLane` 的 C# 移植（pending/ack/invalidation、slider lane 合并与 commit 钉住） |
| `src/hub-native/WinControlBar.Hub.Core/Runtime/V4Runtime.cs` | `IV4Runtime`：Provider 注册/租约/epoch、active deployment 快照、patch 权威状态、事件队列/poll、Hook bridge ingress、Tick、snapshot/catalog 投影 |
| `tests/hub-v4-tests/**` | 独立 `net10.0` console 测试工程（无外部包）：部署/存储、生命周期、patch、事件/队列/lane、snapshot/catalog、并发 |
| `artifacts/build/hub-v4-build.log` | Core + `hub-v4-tests` 构建日志（0 警告 0 错误） |
| `artifacts/build/hub-v4-core-build.log` | Core 独立构建日志 |
| `artifacts/build/hub-v4-tests.log` | `PASS: 2094 checks, 0 failure(s)` |
| `artifacts/build/hub-v4-solution-build.log` | 完整 `WinControlBar.Hub.Native.sln` 构建日志（0 警告 0 错误） |
| `artifacts/build/hub-v4-foundation-tests.log` | 既有 foundation harness 回归 `PASS: 221 checks, 0 failure(s)` |

没有新增/修改共享接口；`tests/hub-v4-tests` 未写入 `.sln`（避免改动共享 solution；可独立 `dotnet build/run`）。

## 3. 公开 API 与构造签名（命名空间 `WinControlBar.Hub.Core.Runtime`）

### 3.1 存储/管理

```csharp
public sealed class DeploymentStore : IDeploymentStore
{
    public const string FileName = "deployments.json";
    public const int StoreVersion = 1;
    public const int MaxFileBytes = 64 * 1024 * 1024;
    public const int MaxSlots = 64;
    public const int MaxRevisionsPerSlot = 32;
    public DeploymentStore(string stateDir);
    public string StateDir { get; }
    public string FilePath { get; }
    public DeploymentStoreState Load();
    public void Save(DeploymentStoreState state);
}

public enum DeploymentChangeKind { Activated, Retired }
public sealed record DeploymentChange(DeploymentChangeKind Kind, DeploymentRecord Record, DeploymentRecord? PreviousRecord);

public sealed class DeploymentManager : IDeploymentManager
{
    public const int MaxActiveDeployments = 32;
    public const int MaxActiveGroups = 64;
    public DeploymentManager(IDeploymentStore store, V4Catalog? catalog = null, Func<double>? clock = null);
    public event Action<DeploymentChange>? Changed;
    public V4Catalog Catalog { get; }
    public int ActiveDeploymentCount { get; }
    public int RetiredDeploymentCount { get; }
    public int RetainedRevisionCount { get; }
    // IDeploymentManager: ListActive/Get/Deploy/Rollback/Retire
}

public static class DeploymentJson
{
    public static byte[] SerializeRecord(DeploymentRecord record);
    public static void WriteRecord(Utf8JsonWriter writer, DeploymentRecord record);
}
```

- `clock` 为 Unix epoch 秒（默认 `DateTimeOffset.UtcNow`），用于 `activatedAt`。
- 所有管理错误以 `HubApiException`（稳定 `Status/Code/Path/Extra`）抛出。

### 3.2 Catalog 与运行时

```csharp
public sealed class V4Catalog
{
    public const string DefaultCatalogVersion = "2026.12.27.1";
    public static V4Catalog Default { get; }
    public string Version { get; }
    public string Hash { get; }
    public ControlCatalogV4 Model { get; }
    public CatalogCapabilities Capabilities { get; }
    public static V4Catalog FromBytes(byte[] raw);
    public static V4Catalog FromFile(string path);
}

public sealed record V4ProviderStatus(string Id, bool Online, bool Registered, long? LeaseEpoch, double? LeaseExpiresAt);
public sealed record ExpiredPending(string Provider, string GroupId, string ItemId);

public sealed class V4Runtime : IV4Runtime, IDisposable
{
    public V4Runtime(
        IDeploymentManager deployments,
        V4Catalog? catalog = null,
        double leaseTtlSec = 6.0,
        Func<double>? clock = null,
        int maxSnapshotBytes = MaxSnapshotBytes /*262144*/,
        Action<string, Exception>? onInternalError = null);
    public double LeaseTtlSec { get; }
    public IReadOnlyList<V4ProviderStatus> GetProviderStatuses();
    public IReadOnlyList<ExpiredPending> TickAndCollect(DateTimeOffset now);
    // IV4Runtime: GetCatalog/GetSnapshot/RegisterProvider/SetProviderOnline/
    //             PollProviderEvents/PatchItem/IngressBridgeEvent/Tick
}
```

- `V4Runtime` 的 `IV4Runtime` 方法**不向 Host 抛客户端错误**：内部把 `HubApiException` / `ControlV4Exception` / authority 错误序列化为 spec 错误信封（`{"error":{"code","message","path"?,"limit"?,"field"?,"leaseEpoch"?,"opId"?,"currentRevision"?...}}`），`429 event_queue_full` 带 `Retry-After: 1`；stale patch 返回 409 正常结果体；意外内部错误返回 500 `internal_error`（不泄栈/路径）。
- 传给 `V4Runtime` 的 manager 若是 `DeploymentManager`，构造时自动订阅 `Changed`，部署/回滚/停用成功后**返回前**完成受影响 provider 的 tracker/pending/lane/events 重置并 bump `snapshotSeq`；同时每个 runtime 公开入口先按 `ListActive()` 惰性 reconcile（兼容装饰器/自定义 `IDeploymentManager`）。
- 时间域：Unix epoch 秒；`Tick(DateTimeOffset)` 直接使用传入时刻；pending `deadline = now + 10.0`（opaque number）；事件信封 `ts` 取入队时刻。测试可注入 `clock` 获得确定性。

### 3.3 Host 状态接线

`GetProviderStatuses()` 返回“已注册 ∪ active deployment”provider，按 `id` 序数排序；未注册部署 provider 为 `online:false, registered:false, leaseEpoch:null, leaseExpiresAt:null`；已注册离线 provider 保留 `leaseEpoch`、`leaseExpiresAt:null`；该查询会做惰性租约过期并（若有变化）bump seq。Host 的 `providerStatuses`/`deploymentCounts` 委托已直接映射到这些方法/属性。

## 4. 关键实现决定

### 4.1 部署存储与持久化恢复

- 文件：`<state-dir>/deployments.json`；磁盘闭集 `{storeVersion:1, slots:[{deploymentId,status,currentRevision,revisions:[{revision,approvedAt,approvedBy?,digest,activatedAt,rollbackOf?,blueprint}]}]}`；不含任何 runtime pending/queue/lease/seq。
- ACL：状态目录 `SetAccessRuleProtection(true,false)` + 仅当前用户 SID `FullControl`（目录继承给文件）；临时文件创建后先设 ACL 再写；`deployments.json` 每次 Load/Save 也收紧为仅当前用户；非 Windows 用 `0600/0700`；ACL 设置失败抛 500 `deployment_store_failed`。
- 原子写：同目录 `deployments.json.tmp.<pid>.<guid>` → `Flush(true)` → `File.Move(tmp, final, overwrite:true)`；失败清理 tmp；磁盘序列化超过 64 MiB 上限拒绝。
- 读路径以 `FileShare.ReadWrite|Delete` 打开，允许并发读取与原子替换同时进行；测试用并发读线程验证永不读到半文件。
- Load 语义：缺失→空状态；空文件/非法 UTF-8/BOM/严格 JSON 错误/重复键/非有限数/深度/未知或缺失字段/版本不符/重复 deploymentId/非法 status/currentRevision 与 revisions 不一致/历史非严格递增或超 32/槽超 64/active provider 重复/active 超 32/active groups 超 64/digest 不匹配/模型非法（经 `DeploymentValidator.ValidatePut` 默认 catalog 重新往返验证）/`activatedAt` 非法/`rollbackOf` 不在 `1..revision-1` → 全部 `500 deployment_store_failed`，**不删除、不改写原文件**；错误消息不含路径/IO 细节。
- 持久化记录的结构/模型校验使用编译全集 catalog（`CatalogCapabilities.CompiledDefault`），不因窄化 catalog 而拒绝加载历史；rollback 时再按当前有效 catalog 重新校验目标 blueprint（见下）。
- 目录/路径检查：stateDir 若为文件或重解析点拒绝；store 路径若为目录/重解析点拒绝。

### 4.2 DeploymentManager

- 入口先做 typed→wire 往返并经 `DeploymentValidator.ValidatePut/ValidateRollback/ValidateRetire`（使用 manager 创建时传入的 `V4Catalog.Capabilities`），确保直接构造的 typed 请求也走同一套闭集/模型/catalog/文本校验。
- Deploy：retired 槽优先 `409 deployment_retired`；不存在槽要求 `base0/rev1` 否则 `409 revision_conflict{currentRevision:0}`；active 槽要求 `base==current` 且 `rev==current+1` 否则 `409 revision_conflict{currentRevision}`；provider 被其他 active 槽绑定 → `409 provider_deployment_conflict{providerId,deploymentId}`；新槽数 >64 → `422 deployment_limit{limit:64}`；激活后 active 槽 >32 → `422 provider_limit{limit:32}`；active groups >64 → `422 too_many_groups{limit:64}`。先持久化成功再切换内存态，保存失败统一 `500 deployment_store_failed` 且不改内存/不通知。
- revision 不可变；每槽保留最近 32 个修订（含当前，超出淘汰最旧非当前）；`ListActive()` 按 `(provider.order, provider.id, deploymentId)` 升序；历史 `Get(id, revision)` 的 `status` 反映当前槽状态。
- Rollback：`base` 必须等于当前；目标必须在保留历史；目标 blueprint/approvedAt/approvedBy 经当前 catalog 重新校验（窄化后非法 → `422 unknown_template/unknown_primitive`）；provider 冲突/active groups 上限同 Deploy；生成 `current+1`、复制目标 `blueprint/approvedAt/approvedBy`、`rollbackOf=toRevision`、新 digest、`activatedAt=now`。
- Retire：base 匹配后将槽内所有修订状态改为 `retired`（digest/activatedAt/rollbackOf 不变），永久不可复活，释放 provider 绑定；active 限额只统计 active。
- 通知：manager 锁内提交成功后，在锁外同步调用 `Changed` 监听器；监听器异常被吞掉（runtime 会惰性 reconcile，避免已提交操作被误报失败）。
- Digests：SHA-256 over canonical compact JSON（键按序数排序、UTF-8 无空白）的 `{deploymentId,revision,approvedAt,approvedBy?,blueprint}`；不含 `status/activatedAt/rollbackOf`；数字使用 JSON 最短往返表示（整值 double 不带 `.0`）。测试覆盖 activatedAt 无关、字段变化敏感、键顺序无关、rollback 新修订 digest 不同、retire 不改 digest。

### 4.3 V4 catalog

- 默认文档按编译表生成（8 primitives / 5 templates / 每模板 ≤5 slots，版本 `2026.12.27.1`），经 `ControlV4Validator.ParseCatalog` 自校验；`Hash` 为文档 canonical JSON 的 SHA-256，与 Python 默认 catalog 一致。
- `FromBytes/FromFile`：≤128 KiB（超出 `413 frame_too_large`），严格 JSON/闭集/模型校验（`422` 校验码），文件不可读 `500 catalog_unreadable`；输出为验证后重新规范化的文档（保留模型字典顺序，紧凑 UTF-8，≤128 KiB）。
- 运行时 `GetCatalog()` 返回缓存的不可变文档字节副本。

### 4.4 V4Runtime：Provider 生命周期

- Provider id 严格 `^[a-z0-9][a-z0-9._-]{0,47}$`，非法 → `422 invalid_provider_id`；`X-WCB-Epoch` 由 Host 解析/格式校验后传入 `long?`，运行时再次拒绝负值（`422 invalid_epoch`）。
- Register：仅空体（null/零字节）或严格 JSON 对象 `{}`；任何字段（含旧 SDK 的 `title/order`）→ `422 provider_metadata_forbidden`, `path="$.<field>"`，不注册、不改部署元数据。新 provider `201`、`leaseEpoch=1`（保留 tombstone 语义但当前无 unregister API），已注册在线刷新 `lastSeen` 返回 `200` 且 `leaseEpoch` 不变、不 bump seq；离线/过期重注册 `leaseEpoch+1`、清 pending/lane/events、`online=true`、bump seq。已注册数达 32 → `422 provider_limit{limit:32}`（已有 provider 重注册允许）。响应无 `title/order`。
- Online：闭集 `{online:bool}`；未注册 `404 unknown_provider`；在线时 true 仅刷新 `lastSeen`（`changed:false`、不 bump seq）；离线或过期后 true 授予新 epoch 并清理；`false` 在在线时转离线并清 pending/lane/events（`changed:true`、`leaseExpiresAt:null`、bump seq一次），已离线为 no-op。epoch 不匹配 `409 superseded{leaseEpoch}`。
- 租约过期：`ts > lastSeen + ttl` 严格大于（边界仍存活）；惰性在 authorize/register/online/status/Tick 中触发；主动过期后首次 authorize 返回 `409 lease_expired{leaseEpoch}`，后续请求为 `409 provider_offline{leaseEpoch}`；过期清理 pending/lane/events 并 bump seq。注册/online/poll/patch 刷新 `lastSeen`，`IngressBridgeEvent` 不刷新。
- `GetProviderStatuses()` 与 `TickAndCollect` 为 Host/测试提供的补充公开方法。

### 4.5 PatchItem

- 优先级严格按 spec：provider id/epoch 校验 → 同步部署 → authorize（`unknown_provider`/`superseded`/`provider_offline`/`lease_expired`，刷新 `lastSeen`）→ `group_not_deployed`（含已注册未部署、groupId 不存在、属于其他 provider）→ 严格 JSON/`ControlV4Validator.ValidateItem`（422/413）→ `unknown_item` → `slot_changed`/`kind_changed`（409）→ `ProviderPatchPolicy.EnsureStaticFieldsUnchanged`（对照**部署 blueprint 基线**，`422 state_field_forbidden` + `path="$.props.<field>"` + `field`）→ stateRev/authority。
- 静态字段任何增/删/改（`visible,label,glyph,tone,size,variant,automationName,typography,maxLines,min,max,step,unit,showValue,mode,moreGlyph,moreEnabled,width,grow` 及未在基线出现的静态 prop）均拒绝；`icon`/`spacer` 无状态字段；`visible` 不可改；button `busy`、trailing click `checked` 由共享 schema 先行 `unknown_field` 拒绝。
- 权威结果：`stateRev < R` → 409 正常 stale 体（`ok:false, applied:false, result:"stale", stateRev:R, acked:false, item:<current>, pending:<current|null>, ...lease`），不改状态/不消费 ack；`== R` → 200 `duplicate`，保留当前 item/pending，即使 body 不同/带 ack；`> R` → 保存完整 item 为权威：匹配 pending `ackOpId` → `acked`（优先于非交互失效），否则新 item 非交互（`visible=false`/`enabled=false`/`busy=true`/`status="offline"`）→ `invalidated` 清 pending 与该 item 的 slider lane，否则 `accepted` 或 `updated_pending`；`ackOpId` 不匹配也作为普通协议字段保存（快照出现，直到新修订省略）。
- 应用成功/失效/ack 时 bump `snapshotSeq`；duplicate/stale 不 bump；响应含租约字段（刷新后的 `leaseExpiresAt`）。

### 4.6 事件入口、队列、pending 与 lane

- `IngressBridgeEvent`：先 provider id 格式校验 → `ControlV4Validator.ValidateEvent`（严格 JSON/schema；`frame_too_large` 413）→ 同步部署 → authorize（不刷新 `lastSeen`）→ `group_not_deployed` → `unknown_item` → `replay`（opId 在已接受 LRU 中，先于队列满）→ `event_queue_full`（`events + 所有 slider lane` 合计 ≥1024，`429` + `limit:1024` + `Retry-After:1`，在任何 pending/opId/seq 变更前）→ authority。
- Authority 错误码：`invalid_number/value_out_of_range/not_quantized/invalid_value` → 422；其余（`not_visible/disabled/busy/offline/pending/unsupported_event/no_change`）→ 409。拒绝不消费 opId、不增加 `event_seq`、不改 snapshot；`toggle/commit` 成功 bump `snapshotSeq`；`click/more/change` 不 bump；所有成功事件全局 `event_seq` 从 1 递增并返回规范化 `event`。
- `toggle`：`state_button`、`split_state_button`、`slider_trailing_button(mode=toggle)`；唯一 pending；`checked` 默认 false 比较 `no_change`。`more`：仅 `split_state_button` 且 `moreEnabled!=false`（`moreEnabled=false` 为 App 蓝图静态，不能由 Provider patch 改）；`click`：`button`、`slider_trailing_button(mode=click)`；二者 ephemeral，不阻塞 Split 主/次区。`change` 仅 `slider`，按当前权威 `min/max/step` 校验并量化；`commit` 仅 `slider`，创建 pending（commit 前 pending 检查先于数值校验，符合 Python 顺序）。
- seen opId LRU：每 provider 4096，超过淘汰最旧（实测 4100 个 opId 后最旧 4 个可重用，窗口内仍 `409 replay{opId}`）；重放保护跨 ack/offline/reconnect/epoch bump 保留。
- Slider lane：同 gesture 连续 `change` 合并并取最新 `seq/ts`；`commit` 仅移除自身 gesture 的已排队 preview 后追加，永不被后续 `change` 覆盖/重排，后续手势 preview 排在其后；poll 按全局 seq 合并 provider events 与所有 lane 后升序返回并 drain（`after` 只过滤返回集合，同时清空全部已排队项含被过滤项）；响应 `cursor` 为最后返回 seq / `after`（空且给了 after）/ `null`；`after` 仅接受 ASCII 非负十进制且不超过 Int64，否则 `422 invalid_after`。
- Pending：`deadline = now+10.0`；`tick` 在 `now >= deadline` 过期，清 pending 不重试；Edge 过期（offline/lease 过期/新 epoch/部署激活/回滚/retire）清 pending/lane/events。`TickAndCollect` 返回按 provider 蓝图 order+id 与 group 蓝图顺序排列的过期描述符；lease 过期导致的 pending 清理归入 offline 清理（不出现在 pending 过期列表，符合 Python 语义）。
- 快照只由 active deployment 驱动：`providers` 按 `(provider.order, provider.id)` 升序；groups/items 按蓝图数组顺序；`online` 仅来自注册表租约状态；未注册部署 provider 仍渲染 blueprint 初始 item 状态且 `online:false`；已注册未部署 provider 不出现在 snapshot。

### 4.7 Snapshot 与截断

- 严格闭集：顶层 `schemaVersion=4, seq, providers, truncated`；provider `id,title,order,online,groups`；group `id,title,template,items`；item `id,slot,kind,stateRev,ackOpId?,props,pending?`；pending `opId,type,desired,deadline`；props 仅输出现有非空属性。
- `?provider=` 仅过滤该 active provider（保持顶层形状与全局 seq；不是任何 active deployment 的 provider → `404 unknown_provider`）。
- 编码后超过 `maxSnapshotBytes`（默认 262144）时：`truncated=true`，按确定性规则先循环删除最后一个有 group 的 provider 的最后一个 group，全部无 group 后再删除末尾 provider，直到满足上限；绝不改运行时 tracker/队列/seq。测试通过可注入阈值 `fullSize-2` 精确触发删一个尾部 group，并用 300 字节阈值触发删 group 后再删 provider，验证重复读取字节一致及状态不变。

## 5. 测试覆盖（`tests/hub-v4-tests`，2094 checks）

| 测试文件 | 覆盖 |
|---|---|
| `DeploymentTests.cs` | store 路径/ACL（Windows SecurityDescriptor 校验仅当前用户 FullControl）/原子写/并发读；16 类损坏 store fail-closed 且文件不变；超限/目录/缺文件；PUT 首次/升级/CAS/冲突/approvedBy 省略/线缆闭集；digest 规则；32 active provider / 64 active groups / 64 slots 限额；provider 唯一绑定与 retire 释放；rollback 复制/冲突/未知修订/单独校验；retire 永久化/历史状态/释放绑定；修订历史 32 淘汰与 rollback 后继续淘汰/持久化；重启恢复/pending 与队列不持久化/seq 重置；持久化失败不激活（deploy/rollback/retire）；窄化 catalog 拒绝模板/原语、runtime catalog 版本/哈希、窄化后 rollback 目标重校验；typed 请求重校验 |
| `RuntimeLifecycleTests.cs` | 注册元数据全变体 `provider_metadata_forbidden`、空/`{}` 注册、201/200、lease 字段闭集、无 title/order；32 注册上限；离线/过期重注册 epoch 递增；online 幂等/刷新/切换/epoch fencing/错误优先级；租约边界与 Tick 过期；`GetProviderStatuses` 排序、未注册/离线/过期/retire 后投影 |
| `PatchTests.cs` | 8 种 kind 的全部允许状态字段成功并入库；全部静态字段（含增/删）`state_field_forbidden` path/field 与零状态变化；静态检查优先于 duplicate/stale；schema 错误全变体、body 严格 JSON/大小/UTF8/BOM、优先级链、无 publish/group 创建 API；stateRev accepted/duplicate/stale/acked/updated_pending/invalidated、ack 优先级、lane 清理、pending 跨补丁；offline/lease_expired/superseded 的 patch/poll/ingress；升级/回滚/重绑 provider/retire 只重置受影响 provider 且保留其他 provider pending/queue/seq |
| `EventTests.cs` | click/more ephemeral（不阻塞 Split、不 pending、可重复、kind 限制、`moreEnabled=false` 蓝图拒绝 more 但允许主 toggle）；toggle no_change/pending/ack/尾随 toggle 与 click 模式；slider change 合并/commit 钉住/后续手势排队/数值校验/commit pending 拒绝优先级；事件 schema 全变体与 413；错误优先级（provider id/事件解析/注册租约/group/item）；disabled/busy/offline/not_visible 不消费 opId；provider offline 不消费 opId；replay 优先于 authority 与队列满、跨 ack/offline/reconnect 保留；1024 队列满（events + lane 合计）无副作用/Retry-After/其他 provider 独立/拒绝 opId 可重用；4096 LRU 淘汰；pending 10s 过期 no retry/多 pending 顺序/lease 过期清理；online 刷新不清 pending、offline/新 epoch 清理；poll after/cursor/drain/错误参数 |
| `SnapshotCatalogTests.cs` | 默认 catalog 版本/hash（Python 向量）/8 原语/5 模板/≤5 slots/确定性/重解析；窄化文档；空 snapshot 精确字节；多 provider 排序（order,id）、仅 active、注册未部署不显示、title/order/静态 props 来自部署；`?provider=` 形状/相同性/未部署/未知/retire 后 404；顶层/provider/group/item/pending 闭集与禁止 key 扫描；ackOpId/pending 出现条件；截断确定性（group 优先、provider 其次）、不改 seq/queue/pending |
| `ConcurrencyTests.cs` | 两线程首部署 CAS 仅一成功且 seq+1/持久化一致；四线程升级 CAS 仅一成功三条 `revision_conflict{currentRevision:2}`；16 线程同 item 不同 stateRev 补丁全部 accepted/stale、最终为最大 revision；4×300 并发 click 恰好 1024 接受/176 `event_queue_full`、唯一 seq/opId、拒绝 opId 事后可重用；并发 snapshot/status 读与 60 次顺序 patch 无失败、最终 stateRev 61 |

另：各测试同时校验错误响应 `code`、关键 `path`、`extra`（`limit`/`field`/`leaseEpoch`/`opId`/`currentRevision`）、响应闭集 key 列表、`snapshotSeq` 递增/不变、重复读取确定性。

## 6. 命令与结果

```powershell
$env:DOTNET_ROOT = (Resolve-Path .runtime\dotnet).Path
$env:DOTNET_CLI_HOME = (Resolve-Path .runtime).Path
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

# Core + 新测试构建
.runtime\dotnet\dotnet.exe build tests\hub-v4-tests\hub-v4-tests.csproj -c Release --nologo -v minimal
# -> 已成功生成。0 个警告 0 个错误（artifacts/build/hub-v4-build.log）

# v4 测试
.runtime\dotnet\dotnet.exe tests\hub-v4-tests\bin\Release\net10.0\hub-v4-tests.dll
# -> PASS: 2094 checks, 0 failure(s)（artifacts/build/hub-v4-tests.log）

# 完整 solution（含其他 agent 的 Host/Legacy/Bridge/Hook 变更）
.runtime\dotnet\dotnet.exe build src\hub-native\WinControlBar.Hub.Native.sln -c Release --nologo -v minimal
# -> 已成功生成。0 个警告 0 个错误（artifacts/build/hub-v4-solution-build.log）

# foundation 回归
.runtime\dotnet\dotnet.exe tests\hub-native-tests\bin\Release\net10.0\hub-native-tests.dll
# -> PASS: 221 checks, 0 failure(s)（artifacts/build/hub-v4-foundation-tests.log）
```

## 7. 边界、未覆盖项与风险

1. **Host 路由职责边界**：认证/角色、Host/Origin 校验、`Content-Type`/`Content-Length`/方法校验、`/v4/providers/{id}/publish` 任意方法恒 `403 provider_publish_forbidden`、`POST /v4/providers/{id}/events` 恒 `403 provider_event_ingress_forbidden`、`--no-bridge` 时 bridge 路由 `403 bridge_disabled`、`/control/v1/*` 响应包装与 `GET /control/v1/status` 组装均由 Host 实现。本模块不提供 Provider publish 入口（`IV4Runtime`/`V4Runtime` 无 publish/group 创建方法，测试有反射断言）；Host 集成编译通过，host 自身日志显示 `PASS: 979 checks`。
2. **`visible` 与 `moreEnabled` 的静态性**：`visible=false` 失效边与 `moreEnabled=false` 在 Python 旧模型中可由 Provider publish 产生；新模型中二者是 App 所有的静态属性，Provider patch 会先被 `422 state_field_forbidden` 拒绝，因此只能由部署 blueprint 设定。测试分别用蓝图内 `visible=false`（事件 `not_visible`）和 `moreEnabled=false`（`more` 返回 `disabled`、主 toggle 仍可用）覆盖。`visible=false` 导致 pending 失效的路径在现有权限模型下经 Provider patch 不可达（旧 pending 也无法存在于不可见 item，因为事件本就 `not_visible`），代码保留了 AuthorityTracker 的该判定。
3. **时间域**：运行时统一使用 Unix epoch 秒（非单调时钟），以便 `Tick(DateTimeOffset)`、事件 `ts`、pending `deadline` 与默认时钟同域且可注入确定性测试；`deadline` 规范为 opaque number，Renderer 不跨 Hub 重启复用，故线缆语义不变。若未来要求 deadline 对墙钟跳变免疫，需要同时调整 `Tick` 传入单调秒（接口变更）。
4. **存储字节上限**：spec 未给 `deployments.json` 的字节上限；实现取 64 MiB 作为工程边界（远超正常 64 槽 × 32 修订的业务体量），超过按 `deployment_store_failed` fail-closed。极端合法上限（64 槽 × 32 × 256 KiB）理论上超过该值，如需要可上调常量并重新评审内存占用。
5. **窄化 catalog 与持久化加载**：`DeploymentStore.Load` 用编译全集做结构与模型回验，不因启动时窄化 catalog 拒绝已持久化记录；运行中 rollout 部署/回滚会按当前窄化 catalog 重新校验目标 blueprint（测试覆盖）。若产品要求“窄化 catalog 启动时即拒绝不兼容 active 部署”，需在 Manager 构造阶段增加显式校验并约定退出行为。
6. **Digest 数字格式**：canonical JSON 的数字使用 JSON 最短往返文本（整值 double 输出如 `40` 而非 `40.0`），C# 侧 digest 稳定且可复算；catalog hash 与 Python 默认值一致。若未来 Python/App 也要独立复算 deployment digest，需要共享同一 canonical 数字规则（当前 v1 digest 仅审计/幂等识别，不参与 CAS）。
7. **`tests/hub-v4-tests` 未加入 `.sln`**：避免与并行 agent 修改同一 solution 冲突；可单独 `dotnet build tests\hub-v4-tests\hub-v4-tests.csproj` 运行。后续集成 agent 可将其加入 solution。
8. **非 Windows 平台**：ACL 路径使用 `File.SetUnixFileMode`（`0600/0700`）；本次验证仅在 Windows 上执行，POSIX 分支未运行验证。
9. **Hook bridge 凭据与 `--no-bridge`**：`V4Runtime.IngressBridgeEvent` 不接触 token，由 Host 在认证与 bridge-enabled 检查后调用；未修改 Hook。
