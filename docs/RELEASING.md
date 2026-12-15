# Releasing

The unsigned Windows installer is `Setup.exe`. The installer selects the native x64 or ARM64 payload, installs in Program Files with administrator consent and adds a Start shortcut and an uninstall entry. The manager runs with ordinary user privileges and stores installed-mode data under `%LOCALAPPDATA%\ChatGPTDesktopManager`.

`protable.zip` is for testing. Its `x64` and `arm64` folders contain the same self-contained payloads as the installer. Extract the ZIP to a writable directory and run `ChatGPTDesktopManager.App.exe` from the matching architecture folder. Settings, themes and logs go into `test-data` beside the executable. Use the installed manager to test registered links, notifications, scheduling and operations that require elevation. Both formats declare Windows build 19044 as their minimum.

## Build and inspect

Use the .NET SDK from `global.json`, PowerShell 7, and Inno Setup 7.1.0. Clone or extract the source to a short path such as `C:\src\CDM` to stay within the WinUI build tools' path limits. [WinUI build guide](https://github.com/microsoft/microsoft-ui-xaml/blob/main/GettingStarted.md)

```powershell
./scripts/Build-WindowsDelivery.ps1 -InnoCompiler 'C:/path/to/ISCC.exe'
```

The script publishes the self-contained .NET and Windows App SDK payloads, compiles the bilingual installer and writes `Setup.exe`, `protable.zip` and `SHA256SUMS.txt` under `artifacts/windows-<version>`. Set `-OutputDirectory` to a new directory when building the same version again. Check both hashes against the manifest. Check each payload's `Licenses` directory for the AGPL-3.0 text, bundled licenses and third-party notices.

Create the corresponding source ZIP from the release commit with `git archive`. The delivery command also works from that ZIP after extraction and verifies the portable archive it produces.

Run `scripts/Verify-PublicRelease.ps1` from a full checkout of the release commit, with the source and portable ZIPs passed to `-ArtifactPath`. It checks the Git index and history for `bak/`, including files later removed. It inspects supported nested archives up to four levels and 1 GiB per input. Verify the Setup payload against the guarded payloads used to build the ZIP. Keep both original projects local under `bak/`.

## Native acceptance before binary release

The unsigned `0.1.0.39` candidate from `7fe36b9` passed the following portable checks in a standard x64 session on Windows 10 IoT Enterprise LTSC 2021 build 19044.

- The localized shell opened. Settings displayed the candidate version and saved preferences under `test-data`.
- The native picker imported a PNG. The app previewed it and loaded it again after a restart.
- Two separate extractions opened in separate processes and showed independent theme libraries. Daily scheduling and the system policy switch were disabled.
- Direct invocation of Setup's link command opened Appearance on cold launch, redirected a warm link to the existing window and displayed the community availability message. A link with an extra query parameter left the current page selected.

The `v0.0.1` workflow passed 259 tests and the portable command-line startup check on each architecture. Setup installed the x64 manager on a disposable runner, registered its Start shortcut and protocol, and removed those entries during uninstall. The x64 portable Settings page confirmed the published version through the live update check. [Release workflow](https://github.com/SMYQH/ChatGPTDesktopManager/actions/runs/47508100397)

Interactive UAC, scheduled notifications, ARM64 desktop interaction, live accessibility and clipboard checks, and end-to-end changes to ChatGPT remain open. The earlier engineering package registration failure is recorded in the platform decision. [Local deployment evidence](decisions/0001-platform-target-and-packaging.md#evidence-and-open-checks)

For installed acceptance, use a Windows account and ChatGPT profile reserved for the tests on each architecture. A spare machine or an architecture-matched VM can provide isolation. Start `Setup.exe` with administrator consent. Run the manager from Start in the ordinary user session. Record the Windows build, architecture, manager commit and version, ChatGPT version, candidate SHA-256 and results. Save the initial system policy and app state before a test changes them, then restore and verify them during cleanup.

| Check | Passing evidence |
| --- | --- |
| Portable launch | A standard user launches the matching executable from a writable folder and sees the expected version in Settings. Test data stays under `test-data`. |
| Installed launch and links | A standard user opens the manager from Start. In Settings, the displayed version matches the installer. A valid `dreamskin://apply?version=ver_test123` reaches Appearance on cold and warm launch where the manager owns the protocol registration. Extra query parameters are rejected. Appearance shows the availability message while community imports are disabled. |
| Manager upgrade and removal | Close the manager and run a higher-version `Setup.exe` with the same installer identifier. Version, themes and update preferences match expectations after upgrade. Removal deletes the manager, its Start shortcut, its owned protocol registration and its scheduled tasks. The manager's per-user data remains available for reinstall. |
| ChatGPT install, reinstall and removal | The manager verifies and installs or upgrades the official package for the test account. With ChatGPT closed, Reinstall re-registers the installed package and preserves the test profile. If elevation is required during installation, test cancellation, same-account consent and rejection of alternate credentials. A separate confirmation authorizes app data cleanup during removal. [Windows removal options](https://learn.microsoft.com/en-us/uwp/api/windows.management.deployment.removaloptions) |
| Scheduled updates | Windows registers and runs the daily task for the signed-in user. The notification arrives and opens Install and updates when clicked. Disabling the schedule removes the task. |
| In-app update policy | Declining UAC leaves the policy untouched. After consent, restart ChatGPT and confirm its Managed indicator. Restore the original policy, restart again and confirm the previous state. |
| Wallpaper and recovery | In the existing test profile, verify the wallpaper and normal app interaction on a compatible renderer. Confirm the unavailable state on an incompatible renderer. Verify the original ChatGPT process and debugger listener across apply, pause, resume, restore, and reapply. After fully quitting ChatGPT, restore again and verify that the warning and recovery record clear while ChatGPT stays closed. |
| Accessibility and clipboard | Narrator announces navigation, controls, progress and errors in English and Simplified Chinese. Keyboard navigation reaches the same controls. A copied Diagnostics report pastes into another app after the manager closes and contains sanitized information. |

Windows CI runs on pull requests and pushes to `main`. It checks the source once and tests the portable app on both native architectures. A manual run on a branch also packages the tested payloads into `Setup.exe` and `protable.zip`. The installer jobs verify the installed executable's architecture, Start shortcut and protocol on disposable x64 and ARM64 runners. A second installation and uninstall must preserve manager preferences and a theme archive byte for byte.

The installer test seeds daily notification mode and disables the manager task's daily trigger. It captures the inactive notice, selects daily notifications in Install and updates and saves the schedule. It checks that Windows restored the enabled daily trigger for the same user and starts the task on demand. With ChatGPT absent, the task must exit successfully, record `scheduled-no-update` and leave the download cache absent. Uninstall must remove the manager's registration and preserve the unrelated fixture task. Run the remaining interactive checks in a Windows desktop session.

The installer test also uses the update policy switch on the disposable runners. It verifies that restoring removes a policy created from an absent file and recovers an existing fixture byte for byte. Both cases check recovery file removal and capture the switch before disabling, after disabling and after restoration. The test checks restart guidance after both changes and captures the policy buttons at wide and narrow widths. Confirm UAC prompts and the ChatGPT Managed indicator in the interactive acceptance checks above.

Review the Simplified Chinese dark-mode desktop captures in `windows-ui-x64` and `windows-ui-ARM64`. Both installer jobs check the localized controls and verify that a single dark background color covers most of each schedule popup at wide and narrow widths. The captures also show each navigation page and the schedule repair. To repeat the portable walkthrough on an interactive desktop, run `./scripts/Test-ManagerWindow.ps1 -Executable <path> -ScreenshotDirectory artifacts/ui-review`. Add `-CheckPackageCatalog` to capture the result of a read-only check against the official catalog.

Review captures `08a` through `08d` for issue filtering, refresh, unsaved download settings and undo at narrow widths. The walkthrough restores the draft without writing preferences and leaves the clipboard untouched unless the separate clipboard check is enabled.

On hosted Windows, `windows-portable-ui-x64` and `windows-portable-ui-ARM64` capture the English UI, including Diagnostics before and after copying. After the manager exits, CI checks the clipboard report for the exporting build and the allowed log entry. It also checks that the report excludes the private fixture.

The portable wallpaper preview check changes the fixture theme's transparency immediately before closing the manager and verifies the saved value after exit.

Dispatch Windows CI on a branch to build the delivery artifacts and run the installer checks. To test an upgrade on a disposable Windows session, pass a verified earlier `Setup.exe` to `scripts/Test-WindowsInstallation.ps1` with `-PreviousInstaller`. The candidate must have a higher version.

Set `verify_wallpaper=true` to install native ChatGPT on both signed-out runners. The check captures the sign-in screen, the wallpaper and missing-file messages, and the recovery flow. It checks that the warning and Restore action stay visible while scrolling, then checks the original process ID, start time, and loopback listener across restore and reapply. After the test exits ChatGPT, it checks that restore clears the warning and recovery record without relaunching the app. Copied Diagnostics must identify both failure cases.

The same run checks the pixels before applying a wallpaper, after applying it, and after restoring the background in an isolated WebView2 fixture. It loads the manager's stylesheet through CDP and exercises the shell, conversation layers, and renderer verification. Review `windows-wallpaper-rendering-x64` and `windows-wallpaper-rendering-ARM64` for the captures.

## Signed-in wallpaper regression

Run in an authorized, isolated desktop session using a dedicated test account's current ChatGPT profile. Record the ChatGPT build and manager commit. Use only synthetic conversations for evidence.

1. Fully quit ChatGPT. Select a PNG wallpaper over 2.25 MB to exercise the multi-megabyte CSS data URL. Read the inline debugger warning and enable in-app themes. Confirm the warning appears during startup and ChatGPT opens signed in to the existing account without a profile prompt. Record the ChatGPT browser PID, start time, and IPv4 loopback listener owner.
2. At 30% and 60%, check the title bar, menu strip, central Settings panel, home and conversation composers, attachment area, disclaimer, task diff, top fade, and thread footer. Open the task's Changes pane. Confirm the wallpaper shows through the bottom prompt, side pane, file headers, and diff context. Check that additions and deletions remain distinguishable. Check that the composer's wallpaper is sharp and the opened File menu uses its theme color at 80% opacity. Open and close Settings and return to the composer. Confirm controls respond and structural surfaces share the wallpaper tint in both light and dark themes.
3. Test 0%, 100%, and **Reset to default**. Change the slider while switching between Settings and a conversation and confirm the new value paints when the route settles. Check Diagnostics for `transparency-verified` and confirm each slider-only update adds no `stylesheet-wallpaper` entry. After navigating between surfaces, apply the unchanged wallpaper again and confirm Diagnostics records `wallpaper-verified` without `stylesheet-wallpaper`. Check PID, start time, and listener owner during navigation and after Apply and slider changes. Switch between two wallpapers to verify that each preserves its own slider value.
4. Pause, resume, restore, and reapply. Check the recorded PID, start time, and listener owner after each action. Confirm Restore returns the official appearance while the warning stays visible. Fully quit ChatGPT and restore again. Confirm the warning and recovery record clear, the listener closes, and ChatGPT stays closed. Open ChatGPT manually and confirm the official appearance, sign-in, and test conversation are intact.

5. Start another session. Close the manager window and verify the wallpaper, ChatGPT PID and listener persist. Reopen from the tray. Choose **Exit** from the tray while ChatGPT runs and cancel **Force close ChatGPT and exit**. Verify the session still works. Fully quit ChatGPT, then confirm that tray **Exit** removes the recovery record and closes the manager. In a disposable session with no unsaved work, repeat with confirmed force-close and check that ChatGPT exits before the manager.

## Headless wallpaper regression

Use [the local test runner](TESTING.md) for daily development. Its default is Headless. Before release, review the [regression matrix](COVERAGE.md) and compare the [performance workload](PERFORMANCE.md) against the previous build. Signed-in checks need explicitly designated test instances. Run the interactive walkthroughs, including clipboard, lifecycle, policy and installer operations, only on separate disposable systems or hosted CI runners. A background virtual desktop alone does not isolate those operations.

Windows CI runs the headless regression on its x64 runner. It checks the compiled wallpaper and tint styles against a local shell fixture in an isolated Chromium profile. The fixture reports completion over a temporary loopback HTTP connection after the image decode and paint checks finish. It checks paint on the Windows title bar, menu strip, open menu, Settings, composer, composer disclaimer, task diff, top fade, and thread footer. Screenshot pixels verify 60% transparency in light and dark themes and check restored paint on the title bar, menu strip, and structural surfaces. The fixture checks transparency endpoints and obstruction detection with an imported PNG whose base64 payload exceeds 3,000,000 characters. A separate CDP transport test checks that a simulated renderer receives a payload of this size intact. ChatGPT and the manager can stay closed.

Set `DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM` to the browser executable. Leave `DESKTOP_MANAGER_WALLPAPER_SCREENSHOTS` unset for headless runs because it enables the interactive WebView2 test.

```powershell
$env:DESKTOP_MANAGER_WALLPAPER_SCREENSHOTS = $null
$env:DESKTOP_MANAGER_WALLPAPER_HEADLESS_CHROMIUM = 'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'
dotnet test tests/ChatGPTDesktopManager.Windows.Tests/ChatGPTDesktopManager.Windows.Tests.csproj -p:Platform=x64 --filter 'FullyQualifiedName~Headless_chromium'
```

## GitHub release assets

Manager versions starting with v0.2.1 download the stable release installer from Settings. An update requires the exact GitHub asset URL, size and SHA-256 digest. Setup's product name and four-part file version must match. Preserve the `/ManagerUpdate` handshake in future installers. After elevation the installer acknowledges the launch token, waits for the installed manager to close and relaunches it as the original user. Portable copies open the regular Setup wizard. The digest verifies the downloaded bytes against GitHub metadata. The installer remains unsigned.

On disposable runners, the second installation in `Test-WindowsInstallation.ps1` holds the manager mutex until Setup signals readiness and checks that the installed window reopens. On an ordinary Windows account also test declining UAC, retrying and accepting it. Confirm that the original manager stays open after cancellation and that the new version retains preferences.

Put the version summary on the first line of the annotated tag message. After a blank line, write the changes in Markdown. Windows Release uses that body in the published release notes.

Check Windows CI for the release commit before pushing an approved `vMAJOR.MINOR.PATCH` tag that matches the app version. Windows Release builds the tagged x64 and ARM64 payloads, packages them, and runs the release asset checks. It publishes `Setup.exe`, the corresponding AGPL-3.0 source ZIP and `SHA256SUMS.txt`. The source ZIP contains build instructions, the license and notices. Obtain `protable.zip` from the workflow's `windows-portable` artifact. The first release used the `windows-delivery` artifact. Check Settings against the uploaded installer after publication. A source-only release leaves the installer offer unavailable. [Windows Release](https://github.com/SMYQH/ChatGPTDesktopManager/actions/workflows/release.yml) · [GitHub release metadata](https://docs.github.com/en/rest/releases/releases#get-the-latest-release)

- [Unsigned distribution decision](decisions/0004-release-signing.md)
- [Windows App SDK self-contained deployment](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps)
- [GNU AGPL-3.0](https://www.gnu.org/licenses/agpl-3.0.html)
