[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Executable,
    [switch] $ExpectInactiveDailySchedule,
    [string] $ScreenshotDirectory,
    [ValidateSet('en-US', 'zh-Hans')]
    [string] $ExpectedLanguage,
    [switch] $ExpectDarkAppearance,
    [switch] $CheckPackageCatalog,
    [switch] $VerifyWallpaperPreview,
    [switch] $VerifyWallpaper,
    [switch] $VerifyUpdatePolicy,
    [switch] $VerifyDiagnosticClipboard
)

$ErrorActionPreference = 'Stop'
if ($ExpectDarkAppearance -and !$ScreenshotDirectory) {
    throw 'Specify a screenshot directory for dark appearance acceptance.'
}
if ($VerifyWallpaper -and ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$ScreenshotDirectory)) {
    throw 'Wallpaper acceptance installs, launches, and stops ChatGPT on a disposable runner. Use a GitHub-hosted runner and specify a screenshot directory.'
}
if ($VerifyWallpaperPreview -and !$ScreenshotDirectory) {
    throw 'Specify a screenshot directory for wallpaper preview acceptance.'
}
if ($VerifyUpdatePolicy -and ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$ScreenshotDirectory)) {
    throw 'Update policy acceptance writes system policy. Use a GitHub-hosted runner and specify a screenshot directory.'
}
if ($VerifyDiagnosticClipboard -and ($env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$ScreenshotDirectory)) {
    throw 'Diagnostics acceptance uses the system clipboard. Use a GitHub-hosted runner and specify a screenshot directory.'
}
$verifyTransparencyClose = $VerifyWallpaperPreview -and !$VerifyWallpaper
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
if ($VerifyWallpaper) {
    & "$PSScriptRoot/testing/Import-WarningLayout.ps1"
}

if ($ScreenshotDirectory) {
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class ManagerWindowCapture
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }

    private const uint RenderFullContent = 2;
    private delegate bool WindowCallback(nint window, nint state);

    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();
    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(nint window, out Rect bounds);
    [DllImport("user32.dll")]
    private static extern bool PrintWindow(nint window, nint deviceContext, uint flags);
    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, int flags);
    [DllImport("user32.dll")]
    public static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")]
    public static extern uint GetDpiForWindow(nint window);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowCallback callback, nint state);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(nint window);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    public static bool Capture(nint window, nint deviceContext) => PrintWindow(window, deviceContext, RenderFullContent);

    public static nint FindPopup(nint manager, int x, int y)
    {
        GetWindowThreadProcessId(manager, out uint managerProcess);
        nint popup = 0;
        EnumWindows((window, _) =>
        {
            if (window == manager || !IsWindowVisible(window))
                return true;
            GetWindowThreadProcessId(window, out uint process);
            if (process != managerProcess || !GetWindowRect(window, out Rect bounds))
                return true;
            if (x < bounds.Left || x >= bounds.Right || y < bounds.Top || y >= bounds.Bottom)
                return true;
            popup = window;
            return false;
        }, 0);
        return popup;
    }
}
'@
    $ScreenshotDirectory = [IO.Directory]::CreateDirectory($ScreenshotDirectory).FullName
}
$script:previousScreenshotHash = $null

function Wait-WindowElement($Window, $Condition, [string] $Description, [int] $TimeoutSeconds = 15) {
    $scope = [System.Windows.Automation.TreeScope]::Descendants
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        foreach ($element in $Window.FindAll($scope, $Condition)) {
            if (!$element.Current.IsOffscreen) { return $element }
        }
        Start-Sleep -Milliseconds 200
    } while ($wait.Elapsed.TotalSeconds -lt $TimeoutSeconds)

    throw "Manager window did not show $Description."
}

function Get-LocalizedNames([string] $Key) {
    $languages = if ($ExpectedLanguage) { $ExpectedLanguage } else { 'en-US', 'zh-Hans' }
    foreach ($language in $languages) {
        $path = Join-Path $PSScriptRoot "../src/ChatGPTDesktopManager.App/Strings/$language/Resources.resw"
        [xml]$resources = Get-Content -LiteralPath $path -Raw -Encoding utf8
        $resources.SelectSingleNode("/root/data[@name='$Key']/value").InnerText
    }
}

function New-LocalizedNameCondition([string] $Key) {
    $conditions = foreach ($name in (Get-LocalizedNames $Key)) {
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    }
    if ($conditions.Count -eq 1) { return $conditions[0] }
    return [System.Windows.Automation.OrCondition]::new([System.Windows.Automation.Condition[]]$conditions)
}

function Find-WindowControl([string] $Identifier) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Identifier)
    Wait-WindowElement $window $condition $Identifier
}

function Get-PersistedWallpaperTransparency([string] $Path) {
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return $null }

    try {
        $saved = Get-Content -LiteralPath $Path -Raw -Encoding utf8 | ConvertFrom-Json -ErrorAction Stop
        $themes = $saved.PSObject.Properties['themes'].Value
        $entry = if ($null -ne $themes) { $themes.PSObject.Properties['wallpaper-smoke-test'].Value }
        $transparency = 0
        if ($saved.schemaVersion -eq 1 -and $null -ne $entry -and
            [int]::TryParse([string]$entry.transparency, [ref]$transparency) -and
            $transparency -ge 0 -and $transparency -le 100) {
            return $transparency
        }
    }
    catch {
        # The manager replaces an unreadable preference file on its next write.
    }
    return $null
}

function Select-ManagerSection([string] $Name) {
    $navigation = Find-WindowControl "Navigation$Name"
    $navigation.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $heading = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'SectionHeading')
    $selectedHeading = [System.Windows.Automation.AndCondition]::new($heading, (New-LocalizedNameCondition $Name))
    $null = Wait-WindowElement $window $selectedHeading "the $Name page"
}

function Set-CaptureWindowSize([int] $Width, [int] $Height = 760) {
    $area = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $width = [Math]::Min($Width, $area.Width - 20)
    $height = [Math]::Min($Height, $area.Height - 20)
    if (![ManagerWindowCapture]::SetWindowPos($process.MainWindowHandle, [IntPtr](-1),
        $area.Left + 10, $area.Top + 10, $width, $height, 0x40)) {
        throw 'Could not position the manager window.'
    }
}

function Get-WindowScreenshot([IntPtr] $Handle, [string] $Step, [switch] $SkipBlank) {
    $bounds = New-Object ManagerWindowCapture+Rect
    if (![ManagerWindowCapture]::GetWindowRect($Handle, [ref]$bounds)) {
        throw "Could not measure the window for $Step."
    }

    $bitmap = [Drawing.Bitmap]::new($bounds.Right - $bounds.Left, $bounds.Bottom - $bounds.Top)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $png = [IO.MemoryStream]::new()
    try {
        $deviceContext = $graphics.GetHdc()
        try {
            if (![ManagerWindowCapture]::Capture($Handle, $deviceContext)) { throw "Window capture failed for $Step." }
        }
        finally { $graphics.ReleaseHdc($deviceContext) }

        $firstPixel = $bitmap.GetPixel(4, 4).ToArgb()
        $varied = $false
        for ($y = 8; $y -lt $bitmap.Height - 4 -and !$varied; $y += 13) {
            for ($x = 8; $x -lt $bitmap.Width - 4; $x += 13) {
                if ($bitmap.GetPixel($x, $y).ToArgb() -eq $firstPixel) { continue }
                $varied = $true
                break
            }
        }
        if (!$varied) {
            if ($SkipBlank) { return }
            throw "The screenshot for $Step is blank."
        }
        $bitmap.Save($png, [Drawing.Imaging.ImageFormat]::Png)
        return ,($png.ToArray())
    }
    finally {
        $png.Dispose()
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}

function Save-WindowScreenshot([string] $Step, $PopupAnchor) {
    if (!$ScreenshotDirectory) { return }

    # Wait for the native popup and navigation transitions to settle before capturing the windows.
    Start-Sleep -Milliseconds 350
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        $null = [ManagerWindowCapture]::DwmFlush()
        $handle = $process.MainWindowHandle
        $image = Get-WindowScreenshot $handle $Step
        $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($image))
        if ($PopupAnchor) {
            $point = $PopupAnchor.Current.BoundingRectangle
            $popupWindow = [ManagerWindowCapture]::FindPopup($handle, [int]($point.Left + $point.Width / 2),
                [int]($point.Top + $point.Height / 2))
            if ($popupWindow -eq [IntPtr]::Zero) { throw "Could not find the popup window for $Step." }
            $popupImage = Get-WindowScreenshot $popupWindow "$Step-popup"
            $hash += [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($popupImage))
        }
        if ($hash -cne $script:previousScreenshotHash) {
            if ($PopupAnchor) {
                [IO.File]::WriteAllBytes((Join-Path $ScreenshotDirectory "$Step-popup.png"), $popupImage)
            }
            [IO.File]::WriteAllBytes((Join-Path $ScreenshotDirectory "$Step.png"), $image)
            $script:previousScreenshotHash = $hash
            "Captured $Step."
            return
        }
        Start-Sleep -Milliseconds 200
    } while ($wait.Elapsed.TotalSeconds -lt 5)
    throw "The screenshot for $Step did not change."
}

function Assert-DarkScreenshot([string] $Step, [switch] $SolidPopup) {
    if (!$ExpectDarkAppearance) { return }

    $bitmap = [Drawing.Bitmap]::new((Join-Path $ScreenshotDirectory "$Step.png"))
    try {
        $offsets = if ($SolidPopup) { 2..18 | ForEach-Object { $_ / 20 } } else { 0.25, 0.5, 0.75 }
        $pixels = foreach ($y in $offsets) {
            foreach ($x in $offsets) {
                $bitmap.GetPixel([int]($bitmap.Width * $x), [int]($bitmap.Height * $y))
            }
        }
        $darkPixels = @($pixels.Where({ $_.GetBrightness() -lt 0.5 }))
        if ($darkPixels.Count * 2 -le $pixels.Count) { throw "The screenshot for $Step did not show dark mode." }
        if ($SolidPopup) {
            # A solid background covers most of the popup interior after accounting for text and selection.
            $fill = $darkPixels | Group-Object { $_.ToArgb() } | Sort-Object Count -Descending | Select-Object -First 1
            if ($fill.Count * 2 -le $pixels.Count) { throw "The popup in $Step did not show a solid dark fill." }
        }
    }
    finally { $bitmap.Dispose() }
}

function Open-ScheduleMenu($Mode) {
    $popup = $Mode.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
    $popup.Expand()
    if ($popup.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::Expanded) {
        throw 'The schedule chooser did not expand.'
    }
    return $popup
}

function Find-ScheduleOption($Mode, [string] $Key) {
    $listItem = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $option = [System.Windows.Automation.AndCondition]::new($listItem, (New-LocalizedNameCondition $Key))
    Wait-WindowElement $Mode $option $Key
}

function Invoke-LocalizedButton([string] $Key) {
    $buttonType = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Button)
    $condition = [System.Windows.Automation.AndCondition]::new($buttonType, (New-LocalizedNameCondition $Key))
    $button = Wait-WindowElement $window $condition $Key
    $button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
}

function Test-DiagnosticPreview {
    $filter = Find-WindowControl 'DiagnosticIssuesOnly'
    $toggle = $filter.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $count = Find-WindowControl 'DiagnosticCount'
    $reading = @(Get-LocalizedNames DiagnosticReading)
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while ($count.Current.Name -cin $reading -and $wait.Elapsed.TotalSeconds -lt 15) {
        Start-Sleep -Milliseconds 100
    }
    if ($toggle.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::Off -or
        $count.Current.Name -cin ($reading + @(Get-LocalizedNames DiagnosticUnavailable))) {
        throw 'Diagnostics did not load recent activity.'
    }
    $toggle.Toggle()
    Save-WindowScreenshot '08a-diagnostic-issues'
    if ($toggle.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) {
        throw 'Diagnostics did not enable the issue filter.'
    }
    Invoke-LocalizedButton 'DiagnosticsRefresh.Content'
    Set-CaptureWindowSize 370
    Save-WindowScreenshot '08b-narrow-diagnostic-issues'
    if ($toggle.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) {
        throw 'Refreshing diagnostics cleared the issue filter.'
    }
    $toggle.Toggle()
}

function Test-DownloadSettingsUndo {
    Select-ManagerSection 'Settings'
    $resume = Find-WindowControl 'ResumeDownloads'
    $toggle = $resume.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    $original = $toggle.Current.ToggleState
    $toggle.Toggle()
    $unsaved = New-LocalizedNameCondition SettingsUnsaved
    $null = Wait-WindowElement $window $unsaved 'the unsaved download settings notice'
    Save-WindowScreenshot '08c-narrow-settings-unsaved'
    Invoke-LocalizedButton 'SettingsUndo.Content'
    Save-WindowScreenshot '08d-narrow-settings-restored'
    if ($toggle.Current.ToggleState -ne $original -or
        $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $unsaved)) {
        throw 'Undo did not restore the saved download settings.'
    }
}

function Add-WallpaperFixture {
    $themeDirectory = Join-Path $app.DirectoryName 'test-data/Themes'
    $null = [IO.Directory]::CreateDirectory($themeDirectory)
    $path = Join-Path $themeDirectory 'wallpaper-smoke-test.zip'
    $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $manifest = [IO.StreamWriter]::new($archive.CreateEntry('manifest.json').Open())
        try {
            $manifest.Write('{"schemaVersion":1,"id":"wallpaper-smoke-test","name":"Wallpaper smoke test","css":"","wallpaper":"assets/test.png"}')
        }
        finally { $manifest.Dispose() }
        $image = [Drawing.Bitmap]::new(1280, 720)
        try {
            $color = [Drawing.Graphics]::FromImage($image)
            try {
                $color.Clear([Drawing.Color]::MidnightBlue)
                $color.FillRectangle([Drawing.Brushes]::DeepSkyBlue, 96, 96, 1088, 192)
                $color.FillRectangle([Drawing.Brushes]::Magenta, 96, 384, 1088, 240)
            }
            finally { $color.Dispose() }
            $entry = $archive.CreateEntry('assets/test.png', [IO.Compression.CompressionLevel]::NoCompression).Open()
            try { $image.Save($entry, [Drawing.Imaging.ImageFormat]::Png) }
            finally { $entry.Dispose() }
        }
        finally { $image.Dispose() }
    }
    finally { $archive.Dispose() }
    return $path
}

function Test-WallpaperPreviewRecovery([string] $Archive, $PreviewCondition) {
    Select-ManagerSection 'Settings'
    Save-WindowScreenshot '14d-before-unreadable-wallpaper'
    $original = "$Archive.original"
    [IO.File]::Move($Archive, $original)
    try {
        # Simulate access denied on an already selected local theme without changing file permissions.
        $null = [IO.Directory]::CreateDirectory($Archive)
        $errorCondition = New-LocalizedNameCondition ThemeImagePreviewFailed
        try {
            Select-ManagerSection 'Appearance'
            $null = Wait-WindowElement $window $errorCondition 'the unreadable wallpaper preview message' 5
        }
        catch {
            if ($process.HasExited) { throw "Manager exited while reopening the unreadable wallpaper ($($process.ExitCode))." }
            throw
        }
        finally {
            if (!$process.HasExited) { Save-WindowScreenshot '14e-wallpaper-preview-unavailable' }
        }
    }
    finally {
        if ([IO.Directory]::Exists($Archive)) { [IO.Directory]::Delete($Archive) }
        [IO.File]::Move($original, $Archive)
    }

    Invoke-LocalizedButton 'ThemeRefreshLibrary.Content'
    try {
        $null = Wait-WindowElement $window $PreviewCondition 'the recovered wallpaper preview' 5
        foreach ($message in $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, $errorCondition)) {
            if (!$message.Current.IsOffscreen) { throw 'The wallpaper preview error remained visible after recovery.' }
        }
    }
    finally { Save-WindowScreenshot '14f-wallpaper-preview-recovered' }
}

function Assert-ActionLayout([string[]] $Keys, [switch] $ExpectWrap) {
    $bounds = foreach ($key in $Keys) {
        $button = Wait-WindowElement $window (New-LocalizedNameCondition $key) $key
        $button.Current.BoundingRectangle
    }
    $wrapped = $false
    for ($index = 1; $index -lt $bounds.Count; $index++) {
        $previous = $bounds[$index - 1]
        $current = $bounds[$index]
        if ([Math]::Abs($current.Top - $previous.Top) -le 1) {
            if ($current.Left -lt $previous.Right) { throw 'Actions overlap or appear out of order.' }
        }
        else {
            if ($current.Top -lt $previous.Bottom -or [Math]::Abs($current.Left - $bounds[0].Left) -gt 1) {
                throw 'Wrapped actions must start at the left of the next row.'
            }
            $wrapped = $true
        }
    }
    if ($bounds.Right | Where-Object { $_ -gt $window.Current.BoundingRectangle.Right }) {
        throw 'Actions extend beyond the window.'
    }
    if ($wrapped -ne $ExpectWrap.IsPresent) {
        if ($ExpectWrap) { throw 'Actions must wrap when the window is too narrow.' }
        throw 'Actions must share one row when they fit.'
    }
}

function Test-PackageActionLayout([string] $Step) {
    $keys = 'PackageCheck.Content', 'PackageInstall.Content'
    Set-CaptureWindowSize 560
    try {
        Select-ManagerSection 'Install'
        Save-WindowScreenshot "$Step-narrow-install-package-actions"
        Assert-ActionLayout $keys
    }
    finally { Set-CaptureWindowSize 1440 }
}

function Wait-UpdatePolicySwitch([System.Windows.Automation.ToggleState] $State) {
    $identifier = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'DisableUpdates')
    $enabled = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::IsEnabledProperty, $true)
    $toggleState = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.TogglePattern]::ToggleStateProperty, $State)
    $condition = [System.Windows.Automation.AndCondition]::new($identifier, $enabled, $toggleState)
    $element = Wait-WindowElement $window $condition "the $State update policy switch" 30
    $element.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
}

function Test-PolicyActionLayout([string] $Step) {
    $keys = 'PolicyRefresh.Content'
    Assert-ActionLayout $keys

    Set-CaptureWindowSize 370
    try {
        Save-WindowScreenshot "$Step-narrow-updates"
        $scroller = Find-WindowControl 'BodyScroll'
        $pattern = $null
        if ($scroller.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern, [ref] $pattern) -and
            $pattern.Current.VerticallyScrollable) {
            $pattern.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
            Save-WindowScreenshot "$Step-narrow-policy-actions"
        }
        Assert-ActionLayout $keys
    }
    finally { Set-CaptureWindowSize 1440 }
}

function Test-PolicyRoundTrip([string] $PolicyPath, [string] $BackupPath, [string] $Step, [switch] $VerifyActionLayout) {
    $originalHash = if ([IO.File]::Exists($PolicyPath)) { (Get-FileHash -LiteralPath $PolicyPath -Algorithm SHA256).Hash }
    $toggle = Wait-UpdatePolicySwitch Off
    $script:previousScreenshotHash = $null
    Save-WindowScreenshot "$Step-before"
    try {
        $toggle.Toggle()
        $toggle = Wait-UpdatePolicySwitch On
        $null = Wait-WindowElement $window (New-LocalizedNameCondition PolicyPendingRestart) 'the ChatGPT restart guidance'
        if (![IO.File]::Exists($BackupPath) -or
            [IO.File]::ReadAllText($PolicyPath) -cnotmatch '(?m)^in_app_updates = false(?:[ \t]*#.*)?[ \t]*\r?$') {
            throw 'The switch must write the local update policy and keep a recovery file.'
        }
    }
    finally { Save-WindowScreenshot "$Step-disable-result" }
    if ($VerifyActionLayout) { Test-PolicyActionLayout $Step }

    try {
        $toggle.Toggle()
        $null = Wait-UpdatePolicySwitch Off
        $null = Wait-WindowElement $window (New-LocalizedNameCondition PolicyRestoredPendingRestart) 'the ChatGPT restart guidance after restoring the policy'
        $restoredHash = if ([IO.File]::Exists($PolicyPath)) { (Get-FileHash -LiteralPath $PolicyPath -Algorithm SHA256).Hash }
        if ($restoredHash -cne $originalHash -or [IO.File]::Exists($BackupPath)) {
            throw 'Restoring updates must recover the original policy bytes or original absence and clear the recovery file.'
        }
    }
    finally { Save-WindowScreenshot "$Step-restore-result" }
}

function Test-UpdatePolicy {
    $directory = Join-Path ([Environment]::GetFolderPath('CommonApplicationData')) 'OpenAI/Codex'
    $policy = Join-Path $directory 'requirements.toml'
    $backup = Join-Path $directory '.chatgpt-desktop-manager/update-policy-backup.json'
    if ((Test-Path -LiteralPath $policy) -or (Test-Path -LiteralPath $backup)) {
        throw 'Update policy acceptance requires a clean system policy and recovery path.'
    }

    Test-PolicyRoundTrip $policy $backup '14-new-update-policy' -VerifyActionLayout
    'The installed switch removed the policy it created from an absent file.'

    $fixture = @'
# Native update policy restore fixture
[features]
in_app_updates = true # Retain this comment.
'@
    try {
        [IO.File]::WriteAllText($policy, $fixture)
        $acl = Get-Acl -LiteralPath $policy
        $acl.SetOwner([Security.Principal.SecurityIdentifier]::new(
            [Security.Principal.WellKnownSidType]::BuiltinAdministratorsSid, $null))
        Set-Acl -LiteralPath $policy -AclObject $acl
        Invoke-LocalizedButton 'PolicyRefresh.Content'
        Test-PolicyRoundTrip $policy $backup '15-existing-update-policy'
        'The installed switch restored the original policy byte for byte.'
    }
    finally { [IO.File]::Delete($policy) }
}

function Test-WallpaperPreview {
    $archive = Add-WallpaperFixture
    $actionKeys = 'ThemeImportArchive.Content', 'ThemeImportWallpaper.Content', 'ThemeRefreshLibrary.Content'
    try {
        Set-CaptureWindowSize 1440
        Select-ManagerSection 'Appearance'
        Invoke-LocalizedButton 'ThemeRefreshLibrary.Content'
        $themeName = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty, 'Wallpaper smoke test')
        $listItem = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
        $theme = Wait-WindowElement $window ([System.Windows.Automation.AndCondition]::new($themeName, $listItem)) 'the wallpaper fixture'
        Save-WindowScreenshot '13a-wallpaper-library'
        $theme.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        $previewCondition = New-LocalizedNameCondition ThemePreviewLabel
        $null = Wait-WindowElement $window $previewCondition 'the wallpaper preview'
        Save-WindowScreenshot '14-wallpaper-preview'

        Set-CaptureWindowSize 560
        Save-WindowScreenshot '14a-narrow-wallpaper-preview'
        Assert-ActionLayout $actionKeys
        # Short desktops can put the session card below the fold. Measure both controls at the same scroll position.
        $scroller = Find-WindowControl 'BodyScroll'
        $scroll = $null
        $canScroll = $scroller.TryGetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern, [ref] $scroll) -and
            $scroll.Current.VerticallyScrollable
        if ($canScroll) {
            $scroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
            Save-WindowScreenshot '14a-narrow-wallpaper-session'
        }
        $preview = Wait-WindowElement $window $previewCondition 'the narrow wallpaper preview'
        $enable = Wait-WindowElement $window (New-LocalizedNameCondition 'ThemeStart.Content') 'the narrow in-app theme action'
        if ($enable.Current.BoundingRectangle.Top -lt $preview.Current.BoundingRectangle.Bottom) {
            throw 'The narrow wallpaper preview must appear before the in-app theme action.'
        }

        if ($canScroll) {
            $scroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0)
        }
        Set-CaptureWindowSize 370
        Save-WindowScreenshot '14aa-wrapped-wallpaper-actions'
        Assert-ActionLayout $actionKeys -ExpectWrap

        Set-CaptureWindowSize 1440
        Select-ManagerSection 'Settings'
        Save-WindowScreenshot '14b-preview-navigation-away'
        Select-ManagerSection 'Appearance'
        $null = Wait-WindowElement $window $previewCondition 'the reopened wallpaper preview'
        Save-WindowScreenshot '14c-reopened-wallpaper-preview'
        Test-WallpaperPreviewRecovery $archive $previewCondition
        if ($verifyTransparencyClose) { $script:closeCheckArchive = $archive }
    }
    finally {
        if (!$VerifyWallpaper -and !$script:closeCheckArchive) { [IO.File]::Delete($archive) }
    }
}

function Get-OfficialChatGptProcess {
    Get-Process -Name ChatGPT -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -match '\\WindowsApps\\OpenAI\.Codex_[^\\]+__2p2nqsd0c76g0\\app\\ChatGPT\.exe$'
    }
}

function Assert-ManagedChatGptProcess([int] $ProcessId, [datetime] $StartTime, [int] $DebugPort) {
    $current = Get-OfficialChatGptProcess | Where-Object Id -eq $ProcessId
    $listeners = @(Get-NetTCPConnection -State Listen -LocalPort $DebugPort -ErrorAction SilentlyContinue)
    if (!$current -or $current.StartTime -ne $StartTime -or $listeners.Count -ne 1 -or
        $listeners[0].LocalAddress -ne '127.0.0.1' -or $listeners[0].OwningProcess -ne $ProcessId) {
        throw 'Expected the original ChatGPT process and its IPv4 loopback debugger to stay open.'
    }
}

function Save-ChatGptScreenshot([string] $Step, [switch] $WaitForStableFrame) {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    $previousHash = $null
    $sawWindow = $false
    do {
        $hash = $null
        $browser = Get-OfficialChatGptProcess | Where-Object MainWindowHandle -ne ([IntPtr]::Zero) | Select-Object -First 1
        if ($browser) {
            $sawWindow = $true
            $null = [ManagerWindowCapture]::DwmFlush()
            $image = Get-WindowScreenshot $browser.MainWindowHandle $Step -SkipBlank
            if ($image) {
                $hash = if ($WaitForStableFrame) { [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($image)) }
                if (!$WaitForStableFrame -or $hash -ceq $previousHash) {
                    [IO.File]::WriteAllBytes((Join-Path $ScreenshotDirectory "$Step.png"), $image)
                    "Captured $Step."
                    return
                }
            }
        }
        $previousHash = $hash
        Start-Sleep -Milliseconds 250
    } while ($wait.Elapsed.TotalSeconds -lt 15)
    if ($previousHash) { throw "The ChatGPT screenshot for $Step did not settle." }
    if ($sawWindow) { throw "The ChatGPT window did not render a usable screenshot for $Step." }
    throw "The ChatGPT window did not appear for $Step."
}

function Start-WallpaperSession([string] $Step) {
    $null = Wait-WindowElement $window (New-LocalizedNameCondition 'ThemeSessionHint.Text') 'the local debugger warning'
    Save-WindowScreenshot $Step
    Invoke-LocalizedButton 'ThemeStart.Content'
}

function Confirm-WallpaperRestore([string] $Step) {
    Invoke-LocalizedButton 'ThemeRestore.Content'
    $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeRestoreTitle) 'the restore dialog'
    Save-WindowScreenshot $Step
    Invoke-LocalizedButton 'ThemeRestoreConfirm'
}

function Test-InAppWallpaper([switch] $VerifyMissingChatGpt) {
    Set-CaptureWindowSize 1440
    $warning = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'ThemeDebuggerWarning')
    $scope = [System.Windows.Automation.TreeScope]::Descendants
    if ($VerifyMissingChatGpt) {
        Select-ManagerSection 'Appearance'
        Save-WindowScreenshot '11a-appearance-before-install'
        Start-WallpaperSession '11b-debugger-warning-before-install'
        try {
            $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeOfficialAppUnavailable) 'the install ChatGPT guidance'
        }
        finally {
            Save-WindowScreenshot '11c-chatgpt-install-required'
        }
        foreach ($notice in $window.FindAll($scope, $warning)) {
            if (!$notice.Current.IsOffscreen) { throw 'The debugger warning appeared before ChatGPT was installed.' }
        }
    }

    Select-ManagerSection 'Install'
    (Find-WindowControl 'CheckPackage').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $null = Wait-WindowElement $window (New-LocalizedNameCondition InstallAvailable) 'the official package offer'
    $storageBefore = (Find-WindowControl 'PackageStorageDetails').Current.Name
    Save-WindowScreenshot '12-official-package-offer'
    Test-PackageActionLayout '12'
    Select-ManagerSection 'Install'
    Invoke-LocalizedButton 'PackageInstall.Content'
    try {
        $null = Wait-WindowElement $window (New-LocalizedNameCondition PackageCompleted) 'a successful ChatGPT installation' 240
        $check = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'CheckPackage')
        $enabled = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::IsEnabledProperty, $true)
        $null = Wait-WindowElement $window ([System.Windows.Automation.AndCondition]::new($check, $enabled)) 'the enabled package check'
        $storageAfter = (Find-WindowControl 'PackageStorageDetails').Current.Name
        if ($storageBefore -notlike '* GiB*' -or $storageAfter -notlike '* GiB*') {
            throw "Expected disk capacity before and after install. Found '$storageBefore' and '$storageAfter'."
        }
        if ($VerifyMissingChatGpt -and $storageBefore -ceq $storageAfter) {
            throw "A fresh install kept the previous disk capacity '$storageAfter'."
        }
    }
    catch {
        "Package status reported $((Find-WindowControl 'PackageStatus').Current.Name)"
        throw
    }
    finally {
        Save-WindowScreenshot '13-install-result'
    }

    $reinstall = Find-WindowControl 'ReinstallPackage'
    $reinstall.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    $null = Wait-WindowElement $window (New-LocalizedNameCondition PackageReinstalled) 'a successful ChatGPT re-registration' 60
    Save-WindowScreenshot '13a-chatgpt-reinstalled'

    Test-WallpaperPreview
    foreach ($hint in $window.FindAll($scope, (New-LocalizedNameCondition ThemeOfficialAppUnavailable))) {
        if (!$hint.Current.IsOffscreen) { throw 'The install hint remained visible after ChatGPT was installed.' }
    }
    Start-WallpaperSession '15-debugger-warning'
    $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeWallpaperSurfaceUnavailable) 'the initial wallpaper result on the sign-in screen' 40
    Save-WindowScreenshot '16-debugger-ready'
    $null = Wait-WindowElement $window $warning 'the debugger warning'
    Save-ChatGptScreenshot '16-chatgpt-startup'
    $browser = Get-OfficialChatGptProcess | Where-Object MainWindowHandle -ne ([IntPtr]::Zero) | Select-Object -First 1
    $package = Split-Path -Leaf (Split-Path -Parent (Split-Path -Parent $browser.Path))
    if ($package.Split('_')[2] -ine $env:RUNNER_ARCH) {
        throw "Expected native $env:RUNNER_ARCH ChatGPT. Found $package."
    }
    "Verified native ChatGPT package $package."
    $chatWindow = [System.Windows.Automation.AutomationElement]::FromHandle($browser.MainWindowHandle)
    $signIn = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::NameProperty, 'Sign in to ChatGPT')
    try {
        $null = Wait-WindowElement $chatWindow $signIn 'the signed-out ChatGPT screen' 30
    }
    catch {
        Save-ChatGptScreenshot '17-unexpected-chatgpt-startup'
        throw
    }
    # UI Automation may expose the sign-in controls while the startup overlay is fading.
    Save-ChatGptScreenshot '17-chatgpt-sign-in' -WaitForStableFrame
    $debugCommand = (Get-CimInstance Win32_Process -Filter "ProcessId = $($browser.Id)").CommandLine
    $debugPort = [regex]::Match($debugCommand, '--remote-debugging-port=(\d+)').Groups[1].Value
    if (!$debugPort) { throw 'The ChatGPT browser has no debug port in its launch arguments.' }
    $browserStarted = $browser.StartTime
    Assert-ManagedChatGptProcess $browser.Id $browserStarted $debugPort

    # The automatic apply reached the sign-in screen without changing its appearance.
    Save-ChatGptScreenshot '18-chatgpt-sign-in-unchanged' -WaitForStableFrame

    $scale = [ManagerWindowCapture]::GetDpiForWindow($process.MainWindowHandle) / 96.0
    if ($scale -le 0) { throw 'Could not determine manager DPI.' }
    Set-CaptureWindowSize (900 * $scale) (400 * $scale)
    try {
        $scroller = Find-WindowControl 'BodyScroll'
        $scroll = $scroller.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        $scroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 100)
        $bar = Wait-WindowElement $window $warning 'the debugger warning while the Appearance page is scrolled'
        $restore = Wait-WindowElement $window (New-LocalizedNameCondition 'ThemeRestore.Content') 'the restore action while scrolled'
        $exitAction = Wait-WindowElement $window (New-LocalizedNameCondition 'ThemeForceExit.Content') 'the force-close action while scrolled'
        $bounds = $bar.Current.BoundingRectangle
        $a = $restore.Current.BoundingRectangle
        $b = $exitAction.Current.BoundingRectangle
        $scale = [ManagerWindowCapture]::GetDpiForWindow($process.MainWindowHandle) / 96.0
        $null = [WindowProbe.WarningLayout]::Measure($scale, $bounds, $a, $b)
        $viewport = (Find-WindowControl 'WarningViewport').Current.BoundingRectangle
        if (!$viewport.Contains($a) -or !$viewport.Contains($b)) {
            throw 'Debugger warning actions are not fully visible in the warning viewport.'
        }
        Save-WindowScreenshot '18c-debugger-warning-while-scrolled'
        $scroll.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, 0)
    }
    finally { Set-CaptureWindowSize 1440 }

    Confirm-WallpaperRestore '18d-restore-while-connected'
    $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeRestoredConnected) 'restored appearance with the debugger connected'
    $null = Wait-WindowElement $window $warning 'the retained debugger warning'
    Assert-ManagedChatGptProcess $browser.Id $browserStarted $debugPort

    Invoke-LocalizedButton 'ThemeApply.Content'
    $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeWallpaperSurfaceUnavailable) 'the wallpaper retry on the sign-in screen' 40
    Assert-ManagedChatGptProcess $browser.Id $browserStarted $debugPort

    $archive = Join-Path $app.DirectoryName 'test-data/Themes/wallpaper-smoke-test.zip'
    Rename-Item -LiteralPath $archive -NewName 'wallpaper-smoke-test.zip.disabled'
    Invoke-LocalizedButton 'ThemeApply.Content'
    try {
        $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeReadFailed) 'the missing local theme message'
    }
    finally {
        Save-WindowScreenshot '18a-theme-unreadable'
    }

    Invoke-LocalizedButton 'ThemeRefreshLibrary.Content'
    try {
        $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeEmpty) 'the refreshed empty library'
        $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeReadFailed) 'the retained theme error'
        $null = Wait-WindowElement $window (New-LocalizedNameCondition 'ThemeRestore.Content') 'the recovery action'
    }
    finally {
        Save-WindowScreenshot '18b-theme-recovery-after-refresh'
    }

    Get-OfficialChatGptProcess | Stop-Process -ErrorAction SilentlyContinue
    $wait = [Diagnostics.Stopwatch]::StartNew()
    while ((Get-OfficialChatGptProcess) -and $wait.Elapsed.TotalSeconds -lt 10) { Start-Sleep -Milliseconds 200 }
    if (Get-OfficialChatGptProcess) { throw 'The test ChatGPT processes did not exit.' }

    $marker = Join-Path $app.DirectoryName 'test-data/renderer-restart.pending'
    $lock = [IO.File]::Open($marker, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        Confirm-WallpaperRestore '19-restore-consent'
        try {
            $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeRestoreRecordBlocked) 'the blocked recovery file guidance'
            $null = Wait-WindowElement $window $warning 'the retained debugger warning'
            if (![IO.File]::Exists($marker) -or (Get-OfficialChatGptProcess)) {
                throw 'A blocked restore must keep the recovery file and leave ChatGPT closed.'
            }
        }
        finally { Save-WindowScreenshot '19a-restore-record-blocked' }
    }
    finally { $lock.Dispose() }

    Confirm-WallpaperRestore '19b-restore-retry-consent'
    $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemeRestored) 'restored official appearance'
    Save-WindowScreenshot '20-official-appearance-restored'
    if ([IO.File]::Exists($marker)) { throw 'The recovery file remained after restore.' }
    foreach ($notice in $window.FindAll($scope, $warning)) {
        if (!$notice.Current.IsOffscreen) { throw 'The debugger warning remained visible after restore.' }
    }
    if ((Get-Process -Name ChatGPT -ErrorAction SilentlyContinue) -or
        (Get-NetTCPConnection -State Listen -LocalPort $debugPort -ErrorAction SilentlyContinue)) {
        throw 'Restoring after full exit must leave ChatGPT closed and its debugger port free.'
    }
}

$app = Get-Item -LiteralPath $Executable
$closeCheckArchive = $null
$transparencyPath = $null
$persistedTransparency = $null
$expectedTransparency = $null
if ($verifyTransparencyClose) {
    $transparencyPath = Join-Path $app.DirectoryName 'test-data/wallpaper-transparency.json'
    $persistedTransparency = Get-PersistedWallpaperTransparency $transparencyPath
    $expectedTransparency = if ($persistedTransparency -eq 73) { 74 } else { 73 }
}
$installedChatGptVersion = powershell.exe -NoProfile -NonInteractive -Command (
    'Get-AppxPackage -Name OpenAI.Codex -PackageTypeFilter Main -ErrorAction Stop | ' +
    'Where-Object PackageFamilyName -CEQ OpenAI.Codex_2p2nqsd0c76g0 | ' +
    'Sort-Object Version -Descending | Select-Object -First 1 | ForEach-Object { $_.Version.ToString() }')
if ($LASTEXITCODE -ne 0) { throw 'Could not check the ChatGPT package registration.' }
if ($VerifyDiagnosticClipboard) {
    $logDirectory = [IO.Directory]::CreateDirectory((Join-Path $app.DirectoryName 'test-data/Diagnostics'))
    $timestamp = [DateTimeOffset]::UtcNow.ToString('O', [Globalization.CultureInfo]::InvariantCulture)
    $allowedDiagnostic = "$timestamp`tappearance`tfailed"
    $discardedDiagnostic = 'diagnostic-private-fixture'
    Set-Content -LiteralPath (Join-Path $logDirectory.FullName 'activity.previous.log') -Value @(
        $allowedDiagnostic
        "$timestamp`tappearance`t$discardedDiagnostic"
    )
}
if ($VerifyWallpaper) {
    if (Get-Process -Name ChatGPT -ErrorAction SilentlyContinue) {
        throw 'Wallpaper acceptance requires a fresh runner with ChatGPT closed.'
    }
}
$process = Start-Process -FilePath $app.FullName -WorkingDirectory $app.DirectoryName -PassThru
$previousDpi = [IntPtr]::Zero
try {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        $process.Refresh()
        if ($process.HasExited) { throw "Manager exited before opening its window ($($process.ExitCode))." }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 200
    } while ($wait.Elapsed.TotalSeconds -lt 30)

    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Manager window did not open within 30 seconds.' }
    if ($ScreenshotDirectory) {
        $previousDpi = [ManagerWindowCapture]::SetThreadDpiAwarenessContext([IntPtr](-4))
        Set-CaptureWindowSize 1440
    }
    $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
    try {
        $heading = Find-WindowControl 'SectionHeading'
        $expectedHeadings = @(Get-LocalizedNames Install)
        if ($heading.Current.Name -cnotin $expectedHeadings) {
            throw "The startup heading was '$($heading.Current.Name)'. Expected $($expectedHeadings -join ' or ')."
        }
        $scheduleMode = Find-WindowControl 'ScheduleMode'
        $summary = Find-WindowControl 'PackageVersionSummary'
        $expectedSummary = if ($installedChatGptVersion) {
            Get-LocalizedNames PackageInstalledVersion | ForEach-Object { $_ -f $installedChatGptVersion }
        }
        else { Get-LocalizedNames PackageNotInstalled }
        if ($summary.Current.Name -cnotin $expectedSummary) {
            throw "Startup showed '$($summary.Current.Name)' for the local ChatGPT installation."
        }
        $scope = [System.Windows.Automation.TreeScope]::Descendants
        foreach ($button in $window.FindAll($scope, (New-LocalizedNameCondition 'PackageInstall.Content'))) {
            if (!$button.Current.IsOffscreen) { throw 'Startup offered a download before checking the official catalog.' }
        }
    }
    finally {
        Save-WindowScreenshot '01-startup-updates'
    }
    Assert-DarkScreenshot '01-startup-updates'

    if ($CheckPackageCatalog) {
        $check = Find-WindowControl 'CheckPackage'
        $check.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $wait.Restart()
        do {
            $status = Find-WindowControl 'PackageStatus'
            if ($check.Current.IsEnabled -and $status.Current.Name -cnotin @(Get-LocalizedNames InstallChecking)) { break }
            Start-Sleep -Milliseconds 200
        } while ($wait.Elapsed.TotalSeconds -lt 35)
        if (!$check.Current.IsEnabled) { throw 'The official package check did not finish.' }
        "Package check reported $($status.Current.Name)"
        Save-WindowScreenshot '02-package-check'
        if ($ScreenshotDirectory -and $status.Current.Name -cin @(Get-LocalizedNames InstallAvailable)) {
            Test-PackageActionLayout '02'
        }
    }

    if ($ExpectInactiveDailySchedule) {
        $null = Wait-WindowElement $window (New-LocalizedNameCondition ScheduleInactive) 'the inactive daily schedule notice'
        $save = Wait-WindowElement $window (New-LocalizedNameCondition ScheduleSave.Content) 'the schedule Save button'
        if (!$save.Current.IsEnabled -or !$scheduleMode.Current.IsEnabled) {
            throw 'The inactive schedule could not be repaired from Install and updates.'
        }
        'Install and updates reported the inactive daily schedule and enabled the Save button.'

        $popup = Open-ScheduleMenu $scheduleMode
        foreach ($key in 'ScheduleManual', 'ScheduleNotifyDaily', 'ScheduleDownloadAndInstallDaily') {
            $option = Find-ScheduleOption $scheduleMode $key
        }
        Save-WindowScreenshot '03-schedule-menu' $option
        Assert-DarkScreenshot '03-schedule-menu-popup' -SolidPopup
        $option.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        if ($popup.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Expanded) { $popup.Collapse() }
        $selection = $scheduleMode.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
        if ($selection.Count -ne 1 -or $selection[0].Current.Name -cnotin @(Get-LocalizedNames ScheduleDownloadAndInstallDaily)) {
            throw 'The update mode chosen from the menu did not remain selected.'
        }
        Save-WindowScreenshot '04-schedule-selected'
    }
    else {
        $null = Wait-WindowElement $window (New-LocalizedNameCondition ScheduleInstallRequired) 'the portable schedule notice'
        if ($scheduleMode.Current.IsEnabled) { throw 'Scheduled updates are enabled in the portable app.' }
    }

    foreach ($action in 'PackageUninstall.Content', 'PackageReinstall.Content') {
        $button = $window.FindFirst($scope, (New-LocalizedNameCondition $action))
        $offersAction = $null -ne $button -and !$button.Current.IsOffscreen
        if ($offersAction -ne [bool]$installedChatGptVersion) {
            throw "Install and updates must expose $action only when ChatGPT is registered."
        }
    }

    $step = 6
    foreach ($page in 'Appearance', 'Settings', 'Diagnostics') {
        Select-ManagerSection $page
        Save-WindowScreenshot ('{0:00}-{1}' -f $step, $page.ToLowerInvariant())
        $step++
    }
    if ($ScreenshotDirectory) {
        Test-DiagnosticPreview
        Test-DownloadSettingsUndo
        Select-ManagerSection 'Install'
        Set-CaptureWindowSize 560
        $scheduleMode = Find-WindowControl 'ScheduleMode'
        Save-WindowScreenshot '09-narrow-updates'
        $policyHeading = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants,
            (New-LocalizedNameCondition PolicyTitle.Text))
        if (!$policyHeading) { throw 'Install and updates did not expose the in-app policy heading.' }
        if (!$policyHeading.Current.IsOffscreen -and
            $policyHeading.Current.BoundingRectangle.Top -lt $scheduleMode.Current.BoundingRectangle.Bottom) {
            throw 'The update schedule and in-app policy must stack in a narrow window.'
        }
        if ($ExpectInactiveDailySchedule) {
            $popup = Open-ScheduleMenu $scheduleMode
            $option = Find-ScheduleOption $scheduleMode 'ScheduleDownloadAndInstallDaily'
            Save-WindowScreenshot '10-narrow-schedule-menu' $option
            Assert-DarkScreenshot '10-narrow-schedule-menu-popup' -SolidPopup
            $popup.Collapse()
            Save-WindowScreenshot '11-narrow-schedule-closed'
        }
    }
    if ($ExpectInactiveDailySchedule) {
        if ($ScreenshotDirectory) { Set-CaptureWindowSize 1440 }
        Select-ManagerSection 'Install'
        $scheduleMode = Find-WindowControl 'ScheduleMode'
        $popup = Open-ScheduleMenu $scheduleMode
        $option = Find-ScheduleOption $scheduleMode 'ScheduleNotifyDaily'
        $option.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        if ($popup.Current.ExpandCollapseState -eq [System.Windows.Automation.ExpandCollapseState]::Expanded) { $popup.Collapse() }
        Save-WindowScreenshot '12-schedule-repair-ready'
        Invoke-LocalizedButton 'ScheduleSave.Content'
        try {
            $null = Wait-WindowElement $window (New-LocalizedNameCondition ScheduleSaved) 'the saved daily schedule confirmation'
        }
        finally {
            Save-WindowScreenshot '13-schedule-repair-result'
        }
    }
    if ($VerifyUpdatePolicy) {
        Set-CaptureWindowSize 1440
        Select-ManagerSection 'Install'
        Test-UpdatePolicy
    }
    if ($VerifyWallpaper) { Test-InAppWallpaper -VerifyMissingChatGpt:(!$installedChatGptVersion) }
    elseif ($VerifyWallpaperPreview) { Test-WallpaperPreview }
    if ($VerifyDiagnosticClipboard) {
        Set-CaptureWindowSize 1440
        Select-ManagerSection 'Diagnostics'
        Save-WindowScreenshot '21-diagnostics-before-copy'
        Invoke-LocalizedButton 'DiagnosticsCopyButton.Content'
        try {
            $null = Wait-WindowElement $window (New-LocalizedNameCondition DiagnosticCopied) 'Diagnostics copy confirmation'
        }
        finally {
            Save-WindowScreenshot '22-diagnostics-copy-feedback'
        }
    }
    $process.Refresh()
    if ($verifyTransparencyClose) {
        Select-ManagerSection 'Appearance'
        $null = Wait-WindowElement $window (New-LocalizedNameCondition ThemePreviewLabel) 'the selected wallpaper preview'
        $sliderId = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'TransparencySlider')
        $enabled = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::IsEnabledProperty, $true)
        $sliderCondition = [System.Windows.Automation.AndCondition]::new($sliderId, $enabled)
        $slider = Wait-WindowElement $window $sliderCondition 'the enabled wallpaper transparency slider'
        if ((Get-PersistedWallpaperTransparency $transparencyPath) -ne $persistedTransparency) {
            throw 'Wallpaper transparency changed before the close check.'
        }
        $slider.GetCurrentPattern([System.Windows.Automation.RangeValuePattern]::Pattern).SetValue(
            [double]$expectedTransparency)
    }
    $closeSent = $process.CloseMainWindow()
    if (!$closeSent -or !$process.WaitForExit(15000)) {
        $process.Refresh()
        if (!$process.HasExited) {
            $remainingWindow = $process.MainWindowHandle
            if ($ScreenshotDirectory -and $remainingWindow -ne [IntPtr]::Zero) {
                try {
                    $image = Get-WindowScreenshot $remainingWindow '23-close-timeout' -SkipBlank
                    if ($image) {
                        [IO.File]::WriteAllBytes((Join-Path $ScreenshotDirectory '23-close-timeout.png'), $image)
                    }
                }
                catch { Write-Warning "Could not capture the window after the close request. $_" }
            }
            throw "Manager did not exit after the close check (close sent: $closeSent, window present: $($remainingWindow -ne [IntPtr]::Zero))."
        }
    }
    if ($process.ExitCode -ne 0) { throw "Manager exited with code $($process.ExitCode)." }
    if ($verifyTransparencyClose) {
        $savedTransparency = Get-PersistedWallpaperTransparency $transparencyPath
        if ($savedTransparency -ne $expectedTransparency) {
            throw 'The wallpaper transparency selected just before close was not saved.'
        }
        'The wallpaper transparency selected just before close was saved.'
    }
    if ($VerifyDiagnosticClipboard) {
        $report = [Windows.Forms.Clipboard]::GetText()
        $reportLines = $report -split '\r?\n'
        if ($reportLines[0] -cne "exported-by`t$($app.VersionInfo.ProductVersion)") {
            throw 'The copied Diagnostics report must identify the running build.'
        }
        if ($report -cnotmatch '(?m)^windows-version\t[0-9.]+\r?$' -or
            $report -cnotmatch '(?m)^architecture\tOS=[A-Za-z0-9]+\tProcess=[A-Za-z0-9]+\r?$' -or
            $report -cnotmatch '(?m)^manager-mode\tportable\r?$' -or
            $report -cnotmatch '(?m)^chatgpt-version\t(?:[0-9.]+|unknown|not-installed)\r?$') {
            throw 'The copied Diagnostics report omitted safe system context.'
        }
        if ($reportLines -cnotcontains $allowedDiagnostic) {
            throw 'The copied Diagnostics report was unavailable after the manager closed.'
        }
        if ($report.Contains($discardedDiagnostic)) { throw 'The copied Diagnostics report contained a private fixture.' }
        if ($VerifyWallpaper) {
            $appearanceEvents = @('start-completed', 'apply-surface-unavailable', 'apply-theme-unreadable',
                'restore-pending', 'restore-record-blocked', 'restore-completed')
            if ($expectMissingChatGpt) { $appearanceEvents += 'start-app-unavailable' }
            foreach ($eventName in $appearanceEvents) {
                if ($report -cnotmatch "(?m)`tappearance`t$eventName`tduration-ms=\d+\r?$") {
                    throw "The copied Diagnostics report omitted $eventName."
                }
            }
        }
        'The manager build and sanitized events remained available after the manager closed.'
    }

    'Manager opened and closed its WinUI window.'
}
finally {
    if ($VerifyWallpaper) { Get-OfficialChatGptProcess | Stop-Process -ErrorAction SilentlyContinue }
    if ($previousDpi -ne [IntPtr]::Zero) {
        $null = [ManagerWindowCapture]::SetThreadDpiAwarenessContext($previousDpi)
    }
    if (!$process.HasExited) {
        $process.Kill()
        $null = $process.WaitForExit(5000)
    }
    $process.Dispose()
    if ($closeCheckArchive) { [IO.File]::Delete($closeCheckArchive) }
}
