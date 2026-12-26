---
name: wincontrolbar-widgets
description: 用 Python wcb SDK 给 WinControlDeck 编写普通用户态 Provider，把业务控件发布到 WinControlBar 控件中心并处理 change/commit 事件。Agent 只写 Provider，不碰注入器、DLL 或 XAML。
---

# 给 WinControlDeck 写控件 Provider

## 边界

- 你只写 Provider 脚本；不要修改 Hook/DLL/XAML，不要直接向窗口发输入或伪造内部邮件。
- v1 仅支持 `quick.sliders` 的 slider：`id,label,glyph,min,max,step,value,unit,detail,enabled,visible`。
- 先确认 `%LOCALAPPDATA%\WinControlBarDeck\hub\hub.json` 存在（Hub 已启动）。SDK 在会话内置副本 [sdk/wcb](sdk/wcb)，也可把 `src/sdk` 加进 `sys.path`。

## 最小安全模板

```python
from wcb import Hub, Slider
import threading

hub = Hub.discover()
p = hub.provider("my.tool", title="我的工具", order=50)
gate = threading.RLock()
state = {"confirmed": 40}

def on_event(ev):
    if ev.widget != "level": return
    if ev.type == "change":
        with gate:
            p.patch("level", detail=f"预览 {ev.value:g}")   # 绝不回写 value
    elif ev.type == "commit":
        actual = do_backend_work(ev.value)                  # 幂等、可取消、自己做权限/安全判断
        with gate:
            state["confirmed"] = actual
            p.patch("level", value=actual, detail=f"{actual:g} 已生效")

p.on_event(on_event)
p.publish({"quick.sliders": [Slider("level", label="等级", glyph="\ue9ca",
                                    min=0, max=100, step=5, value=40, unit="%")]})
```

## 必须遵守

1. 一把锁串行化本地状态和 `patch`；周期刷新在预览期间跳过，避免覆盖用户交互。
2. `change` 只更新 `detail` 预览；`commit` 才改变权威后端。成功后回推真实 `value`，失败则回推旧值并给出 detail。
3. `patch(..., detail=None)` 恢复自动值文本；省略 `detail` 保持上次模式。`detail` 自定义字符串请 ≤64 字符且单行。
4. 退出（finally）恢复安全默认，尝试 `patch`、`retire()`、`close()`。不要在 SDK 回调里直接 `close()`（会抛 RuntimeError），设置 Event 让主线程退出关闭。
5. 离线超过 Hub TTL 后其他实例可接管；旧 epoch 写入会得到 `409 superseded`，SDK 记录 `lost_error` 并停止线程。v1 不自动重连 Hub，不要把无限发布重试写进回调。

完整 API 见 [references/API.md](references/API.md)，可运行示例见工作区 `examples/fan_sim/provider.py`。
