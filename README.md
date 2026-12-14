<div align="center">
  <h1>baibaiwin</h1>
  <p>用热键隐藏和找回窗口，并在一个面板里管理置顶、透明度和多屏位置。</p>
  <p>简体中文 · <a href="docs/README.en.md">English</a> · <a href="docs/README.ru.md">Русский</a></p>
  <p><a href="https://github.com/change12321/baibaiwin/releases/latest">下载 Windows x64 版</a> · <a href="docs/使用说明.md">使用说明</a> · <a href="CHANGELOG.md">版本记录</a></p>
</div>

![baibaiwin的隐藏列表界面](docs/images/hidewindowpro.png)

## 项目来源

baibaiwin参考了 Bantam Bit Software 的 **Hide Window Plus**，沿用了右键关闭按钮隐藏窗口、快捷键和分组隐藏等交互思路，并在此基础上加入置顶描边、透明度调节和窗口恢复。此仓库提供的是baibaiwin的 C#／WPF 实现。

项目使用 AI 编写与迭代，并在 Windows 上进行了构建和实际运行验证。

[Hide Window Plus 的产品资料](https://www.afterdawn.com/software/desktop/misc_desktop_tools/hide-window-plus.cfm)

## 下载与运行

从 [Releases](https://github.com/change12321/baibaiwin/releases/latest) 下载 `baibaiwin.exe`，双击即可运行。发布包为 Windows x64 自包含版本，已在 Windows 11 x64 实测，无需单独安装 .NET 运行时。EXE 目前没有数字签名，随包 .NET 组件的许可和声明见 [第三方组件说明](docs/third-party/dotnet)。

第一次使用可以右键点击目标窗口标题栏的关闭按钮，再从baibaiwin的「隐藏列表」恢复它。全局热键默认留空，按需要在「设置」中绑定。新建分组仍会尝试分配 `Alt+1`、`Alt+2` 等热键。

## 切换语言

在「设置 → 界面语言」选择 **简体中文、English 或 Русский**。切换即时生效，重启后沿用上次选项。

## 功能

| 功能 | 使用方式 |
| --- | --- |
| 隐藏和恢复 | 单窗隐藏、恢复最近窗口或全部显示。也可按应用分组，或用一个场景切换多个分组。 |
| 窗口调节 | 置顶可加描边，透明度可在界面内设置或用热键配合滚轮，支持把窗口移到下一块屏幕。 |
| 参考层 | 将窗口置顶并设为半透明，鼠标可直接操作下层窗口。再次使用热键或从托盘退出参考层。 |
| 交互和维护 | 支持窗口吸附、自定义托盘菜单、便携模式、配置备份及缓存清理。 |
| 托盘常驻 | 可将关闭按钮设为收进托盘。再次打开 EXE 可唤回原窗口。支持自启动和静默启动。 |
| 配置管理 | JSON 导入前预览改动，导入后可以撤销。设置页可检查启动项路径和参数。 |
| 恢复保护 | 窗口无响应时保留恢复记录。置顶和透明度可分别还原，普通关闭会让目标应用自行提示保存。 |

## 数据保存

默认情况下，配置和恢复记录保存在当前用户的 `%APPDATA%\隐窗助手` 下。导出的 JSON 用于迁移设置，包含分组、场景、热键和已配置的程序路径。当前隐藏窗口和窗口调节记录保存在本机。

点击左下角版本号或「设置 → 常规 → 关于与更新」可查看项目主页、反馈问题和检查更新。仅在手动检查时向 GitHub 查询最新正式版，不自动下载或安装。[网络说明](docs/使用说明.md#网络观察)

![关于与更新](docs/images/about.png)

## 从源码构建

需要 Windows x64 和 .NET 11 SDK。

```powershell
cd src/HideWindowPro
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:RuntimeFrameworkVersion=11.0.1
```

成品在 `src/HideWindowPro/bin/Release/net11.0-windows/win-x64/publish/baibaiwin.exe`。自包含发布可能需要还原微软运行时包，离线发布前应先缓存所需包。v1.4.0 内置 .NET 11.0.1。首次启动会解压 WPF 运行时到临时目录。

遇到问题可提交 [Issue](https://github.com/change12321/baibaiwin/issues)。请附上 Windows 版本、复现步骤和对应热键，分享日志前请检查是否包含私人窗口标题或路径。
