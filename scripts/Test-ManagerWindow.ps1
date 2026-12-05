[CmdletBinding()]
param(
    [Parameter(Mandatory)]
    [string] $Executable,
    [switch] $ExpectInactiveDailySchedule
)

$ErrorActionPreference = 'Stop'

function Wait-WindowElement($Window, $Condition, [string] $Description) {
    $scope = [System.Windows.Automation.TreeScope]::Descendants
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        $element = $Window.FindFirst($scope, $Condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 200
    } while ($wait.Elapsed.TotalSeconds -lt 15)

    throw "Manager window did not show $Description."
}

function New-LocalizedNameCondition([string] $Key) {
    $conditions = foreach ($language in 'en-US', 'zh-Hans') {
        $path = Join-Path $PSScriptRoot "../src/ChatGPTDesktopManager.App/Strings/$language/Resources.resw"
        [xml]$resources = Get-Content -LiteralPath $path -Raw -Encoding utf8
        $name = $resources.SelectSingleNode("/root/data[@name='$Key']/value").InnerText
        [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::NameProperty, $name)
    }
    return [System.Windows.Automation.OrCondition]::new([System.Windows.Automation.Condition[]]$conditions)
}

$app = Get-Item -LiteralPath $Executable
$process = Start-Process -FilePath $app.FullName -WorkingDirectory $app.DirectoryName -PassThru -WindowStyle Hidden
try {
    $wait = [Diagnostics.Stopwatch]::StartNew()
    do {
        $process.Refresh()
        if ($process.HasExited) { throw "Manager exited before opening its window ($($process.ExitCode))." }
        if ($process.MainWindowHandle -ne [IntPtr]::Zero) { break }
        Start-Sleep -Milliseconds 200
    } while ($wait.Elapsed.TotalSeconds -lt 30)

    if ($process.MainWindowHandle -eq [IntPtr]::Zero) { throw 'Manager window did not open within 30 seconds.' }
    if ($ExpectInactiveDailySchedule) {
        Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
        $window = [System.Windows.Automation.AutomationElement]::FromHandle($process.MainWindowHandle)
        $homeUpdates = [System.Windows.Automation.PropertyCondition]::new(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, 'HomeUpdates')
        $updates = Wait-WindowElement $window $homeUpdates 'the Updates shortcut'
        $updates.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        $null = Wait-WindowElement $window (New-LocalizedNameCondition ScheduleInactive) 'the inactive daily schedule notice'
        $save = Wait-WindowElement $window (New-LocalizedNameCondition ScheduleSave.Content) 'the schedule Save button'
        if (!$save.Current.IsEnabled) { throw 'The inactive schedule could not be repaired from Updates.' }
        'Updates reported the inactive daily schedule and enabled the Save button.'
    }
    if (!$process.CloseMainWindow() -or !$process.WaitForExit(15000)) { throw 'Manager window did not close.' }
    if ($process.ExitCode -ne 0) { throw "Manager exited with code $($process.ExitCode)." }

    'Manager opened and closed its WinUI window.'
}
finally {
    if (!$process.HasExited) {
        $process.Kill()
        $null = $process.WaitForExit(5000)
    }
    $process.Dispose()
}
