# ChatGPT renderer compatibility

The optional in-app theme feature requests a loopback debugger when Windows activates the official `OpenAI.Codex_2p2nqsd0c76g0!App` entry. It passes no profile argument. An existing or inaccessible ChatGPT process blocks debug activation. The manager never edits package files or changes WindowsApps permissions.

The connection requires the activated PID, process start time, official package family, package executable path, an IPv4 loopback listener and a single exact `https://chatgpt.com` page target. The CDP client exposes only the commands required to find the frame and write its own stylesheet. If discovery fails, local import and preview remain available. The renderer may ignore debug arguments, expose a different page type or block a wallpaper image by policy. An accepted stylesheet command does not prove the wallpaper is visible through the app's layout.

Chrome 136 limits debug flags with the default Chrome profile. That documented Chrome behavior does not establish how the packaged ChatGPT runtime handles activation or profile reuse. A live, consented compatibility test still needs to verify the original ChatGPT profile, actual endpoint, visible wallpaper, interaction and normal restart on each supported platform. The installed x64 `26.1123.13983.0` package was identified by its Windows registration. It was left running during development.

The local debugger has no peer authentication. The manager records that a launch was attempted before asking Windows to activate the debugger. The warning persists across manager restarts. Restoring the official appearance requires ChatGPT to exit before the manager clears the warning and reopens ChatGPT without debug arguments.

- [Electron command-line switches](https://www.electronjs.org/docs/latest/api/command-line-switches)
- [Chrome default-profile debugging restrictions](https://developer.chrome.com/blog/remote-debugging-port)
- [Chromium DevTools Protocol CSS domain](https://chromedevtools.github.io/devtools-protocol/tot/CSS)
- [Windows application activation](https://learn.microsoft.com/windows/win32/api/shobjidl_core/nf-shobjidl_core-iapplicationactivationmanager-activateapplication)
