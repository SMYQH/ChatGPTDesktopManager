# Platform target and packaging

Both delivery architectures build. Portable x64 launch is verified. Installed use and native ARM64 still need interactive checks. Reviewed 2026-12-05.

## Build and distribution

- .NET 10 targets `net10.0-windows10.0.26100.0`. The local SDK is `10.0.404` and the deployment minimum is Windows build 19044.
- Windows App SDK `2.7.0` and Windows SDK BuildTools `10.0.28000.3231`. WinUI and Runtime are the selected SDK components. WinUI brings in Foundation and Interactive Experiences. [Windows App SDK component packages](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-8#nuget-metapackage)
- Use unpackaged WinUI with self-contained .NET and Windows App SDK payloads for both x64 and ARM64. Publish the app's PRI alongside the executable for English and Simplified Chinese. Settings reads the version from the app assembly. [Windows App SDK unpackaged deployment](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/unpackage-winui-app)
- The unsigned `Setup.exe` selects the native payload and installs it to Program Files. An in-place upgrade uses the same installer identifier and a higher version. The unsigned `protable.zip` is for testing. Its app executable stores state in `test-data` beside it. [Unsigned distribution decision](0004-release-signing.md)
- Setup installs the `dreamskin://` handler if there is no conflicting machine-wide registration. The app validates version IDs on the `apply` route and shows a localized availability message until a source for the new theme schema is approved.
- The installed executable accepts a short-lived elevated policy command for disable and restore against the documented OpenAI path. The main window runs without elevation. UAC from a standard account still needs live verification.
- A separate command retries installing a verified official ChatGPT MSIX after an explicit Windows elevation error. It runs under the requesting user's administrator token and confirms package identity, architecture, version, size and signature before deployment. UAC credentials for a different account are rejected because package registration applies to the account performing the deployment. [Per-user deployment](https://learn.microsoft.com/en-us/uwp/api/windows.management.deployment.packagemanager.addpackageasync)
- The per-user scheduled update command uses the fixed installed executable and registers with Windows before posting notifications. The Windows App SDK handles notification registration for the unpackaged app. Opening an update notification takes the user to Updates.

## Evidence and open checks

The `0.1.0.39` delivery build produced an unsigned installer and a portable ZIP for x64 and ARM64. The portable x64 build opened as a standard user on Windows 10 IoT Enterprise LTSC 2021 build 19044. An external UI Automation client confirmed navigation and Simplified Chinese text. See the [delivery build and acceptance procedure](../RELEASING.md).

During the earlier packaged spike, AppX Deployment Server event 404 reported `0x80073CF6` for Windows App Runtime 2.7.0. Its inner error was `0x80074005` during registration of `windows.internal.UndockedDeh.InstallMyself`. The host rejected loose unsigned registration with `0x80073CFF`. Its `Add-AppxPackage` also lacked `-AllowUnsigned`. The current self-contained delivery includes the runtime in the app directory.

A focused unpackaged probe verified the native update-policy switch's localized label and UI Automation toggle pattern. It exercised pending approval, cancellation, conflict, and restoration through simulated policy commands. It left the actual system policy untouched.

An isolated x64 WinUI probe opened Diagnostics with Enter on the focused navigation item and moved from Import theme to Import wallpaper with Tab. The navigation pane expanded at the wide window size and collapsed at 540 effective pixels, where Enter on the menu button opened it again. Appearance cards changed brushes between light and dark. UI Automation exposed the six navigation items, the import controls, the theme list and the update schedule. Resource lookups verified the localized schedule, theme list and wallpaper preview labels in English and Simplified Chinese. The probe used the unpackaged shell. The Narrator walkthrough remains open. [WinUI NavigationView behavior](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/navigationview#adaptive-behavior)

Outstanding checks include manager installation and removal, registered URI activation, scheduled notification delivery, UAC, and standard-user ChatGPT installation and removal. Native ARM64 execution needs an ARM64 desktop session. [Native acceptance procedure](../RELEASING.md#native-acceptance-before-binary-release)

## Sources

- [Create and run a WinUI 3 project](https://learn.microsoft.com/windows/apps/get-started/start-here)
- [Windows App SDK release channels and supported Windows versions](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels)
- [.NET on Windows](https://learn.microsoft.com/dotnet/core/install/windows)
- [Windows 10 IoT Enterprise LTSC 2021 lifecycle](https://learn.microsoft.com/windows/iot/iot-enterprise/whats-new/windows-10-iot-enterprise-ltsc-2021)
- [MSIX capabilities and supported platforms](https://learn.microsoft.com/windows/msix/supported-platforms)
- [URI activation](https://learn.microsoft.com/windows/apps/develop/launch/handle-uri-activation)
- [App notifications with the Windows App SDK](https://learn.microsoft.com/windows/apps/develop/notifications/app-notifications/app-notifications-quickstart)
- [WinUI toggle switch](https://learn.microsoft.com/windows/apps/design/controls/toggles)
