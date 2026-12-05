# ChatGPT Desktop Manager 应用内更新策略实施计划

> **执行代理：** 开始实施时，必须逐任务使用 superpowers:subagent-driven-development 或 superpowers:executing-plans。任务用复选框跟踪。

**目标：** 提供可恢复的本机开关，控制 ChatGPT 应用内置更新器，并准确显示重启、生效和云策略覆盖状态。

**架构：** Application 定义 TOML 编辑与策略用例；Windows 层实现精确备份、提权写入和恢复；WinUI 只呈现状态与确认步骤。

**技术栈：** C#/.NET 10、WinUI 3、Windows App SDK、TOML 解析器（Context7 核验后选择）、xUnit v3。

**设计稿：** [docs/superpowers/specs/2026-12-05-chatgpt-desktop-manager-design.md](../specs/2026-12-05-chatgpt-desktop-manager-design.md)

## 全局约束

- 只支持 Windows；优先服务个人用户。
- 新项目从零实现；旧项目不得复制或推送。
- 写入路径为 %ProgramData%\OpenAI\Codex\requirements.toml。
- 关闭应用内更新时写入 [features] 下 in_app_updates = false；不写 config.toml。
- 保留未知字段、既有策略值和原始文件快照；恢复时回到用户操作前的状态。
- 本机系统策略可能被云策略覆盖；写入成功不代表应用已生效。
- 必须让 ChatGPT 完全退出并重启，再由用户核实设置页 Managed 状态。
- 该策略只控制应用内更新；Store、Intune、MDM 等外部部署仍可能更新应用。
- 不提供绕过组织策略或关闭安全软件的功能。
- 首版考虑响应与后台占用；不做性能基线或性能验收。

## 重点失效条件

1. TOML 语法错误或文件编码异常。停止写入，原文件字节不变。
2. 文件缺失、已有文件为空或只有部分策略。正确创建节并保留其他内容。
3. 写入期间文件被其他管理工具改动。恢复时检测冲突，不覆盖后续更改。
4. UAC 被拒绝或写入权限不足。显示未生效，不留下半写入文件。
5. 云策略覆盖本机值或用户未重启 ChatGPT。显示待重启/未确认，不标成功。

---

### 任务 1：可保留其他内容的 TOML 编辑器

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Policy/IRequirementsTomlEditor.cs
- 新建：src/ChatGPTDesktopManager.Windows/Policy/RequirementsTomlEditor.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/RequirementsTomlEditorTests.cs

**接口：**
- IRequirementsTomlEditor.SetInAppUpdates(string document, bool? value) : string。
- value 为 false 时设置 [features].in_app_updates=false；null 表示删除该键并恢复“未设置”。

- [ ] **步骤 1：** 写测试：新文件、已有 features、重复键、未知键、注释、换行符、编码、无效 TOML；无关键解析后的值必须保持不变。
- [ ] **步骤 2：** 运行 Windows.Tests，确认编辑器测试失败。
- [ ] **步骤 3：** 使用 Context7 核验 TOML 库的解析、重复键和序列化行为；若不能保留未知字段，不得使用会静默丢弃字段的实现。选择并记录库与版本。
- [ ] **步骤 4：** 实现编辑器。解析失败、重复键或输入不完整时返回明确失败，不输出部分结果。
- [ ] **步骤 5：** 重跑测试；提交编辑器和依赖决策。

### 任务 2：策略快照、原子写入与精确恢复

**文件：**
- 新建：src/ChatGPTDesktopManager.Core/Policy/PolicySnapshot.cs
- 新建：src/ChatGPTDesktopManager.Application/Policy/IManagedUpdatePolicyStore.cs
- 新建：src/ChatGPTDesktopManager.Windows/Policy/ManagedUpdatePolicyStore.cs
- 新建：src/ChatGPTDesktopManager.Windows/Policy/IPrivilegedFileWriter.cs
- 新建：tests/ChatGPTDesktopManager.Windows.Tests/ManagedUpdatePolicyStoreTests.cs

**接口：**
- PolicySnapshot(bool FileExisted, byte[] OriginalBytes, string OriginalSha256)。
- IManagedUpdatePolicyStore.SetInAppUpdatesAsync(bool? value, CancellationToken cancellationToken) : Task<PolicySnapshot>。
- IManagedUpdatePolicyStore.RestoreAsync(PolicySnapshot snapshot, CancellationToken cancellationToken) : Task。
- IPrivilegedFileWriter 原子替换单个目标文件；提权仅在写入 ProgramData 时请求。

- [ ] **步骤 1：** 写测试：不存在的原文件恢复为不存在；既有文件恢复为完全相同字节；非相关设置仍保留；并发变更拒绝覆盖；失败写入无半文件。
- [ ] **步骤 2：** 运行 Windows.Tests，确认快照和冲突测试失败。
- [ ] **步骤 3：** 按固定路径写入临时文件、验证 TOML、原子替换，并保存原文件快照。恢复前比较当前哈希；不匹配则要求用户处理冲突。
- [ ] **步骤 4：** 在临时目录注入文件系统与提权接口，覆盖授权拒绝、磁盘不足、并发改写和恢复失败；测试全过。
- [ ] **步骤 5：** 提交策略存储。

### 任务 3：开关状态与重启核验界面

**文件：**
- 新建：src/ChatGPTDesktopManager.Application/Policy/UpdatePolicyStatus.cs
- 新建：src/ChatGPTDesktopManager.Application/Policy/ManagedUpdatePolicyService.cs
- 新建：src/ChatGPTDesktopManager.App/ViewModels/ManagedUpdatePolicyViewModel.cs
- 修改：src/ChatGPTDesktopManager.App/Views/UpdatesPage.xaml
- 新建：tests/ChatGPTDesktopManager.Application.Tests/ManagedUpdatePolicyViewModelTests.cs

**接口：**
- UpdatePolicyStatus：Unmanaged、PendingRestart、EffectiveConfirmed、Overridden、Failed。
- ApplyDisableCommand 写本机策略后只能进入 PendingRestart。
- RestoreCommand 使用本次快照精确恢复。
- ConfirmManagedCommand 仅接受用户在 ChatGPT 重启后确认的 Managed 状态。

- [ ] **步骤 1：** 写状态机测试：策略写入不直接进入 EffectiveConfirmed；重启前不得确认；用户报告无 Managed 标识时不得显示已生效；恢复后显示 Unmanaged。
- [ ] **步骤 2：** 运行 Application.Tests，确认状态机测试失败。
- [ ] **步骤 3：** 实现命令、确认提示和状态转换；界面说明外部部署仍可更新应用，设备所有者仍需及时安装安全更新。
- [ ] **步骤 4：** 使用模拟策略存储测试成功、权限拒绝、无效文件、云策略覆盖、未重启和精确恢复。
- [ ] **步骤 5：** 在支持的 Windows 测试环境执行端到端验证：写入后完全退出/重启 ChatGPT，检查 Managed 状态，再恢复并确认原策略。
- [ ] **步骤 6：** 提交界面与策略流程。

## 阶段验收

- 只写入 requirements.toml；从不写 config.toml。
- 编辑失败时源文件保持不变。
- 恢复回原先值或原先未设置状态，且发现并发变更时不覆盖。
- UAC 拒绝、云策略覆盖或用户未重启均不会被报告为成功。

## Implementation checkpoint

The native WinUI switch reflects the last verified local policy. Turning it on requests a local block. Turning it off restores the policy previously saved by this manager. The displayed state stays at the last verified value during approval. Tests and an isolated UI Automation probe verified that cancellation and conflicts leave the switch in the correct state. The probe verified both supported localizations and used simulated policy commands.

Refresh and confirmation read the current policy. Detecting a changed policy clears the previous Managed confirmation. If the disabling revision is dated at or before the previous successful read, confirmation requires a restart after detection. Regression tests cover both prior switch states. Temporary-file tests detect changes that preserve the timestamp. An isolated x64 WinUI probe verified that a backdated edit kept the switch on and required a simulated restart before confirmation.

The editor uses Tomlyn 0.20.0 to validate the TOML document and locate the edited value by its syntax span. The original text supplies the surrounding settings and formatting. [Tomlyn syntax model](https://github.com/xoofx/tomlyn/blob/0.20.0/doc/readme.md)

The journaled command uses the same policy bytes to check a prepared journal and to authorize the atomic write. Temporary-file tests simulated a disk-full error before the policy write, a concurrent edit during a retry, and an interruption after restore. A conflicting retry preserved both the external edit and the original journal. A retry after restore cleared the leftover journal and kept the restored bytes.

An isolated x64 WinUI probe exercised the native switch with the journaled command against temporary policy files. It displayed the conflict while preserving the switch state, resolved the conflict message in English and Simplified Chinese, and restored the original bytes after the fixture conflict was resolved.

The manager validates a saved backup before changing or clearing either file. Regression tests cover a null or malformed backup, missing or duplicate fields, and saved bytes that disagree with the recorded checksum. The native x64 switch rejected disable and restore attempts with an invalid backup, kept the switch state, and preserved both temporary files. The failure message resolved in English and Simplified Chinese. Supplying the valid fixture backup allowed a subsequent restore to recover the original bytes.

Installed verification requires a manager installed through `Setup.exe` and a compatible ChatGPT test environment. Exercise UAC, verify that ChatGPT shows Managed after restart, and restore the original policy byte for byte. [Native acceptance procedure](../../RELEASING.md#native-acceptance-before-binary-release)
