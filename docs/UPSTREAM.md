# Upstream feature review

Compared the local v1.5.0 reference with [chatgpt-installer v1.7.3](https://github.com/zktww/chatgpt-installer/blob/bbf430d76fbf803afe9c93d49019c04726b33329/README_EN.md) at `bbf430d`. The manager implements applicable behavior in C# and WinUI 3.

| Upstream release | Changes in this manager |
| --- | --- |
| [1.5.1](https://github.com/zktww/chatgpt-installer/blob/bbf430d76fbf803afe9c93d49019c04726b33329/docs/release-notes-v1.5.1.md) | A 25-second read timeout and up to three retries with exponential backoff recover stalled downloads. Deployment prompts explain the effects of closing ChatGPT. Localized errors distinguish disk space, dependencies, prerequisites, registration, policy and service failures. |
| [1.6.0](https://github.com/zktww/chatgpt-installer/blob/bbf430d76fbf803afe9c93d49019c04726b33329/docs/release-notes-v1.6.0.md) | Up to four parallel requests, single-stream fallback, local MSIX picker and drop target, cache folder shortcut, optional cleanup after successful installation and a language choice effective on restart. |
| [1.7.2](https://github.com/zktww/chatgpt-installer/blob/bbf430d76fbf803afe9c93d49019c04726b33329/docs/release-notes-v1.7.2.md) | Headless checks and installs, quiet scheduled notifications, a shortcut to open ChatGPT, service and policy warnings, and interactive elevation for packaged services. The UI, CLI and scheduled tasks share diagnostic outcomes. |
| [1.7.3](https://github.com/zktww/chatgpt-installer/blob/bbf430d76fbf803afe9c93d49019c04726b33329/docs/release-notes-v1.7.3.md) | The upstream style fix covers Tauri and React. The manager uses native WinUI controls and its own resource dictionaries. |

## Downloads and verification

- The manager already checks the native OS architecture, current user's registered version, cache volume and deployment volume. It uses OpenAI's release metadata for version comparisons. A strong ETag identifies a revision during transfer.
- With at least 16 MiB remaining, a 1 MiB probe checks range support. Each subsequent request covers up to 4 MiB. Only consecutive bytes reach the checkpoint. After interruption, in-flight ranges may need downloading again. A changed revision invalidates the partial file.
- Local and downloaded files must pass Windows signature verification and manifest checks for identity, publisher, architecture and version. The manager uses native Windows trust APIs. It does not pin a certificate issuer by display name or start a PowerShell verification process.
- Keep-package defaults to on. Automatic cleanup after deployment requires a matching manager cache record. Local installation always preserves the selected file.

## Deployment and automation

- The installed manager can request same-account elevation for `0x800702E4` and `0x80073D28`. Its helper verifies the package again. Cross-account provisioning, machine-wide license imports and automatic service or policy changes remain outside the current-user deployment model.
- The manager reads `AppXSvc`, `ClipSVC` and `AllowAllTrustedApps` to warn about restrictions. A prerequisite error alone does not establish a policy block. See [Windows deployment errors](https://learn.microsoft.com/en-us/windows/win32/appxpkg/troubleshooting).
- Windows can report success while an older package still owns registration. Compare `deploy-version-target` with `deploy-version-after`. A pending update requires another registration attempt after ChatGPT and its packaged service exit. The interactive retry requests permission before closing the target package.
- Run `ChatGPTDesktopManager.App.exe --help` for command syntax. Silent installation requires explicit `--force-close` to interrupt work. Scheduled updates remain opt-in and never force closure or request elevation. Uninstall retains its separate data-loss confirmation.
- Diagnostic export accepts predefined events and typed values, excluding paths and free-form exception messages. The manager keeps its own GitHub release channel, installer, portable builds and SHA-256 checksums. Upstream distribution sites, WinGet identifiers and CI credentials belong to a separate product.
