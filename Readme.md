# ChatGPT Desktop Manager

A Windows manager for the desktop app that includes ChatGPT and Codex. The manager uses C# and .NET 10, WinUI 3 and Fluent 2. The interface supports English and Simplified Chinese.

- **Install and update ChatGPT.** Check the Windows build, package architecture, available storage and installed version. Download the official x64 or ARM64 MSIX and verify Windows trust and package metadata before installation. Manage resumable downloads and opt in to a daily update schedule.
- **Manage in-app updates.** Disable or restore ChatGPT's built-in updater through the documented Windows system policy. Verify the change in ChatGPT after restarting it.
- **Manage themes.** Import and preview a ZIP theme or PNG/JPEG wallpaper. Applying it inside ChatGPT requires a compatible renderer and an explicitly enabled local debugger. If Dream Skin is active, restore the official appearance there and exit it first. Save your work and fully exit ChatGPT before restoring and closing the debug session. [Theme format and example](docs/THEMES.md)
- **Check for manager updates.** Check the manager's own release catalog from Settings. A release page provides its own installation instructions.
- **Uninstall.** Windows can remove ChatGPT data during uninstall. Explicitly confirm cleanup to proceed when Windows cannot preserve the standard package's app data.

During a resumable transfer, use **Pause download**, then **Resume and install**. The manager reuses the partial package when the server still offers the same revision. If the connection drops or stalls after saving bytes, the manager tries once to fetch the remaining bytes. With **Resume partial downloads after restart** disabled, Pause and Resume still work while the manager is running. **Cancel** is available during checks and transfers that cannot resume. Scheduled updates check that ChatGPT has exited again just before deployment.

A new download removes older manager-owned checkpoints for the same architecture. After it passes verification, it also removes older manager-owned verified packages. Newer cache entries survive a stale release offer. Keep any package you want to archive outside the cache.

## Install and test

Download and run **Setup.exe** for the installed manager. It installs the native x64 or ARM64 build to Program Files, with a Start shortcut and an entry in Installed apps. The installer is unsigned. [GitHub Releases](https://github.com/SMYQH/ChatGPTDesktopManager/releases/latest)

Use **protable.zip** for testing. Sign in to GitHub, open the workflow linked from the release notes, and download the **windows-portable** artifact. Extract the portable ZIP to a writable folder, then open **ChatGPTDesktopManager.App.exe** inside **x64** or **arm64**. The portable build stores its settings, theme library, and logs in **test-data** beside the executable. Use the installed manager to test daily scheduling, registered links, notifications, and changes that require elevation. [Windows Release](https://github.com/SMYQH/ChatGPTDesktopManager/actions/workflows/release.yml)

Both downloads include .NET and the Windows App SDK runtime. The Windows target starts at build 19044. [Release and acceptance guide](docs/RELEASING.md)

## Build

Use the .NET 10 SDK on Windows. Clone or extract the source into a short path such as `C:\src\ChatGPTDesktopManager`. Deep paths can cause WinUI error `WMC1006` for the intermediate app assembly. Build and test from the source root. [Windows path length limits](https://learn.microsoft.com/windows/win32/fileio/maximum-file-path-limitation)

```powershell
dotnet build src/ChatGPTDesktopManager.sln -p:Platform=x64
dotnet test src/ChatGPTDesktopManager.sln -p:Platform=x64
./scripts/Build-WindowsDelivery.ps1 -InnoCompiler 'C:\Program Files\Inno Setup 7\ISCC.exe'
```

The delivery command uses Inno Setup 7.1.0 and writes **Setup.exe**, **protable.zip**, and **SHA256SUMS.txt** to a versioned directory under **artifacts**. For a single architecture development build, set the platform to **x64** or **ARM64**.

## 中文简介

本项目在 Windows 上统一管理包含 ChatGPT 和 Codex 的桌面应用。界面支持英语和简体中文。管理器可以验证并安装官方 MSIX、恢复应用内更新策略、导入和预览本地主题或壁纸。应用内主题需要兼容的渲染器和用户明确启用的本机调试端口。关闭端口前，请保存工作并完全退出 ChatGPT，再使用“恢复官方外观”。

使用 **Setup.exe** 正式安装管理器。**protable.zip** 供测试使用。解压到可写目录后，进入 **x64** 或 **arm64** 文件夹并运行 **ChatGPTDesktopManager.App.exe**。

## Source and distribution

ChatGPT Desktop Manager is independent of OpenAI. Project source is licensed under [AGPL-3.0](LICENSE). Manager builds are unsigned. The previous projects stay in the local-only `bak/` directory. See [release procedures](docs/RELEASING.md), [security](docs/SECURITY.md) and [third-party notices](docs/THIRD-PARTY-NOTICES.md).
