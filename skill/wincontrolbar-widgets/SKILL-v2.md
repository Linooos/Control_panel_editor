# WinControlDeck v2 Provider 编写指南

> v2 Host/SDK 已实现，v2 Renderer 尚在集成；v1 DLL 不能连接 v2 Hub。使用前确认部署双方都是 v2。

## 边界

- Provider 只写业务数据：从目录已声明模板/原语中选择并填白名单参数。
- 不写 XAML/CSS/布局、不加样式字段、不写目录/模板、不动态加载 kernel；如需新行为由插件升级。
- 从 [references/API-v2.md](references/API-v2.md) 和 SDK 副本 `sdk/wcb/v2` 查看类型；旧 v1 文档属于冻结版本。

## 可用内置能力

- 底部行模板：`inline-slider`（固定 lead/main/detail）、`flex-left`（1..4 项，保序；最多 1 slider、2 button）。
- 原语：`Icon(slot,glyph)`、`Slider(slot,label,min,max,step,value,unit,length)`、`Text(slot,text)`、`Button(slot,glyph,label)`。
- `Slider.length` 仅 `"fill"` 或 96..480 DIP 整数；其他原语长度固定由插件决定。
- 顶部原生磁贴：`Tile(id,kind,glyph,title,active?)`，kind 为 `action`（无 active）或 `toggle`/`toggle-split`（必须 bool active）。样式不能由 Provider 修改。
- 事件：
  - row slider `change` 预览、`commit` 最终值；
  - row button `click`；
  - tile `click` / `toggle-split` 右箭头 `more` 无 value。
- tile `active` 只由权威快照驱动：点击只发意图，Provider 执行后在 `patch_tile(id,active=bool)` 回推；不要乐观假设。

## 模板代码

```python
import sys, os, threading
sys.path.insert(0, os.path.join(os.path.dirname(__file__), "sdk"))
from wcb.v2 import Hub, Row, Icon, Slider, Button, Text, Tile

hub = Hub.discover()
p = hub.provider("my.fan", title="Fan", order=20)

def on_event(ev):
    if ev.row == "fan" and ev.item == "duty":
        if ev.type == "change":          # 仅预览文本；不回写权威 value
            p.patch("fan", "value", text="preview")
        elif ev.type == "commit":
            actual = quantize(ev.value)
            p.patch("fan", "duty", value=actual)
            p.patch("fan", "value", text=str(actual))
    elif ev.row == "fan" and ev.item == "reset" and ev.type == "click":
        p.patch("fan", "duty", value=40)
    elif ev.tile == "quiet" and ev.type == "click":
        p.patch_tile("quiet", active=not current_active)

p.on_event(on_event)
p.publish(rows=[Row.flex("fan", [
    Icon("lead", "\ue9ca"),
    Slider("duty", "Fan duty", 20, 100, 5, 40, "%", "fill"),
    Text("value", "2400 RPM"),
    Button("reset", "\ue777", "Reset"),
])], tiles=[
    Tile("quiet", "toggle", "\ue74f", "Quiet", False),
])
```

## 运行规则

- 全局事件是 at-most-once；slider 每槽 latest-wins，离散 click/more 每槽 FIFO 16、全局 pending 256；快速点击不合并，但满时仍可能丢最旧。
- lease/epoch：离线超过 TTL 后新实例可接管；旧实例 lost，不自动重连 Hub；`close()` 不得在回调线程调用。
- 退出 finally 恢复安全默认，尝试 patch/toggle active 回推、retire、close；不控制真实系统 WLAN/蓝牙，除非业务自己另有原生集成。
- 无目录写 API；不要尝试通过文件路径修改 catalog。`hub.catalog()` 只读。
- v2 完整示例：`examples/fan_sim/provider_v2.py`；当前参考 API 见 [references/API-v2.md](references/API-v2.md)。
