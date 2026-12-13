# ChatGPT 桌面管理器

在 Windows 上管理包含 ChatGPT 和 Codex 的桌面应用。管理器使用 C#、.NET 10、WinUI 3 和 Fluent 2，界面支持简体中文和英语。

- **安装和更新 ChatGPT。** 检查 Windows 内部版本、安装包架构、可用空间和已安装版本。下载官方 x64 或 ARM64 MSIX 安装包，安装前验证 Windows 信任状态和安装包元数据。下载支持断点续传，也可启用每日更新计划。
- **管理应用内更新。** 通过官方文档指定的 Windows 系统策略关闭或恢复 ChatGPT 内置更新。修改后重启 ChatGPT，在应用中确认策略生效。
- **管理主题和壁纸。** 导入并预览 ZIP 主题或 PNG、JPEG 壁纸。应用到 ChatGPT 需要兼容的渲染器，并须明确同意启用本机调试端口。推荐使用当前配置，无需重新登录；独立的壁纸配置仅作为备用，可能需要重新登录。如果 Dream Skin 正在运行，请先在其中恢复官方外观并退出。要关闭调试端口，请保存工作并完全退出 ChatGPT，然后选择“恢复官方外观”。 [主题格式与示例](docs/THEMES.md)
- **更新管理器。** 在“设置”中选择“检查管理器更新”和“下载更新”，管理器会下载并验证 GitHub 上的 `Setup.exe`。验证通过后选择“安装并重启管理器”，无需打开浏览器。
- **卸载 ChatGPT。** 卸载对话框默认保留本地数据。若 Windows 无法保留数据，管理器会停止卸载。只有勾选“同时删除 ChatGPT 本地数据”并再次确认后，才会删除数据并卸载。

在“安装与更新”页面可以检查、安装、重装或卸载 ChatGPT，并管理更新计划和应用内更新策略。“重装”会重新注册已安装的 Windows 程序包，保留应用数据。请先完全退出 ChatGPT，包括系统托盘中的程序。

ChatGPT 窗口关闭后，Codex 沙盒服务仍可能占用旧版程序包。手动更新时，如果 Windows 暂存了新版或提示程序包正在使用，管理器会询问是否关闭并更新。请先保存工作，确认后 Windows 会强制关闭该程序包的进程，正在运行的任务可能中断。选择“稍后”可保留当前会话。在线更新已暂存时，选择“完成更新”可重试。计划更新不会强制关闭程序。

更新失败时，选择“查看诊断”可查看最近 12 条活动及处理建议。时间按本地时区显示。勾选“仅显示问题”可从全部记录中筛选最近 12 条问题。选择“刷新”可重新读取日志。“复制完整报告”会包含所有保留的脱敏记录，不受筛选影响。

对比 `deploy-version-target` 和 `deploy-version-after` 可确认新版本是否生效。即使 Windows 返回注册成功，如果旧版本仍在使用，记录中也会显示 `deploy-registration-pending`。Windows 返回部署错误时，`deploy-native-error` 会保留十六进制错误码。网络错误可能附带 HTTP 状态码或 DNS、代理、连接等错误类型，报告不会记录原始错误文本、文件路径或网址。

在“安装与更新”页选择“安装本地 MSIX…”或拖入一个本地 `.msix` 文件。确认后，管理器会验证 Windows 数字签名、程序包标识、发布者、版本和架构，保留原文件。若更新已暂存，请保存工作并重新选择该文件。安装后可选择“打开 ChatGPT”。

服务器支持分段请求并提供强 ETag 时，管理器可同时下载最多四段。每按顺序写完一段，就开始请求下一段。代理不支持分段时，管理器会尝试单连接下载。连续 25 秒未收到数据时，可续传的下载会从已写入的进度重试，最多三次。选择“暂停下载”，之后选择“继续下载并安装”，即可复用同一版本已连续写入的部分。关闭“重启后继续未完成的下载”后，仍可在管理器运行期间暂停和续传。检查更新或下载无法续传的文件时，可以取消操作。计划更新会在安装前再次确认 ChatGPT 已退出。

开始新下载时，管理器会删除同架构下由它管理的旧下载进度文件。新安装包通过验证后，也会清理旧的已验证安装包。更新源返回较旧版本时，管理器会保留较新的缓存。需要长期保存的安装包请移到缓存目录之外。

在“设置”中修改缓存目录或下载选项后，选择“保存下载设置”使改动生效，或选择“撤销更改”恢复上次保存的设置。“打开已保存的目录”始终打开已保存的缓存目录。默认保留下载的安装包。关闭“安装后保留下载的 MSIX 程序包”后，安装成功时只会清理与管理器下载记录相符的安装包。管理器语言可选跟随系统、简体中文或英语，重启管理器后生效。 [上游功能对照](docs/UPSTREAM.md)

## 命令行

在管理器程序所在目录运行。以下命令示例相互独立。

```powershell
.\ChatGPTDesktopManager.App.exe --help
.\ChatGPTDesktopManager.App.exe --version
.\ChatGPTDesktopManager.App.exe --check
.\ChatGPTDesktopManager.App.exe --install --silent
.\ChatGPTDesktopManager.App.exe --install --silent "--pkg-dir=D:\ChatGPT Cache"
.\ChatGPTDesktopManager.App.exe --install --silent "--local-msix=D:\Downloads\ChatGPT.msix"
```

`--check` 只检查版本。若能识别网络故障，输出会附带 `http-status=503` 或 `network=dns` 等字段。静默安装时，若官方源没有适用于当前设备的安装包，管理器会输出 `failure=NoRelease` 并返回退出码 `1`。

`--pkg-dir` 仅指定本次下载目录，不能与 `--local-msix` 同用。静默安装不会请求提权。仅在已保存工作并允许 Windows 强制关闭 ChatGPT 及其服务时，才可在安装命令后添加 `--force-close`，这可能中断 Codex 任务。

退出码 `0` 表示成功或已是最新版本，`1` 表示失败，`2` 表示需要用户处理，`10` 表示检查发现可安装或更新的版本。

## 管理器更新

从 v0.2.0 或更早版本升级时，请先关闭管理器并运行最新版的 `Setup.exe`。从 v0.2.1 起，后续版本可在管理器内下载和安装。检查更新和下载过程中均可取消。管理器会核对安装包大小、GitHub 公布的 SHA-256、产品名称和版本。验证失败时不会运行安装程序。

安装程序未签名，需要 Windows 管理员批准。请先完成正在进行的操作，若启用了应用内主题，请先恢复官方外观并关闭调试端口。安装程序准备就绪后，管理器将退出，更新完成后自动重新打开。便携版可下载、验证并启动安装向导，安装目标为 Program Files，便携目录保持不变。

## 安装与测试

下载并运行未签名的 **Setup.exe**。安装程序会将对应的 x64 或 ARM64 版本安装到 `Program Files`，在“开始”菜单创建快捷方式，并在“已安装的应用”中添加条目。 [GitHub 最新发布](https://github.com/SMYQH/ChatGPTDesktopManager/releases/latest)

使用 **protable.zip** 进行便携测试。登录 GitHub 后，从发布说明打开对应的工作流，下载名为 **windows-portable** 的产物。解压到可写目录，再进入 **x64** 或 **arm64** 文件夹运行 **ChatGPTDesktopManager.App.exe**。设置、主题库和日志保存在程序旁的 **test-data** 目录。测试每日计划、已注册的链接、通知和需要管理员权限的操作时，请使用已安装的管理器。 [Windows 发布工作流](https://github.com/SMYQH/ChatGPTDesktopManager/actions/workflows/release.yml)

两种下载均包含 .NET 和 Windows App SDK 运行时，最低支持 Windows 内部版本 19044。 [发布与验收指南](docs/RELEASING.md)

## 从源码构建

在 Windows 上使用 .NET 10 SDK。将源码克隆或解压到短路径，例如 `C:\src\ChatGPTDesktopManager`。路径过深可能导致 WinUI 在生成中间程序集时报告 `WMC1006`。在源码根目录运行以下命令。 [Windows 路径长度限制](https://learn.microsoft.com/zh-cn/windows/win32/fileio/maximum-file-path-limitation)

```powershell
dotnet build src/ChatGPTDesktopManager.sln -p:Platform=x64
dotnet test src/ChatGPTDesktopManager.sln -p:Platform=x64
./scripts/Build-WindowsDelivery.ps1 -InnoCompiler 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

打包命令使用 Inno Setup 7.1.0，在 **artifacts** 下对应的版本目录中生成 **Setup.exe**、**protable.zip** 和 **SHA256SUMS.txt**。仅构建单个架构用于开发时，将平台设为 **x64** 或 **ARM64**。

## 源码与分发

本项目由社区独立开发，采用 AGPL-3.0 许可证。管理器发行包未签名。两个旧项目仅保存在本地的 `bak/` 目录。 [许可证](LICENSE) · [发布流程](docs/RELEASING.md) · [安全说明](docs/SECURITY.md) · [第三方声明](docs/THIRD-PARTY-NOTICES.md)
