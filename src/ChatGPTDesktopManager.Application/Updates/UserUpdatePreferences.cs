namespace ChatGPTDesktopManager.Application.Updates;

public enum ChatGptUpdateMode { Manual, NotifyDaily, DownloadAndInstallDaily }

public sealed record DownloadPreferences(string CacheDirectory, bool ResumeAfterRestart = true);

public sealed record UserUpdatePreferences(DownloadPreferences Downloads, ChatGptUpdateMode ChatGptMode = ChatGptUpdateMode.Manual);
