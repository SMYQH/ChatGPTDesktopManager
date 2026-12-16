# Local verification

Run PowerShell 7.4 or later on Windows with the pinned .NET SDK. Run from the checkout root. Use short local paths for WinUI tooling. The default platform matches the PowerShell process. Run native ARM64 tests on ARM64 Windows.

```powershell
./scripts/Test.ps1
./scripts/Test.ps1 -Mode Headless
./scripts/Test.ps1 -Mode Headed -BindingPath .\artifacts\desk2.json
./scripts/Test.ps1 -Mode All -BindingPath .\artifacts\desk2.json
```

- Headless builds in a fresh scratch directory and runs the solution's test projects and runner contracts. It clears the interactive screenshot setting and excludes the WPF case explicitly. Edge or Chrome runs headlessly with a new synthetic profile. Supply a known Chromium executable with `-BrowserPath` if discovery fails. An absent browser leaves the browser cases skipped. An invalid explicit path also reports a configuration failure. Independent tests still run.
- Headed checks a designated pair and optional isolated visual fixtures. Use `-InstalledChatGpt` for read-only integration with the registered Store app. No unit suite, automatic replacement window, foreground fallback, global input, notification, installation, permission prompt or clipboard access.
- All runs the two phases once each in order. Missing window prerequisites remain in the report alongside completed Headless results. Choosing All grants no special permission.
- Use `-ReportDirectory D:\Tests\reports` to choose a parent for unique, timestamped outputs. By default they go under `artifacts/tests`. In Headless, `-TestDataDirectory` supplies a parent for new temporary data. Both options can use the same parent. The runner keeps `run-*` reports and removes only its own `data-run-*` directory there. In Headed and All, it identifies the dedicated manager data directory. The runner never cleans that directory.

Open `report.md` for a summary and `report.json` for individual outcomes, elapsed time, source SHA-256, commit, version, environment, unavailable work and measurements. `controls.json` inventories manager controls and separates observed state from interaction coverage. A complete Headless run requires five files.

| File | Evidence |
| --- | --- |
| `wallpaper.json` | Original long-conversation regression workload and comparison timings |
| `palette-workload.json` | Same workload with Tidepool and the large wallpaper, including tint and recovery checks |
| `manager-workload.json` | Manager import, preview, loading and serialization measurements |
| `wallpaper-controls.json` | Tested selectors, interaction states, modes and transparency values |
| `theme-clicks.json` | Synthetic button inventory and activation counts across all 57 DOM cases |

Even without a baseline, the runner checks the browser and workload identity, control lists, theme cases and manager samples. An invalid measurement file fails the run while preserving independent evidence. An invalid individual comparison timing appears as skipped. The Markdown summary displays unavailable values without a numeric time. Failed or skipped suites can have partial evidence. The runner reports missing or malformed safety checks as failures. Local synthetic captures use relative paths. The runner keeps raw machine names and TRX logs in disposable scratch storage. Review any attachment before sharing it.

The test suite has its own SHA-256 covering `tests`, the entry script and `scripts/testing`. Changes to product or test inputs during execution fail the run. The runner checks the checkout again before accessing a designated window and before and after publishing a dedicated manager. Builds from changed inputs stay in disposable scratch storage. Changing only the test suite does not require restarting a bound manager. Keep reports, portable builds and binding files outside the source and test trees.

Exit code 0 means all selected cases passed. Code 1 means a failure, including build or harness errors. Code 2 means incomplete coverage due to skips or missing prerequisites. Cases outside the selected mode appear under coverage limits. Never report an empty, skipped or unexecuted check as a pass.

## Private visual fixtures

```powershell
./scripts/Test.ps1 -Mode Headed -IsolatedVisual
./scripts/Test.ps1 -Mode All -IsolatedVisual
```

Only use the switch when window testing is authorized. It runs a synthetic WebView2 wallpaper test and two localized runs of a test-only WinUI build on separate, non-input Win32 desktops. The fixture entry point replaces the regular manager startup in a scratch build. The test verifies desktop and HWND ownership before display. It simulates the blocked ChatGPT session, cancellation, confirmation, automatic enable, apply, pause and resume. No real debugger or ChatGPT process is involved.

The two languages run at the host's current DPI with light and dark XAML themes. Read `isolated-*/layout.json` alongside the PNGs. Each language visits all four pages at 420, 680 and 1160 DIPs per theme. At 680 DIPs the cache action moves beside its field while schedule and maintenance actions remain below their fields. The fixture checks initial narrow layout, resizing, action bounds and accessible names.

Each localized `theme-clicks.json` records activation order, provider, outcome, bounds, center hit, invocation counts and sampled label contrast where applicable. The runner requires coverage of every inventoried XAML button and link in both modes. A private host also checks navigation, dialogs, selection, scrolling, settings, retry, confirmation, cancellation, transparency and tray callbacks. A 32-step slider burst must produce one tint write. The fixture uses a private settings directory, test picker results, simulated packages, a local catalog, a memory clipboard and inert installer bytes. It never deploys software, changes system policy or runs the installer.

The WebView2 test sends Chromium pointer and Space events only to its own synthetic page. Read `isolated-webview/theme-input.json` for the 54-button inventory in each of 56 cases. It checks light and dark mode, two widths, the original wallpaper, and all three palettes with and without wallpaper. The production probe verifies the resulting page after every click. The test compares native and themed hover, pressed and keyboard focus feedback on the send action, selected thread and active settings tab. It also emulates forced colors and restores the original paint.

Eight cases record a luminance range for every button in `runs[].labels`. The wide cases use Space with the original wallpaper and the pointer with Tidepool. The narrow cases use the pointer with Iris and wallpaper, then Space with Ember. Each runs in light and dark modes. The test reads just the rendered text rectangle from the private WebView2 surface. It discards the pixels after measuring them. Missing labels, duplicate IDs or a range under 40 fail the run.

Each WebView2 run produces 21 PNGs. Five show wallpaper states. Eight show the four palette options in light and dark mode. Eight show the File menu, Changes, Settings and the Manage dialog with Ember. Each language produces 38 WinUI captures in the simulated manager. The runner checks expected filenames, PNG signatures and end markers. These file checks complement the in-memory paint and pixel assertions.

The shell PNGs use opaque neutral light and dark backgrounds. The XAML capture API excludes the native Mica backdrop. The fixture checks the shell images for transparency and contrast variation. Cropped pages and confirmations are composited over a matching neutral background. Native title bar, backdrop, tray rendering, hardware input and assistive technology still need independent checks.

## Check the locally installed ChatGPT package

```powershell
./scripts/Test.ps1 -Mode Headed -InstalledChatGpt
./scripts/Test.ps1 -Mode All -IsolatedVisual -InstalledChatGpt
```

Use this option on an authorized Windows machine. It runs separate private windows. The English and Chinese managers resolve the production package identity and version, check the Store signature and display the registered version. With verified official processes running, the manager attempts to enable a palette, verifies that startup stops at the running-app warning and dismisses the close confirmation. The test replaces executable lookup, launch and termination with failing guards. It cannot open a debugger or close ChatGPT, even if the app exits during verification. Missing registration or an unverifiable running process leaves the corresponding cases unrun.

The additional WebView2 fixture reads the registered build's base CSS, sticky-header CSS and startup document from `webview.asar` into memory. It verifies the entries' SHA-256 hashes. First, it uses the installed header class, checks the original light and dark fills and repeats the interaction matrix on synthetic routes with test handlers.

The final navigation loads the installed `webview/index.html` on an isolated origin. The fixture disables scripts, blocks subrequests and denies permissions. The loader has no buttons. In light and dark mode, the test checks that the official logo changes with the color scheme. All 14 combinations of mode, palette and wallpaper must preserve the loader through stylesheet writes and removal. The production probe must report `surface-missing` until a supported route appears. The test never opens a user profile or reads account data. Evidence under `isolated-installed-*` includes the package version, three hashes, checked combinations and screenshots of test-owned surfaces. It excludes the official HTML and CSS.

These checks establish package integration and CSS compatibility on the synthetic routes. They cannot show live signed-in page paint or discover every button in a changing build. Unavailable private desktops have no fallback to the current desktop. Without a designated background pair, the seven separate live checks remain unrun and the report returns exit code 2.

## Reuse a dedicated Desktop 2 pair

1. Designate a separate test session. Keep the normal session on Desktop 1. Do not use a daily-use ChatGPT instance. A virtual desktop alone does not isolate account data or Windows settings. Avoid confidential content even on the test desktop.
2. Prefer the existing current manager. For uncommitted edits, prepare a fingerprinted portable test build with `./scripts/Test.ps1 -PrepareTestBuild`. The command builds without starting the manager. The executable is in the report's `manager` folder. On a designated test desktop, open it manually once if needed. Never point a binding at an ordinary installed session.
3. Supply each existing top-level HWND and its owning PID. Enter decimal values or PowerShell integer literals such as `0x123456`. The data folder is `test-data` next to the portable executable. For a dedicated installed instance it is `%LOCALAPPDATA%\ChatGPTDesktopManager`. Optional `-ManagerPath`, `-ChatGptPath`, `-ManagerStarted` and `-ChatGptStarted` constrain first binding. Use exact ISO 8601 creation timestamps with an offset.
4. Save to a new private file outside the tracked tree. The following numbers stand in for verified test PIDs and HWNDs. Replace the example paths and all four numbers before use.

```powershell
./scripts/Test.ps1 -Mode Headed -DedicatedTestWindows `
  -ManagerPid 1234 -ManagerHwnd 0x010123 `
  -ChatGptPid 5678 -ChatGptHwnd 0x020456 `
  -TestDataDirectory 'D:\Test\manager\test-data' `
  -BindingPath .\artifacts\desk2.json -SaveBinding

./scripts/Test.ps1 -Mode Headed -BindingPath .\artifacts\desk2.json
./scripts/Test.ps1 -Mode All -BindingPath .\artifacts\desk2.json -SampleSeconds 15
```

The binding records local paths, process IDs, exact start times, window handles, binary hashes, versions, product source fingerprint and a virtual desktop GUID. Keep it private. Do not upload or edit it. A new binding requires a new path. A saved binding cannot be combined with override PIDs, paths, handles or times. The `-PrepareTestBuild` output is for local testing only. Its five manager binaries must share one source stamp. Preparation and each window binding check the manager executable's architecture against `-Platform`. The runner rejects unwanted manager symbols, test host markers and data directories.

The probe validates top-level ownership, session, package family, Store signature, executable location, process birth time, source stamp and the desktop. An installed manager must match its machine registration. A portable manager uses only its adjacent `test-data` directory. Redirected manager directories are ineligible. Both targets must share a verified background desktop distinct from the current desktop. Every operation rechecks liveness, ownership and desktop placement. No target discovery across personal windows. Desktop 2 is an example name. The binding uses its actual GUID.

A restart changes process identity. Rebind only the dedicated pair. A changed product source tree, commit, resources, binary timestamps or mismatched assemblies invalidate the test build. Prepare a fresh build and restart the dedicated manager only when needed. Never restart the user's manager or ChatGPT as a fallback. A portable build carries its own data folder. Preserve test data before replacing a build. Update and installer acceptance belong on disposable systems.

### Background observations

The seven independent results cover the following checks.

1. Verify the pair and the manager build. Only a verified pair can be saved.
2. Sample both processes for 1 to 30 seconds. Read CPU time, working set, private bytes and handles. CPU percentage uses all logical processors. The sample excludes child renderers.
3. Read manager UI Automation roles and allowlisted identifiers with state and bounds. The manager query also matches known IDs outside the common roles, including progress indicators, the wallpaper preview and the warning viewport. Visible controls and scroll targets must have a positive area inside the window and must not be marked offscreen.
4. Count ChatGPT UI Automation control roles. Never query its names, values, text, automation IDs or document content.
5. Check the pinned warning's action rectangles, padding, overlap and wrapping. A pass requires both actions to be fully visible in the warning viewport. The probe never scrolls the warning.
6. With `-ManagerScroll`, scroll only the designated manager body and restore its previous position.
7. With `-SyntheticChatScroll`, scroll only one accessible scrollable document. Use this switch only when the dedicated ChatGPT window contains synthetic data, loading has stopped and changing its scroll position is safe.

```powershell
./scripts/Test.ps1 -Mode Headed -BindingPath .\artifacts\desk2.json -ManagerScroll -SyntheticChatScroll
```

Both scroll options are off by default. They require a supported UI Automation ScrollPattern and background rendering. No mouse, keyboard, window activation, topmost state, window move, desktop switch or clipboard fallback. Unavailable results remain skipped or unrun. A provider error during restoration is a failure. If a provider hangs or the process is cancelled during an opted-in scroll, check the test window's position before reuse. No supplied application is terminated for cleanup.

Each scroll check requests three target-only PrintWindow images in memory. A blank, black, stale, resized or unstable frame cannot pass. Original and restored frames may differ by at most 0.3% of samples. The scrolled frame must change more than 0.5% and four times the observed restoration drift. These checks test freshness. They cannot prove wallpaper correctness or measure screen refresh. No pixels from bound windows are saved. Only synthetic fixtures produce screenshot files. Never capture the current desktop as a substitute.

### Long-running and comparative checks

```powershell
./scripts/Test.ps1 -Mode Headed -IsolatedVisual -VisualIdleSeconds 300
./scripts/Test.ps1 -Mode Headless -BaselineDirectory .\artifacts\tests\run-EXAMPLE
```

The private host loads each manager page and a local synthetic community catalog. It checks cancellation and retry, records geometry only for known IDs and exercises 60 preview release and reload cycles per language. It then hides its own window for 1 to 3600 seconds per language, five by default. Samples precede the test-only forced collection. Weak references detect rooted old image sources. No shell tray icon is registered. Consult [performance measurements](PERFORMANCE.md) for interpretation and the seven live scenarios.

A comparison uses a previous run's `wallpaper.json`. A matching workload, viewport and browser are required. When `report.json` accompanies the baseline, its browser and accepted workload must match the raw record. Each timing must also match its recorded value. A mismatch skips that metric. A failed headless source or test suite stability check in either run skips the comparison. Unrelated failures and skips leave valid timings comparable. Invalid workload metadata skips the comparison. Missing or malformed timings skip only the affected metrics. A browser version change during a run invalidates its timings and fails the report. A measured increase over both 30% and 2 ms fails the affected metric. Repeat under comparable load and investigate noise before drawing conclusions. Keep the original baseline and failed reports. Unsafe, missing, stale or unmatched cases never count as passing.

## Maintenance

The default suite uses loopback listeners only. It feeds native-format address rows to the listener validator for rejection tests. A wildcard listener can prompt Windows Firewall. The real wildcard test is reserved for disposable runners with `DESKTOP_MANAGER_ISOLATED_NETWORK=1`. The local runner clears this opt-in in every child.

Follow [the regression matrix](COVERAGE.md). On every fix, reproduce it, add an assertion, then test the repair and adjacent behavior. Review resource use, responsive layout, keyboard and pointer behavior, progress, recovery, risk text and both locales. Rerun long conversation and navigation checks on wallpaper changes. Review the feature matrix and both native architectures before release.

Keep lifecycle changes, real force close, installs, upgrades, uninstalls, UAC, policy, notifications, tray exit, registered links and system clipboard checks on separate authorized machines, disposable VMs or hosted runners. The legacy scripts described in [release acceptance](RELEASING.md) may interact with a desktop. The local runner never imports them. A virtual desktop does not isolate these operations.
