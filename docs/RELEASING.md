# Releasing

Build and test for Windows x64 and ARM64. Use Windows 10 build 19044 or newer where the installed .NET and Windows App SDK versions are supported. Confirm packaged launch, update and removal, elevation, localization, and renderer compatibility independently on both architectures. CI pins actions by full commit and gives the job read-only source access.

The local candidate contains unsigned MSIX builds. Record the architecture, version, minimum Windows build, SHA-256 and signing status for each distributable. Run `scripts/Verify-PublicRelease.ps1` on the Git index and every candidate archive. Publish corresponding source, build instructions, the AGPL-3.0 text and third-party notices with any binary. Preserve the license terms for the source and provide source access for modified versions as required by AGPL-3.0. Keep the legacy project directory `bak/` local.

The retained MSIX Publisher must match its production signing identity. A Store package receives Store signing after submission. Azure Artifact Signing provides managed signing and requires enrollment and pricing review. A publicly trusted organization-validation certificate requires separate procurement, custody and renewal. An internal certificate requires explicit trust on test machines and is suitable for controlled testing. Review SmartScreen and Windows reputation on the actual distribution channel.

Production signing, certificate cost, GitHub release publication and channel activation require separate owner approval. There is no release workflow in the repository.

## Upgrading an installed manager

1. Open **Settings** in the manager and check for a release. Choose the signed x64 or ARM64 MSIX for your Windows architecture. Compare its SHA-256 with the checksum published for that release.
2. If in-app themes are active, use **Restore official appearance** and finish the ChatGPT restart before closing the manager.
3. Install the newer manager package in place. Windows requires the same package name and publisher as the existing installation, with a higher version. Use the same distribution channel to keep the package identity and trust consistent.
4. Open the manager and confirm the version in **Settings**. Check download preferences, update scheduling, and the theme library after the first upgrade on each supported architecture. The manager upgrade and ChatGPT package update are separate operations.

- [Microsoft MSIX signing guide](https://learn.microsoft.com/windows/msix/package/sign-msix-package-guide)
- [MSIX update constraints](https://learn.microsoft.com/windows/msix/app-package-updates)
- [GNU AGPL-3.0](https://www.gnu.org/licenses/agpl-3.0.html)
