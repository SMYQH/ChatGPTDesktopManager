# Platform target and packaging

Status: build verified. Deployment and elevated policy writes still need a Windows runtime check. Reviewed 2026-12-05.

## Build and distribution

- .NET 10 targeting `net10.0-windows10.0.26100.0`. Local SDK `10.0.404`. The minimum OS build is 19044 on a Windows edition still serviced by Microsoft. Support starts with Windows 10 Enterprise LTSC 2021 and serviced Windows 11 editions.
- Windows App SDK `2.7.0`, Windows SDK BuildTools `10.0.28000.3231`, and WinApp tooling `0.8.0`. The command-line equivalent of Microsoft's WinUI packaged blank app template was used because Visual Studio was absent.
- Single-project MSIX for x64 and ARM64. The Windows App Runtime is a signed framework dependency. The .NET 10 runtime must be available for the manager's architecture. The manager does not use the Windows App Runtime Main or Singleton packages.
- The package reserves `dreamskin://`. The current application displays a localized notice for the `apply` route. The route validates version IDs. Online imports are disabled pending an approved source for the new schema.
- A signed release needs a certificate subject that matches the manifest publisher. Choose the permanent identity, publisher and signing channel before the first signed distribution. In-place upgrades need the same package family and increasing package version.
- The same signed executable accepts a short-lived elevated policy command. It accepts only disable and restore against the documented OpenAI path. The main window runs without elevation. UAC launch from a standard account still needs an installed-package test.

## Evidence and open checks

Built for both architectures with `dotnet build src/ChatGPTDesktopManager.App/ChatGPTDesktopManager.App.csproj -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false -p:AppxBundle=Never`. Repeat with `-p:Platform=ARM64`. Both produced MSIX files. Their manifests agree on package identity and declare `en-US`, `zh-Hans`, and `dreamskin`. Symbol package generation warned that this machine lacks `mspdbcmf.exe`.

The x64 host is Windows 10 IoT Enterprise LTSC 2021 (19044). Its AppX service rejected the signed Microsoft runtime during registration with `0x80073CF6`. A self-contained development build bypassed the missing dependency. Windows then rejected unsigned loose registration with `0x80073CFF`. The source build and headless unit tests verify compile-time and isolated behavior. Packaged launch remains unverified.

Outstanding: test standard-user installation and removal, ordinary launch, URI activation and UAC on a Windows dev machine with a supported registration path. Native ARM64 execution also needs an ARM64 host. No policy file was modified during the spike.

## Sources

- [Create and run a WinUI 3 project](https://learn.microsoft.com/windows/apps/get-started/start-here)
- [Windows App SDK release channels and supported Windows versions](https://learn.microsoft.com/windows/apps/windows-app-sdk/release-channels)
- [.NET on Windows](https://learn.microsoft.com/dotnet/core/install/windows)
- [Windows 10 IoT Enterprise LTSC 2021 lifecycle](https://learn.microsoft.com/windows/iot/iot-enterprise/whats-new/windows-10-iot-enterprise-ltsc-2021)
- [MSIX capabilities and supported platforms](https://learn.microsoft.com/windows/msix/supported-platforms)
- [URI activation](https://learn.microsoft.com/windows/apps/develop/launch/handle-uri-activation)
- [Sign an MSIX package](https://learn.microsoft.com/windows/msix/package/signing-package-overview)
