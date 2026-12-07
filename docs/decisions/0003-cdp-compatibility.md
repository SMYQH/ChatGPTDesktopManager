# ChatGPT renderer compatibility

The current-profile mode requests a loopback debugger when Windows activates the official `OpenAI.Codex_2p2nqsd0c76g0!App` entry. The opt-in wallpaper profile uses a dedicated browser-data directory and launches the verified Store executable directly so the runtime receives the debugger and profile arguments. Either mode requires ChatGPT to be fully closed before launch. The manager leaves package files and WindowsApps permissions intact.

Read-only inspection of the installed x64 `26.1123.13983.0` package found the packaged Electron entry in `app/resources/app.asar` and `webview/index.html` in `app/resources/webview.asar`. The bootstrap builds the main page URL from `app://-` and `index.html`, with an optional internal route. The page CSP permits image data URIs. The renderer styles declare the app-shell main surface and its background token. The manager uses that surface for the image and a theme-aware tint. No installed app files or profile data were changed.

The connection requires the activated PID, process start time, official package family, executable path and IPv4 loopback ownership. It waits for one bundled `app://-/index.html` page within the startup deadline and excludes the pet overlay. Applying a wallpaper waits for the main surface and verifies the current document before writing the stylesheet. The sign-in screen has no wallpaper surface. Navigating to a new document, losing the connection, or losing the manager's stylesheet disables application while keeping closure unconfirmed. Automated loopback tests exercise startup before the page and surface appear, stylesheet commands, missing surfaces, document changes, disconnects, timeouts and mismatched replies.

Chrome 136 limits debug flags with the default Chrome profile. Codex Dynamic Skin reports successful loopback debugging with a separate profile on Store build `26.803.10989.0`. Some builds deny direct launch through WindowsApps. A live, consented compatibility test must verify the endpoint, visible wallpaper, interaction and normal restart for the installed ChatGPT build. [Windows compatibility notes](https://github.com/CCDawn/Codex-Dynamic-Skin/blob/main/docs/platforms.md)

The local debugger has no peer authentication. The manager records that a launch was attempted before asking Windows to activate the debugger. The warning persists across manager restarts. Restoring the official appearance requires ChatGPT to exit before the manager clears the warning and reopens ChatGPT without debug arguments.

Before opening a theme session, the manager checks `%LOCALAPPDATA%\CodexDreamSkin\state.json` after user consent and before creating its own restart marker. It compares the recorded injector PID and start time with Windows. A live match or an unverifiable record blocks activation. Missing processes and reused PIDs clear the check. The check is read-only and covers the default Dream Skin state location.

- [Electron command-line switches](https://www.electronjs.org/docs/latest/api/command-line-switches)
- [Chrome default-profile debugging restrictions](https://developer.chrome.com/blog/remote-debugging-port)
- [Chromium DevTools Protocol CSS domain](https://chromedevtools.github.io/devtools-protocol/tot/CSS)
- [Windows application activation](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-iapplicationactivationmanager-activateapplication)
