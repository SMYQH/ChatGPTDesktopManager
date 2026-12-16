using System.Globalization;
using ChatGPTDesktopManager.App.Services;
using ChatGPTDesktopManager.App.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace ChatGPTDesktopManager.App.Views;

public sealed class DiagnosticRow
{
    public DiagnosticRow(DiagnosticActivity entry)
    {
        var (area, icon) = entry.Feature switch
        {
            "install" => ("Install", Symbol.Download),
            "appearance" => ("Appearance", Symbol.Pictures),
            "settings" => ("Settings", Symbol.Setting),
            "policy" => ("PolicyTitle.Text", Symbol.Permissions),
            "community" => ("CommunityThemes.Text", Symbol.Globe),
            "updates" when entry.Name.StartsWith("manager-", StringComparison.Ordinal) => ("SettingsManager.Text", Symbol.Sync),
            "updates" => ("ScheduleTitle.Text", Symbol.Calendar),
            _ => ("AppTitle", Symbol.AllApps)
        };
        Icon = icon;
        Issue = entry.IsIssue ? Visibility.Visible : Visibility.Collapsed;
        Routine = entry.IsIssue ? Visibility.Collapsed : Visibility.Visible;
        Title = $"{Strings.Get(area)} · {Strings.Get(OutcomeKey(entry))}";
        Description = entry.NetworkError is { } error ? NetworkErrorText.Describe(error)
            : entry.IsIssue && AdviceKey(entry.Feature, entry.Name) is { } key ? Strings.Get(key) : "";
        Details = $"{entry.Timestamp.ToLocalTime():G}  ·  {entry.Name}";
        if (entry.Detail.Length > 0)
            Details += "  ·  " + FormatDetail(entry.Detail);
    }

    public Symbol Icon { get; }
    public Visibility Issue { get; }
    public Visibility Routine { get; }
    public string Title { get; }
    public string Description { get; }
    public Visibility HasDescription => Description.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    public string Details { get; }

    private static string FormatDetail(string detail)
    {
        var separator = detail.IndexOf('=');
        if (separator < 0)
            return detail;
        var value = detail[(separator + 1)..];
        return detail[..separator] switch
        {
            "duration-ms" => value + " ms",
            "version" => value,
            "count" => string.Format(CultureInfo.CurrentCulture, Strings.Get("DiagnosticQuantity"), value),
            "bytes" when long.TryParse(value, CultureInfo.InvariantCulture, out var bytes) =>
                string.Format(CultureInfo.CurrentCulture, Strings.Get("DiagnosticBytes"), bytes),
            _ => detail
        };
    }

    private static string OutcomeKey(DiagnosticActivity entry) => entry.Name switch
    {
        "launch-portable" => "DiagnosticPortable",
        "launch-installed" => "DiagnosticInstalled",
        "read-local-disabled" => "PolicyToggle.OnContent",
        "read-no-local-block" => "PolicyToggle.OffContent",
        "read-started" => "DiagnosticReadingPolicy",
        "library-read" => "DiagnosticLibrary",
        "cache-load-started" => "DiagnosticLoadingPreferences",
        "cache-load-completed" => "DiagnosticPreferences",
        "cache-save-completed" => "SettingsSaved",
        "check-started" or "manager-check-started" => "DiagnosticChecking",
        "check-completed" or "manager-check-completed" => "DiagnosticChecked",
        "check-failed" or "check-source-unavailable" or "check-invalid-metadata" or "manager-check-failed"
            or "manager-check-invalid-metadata" => "DiagnosticCheckFailed",
        "deploy-source-unavailable" or "manager-download-failed" => "DiagnosticDownloadFailed",
        "manager-check-timeout" or "check-timeout" or "scheduled-timeout" => "DiagnosticCheckTimeout",
        "manager-check-current" => "SettingsManagerCurrent",
        "manager-check-available" => "DiagnosticUpdate",
        "download-cache-hit" => "DiagnosticCached",
        "download-parallel" => "DiagnosticParallel",
        "download-fallback" => "DiagnosticFallback",
        "download-size" => "DiagnosticPackageSize",
        "download-retry" => "DiagnosticRetry",
        "download-resume" => "DiagnosticResume",
        "download-verified" or "manager-download-verified" => "DiagnosticVerified",
        "deploy-version-before" => "DiagnosticBefore",
        "deploy-version-target" => "DiagnosticTarget",
        "deploy-version-after" => "DiagnosticAfter",
        "deploy-deferred" or "deploy-registration-pending" => "DiagnosticDeferred",
        "deploy-paused" => "DiagnosticPaused",
        "deploy-started" => "DiagnosticInstalling",
        "deploy-completed" => "DiagnosticDeployed",
        "remove-completed" => "PackageRemoved",
        "reinstall-completed" => "PackageReinstalled",
        "deploy-native-error" or "remove-native-error" or "reinstall-native-error" => "DiagnosticWindowsError",
        _ when entry.IsIssue => "DiagnosticIssue",
        _ when entry.Name.EndsWith("started", StringComparison.Ordinal) => "DiagnosticStarted",
        _ when entry.Name.EndsWith("completed", StringComparison.Ordinal) => "DiagnosticCompleted",
        _ when entry.Name.EndsWith("cancelled", StringComparison.Ordinal) => "DiagnosticCancelled",
        _ => "DiagnosticRecord"
    };

    internal static string? AdviceKey(string feature, string name) => name switch
    {
        "read-failed" when feature == "policy" => "PolicyFailed",
        "disable-failed" or "restore-failed" when feature == "policy" => "PolicyOutcomeFailed",
        "disable-conflict" or "restore-conflict" => "PolicyOutcomeConflict",
        "disable-access-denied" or "restore-access-denied" => "PolicyOutcomeAccessDenied",
        "disable-no-backup" or "restore-no-backup" => "PolicyOutcomeNoBackup",
        "disable-invalid-document" or "restore-invalid-document" => "PolicyOutcomeInvalidDocument",
        "disable-invalid-backup" or "restore-invalid-backup" => "PolicyOutcomeInvalidBackup",
        "local-query-failed" => "InstallLocalQueryFailed",
        "open-failed" => "PackageOpenFailed",
        "local-selection-invalid" => "PackageLocalFailed",
        "local-access-denied" => "PackageLocalDenied",
        "local-picker-failed" => "PackagePickerFailed",
        "check-source-unavailable" or "scheduled-source-unavailable" => "InstallSourceUnreachable",
        "check-invalid-metadata" or "deploy-invalid-metadata" or "scheduled-invalid-metadata" or "check-invalid-data" =>
            "InstallSourceInvalid",
        "check-architecture-unsupported" => "InstallArchitectureUnsupported",
        "check-windows-unsupported" => "InstallWindowsVersionUnsupported",
        "check-policy-restricted" => "PackagePolicyBlocked",
        "check-appx-disabled" or "check-licensing-disabled" => "PackageServiceDisabled",
        "deploy-source-unavailable" => "InstallDownloadFailed",
        "deploy-invalid-data" => "InstallDataInvalid",
        "deploy-deferred" or "deploy-registration-pending" => "DiagnosticDeferredAdvice",
        "deploy-no-release" => "InstallNoRelease",
        "remove-preservation-unavailable" => "PackagePreservationUnavailable",
        "deploy-verification-signature" => "PackageVerificationSignature",
        "deploy-verification-hash" => "PackageVerificationHash",
        "deploy-verification-length" => "PackageVerificationLength",
        "deploy-verification-identity" => "PackageVerificationIdentity",
        "deploy-verification-manifest" => "PackageVerificationManifest",
        "deploy-verification-inaccessible" => "PackageVerificationInaccessible",
        "deploy-verification-version" => "PackageVerificationVersion",
        "deploy-verification-publisher" => "PackageVerificationPublisher",
        "deploy-verification-architecture" => "PackageVerificationArchitecture",
        _ when feature == "install" || name.StartsWith("scheduled-", StringComparison.Ordinal) =>
            PackageAdviceKey(name.AsSpan(name.IndexOf('-') + 1)),
        "apply-surface-unavailable" or "resume-surface-unavailable" => "ThemeWallpaperSurfaceUnavailable",
        "apply-theme-unreadable" or "library-read-failed" => "ThemeReadFailed",
        "theme-picker-failed" or "wallpaper-picker-failed" => "ThemeOpenFailed",
        "wallpaper-preview-access-denied" => "ThemePreviewDenied",
        "wallpaper-preview-failed" or "wallpaper-preview-invalid" => "ThemeImagePreviewFailed",
        "theme-import-invalid" => "ThemeArchiveInvalid",
        "wallpaper-import-invalid" => "ThemeWallpaperInvalid",
        "theme-import-conflict" or "wallpaper-import-conflict" => "ThemeAlreadyExists",
        "theme-import-access-denied" or "wallpaper-import-access-denied" => "ThemeImportDenied",
        "theme-import-refresh-failed" or "wallpaper-import-refresh-failed" => "ThemeSavedRefreshFailed",
        "theme-import-failed" or "wallpaper-import-failed" => "ThemeInvalid",
        "apply-wallpaper-not-rendered" or "resume-wallpaper-not-rendered" => "ThemeWallpaperNotRendered",
        "apply-preference-save-failed" => "ThemePaletteSaveFailed",
        "palette-read-failed" => "ThemePaletteReadFailed",
        "apply-failed" or "resume-failed" or "pause-failed" => "ThemeChangeFailed",
        "connection-lost" => "ThemeConnectionLost",
        "transparency-save-failed" => "ThemeTransparencySaveFailed",
        "start-app-must-exit" => "ThemeAppMustExit",
        "start-close-denied" => "ThemeCloseDenied",
        "start-close-unverified" => "ThemeCloseUnverified",
        "start-close-pending" => "ThemeClosePending",
        "start-close-failed" => "ThemeCloseFailed",
        "start-app-unavailable" => "ThemeOfficialAppUnavailable",
        "start-activation-failed" => "ThemeActivationFailed",
        "start-access-denied" => "ThemeAccessDenied",
        "start-dream-skin-active" => "ThemeDreamSkinActive",
        "start-dream-skin-unverified" => "ThemeDreamSkinStateUnverified",
        "start-debug-launch-denied" => "ThemeDebugLaunchDenied",
        "start-process-unverified" => "ThemeProcessUnverified",
        "start-profile-unsupported" or "start-renderer-unverified" => "ThemeUnavailable",
        "restore-record-blocked" => "ThemeRestoreRecordBlocked",
        "restore-pending" or "start-restore-pending" => "ThemeRestorePending",
        "schedule-save-conflict" or "schedule-state-conflict" => "ScheduleConflict",
        "schedule-state-inactive" => "ScheduleInactive",
        "schedule-state-failed" => "ScheduleStatusFailed",
        "schedule-load-failed" => "ScheduleLoadFailed",
        "schedule-save-failed" => "ScheduleFailed",
        "schedule-save-access-denied" => "SchedulePermissionDenied",
        "cache-load-failed" => "SettingsCacheLoadFailed",
        "cache-browse-failed" => "SettingsBrowseCacheFailed",
        "cache-open-failed" => "SettingsOpenCacheFailed",
        "cache-save-busy" => "SettingsCacheBusy",
        "cache-save-invalid" => "SettingsCacheInvalid",
        "cache-save-access-denied" => "SettingsCacheAccessDenied",
        "cache-save-failed" => "SettingsCacheFailed",
        "manager-check-timeout" or "manager-download-timeout" => "SettingsManagerTimeout",
        "manager-check-invalid-metadata" => "SettingsManagerInvalidResponse",
        "manager-download-access-denied" => "SettingsManagerAccessDenied",
        "manager-check-unavailable" => "SettingsManagerUnavailable",
        "manager-check-failed" => "SettingsManagerFailed",
        "manager-download-failed" => "SettingsManagerDownloadFailed",
        "manager-download-invalid" or "manager-check-unverified" => "SettingsManagerUnverified",
        _ => null
    };

    private static string? PackageAdviceKey(ReadOnlySpan<char> outcome) => outcome switch
    {
        "native-error" => "DiagnosticNativeAdvice",
        "busy" => "PackageBusy",
        "access-denied" => "PackageAccessDenied",
        "invalid-package" or "verification-unverified" or "verification-none" => "PackageInvalidPackage",
        "insufficient-space" => "PackageInsufficientSpace",
        "source-changed" => "PackageSourceChanged",
        "registration-failed" => "PackageRegistrationFailed",
        "registration-mismatch" => "DiagnosticRegistrationMismatch",
        "deployment-failed" => "PackageDeploymentFailed",
        "policy-blocked" => "PackagePolicyBlocked",
        "dependency-failed" => "PackageDependencyFailed",
        "service-disabled" => "PackageServiceDisabled",
        "prerequisite-failed" => "PackagePrerequisiteFailed",
        "untrusted-certificate" => "PackageUntrustedCertificate",
        "timeout" => "InstallTimeout",
        _ => null
    };
}
