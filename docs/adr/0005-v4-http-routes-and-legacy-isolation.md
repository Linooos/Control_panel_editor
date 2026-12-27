# ADR 0005：v4 本机 HTTP 路由与 legacy v2 隔离

- 状态：**实施记录（P2，随 Hub v4 runtime 初审）**
- 日期：2026-12-27
- 关联：`PLAN-v4.md` §13.1、ADR 0004、`docs/spec/control-model-v4.md`

## 决定

1. v4 复用现有 `deckhub2` 回环 HTTP 监听与随机端口，不改变 `hub.json` 发现格式，不改变 legacy `/v2/*` 路由、schema 或常量。
2. v4 是独立 `ControlV4Runtime` 对象与独立状态；绝不读取/写入 `HubState`，legacy v2 快照不混入 v4 provider/group。
3. 初次 P2 路由（`application/json`）：

| 方法/路径 | 认证 | 功能 |
|---|---|---|
| `GET /v4/catalog` | read 或 write token | 返回已校验 v4 catalog 文档副本 |
| `GET /v4/snapshot[?provider=id]` | read 或 write token | 白名单 v4 snapshot DTO，≤256KiB 确定性截断 |
| `POST /v4/providers/<pid>/register` | write token | 注册/更新 provider title/order（body 可空/`{}`；闭集 `title,order`） |
| `POST /v4/providers/<pid>/online` | write token | `{"online":bool}`；离线清 pending/lane/队列并拒事件 |
| `POST /v4/providers/<pid>/publish` | write token | 发布/替换一个完整 group（闭集校验） |
| `POST /v4/providers/<pid>/patch/<gid>` | write token | 完整权威 item patch；stateRev 严格递增/幂等；原子 ackOpId |
| `GET /v4/providers/<pid>/events[?after=n]` | write token | 按全局 seq 排序拉取 provider 事件；drain 语义 |
| `POST /v4/providers/<pid>/events` | write token | Renderer 产生事件入口，经 schema/归属/重放/Authority 校验后入队 |

4. HTTP 状态映射：schema/参数 422；frame>上限 413；未知 provider/group/item 404；stale/revision conflict/kind/slot/pending/replay/offline 等 409；事件队列满 429；未支持方法 405。错误仍走现有 `ApiError` JSON 形状并带 code；不泄漏 token/路径。
5. `POST /v4/providers/<pid>/events` 与 `GET .../events` 是 Renderer/测试入口，默认 write token 认证；正式 Hook ingest token 尚未单独设计，不能把当前 write token 分发给不可信外部方。
6. Provider 当前只有 `online` 布尔；lease TTL/epoch/fencing 未实现，不能把该布尔当租约。新 provider 不得冒充 legacy provider 权限；两者认证 token 暂共用现有 http_token/read_token，后续如需独立 v4 credential 另立 ADR。
7. 所有 group/item/event 校验使用 `control_v4` 闭集；catalog 只能从编译表收窄。truncate snapshot 永不修改 runtime 状态。
8. 事件队列/provider 上限：1024 条（provider.events + 所有 slider lane items 合计）；满时 429 `event_queue_full`，不消耗 opId、不改状态/seq/pending。

## 未决 / 后续

- 正式 Hook→Hub v4 ingest、App v4 client、Provider SDK 与协议契约测试属于 P2 后续，不能仅凭路由存在宣称 Gate P2 通过。
- lease TTL/epoch、连接数与 v2 共用时的资源隔离、HTTP 认证细粒度、v4 catalog hash header/ETag 仍待补。
