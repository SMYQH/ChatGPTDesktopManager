# ChatGPT Windows桌面端管理器

在 Windows 上管理包含 ChatGPT 和 Codex (旧名，后并入 ChatGPT) 的桌面应用。基于 C#、.NET 10、WinUI 3 和 Fluent 2 构建，界面支持简体中文和英语。

## 功能

- **安装与更新 ChatGPT** — 检查 Windows 内部版本、安装包架构、可用空间和已安装版本；下载官方 x64 或 ARM64 MSIX 安装包，安装前验证 Windows 信任状态和安装包元数据；支持断点续传和每日更新计划。
- **管理应用内更新** — 通过官方文档指定的 Windows 系统策略关闭或恢复 ChatGPT 内置更新。
- **自定义外观** — 预览三套内置配色，也可搭配 ZIP 主题或 PNG/JPEG 壁纸。
- **更新管理器** — 在“设置”中检查、下载并安装管理器更新。
- **卸载 ChatGPT** — 默认保留本地数据，仅在明确勾选并二次确认后删除数据。

## 使用说明

### 安装与更新

在“安装与更新”页面可以检查、安装、重装或卸载 ChatGPT，并管理更新计划和应用内更新策略。

- **重装**：重新注册已安装的 Windows 程序包，保留应用数据。操作前请完全退出 ChatGPT，包括系统托盘中的程序。
- **应用内更新策略**：通过 Windows 系统策略关闭或恢复 ChatGPT 内置更新。修改后重启 ChatGPT，在应用中确认策略已生效。
- **计划更新**：可启用每日更新计划。计划更新在安装前会再次确认 ChatGPT 已退出，且不会强制关闭程序。

### 进程占用与强制更新

ChatGPT 窗口关闭后，Codex 沙盒服务仍可能占用旧版程序包。手动更新时，如果 Windows 暂存了新版或提示程序包正在使用，管理器会询问是否关闭并更新：

- 请先保存工作。确认后 Windows 会强制关闭该程序包的进程，正在运行的任务可能中断。
- 选择“稍后”可保留当前会话。
- 在线更新已暂存时，选择“完成更新”可重试。

### 本地 MSIX 安装

在“安装与更新”页选择“安装本地 MSIX…”或拖入一个本地 `.msix` 文件。确认后，管理器会验证 Windows 数字签名、程序包标识、发布者、版本和架构，并保留原文件。若更新已暂存，请保存工作并重新选择该文件。安装后可选择“打开 ChatGPT”。

### 主题与壁纸

- 在“外观”中选择**潮汐**（青绿）、**鸢尾**（紫色）或**余晖**（琥珀色）。配色会跟随 ChatGPT 的浅色或深色模式，覆盖背景、侧栏选中项、消息气泡、输入框和发送按钮。
- 不选文件时使用渐变背景。也可导入 ZIP 主题或 PNG、JPEG 壁纸。选择“原色”可单独使用本地文件。“取消文件选择”会保留文件和配色。
- 缩略图显示整张壁纸。应用后，壁纸会居中铺满 ChatGPT 窗口，超出窗口的部分会被裁剪。
- 保存工作并完全退出 ChatGPT。点击“启用应用内主题”后，管理器将直接使用当前配置启动 ChatGPT 并应用所选主题。启用主题会打开本机调试端口，其他本机进程无需身份验证即可连接。
- 如果 ChatGPT 仍在运行，可从托盘退出后重试，或在“外观”页选择“强制关闭 ChatGPT”。请先保存工作，强制关闭可能导致未保存的内容丢失。确认退出后，管理器会自动使用当前配置重新打开 ChatGPT 并应用所选主题，管理器保持运行。
- 如果 Dream Skin 正在运行，请先在其中恢复官方外观并退出。
- 连接后，切换配色或文件只会更新预览。点击“应用所选主题”才会生效。“继续显示主题”会恢复暂停前的主题。点击警告栏中的“恢复官方外观”可撤销本次应用。
- “壁纸透明度”默认 30%，数值越高，壁纸越明显。调整正在使用的壁纸时，松开滑块后自动更新。管理器会按壁纸保存数值，并记住上次成功应用的配色。
- 使用主题时，关闭管理器窗口可保留当前外观。点击系统托盘中的管理器图标可重新打开窗口，右键菜单可暂停或继续显示主题。
- 要完全退出管理器，请先退出 ChatGPT（包括托盘进程），再从管理器托盘菜单选择“退出”。也可先保存工作，点击警告栏中的“强制关闭 ChatGPT 并退出”并确认。强制关闭可能导致未保存的内容丢失。

详见 [主题格式与示例](docs/THEMES.md)。

### 更新管理器

在“设置”中选择“检查管理器更新”和“下载更新”。管理器会下载并验证 GitHub 上的 `Setup.exe`，验证通过后选择“安装并重启管理器”，无需打开浏览器。

### 卸载 ChatGPT

卸载对话框默认保留本地数据。若 Windows 无法保留数据，管理器会停止卸载。只有勾选“同时删除 ChatGPT 本地数据”并再次确认后，才会删除数据并卸载。

## 下载与缓存

- 服务器支持分段请求并提供强 ETag 时，管理器可同时下载最多四段。每按顺序写完一段，就开始请求下一段。代理不支持分段时，会尝试单连接下载。
- 连续 25 秒未收到数据时，可续传的下载会从已写入的进度重试，最多三次。
- 选择“暂停下载”，之后选择“继续下载并安装”，即可复用同一版本已连续写入的部分。
- 关闭“重启后继续未完成的下载”后，仍可在管理器运行期间暂停和续传。
- 检查更新或下载无法续传的文件时，可以取消操作。

开始新下载时，管理器会删除同架构下由它管理的旧下载进度文件。新安装包通过验证后，也会清理旧的已验证安装包。更新源返回较旧版本时，管理器会保留较新的缓存。需要长期保存的安装包请移到缓存目录之外。

在“设置”中修改缓存目录或下载选项后，选择“保存下载设置”使改动生效，或选择“撤销更改”恢复上次保存的设置。“打开已保存的目录”始终打开已保存的缓存目录。默认保留下载的安装包；关闭“安装后保留下载的 MSIX 程序包”后，安装成功时只会清理与管理器下载记录相符的安装包。

管理器语言可选跟随系统、简体中文或英语，重启管理器后生效。详见 [上游功能对照](docs/UPSTREAM.md)。

## 诊断与日志

更新失败时，选择“查看诊断”可查看最近 12 条活动及处理建议。时间按本地时区显示。

- 勾选“仅显示问题”可从全部记录中筛选最近 12 条问题。
- 选择“刷新”可重新读取日志。
- “复制完整报告”会包含所有保留的脱敏记录，不受筛选影响。

在“诊断”中选择“清空日志…”并确认，可删除管理器当前和上一份本地日志，包括筛选后隐藏的记录。ChatGPT 数据不受影响，且管理器会继续记录后续活动。

诊断记录不会主动上传或者被动上传，仅供本地排查问题使用。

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

- `--check` 只检查版本。若能识别网络故障，输出会附带 `http-status=503` 或 `network=dns` 等字段。
- 静默安装时，若官方源没有适用于当前设备的安装包，管理器会输出 `failure=NoRelease` 并返回退出码 `1`。
- `--pkg-dir` 仅指定本次下载目录，不能与 `--local-msix` 同用。
- 静默安装不会请求提权。仅在已保存工作并允许 Windows 强制关闭 ChatGPT 及其服务时，才可在安装命令后添加 `--force-close`，这可能中断 Codex 任务。

退出码：

| 退出码 | 含义                       |
| ------ | -------------------------- |
| `0`    | 成功或已是最新版本         |
| `1`    | 失败                       |
| `2`    | 需要用户处理               |
| `10`   | 检查发现可安装或更新的版本 |

## 管理器更新

从 v0.2.0 或更早版本升级时，请先关闭管理器并运行最新版的 `Setup.exe`。从 v0.2.1 起，后续版本可在管理器内下载和安装。

检查更新和下载过程中均可取消。管理器会核对安装包大小、GitHub 公布的 SHA-256、产品名称和版本。验证失败时不会运行安装程序。

安装程序未签名，需要 Windows 管理员批准。安装程序准备就绪后，管理器将退出，更新完成后自动重新打开。便携版可下载、验证并启动安装向导，安装目标为 Program Files，便携目录保持不变。

## 安装与测试

下载并运行未签名的 **Setup.exe**。安装程序会将对应的 x64 或 ARM64 版本安装到 `Program Files`，在“开始”菜单创建快捷方式，并在“已安装的应用”中添加条目。

[GitHub 最新发布](https://github.com/SMYQH/ChatGPTDesktopManager/releases/latest)

使用 **protable.zip** 进行便携测试。登录 GitHub 后，从发布说明打开对应的工作流，下载名为 **windows-portable** 的产物。解压到可写目录，再进入 **x64** 或 **arm64** 文件夹运行 **ChatGPTDesktopManager.App.exe**。设置、主题库和日志保存在程序旁的 **test-data** 目录。测试每日计划、已注册的链接、通知和需要管理员权限的操作时，请使用已安装的管理器。

[Windows 发布工作流](https://github.com/SMYQH/ChatGPTDesktopManager/actions/workflows/release.yml)

两种下载均包含 .NET 和 Windows App SDK 运行时，最低支持 Windows 内部版本 19044。详见 [发布与验收指南](docs/RELEASING.md)。

## 本地测试

在 Windows 的 PowerShell 7.4 或更高版本中运行 `./scripts/Test.ps1`。默认使用无头模式。获准进行窗口测试后，运行 `./scripts/Test.ps1 -Mode All -IsolatedVisual`，在独立桌面上检查中英文 WinUI 控件和 WebView2 测试页面。

加上 `-InstalledChatGpt` 可与本机安装的 ChatGPT 联测。管理器会检查商店程序包、版本和运行状态，遇到关闭确认时选择取消。独立 WebView2 会用已安装版本的样式测试模拟页面，再禁用脚本并加载该版本的启动页，检查浅色和深色模式下的遮挡与恢复。此流程不会操作已登录的窗口。检查实际运行窗口需要绑定位于同一后台虚拟桌面的两个专用测试窗口。报告会单独列出未执行的项目。

[测试命令与窗口绑定](docs/TESTING.md) · [功能覆盖清单](docs/COVERAGE.md) · [性能测量](docs/PERFORMANCE.md)

## 从源码构建

在 Windows 上使用 .NET 10 SDK。将源码克隆或解压到短路径，例如 `C:\src\ChatGPTDesktopManager`。路径过深可能导致 WinUI 在生成中间程序集时报告 `WMC1006`。

在源码根目录运行：

```powershell
dotnet build src/ChatGPTDesktopManager.sln -p:Platform=x64
dotnet test src/ChatGPTDesktopManager.sln -p:Platform=x64
./scripts/Build-WindowsDelivery.ps1 -InnoCompiler 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

打包命令使用 Inno Setup 7.1.0，在 **artifacts** 下对应的版本目录中生成 **Setup.exe**、**protable.zip** 和 **SHA256SUMS.txt**。仅构建单个架构用于开发时，将平台设为 **x64** 或 **ARM64**。

## 许可

本项目由社区独立开发，与 **OpenAI** 无关，采用 AGPL-3.0 许可证。

**参考项目（鸣谢）**：

1. [zktww](https://github.com/zktww/chatgpt-installer)
2. [CCDawn](https://github.com/CCDawn/Codex-Dynamic-Skin)
3. [Fei-Away](https://github.com/Fei-Away/Codex-Dream-Skin)

*参考项目的代码仍然遵循自身的许可证，这意味着你在使用本项目产物时需要同时遵循多种许可。*

[许可证](LICENSE) · [发布流程](docs/RELEASING.md) · [安全说明](docs/SECURITY.md) · [第三方声明](docs/THIRD-PARTY-NOTICES.md)

