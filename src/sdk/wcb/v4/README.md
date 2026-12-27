# `wcb.v4` Provider SDK

纯标准库、同步、无线程的 v4 Provider 客户端。它只通过 `127.0.0.1` 上的 `/v4/*`
HTTP 接口与 Hub 交互，不导入 `deckhub2` 的进程内类，也不改 legacy `wcb.v2`。

## 连接

```python
import wcb.v4 as v4

hub = v4.Hub.discover("/path/to/state/hub.json")  # 读 url / token / hubInstanceId
# hub = v4.Hub("http://127.0.0.1:8765", token)    # 或显式 base_url + token
```

- `Hub.discover(path=None, *, timeout=5.0, verify=False)`：读取 Hub 写出的
  `hub.json`（`api == 2`），取 `url` 与写令牌 `token`。`verify=True` 会额外请求
  `GET /v4/catalog` 确认 Hub 在线且 v4 catalog 可用。
- `default_hub_file()`：优先 `WCB_V4_HUB_FILE`、其次 `WCB_V2_HUB_FILE`，否则
  `%LOCALAPPDATA%\WinControlBarDeck\v2\hub.json`。
- `Hub(base_url, token, *, timeout=5.0)`：`base_url` 只能是
  `http://127.0.0.1:<port>`（可带末尾 `/`）。
- 传输直接使用 `http.client.HTTPConnection`：不读取代理环境变量，不跟随
  3xx，不自动重试，不保活；每次请求独立连接，超时后抛 `TransportError`。
- 响应必须是 UTF-8 严格 JSON 对象：拒绝重复 key、NaN/Infinity、超出深度/大小。

## Provider

```python
provider = hub.provider("my.provider", title="我的控件", order=30)
provider.register()                       # POST /v4/providers/{id}/register
provider.register(title="新标题", order=5) # 幂等更新

provider.publish_group(group_dict)        # dict 会严格编码；bytes 原样发送
provider.patch_item("fan", item_dict)     # 409 stale 会抛 RevisionConflictError
provider.online(False)                    # 离线：Hub 清空队列/pending 并拒绝写入
provider.online(True)
events = provider.poll_events(after=0)    # 拉取并清空；after 只保留 seq > after
events = provider.drain()                 # 反复 poll 直到队列为空（上限 max_rounds）
snap = provider.snapshot()                # GET /v4/snapshot?provider={id}
```

- `poll_events` 返回 Hub 信封列表，每个元素形如
  `{"seq": 1, "provider": "my.provider", "ts": 123.0, "event": {...}}`。
  只有 `event` 是 v4 标准事件。`provider.cursor` 记录已见的最大 `seq`（只增不减）；
  `after=None` 表示不带上限过滤、清空当前队列。
- `drain` 只负责多次调用 `poll_events()` 取空当前及期间到达的事件，不解析业务。
- `Provider` 无后台线程、无回调；调用方负责事件循环和业务状态。
- `register` 的 `title`/`order` 省略时使用构造参数；两者都省略则发送 `{}`，
  由 Hub 填默认值。允许的 title/order 约束由 Hub 校验。
- 每次权威 `patch_item` 必须带新的递增 `stateRev`；确认操作时在同一个 item 中带上
  匹配的 `ackOpId`（来自事件的 `event["opId"]`）。Hub 原子保存并清除 pending。
- `patch_item` 与 `publish_group` 接受 `Mapping` 或 `bytes`/`bytearray`；bytes 用于
  测试严格 JSON 或复用已编码帧，不会在 SDK 内解析/重编码。
- `Hub.request(method, path, body=None)` 是低层 v4 请求入口，`path` 必须以 `/v4/`
  开头；可用于只读诊断或测试侧注入事件。Provider 正常流程不需要它。

## 构造辅助

`wcb.v4` 提供不替代 Hub 校验的薄构造器：

```python
g = v4.group(
    "fan",
    title="风扇控制",
    template="v4.slider_with_state",
    items=[
        v4.slider_item("duty", min=0, max=100, step=5, value=40, unit="%",
                       state_rev=1, automationName="Fan duty"),
        v4.state_button_item("wifi", label="WiFi", checked=False,
                             state_rev=1, automationName="WiFi"),
    ],
)
```

另有 `button_item`、`text_item`、`icon_item`、`spacer_item`（`width` 0..480 DIP
且至少 `width > 0` 或 `grow=True`）。辅助函数只拼普通 dict；
模板/槽位/闭集 props/数值量化仍以 Hub 返回的错误为准。

## 错误映射

所有异常继承 `ProviderError`，含 `status`、`code`、`path`、`message`，
并在 `extras`/`payload` 保留 Hub 原始附加字段/响应体：

| 类 | 触发 |
|---|---|
| `ProviderError` | 其他非 2xx 响应（422 校验、404 未知对象等） |
| `InvalidResponseError` | 3xx `redirect_blocked`、响应超限、非严格 JSON、空/非对象响应 |
| `TransportError` | `status=0`；`timeout` 或 `network_error` |
| `DiscoveryError` | `hub_not_found` / `invalid_discovery` / `hub_unreachable` / `api_mismatch` |
| `ConflictError` | HTTP 409（`provider_offline`、`replay`、`slot_changed` 等） |
| `RevisionConflictError` | 409 `stale_revision` / `revision_conflict`（含 publish 与 patch） |
| `RateLimitError` | 其他 HTTP 429 |
| `QueueFullError` | 429 `event_queue_full`，`limit` 给出队列上限 |

`RevisionConflictError.current_state_rev` 从 `currentStateRev` 或 patch stale 响应的
`stateRev` 读取。patch 返回的顶层 `409 {"ok": false, "result": "stale"}` 被规范化为
`RevisionConflictError(status=409, code="stale_revision")`。

校验类响应错误带 `path`（例如 `$.items[0].props.value`）；传输或冲突错误没有
路径时为 `None`。`extras` 保留 `itemId`、`currentStateRev`、`limit` 等字段。

## 正确 ack 的事件循环示例

完整可运行示例见 `examples/v4_demo/provider.py`：

```python
for env in provider.drain():
    ev = env["event"]
    if ev["type"] == "toggle" and ev["itemId"] == "wifi":
        state["wifi"] = ev["value"]
        rev["wifi"] += 1
        item = v4.state_button_item(
            "wifi", label="WiFi", checked=state["wifi"],
            state_rev=rev["wifi"], ack_op_id=ev["opId"],
        )
        provider.patch_item("fan", item)   # ackOpId + 新 stateRev 原子回显
    elif ev["type"] == "change":
        pass                               # 仅预览；不得作为权威值
    elif ev["type"] == "commit":
        # 校验/应用业务后，用新的 stateRev + ackOpId=ev["opId"] patch 权威值
        ...
```
