[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Executable,
    [switch] $ExpectInactiveDailySchedule,
    [string] $ScreenshotDirectory,
    [switch] $CheckPackageCatalog
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

if ($ScreenshotDirectory) {
    Add-Type -AssemblyName System.Drawing, System.Windows.Forms
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

public static class ManagerWindowCapture
{
    [StructLayout(LayoutKind.Sequential)]
    public struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Point { public int X, Y; }

    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(nint window, int attribute, out Rect bounds, int size);
    [DllImport("dwmapi.dll")]
    public static extern int DwmFlush();
    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, int flags);
    [DllImport("user32.dll")]
    public static extern nint SetThreadDpiAwarenessContext(nint context);
    [DllImport("user32.dll")]
    private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(nint window, out uint processId);

    public static uint GetProcessAt(int x, int y)
    {
        nint window = WindowFromPoint(new Point { X = x, Y = y });
        GetWindowThreadProcessId(window, out uint processId);
        return processId;
    }
}
'@
    $ScreenshotDirectory = [IO.Directory]::CreateDirectory($ScreenshotDirectory).FullName
}
$script:previousScreenshotHash = $null

function Wait-WindowElement($Window, $Condition, [string] $Description) {
    $scope = [System.Windows.Automation.TreeScope]::Descendants
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        foreach ($element in $Window.FindAll($scope, $Condition)) {
            if (!$element.Current.IsOffscreen) { return $element }
        }
        Start-Sleep -Milliseconds 200
    } while ($wait.Elapsed.TotalSeconds -lt 15)

    throw "Manager window did not show $Description."
}

function Get-LocalizedNames([string] $Key) {
    foreach ($language in 'en-US', 'zh-Hans') {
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
    return [System.Windows.Automation.OrCondition]::new([System.Windows.Automation.Condition[]]$conditions)
}

function Find-WindowControl([string] $Identifier) {
    $condition = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Identifier)
    Wait-WindowElement $window $condition $Identifier
}

function Select-ManagerSection([string] $Name) {
    $navigation = Find-WindowControl "Navigation$Name"
    $navigation.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    $heading = [System.Windows.Automation.PropertyCondition]::new(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'SectionHeading')
    $selectedHeading = [System.Windows.Automation.AndCondition]::new($heading, (New-LocalizedNameCondition $Name))
    $null = Wait-WindowElement $window $selectedHeading "the $Name page"
}

function Set-CaptureWindowSize([int] $Width) {
    $area = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $width = [Math]::Min($Width, $area.Width - 20)
    $height = [Math]::Min(760, $area.Height - 20)
    if (![ManagerWindowCapture]::SetWindowPos($process.MainWindowHandle, [IntPtr](-1),
        $area.Left + 10, $area.Top + 10, $width, $height, 0x40)) {
        throw 'Could not position the manager window.'
    }
}

function Save-WindowScreenshot([string] $Step) {
    if (!$ScreenshotDirectory) { return }

    # Wait for the native popup and navigation transitions to settle before copying desktop pixels.
    Start-Sleep -Milliseconds 350
    $null = [ManagerWindowCapture]::DwmFlush()
    $bounds = New-Object ManagerWindowCapture+Rect
    if ([ManagerWindowCapture]::DwmGetWindowAttribute($process.MainWindowHandle, 9, [ref]$bounds, 16) -ne 0) {
        throw 'Could not measure the manager frame.'
    }
    $width = $bounds.Right - $bounds.Left
    $height = $bounds.Bottom - $bounds.Top
    foreach ($column in 0.2, 0.5, 0.8) {
        foreach ($row in 0.2, 0.5, 0.8) {
            $x = $bounds.Left + [int]($width * $column)
            $y = $bounds.Top + [int]($height * $row)
            if ([ManagerWindowCapture]::GetProcessAt($x, $y) -ne $process.Id) {
                throw "The manager window is obscured at $Step."
            }
        }
    }

    $bitmap = [Drawing.Bitmap]::new($width, $height)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $png = [IO.MemoryStream]::new()
    try {
        $graphics.CopyFromScreen($bounds.Left, $bounds.Top, 0, 0, $bitmap.Size)
        $firstPixel = $bitmap.GetPixel(4, 4).ToArgb()
        $varied = $false
        for ($y = 8; $y -lt $bitmap.Height - 4 -and !$varied; $y += 13) {
            for ($x = 8; $x -lt $bitmap.Width - 4; $x += 13) {
                if ($bitmap.GetPixel($x, $y).ToArgb() -eq $firstPixel) { continue }
                $varied = $true
                break
            }
        }
        if (!$varied) { throw "The screenshot for $Step is blank." }
        $bitmap.Save($png, [Drawing.Imaging.ImageFormat]::Png)
        $bytes = $png.ToArray()
        $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
        if ($hash -ceq $script:previousScreenshotHash) { throw "The screenshot for $Step did not change." }
        [IO.File]::WriteAllBytes((Join-Path $ScreenshotDirectory "$Step.png"), $bytes)
        $script:previousScreenshotHash = $hash
        "Captured $Step ($($bitmap.Width)x$($bitmap.Height))."
    }
    finally {
        $png.Dispose()
        $graphics.Dispose()
        $bitmap.Dispose()
    }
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

$app = Get-Item -LiteralPath $Executable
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
    $heading = Find-WindowControl 'SectionHeading'
    if ($heading.Current.Name -cnotin @(Get-LocalizedNames Updates)) { throw 'Manager did not open to Updates.' }
    $scheduleMode = Find-WindowControl 'ScheduleMode'
    Save-WindowScreenshot '01-startup-updates'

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
    }

    if ($ExpectInactiveDailySchedule) {
        $null = Wait-WindowElement $window (New-LocalizedNameCondition ScheduleInactive) 'the inactive daily schedule notice'
        $save = Wait-WindowElement $window (New-LocalizedNameCondition ScheduleSave.Content) 'the schedule Save button'
        if (!$save.Current.IsEnabled -or !$scheduleMode.Current.IsEnabled) {
            throw 'The inactive schedule could not be repaired from Updates.'
        }
        'Updates reported the inactive daily schedule and enabled the Save button.'

        $popup = Open-ScheduleMenu $scheduleMode
        foreach ($key in 'ScheduleManual', 'ScheduleNotifyDaily', 'ScheduleDownloadAndInstallDaily') {
            $option = Find-ScheduleOption $scheduleMode $key
        }
        Save-WindowScreenshot '03-schedule-menu'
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

    $step = 5
    foreach ($page in 'Install', 'Appearance', 'Settings', 'Diagnostics') {
        Select-ManagerSection $page
        Save-WindowScreenshot ('{0:00}-{1}' -f $step, $page.ToLowerInvariant())
        $step++
    }
    if ($ScreenshotDirectory) {
        Select-ManagerSection 'Updates'
        Set-CaptureWindowSize 560
        $scheduleMode = Find-WindowControl 'ScheduleMode'
        Save-WindowScreenshot '09-narrow-updates'
        if ($ExpectInactiveDailySchedule) {
            $popup = Open-ScheduleMenu $scheduleMode
            $null = Find-ScheduleOption $scheduleMode 'ScheduleDownloadAndInstallDaily'
            Save-WindowScreenshot '10-narrow-schedule-menu'
            $popup.Collapse()
            Save-WindowScreenshot '11-narrow-schedule-closed'
        }
    }
    if (!$process.CloseMainWindow() -or !$process.WaitForExit(15000)) { throw 'Manager window did not close.' }
    if ($process.ExitCode -ne 0) { throw "Manager exited with code $($process.ExitCode)." }

    'Manager opened and closed its WinUI window.'
}
finally {
    if ($previousDpi -ne [IntPtr]::Zero) {
        $null = [ManagerWindowCapture]::SetThreadDpiAwarenessContext($previousDpi)
    }
    if (!$process.HasExited) {
        $process.Kill()
        $null = $process.WaitForExit(5000)
    }
    $process.Dispose()
}
