# HTTP 与 SDK 参考

## 发现文件

默认状态目录：`%LOCALAPPDATA%\WinControlBarDeck\hub`。

- `hub.json`：`{api, hubInstanceId, url, port, token, pid, startedAt, leaseTtlSec}`
- `bridge.json`：`{proto:1, hubInstanceId, host:"127.0.0.1", port, bridgeToken}`
- `hub.lock`：单实例锁（Windows `msvcrt.locking`）
- `hub.log`：JSON lines 诊断/访问日志（不含 token）

`Hub.discover(path?)` 读取 `WCB_HUB_FILE` 或默认 `hub.json`，调用 health 并核对 `hubInstanceId`。发现失败抛 `DiscoveryError`。

## HTTP

仅 loopback。除 `/v1/health` 外需 `Authorization: Bearer <token>`。POST JSON 需 `Content-Type: application/json`。错误格式 `{"error":{"code":"...","message":"...","currentStateRev"?:n,"currentLayoutRevision"?:n,"retryAfterMs"?:n,"leaseEpoch"?:n}}`。

| 方法与路径 | 请求 | 说明 |
|---|---|---|
| `GET /v1/health` | — | `ok, api, hubInstanceId, leaseTtlSec, providerCount, activePolls, hookConnected, uptimeSec` |
| `GET /v1/snapshot` | — | 调试/测试快照，包含 providers 内部版本与 `hookConnected` |
| `POST /v1/providers/{id}/publish` | `{title, order, slots}`；首次实例无 epoch，后续带 `X-WCB-Instance`, `X-WCB-Epoch` | 新 provider 201；同实例新布局 200；同 manifest no-op 200；在线/租约内被其他实例占 409 `already_claimed`；过期离线可接管，epoch+1、layoutRev+1 |
| `POST /v1/providers/{id}/state` | `{layout_revision, revision, updates:{widget:{value?,detail?,enabled?,visible?}}}` | 200；旧 layout `stale_layout`；旧 rev `stale_revision`；同 rev 不同内容 `revision_conflict`；超过 240 burst / 120 tokens/s `rate_limited` + `retryAfterMs` |
| `POST /v1/providers/{id}/heartbeat` | `{}` | 刷新租约，返回 serverTime/leaseTtlSec/leaseEpoch |
| `GET /v1/providers/{id}/events?wait=0..25` | — | 等待并取走事件；每 provider 同时一个 poll，全局最多 32 |
| `POST /v1/providers/{id}/retire` | `{}` | 移除 provider，广播；旧 epoch 不能 retire 新实例 |

所有 provider 写端点都校验 `X-WCB-Instance` 与 `X-WCB-Epoch`；任何旧 epoch 返回 `409 superseded`。

### 限制

- provider id：`^[a-z0-9][a-z0-9._-]{1,47}$`；widget id：`^[a-z0-9][a-z0-9._-]{0,47}$`
- 32 providers，每 provider 16 widgets，总计 64 widgets；token/frame/body 256 KiB
- 数值范围 ±1,000,000（milli 整数 ±1e9，四舍五入 HALF_UP），`max > min`、`step ≥ 0.001`、`(max-min) % step == 0`，value 钳制到范围并量化到 step 网格
- title/label 1..32 码点且 ≤128 B；glyph 一个非控制码点 ≤8 B；unit ≤8 码点 ≤24 B；detail ≤64 码点 ≤256 B；禁止控制字符/双向覆盖/孤立代理
- `detail` 省略/null 表示 auto；自定义字符串（含空串）表示 custom。auto 在 value 变化时重算为带 unit 的本地化纯数字文本（`%` 紧邻数字）

### 事件与桥

Hub → Hook 快照行：

```json
{"proto":1,"hubInstanceId":"…","seq":42,"connected":true,"widgets":[{"key":"local.fan/duty","provider":"local.fan","title":"风扇","order":20,"online":true,"id":"duty","type":"slider","label":"风扇","glyph":"\ue9ca","min":20,"max":100,"step":5,"value":40,"unit":"%","detail":"2400 RPM","detailAuto":false,"enabled":true,"layoutRev":1,"leaseEpoch":1}]}
```

Hook 认证首行：`{"proto":1,"op":"hello","hubInstanceId":"…","token":"<bridgeToken>"}`；之后上报：

```json
{"proto":1,"op":"event","hubInstanceId":"…","provider":"local.fan","widget":"duty","type":"change","value":45,"layoutRev":1,"leaseEpoch":1}
```

`type` 为 `change` 或 `commit`；value 为 milli 对齐数值。Hub 验证 hubInstanceId/provider/widget/type/layoutRev/leaseEpoch 后写入 pending，找不到或过期则丢弃。

## Python SDK

```python
from wcb import Hub, Slider

hub = Hub.discover()
p = hub.provider("local.fan", title="风扇", order=20)
p.on_event(lambda ev: print(ev.type, ev.widget, ev.value))
p.publish({"quick.sliders": [Slider("duty", label="Fan", glyph="\ue9ca",
                                    min=20, max=100, step=5, value=40,
                                    unit="%", detail="2400 RPM")]})
p.patch("duty", detail="预览 2600 RPM")       # 只更新显示文本
p.patch("duty", value=45, detail=None)         # 更新值并恢复 auto detail
p.update({"duty": {"value": 50, "enabled": True}})
p.retire()
p.close()
```

- `Provider.publish(slots, wait_for_lease=10.0)`：遇到 `already_claimed` 按 `retryAfterMs` 等待至期限；成功后启动心跳和 long-poll 线程。会先注册 `on_event` 再收事件；未注册时事件丢弃。
- `Provider.patch(widget_id, **fields)`：字段仅 `value/detail/enabled/visible`。内部持有发送锁；遇到 `stale_revision`/`revision_conflict`（epoch 仍合法且带 `currentStateRev`）用当前 revision+1 重发一次；429 最多重试两次。
- `Provider.retire()`：停止租约并移除；`close()` 有界 join，幂等；在 SDK 回调线程内调 `close()` 抛 `RuntimeError`，请在回调外关闭。
- `Provider.lost_error`：被新 epoch 取代、404/401 或永久失效时记录；SDK v1 **不会自动重新 publish**。
- 事件对象 `Event(seq, provider, widget, type, value, ts)`。回调异常不会杀死事件线程。

## Provider 设计建议

- 用一把 `RLock` 串行化“读取当前确认值 + 发送 patch + 记账”，避免周期刷新覆盖正在提交的值。
- `change` 仅预览：只 patch `detail`，不要 patch `value`。`commit` 才执行后端动作并把真实权威值 patch 回去。
- 回推权威值即使与上次相同也可发一次（推进 revision），本实现 Hub 会广播同值更新，便于 UI 确认。
- 退出时恢复安全默认（如风扇自动/40%），再尝试一次 patch/retire，最后 close。
