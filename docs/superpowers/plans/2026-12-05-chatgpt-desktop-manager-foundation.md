# ChatGPT Desktop Manager 基础架构与原生外壳实施计划

> **执行代理：** 开始实施时，必须逐任务使用 superpowers:subagent-driven-development 或 superpowers:executing-plans。任务用复选框跟踪。

**目标：** 建立经过版本核验、可构建、边界清楚的 WinUI 3 模块化单体，并提供原生设置风格外壳。

**架构：** App 负责 WinUI 与 MVVM；Application 组织用例和契约；Core 保存纯规则；Windows 封装操作系统接口。只有 App 是桌面进程。

**技术栈：** C#/.NET 10、WinUI 3、Windows App SDK、Fluent 2、CommunityToolkit.Mvvm（兼容性通过后采用）、xUnit v3。

**设计稿：** [docs/superpowers/specs/2026-12-05-chatgpt-desktop-manager-design.md](../specs/2026-12-05-chatgpt-desktop-manager-design.md)

## 全局约束

- 只支持 Windows；优先服务个人用户。
- 从零实现 C#/.NET 10 + WinUI 3 + Fluent 2；旧项目只提供需求与安全边界。
- 不复制旧代码、组件、脚本、二进制、测试、资产或状态。
- ChatGPT/Codex 是同一 Windows 应用目标；本管理器不会另拆 Codex 产品。
- 支持 x64 与 ARM64；最低 Windows 版本必须记录在平台决策中。
- 新项目采用 AGPL-3.0；本机 bak/ 永不进入仓库或发行物。
- 不迁移任何旧管理器状态。
- 从设计时考虑启动、内存、后台活动和交互响应；不做性能基线或性能验收。

## 重点失效条件

1. .NET 10 与选定 Windows App SDK 模板不兼容。任务 1 必须用官方文档和实际构建确认。
2. 打包方式使策略写入提权或用户安装受阻。任务 1 必须验证提权路径和卸载模型。
3. 项目引用形成循环依赖。任务 2 的架构测试固定允许的引用图。
4. 首次启动创建所有页面和后台服务。任务 3 测试导航延迟加载，代码审查禁止无用常驻任务。
5. 日志误存用户凭据、主题 CSS 或完整下载 URL。任务 4 用敏感字段用例验证脱敏。

---

### 任务 1：平台、打包与最低系统版本决策

**文件：**
- 新建：docs/decisions/0001-platform-target-and-packaging.md
- 新建：src/ChatGPTDesktopManager.App/ 中的最小 WinUI 3 模板项目

**接口：**
- 输入：设计稿的 .NET 10 + WinUI 3、x64/ARM64、系统策略提权与公开发行要求。
- 输出：精确 Windows App SDK 版本、.NET TFM、最低 Windows build、MSIX/未打包选择、签名、提权和 dreamskin://apply URI 激活边界。

- [ ] **步骤 1：** 使用 Context7 查询当前 .NET 10、WinUI 3、Windows App SDK、MSIX 和 Windows 支持矩阵。逐项记录官方来源和查询日期。
- [ ] **步骤 2：** 从 Visual Studio 官方模板创建最小 C# packaged WinUI 3 app，确认是否可切换到 net10.0-windows；验证 x64 与 ARM64 构建、普通用户启动、安装/卸载和自定义 URI 激活。
- [ ] **步骤 3：** 验证管理员策略写入方案与选择的打包身份兼容。若需要独立提权 broker，记录其范围、签名和最小权限。
- [x] **步骤 4：** 在决策记录中锁定版本、目标框架、最低系统版本、打包形态、签名边界和升级方式。若官方支持不满足 .NET 10，停止并请用户决定，不静默降级。
- [ ] **步骤 5：** 重新构建最小模板，确认 x64 与 ARM64 均成功；记录完整命令、SDK 版本和构建输出。

### 任务 2：解决方案结构与依赖边界

**文件：**
- 新建：src/ChatGPTDesktopManager.sln
- 新建：src/ChatGPTDesktopManager.App/
- 新建：src/ChatGPTDesktopManager.Application/
- 新建：src/ChatGPTDesktopManager.Core/
- 新建：src/ChatGPTDesktopManager.Windows/
- 新建：tests/ChatGPTDesktopManager.Architecture.Tests/
- 新建：tests/ChatGPTDesktopManager.Core.Tests/
- 新建：tests/ChatGPTDesktopManager.Application.Tests/
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/
- 新建：tests/ChatGPTDesktopManager.App.Tests/
- 新建：Directory.Build.props

**接口：**
- 允许引用：App → Application、Windows；Application → Core；Windows → Application、Core；测试项目 → 被测项目。
- 禁止引用：Core → 任一其他项目；Application → App 或 Windows；Windows → App。

- [x] **步骤 1：** 创建 Architecture.Tests 最小测试项目并写四项项目引用图测试：Core 无项目引用；Application 只引用 Core；Windows 不引用 App；App 只引用 Application 与 Windows。
- [ ] **步骤 2：** 运行下方测试命令，确认新测试因项目尚未建立而失败。

~~~powershell
dotnet test tests/ChatGPTDesktopManager.Architecture.Tests/ChatGPTDesktopManager.Architecture.Tests.csproj
~~~

- [x] **步骤 3：** 沿用任务 1 的 WinUI App 模板，建立四个产品项目和其余四个 xUnit v3 测试项目；按允许的引用图配置项目引用。将 nullable 与隐式 using 等公共编译设置放入 Directory.Build.props。
- [x] **步骤 4：** 重跑架构测试，并运行下方构建命令。两条命令均须通过，且不得引入第二个桌面进程项目。

~~~powershell
dotnet build src/ChatGPTDesktopManager.sln
~~~

- [x] **步骤 5：** 提交解决方案骨架与架构测试。

### 任务 3：MVVM 外壳与设置风格导航

**文件：**
- 新建：src/ChatGPTDesktopManager.App/Navigation/ShellSection.cs
- 新建：src/ChatGPTDesktopManager.App/Navigation/IAppNavigationService.cs
- 新建：src/ChatGPTDesktopManager.App/ViewModels/ShellViewModel.cs
- 新建：src/ChatGPTDesktopManager.App/Views/ShellPage.xaml
- 修改：src/ChatGPTDesktopManager.App/App.xaml.cs
- 新建：tests/ChatGPTDesktopManager.App.Tests/ShellViewModelTests.cs

**接口：**
- ShellSection 值：Home、Install、Updates、Appearance、Settings、Diagnostics。
- IAppNavigationService.Navigate(ShellSection destination) : void。
- ShellViewModel 暴露 CurrentSection、可观察的导航项和 NavigateCommand。

- [x] **步骤 1：** 写测试：NavigateCommand 被调用后更新 CurrentSection 并调用导航服务一次；选择同一节不产生重复导航。
- [ ] **步骤 2：** 运行 App.Tests，确认测试因 ShellViewModel 或导航服务未定义而失败。
- [x] **步骤 3：** 实现 ViewModel 与导航契约；用 CommunityToolkit.Mvvm 提供通知和命令，不把页面生命周期或系统调用塞进 ViewModel。
- [x] **步骤 4：** 将 ShellPage 实现为 Fluent 2 / Windows 设置风格 NavigationView；页面只在首次导航时创建。测试通过后运行桌面应用，确认键盘导航、浅/深色主题与屏幕阅读器名称可用。见[平台验证记录](../../decisions/0001-platform-target-and-packaging.md#evidence-and-open-checks)。
- [x] **步骤 5：** 运行 App.Tests 与解决方案构建；提交外壳。

### 任务 4：统一诊断日志与隐私边界

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Diagnostics/DiagnosticEvent.cs
- 新建：src/ChatGPTDesktopManager.Application/Diagnostics/IDiagnosticLog.cs
- 新建：src/ChatGPTDesktopManager.Windows/Diagnostics/LocalDiagnosticLog.cs
- 新建：src/ChatGPTDesktopManager.App/Services/IClipboardService.cs
- 新建：src/ChatGPTDesktopManager.App/Services/WinUiClipboardService.cs
- 新建：src/ChatGPTDesktopManager.App/ViewModels/DiagnosticsViewModel.cs
- 新建：src/ChatGPTDesktopManager.App/Views/DiagnosticsPage.xaml
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/LocalDiagnosticLogTests.cs
- 新建：tests/ChatGPTDesktopManager.App.Tests/DiagnosticsViewModelTests.cs

**接口：**
- DiagnosticEvent(DateTimeOffset Timestamp, string Feature, string EventName, string? SafeSummary)。
- IDiagnosticLog.WriteAsync(DiagnosticEvent entry, CancellationToken cancellationToken) : Task。
- IDiagnosticLog.ExportSanitizedAsync(CancellationToken cancellationToken) : Task<string>。
- IClipboardService.SetTextAsync(string text, CancellationToken cancellationToken) : Task<bool>。
- LocalDiagnosticLog 写入仅含允许字段的本地滚动日志；不接收任意对象序列化。
- DiagnosticsViewModel.CopyLogCommand 只复制 ExportSanitizedAsync 返回值。

- [x] **步骤 1：** 写测试：时间戳、功能名、事件名可写；凭据字段、查询字符串、主题 CSS 与用户内容不能进入日志；复制命令只能收到脱敏导出文本。
- [ ] **步骤 2：** 运行 Windows.Tests，确认隐私测试失败。
- [x] **步骤 3：** 实现固定字段日志格式、大小上限和滚动；按平台决策选择用户本地数据目录与序列化方式。生成导出文本前再次过滤敏感字段。
- [ ] **步骤 4：** 按当前 Microsoft 文档用 DataPackage.SetText 与 Clipboard.SetContent 实现复制；复制失败时显示状态，不清空或覆盖用户剪贴板。
- [ ] **步骤 5：** 重跑日志与 ViewModel 测试；手动复制日志并确认输出不含 bak/ 资料或 ChatGPT 用户数据。
- [x] **步骤 6：** 运行全部架构测试和解决方案构建；提交诊断页与日志实现。

## 计划内验证

每个任务只执行其明确列出的测试和构建；基础阶段不做性能基准。x64/ARM64 构建和 UI 手工检查必须记录在阶段验收中。

At `eb3b9f5`, the solution built, all five architecture tests passed, and all 21 x64 App tests passed. The two Windows diagnostics tests passed separately. The solution declares one WinUI executable. Commits `c022dd1` and `92fc251` contain the initial shell and diagnostics implementation. The initial failing test runs still need evidence.

The status text in Install, Updates, Appearance, Community themes and Settings emits a polite UI Automation live-region event when the visible text changes. An external observer verified the Install progress, signature error and size error. The Narrator walkthrough remains open. [Microsoft live-region guidance](https://learn.microsoft.com/en-us/accessibility-tools-docs/items/uwpxaml/text_livesetting)

The Install and Updates action buttons stack below 640 effective pixels. At 360 effective pixels, the previous horizontal row clipped the English Cancel button. Separate unpackaged x64 WinUI fixtures checked native navigation names and representative page labels in English and Simplified Chinese. Both checked button bounds after resizing from 1000 to 540 to 360 and back to 1000 effective pixels. The fixtures provided a package version and used isolated policy and community settings. [WinUI adaptive layout](https://learn.microsoft.com/en-us/windows/apps/develop/ui/layouts-with-xaml)

MakePri verified the text of all 179 app resource keys per language in both 0.1.0.32 MSIX builds. Both resource indexes mark English as the fallback. Source checks also verified all 40 XAML `x:Uid` references and the format argument indices shared by both languages. [WinUI string resources](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/mrtcore/localize-strings)

The primary process subscribes to redirected activations before registering its instance key. It dispatches queued requests when the window is ready. An isolated x64 WinUI probe redirected a launch before WinUI started and verified delivery once the first window opened. It also confirmed that a second launch restores the existing minimized window or leaves the existing maximized window maximized. Packaged URI and notification activation still need separate checks. [Windows App SDK app instancing](https://learn.microsoft.com/windows/apps/windows-app-sdk/applifecycle/applifecycle-instancing)

## Diagnostics verification

Diagnostics records allowlisted outcomes for package checks, pause, deployment and removal, manager release checks, update schedules and scheduled runs, local update-policy changes, and appearance sessions. Logs store only the timestamp, feature, and approved event name. The running manager and the scheduled process coordinate appends, rotation, and export through an exclusive file lock. The concurrent-writer test verified interleaved writes through two instances against a temporary log.

An isolated x64 WinUI test used a temporary log and a simulated clipboard. Invoking Copy diagnostics exported only the approved records, discarded a fixture with a free-text field, showed localized failure feedback, and renewed the success message after a repeated copy. The Windows clipboard and installed scheduled task still need runtime verification.

The interactive clipboard contained user data. Windows returned `ERROR_ALREADY_EXISTS` (`183`) for the logon's default window station and `ERROR_ACCESS_DENIED` (`5`) for a fresh named station. Both probes stopped before copying. Native copy still needs a disposable interactive session or a dedicated window station. [Windows window-station creation](https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-createwindowstationw)
