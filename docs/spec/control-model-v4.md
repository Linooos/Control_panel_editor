# Spec：Control Model v4（闭集控件组、模板与权威状态）

> 状态：**P2 契约候选，按 ADR 0004 与 PLAN-v4 §13 编写；实现和 Gate 通过前不宣称已冻结。**
> 本文只定义 v4 新命名空间，不改变 legacy v2。最终线缆路径名在 Hub v4 API ADR 中确定。

## 1. 顶层对象

### 1.1 Catalog v4

```json
{
  "schemaVersion": 4,
  "catalogVersion": "2026.12.27.1",
  "primitives": {
    "v4.slider": {"kernel": "slider"},
    "v4.icon": {"kernel": "icon"}
  },
  "templates": {
    "v4.slider_row": {
      "slots": [
        {"slot": "main", "primitive": ["v4.slider"], "required": true}
      ]
    }
  }
}
```

- 闭集顶层：`schemaVersion,catalogVersion,primitives,templates`；未知字段拒绝。
- `schemaVersion` 必须为 4。
- primitives/templates 只能引用编译期能力表；catalog 只能收窄，不能增加未知 primitive/template/slot/event。
- 初始编译能力上限：primitives≤128、templates≤64、slots/template≤5；catalog 原始 UTF-8 字节≤128 KiB、depth≤16。
- v4 catalog 不包含样式、brush、XAML、脚本、URL、命令、事件目标或动态布局表达式；未知危险键一律拒绝。

### 1.2 ControlGroup model v4

```json
{
  "id": "fan",
  "title": "风扇控制",
  "template": "v4.slider_row",
  "items": [
    {
      "id": "duty",
      "slot": "main",
      "kind": "v4.slider",
      "stateRev": 7,
      "ackOpId": "3:18",
      "props": {
        "visible": true, "enabled": true, "busy": false,
        "min": 0, "max": 100, "step": 5, "value": 40,
        "unit": "%", "showValue": true,
        "automationName": "Fan duty"
      }
    }
  ]
}
```

- group 闭集：`id,title,template,items`；title≤64 Unicode scalar 单行纯文本。
- 每 provider≤16 groups、总 groups≤64、items/group≤5；group 内 item id 唯一、slot 唯一。
- item 闭集：`id,slot,kind,stateRev,ackOpId?,props`。
  - `id`：`^[a-z][a-z0-9_.-]{0,47}$`。
  - `slot`：`^[a-z][a-z0-9_]{0,15}$`，必须属于模板声明的槽位。
  - `kind`：必须属于模板槽位允许的编译 primitive。
  - `stateRev`：整数 `0..2^63-1`；Provider 每次权威 patch 必须递增。
  - `ackOpId`：可选，`^[A-Za-z0-9:_.-]{1,64}$`；只在权威 patch 中与 stateRev 原子回显。
  - `props`：闭集对象，按 kind 校验，未知字段拒绝。
- 整体 model 帧≤256 KiB；整帧/非法 item 一律拒绝，不能只丢弃字段后继续渲染。

## 2. 通用 props 与默认值

通用可交互字段（按 primitive 表限定适用）：

| 字段 | 类型 | 默认 | 约束 |
|---|---|---|---|
| `visible` | bool | true | 全部 primitive 适用 |
| `enabled` | bool | true | 仅交互原语 |
| `busy` | bool | false | 仅 state_button/split_state_button/slider/button？仅允许列出的原语 |
| `status` | enum | 省略 | `ok,busy,warning,error,offline`；不驱动业务转移 |
| `statusText` | string | 省略 | ≤32 scalar，单行纯文本 |
| `errorCode` | string | 省略 | ≤32，`^[a-z][a-z0-9_.-]{0,31}$`；只作诊断 |

字符串与 scalar：

- 除 `v4.text.props.text` 外全部为单行：拒绝 TAB/CR/LF、C0/C1 控制符和 bidi 控制符 `U+061C,U+200E,U+200F,U+202A..U+202E,U+2066..U+2069`。
- `v4.text.props.text` 允许 LF 分行，但拒绝 CR（包括 CRLF）、TAB、其它控制符/bidi；输入不做换行归一化；最大 512 个 Unicode scalar。
- label/automationName≤128；unit/statusText≤32；纯文本，不解析 HTML/Markdown/模板表达式。
- glyph：仅允许 catalog 编译图标表枚举的 PUA 图标字符串；初始内置允许集见 `control_v4.ALLOWED_GLYPHS`，不接受字体族/图片/路径/URL。
- 数值：JSON number 必须是有限值（拒绝 NaN/Infinity），绝对值≤1e9；bool 不接受 0/1 冒充。

## 3. Primitive props 闭集

| kind | 允许 props |
|---|---|
| `v4.button` | `visible,enabled,automationName,variant,glyph,label,status,statusText,errorCode` |
| `v4.state_button` | `visible,enabled,automationName,variant,glyph,label,checked,busy,status,statusText,errorCode` |
| `v4.split_state_button` | `visible,enabled,automationName,variant,glyph,label,checked,busy,moreGlyph,moreEnabled,status,statusText,errorCode` |
| `v4.icon` | `visible,glyph,size,tone,automationName` |
| `v4.text` | `visible,text,typography,tone,maxLines,automationName` |
| `v4.slider` | `visible,enabled,busy,min,max,step,value,unit,showValue,automationName,status,statusText,errorCode` |
| `v4.slider_trailing_button` | `visible,enabled,mode,checked,glyph,automationName,status,statusText,errorCode` |
| `v4.spacer` | `visible,width,grow` |

枚举：

- `variant`: `standard,accent,subtle,danger`
- `size`: `small,medium,large`
- `tone`: `default,secondary,accent,success,warning,danger`
- `typography`: `title,body,caption,value`
- `mode`: `click,toggle`

按钮类：label 与 glyph 至少一个存在；按钮 `busy` 仅 state_button/split_state_button 允许；`split_state_button.moreGlyph` 缺省用模板固定 glyph，`moreEnabled` 缺省 true。

Slider：

- 必填 `min,max,step,value`；`min < max`，`step > 0`，`min/max/value` 均在 ±1e9。
- `value` 必须位于 `[min,max]` 且满足 `(value-min)` 是 `step` 的整数倍（容差 1e-9 relative to step? 规范使用 `abs(round((value-min)/step)*step-(value-min)) <= 1e-9`）。
- `unit`≤32；`showValue` 缺省 true；`enabled` 缺省 true，`visible` 缺省 true，`busy` false。

Trailing：

- `mode` 必填；`toggle` 时 `checked` 必填 bool；`click` 时 `checked` 必须省略。
- `glyph` 必填。

Spacer（空白透明布局原语）：

- 仅允许 `visible`（bool，缺省 true）、`width`（有限 number，缺省 0，单位 DIP，范围 `0..480`，包含端点）、`grow`（bool，缺省 false）。
- 至少满足 `width > 0` 或 `grow == true`，否则整项拒绝 `invalid_spacer`（path 为 `props`）；`width=0` 且 `grow=true` 合法，省略 `width` 且 `grow=true` 合法；`width=0` 且 `grow=false`（或两者均省略）拒绝。
- `width` 非 number（含 bool）或非有限值 → `invalid_number`；`width < 0` 或 `width > 480` → `value_out_of_range`；`grow` 非 bool → `invalid_type`。
- 无 `enabled,busy,status,statusText,errorCode,automationName,glyph,label` 等交互/文本字段；无 `checked` 等业务状态，无 pending/ack 语义，不产生任何事件。不可点击、不可聚焦、不进入自动化树，仅作为空白布局元素。
- 布局语义：`width` 为固定/基准宽度（DIP），`grow=true` 时吸收所在行剩余空间；两者同时给出时以 `width` 为最小基准再拉伸填充；`visible=false` 时不渲染且不占位。

## 4. Template registry（首批编译闭集）

| templateId | 槽位（required = 必填） |
|---|---|
| `v4.slider_row` | `main`: v4.slider required；`lead`: v4.icon；`trail`: v4.slider_trailing_button；`value`: v4.text；`spacer`: v4.spacer |
| `v4.slider_with_state` | `main`: v4.slider required；`state`: v4.state_button required；`lead`: v4.icon；`value`: v4.text；`spacer`: v4.spacer |
| `v4.action_tile` | `action`: v4.button 或 v4.state_button required；`badge`: v4.icon；`label`: v4.text；`spacer`: v4.spacer |
| `v4.split_tile` | `action`: v4.split_state_button required；`badge`: v4.icon；`label`: v4.text；`spacer`: v4.spacer |
| `v4.info_row` | `lead`: v4.icon required；`text`: v4.text required；`action`: v4.button；`spacer`: v4.spacer |

模板和 slot 必须完全来自上表；每个 slot 至多 1 个 item；必填 slot 缺失拒绝；额外 slot 拒绝。所有五个模板都声明可选的 `spacer` 槽（`required=false`，只允许 `v4.spacer`），即使当前渲染器尚未在某模板消费该槽，schema 仍接受；`spacer` 槽在序列化顺序中追加在既有槽位之后。除 `spacer` 槽外的任何槽位都不接受 `v4.spacer`。模板不在草稿/Provider 数据中定义，只引用 ID。

**模板 Row 框架（v4 渲染元数据，不属于 wire/blueprint/props）**：五个内置模板均为固定单行 Row 框架，根高度固定，子控件在框架内垂直居中。`v4.slider_row`=42 DIP、`v4.slider_with_state`=42 DIP、`v4.info_row`=60 DIP（容纳既有多行信息）、`v4.action_tile`=48 DIP、`v4.split_tile`=48 DIP。高度不可由 Provider、草稿或 snapshot 状态覆盖。未来自由放置的 Canvas 模板仅固定整体画布宽高，由独立模板规则布局，不继承本 Row 高度/居中约定；本版未实现 Canvas 模板，未知模板继续 fail-closed。

**v4 提交与显示契约（Hook 渲染层）**：pending 不改变控件颜色、透明度或几何，仅逻辑上拦截同一 item 的重复按钮/切换/更多提交；真实 offline、静态 disabled 或 `busy` 仍按原规则禁用变淡。滑块 commit pending 期间允许新手势，Hook 在本机维护一个“最新待发 commit”，只保留最后松手值；在途旧 commit 的 ack/reject/timeout 释放 pending 槽后按序补发最新值。Provider 可能先观察到已发出的旧值，最终以最新 commit 的权威 ack 值为准（Provider 钳制/取整生效）；最新值自身失败或超时不无限重试。整个等待期间由宿主底部唯一静态 `•••` 汇总显示，不改变任何模板/原生行布局；多个 item 可独立并发 pending。该队列属于 Hook 本地交互状态，不写入 Hub/blueprint/snapshot 协议。

## 5. 标准事件与权威确认

事件（Renderer→Hub→Provider）：

```json
{
  "schemaVersion": 4, "type": "toggle",
  "groupId": "fan", "itemId": "wifi", "opId": "3:9",
  "value": true
}
```

- `type` 闭集：`click,toggle,more,change,commit`。
- `click/more` 无 `value`；`toggle` 必须 bool `value`（目标值）并带 `opId`；`change/commit` 必须有限 number `value`，并带 `gestureId`（`^[A-Za-z0-9:_.-]{1,64}$`）；`commit` 另带 `opId`，`change` 只是不可确认的预览、不带 `opId`。
- 所有可确认操作（`click/toggle/more/commit`）带 `opId`；`click/more` 的 ack 用于清除 pressed/pending，不改变持久模型字段；`toggle` 的权威 patch 必须包含 `value` 对应 `checked` 语义和回显 `ackOpId`。
- Provider 权威 patch 原子包含新 props 与递增 `stateRev`/可选 `ackOpId`；Hub 只校验/保存/转发，不伪造 ack，不提供独立 ack 接口。
- pending 是 Renderer 本地态，与模型 `busy` 不同。默认 pending 超时 10s；无匹配 ack 不显示确认，超时回到最后权威态，不自动重试。
- StateButton/Split 主区 pending 时忽略重复输入；Split 次区独立。Slider 的 `change` 仅当前 gesture 预览，不得覆盖已完成 gesture 的 `commit`；过期 stateRev/ack 丢弃。
- `enabled=false`、`busy=true`、离线、layout/lease epoch 变化、重连、UI 卸载清除 pending/preview 并忽略旧 ack。

## 6. Validation 顺序与错误码

1. 原始字节/JSON 解析：UTF-8 严格、拒绝重复 key、NaN/Infinity、depth>16 → `frame_too_large`/`invalid_json`/`duplicate_key`/`non_finite_number`/`too_deep`。
2. 顶层/字段闭集 → `unknown_field`/`missing_field`/`invalid_type`。
3. ID/字符串/数值/枚举/图标/原语语义 → `invalid_id`/`invalid_text`/`text_too_long`/`invalid_glyph`/`invalid_number`/`value_out_of_range`/`not_quantized`/`invalid_enum`/`invalid_spacer`。
4. 模板/槽位/kind → `unknown_template`/`unknown_slot`/`missing_slot`/`duplicate_slot`/`invalid_kind`/`too_many_items`。
5. 任一失败整个 group/model fail-closed、零状态变化、无可交互部分渲染。

本文与 `PLAN-v4.md §13.3`、ADR 0004 同源；实现须附带共享合法/非法向量。
