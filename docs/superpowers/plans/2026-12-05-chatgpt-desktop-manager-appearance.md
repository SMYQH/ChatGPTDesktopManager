# ChatGPT Desktop Manager 主题与壁纸实施计划

> **执行代理：** 开始实施时，必须逐任务使用 superpowers:subagent-driven-development 或 superpowers:executing-plans。任务用复选框跟踪。

**目标：** 安全导入、保存、应用、暂停和恢复本地主题与壁纸，不修改 ChatGPT 安装文件。

**架构：** Appearance 模块拥有主题模型、导入和应用用例；Windows 适配器只连接身份核验后的本机回环 CDP。CDP 没有身份认证；每次启用前提示风险。保留现有 ChatGPT profile；不兼容版本禁用注入。

**技术栈：** C#/.NET 10、WinUI 3、Windows App SDK、Fluent 2；ZIP、CSS 和 CDP 实现必须在开发时核验当前 .NET 与 Chromium 官方资料。

**设计稿：** [docs/superpowers/specs/2026-12-05-chatgpt-desktop-manager-design.md](../specs/2026-12-05-chatgpt-desktop-manager-design.md)

## 全局约束

- 只支持 Windows；优先服务个人用户。
- 从零重写；不复制旧项目代码、UI、脚本、二进制、测试或主题状态。
- 新主题存储使用管理器自己的本地目录和 schema；不迁移旧壁纸或主题。
- 不修改 WindowsApps、app.asar、官方二进制或签名。
- 仅连接本机回环 CDP；先验证 OpenAI.Codex 包身份及 ChatGPT.exe 进程归属。
- CDP 没有身份认证；同机进程可在端口开放时读取或控制 renderer。必须主动启用、显示活动警示；不得称为“已认证”或“安全端口”。
- Pause 只停止主题注入，不关闭 CDP 端口。只有完整恢复并确认 ChatGPT 全部进程退出后，才可标记端口关闭。
- 不创建、复制或切换到独立 ChatGPT profile，不要求用户重新登录；原 profile 不支持 CDP 时只禁用注入，不修改 WindowsApps ACL、不绕过系统保护。
- 启用调试端口和关闭端口前均提示保存正在编辑的 ChatGPT 内容；用户取消时不强制退出或重启应用。
- 主题包导入、社区下载和应用均经过同一条校验路径。
- 操作失败、进程退出或应用升级造成接口变化时，停止注入并提供官方外观恢复。
- 从第一版考虑首屏加载、后台活动、缓存和界面响应；不设性能验收或跨项目对比。

## 重点失效条件

1. ZIP 内含路径穿越、重复目标、符号链接或超过安全上限。初始上限：压缩包 32 MiB、32 个条目、解压后 64 MiB；图片 10 MiB、单边 16384 像素、总计 5000 万像素。导入必须整体拒绝。
2. CSS 含外部 URL、脚本表达式、导入规则或不在允许列表的能力。应用前必须拒绝。
3. CDP 端口对应其他进程或非回环地址。不得发送主题命令；已确认风险还需在端口活动时持续提示。
4. ChatGPT 退出、升级或渲染目标变化。当前主题状态不得被错误标为已应用。
5. 主题应用只完成部分步骤或连接中断。必须恢复上一状态或提供官方外观恢复入口。

---

### 任务 1：主题 schema 与安全导入

**文件：**
- 新建：src/ChatGPTDesktopManager.Core/Appearance/ThemeManifest.cs
- 新建：src/ChatGPTDesktopManager.Core/Appearance/ValidatedTheme.cs
- 新建：src/ChatGPTDesktopManager.Application/Appearance/IThemeArchiveImporter.cs
- 新建：src/ChatGPTDesktopManager.Windows/Appearance/SafeThemeArchiveImporter.cs
- 新建：tests/ChatGPTDesktopManager.Core.Tests/ThemeManifestTests.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/SafeThemeArchiveImporterTests.cs

**接口：**
- ThemeManifest 包含 schemaVersion、稳定 id、显示名、CSS 文本与相对资产路径。
- IThemeArchiveImporter.ImportAsync(Stream archive, CancellationToken cancellationToken) : Task<ValidatedTheme>。
- ValidatedTheme 只能由完整校验后的 manifest、CSS 和资产组成。

- [x] **步骤 1：** 写测试：拒绝绝对路径、.. 路径、重复目标路径、超大压缩比、单文件/总解压体积超限、未知 schema、缺失资产和非法图片。
- [ ] **步骤 2：** 运行 Core.Tests 与 Windows.Tests，确认导入测试失败。
- [ ] **步骤 3：** 定义新 schema；采用上面列明的初始安全上限。解包到隔离临时目录；验证路径、文件数、总字节、图片格式和引用完整性。新 schema 不承诺旧主题包兼容。
- [ ] **步骤 4：** 测试 CSS allowlist；拒绝 @import、外部 URL、脚本表达式和危险属性；只允许针对当前 renderer 重新核验过的注册组件；拒绝时不写入主题库。
- [x] **步骤 5：** 运行相关测试并提交导入器。将上限和允许的 CSS 属性列入用户文档。[主题格式和示例](../../THEMES.md)

### 任务 2：原 profile 下的 CDP 兼容性门

**文件：**
- 新建：docs/decisions/0003-cdp-compatibility.md
- 新建：src/ChatGPTDesktopManager.Core/Appearance/CdpCapability.cs
- 新建：src/ChatGPTDesktopManager.Application/Appearance/IChatGptDebugLauncher.cs
- 新建：src/ChatGPTDesktopManager.Windows/Appearance/ChatGptDebugLauncher.cs
- 新建：tests/ChatGPTDesktopManager.Core.Tests/CdpCapabilityTests.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/ChatGptDebugLauncherTests.cs

**接口：**
- CdpCapability：Started、ConsentRequired、AppMustExit、UnsupportedDefaultProfile、NoVerifiedListener、AccessDenied、Unknown。
- IChatGptDebugLauncher.StartDebugSessionAsync(bool userConfirmedRisk, CancellationToken cancellationToken) : Task<CdpCapability>。
- Launcher 只能使用当前官方 profile；不得传入或创建 user-data-dir，不复制 profile，不改 WindowsApps ACL。
- ChatGPT 已运行时返回 AppMustExit；不得强制结束含未保存工作的进程。用户关闭后再由用户确认并启动调试会话。

- [ ] **步骤 1：** 写测试：未确认风险时不启动；ChatGPT 正在运行时不强杀；不支持原 profile、ACL 拒绝或无监听时返回对应不可用状态；任何启动参数都不得切换 profile。
- [ ] **步骤 2：** 运行 Core.Tests 与 Windows.Tests，确认兼容性门测试失败。
- [ ] **步骤 3：** 用 Context7/官方 Chromium 文档及旧项目 README 记录默认 profile、Chromium 136+、ACL 和无监听限制；版本矩阵以实测结果为准。
- [ ] **步骤 4：** 在目标 Windows 版本上提示用户保存工作并退出 ChatGPT，再用现有 profile 做受控启动验证。若 endpoint 不可用，验证产品只显示“不支持”，不创建第二 profile、不要求重新登录、不接管权限；用户取消退出时不强制关闭。
- [ ] **步骤 5：** 在 decision 记录中锁定受支持版本探测方式；每次启动调试端口前要求用户确认未认证 CDP 风险。
- [ ] **步骤 6：** 实现能力探测和拒绝路径；测试每个错误状态都保持原主题与官方应用数据不变。
- [ ] **步骤 7：** 提交兼容性门与版本记录。

### 任务 3：进程发现与 CDP 连接边界

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Appearance/IChatGptRendererSession.cs
- 新建：src/ChatGPTDesktopManager.Windows/Appearance/ChatGptProcessDiscovery.cs
- 新建：src/ChatGPTDesktopManager.Windows/Appearance/LoopbackCdpSession.cs
- 新建：src/ChatGPTDesktopManager.Core/Appearance/RendererConnectionResult.cs
- 新建：src/ChatGPTDesktopManager.Core/Appearance/RendererRestoreResult.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/ChatGptProcessDiscoveryTests.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/LoopbackCdpSessionTests.cs

**接口：**
- IChatGptRendererSession.ConnectAsync(CancellationToken cancellationToken) : Task<RendererConnectionResult>。
- IChatGptRendererSession.ApplyCssAsync(string validatedCss, CancellationToken cancellationToken) : Task。
- IChatGptRendererSession.RestoreAndClosePortAsync(CancellationToken cancellationToken) : Task<RendererRestoreResult>。
- RendererConnectionResult(CdpCapability Capability, bool Connected, string? FailureReason)。
- RendererRestoreResult(bool AppearanceRestored, CdpPortStatus PortStatus, string? FailureReason)。
- ConnectAsync 必须确认可执行文件、包身份、进程实例与 loopback endpoint 互相匹配。
- RendererConnectionResult 返回 CdpCapability、连接状态和可展示的原因；UnsupportedDefaultProfile、AccessDenied 或 NoVerifiedListener 不建立会话。
- 该核验只证明连接目标身份；CDP 没有身份认证，不能阻止同机其他进程连接。

- [ ] **步骤 1：** 写测试：拒绝非 ChatGPT.exe、错误包身份、非 loopback endpoint、失效端口和连接到错误 target。
- [ ] **步骤 2：** 运行 Windows.Tests，确认连接边界测试失败。
- [ ] **步骤 3：** 用 Context7 查询 WinUI/Windows 进程发现、HTTP 与 WebSocket 当前文档。按 Chromium DevTools Protocol 官方 Page/CSS 域文档实现 target 选择；取得主 frameId 后创建专属 stylesheet，并只更新该 stylesheet 的文本。
- [x] **步骤 4：** 实现只连接经身份校验 endpoint 的 CDP 会话；拒绝非 loopback 的 webSocketDebuggerUrl，不暴露任意 URL、进程或 JavaScript 执行入口。界面在开启前提示同机进程风险，端口活动期间持续显示警示。
- [x] **步骤 5：** 用模拟 endpoint 测试连接、断开、消息错序、超时和进程退出；提交适配器。

### 任务 4：主题应用、暂停和安全恢复

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Appearance/ThemeApplicationService.cs
- 新建：src/ChatGPTDesktopManager.Application/Appearance/ThemeApplicationState.cs
- 新建：src/ChatGPTDesktopManager.Core/Appearance/CdpPortStatus.cs
- 新建：src/ChatGPTDesktopManager.Application/Appearance/IThemeStore.cs
- 新建：src/ChatGPTDesktopManager.Windows/Appearance/LocalThemeStore.cs
- 新建：tests/ChatGPTDesktopManager.Application.Tests/ThemeApplicationServiceTests.cs

**接口：**
- ThemeApplicationState：NoTheme、Unsupported、Applying、Applied、Paused、Restoring、Failed。
- CdpPortStatus：Closed、Open、ClosureUnconfirmed。
- ThemeApplicationService.ApplyAsync(ValidatedTheme theme, CancellationToken cancellationToken) : Task。
- ThemeApplicationService.PauseAsync(CancellationToken cancellationToken) : Task。
- ThemeApplicationService.RestoreOfficialAsync(CancellationToken cancellationToken) : Task<RendererRestoreResult>。

- [ ] **步骤 1：** 写状态机测试：连接失败不标 Applied；中途失败恢复此前 CSS；Pause 后断言 ThemeApplicationState.Paused 与 CdpPortStatus.Open；完整恢复并确认所有 ChatGPT 进程退出后断言 ThemeApplicationState.NoTheme 与 CdpPortStatus.Closed；无法确认退出时断言 ClosureUnconfirmed。
- [ ] **步骤 2：** 运行 Application.Tests，确认状态机测试失败。
- [ ] **步骤 3：** 实现单一主题事务；保存恢复点，所有长操作支持取消；完整恢复前提醒保存工作；恢复只移除注入样式并确认端口状态，绝不自动重启 ChatGPT；ChatGPT 退出或 target 变化时停止并转 Failed。
- [ ] **步骤 4：** 覆盖成功应用、连续切换、应用内更新后 DOM 改变、恢复失败与再次恢复；恢复未能确认全部进程退出时不得报告端口关闭；确认不会修改官方安装文件。
- [ ] **步骤 5：** 提交应用服务和本地主题存储。

### 任务 5：主题库与壁纸界面

**文件：**
- 新建：src/ChatGPTDesktopManager.App/ViewModels/AppearanceViewModel.cs
- 新建：src/ChatGPTDesktopManager.App/Views/AppearancePage.xaml
- 新建：src/ChatGPTDesktopManager.Windows/Tray/SystemTrayIconService.cs
- 新建：tests/ChatGPTDesktopManager.App.Tests/AppearanceViewModelTests.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/SystemTrayIconServiceTests.cs

**接口：**
- AppearanceViewModel 暴露主题列表、当前状态、导入、应用、暂停和恢复命令。
- Tray 菜单提供打开管理器、暂停、继续、完整恢复和退出；退出前提示 CDP 端口必须关闭并提醒保存 ChatGPT 工作。
- 页面只调用 Application 用例；不得直接操作文件、进程或 CDP。

- [ ] **步骤 1：** 写测试：导入完成但未应用；每次启动调试会话前必须确认风险；拒绝确认时不打开端口；capability 不为 Started 时禁用应用；切换、暂停和恢复更新 UI 状态；页面导航不启动后台轮询。
- [ ] **步骤 2：** 运行 App.Tests，确认 ViewModel 测试失败。
- [ ] **步骤 3：** 实现设置风格主题库、壁纸预览和操作状态；导入与应用保持两个独立动作。按当前 Windows App SDK 文档实现同进程托盘图标，不创建常驻辅助进程；开机自启默认关闭。
- [ ] **步骤 4：** 手动验证键盘操作、屏幕阅读器标签、浅/深色主题、无主题、损坏主题和 ChatGPT 未运行状态；首页与任务页保留原生侧栏和输入框交互，主题层不拦截鼠标、不遮挡文本。托盘暂停时仍显示 CDP 端口风险；退出先要求完整恢复，失败时明确显示端口仍开放。
- [ ] **步骤 5：** 运行 Appearance 相关测试与解决方案构建；提交主题页面。

## 阶段验收

- 本地 ZIP 导入执行完整安全验证，失败不产生半成品。
- 仅身份核验的 ChatGPT renderer 收到 CSS；用户先主动确认未认证 CDP 风险。
- 应用、暂停、风险持续提示和官方外观恢复均有明确状态；恢复未确认进程退出时不报告端口关闭。
- UI 不在页面启动时创建长驻轮询或无关页面。

## Implementation checkpoint

The theme guide documents the manifest, allowed CSS and file limits. Both ZIP commands in the guide produced archives that imported and reloaded through the Windows theme library. The wallpaper example decoded a preview. All 21 focused manifest, archive and decoder tests passed. [Theme format and examples](../../THEMES.md)

Archive tests now exercise the 200:1 per-entry compression ratio, the 10 MiB entry size limit, and the 64 MiB total expanded size limit. The expanded size cases are within the compressed archive and compression ratio limits.

An isolated x64 WinUI walkthrough used a test file picker, a temporary theme library, and a simulated renderer. The empty library, corrupt ZIP, truncated PNG, and damaged saved theme showed their expected localized states. Valid portrait and landscape PNGs rendered in the preview, and selecting a CSS-only theme cleared it. Import and preview left the renderer idle. With the renderer unavailable, Apply stayed disabled.

The Windows decoder fits previews to the control's maximum size at the current display scale without upscaling. Regression tests check decoded dimensions at 100% and 200%, including portrait, landscape, small PNG, and EXIF-rotated JPEG fixtures.

The theme-session check refuses to open a new session while Dream Skin has a matching live process in its default state record or the record cannot be verified. Temporary-file tests cover a live PID, PID reuse, an absent process and invalid records. An isolated x64 WinUI probe verified the warning and disabled Apply after user consent. The fixture used its own process and temporary records.

A separate isolated x64 walkthrough used the native Windows file picker to select a PNG fixture. The manager imported and previewed it without opening a renderer session.

Appearance exposes Cancel during library loads, local imports, and theme session operations. Refresh library retries a canceled read. A canceled import before the library commit leaves the library intact. Cancel during Apply uses the existing rollback to restore the previous theme. Once restoration verifies that ChatGPT has exited and commits closure, the manager clears its recovery record without relaunching ChatGPT.

An isolated x64 WinUI probe verified cancellation during wallpaper import and before and after simulated activation. Cancel before activation allowed a retry. Cancel after activation retained the debugger warning and required an explicit restore. The Cancel label and closure warning resolved in English and Simplified Chinese.

An isolated x64 WinUI walkthrough exercised the tray command handlers with a simulated renderer and confirmed that Explorer registered the notification icon. Pause and Resume kept the port warnings visible. Tray Exit kept the window open while restoration was required, including when reopening with a pending restart marker. Cancelling restore left the session open. Failed restoration kept the warnings visible. Successful simulated restoration cleared the warnings and removed the icon.

A separate unpackaged x64 walkthrough right-clicked the fixture icon in Explorer and selected every command from the native Simplified Chinese menu. Open reached the activation handler, Pause and Resume left both warnings visible, and Exit selected Appearance while restoration was required. Restore exercised cancellation, an unconfirmed port closure, and a successful retry. The final retry cleared both warnings and removed the icon. The walkthrough used a simulated renderer and temporary manager data.

A separate x64 probe minimized the manager and invoked its notification icon through Explorer's UI Automation. The window returned to its restored state.

The manager retains a known restart requirement in memory if the marker or its directory disappears while the manager is open. The shell, exit check, and Appearance page all use the renderer's status. An isolated x64 WinUI test removed a marker after launch and verified that the visible warning and exit block persisted. Confirming Restore while a simulated ChatGPT process was still running kept closure unconfirmed. After simulated process exit, Restore cleared the warning, permitted exit, and did not relaunch ChatGPT. Tests also cover an unknown process and a missing state directory.

An isolated x64 WinUI probe reproduced a stale Start success message when the simulated renderer disconnected during activation. The fix suppressed success for both Start and Apply during a disconnect. Both kept the warning visible and required Restore. Apply issued one renderer write. Restore cleared the warning after simulated closure. Application tests cover the same timing during Start, Apply, Pause, and Resume.

Narrator and live wallpaper, pause, and restore still need runtime verification.
