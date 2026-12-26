# WinControlDeck

把 WinControlBar 的控件中心改造成通用注入渲染器，并提供一套模块化、可被 Agent 直接调用的本地控制面板后端。

Agent 只写普通用户态 **Provider**（Python + `wcb` SDK）；不需要也不应该修改注入器、DLL 或 XAML。当前 v1 支持 `quick.sliders` 里的 `slider` 控件，以及滑条内联的一行 `detail` 文本。

```
普通 Provider ──HTTP(127.0.0.1, Bearer)──> deckhub ──回环TCP认证桥──> WinControlBar.Hook.dll ──> XAML 控件中心
   业务状态/权限/硬件模拟                     租约/校验/限流/广播             只画快照，事件回传 change/commit
```

## 目录

| 路径 | 内容 |
|---|---|
| [src/deckhub](src/deckhub) | 仅标准库 Python 的 Hub：模型、租约状态机、HTTP API、TCP 桥、日志 |
| [src/sdk/wcb](src/sdk/wcb) | Provider SDK：发现 Hub、发布、patch、事件、心跳、退避重试 |
| [examples/fan_sim/provider.py](examples/fan_sim/provider.py) | 模拟风扇 Provider（示例，不是真实硬件控制） |
| [src/WinControlBar/src/WinControlBar.Hook](src/WinControlBar/src/WinControlBar.Hook) | Hook 源码；新增 `deck_protocol.*`、`deck_bridge.*` 和 Hook 集成 |
| [dist/wincontrolbar-hook/WinControlBar.Hook.dll](dist/wincontrolbar-hook/WinControlBar.Hook.dll) | 已编译的 x64 替换 DLL |
| [skill/wincontrolbar-widgets/SKILL.md](skill/wincontrolbar-widgets/SKILL.md) | 给其他 Agent 的 Provider 编写指南与 SDK 副本 |
| [docs/PLAN.md](docs/PLAN.md) | 最终设计与四轮评审后的冻结契约 |
| [docs/PLAN-v2.md](docs/PLAN-v2.md) | 下一阶段执行清单：原生纵向容器内的水平行、数据驱动模板/原语目录、Provider 边界与 Git 工作流 |
| [docs/TEST-REPORT-v2.md](docs/TEST-REPORT-v2.md) | v2 执行现状：已通过的 Host/SDK 测试、未编译的 C++ 模块与尚未完成的 G0/Hook 集成 |
| [docs/API-v2.md](docs/API-v2.md)、[SKILL-v2.md](skill/wincontrolbar-widgets/SKILL-v2.md) | v2 Host/SDK 接口、Provider 编写边界与已同步的 `wcb.v2` Skill 副本 |
| [docs/PLAN-v3.md](docs/PLAN-v3.md)、[docs/EVIDENCE-v2.md](docs/EVIDENCE-v2.md) | 后续原生视觉/App/MCP 计划（已评审 DRAFT-2）、ADR/spec 与 v2 证据账本 |
| [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)、[docs/API.md](docs/API.md) | 架构说明与 API/SDK 参考 |
| [docs/TEST-REPORT.md](docs/TEST-REPORT.md) | 实跑证据、哈希、范围与已知限制 |
| [tests](tests) | 主机 Python 测试、三套 native C++ 测试源码与日志 |

## 快速开始（Windows）

需要 64 位 Windows 11 24H2/26H2、Python ≥ 3.10（无第三方依赖）。先安装官方 WinControlBar 11.26300.2612.2503（不随本仓库分发），退出 WinControlBar 和 ShellHost，然后把编译好的 DLL 复制到安装目录覆盖同名文件（保留备份）：

```powershell
Copy-Item dist\wincontrolbar-hook\WinControlBar.Hook.dll "C:\Program Files\WinControlBar\WinControlBar.Hook.dll"
```

启动 Hub（默认状态目录 `%LOCALAPPDATA%\WinControlBarDeck\hub`）：

```powershell
python src\run_hub.py
```

另开一个终端启动示例 Provider：

```powershell
python examples\fan_sim\provider.py --log fan.log
```

启动 WinControlBar（例如 `WinControlBar.exe --background`），按 `Win+A` 打开控件中心，应看到一行“风扇”滑条。拖动后 Provider 日志出现 `preview` 与 `commit`，最终权威值回推为例如 `3800 RPM`。

可用参数：`python src\run_hub.py --state-dir <dir> --lease-ttl <0.5..300> --no-bridge`；`fan_sim` 支持 `--duration`、`--latency-ms`、`--log`、`--hub-file`、`--quiet`。

## 写一个 Provider

```python
from wcb import Hub, Slider

hub = Hub.discover()                     # 读 %LOCALAPPDATA%\WinControlBarDeck\hub\hub.json
p = hub.provider("my.tool", title="我的工具", order=30)

def on_event(ev):
    if ev.type == "change":              # 只做预览：不要改权威值
        p.patch("level", detail=f"{ev.value:.0f} 预览")
    elif ev.type == "commit":            # 用户最终选定；执行真实操作并回推权威值
        actual = apply_to_backend(ev.value)
        p.patch("level", value=actual, detail=f"{actual} 已生效")

p.on_event(on_event)
p.publish({"quick.sliders": [
    Slider("level", label="等级", glyph="\ue9ca", min=0, max=100, step=5,
           value=40, unit="%", detail="40%"),
]})
```

`patch(widget_id, value=..., detail=..., enabled=..., visible=...)` 中未给出的字段保持不变；`detail=None` 恢复自动数值文本。Provider 应串行化自己的状态写入，并在退出时恢复安全状态、尝试 `patch`、`retire()`、`close()`。完整 API 见 [docs/API.md](docs/API.md)。

## 行为契约摘要

- **单实例、租约 fencing**：每个 provider ID 由 `instance + leaseEpoch` 拥有；离线超过 TTL 后新实例才能原子接管，旧 epoch 的写全部 `409 superseded`。
- **变更确认**：滑条 `change` 是节流后的预览；释放/键盘去抖后提交一个 `commit`。只有新交互会抢占未完成交互，无关控件或远端快照不会结束等待。500ms 无匹配回推会回滚显示。
- **权威在 Provider/Hub**：`state` 写按 `layout_revision + revision` 幂等/冲突校验；同 revision 同内容可重试，不同内容冲突。SDK 在合法 epoch 下会自动修正一次 revision。
- **事件 at-most-once**：每个控件一个 latest-wins 槽；`change` 可被 `commit` 覆盖。没有持久队列。
- **桥认证**：Hub 在随机回环端口监听 TCP，`bridge.json` 里的 64 位 hex token；首行 hello 认证成功后成为唯一 active 连接。帧上限 256 KiB。
- **渲染只读快照**：离线时显示 `Provider 离线` 并禁用、灰显整行；仅可见控件被构造为 XAML 行，`layoutRev` 变化重建；重开控件中心保持每个快照控件一行。
- **不自动重连 Hub**：Hub 进程退出后 SDK 标记 lost，Provider 自行处理生命周期并重启。v1 不做可靠 ack、不做 toggle/button，也不直接操作真实硬件。
- **安全边界**：API 和桥只绑 `127.0.0.1`；token 存在用户本地状态目录，日志不打印 token。不要把 `hub.json`/`bridge.json` 发给不受信任的人；它们授权本机用户控制已发布的控件。

构建 Hook 源码（x64，MSVC C++20）：

```bat
cd src\WinControlBar\src\WinControlBar.Hook
set WCB_VSDEV=C:\BuildTools\Common7\Tools\VsDevCmd.bat
build_hook.bat x64
```

