# App C# P2/P3：模板固定 frame 与已部署 Provider 大组

范围：仅 App 侧 C#（`V4ReadOnlyRenderer`、`ControlPreviewModel`、`DeployedProviderGroupModel`、`SliderAreaPage.xaml.cs`）及对应 App tests；未改 Hook/Hub/legacy v2、未改 About、未提交 git。

## P2 模板 frame 高度与垂直居中

- `V4ReadOnlyRenderer` 的模板根改为固定 `Height`（不再是仅 `MinHeight`），高度来自 `ControlPreviewTemplates` 的纯常量/元数据（`TemplateFrameHeight`）：
  - `v4.slider_row` / `v4.slider_with_state`：42 DIP
  - `v4.info_row`：60 DIP
  - `v4.action_tile` / `v4.split_tile`：48 DIP
- 模板根保持 `VerticalAlignment=Center`，槽位子元素沿用各自垂直居中策略；`info_row` 保留 `maxLines`（1..3）多行文本，整体居中在 60 DIP 内。
- 保留控件固有尺寸（state/info 行内按钮 36 DIP、tile 按钮 128/144×48、trailing 32×32、slider 轨道/thumb 等）、只读静态元素、spacer 宽度/星列、主题资源刷新（无 Brush 静态缓存）与文本截断策略；surface 358/17/324 与 tile 300 宽度不变。
- 草稿预览与已部署预览仍共用 `BuildPreviewEntry`/同一套模板绘制；高度只是渲染常量，未写入 draft envelope 或 snapshot 数据（测试校验 `SerializeDraftGroupForValidation`/`WriteProps` 不含 Height）。
- 未实现未来 Canvas 模板，仅保留当前闭集模板扩展边界。

## P3 已部署区按 Provider 大组

- 新增纯 helper `DeployedProviderGroupModel.cs`：
  - `DeployedProviderGrouping.FromLive(live, activeDeployments)`：按 live provider 顺序（Order、Title）建立 Provider 大组；每个大组内保持 group 顺序并映射 `ControlPreviewEntry`；每个 Provider 仅通过 `DeploymentManagement.FindForProvider` 绑定一个 active deployment。
  - `ActiveDeploymentsByProvider(records)`：按 `Blueprint.Provider` 聚合 active deployment（排除 retired/null），provider order 保持现有排序；同一 deployment 可含多 group，blueprint 内 group 顺序保持。
- `SliderAreaPage.RenderV4Live` 改为渲染 Provider 大组：
  - 每个大组由 `V4ReadOnlyRenderer.BuildProviderGroup` 输出外层主题容器（Layer 背景/卡片描边、圆角、内边距与 12 间距）；Provider 在线行只在头部出现一次，样式复用原 `BuildProviderLine`。
  - 每组标签卡仍使用原 `BuildPreviewEntry`，卡片头部保留组标题为主（16 SemiBold）、ID 弱化（11.5 次要色）、短徽标；published 卡片内部不再重复 Provider 在线行。
  - 每 Provider 的“回滚…/停用…”在 Provider 大组头部右侧只创建一次；`BuildDeploymentActions(deployment)` 仍按 `providerGroup.Deployment.DeploymentId` 绑定 `BeginRollbackAsync/BeginRetireAsync`，不会因多 group 重复或丢失。
  - 不同 Provider 大组之间插入 `V4ReadOnlyRenderer.BuildProviderDivider()`（1 DIP，`DividerStrokeColorDefaultBrush` 主题资源，缺失时回退 Card/Control 描边资源），仅在 `i > 0` 时插入：单一 Provider 无顶部/底部/尾线，多 Provider 恰好 N-1 条分割线。
  - 空 Provider（0 groups）仍进入 Provider 大组，头部一次状态行 + 本地化 `cg_group_empty` 空卡。
  - 旧/无管理能力 Hub：`_deploymentsListOk=false` 时 deployments 传空表，live 预览与大组仍显示、管理动作隐藏；`RerenderDeployedForDeployments`、`_deploymentsListOk` 逻辑及 O1 清提示、回滚当前版、停用空态流程未改。
- 预览区（待审草稿）保持逐卡平铺、不按 Provider 聚合，批准按钮规则不变。

## 测试更新与新增断言

- `tests/app-v4-live`：
  - 更新几何断言到 42/42/60/48/48 固定 Height 与垂直居中；新增模型常量/`TemplateFrameHeight`/不序列化断言。
  - 新增 `deployed.provider_groups_order_and_actions`：单/多 Provider 排序与分组、单 Provider 动作一次、回滚/停用绑定各自 deploymentId、多 group deployment 保留 blueprint 顺序、空 Provider、旧 Hub 无动作仍显示 live 组、split 顺序、分隔线仅大组间。
- `tests/app-v4-deploy`：
  - 更新管理动作/旧 Hub 断言到 Provider 大组路径。
  - 新增 `ui.deployed_provider_groups_single_multi_actions`：单 Provider 两组合并、多 Provider 各自 deploymentId、active deployment 多 group 顺序、provider line/动作只一次、分隔线数量与无尾线、主题资源、空态。
- `tests/app-v4-l10n` 未改源码，复用现有 2060 项检查通过。

## 本机验证记录

环境：`.runtime\dotnet\dotnet.exe`（host .NET，无 VM）。

| 命令 | 结果 |
| --- | --- |
| `app-v4-live` | 21 passed / 0 failed |
| `app-v4-deploy` | 21 passed / 0 failed |
| `app-v4-l10n` | 2060/2060 checks passed |
| `app-v4-lifecycle` | 370/370 checks passed |
| `app-v4-draft` | 64 passed / 0 failed |
| `app-v4-client` | 18 passed / 0 failed |
| `app-v3-mcp` | 55/55 + 231/231 checks passed |
| `dotnet build src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore` | 0 warnings / 0 errors |

日志：`artifacts/build/app-next-{live,deploy,l10n,lifecycle,draft,client,mcp}.log`、`artifacts/build/app-next-build-x64.log`。

## 风险与未实机项

- 未在 VM/真实 WinUI 窗口截图验收：42/42/60/48/48 的实际像素渲染、Light/Dark 下 Provider 外层容器/分割线对比度、不同 DPI 与窄窗口下 358 预览 surface + 卡片/CardPadding + Provider 容器内边距是否出现横向裁切，需 lead 统一 VM 验证。
- `info_row` 60 DIP 内 3 行文本在特定字体回退/缩放下是否裁剪，需实机观察；结构与 maxLines 策略保持原契约。
- 空 Provider 的视觉（头部在线行 + 空卡）与旧版单卡差异需实机确认。
- 未改动 `HubControlClient.cs`、`ApprovedDeploymentComposer.cs`、Hub/Hook/legacy v2 及 About（保持空白）。
