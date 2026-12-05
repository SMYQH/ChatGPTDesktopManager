# ChatGPT Desktop Manager 实施路线图

> **执行代理：** 开始实施时，必须逐任务使用 superpowers:subagent-driven-development 或 superpowers:executing-plans。任务用复选框跟踪。

**目标：** 从零构建一个 Windows 桌面管理器，统一管理 ChatGPT/Codex 桌面应用的安装、更新、外观和诊断。

**架构：** C#/.NET 10 + WinUI 3 + Fluent 2。采用 MVVM 模块化单体，单进程、单发行单元，按功能和依赖方向划界。

**技术栈：** C#、.NET 10、WinUI 3、Windows App SDK、Fluent 2；CommunityToolkit.Mvvm 和 xUnit v3 作为候选依赖，版本与兼容性按基础架构计划核验。

**设计稿：** [docs/superpowers/specs/2026-12-05-chatgpt-desktop-manager-design.md](../specs/2026-12-05-chatgpt-desktop-manager-design.md)

## 全局约束

- 只支持 Windows；优先服务个人用户。
- 新项目从零实现 C#/.NET 10 + WinUI 3 + Fluent 2；不复制旧项目代码、组件、脚本、二进制、测试或管理器状态。
- ChatGPT 与 Codex 是同一 Windows 应用目标；安装包身份为 OpenAI.Codex，进程为 ChatGPT.exe。
- 支持 x64 与 ARM64；最低 Windows 版本需先核验。
- 新项目采用 AGPL-3.0。两个原项目保留在本机 bak/，绝不进入 GitHub 仓库或发行包。
- 不迁移旧管理器的主题、壁纸、设置或下载缓存。
- ChatGPT 包更新、管理器自身更新、ChatGPT 应用内更新分别建模。
- 应用内更新策略使用 OpenAI 文档规定的本机 requirements.toml 路径和 in_app_updates 键；保留原值并支持精确恢复。
- 卸载默认保留 ChatGPT 应用数据；清理需用户显式选择和二次确认。
- 首版从设计时考虑启动、后台活动、内存和交互响应；不做基线、跨项目对比或性能验收。
- CDP 无身份认证；同机进程可在端口开放时连接。主题注入需用户主动启用并持续显示风险；Pause 不关闭端口，完整恢复并确认进程退出后才报告关闭。
- 保留用户现有 ChatGPT profile，不要求第二次登录；原 profile 不支持 CDP 时禁用注入，绝不绕过 WindowsApps ACL。

## 重点失效条件

1. 包发布者、MSIX 身份或架构不符仍继续安装。由安装与更新计划覆盖。
2. 下载中断、内容变化或恢复点失效后误用不完整文件。由安装与更新计划覆盖。
3. TOML 格式异常、文件并发修改或云策略覆盖时误报策略已生效。由策略控制计划覆盖。
4. ChatGPT 未运行、进程身份不符、升级改变渲染接口，或 CDP 风险端口被误报关闭。由主题计划覆盖。
5. 恶意主题包、越界路径、超大图片或不安全 CSS 进入应用。由主题与社区计划覆盖。

---

## 工作流与依赖

~~~mermaid
flowchart LR
    A[基础架构与平台决策] --> B[安装与更新]
    A --> C[应用内更新策略]
    A --> D[本地主题与壁纸]
    B --> E[社区主题与发布]
    C --> E
    D --> E
~~~

各子计划可独立评审；发布计划依赖其余四份计划的验收结果。

| 阶段 | 计划 | 交付门 |
|---|---|---|
| 1 | [基础架构与原生外壳](2026-12-05-chatgpt-desktop-manager-foundation.md) | .NET 10 / WinUI 3 兼容与打包决策落文；x64、ARM64 构建通过；页面与依赖方向固定 |
| 2 | [安装与更新](2026-12-05-chatgpt-desktop-manager-install-updates.md) | 官方来源、包身份和签名校验；下载可恢复；安装、卸载和更新状态互不混淆 |
| 3 | [应用内更新策略](2026-12-05-chatgpt-desktop-manager-update-policy.md) | 写入、重启验证、策略恢复都能准确表达状态；无效或并发文件保持原样 |
| 4 | [主题与壁纸](2026-12-05-chatgpt-desktop-manager-appearance.md) | 本地主题导入、应用、暂停、恢复；失效时回到官方外观 |
| 5 | [社区主题与公开发行](2026-12-05-chatgpt-desktop-manager-community-release.md) | 固定来源、复用安全导入链；AGPL-3.0 公开源码与发行物检查通过 |

## 顺序与停止条件

- 先完成平台决策。若官方资料或模板无法支持用户指定的 .NET 10 + WinUI 3，停止实施并请用户决定是否调整技术栈。
- 安装、策略和外观模块只依赖基础架构契约，不直接调用彼此内部实现。
- 社区主题必须走本地主题的同一套验证和应用路径；不得建立绕过验证的快捷通道。
- 社区来源必须提供新主题 schema；若只提供旧格式，关闭在线入口，不增加兼容层。
- 部分官方应用版本不允许在原 profile 开启 CDP。此时保留本地主题库与壁纸管理，只显示注入不可用；不得切换到独立 profile。
- 管理器构建、验收和发行均采用无签名方案。AGPL-3.0 源码可先行发布。二进制通过 `Setup.exe` 发行，`protable.zip` 仅供测试。[无签名发行决策](../../decisions/0004-release-signing.md)
- 每阶段完成计划内验证后再进入下一阶段。该路线图不授权发布、推送或修改旧项目。

## 已下载的实现参考

离线官方文档、Context7 查询记录和来源索引位于 [项目 Skill](../../../.agents/skills/chatgpt-desktop-manager/SKILL.md) 与 [来源索引](../../../.agents/skills/chatgpt-desktop-manager/references/source-index.md)。实现时遇到版本、API 或 CLI 细节，仍按 AGENTS.md 使用 Context7 刷新。

## 路线图验收

- 五份子计划都有目标、输入约束、任务文件、接口、测试和验收命令。
- 整体功能矩阵覆盖设计稿第 5 节全部领域。
- 按阶段推进。性能纳入设计，免数值验收。
- 任一计划都不要求读取、打包或推送 bak/ 中的原项目。


## Implementation checkpoint

| Phase | Local evidence | Runtime or release work still open |
| --- | --- | --- |
| Foundation | Module-boundary tests and sanitized diagnostics for package, update, and policy operations. Isolated x64 WinUI verified adaptive navigation, keyboard interaction, light and dark themes, UI Automation labels and diagnostic copy with a simulated clipboard. An external UI Automation client confirmed Install progress and error announcements. The x64 portable delivery opened on Windows build 19044. | Manager Start activation after Setup, Windows clipboard, Narrator walkthrough, and native ARM64 execution. |
| Installation and updates | Official x64 and ARM64 files passed Windows trust checks on x64. A modified copy failed verification. The official x64 download resumed over HTTP Range and passed verification. Native WinUI exercised the separate uninstall confirmations, cache move rollback, and same-session resume with restart recovery disabled. A fresh process confirmed that recovery controls whether the HTTP request resumes. Deployment and removal were simulated. Regression tests cover deferral when ChatGPT reopens during a scheduled download and preflight space for a new or resumed download. Task Scheduler accepted validation of the daily definition. Catalog tests check the `Setup.exe` release offer. | Authorized installation and removal on a disposable test profile. The standard-package uninstall path requires explicit cleanup when Windows cannot preserve data. Validate in-place Setup upgrades, scheduled activation and notifications. |
| In-app update policy | TOML editing, journal conflict detection and exact restoration tested with fixtures. Native WinUI verified the localized switch, simulated approval and restoration, and required a fresh restart when an external edit carried an older timestamp. | Validate UAC, local system policy and ChatGPT's Managed label in an eligible test environment. |
| Appearance | Native WinUI verified wallpaper preview and import, including a PNG selected through the native picker. It also verified that a matching or unverifiable Dream Skin record blocks a new theme session. An isolated x64 walkthrough exercised all five commands through Explorer's native tray menu with a simulated renderer. Loopback tests cover stylesheet commands, document changes, timeouts, disconnects, and safe recovery. | Verify that current ChatGPT accepts the launch flags with the existing profile, visibly applies wallpaper, and restarts normally with the port closed. |
| Community and release | Isolated x64 WinUI verified a linked catalog version, native confirmation, cancellation, archive rejection, and preview through the local library. Verified downloads require the confirmed catalog entry. The release guard checks the Git index and nested source and package archives. Windows delivery produces `Setup.exe` and `protable.zip` for x64 and ARM64. | Approve a source for the new theme schema before enabling online downloads. Validate the registered URI after Setup and complete hosted native CI. |

The `0.1.0.39` portable candidate from `7fe36b9` passed x64 launch, settings persistence, PNG import and preview after restart, and isolation between two extractions. Direct invocation of Setup's link command passed cold activation, warm redirection and malformed-query handling. Both release formats rebuilt from the source ZIP. The x64 tests and release guard passed 254 and 17 cases respectively. Installed acceptance and native ARM64 need a test session with the required architecture and permissions. [Native acceptance](../../RELEASING.md#native-acceptance-before-binary-release) · [Platform decision](../../decisions/0001-platform-target-and-packaging.md) · [Community source decision](../../decisions/0002-community-theme-source.md) · [Renderer compatibility decision](../../decisions/0003-cdp-compatibility.md)

Windows VM setup and VM-dependent runtime checks are deferred. The verified source and unsigned candidate are available for local review.
