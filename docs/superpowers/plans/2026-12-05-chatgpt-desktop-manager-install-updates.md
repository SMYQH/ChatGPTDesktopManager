# ChatGPT Desktop Manager 安装与更新实施计划

> **执行代理：** 开始实施时，必须逐任务使用 superpowers:subagent-driven-development 或 superpowers:executing-plans。任务用复选框跟踪。

**目标：** 安全获取、验证、安装和更新 ChatGPT/Codex 桌面应用，并独立管理新管理器自身更新。

**架构：** Application 定义发布源、下载、校验和安装契约；Windows 项目封装网络、MSIX 与提权操作；App 展示可取消的操作状态。

**技术栈：** C#/.NET 10、WinUI 3、Windows App SDK、.NET HTTP/流 API；具体 MSIX 与 Authenticode API 在实现前按 Context7 和官方文档核验。

**设计稿：** [docs/superpowers/specs/2026-12-05-chatgpt-desktop-manager-design.md](../specs/2026-12-05-chatgpt-desktop-manager-design.md)

## 全局约束

- 只支持 Windows；优先服务个人用户。
- 从零实现；旧项目只作为功能、安全和验收参考，不复制任何代码或资产。
- ChatGPT 与 Codex 是同一应用目标；MSIX 身份 OpenAI.Codex，程序名 ChatGPT.exe。
- 支持 x64 与 ARM64；以官方元数据选择正确架构包。
- ChatGPT 包更新、管理器自身更新与 ChatGPT 应用内置更新必须分开。
- 官方包在身份、发布者、架构和签名核验全部通过前不得安装。
- 卸载默认保留 ChatGPT 数据；只有用户显式选中并二次确认，才清理应用数据。
- 新项目 AGPL-3.0；bak/ 原项目永不进入仓库或发行包。
- 首版考虑启动和资源占用；不设性能基准或跨项目验收。

## 重点失效条件

1. 官方源返回不受信任主机或重定向到不受信任主机。目录和下载器测试必须拒绝。
2. 续传时远端对象已变化，或服务器不支持字节范围。必须废弃不匹配的临时数据并从头下载。
3. 发布者、MSIX 包身份或架构不符。必须在安装前拒绝并给出可诊断错误。
4. 用户取消下载、提权或卸载清理。不得继续后台操作或删除数据。
5. 管理器自更新状态误改 ChatGPT 包更新设置。测试必须证明两者独立。

---

### 任务 1：官方发布目录与包模型

**文件：**
- 新建：src/ChatGPTDesktopManager.Core/Packages/PackageArchitecture.cs
- 新建：src/ChatGPTDesktopManager.Core/Packages/PackageRelease.cs
- 新建：src/ChatGPTDesktopManager.Application/Packages/IReleaseCatalog.cs
- 新建：src/ChatGPTDesktopManager.Windows/Packages/OpenAiReleaseCatalog.cs
- 新建：tests/ChatGPTDesktopManager.Core.Tests/PackageReleaseTests.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/OpenAiReleaseCatalogTests.cs

**接口：**
- PackageArchitecture：X64、Arm64。
- PackageRelease：版本、架构、下载 URI、大小、预期发布者、MSIX 身份、可选 SHA-256。
- IReleaseCatalog.GetLatestAsync(PackageArchitecture architecture, CancellationToken cancellationToken) : Task<PackageRelease?>。

- [x] **步骤 1：** 写测试：只接受 X64/Arm64；未知架构、非 HTTPS、非官方主机和异常包身份均不生成可安装的 PackageRelease。
- [ ] **步骤 2：** 运行两个测试项目，确认新测试失败。
- [ ] **步骤 3：** 只读检查旧项目中的发布元数据、主机和身份值；用当前 OpenAI 与 Windows 官方资料确认每个值。实现 Core 记录和 OpenAiReleaseCatalog，不移植旧实现。
- [x] **步骤 4：** 重新运行 Core.Tests 与 Windows.Tests；确认所有非法来源和身份用例被拒绝。
- [x] **步骤 5：** 提交发布目录和包模型。

### 任务 2：可恢复下载与文件完整性

**文件：**
- 新建：src/ChatGPTDesktopManager.Core/Packages/DownloadProgress.cs
- 新建：src/ChatGPTDesktopManager.Application/Packages/IPackageDownloadService.cs
- 新建：src/ChatGPTDesktopManager.Windows/Packages/ResumablePackageDownloadService.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/ResumablePackageDownloadServiceTests.cs

**接口：**
- DownloadProgress(long ReceivedBytes, long? TotalBytes, bool CanResume)。
- IPackageDownloadService.DownloadAsync(PackageRelease release, string destinationPath, IProgress<DownloadProgress> progress, CancellationToken cancellationToken) : Task。
- 临时文件与最终包分离；只有完整下载、长度匹配且最终校验完成后才原子改名。

- [x] **步骤 1：** 写测试：新下载显示单调进度；取消后保留可恢复临时文件；ETag/长度变化、错误 Range 响应和目标路径逃逸均拒绝继续。
- [ ] **步骤 2：** 运行 Windows.Tests，确认断点续传用例失败。
- [ ] **步骤 3：** 按当前 Context7 .NET HTTP 文档实现下载、Range/实体标识核验、取消和原子落盘；不引入未经评估的下载依赖。
- [x] **步骤 4：** 用本地测试 HTTP handler 覆盖成功、暂停续传、服务器不支持续传、截断和内容变更；测试全过。
- [x] **步骤 5：** 提交下载器。

### 任务 3：签名、包身份与架构验证

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Packages/IPackageVerifier.cs
- 新建：src/ChatGPTDesktopManager.Core/Packages/PackageVerificationResult.cs
- 新建：src/ChatGPTDesktopManager.Windows/Packages/WindowsPackageVerifier.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/WindowsPackageVerifierTests.cs

**接口：**
- IPackageVerifier.VerifyAsync(string packagePath, PackageRelease expectedRelease, CancellationToken cancellationToken) : Task<PackageVerificationResult>。
- PackageVerificationResult 包含验证通过与否、验证项和用户可读原因；不得包含私钥或完整凭据。

- [x] **步骤 1：** 写测试：发布者错、签名无效、包身份错、架构错、文件长度错、可用哈希不匹配时均拒绝。
- [ ] **步骤 2：** 运行 Windows.Tests，确认验证测试失败。
- [ ] **步骤 3：** 用 Context7 核验当前 Windows MSIX 与 Authenticode 验证 API。实现每项独立验证；校验未通过不得进入安装服务。
- [x] **步骤 4：** 使用有效测试包和篡改包运行集成测试；确认错误信息指出失败的验证项。
- [x] **步骤 5：** 提交验证器。

### 任务 4：安装、卸载与数据保留

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Packages/IChatGptPackageInstaller.cs
- 新建：src/ChatGPTDesktopManager.Windows/Packages/WindowsChatGptPackageInstaller.cs
- 新建：src/ChatGPTDesktopManager.App/ViewModels/InstallViewModel.cs
- 新建：tests/ChatGPTDesktopManager.App.Tests/InstallViewModelTests.cs
- 新建：tests/ChatGPTDesktopManager.Application.Tests/UninstallChatGptTests.cs

**接口：**
- IChatGptPackageInstaller.InstallAsync(string verifiedPackagePath, CancellationToken cancellationToken) : Task。
- IChatGptPackageInstaller.UninstallAsync(bool removeAppData, CancellationToken cancellationToken) : Task。
- 用户数据清理是独立确认步骤，不得由普通卸载隐式触发。

- [x] **步骤 1：** 写测试：默认卸载参数为 false；只有二次确认后才传入 true；取消 UAC 时不会标记安装成功。
- [ ] **步骤 2：** 运行 Application.Tests，确认默认保留和取消提权测试失败。
- [x] **步骤 3：** 实现最小权限安装流程；只在系统要求时请求提权；UI 显示将删除的数据范围与确认步骤。
- [ ] **步骤 4：** 在干净 Windows 测试环境验证安装、重复安装、卸载保留数据、显式清理和取消提权。
- [x] **步骤 5：** 提交安装与卸载流程。

### 任务 5：ChatGPT 更新与管理器自更新隔离

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Updates/ChatGptUpdateCoordinator.cs
- 新建：src/ChatGPTDesktopManager.Application/Updates/ChatGptUpdateMode.cs
- 新建：src/ChatGPTDesktopManager.Application/Packages/DownloadPreferences.cs
- 新建：src/ChatGPTDesktopManager.Application/Packages/IUserDownloadSettings.cs
- 新建：src/ChatGPTDesktopManager.Application/Packages/IDownloadCacheManager.cs
- 新建：src/ChatGPTDesktopManager.Windows/Packages/LocalDownloadCacheManager.cs
- 新建：src/ChatGPTDesktopManager.Application/Updates/ManagerRelease.cs
- 新建：src/ChatGPTDesktopManager.Application/Updates/ManagerUpdateMode.cs
- 新建：src/ChatGPTDesktopManager.Application/Updates/IManagerReleaseCatalog.cs
- 新建：src/ChatGPTDesktopManager.Application/Updates/IManagerUpdateInstaller.cs
- 新建：src/ChatGPTDesktopManager.Application/Updates/ManagerUpdateCoordinator.cs
- 新建：src/ChatGPTDesktopManager.App/ViewModels/UpdatesViewModel.cs
- 新建：src/ChatGPTDesktopManager.App/Views/UpdatesPage.xaml
- 新建：src/ChatGPTDesktopManager.App/Views/SettingsPage.xaml
- 新建：src/ChatGPTDesktopManager.App/ViewModels/SettingsViewModel.cs
- 新建：tests/ChatGPTDesktopManager.Application.Tests/UpdateSeparationTests.cs
- 新建：tests/ChatGPTDesktopManager.Application.Tests/DownloadPreferencesTests.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/LocalDownloadCacheManagerTests.cs

**接口：**
- ChatGptUpdateCoordinator 只使用 IReleaseCatalog、IPackageDownloadService、IPackageVerifier、IChatGptPackageInstaller。
- ManagerUpdateCoordinator 使用独立的 IManagerReleaseCatalog、IManagerUpdateInstaller 和更新状态；不得复用 ChatGPT 的发布目录、包身份或策略状态。
- UpdatesPage 管理 ChatGPT 包检查/计划；SettingsPage 管理器自身更新选项、缓存目录和日志入口。
- DownloadPreferences(string CacheDirectory, bool ResumeAfterRestart)；IUserDownloadSettings 读写它，不导入旧缓存路径或文件。
- ChatGptUpdateMode：Manual、NotifyDaily、DownloadAndInstallDaily；默认 Manual。
- ManagerUpdateMode 独立保存；IDownloadCacheManager.MovePausedDownloadAsync(string newDirectory, CancellationToken cancellationToken) : Task。
- IUserDownloadSettings.GetAsync(CancellationToken cancellationToken) : Task<DownloadPreferences>；SaveAsync(DownloadPreferences preferences, CancellationToken cancellationToken) : Task。

- [ ] **步骤 1：** 写测试：ChatGPT 自动更新默认关闭；管理器更新默认独立；切换 ChatGPT 定时模式不改管理器状态；默认缓存目录位于新管理器数据目录；无效路径和移动失败时原下载不变。
- [ ] **步骤 2：** 运行 Application.Tests，确认隔离测试失败。
- [x] **步骤 3：** 实现手动检查、每日提醒、每日下载并安装三种用户可控模式；默认 Manual。自动安装只在 ChatGPT 已退出、无需提权且空间充足时执行，否则提醒用户。管理器自更新走独立 catalog、身份和状态。设置可更改缓存目录；移动暂停下载时先核验空间和文件身份，不得迁移旧项目缓存。
- [x] **步骤 4：** 保留管理器的独立版本检查和手动发行页入口。仅识别新版稳定发行中已上传的 `Setup.exe`。
- [ ] **步骤 5：** 覆盖无更新、下载失败、验证失败、安装失败、取消，以及两种更新互不触发；运行全部相关测试。
- [x] **步骤 6：** 提交更新协调器、设置页与更新页。

## 阶段验收

- x64 与 ARM64 选择正确包；错误包在安装前被拒绝。
- 下载可暂停/取消并在远端对象未变时续传。
- 默认卸载保留数据；清理需独立选择与二次确认。
- ChatGPT 包更新、管理器自身更新、应用内更新策略没有共享状态变量或互相触发的命令。

## Implementation checkpoint

The manager downloaded the official ChatGPT `26.1123.13983.0` MSIX packages for x64 and ARM64. Windows trust, file length and package manifest checks passed for both on the x64 host. Windows trust rejected a same-length x64 copy with a modified payload byte. The probe exercised download and verification only.

Install and Updates report the specific verification check that failed. An isolated WinUI probe used Windows signature validation with a synthetic download. The invalid signature stopped deployment, removed the partial download and left the installed version visible. A separate size mismatch showed its own message and preserved an existing file. An out-of-process UI Automation client received each progress and failure status once.

The installation page shows Pause after a resumable transfer has saved bytes and Resume when the paused revision is still selected. The same action shows Cancel during checks and nonresumable transfers. Native WinUI verified both localized actions with a simulated deployment. A local HTTP fixture verified that a new downloader resumes bytes saved by cancellation. A separate probe requested the final 1 MiB of the official x64 MSIX. The reconstructed package passed Windows trust and matched the original SHA-256.

The scheduled update passes its final process check to the Windows installer. The installer checks again after verification and before requesting deployment. If ChatGPT has reopened, the manager keeps the verified download and takes the update-available notification path. Regression tests cover both the reopened and the still-closed paths. Windows also reports packages in use when deployment cannot proceed. [Microsoft MSIX deployment errors](https://learn.microsoft.com/windows/win32/appxpkg/troubleshooting)

Scheduled deployment also checks that ChatGPT is installed before downloading and after package verification. If another tool has removed it at either check, the run records no update and does not install it again. Regression tests simulate removal before and during download. Manual installation still supports a first install.

Scheduled transfer failures return a failed deployment status and reach the update-available reminder. Regression tests cover network, cache I/O, invalid responses, cache permissions, and transfer timeouts. A separate test covers caller cancellation. Windows notification delivery still needs a Setup-installed test.

A process restart probe used the signed ChatGPT `26.1123.13983.0` x64 MSIX. The first process cached the package and deferred deployment when the fixture reported ChatGPT in use. Fresh processes reverified Windows trust, metadata, and SHA-256 and reached simulated deployment with zero package download requests. The probe covered both settings for partial download recovery. It restarted the fixture processes and simulated the ChatGPT process check and deployment.

Windows Task Scheduler accepted the daily definition in validate-only mode with an isolated executable path. The check covered the current user's interactive token, least-privilege run level, noon trigger, execution time limit, and scheduled arguments. The native test also verified that saving Manual remains idempotent when no task exists. The host reports that condition as `FileNotFoundException` with HRESULT `0x80070002`. Actual registration, invocation of the installed executable and notification delivery still need an installed check. [Task Scheduler registration flags](https://learn.microsoft.com/windows/win32/api/taskschd/nf-taskschd-itaskfolder-registertaskdefinition)

An isolated registration attempt used a temporary task and a harmless executable. Task Scheduler returned `0x80070005` for the host's filtered built-in Administrator token. The follow-up confirmed that the temporary task was absent and the manager recognized the permission error. A WinUI probe simulated that error and verified that a failed save restores the previously saved mode and displays the specific message in English and Chinese. A simulated retry saved the new mode. Successful registration and notification delivery still require an eligible account and an installed test build. [Task Scheduler security contexts](https://learn.microsoft.com/windows/win32/taskschd/security-contexts-for-running-tasks)

Manual and scheduled installs share the disk-space check. It counts the remaining download bytes and an estimated staging allowance of twice the package size on the Windows system volume. If both use the same volume, it requires room for the sum. The installer checks staging space again before deployment and reports Windows disk-full errors. Regression tests cover shared and separate volumes, including a paused download that resumes after space becomes available. [Windows disk space API](https://learn.microsoft.com/en-us/dotnet/api/system.io.driveinfo.availablefreespace?view=net-10.0)

When the official download source fails, the Install and Updates pages still show the freshly read local ChatGPT version or confirm that ChatGPT is absent. They clear the previous install offer and show a localized message for the failure. Regression tests cover network errors, timeouts and invalid package metadata. Settings displays the installed manager version before checking the release catalog. An isolated x64 WinUI probe verified both language resources and the version text exposed through UI Automation with a simulated package version.

Install and Updates share one initial read of the installed ChatGPT package from Windows. The Check for updates action queries the official catalog. The pages show the download action for an available installation or update, and Install shows removal controls when ChatGPT is installed.

The manager reads the installed version before downloading. It skips the download if Windows already has an equal or newer package. If an external update wins during transfer, the UI shows the actual installed version and the scheduled run records no update. A removal attempt also clears the stale installation if another tool already removed ChatGPT. An isolated x64 WinUI probe verified all three transitions with simulated package services.

Settings uses the independent GitHub release catalog to offer manual upgrades when a newer stable release has an uploaded `Setup.exe`. The offer displays GitHub's SHA-256 when present and valid. Catalog tests cover source-only releases, incomplete uploads, empty installers, a mismatched asset URL, a 404 response, malformed or missing digests, and test ZIPs. Earlier x64 WinUI fixtures verified the filename, selectable checksum, release link and English and Chinese resources. Verify checksum and in-place upgrade behavior with a newer installed build before binary release. [GitHub release metadata](https://docs.github.com/en/rest/releases/releases#get-the-latest-release) · [GitHub release asset metadata](https://docs.github.com/en/rest/releases/assets)

The manual check reports the Windows build, matching package architecture and available storage on the configured download and Windows drives. The two drives share one reading when they are on the same volume. Installation checks the available space again before transfer and deployment. An isolated native x64 WinUI probe used the real Windows storage and installation queries and the official release catalog. It reported Windows build 19044 and ChatGPT `26.1123.13983.0` as both installed and available. It verified the platform label through UI Automation and checked English and Simplified Chinese resources. The probe created no cache, downloaded no package and left the installed app untouched.

Cache maintenance runs during package operations. It removes superseded partials with matching manager resume metadata for the same architecture. Once a replacement passes verification, it removes older packages whose manager receipt still matches their file metadata. A failed verification keeps the earlier package. Files without matching records and packages from other architectures are preserved. Locked files are retried on later package operations.

Both cleanup paths compare release versions before removing a file. A regression test downloaded and reused an older release in a temporary cache. The newer verified package and newer download checkpoint both remained available.

A transfer uses a separate staging file when an unrecognized file occupies its checkpoint path. The transfer can be cancelled, but cannot resume until its tracked checkpoint paths are available. Tests cover existing partial files, existing validators, rejected responses, and a conflicting file created while an HTTP request is in flight. A retry preserves the conflicting file and verifies the new download.

An isolated x64 WinUI test invoked the native uninstall controls. The default confirmation requested data preservation. A simulated refusal kept the installed version visible. Cancelling the separate cleanup confirmation sent no removal request and cleared the checkbox. Confirming cleanup sent an explicit data-removal request to the test installer.

The same test paused an HTTP fixture after writing 1 MiB. A conflicting destination file caused Settings to reject the cache move and retain the existing preference and files. Once the conflict was removed, Settings moved the partial file and its revision record together. Resume requested the remaining bytes with HTTP Range, and the reconstructed file matched the fixture payload. English and Simplified Chinese resources resolved for the cleanup prompt and cache failure. The test used simulated deployment and removal.

A follow-up native WinUI test disabled restart recovery in Settings and repeated Pause, cache relocation, and Resume in the same process. A fresh process used a full HTTP request with recovery disabled and requested the remaining bytes with recovery enabled. Both downloads reconstructed the fixture payload.

Manual installation requests UAC only after Windows returns `ERROR_ELEVATION_REQUIRED`. The installed manager command checks the original Windows user and revalidates the official package before retrying. Scheduled deployment uses the standard path and offers an update notification when deployment fails. Automated tests exercise exact error handling, cancellation, account mismatch and the retained install offer. The production entry point rejected malformed arguments and refused deployment in an unpackaged x64 build. An installed test build is required to validate the actual UAC prompt and consent paths. [Windows error codes](https://learn.microsoft.com/en-us/windows/win32/debug/system-error-codes--500-999-) [Per-user package deployment](https://learn.microsoft.com/en-us/uwp/api/windows.management.deployment.packagemanager.addpackageasync)
