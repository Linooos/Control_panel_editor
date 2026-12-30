# WinControlBar

<p align="center">
  <img src="docs/assets/wincontrolbar-logo.png" width="320" alt="WinControlBar" />
</p>

WinControlBar 是面向 Windows 11 的控制中心个性化与扩展工具。它在保留 Windows 原生控制中心操作方式和触控体验的前提下，让你把控制中心改成更符合自己习惯的样子，也可以把常用的设备或服务控制集中到这里。

## 它能做什么

- **精简控制中心**：隐藏不常用的系统卡片和快捷操作，减少冗余和空白，让常用功能更顺手。
- **添加快捷操作**：把自己常用的动作放进控制中心，例如截屏或其它日常操作。
- **扩展控件组**：通过第三方设备或服务提供的控件，把滑条、开关、按钮等直接放进控制中心；在应用里查看预览、批准和部署，也可以回滚到旧版本或停用不再需要的控件。经你批准的 Provider 后端由后台服务自动启动，异常退出时有限重试；重试耗尽后只隐藏该来源的控件，其它来源不受影响，可在应用里查看状态并重试。
- **连接本机 Agent**：允许本机 AI Agent 读取控件状态，或在授权后提交待审核的控件草稿，并为新功能编写配套的 Provider 后端和提交启动地址；草稿、地址与自动启动都必须经你确认，是否部署始终由你决定。
- **界面与主题**：跟随系统浅色/深色主题，提供中文和英文界面。

## 怎么用

1. 打开 **WinControlBar**。第一次使用时，在“总览与预览”里开启接管，并点击“启动后台服务”。
2. 在 **系统卡片** 中挑选想在控制中心保留或隐藏的内容。
3. 在 **自定义按钮** 中添加常用的快捷操作。
4. 在 **控件组** 中查看控件预览和已部署的控件。已部署内容按来源分组；审核通过的控件可以合并、更新、回滚或停用。审批时会展示后端程序位置（推荐位置或自定义位置），部署后可在来源标题旁查看运行状态，启动失败时可点“重试”。
5. 需要连接本机 Agent 时，进入 **连接 Agent**。Agent 和草稿功能只在应用打开时可用。
6. 在 **设置** 中切换语言、控制后台服务的登录自启，以及手动检查软件更新。

关闭应用窗口后，App 会退出，但已部署的控件和后台服务会继续运行；下次打开应用即可继续管理。按 `Win + A` 打开 Windows 控制中心即可使用已接管或部署的内容。

## 界面截图

![总览与预览](docs/assets/screenshots/app-overview-zh.png)
![控件组](docs/assets/screenshots/app-controls-zh.png)
![效果](docs/assets/screenshots/control-center-zh.png)

## 安装与卸载

- 支持 **Windows 11 x64**。
- 运行 `WinControlBar-Setup-x64.msi`，按安装向导确认管理员权限并完成安装；也可以从开始菜单的 **WinControlBar** 启动。
- 需要卸载时，在 Windows 的 **设置 → 应用 → 已安装的应用** 中卸载 **WinControlBar**。程序文件、开始菜单快捷方式和登录自启会被清理，草稿、部署记录和配置等个人数据默认保留。
- 如果你以前手动复制过旧版本，建议先退出旧程序并删除旧安装目录，再安装新的安装包。
- 已安装的版本可在 App 的 **设置 → 软件更新** 手动检查 GitHub Releases 上的正式版本。下载并校验安装包后，还需再次确认才会退出 App 并启动安装；安装过程可能请求管理员权限。

## 从源代码编译

需要准备：

- Windows 11 x64；
- Visual Studio 2022 生成工具，包含 C++ 桌面开发工具和 Windows SDK；
- .NET 10 SDK；
- Python 3（仅用于可选的冒烟测试）；
- 首次还原依赖时需要网络。

在仓库根目录运行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File scripts\build-installer.ps1
```

完成后会得到 `dist\WinControlBar-Setup-x64.msi` 和对应的 `.sha256` 校验文件。更详细的构建选项、验证和开发维护说明见 [AGENTS.md](AGENTS.md)。

## 参阅

- 源码仓库：[Linooos/Control_panel_editor](https://github.com/Linooos/Control_panel_editor)
- 应用内“关于”页：可查看版本、仓库链接、许可信息和相关链接
- 开源协议：[GNU General Public License v3.0（GPLv3）](LICENSE)
- 作者：Linooos
