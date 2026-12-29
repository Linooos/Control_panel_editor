# WinControlDeck v2 API / SDK 参考

状态：v2 Host（`deckhub2`）、`wcb.v2` 与隔离 v2 Hook/协议已在真实 clone 运行，证据见 [TEST-REPORT-v2.md](TEST-REPORT-v2.md)。v1 DLL 仍不能连接本 API；v1/v2 不混跑。下文的 `readToken`/App 投影是 v3 兼容增量。

## 版本与入口

- Python Hub：`PYTHONPATH=src python -m deckhub2 --state-dir DIR --catalog-file renderer/catalog/catalog.json`
- 默认生产 catalog 路径：`%ProgramFiles%\WinControlBar\renderer\catalog.json`；`--catalog-file` 用于开发/测试。
- Discovery：`hub.json` 中 `api: 2`；SDK 默认 `%LOCALAPPDATA%\WinControlBarDeck\v2\hub.json`，`WCB_V2_HUB_FILE` 或显式 path 覆盖。
- 健康：`GET /v2/health`，含 `api:2`、`catalogAvailable`、`catalogVersion`、`catalogHash`、`catalogError`。
- **v1 与 v2 不混跑**：旧 `deckhub`、`wcb` 与 v1 DLL 保持冻结。

## 只读凭据与 App/MCP 投影（v3 增量，向后兼容）

- `hub.json` 在原有 `token`（Provider 写操作）之外新增独立 `readToken`；两者不同且都不写入 Hub 日志。`bridgeToken` 仍只在 `bridge.json`。
- `GET /v2/catalog`：继续接受原 `token`（兼容 v2），也接受 `readToken`。
- `GET /v2/app/snapshot`（v3 新增）：**只接受 `readToken`**，写 token 返回 401；非 GET 返回 405 `method_not_allowed`。
- `GET /v2/snapshot` 仍是调试/测试用诊断包，只接受写 `token`；App/MCP 不使用它，避免泄露 `providers[].instance` 等诊断字段。
- `app/snapshot` 响应为紧凑 JSON：`schemaVersion:1, seq, capturedAt(UTC Z), hookConnected, catalog:{available,version,hash}, leaseTtlSec, providers:[{provider,title,online}], rows, tiles, truncated`。`hookConnected` 独立于 snapshot 的 connected 概念；不返回任何 token、instance、heartbeat 或内部计数。
- 总大小上限 256 KiB；超限时从尾部先丢 Provider tiles、再丢 rows，标 `truncated:true`，不改变 Hub/Provider 状态。测试见 `tests/test_v2_app_projection.py` 与 `artifacts/test-v3-app-projection.log`。

## Catalog JSON（仅收窄 kernel）

默认 [catalog.json](../renderer/catalog/catalog.json)（`catalogVersion: "2026.12.29.1"`）：

- primitives：`icon.lead`、`slider.main`、`text.detail`、`button.icon`。只有 `slider.main` 可以声明 `length`（`fill` 或 96..480 DIP）。
- 每个 template 必须声明模板自有的判别式 frame：`{"mode":"row","heightDip":42}`。`mode` 当前只接受 `"row"`，未知 mode（包括未来 `"canvas"`）按 `catalog_invalid_frame` fail-closed；`heightDip` 是 1..512 的整数 DIP。行高只属于 catalog 模板，不写入 provider blueprint、snapshot row、primitive props 或布局 metrics；布局器把 `frame.heightDip` 复制到 `V2RowLayout.frameHeightDip` 供 Hook 固定行高。
- templates：
  - `inline-slider`：`kind:"fixed"`、`frame:{mode:"row",heightDip:42}`，固定 `lead / main / detail`；沿用旧版固定行几何（8 DIP 间隔、fill slider 吸收剩余宽度、允许恰好填满）。
  - `flex-left`：`kind:"flex"`、`justify:"start"`、`frame:{mode:"row",heightDip:42}`，保序、1..4 项、最多 1 slider + 2 button；左对齐、相邻项固定 8 DIP 间隔。严格房间规则：固定项宽度 + 间隔 +（若有）fill slider 最小值必须 **严格小于** 可用宽度，相等或溢出均以 `row_no_room` 省略该行；fill slider 仍可取剩余宽度直至上限。
  - `flex-fill`：`kind:"flex"`、`justify:"space-between"`、`frame:{mode:"row",heightDip:42}`，allowed/limits 与 `flex-left` 相同；不接受 `length:"fill"` 的 slider（布局诊断 `row_fill_slider_not_allowed`，不会当作 0/min）。所有项宽度和 S 必须严格小于可用宽度 W（S >= W 时 `row_no_room`）；n>1 时首项贴左、末项贴右，n-1 个空白各为 `(W-S)/(n-1)` 且不额外加 8 DIP；n==1 时左右各 `(W-w1)/2` 居中。
- 布局诊断（非致命、按行省略，其他行继续布局）：`row_no_room`（空间不足或算术溢出）与 `row_fill_slider_not_allowed`（space-between 行含 fill slider）。
- 文件原始 UTF-8 字节的 SHA-256 是 `catalogHash`；每进程只读一次，不热重载；坏目录整份拒绝、动态 rows 不加载；Provider 没有任何写接口。
- 该 schema 由 native C++ `deck_catalog_v2` 与 C# `LegacyCatalog` 实现并保持解析/错误码一致；历史 Python `deckhub2` 参考包及其 draft-2 夹具保持冻结，不用于加载本文件。

## Publish

`POST /v2/providers/{id}/publish`（Bearer，首次无 epoch，之后带 `X-WCB-Instance` / `X-WCB-Epoch`）：

```json
{
  "title": "Fan v2",
  "order": 20,
  "rows": [{
    "id": "fan",
    "template": "flex-left",
    "items": [
      {"slot":"lead","primitive":"icon.lead","props":{"glyph":"\ue9ca"}},
      {"slot":"duty","primitive":"slider.main","length":"fill",
       "props":{"label":"Fan duty","min":20,"max":100,"step":5,"value":40,"unit":"%"}},
      {"slot":"boost","primitive":"button.icon","props":{"glyph":"\ue945","label":"Boost"}},
      {"slot":"reset","primitive":"button.icon","props":{"glyph":"\ue777","label":"Reset"}}
    ]
  }],
  "tiles": [
    {"id":"fan.boost","kind":"action","glyph":"\ue945","title":"Boost"},
    {"id":"fan.quiet","kind":"toggle","glyph":"\ue74f","title":"Quiet","active":false},
    {"id":"fan.auto","kind":"toggle-split","glyph":"\ue9ca","title":"Auto","active":false}
  ]
}
```

结果保留 v1 的 instance/leaseEpoch/layoutRev/stateRev fencing。配额：每 provider 16 rows/4 tiles；全局 64 rows/16 tiles；每行 ≤4 primitives；全局 primitives ≤128。

## State patch

`POST /v2/providers/{id}/state`：

```json
{
  "layoutRev": 1,
  "stateRev": 2,
  "rows": {
    "fan": {"duty": {"value": 75, "enabled": true}}
  },
  "tiles": {
    "fan.quiet": {"active": true}
  }
}
```

- Manifest-only：row id/template、primitive/slot/顺序、长度、glyph、title、slider 范围。
- 可 patch：slider `value`/`enabled`，detail text `text`，button `enabled`，toggle tile `active`。
- 未知字段、非法类型、未知 slot/tile、不可 patch 字段整请求拒绝且不改状态。
- 同 revision 同 payload 幂等；冲突 `revision_conflict`；旧 `stale_revision`/`stale_layout`。

## Events

- 每个 slider slot 独立 latest-wins：`commit` 可覆盖未取走的 `change`，不同 slot 不互吞。
- `click` / `more` 每 slot 独立 FIFO 深 16，全局 pending 256；全局 seq 严格递增；不跨 slot 淘汰。
- 行事件：`{seq,row,slot,type,value?}`；tile 事件：`{seq,tile,slot:"click"|"more",type}`，无 `value`。
- 类型：slider `change|commit`；button `click`；tile action `click`；toggle `click`；toggle-split 主区 `click`、右箭头 `more`。`click/more` 仅是 Provider 意图，tile `active` 只由权威快照更新，Provider 收到后 `patch_tile(... active=...)` 回推。

## SDK `wcb.v2`

```python
from wcb.v2 import Hub, Row, Icon, Slider, Text, Button, Tile

hub = Hub.discover()
p = hub.provider("local.fan.v2", title="Fan v2", order=20)
p.on_event(lambda ev: print(ev.row, ev.tile, ev.item, ev.type, ev.value))
row = Row.flex("fan", [
    Icon("lead", "\ue9ca"),
    Slider("duty", "Fan duty", 20, 100, 5, 40, "%", "fill"),
    Button("boost", "\ue945", "Boost"),
    Button("reset", "\ue777", "Reset"),
])
p.publish(rows=[row], tiles=[
    Tile("fan.quiet", "toggle", "\ue74f", "Quiet", False),
])
p.patch("fan", "duty", value=75)
p.patch_tile("fan.quiet", active=True)
p.hub.catalog()  # 只读 GET，无写方法
p.retire(); p.close()
```

`wcb.v2` 与 v1 隔离；测试和完整示例见 `tests/test_v2_sdk.py`、`examples/fan_sim/provider_v2.py`。
