# Legacy v2 Row frame / flex-fill / flex-left strict 审查与集成报告

日期：2026-12-29  
范围：legacy v2 renderer（纯 C++ planner、Hook WinRT）与 C# `LegacyCatalog`/legacy 测试；未修改 `deck_v4_*`、`deck_primitives_v4*`、`src/app-v3/**`。

## 1. 结论

- `legacy-flex-dev` 的 legacy 生产实现已逐文件复核：catalog/C++ planner/Hook/C# `LegacyCatalog.cs` 与已批准 P1 契约一致，**未发现需要修改的生产代码缺陷**。
- 接手时缺失的补齐项已全部完成：`tests/native/v2_layout_tests.cpp` 仍使用旧 `MakeCatalog`（无 `frame`）且未覆盖新规则；`tests/native/v2_catalog_tests.cpp` 只有夹具适配、没有 frame/justify 拒绝矩阵；C# 缺少真实仓库 `catalog.json` 盘上校验与 flex-fill snapshot 无高度泄漏断言；`docs/reviews/v4-legacy-rowframes-flexfill.md` 与 API/spec 文档缺失。
- 本报告中的“改动”包含前一个 agent 留下的生产实现与本轮补齐的测试/文档。最终 host 与 guest 均全绿，集成 Hook 已编译产出新候选 DLL（未部署、未做 GUI 实机验证）。

## 2. 已批准契约与复核结果

### 2.1 Catalog template frame

- `renderer/catalog/catalog.json`：`catalogVersion` = `2026.12.29.1`；字节数 1386；原始字节 SHA-256 = `10e5e97057042ca6706afbf45f61e79136ee1f859a2738bae24dd68a57cfc08a`。
- 每个模板必须声明 `frame: {"mode":"row","heightDip":42}`：
  - `mode` 仅接受 `"row"`，未知 mode（含 `"canvas"`/大小写/空白变体）返回 `catalog_invalid_frame`，fail-closed；`frame` 对象闭集仅含 `mode`/`heightDip`。
  - `heightDip` 必须是 JSON 整数字面量（`42.0`/`4e1` 等返回 `catalog_invalid_type`），范围 `1..512`（越界/溢出返回 `catalog_invalid_frame`）。
  - C++ `ValidateFrame` 与 C# `LegacyCatalogLoader.ValidateFrame` 的校验顺序、错误码与路径一致（`catalog_missing_field`/`catalog_invalid_type`/`catalog_invalid_frame`/`catalog_unknown_field`）。
- 模板：`inline-slider`（fixed, frame row 42）、`flex-left`（flex, `justify:"start"`, frame row 42）、新增 `flex-fill`（flex, `justify:"space-between"`, frame row 42），后两者 `allowed`/`limits` 相同（1..4 items、maxSlider 1、maxButtons 2）。
- 高度只属于 catalog 模板：不写入 provider blueprint、snapshot row、primitive props 或 `V2LayoutMetrics`。planner 将 `frame.heightDip` 复制到 `V2RowLayout.frameHeightDip`；测试通过把三个模板分别改为 44/48/52 证明每行高度来自所属模板，且 C# `ModelTests` 断言发布 row 的键集合固定为 `provider,title,order,online,id,template,items,layoutRev,leaseEpoch`，序列化文本不含 `heightDip`/`justify`。

Catalog 示例（节选）：

```json
{
  "schemaVersion": 2,
  "catalogVersion": "2026.12.29.1",
  "templates": {
    "inline-slider": {
      "kind": "fixed",
      "frame": { "mode": "row", "heightDip": 42 },
      "row": [
        { "slot": "lead", "primitive": "icon.lead", "required": false },
        { "slot": "main", "primitive": "slider.main", "required": true, "length": "fill" },
        { "slot": "detail", "primitive": "text.detail", "required": false }
      ]
    },
    "flex-left": {
      "kind": "flex",
      "justify": "start",
      "frame": { "mode": "row", "heightDip": 42 },
      "allowed": ["icon.lead", "slider.main", "button.icon", "text.detail"],
      "limits": { "minItems": 1, "maxItems": 4, "maxSlider": 1, "maxButtons": 2 }
    },
    "flex-fill": {
      "kind": "flex",
      "justify": "space-between",
      "frame": { "mode": "row", "heightDip": 42 },
      "allowed": ["icon.lead", "slider.main", "button.icon", "text.detail"],
      "limits": { "minItems": 1, "maxItems": 4, "maxSlider": 1, "maxButtons": 2 }
    }
  }
}
```

### 2.2 布局算法（`src/renderer-v2/deck_layout_v2.cpp`）

`V2RowLayout` 新增 `frameHeightDip`、`justify`、`leadingInsetDip`、`trailingInsetDip`、`gapDip`；`V2PlannedPrimitive` 新增 `xDip`（行内容盒左缘起算）。所有成功输出行满足 `leadingInsetDip + totalWidthDip + trailingInsetDip == available`（浮点容差内），`remainingWidthDip = available - totalWidthDip`。

1. **fixed `inline-slider`**：沿用旧规则，不受严格房间规则影响。相邻项固定 `horizontalGapDip`（Hook 为 8）；fill slider 吸收剩余宽度并夹在 `[max(metrics.sliderMinDip,presetLo), min(metrics.sliderMaxDip,presetHi)]`；允许 `totalWidthDip == available`（含单 fill slider 恰好等于 min）。
2. **flex `justify:"start"`（flex-left）**：左对齐，相邻项固定 `horizontalGapDip`。
   - 无 fill slider：`total = sum(widths) + (n-1)*gap`，必须 `total < available`；等于或超过返回行级诊断 `row_no_room`。
   - 含 fill slider：`sumOther` 含所有固定宽度与全部 n-1 个 gap；必要宽度 `sumOther + fillMin` 必须严格 `< available`，否则 `row_no_room`；通过后 fill 宽 `min(available - sumOther, fillMax)`，允许 `total == available`。
3. **flex `justify:"space-between"`（flex-fill）**：
   - 任何 `length:"fill"` slider 直接行级诊断 `row_fill_slider_not_allowed`（不当作 0/min，不产生该行），其余行继续布局；固定整数 DIP slider 正常夹到 preset 范围。
   - 令 `S = sum(widths)`，必须 `S < available`（相等/超出均 `row_no_room`）。
   - `n > 1`：`leading=0`，首项贴左、末项贴右，均匀间隔 `gap=(available-S)/(n-1)`，不额外加 8 DIP；`total = S + (n-1)*gap`，`trailing=available-total`。
   - `n == 1`：`leading = trailing = (available - w0)/2`，`gap=0`，单项居中。
   - 浮点舍入保护：`space-between` 间隔与 start fill 宽度最多用 `nextafter(...,0)` 收缩 64 个 ulp 以保证精确 `total <= available`，不改变项宽、不越过 fill min。
4. **错误原子性**：`frame.heightDip` 越界、未知 `frame.mode`/`justify` 枚举等 catalog 不合法输入返回 `invalid_catalog` 且不修改 `out`（sentinel 测试）。
5. **诊断**：`row_no_room` 与 `row_fill_slider_not_allowed` 均按行非致命、保留其他行；诊断携带 `provider`/`row`。

### 2.3 Hook（`src/renderer-v2/Hook/hook_tap.cpp`）

- legacy v2 行的根元素由 `StackPanel` 改为 `Grid`，`Height(pr.frameHeightDip)`（不再 `MinHeight(36)`；无效时回退 42），`HorizontalAlignment=Left`、`VerticalAlignment=Center`，保留 `Opacity(online ? 1 : 0.5)`。
- 列几何直接取自 planner：
  - `SpaceBetween` 且 `n>1`：`pixel(item0), star, pixel(item1), star, ... pixel(itemN-1)`；每个星列均分空白，末项贴右；`n==1`：`star, pixel(item), star` 居中。
  - `Start`：`pixel(item), pixel(planGap), pixel(item)...`，`planGap` 取 `pr.gapDip`（缺省 8）；`row.Width = leading + total + trailing`。
- 每个子控件（FontIcon / slider cluster / text / button）都设置 `Grid::SetColumn`，原有 `Width/HorizontalAlignment/VerticalAlignment=Center` 保证子项在 42 DIP 行内垂直居中；slider cluster 宽度占满自己的像素列，内部 label/滑块/值文本三级列保持原事件绑定。
- 现有 `slider.ValueChanged`、`PointerPressed/Released/CaptureLost/Canceled`、`LostFocus`、`Button.Click` 事件逻辑未改；`UpdateV2RowsStateOnUI` 的在线/离线 dim、禁用态、slider 交互状态与按钮 enabled 更新保持。
- resize/模板/布局 revision 变化通过 `rowSig`（含 templateId/layoutRev/leaseEpoch/item 属性）+ `sameWidth` 阈值触发 `RemoveV2RowsOnUI` 后 remount；L1 fallback 的行恢复/插入 RowDefinition 逻辑继续使用 `root` 为 `Panel`/`FrameworkElement` 的通用父级检查，未假定 `StackPanel`。
- 构建日志新增 `frameHeight=` 字段用于诊断。

### 2.4 C# `LegacyCatalog.cs`

- 解析：`LegacyFrameConfig(mode,heightDip)`、`LegacyFlexTemplate.Justify`，固定/弹性模板新增必填 `frame` 与 flex 必填 `justify`，字段闭集、类型、枚举与错误码跟 native C++ 一致。
- 序列化：`ToDocument()` 输出 `catalogVersion 2026.12.29.1`、三模板；fixed 输出 `kind,frame,row`，flex 输出 `kind,justify,frame,allowed,limits`；`catalogHash` 仍为原始文件字节 SHA-256。
- `GET /v2/catalog` 返回归一化文档（`HttpTests` 对比 `LegacyCatalogLoader.LoadBytes(env.CatalogBytes).ToDocument()`），`/v2/health`、`/v2/app/snapshot`、bridge identity 的版本/哈希均更新为 `2026.12.29.1` 与真实 raw hash。
- 模型/blueprint：`LegacyModel` 按模板 `Kind` 分发 fixed/flex；`flex-fill` 通过同一 `LegacyFlexTemplate` 走 allowed/limits 校验，snapshot row 不含 frame/justify/height。

## 3. 本轮补齐的改动

### 测试

- `tests/native/v2_layout_tests.cpp`
  - `MakeCatalog` 给 fixed/flex 设置 `frame row 42`、`justify start`，新增 `flex-fill (space-between,row 42)`；`MakeSentinelPlan`/`SamePrimitive`/`SamePlan` 覆盖所有新字段。
  - 旧测试适配：`TestFlexLeftWidthsAndBounds` 严格边界改为 238 拒绝 / 239 通过、preset 258 拒绝 / 259 通过；`TestExactBudgetOffByOneAndIsolation` 与 `TestFillSliderMinimumBoundary` 改用 `inline-slider` 保留固定模板“恰好填满允许”的回归；其余旧行/离线/分数预算测试补充 `frameHeight/insets/gap/xDip` 断言。
  - 新增：`TestFrameHeightAndJustifyFromCatalog`、`TestPlannerRejectsInvalidTemplateFrameAndJustify`、`TestFlexLeftStrictFixedOnly`（两固定项 66 相等拒绝/67 trailing 1；单项 24 相等拒绝/25 通过；inline fixed 24 仍通过）、`TestFlexLeftFillSliderStrict`（min 172 相等拒绝/173 slider 97；单 fill 96 拒绝/96.5 通过；760 残余夹到 max 300 → total 376/trailing 384）、`TestFlexFillSpaceBetweenGeometry`（n=4 gap 80 不加 8；n=2 gap 140；n=1 三类宽度居中；S=180 的 180/179 拒绝与 181 的 gap 0.5；n=2 60 拒绝/61 gap 1）、`TestFlexFillRejectsFillSlider`（mixed/solo fill 均 `row_fill_slider_not_allowed`，前后健康行仍挂载）。
- `tests/native/v2_catalog_tests.cpp`
  - 新增 `TestFrameAndJustifyValidation`：fixed/flex frame 缺失、非对象、mode 缺失/非字符串/未知/`canvas` fail-closed、`widthDip` 等未知字段、heightDip 缺失/类型（字符串/布尔/null/数组/对象/42.0/4e1/42.5/-0.0）/越界（0,-0,负,513,2147483648,超 int64）拒绝，边界 1/42/512 接受；flex justify 缺失/类型/未知值拒绝，start/space-between 接受；`flex-fill` 自定义 frame 50 接受且不影响 flex-left；消除新增 helper 未使用告警。
- `tests/hub-legacy-tests/`
  - `CatalogTests.FrameAndJustify` 保留前 agent 的 frame/justify 拒绝矩阵；新增 `RepoCatalogOnDisk` 校验仓库真实 `catalog.json`（1386 B、SHA-256、版本、三模板 frame/justify）且与测试夹具归一化模板/primitive 相等。
  - `ModelTests.FixedAndFlexNormalization` 新增 `flex-fill` 发布校验：模板名、items 顺序、固定 slider length 150，row 键集合无 `heightDip`/`justify`。
  - `Harness`/`StateTests`/`BridgeTests`/`HttpTests` 已由前 agent 将版本/模板数/夹具更新到 `2026.12.29.1` 与 `flex-fill`。
- 未改：`tests/native/v2_snapshot_tests.cpp`、`tests/native/v2_bridge_tests.cpp` 等旧 fixture 不依赖仓库 catalog 的新 frame 字段。

### 文档

- `docs/API-v2.md`：Catalog JSON 章节更新到 `2026.12.29.1`，记录 frame/justify、三模板、严格房间规则、space-between 几何、两项行级诊断；说明历史 Python `deckhub2` 参考包/夹具冻结。
- `docs/spec/hub-runtime-csharp-v1.md`：`--catalog-file` 行改为与 native `deck_catalog_v2` 一致；§8.1 补充 legacy frame/justify 仅属于 catalog、snapshot 不新增字段、诊断与报告引用。
- 本文件 `docs/reviews/v4-legacy-rowframes-flexfill.md`。

### 未修改文件确认

本轮未改 `src/renderer-v2/Hook/deck_v4_*`、`deck_primitives_v4*`、`src/app-v3/**`、v4 tests。guest 上这些文件构建前后哈希一致（见 §4.3）。

## 4. 测试与构建证据

日志目录：`artifacts/build/legacy-flex-*.log`（及 `legacy-flex-*.json` 原始结果）。

### 4.1 Host（Windows，`.runtime\dotnet` SDK 10.0.100 / Zig C++）

| 测试/构建 | 结果 | 日志 |
|---|---|---|
| `dotnet build tests\hub-legacy-tests\... -c Release` | 0 warnings / 0 errors | `legacy-flex-build.log` |
| `hub-legacy-tests.dll` | **PASS: 2393 checks, 0 failure(s)** | `legacy-flex-tests.log` |
| `hub-host-tests`（参考） | **PASS: 1044 checks, 0 failure(s)** | `legacy-flex-hub-host-tests.log` |
| `hub-v4-tests`（参考） | **PASS: 2094 checks, 0 failure(s)** | `legacy-flex-hub-v4-tests.log` |
| Zig `v2_catalog_tests` | **PASS (1336 checks)** | `legacy-flex-v2-catalog-tests.log` |
| Zig `v2_layout_tests` | **PASS: 4291 checks, 0 failure(s)** | `legacy-flex-v2-layout-tests.log` |
| Zig `v2_snapshot_tests` | **PASS (987 checks)** | `legacy-flex-v2-snapshot-tests.log` |
| Zig `v2_outbox_tests` | **PASS (5898 checks)** | `legacy-flex-v2-outbox-tests.log` |

### 4.2 Guest VM（`C:\WCB\wcb`，MSVC BuildTools x64，C++20）

仅同步以下 legacy 文件（保留 guest 最新 v4 源/tests）：

| 文件 | 字节 | SHA-256 前缀 |
|---|---|---|
| `renderer\catalog\catalog.json` | 1386 | `10E5E97057042CA6` |
| `src\renderer-v2\deck_catalog_v2.h` | 14872 | `18B11AEC5E75DA60` |
| `src\renderer-v2\deck_catalog_v2.cpp` | 55068 | `D5CD704C12A251F5` |
| `src\renderer-v2\deck_layout_v2.h` | 19844 | `FD758E335B13491F` |
| `src\renderer-v2\deck_layout_v2.cpp` | 29236 | `84CC2677BC544C3D` |
| `src\renderer-v2\Hook\hook_tap.cpp` | 255934 | `0F8E144CCC3F1850` |
| `tests\native\v2_catalog_tests.cpp` | 129217 | `B7FB60A246C06CE6` |
| `tests\native\v2_layout_tests.cpp` | 94172 | `72A7ED8699FDCB22` |

Guest MSVC 测试（`out\legacy-flex-native-tests.log`；host `artifacts/build/legacy-flex-native-tests.log`）：

- `v2_catalog_tests`: **PASS (1336 checks)**
- `v2_layout_tests`: **PASS: 4291 checks, 0 failure(s)**
- `v2_snapshot_tests`: **PASS (987 checks)**
- `v2_outbox_tests`: **PASS (5018 checks)**（MSVC 平台条件计数）
- `ALL_LEGACY_NATIVE_TESTS_OK`

Guest v4 回归（`out\legacy-flex-v4-native-tests.log`；host `artifacts/build/legacy-flex-v4-native-tests.log`）：

- `v4_model_tests`: PASS (437 checks)
- `v4_control_tests`: PASS (512 checks)
- `v4_snapshot_tests`: PASS (314 checks)
- `v4_primitives_tests`: PASS (544 checks, 0 failures)
- `ALL_V4_NATIVE_TESTS_OK`

### 4.3 集成 Hook 构建

- 命令：guest `C:\WCB\wcb\src\renderer-v2\Hook\build_hook.bat x64`（cwd 为该目录），exit 0。
- 日志：`artifacts/build/legacy-flex-hook-build.log`（guest `out\legacy-flex-hook-build.log`）。
- 唯一警告：WinRT SDK 头 `Windows.UI.Xaml.Media.Animation.0.h(2309): warning C4002`（`GetCurrentTime` 宏），与 legacy/v4 代码无关。
- 产出：`C:\WCB\wcb\dist\wincontrolbar-hook-v2\WinControlBar.Hook.dll`
  - 字节数：**1,286,656**
  - SHA-256：**`A28FC6845CF6E39C036B0CE040FB3C90A03008BF7B877CECDE01ECDDF8CC0651`**
- Host 候选副本：`artifacts/build/WinControlBar.Hook-v5-integrated-test.dll`（未覆盖 `WinControlBar.Hook-v5-next-test.dll`；未部署到 Program Files/未重启任何进程）。
- Guest 构建后复核 v4 文件哈希保持与同步前一致：
  - `deck_v4_model.h CF440CC27FAB341E`、`deck_v4_model.cpp EC180398CDFDE75B`
  - `deck_v4_renderer.cpp CC519300861CC4AE`、`deck_v4_wait.h CEAF5148E1014A90`
  - `deck_primitives_v4.h 67D129049DB0D973`、`deck_primitives_v4.cpp 6D66FB8F39B59692`
  - `tests/native/v4_model_tests.cpp FA63283E3A7EA21C`、`tests/native/v4_primitives_tests.cpp 0E737E8DBC4262AC`

## 5. 未实机/剩余事项

- **未做真实 GUI/桌面视觉验证**：按任务约束未使用 GUI/桌面/重启；以下仅由代码审查 + 纯 planner/Hook 编译保证，尚需在真实 Control Center 中目视确认：
  - `inline-slider`/`flex-left`/`flex-fill` 固定 42 DIP 行高与子项垂直居中；
  - flex-fill n=1 居中、n>1 首末贴边、中间均分空白，透明间隔实际渲染且无 8 DIP 额外间隔；
  - 窗口宽度变化触发 remount 后新几何正确、无 L1Grid 行错位/残留；
  - 离线行整体 0.5 透明度与子控件禁用态、slider 拖拽/键盘提交、按钮 click 事件在真实 XAML 中的行为。
- **未做 Hub 进程级 GUI/部署 E2E**：C# `LegacyCatalog`/HTTP/bridge 仅在测试进程内验证；未将新 `catalog.json` 部署到 `%ProgramFiles%\WinControlBar\renderer\` 并启动真实 Hub/Hook 连接。
- 集成 DLL 仅为候选构建物，未替换任何运行中安装或已有测试候选。
- 历史 Python `deckhub2` 包及其 `tests/test_v2_hub.py` 等仍按旧 draft-2 夹具（`2026.12.26.2`，无 frame）自洽运行，未在本次 native legacy 范围更新；仓库 `catalog.json` 已改为新 schema，Python 参考 Hub 不能直接加载该文件（详见 `docs/API-v2.md` 说明）。native 生产路径（C++/C#）不受影响。
- Host `artifacts/build/legacy-flex-*.exe/.pdb` 为验证生成的临时二进制，不提交；保留日志/JSON 证据。
