# WinControlDeck v4 发布包（快速开始）

本目录是可校验的 WinControlDeck v4 发布包。包含：

- `app/`：self-contained x64 App、v4 Hook、legacy v2 catalog 与 Windows App SDK 自包含依赖；
- `hub/deckhub2/`：本地 Hub（同时提供 legacy `/v2/*` 与 v4 `/v4/*` 回环 HTTP 路由）；
- `sdk-v4/wcb/v4/`：`wcb.v4` Provider SDK（纯标准库）；
- `examples/v4_demo/`：v4 示例 Provider；
- `resources/renderer/catalog.json`：Hub/App 使用的 legacy v2 catalog；
- `run_hub_v4.py`、`run_v4_demo.py`：从包内直接启动 Hub 与示例的入口；
- `RELEASE-MANIFEST.json`、`SHA256SUMS.txt`、`KNOWN-LIMITATIONS.md`。

完整发布说明与检查清单见仓库 `docs/RELEASE-v4.md`、`docs/RELEASE-CHECKLIST-v4.md`。

## 1. 安装或升级（替换部署）

1. 完全退出 WinControlBar、ShellHost、旧 Hub 与旧 Provider（在托盘退出，不只是关闭窗口）。
2. 将当前安装目录（默认 `C:\Program Files\WinControlBar`）复制到安装目录之外的备份目录，并记录 `WinControlBar.exe`、`WinControlBar.dll`、`WinControlBar.Hook.dll`、`renderer\catalog.json` 的 SHA-256。
3. 将本包 `app\` 下的全部内容复制到安装目录，覆盖同名文件。不要把 `hub\`、`sdk-v4\`、`examples\`、`resources\` 复制进安装目录。
4. 核对安装目录中 `WinControlBar.Hook.dll` 的 SHA-256 等于 `RELEASE-MANIFEST.json` 的 `hook.sha256`；`renderer\catalog.json` 应与 `resources\renderer\catalog.json` 一致。
5. 启动 `WinControlBar.exe`。MCP 默认关闭；需要时到“连接 Agent”页手动开启，初始权限为只读。

## 2. 启动 Hub 与示例 Provider

状态目录默认沿用 `%LOCALAPPDATA%\WinControlBarDeck\v2`（同一目录不要同时运行多个 Hub）。在新终端中：

```powershell
python run_hub_v4.py
# 或指定独立状态目录：
python run_hub_v4.py --state-dir "%LOCALAPPDATA%\WinControlBarDeck\v2"
```

看到 `WCB-HUB2-READY ... port=...` 即已启动。`run_hub_v4.py` 默认把 `--catalog-file` 指向包内 `resources\renderer\catalog.json`。再开一个终端：

```powershell
python run_v4_demo.py --duration 30
```

其他 Provider 可将 `sdk-v4` 加入 `PYTHONPATH` 后使用 `import wcb.v4`；说明见 `sdk-v4\wcb\v4\README.md`。

## 3. 数据目录与升级保留

- App 配置：`%LOCALAPPDATA%\WinControlBar\config.json`（及 `.bak`、`discovered_tiles.json`、`hook.log`、`app-startup-error.log`）
- MCP 凭据（DPAPI 保护）：`%LOCALAPPDATA%\WinControlBar\v3\mcp-secret.json`
- 声明式草稿：`%LOCALAPPDATA%\WinControlBarDeck\control-group-drafts-v4`
- Hub 状态与发现：`%LOCALAPPDATA%\WinControlBarDeck\v2`（`hub.json`、`bridge.json`、`hub.log`、`hub.lock`；含本机凭据，不要外发）
- 旧 M2 数据不读取、不迁移、不删除。

升级只替换安装目录文件，不删除上述用户数据；升级后 MCP 不会自动开启。

## 4. 回滚

1. 退出 App、Hub 与 Provider。
2. 将备份的安装目录内容复制回安装目录（至少恢复 `WinControlBar.exe`、`WinControlBar.dll`、`WinControlBar.Hook.dll`、`WinControlBar.deps.json`、`WinControlBar.runtimeconfig.json`、`renderer\catalog.json` 及备份时的其他文件）。
3. 重启 App。回滚不会自动开启 MCP 或监听端口；若回滚到旧版，旧实验入口可能重新出现，请按仓库发布说明评估。

## 5. 安全边界摘要

- MCP 默认关闭；开启后默认只读（3 个 `wcb_*` 工具）。显式开启“允许 Agent 写入待审草稿”后只增加 `control_group_draft_*` 草稿工具，没有批准、安装、运行、停止或设备控制工具；关闭或重启回到只读/关闭。
- v4 Hook 只读取 `hub.json` 的 `readToken` 与 `bridge.json` 的 `bridgeToken`，不读取也不发送 Provider 写令牌。
- Draft 只写声明式草稿（内置模板槽位与有限原语属性），不执行代码、不加载 XAML/脚本、不绑定设备。
- 不宣称隔离同用户恶意进程；Provider 是外部代码，按普通用户权限运行。
