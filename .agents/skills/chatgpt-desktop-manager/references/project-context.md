# Project Context

Snapshot date: 2026-12-05.

## Product identity

The root `Readme.md` describes a Windows-only, one-stop manager for the ChatGPT desktop application. It names installation friction, wallpaper customization, and update behavior as user problems.

The two source projects target the same installed app. `bak/chatgpt-installer/src-tauri/src/constants.rs` identifies the official package as `OpenAI.Codex` and names the downloaded packages `ChatGPT-x64.msix` and `ChatGPT-arm64.msix`. The installer process code and Dream Skin's `windows/scripts/common-windows.ps1` operate on the registered `OpenAI.Codex` package and its `ChatGPT.exe` process. Do not treat the words “ChatGPT” and “Codex” as evidence of two separate Windows apps.

## Existing capabilities

### ChatGPT installer

`bak/chatgpt-installer` uses Tauri 2, a Rust backend, and a React 19/TypeScript frontend with Fluent UI React v9. Its README describes official-source downloads, resumable transfers, package and publisher verification, architecture detection, MSIX installation, elevation when required, uninstall options, automatic update scheduling, settings, and diagnostic logs. `src/installer.ts` keeps ChatGPT update status (`autoUpdate`) separate from installer self-update status (`selfUpdate`); `src-tauri/src/cmds.rs` exposes separate controls for both.

### Codex Dream Skin

`bak/Codex-Dream-Skin/windows` uses PowerShell orchestration, a Node.js CDP injector, and a Windows tray interface. It manages wallpapers and saved themes, imports validated theme archives, applies themes to the live renderer, and restores the official appearance. It also has a C# theme manager: the core library targets .NET 8, and its tray app targets .NET 8 for Windows with WinForms. Its documented safety model avoids modifying WindowsApps, `app.asar`, and application signatures; it validates package and process identity and supports rollback.

## Known CDP security limit

The Windows Dream Skin README states that CDP binds to 127.0.0.1 but has no authentication; same-machine processes can connect while the port is open. Pause does not close the debugging port. The user chose to keep theme injection with explicit risk disclosure, while preserving the existing ChatGPT profile. Require opt-in, a visible port warning, and full restore/restart before reporting closure. If current app/runtime versions cannot expose CDP through the existing profile, disable injection; do not create an alternate profile, require a second sign-in, or bypass WindowsApps ACLs.

## User direction

- Derive one Windows product's feature requirements, safety boundaries, and acceptance criteria from both projects. Reimplement from scratch; reuse no source code, components, scripts, binaries, tests, or stored manager state.
- Fully refactor and combine their capabilities.
- Improve visual quality, performance, and resource use.
- Prioritize individual users.
- Include a manager toggle for the app's built-in updater and a recovery path for the local system policy.
- Keep an explicit uninstall option for clearing ChatGPT app data; preserve data by default and require separate confirmation before cleanup.
- Consider memory/background use and startup/interaction response from the first design and implementation. No performance benchmarks, cross-project comparisons, or numeric acceptance targets are required at this stage.
- Use native Windows Settings as the visual reference.
- Use phase-based scheduling; no fixed release date was given.
- Publish the new project as open source under AGPL-3.0.
- Distribute the unsigned manager as `Setup.exe`. Use `protable.zip` only for testing. Both carry self-contained x64 and ARM64 builds. Use the Setup-installed manager to test scheduling, registered links, notifications and elevation. See the [release and acceptance procedure](../../../../docs/RELEASING.md).
- Keep both original project trees local-only under `bak/`; do not add or push them to GitHub.
- The root README proposes C#/.NET 10 and Fluent 2; Node.js v24 is mentioned as a future option.
- The selected implementation direction is a clean C#/.NET 10 + WinUI 3 + Fluent 2 build with no code reuse. Use the old projects as requirements and safety references only.
- Approved internal structure is a modular monolith with MVVM, one process, and clear feature/layer boundaries.
- Do not migrate old manager settings, download cache, themes, wallpapers, or other manager state. Keep official ChatGPT login and conversation data by default; any explicit data-cleanup option requires a separate user confirmation.

Do not copy source code, UI components, scripts, binaries, tests, or old manager state from either project. Translate agreed capabilities and safety constraints into new acceptance criteria, then implement independently. Keep official ChatGPT login and conversation data untouched.

## Planning risks and open decisions

- OpenAI's current docs document `in_app_updates = false` in `requirements.toml`. On Windows, the local system policy path is `%ProgramData%\OpenAI\Codex\requirements.toml`; cloud-managed policy has higher precedence. The app's own updater can be disabled while Store, Intune, MDM, or other external deployment tools can still update the package. Personal users are the primary product audience, so verify the local-policy flow on a supported Windows build and confirm the app reports the setting as managed.
- Distinguish the official app's own update behavior, optional scheduled ChatGPT package updates, and the manager's self-update check; the existing installer models the last two separately.
- Consider resource use from the first implementation. The user declined baseline measurement, cross-project comparison, and performance acceptance targets; make no numeric improvement claims.
- Define clean uninstall and managed-policy rollback for the new app; no migration from old manager state is planned.
- Map each Windows capability to the unified UI and sequence complete feature coverage into releases.
- Confirm packaging, release artifacts, supported Windows versions, and x64/ARM64 acceptance from current project files before implementation.
