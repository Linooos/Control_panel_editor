# P5：退役冻结 M2 控件运行时源码

日期：2026-12-28（+08:00）

范围：仅清理 `src/app-v3` 中已冻结的 M2 源码/配置与其专属文案，补充 ADR 与验证记录；未使用 VM、未 git commit、未修改 About 页面、未引入任何外部项目信息。

## 1. 结论

已从当前工作树删除 17 个冻结 M2 文件（3,228 行、139,574 字节），普通控件布局 `src/app-v3/Controls/WrapPanel.cs` 保留。`WinControlBar.App.csproj` 中仅为旧页面保留的 `Page Remove`/`Compile Remove` 项已移除，`Loc.cs` 中仅被旧 M2 页面/旧导航使用的 23 对键已删除。当前活动 `src/` 对已删除类型、页面、SDK 与 launcher 无编译或运行引用；App Release x64 构建与指定自动化测试通过。

## 2. 删除清单

### 2.1 源码与资产（17 个文件）

| 文件 | 字节 | 行数 |
|---|---:|---:|
| `src/app-v3/Views/CustomControlsPage.xaml` | 2,401 | 35 |
| `src/app-v3/Views/CustomControlsPage.xaml.cs` | 10,274 | 221 |
| `src/app-v3/Controls/ControlInstaller.cs` | 13,045 | 265 |
| `src/app-v3/Controls/ControlRuntimeProbe.cs` | 6,366 | 121 |
| `src/app-v3/Controls/CustomControlRuntimeService.cs` | 11,158 | 248 |
| `src/app-v3/Controls/CustomControlStore.cs` | 24,503 | 486 |
| `src/app-v3/Controls/ManagedControlRuntime.cs` | 18,527 | 349 |
| `src/app-v3/controls-launcher.py` | 1,512 | 41 |
| `src/app-v3/controls-sdk/manifest.json` | 91 | 6 |
| `src/app-v3/controls-sdk/wcb/__init__.py` | 262 | 7 |
| `src/app-v3/controls-sdk/wcb/client.py` | 12,658 | 321 |
| `src/app-v3/controls-sdk/wcb/errors.py` | 596 | 23 |
| `src/app-v3/controls-sdk/wcb/models.py` | 983 | 40 |
| `src/app-v3/controls-sdk/wcb/v2/__init__.py` | 386 | 19 |
| `src/app-v3/controls-sdk/wcb/v2/client.py` | 26,248 | 720 |
| `src/app-v3/controls-sdk/wcb/v2/errors.py` | 1,509 | 49 |
| `src/app-v3/controls-sdk/wcb/v2/models.py` | 9,055 | 277 |
| **合计** | **139,574** | **3,228** |

`src/app-v3/controls-sdk/` 删除后无残留空目录。目录中只读 Python 文件与 `controls-launcher.py` 不再在仓库工作树中存在；历史提交仍可追溯。

### 2.2 工程与文案清理

- `src/app-v3/WinControlBar.App.csproj`：删除“Frozen M2 experimental page...”注释及其 `Page Remove="Views\CustomControlsPage.xaml"` / `Compile Remove="Views\CustomControlsPage.xaml.cs"` ItemGroup。csproj 不再包含任何 `CustomControlsPage`、旧 `Controls\*`、`controls-sdk` 或 `controls-launcher.py` 配置。
- `src/app-v3/Services/Loc.cs`：删除仅被旧 M2 页面/导航/运行时使用的 23 个键（中英各一份，共 46 条）：`nav_customcontrols`、`controls_title`、`controls_desc`、`controls_warning`、`controls_elevated_title`、`controls_elevated_msg`、`controls_runtime_title`、`controls_select_runtime`、`controls_runtime_none`、`controls_drafts_title`、`controls_drafts_empty`、`controls_installed_title`、`controls_installed_empty`、`controls_approve`、`controls_start`、`controls_stop`、`controls_uninstall`、`controls_error_title`、`controls_error_prefix`、`controls_state_never_started`、`controls_process_summary`、`controls_process_live`、`controls_logs_untrusted`。中英键集仍一一对应。
- 未发现 `mcp_legacy_*` 键（活动 `src/tests` 检索为 0），因此无该类删除；未删除含义不明或仍可能由其他页面/测试使用的键。

## 3. 引用扫描

主要扫描命令（日志见 [p5-ref-scan.log](../../artifacts/build/p5-ref-scan.log)）：

```powershell
git grep -n -E 'CustomControlStore|CustomControlRuntimeService|ControlRuntimeProbe|ManagedControlRuntime|ControlInstaller|CustomControlsPage|controls-sdk|controls-launcher|controls_launcher' -- src
git grep -n -E 'CustomControlStore|CustomControlRuntimeService|ControlRuntimeProbe|ManagedControlRuntime|ControlInstaller|CustomControlsPage|controls-sdk|controls-launcher|controls_launcher' -- tests scripts
git grep -n -E 'nav_customcontrols|controls_title|controls_desc|controls_runtime|controls_drafts|controls_installed|controls_approve|controls_start|controls_stop|controls_uninstall|controls_error|controls_state|controls_process|controls_logs' -- src tests
```

- 活动 `src/`：上述已删除类型/页面/目录/launcher 命中 **0**；已删除旧文案键命中 **0**。
- `tests/` 与 `scripts/`：命中 2 处，均为预期的“不得存在”约束文本，不是编译/运行引用：
  - `tests/app-v3-mcp/Program.cs` 的静态断言字符串 “runtime never references M2 CustomControlStore/authoring/runs.json...”。
  - `scripts/verify-release.ps1` 的 `$forbiddenLeafPatterns` 禁止 leaf 规则（含 `^controls-launcher\.py$`）。
- 活动测试工程 csproj 逐一核对（`app-v3-mcp`、`app-v4-model`、`app-v4-client`、`app-v4-draft`、`app-v4-l10n`、`app-v4-live`）：均未编译旧 `Controls` 运行时、旧页面、SDK 或 launcher。
- 构建产物 `src/app-v3/bin/x64/Release/net10.0-windows10.0.22621.0/win-x64/WinControlBar.dll`（892,928 字节）ASCII 字符串扫描：`CustomControlStore`、`CustomControlRuntimeService`、`ControlRuntimeProbe`、`ManagedControlRuntime`、`ControlInstaller`、`CustomControlsPage`、`controls-launcher.py` 均不存在。旧 `bin` 中残留的空目录 `controls/sdk/wcb/v2` 已移除，当前构建输出无 `controls` 目录。
- `docs/` 中 `PLAN-v4.md`、`TEST-REPORT-v3.md`、历史评审等仍提及旧名称，属于保留的历史记录/计划沿革，不是活动引用；本次只对 `PLAN-v4.md` 的资产表状态做最小更新。

## 4. 保留与未改项

- `src/app-v3/Controls/WrapPanel.cs`：保留；Overview 与 `V4ReadOnlyRenderer` 仍使用该 v4 布局控件。
- v4 正常路径未改语义：`View` 的 v4 只读渲染/实时视图/草稿预览、`Drafting/ControlGroupDraftStore.cs`、`Services/V4HubClient.cs`、`Validation/ControlV4Validator.cs`、`Mcp/*`、`App.xaml.cs` 等。
- `App.xaml.cs`、`McpRuntimeService.cs`、`V2McpBackend.cs` 均未被修改，也不存在对已删除 M2 类型/页面的编译引用。
- `McpProtocol.cs` 的工具面语义、只读默认、Draft 显式升档、独立 v4 草稿根、`V4HubClient` 均未改动。
- About 页面 `Views/AboutPage.xaml` / `.xaml.cs` 未触碰，保持空白根 Grid。
- 发布脚本未改；`scripts/verify-release.ps1` 继续排除旧 controls 目录与 launcher 文件。
- `docs/TEST-REPORT-v3.md` 及既有 v4 历史记录保留；新决策见 [ADR 0006](../adr/0006-retire-frozen-m2-python-controls.md)。

## 5. 实跑验证

以下 C# 测试均使用 `.runtime\dotnet\dotnet.exe run --project <工程> -c Release --no-restore`：

| 测试 | 命令工程 | 结果 | 日志 |
|---|---|---|---|
| `app-v4-live` | `tests\app-v4-live\AppV4LiveTests.csproj` | **13 passed, 0 failed, 13 total** | [p5-tests-app-v4-live.log](../../artifacts/build/p5-tests-app-v4-live.log) |
| `app-v4-draft` | `tests\app-v4-draft\ControlGroupDraftStoreTests.csproj` | 最终 **63 passed, 0 failed, 63 total**（见下方波动说明） | [p5-tests-app-v4-draft.log](../../artifacts/build/p5-tests-app-v4-draft.log) |
| `app-v4-client` | `tests\app-v4-client\AppV4ClientTests.csproj` | **18 passed, 0 failed, 18 total** | [p5-tests-app-v4-client.log](../../artifacts/build/p5-tests-app-v4-client.log) |
| `app-v4-l10n` | `tests\app-v4-l10n\AppV4L10nTests.csproj` | **1377/1377 checks passed** | [p5-tests-app-v4-l10n.log](../../artifacts/build/p5-tests-app-v4-l10n.log) |
| `app-v3-mcp` | `tests\app-v3-mcp\McpTests.csproj` | **55/55 + 231/231 checks passed** | [p5-tests-app-v3-mcp.log](../../artifacts/build/p5-tests-app-v3-mcp.log) |
| `app-v3-config` | `tests\app-v3-config\ConfigDurabilityTests.csproj` | **29/29 checks passed** | [p5-tests-app-v3-config.log](../../artifacts/build/p5-tests-app-v3-config.log) |
| `app-v4-model` | `tests\app-v4-model\ControlV4ModelTests.csproj` | **130 passed, 0 failed, 130 total** | [p5-tests-app-v4-model.log](../../artifacts/build/p5-tests-app-v4-model.log) |

附加回归（未改 Python 代码，仅确认兼容基线）：

- legacy v2：`python -m unittest tests.test_v2_hub tests.test_v2_sdk tests.test_v2_app_projection` → **Ran 71 tests, OK**，[p5-tests-legacy-v2.log](../../artifacts/build/p5-tests-legacy-v2.log)。
- v4 Python：`python -m unittest discover -s tests -p "test_v4*.py"` → **Ran 83 tests, OK**，[p5-tests-v4-python.log](../../artifacts/build/p5-tests-v4-python.log)。

App 构建：

```powershell
.runtime\dotnet\dotnet.exe build src\app-v3\WinControlBar.App.csproj -c Release -p:Platform=x64 --no-restore --no-incremental
```

- 结果：**已成功生成，0 个警告，0 个错误**；[p5-build-app-release-x64.log](../../artifacts/build/p5-build-app-release-x64.log)。
- `app-v4-l10n` 上一轮记录为 1423/1423；本次删除 23 个仅旧 M2 使用的英文键，每键少 2 项检查（共 46 项），当前为 **1377/1377**（中英键集一致性与 MCP/cg 关键文案断言仍通过）。

### 5.1 `app-v4-draft` 瞬时失败说明

- 首次整套运行时 `62 passed, 1 failed, 63 total`，失败项为既有 `concurrency.multiprocess_readers_never_observe_partial_update`，读进程 `errors=1 first=store_io_error`；[p5-tests-app-v4-draft-initial-fail.log](../../artifacts/build/p5-tests-app-v4-draft-initial-fail.log)。
- 紧接着单独复跑一次仍为 `62/63`，同一测试写进程 `errors=1 first=store_io_error`；[p5-tests-app-v4-draft-rerun1-fail.log](../../artifacts/build/p5-tests-app-v4-draft-rerun1-fail.log)。
- 随后连续复跑三次均为 **63/63**（最终一次日志保留为 [p5-tests-app-v4-draft.log](../../artifacts/build/p5-tests-app-v4-draft.log)）。
- 本轮未改动 `ControlGroupDraftStore.cs` 或该测试，且两处失败均为瞬时 `store_io_error`；未作“已修复”结论，列入残余风险，供 lead 另行判断是否排查多进程锁竞争下的瞬时 `store_io_error` 归类/重试。

## 6. 残余风险与限制

1. **旧数据仍在用户机器上**：本 ADR 决策是不读取、不迁移、不静默删除旧 M2 的 `authoring`/已安装控件/`runs.json` 数据；升级后这些目录既不会被 App 使用，也不会被自动清理。
2. **历史文档仍含旧名称**：`docs/TEST-REPORT-v3.md`、`docs/reviews/v4-architecture.md`、`docs/reviews/v4-security-qa.md` 等历史文档继续记录旧架构/旧缺陷与“不得引用”的验收条件，不应作为当前实施入口；`PLAN-v4.md` 已做最小资产表状态更新。
3. **负向断言/发布禁用规则仍含旧字样**：`tests/app-v3-mcp/Program.cs` 的负向静态断言与 `scripts/verify-release.ps1` 的禁止 leaf 规则需要保留关键字以阻止回归，不属于运行引用。
4. **未重新发布/未做真机 E2E**：本轮仅按要求运行 App Release x64 构建与自动化测试，未生成发布包、未运行 VM UI 截图或 UIA；发布脚本未修改且此前发布验证已覆盖旧 controls 排除，最终发布前仍应由 lead 在 settled tree 复跑发布校验。
5. **既有并发测试偶发失败**：`app-v4-draft` 的多进程读写竞争本次出现 2 次瞬时 `store_io_error` 后连续 3 次通过；与本轮删除的 M2 文件无调用关系，但需作为既有草稿存储/测试稳定性问题继续观察或另案处理。线索：失败只出现在多进程争用锁的阶段，可能与锁文件瞬时共享/删除状态被直接归为 `store_io_error` 而非重试有关；本轮未验证、未修改 Draft store。
6. **共享工作树并行改动**：验证期间观察到并行 agent 修改 `src/renderer-v2/Hook/hook_tap.cpp` 并新增 `deck_custom_tile_theme.h` 等，非本任务改动；本任务未触碰 Hook/C++，App 测试与构建不编译该 C++ 文件，最终集成/发布前建议 lead 在 settled tree 复跑。
