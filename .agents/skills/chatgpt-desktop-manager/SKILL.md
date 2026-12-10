---
name: chatgpt-desktop-manager
description: Use when developing or testing ChatGPTDesktopManager for Windows, including package management, update controls, and live wallpaper and theme changes.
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

Before planning update control, read OpenAI's managed app updates and managed configuration guides in the [source index](references/source-index.md). Separate the app's built-in updater, external package deployment, and the manager's own update checks. On Windows, the documented local system policy file is `%ProgramData%\OpenAI\Codex\requirements.toml`; do not put `in_app_updates` in `config.toml`. Account for elevation, cloud-policy precedence, backup, and verified rollback.

Consider startup time, idle work, memory use, and interaction response from the first design and implementation. Keep startup initialization small, avoid unnecessary polling and helper processes, keep long work off the UI thread, and bound caches and parallel work. The user does not currently require performance benchmarks, cross-project comparisons, or numeric acceptance targets. Do not promise gains from framework choice alone.

Preserve the existing safety boundaries: do not modify WindowsApps, app.asar, or official signatures; protect authentication and user data; retain verified downloads, least-privilege installation, safe theme import, and reversible theme recovery unless the user approves a replacement.

CDP security limit. The Windows theme injector binds to loopback without authentication. While the listener is open, another process on the same machine can read or control the renderer. Require explicit opt-in. Queue the warning when the recovery record is written before activation, then keep it visible through scrolling, navigation, pause, and restore. Only report closure after confirming that every ChatGPT process has exited.

Use the current ChatGPT profile for the primary flow. Offer the separate wallpaper profile only as an explicit fallback with a separate-data and sign-in warning. Respect WindowsApps ACLs. Only the explicit enable action may launch the debugger session, after verifying ChatGPT is fully closed. Apply, pause, resume, and restore must preserve the running ChatGPT process. Keep Restore available in the debugger warning even when no theme is selected. Settle pending slider changes before Restore so cancellation during the process check preserves matching UI, stored, and live values. Let the live tint commit finish within its renderer deadline after the slider value is saved. Exposing Cancel at that point can roll back the renderer while leaving the saved value unchanged. Once a live restore starts clearing stylesheets, allow both clears to finish within the renderer deadline so a late cancellation cannot strand one sheet. If a clear is rejected and the session stays usable, attempt the other clear and offer a same-session Restore retry. After the user fully quits ChatGPT, restore clears the recovery record and leaves ChatGPT closed.

For wallpaper work, read [CDP compatibility](../../../docs/decisions/0003-cdp-compatibility.md). Keep a single theme-aware tint with alpha `(100 - transparency) / 100`. Adjust tint independently of the image transfer and decode. Run tint writes and wallpaper verification off the UI thread because CDP requests check Windows process and listener ownership synchronously. Bound the wait for foreground restoration so a stalled window cannot prevent the renderer readiness check. Retry tint verification briefly when a route switch hides the active surface. Verify computed alpha against the value requested by the manager, since a stale stylesheet can still produce internally consistent paint. After the full probe decodes the image, confirm the root still paints that image and recheck tint and structural paint. When the user reapplies the same wallpaper, verify paint on the current route before reusing the image, including when the transparency changes. Keep slider-only checks free of image decode. Preserve the saved transparency if live verification fails. Offer an Apply retry when the verified connection remains open. When a white layer recurs, identify its visible element or pseudo-element before changing selectors. Verify selector matches against the installed build's markup through read-only inspection. Upstream selectors can describe a different shell build. In the headless fixture, check the affected layer's computed paint after apply and restore. A successful wallpaper probe alone can miss a layer outside its selector list.

Honor the requested test mode. Use the [headless wallpaper regression](../../../docs/RELEASING.md#headless-wallpaper-regression) to check compiled styles and probes without launching either app. Keep the multi-megabyte PNG fixture to catch Chromium dropping a long data URL declaration. Leave `DESKTOP_MANAGER_WALLPAPER_SCREENSHOTS` unset in headless runs because it enables a WPF window. During authorized desktop testing, use the [signed-in wallpaper regression](../../../docs/RELEASING.md#signed-in-wallpaper-regression) to verify paint, tint-only updates, process continuity, and recovery.

Check structural background, backdrop filter, and generated pseudo-elements when a composer or task panel still obscures the wallpaper. Open the task's Changes pane and inspect the file cards, sticky headers, and shadow DOM diff surfaces. If shadow styles derive their paint from an inherited token, scope that token to the diff host and check that changed lines stay distinguishable. Reproduce the installed element and its official paint in the fixture, then verify applied and restored paint. In signed-in tests, record paint values and process continuity without collecting conversation or account text.

Recheck cancellation after writing the recovery record and queuing the debugger warning, before the activation call. If activation is skipped, clear its record only after Windows confirms every ChatGPT process has exited. If cancellation arrives after activation, keep the record for Restore. Bound the wait for startup listener probes by the startup deadline and discard late probe results.

After a live tint failure with a successful save, keep the saved value for both explicit Apply and Pause followed by Resume. Regression tests should first confirm the previous tint was restored, then confirm Resume uses the saved value in the same session.

Delegate clearly scoped, independent tasks to subagents when the current request calls for delegation. A subagent can add and run headless regressions from the observed markup while the main agent fixes CSS and operates the live desktop. Give parallel code changes disjoint file scopes.
