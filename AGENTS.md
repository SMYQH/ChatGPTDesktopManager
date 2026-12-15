# ChatGPTDesktopManager development

Read the [project skill](.agents/skills/chatgpt-desktop-manager/SKILL.md) and relevant decision records before changing a feature. Keep the Windows x64 and ARM64 builds, installed and portable data boundaries, existing CI, verified package identity, bilingual WinUI 3 resources and MVVM dependency direction. Keep `bak/` local and excluded from distributions. Never modify WindowsApps, official app resources, signatures, login state or conversations.

## Regression workflow

- Default to `./scripts/Test.ps1` (`-Mode Headless`). Use `-Mode Headed` for authorized window checks or `-Mode All` for both phases. Follow [testing](docs/TESTING.md) and [coverage](docs/COVERAGE.md).
- Prefer explicitly designated existing background windows. Revalidate the saved pair, executable identities, creation times, source and virtual desktop on every run. Never target daily-use sessions, guess targets or launch replacements on the current desktop.
- Protect foreground work in all modes. Never switch desktops, move windows between them, activate, raise or restore a target, send global input, use the clipboard, take a desktop screenshot or close a supplied process. Skip blocked steps and report the reason. Use only disposable fixtures for destructive, administrative, restart and system integration tests.
- Check performance, layout, keyboard and pointer interaction, status feedback and both English and Simplified Chinese guidance on every change. Each fix needs a reproducing test. Maintain coverage for windows, controls, states, recovery, visual evidence and gaps.
- Measure long conversations, rapid scrolling, route changes, apply and slider cost for every wallpaper change. Preserve single-layer tint, verified loopback ownership, full paint checks and recovery. Use the current profile directly. Keep confirmed pre-enable close and retry separate from confirmed force close and manager exit.
- Before release, check regressions across existing features and architectures. Report the tested build, revision, environment, repeatable commands, evidence and unverified cases. Distinguish synthetic and real observations. Never label an unrun, skipped, stale or unverified case as passed. Never weaken a test or reset a baseline to conceal a regression.
