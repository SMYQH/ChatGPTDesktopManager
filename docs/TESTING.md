# Local verification

Run PowerShell 7.4 or later on Windows with the pinned .NET SDK. Run from the checkout root. Use short local paths for WinUI tooling. The default platform matches the PowerShell process. Run native ARM64 tests on ARM64 Windows.

```powershell
./scripts/Test.ps1
./scripts/Test.ps1 -Mode Headless
./scripts/Test.ps1 -Mode Headed -BindingPath .\artifacts\desk2.json
./scripts/Test.ps1 -Mode All -BindingPath .\artifacts\desk2.json
```

- Headless builds in a fresh scratch directory and runs the solution's test projects and runner contracts. It clears the interactive screenshot setting and excludes the WPF case explicitly. Edge or Chrome runs headlessly with a new synthetic profile. Supply a known Chromium executable with `-BrowserPath` if discovery fails. An absent browser leaves the browser cases skipped. An invalid explicit path also reports a configuration failure. Independent tests still run.
- Headed checks only a designated pair and optional isolated visual fixtures. No unit suite, automatic replacement window, foreground fallback, global input, notification, installation, permission prompt or clipboard access.
- All runs the two phases once each in order. Missing window prerequisites remain in the report alongside completed Headless results. Choosing All grants no special permission.
- Use `-ReportDirectory D:\Tests\reports` to choose a parent for unique, timestamped outputs. By default they go under `artifacts/tests`. In Headless, `-TestDataDirectory` supplies a parent for new temporary data. Both options can use the same parent. The runner keeps `run-*` reports and removes only its own `data-run-*` directory there. In Headed and All, it identifies the dedicated manager data directory. The runner never cleans that directory.

Open `report.md` for a summary and `report.json` for individual outcomes, elapsed time, source SHA-256, commit, version, environment, unavailable work and measurements. `controls.json` inventories manager controls and separates observed state from interaction coverage. A complete Headless run requires `wallpaper.json`, `manager-workload.json` and `wallpaper-controls.json`. The last file lists tested selectors, interaction states, modes and transparency values. Even without a baseline, the runner checks the browser and workload identity, control lists, theme cases and manager samples. An invalid measurement file fails the run while preserving independent evidence. An invalid individual comparison timing appears as skipped. The Markdown summary displays unavailable values without a numeric time. Failed or skipped suites can have partial evidence. The runner reports missing or malformed safety checks as failures. Local synthetic captures use relative paths. The runner keeps raw machine names and TRX logs in disposable scratch storage. Review any attachment before sharing it.

The test suite has its own SHA-256 covering `tests`, the entry script and `scripts/testing`. Changes to product or test inputs during execution fail the run. The runner checks the checkout again before accessing a designated window and before and after publishing a dedicated manager. Builds from changed inputs stay in disposable scratch storage. Changing only the test suite does not require restarting a bound manager. Keep reports, portable builds and binding files outside the source and test trees.

Exit code 0 means all selected cases passed. Code 1 means a failure, including build or harness errors. Code 2 means incomplete coverage due to skips or missing prerequisites. Cases outside the selected mode appear under coverage limits. Never report an empty, skipped or unexecuted check as a pass.

## Private visual fixtures

```powershell
./scripts/Test.ps1 -Mode Headed -IsolatedVisual
./scripts/Test.ps1 -Mode All -IsolatedVisual
```

Only use the switch when window testing is authorized. It runs a synthetic WebView2 wallpaper test and two localized runs of a test-only WinUI build on separate, non-input Win32 desktops. The fixture entry point replaces the regular manager startup in a scratch build. The test verifies desktop and HWND ownership before display. It simulates the blocked ChatGPT session, cancellation, confirmation, automatic enable, apply, pause and resume. No real debugger or ChatGPT process is involved.

The two languages run at the host's current DPI with light and dark XAML themes. Read the `isolated-*/layout.json` measurements alongside the PNGs. Each language visits all four pages at 420, 680 and 1160 DIPs per theme. At 680 DIPs the cache action moves beside its field while schedule and maintenance actions remain below their fields. The fixture checks initial narrow layout, resizing, action bounds and accessible names. A simulated installed package exposes both maintenance buttons at every tested width. The fixture never invokes either command. Local interactions include a 32-step slider burst, transparency reset, library refresh, changing and undoing download preferences, filtering and refreshing diagnostics. The fixture never opens the cache, saves the draft or copies the report.

The synthetic window exercises actual WinUI layout, focusable button providers and a simulated renderer. It cannot establish live ChatGPT compatibility. Unavailable private desktops have no fallback to the current desktop. Without a background pair, the seven separate live checks remain unrun, so the combined result is incomplete.

The shell PNGs use opaque neutral light and dark backgrounds. The XAML capture API excludes the native Mica backdrop. The fixture checks the shell images for transparency and contrast variation. Cropped views of the Appearance page and confirmation can retain transparent margins. Native title-bar, backdrop and tray rendering still need independent checks.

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
