# Platform target and packaging

Build and isolated WinUI launch verified. MSIX deployment and elevated policy writes still need a Windows runtime check. Reviewed 2026-12-05.

## Build and distribution

- .NET 10 targeting `net10.0-windows10.0.26100.0`. Local SDK `10.0.404`. The minimum OS build is 19044 on a Windows edition still serviced by Microsoft. Support starts with Windows 10 Enterprise LTSC 2021 and serviced Windows 11 editions.
- Windows App SDK `2.7.0`, Windows SDK BuildTools `10.0.28000.3231`, and WinApp tooling `0.8.0`. The command-line equivalent of Microsoft's WinUI packaged blank app template was used because Visual Studio was absent.
- The project references the Windows App SDK WinUI and Runtime components. WinUI brings in the Foundation and Interactive Experiences APIs used by the manager. Both MSIX packages retain the Windows App Runtime framework declaration. Their app payloads omit the unused AI, Windows ML, Widgets and Search components. [Windows App SDK component packages](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-1-8#nuget-metapackage)
- Single-project MSIX for x64 and ARM64. The Windows App Runtime is a signed framework dependency. The .NET 10 runtime must be available for the manager's architecture. The manager does not use the Windows App Runtime Main or Singleton packages.
- The package reserves `dreamskin://`. The current application displays a localized notice for the `apply` route. The route validates version IDs. Online imports are disabled pending an approved source for the new schema.
- A signed release needs a certificate subject that matches the manifest publisher. Choose the permanent identity, publisher and signing channel before the first signed distribution. In-place upgrades need the same package family and increasing package version.
- The same signed executable accepts a short-lived elevated policy command. It accepts only disable and restore against the documented OpenAI path. The main window runs without elevation. UAC launch from a standard account still needs an installed-package test.
- A separate command retries installing a verified official ChatGPT MSIX after an explicit Windows elevation error. It runs under the requesting user's administrator token and confirms package identity, architecture, version, size and signature before deployment. UAC credentials for a different account are rejected because package registration applies to the account performing the deployment. [Per-user deployment](https://learn.microsoft.com/en-us/uwp/api/windows.management.deployment.packagemanager.addpackageasync)
- The per-user scheduled update command registers with Windows before posting notifications. The manifest declares toast and COM activation. Opening an update notification takes the user to Updates.

## Evidence and open checks

Built for both architectures with `dotnet build src/ChatGPTDesktopManager.App/ChatGPTDesktopManager.App.csproj -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false -p:AppxBundle=Never`. Repeat with `-p:Platform=ARM64`. Both produced MSIX files. Their manifests agree on package identity and declare `en-US`, `zh-Hans`, and `dreamskin`. Symbol package generation warned that this machine lacks `mspdbcmf.exe`.

The x64 host is Windows 10 IoT Enterprise LTSC 2021 (19044). AppX Deployment Server event 404 reported `0x80073CF6` for Microsoft Windows App Runtime 2.7.0. Its inner error, `0x80074005`, occurred while Windows registered `windows.internal.UndockedDeh.InstallMyself`. A self-contained development build bypassed the missing dependency. Windows then rejected unsigned loose registration with `0x80073CFF`. This host's `Add-AppxPackage` lacks `-AllowUnsigned`.

A separate unpackaged WinUI probe using the same source constructed the shell and navigated Home, Install, Updates, Appearance, and Diagnostics. Windows resolved resources for both `en-US` and `zh-Hans`. Settings needs package identity to display the installed version. The probe did not exercise Settings, accessibility, or package activation.

A focused unpackaged probe verified the native update-policy switch's localized label and UI Automation toggle pattern. It exercised pending approval, cancellation, conflict, and restoration through simulated policy commands. It left the actual system policy untouched.

An isolated x64 WinUI probe opened Diagnostics with Enter on the focused navigation item and moved from Import theme to Import wallpaper with Tab. The navigation pane expanded at the wide window size and collapsed at 540 effective pixels, where Enter on the menu button opened it again. Appearance cards changed brushes between light and dark. UI Automation exposed the six navigation items, the import controls, the theme list and the update schedule. Resource lookups verified the localized schedule, theme list and wallpaper preview labels in English and Simplified Chinese. The probe used the unpackaged shell. The Narrator walkthrough remains open. [WinUI NavigationView behavior](https://learn.microsoft.com/en-us/windows/apps/develop/ui/controls/navigationview#adaptive-behavior)

Outstanding runtime checks include standard-user installation and removal, ordinary launch, URI activation, scheduled notification delivery and opening, and UAC on a Windows dev machine with a supported registration path. Native ARM64 execution also needs an ARM64 host. No policy file was modified during the spike.

## Sources

- [Create and run a WinUI 3 project](https://learn.microsoft.com/windows/apps/get-started/start-here)
- [Windows App SDK release channels and supported Windows versions](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels)
- [.NET on Windows](https://learn.microsoft.com/dotnet/core/install/windows)
- [Windows 10 IoT Enterprise LTSC 2021 lifecycle](https://learn.microsoft.com/windows/iot/iot-enterprise/whats-new/windows-10-iot-enterprise-ltsc-2021)
- [MSIX capabilities and supported platforms](https://learn.microsoft.com/windows/msix/supported-platforms)
- [URI activation](https://learn.microsoft.com/windows/apps/develop/launch/handle-uri-activation)
- [App notifications with the Windows App SDK](https://learn.microsoft.com/windows/apps/develop/notifications/app-notifications/app-notifications-quickstart)
- [WinUI toggle switch](https://learn.microsoft.com/windows/apps/design/controls/toggles)
- [Sign an MSIX package](https://learn.microsoft.com/windows/msix/package/signing-package-overview)
