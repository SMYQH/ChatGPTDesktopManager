---
name: chatgpt-desktop-manager
description: Use when planning, redesigning, migrating, integrating, or implementing the Windows ChatGPT desktop manager that combines installation management with Codex-era theme features.
---

# ChatGPT Desktop Manager

Treat ChatGPT and Codex as capabilities of one Windows desktop app, not separate target applications. Verify package identity and executable names in source before drawing product boundaries.

Confirmed direction: prioritize individual users and include a reversible manager control for `in_app_updates` through the documented local system policy path.

Uninstall may offer explicit ChatGPT app-data cleanup; preserving app data is the default, and cleanup requires a separate confirmation.

The new public project uses AGPL-3.0. Keep the old source projects under local-only `bak/`; never add or push them to GitHub.

Distribute the unsigned manager as `Setup.exe`. Use `protable.zip` for portable testing, with per-extraction state in `test-data`. Keep official ChatGPT package verification in both builds. Read the [release guide](../../../docs/RELEASING.md) for build and acceptance steps.

Read [project-context.md](references/project-context.md) before scope or migration decisions. Read [architecture-notes.md](references/architecture-notes.md) before choosing the .NET, WinUI, Fluent, or Tauri architecture. Use [source-index.md](references/source-index.md) to find offline snapshots and their official sources. Use the upstream links from a public checkout that lacks local documentation snapshots.

The selected direction is a clean implementation in C#/.NET 10 + WinUI 3 + Fluent 2, with no source-code reuse or compatibility migration. Use both existing projects only to inventory capabilities, safety constraints, rollback behavior, and acceptance criteria. Reimplement agreed behavior from scratch; do not copy their code, UI components, scripts, binaries, tests, or old manager settings/themes. Never migrate or erase official ChatGPT login and conversation data silently. If explicit app-data cleanup is retained as an uninstall option, preserve data by default and require a separate confirmation.

Approved internal architecture: a modular monolith with MVVM. Keep one Windows app and process, with clear feature and layer boundaries. Organize features inside a small solution; avoid microservices, a plugin host, and one project per feature until a real need appears. Read [modular-monolith-mvvm.md](references/modular-monolith-mvvm.md) before architecture or project-structure decisions.

Fluent 2 is a design system; Microsoft's Windows guidance points to WinUI. Verify current .NET and Windows App SDK compatibility through Context7 before API or version claims.

Before planning update control, read [chatgpt-managed-app-updates.md](references/chatgpt-managed-app-updates.md) and [chatgpt-managed-configuration.md](references/chatgpt-managed-configuration.md). Separate the app's built-in updater, external package deployment, and the manager's own update checks. On Windows, the documented local system policy file is `%ProgramData%\OpenAI\Codex\requirements.toml`; do not put `in_app_updates` in `config.toml`. Account for elevation, cloud-policy precedence, backup, and verified rollback.

Consider startup time, idle work, memory use, and interaction response from the first design and implementation. Keep startup initialization small, avoid unnecessary polling and helper processes, keep long work off the UI thread, and bound caches and parallel work. The user does not currently require performance benchmarks, cross-project comparisons, or numeric acceptance targets. Do not promise gains from framework choice alone.

Preserve the existing safety boundaries: do not modify WindowsApps, app.asar, or official signatures; protect authentication and user data; retain verified downloads, least-privilege installation, safe theme import, and reversible theme recovery unless the user approves a replacement.

CDP security limit: the existing Windows theme injector binds loopback but has no authentication. A same-machine process can still read/control the renderer while the port is open. Never describe CDP as authenticated. Require explicit opt-in and a visible active-port warning; Pause does not close the port. Only report closure after full restore/restart confirms all ChatGPT processes exited.

Profile compatibility limit: preserve the user's existing ChatGPT profile. Never create or switch to a separate user-data profile or require a second sign-in for theme injection. If the current app/runtime cannot expose CDP with the existing profile, disable injection and explain why; never bypass WindowsApps ACLs.
