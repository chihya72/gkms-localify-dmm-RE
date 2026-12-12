# Gakumas Localify RE

学园偶像大师 DMM 版插件框架。按 **Ctrl+U** 打开独立的插件管理窗口，安装、配置和更新插件。

[下载框架](https://github.com/chihya72/gkms-localify-dmm-RE/releases/latest) · [官方插件库](https://github.com/chihya72/gkms-localify-dmm-RE-official-plugins) · [插件开发入门](PLUGIN_GETTING_STARTED.md)

本仓库发布框架和 SDK。插件通过各自的订阅源独立安装、更新和发布，不随框架 Release 打包，也不要求使用相同版本号。

当前源码版本为框架／SDK **2.0.8**，插件 API 等级仍为 2。

## 安装

1. 准备 Windows x64、DX11 和 [.NET x64 Runtime](https://dotnet.microsoft.com/download/dotnet)（6 或更新版本）。
2. 关闭游戏，解压 Release 中的 `Gkms-RE-*-win-x64.zip`，将 `version.dll` 和 `gakumas-local` 放到 `gakumas.exe` 同级目录。升级时保留已有配置和插件资源；旧 BepInEx 入口 `winhttp.dll` 需先停用。
3. 自行启动游戏，按 **Ctrl+U**，在「插件库」安装需要的插件，再到「已安装」启用。插件默认停用，状态为「待重启」的更改在下次启动生效。

从旧版升级时，可在游戏关闭后删除 `gakumas-local\re` 下遗留的 `Gkms.Manager.exe`、`Gkms.Manager.dll`、`Gkms.Manager.deps.json` 和 `Gkms.Manager.runtimeconfig.json`；管理窗口由游戏进程内的框架创建，无需另开管理器程序。

框架内置字体、面板和日志，无需另外安装插件。插件的功能说明、参数和资源下载方式见对应插件的文档。

在游戏或管理窗口中按 **Ctrl+U** 可切换窗口。拖动系统边框、最大化或还原时，ImGui 主面板始终铺满客户区。窗口大小独立于游戏分辨率和横竖屏。关闭管理窗口会隐藏它并保留本次会话的编辑状态，最小化和隐藏期间暂停绘制。游戏暂停更新时，应用配置和重载资源仍需等待 Unity 恢复更新。

如果启动时无法读取 `profile.json`，框架保留原文件，本次启动暂不启用可选插件。修复文件后使用「重载配置」。订阅配置读取失败时，可在「订阅源」中修复文件后重试。

通用「插件配置」页使用「卸载插件」右侧的「保存配置」，一次保存普通参数与资源设置。能运行中应用的参数立即生效，只在启动时使用的参数保存后显示「待重启」；同一次保存可分别处理两类参数。详情只显示插件热启停和资源热重载能力，底层参数更新接口继续保留。

## 插件安装与订阅

新安装已内置官方订阅源，打开「插件库」即可浏览。官方插件列表、订阅地址及插件更新说明统一维护在[官方插件库](https://github.com/chihya72/gkms-localify-dmm-RE-official-plugins#订阅安装)。

可在「订阅源」添加第三方来源或恢复默认官方源，也可安装本地插件 ZIP。在线来源使用 HTTPS；本机测试支持 localhost HTTP。框架会自动迁移旧的默认订阅地址，保留自定义来源、停用状态和已安装插件的来源归属。

从 2.0.8 起，管理器会读取插件声明的最低框架版本，不兼容的版本无法安装或更新。本地安装和加载时也会检查插件清单。官方默认地址自动迁移到 `pluginmaster-v2.json`。旧客户端继续使用原地址获取兼容版本。

「插件库」和「已安装」支持用空格组合关键词。例如输入「回忆卡 培育」可同时匹配名称和标签，名称或 ID 命中优先。点击插件库详情中的标签可精确筛选，再点搜索框上方的标签清除。SDK 2.0.8 编译时要求分类为汉化资源、画面与窗口、摄影与镜头、游戏辅助、开发工具或其他，标签最多 5 个。旧包的自定义分类归入「其他」，原词仍可搜索。管理器只展示和检索前 5 个有效的去重标签，每项最多 24 个 Unicode 码点。分类和标签不会改变插件权限或启用状态。

「输出日志」可按插件／来源、日志级别和关键词组合筛选，并复制筛选结果。日志文件位于 `gakumas-local\re\loader.log` 和 `runtime.log`。

## 开发与构建

- [第三方插件入门](PLUGIN_GETTING_STARTED.md)：SDK、示例、打包和发布订阅源。
- [接口与插件规范](PLUGIN_DEVELOPMENT.md)：API 2、生命周期、配置及资源服务。
- [验证记录](AUDIT.md)：离线证据及尚需游戏内验证的项目。

SDK NuGet 包随框架 Release 发布。源码构建需要 PowerShell 7、.NET SDK 8 或以上、Visual Studio C++ x64 工具和 Windows SDK：

```powershell
& (Join-Path $PWD 'Pack-Release.ps1')
if (-not $? -or $LASTEXITCODE -ne 0) { throw '打包失败' }
```

框架 ZIP 输出到 `out\Release`，SDK 输出到 `out\sdk`。`Pack-Release.ps1` 仅构建框架和 SDK，不需要检出插件仓库。

Actions 在提交和 PR 时构建框架，并使用独立插件仓库执行兼容性测试；测试产物不混入框架 ZIP，也不会触发插件仓库发布。离线测试通过不代表完整游戏内验证。

## 框架 Release

Release 附件仅包含 `Gkms-RE-<版本>-win-x64.zip` 和 `Gkms.Sdk.<版本>.nupkg`。更新内容仅记录框架、SDK、插件管理器及框架升级事项；插件功能更新由插件仓库维护。

发布前更新 `Directory.Build.props`、`Sdk\Gkms.Sdk.csproj` 中的版本，以及源码根目录 [RELEASE_NOTES.md](https://github.com/chihya72/gkms-localify-dmm-RE/blob/main/RELEASE_NOTES.md) 中的本次说明、附件名称和版本链接，再推送与版本一致的 `vX.Y.Z` 标签。Actions 在测试通过后读取该标签中的说明发布 Release，不再使用自动生成的提交汇总。README 描述当前源码能力；已发布版本的功能以对应标签和 Release 说明为准。

沿用[原 DMM 汉化项目](https://git.chinosk6.cn/chinosk/gkms-localify-dmm)的部分实现与资源约定，遵循 [GPL-3.0](LICENSE)。
