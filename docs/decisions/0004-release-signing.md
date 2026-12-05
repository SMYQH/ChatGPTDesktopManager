# Unsigned manager builds and distribution

The owner selected unsigned builds for distribution and testing. Distribute the manager as `Setup.exe`, built with Inno Setup 7.1.0. Use `protable.zip` for testing. Both carry self-contained WinUI payloads with .NET 10 and Windows App SDK for x64 and ARM64. Release AGPL-3.0 source independently after approval.

Setup requires administrator consent to install into Program Files. The installed manager runs unelevated for ordinary work. Its Windows integrations use the fixed installation path. The portable test executable runs from an extracted folder and writes its own `test-data` there. [Windows App SDK self-contained deployment](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/self-contained-deploy/deploy-self-contained-apps) · [Inno Setup 7.1.0 license](https://github.com/jrsoftware/issrc/blob/is-7_1_0/license.txt)

Supply the version, supported architectures, verified Windows builds, SHA-256 and corresponding source with the approved installer. The Settings update check looks for an uploaded `Setup.exe` on newer stable releases. The official ChatGPT package remains an OpenAI-supplied MSIX whose Windows signature and package identity the manager checks before deployment.

[Release and native acceptance procedure](../RELEASING.md)
