# Releasing

Build and test for Windows x64 and ARM64. Use Windows 10 build 19044 or newer where the installed .NET and Windows App SDK versions are supported. Confirm packaged launch, update and removal, elevation, localization, and renderer compatibility independently on both architectures. CI pins actions by full commit and gives the job read-only source access.

The local candidate contains unsigned MSIX builds. Record the architecture, version, minimum Windows build, SHA-256 and signing status for each distributable. Before pushing the release branch, run `scripts/Verify-PublicRelease.ps1` from a full checkout of the release commit. The guard checks the Git index and commit history for `bak/` paths, including files later removed. Run it on every candidate archive as well. Publish corresponding source, build instructions, the AGPL-3.0 text and third-party notices with any binary. Preserve the license terms for the source and provide source access for modified versions as required by AGPL-3.0. Keep the legacy project directory `bak/` local.

The release guard also checks embedded ZIP and Windows package archives. It rejects archives it cannot inspect and reports the affected entry. The scan permits four nested levels and up to 1 GiB of extracted archive data per input.

Check the `Licenses` directory in both MSIX files for the project's AGPL-3.0 license, third-party notice index, and bundled license files. Confirm the selected dependency versions match that index. The candidate ZIP also provides the notice files beside the packages.

The MSIX Publisher must match the production signing identity. The signing decision record compares channel eligibility, cost, key custody, and SmartScreen behavior. [Windows release signing](decisions/0004-release-signing.md)

Production signing, certificate cost, GitHub release publication and channel activation require separate owner approval. There is no release workflow in the repository.

## Native acceptance before binary release

Use disposable Windows installations on x64 and native ARM64. Record the Windows build, processor architecture, manager commit and MSIX version, ChatGPT package version, and observed result for each check. Run the packaged checks using the intended release identity and a signed test package trusted by the test machine.

| Check | Passing evidence |
| --- | --- |
| Packaged launch and links | A standard user opens the manager from Start and Settings shows the installed version. A valid `dreamskin://apply?version=ver_test123` link reaches Community Themes on cold and warm launch. Extra query parameters are rejected. With online imports disabled, the page explains availability. |
| Manager upgrade and removal | A higher version in the same package family upgrades in place. The theme library and update preferences survive the upgrade. Windows removes the manager and its protocol registration when the user uninstalls it. |
| ChatGPT install and removal | The verified official package installs or upgrades in the test account. Cancelling UAC leaves deployment incomplete. The default removal request preserves app data where Windows supports it and leaves the package installed if preservation is unavailable. A separate cleanup confirmation permits removal. Full app-data preservation for a standard ChatGPT MSIX remains open. [Windows removal options](https://learn.microsoft.com/en-us/uwp/api/windows.management.deployment.removaloptions) |
| Scheduled updates | Windows registers and runs the daily task for the signed-in user. The update notification arrives, and clicking it opens Updates. Disabling the schedule removes the task. |
| In-app update policy | Declining UAC leaves the policy unchanged. After consent, restart ChatGPT and check for its Managed indicator. Restore the original policy and confirm the previous state after another restart. |
| Wallpaper and recovery | In the existing test profile, verify visible wallpaper and normal interaction when the renderer supports themes, or a disabled theme session when it does not. Restore the official appearance and verify normal launch and debugger closure. |
| Accessibility and clipboard | Narrator announces navigation, controls, progress and errors in English and Simplified Chinese. Keyboard navigation reaches the same controls. Copy Diagnostics and verify the sanitized report pastes into another app. |

Run the hosted x64 and ARM64 CI jobs on the approved release commit. Record the workflow run and results for both architectures with the candidate's checksums.

## GitHub release assets

For an approved GitHub release, use a stable tag `v<version>` with all four MSIX version components. Attach the signed packages as `ChatGPTDesktopManager.App_<version>_x64.msix` and `ChatGPTDesktopManager.App_<version>_arm64.msix`. Include SHA-256 checksums and the corresponding source. Settings uses the uploaded asset for the native Windows architecture to decide whether to offer the release page. Signature and checksum verification occur during the manual upgrade. [GitHub release metadata](https://docs.github.com/en/rest/releases/releases#get-the-latest-release)

## Upgrading an installed manager

1. Open **Settings** in the manager and check for a release. Open the release page and choose the MSIX filename shown in Settings. Verify its Windows signature and compare its SHA-256 with the published checksum. Settings also displays the asset's SHA-256 when GitHub provides it.
2. If in-app themes are active, use **Restore official appearance** and finish the ChatGPT restart before closing the manager.
3. Install the newer manager package in place. Windows requires the same package name and publisher as the existing installation, with a higher version. Use the same distribution channel to keep the package identity and trust consistent.
4. Open the manager and confirm the version in **Settings**. Check download preferences, update scheduling, and the theme library after the first upgrade on each supported architecture. The manager upgrade and ChatGPT package update are separate operations.

- [Microsoft MSIX signing guide](https://learn.microsoft.com/windows/msix/package/sign-msix-package-guide)
- [MSIX update constraints](https://learn.microsoft.com/windows/msix/app-package-updates)
- [GNU AGPL-3.0](https://www.gnu.org/licenses/agpl-3.0.html)
