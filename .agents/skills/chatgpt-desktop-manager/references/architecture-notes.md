# Architecture Notes

Context7 and official documentation checked on 2026-12-05. Downloaded source pages are snapshots; refresh Context7 before making current API, compatibility, deployment, or version claims.

## Fluent 2 and Windows UI

Fluent 2 is a design system, not a C# UI framework. Its Windows guidance recommends WinUI. WinUI 3 is a native XAML UI layer shipped with the Windows App SDK and supports C#/.NET. The user selected **C#/.NET 10 + WinUI 3 (Windows App SDK), using Fluent 2 design guidance**; verify exact .NET 10 compatibility with the chosen Windows App SDK in foundation plan task 1.

The installer already uses Fluent UI React v9, which follows Fluent 2 design tokens. That is a web UI implementation hosted by Tauri, not native WinUI. Reusing the design language does not require reusing the React components.

The Context7 `.NET` result did not have version-indexed .NET 10 documentation and served current docs. Verify .NET 10 and Windows App SDK compatibility, packaging, and deployment together before selecting exact versions.

## Tauri and resource claims

Tauri 2 uses a Rust core and an operating-system WebView. On Windows it uses WebView2; the WebView runtime is not bundled into the application executable. This can keep the executable small, but it does not establish that total runtime memory is low or that a native rewrite will use less memory.

The user does not currently require cross-project benchmarks or performance acceptance targets. Design the new app for a short startup path, low idle work, no unnecessary helper processes or polling, nonblocking long operations, and bounded resource use. Do not claim a performance gain from the framework choice alone.

## ChatGPT app update control

OpenAI documents disabling the built-in desktop updater through a `requirements.toml` policy. For Windows local system policy, the documented path is `%ProgramData%\OpenAI\Codex\requirements.toml`. Put `in_app_updates = false` under `[features]`; do not put it in `config.toml`. Fully quit and reopen the app, then verify the managed indicator in Settings.

The local system file provides a device-managed route; cloud requirements have higher precedence and can override it. The policy blocks the app's own updater, while Store, Intune, MDM, and other external deployment tools can still update the package. Disabling the built-in updater makes the device owner responsible for timely security updates. A manager that edits the system file should request elevation, preserve unrelated settings, back up the previous file, and verify the app reports the setting as managed. Read [chatgpt-managed-app-updates.md](chatgpt-managed-app-updates.md) and [chatgpt-managed-configuration.md](chatgpt-managed-configuration.md) before planning this feature.

## Migration implications

- The user selected a clean WinUI 3 implementation in C#/.NET 10, with no reuse of old code or state. Reimplement installer verification, resumable download, elevation, update scheduling, CDP injection, tray operations, theme validation, and recovery behavior from requirements.
- Tauri remains a rejected alternative in the design record. Do not reopen that choice unless the user changes direction.

## Approved structure

Use a modular monolith with MVVM. Keep one Windows application, one process, and one release unit. Divide code by responsibility and feature so one feature can evolve without reaching into another feature's internals.

Suggested layers and boundaries:

1. App: WinUI Views, ViewModels, navigation, and composition at startup. Views render and bind state; ViewModels expose state and commands. Neither directly edits system files or controls processes.
2. Application: use cases and orchestration for installation, updates, appearance, policy, settings, and diagnostics. Define narrow contracts for outside operations.
3. Core: product rules, state models, validation, and result types. Keep independent of WinUI and Windows APIs.
4. Windows: implement contracts for MSIX, elevation, scheduled tasks, process/CDP, local files, and system policy.
5. Verification projects: add focused checks for core rules, use-case flows, and Windows integration boundaries as implementation proceeds.

Start with a few projects, not one assembly per feature. Keep feature code grouped within layers. Split a feature into its own project only when stable boundaries or build/dependency isolation justify the extra structure. Avoid microservices, a plugin host, and speculative generic frameworks. This leaves room to extend features without paying distributed-system or plugin-lifecycle costs.

MVVM separates screen state and interaction from visual markup. Microsoft's MVVM Toolkit docs describe ObservableObject for property notifications and RelayCommand / AsyncRelayCommand for commands; the asynchronous command can expose running and cancellation state for UI feedback. Evaluate CommunityToolkit.Mvvm during implementation planning; pin its version only after a current Context7 lookup. See [the extracted local notes](modular-monolith-mvvm.md).

## CDP security limit

The existing Windows Dream Skin README says its CDP endpoint binds to 127.0.0.1 but has no authentication. Other processes on the same machine can still connect while the debugging port remains open. The new UI must disclose this before opt-in and show an active-port warning. Pause only stops theme injection; full restore and a confirmed ChatGPT process exit are needed before reporting that the port is closed. Do not describe package/process identity checks as CDP authentication.

The same README/changelog records WindowsApps ACL failures, runtime builds that keep launch arguments but expose no listener, and Chromium 136+ requiring a non-default profile. The user chose to preserve the existing ChatGPT profile. Never create an alternate profile, ask for a second sign-in, or bypass ACLs; report injection unsupported on versions where the original profile cannot expose CDP.

## Downloaded documentation

See [source-index.md](source-index.md) for official URLs and local snapshots. Current API and compatibility questions still require Context7 queries, following the repository's `AGENTS.md` Context7 rule.
