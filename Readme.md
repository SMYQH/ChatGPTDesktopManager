# ChatGPT Desktop Manager

A Windows manager for the desktop app that includes ChatGPT and Codex. The manager uses C# and .NET 10, WinUI 3 and Fluent 2. The interface supports English and Simplified Chinese.

- **Install and update ChatGPT.** Check the Windows build, package architecture, available storage and installed version. Download the official x64 or ARM64 MSIX and verify Windows trust and package metadata before installation. Manage resumable downloads and opt in to a daily update schedule.
- **Manage in-app updates.** Disable or restore ChatGPT's built-in updater through the documented Windows system policy. Verify the change in ChatGPT after restarting it.
- **Manage themes.** Import and preview a ZIP theme or PNG/JPEG wallpaper. Applying it inside ChatGPT requires a compatible renderer and an explicitly enabled local debugger. If Dream Skin is active, restore the official appearance there and exit it first. Save your work and fully exit ChatGPT before restoring and closing the debug session. [Theme format and example](docs/THEMES.md)
- **Check for manager updates.** Check the manager's own release catalog from Settings. A release page provides its own installation instructions.
- **Uninstall.** Windows can remove ChatGPT data during uninstall. Explicitly confirm cleanup to proceed when Windows cannot preserve the standard package's app data.

During a resumable transfer, use **Pause download**, then **Resume and install**. The manager reuses the partial package when the server still offers the same revision. With **Resume partial downloads after restart** disabled, Pause and Resume still work while the manager is running. **Cancel** is available during checks and transfers that cannot resume. Scheduled updates check that ChatGPT has exited again just before deployment.

A new download removes older manager-owned checkpoints for the same architecture. After it passes verification, it also removes older manager-owned verified packages. Newer cache entries survive a stale release offer. Keep any package you want to archive outside the cache.

## Build

Use the .NET 10 SDK on Windows. Clone or extract the source into a short path such as `C:\src\ChatGPTDesktopManager`. Deep paths can cause WinUI error `WMC1006` for the intermediate app assembly. Build and test from the source root. [Windows path length limits](https://learn.microsoft.com/windows/win32/fileio/maximum-file-path-limitation)

```powershell
dotnet build src/ChatGPTDesktopManager.sln -p:Platform=x64
dotnet test src/ChatGPTDesktopManager.sln -p:Platform=x64
dotnet build src/ChatGPTDesktopManager.App -c Release -p:Platform=x64 -p:GenerateAppxPackageOnBuild=true -p:AppxPackageSigningEnabled=false -p:AppxBundle=Never -p:AppxSymbolPackageEnabled=false
```

Use `ARM64` for an ARM64 build. Running the MSIX requires the appropriate signing trust, a supported Windows installation and the relevant runtime dependencies. See the [platform decision](docs/decisions/0001-platform-target-and-packaging.md) for deployment evidence and pending verification.

## 中文简介

本项目在 Windows 上统一管理包含 ChatGPT 和 Codex 的桌面应用。界面支持英语和简体中文。管理器可以验证并安装官方 MSIX、恢复应用内更新策略、导入和预览本地主题或壁纸。应用内主题需要兼容的渲染器和用户明确启用的本机调试端口。关闭端口前，请保存工作并完全退出 ChatGPT，再使用“恢复官方外观”。

## Source and distribution

ChatGPT Desktop Manager is independent of OpenAI. Project source is licensed under [AGPL-3.0](LICENSE). The previous projects stay in the local-only `bak/` directory. See [release procedures](docs/RELEASING.md), [security](docs/SECURITY.md) and [third-party notices](docs/THIRD-PARTY-NOTICES.md).
