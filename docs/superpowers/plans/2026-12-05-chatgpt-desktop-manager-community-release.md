# ChatGPT Desktop Manager 社区主题与公开发行实施计划

> **执行代理：** 开始实施时，必须逐任务使用 superpowers:subagent-driven-development 或 superpowers:executing-plans。任务用复选框跟踪。

**目标：** 在安全本地主题链之上增加受限社区来源，并发布不含旧项目的 AGPL-3.0 源码与 Windows 发行物。

**架构：** 社区 catalog 只提供固定来源元数据和校验值；下载结果必须经过 ThemeArchiveImporter。发布工作流构建 x64/ARM64、校验发行包并阻止 bak/ 文件进入版本库或资产。

**技术栈：** C#/.NET 10、WinUI 3、Windows App SDK、GitHub Actions、Inno Setup。

**设计稿：** [docs/superpowers/specs/2026-12-05-chatgpt-desktop-manager-design.md](../specs/2026-12-05-chatgpt-desktop-manager-design.md)

## Windows delivery revision

The owner selected unsigned `Setup.exe` for distribution and `protable.zip` for testing. Both carry the same self-contained WinUI app, built for x64 and ARM64. Setup selects the native payload and installs to Program Files. The test ZIP has an executable in each architecture folder and keeps the manager's test data beside the executable.

- [x] Publish the unpackaged app. Read the version from its assembly and use separate portable and installed data directories.
- [x] Wire scheduled and elevated operations to the Program Files installation. Configure protocol registration, notification activation and uninstall cleanup.
- [x] Build the bilingual installer, the test ZIP and SHA-256 sums. Wire CI and Settings to the new artifacts.
- [x] Verify a native x64 portable launch.
- [ ] Verify installed registration, scheduled execution and uninstallation in an interactive session. Verify native ARM64 and live ChatGPT operations.

Local verification for `0.1.0.39` passed 254 x64 tests and 13 release guard cases. All 948 installer payload files matched the test ZIP by SHA-256. On Windows build 19044, the portable app displayed its version in Settings and saved preferences under `test-data`.

## 全局约束

- 只支持 Windows；优先服务个人用户。
- 新项目采用 AGPL-3.0；旧项目仅留本机，绝不推送到 GitHub。
- 不复用或发布旧项目代码、资产、脚本、二进制、测试或管理器状态。
- 社区主题不得接受任意 URL；固定来源、元数据和哈希均需核验。
- 不兼容或迁移旧主题包；社区来源必须提供新 importer 支持的 schema，否则关闭在线入口。
- 社区包下载后必须调用本地安全主题导入器，不得直接应用。
- 管理器构建、验收和发行均采用无签名方案。
- AGPL-3.0 源码可先行发布。二进制通过 `Setup.exe` 发行，`protable.zip` 用于便携测试。
- 首版考虑资源使用；不做性能基线、对比或验收。
- 本计划只构建和审核发行流程，不授权实际公开发布或推送 GitHub。

## 重点失效条件

1. 社区源域名、HTTPS、manifest 版本或包哈希变化。停止下载，不跟随任意重定向。
2. catalog 指向的包通过哈希但包含恶意内容。仍须由主题导入器完整校验。
3. 工作流意外获得写仓库权限或发布权限。CI 只用构建和测试所需的最小权限。
4. bak/ 误加入版本库、源码归档或二进制压缩包。发行检查必须阻断。
5. 测试机无法运行安装器或便携测试包。记录系统版本、架构、错误和影响范围。

---

### 任务 1：固定社区 catalog 契约与来源决策

**文件：**
- 新建：docs/decisions/0002-community-theme-source.md
- 新建：src/ChatGPTDesktopManager.Core/Community/CommunityThemeEntry.cs
- 新建：src/ChatGPTDesktopManager.Application/Community/CommunityThemeDownloadService.cs
- 新建：src/ChatGPTDesktopManager.Windows/Community/CommunityThemeEndpoint.cs
- 新建：tests/ChatGPTDesktopManager.Application.Tests/CommunityThemeDownloadServiceTests.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/CommunityThemeEndpointTests.cs

**接口：**
- CommunityThemeEntry 包含稳定 id、版本、显示名、固定来源标识、下载 URI、SHA-256、审核状态、兼容 schema。
- ICommunityThemeCatalog.GetAsync(CancellationToken cancellationToken) : Task<CommunityCatalog>。
- catalog 网络来源由应用配置决定；entry 不能覆盖 host allowlist。

- [x] **步骤 1：** 写测试：拒绝非 HTTPS、非允许主机、重复 id、无哈希、未知 schema 和异常版本。
- [x] **步骤 2：** 运行 Windows.Tests，确认重复 JSON 字段的回归测试失败。
- [x] **步骤 3：** 对照 DreamSkin.cc 公开的归档格式和版本链接，确认其格式与新主题 schema 不兼容。
- [x] **步骤 4：** 在 decision 记录来源要求和失效策略。URI 只能携带已校验版本 ID；不得携带任意 URL、路径、命令或静默应用参数。来源或新 schema 不可验证时保留本地导入，关闭在线入口。
- [x] **步骤 5：** 重跑测试并提交 catalog 契约。

DreamSkin.cc served the gallery and its theme format guide over HTTPS. An importer fixture rejects that archive layout. Catalog fixtures cover non-HTTPS URLs, missing hashes, invalid versions, and independent theme ID and version ID duplicates. The duplicate JSON field test failed before the parser fix. A live source that serves the manager's format still needs approval. [Community theme source decision](../../decisions/0002-community-theme-source.md)

### 任务 2：社区下载接入安全导入链

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Community/CommunityThemeDownloadService.cs
- 新建：src/ChatGPTDesktopManager.Windows/Community/CommunityUriActivationHandler.cs
- 新建：src/ChatGPTDesktopManager.App/ViewModels/CommunityThemesViewModel.cs
- 新建：src/ChatGPTDesktopManager.App/Views/CommunityThemesPage.xaml
- 新建：tests/ChatGPTDesktopManager.Application.Tests/CommunityThemeDownloadServiceTests.cs

**接口：**
- CommunityThemeDownloadService.DownloadAndValidateAsync(CommunityThemeEntry entry, CancellationToken cancellationToken) : Task<ValidatedTheme>。
- CommunityUriActivationHandler 只接受 schema-valid 的版本 ID，并显示原生确认；不得从 URI 读取任意 host、路径或 shell command。
- 服务先验证来源、版本和完整包哈希，再调用 Appearance 模块的 IThemeArchiveImporter。
- 下载成功不等于应用主题；用户仍须在本地预览后单独确认应用。

- [x] **步骤 1：** 写测试：hash 不符、重定向到外域、大小超限、catalog 过期或主题 schema 不兼容均拒绝；无失败包进入主题库。
- [x] **步骤 2：** 运行 Application.Tests，确认失败。
- [x] **步骤 3：** 实现版本 ID 激活、原生确认、下载、固定 host 校验、摘要比对和安全导入委托；拒绝重定向；社区模块不持有 CDP 接口。
- [x] **步骤 4：** 覆盖成功预览、下载取消、catalog 不可用和恶意压缩包；测试全过。
- [x] **步骤 5：** 提交社区列表和下载流程。

An isolated x64 WinUI test used an in-memory catalog and package transport with the production archive importer and local theme store. It exercised version selection, the confirmation dialog, cancellation, wallpaper preview, and rejection of an archive containing an undeclared entry. Setup-installed URI activation and a live approved catalog still require validation.

A failed catalog request now retains the linked version for the next explicit load. An isolated x64 WinUI test used an expired catalog fixture and verified that retry selected the linked version without requesting a package.

Windows added a slash before the query when it delivered the URI to an unpackaged x64 test app. The parser accepts both forms and validates the version ID. With a temporary protocol scheme, cold and warm links reached the same window, and a link with an extra query parameter never selected a theme. The test removed the temporary scheme afterward.

### 任务 3：防止本机旧项目进入 GitHub 与发行包

**文件：**
- 修改：.gitignore
- 新建：scripts/Verify-PublicRelease.ps1
- 新建：tests/release-guard/Verify-PublicRelease.Tests.ps1
- 检查：LICENSE

**接口：**
- Verify-PublicRelease.ps1 接受 RepoRoot、ArtifactPath；任一 bak/ 已跟踪文件、发行归档含 bak/、缺少 AGPL-3.0 LICENSE 或缺少忽略规则时返回非零。
- 脚本只读 Git 索引、当前提交的历史和发行归档，不删除、移动或读取用户 bak/ 内容。

- [x] **步骤 1：** 写行为测试：临时 Git 仓库含已跟踪 bak 文件时失败；仅有忽略规则时通过；发行 ZIP 含 bak 路径时失败；缺 LICENSE 时失败。
- [x] **步骤 2：** 运行 PowerShell 行为测试，确认至少三种违规 fixture 被拒绝。
- [x] **步骤 3：** 实现检查脚本；保留根忽略规则 /bak/；不把任何原项目代码复制到测试 fixture。
- [x] **步骤 4：** 对当前仓库运行脚本，确认 bak/ 未跟踪且忽略生效；对合成违规 fixture 再运行，确认非零退出。
- [x] **步骤 5：** 提交发布保护脚本。

The guard checks embedded source and Windows package archives inside a candidate. Synthetic fixtures verify valid nested source, case-insensitive legacy paths in the index and inside packages, and a malformed embedded MSIX. The guard passed the local candidate containing the source ZIP and both Windows packages.

The guard now checks history reachable from the release commit. A synthetic fixture added a `BaK/` file and removed it in a later commit. The former guard accepted the clean index. The updated guard rejects that history and shallow checkouts. CI fetches full history. All 13 guard cases and the `0.1.0.35` candidate archive passed locally. [Checkout history settings](https://github.com/actions/checkout/blob/v6/README.md)

### 任务 4：Windows CI 构建和测试矩阵

**文件：**
- 新建：.github/workflows/ci.yml
- 修改：scripts/Verify-PublicRelease.ps1

**接口：**
- CI 在 Windows runner 构建 x64 与 ARM64，并运行适用测试。
- 构建与测试任务使用只读权限。获批的版本标签触发独立的发行任务，该任务仅使用发布所需的仓库写权限。

- [x] **步骤 1：** 写工作流验收检查：两种架构都构建；测试失败会阻断；release protection 失败会阻断；权限最小化。
- [x] **步骤 2：** 用当前 GitHub Actions 官方文档核对 Windows matrix、.NET SDK、artifact 和 permissions 语法；记录所用 action 版本策略。
- [x] **步骤 3：** 创建 CI workflow；固定第三方 actions 的安全引用策略。发行任务使用工作流令牌发布已验证的资产。
- [ ] **步骤 4：** 在分支运行 x64/ARM64 构建、相关测试及 release guard；确认失败任务阻断总结果。
- [x] **步骤 5：** 提交 CI 工作流。

GitHub documents separate Windows x64 and ARM64 runner labels. The workflow grants read-only source access, disables checkout credential persistence, and pins both setup actions to full commit IDs. The .NET setup step requests the matrix architecture. Before tests, MSBuild reports the running SDK architecture and the job checks it against that request. [Hosted runner labels](https://docs.github.com/en/actions/reference/runners/github-hosted-runners) · [Pinned .NET action inputs](https://github.com/actions/setup-dotnet/blob/0f4a354dd5547a28c70b7853dbd95d5b67886e73/action.yml)

Actionlint 1.7.12 accepted the workflow. Local runs of its PowerShell commands passed the x64 SDK check, 184 x64 tests, 10 release guard cases, and unsigned packaging and archive checks for both architectures. The SDK check rejected an ARM64 job using the local x64 SDK. The source and test commands returned nonzero for a tracked synthetic legacy path and an intentional failing test. The hosted matrix and native ARM64 execution remain open. [GitHub Actions exit handling](https://docs.github.com/en/actions/reference/workflows-and-actions/workflow-syntax#exit-codes-and-error-action-preference)

### 任务 5：AGPL 公开源码与无签名发行

**文件：**
- 新建：docs/RELEASING.md
- 新建：docs/SECURITY.md
- 修改：Readme.md
- 检查：LICENSE 中完整 AGPL-3.0 文本与项目版权声明

**接口：**
- 发行物包括架构、版本、哈希、签名状态、最低系统版本和更新说明。
- 用 `protable.zip` 测试普通启动与便携功能。用 `Setup.exe` 验证安装、升级与系统集成。

- [x] **步骤 1：** 写发行文档验收：AGPL-3.0 源码义务、依赖许可证与 notices、x64/ARM64、hash 校验、签名状态和用户数据说明均明确。
- [x] **步骤 2：** 落实管理器无签名决策并记录安装器与便携包的验收方法。[无签名发行决策](../../decisions/0004-release-signing.md)
- [x] **步骤 3：** 完成 README、SECURITY、RELEASING 和第三方许可证清单；确认公开源码只含新项目文件。
- [x] **步骤 4：** 生成仅供本地评审的发行候选包；运行 release guard、文件清单和哈希核验；不发布、不推送。
- [ ] **步骤 5：** 完成 `Setup.exe` 实机安装和升级验收。源码发行可独立推进，公开发布仍需用户另行授权。

The `0.1.0.39` delivery build carries the AGPL-3.0 license and third-party notices in each architecture's app payload. Both architectures publish with the .NET and Windows App SDK runtimes and the app resources. The final install and upgrade checks use the [native acceptance procedure](../../RELEASING.md#native-acceptance-before-binary-release).

The owner approved publishing `v0.0.1`. The tag workflow gates publication on the x64 and ARM64 matrix, the disposable x64 installer check and the source archive guard. It publishes Setup, corresponding source and SHA-256 checksums, with the portable ZIP available as a test artifact.

During the earlier `0.1.0.28` MSIX spike, a clean source restore triggered WinUI error `WMC1006` from a deep extraction path. The same source and dependencies built from a shorter path. All 213 x64 tests and both architecture archive checks passed for that candidate. [Windows path length limits](https://learn.microsoft.com/windows/win32/fileio/maximum-file-path-limitation)

## 阶段验收

- 社区包从固定来源下载，并经哈希与本地新 schema 导入器双重校验；不兼容旧主题包格式。
- CI 构建 x64/ARM64；测试、架构检查或 bak/ 检查失败会阻断候选发行物。
- 根许可证为 AGPL-3.0；Git 索引与发行归档都不含 bak/。
- 发布记录注明无签名状态，公开发布须获授权。
